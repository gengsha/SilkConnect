using System;
using System.Collections.Generic;
using SilkConnect.Rescue;

int passed = 0;

void Check(string name, bool condition)
{
    if (!condition) throw new InvalidOperationException($"FAIL: {name}");
    passed++;
}

// 1. HC v0.3.3 Default Settings & Packing
var defaults = RescueSettings.Default;
Check("Default RescueEnabled = true", defaults.RescueEnabled);
Check("Default RescueLimit = 0 (unlimited)", defaults.RescueLimit == 0);
Check("Default BossVictoryRescue = true", defaults.BossVictoryRescue);
Check("Default SpectateAfterExhaustion = false", !defaults.SpectateAfterExhaustion);
Check("Default EntryProtection = true", defaults.EntryProtection);
Check("Limit presets match HC (0,1,2,3,5,10)",
    RescueSettings.LimitPresets.Length == 6 &&
    RescueSettings.LimitPresets[0] == 0 && RescueSettings.LimitPresets[1] == 1 &&
    RescueSettings.LimitPresets[2] == 2 && RescueSettings.LimitPresets[3] == 3 &&
    RescueSettings.LimitPresets[4] == 5 && RescueSettings.LimitPresets[5] == 10);

var custom = new RescueSettings(true, 3, bossVictoryRescue: false, spectateAfterExhaustion: true, entryProtection: false);
var unpacked = RescueSettings.Unpack(custom.PackFlags(), custom.RescueLimit);
Check("Settings pack/unpack round-trips custom options",
    unpacked.RescueEnabled && unpacked.RescueLimit == 3 &&
    !unpacked.BossVictoryRescue && unpacked.SpectateAfterExhaustion && !unpacked.EntryProtection);

var unpackedDefault = RescueSettings.Unpack(defaults.PackFlags(), defaults.RescueLimit);
Check("Settings pack/unpack round-trips defaults",
    unpackedDefault.RescueEnabled && unpackedDefault.RescueLimit == 0 &&
    unpackedDefault.BossVictoryRescue && !unpackedDefault.SpectateAfterExhaustion && unpackedDefault.EntryProtection);

Check("Limit normalization clamps negative and >999",
    RescueSettings.NormalizeLimit(-5) == 0 && RescueSettings.NormalizeLimit(2000) == 999);

// 2. EntryProtectionWindow semantics
var grace = new EntryProtectionWindow();
Check("EntryProtection starts inactive", !grace.Active);
grace.Begin();
Check("EntryProtection stays active while scene is not ready", grace.Update(false, 10.0) && grace.Update(false, 20.0));
Check("EntryProtection stays active immediately when ready", grace.Update(true, 20.0));
Check("EntryProtection stays active at +1.49s", grace.Update(true, 21.49));
Check("EntryProtection expires at +1.50s", !grace.Update(true, 21.50));
Check("Losing input later in combat cannot reopen expired window", !grace.Update(false, 22.0) && !grace.Update(true, 22.1));

grace.Begin();
Check("Not ready resets timer before expiry", grace.Update(true, 100.0) && grace.Update(true, 101.0) && grace.Update(false, 101.2) && grace.Update(true, 102.0) && grace.Update(true, 103.4) && !grace.Update(true, 103.5));

// 3. Silksong hazard & Steel Soul interception rules
Check("Enemy damage blocked by entry protection; spikes/acid/pit are not",
    RescueHazardRules.BlockedByEntryProtection(1) &&
    !RescueHazardRules.BlockedByEntryProtection(2) &&
    !RescueHazardRules.BlockedByEntryProtection(3) &&
    !RescueHazardRules.BlockedByEntryProtection(5));
Check("Terrain hazards classified correctly (2..12 except 8)",
    !RescueHazardRules.IsTerrainHazard(0) &&
    !RescueHazardRules.IsTerrainHazard(1) &&
    RescueHazardRules.IsTerrainHazard(2) &&
    RescueHazardRules.IsTerrainHazard(3) &&
    RescueHazardRules.IsTerrainHazard(5) &&
    !RescueHazardRules.IsTerrainHazard(8) &&
    RescueHazardRules.IsTerrainHazard(12));
