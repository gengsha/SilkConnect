#if WITH_SSMP
using System.Linq;
using HarmonyLib;
using SilkConnect.Room;
using UnityEngine;
namespace SilkConnect.Combat;
internal static class LocalAttackOwnership
{
    [System.ThreadStatic] private static int remoteEffectSpawnDepth;

    internal static void EnterRemoteEffectSpawn() => remoteEffectSpawnDepth++;

    internal static void ExitRemoteEffectSpawn()
    {
        if (remoteEffectSpawnDepth > 0) remoteEffectSpawnDepth--;
    }

    internal static void TagRemoteEffect(GameObject? target)
    {
        if (target == null) return;
        var hero = HeroController.UnsafeInstance;
        if (hero != null && (target == hero.gameObject || target.transform.IsChildOf(hero.transform))) return;
        if (target.GetComponent<RemotePlayerEffect>() == null)
            target.AddComponent<RemotePlayerEffect>();
    }

    internal static bool IsRemotePlayerAvatar(GameObject? source)
    {
        if (source == null) return false;
        var hero = HeroController.UnsafeInstance;
        if (hero != null && source.transform.IsChildOf(hero.transform)) return false;
        var players = RoomPlugin.Client?.Api?.ClientManager.Players;
        if (players == null) return false;
        foreach (var player in players)
        {
            if (player.PlayerContainer != null && source.transform.IsChildOf(player.PlayerContainer.transform))
                return true;
            if (player.PlayerObject != null && source.transform.IsChildOf(player.PlayerObject.transform))
                return true;
        }
        return false;
    }

    internal static bool IsRemote(GameObject? source)
    {
        if (source == null) return false;
        var hero = HeroController.UnsafeInstance;
        if (hero != null && source.transform.IsChildOf(hero.transform)) return false;
        return remoteEffectSpawnDepth > 0 ||
            source.GetComponentInParent<RemoteCombatObject>(true) != null ||
            source.GetComponentInParent<RemotePlayerEffect>(true) != null ||
            IsRemotePlayerAvatar(source);
    }

    internal static bool IsHeroCorpse(GameObject? target) => target != null && IsHeroCorpse(target.transform);

    internal static bool IsHeroCorpse(Transform? target)
    {
        for (var cur = target; cur != null; cur = cur.parent)
        {
            if (LocalTraversalRules.IsHeroCorpseName(cur.name) || cur.GetComponent<HeroCorpseMarkerFollow>() != null)
                return true;
        }
        return false;
    }

    private static readonly AccessTools.FieldRef<DamageEnemies, bool> HeroDamage = AccessTools.FieldRefAccess<DamageEnemies, bool>("isHeroDamage");
    private static readonly AccessTools.FieldRef<DamageEnemies, bool> SourceIsHero = AccessTools.FieldRefAccess<DamageEnemies, bool>("sourceIsHero");
    internal static bool IsLocal(GameObject? source)
    {
        var hero = HeroController.instance;
        if (source == null || hero == null || IsRemote(source)) return false;
        if (source.transform.IsChildOf(hero.transform)) return true;
        // Detached tools retain the native DamageEnemies hero ownership flags.
        // A network replica or remote SSMP effect never originates local hero hits.
        return source.GetComponentsInParent<DamageEnemies>(true).Concat(source.GetComponentsInChildren<DamageEnemies>(true))
            .Any(damage => HeroDamage(damage) || SourceIsHero(damage) || damage.useHeroDamageAffectors || damage.useNailDamage);
    }
}
internal sealed class RemoteCombatObject : MonoBehaviour { }
internal sealed class RemotePlayerEffect : MonoBehaviour { }

internal static partial class LocalTraversalRules
{
    internal static bool IsLocal(GameObject? target) =>
        target != null && (IsLocal(target.name) || HasLocalTraversalComponent(target));

    internal static bool IsLocal(HealthManager? health) =>
        health != null && (IsLocal(health.name) || IsIndestructibleTrapHp(health.hp) || HasLocalTraversalComponent(health.gameObject));

    private static bool HasLocalTraversalComponent(GameObject target) =>
        target.GetComponent<BouncePod>() != null ||
        target.GetComponent<BounceBalloon>() != null ||
        target.GetComponent<CogMultiHitter>() != null ||
        target.GetComponent<HeroCorpseMarkerFollow>() != null;
}
#endif
