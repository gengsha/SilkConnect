#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using SilkConnect.Ux;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SilkConnect.Steam;

// rc5's centered browser, inline create form and isolated password prompt;
// Silksong keeps ownership of native Back, fading, pause and UI input.
internal sealed class SteamRoomMenu : IDisposable
{
    private const float Width = 1320, Height = 760, RowHeight = 54;
    private static readonly Color Muted = new(.68f, .68f, .68f), Ink = new(.035f, .035f, .035f, .98f),
        Surface = new(.105f, .105f, .105f), Border = new(.24f, .24f, .24f), Gold = new(.91f, .8f, .61f);
    private readonly SteamRoom room;
    private readonly NativeMenuHost menuHost;
    private readonly UxLocalizationRuntime localization;
    private MenuScreen? screen;
    private NativeMenuScreenEntry? entry;
    private Font? font;
    private RectTransform window = null!, list = null!, view = null!, entries = null!, form = null!, modal = null!;
    private CanvasGroup page = null!;
    private ScrollRect scroll = null!;
    private RectTransform scrollThumb = null!;
    private InputField name = null!, password = null!, joinPassword = null!;
    private Text info = null!, total = null!, empty = null!, passwordHint = null!, localVersion = null!;
    private Button back = null!, publicTab = null!, friendsTab = null!, refresh = null!, create = null!, createPublic = null!,
        createFriends = null!, collapse = null!, invitation = null!, invite = null!, leave = null!, confirm = null!, cancel = null!;
    private readonly List<Button> rowButtons = new();
    private IReadOnlyList<SteamLobbyRow>? renderedRows;
    private bool shown, friends, formOpen, modalOpen, prompted, lastOnline;
    private GameObject? lastFocus, modalReturnFocus;
    private IReadOnlyList<SteamLobbyRow>? previewRows;
    private SteamLobbyRow? previewPassword;
    private bool Preview => previewRows != null;
    private IReadOnlyList<SteamLobbyRow> Rows => previewRows ?? room.Rooms;
    private bool Online => Preview || room.Online;

    // Visual fixture only; these controls never create or join a real Steam room
    // unless the production controller itself is online and out of RoomTest.
    internal void PreviewBrowser(bool active)
    {
        if (!TestRuntime.IsRoomTest || screen == null || menuHost.TopScreen != screen) return;
        previewPassword = null;
        previewRows = active ? Enumerable.Range(0, 14).Select(i => new SteamLobbyRow((ulong)i + 1,
            "Shellwood " + (i + 1), i == 0 ? "Hornet" : "Shakra", $"{typeof(SteamRoom).Assembly.GetName().Version?.ToString(3)} / {SilkConnect.Room.RoomPlugin.SupportedSteamBuild}",
            i == 1 ? 16 : i % 6 + 1, 16, i == 0, i != 2)).ToArray() : null;
        SetForm(false);
    }
    private string previousView = "";

    internal SteamRoomMenu(SteamRoom room, NativeMenuHost menuHost, UxLocalizationRuntime localization)
    {
        this.room = room;
        this.menuHost = menuHost;
        this.localization = localization;
    }

    private string L(string zh, string en, string ja) => localization.ActiveLanguage switch { "ZH" => zh, "JA" => ja, _ => en };
    internal string Title => L("Steam 联机", "Steam Multiplayer", "Steam マルチプレイ");

    internal void Open()
    {
        if (screen != null && menuHost.TopScreen == screen) return;
        if (!Build()) return;
        prompted = room.HasInvitation;
        if (menuHost.TopScreen != null) menuHost.PushScreen(entry!);
        else menuHost.OpenRootScreen(entry!, menuHost.DetectCurrentOrigin(), dimGameplay: false);
        shown = true;
        lastOnline = room.Online;
        room.RefreshRooms(friends);
        previousView = "";
        Render();
    }