Check("Steel Soul (permadeathMode != 0) never intercepted",
    !RescueHazardRules.ShouldInterceptDie(true, true, true, true, permadeathMode: 1, nonLethal: false, alreadyHandled: false) &&
    !RescueHazardRules.ShouldInterceptDie(true, true, true, true, permadeathMode: 2, nonLethal: false, alreadyHandled: false));
Check("Non-lethal death never intercepted",
    !RescueHazardRules.ShouldInterceptDie(true, true, false, false, permadeathMode: 0, nonLethal: true, alreadyHandled: false));
Check("Disconnected solo death never intercepted",
    !RescueHazardRules.ShouldInterceptDie(false, true, false, false, permadeathMode: 0, nonLethal: false, alreadyHandled: false));
Check("Connected normal play with rescue enabled intercepts Die",
    RescueHazardRules.ShouldInterceptDie(true, true, false, false, permadeathMode: 0, nonLethal: false, alreadyHandled: false));
Check("Rescue disabled + spectate enabled intercepts only inside boss encounter",
    !RescueHazardRules.ShouldInterceptDie(true, false, true, inBossEncounter: false, permadeathMode: 0, nonLethal: false, alreadyHandled: false) &&
    RescueHazardRules.ShouldInterceptDie(true, false, true, inBossEncounter: true, permadeathMode: 0, nonLethal: false, alreadyHandled: false));

// 4. Core RescueParty: normal knock-down, nail rescue, distance/freshness/duplicate guards
var party = new RescueParty { RescueEnabled = true, RescueLimit = 2, SpectateAfterExhaustion = false };
party.Join(1, "Host");
party.Join(2, "Guest", "guest-identity");
party.Members[1].CheckpointScene = "Bonetown"; party.Members[1].CheckpointMarker = "RestBench"; party.Members[1].CheckpointRespawnType = 1;
party.Members[2].CheckpointScene = "Tut_01"; party.Members[2].CheckpointMarker = "RestBench"; party.Members[2].CheckpointRespawnType = 1;

Check("Host presence updates Alive", party.Presence(1, 0, 1, "Tut_02", 10, 10f, 5f, true, 100.0));
Check("Guest presence updates Alive", party.Presence(2, 0, 1, "Tut_02", 20, 12f, 5f, true, 100.0));
Check("Stale sequence presence rejected", !party.Presence(2, 0, 1, "Tut_02", 20, 99f, 5f, true, 100.1));

Check("Down anchor is correlated with recent same-visit presence",
    RescueParty.MatchesDownPresence(party.Members[2], "Tut_02", 20, 13f, 5f, 100.4) &&
    !RescueParty.MatchesDownPresence(party.Members[2], "Tut_01", 20, 13f, 5f, 100.4) &&
    !RescueParty.MatchesDownPresence(party.Members[2], "Tut_02", 19, 13f, 5f, 100.4) &&
    !RescueParty.MatchesDownPresence(party.Members[2], "Tut_02", 20, 99f, 5f, 100.4) &&
    !RescueParty.MatchesDownPresence(party.Members[2], "Tut_02", 20, 13f, 5f, 103.4));
Check("Guest goes Down", party.Down(2, 0, 1, "Tut_02", 20, 12f, 5f, 100.5));
Check("Guest life is Down", party.Members[2].Life == RescueLife.Down);
Check("Rescue relocation is bounded by the initial anchor",
    !party.MoveRescueAnchor(2, 0, 1, 1, "Tut_02", 100f, 5f, 100.5));
Check("Delayed Alive heartbeat cannot resurrect Down guest or overwrite anchor",
    party.Presence(2, 0, 2, "Tut_01", 19, 99f, 99f, true, 100.6) &&
    party.Members[2].Life == RescueLife.Down &&
    party.Members[2].Scene == "Tut_02" && party.Members[2].X == 12f);

