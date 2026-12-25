using System;

namespace SilkConnect.Rescue;

public enum VoluntarySpectateDisplayMode : byte
{
    None = 0,
    TransitioningToTarget = 1,
    Observing = 2,
    ObservingTargetDown = 3,
    ReturningToRespawn = 4
}

public enum PromptActionKind : byte
{
    None = 0,
    AbandonToBench = 1,
    AbandonToSpectate = 2,
    ExitSpectateToBench = 3,
    SwitchSpectateTarget = 4,
    ExitVoluntarySpectate = 5
}

public enum PromptBindingStyle : byte
{
    None = 0,
    CustomKey = 1,
    NativeHold = 2,
    NativeTap = 3
}

public readonly struct PromptActionSpec : IEquatable<PromptActionSpec>
{
    public readonly PromptActionKind Kind;
    public readonly PromptBindingStyle BindingStyle;
    public readonly string PromptVerb;
    public readonly string ActionLabel;
    public readonly string CustomKeyName;
    public readonly int NativeButtonId;

    public PromptActionSpec(
        PromptActionKind kind,
        PromptBindingStyle bindingStyle,
        string promptVerb,
        string actionLabel,
        string customKeyName = "",
        int nativeButtonId = -1)
    {
        Kind = kind;
        BindingStyle = bindingStyle;
        PromptVerb = promptVerb ?? "";
        ActionLabel = actionLabel ?? "";
        CustomKeyName = customKeyName ?? "";
        NativeButtonId = nativeButtonId;
    }

    public bool IsActive => Kind != PromptActionKind.None && BindingStyle != PromptBindingStyle.None;

    public bool Equals(PromptActionSpec other) =>
        Kind == other.Kind &&
        BindingStyle == other.BindingStyle &&
        NativeButtonId == other.NativeButtonId &&
        string.Equals(PromptVerb, other.PromptVerb, StringComparison.Ordinal) &&
        string.Equals(ActionLabel, other.ActionLabel, StringComparison.Ordinal) &&
        string.Equals(CustomKeyName, other.CustomKeyName, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is PromptActionSpec other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Kind, BindingStyle, PromptVerb, ActionLabel, CustomKeyName, NativeButtonId);
}

public readonly struct CocoonPromptSnapshot
{
    public readonly bool Connected;
    public readonly bool Playable;
    public readonly bool Paused;
    public readonly bool Down;
    public readonly bool Spectating;
    public readonly bool RescueAvailable;
    public readonly int RescueLimit;
    public readonly int RescuesUsed;
    public readonly bool SpectateAfterExhaustion;
    public readonly int SameSceneLivingTeammateCount;
    public readonly string WatchedTeammateName;
    public readonly bool GiveUpRequested;
    public readonly bool Returning;
    public readonly bool Resetting;
    public readonly bool ChangingScene;
    public readonly VoluntarySpectateDisplayMode VoluntarySpectateMode;
    public readonly string VoluntaryTargetName;
    public readonly string VoluntaryReturnSceneLabel;
    public readonly bool UsingController;
    public readonly string AbandonKeyName;

    public CocoonPromptSnapshot(
        bool connected,
        bool playable,
        bool paused,
        bool down,
        bool spectating,
        bool rescueAvailable,
        int rescueLimit,
        int rescuesUsed,
        bool spectateAfterExhaustion,
        int sameSceneLivingTeammateCount,
        string watchedTeammateName,
        bool giveUpRequested,
        bool returning,
        bool resetting,
        bool changingScene,
        VoluntarySpectateDisplayMode voluntarySpectateMode,
        string voluntaryTargetName,
        string voluntaryReturnSceneLabel,
        bool usingController,
        string abandonKeyName)
    {
        Connected = connected;
        Playable = playable;
        Paused = paused;
        Down = down;
        Spectating = spectating;
        RescueAvailable = rescueAvailable;
        RescueLimit = rescueLimit;
        RescuesUsed = rescuesUsed;
        SpectateAfterExhaustion = spectateAfterExhaustion;
        SameSceneLivingTeammateCount = sameSceneLivingTeammateCount;
        WatchedTeammateName = watchedTeammateName ?? "";
        GiveUpRequested = giveUpRequested;
        Returning = returning;
        Resetting = resetting;
        ChangingScene = changingScene;
        VoluntarySpectateMode = voluntarySpectateMode;
        VoluntaryTargetName = voluntaryTargetName ?? "";
        VoluntaryReturnSceneLabel = voluntaryReturnSceneLabel ?? "";
        UsingController = usingController;
        AbandonKeyName = string.IsNullOrWhiteSpace(abandonKeyName) ? "F6" : abandonKeyName.Trim();
    }
}

