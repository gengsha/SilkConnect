using System;

namespace SilkConnect.Combat;

internal static class BossAudioScopeRules
{
    private const string SuperjumpRoot = "Boss Control[0]/Superjump Sequence[0]";

    internal static bool IsLocalAudioSource(string scene, string sourcePath)
    {
        if (!string.Equals(scene, "Abyss_Cocoon", StringComparison.OrdinalIgnoreCase)) return false;
        return IsWithin(sourcePath, SuperjumpRoot);
    }

    private static bool IsWithin(string path, string root) =>
        string.Equals(path, root, StringComparison.Ordinal) ||
        path.StartsWith(root + "/", StringComparison.Ordinal);
}
