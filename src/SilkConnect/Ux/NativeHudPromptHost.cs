#if WITH_SSMP
// Native Silksong HUD prompt & event notice host for Rescue (cocoon / death-spectate) and
// Voluntary Spectate (/watch).
//
// 1. Key Action Prompt Bar: clones Silksong's live ControlReminderSingle + ActionButtonIcon +
//    UIButtonSkins + native TMProOld HUD font/material, mounted directly under GameCameras.hudCamera
//    (outside HudCanvas slide-out / NestedFadeGroup dimming so prompts remain crystal-clear even
//    while the native HUD hides during death/cocoon states).
// 2. Explanatory / Cross-Scene Event Banner: persistent DontDestroyOnLoad UGUI Canvas styled with
//    Silksong's void-black gradient, warm-ivory silk hairlines, and native serif typography; attaches
//    to hudCamera in gameplay and switches to ScreenSpaceOverlay across scene transitions.

using System;
using System.Globalization;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using InControl;
using SilkConnect.Rescue;
using TMProOld;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SilkConnect.Ux;

internal sealed class NativeHudPromptHost
{

    private static readonly FieldInfo? CrSingleTemplateField = AccessTools.Field(typeof(ControlReminder), "singleTemplate");
    private static readonly FieldInfo? CrLayoutGroupField = AccessTools.Field(typeof(ControlReminder), "layoutGroup");
    private static readonly FieldInfo? CrDoubleParentField = AccessTools.Field(typeof(ControlReminder), "doubleParent");
    private static readonly FieldInfo? CrCurrentRemindersField = AccessTools.Field(typeof(ControlReminder), "currentReminders");

    private static readonly FieldInfo? SingleActionIconField = AccessTools.Field(typeof(ControlReminderSingle), "actionIcon");
    private static readonly FieldInfo? SinglePromptTextField = AccessTools.Field(typeof(ControlReminderSingle), "actionPromptText");
    private static readonly FieldInfo? SingleActionTextField = AccessTools.Field(typeof(ControlReminderSingle), "actionText");

    private static readonly FieldInfo? IconSrField = AccessTools.Field(typeof(ActionButtonIconBase), "sr");
    private static readonly FieldInfo? IconLabelField = AccessTools.Field(typeof(ActionButtonIconBase), "label");
    private static readonly FieldInfo? IconTextContainerField = AccessTools.Field(typeof(ActionButtonIconBase), "textContainer");
    private static readonly FieldInfo? IconOnUpdateField = AccessTools.Field(typeof(ActionButtonIconBase), "OnIconUpdate");
    private static readonly FieldInfo? IconBlnkWField = AccessTools.Field(typeof(ActionButtonIconBase), "blnkWidth");
    private static readonly FieldInfo? IconBlnkHField = AccessTools.Field(typeof(ActionButtonIconBase), "blnkHeight");
    private static readonly FieldInfo? IconBlnkMinField = AccessTools.Field(typeof(ActionButtonIconBase), "blnkFontMin");
    private static readonly FieldInfo? IconBlnkMaxField = AccessTools.Field(typeof(ActionButtonIconBase), "blnkFontMax");
    private static readonly FieldInfo? IconSqrWField = AccessTools.Field(typeof(ActionButtonIconBase), "sqrWidth");
    private static readonly FieldInfo? IconSqrHField = AccessTools.Field(typeof(ActionButtonIconBase), "sqrHeight");
    private static readonly FieldInfo? IconSqrMinField = AccessTools.Field(typeof(ActionButtonIconBase), "sqrFontMin");
    private static readonly FieldInfo? IconSqrMaxField = AccessTools.Field(typeof(ActionButtonIconBase), "sqrFontMax");
    private static readonly FieldInfo? IconWideWField = AccessTools.Field(typeof(ActionButtonIconBase), "wideWidth");
    private static readonly FieldInfo? IconWideHField = AccessTools.Field(typeof(ActionButtonIconBase), "wideHeight");
    private static readonly FieldInfo? IconWideMinField = AccessTools.Field(typeof(ActionButtonIconBase), "wideFontMin");
    private static readonly FieldInfo? IconWideMaxField = AccessTools.Field(typeof(ActionButtonIconBase), "wideFontMax");
    private static readonly MethodInfo? GetButtonSkinForStringMethod =
        AccessTools.Method(typeof(UIButtonSkins), "GetButtonSkinFor", new[] { typeof(string) });
    private static readonly Type? NestedFadeBaseType = AccessTools.TypeByName("TeamCherry.NestedFadeGroup.NestedFadeGroupBase");

    private static NativeHudPromptHost? shared;
    internal static NativeHudPromptHost Shared => shared ??= new NativeHudPromptHost();

    // Native ControlReminder-derived HUD prompt (direct child of GameCameras.hudCamera)
    private ControlReminder? sourceReminder;
    private GameObject? controlRoot;
    private LayoutGroup? controlLayoutGroup;
    private ControlReminderSingle? primaryRow;
    private ControlReminderSingle? secondaryRow;
    private TMP_Text? statusTmp;
    private SpriteRenderer? scrimRenderer;
    private Sprite? scrimSprite;
    private Texture2D? scrimTex;
    private Vector3 controlBaseLocalPos;
    private bool nativeControlReady;
    private float controlAlpha;
    private float nextControlBuildTry;
    private CocoonPromptPlan currentPlan = CocoonPromptPlan.Hidden;
    private string currentHoldVerbOverride = "";
    private bool appliedOnce;
    private TMP_FontAsset? cachedCjkHudFont;

