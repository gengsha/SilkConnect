# Progress catalog gap completion record, 2026-12-01

This standalone record tracks the parallel `Progress/` catalog completion work
done alongside the active 2026-12-01 combat modules without modifying `Combat/*`,
`Room/*`, `SilkConnect.TestHarness/*`, `tests/RoomRules/*`, `SilkConnect.csproj`,
`docs/TODO.md`, or `docs/COOP-VERIFICATION.md`.

## Target runtime identity

- Local Steam game: `1.0.30000`, build `22479045`, Unity `6000.0.50f1-uum-100966-branch1`.
- `Assembly-CSharp.dll` SHA-256: `70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB`.
- `Assembly-CSharp.dll` MVID: `d16b7df8-836a-4f56-9471-1c32983a4eee`.
- Reused static scan evidence (read-only, no full-game rescan):
  - `docs/game-scan-prompts/results/02-abilities-crests/20261130T153814Z-4b8e2d15/`
  - `docs/game-scan-prompts/results/03-maps-transport-benches/20261130T153814Z-c6d9e042/`
  - `docs/game-scan-prompts/results/04-fleas-caravan/20261130T153917Z-65abff64/`

## Implemented scope (27 new `ProgressId`s, zero renumbering)

### 1. Remaining 14 non-Shakra world maps (`400..413`, completing 28/28 `Has*Map`)

- Files: `src/SilkConnect/Progress/ProgressCatalog.cs`, `src/SilkConnect/Progress/WorldMapProgress.cs`,
  `src/SilkConnect/Progress/FacilityProgress.cs`, `src/SilkConnect/Progress/ProgressRuntime.cs`.
- Registered all 14 `PlayerDataCollectable` map assets from `/fakecollectables.bundle`
  (`Assets/Data Assets/Collectables/Fake Collectables/<Asset>.asset`), covering both fixed
  map pickups (`Under_16`, `Abyss_12`, `Clover_20`, `Cog_Bench`, `Weave_12`, `Aqueduct_07`,
  `Slab_20`, plus alternate `Tube_Hub` pickup for `MapCradle`) and paid Map Machines
  (`Song_19_entrance`, `Hang_06b`, `Cradle_02`, `Arborium_11`, `Ward_01`, `Library_04`,
  `Bellway_City`, `Song_01b`).
- Remote grant sets `PlayerData.<Has*Map>`, refreshes map availability via `GameMap.SetupMap(false)`
  (preserving local room exploration ink), calls `CheckMapAchievements()` and
  `CollectableItemManager.IncrementVersion()`, queues the native `PlayerDataCollectable`
  popup after save commit, disables any in-scene `Inert` Map Machine (`ACTIVATED -> Disabled`),
  and deactivates any in-scene fixed map `CollectableItemPickup` (plus `PersistentBoolItem` when present).
- Same-source fee skip (`AfterInactiveYesText` + `BeforeTakeCurrency`) and busy gating (`IsBuying`)
  cover Map Machine `Unlock Behaviour` prompts (`toll_dish_sub`), and `BeforeNativePickup` skips
  duplicate fixed map pickups when already owned.

### 2. Citadel pneumatic tube stations (`420..425`, 6/6 paid `Unlocked*Tube` stations)

- Files: `src/SilkConnect/Progress/ProgressCatalog.cs`, `src/SilkConnect/Progress/FacilityProgress.cs`,
  `src/SilkConnect/Progress/ProgressRuntime.cs`.
- Registered all 6 paid stations counted by `GameManager.CheckTubeAchievements()` (`TUBES_FULL`, 6/6)
  and `PlayerData.UnlockedAnyTube`:
  `TubeChoralChambers` (`Song_01b` / `UnlockedSongTube`),
  `TubeUnderworks` (`Under_22` / `UnlockedUnderTube`),
  `TubeGrandBellway` (`Bellway_City` / `UnlockedCityBellwayTube`),
  `TubeHighHalls` (`Hang_06b` / `UnlockedHangTube`),
  `TubeSongclave` (`Song_Enclave_Tube` / `UnlockedEnclaveTube`),
  `TubeMemorium` (`Arborium_Tube` / `UnlockedArboriumTube`).
