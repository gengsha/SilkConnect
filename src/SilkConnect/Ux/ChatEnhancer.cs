#if WITH_SSMP
// Runtime SSMP 0.3.1 chat enhancer: Up/Down history, inline / ghost hint, and Tab completion.
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd):
// src/HKMP/Ui/Component/ChatInputComponent.cs & ChatKeyboardField.cs.
// Upstream HKMP portions retain LGPL-2.1-or-later; HollowConnect extensions retain GPL-3.0-only.
// Deliberately does NOT patch ChatInputComponent.<.ctor>b__4_0 so SilkConnect.Room.ChatComposition
// IME transpiler remains completely untouched.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SilkConnect.Room;
using SSMP.Api.Client;
using SSMP.Api.Command.Client;
using UnityEngine;
using UnityEngine.UI;

namespace SilkConnect.Ux;

internal sealed class ChatEnhancer
{
    private const string PatchId = "org.silkconnect.ux.chat";
    private const float CompletionRefreshInterval = 0.25f;

    private static ChatEnhancer? active;

    private readonly Func<bool> isEnabled;
    private readonly Action<string> log;
    private readonly ChatHistoryState history = new();
    private readonly ChatTabCycler cycler = new();

    private Harmony? harmony;
    private IClientApi? api;
    private object? chatBox;
    private InputField? inputField;
    private Text? inputText;
    private ChatEnhancerBehaviour? driver;
    private bool hooked;
    private bool installed;

    internal bool IsAttached => inputField != null && driver != null;
    internal int HistoryCount => history.Count;
    internal string CurrentInput => inputField != null ? inputField.text : "";
    internal string CurrentGhost => driver != null ? driver.CurrentGhost : "";

    internal ChatEnhancer(Func<bool> isEnabled, Action<string> log)
    {
        this.isEnabled = isEnabled;
        this.log = log;
    }

    internal void Install(Assembly ssmpAssembly)
    {
        if (installed) return;
        installed = true;
        active = this;
        try
        {
            var chatBoxType = ssmpAssembly.GetType("SSMP.Ui.Chat.ChatBox");
            if (chatBoxType == null)
            {
                log("[ux] chat.installSkipped reason=missing-ChatBox");
                return;
            }
            harmony = new Harmony(PatchId);
            PatchIfFound(chatBoxType, "CreateChatInput", postfix: nameof(AfterCreateChatInput));
            PatchIfFound(chatBoxType, "OnChatSubmit", prefix: nameof(BeforeChatSubmit));
            PatchIfFound(chatBoxType, "ShowChatInput", postfix: nameof(AfterShowChatInput));
            PatchIfFound(chatBoxType, "HideChatInput", postfix: nameof(AfterHideChatInput));
            hooked = true;
            log("[ux] chat.hooksInstalled");
        }
        catch (Exception ex)
        {
            log($"[ux] chat.installFailed error={ex.GetType().Name}: {ex.Message}");
        }
    }

    internal void BindApi(IClientApi clientApi)
    {
        api = clientApi;
        TryAttachFromApi();
    }

    internal void Tick()
    {
        if (inputField == null && api != null) TryAttachFromApi();
    }

    internal void Dispose()
    {
        if (driver != null)
        {
            UnityEngine.Object.Destroy(driver);
            driver = null;
        }
        harmony?.UnpatchSelf();
        harmony = null;
        if (ReferenceEquals(active, this)) active = null;
    }

    // Isolated room-test helpers (invoked only under --silkconnect-room-test via /scux).
    internal void ProbeSetInput(string text)
    {
        TryAttachFromApi();
        if (inputField == null) return;
        cycler.Clear();
        inputField.text = text;
        inputField.caretPosition = text.Length;
        inputField.selectionAnchorPosition = text.Length;
        inputField.selectionFocusPosition = text.Length;
        inputField.ForceLabelUpdate();
        driver?.ForceRefreshPreview(forceVisible: true);
    }

    internal bool ProbeUp()
    {
        TryAttachFromApi();
        if (inputField == null) return false;
        if (!history.TryStepUp(inputField.text, out var next)) return false;
        ApplyText(next);
        driver?.ForceRefreshPreview(forceVisible: true);
        return true;
    }

