# Test runtime slots

The local game copies live under `test-runtime/` and are excluded from Git. Keep exactly three fixed slots: `Host`, `Guest`, and `ThirdClient`. Prepare missing slots from the selected Steam installation with:

```powershell
pwsh -NoProfile -File scripts/Prepare-TestRuntime.ps1
```

By default, the setup script keeps existing marked slots. It excludes `.SilkConnectBackups`, BepInEx plugins/config/cache, and log/temp files. The large `Hollow Knight Silksong_Data/StreamingAssets` tree is NTFS-hardlinked to the Steam installation and shared among the three slots; treat those assets as immutable. Other game files are independent copies. The test copies have Unity's `single-instance=` setting removed so local multiplayer instances can start side by side.

## After a Steam game-data update

Old hard links can still point to the previous build even when the game DLL is current. After updating `game-target.json`, stop the test clients and refresh the fixed slots together:

```powershell
pwsh -NoProfile -File scripts/Prepare-TestRuntime.ps1 -RefreshGameData
```

This stages a fresh `Hollow Knight Silksong_Data` directory, recreates the hard links from Steam, preserves the isolated company name, and keeps the previous data in `.data-previous-<id>` for recovery. It does not update the engine or BepInEx. If the engine changes, prepare fresh slots instead. Never copy over existing Steam hard links in place. `Start-Debug.ps1` checks the core assets, build metadata, and addressable catalog against the target before launch.

For independent boss/ordinary settings, in-room scaling and the native Mossbone Mother encounter, use `Test-DynamicHealth.ps1 -ScalingOnly`. For the ordinary-enemy check only, use `Test-DynamicHealth.ps1 -OrdinaryOnly` with a prepared Release build and the two initialized profiles. This runs the unscaled and scaled cases with the shared room launcher. Use `run_test_script` with `restoreSaves=true` to restore the case snapshots after shutdown.

## Launch and isolation

`scripts/Start-Debug.ps1` uses the fixed runtime slots instead of making a full game copy for every logical profile. By default, profile names ending in `-b` / `_b` (or containing `guest`, `client2`, `side-b`) use Guest; names ending in `-c` / `_c` (or containing `third`, `client3`, `side-c`) use ThirdClient; other names use Host. Prefer an explicit `-RuntimeSlot Host|Guest|ThirdClient` when naming is ambiguous. Only one process may use a physical slot at a time; an exclusive slot lock rejects collisions.

Save identity stays per logical profile. `globalgamemanagers` is patched to that profile's isolated Unity company name; `BepInEx/config` and `BepInEx/plugins` resolve to profile-owned directories through junctions. The normal test startup verifies the game build hashes and checks that Steam integration is absent from the test copy.

## Window visibility, audio, and rendering

- All isolated tests launch **visible normal windows** (`-WindowStyle Normal`, default `1280x720`, customizable via `Start-Debug.ps1 -ScreenWidth/-ScreenHeight`) so the user can watch runs live and report visual anomalies immediately. Game windows are never hidden.
- Audio starts **muted in-process** (`AudioListener.volume = 0`, never Unity `-noaudio`). Focusing any running test window and pressing **`F7`** (configurable via `TestRuntime.AudioToggleKey` in `org.silkconnect.probe.cfg` or `--silkconnect-audio-toggle-key`) toggles live audio for that focused window only, while unfocused sibling windows remain muted.
- `DebugWarp` clears residual `CameraBlurPlane` blur, `ForceCameraAspect` FOV offset, and `AudioListener.pause` across debug warps, session resets, and `bindCutscenePlayed=true` state updates so warping out of `Tut_01` (`Tutorial Intro Cutscene`) never leaves scenes blurred.

## Skin manager checks

