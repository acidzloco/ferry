# Ferry Remote Screen v2 — DeepSeek audit

Reviewed commits: `8b643f4`, `ec75ef8`, `cc7381c`, `3d7878f`, `9eab756` (full diff `8ae9b3b..HEAD`).
Scope: `Ferry.Screen` protocol + host (`ScreenServer`, `InputRouter`, `ScreenClient`, `ViewerInput`),
`Ferry.Screen.Windows` (`SendInputInjector`, `HostInputGuard`), `Ferry.App` (`ScreenViewerViewModel`,
banner), `Ferry.Mobile` (`MobileComposition`), tests, docs.

Unlike the Gemini audit, I ran the test projects on this machine (real NuGet, .NET 10):

- `tests/Ferry.Screen.Tests` — **357 passed, 0 failed** (19 s)
- `tests/Ferry.Mobile.Tests` — **58 passed, 0 failed**
- `tests/Ferry.App.Tests` — 397 passed, 1 failed in Test Case Cleanup: `SharingBannerWindowTests.
  Banner_has_no_title_bar_so_placement_measures_what_shows` (an Avalonia window test; re-run of that
  class alone = 1 passed). Not related to the v2 logic; treat as a parallel-run flake and watch it.

## Summary

- Critical: 0
- Important: 0
- Minor: 3 (two the same ones Gemini found, one new)

## Invariants checked against the diff

1. **Protocol is additive and feature-flagged.** `ScreenProtocol.Version` is still `1`. New types
   (`MonitorList`, `SelectMonitor`, `ControlState`, `Pointer`, `Key`, `ReleaseAll`) are appended
   after `Audio` in `MessageType`, so old type numbers never move. Host `FromViewer` is built lazily
   from `WantsMonitors`/`WantsControl` — a viewer that did not announce the feature gets a
   `ScreenProtocolException` from `ScreenCodec.ReadAsync(..., accept)` **before** the message lengths
   are read. Viewer side throws on `MonitorList`/`ControlState` it did not ask for. Tests:
   `An_old_viewer_gets_no_monitor_list_and_is_closed_if_it_selects_anyway`,
   `An_old_viewer_can_never_be_given_control`,
   `Input_types_from_a_viewer_without_the_control_feature_close_the_connection`.
2. **Control is per-session and off by default.** `StartControl()` needs `Streamed && WantsControl &&
   !_pictureMissing && !_loop.IsCancellationRequested`; no setting persists it; `Every_new_session_
   starts_with_control_off` and `Input_before_the_host_allows_it_is_dropped` cover it.
   `SetControl(true)` refuses while the picture is paused. `StopControl` fires on host lock /
   missing ≥ `SoundPauseGrace` (250 ms), stop hotkey, banner Stop control, flood, session end, and
   End()/CleanupAsync both set `_closed` and lift held input **before** the task unwinds.
3. **Input router (`InputRouter`).** Drops everything while `!_enabled`; `Disable`/`SetArea` lift
   held input first; coordinates clamped 0..65535; wheel delta clamped ±1200; Vk 1..254; queue
   bounded at 64 (`Flood` → `StopControl("too much input")`); moves coalesce and pace at 16 ms;
   `Up` only for something held; Ctrl+Alt+Del dropped on key-down; held keys tracked by
   `(Vk, Extended)` so left/right Ctrl are separate; `ReleaseAll` is ordered in the queue (after
   earlier events) except on a full queue where it lifts at once; host-mouse note is lock-free
   (`Interlocked`) and gives 500 ms priority.
4. **Win32 injection.** `SendInput` uses `MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK` and maps
   the shared scope's rect onto the virtual desktop (plain ABSOLUTE would hit the primary only);
   `KEYEVENTF_EXTENDEDKEY` plumbed through; `scan == 0` derives VSC with `MapVirtualKey` on the
   host; button-up carries no MOVE flag so lifting a held button never jumps the host cursor.
   `HostInputGuard` filters `LLMHF_INJECTED|LLMHF_LOWER_IL_INJECTED`, throttles notifications to
   50 ms, and never runs handlers on the hook thread (ThreadPool) so a slow handler can't stall the
   host mouse; hotkey registered on a thread with its own message loop.
