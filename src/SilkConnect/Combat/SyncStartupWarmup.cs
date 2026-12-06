#if WITH_SSMP
using System;
using System.Diagnostics;
using UnityEngine;
namespace SilkConnect.Combat;

// Run only during client plugin initialization, before the title screen or playable save.
// Exercise lazy runtime/JIT paths without borrowing a live avatar, save, or scene object.
internal static class SyncStartupWarmup
{
    private static bool attempted;
    internal static void Run(Action<string> log)
    {
        if (attempted) return;
        attempted = true;
        long started = Stopwatch.GetTimestamp();
        GameObject? target = null;
        ReplicaPresentation? presentation = null;
        try
        {
            string sample = new string('x', 2048) + "|丝线|1.25";
            if (PresentationCodec.Expand(PresentationCodec.Compress(sample)) != sample)
                throw new InvalidOperationException("Presentation compression warmup did not round-trip.");
            var animation = new PlayerAnimationState("", 1, 1.25f, 24f, 0, false, false);
            if (!PlayerAnimationState.TryDecode(animation.Encode(), out var decoded) || decoded.Serial != 1)
                throw new InvalidOperationException("Player animation warmup did not round-trip.");
            target = new GameObject("SilkConnect sync startup warmup");
            target.SetActive(false);
            target.AddComponent<Rigidbody2D>().bodyType = RigidbodyType2D.Kinematic;
            target.AddComponent<BoxCollider2D>();
            var animator = target.AddComponent<tk2dSpriteAnimator>();
            PlayerMotion.Warmup(animator);
            presentation = ReplicaPresentation.For(target.transform);
            // Empty clip takes the safe stop path; no animation library or sprite is required.
            presentation.ApplyCompactAnimation(animator, decoded.Clip, decoded.Serial, decoded.Time,
                decoded.Fps, decoded.Wrap, decoded.Playing, decoded.Enabled);
            var checkpoint = NativeFsmCheckpoint.Capture(target.transform);
            string serialized = checkpoint.ToString(Newtonsoft.Json.Formatting.None);
            if (!NativeFsmCheckpoint.Restore(target.transform, serialized, out string checkpointError))
                throw new InvalidOperationException("Native checkpoint warmup failed: " + checkpointError);
            log($"[room] sync startup warmup ready ms={(Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency:F3}");
        }
        catch (Exception error)
        {
            log($"[room] sync startup warmup failed: {error.GetBaseException().Message}");
        }
        finally
        {
            if (presentation != null) presentation.Release();
            if (target != null)
            {
                NativeFsmCheckpoint.Forget(target.transform);
                UnityEngine.Object.Destroy(target);
            }
        }
    }
}
#endif