    internal void Tick()
    {
        if (!room.HasInvitation) prompted = false;
        else if (!prompted && room.CanStart && room.IsTitleIdle && menuHost.TopScreen == null) Open();
        if (room.OpenMenuRequested)
        {
            room.OpenMenuRequested = false;
            if (screen != null && menuHost.TopScreen == screen) Back();
            else if (menuHost.TopScreen == null) Open();
        }
        if (screen != null && menuHost.TopScreen == screen)
        {
            if (room.Online && !lastOnline) room.RefreshRooms(friends);
            lastOnline = room.Online;
            Render();
            EnsureFocus();
            ScrollToFocus();
        }
        else if (shown)
        {
            shown = false;
            previewRows = null;
            previewPassword = null;
            room.CloseBrowser();
            formOpen = false;
            ClearForm();
            if (joinPassword != null) joinPassword.SetTextWithoutNotify("");
        }
    }

    private bool Build()
    {
        if (screen != null && entry != null) return true;
        // The menu controller survives a trip through gameplay, the title canvas
        // does not. Never resolve selection against buttons on the destroyed list.
        rowButtons.Clear();
        renderedRows = null;
        lastFocus = modalReturnFocus = null;
        modalOpen = false;
        font = localization.ResolveUiFont();
        screen = NativeMenuHost.CreateScreenShell("SilkConnectSteamRoom", "", font, Back,
            out var oldTitle, out var content, out _, out var nativeBack);
        if (screen == null) return false;
        if (oldTitle != null) oldTitle.gameObject.SetActive(false);
        if (nativeBack != null) nativeBack.gameObject.SetActive(false);
        window = new GameObject("SteamLobbyWindow", typeof(RectTransform)).GetComponent<RectTransform>();
        window.SetParent(content, false);
        window.anchorMin = window.anchorMax = window.pivot = new Vector2(.5f, .5f);
        window.anchoredPosition = Vector2.zero;
        window.sizeDelta = new Vector2(Width, Height);
        window.localScale = Vector3.one * 1.27f;
        Image(window, Border);
        Image(Box("WindowBackground", window, 2, 2, Width - 4, Height - 4), Ink, true);
        var controls = Box("SteamBrowserPage", window, 0, 0, Width, Height);
        page = controls.gameObject.AddComponent<CanvasGroup>();
        Label("Title", controls, 24, 12, 780, 56, 40, Title, Gold);
        back = Button("SteamBack", controls, 1150, 18, 146, 46, localization.T("返回"), Back);
        Rule(controls, 77);
        publicTab = Button("SteamPublicTab", controls, 24, 94, 176, 46, L("公开大厅", "Public Lobbies", "公開ロビー"), () => SwitchTab(false));
        friendsTab = Button("SteamFriendsTab", controls, 210, 94, 176, 46, L("好友房间", "Friends' Rooms", "フレンドの部屋"), () => SwitchTab(true));
        total = Label("SteamRoomCount", controls, 676, 94, 302, 46, 23, "", Muted, TextAnchor.MiddleRight);
        refresh = Button("SteamRefresh", controls, 996, 94, 108, 46, L("刷新", "Refresh", "更新"), () => room.RefreshRooms(friends));
        create = Button("SteamHost", controls, 1116, 94, 180, 46, L("创建房间", "Create Room", "部屋を作成"), () => SetForm(!formOpen));
        BuildForm(controls);
        BuildList(controls);
        Rule(controls, 674);
        info = Label("SteamStatus", controls, 24, 684, 760, 40, 23, "", Muted);
        localVersion = Label("SteamLocalVersion", controls, 24, 721, 576, 23, 18, "", Muted);
        invitation = Button("SteamJoinInvite", controls, 1010, 692, 286, 48, L("加入受邀房间", "Join Invitation", "招待から参加"), room.JoinInvitation);
        invite = Button("SteamInviteFriends", controls, 876, 692, 220, 48, L("邀请 Steam 好友", "Invite Steam Friends", "フレンドを招待"), room.InviteFriends);
        leave = Button("SteamLeaveRoom", controls, 1112, 692, 184, 48, L("离开房间", "Leave Room", "部屋から退出"), room.LeaveRoom);
        BuildPassword();
        entry = new NativeMenuScreenEntry(screen, Back, () => { previousView = ""; Render(); });
        return true;
    }