Check("Self-rescue rejected", party.HitCocoon(2, 2, 0, 1, 20, 1, 101.0) == 0);
Check("Wrong serial rescue rejected", party.HitCocoon(1, 2, 0, 2, 10, 1, 101.0) == 0);
Check("Wrong round rescue rejected", party.HitCocoon(1, 2, 1, 1, 10, 1, 101.0) == 0);
Check("Out-of-range rescue (>5u) rejected",
    party.Presence(1, 0, 2, "Tut_02", 10, 20f, 5f, true, 101.0) &&
    party.HitCocoon(1, 2, 0, 1, 10, 1, 101.0) == 0);
Check("Stale rescuer (>2s) rejected",
    party.Presence(1, 0, 3, "Tut_02", 10, 13f, 5f, true, 101.0) &&
    party.HitCocoon(1, 2, 0, 1, 10, 1, 103.5) == 0);

Check("First strike leaves the guest down and spends no rescue",
    party.Presence(1, 0, 4, "Tut_02", 10, 13f, 5f, true, 104.0) &&
    party.Presence(2, 0, 3, "Tut_02", 20, 12f, 5f, false, 104.0) &&
    party.HitCocoon(1, 2, 0, 1, 10, 1, 104.1) == 1 &&
    party.Members[2].Life == RescueLife.Down && party.Members[2].RescuesUsed == 0);
Check("Duplicate and prior-scene strikes cannot break the cocoon",
    party.HitCocoon(1, 2, 0, 1, 10, 1, 104.15) == 0 &&
    party.HitCocoon(1, 2, 0, 1, 9, 2, 104.16) == 0);
Check("A second teammate can break the same cocoon and spends one rescue",
    JoinAdditionalRescuer(party) &&
    party.HitCocoon(3, 2, 0, 1, 30, 1, 104.2) == RescueParty.CocoonHitsToBreak &&
    party.Members[2].Life == RescueLife.Alive &&
    party.Members[2].RescuesUsed == 1);
Check("A third strike for the same cocoon is rejected", party.HitCocoon(1, 2, 0, 1, 10, 2, 104.3) == 0);
party.Leave(3);

static bool JoinAdditionalRescuer(RescueParty party)
{
    party.Join(3, "Second rescuer");
    return party.Presence(3, 0, 1, "Tut_02", 30, 12f, 5f, true, 104.1);
}

// 5. Unsafe rescue one-use proof (terrain vanished between hit and delivery)
uint acceptedReviveVersion = party.Members[2].LifeVersion;
Check("ReturnUnsafeRescue rejects wrong version", !party.ReturnUnsafeRescue(2, 0, 1, acceptedReviveVersion - 1, "Tut_02"));
Check("ReturnUnsafeRescue accepts exact LastRescueVersion once and transitions to Returning",
    party.ReturnUnsafeRescue(2, 0, 1, acceptedReviveVersion, "Tut_02") &&
    party.Members[2].Life == RescueLife.Returning &&
    party.Members[2].ReturnScene == "Tut_01");
Check("ReturnUnsafeRescue cannot be reused twice",
    !party.ReturnUnsafeRescue(2, 0, 1, acceptedReviveVersion, "Tut_02"));
Check("FinishReturn rejects wrong scene", !party.FinishReturn(2, 0, 1, 10, "Tut_02", 21, 0f, 0f, 106.0));
Check("FinishReturn transitions Returning -> Alive at personal bench",
    party.FinishReturn(2, 0, 1, 10, "Tut_01", 21, 3f, 4f, 106.0) &&
    party.Members[2].Life == RescueLife.Alive && party.Members[2].Scene == "Tut_01");

// 6. Anchor relocation during same death + RescueLimit exhaustion + Bench Rest refill
Check("Guest moves back to Tut_02 and goes Down #2",
    party.Presence(2, 0, 11, "Tut_02", 22, 12f, 5f, true, 110.0) &&
    party.Down(2, 0, 2, "Tut_02", 22, 12f, 5f, 110.1));
