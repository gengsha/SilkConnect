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
