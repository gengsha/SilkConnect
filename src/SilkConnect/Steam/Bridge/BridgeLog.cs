#if WITH_SSMP
using System;

namespace SilkConnect.Steam.Bridge;

internal static class BridgeLog
{
    internal static Action<string>? Write { get; set; }
    internal static void Info(string message) => Write?.Invoke(message);
    internal static void Warn(string message) => Write?.Invoke(message);
    internal static void Error(string message) => Write?.Invoke(message);
}
#endif
