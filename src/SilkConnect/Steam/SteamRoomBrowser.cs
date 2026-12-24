#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using Steamworks;
using UnityEngine;

namespace SilkConnect.Steam;

// Discovery follows the rc5 split: public uses the Steam query; friends uses
// an immediate friend's presence and fetches the corresponding lobby metadata.
internal sealed partial class SteamRoom
{
    private const int BrowserLimit = 50;
    private readonly HashSet<CSteamID> browserIds = new();
    private CallResult<LobbyMatchList_t>? lobbyListResult;
    private bool browserOpen, friendsTab;
    private int browserEpoch;
    private float browserDeadline, browserReadAt;
    internal IReadOnlyList<SteamLobbyRow> Rooms { get; private set; } = Array.Empty<SteamLobbyRow>();
    internal string SearchStatus { get; private set; } = "";

    private void InstallBrowserCallbacks() => lobbyListResult = CallResult<LobbyMatchList_t>.Create();

    internal void RefreshRooms(bool friends)
    {
        browserOpen = true;
        friendsTab = friends;
        ClearBrowser("");
        if (!online) return;
        var generation = browserEpoch;
        SearchStatus = "searching";
        browserDeadline = Time.unscaledTime + (friends ? 4f : 15f);
        browserReadAt = 0;
        try
        {
            if (friends)
            {
                var flags = EFriendFlags.k_EFriendFlagImmediate;
                int count = SteamFriends.GetFriendCount(flags);
                for (int i = 0; i < count && browserIds.Count < BrowserLimit; i++)
                {
                    var friend = SteamFriends.GetFriendByIndex(i, flags);
                    if (!SteamFriends.GetFriendGamePlayed(friend, out var game) || game.m_gameID.AppID().m_AppId != SteamRoomRules.AppId) continue;
                    var id = game.m_steamIDLobby;
                    if ((!id.IsValid() || !id.IsLobby()) && SteamRoomRules.TryInvite(SteamFriends.GetFriendRichPresence(friend, "connect"), out var presence))
                        id = new CSteamID(presence);
                    if (id.IsValid() && id.IsLobby() && browserIds.Add(id)) SteamMatchmaking.RequestLobbyData(id);
                }
                if (browserIds.Count == 0) SearchStatus = "";
                return;
            }

            SteamMatchmaking.AddRequestLobbyListStringFilter(MarkerKey, SteamRoomRules.Marker, ELobbyComparison.k_ELobbyComparisonEqual);
            SteamMatchmaking.AddRequestLobbyListStringFilter(ScopeKey, "public", ELobbyComparison.k_ELobbyComparisonEqual);
            SteamMatchmaking.AddRequestLobbyListStringFilter(ReadyKey, "1", ELobbyComparison.k_ELobbyComparisonEqual);
            SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
            SteamMatchmaking.AddRequestLobbyListResultCountFilter(BrowserLimit);
            var request = SteamMatchmaking.RequestLobbyList();
            if (request == SteamAPICall_t.Invalid) throw new InvalidOperationException("RequestLobbyList");
            lobbyListResult!.Set(request, (evt, error) => callbacks.Enqueue(() =>
            {
                if (generation != browserEpoch) return;
                if (error) { ClearBrowser("failed"); return; }
                for (int i = 0; i < Math.Min(BrowserLimit, evt.m_nLobbiesMatching); i++) browserIds.Add(SteamMatchmaking.GetLobbyByIndex(i));
                SearchStatus = "";
                ReadBrowserRows();
            }));
        }
        catch (Exception ex)
        {
            log($"[steam] discovery failed: {ex.GetType().Name}: {ex.Message}");
            ClearBrowser("failed");
        }
    }

    private void TickBrowser(float now)
    {
        if (!browserOpen) return;
        if (!online)
        {
            if (SearchStatus.Length != 0 || browserIds.Count > 0) ClearBrowser("");
            return;
        }
        if (SearchStatus == "searching" && now >= browserDeadline)
        {
            if (friendsTab) SearchStatus = "";
            else { ClearBrowser("failed"); return; }
        }
        if (browserIds.Count == 0 || now < browserReadAt) return;
        browserReadAt = now + 1f;
        ReadBrowserRows();
    }

    private SteamLobbyRow? ReadRow(CSteamID id)
    {
        string Read(string key) => SteamMatchmaking.GetLobbyData(id, key);
        if (!id.IsValid() || !id.IsLobby() || Read(MarkerKey) != SteamRoomRules.Marker || Read(ReadyKey) != "1") return null;
        var realOwner = SteamMatchmaking.GetLobbyOwner(id);
        // Steam may withhold the owner or member limit until JoinLobby. The actual
        // owner and compatibility are checked again before opening a P2P connection.
        if (realOwner.IsValid() && Read(OwnerKey) != realOwner.m_SteamID.ToString(System.Globalization.CultureInfo.InvariantCulture)) return null;
        int limit = SteamMatchmaking.GetLobbyMemberLimit(id);
        if (limit <= 0 || limit > SteamRoomRules.MemberLimit) limit = SteamRoomRules.MemberLimit;
        int members = SteamMatchmaking.GetNumLobbyMembers(id);
        if (members <= 0) int.TryParse(Read(MembersKey), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out members);
        members = Math.Clamp(members, 1, limit);
        return new SteamLobbyRow(id.m_SteamID, SteamRoomRules.SingleLine(Read(NameKey), "Steam"),
            SteamRoomRules.SingleLine(Read(HostNameKey), "—"), SteamRoomRules.SingleLine(Read(DisplayVersionKey), "—"),
            members, limit, Read(PasswordKey) == "1", Read(VersionKey) == version);
    }

    private static bool HasFriendHost(CSteamID id) => ulong.TryParse(SteamMatchmaking.GetLobbyData(id, OwnerKey), out ulong steamId) &&
        SteamFriends.GetFriendRelationship(new CSteamID(steamId)) == EFriendRelationship.k_EFriendRelationshipFriend;

    private void ReadBrowserRows()
    {
        try
        {
            var rows = browserIds.Where(id => id != lobby && (!friendsTab || HasFriendHost(id))).Select(ReadRow).OfType<SteamLobbyRow>()
                .OrderByDescending(r => r.CanJoin).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Id).ToArray();
            if (!rows.SequenceEqual(Rooms)) Rooms = rows;
        }
        catch (Exception ex)
        {
            log($"[steam] discovery data unavailable: {ex.GetType().Name}");
            ClearBrowser("failed");
        }
    }

    internal void CloseBrowser()
    {
        if (!browserOpen) return;
        browserOpen = false;
        ClearBrowser("");
    }

    private void ClearBrowser(string status)
    {
        browserEpoch++;
        lobbyListResult?.Cancel();
        browserIds.Clear();
        Rooms = Array.Empty<SteamLobbyRow>();
        SearchStatus = status;
    }

    private void DisposeBrowser() => Cleanup(() => lobbyListResult?.Dispose());
}
#endif