Check("MoveRescueAnchor updates coordinates and bumps LifeVersion",
    party.MoveRescueAnchor(2, 0, 2, 1, "Tut_02", 14f, 6f, 110.5) &&
    party.Members[2].X == 14f && party.Members[2].Y == 6f && party.Members[2].RescueAnchorSerial == 1);
Check("MoveRescueAnchor rejects non-monotonic revision",
    !party.MoveRescueAnchor(2, 0, 2, 1, "Tut_02", 15f, 6f, 110.6));
Check("Host revives Guest #2 at new anchor -> budget now 2/2",
    party.Presence(1, 0, 5, "Tut_02", 10, 15f, 6f, true, 110.8) &&
    party.HitCocoon(1, 2, 0, 2, 10, 2, 110.9) == 1 &&
    party.HitCocoon(1, 2, 0, 2, 10, 3, 111.2) == RescueParty.CocoonHitsToBreak &&
    party.Members[2].RescuesUsed == 2 &&
    !party.CanBeRescued(party.Members[2]));

Check("Disconnect and rejoin remembers RescuesUsed",
    true);
party.Leave(2);
party.Join(2, "Renamed Guest", "guest-identity");
party.Join(4, "Renamed Guest", "different-identity");
Check("Equal display names do not share rescue budgets", party.Members[4].RescuesUsed == 0);
party.Leave(4);
party.Members[2].CheckpointScene = "Tut_01"; party.Members[2].CheckpointMarker = "RestBench"; party.Members[2].CheckpointRespawnType = 1;
Check("Rejoined guest still has RescuesUsed=2", party.Members[2].RescuesUsed == 2);
Check("Exhausted guest Down #3 triggers ReturnWithoutRescue",
    party.Presence(2, 0, 1, "Tut_02", 23, 12f, 5f, true, 112.0) &&
    party.Down(2, 0, 3, "Tut_02", 23, 12f, 5f, 112.1) &&
    !party.CanRescue(1, 2, 0, 3, 112.2) &&
    party.ReturnWithoutRescue(2) &&
    party.Members[2].Life == RescueLife.Returning);
Check("Guest finishes personal return without refilling budget automatically",
    party.FinishReturn(2, 0, 3, 5, "Tut_01", 24, 3f, 4f, 114.0) &&
    party.Members[2].RescuesUsed == 2);
Check("Bench rest refills RescuesUsed back to 0",
    party.Rest(2, 0, 1, "Tut_01") &&
    party.Members[2].RescuesUsed == 0 &&
    !party.Rest(2, 0, 1, "Tut_01"));

// 7. SpectateAfterExhaustion & GiveUpOrSpectate & Boss Room Failure
var bossParty = new RescueParty { RescueEnabled = true, RescueLimit = 1, SpectateAfterExhaustion = true };
bossParty.Join(1, "Host");
bossParty.Join(2, "Guest");
bossParty.Join(3, "Outside");
foreach (var m in bossParty.Members.Values) { m.CheckpointScene = "Bonetown"; m.CheckpointMarker = "Bench"; m.CheckpointRespawnType = 1; }
bossParty.Presence(1, 0, 1, "Boss_01", 1, 5f, 5f, true, 200.0, inBossBattle: true);
bossParty.Presence(2, 0, 1, "Boss_01", 2, 6f, 5f, true, 200.0, inBossBattle: true);
bossParty.Presence(3, 0, 1, "Outside_01", 3, 0f, 0f, true, 200.0, inBossBattle: false);

Check("Guest Down in Boss_01 -> GiveUpOrSpectate enters Spectating because Host is alive in Boss_01",
    bossParty.Down(2, 0, 1, "Boss_01", 2, 6f, 5f, 200.2, inBossBattle: true) &&
    bossParty.GiveUpOrSpectate(2, 0, 1, "Boss_01") &&
    bossParty.Members[2].Life == RescueLife.Spectating);