    internal bool ProbeDown()
    {
        TryAttachFromApi();
        if (inputField == null) return false;
        if (!history.TryStepDown(out var next)) return false;
        ApplyText(next);
        driver?.ForceRefreshPreview(forceVisible: true);
        return true;
    }

    internal bool ProbeTab()
    {
        TryAttachFromApi();
        if (inputField == null) return false;
        bool ok = TryAcceptCompletion();
        driver?.ForceRefreshPreview(forceVisible: true);
        return ok;
    }

    internal void ProbeRecordSubmit(string text)
    {
        history.RecordSubmit(text);
        cycler.Clear();
    }

    private void PatchIfFound(Type type, string methodName, string? prefix = null, string? postfix = null)
    {
        var method = AccessTools.DeclaredMethod(type, methodName);
        if (method == null || harmony == null) return;
        harmony.Patch(
            method,
            prefix: prefix != null ? new HarmonyMethod(typeof(ChatEnhancer), prefix) : null,
            postfix: postfix != null ? new HarmonyMethod(typeof(ChatEnhancer), postfix) : null);
    }

    private static void AfterCreateChatInput(object __instance, object __result) =>
        active?.AttachChatInput(__instance, __result);

    private static void BeforeChatSubmit(string __0)
    {
        if (active == null) return;
        active.history.RecordSubmit(__0);
        active.cycler.Clear();
        active.driver?.ClearPreview();
    }

    private static void AfterShowChatInput(object __instance)
    {
        if (active == null) return;
        if (active.inputField == null) active.TryAttachFromChatBox(__instance);
        active.history.ResetNavigation();
        active.cycler.Clear();
        active.driver?.ClearPreview();
    }

    private static void AfterHideChatInput()
    {
        if (active == null) return;
        active.history.ResetNavigation();
        active.cycler.Clear();
        active.driver?.ClearPreview();
    }

    private void TryAttachFromApi()
    {
        if (api == null) return;
        try
        {
            var box = api.UiManager?.ChatBox;
            if (box != null) TryAttachFromChatBox(box);
        }
        catch
        {
            // Ignore until UI is initialized.
        }
    }

    private void TryAttachFromChatBox(object box)
    {
        if (ReferenceEquals(chatBox, box) && inputField != null && driver != null) return;
        var field = AccessTools.Field(box.GetType(), "_chatInput");
        var inputComp = field?.GetValue(box);
        if (inputComp != null) AttachChatInput(box, inputComp);
    }

    private void AttachChatInput(object box, object inputComponent)
    {
        var baseType = inputComponent.GetType().BaseType ?? inputComponent.GetType();
        var fieldInfo = AccessTools.Field(inputComponent.GetType(), "InputField") ?? AccessTools.Field(baseType, "InputField");
        var textInfo = AccessTools.Field(inputComponent.GetType(), "Text") ?? AccessTools.Field(baseType, "Text");
        if (fieldInfo?.GetValue(inputComponent) is not InputField field ||
            textInfo?.GetValue(inputComponent) is not Text text)
            return;

        chatBox = box;
        inputField = field;
        inputText = text;

        // Prevent Tab from inserting a literal tab character while editing.
        field.onValidateInput += (_, _, addedChar) => addedChar == '\t' ? '\0' : addedChar;
        field.onValueChanged.AddListener(_ => OnInputChanged());

        if (driver != null && driver.gameObject != field.gameObject)
        {
            UnityEngine.Object.Destroy(driver);
            driver = null;
        }
        driver ??= field.gameObject.GetComponent<ChatEnhancerBehaviour>() ?? field.gameObject.AddComponent<ChatEnhancerBehaviour>();
        driver.Initialize(this, field, text);
        log($"[ux] chat.attached hooked={hooked}");
    }

    private bool suppressChangeReset;

    private void OnInputChanged()
    {
        if (suppressChangeReset) return;
        cycler.Clear();
        driver?.MarkDirty();
    }

