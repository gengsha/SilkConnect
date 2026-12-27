#if WITH_SSMP
using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace SilkConnect.Skins;

// One admitted atlas at a time. Only file I/O runs in a managed worker. Unity
// owns the PNG decoder thread and all Unity API calls stay on the game thread.
internal sealed class SkinAtlasLoad
{
    internal readonly object Owner;
    internal readonly string Key;
    private readonly SkinAssetEntry entry;
    private readonly Task<SkinAtlasSource> source;
    private UnityWebRequest? request;
    private bool taken;
    internal int RequestFrame { get; private set; }
    internal double SendAt { get; private set; }
    internal double SendMs { get; private set; }

    internal SkinAtlasLoad(object owner, string key, SkinPackMetadata pack, SkinAssetEntry entry)
    {
        Owner = owner;
        Key = key;
        this.entry = entry;
        source = Task.Run(() => SkinAtlasSource.Open(pack, entry));
    }

    internal bool TryFinish(out Texture2D? texture)
    {
        texture = null;
        if (!source.IsCompleted) return false;
        if (request == null)
        {
            var input = source.GetAwaiter().GetResult();
            if (TestRuntime.IsRoomTest) SendAt = Time.realtimeSinceStartupAsDouble;
            var options = DownloadedTextureParams.Default;
            options.readable = false;
            options.mipmapChain = false;
            request = UnityWebRequestTexture.GetTexture(input.Uri, options);
            request.SendWebRequest();
            if (TestRuntime.IsRoomTest)
            {
                RequestFrame = Time.frameCount;
                SendMs = (Time.realtimeSinceStartupAsDouble - SendAt) * 1000;
            }
            return false;
        }
        if (!request.isDone) return false;
        if (request.result != UnityWebRequest.Result.Success) throw new InvalidDataException(request.error);
        taken = true;
        texture = DownloadHandlerTexture.GetContent(request);
        if (texture == null || texture.width != entry.Width || texture.height != entry.Height ||
            texture.mipmapCount != 1 || texture.isReadable)
            throw new InvalidDataException("Unexpected decoded atlas dimensions, mip levels or readability.");
        return true;
    }

    // Stopping a coroutine does not run its finally blocks reliably. Release
    // the request explicitly and drain any unfinished file work before reuse.
    internal Task Release()
    {
        if (request != null)
        {
            using (request)
            {
                if (!request.isDone) request.Abort();
                else if (!taken && request.result == UnityWebRequest.Result.Success)
                    UnityEngine.Object.Destroy(DownloadHandlerTexture.GetContent(request));
            }
        }
        if (source.IsCompleted)
        {
            CloseSource(source);
            return Task.CompletedTask;
        }
        return source.ContinueWith(CloseSource, TaskScheduler.Default);
    }

    private static void CloseSource(Task<SkinAtlasSource> task)
    {
        if (task.IsFaulted) _ = task.Exception;
        else if (!task.IsCanceled) task.Result.Dispose();
    }
}
#endif
