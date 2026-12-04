using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SilkConnect.Room;

internal enum TeleportResult : byte
{
    Request = 0,
    Granted = 1,
    TargetMissing = 2,
    TargetBusy = 3,
    RequesterBusy = 4,
    SameTarget = 5,
    InvalidScene = 6
}

// Pure C# command parsing and target matching for `/tp <teammate>` (also tested in RoomRules).
// Design inspired by HollowConnect v0.3.3 TeammateTeleportCommand (GPL-3.0-only).
internal static class TeleportCommandParser
{
    internal const string Usage = "用法：/tp <队友名>；名字含空格时加引号";

    internal static bool TryParseTarget(string[] arguments, out string target, out string error)
    {
        target = "";
        error = "";
        if (arguments == null || arguments.Length < 2)
        {
            error = Usage;
            return false;
        }

        // SSMP splits chat arguments on ASCII whitespace without quote handling.
        // Rejoin arguments[1..] and parse either a single unquoted token or a quoted name.
        string raw = string.Join(" ", arguments.Skip(1)).Trim();
        if (raw.Length == 0)
        {
            error = Usage;
            return false;
        }

        if (raw[0] == '"' || raw[0] == '\'')
        {
            char quote = raw[0];
            var sb = new StringBuilder();
            bool closed = false;
            int i = 1;
            for (; i < raw.Length; i++)
            {
                if (raw[i] == quote)
                {
                    closed = true;
                    i++;
                    break;
                }
                sb.Append(raw[i]);
            }
            if (!closed || raw.Substring(i).Trim().Length > 0)
            {
                error = Usage;
                return false;
            }
            target = sb.ToString().Trim();
            if (target.Length == 0)
            {
                error = Usage;
                return false;
            }
            return true;
        }

        if (arguments.Length > 2)
        {
            error = Usage;
            return false;
        }
        target = raw;
        return true;
    }

    internal static bool TryResolveTarget(string query, IReadOnlyList<(ushort Id, string Name)> teammates,
        out ushort playerId, out string matchedName, out string error)
    {
        playerId = 0;
        matchedName = "";
        error = "";
        if (teammates.Count == 0)
        {
            error = "房间里没有其他在线队友";
            return false;
        }

        var exact = teammates.Where(t => string.Equals(t.Name, query, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length == 1)
        {
            (playerId, matchedName) = exact[0];
            return true;
        }
        if (exact.Length > 1)
        {
            error = $"存在同名队友：{query}";
            return false;
        }

        var prefix = teammates.Where(t => t.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (prefix.Length == 1)
        {
            (playerId, matchedName) = prefix[0];
            return true;
        }
        if (prefix.Length > 1)
        {
            error = "匹配到多位队友：" + string.Join("、", prefix.Take(5).Select(p => p.Name));
            return false;
        }

        error = $"找不到在线队友：{query}";
        return false;
    }
}

#if WITH_SSMP
internal sealed class TeleportPacket : SSMP.Networking.Packet.IPacketData
{
    internal string Session = "";
    internal uint Serial;
    internal ushort TargetPlayer;
    internal TeleportResult Result;
    internal string Scene = "";
    internal float X;
    internal float Y;

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(SSMP.Networking.Packet.IPacket packet)
    {
        packet.Write(Session);
        packet.Write(Serial);
        packet.Write(TargetPlayer);
        packet.Write((byte)Result);
        packet.Write(Scene);
        packet.Write(X);
        packet.Write(Y);
    }

    public void ReadData(SSMP.Networking.Packet.IPacket packet)
    {
        Session = packet.ReadString();
        Serial = packet.ReadUInt();
        TargetPlayer = packet.ReadUShort();
        Result = (TeleportResult)packet.ReadByte();
        Scene = packet.ReadString();
        X = packet.ReadFloat();
        Y = packet.ReadFloat();
    }
}
#endif