- Verified from scene typetrees that `Tube_Hub`'s `City Travel Tube` (`Tube Travel`) and
  `tube_toll_machine` (`Unlock Behaviour`) have an empty `Unlocked PD Bool`, which routes
  natively to `Start Open` / `Disabled` by default (`u0004` resolved; intentionally not registered).
- Remote apply sets `Unlocked*Tube`, calls `GameManager.CheckTubeAchievements()`, disables an
  in-scene `Inert` `tube_toll_machine` (`ACTIVATED -> Disabled`), and unlocks an in-scene
  `City Travel Tube` in `Wait For Unlock` (`UNLOCK -> Unlock Open -> Unlock -> Idle`).
- Open-confirmation same-source fee skip (`AfterInactiveYesText` + `BeforeTakeCurrency`) and
  busy gating (`IsBuying`) cover `tube_toll_machine`'s `Prompt` (`toll_dish_sub`) and retract states.

### 3. Special flea rescues (`430..432`, completing 30/30 `FleasCollected Target`)

- Files: `src/SilkConnect/Progress/ProgressCatalog.cs`, `src/SilkConnect/Progress/FleaProgress.cs`,
  `src/SilkConnect/Progress/ProgressRuntime.cs`.
- Generalized `FleaSource` with an optional explicit `Flag` override and registered the 3
  non-scene-template `pdBools` sources counted by `QuestTargetPlayerDataBools`:
  - `FleaCaravanLech` (`Greymoor_24` / `CaravanLechSaved`)
  - `FleaTroupeHunterWild` (`Bellway_Aqueduct` / `MetTroupeHunterWild`)
  - `FleaGiantFlea` (`Arborium_08` / `tamedGiantFlea`)
- Added `SharedItemProgress.CanApplyRemote(manager, player)` guard to `FleaProgress.TryGrant`
  alongside the existing local-scene deferral and `FleasCollectedTargetOrder` rollback.
  Native `QuestTargetPlayerDataBools.CheckAchievements()` automatically updates achievements
  and appends the `pdBools` index to `FleasCollectedTargetOrder`.

### 4. Story/progression-gated permanent abilities (`440..443`)（历史快照）

> 本节记录 2026-12-01 的旧策略，不代表当前行为。2026-12-10 的 1C 修复已将 `DriftersCloak` 改为即时能力共享，并将 `Brolly Get` 改为本地接取、房间完成事实驱动的 `AcceptGatedSettle`。

- File: `src/SilkConnect/Progress/ProgressCatalog.cs`.
- Registered 4 remaining permanent abilities in `ProgressCatalog.GatedAbilities` (per-save
  eligibility receipt only; native flag stays local until the save's vanilla grant sequence,
  following Protocol 18). This was later superseded for `DriftersCloak`:
  - `DriftersCloak` (`hasBrolly`, receipt `Bone_East_Umbrella/DriftersCloakEligibility`) —
    historical eligibility-only behavior; current code publishes both the immediate ability claim
    and the `Brolly Get` completion fact, while preserving the receipt for story-gate safety.
  - `NeedleStrike` (`hasChargeSlash`, receipt `Room_Pinstress/NeedleStrikeEligibility`) —
    read by `GameManager.TimePasses()` (`pinstressStoppedResting`, `pinstressInsideSitting`,
    Act 3 `pinstressQuestReady`) and `Room_Pinstress` NPC state machines.
  - `ElegyOfTheDeep` (`hasNeedolinMemoryPowerup`, receipt `Tut_04/ElegyOfTheDeepEligibility`) —
    requires `hasNeedolin` and gates Act 3 deep memory zones.
  - `BeastlingCall` (`UnlockedFastTravelTeleport`, receipt `Bellway_Centipede_Arena/BeastlingCallEligibility`) —
    requires Act 3 Bell Eater defeat and gates `StagTravel` / Bellway NPC state machines.

## Verification evidence

