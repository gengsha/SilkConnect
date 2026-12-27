namespace SilkConnect.Room;

internal static class CutsceneVisibilityRules
{
    // A blocked input alone can mean inventory, stun, chat or a menu, not a cinematic.
    // Native tool animations (e.g. Linecaster fishing) temporarily swap Hero_Hornet's
    // MeshRenderer to Tool Effects/Tool Hornet while relinquishing movement control;
    // that renderer swap is gameplay, not a cutscene replacing Hornet.
    internal static bool ShouldHide(bool unavailable, bool authoredSequence, bool cutscene,
        bool scriptedMovement, bool relinquished, bool pauseLocked, bool heroReplaced,
        bool usingToolActor = false) =>
        !unavailable && (authoredSequence || cutscene || scriptedMovement ||
            (relinquished && (pauseLocked || (heroReplaced && !usingToolActor))));
}
