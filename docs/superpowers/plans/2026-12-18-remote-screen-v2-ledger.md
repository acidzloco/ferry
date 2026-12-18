# Remote screen v2 — implementation ledger

Plan: `2026-12-18-remote-screen-v2.md`. Updated as tasks land.

Baseline (main 4b9f23f + docs commits, before any v2 code): Release build 0 warnings; tests Mobile 56 / Screen 262 /
App 356 green, Core 754/759 (5 failures before any change — see "Baseline notes").

| # | Task | Status | Notes |
|---|---|---|---|
| 1 | Protocol | done | 8b643f4 · ScreenCodecV2Tests |
| 2 | InputRouter | done | 8b643f4 · InputRouterTests |
| 3 | Viewer helpers | done | 8b643f4 · ViewerInputTests (ViewportMap, queue) |
| 4 | Server — monitor picker | done | 8b643f4 · ScreenServerV2Tests |
| 5 | Server — control | done | 8b643f4 · ScreenServerV2Tests |
| 6 | Client | done | ec75ef8 · ScreenClientV2Tests |
| 7 | Windows input | done | ec75ef8 · WindowsInputTests (PointerMath, SendInput structs, guard smoke) |
| 8 | App host side | done | cc7381c · RemoteScreenControlTests |
| 9 | App viewer side | done | cc7381c · ScreenViewerControlTests, KeyMapTests |
| 10 | Mobile | done | cc7381c · ViewerTests (Hello has "monitors", never "control") |
| 11 | Docs | done | README, USER-GUIDE, AUDIT, roadmap, spec §9 |
| 12 | Finish + review | done | see "Final run" and "Review" below |

## Baseline notes

- Core failures before any v2 change are all `425 No passive port available` (FtpRemoteTests.Connect_and_list,
  NonLanDataProtection PROT P, FtpServerTests.Ftps_explicit_works, ReadOnlyMatrix MFCT, …; the set varies by run).
  The owner's Ferry (publish\win-x64\Ferry.exe) was running during the run and uses the same default passive range
  40000-40100. Environment, not code; v2 does not touch Ferry.Core. Re-run Core with the owner's Ferry closed.

## Final run (2026-12-18)