    private void BuildForm(RectTransform parent)
    {
        form = Box("SteamCreateForm", parent, 24, 158, 1272, 102);
        Image(form, Surface);
        Label("RoomNameLabel", form, 12, 6, 300, 30, 22, L("房间名称", "Room Name", "部屋名"), Muted);
        Label("CreatePasswordLabel", form, 326, 6, 300, 30, 22, L("密码（可选）", "Password (Optional)", "パスワード（任意）"), Muted);
        name = Input("SteamRoomName", form, 12, 45, 300, SteamRoomRules.MaxRoomName, false, L("输入房间名称", "Enter a room name", "部屋名を入力"));
        password = Input("SteamCreatePassword", form, 326, 45, 295, SteamRoomRules.MaxPassword, true, L("留空则不设密码", "Leave blank for no password", "空欄ならパスワードなし"));
        collapse = Button("SteamCollapseForm", form, 636, 45, 104, 43, L("取消", "Cancel", "キャンセル"), () => SetForm(false));
        createFriends = Button("SteamCreateFriends", form, 752, 45, 237, 43, L("创建好友房间", "Create Friends' Room", "フレンドの部屋を作成"), () => StartHost(false));
        createPublic = Button("SteamCreatePublic", form, 1001, 45, 257, 43, L("创建公开房间", "Create Public Room", "公開ルームを作成"), () => StartHost(true));
        form.gameObject.SetActive(false);
    }

    private void BuildList(RectTransform parent)
    {
        list = Box("SteamRoomBrowser", parent, 24, 156, 1272, 503);
        Label("RoomColumn", list, 14, 0, 360, 34, 22, L("房间", "Room", "部屋"), Muted);
        Label("HostColumn", list, 384, 0, 274, 34, 22, L("房主", "Host", "ホスト"), Muted);
        Label("MemberColumn", list, 685, 0, 120, 34, 22, L("人数", "Players", "人数"), Muted, TextAnchor.MiddleCenter);
        Label("AccessColumn", list, 822, 0, 135, 34, 22, L("权限", "Access", "参加条件"), Muted, TextAnchor.MiddleCenter);
        Label("VersionColumn", list, 985, 0, 246, 34, 22, L("版本", "Version", "バージョン"), Muted, TextAnchor.MiddleCenter);
        Image(Box("ColumnRule", list, 0, 35, 1272, 1), Border);
        view = Box("SteamRoomList", list, 0, 40, 1272, 463);
        Image(view, Color.clear, true);
        view.gameObject.AddComponent<RectMask2D>();
        scroll = view.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = view;
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = RowHeight * .8f;
        entries = Box("SteamRoomRows", view, 0, 0, 1261, 0);
        scroll.content = entries;
        scrollThumb = Box("SteamRoomScrollThumb", list, 1266, 40, 5, 50);
        Image(scrollThumb, Border);
        scroll.onValueChanged.AddListener(_ => UpdateScrollThumb());
        empty = Label("SteamEmptyRooms", view, 14, 16, 1225, 90, 25, "", Muted);
    }

    private void BuildPassword()
    {
        modal = Box("SteamPasswordDialog", window, 2, 2, Width - 4, Height - 4);
        Image(modal, new Color(0, 0, 0, .72f), true);
        var frame = Box("SteamPasswordFrame", modal, 309, 208, 700, 309);
        Image(frame, Border);
        var body = Box("SteamPasswordBody", frame, 2, 2, 696, 305);
        Image(body, Ink);
        Label("JoinPasswordTitle", body, 24, 15, 648, 48, 32, L("此房间需要密码", "This room requires a password", "この部屋にはパスワードが必要です"), Gold);
        passwordHint = Label("SteamPasswordInfo", body, 24, 70, 648, 58, 22, "", Muted);
        joinPassword = Input("SteamJoinPassword", body, 24, 140, 648, SteamRoomRules.MaxPassword, true, L("输入房间密码", "Enter the room password", "パスワードを入力"));
        cancel = Button("SteamCancelJoin", body, 24, 220, 200, 50, L("取消", "Cancel", "キャンセル"), CancelPassword);
        confirm = Button("SteamConfirmJoin", body, 440, 220, 232, 50, L("加入房间", "Join Room", "部屋に参加"), ConfirmPassword);
        joinPassword.onEndEdit.AddListener(_ => { if ((UnityEngine.Input.GetKey(KeyCode.Return) || UnityEngine.Input.GetKey(KeyCode.KeypadEnter)) && room.NeedsPassword) ConfirmPassword(); });
        modal.gameObject.SetActive(false);
    }

