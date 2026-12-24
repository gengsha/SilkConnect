#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using SilkConnect.Ux;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SilkConnect.Room;

// Menu-only automation is admitted by DebugWarp only in hidden disposable room-test profiles.
// It uses the production menu callbacks and native EventSystem without starting a network session.
internal static class NativeMenuProbe
{
    private static string? ObjectName(UnityEngine.Object? obj) => obj != null ? obj.name : null;

    internal static JObject Run(string action)
    {
        var ux = UxPlugin.Instance ?? throw new InvalidOperationException("UX plugin is not ready.");
        var ui = UIManager.instance ?? throw new InvalidOperationException("UIManager is not ready.");
        JArray? skinFrames = null;
        switch (action)
        {
            case "status": break;
            case "steam-preview": ux.ProbeSteamBrowser(true); break;
            case "steam-preview-end": ux.ProbeSteamBrowser(false); break;
            case "options-config":
                ui.optionsMenuScreen.GetComponentsInChildren<MenuButton>(true).First(b => b.name == "SilkConnectOptionsButton").OnSubmitPressed.Invoke();
                break;
            case "lan-open": ux.HandleTestProbeCommand(new[] { "/scux", "lan", "open" }); break;
            case "lan-close": ux.HandleTestProbeCommand(new[] { "/scux", "lan", "close" }); break;
            case "settings-open": ux.HandleTestProbeCommand(new[] { "/scux", "settings", "open" }); break;
            case "settings-close": ux.HandleTestProbeCommand(new[] { "/scux", "settings", "close" }); break;
            case "skins-open": ux.SetSkinManagerOpen(true); break;
            case "skins-close": ux.SetSkinManagerOpen(false); break;
            case "host-open": ux.HandleTestProbeCommand(new[] { "/scux", "host-prompt", "open" }); break;
            case "host-cancel": ux.HandleTestProbeCommand(new[] { "/scux", "host-prompt", "cancel" }); break;
            case "options-close": ui.UILeaveOptionsMenu(); break;
            case "options-open":
                EventSystem.current.SetSelectedGameObject(ui.mainMenuButtons.optionsButton.gameObject);
                ExecuteEvents.Execute(ui.mainMenuButtons.optionsButton.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                break;
            case "submit":
            case "cancel":
                var selected = EventSystem.current?.currentSelectedGameObject ?? throw new InvalidOperationException("No selected menu control.");
                if (action == "submit") ExecuteEvents.Execute(selected, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                else ExecuteEvents.Execute(selected, new BaseEventData(EventSystem.current), ExecuteEvents.cancelHandler);
                break;
            default:
                if (action.StartsWith("settings-pointer:"))
                {
                    var scroll = ui.UICanvas.GetComponentsInChildren<NativeSettingsScroll>(false).Single();
                    SettingsPointer(scroll, action.Substring("settings-pointer:".Length));
                }
                else if (action.StartsWith("select:"))
                {
                    var control = ui.UICanvas.GetComponentsInChildren<Selectable>(true).First(s => s.name == action.Substring(7) && s.gameObject.activeInHierarchy);
                    EventSystem.current.SetSelectedGameObject(control.gameObject);
                }
                else if (action.StartsWith("move:"))
                {
                    var direction = (MoveDirection)Enum.Parse(typeof(MoveDirection), action.Substring(5), true);
                    var moveTarget = EventSystem.current.currentSelectedGameObject;
                    ExecuteEvents.Execute(moveTarget, new AxisEventData(EventSystem.current) { moveDir = direction }, ExecuteEvents.moveHandler);
                }
                else if (action.StartsWith("click:"))
                {
                    var host = AccessTools.Field(typeof(UxPlugin), "menuHost").GetValue(ux) as NativeMenuHost;
                    var root = host?.TopScreen?.gameObject ?? ui.UICanvas.gameObject;
                    var control = root.GetComponentsInChildren<Selectable>(false).First(s => s.name == action.Substring(6));
                    var system = EventSystem.current;
                    var pointer = new PointerEventData(system) { button = PointerEventData.InputButton.Left };
                    var hits = new List<RaycastResult>();
                    var graphics = control.GetComponentsInChildren<Graphic>(false);
                    var checks = new List<string>();
                    foreach (var graphic in graphics.OrderByDescending(g => g is Text))
                    {
                        var rect = graphic.rectTransform;
                        var raycaster = graphic.GetComponentInParent<GraphicRaycaster>();
                        pointer.position = RectTransformUtility.WorldToScreenPoint(raycaster?.eventCamera, rect.TransformPoint(rect.rect.center));
                        system.RaycastAll(pointer, hits);
                        var hit = hits.FirstOrDefault();
                        checks.Add($"{graphic.name}:{pointer.position}(raycast={graphic.Raycast(pointer.position, raycaster?.eventCamera)}, culled={graphic.canvasRenderer.cull}, hit={hit.gameObject?.name})");
                        if (hit.gameObject != null && ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit.gameObject) == control.gameObject)
                        { pointer.pointerCurrentRaycast = hit; break; }
                    }
                    if (pointer.pointerCurrentRaycast.gameObject == null)
                        throw new InvalidOperationException($"Pointer missed {control.name}: {string.Join(", ", checks)} groups={string.Join(", ", control.GetComponentsInParent<CanvasGroup>().Select(c => c.name + "=" + c.blocksRaycasts))}.");
                    var module = ui.GetComponentInChildren<InControl.HollowKnightInputModule>(true)
                        ?? system.GetComponent<InControl.HollowKnightInputModule>();
                    if (module == null || !module.isActiveAndEnabled || !module.allowMouseInput ||
                        !Cursor.visible || Cursor.lockState == CursorLockMode.Locked)
                        throw new InvalidOperationException("Native mouse input is disabled for " + control.name);
                    var previousInput = module.inputOverride;
                    var input = module.gameObject.AddComponent<NativeMouseProbeInput>();
                    try
                    {
                        input.Position = pointer.position;
                        module.inputOverride = input;
                        input.Pressed = true;
                        module.Process();
                        input.Pressed = false;
                        module.Process();
                    }
                    finally
                    {
                        module.inputOverride = previousInput;
                        UnityEngine.Object.Destroy(input);
                    }
                }
                else if (action == "skin-frames")
                {
                    var hero = HeroController.instance;
                    var animator = hero.GetComponent<tk2dSpriteAnimator>();
                    var sprite = hero.GetComponent<tk2dSprite>();
                    var renderer = sprite.GetComponent<Renderer>();
                    var clips = animator.Library.clips;
                    int previousId = sprite.spriteId;
                    var previousCollection = sprite.Collection;
                    // Force TK2D to use the same per-sprite material cache as keyword/float effects.
                    var rebuildMaterial = AccessTools.Method(typeof(tk2dSprite), "UpdateMaterial");
                    sprite.EnableKeyword("SILKCONNECT_TEST_MATERIAL_CACHE");
                    skinFrames = new JArray();
                    try
                    {
                        var sampled = new HashSet<Material>();
                        foreach (var clip in clips)
                        {
                            if (clip?.frames == null) continue;
                            foreach (var frame in clip.frames)
                            {
                                if (frame?.spriteCollection is not { } collection || collection == null) continue;
                                var material = collection.inst.spriteDefinitions[frame.spriteId].materialInst;
                                if (material == null || !sampled.Add(material)) continue;
                                animator.SetSprite(collection, frame.spriteId);
                                rebuildMaterial.Invoke(sprite, null);
                                skinFrames.Add(new JObject { ["clip"] = clip.name, ["material"] = material.name,
                                    ["texture"] = renderer.sharedMaterial?.mainTexture?.name });
                            }
                        }
                    }
                    finally
                    {
                        animator.SetSprite(previousCollection, previousId);
                        sprite.DisableKeyword("SILKCONNECT_TEST_MATERIAL_CACHE");
                        rebuildMaterial.Invoke(sprite, null);
                    }
                }
                else if (action.StartsWith("language:")) ux.HandleTestProbeCommand(new[] { "/scux", "settings", "set", "ux.language", action.Substring(9) });
                else throw new ArgumentException("Unknown native menu probe: " + action);
                break;
        }
        var screens = new JArray();
        foreach (var screen in ui.UICanvas.GetComponentsInChildren<MenuScreen>(true).Where(s => s.gameObject.activeInHierarchy))
        {
            var labels = new JArray();
            foreach (var text in screen.GetComponentsInChildren<Text>(true).Where(t => t.gameObject.activeInHierarchy))
            {
                var corners = new Vector3[4];
                text.rectTransform.GetWorldCorners(corners);
                labels.Add(new JObject { ["name"] = text.name, ["text"] = text.text,
                    ["font"] = text.font?.name, ["fontSize"] = text.fontSize, ["enabled"] = text.enabled, ["alpha"] = text.color.a, ["canvasAlpha"] = text.canvasRenderer.GetInheritedAlpha(),
                    ["components"] = new JArray(text.GetComponents<Component>().Select(c => c.GetType().Name)),
                    ["bounds"] = new JArray(corners.Select(c => new JArray(c.x, c.y))),
                    ["preferredHeight"] = text.preferredHeight });
            }
            screens.Add(new JObject { ["name"] = screen.name, ["labels"] = labels,
                ["groups"] = new JArray(screen.GetComponentsInChildren<CanvasGroup>(true).Select(c => new JObject { ["name"] = c.name, ["alpha"] = c.alpha })),
                ["options"] = new JArray(screen.GetComponentsInChildren<MenuOptionHorizontal>(true).Select(o => new JObject { ["name"] = o.name, ["type"] = o.GetType().FullName, ["values"] = new JArray(o.optionList), ["valueText"] = o.optionText?.text, ["valuePath"] = o.optionText?.transform.parent.name })),
                ["selectables"] = new JArray(screen.GetComponentsInChildren<Selectable>(true)
                    .Where(s => s.gameObject.activeInHierarchy).Select(s => new JObject {
                        ["name"] = s.name, ["type"] = s.GetType().Name, ["interactable"] = s.IsInteractable(),
                        ["up"] = ObjectName(s.navigation.selectOnUp), ["down"] = ObjectName(s.navigation.selectOnDown) })) });
        }
        var titleButtons = new JArray();
        if (ui.mainMenuScreen.alpha > .01f)
        {
            foreach (var button in ui.mainMenuButtons.GetComponentsInChildren<MenuButton>(false))
            {
                var label = button.GetComponentInChildren<Text>();
                var rect = (RectTransform)button.transform;
                var y = rect.TransformPoint(rect.rect.center).y;
                titleButtons.Add(new JObject { ["name"] = button.name, ["text"] = label?.text, ["y"] = y,
                    ["up"] = ObjectName(button.navigation.selectOnUp), ["down"] = ObjectName(button.navigation.selectOnDown) });
            }
        }
        var scrolls = new JArray();
        var selectedForScroll = EventSystem.current?.currentSelectedGameObject;
        var focused = selectedForScroll != null ? selectedForScroll.GetComponent<RectTransform>() : null;
        foreach (var scroll in ui.UICanvas.GetComponentsInChildren<ScrollRect>(true).Where(s => s.gameObject.activeInHierarchy && s.content != null && s.viewport != null))
        {
            bool inside = focused != null && focused.IsChildOf(scroll.content);
            var item = inside ? RowBounds(scroll.viewport, focused!) : default;
            var viewport = scroll.viewport.rect;
            scrolls.Add(new JObject { ["name"] = scroll.name, ["normalizedY"] = scroll.verticalNormalizedPosition,
                ["offset"] = scroll.content.anchoredPosition.y, ["height"] = viewport.height,
                ["selectedInContent"] = inside, ["selectedVisible"] = !inside || item.min.y >= viewport.yMin - 1 && item.max.y <= viewport.yMax + 1 });
        }
        var ornaments = new JArray();
        if (focused != null && focused.TryGetComponent<NativeSettingsScrollRow>(out _) && focused.TryGetComponent<MenuOptionHorizontal>(out var option))
        {
            foreach (var animator in new[] { option.leftCursor, option.rightCursor })
            {
                if (animator == null) continue;
                foreach (var graphic in animator.GetComponentsInChildren<Image>(true))
                {
                    var bounds = RowBounds(focused, graphic.rectTransform);
                    ornaments.Add(new JObject { ["name"] = animator.name,
                        ["x"] = bounds.center.x, ["y"] = bounds.center.y,
                        ["outsideText"] = bounds.center.x < focused.rect.xMin - 24f || bounds.center.x > focused.rect.xMax + 24f });
                }
            }
        }
        return new JObject { ["ornaments"] = ornaments, ["scrolls"] = scrolls, ["titleButtons"] = titleButtons, ["action"] = action, ["mainMenuAlpha"] = ui.mainMenuScreen.alpha, ["settingsOpen"] = ux.GetType().GetField("settings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(ux) is SettingsOverlay settings && settings.IsOpen, ["fading"] = (bool)(AccessTools.Field(typeof(UIManager), "isFadingMenu").GetValue(ui) ?? false), ["menuState"] = ui.menuState.ToString(),
            ["skinFrames"] = skinFrames, ["cursorVisible"] = Cursor.visible,
            ["gameState"] = GameManager.instance.GameState.ToString(), ["paused"] = GameManager.instance.isPaused,
            ["selected"] = selectedForScroll != null ? selectedForScroll.name : null, ["screens"] = screens };
    }
    private static Bounds RowBounds(RectTransform space, RectTransform rect)
    {
        var corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        var bounds = new Bounds(space.InverseTransformPoint(corners[0]), Vector3.zero);
        for (int i = 1; i < 4; i++) bounds.Encapsulate(space.InverseTransformPoint(corners[i]));
        return bounds;
    }

    private static void SettingsPointer(NativeSettingsScroll scroll, string gesture)
    {
        var events = EventSystem.current;
        var viewport = scroll.viewport;
        var camera = scroll.GetComponentInParent<GraphicRaycaster>().eventCamera;
        var pointer = new PointerEventData(events) { button = PointerEventData.InputButton.Left };
        var hits = new List<RaycastResult>();
        RectTransform space = gesture switch
        {
            "thumb-drag" => scroll.verticalScrollbar.handleRect,
            "track-press" => (RectTransform)scroll.verticalScrollbar.transform,
            _ => viewport
        };
        var point = space.rect.center;
        if (gesture is "hover-top" or "hover-bottom")
        {
            var rows = scroll.content.GetComponentsInChildren<NativeSettingsScrollRow>(false).Where(r => r.Control.IsInteractable())
                .Select(r => RowBounds(viewport, (RectTransform)r.transform))
                .Where(b => b.min.y < viewport.rect.yMax && b.max.y > viewport.rect.yMin);
            var edge = gesture == "hover-top" ? rows.First() : rows.Last();
            point.y = Mathf.Clamp(edge.center.y, viewport.rect.yMin + 2f, viewport.rect.yMax - 2f);
        }
        pointer.position = pointer.pressPosition = RectTransformUtility.WorldToScreenPoint(camera, space.TransformPoint(point));
        events.RaycastAll(pointer, hits);
        pointer.pointerCurrentRaycast = pointer.pointerPressRaycast = hits.FirstOrDefault();
        var hit = pointer.pointerCurrentRaycast.gameObject;
        if (gesture == "track-press")
        {
            if (hit != null && hit.transform.IsChildOf(scroll.verticalScrollbar.transform))
                throw new InvalidOperationException("Scrollbar track outside thumb intercepted the pointer.");
            return;
        }
        if (hit == null) throw new InvalidOperationException("Settings pointer missed " + gesture);
        if (gesture is "hover-top" or "hover-bottom")
        {
            var row = hit.GetComponentInParent<NativeSettingsScrollRow>();
            if (row == null) throw new InvalidOperationException("Hover missed a settings row.");
            ExecuteEvents.Execute(row.gameObject, pointer, ExecuteEvents.pointerEnterHandler);
        }
        else if (gesture is "wheel-down" or "wheel-up")
        {
            pointer.scrollDelta = new Vector2(0, gesture == "wheel-down" ? -1 : 1);
            ExecuteEvents.ExecuteHierarchy(hit, pointer, ExecuteEvents.scrollHandler);
        }
        else
        {
            var drag = ExecuteEvents.GetEventHandler<IDragHandler>(hit);
            var expected = gesture switch
            {
                "thumb-drag" => scroll.verticalScrollbar.gameObject,
                "content-drag" => drag != null && drag.transform.IsChildOf(viewport) ? drag : scroll.gameObject,
                _ => throw new ArgumentException("Unknown settings gesture: " + gesture)
            };
            if (drag != expected) throw new InvalidOperationException("Unexpected drag target for " + gesture + ": " + ObjectName(drag));
            var press = ExecuteEvents.ExecuteHierarchy(hit, pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(drag, pointer, ExecuteEvents.initializePotentialDrag);
            ExecuteEvents.Execute(drag, pointer, ExecuteEvents.beginDragHandler);
            pointer.delta = new Vector2(0, -Screen.height * .6f);
            pointer.position += pointer.delta;
            ExecuteEvents.Execute(drag, pointer, ExecuteEvents.dragHandler);
            ExecuteEvents.Execute(drag, pointer, ExecuteEvents.endDragHandler);
            if (press != null) ExecuteEvents.Execute(press, pointer, ExecuteEvents.pointerUpHandler);
        }
    }

}

internal sealed class NativeMouseProbeInput : BaseInput
{
    internal Vector2 Position;
    internal bool Pressed;
    public override Vector2 mousePosition => Position;
    public override Vector2 mouseScrollDelta => Vector2.zero;
    public override int touchCount => 0;
    public override bool GetMouseButtonDown(int button) => button == 0 && Pressed;
    public override bool GetMouseButtonUp(int button) => button == 0 && !Pressed;
    public override bool GetMouseButton(int button) => button == 0 && Pressed;
}
#endif
