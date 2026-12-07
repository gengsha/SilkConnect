# SilkConnect development

Use the local Steam installation to inspect the target runtime and resolve references. Keep binaries, personal saves, and installed plugins outside Git. Use isolated profiles and disposable saves for runtime probes and multiplayer tests.

Use `scripts/Get-OptionalTool.ps1` to look up optional executables such as `ilspycmd`. Inspect scene bundles with `scripts/silksong_assets.py` or its `open_scene_bundle` helper to use the Unity version from the selected Steam installation.

Use PowerShell argument arrays and literal paths on Windows. Use `scripts/Find-Source.ps1` with directory paths and `-Glob` for source searches. It accepts an empty search result and surfaces genuine search errors. Reuse `scripts/Read-GameIL.ps1` for CIL, `scripts/Read-JsonLines.ps1` for JSON Lines, and `scripts/silksong_assets.py --typetree` for scene object data. Save multi-step probes as scripts and check PowerShell edits with `scripts/Test-ScriptSyntax.ps1`. Run `scripts/Test-DevTools.ps1 -WithGameAssets` after changing the command wrappers or asset probes.

Use the sibling `E:/projects/hollowConnect` as a design reference. The handoff is `E:/projects/hollowConnect/docs/technical/SILKSONG-COOP-PORT.md`; the source baseline is tag `v0.3.3`. Record provenance and licensing for any reused code.

Validate with the smallest check first: build, plugin startup, then an isolated gameplay or local multiplayer smoke test. Record the build identity, logs, and the game version for runtime results. For Boss testing, enter from a test save through the native scene transition.

## Active workspace and context boundary

- The active project root is `E:/projects/SilkConnect`; use it as the only project workspace. The merged source baseline is copied here from `E:/projects/SilkConnect-perf-fix` at commit `bc9fd0f3d7a35f3b45981d1a36e78a4e98c8b1ce`; do not reopen the retired sibling worktree unless recovery is explicitly requested.
- Keep only `test-runtime/Host`, `test-runtime/Guest`, and `test-runtime/ThirdClient` as local game slots. They are copied from Steam with `StreamingAssets` hard-linked; do not create per-profile full game copies under `artifacts/profiles`.
- Disposable runtime profiles and bounded run logs belong under `artifacts/profiles`; retain at most the latest three run directories per profile. Never recursively inspect generated artifacts during issue triage.
- The selected release anchor is `artifacts/releases/SilkConnect-0.1.0-test-coop-performance-fix-windows.zip` with SHA-256 `0BB06959A614CB933CA7FE9D150BB5553BEAB4D7C940E138DDFF669B4F931261`; its contents target game version 1.0.30000 / Steam build 22479045 / protocol 58.
- `bin/`, `obj/`, `__pycache__/`, test-runtime logs, and generated run folders are disposable outputs. Recreate only for the smallest focused build or test; do not treat them as source evidence.
- Test budget: unless explicitly authorized, run only the reported scenario and at most one additional object/scenario using the same path. If runtime is blocked, stop retrying and use focused static/dry-run validation.
