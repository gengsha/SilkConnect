using System;
using System.Globalization;
using System.Text;

namespace SilkConnect.Steam;

// The launch token and nickname rules follow HollowConnect 0.3.4-rc5.
internal static class SteamRoomRules
{
    internal const uint AppId = 1030300;
    internal const int VirtualPort = 27362;
    internal const int MemberLimit = 16;
    internal const int MaxRoomName = 32, MaxPassword = 24;

    internal static string SingleLine(string? value, string fallback, int max = MaxRoomName)
    {
        var clean = new StringBuilder(max);
        string text = (value ?? "").Trim();
        for (int i = 0; i < text.Length && clean.Length < max; i++)
        {
            char c = text[i];
            if (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                if (clean.Length + 2 > max) break;
                clean.Append(c).Append(text[++i]);
            }
            else if (!char.IsSurrogate(c)) clean.Append(c);
        }
        return clean.ToString().Trim() is { Length: > 0 } name ? name : fallback;
    }

    internal static string Password(string? value) => SingleLine(value, "", MaxPassword);

    // A room nonce scopes the hello to this lobby; only the password-present flag is published.
    internal static string BridgeToken(Guid session, string? password) => session.ToString("N") + "|" + Password(password);
    internal const string Marker = "silkconnect-steam-v2";
    internal const string LaunchToken = "+connect_lobby";

    internal static string Username(string? persona, ulong id)
    {
        const int MaxBytes = 20;
        var result = new StringBuilder(MaxBytes);
        int remaining = MaxBytes;
        foreach (char c in persona ?? string.Empty)
        {
            if (!char.IsLetterOrDigit(c)) continue;
            int bytes = c <= 0x7f ? 1 : c <= 0x7ff ? 2 : 3;
            if (bytes > remaining) break;
            result.Append(c);
            remaining -= bytes;
        }
        return result.Length > 0 ? result.ToString() : "Steam" + (id % 1000000).ToString("D6", CultureInfo.InvariantCulture);
    }

    internal static string ConnectCommand(ulong lobby) => LaunchToken + " " + lobby.ToString(CultureInfo.InvariantCulture);

    internal static bool TryInvite(string? command, out ulong lobby) =>
        TryInvite(command is { Length: <= 1024 } ? command.Split(new[] {' ', '\t', '\r', '\n'}, StringSplitOptions.RemoveEmptyEntries) : null, out lobby);

    internal static bool TryInvite(string[]? args, out ulong lobby)
    {
        lobby = 0;
        if (args == null || args.Length > 128) return false;
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] != LaunchToken) continue;
            if (lobby != 0 || ++i == args.Length || !TryId(args[i], out lobby))
            {
                lobby = 0;
                return false;
            }
        }
        return lobby != 0;
    }

    internal static bool TrySession(string marker, string version, string expectedVersion, string host,
        ulong owner, string ready, string session, out Guid nonce)
    {
        nonce = Guid.Empty;
        return marker == Marker && version == expectedVersion && ready == "1" &&
            TryId(host, out var id) && id == owner && Guid.TryParseExact(session, "N", out nonce) && nonce != Guid.Empty;
    }

    private static bool TryId(string text, out ulong id) =>
        ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0;
}

internal readonly struct SteamLobbyRow
{
    internal readonly ulong Id;
    internal readonly string Name, Host, Version;
    internal readonly int Members, Limit;
    internal readonly bool Locked, Compatible;
    internal bool CanJoin => Compatible && Members < Limit;

    internal SteamLobbyRow(ulong id, string name, string host, string version, int members, int limit, bool locked, bool compatible)
    {
        Id = id; Name = name; Host = host; Version = version; Members = members; Limit = limit;
        Locked = locked; Compatible = compatible;
    }
}