    private void Render()
    {
        if (screen == null) return;
        bool canStart = Preview || room.CanStart;
        bool manage = room.ActiveRoom;
        bool prompt = previewPassword.HasValue || room.PasswordFlow;
        string state = $"{canStart}|{manage}|{room.IsHost}|{prompt}|{Online}|{room.InProgress}|{room.Status}|{room.SearchStatus}|{room.HasInvitation}|{friends}|{formOpen}";
        bool rowsChanged = !ReferenceEquals(renderedRows, Rows);
        if (previousView == state && !rowsChanged) return;
        previousView = state;
        if (rowsChanged) BuildRows(canStart);
        for (int i = 0; i < rowButtons.Count; i++) rowButtons[i].interactable = canStart && Rows[i].CanJoin;
        publicTab.interactable = friends && Online && !room.InProgress;
        friendsTab.interactable = !friends && Online && !room.InProgress;
        publicTab.image.color = friends ? Surface : new Color(.24f, .2f, .14f);
        friendsTab.image.color = friends ? new Color(.24f, .2f, .14f) : Surface;
        refresh.interactable = Online && !room.InProgress && room.SearchStatus != "searching";
        create.interactable = canStart;
        SetActive(form, formOpen && !manage && !room.InProgress);
        list.anchoredPosition = new Vector2(24, form.gameObject.activeSelf ? -270 : -156);
        view.sizeDelta = new Vector2(1272, form.gameObject.activeSelf ? 349 : 463);
        UpdateScrollThumb();
        createPublic.interactable = createFriends.interactable = canStart;
        invitation.gameObject.SetActive(!manage);
        invitation.interactable = canStart && room.HasInvitation;
        invite.gameObject.SetActive(room.IsHost);
        leave.gameObject.SetActive(manage);
        total.text = Online ? $"{Rows.Count} {L("间房", "rooms", "部屋")}" : "";
        empty.gameObject.SetActive(Rows.Count == 0);
        empty.text = !Online ? L("Steam 尚未在线。", "Steam is offline.", "Steam がオフラインです。") : room.SearchStatus switch
        {
            "searching" => L("正在查找 Steam 房间…", "Finding Steam lobbies…", "Steam ロビーを検索中…"),
            "failed" => L("列表刷新失败，请重试。", "Could not refresh. Try again.", "一覧の更新に失敗しました。"),
            _ => friends ? L("没有正在开房的好友。", "No friends hosting a room.", "部屋を開いているフレンドはいません。")
                : L("暂无公开房间。可以创建房间，或接受 Steam 邀请。", "No public rooms yet. Create a room or accept a Steam invite.", "公開ルームがありません。部屋を作るか招待を承認してください。")
        };
        info.text = StatusText();
        localVersion.text = room.DisplayVersion.Length == 0 ? "" : $"{L("本机版本", "Local version", "ローカル版")} {room.DisplayVersion}";
        if (prompt)
        {
            joinPassword.interactable = confirm.interactable = room.NeedsPassword || previewPassword.HasValue;
            var target = previewPassword ?? room.PasswordRoom;
            passwordHint.text = room.Status switch
            {
                "opening-link" => L("正在验证…", "Checking the password…", "確認中…"),
                "password-wrong" => L("密码错误，请重试。", "Incorrect password. Try again.", "パスワードが違います。"),
                "password-empty" => L("请输入房间密码。", "Enter the room password.", "パスワードを入力してください。"),
                _ => target.HasValue ? $"{target.Value.Name}  ·  {target.Value.Host}  ·  {target.Value.Members}/{target.Value.Limit}" : "Steam"
            };
        }
        bool changed = prompt != modalOpen;
        if (changed && prompt) modalReturnFocus = EventSystem.current?.currentSelectedGameObject;
        if (changed && !prompt) joinPassword.SetTextWithoutNotify("");
        modalOpen = prompt;
        SetActive(modal, prompt);
        page.interactable = page.blocksRaycasts = !prompt;
        var controls = prompt ? new List<Selectable> { joinPassword, confirm, cancel } : new List<Selectable> { back, publicTab, friendsTab, refresh, create };
        if (!prompt)
        {
            if (form.gameObject.activeSelf) controls.AddRange(new Selectable[] { name, password, collapse, createFriends, createPublic });
            controls.AddRange(rowButtons);
            controls.AddRange(new Selectable[] { invitation, invite, leave });
        }
        var active = controls.Where(c => c.gameObject.activeSelf && c.interactable).ToArray();
        NativeMenuHost.RelinkVerticalNavigation(screen, active, prompt ? (joinPassword.interactable ? joinPassword : cancel) : invitation.interactable ? invitation : back);
        if (screen.gameObject.activeInHierarchy && EventSystem.current is { } events)
        {
            var selected = events.currentSelectedGameObject;
            if (changed || selected == null || !active.Any(c => c.gameObject == selected))
            {
                var target = changed && !prompt && modalReturnFocus != null && active.Any(c => c.gameObject == modalReturnFocus)
                    ? modalReturnFocus : screen.defaultHighlight?.gameObject;
                if (target != null) events.SetSelectedGameObject(target);
            }
            if (!prompt) modalReturnFocus = null;
        }
    }