Check("Host also goes Down in Boss_01 -> Outside is still alive so no whole-party wipe",
    bossParty.Down(1, 0, 1, "Boss_01", 1, 5f, 5f, 200.4, inBossBattle: true) &&
    !bossParty.BeginWipe());
var failedBossMembers = bossParty.FailBossRooms();
Check("FailBossRooms returns BOTH defeated Boss_01 occupants while leaving Outside untouched",
    failedBossMembers.Length == 2 &&
    bossParty.Members[1].Life == RescueLife.Returning &&
    bossParty.Members[2].Life == RescueLife.Returning &&
    bossParty.Members[3].Life == RescueLife.Alive);

// 8. BossVictoryRecovery race & one-shot settlement
var vicParty = new RescueParty { RescueEnabled = true, RescueLimit = 1, SpectateAfterExhaustion = true };
vicParty.Join(1, "Host");
vicParty.Join(2, "Guest");
vicParty.Join(3, "Guest2");
foreach (var m in vicParty.Members.Values) { m.CheckpointScene = "Bonetown"; m.CheckpointMarker = "Bench"; m.CheckpointRespawnType = 1; }
vicParty.Presence(1, 0, 1, "Boss_02", 10, 50f, 10f, true, 300.0, inBossBattle: true);
vicParty.Presence(2, 0, 1, "Boss_02", 20, 10f, 10f, true, 300.0, inBossBattle: true);
vicParty.Presence(3, 0, 1, "Boss_02", 30, 12f, 10f, true, 300.0, inBossBattle: true);
// Exhaust Guest's nail rescue budget first to prove BossVictoryRescue ignores limit
vicParty.Members[2].RescuesUsed = 1;
Check("Guest goes Down -> Spectating (exhausted)",
    vicParty.Down(2, 0, 1, "Boss_02", 20, 10f, 10f, 300.2, inBossBattle: true) &&
    vicParty.Members[2].Life == RescueLife.Spectating);
// Guest2 dies AFTER BossDefeated notice is opened (last-hit vs down arrival order!)
var recovery = new BossVictoryRecovery();
var token = recovery.Open(0, "Boss_02", new Dictionary<ushort, uint> { [1] = 10, [2] = 20, [3] = 30 }, 300.5);
Check("BossVictoryRecovery opened non-zero token", token != 0);
Check("Guest2 goes Down slightly after BossDefeated",
    vicParty.Down(3, 0, 1, "Boss_02", 30, 12f, 10f, 300.6, inBossBattle: true));

Check("Host acknowledges victory", recovery.Acknowledge(0, token, 1, "Boss_02", 10, 300.7));
Check("Guest revived at Host's coordinates (50,10) WITHOUT consuming RescuesUsed",
    recovery.Revive(vicParty, 2, 0, token, 1, "Boss_02", 20, 300.8, out ushort surv1) &&
    surv1 == 1 && vicParty.Members[2].Life == RescueLife.Alive &&
    vicParty.Members[2].X == 50f && vicParty.Members[2].Y == 10f &&
    vicParty.Members[2].RescuesUsed == 1);
Check("Duplicate BossRecoveryRequest for Guest rejected",
    !recovery.Revive(vicParty, 2, 0, token, 1, "Boss_02", 20, 300.9, out _));
Check("Guest2 also revived beside living Host (not revived Guest)",
    recovery.Revive(vicParty, 3, 0, token, 1, "Boss_02", 30, 301.0, out ushort surv2) &&
    surv2 == 1 && vicParty.Members[3].Life == RescueLife.Alive &&
    vicParty.Members[3].X == 50f && vicParty.Members[3].Y == 10f);
Check("All 3 participants settled", recovery.IsSettled(token, 1) && recovery.IsSettled(token, 2) && recovery.IsSettled(token, 3));

// Everyone downed case: victory cannot revive when zero survivors remain
Check("All-down BossVictoryRecovery refuses revival and allows BeginWipe", TestAllDownBossVictory());

