# SilkConnect development

Use the local Steam installation to inspect the target runtime and resolve references. Keep binaries, personal saves, and installed plugins outside Git. Use isolated profiles and disposable saves for runtime probes and multiplayer tests.

Use `scripts/Get-OptionalTool.ps1` to look up optional executables such as `ilspycmd`. Inspect scene bundles with `scripts/silksong_assets.py` or its `open_scene_bundle` helper to use the Unity version from the selected Steam installation.

Use PowerShell argument arrays and literal paths on Windows. Use `scripts/Find-Source.ps1` with directory paths and `-Glob` for source searches. It accepts an empty search result and surfaces genuine search errors. Reuse `scripts/Read-GameIL.ps1` for CIL, `scripts/Read-JsonLines.ps1` for JSON Lines, and `scripts/silksong_assets.py --typetree` for scene object data. Save multi-step probes as scripts and check PowerShell edits with `scripts/Test-ScriptSyntax.ps1`. Run `scripts/Test-DevTools.ps1 -WithGameAssets` after changing the command wrappers or asset probes.

Use the sibling `E:/projects/hollowConnect` as a design reference. The handoff is `E:/projects/hollowConnect/docs/technical/SILKSONG-COOP-PORT.md`; the source baseline is tag `v0.3.3`. Record provenance and licensing for any reused code.

Validate with the smallest check first: build, plugin startup, then an isolated gameplay or local multiplayer smoke test. Record the build identity, logs, and the game version for runtime results. For Boss testing, enter from a test save through the native scene transition.


