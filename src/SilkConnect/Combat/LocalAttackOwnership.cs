#if WITH_SSMP
using System.Linq;
using HarmonyLib;
using SilkConnect.Room;
using UnityEngine;
namespace SilkConnect.Combat;
internal static class LocalAttackOwnership
{
    internal static bool IsRemotePlayerAvatar(GameObject? source)
    {
        if (source == null) return false;
        var hero = HeroController.UnsafeInstance;
        if (hero != null && source.transform.IsChildOf(hero.transform)) return false;
        var players = RoomPlugin.Client?.Api?.ClientManager.Players;
        if (players == null) return false;
        foreach (var player in players)
            if (player.PlayerContainer != null && source.transform.IsChildOf(player.PlayerContainer.transform))
                return true;
        return false;
    }

    internal static bool IsRemote(GameObject? source)
    {
        if (source == null) return false;
        var hero = HeroController.UnsafeInstance;
        if (hero != null && source.transform.IsChildOf(hero.transform)) return false;
        return source.GetComponentInParent<RemoteCombatObject>() != null || IsRemotePlayerAvatar(source);
    }

    private static readonly AccessTools.FieldRef<DamageEnemies, bool> HeroDamage = AccessTools.FieldRefAccess<DamageEnemies, bool>("isHeroDamage");
    internal static bool IsLocal(GameObject? source)
    {
        var hero = HeroController.instance;
        if (source == null || hero == null || IsRemote(source)) return false;
        if (source.transform.IsChildOf(hero.transform)) return true;
        // Detached tools retain the native DamageEnemies hero ownership flags.
        // A network replica never runs DamageEnemies or originates hit requests.
        return source.GetComponentsInParent<DamageEnemies>(true).Concat(source.GetComponentsInChildren<DamageEnemies>(true))
            .Any(damage => HeroDamage(damage) || damage.useHeroDamageAffectors || damage.useNailDamage);
    }
}
internal sealed class RemoteCombatObject : MonoBehaviour { }

internal static partial class LocalTraversalRules
{
    internal static bool IsLocal(GameObject? target) =>
        target != null && (IsLocal(target.name) || HasLocalTraversalComponent(target));

    internal static bool IsLocal(HealthManager? health) =>
        health != null && (IsLocal(health.name) || IsIndestructibleTrapHp(health.hp) || HasLocalTraversalComponent(health.gameObject));

    private static bool HasLocalTraversalComponent(GameObject target) =>
        target.GetComponent<BouncePod>() != null ||
        target.GetComponent<BounceBalloon>() != null ||
        target.GetComponent<CogMultiHitter>() != null;
}
#endif
