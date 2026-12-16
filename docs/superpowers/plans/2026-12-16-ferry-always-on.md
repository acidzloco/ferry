# Ferry Always-On (Phase 1a) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ferry keeps running in the tray, starts with Windows, runs once per session, and never hangs or crashes on close.

**Architecture:** Decisions live in small testable classes in Ferry.App (FileLog, Bounded, LifecycleController, IStartupRegistration); Windows-only pieces live in Ferry.Desktop (RunKeyStartup, SingleInstance); App.axaml.cs only wires them to Avalonia (TrayIcon, Closing, ShutdownRequested).

**Tech Stack:** .NET 10, Avalonia 12.2.2 (TrayIcon, NativeMenu, ShutdownRequested, WindowClosingEventArgs.CloseReason), FluentAvalonia 3.1, xunit.v3 3.2.2.

**Spec:** `docs/superpowers/specs/2026-12-16-ferry-always-on-design.md` (roadmap: `docs/superpowers/specs/2026-12-16-ferry-roadmap.md`)

## Global Constraints
- Secrets never in code, JSON or logs.
- Test registry writes use a test key under `HKCU\Software\Ferry.Tests\...`, never the real Run key; tests clean up.
- Test servers bind to loopback. Full suite `dotnet test Ferry.sln` stays green after every task.
- Log: `%AppData%\Ferry\logs\ferry.log`, rotate at 1 MB, keep 5 (`ferry.log`, `ferry.1.log` … `ferry.4.log`).
- Shutdown budget: 5 s total.

## Review Focus
1. Windows sign-out while a transfer runs — Ferry must not block sign-out ("Ferry is preventing shutdown").
2. Exe moved after enabling Start with Windows — next start must repair the Run value.
3. Second launch from another user on the same PC (fast user switching) — each user gets their own instance.
4. A log line carrying a password from an FTP error message — redacted.
5. X pressed while a conflict dialog is open or the queue is waiting for a decision — counts as "something to keep alive".

---

### Task 1: FileLog (rotation + redaction) and Bounded shutdown steps

**Files:** Create `src/Ferry.App/Services/FileLog.cs`, `src/Ferry.App/Services/Bounded.cs`; Modify `src/Ferry.App/Services/AppPaths.cs` (add `Logs`); Test `tests/Ferry.App.Tests/FileLogTests.cs`, `tests/Ferry.App.Tests/BoundedTests.cs`.

**Interfaces — Produces:**
- `sealed class FileLog(string folder, long maxBytes = 1_048_576, int keep = 5)` : `ILog`; `void Info(string msg)`, `void Error(string msg, Exception? e = null)`; never throws; thread-safe.
- `interface ILog { void Info(string m); void Error(string m, Exception? e = null); }`, `NullLog.Instance`.
- `static string FileLog.Redact(string line)`.
- `static class Bounded { Task<bool> RunAsync(string step, Func<Task> work, TimeSpan budget, ILog log) }` → false on timeout or exception (logged), never throws.
- `AppPaths.Logs` = `Root\logs`.

- [ ] Tests: `Rotates_at_max_size_and_keeps_five` (maxBytes 200, write 50 lines → files ferry.log + ferry.1..4.log only); `Redacts_passwords_and_tokens` (`"PASS hunter2"`→`"PASS ***"`, `password=abc`, `"password":"abc"`, `Bearer abc.def`, `token=xyz` all lose the secret); `Never_throws_when_folder_unwritable` (folder path is an existing file); `Error_includes_exception_type_and_stack`.
- [ ] Tests: `Bounded_returns_false_on_timeout` (never-completing task, budget 200 ms, returns within 1 s); `Bounded_logs_and_swallows_exceptions`; `Bounded_true_on_success`.
- [ ] RED, implement, GREEN, full suite, commit `feat(app): file log with rotation and redaction, bounded steps`.

### Task 2: Never-throwing, bounded shutdown + session-end path

