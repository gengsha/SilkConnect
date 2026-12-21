using System;

namespace SilkConnect.Combat;

internal static partial class LocalTraversalRules
{
    internal const int IndestructibleTrapHpThreshold = 999999;
    internal const string HeroCorpsePrefabName = "Hornet Cocoon Corpse";

    internal static bool IsHeroCorpseName(string? name) =>
        !string.IsNullOrEmpty(name) && AuthoredName(name) == HeroCorpsePrefabName;

    // The player's native death cocoon (Hornet Cocoon Corpse) is strictly local:
    // only the local living, playable Hornet may break it, never remote player
    // attacks, forwarded authority hits, or non-playable states (dead/down/watch).
    internal static bool CanLocalHeroHitDeathCocoon(
        bool isHeroCorpse,
        bool isRemoteReplay,
        bool isLocalHeroAttack,
        bool localHeroDead,
        bool localRescueInactive,
        bool localSpectating)
    {
        if (!isHeroCorpse) return true;
        if (isRemoteReplay || !isLocalHeroAttack) return false;
        return !localHeroDead && !localRescueInactive && !localSpectating;
    }

    // Authored names from the local game scene bundles. These objects are part of
    // a jumping, bouncing, updraft, Clawline, or environmental trap route, or are
    // strictly per-player objects (death cocoon), so their interactions stay local.
    internal static bool IsLocal(string name)
    {
        name = AuthoredName(name);
        return name is HeroCorpsePrefabName or
            // The EX variant is a combat wave enemy, not a Clawline foothold.
            "Understore Automaton" or
            "Peaks Drifter" or "Crystal Drifter" or "Crystal Drifter Giant" or "Clam Air" or "Clam Ground" or
            "Coral Crust Tree Activator" or "Coral Crust Tree Spike Grey" or "Coral Crust Tree Spike Red" or
            "Swamp Barnacle" or "Swamp Bounce Pod" or "Abyss Bounce Pod" or "Clover Bounce Pod" or "Shellwood Bounce Bloom" or
            "Bone Goomba Bounce Fly" or "White Palace Fly" or "White Palace Fly Red Memory" or
            "red_memory_silk_pod" or "red_memory_silk_pod0007" or
            "greymoor_balloon_small" or "greymoor_balloon_mid" or "greymoor_balloon_large" or
            "Centipede Trap" or "Spike Lazy Flyer" or "Pierce Dmg Receiver" or "Music Box Bell" ||
            name.StartsWith("Coral Crust Tree Plat ", StringComparison.Ordinal) ||
            name.StartsWith("Music Box Bell ", StringComparison.Ordinal);
    }

    internal static bool IsIndestructibleTrapHp(int hp) => hp >= IndestructibleTrapHpThreshold;

    internal static bool IsBarnacle(string name) => AuthoredName(name) == "Swamp Barnacle";

    private static string AuthoredName(string name)
    {
        if (name.EndsWith("(Clone)", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 7).TrimEnd();
        if (name.EndsWith(")", StringComparison.Ordinal))
        {
            int suffix = name.LastIndexOf(" (", StringComparison.Ordinal);
            if (suffix >= 0 && int.TryParse(name.AsSpan(suffix + 2, name.Length - suffix - 3), out _))
                name = name.Substring(0, suffix);
        }

        return name;
    }
}
