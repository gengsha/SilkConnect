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


## Delegated implementation and verification limits

- A delegated task must receive a bounded implementation contract: intended behavior, suspected code paths, allowed files or components, exact verification scenarios/commands, and observable pass criteria. If existing evidence cannot establish one of these, do static localization first and report the missing fact; do not fill the gap with broad exploratory implementation or extra testing.
- Before editing, inspect working-tree status and preserve every existing change. Make the smallest change on the named path. Do not widen the architecture, add unrelated features, or change unrelated files. If evidence shows the proposed scope is insufficient, stop before expanding and report the specific evidence and smallest revised scope.
- Run only verification named in the task contract and the project test budget: the reported scenario, then at most one additional object/scenario that uses the same path. State pass criteria before running. A build or test passes only when its exit status and required observable assertions pass; launching a game or producing a log alone is not a pass.
- If a required local dependency, game state, save, or test slot is unavailable, make one focused availability check. Do not download, install, retry, or substitute a broader test unless the task explicitly authorizes it. Stop runtime attempts when blocked and use focused static/dry-run checks; list the blocker and untested criteria.
- Do not run test suites, repeated builds, repeated playtests, or broad regression checks unless explicitly requested. After permitted checks, do one bounded review of the changed-file diff for scope and obvious omissions, then stop. Do not enter open-ended self-review or start new test cycles; report results and remaining risks.
- Send a concise progress update when localization is complete, when the first implementation slice is ready, and immediately after any blocked verification. If no named milestone has been reached after 10 minutes of tool work, stop exploring and report the blocker and evidence gathered.
- Do not commit, merge, clean generated data, or revert user changes unless explicitly requested.

## Global PowerShell invocation rule

- The outer command shell may be Git Bash/MSYS, which expands dollar variables, backticks, and command substitutions inside double-quoted arguments before PowerShell receives them. Never pass dollar-containing PowerShell code inline inside a Bash double-quoted command.
- For multi-step or dollar-heavy PowerShell, write a .ps1 outside the directory being inspected (normally the temporary directory) and invoke it with powershell -NoProfile -ExecutionPolicy Bypass -File <path>. Otherwise use Bash single quotes for the payload or EncodedCommand. Verify the resulting state; a zero exit code alone does not prove the intended operation occurred.