    // Persistent UGUI Overlay Canvas (DontDestroyOnLoad) for cross-scene event banner + fallback prompt
    private GameObject? overlayRoot;
    private Canvas? overlayCanvas;
    private CanvasGroup? eventGroup;
    private RectTransform? eventPanelRect;
    private Text? eventText;
    private string eventMessage = "";
    private float eventUntil;
    private float eventAlpha;

    // Fallback UGUI prompt card (used ONLY if ControlReminder is unavailable)
    private CanvasGroup? fallbackPromptGroup;
    private Text? fallbackStatusText;
    private Text? fallbackActionsText;
    private float fallbackAlpha;

    // Telemetry for RoomTest inspection
    internal int EventBannersShown { get; private set; }
    internal bool UsingNativeControl => nativeControlReady && controlRoot != null;
    internal bool IsPromptVisible => currentPlan.Visible && (controlAlpha > 0.01f || fallbackAlpha > 0.01f);
    internal string LastEventMessage => eventMessage;

    private NativeHudPromptHost() { }

    internal static bool IsControllerActive()
    {
        try
        {
            var ih = InputHandler.Instance;
            return ih != null && ih.lastActiveController == BindingSourceType.DeviceBindingSource;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsNativeButtonHeld(int heroActionButtonId)
    {
        try
        {
            var ih = InputHandler.Instance;
            if (ih == null) return false;
            var action = ih.ActionButtonToPlayerAction((HeroActionButton)heroActionButtonId);
            return action != null && action.IsPressed;
        }
        catch
        {
            return false;
        }
    }

    internal static bool WasNativeButtonPressed(int heroActionButtonId)
    {
        try
        {
            var ih = InputHandler.Instance;
            if (ih == null) return false;
            var action = ih.ActionButtonToPlayerAction((HeroActionButton)heroActionButtonId);
            return action != null && action.WasPressed;
        }
        catch
        {
            return false;
        }
    }

    internal void UpdatePrompt(in CocoonPromptPlan plan, float holdProgress = 0f)
    {
        string holdOverride = "";
        if (plan.Visible && plan.Primary.BindingStyle == PromptBindingStyle.NativeHold && holdProgress > 0.02f)
        {
            int pct = Mathf.Clamp(Mathf.RoundToInt(holdProgress * 100f), 1, 100);
            holdOverride = $"{plan.Primary.PromptVerb} {pct}%";
        }

        bool changed = !appliedOnce || !currentPlan.Equals(plan) ||
                       !string.Equals(currentHoldVerbOverride, holdOverride, StringComparison.Ordinal);
        currentPlan = plan;
        currentHoldVerbOverride = holdOverride;

        EnsureNativeControlClone();
        EnsureOverlayCanvas();
        SyncOverlayCanvasCamera();

        if (UsingNativeControl)
        {
            if (changed)
            {
                ApplyPlanToNativeControl(in currentPlan, currentHoldVerbOverride);
                appliedOnce = true;
            }
            UpdateNativeControlFadeAndPosition();
            SetFallbackAlpha(0f);
        }
        else
        {
            if (changed)
            {
                ApplyPlanToFallback(in currentPlan, currentHoldVerbOverride);
                appliedOnce = true;
            }
            float target = currentPlan.Visible ? 1f : 0f;
            fallbackAlpha = Mathf.MoveTowards(fallbackAlpha, target, Time.unscaledDeltaTime * 5.5f);
            SetFallbackAlpha(fallbackAlpha);
        }

        TickEventBanner();
    }

    internal void HidePromptImmediate()
    {
        currentPlan = CocoonPromptPlan.Hidden;
        currentHoldVerbOverride = "";
        controlAlpha = 0f;
        fallbackAlpha = 0f;
        if (controlRoot != null)
        {
            ApplyAlphaToControlTree(0f);
            if (controlRoot.activeSelf) controlRoot.SetActive(false);
        }
        SetFallbackAlpha(0f);
    }

    internal void ShowEventNotice(string text, float durationSeconds = 5.0f)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        EnsureOverlayCanvas();
        SyncOverlayCanvasCamera();
        eventMessage = text.Trim();
        eventUntil = Time.unscaledTime + Mathf.Clamp(durationSeconds, 1.5f, 12f);
        EventBannersShown++;
        if (eventText != null)
        {
            ApplyOverlayFont(eventText, isTitle: false);
            eventText.text = eventMessage;
            ResizeEventBannerToText();
        }
    }

    internal void ClearEventNotice()
    {
        eventUntil = 0f;
        eventMessage = "";
    }

    internal string DescribeState()
    {
        string primary = currentPlan.Primary.IsActive
            ? $"{currentPlan.Primary.Kind}:{currentPlan.Primary.BindingStyle}:{(currentPlan.Primary.BindingStyle == PromptBindingStyle.CustomKey ? currentPlan.Primary.CustomKeyName : ((HeroActionButton)currentPlan.Primary.NativeButtonId).ToString())}:{currentPlan.Primary.PromptVerb}+{currentPlan.Primary.ActionLabel}"
            : "none";
        string secondary = currentPlan.Secondary.IsActive
            ? $"{currentPlan.Secondary.Kind}:{currentPlan.Secondary.BindingStyle}:{((HeroActionButton)currentPlan.Secondary.NativeButtonId)}:{currentPlan.Secondary.PromptVerb}+{currentPlan.Secondary.ActionLabel}"
            : "none";

        string iconSpriteName = "none";
        string tmpColorInfo = "none";
        if (primaryRow != null)
        {
            if (SingleActionIconField?.GetValue(primaryRow) is ActionButtonIcon ic)
            {
                var sr = IconSrField?.GetValue(ic) as SpriteRenderer ?? ic.GetComponent<SpriteRenderer>();
                if (sr != null && sr.sprite != null) iconSpriteName = sr.sprite.name;
            }
            if (SingleActionTextField?.GetValue(primaryRow) is TMP_Text at)
                tmpColorInfo = $"rgba({at.color.r:F2},{at.color.g:F2},{at.color.b:F2},{at.color.a:F2})/{at.font?.name ?? "null"}";
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "nativeControl={0} visible={1} alpha={2:F2} controller={3} icon=\"{4}\" tmp=\"{5}\" status=\"{6}\" primary=\"{7}\" secondary=\"{8}\" bannerActive={9} banner=\"{10}\" banners={11}",
            UsingNativeControl,
            currentPlan.Visible,
            UsingNativeControl ? controlAlpha : fallbackAlpha,
            IsControllerActive(),
            iconSpriteName,
            tmpColorInfo,
            currentPlan.StatusLine.Replace("\"", "'"),
            primary.Replace("\"", "'"),
            secondary.Replace("\"", "'"),
            eventAlpha > 0.01f,
            eventMessage.Replace("\"", "'"),
            EventBannersShown);
    }

    // ---- Native ControlReminder Cloning & Rendering (Direct HudCamera Child) ----

    private void EnsureNativeControlClone()
    {
        if (controlRoot != null && nativeControlReady && sourceReminder != null)
            return;

        if (Time.unscaledTime < nextControlBuildTry)
            return;
        nextControlBuildTry = Time.unscaledTime + 1.0f;

        try
        {
            var cameras = GameCameras.SilentInstance;
            var hudCam = cameras != null ? cameras.hudCamera : null;
            if (hudCam == null) return;

            var orig = Object.FindFirstObjectByType<ControlReminder>();
            if (orig == null) return;
            var origTemplate = CrSingleTemplateField?.GetValue(orig) as ControlReminderSingle;
            var origLayout = CrLayoutGroupField?.GetValue(orig) as LayoutGroup;
            if (origTemplate == null || origLayout == null) return;

            if (controlRoot != null) Object.Destroy(controlRoot);

            // Create an independent container directly under HudCamera (immune to HudCanvas slide-out
            // and parent NestedFadeGroup dimming when Hornet dies or enters a cocoon).
            var rootGo = new GameObject("SilkConnectControlPrompt");
            // Strip fade groups before Awake can register children that are pruned below.
            rootGo.SetActive(false);
            rootGo.layer = orig.gameObject.layer;
            rootGo.transform.SetParent(hudCam.transform, false);

            // Compute a crisp bottom-center anchor directly in HudCamera local space.
            float orthoHalfH = hudCam.orthographic ? hudCam.orthographicSize : 7.5f;
            float baseZ = orig.transform.position.z - hudCam.transform.position.z;
            if (baseZ <= 0.1f || baseZ > 25f) baseZ = 10f;
            controlBaseLocalPos = new Vector3(0f, -orthoHalfH + 1.65f, baseZ);
            rootGo.transform.localPosition = controlBaseLocalPos;
            rootGo.transform.localRotation = Quaternion.identity;
            rootGo.transform.localScale = Vector3.one;

            // Clone ONLY the layout container from ControlReminder (without the ControlReminder MonoBehaviour).
            var layoutClone = Object.Instantiate(origLayout.gameObject, rootGo.transform);
            layoutClone.name = "KeyRowLayout";
            if (layoutClone.GetComponent<ControlReminder>() is { } strayCr)
                Object.DestroyImmediate(strayCr);

            // Remove doubleParent / stray singles from the layout clone.
            var origDoubleName = (CrDoubleParentField?.GetValue(orig) as GameObject)?.name;
            var clonedTemplate = layoutClone.GetComponentInChildren<ControlReminderSingle>(true);
            if (clonedTemplate == null)
            {
                Object.Destroy(rootGo);
                return;
            }

            var rowParent = clonedTemplate.transform.parent;
            for (int i = rowParent.childCount - 1; i >= 0; i--)
            {
                var child = rowParent.GetChild(i);
                if (child == clonedTemplate.transform) continue;
                if (child.GetComponent<ControlReminderSingle>() != null ||
                    (!string.IsNullOrEmpty(origDoubleName) && child.name == origDoubleName))
                {
                    Object.DestroyImmediate(child.gameObject);
                }
            }

            // Center the cloned layout container cleanly at (0, -0.32, 0) in rootGo.
            layoutClone.transform.localPosition = new Vector3(0f, -0.32f, 0f);
            layoutClone.transform.localRotation = Quaternion.identity;
            Vector3 origLossy = origLayout.transform.lossyScale;
            Vector3 hudLossy = hudCam.transform.lossyScale;
            layoutClone.transform.localScale = new Vector3(
                hudLossy.x != 0f ? origLossy.x / hudLossy.x : 1f,
                hudLossy.y != 0f ? origLossy.y / hudLossy.y : 1f,
                1f);

            var layoutComp = layoutClone.GetComponent<LayoutGroup>();
            if (layoutComp != null)
            {
                layoutComp.childAlignment = TextAnchor.MiddleCenter;
                if (layoutComp is HorizontalLayoutGroup hlg) hlg.spacing = Mathf.Max(hlg.spacing, 0.85f);
            }
            if (layoutClone.GetComponent<RectTransform>() is { } layoutRt)
            {
                layoutRt.anchorMin = new Vector2(0.5f, 0.5f);
                layoutRt.anchorMax = new Vector2(0.5f, 0.5f);
                layoutRt.pivot = new Vector2(0.5f, 0.5f);
                layoutRt.anchoredPosition = new Vector2(0f, -0.32f);
            }

            // Strip ALL NestedFadeGroup components so stale alpha=0 caches or parent groups never dim our UI.
            StripNestedFadeGroups(layoutClone);
            clonedTemplate.gameObject.SetActive(false);

            // Spawn 2 reusable native ControlReminderSingle rows.
            primaryRow = Object.Instantiate(clonedTemplate, rowParent);
            primaryRow.name = "PrimaryPrompt";
            StripNestedFadeGroups(primaryRow.gameObject);
            primaryRow.gameObject.SetActive(false);

            secondaryRow = Object.Instantiate(clonedTemplate, rowParent);
            secondaryRow.name = "SecondaryPrompt";
            StripNestedFadeGroups(secondaryRow.gameObject);
            secondaryRow.gameObject.SetActive(false);

            // Build centered native TMP status subtitle strictly ABOVE the keycap row (outside LayoutGroup!).
            statusTmp = BuildStatusTmpFromTemplate(clonedTemplate, rootGo.transform, layoutClone.transform.localScale);

            // Build subtle dark vignette scrim behind status + keycap row so ivory text & keycap pop over bright biomes.
            scrimRenderer = BuildBackdropScrim(rootGo.transform, orig.gameObject.layer);

            sourceReminder = orig;
            controlRoot = rootGo;
            controlLayoutGroup = layoutComp;
            nativeControlReady = true;
            appliedOnce = false;
            controlAlpha = 0f;

            ApplyAlphaToControlTree(0f);
            controlRoot.SetActive(false);
        }
        catch
        {
            nativeControlReady = false;
        }
    }

    private static void StripNestedFadeGroups(GameObject root)
    {
        if (NestedFadeBaseType == null) return;
        foreach (var comp in root.GetComponentsInChildren(NestedFadeBaseType, true))
        {
            if (comp != null) Object.DestroyImmediate(comp);
        }
    }

    private TMP_Text? BuildStatusTmpFromTemplate(ControlReminderSingle template, Transform root, Vector3 inheritedScale)
    {
        var sampleText = SingleActionTextField?.GetValue(template) as TMP_Text;
        if (sampleText == null) return null;

        var statusGo = Object.Instantiate(sampleText.gameObject, root);
        statusGo.name = "SilkConnectPromptStatus";
        StripNestedFadeGroups(statusGo);

        if (statusGo.GetComponent<LayoutElement>() is { } le) Object.DestroyImmediate(le);
        if (statusGo.GetComponent<ContentSizeFitter>() is { } csf) Object.DestroyImmediate(csf);

        var tmp = statusGo.GetComponent<TMP_Text>();
        if (tmp == null)
        {
            Object.Destroy(statusGo);
            return null;
        }

        statusGo.transform.localPosition = new Vector3(0f, 1.32f, 0f);
        statusGo.transform.localRotation = Quaternion.identity;
        statusGo.transform.localScale = new Vector3(
            Mathf.Abs(inheritedScale.x) * 0.86f,
            Mathf.Abs(inheritedScale.y) * 0.86f,
            1f);

        if (statusGo.GetComponent<RectTransform>() is { } rt)
        {
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, 1.32f);
            rt.sizeDelta = new Vector2(26f, 1.5f);
        }

        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableWordWrapping = false;
        tmp.color = new Color(0.97f, 0.92f, 0.83f, 1f);
        tmp.text = "";
        statusGo.SetActive(false);
        return tmp;
    }

