using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SilkConnect;

internal sealed class RpcRequest
{
    internal readonly string Id;
    internal readonly string Method;
    internal readonly JObject Params;
    internal readonly TaskCompletionSource<RpcResponse> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal RpcRequest(string id, string method, JObject parameters) =>
        (Id, Method, Params) = (id, method, parameters);
}

internal sealed class RpcResponse
{
    internal readonly int HttpStatus;
    internal readonly string Status;
    internal readonly JToken? Data;
    internal readonly string? ReplyLine;
    internal readonly byte[]? BinaryBody;
    internal readonly string? BinaryContentType;

    internal RpcResponse(int httpStatus, string status, JToken? data = null, string? replyLine = null,
        byte[]? binaryBody = null, string? binaryContentType = null) =>
        (HttpStatus, Status, Data, ReplyLine, BinaryBody, BinaryContentType) =
        (httpStatus, status, data, replyLine, binaryBody, binaryContentType);
}

// Loopback-only HTTP/1.1 JSON-RPC server using TcpListener (no http.sys ACL needed on Windows).
internal sealed class DebugRpcServer : IDisposable
{
    private const int MaxBodyBytes = 256 * 1024;
    private readonly string run;
    private readonly TcpListener listener;
    private readonly CancellationTokenSource cts = new();
    private readonly ConcurrentQueue<RpcRequest> inbox = new();
    private readonly Thread acceptThread;
    private volatile bool disposed;

    internal int Port { get; }

    internal DebugRpcServer(string run)
    {
        this.run = run;
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(16);
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        acceptThread = new Thread(AcceptLoop)
        {
            IsBackground = true,
            Name = "SilkConnect.DebugRpc"
        };
        acceptThread.Start();
    }

    internal bool TryDequeue(out RpcRequest request) => inbox.TryDequeue(out request);