```powershell
./scripts/Build.ps1 -Configuration Release -WithSSMP
./scripts/Test-Rules.ps1 -Suite SkinRules
./scripts/Test-Rules.ps1 -Suite RoomRules -Filter SkinTextureBudget
dotnet run -c Release --project tests/SkinRules -- --perf
./scripts/Test-Skins.ps1 -HostProfile Host -GuestProfile Guest -InstalledSamples -MaxSwitchFrameMs 150
./scripts/Test-Skins.ps1 -HostProfile Host -GuestProfile Guest -InstalledSamples -BudgetPressure
./scripts/Test-Skins.ps1 -HostProfile Host -GuestProfile Guest -InstalledSamples -DefaultPeer
./scripts/Test-Skins.ps1 -HostProfile Host -GuestProfile Guest -InstalledSamples -PreviewReceipts -SampleSeconds 8
./scripts/Test-Skins.ps1 -HostProfile Host -GuestProfile Guest -InstalledSamples -Variants
./scripts/Test-Skins.ps1 -HostProfile Host -GuestProfile Guest -InstalledSamples -VisibilityTheme
pwsh -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-Skins.ps1 -InstalledSamples -Rescan -HostProfile cadence-world-a -GuestProfile cadence-world-b
pwsh -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-Skins.ps1 -InstalledSamples -Lifecycle -HostProfile cadence-world-a -GuestProfile cadence-world-b
```

`--perf` runs 3 warmups and 21 measured batches. It reports median and p95 of batch time per operation and checks managed allocations on the calling thread. The synthetic 4 MiB library uses PNG headers and filler for discovery, ZIP reads and fingerprinting. The game run measures actual texture loading and rendering.

`-InstalledSamples` reads four directories under `BepInEx/plugins/SilkConnect/Skins` in the selected Steam installation: `05.吸血鬼`, `Vampire Hornet Skin 1.1-856-1-1-1766003069`, `StarrySpider` and `Fiendlords PureVessle`. Use initialized isolated profiles with teammate skins enabled and full theme off. The host sees the Chinese Vampire, StarrySpider and PureVessle packs. The guest sees the English Vampire and StarrySpider. The original Miyabi sample set remains available via `-HostSkinRoots` and `-GuestSkinRoots` (semicolon-separated paths, replacing StarrySpider with Miyabi on both sides).

In `Tut_02` both clients record Unity frame intervals for native gameplay, simultaneous skin selection, steady gameplay and the host's switch to PureVessle. Each window lasts 8 seconds by default (`-SampleSeconds` accepts 3 to 10). Both switch windows must include the corresponding application logs. Choose a long enough window for the installed packs. `-MaxSwitchFrameMs` enforces the longest frame on each client during both switches. The steady check requires the 60 FPS cap, a native baseline of at least 20 FPS, at least 85% of that baseline and p95 frame time at most `max(25 ms, 1.5 × native p95)`.

The first PureVessle selection must reach all four body atlases, including `Knight/atlas3.png` on `Airborne`, while the guest falls back to native for the host alone. The test also resets the host to native during a pending load and compares the resulting animation materials with the original baseline. Reports, traces and screenshots go to `artifacts/skins/<run>/`. Both clients quit before isolated saves are restored and verified.

`-BudgetPressure` runs a separate recovery check in the same room. It limits the host to 576 MiB for that process only. With StarrySpider already visible on the guest, the host selects PureVessle once. The host must defer `Knight:3`, show the native airborne material while blocked, then recover all four atlases automatically after the guest switches to default.

`-DefaultPeer` uses the installed `WP` directory on both clients. The host enables its local full theme and selects WP before the guest joins. The isolated harness asks SSMP to expand its avatar pool and verifies that the new avatar inherited all four WP body atlases before checkout. It tracks that same avatar when the guest joins, when the host resets to default, and when the host reapplies WP. At each step, both clients must show the host's current selection and the guest's original four body atlases in their correct slots. Reports include the live renderer before sampling, the animation materials, and screenshots from both clients.