public readonly struct CocoonPromptPlan : IEquatable<CocoonPromptPlan>
{
    public static readonly CocoonPromptPlan Hidden = new(false, "", default, default);

    public readonly bool Visible;
    public readonly string StatusLine;
    public readonly PromptActionSpec Primary;
    public readonly PromptActionSpec Secondary;

    public CocoonPromptPlan(bool visible, string statusLine, PromptActionSpec primary, PromptActionSpec secondary)
    {
        Visible = visible;
        StatusLine = statusLine ?? "";
        Primary = primary;
        Secondary = secondary;
    }

    public bool HasAnyAction => Primary.IsActive || Secondary.IsActive;

    public bool Equals(CocoonPromptPlan other) =>
        Visible == other.Visible &&
        string.Equals(StatusLine, other.StatusLine, StringComparison.Ordinal) &&
        Primary.Equals(other.Primary) &&
        Secondary.Equals(other.Secondary);

    public override bool Equals(object? obj) => obj is CocoonPromptPlan other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Visible, StatusLine, Primary, Secondary);
}

public static class CocoonPromptRules
{
    // GlobalEnums.HeroActionButton enum integer values verified against Silksong Assembly-CSharp.dll:
    // CAST = 4 (Bind / Focus — intuitive hold action on gamepad while cocooned/spectating)
    // RIGHT = 14 (Next teammate while death-spectating)
    public const int NativeHoldAbandonButtonId = 4;
    public const int NativeSwitchTargetButtonId = 14;
    public const float ControllerHoldThresholdSeconds = 0.65f;

    public static CocoonPromptPlan Evaluate(
        in CocoonPromptSnapshot snap,
        Func<string, string>? translate = null,
        Func<string, object[], string>? format = null)
    {
        string T(string s) => translate != null ? translate(s) : s;
        string Tf(string s, params object[] args) => format != null ? format(s, args) : string.Format(s, args);

        if (!snap.Connected || !snap.Playable || snap.Paused)
            return CocoonPromptPlan.Hidden;

        // 1. Rescue / Cocoon / Death-Spectate states take top priority.
        if (snap.Down)
        {
            // During active transitions or pending give-up/wipe, hide interactive key prompts cleanly.
            if (snap.GiveUpRequested || snap.Returning || snap.Resetting || snap.ChangingScene)
                return CocoonPromptPlan.Hidden;

            bool useController = snap.UsingController;
            string abandonKey = snap.AbandonKeyName;

            PromptActionSpec MakeAbandonAction(PromptActionKind kind, string label) =>
                useController
                    ? new PromptActionSpec(kind, PromptBindingStyle.NativeHold, T("长按"), label, "", NativeHoldAbandonButtonId)
                    : new PromptActionSpec(kind, PromptBindingStyle.CustomKey, T("按"), label, abandonKey, -1);

            PromptActionSpec MakeSwitchAction() =>
                new(PromptActionKind.SwitchSpectateTarget, PromptBindingStyle.NativeTap, T("按"), T("切换队友"), "", NativeSwitchTargetButtonId);

            if (snap.Spectating)
            {
                string status;
                if (!snap.RescueAvailable)
                {
                    status = !string.IsNullOrWhiteSpace(snap.WatchedTeammateName)
                        ? Tf("观战：{0} · 队友坐椅可复活", snap.WatchedTeammateName)
                        : T("救援已耗尽 · 队友坐椅可复活");
                }
                else
                {
                    status = !string.IsNullOrWhiteSpace(snap.WatchedTeammateName)
                        ? Tf("正在观战：{0}", snap.WatchedTeammateName)
                        : T("正在观战");
                }

                var primary = MakeAbandonAction(PromptActionKind.ExitSpectateToBench, T("返回复活点"));
                var secondary = snap.SameSceneLivingTeammateCount >= 2 ? MakeSwitchAction() : default;
                return new CocoonPromptPlan(true, status, primary, secondary);
            }

            // Cocooned and awaiting rescue.
            if (snap.RescueAvailable)
            {
                string status;
                if (snap.RescueLimit > 0)
                {
                    int remaining = Math.Max(0, snap.RescueLimit - snap.RescuesUsed);
                    status = Tf("等待救援（{0}/{1}）", remaining, snap.RescueLimit);
                }
                else
                {
                    status = T("等待救援");
                }

                bool canAbandonToSpectate = snap.SpectateAfterExhaustion && snap.SameSceneLivingTeammateCount > 0;
                var primary = canAbandonToSpectate
                    ? MakeAbandonAction(PromptActionKind.AbandonToSpectate, T("转入观战"))
                    : MakeAbandonAction(PromptActionKind.AbandonToBench, T("放弃"));
                return new CocoonPromptPlan(true, status, primary, default);
            }

            return CocoonPromptPlan.Hidden;
        }

        // 2. Voluntary /watch spectating states.
        switch (snap.VoluntarySpectateMode)
        {
            case VoluntarySpectateDisplayMode.TransitioningToTarget:
            {
                string status = Tf("正在前往观战目标：{0}…", snap.VoluntaryTargetName);
                var cancelAction = snap.UsingController
                    ? new PromptActionSpec(PromptActionKind.ExitVoluntarySpectate, PromptBindingStyle.NativeHold, T("长按"), T("取消"), "", NativeHoldAbandonButtonId)
                    : new PromptActionSpec(PromptActionKind.ExitVoluntarySpectate, PromptBindingStyle.CustomKey, T("按"), T("取消"), snap.AbandonKeyName, -1);
                return new CocoonPromptPlan(true, status, cancelAction, default);
            }
            case VoluntarySpectateDisplayMode.ReturningToRespawn:
            {
                string status = string.IsNullOrWhiteSpace(snap.VoluntaryReturnSceneLabel)
                    ? T("正在退出观战，返回最后重生点…")
                    : Tf("正在退出观战，返回最后重生点（{0}）…", snap.VoluntaryReturnSceneLabel);
                return new CocoonPromptPlan(true, status, default, default);
            }
            case VoluntarySpectateDisplayMode.Observing:
            case VoluntarySpectateDisplayMode.ObservingTargetDown:
            {
                string status = snap.VoluntarySpectateMode == VoluntarySpectateDisplayMode.ObservingTargetDown
                    ? Tf("正在观战：{0} [倒地]", snap.VoluntaryTargetName)
                    : Tf("正在观战：{0}", snap.VoluntaryTargetName);
                var exitAction = snap.UsingController
                    ? new PromptActionSpec(PromptActionKind.ExitVoluntarySpectate, PromptBindingStyle.NativeHold, T("长按"), T("退出观战"), "", NativeHoldAbandonButtonId)
                    : new PromptActionSpec(PromptActionKind.ExitVoluntarySpectate, PromptBindingStyle.CustomKey, T("按"), T("退出观战"), snap.AbandonKeyName, -1);
                return new CocoonPromptPlan(true, status, exitAction, default);
            }
            default:
                return CocoonPromptPlan.Hidden;
        }
    }

