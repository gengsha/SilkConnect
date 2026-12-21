namespace SilkConnect.Room;

internal static class CutsceneVisibilityRules
{
    // A blocked input alone can mean inventory, stun, chat or a menu, not a cinematic.
    internal static bool ShouldHide(bool unavailable, bool authoredSequence, bool cutscene,
        bool scriptedMovement, bool relinquished, bool pauseLocked, bool heroReplaced) =>
        !unavailable && (authoredSequence || cutscene || scriptedMovement ||
            (relinquished && (pauseLocked || heroReplaced)));
}
