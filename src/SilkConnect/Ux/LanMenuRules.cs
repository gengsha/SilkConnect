// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HKMP/Ui/ConnectInterface.cs & NativeConnectionMenu.cs validation and address-concealment rules.
// Pure C# LAN multiplayer form validation, IP masking, and failure mapping (no Unity/SSMP deps).

using System;

namespace SilkConnect.Ux;

public static class LanMenuRules
{
    public const int DefaultPort = 26960;
    public const int MinPort = 1;
    public const int MaxPort = 65535;
    public const int MaxUsernameLength = 20;
    public const int MaxAddressLength = 253;

    public static bool ValidateUsername(string? raw, out string trimmed, out string errorKey)
    {
        trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxUsernameLength)
        {
            errorKey = "请输入 1–20 位玩家名";
            return false;
        }
        foreach (char c in trimmed)
        {
            if (char.IsControl(c))
            {
                errorKey = "请输入 1–20 位玩家名";
                return false;
            }
        }
        errorKey = "";
        return true;
    }

    public static bool ValidateAddress(string? raw, out string trimmed, out string errorKey)
    {
        trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxAddressLength)
        {
            errorKey = "请输入服务器地址";
            return false;
        }
        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                errorKey = "服务器地址不能包含空格或控制字符";
                return false;
            }
        }
        errorKey = "";
        return true;
    }

    public static bool ValidatePort(string? raw, out int port, out string errorKey)
    {
        string text = (raw ?? "").Trim();
        if (!int.TryParse(text, out port) || port < MinPort || port > MaxPort)
        {
            port = 0;
            errorKey = "请输入 1–65535 之间的端口";
            return false;
        }
        errorKey = "";
        return true;
    }

    public static string SanitizePortInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        Span<char> buf = stackalloc char[Math.Min(raw.Length, 5)];
        int n = 0;
        for (int i = 0; i < raw.Length && n < buf.Length; i++)
        {
            char c = raw[i];
            if (c >= '0' && c <= '9') buf[n++] = c;
        }
        return new string(buf[..n]);
    }

    public static string SanitizeAddressInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        char[] buf = new char[Math.Min(raw.Length, MaxAddressLength)];
        int n = 0;
        for (int i = 0; i < raw.Length && n < buf.Length; i++)
        {
            char c = raw[i];
            if (!char.IsWhiteSpace(c) && !char.IsControl(c)) buf[n++] = c;
        }
        return new string(buf, 0, n);
    }

    public static string SanitizeUsernameInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        char[] buf = new char[Math.Min(raw.Length, MaxUsernameLength)];
        int n = 0;
        for (int i = 0; i < raw.Length && n < buf.Length; i++)
        {
            char c = raw[i];
            if (!char.IsControl(c)) buf[n++] = c;
        }
        return new string(buf, 0, n);
    }

    /// <summary>
    /// Masks a saved IP/domain when the address input is unfocused so streamers/recordings
    /// never leak private IP addresses or FRP endpoints (matching HC NativeConnectionInput).
    /// </summary>
    public static string MaskAddress(string? address)
    {
        string trimmed = (address ?? "").Trim();
        if (trimmed.Length == 0) return "";
        int bullets = Math.Clamp(trimmed.Length, 4, 16);
        return new string('•', bullets);
    }

    public static string MapFailureReasonKey(string? reasonName)
    {
        return reasonName switch
        {
            "InvalidAddons" => "双方模组不兼容",
            "TimedOut" => "连接超时",
            "SocketException" or "IOException" or "InternalError" => "网络错误",
            _ => "未知原因"
        };
    }
}