- `dotnet build Ferry.sln -c Release`: 0 warnings, 0 errors.
- Tests: Screen 357, App 398, Mobile 58 green (after the review fixes). Core 754/759: the same 5 `425 No passive port available` as the
  baseline (the owner's Ferry was running on 40000-40100 again); v2 changes nothing in Ferry.Core.
- One flaky assertion fixed: "no key code in the log" matched the digits `41` inside the random port / session id;
  it now matches whole numbers only (Screen and App tests).

## Review (independent reviewer, 2026-12-18) and fixes — all test-first

Gating verified end to end by the reviewer (no input without the per-session Allow; old clients rejected; Version
still 1; P/Invoke layouts correct). Findings fixed:

| # | Finding | Fix | Test |
|---|---|---|---|
| 1 | A monitor switch (fresh hardware encoder, a frame or two empty) or one encoder hiccup revoked control as "screen locked" | Switch resets the pause bookkeeping; control stops only on a real lock or the picture missing ≥ 250 ms ("host screen can't be shown") | `A_lagging_encoder_after_a_switch_or_mid_stream_does_not_stop_control` |
| 2 | Held keys tracked by VK only: left+right Ctrl (or Enter + numpad Enter) → one stays stuck | Tracker keyed by (VK, extended) | `Left_and_right_versions_of_a_key_are_held_and_lifted_separately` |
| 3 | Ending a session lifted held keys only when the session task unwound (stuck write / app exit first) | `End` closes control and lifts at once | `Stop_sharing_lifts_held_input_before_it_returns` |
| 4 | Low-level mouse hook ran handler code that took locks held around SendInput (stall / Windows drops the hook) | Hook hands the event to the thread pool; router/session note the time lock-free | `The_host_mouse_note_never_waits_for_an_injection_in_progress` |
| 5 | Start/stop race could leave the hotkey+hook running or send "on" after "off" | Guard start/stop and the state message under the control lock (writer queues in call order) | covered by the control tests |
| 6 | Shown monitor written outside the control lock | Written under it | — |
| 8 | Lifting a held button moved the host's cursor to the viewer's last spot | Button-up carries no move | `A_button_release_does_not_move_the_pointer` |
| 9 | Spammed SelectMonitor listed monitors (DXGI) every time | Cheap checks first; at most two listings a second | `Spammed_monitor_picks_do_not_list_the_monitors_every_time` |
| 10 | Pending monitor switch taken non-atomically | `Interlocked.Exchange` | — |
| 11a | Hostile `MonitorList` with no list crashed the viewer's UI | Sanitised (null, null entries, > 16) | `A_broken_monitor_list_from_the_host_shows_no_picker_and_does_not_crash` |
| 11b | Input right after a switch mapped to the old picture's shape | Picture shape taken from the new VideoConfig at once | `After_a_monitor_switch_input_maps_to_the_new_picture_shape_at_once` |
| 7 | A key-up lost to the secure desktop (Win+L) could leave Win stuck | Not reproducible without hardware: owner checklist row 16 | — |

## External audit (DeepSeek + Gemini, docs/audit/ — untracked, owner decides) — 0 critical, 0 important, 3 minor, fixed

| # | Finding | Fix | Test |
|---|---|---|---|
| M1 | Viewer tracked held keys by VK only: Enter + numpad Enter, release one → leaving the picture sent no ReleaseAll | Tracked by (VK, extended) | `Enter_and_numpad_Enter_are_tracked_apart_so_leaving_still_lifts_the_one_held` (failed on the old code) |
| M2 | Pointer capture released while a side button (X1/X2) was still held | `AnyButtonHeld` covers all five buttons | `The_pointer_stays_captured_while_any_button_is_held` |
| M3 | `HostInputGuard.Start` ignored its 5 s wait; worse than reported: the start event was disposed, so a late thread's `Set()` threw on that thread and could take the app down | A slow start is abandoned: the late thread removes hook + hotkey itself and exits; event not disposed; thread id volatile | `A_watcher_thread_that_starts_too_slowly_is_abandoned_cleanly` |

After: Release 0 warnings; Screen 358, App 405 (twice — the SharingBannerWindowTests cleanup flake seen once by the
auditor did not recur), Mobile 58.

## Deviations from the spec

- Listed in the spec §9 (items 1-10): no Cursor message, ControlRevoked merged into ControlState, pause revokes,
  local cursor visible, Scan=0, one boolean policy, no approval-dialog checkbox, viewer ReleaseAll queued in order,
  keys only while the pointer is over the picture, viewer-side SelectMonitor pacing.

## Deferred minors

## Owner verification — two-PC checklist (2026-12-18)

Host = Trading PC (192.168.5.31, Ferry 0.12.0+f18c26d), viewer = laptop ACIDZ (192.168.5.122), LAN. Host settings
set for the test: Share = All monitors, Viewer may choose monitor = ON, Mode Ask every time, Share sound ON.

- Rows 1-3: the viewer showed the monitor picker; switches Monitor 1 -> Monitor 2 -> all monitors -> Monitor 3 ->
  Monitor 4 logged on the host, picture followed.
- Row 4: the host's cursor (with its shape) moves in the viewer's picture. The host blends the cursor into the
  shared monitor's frame — the mouse must be on the monitor being viewed (not a defect).
- Rows 6-7, 9: Allow control for this session -> typed from the laptop (keyboard working) and opened Firefox on the
  host from the viewer. Control had to be allowed again after the host restarted (per-session, as designed).
- Sound: heard on the viewer once the host's Windows volume was raised. The stream level follows the host's
  Windows volume (WASAPI loopback captures at unity of what is rendered), so host volume low + an external amp
  makes the viewer quiet. Not a defect; viewer has only Mute (no slider) — roadmap backlog item 3.
- Rows 8, 10-18 were not reported individually by the owner.