    private SpriteRenderer BuildBackdropScrim(Transform root, int layer)
    {
        if (scrimSprite == null)
        {
            const int w = 256;
            const int h = 64;
            scrimTex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float ny = (y + 0.5f) / h * 2f - 1f; // -1..1
                float vy = Mathf.Clamp01(1f - ny * ny);
                vy = Mathf.Pow(vy, 0.65f);
                for (int x = 0; x < w; x++)
                {
                    float nx = (x + 0.5f) / w * 2f - 1f; // -1..1
                    float vx = Mathf.Clamp01(1f - Mathf.Pow(Mathf.Abs(nx), 2.4f));
                    byte a = (byte)Mathf.RoundToInt(vx * vy * 195f);
                    pixels[y * w + x] = new Color32(8, 7, 11, a);
                }
            }
            scrimTex.SetPixels32(pixels);
            scrimTex.Apply(false, true);
            scrimSprite = Sprite.Create(scrimTex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 16f);
        }

        var go = new GameObject("SilkConnectPromptScrim");
        go.layer = layer;
        go.transform.SetParent(root, false);
        go.transform.localPosition = new Vector3(0f, 0.42f, 0.2f);
        go.transform.localScale = new Vector3(1.22f, 0.92f, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = scrimSprite;
        sr.color = new Color(1f, 1f, 1f, 0f);
        sr.sortingOrder = -5;
        return sr;
    }