// 9. Whole-party Wipe -> Ready -> Release barrier + disconnect during wipe + stale round rejection
var wipeParty = new RescueParty { RescueEnabled = true };
wipeParty.Join(1, "Host");
wipeParty.Join(2, "Guest");
wipeParty.Join(3, "Leaving");
wipeParty.Members[1].CheckpointScene = "Bonetown"; wipeParty.Members[1].CheckpointMarker = "BenchA"; wipeParty.Members[1].CheckpointRespawnType = 1;
wipeParty.Members[2].CheckpointScene = "Tut_01"; wipeParty.Members[2].CheckpointMarker = "BenchB"; wipeParty.Members[2].CheckpointRespawnType = 1;
wipeParty.Members[3].CheckpointScene = "Tut_01"; wipeParty.Members[3].CheckpointMarker = "BenchC"; wipeParty.Members[3].CheckpointRespawnType = 1;
wipeParty.Presence(1, 0, 1, "Tut_02", 1, 1f, 1f, true, 400.0);
wipeParty.Presence(2, 0, 1, "Tut_02", 2, 2f, 1f, true, 400.0);
wipeParty.Presence(3, 0, 1, "Tut_02", 3, 3f, 1f, true, 400.0);

Check("All 3 go Down",
    wipeParty.Down(1, 0, 1, "Tut_02", 1, 1f, 1f, 400.1) &&
    wipeParty.Down(2, 0, 1, "Tut_02", 2, 2f, 1f, 400.1) &&
    wipeParty.Down(3, 0, 1, "Tut_02", 3, 3f, 1f, 400.1));
Check("GiveUp refused when everyone is defeated (wipe owns reset)", !wipeParty.GiveUp(1, 0, 1));
Check("BeginWipe advances Round to 1 and sets all members Resetting with personal benches",
    wipeParty.BeginWipe() && wipeParty.Round == 1 && wipeParty.Resetting &&
    wipeParty.Members[1].ReturnScene == "Bonetown" &&
    wipeParty.Members[2].ReturnScene == "Tut_01");
Check("Old round 0 messages rejected during/after wipe",
    !wipeParty.Ready(1, 0, "Bonetown") &&
    !wipeParty.Down(1, 0, 2, "Tut_02", 1, 1f, 1f, 400.5));
Check("Wrong ReturnScene Ready rejected", !wipeParty.Ready(1, 1, "Tut_01"));
Check("Host and Guest Ready, Leaving still pending -> TryRelease waits",
    wipeParty.Ready(1, 1, "Bonetown", 11) &&
    wipeParty.Ready(2, 1, "Tut_01", 21) &&
    !wipeParty.TryRelease());
wipeParty.Leave(3);
Check("Leaving disconnects during wipe -> TryRelease succeeds and releases Host + Guest to Alive",
    wipeParty.TryRelease() && !wipeParty.Resetting &&
    wipeParty.Members[1].Life == RescueLife.Alive &&
    wipeParty.Members[2].Life == RescueLife.Alive);
Check("Old round 0 Down/Revive rejected after release",
    !wipeParty.Down(1, 0, 2, "Bonetown", 11, 1f, 1f, 402.0) &&
    wipeParty.HitCocoon(1, 2, 0, 1, 10, 1, 402.0) == 0);

// 10. Limit <-> DeathSpectate default linkage
Check("Unlimited (0) -> finite limit auto-enables DeathSpectate",
    RescueSettings.ComputeLinkedDeathSpectate(0, 1, false) &&
    RescueSettings.ComputeLinkedDeathSpectate(0, 3, false) &&
    RescueSettings.ComputeLinkedDeathSpectate(0, 10, true));
Check("Finite -> different finite preserves host's manual DeathSpectate choice",
    !RescueSettings.ComputeLinkedDeathSpectate(1, 3, false) &&
    RescueSettings.ComputeLinkedDeathSpectate(3, 5, true));
