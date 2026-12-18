# Ferry Remote Screen v2 — Gemini audit

Reviewed commits: `8b643f4`, `ec75ef8`, `cc7381c`, `3d7878f`, `9eab756` (against `AUDIT.md` rules and threat model).
Scope: `Ferry.Screen` (protocol, `InputRouter`, `ScreenServer`, `ScreenClient`, `ViewerInput`), `Ferry.Screen.Windows` (`SendInputInjector`, `HostInputGuard`), `Ferry.App` (`KeyMap`, `ScreenViewerViewModel`, `ScreenViewerWindow`, `RemoteScreenViewModel`), and `Ferry.Mobile` (`MobileComposition`).

> Note: `dotnet test` could not execute inside the sandbox because NuGet package restore/cache lives outside the workspace (`C:\ai`). All findings below are from static code and diff inspection.

## Summary

- **Critical findings:** 0
- **Important findings:** 0
- **Minor findings:** 2

Security invariants hold cleanly:
- **Feature-flag fail-closed:** `ScreenServer.FromViewer` and `ScreenClient` reject unadvertised v2 messages with `ScreenProtocolException`. `Version` remains `1`.
- **Per-session control & secure-desktop isolation:** `AllowControl` is never persisted; `StartControl` requires streaming + `WantsControl` + active picture + open session; `StopControl` runs on `ScreenLocked`, `SoundPauseGrace` (UAC/sign-in), `End()`, and `CleanupAsync()`, immediately lifting held keys/buttons. `InputRouter` blocks `Ctrl+Alt+Del`, caps queue at 64, coalesces moves, and yields for 500 ms on lock-free `HostMouseMoved`.
- **Multi-monitor & Win32 safety:** `PointerMath.ToAbsolute` maps `0..65535` across the shared scope onto `MOUSEEVENTF_VIRTUALDESK`; `HostInputGuard` runs its low-level mouse hook on a dedicated thread without taking locks.
- **Phone boundary:** `MobileComposition.CreateScreenClient` sets `wantMonitors: true, wantControl: false`.
- **Logging & privacy:** Only monitor switches and control start/stop reasons are logged (no key codes); no real LAN IPs or account IDs in the diff.

---

## Findings

### XButton1/XButton2 drag capture can drop early on release
- Severity: Minor
- File: `src/Ferry.App/Views/ScreenViewerWindow.axaml.cs:86`
- What happens: `OnPointerReleased` checks `Properties is { IsLeftButtonPressed: false, IsRightButtonPressed: false, IsMiddleButtonPressed: false }` before calling `e.Pointer.Capture(null)`. Because `ButtonOf` also supports `MouseButton.X1` and `MouseButton.X2`, releasing one button while `XButton1` or `XButton2` is still held releases pointer capture early (or releasing `X1` while `X2` is held).
- How to reproduce: Hold `XButton1` inside `PictureHost`, drag outside the window bounds, also press/release Left (or `XButton2`), and observe capture releasing before `XButton1` is lifted.
- Suggested fix: Include `IsXButton1Pressed: false, IsXButton2Pressed: false` in the property pattern on line 86.

### Viewer `_keysDown` tracks `vk` without `Extended` for Enter vs Numpad Enter
- Severity: Minor
- File: `src/Ferry.App/ViewModels/ScreenViewerViewModel.cs:559-560`
- What happens: `KeyMap.ToWindows` maps both `Key.Enter` (`Extended = false`) and `PhysicalKey.NumPadEnter` (`Extended = true`) to `Vk = 0x0D`. `InputRouter._keysHeld` tracks `(Vk, Extended)` pairs, whereas `ScreenViewerViewModel._keysDown` tracks `int` (`Vk`) only. If both Enter keys are held and one is released before the pointer leaves the picture, `_keysDown.Remove(0x0D)` empties `_keysDown`, so `PointerLeft()` sees `_keysDown.Count == 0` and skips `ReleaseAll()`, leaving the other Enter key held on the host until focus is lost or control stops.
- How to reproduce: Hold main `Enter` and `NumPadEnter` simultaneously over the picture, release one, then move the pointer out of the picture without losing window focus.
- Suggested fix: Change `_keysDown` in `ScreenViewerViewModel` from `HashSet<int>` to `HashSet<(int Vk, bool Extended)>`.