    public static float ComputeHoldProgress(float elapsedSeconds, float thresholdSeconds = ControllerHoldThresholdSeconds)
    {
        if (thresholdSeconds <= 0f) return elapsedSeconds > 0f ? 1f : 0f;
        if (elapsedSeconds <= 0f) return 0f;
        if (elapsedSeconds >= thresholdSeconds) return 1f;
        return elapsedSeconds / thresholdSeconds;
    }

    public static bool ShouldCompleteHold(float elapsedSeconds, float thresholdSeconds = ControllerHoldThresholdSeconds) =>
        elapsedSeconds >= Math.Max(0.05f, thresholdSeconds);

    /// <summary>
    /// Maps a Unity <c>KeyCode</c> name (e.g. "F6", "Alpha1", "Mouse0", "LeftShift") to the key
    /// string accepted by Silksong's native <c>UIButtonSkins.GetButtonSkinFor(string)</c>.
    /// </summary>
    public static string ToUiButtonSkinKeyName(string? unityKeyCodeName)
    {
        if (string.IsNullOrWhiteSpace(unityKeyCodeName)) return "F6";
        string k = unityKeyCodeName!.Trim();
        if (k.Length == 6 && k.StartsWith("Alpha", StringComparison.Ordinal) && char.IsDigit(k[5]))
            return k.Substring(5, 1);
        if (k.Length == 7 && k.StartsWith("Keypad", StringComparison.Ordinal) && char.IsDigit(k[6]))
            return "Pad" + k.Substring(6, 1);

        return k switch
        {
            "Mouse0" => "LeftButton",
            "Mouse1" => "RightButton",
            "Mouse2" => "MiddleButton",
            "KeypadEnter" => "Return",
            "BackQuote" => "Backquote",
            "Backslash" => "Backslash",
            "Semicolon" => "Semicolon",
            "Quote" => "Quote",
            "Comma" => "Comma",
            "Period" => "Period",
            "Slash" => "Slash",
            "Minus" => "Minus",
            "Equals" => "Equals",
            "CapsLock" => "CapsLock",
            "PageUp" => "PageUp",
            "PageDown" => "PageDown",
            "UpArrow" => "UpArrow",
            "DownArrow" => "DownArrow",
            "LeftArrow" => "LeftArrow",
            "RightArrow" => "RightArrow",
            _ => k
        };
    }
}