    private void ApplyPlanToNativeControl(in CocoonPromptPlan plan, string holdVerbOverride)
    {
        if (!UsingNativeControl || controlRoot == null || controlLayoutGroup == null) return;
        if (!plan.Visible) return;

        if (!controlRoot.activeSelf) controlRoot.SetActive(true);

        if (statusTmp != null)
        {
            bool hasStatus = !string.IsNullOrWhiteSpace(plan.StatusLine);
            statusTmp.gameObject.SetActive(hasStatus);
            if (hasStatus)
            {
                ApplyNativeHudTmpText(statusTmp, plan.StatusLine);
                float statusY = plan.HasAnyAction ? 1.32f : 0.15f;
                statusTmp.transform.localPosition = new Vector3(0f, statusY, 0f);
                if (statusTmp.GetComponent<RectTransform>() is { } rt)
                    rt.anchoredPosition = new Vector2(0f, statusY);
            }
        }

        ConfigureSingleRow(primaryRow, in plan.Primary, holdVerbOverride);
        ConfigureSingleRow(secondaryRow, in plan.Secondary, "");

        if (primaryRow != null && primaryRow.gameObject.activeSelf) ForceRebuildRowLayouts(primaryRow);
        if (secondaryRow != null && secondaryRow.gameObject.activeSelf) ForceRebuildRowLayouts(secondaryRow);
        Extensions.ForceUpdateLayoutNoCanvas(controlLayoutGroup);

        // Size scrim gently to match single vs dual action width.
        if (scrimRenderer != null)
        {
            float sx = plan.Secondary.IsActive ? 1.60f : 1.24f;
            float sy = plan.HasAnyAction ? 0.94f : 0.48f;
            float scrimY = plan.HasAnyAction ? 0.42f : 0.12f;
            scrimRenderer.transform.localPosition = new Vector3(0f, scrimY, 0.2f);
            scrimRenderer.transform.localScale = new Vector3(sx, sy, 1f);
        }

        // Re-apply current alpha cleanly so newly activated TMP/SpriteRenderer components have bright white RGB.
        ApplyAlphaToControlTree(controlAlpha);
    }