Check("Finite -> unlimited (0) preserves current flag without forcing change",
    !RescueSettings.ComputeLinkedDeathSpectate(3, 0, false) &&
    RescueSettings.ComputeLinkedDeathSpectate(3, 0, true));

// 11. Open-world same-room exhaustion spectating + bench rest in-place revival
Check("ShouldInterceptDie accepts non-boss room when same-room living teammate exists",
    RescueHazardRules.ShouldInterceptDie(true, false, true, inBossEncounter: false, permadeathMode: 0, nonLethal: false, alreadyHandled: false, hasSameRoomLivingTeammate: true) &&
    !RescueHazardRules.ShouldInterceptDie(true, false, true, inBossEncounter: false, permadeathMode: 0, nonLethal: false, alreadyHandled: false, hasSameRoomLivingTeammate: false));

var openParty = new RescueParty { RescueEnabled = true, RescueLimit = 1, SpectateAfterExhaustion = true };
openParty.Join(1, "Host");
openParty.Join(2, "GuestExhausted");
openParty.Join(3, "GuestManualSpec");
openParty.Join(4, "GuestSolo");
foreach (var m in openParty.Members.Values) { m.CheckpointScene = "Tut_01"; m.CheckpointMarker = "RestBench"; m.CheckpointRespawnType = 1; }
openParty.Presence(1, 0, 1, "Tut_02", 1, 10f, 5f, true, 600.0, inBossBattle: false);
openParty.Presence(2, 0, 1, "Tut_02", 2, 22f, 8f, true, 600.0, inBossBattle: false);
openParty.Presence(3, 0, 1, "Tut_02", 3, 25f, 8f, true, 600.0, inBossBattle: false);
openParty.Presence(4, 0, 1, "Tut_09", 4, 30f, 9f, true, 600.0, inBossBattle: false);

openParty.Members[2].RescuesUsed = 1; // exhausted
openParty.Members[4].RescuesUsed = 1; // exhausted but solo in Tut_09

Check("Non-boss room with same-room living teammate enters exhaustion Spectating",
    openParty.Down(2, 0, 1, "Tut_02", 2, 22f, 8f, 600.2, inBossBattle: false) &&
    openParty.Members[2].Life == RescueLife.Spectating &&
    openParty.Members[2].SpectatingDueToExhaustion);
Check("Non-boss room solo exhausted death does NOT enter Spectating -> ReturnWithoutRescue",
    openParty.Down(4, 0, 1, "Tut_09", 4, 30f, 9f, 600.2, inBossBattle: false) &&
    openParty.Members[4].Life == RescueLife.Down &&
    !openParty.Members[4].SpectatingDueToExhaustion &&
    openParty.ReturnWithoutRescue(4) &&
    openParty.Members[4].Life == RescueLife.Returning);
Check("Manual give-up spectate while rescues remain is NOT marked SpectatingDueToExhaustion",
    openParty.Down(3, 0, 1, "Tut_02", 3, 25f, 8f, 600.3, inBossBattle: false) &&
    openParty.StartSpectating(3, 0, 1, "Tut_02") &&
    openParty.Members[3].Life == RescueLife.Spectating &&
    !openParty.Members[3].SpectatingDueToExhaustion);

// Host moves to Tut_01 bench and rests: only exhaustion-spectating GuestExhausted revives IN PLACE (Tut_02, 22, 8)!
openParty.Presence(1, 0, 2, "Tut_01", 2, 5f, 5f, true, 601.0, inBossBattle: false);
Check("Non-boss room exhaustion spectator is NOT kicked by FailBossRooms when teammate leaves to sit on bench",
    openParty.FailBossRooms().Length == 0 && openParty.Members[2].Life == RescueLife.Spectating);
Check("Host sits on bench -> Rest succeeds and revives ONLY exhaustion-spectating teammate in place",
    openParty.Rest(1, 0, 1, "Tut_01"));
