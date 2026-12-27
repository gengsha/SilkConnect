using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using SilkConnect.Steam;
using SilkConnect.Steam.Bridge;

int checks = 0;
void Check(bool pass, string name)
{
    if (!pass) throw new InvalidOperationException(name);
    ++checks;
}

Check(SteamRoomRules.Username("Apollo.", 1) == "Apollo", "punctuation filtered");
Check(SteamRoomRules.Username("絲-之歌う!?", 1) == "絲之歌う", "CJK characters preserved");
Check(SteamRoomRules.Username("🤝!", 1234567) == "Steam234567", "fallback username");
Check(Encoding.UTF8.GetByteCount(SteamRoomRules.Username("甲乙丙丁戊己庚G", 1)) == 18, "UTF-8 limit");
Check(SteamRoomRules.TryInvite(SteamRoomRules.ConnectCommand(99), out var lobby) && lobby == 99, "rich presence round trip");
Check(SteamRoomRules.TryInvite(new[] { "Silksong", "+connect_lobby", "111", "-logFile", "some path" }, out lobby) && lobby == 111, "launch arguments");
Check(!SteamRoomRules.TryInvite("+connect_lobby 9 +connect_lobby 10", out lobby) && lobby == 0, "duplicate rejected");
Check(!SteamRoomRules.TryInvite("+connect_lobby", out _), "missing lobby");
Check(!SteamRoomRules.TryInvite("+connect_lobby 18446744073709551616", out _), "overflow rejected");
Check(!SteamRoomRules.TryInvite("+connect_lobby 0", out _), "zero rejected");

var reports = new List<string>();
BridgeLog.Write = reports.Add;
var metrics = new BridgeMetrics("guest", null);
metrics.Tick(0);
metrics.OnReceive(20);
metrics.Observe(-1, -1, -1, -1, -1);
metrics.Observe(115, .98f, .97f, 600, 1300);
metrics.Tick(300);
metrics.OnReceive(300);
metrics.Observe(98, .99f, .96f, 500, 200);
metrics.SendFailed++;
metrics.UdpFailed++;
metrics.Sent++;
Check(reports.Count == 0, "no per-packet metric logs");
metrics.Tick(5000);
var window = reports.Single();
Check(window.Contains("pingMinMs=98 pingMaxMs=115 qualityLocalMin=0.9800 qualityRemoteMin=0.9600"), "ignore unavailable measurements");
Check(window.Contains("queueMaxUs=600 pendingMaxBytes=1300 pumpGapMaxMs=4700 rxGapMaxMs=280"), "separate queue, worker and receive peaks");
Check(window.Contains("tx=1 rx=2 steamSendFailed=1 udpSendFailed=1"), "separate Steam and loopback failures");
metrics.OnReceive(5010);
metrics.Flush(5020);
metrics.Flush(5021);
Check(reports.Count == 2 && reports[1].Contains("final=True windowMs=20") && reports[1].Contains("pingMinMs=-1") &&
    reports[1].Contains("rxGapMaxMs=4710 tx=0 rx=1 steamSendFailed=0 udpSendFailed=0"), "window counters reset; receive gap crosses boundary; final once");
BridgeLog.Write = null;

Guid nonce = Guid.NewGuid();
bool Metadata(string marker = SteamRoomRules.Marker, string build = "75", ulong owner = 6, string ready = "1", Guid? session = null) =>
    SteamRoomRules.TrySession(marker, build, "75", "6", owner, ready, (session ?? nonce).ToString("N"), out _);
Check(Metadata(), "compatible room");
Check(!Metadata(marker: "other"), "unrelated lobby rejected");
Check(!Metadata(build: "74"), "different build rejected");
Check(!Metadata(owner: 7), "no host migration");
Check(!Metadata(ready: "0"), "only ready host can accept");
Check(!Metadata(session: Guid.Empty), "nonempty session required");

Check(SteamRoomRules.SingleLine(" Bench\nName\u202e ", "fallback") == "BenchName", "room names avoid multiline and formatting controls");
Check(SteamRoomRules.SingleLine("🤝", "room", 1) == "room", "display limit does not cut surrogate pairs");
Check(SteamRoomRules.Password(new string('x', 25)).Length == SteamRoomRules.MaxPassword, "password capped");
Check(SteamRoomRules.BridgeToken(nonce, new string('p', 30)).Length <= SteamBridgeProtocol.MaxPasswordLength, "scoped password fits bridge hello");
Check(!new SteamLobbyRow(1, "x", "h", "v", 16, 16, false, true).CanJoin, "full lobbies cannot be joined");
Check(!new SteamLobbyRow(1, "x", "h", "v", 1, 16, false, false).CanJoin, "incompatible lobbies cannot be joined");
Check(new SteamLobbyRow(1, "x", "h", "v", 1, 16, true, true).CanJoin, "a locked compatible lobby can prompt for password");