    private static void ForceRebuildRowLayouts(ControlReminderSingle row)
    {
        foreach (var lg in row.GetComponentsInChildren<LayoutGroup>(true))
        {
            if (lg != null && lg.gameObject.activeInHierarchy)
                Extensions.ForceUpdateLayoutNoCanvas(lg);
        }
    }

    private void ConfigureSingleRow(ControlReminderSingle? row, in PromptActionSpec spec, string verbOverride)
    {
        if (row == null) return;
        if (!spec.IsActive)
        {
            if (row.gameObject.activeSelf) row.gameObject.SetActive(false);
            return;
        }

        if (!row.gameObject.activeSelf) row.gameObject.SetActive(true);

        var promptTmp = SinglePromptTextField?.GetValue(row) as TMP_Text;
        var actionTmp = SingleActionTextField?.GetValue(row) as TMP_Text;
        var actionIcon = SingleActionIconField?.GetValue(row) as ActionButtonIcon;

        string verb = !string.IsNullOrEmpty(verbOverride) ? verbOverride : spec.PromptVerb;
        if (promptTmp != null)
        {
            ApplyNativeHudTmpText(promptTmp, verb);
            promptTmp.gameObject.SetActive(!string.IsNullOrEmpty(verb));
            promptTmp.color = !string.IsNullOrEmpty(verbOverride)
                ? new Color(1.0f, 0.82f, 0.56f, controlAlpha)
                : new Color(1f, 1f, 1f, controlAlpha);
        }

        if (actionTmp != null)
        {
            ApplyNativeHudTmpText(actionTmp, spec.ActionLabel);
            actionTmp.color = new Color(1f, 1f, 1f, controlAlpha);
        }

        if (actionIcon != null)
        {
            if (spec.BindingStyle == PromptBindingStyle.CustomKey)
            {
                ApplyCustomKeyToActionButtonIcon(actionIcon, spec.CustomKeyName);
            }
            else if (spec.NativeButtonId >= 0)
            {
                if (!actionIcon.enabled) actionIcon.enabled = true;
                actionIcon.SetAction((HeroActionButton)spec.NativeButtonId);
            }
        }
    }

    private void ApplyCustomKeyToActionButtonIcon(ActionButtonIcon actionIcon, string keyName)
    {
        if (actionIcon.enabled) actionIcon.enabled = false;

        var sr = IconSrField?.GetValue(actionIcon) as SpriteRenderer ?? actionIcon.GetComponent<SpriteRenderer>();
        var label = IconLabelField?.GetValue(actionIcon) as TextMeshPro;
        var container = IconTextContainerField?.GetValue(actionIcon) as TextContainer;
        var uibs = UIManager.instance != null ? UIManager.instance.uiButtonSkins : null;

        string skinKey = CocoonPromptRules.ToUiButtonSkinKeyName(keyName);
        ButtonSkin? skin = uibs != null && GetButtonSkinForStringMethod != null
            ? GetButtonSkinForStringMethod.Invoke(uibs, new object[] { skinKey }) as ButtonSkin
            : null;

        if (skin != null)
        {
            if (sr != null)
            {
                sr.sprite = skin.sprite;
                sr.color = new Color(1f, 1f, 1f, controlAlpha);
            }
            ApplyIconMetrics(actionIcon, container, label, skin.skinType);
            if (label != null)
            {
                string sym = string.IsNullOrEmpty(skin.symbol) ? skinKey : skin.symbol;
                label.text = sym;
                label.color = new Color(1f, 1f, 1f, controlAlpha);
            }
        }
        else if (label != null)
        {
            label.text = skinKey;
            label.color = new Color(1f, 1f, 1f, controlAlpha);
        }

        if (IconOnUpdateField?.GetValue(actionIcon) is ActionButtonIconBase.IconUpdateEvent updateEv)
            updateEv.Invoke();
    }

    private static void ApplyIconMetrics(ActionButtonIcon icon, TextContainer? container, TextMeshPro? label, ButtonSkinType skinType)
    {
        float Read(FieldInfo? f, float fallback) => f?.GetValue(icon) is float v && v > 0f ? v : fallback;

        if (container != null)
        {
            switch (skinType)
            {
                case ButtonSkinType.BLANK:
                    container.width = Read(IconBlnkWField, container.width);
                    container.height = Read(IconBlnkHField, container.height);
                    break;
                case ButtonSkinType.SQUARE:
                    container.width = Read(IconSqrWField, container.width);
                    container.height = Read(IconSqrHField, container.height);
                    break;
                case ButtonSkinType.WIDE:
                    container.width = Read(IconWideWField, container.width);
                    container.height = Read(IconWideHField, container.height);
                    break;
            }
        }

        if (label != null)
        {
            switch (skinType)
            {
                case ButtonSkinType.BLANK:
                    label.fontSizeMin = Read(IconBlnkMinField, label.fontSizeMin);
                    label.fontSizeMax = Read(IconBlnkMaxField, label.fontSizeMax);
                    break;
                case ButtonSkinType.SQUARE:
                    label.fontSizeMin = Read(IconSqrMinField, label.fontSizeMin);
                    label.fontSizeMax = Read(IconSqrMaxField, label.fontSizeMax);
                    break;
                case ButtonSkinType.WIDE:
                    label.fontSizeMin = Read(IconWideMinField, label.fontSizeMin);
                    label.fontSizeMax = Read(IconWideMaxField, label.fontSizeMax);
                    label.enableAutoSizing = true;
                    break;
            }
        }
    }