    private string StatusText()
    {
        if (!Online) return L("请通过在线的 Steam 启动游戏。IP 直连仍可用。", "Launch through Steam while online. Direct IP is still available.", "オンラインの Steam から起動してください。IP 接続は利用できます。");
        return room.Status switch
        {
            "joining" or "opening-link" or "connecting-ssmp" => L("正在连接房间…", "Connecting to room…", "部屋に接続中…"),
            "incompatible" => L("房间已关闭、未就绪或游戏与模组版本不匹配。", "Room closed, not ready, or incompatible.", "部屋が閉じているかバージョンが異なります。"),
            "join-failed" or "steam-error" => L("连接失败，请刷新或重新接受邀请。", "Couldn't connect. Refresh or accept a new invite.", "接続できません。更新または再招待してください。"),
            "host-failed" => L("创建房间失败，请查看日志。", "Couldn't create the room. See the log.", "部屋を作成できません。ログをご確認ください。"),
            "room-ended" => L("Steam 房间已结束。", "The Steam room has ended.", "Steam の部屋が終了しました。"),
            _ when room.ActiveRoom => L("已连接 Steam 房间。", "Connected to a Steam room.", "Steam の部屋に接続済み。"),
            _ when room.HasInvitation => L("已收到 Steam 邀请。", "Steam invitation received.", "Steam の招待が届きました。"),
            _ => L("使用 Steam 联机，无需输入 IP。", "Play over Steam without entering an IP address.", "IP を入力せず Steam で参加できます。")
        };
    }