`-PreviewReceipts` runs T7 and T6 together. Host has WP, StarrySpider and Fiendlords PureVessle; Guest has WP and StarrySpider. Start in `Tut_02` and `Tut_01`, then bring Guest to `Tut_02`. The runner checks both directions in the native menu, pauses and replays receipts, exercises the four visibility combinations, and samples the live renderer and all four body slots. It drives 15 native selector steps at a 100 ms target interval, measures both clients, and checks commits, withdrawal, reset and recovery. One intentional `ZZBrokenSkin` decode failure comes from a PNG with a header and end marker but no image data under the run's report directory. Use an 8-second window to allow the final WP load to complete. See the [skin plan](technical/SKIN-SYNC-PLAN.md) for the measured results and remaining coverage.

`-Variants` (T2) stages three subsets of the installed WP pack under `artifacts/skins/<run>/`. Each is named `Twin` and has the same four body atlases. Host can select either the body alone or the body with dagger and slash atlases. Guest starts with the body only and installs the second variant with an extra HUD atlas during play. The test checks the missing-variant message, live body materials, saved ID, remote slash, and restoration after switching back. The test samples the local dagger collection; a remote dagger during an attack needs a separate gameplay check.

`-VisibilityTheme` (T8) checks withdrawal before Guest joins, a private rescan, and all four combinations of watching and sharing. With WP on Host and StarrySpider on Guest, it toggles Host's full theme through the native menu. It compares loaded HUD and world material IDs and texture IDs, remote load counts, announcement counts and visible opacity at 50% and 100%. Both new scenarios separate the players in `Tut_02` before recording screenshots and sampling animation materials. Run each scenario separately without `-MaxSwitchFrameMs`.

### Rescan and restart (T3)

Use `-Rescan` alone with `-InstalledSamples` and two initialized profiles. The runner copies only `Knight/atlas0.png` through `atlas3.png` from WP and StarrySpider. All mutations, including moving a sample out of a watched folder to simulate uninstalling it, stay under `artifacts/skins/<run>/`. Each round starts visible, muted Host and Guest clients, verifies connection and room readiness, then separates the players in `Tut_02`.

1. Host selects `Current` (WP). Take the library offline, exclusively lock a secondary atlas during a preview, truncate a PNG, damage its header, remove one slot, add a corrupt ZIP and trigger a Unity decode failure. Verify that Host keeps the last good selection and that Guest retains all four body materials without a reload. Interrupt a preview with Rescan and a pending rescan with an explicit reset. Update `Current` to StarrySpider in place, install its missing counterpart on Guest, rename the selected folder, test two identical candidates, then move the selection while sharing is off. End with both players wearing and sharing different skins.
2. Restart both processes with the same profile config and roots. Guest's selected sample has a damaged atlas. Host must recover without selecting again. Guest must retain the saved ID, use native materials and publish no custom skin until the sample is repaired and rescanned. Uninstall each selected folder in turn; each owner must clear the setting and withdraw exactly once.
3. Restart again. Both players must still use the native appearance with empty saved IDs. No test step writes a selection to the config file. On a successful run, the two isolated skin settings end at default appearance, watching and sharing on, local full theme off.

The runner reads `artifacts/profiles/<profile>/BepInEx/config/org.silkconnect.skins.cfg` directly and compares it with the catalog, active and committed IDs, the native selector after reopening, and the peer's received name, fingerprint and matched ID. It saves gameplay screenshots before sampling the live renderer and animation slots, plus `scan-*.png` and `menu-*.png` for notices and the reopened menu. Check `report.json` for `status=passed`, empty `failures`, per-stage `cases` and `selectors`, and three `rounds`. Each round quits both clients, verifies each original snapshot and restored save, and records the exit codes, manifests and log paths before the next launch. Three rounds use the entire per-profile log retention window.

### Actions and avatar lifecycle (T4)