    private void ApplyNativeHudTmpText(TMP_Text tmp, string text)
    {
        // Preserve ControlReminder's authentic HUD TMP_FontAsset + SDF material. Only switch to another
        // native Silksong CJK TMP_FontAsset if the active font genuinely lacks a glyph (e.g. EN game + ZH override).
        if (tmp.font != null && !string.IsNullOrEmpty(text) && !FontCoversText(tmp.font, text))
        {
            var cjk = ResolveNativeCjkHudFont();
            if (cjk != null && cjk != tmp.font) tmp.font = cjk;
        }
        tmp.text = text;
    }

    private static bool FontCoversText(TMP_FontAsset font, string text)
    {
        var dict = font.characterDictionary;
        if (dict == null) return true;
        for (int i = 0; i < text.Length; i++)
        {
            int ch = text[i];
            if (ch < 128) continue;
            if (dict.ContainsKey(ch)) continue;
            bool inFallback = false;
            if (font.fallbackFontAssets != null)
            {
                for (int f = 0; f < font.fallbackFontAssets.Count; f++)
                {
                    if (font.fallbackFontAssets[f]?.characterDictionary?.ContainsKey(ch) == true)
                    {
                        inFallback = true;
                        break;
                    }
                }
            }
            if (!inFallback) return false;
        }
        return true;
    }