1. **Static metadata verification**:
   - All 27 newly referenced `PlayerData` fields confirmed present as `System.Boolean` in
     `Assembly-CSharp.dll` (`playerdata-fields.json` from scan `02-abilities-crests`).
   - Exact Unity scene casing verified against `scenes-22479045.sqlite` (notably `Cog_Bench`).
   - PowerShell script syntax verified via `scripts/Test-ScriptSyntax.ps1`:
     `scripts/Test-ProgressCatalogGaps.ps1` passed.

2. **Standalone rule tests (`tests/ProgressRules/ProgressRules.csproj`)**:
   - `dotnet run --project tests/ProgressRules/ProgressRules.csproj -c Release`:
     **114 checks passed** (enum completeness/uniqueness, 28/28 maps, multi-scene matching,
     6/6 tubes excluding `Tube_Hub`, 30/30 fleas, 8/8 gated abilities preserving Protocol 16–18
     receipts, `ProgressLedger` merge/dedup for all 27 new IDs).

3. **Isolated Release compilation (both `WITH_SSMP` and non-SSMP)**:
   - Both configurations built cleanly with `0` warnings and `0` errors (`TreatWarningsAsErrors=true`)
     into isolated scratch intermediate/output directories.

4. **Paired silent muted Silksong multiplayer smoke test (`scripts/Test-ProgressCatalogGaps.ps1`)**:
   - Profiles: isolated `pgaps-a` (host, slot 1) and `pgaps-b` (guest, slot 2), port `49207`.
   - Build identity:
     - `SilkConnect.dll` SHA-256: `F4FC8905A21D114F133A97D95B7B203208615D192580900193D5CA706122B26F`
     - `SilkConnect.TestHarness.dll` SHA-256: `E2C02982001791FC02592DC619579F95F1D5CF6444773A0FDF3A6F9483D0A4DD`
   - Evidence report: `artifacts/progress-gaps/20261201-130248-444-87fbc252/report.json` (`status: "passed"`).
   - Verified runtime assertions (zero SilkConnect warnings/errors in BepInEx logs):
     - `TubeChoralChambers` (`Song_01b`): `UnlockedSongTube` `false -> true`, `tube_toll_machine`
       `Inert/active=true -> active=false`, `City Travel Tube` `Wait For Unlock -> Idle` live in-scene.
     - `MapChoralChambers` (`Song_01b`): `HasHallsMap` `false -> true`, `Map Machine (2)` `Inert -> Disabled`
       live in-scene, native Addressables popup `name="圣咏殿地图" sprite=Shop_map_icon__0012_halls_new`.
     - `MapAbyss` (`Abyss_12`): `HasAbyssMap` `false -> true`, `Get Map Inspect` `active=true -> active=false`
       live in-scene, native Addressables popup `name="深渊地图" sprite=Shop_map_icon__weavehome`.
     - `FleaCaravanLech`: remote grant in `Abyss_12` set `CaravanLechSaved=true` and committed.
      - `DriftersCloak`: host native `hasBrolly=true` propagated `DriftersCloak`; current guest behavior records
        `SilkConnect / Bone_East_Umbrella/DriftersCloakEligibility = true` and applies `hasBrolly = true`.
      - Guest restart + save reload + room reconnect: all claims persisted cleanly, `hasBrolly` remained `true`,
       and `duplicateGrants` was empty (`0` duplicate grants or popups on replay).

## Remaining acceptance boundaries (not claimed complete by this smoke)

- Individual live playthrough of the remaining 12 world maps, remaining 5 tube stations,
  open-prompt zero-rosary fee-skip interaction on `tube_toll_machine` and `Map Machine`,
  native local rescue flows for `MetTroupeHunterWild` and `tamedGiantFlea`, and native local
  grant sequences for `NeedleStrike` / `ElegyOfTheDeep` / `BeastlingCall`
  remain for the full end-to-end regression pass after combat work converges.
- `tests/ProgressRules` can be merged into `tests/RoomRules` and this summary folded into
  `docs/TODO.md` / `docs/COOP-VERIFICATION.md` once the active combat edits stop touching those files.