    private void ApplyText(string value)
    {
        if (inputField == null) return;
        suppressChangeReset = true;
        try
        {
            inputField.text = value;
            inputField.caretPosition = value.Length;
            inputField.selectionAnchorPosition = value.Length;
            inputField.selectionFocusPosition = value.Length;
            inputField.ForceLabelUpdate();
        }
        finally
        {
            suppressChangeReset = false;
        }
    }

    internal bool HandleLiveKeys()
    {
        if (!isEnabled() || inputField == null || !inputField.isFocused) return false;
        if (ChatComposition.Active || !string.IsNullOrEmpty(Input.compositionString)) return false;

        bool hasMod = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ||
                      Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                      Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);

        if (!hasMod && Input.GetKeyDown(KeyCode.UpArrow))
        {
            if (history.TryStepUp(inputField.text, out var prev))
            {
                cycler.Clear();
                ApplyText(prev);
                driver?.MarkDirty();
            }
            return true;
        }
        if (!hasMod && Input.GetKeyDown(KeyCode.DownArrow))
        {
            if (history.TryStepDown(out var next))
            {
                cycler.Clear();
                ApplyText(next);
                driver?.MarkDirty();
            }
            return true;
        }
        if (Input.GetKeyDown(KeyCode.Tab))
        {
            TryAcceptCompletion();
            return true;
        }
        return false;
    }

    internal bool CanCompleteCurrent(string text, bool ignoreSelection = false)
    {
        if (inputField == null || string.IsNullOrEmpty(text) || text[0] != '/') return false;
        if (ignoreSelection) return true;
        return inputField.selectionAnchorPosition == text.Length && inputField.selectionFocusPosition == text.Length;
    }

    internal bool TryAcceptCompletion()
    {
        if (inputField == null) return false;
        string text = inputField.text;
        if (!CanCompleteCurrent(text)) return false;
        if (!cycler.TryAdvance(text, ComputeCandidates, out var completed)) return false;
        ApplyText(completed);
        driver?.MarkDirty();
        return true;
    }

    internal IReadOnlyList<string> ComputeCandidates(string prefix)
    {
        int limit = inputField != null && inputField.characterLimit > 0 ? inputField.characterLimit : 255;
        bool connected = api?.NetClient.IsConnected == true;
        CollectCommands(out var triggers, out var aliases);
        var teammates = CollectOnlineTeammates();
        return ChatCompletionEngine.GetCompletions(prefix, connected, triggers, aliases, teammates, limit);
    }

    private void CollectCommands(out List<string> triggers, out List<string> aliases)
    {
        triggers = new List<string> { "/scroom", "/schud", "/tp", "/screscue", "/scsettings", "/scdebug" };
        aliases = new List<string> { "/teleport", "/scmenu", "/sc_debug" };

        if (api?.CommandManager == null) return;
        try
        {
            var mgrType = api.CommandManager.GetType();
            var commandsField = AccessTools.Field(mgrType, "Commands") ??
                                (mgrType.BaseType != null ? AccessTools.Field(mgrType.BaseType, "Commands") : null);
            if (commandsField?.GetValue(api.CommandManager) is IDictionary dict)
            {
                foreach (DictionaryEntry pair in dict)
                {
                    if (pair.Key is not string key || string.IsNullOrWhiteSpace(key)) continue;
                    if (pair.Value is IClientCommand cmd)
                    {
                        if (string.Equals(cmd.Trigger, key, StringComparison.OrdinalIgnoreCase))
                            triggers.Add(key);
                        else
                            aliases.Add(key);
                    }
                    else
                    {
                        triggers.Add(key);
                    }
                }
            }
        }
        catch
        {
            // Fall back cleanly to built-in command catalog.
        }
    }

    private List<string> CollectOnlineTeammates()
    {
        var names = new List<string>();
        if (RoomPlugin.Client is { IsConnected: true } room)
        {
            foreach (var (_, name) in room.OnlineTeammateNames())
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
        }
        if (api?.ClientManager?.Players is { } players)
        {
            foreach (var player in players)
                if (!string.IsNullOrWhiteSpace(player.Username)) names.Add(player.Username);
        }
        return names;
    }

    private sealed class ChatEnhancerBehaviour : MonoBehaviour
    {
        private ChatEnhancer? owner;
        private InputField? field;
        private Text? textComponent;
        private Text? ghost;
        private string? previewInput;
        private bool hasPreview;
        private float nextPreviewRefresh;
        private bool dirty;

        internal string CurrentGhost => ghost != null && ghost.enabled ? ghost.text : "";

        internal void Initialize(ChatEnhancer enhancer, InputField inputField, Text text)
        {
            owner = enhancer;
            field = inputField;
            textComponent = text;
            EnsureGhost(text);
        }

        internal void MarkDirty() => dirty = true;

        internal void ClearPreview()
        {
            previewInput = null;
            hasPreview = false;
            dirty = false;
            if (ghost != null) ghost.enabled = false;
        }

        private void EnsureGhost(Text targetText)
        {
            if (ghost != null) return;
            var obj = new GameObject("SilkConnect Command Completion", typeof(RectTransform));
            obj.transform.SetParent(targetText.transform, false);
            ghost = obj.AddComponent<Text>();
            var rect = ghost.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 0.5f);
            ghost.color = new Color(0.88f, 0.91f, 0.96f, 0.48f);
            ghost.alignment = TextAnchor.MiddleLeft;
            ghost.supportRichText = false;
            ghost.raycastTarget = false;
            ghost.horizontalOverflow = HorizontalWrapMode.Overflow;
            ghost.verticalOverflow = VerticalWrapMode.Overflow;
            ghost.enabled = false;
        }

        private void Update()
        {
            owner?.HandleLiveKeys();
        }

        private void LateUpdate()
        {
            ForceRefreshPreview(forceVisible: false);
        }

        internal void ForceRefreshPreview(bool forceVisible)
        {
            if (owner == null || field == null || textComponent == null || ghost == null) return;
            if (!owner.isEnabled())
            {
                ghost.enabled = false;
                return;
            }
            string input = field.text;
            bool focusedOk = forceVisible || field.isFocused;
            if (!focusedOk || ChatComposition.Active || !string.IsNullOrEmpty(Input.compositionString) ||
                !owner.CanCompleteCurrent(input, ignoreSelection: forceVisible))
            {
                ghost.enabled = false;
                return;
            }
            if (!forceVisible && textComponent.text != input)
            {
                ghost.enabled = false;
                return;
            }

            if (dirty || previewInput != input || Time.unscaledTime >= nextPreviewRefresh)
            {
                dirty = false;
                previewInput = input;
                nextPreviewRefresh = Time.unscaledTime + CompletionRefreshInterval;
                hasPreview = ghost.enabled = false;

                string? first = owner.ComputeCandidates(input).FirstOrDefault();
                string suffix = ChatCompletionEngine.ComputeGhostSuffix(input, first);
                if (suffix.Length == 0) return;

                var rect = textComponent.rectTransform.rect;
                float offset = 0f;
                if (rect.width > 1f && textComponent.pixelsPerUnit > 0f)
                {
                    var settings = textComponent.GetGenerationSettings(rect.size);
                    var generator = textComponent.cachedTextGeneratorForLayout;
                    offset = (generator.GetPreferredWidth(input + "|", settings) -
                              generator.GetPreferredWidth("|", settings)) / textComponent.pixelsPerUnit;
                    float totalWidth = generator.GetPreferredWidth(input + suffix, settings) / textComponent.pixelsPerUnit;
                    if (!forceVisible && (totalWidth > rect.width || offset >= rect.width)) return;
                }

                ghost.font = textComponent.font;
                ghost.fontSize = textComponent.fontSize;
                ghost.fontStyle = textComponent.fontStyle;
                ghost.text = suffix;
                ghost.rectTransform.anchoredPosition = new Vector2(offset, 0f);
                ghost.rectTransform.sizeDelta = new Vector2(Mathf.Max(40f, rect.width - offset), Mathf.Max(20f, rect.height));
                hasPreview = true;
            }

            ghost.enabled = hasPreview;
        }
    }
}
#endif