using var server = SteamBridgeUdp.CreateLoopbackSocket();
var address = (IPEndPoint)server.LocalEndPoint!;
using var host = new SteamBridgeHostCore(address, SteamRoomRules.BridgeToken(nonce, "Needle"), new SteamBridgeLimits { SocketLingerMs = 0 });
using var a = MakeGuest(nonce, "Needle", host);
using var b = MakeGuest(nonce, "Needle", host);
using var stale = MakeGuest(Guid.NewGuid(), "Needle", host);
using var badPassword = MakeGuest(nonce, "wrong", host);
WaitFor(() => badPassword.State == SteamBridgeClientState.Failed && a.State == SteamBridgeClientState.Ready && b.State == SteamBridgeClientState.Ready && stale.State == SteamBridgeClientState.Failed,
    () => { a.Pump(); b.Pump(); stale.Pump(); badPassword.Pump(); host.Pump(); });
Check(host.ActiveCount == 2, "two distinct current Steam peers forwarded");
Check(stale.HostResult == SteamBridgeResult.WrongPassword, "stale Steam session rejected");

Check(badPassword.HostResult == SteamBridgeResult.WrongPassword, "incorrect password rejected before UDP forwarding");

using var localA = SteamBridgeUdp.CreateLoopbackSocket();
using var localB = SteamBridgeUdp.CreateLoopbackSocket();
var pinA = new IPEndPoint(IPAddress.Loopback, a.LocalPort);
var pinB = new IPEndPoint(IPAddress.Loopback, b.LocalPort);
var buffer = new byte[2048];
var endpoints = new Dictionary<byte, IPEndPoint>();
var largest = Enumerable.Repeat((byte)1, SteamBridgeProtocol.MaxDatagramSize).ToArray();
localA.SendTo(largest, pinA);
localB.SendTo(new byte[] { 2 }, pinB);
void Pump() { a.Pump(); b.Pump(); host.Pump(); }
WaitFor(() =>
{
    if (SteamBridgeUdp.TryReceive(server, buffer, out int len, out var sender))
    {
        Check((buffer[0] == 1 && len == largest.Length) || (buffer[0] == 2 && len == 1), "datagram boundaries and MTU retained");
        endpoints.Add(buffer[0], sender);
    }
    return endpoints.Count == 2;
}, Pump);
Check(!endpoints[1].Address.Equals(endpoints[2].Address), "host sees different loopback peer addresses");
server.SendTo(new byte[] { 3 }, endpoints[1]);
server.SendTo(new byte[] { 4 }, endpoints[2]);
WaitFor(() => localA.Available > 0 && localB.Available > 0, Pump);
Check(localA.Receive(buffer) == 1 && buffer[0] == 3, "server response routed to A");
Check(localB.Receive(buffer) == 1 && buffer[0] == 4, "server response routed to B");
localB.SendTo(new byte[] { 5 }, pinA);
localA.SendTo(new byte[SteamBridgeProtocol.MaxDatagramSize + 1], pinA);
localA.SendTo(new byte[] { 6 }, pinA);
WaitFor(() => server.Available > 0, Pump);
Check(server.Receive(buffer) == 1 && buffer[0] == 6, "pinned local endpoint and max-size checks");

reports.Clear();
BridgeLog.Write = reports.Add;
a.Dispose();
b.Dispose();
host.Dispose();
BridgeLog.Write = null;
var finalLogs = reports.Where(s => s.Contains("[steam-net]") && s.Contains("final=True")).ToArray();
Check(finalLogs.Length == 4, "one final report per forwarding endpoint, none for rejected handshakes");
Check(finalLogs.Any(s => s.Contains("role=host") && s.Contains("tx=1 rx=2 ")) &&
      finalLogs.Any(s => s.Contains("role=guest") && s.Contains("tx=2 rx=1 ")), "forwarding metrics match both directions without handshake bytes");

Console.WriteLine($"SteamRules: {checks} checks passed.");

static SteamBridgeClientCore MakeGuest(Guid session, string password, SteamBridgeHostCore host)
{
    var a = new MemoryLink();
    var b = new MemoryLink { Remote = a };
    a.Remote = b;
    if (!host.TryAdd(b)) throw new InvalidOperationException("could not register link");
    return new SteamBridgeClientCore(a, SteamRoomRules.BridgeToken(session, password));
}

static void WaitFor(Func<bool> ready, Action pump)
{
    for (int i = 0; i < 500; ++i)
    {
        pump();
        if (ready()) return;
        Thread.Sleep(1);
    }
    throw new TimeoutException("bridge did not advance");
}

sealed class MemoryLink : ISteamBridgeLink
{
    private readonly Queue<byte[]> messages = new();
    internal MemoryLink Remote = null!;
    public string Description => "memory link";
    public string? CloseDescription { get; private set; }
    public SteamBridgeLinkState State => CloseDescription == null && Remote.CloseDescription == null
        ? SteamBridgeLinkState.Connected : SteamBridgeLinkState.Closed;
    public bool Send(byte[] data, int length, bool reliable)
    {
        Remote.messages.Enqueue(data.AsSpan(0, length).ToArray());
        return true;
    }
    public bool TryReceive(out byte[] data)
    {
        if (messages.TryDequeue(out var next)) { data = next; return true; }
        data = Array.Empty<byte>();
        return false;
    }
    public void Close(int reason, string debug) => CloseDescription = debug;
}
