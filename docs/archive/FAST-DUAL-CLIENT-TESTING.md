# Fast dual-client testing

## Purpose

The fast entry point is a bounded smoke gate for two isolated SilkConnect clients. It is intentionally faster than the full acceptance tiers, but it does not replace them.

## Commands

Run the offline contracts without launching Silksong:

    pwsh -NoProfile -File E:\projects\SilkConnect\scripts\Test-FastDualClientContracts.ps1

Run one real room probe with cold clients and automatic cleanup:

    pwsh -NoProfile -File E:\projects\SilkConnect\scripts\Test-FastDualClient.ps1 -Probe Room -SkipBuild

Keep newly started clients for a follow-up probe:

    pwsh -NoProfile -File E:\projects\SilkConnect\scripts\Test-FastDualClient.ps1 -Probe Room -SkipBuild -KeepClients
    pwsh -NoProfile -File E:\projects\SilkConnect\scripts\Test-FastDualClient.ps1 -Probe Reconnect -ReuseClients -WindowSeconds 15

Run the preserved comprehensive path:

    pwsh -NoProfile -File E:\projects\SilkConnect\scripts\Test-Comprehensive.ps1 -Suite FastDualClient -FailFast -SkipBuild
    pwsh -NoProfile -File E:\projects\SilkConnect\scripts\Test-Comprehensive.ps1 -Tier Core -FailFast -SkipBuild

## What is covered

| Direction | Evidence in the fast entry point |
| --- | --- |
| Detection strength | Ready-state and membership assertions; reconnect departure/rejoin identity correlation; motion frame/phase/event validation; strict frame-time ordering and target-FPS checks. |
| Diagnosability | Structured failureKind and failedStep; candidate build identity; stage timings; timeline.json; dynamic per-profile logs/screenshots; failure evidence bundle. |
| Anti-flake behavior | One bounded window; fail-fast assertions; automatic retry only for automatically selected UDP bind conflicts; retry count is capped by PortRetries + 1; cleanup is verified by PID and profile executable path. |
| Speed measurement | timings.initializationMs, probeMs, evidenceMs, cleanupMs, totalMs; each portAttempts[] row also records durationMs. -ReuseClients isolates warm-client probe time from cold initialization. |

## Report interpretation

Reports are written under E:\projects\SilkConnect\artifacts\fast-tests\dual-client-<timestamp>-<id>.

- schemaVersion = 2 identifies the current report shape.
- status = passed requires the probe assertions and evidence capture to pass.
- evidenceCompleteness = complete means the expected logs and screenshots exist; a failure bundle alone does not upgrade an evidence-capture failure to complete.
- cleanupStatus = passed means every client started by this invocation stopped and was verified stopped. On a successful run, reused-clients-left-running and kept-by-request are intentional non-cleanup states and include retained PID/path checks. A failure always overrides -KeepClients and attempts cleanup; -ReuseClients clients remain caller-owned.
- portAttempts[] distinguishes the initial attempt from retries and records whether the error was retryable.

## Important boundaries

The fast entry point is not a substitute for the Core or Full suites. It does not prove every quest, story gate, combat, boss, save-recovery, UI, or three-client path. A Core/Full failure must be investigated using that suite's own stage log and report rather than inferred from a fast Room pass.

All runtime tests require the target game build and isolated test profiles, launching visible default-muted windows (press `F7` while a test window has focus to toggle its audio). The comprehensive preflight now runs the offline fast-client contracts, and runtime acceptance still depends on the local Steam game being available without unrelated Silksong processes occupying the test slots.