    private void BuildRows(bool canStart)
    {
        ulong selected = 0;
        var eventSystem = EventSystem.current;
        if (renderedRows != null && eventSystem != null)
            for (int i = 0; i < rowButtons.Count; ++i)
                if (eventSystem.currentSelectedGameObject == rowButtons[i].gameObject) selected = renderedRows[i].Id;
        float offset = entries.anchoredPosition.y;
        foreach (var button in rowButtons) { button.gameObject.SetActive(false); UnityEngine.Object.Destroy(button.gameObject); }
        rowButtons.Clear();
        renderedRows = Rows;
        foreach (var row in renderedRows)
        {
            var item = Button("SteamRoomRow", entries, 0, rowButtons.Count * RowHeight, 1258, RowHeight - 4, "", () =>
            {
                if (!Preview) room.Join(row.Id);
                else if (row.Locked) { previewPassword = row; Render(); }
            });
            item.interactable = canStart && row.CanJoin;
            var rect = (RectTransform)item.transform;
            Label("RoomName", rect, 14, 0, 360, RowHeight - 4, 24, row.Name, Color.white);
            Label("HostName", rect, 384, 0, 274, RowHeight - 4, 22, row.Host, Muted);
            Label("Players", rect, 685, 0, 120, RowHeight - 4, 22, $"{row.Members}/{row.Limit}", Muted, TextAnchor.MiddleCenter);
            string access = !row.Compatible ? L("版本不同", "Incompatible", "バージョン違い") : row.Members >= row.Limit
                ? L("已满", "Full", "満室") : row.Locked ? L("需要密码", "Password", "要パスワード") : L("开放", "Open", "公開");
            Label("Access", rect, 822, 0, 135, RowHeight - 4, 21, access, row.Locked ? Gold : Muted, TextAnchor.MiddleCenter);
            Label("Version", rect, 985, 0, 246, RowHeight - 4, 21, row.Version, Muted, TextAnchor.MiddleCenter);
            rowButtons.Add(item);
            if (row.Id == selected && item.interactable) eventSystem?.SetSelectedGameObject(item.gameObject);
        }
        entries.sizeDelta = new Vector2(1261, rowButtons.Count * RowHeight);
        entries.anchoredPosition = new Vector2(0, Mathf.Clamp(offset, 0, Mathf.Max(0, entries.rect.height - view.rect.height)));
    }

    private void EnsureFocus()
    {
        if (screen == null || !screen.gameObject.activeInHierarchy || screen.ScreenCanvasGroup?.alpha < .99f ||
            UIManager.instance?.IsFadingMenu == true || EventSystem.current is not { } events) return;
        var selected = events.currentSelectedGameObject;
        if (selected != null && selected.transform.IsChildOf(window)) return;
        var fallback = screen.defaultHighlight;
        if (fallback != null && fallback.IsInteractable()) events.SetSelectedGameObject(fallback.gameObject);
    }

    private void UpdateScrollThumb()
    {
        float height = view.rect.height, overflow = entries.rect.height - height;
        SetActive(scrollThumb, overflow > 1);
        if (overflow <= 1) return;
        float thumb = Mathf.Max(26, height * height / entries.rect.height);
        scrollThumb.sizeDelta = new Vector2(5, thumb);
        scrollThumb.anchoredPosition = new Vector2(1266, -40 - Mathf.Clamp01(entries.anchoredPosition.y / overflow) * (height - thumb));
    }

    private void ScrollToFocus()
    {
        var selected = EventSystem.current?.currentSelectedGameObject;
        if (selected == lastFocus) return;
        lastFocus = selected;
        if (selected == null || selected.transform.parent != entries) return;
        // Keyboard/controller focus must bring a clipped row into the viewport.
        var rect = (RectTransform)selected.transform;
        float top = -rect.anchoredPosition.y, offset = entries.anchoredPosition.y;
        float target = Mathf.Clamp(offset, top + rect.rect.height - view.rect.height, top);
        if (Mathf.Abs(offset - target) > .5f) entries.anchoredPosition = new Vector2(0, target);
    }

    private void StartHost(bool makePublic)
    {
        if (room.Host(makePublic, name.text, password.text)) { formOpen = false; ClearForm(); }
    }
    private void SwitchTab(bool value) { friends = value; entries.anchoredPosition = Vector2.zero; room.RefreshRooms(friends); Render(); }
    private void SetForm(bool value)
    {
        formOpen = value;
        if (!value) ClearForm();
        Render();
        if (value && name.gameObject.activeInHierarchy) EventSystem.current?.SetSelectedGameObject(name.gameObject);
    }
    private void ClearForm() { if (name != null) name.SetTextWithoutNotify(""); if (password != null) password.SetTextWithoutNotify(""); }
    private void ConfirmPassword() { room.ConfirmPassword(joinPassword.text); joinPassword.SetTextWithoutNotify(""); Render(); }
    private void CancelPassword() { previewPassword = null; room.CancelGuestJoin(); joinPassword.SetTextWithoutNotify(""); Render(); }

