# Ferry Phase 1a — Always on (design, approved 2026-12-16)

Why: the owner wants to reach the home PC from the phone outside like RustDesk. That only works if Ferry
(and its server) keeps running without a window, starts with Windows, and never hangs or crashes on close.

## Behaviour (approved, with the owner's notes)
- **Tray icon** (near the clock): tooltip shows server state; menu Open Ferry / Turn server on-off / Exit;
  clicking the icon opens the window.
- **X hides to the tray only when there is something to keep alive** (server running or transfers
  queued/running) and the "keep running in the tray" setting is on (default on). Otherwise X exits.
  The first hide shows a one-time notice that says where Ferry went, including that Windows 11 may put the
  icon in the hidden-icons overflow (^) next to the clock.
- **Start with Windows**: checkbox on the Server page. Registers `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`
  value `Ferry` = `"<exe>" --tray`. Self-heal on every start: if enabled and the value is missing or points
  to another path (exe moved/updated), rewrite it; if disabled, remove it. Runs after login only
  (a pre-login Windows service is out of scope).
- **Launched with --tray**: window stays hidden; the server starts if any user exists (regardless of
  "Start the server when Ferry opens"). If the server cannot start, the window opens with the error.
- **Single instance per Windows session and user**: mutex `Local\Ferry-<user SID>`; the first instance listens
  on a named pipe `Ferry-<session id>-<user SID>` (access: current user only); a second launch sends
  "activate", the first shows its window, the second exits.
- **Closing never crashes or hangs**: shutdown steps (save settings, disconnect, stop server) each catch and log
  errors; the whole shutdown is bounded at 5 s; `Close()` is posted, not re-entered from `Closing`.
- **Windows sign-out / shutdown** (session ending): a fast synchronous path — save settings, stop the server
  listener — and never cancel the session end.
- **Safety net + logs**: unhandled UI-thread exceptions are logged and shown as an error instead of crashing;
  background-task and AppDomain exceptions are logged. Log at `%AppData%\Ferry\logs\ferry.log`, rotated at
  1 MB keeping 5 files; lines are redacted (FTP `PASS`, `password=`/`"password":`, `Bearer`/`token=` values)
  and Ferry never logs secrets on purpose.

## Approaches considered
Close-to-tray always (simple, but leaves an idle app running unseen — rejected per owner); Windows service
(works before login, but needs admin install and splits the app — later, if needed); Task Scheduler instead of
Run key (more robust to policies, more moving parts — Run key + self-heal chosen).

## Left to the builder
Tray icon artwork (simple teal mark), exact notice wording, menu order, log line format.