**Files:** Modify `src/Ferry.App/AppServices.cs`; Test `tests/Ferry.App.Tests/AppServicesTests.cs`.

**Interfaces — Consumes:** Task 1. **Produces:**
- `AppServices.Log` (ILog; FileLog at `paths.Logs`); `Create(..., ILog? log = null)`.
- `Task ShutdownAsync(TimeSpan? budget = null)` — each step via `Bounded` (save, disconnect, stop server); whole call ≤ budget (default 5 s) + small slack; never throws.
- `void ShutdownForSessionEnd()` — synchronous: save settings (caught), stop server with ≤ 2 s wait; never throws.

- [ ] Tests: `Shutdown_does_not_throw_when_settings_file_is_locked` (open settings.json with FileShare.None, call, assert no throw and log has "save"); `Shutdown_respects_budget_when_a_step_hangs` (test hook `internal Func<Task>? ExtraShutdownStep` that never completes; budget 300 ms; returns < 2 s); `Session_end_saves_settings_and_stops_server` (server started on loopback, call, settings file written, server not running).
- [ ] RED, implement, GREEN, suite, commit `fix(app): bounded, never-throwing shutdown and session-end path`.

### Task 3: LifecycleController (close decision, tray launch, notice)

**Files:** Create `src/Ferry.App/Services/LifecycleController.cs`; Modify `AppSettings` (add `CloseToTray = true`, `TrayNoticeShown = false`, `StartWithWindows = false`); Test `tests/Ferry.App.Tests/LifecycleControllerTests.cs`.

**Interfaces — Produces:**
- `enum CloseKind { UserClose, AppExit, SessionEnd }`; `enum CloseAction { Hide, Exit }`.
- `sealed class LifecycleController(Func<AppSettings> settings, Action<AppSettings> save, Func<bool> keepAlive)`:
  `CloseAction OnClose(CloseKind kind, out string? notice)` — Hide only for UserClose && CloseToTray && keepAlive(); first Hide returns the notice (mentions the tray, "^" hidden icons on Windows 11, and how to exit) and saves TrayNoticeShown; later Hides return null.
  `static bool IsTrayLaunch(string[] args)` (`--tray`, case-insensitive).
  `string TrayTooltip(bool serverRunning, int port)` → "Ferry — server on (port 2121)" / "Ferry — server off".
- keepAlive in the app = `Server.IsRunning || queue has Queued/Running/NeedsDecision items`.

- [ ] Tests: `Close_hides_when_server_running_and_setting_on`; `Close_exits_when_nothing_to_keep_alive`; `Close_exits_when_setting_off`; `App_exit_and_session_end_always_exit`; `First_hide_shows_notice_once_and_mentions_hidden_icons`; `Tray_launch_flag`; `Tooltip_text`. Plus BrowseViewModel/Queue: `Queue_waiting_for_decision_counts_as_busy` (expose `QueueViewModel.HasWork`).
- [ ] RED, implement, GREEN, suite, commit `feat(app): lifecycle decisions for tray mode`.

### Task 4: Start with Windows (Run key, self-heal) + settings UI

**Files:** Create `src/Ferry.App/Services/IStartupRegistration.cs`, `src/Ferry.Desktop/RunKeyStartup.cs`; Modify `ServerViewModel` (StartWithWindows, CloseToTray props, saved immediately; calls registration), `ServerPage.axaml` (two checkboxes), `App.axaml.cs` (static `CreateStartup`), `Program.cs`; Test `tests/Ferry.App.Tests/RunKeyStartupTests.cs`, `ServerViewModelTests.cs`.

**Interfaces — Produces:**
- `interface IStartupRegistration { void Apply(bool enabled); bool IsRegistered { get; } }`; `NoStartup` (no-op) default.
- `RunKeyStartup(string exePath, string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Run", string valueName = "Ferry")` — value `"\"<exe>\" --tray"`; Apply(true) writes when missing or different; Apply(false) deletes when present.
- `ServerViewModel.StartWithWindows`, `.CloseToTray`; startup applies registration once (self-heal) via `AppServices.StartAsync`.
- `AppServices.StartAsync(bool trayLaunch = false)`: tray launch starts the server when any user exists; returns `bool` = window should be shown (false only when tray launch and server is running).

