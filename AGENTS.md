# SilkConnect development

Use the local Steam installation to inspect the target runtime and resolve references. Keep binaries, personal saves, and installed plugins outside Git. Use isolated profiles and disposable saves for runtime probes and multiplayer tests.

Use `scripts/Get-OptionalTool.ps1` to look up optional executables such as `ilspycmd`. Inspect scene bundles with `scripts/silksong_assets.py` or its `open_scene_bundle` helper to use the Unity version from the selected Steam installation.

Use PowerShell argument arrays and literal paths on Windows. Use `scripts/Find-Source.ps1` with directory paths and `-Glob` for source searches. It accepts an empty search result and surfaces genuine search errors. Reuse `scripts/Read-GameIL.ps1` for CIL, `scripts/Read-JsonLines.ps1` for JSON Lines, and `scripts/silksong_assets.py --typetree` for scene object data. Save multi-step probes as scripts and check PowerShell edits with `scripts/Test-ScriptSyntax.ps1`. Run `scripts/Test-DevTools.ps1 -WithGameAssets` after changing the command wrappers or asset probes.

Use the sibling `E:/projects/hollowConnect` as a design reference. The handoff is `E:/projects/hollowConnect/docs/technical/SILKSONG-COOP-PORT.md`; the source baseline is tag `v0.3.3`. Record provenance and licensing for any reused code.

Validate with the smallest check first: build, plugin startup, then an isolated gameplay or local multiplayer smoke test. Record the build identity, logs, and the game version for runtime results. For Boss testing, enter from a test save through the native scene transition.

## Active workspace and context boundary

- The active project root is `E:/projects/SilkConnect`; use it as the only project workspace.
- Keep only `test-runtime/Host`, `test-runtime/Guest`, and `test-runtime/ThirdClient` as local game slots. They are copied from Steam with `StreamingAssets` hard-linked; do not create per-profile full game copies under `artifacts/profiles`.
- Disposable runtime profiles and bounded run logs belong under `artifacts/profiles`; retain at most the latest three run directories per profile. Never recursively inspect generated artifacts during issue triage.
- The single source of truth for the active runtime target is `scripts/game-target.json` (currently Silksong `1.1.33404` / Steam build `27374781`), `src/SilkConnect/SilkConnect.csproj`, and `RoomPacket.Protocol` in `src/SilkConnect/Room/RoomPlugin.cs`. Historical reports under `docs/archive/` and legacy profile names are reference records only and must never override the installed target or block current-version work.
- `bin/`, `obj/`, `__pycache__/`, test-runtime logs, and generated run folders are disposable outputs. Recreate only for the smallest focused build or test; do not treat them as source evidence.
- Test budget: unless the user requests broader coverage, run the relevant build + unit rule suites and only the reported scenario plus at most one additional scenario on the same path.

## Visible, default-muted runtime test policy

Use [the dual-client gameplay testing standard](docs/DUAL-CLIENT-GAMEPLAY-TESTING.md) for scenario setup, map checks, fixture placement, and per-client assertions.

- **Always run tests visibly**: All isolated runtime tests must launch visible normal game windows (`-WindowStyle Normal`, default `1280x720`, PerMonitorV2 DPI-aware) so the user can watch the live flow and immediately record visual anomalies. Do not hide game windows (`-WindowStyle Hidden`, Win32 `ShowWindow(SwHide)`, or `MainWindowHandle == 0` checks). When the local `silkconnect-debug` MCP server (`scripts/silkconnect_mcp.py`) is connected, prefer its `run_test_script`, `session_ensure`, `run_suite`, and `restore_test_saves` tools for runtime tests so game windows appear directly on the user's interactive desktop.
- **Default muted + per-window focus audio toggle (`F7`)**: Keep test game audio muted at startup in-process via `AudioListener.volume = 0` (`ProbePlugin`, configurable via `TestRuntime.AudioToggleKey` / `--silkconnect-audio-toggle-key`). Never pass Unity `-noaudio` (which permanently disables the audio engine). When the user focuses a running test game window and presses **`F7`**, toggle live audio for **that focused window only** while unfocused sibling windows remain muted.
- **Sharp, non-blurry test rendering**: Do not run tests at tiny blurred resolutions (e.g. `640x360`). `SilkConnect.TestHarness` (`DebugWarp`) clears residual `CameraBlurPlane` blur (`Spacing`/`Vibrancy`/`MaskLerp`), `ForceCameraAspect` FOV offset, and `AudioListener.pause` on debug warps, session resets, and `@state` (`bindCutscenePlayed=true`) so warping out of `Tut_01` (`Tutorial Intro Cutscene`) never leaves scenes blurred.
- **Scenario reuse, isolation, and clean restoration**: Reuse existing scenario runners, fixed slots (`Host`, `Guest`, `ThirdClient`), isolated profiles that have completed first-run setup (never change game/system language or add language automation), test saves, RPC paths, and assertions. Isolated RoomTest harness commands work directly on visible windows without temporary source edits; never broaden harness exceptions to normal gameplay. Watch for PowerShell case-insensitive variable collisions (e.g. `$Visible` vs `$visible`; use distinct local names such as `$visibleObjects`). After runs that snapshot `before-test.dat`, quit clients cleanly via the normal command, restore each isolated save from `before-test.dat` to the storage path in `run.json`, verify the restored file, and retain logs/evidence.

## Working discipline and subagent boundaries

- Inspect working-tree status before editing and preserve unrelated existing changes. Keep changes focused on the task; if stale tests or outdated test-script defaults directly block the current task on the active DLC target, update them cleanly rather than stalling on historical docs.
- Verify with the smallest meaningful proof first: Release build + relevant rule suites, then focused visible runtime checks with explicit observable pass criteria. A build or test passes only when exit status and required assertions pass.
- Do not commit, merge, push, clean generated data, or revert user changes unless explicitly requested.
- When delegating work to a subagent, give it a clear bounded scope (goal, files/components, verification command, pass criteria) so it does not run unrelated suites or widen the architecture unprompted.

## Global PowerShell invocation rule

- The outer command shell may be Git Bash/MSYS, which expands dollar variables, backticks, and command substitutions inside double-quoted arguments before PowerShell receives them. Never pass dollar-containing PowerShell code inline inside a Bash double-quoted command.
- For multi-step or dollar-heavy PowerShell, write a .ps1 outside the directory being inspected (normally the temporary directory) and invoke it with powershell -NoProfile -ExecutionPolicy Bypass -File <path>. Otherwise use Bash single quotes for the payload or EncodedCommand. Verify the resulting state; a zero exit code alone does not prove the intended operation occurred.