Run `-Lifecycle` alone with `-InstalledSamples` after a Release build with SSMP. Use the initialized Host and Guest profiles above. Both read WP and StarrySpider from the installed library. Host wears WP, Guest wears StarrySpider. Both packs provide `Knight` slots 0–3, `Knight Slash Cln` and `Hornet CrestWeapon Dagger Cln`. Keep full theme off, both directions of sharing on and the windows visible and muted.

In `Tut_02`, separate the players, enable Swift Step in the disposable fixtures, and use `input.route` for running, jumping, dashing and attacking. Equip Wanderer through `@state`, verify the selected crest and attack again. The optional RoomTest `traceSkin` flag records the native controller state, movement, live local and remote animations, renderers and active character effects. Look at `live-*.png` and `actions` in the report first. The subsequent `skin-frames` and `remote-skin-frames` probes exercise TK2D's per-sprite cache and all four body slots; those forced samples cannot establish that a player performed an action.

For the Hunter strike, check `SlashEffect` on `Slash` and `Slash(Clone)` against the owner's `Knight` atlas. For Wanderer, check both the `SlashAlt` body and `SlashEffect` against `Hornet CrestWeapon Dagger Cln`. The source definition of a shared clip can still reference the viewer's texture. `textureId` records what the renderer uses, `sourceId` records the shared definition and `nativeId` identifies the original TK2D atlas. Inspect `cases` for the separate `Knight Slash Cln` binding and the negotiated full fingerprints. Compare instance IDs only inside one process.

Continue with the same clients:

1. **Scene change.** Run right from the lower tile, jump at x≈143 to clear the step at x≈144.73, then cross `Tut_02/right1` into `Tut_01/left2`, Host first. Check `entries` for both native transitions. While apart both clients must discard the old confirmation and report `Waiting`. After Guest enters, both must confirm the skins with fresh tickets.
2. **Respawn.** Use the Guest slot 2 checkpoint fixture at `Bellshrine_Enclave`, then stage both players in `Tut_02`. Send lethal probe damage to Guest and give up through rescue. Check `death` for the down, returning and returned events, positive health and control after leaving the bench. Host must stay in `Tut_02` until Guest recovers. Bring Host to the bench scene and walk within view before checking both players again.
3. **Disconnect and reuse.** Pause Guest's outgoing receipts. Toggle viewing on Host and disconnect Guest during a new remote decode. Check `reconnect.interrupted`, the release log, and all four native textures in `reconnect.pool`. The RoomTest `skin-reuse` probe moves that inactive container to the front of SSMP's queue. Rejoin as `SilkReturn` with Host viewing off; verify the same container and body and reject the old receipt. For `nativeAttack`, Host must see native Guest body, dagger and slash while Guest sees WP. Expect `Disabled / Unknown` on Host and `Matched / Disabled` on Guest. Resume receipts and viewing, require a new connection and ticket, then repeat the Wanderer strike (`restoredAttack`) with both skins visible.

Check `report.json` for all seven paired `actions`, `status=passed`, empty `failures` and two clean exits in `rounds[0].restored`. The runner returns both selections to default and restores each isolated save from its own `before-test.dat` with SHA-256 verification. Keep the report directory's `live-*.png` copies; screenshot paths in the raw traces refer to the reusable runtime slots.

## Log and artifact bounds

A detached watchdog monitors each active run's Unity `Player.log`, event JSONL, and BepInEx log. If any one file exceeds 64 MiB, it writes `log-limit-exceeded.txt` in that run and stops only the corresponding game process. At each new launch, no more than two previous run directories are retained; together with the current run this caps retained runs at three per profile. Test scripts may keep their own explicitly requested evidence under `artifacts/`.

Inspect generated cleanup targets first:

```powershell
pwsh -NoProfile -File scripts/Clean-TestArtifacts.ps1
```

Apply only after reviewing the dry-run list:

```powershell
pwsh -NoProfile -File scripts/Clean-TestArtifacts.ps1 -Apply
```

This cleaner excludes fixtures, the selected release ZIP/checksum, source, docs, and the three test game slots. It does not erase Windows logs/history or game saves.