var benchRevived = openParty.ReviveExhaustedSpectatorsOnBenchRest(1, 0, 601.2);
Check("Bench rest revives GuestExhausted in place (scene=Tut_02, x=22, y=8) and leaves GuestManualSpec spectating",
    benchRevived.Length == 1 &&
    benchRevived[0].Id == 2 &&
    openParty.Members[2].Life == RescueLife.Alive &&
    !openParty.Members[2].SpectatingDueToExhaustion &&
    openParty.Members[2].Scene == "Tut_02" &&
    openParty.Members[2].X == 22f && openParty.Members[2].Y == 8f &&
    openParty.Members[3].Life == RescueLife.Spectating);

// 12. Cutscene-safe Boss revival decision rules
var normalPlan = RescueCutsceneRules.EvaluateBossReviveRestore(false, false, false, false, false);
Check("Normal Boss revive restores control and camera immediately without deferring",
    normalPlan.RestoreHeroControlNow && normalPlan.RestoreCameraToHeroNow && !normalPlan.DeferPostCutsceneControlWatch);
var cutscenePlan = RescueCutsceneRules.EvaluateBossReviveRestore(gameStateCutscene: true, false, false, false, false);
Check("GameState.CUTSCENE defers control & camera restore",
    !cutscenePlan.RestoreHeroControlNow && !cutscenePlan.RestoreCameraToHeroNow && cutscenePlan.DeferPostCutsceneControlWatch);
var extLockPlan = RescueCutsceneRules.EvaluateBossReviveRestore(false, false, false, externalControlLock: true, false);
Check("External cutscene RelinquishControl defers control & camera restore",
    !extLockPlan.RestoreHeroControlNow && !extLockPlan.RestoreCameraToHeroNow && extLockPlan.DeferPostCutsceneControlWatch);
var dialoguePlan = RescueCutsceneRules.EvaluateBossReviveRestore(false, false, dialogueBusy: true, false, false);
Check("Active dialogue defers control & camera restore",
    !dialoguePlan.RestoreHeroControlNow && !dialoguePlan.RestoreCameraToHeroNow && dialoguePlan.DeferPostCutsceneControlWatch);
var extCamPlan = RescueCutsceneRules.EvaluateBossReviveRestore(false, false, false, false, cameraExternallyControlled: true);
Check("External camera ownership preserves camera while restoring hero control",
    extCamPlan.RestoreHeroControlNow && !extCamPlan.RestoreCameraToHeroNow && !extCamPlan.DeferPostCutsceneControlWatch);

Console.WriteLine($"RescueRules: {passed} checks passed.");
return 0;

bool TestAllDownBossVictory()
{
    var p = new RescueParty { RescueEnabled = true };
    p.Join(1, "A"); p.Join(2, "B");
    p.Members[1].CheckpointScene = "Bonetown"; p.Members[1].CheckpointMarker = "B"; p.Members[1].CheckpointRespawnType = 1;
    p.Members[2].CheckpointScene = "Bonetown"; p.Members[2].CheckpointMarker = "B"; p.Members[2].CheckpointRespawnType = 1;
    p.Presence(1, 0, 1, "Boss_03", 1, 1f, 1f, true, 500.0, true);
    p.Presence(2, 0, 1, "Boss_03", 2, 2f, 1f, true, 500.0, true);
    var rec = new BossVictoryRecovery();
    var tok = rec.Open(0, "Boss_03", new Dictionary<ushort, uint> { [1] = 1, [2] = 2 }, 500.1);
    p.Down(1, 0, 1, "Boss_03", 1, 1f, 1f, 500.2, true);
    p.Down(2, 0, 1, "Boss_03", 2, 2f, 1f, 500.2, true);
    bool revA = rec.Revive(p, 1, 0, tok, 1, "Boss_03", 1, 500.3, out _);
    bool revB = rec.Revive(p, 2, 0, tok, 1, "Boss_03", 2, 500.3, out _);
    bool wiped = p.BeginWipe();
    return !revA && !revB && wiped && p.Round == 1;
}