    private void AcceptLoop()
    {
        while (!cts.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = listener.AcceptTcpClient();
                ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
            }
            catch (SocketException)
            {
                client?.Dispose();
                if (cts.IsCancellationRequested || disposed) break;
            }
            catch (ObjectDisposedException)
            {
                client?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                client?.Dispose();
                if (!cts.IsCancellationRequested && !disposed)
                    Debug.LogWarning($"[SilkConnect.Rpc] Accept error: {ex.Message}");
            }
        }
    }

    private void HandleClient(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 15000;
                using var stream = client.GetStream();
                if (!ReadHttpRequest(stream, out string method, out string path, out var headers, out byte[] body))
                {
                    WriteJsonResponse(stream, 400, new JObject { ["ok"] = false, ["status"] = "badRequest" });
                    return;
                }

                if (!headers.TryGetValue("x-silkconnect-run", out string? token) ||
                    !string.Equals(token, run, StringComparison.Ordinal))
                {
                    WriteJsonResponse(stream, 403, new JObject { ["ok"] = false, ["status"] = "staleRun" });
                    return;
                }

                if (method == "GET" && path == "/health")
                {
                    WriteJsonResponse(stream, 200, new JObject
                    {
                        ["ok"] = true,
                        ["status"] = "healthy",
                        ["run"] = run,
                        ["port"] = Port
                    });
                    return;
                }

                if (method != "POST" || path != "/rpc")
                {
                    WriteJsonResponse(stream, 404, new JObject { ["ok"] = false, ["status"] = "notFound" });
                    return;
                }

                JObject payload;
                try
                {
                    string text = Encoding.UTF8.GetString(body);
                    payload = JObject.Parse(text);
                }
                catch (Exception ex)
                {
                    WriteJsonResponse(stream, 400, new JObject
                    {
                        ["ok"] = false,
                        ["status"] = "invalidJson",
                        ["error"] = ex.Message
                    });
                    return;
                }

                string rpcMethod = payload.Value<string>("method") ?? "";
                if (string.IsNullOrWhiteSpace(rpcMethod))
                {
                    WriteJsonResponse(stream, 400, new JObject { ["ok"] = false, ["status"] = "missingMethod" });
                    return;
                }

                string id = payload.Value<string>("id") ?? Guid.NewGuid().ToString("N");
                if (!Guid.TryParseExact(id, "N", out _))
                    id = Guid.NewGuid().ToString("N");
                var parameters = payload["params"] as JObject ?? new JObject();
                int timeoutMs = Math.Clamp(payload.Value<int?>("timeoutMs") ?? 35000, 1000, 130000);

                var request = new RpcRequest(id, rpcMethod, parameters);
                inbox.Enqueue(request);

                RpcResponse? response = null;
                try
                {
                    if (request.Completion.Task.Wait(timeoutMs, cts.Token))
                        response = request.Completion.Task.Result;
                }
                catch (OperationCanceledException)
                {
                    WriteJsonResponse(stream, 503, new JObject { ["ok"] = false, ["status"] = "shuttingDown" });
                    return;
                }

                if (response == null)
                {
                    WriteJsonResponse(stream, 504, new JObject
                    {
                        ["ok"] = false,
                        ["id"] = id,
                        ["status"] = "rpcTimeout"
                    });
                    return;
                }

                if (response.BinaryBody != null)
                {
                    WriteBinaryResponse(stream, response.HttpStatus, response.BinaryContentType ?? "application/octet-stream",
                        response.BinaryBody, response.Status, response.ReplyLine);
                    return;
                }

                var envelope = new JObject
                {
                    ["ok"] = response.HttpStatus is >= 200 and < 300,
                    ["id"] = id,
                    ["status"] = response.Status
                };
                if (response.ReplyLine != null) envelope["reply"] = response.ReplyLine;
                if (response.Data != null) envelope["data"] = response.Data;
                WriteJsonResponse(stream, response.HttpStatus, envelope);
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }
    }

    private static bool ReadHttpRequest(NetworkStream stream, out string method, out string path,
        out Dictionary<string, string> headers, out byte[] body)
    {
        method = "";
        path = "";
        headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        body = Array.Empty<byte>();

        var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            int read = stream.Read(chunk, 0, chunk.Length);
            if (read <= 0) return false;
            buffer.Write(chunk, 0, read);
            if (buffer.Length > 32768) return false;
            headerEnd = FindHeaderEnd(buffer.GetBuffer(), (int)buffer.Length);
        }

        string headerText = Encoding.ASCII.GetString(buffer.GetBuffer(), 0, headerEnd);
        string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
        if (lines.Length == 0) return false;
        string[] requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2) return false;
        method = requestLine[0];
        path = requestLine[1];
        int queryIdx = path.IndexOf('?');
        if (queryIdx >= 0) path = path.Substring(0, queryIdx);

        int contentLength = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            string name = lines[i].Substring(0, colon).Trim();
            string value = lines[i].Substring(colon + 1).Trim();
            headers[name] = value;
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
                contentLength = parsed;
        }

        if (contentLength < 0 || contentLength > MaxBodyBytes) return false;
        if (contentLength == 0) return true;

        int bodyStart = headerEnd + 4;
        int alreadyRead = (int)buffer.Length - bodyStart;
        body = new byte[contentLength];
        int copied = Math.Min(alreadyRead, contentLength);
        if (copied > 0)
            Buffer.BlockCopy(buffer.GetBuffer(), bodyStart, body, 0, copied);
        while (copied < contentLength)
        {
            int read = stream.Read(body, copied, contentLength - copied);
            if (read <= 0) return false;
            copied += read;
        }
        return true;
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (int i = 0; i <= length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static void WriteJsonResponse(NetworkStream stream, int code, JObject body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body.ToString(Formatting.None));
        string header = $"HTTP/1.1 {code} {Reason(code)}\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        $"Content-Length: {bytes.Length}\r\n" +
                        "Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        stream.Write(headerBytes, 0, headerBytes.Length);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static void WriteBinaryResponse(NetworkStream stream, int code, string contentType, byte[] bytes,
        string status, string? replyLine)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {code} {Reason(code)}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {bytes.Length}\r\n");
        sb.Append($"X-SilkConnect-Status: {status}\r\n");
        if (!string.IsNullOrEmpty(replyLine))
            sb.Append($"X-SilkConnect-Reply: {Convert.ToBase64String(Encoding.UTF8.GetBytes(replyLine))}\r\n");
        sb.Append("Connection: close\r\n\r\n");
        byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(headerBytes, 0, headerBytes.Length);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static string Reason(int code) => code switch
    {
        200 => "OK",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        409 => "Conflict",
        503 => "Service Unavailable",
        504 => "Gateway Timeout",
        _ => "Error"
    };

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { cts.Cancel(); } catch { }
        try { listener.Stop(); } catch { }
        while (inbox.TryDequeue(out var pending))
            pending.Completion.TrySetResult(new RpcResponse(503, "shuttingDown"));
        try { cts.Dispose(); } catch { }
    }
}
