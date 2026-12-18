# Remote screen v2 — implementation ledger

Plan: `2026-12-18-remote-screen-v2.md`. Updated as tasks land.

Baseline (main 4b9f23f + docs commits, before any v2 code): Release build 0 warnings; tests Mobile 56 / Screen 262 /
App 356 green, Core 754/759 (5 failures before any change — see "Baseline notes").

| # | Task | Status | Notes |
|---|---|---|---|
| 1 | Protocol | todo | |
| 2 | InputRouter | todo | |
| 3 | Viewer helpers | todo | |
| 4 | Server — monitor picker | todo | |
| 5 | Server — control | todo | |
| 6 | Client | todo | |
| 7 | Windows input | todo | |
| 8 | App host side | todo | |
| 9 | App viewer side | todo | |
| 10 | Mobile | todo | |
| 11 | Docs | todo | |
| 12 | Finish + review | todo | |

## Baseline notes

- Core failures before any v2 change are all `425 No passive port available` (FtpRemoteTests.Connect_and_list,
  NonLanDataProtection PROT P, FtpServerTests.Ftps_explicit_works, ReadOnlyMatrix MFCT, …; the set varies by run).
  The owner's Ferry (publish\win-x64\Ferry.exe) was running during the run and uses the same default passive range
  40000-40100. Environment, not code; v2 does not touch Ferry.Core. Re-run Core with the owner's Ferry closed.

## Deviations from the spec

## Deferred minors