- [ ] Tests (test key `Software\Ferry.Tests\Run-<guid>`, deleted after): `Enable_writes_quoted_path_with_tray_flag`; `Self_heal_rewrites_moved_path`; `Disable_removes_value`; `Disable_when_absent_is_fine`. ServerViewModel: `Toggling_start_with_windows_saves_and_applies` (fake registration). AppServices: `Tray_launch_starts_server_when_user_exists_and_keeps_window_hidden`; `Tray_launch_without_users_shows_window`.
- [ ] RED, implement, GREEN, suite, commit `feat: start with Windows (self-healing Run key) and tray settings`.

### Task 5: Single instance per session and user

**Files:** Create `src/Ferry.Desktop/SingleInstance.cs`; Test `tests/Ferry.App.Tests/SingleInstanceTests.cs`.

**Interfaces — Produces:**
- `sealed class SingleInstance : IDisposable` — `static SingleInstance? TryAcquire(string? nameSuffix = null)` returns null if another instance owns `Local\Ferry-<SID><suffix>`; `event Action? Activated` (raised on a thread-pool thread); `static bool SignalExisting(string? nameSuffix = null, int timeoutMs = 2000)` connects to pipe `Ferry-<sessionId>-<SID><suffix>` and writes "activate".
- Pipe created with `PipeSecurity` granting only the current user; `PipeOptions.CurrentUserOnly`.

- [ ] Tests (unique suffix per test): `Second_acquire_fails_while_first_alive`; `Acquire_succeeds_after_first_disposed`; `Signal_reaches_first_instance` (Activated fires within 2 s); `Signal_without_instance_returns_false`.
- [ ] RED, implement, GREEN, suite, commit `feat(desktop): single instance with activation pipe`.

### Task 6: Wire it up — tray icon, close/session paths, safety net, icon, docs

**Files:** Create `src/Ferry.App/Assets/ferry.ico` + `ferry.png` (teal #14B8A6 mark); Modify `App.axaml.cs`, `Program.cs`, `Ferry.Desktop.csproj` (ApplicationIcon, Version 0.3.0), `MainWindow` (Icon), `README.md` (tray, start with Windows, logs, manual checks); Test `tests/Ferry.App.Tests/PagesTests.cs` (Server page shows the two new checkboxes).

- Program.Main: `SingleInstance.TryAcquire()`; if null → `SignalExisting()` and return. Pass `args` and instance to App (`App.LaunchArgs`, `App.Activated` hook → show window on UI thread).
- App: TrayIcon (icon, tooltip from LifecycleController, menu Open / Server on-off / Exit; click = open); window Closing → map `e.CloseReason` (WindowClosing→UserClose, ApplicationShutdown→AppExit, OSShutdown→SessionEnd); Hide → `e.Cancel = true; window.Hide()` + notice dialog; SessionEnd → `ShutdownForSessionEnd()` and let it close; Exit → cancel, `ShutdownAsync()`, then `Dispatcher.UIThread.Post(desktop.Shutdown)` with a guard. `desktop.ShutdownMode = OnExplicitShutdown`. `desktop.ShutdownRequested` → SessionEnd path, never cancel.
- Safety net: `Dispatcher.UIThread.UnhandledException` → log, `e.Handled = true`, show error dialog; `TaskScheduler.UnobservedTaskException` → log + SetObserved; `AppDomain.CurrentDomain.UnhandledException` → log.
- [ ] Headless test for the Server page checkboxes; manual run: X with server on → hides + notice; X with server off → exits; second launch focuses first; `--tray` start; publish exe 0.3.0.
- [ ] Suite, Release build 0 warnings, commit `feat(desktop): tray mode wiring, app icon, safety net; docs`.