    private TMP_FontAsset? ResolveNativeCjkHudFont()
    {
        if (cachedCjkHudFont != null) return cachedCjkHudFont;
        try
        {
            foreach (var font in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (font == null || font.characterDictionary == null || font.material == null) continue;
                if (font.name.IndexOf("SilkConnect", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (font.characterDictionary.ContainsKey('茧') || font.characterDictionary.ContainsKey('观') ||
                    font.name.IndexOf("chinese", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    font.name.IndexOf("CJK", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    cachedCjkHudFont = font;
                    return font;
                }
            }
        }
        catch { }
        return null;
    }

    private void UpdateNativeControlFadeAndPosition()
    {
        if (!UsingNativeControl || controlRoot == null) return;

        bool nativeReminderActive = IsNativeControlReminderActive();
        float targetY = controlBaseLocalPos.y + (nativeReminderActive ? 2.2f : 0f);
        var pos = controlRoot.transform.localPosition;
        if (Mathf.Abs(pos.y - targetY) > 0.01f)
            controlRoot.transform.localPosition = new Vector3(controlBaseLocalPos.x, targetY, controlBaseLocalPos.z);

        float targetAlpha = currentPlan.Visible ? 1f : 0f;
        float speed = currentPlan.Visible ? 5.0f : 6.5f;
        controlAlpha = Mathf.MoveTowards(controlAlpha, targetAlpha, Time.unscaledDeltaTime * speed);

        if (controlAlpha <= 0.005f && !currentPlan.Visible)
        {
            controlAlpha = 0f;
            ApplyAlphaToControlTree(0f);
            if (controlRoot.activeSelf) controlRoot.SetActive(false);
        }
        else
        {
            if (!controlRoot.activeSelf) controlRoot.SetActive(true);
            ApplyAlphaToControlTree(controlAlpha);
        }
    }

    private void ApplyAlphaToControlTree(float alpha)
    {
        if (controlRoot == null) return;

        if (scrimRenderer != null)
            scrimRenderer.color = new Color(1f, 1f, 1f, alpha);

        if (statusTmp != null)
            statusTmp.color = new Color(0.97f, 0.92f, 0.83f, alpha);

        ApplyRowColors(primaryRow, alpha, !string.IsNullOrEmpty(currentHoldVerbOverride));
        ApplyRowColors(secondaryRow, alpha, holdActive: false);
    }

    private static void ApplyRowColors(ControlReminderSingle? row, float alpha, bool holdActive)
    {
        if (row == null || !row.gameObject.activeSelf) return;

        if (SinglePromptTextField?.GetValue(row) is TMP_Text promptTmp)
        {
            promptTmp.color = holdActive
                ? new Color(1.0f, 0.82f, 0.56f, alpha)
                : new Color(0.94f, 0.91f, 0.86f, alpha);
        }
        if (SingleActionTextField?.GetValue(row) is TMP_Text actionTmp)
        {
            actionTmp.color = new Color(1f, 1f, 1f, alpha);
        }
        if (SingleActionIconField?.GetValue(row) is ActionButtonIcon icon)
        {
            var sr = IconSrField?.GetValue(icon) as SpriteRenderer ?? icon.GetComponent<SpriteRenderer>();
            if (sr != null) sr.color = new Color(1f, 1f, 1f, alpha);
            if (IconLabelField?.GetValue(icon) is TMP_Text keyLabel)
                keyLabel.color = new Color(1f, 1f, 1f, alpha);
        }
    }

    private bool IsNativeControlReminderActive()
    {
        if (sourceReminder == null) return false;
        if (CrCurrentRemindersField?.GetValue(sourceReminder) is System.Collections.ICollection list)
            return list.Count > 0;
        return false;
    }

    // ---- Persistent Native-Styled UGUI Event Banner & Fallback Prompt ----

    private void EnsureOverlayCanvas()
    {
        if (overlayRoot != null) return;

        SilksongUiTheme.RefreshNativeAssets();

        overlayRoot = new GameObject("SilkConnectNativeHudOverlay");
        Object.DontDestroyOnLoad(overlayRoot);

        overlayCanvas = overlayRoot.AddComponent<Canvas>();
        overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        overlayCanvas.sortingOrder = 120;

        var scaler = overlayRoot.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        BuildEventBanner(overlayRoot.transform);
        BuildFallbackPrompt(overlayRoot.transform);
    }

    private void SyncOverlayCanvasCamera()
    {
        if (overlayCanvas == null) return;
        var cameras = GameCameras.SilentInstance;
        var hudCam = cameras != null ? cameras.hudCamera : null;
        var gm = GameManager.UnsafeInstance;
        bool useHudCam = hudCam != null && hudCam.isActiveAndEnabled &&
                         gm != null && gm.GameState == GameState.PLAYING && !gm.IsInSceneTransition;
        if (useHudCam && hudCam != null)
        {
            if (overlayCanvas.renderMode != RenderMode.ScreenSpaceCamera || overlayCanvas.worldCamera != hudCam)
            {
                overlayCanvas.renderMode = RenderMode.ScreenSpaceCamera;
                overlayCanvas.worldCamera = hudCam;
                overlayCanvas.planeDistance = 5f;
                overlayCanvas.sortingOrder = 120;
                SetLayerRecursive(overlayRoot!, hudCam.gameObject.layer != 0 ? hudCam.gameObject.layer : 5);
            }
        }
        else if (overlayCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
        {
            overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            overlayCanvas.worldCamera = null;
            overlayCanvas.sortingOrder = 120;
        }
    }

    private static void SetLayerRecursive(GameObject go, int layer)
    {
        go.layer = layer;
        var t = go.transform;
        for (int i = 0; i < t.childCount; i++) SetLayerRecursive(t.GetChild(i).gameObject, layer);
    }

    private void BuildEventBanner(Transform parent)
    {
        var panelGo = new GameObject("EventBanner", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
        panelGo.transform.SetParent(parent, false);

        eventPanelRect = panelGo.GetComponent<RectTransform>();
        eventPanelRect.anchorMin = new Vector2(0.5f, 1f);
        eventPanelRect.anchorMax = new Vector2(0.5f, 1f);
        eventPanelRect.pivot = new Vector2(0.5f, 1f);
        eventPanelRect.anchoredPosition = new Vector2(0f, -54f);
        eventPanelRect.sizeDelta = new Vector2(760f, 62f);

        eventGroup = panelGo.GetComponent<CanvasGroup>();
        eventGroup.alpha = 0f;
        eventGroup.blocksRaycasts = false;
        eventGroup.interactable = false;

        var bg = panelGo.GetComponent<Image>();
        bg.color = new Color(0.05f, 0.04f, 0.06f, 0.84f);
        bg.raycastTarget = false;

        CreateHairline(panelGo.transform, "TopLine", top: true);
        CreateHairline(panelGo.transform, "BottomLine", top: false);

        var textGo = new GameObject("MessageText", typeof(RectTransform), typeof(Text), typeof(Shadow));
        textGo.transform.SetParent(panelGo.transform, false);
        var textRt = textGo.GetComponent<RectTransform>();
        textRt.anchorMin = Vector2.zero;
        textRt.anchorMax = Vector2.one;
        textRt.offsetMin = new Vector2(28f, 8f);
        textRt.offsetMax = new Vector2(-28f, -8f);

        eventText = textGo.GetComponent<Text>();
        eventText.alignment = TextAnchor.MiddleCenter;
        eventText.fontSize = 26;
        eventText.color = new Color(0.97f, 0.93f, 0.86f, 1f);
        eventText.horizontalOverflow = HorizontalWrapMode.Wrap;
        eventText.verticalOverflow = VerticalWrapMode.Overflow;
        eventText.raycastTarget = false;
        ApplyOverlayFont(eventText, isTitle: false);

        var shadow = textGo.GetComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
        shadow.effectDistance = new Vector2(1.5f, -1.5f);

        panelGo.SetActive(false);
    }

    private void BuildFallbackPrompt(Transform parent)
    {
        var panelGo = new GameObject("FallbackPrompt", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
        panelGo.transform.SetParent(parent, false);

        var rt = panelGo.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0f);
        rt.anchorMax = new Vector2(0.5f, 0f);
        rt.pivot = new Vector2(0.5f, 0f);
        rt.anchoredPosition = new Vector2(0f, 52f);
        rt.sizeDelta = new Vector2(780f, 96f);

        fallbackPromptGroup = panelGo.GetComponent<CanvasGroup>();
        fallbackPromptGroup.alpha = 0f;
        fallbackPromptGroup.blocksRaycasts = false;
        fallbackPromptGroup.interactable = false;

        var bg = panelGo.GetComponent<Image>();
        bg.color = new Color(0.05f, 0.04f, 0.06f, 0.82f);
        bg.raycastTarget = false;

        CreateHairline(panelGo.transform, "TopLine", top: true);
        CreateHairline(panelGo.transform, "BottomLine", top: false);

        var statusGo = new GameObject("StatusText", typeof(RectTransform), typeof(Text), typeof(Shadow));
        statusGo.transform.SetParent(panelGo.transform, false);
        var statusRt = statusGo.GetComponent<RectTransform>();
        statusRt.anchorMin = new Vector2(0f, 0.5f);
        statusRt.anchorMax = new Vector2(1f, 1f);
        statusRt.offsetMin = new Vector2(20f, 2f);
        statusRt.offsetMax = new Vector2(-20f, -8f);
        fallbackStatusText = statusGo.GetComponent<Text>();
        fallbackStatusText.alignment = TextAnchor.MiddleCenter;
        fallbackStatusText.fontSize = 23;
        fallbackStatusText.color = new Color(0.95f, 0.90f, 0.82f, 0.96f);
        fallbackStatusText.raycastTarget = false;
        ApplyOverlayFont(fallbackStatusText, isTitle: false);

        var actionsGo = new GameObject("ActionsText", typeof(RectTransform), typeof(Text), typeof(Shadow));
        actionsGo.transform.SetParent(panelGo.transform, false);
        var actionsRt = actionsGo.GetComponent<RectTransform>();
        actionsRt.anchorMin = new Vector2(0f, 0f);
        actionsRt.anchorMax = new Vector2(1f, 0.5f);
        actionsRt.offsetMin = new Vector2(20f, 8f);
        actionsRt.offsetMax = new Vector2(-20f, -2f);
        fallbackActionsText = actionsGo.GetComponent<Text>();
        fallbackActionsText.alignment = TextAnchor.MiddleCenter;
        fallbackActionsText.fontSize = 25;
        fallbackActionsText.fontStyle = FontStyle.Bold;
        fallbackActionsText.color = Color.white;
        fallbackActionsText.raycastTarget = false;
        ApplyOverlayFont(fallbackActionsText, isTitle: true);

        panelGo.SetActive(false);
    }

    private static Image CreateHairline(Transform parent, string name, bool top)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.06f, top ? 1f : 0f);
        rt.anchorMax = new Vector2(0.94f, top ? 1f : 0f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = Vector2.zero;
        rt.sizeDelta = new Vector2(0f, 2f);
        var img = go.GetComponent<Image>();
        img.color = new Color(0.86f, 0.74f, 0.62f, 0.58f);
        img.raycastTarget = false;
        return img;
    }

    private void ApplyPlanToFallback(in CocoonPromptPlan plan, string holdVerbOverride)
    {
        if (fallbackStatusText == null || fallbackActionsText == null) return;
        ApplyOverlayFont(fallbackStatusText, isTitle: false);
        ApplyOverlayFont(fallbackActionsText, isTitle: true);
        fallbackStatusText.text = plan.StatusLine;

        string FormatItem(in PromptActionSpec spec, string verbOverride)
        {
            if (!spec.IsActive) return "";
            string verb = !string.IsNullOrEmpty(verbOverride) ? verbOverride : spec.PromptVerb;
            string key = spec.BindingStyle == PromptBindingStyle.CustomKey
                ? spec.CustomKeyName
                : ((HeroActionButton)spec.NativeButtonId).ToString();
            return $"{verb} [{key}] {spec.ActionLabel}".Trim();
        }

        string p = FormatItem(in plan.Primary, holdVerbOverride);
        string s = FormatItem(in plan.Secondary, "");
        fallbackActionsText.text = !string.IsNullOrEmpty(p) && !string.IsNullOrEmpty(s)
            ? $"{p}    ·    {s}"
            : (!string.IsNullOrEmpty(p) ? p : s);
    }

    private void SetFallbackAlpha(float alpha)
    {
        if (fallbackPromptGroup == null) return;
        fallbackPromptGroup.alpha = alpha;
        bool active = alpha > 0.005f;
        if (fallbackPromptGroup.gameObject.activeSelf != active)
            fallbackPromptGroup.gameObject.SetActive(active);
    }

    private void TickEventBanner()
    {
        if (eventGroup == null) return;
        bool paused = GameManager.UnsafeInstance?.isPaused == true;
        bool wantVisible = !paused && !string.IsNullOrEmpty(eventMessage) && Time.unscaledTime < eventUntil;
        float target = wantVisible ? 1f : 0f;
        float speed = wantVisible ? 6.5f : 3.2f;
        eventAlpha = Mathf.MoveTowards(eventAlpha, target, Time.unscaledDeltaTime * speed);

        if (eventAlpha <= 0.005f && !wantVisible)
        {
            eventAlpha = 0f;
            eventGroup.alpha = 0f;
            if (eventGroup.gameObject.activeSelf) eventGroup.gameObject.SetActive(false);
            if (Time.unscaledTime >= eventUntil) eventMessage = "";
        }
        else
        {
            if (!eventGroup.gameObject.activeSelf) eventGroup.gameObject.SetActive(true);
            eventGroup.alpha = eventAlpha;
        }
    }

    private void ResizeEventBannerToText()
    {
        if (eventPanelRect == null || eventText == null) return;
        float preferredW = Mathf.Clamp(eventText.preferredWidth + 88f, 440f, 1180f);
        float preferredH = eventText.preferredWidth > 1080f ? 92f : 62f;
        eventPanelRect.sizeDelta = new Vector2(preferredW, preferredH);
    }

    private static void ApplyOverlayFont(Text label, bool isTitle)
    {
        var font = UxPlugin.Instance?.ResolveUiFont(isTitle);
        if (font != null)
        {
            label.font = font;
            return;
        }
        if (label.font == null)
        {
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ??
                         Resources.GetBuiltinResource<Font>("Arial.ttf");
        }
    }

    internal void Dispose()
    {
        HidePromptImmediate();
        if (controlRoot != null) Object.Destroy(controlRoot);
        if (overlayRoot != null) Object.Destroy(overlayRoot);
        if (scrimSprite != null) Object.Destroy(scrimSprite);
        if (scrimTex != null) Object.Destroy(scrimTex);
        controlRoot = null;
        overlayRoot = null;
        overlayCanvas = null;
        scrimSprite = null;
        scrimTex = null;
        nativeControlReady = false;
        sourceReminder = null;
    }
}
#endif