    private void Back()
    {
        if (room.PasswordFlow || previewPassword.HasValue) { CancelPassword(); return; }
        if (formOpen && !room.InProgress) { SetForm(false); return; }
        room.CancelGuestJoin();
        menuHost.PopScreen();
    }

    private static void SetActive(RectTransform rect, bool on) { if (rect.gameObject.activeSelf != on) rect.gameObject.SetActive(on); }
    private static RectTransform Box(string id, Transform parent, float x, float y, float w, float h)
    {
        var rect = new GameObject(id, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(w, h);
        return rect;
    }
    private static Image Image(RectTransform rect, Color color, bool input = false)
    {
        var image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = input;
        return image;
    }
    private static void Rule(Transform parent, float y) => Image(Box("Divider", parent, 0, y, Width, 1), Border);
    private Text Label(string id, Transform parent, float x, float y, float w, float h, int size, string value, Color color,
        TextAnchor align = TextAnchor.MiddleLeft)
    {
        var text = Box(id, parent, x, y, w, h).gameObject.AddComponent<Text>();
        text.font = font;
        text.fontSize = size;
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = Math.Max(15, size - 5);
        text.resizeTextMaxSize = size;
        text.alignment = align;
        text.text = value;
        text.color = color;
        text.supportRichText = false;
        text.raycastTarget = false;
        return text;
    }
    private Button Button(string id, Transform parent, float x, float y, float w, float h, string value, Action action)
    {
        var rect = Box(id, parent, x, y, w, h);
        var background = Image(rect, Surface, true);
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = background;
        button.colors = new ColorBlock { normalColor = Color.white, highlightedColor = new Color(1.45f, 1.45f, 1.45f),
            selectedColor = new Color(1.8f, 1.65f, 1.35f), pressedColor = Gold, disabledColor = new Color(.55f, .55f, .55f),
            colorMultiplier = 1, fadeDuration = .08f };
        Label("Label", rect, 5, 0, w - 10, h, 23, value, Color.white, TextAnchor.MiddleCenter);
        NativeMenuHost.WireCancelAndHover(rect.gameObject, button, Back);
        button.onClick.AddListener(() => { SilksongUiTheme.PlaySubmit(); action(); });
        return button;
    }
    private InputField Input(string id, Transform parent, float x, float y, float width, int length, bool masked, string placeholder)
    {
        var rect = Box(id, parent, x, y, width, 43);
        var image = Image(rect, new Color(.16f, .16f, .16f), true);
        var input = rect.gameObject.AddComponent<InputField>();
        input.targetGraphic = image;
        input.textComponent = Label("Value", rect, 8, 1, width - 16, 41, 24, "", Color.white);
        input.textComponent.resizeTextForBestFit = false;
        input.placeholder = Label("Placeholder", rect, 8, 1, width - 16, 41, 21, placeholder, Muted);
        input.colors = new ColorBlock { normalColor = Color.white, highlightedColor = Color.white,
            selectedColor = Gold, pressedColor = Gold, disabledColor = new Color(.55f, .55f, .55f),
            colorMultiplier = 1, fadeDuration = .08f };
        input.characterLimit = length;
        input.contentType = masked ? InputField.ContentType.Password : InputField.ContentType.Standard;
        input.lineType = InputField.LineType.SingleLine;
        NativeMenuHost.WireCancelAndHover(rect.gameObject, input, Back);
        return input;
    }

    public void Dispose()
    {
        room.CloseBrowser();
        if (screen == null) return;
        if (menuHost.TopScreen == screen) menuHost.HideTopWithoutReturningToOrigin();
        UnityEngine.Object.Destroy(screen.gameObject);
        screen = null;
    }
}
#endif
