#if WITH_SSMP
using System;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace SilkConnect.Progress;

internal sealed partial class QuestProgress
{
    private static readonly FieldInfo QuestInstance = AccessTools.Field(typeof(QuestManager), "instance");
    private static readonly FieldInfo AcceptedSequence = AccessTools.Field(typeof(QuestManager), "spawnedQuestAcceptedSequence");
    private readonly Room.RoomClient room;
    private readonly WishWatch wishWatch = new();
    private bool journalUnavailable, traceUnavailable;

    // Observe the native methods without replacing the UI callbacks or changing input.
    private static void BeforeWishPrompt(FullQuestBase __3) => active?.TraceWish(__3, WishStep.Prompt);

    private static void BeforeBeginQuest(FullQuestBase __instance)
    {
        EnterQuestCallback();
        active?.TraceWish(__instance, WishStep.Begin);
    }

    private void TraceWish(FullQuestBase quest, WishStep step)
    {
        try
        {
            if (traceUnavailable || !room.IsConnected || quest == null || !QuestCatalog.TryGetByName(quest.name, out var source) ||
                source.Kind != QuestKind.Wish || source.Id == ProgressId.None || GameManager._instance is not { } gm ||
                gm.profileID <= 0 || !wishWatch.Enter(source.Id, room.CurrentVisit, gm.profileID, step, Time.unscaledTime)) return;
            WriteWish(step, source.Id, gm.profileID, $"accepted={quest.IsAccepted} completed={quest.IsCompleted}");
        }
        catch (Exception ex) { StopTracing(ex); }
    }

    internal void SampleWish(int visit, int slot, bool sharing)
    {
        var id = wishWatch.Id;
        if (id == ProgressId.None) return;
        try
        {
            var hero = HeroController.UnsafeInstance;
            var gm = GameManager._instance;
            bool canInput = hero != null && hero.CanInput();
            var manager = QuestInstance?.GetValue(null) as QuestManager;
            var sequence = manager != null ? AcceptedSequence?.GetValue(manager) as GameObject : null;
            bool acceptUI = sequence != null && sequence.activeInHierarchy;
            bool ready = canInput && !hero!.controlReqlinquished && !hero.IsInputBlocked() && !acceptUI && !IsInteractiveBusy();
            var step = wishWatch.Sample(visit, slot, ready, Time.unscaledTime);
            if (step == WishStep.None) return;
            string detail = $"stage={wishWatch.Stage} seconds={Time.unscaledTime - wishWatch.Started:F1} sharing={sharing}";
            if (step == WishStep.Waiting)
            {
                var box = DialogueInstance?.GetValue(null) as DialogueBox;
                detail += $" state={gm?.GameState} paused={gm?.isPaused} canInput={canInput} locked={hero?.controlReqlinquished}" +
                    $" blocked={hero?.IsInputBlocked()} dialogue={box != null && DialogueRunning?.GetValue(box) is true}" +
                    $" boxOpen={box != null && DialogueBoxOpen?.GetValue(box) is true} choice={HasPendingWishChoice()}" +
                    $" acceptUI={acceptUI} callbackDepth={callbackDepth}";
            }
            WriteWish(step, id, slot, detail);
        }
        catch (Exception ex) { StopTracing(ex); }
    }

    private void StopTracing(Exception error)
    {
        wishWatch.Clear();
        traceUnavailable = true;
        try { log($"[progress] wish.traceUnavailable reason={error.GetType().Name}"); }
        catch (Exception) { /* Never let a failing log sink interrupt native quest callbacks. */ }
    }

    private void WriteWish(WishStep step, ProgressId id, int slot, string detail)
    {
        room.TryGetLocalParticipant(out var player, out _);
        string message = $"[progress] wish.{step} id={id} scene={room.LocalSceneName} visit={room.CurrentVisit} slot={slot} player={player} " +
            $"roomCompleted={isRoomCompleted(id)} queued={queue.Contains(slot, id)} {detail}";
        log(message);
        if (journalUnavailable) return;
        try
        {
            WishJournal.Append(Paths.BepInExRootPath, $"{TestRuntime.LogPrefix()} game={Application.version} build={typeof(QuestProgress).Module.ModuleVersionId} {message}");
        }
        catch (Exception ex)
        {
            journalUnavailable = true;
            log($"[progress] wish.journalUnavailable reason={ex.GetType().Name}");
        }
    }
}
#endif