5. **Viewer.** Keys and pointer only while `IsControlAllowed`; keys only while the pointer is over
   the picture or a button is held; a drag leaving the picture is clamped to the picture edge;
   `FocusLost()` clears what is held and sends `ReleaseAll`; `ShowControl(false)` clears the queue
   and disposes the sender; hostile `MonitorList` is sanitised (null entries, max 16, name lengths);
   picture size updates on `VideoConfig` (not just the first frame) so a click right after a switch
   maps to the right monitor; monitor choice is debounced on the viewer too.
6. **Phone stays view-only.** `MobileComposition.CreateScreenClient(..., wantMonitors: true,
   wantControl: false)` — no control UI, nothing announced.
7. **Logging / leak.** Log lines: monitor switch, control started/stopped (with reason). No key
   codes, no positions. Diff scan for real LAN IP / account ids / uids: none. `AUDIT.md` rules and
   the owner checklist (18 rows) are in the docs commit.
8. **Docs/owner checklist** includes the two open items from the spec §9 that are still decisions
   for the owner (keys only over picture vs whole window; local cursor visible) and the Win+L
   stuck-Win-key hardware row 16.

## Findings

### M1. Viewer `_keysDown` tracks `vk` without `Extended` (agrees with Gemini)
- Severity: Minor
- File: `src/Ferry.App/ViewModels/ScreenViewerViewModel.cs` (`_keysDown`, `KeyInput`, `PointerLeft`)
- Enter and NumPad Enter share `Vk = 0x0D`. If both are held, one released, then the pointer leaves
  the picture, `_keysDown` is already empty so `PointerLeft()` skips `ReleaseAll()` and the other
  Enter stays down on the host until focus loss / control stop.
- Fix: `HashSet<(int Vk, bool Extended)>` in the VM, same as `InputRouter._keysHeld`.

### M2. XButton capture release check (agrees with Gemini)
- Severity: Minor
- File: `src/Ferry.App/Views/ScreenViewerWindow.axaml.cs:86`
- `OnPointerReleased` checks only left/right/middle pressed before `Capture(null)`; add
  `IsXButton1Pressed: false, IsXButton2Pressed: false`.

### M3. `HostInputGuard.Start()` can claim success when the thread never became ready
- Severity: Minor (new)
- File: `src/Ferry.Screen.Windows/Input/HostInputGuard.cs` (`Start`)
- `ready.Wait(TimeSpan.FromSeconds(5))` ignores its return. If the guard thread is slow/scheduled
  late, `_thread` is set, `_hotkey` is false (its default) and the caller gets "hotkey not
  available" — but the hook may still install a moment later with no one able to post `WM_QUIT`
  (`_threadId` is only written on that thread, and `Stop()` may read 0 before it is set).
  Practical risk is tiny, but a failed wait should be treated as "not started": stop/join the
  thread and return false. Also mark `_threadId` volatile.
- Not a security issue: worst case the mouse watch lives until the process exits.

## Notes for the owner

- Gemini's two answers to the open questions (§9) are the safer defaults: keep keys "only over the
  picture", keep the local cursor visible until the DXGI cursor metadata question is revisited
  (v1 capture already blends the cursor into the frame, so a separate `Cursor` message would be
  drawing it twice — spec §9.1 is right).
- The two hardware rows to actually run are 16 (Win+L then a key still held) and 18 (switch
  monitors while controlling). Everything else in the 18-row checklist is covered by unit tests.
- Nothing in the audit blocks pushing. After the hardware run, commit M1–M2 (one-line each) when
  convenient; M3 only if touching the guard.
