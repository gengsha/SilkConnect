#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace SilkConnect.Room;

internal static class ChatComposition
{
    private const string PatchId = "org.silkconnect.chat-ime";
    private static readonly Guid SupportedSsmp = new("fe22fb50-e31d-4908-b219-74ddb9b086d0");
    private static Keyboard? keyboard;
    private static int compositionLength;
    private static int lastCompositionFrame = -2;
    private static bool probeEnter;
    private static bool probeEnterAtCommit;

    internal static bool Patched { get; private set; }
    internal static int EventCount { get; private set; }
    internal static int EventLength => compositionLength;
    internal static string? ProbeDecision { get; private set; }
    internal static bool Active => compositionLength != 0 || !string.IsNullOrEmpty(Input.compositionString);

    internal static void Install(Assembly assembly, Action<string> warn)
    {
        if (Patched) return;
        var inputType = assembly.GetType("SSMP.Ui.Component.ChatInputComponent");
        // SSMP 0.3.1 registers this compiler-generated callback with its update loop.
        // Replace its single Enter read, leaving SSMP's focus, text, and send code intact.
        var callback = inputType == null ? null : AccessTools.DeclaredMethod(inputType, "<.ctor>b__4_0");
        if (assembly.ManifestModule.ModuleVersionId != SupportedSsmp || callback == null)
        {
            warn("SSMP chat IME guard requires the verified SSMP 0.3.1 build.");
            return;
        }
        try
        {
            new Harmony(PatchId).Patch(callback,
                transpiler: new HarmonyMethod(typeof(ChatComposition), nameof(ReplaceEnterRead)));
            Patched = true;
        }
        catch (Exception error)
        {
            warn($"SSMP chat IME guard could not be installed: {error}");
        }
    }

    private static IEnumerable<CodeInstruction> ReplaceEnterRead(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToArray();
        var original = AccessTools.Method(typeof(Input), nameof(Input.GetKeyDown), new[] { typeof(KeyCode) });
        var reads = code.Where(instruction => instruction.Calls(original)).ToArray();
        if (reads.Length != 1) throw new InvalidOperationException("Expected one SSMP chat key read.");
        reads[0].opcode = OpCodes.Call;
        reads[0].operand = AccessTools.DeclaredMethod(typeof(ChatComposition), nameof(ReadEnter));
        return code;
    }

    private static bool ReadEnter(KeyCode key)
    {
        bool probe = probeEnter;
        probeEnter = false;
        if (!probe && !Input.GetKeyDown(key)) return false;
        // Enter can commit the composition and clear the string in the same frame.
        bool blocked = Active || Time.frameCount <= lastCompositionFrame + 1;
        if (probe) ProbeDecision = blocked ? "blocked" : "allowed";
        return !blocked;
    }

    internal static void Observe()
    {
        BindKeyboard(Keyboard.current);
        if (Active) lastCompositionFrame = Time.frameCount;
    }

    internal static void Reset()
    {
        compositionLength = 0;
        lastCompositionFrame = -2;
        probeEnterAtCommit = false;
        probeEnter = false;
    }

    private static void BindKeyboard(Keyboard? current)
    {
        if (ReferenceEquals(keyboard, current)) return;
        if (keyboard != null) keyboard.onIMECompositionChange -= OnComposition;
        keyboard = current;
        compositionLength = 0;
        if (keyboard != null) keyboard.onIMECompositionChange += OnComposition;
    }

    private static void OnComposition(IMECompositionString value)
    {
        if (compositionLength != 0 || value.Count != 0) lastCompositionFrame = Time.frameCount;
        compositionLength = value.Count;
        EventCount++;
        if (probeEnterAtCommit && value.Count == 0)
        {
            probeEnterAtCommit = false;
            QueueProbeEnter();
        }
    }

    // Called only from the isolated, silent room-test command handler.
    internal static void QueueProbeComposition(string text, bool enterAtCommit = false)
    {
        var device = Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
        BindKeyboard(device);
        probeEnterAtCommit = enterAtCommit;
        if (enterAtCommit) ProbeDecision = null;
        var inputEvent = IMECompositionEvent.Create(device.deviceId, text, -1);
        InputSystem.QueueEvent(ref inputEvent);
    }

    internal static void QueueProbeEnter()
    {
        ProbeDecision = null;
        probeEnter = true;
    }
}
#endif
