#if WITH_SSMP
using System.Linq;
using HarmonyLib;
using SilkConnect.Room;
using UnityEngine;
namespace SilkConnect.Combat;
internal static class LocalAttackOwnership
{
    internal static bool IsRemote(GameObject? source) => source != null &&
        (source.GetComponentInParent<RemoteCombatObject>() != null || RoomPlugin.Client?.Api?.ClientManager.Players
            .Any(player => player.PlayerContainer != null && source.transform.IsChildOf(player.PlayerContainer.transform)) == true);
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
#endif
