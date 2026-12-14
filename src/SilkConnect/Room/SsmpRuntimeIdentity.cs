#if WITH_SSMP
using System;

namespace SilkConnect.Room;

internal static class SsmpRuntimeIdentity
{
    // The v0.3.1 runtime produced by Patch-SsmpDeathHook.ps1 for the configured game target.
    internal static readonly Guid ModuleMvid = new("66d246e5-5979-4e8c-aced-1b914dbee585");
}
#endif
