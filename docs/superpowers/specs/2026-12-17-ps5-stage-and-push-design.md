# PS5 stage-and-push — design

Status: **approved by the owner with rulings (2026-12-17)** — the rulings are folded in below and marked *owner*. Nothing is built until the owner approves this doc; the plan comes
after and is also shown to the owner before any code. Roadmap: Phase 2 ("PS5 inbox, stage-and-push"), which replaced
the earlier "/PS5 FTP proxy" idea. The PS5 agent ELF (status port 2123) is a separate, later design.

## Intent

Getting files onto the PS5 should be as fast and hands-off as sending them to the PC. Today the phone (or anything
else) has to talk to the PS5's ftpsrv directly: one connection at a time, slow, and it hangs when the console is off.
With stage-and-push, **the phone uploads to the PC at full speed through Ferry's own FTP server**, into a plain staging
folder kept for each PS5 site, and **the PC pushes those files to the PS5 one at a time** whenever the console is
reachable, resuming where it stopped and saying "PS5 offline" quickly instead of hanging. The owner can also drop
files into the staging folder on the PC (Browse or Explorer).

## Goals

- A **staging folder per PS5 site**: a plain local folder, default `C:\FerryStaging\<site name>`, editable in the site
  editor as **"Staging folder"** (the site name is sanitized for the path: characters Windows forbids, trailing
  dots/spaces and reserved names like CON are replaced — *owner*). No virtual file system: a Ferry server user's root can simply be that folder or a
  parent of it, so the phone uploads with any normal FTP client.
- **Push**, a per-site switch (site editor + PS5 card). While on, Ferry watches the staging folder and pushes every
  ready file to the PS5 through the existing `TransferQueue`.
- **One connection to the PS5, ever**: a per-site *lease* shared by Browse listing, Browse transfers and Push.
- **Fast offline**: a ~2 s connect preflight; the PS5 card and queue say "PS5 offline" instead of hanging.
- **Resume** via SIZE/APPE (restart from 0 when the server has no APPE); **size verify** after each push; optional
  read-back checksum, **off by default**.
- **Staged files are kept** after a successful push (marked "sent"); Ferry never deletes them by itself.

## Non-goals

- No PS5 payload/agent, no console toolchain (C# only). Online/offline comes from the FTP preflight.
- No change for PC / phone / other sites: the lease and the Browse idle-release apply to **PS5 sites only**.
- No pushing from the PS5 back to the PC, no sync/mirroring, no deleting on the PS5.
- No virtual "/PS5" folder in Ferry's server; the phone never talks to the PS5 through Ferry.
- No scheduling ("push at 3 am"); no bandwidth limit (can come later).

## Anti-goals (a failure even if it "works")

- A **second TCP connection** to the PS5 at any moment (push + browse + retry together) — ftpsrv is single-connection.
- Pushing a **half-uploaded** file (phone Wi-Fi dropped mid-upload, or a copy still in progress).
- Pushing anything **outside** the staging folder (links/junctions followed out of it), or Hidden+System files.
- Browse showing an **error** (instead of a calm "busy" status) because a push holds the connection.
- Ferry **deleting** a staged file, or overwriting a **bigger** file already on the PS5 without the owner deciding.
- Hanging for 15–30 s on an offline console.

## Constraints

- C#/.NET 10, Avalonia; Core logic in Ferry.Core (portable — Android later), UI in Ferry.App. No new packages expected.
- Existing pieces to build on: `TransferQueue` (per-item retry 5 attempts with 1/2/4/8 s waits, resume, conflict
  policy), `FtpRemote` (FluentFTP; homebrew compatibility: no MLSD/EPSV, maybe no SIZE/APPE), `ConnectionViewModel`
  (Browse keeps one listing connection open + queue workers open their own — **today that is already 2 connections
  to a PS5**), `SiteKind.PS5` and the PS5 preset (MaxConnections 1), the server's write record (STOR vs
  STOR (incomplete)), `FtpServerOptions.LegacyMode` (emulates ftpsrv in tests).
- Tests on loopback only, with fake clocks for anything timed (owner rule). No real PS5 in automated tests; the owner
  runs a short live checklist on the console.
- Logs never contain file contents; paths and names are fine (as today).

## Approaches considered

- **A. Per-operation lease (chosen by the owner).** One lease per PS5 site, held by whoever is using the connection:
  a Browse listing (released after 10 s idle), a Browse transfer, or a push (held for the whole file). Others wait.
  Browse waits with a status line, not an error. Cost: browsing the PS5 reconnects after idle; a long push blocks
  browsing until that file finishes.
- **B. Push owns the PS5 while on.** Browse disabled during Push. Simpler, but the owner can't look at the PS5 during
  a long push. Rejected.
- **C. One broker connection shared by all.** Impossible: FTP can't list on a connection that is mid-transfer.

## Design (owner's decisions, plus my calls marked *call*)

### Lease (Core)

- `SiteLease` per PS5 site id, capacity 1 (*call*: `Math.Min(site.MaxConnections, 1)` for PS5 kind — the PS5 preset
  is 1 and ftpsrv can't do more). A registry hands out the same lease to every user of that site in the process.
- A holder describes itself (`"pushing game.pkg"`, progress %) so waiters can show it.
- **Browse** (PS5 sites only): takes the lease per operation; keeps the connection open while busy and **releases it
  after 10 s idle** (closes the socket). If the lease is held by a push, Browse shows **"PS5 busy: pushing <name>
  (<n>%)"** (status, not an error) and continues by itself when released.
- **Browse transfers** to/from a PS5 and **Push** go through the same lease: queue parallelism 1, each worker takes
  the lease before connecting and keeps it for the whole file (including its retries/resume).
- A push does **not** give way to Browse mid-file (owner: browsing can't steal the connection).

### Offline (Core)

- Preflight, **under the lease** (so it never makes a second connection): TCP connect **and the FTP `220` greeting**
  within ~2 s (fake clock in tests). Refused / timed out → "PS5 offline"; connected but no greeting (another device
  is talking to ftpsrv directly) → "PS5 not answering (busy?)"; both go on the offline schedule, no retries used
  (*call*). The PS5 card's Online/Offline comes from the last preflight; there is no separate status probe.
- While files are waiting and the PS5 is offline, Push re-checks on a schedule: 10 s, then 30 s, then every 60 s;
  back to 10 s when something new fails or a new file is staged (*owner*). It never gives up while Push is on.
- **Logging** (*owner*): one log/activity line **per change of push state** (online → offline → pushing → all sent →
  paused …), never one per retry or per re-check.
- **Reply mapping** (*owner* — not every failure is "offline"):
  | What happened | Push state | Retries |
  |---|---|---|
  | TCP connect refused / timed out (preflight ~2 s) | **PS5 offline**, re-check on the schedule | none used |
  | Login refused (530 / 534) | **"login refused"** — a configuration error; **Push stops** for this site until the owner fixes the site and turns Push on again | none, no offline loop |
  | 550 on CWD of the **target folder** (it doesn't exist) | try **MKD once** (creating missing parents); MKD fails → **"target folder problem: <server reply>"**, **Push paused** for this site | none, no offline loop |
  | 550 on **STOR/APPE into an existing target folder** at the start of a file (disk full, write-protected) | **"target folder problem: <server reply>"**, Push paused | none |
  | 550 on **SIZE / listing of a file** | normal: the file isn't on the PS5 yet → push it (*call*) | — |
  | 550 or other error **mid-file** | normal per-file rules (5 attempts 1/2/4/8 s, resume; permanent → the file shows Failed with the server's text; owner can Retry) | per file |
  | Connection lost mid-file, then preflight fails | back to the offline schedule | the lost attempt isn't counted |

### Staging and detection (Core)

- Push sends every **ready** file under the staging folder to the PS5 **"Push to" folder** (*call*: a new site field,
  default `/data/ferry`), keeping the relative subfolder path (`Staging\games\x.pkg` → `/data/ferry/games/x.pkg`;
  missing folders are created with MKD — see the reply mapping for when that fails).
- **Ignored**: `*.ferrypart`, `*.tmp`, names starting with `.`, Hidden+System files, and reparse points (links/junctions
  are never followed; the walk stays inside the staging folder's real path).
- **Server uploads**: the FTP server raises an in-process "file written" event with the physical path and
  complete/incomplete (the same signal that writes `STOR` vs `STOR (incomplete)` to the write log; also APPE and
  RNTO). A file under a staging folder is pushed **only after a complete event**, and is held back while any session
  is still writing it, **and** it must also pass the local-drop check below (5 s stable, no open handle — covers a
  phone that cancels cleanly, which FTP can't tell from a finished upload) (*call*). An incomplete upload is **not**
  pushed: the "incomplete" mark is **saved in the push record** and beats the local-drop rule on rescans and after a
  restart; the file shows "waiting for the upload to finish" until a complete event arrives or the owner presses
  **"Push anyway"** (*call*).
- **Local drops** (Browse/Explorer, or files present at start-up): ready when **unchanged (size + last-write) for 5 s
  and openable with no other handle** (exclusive open succeeds). FileSystemWatcher + a rescan on start and every 60 s
  (watchers miss events).
- **Sent record** (*call*): kept in `%AppData%\Ferry\push\<site id>.json` (not in the staging folder, so shared users
  can't see or edit it): relative path + size + last-write + when sent + verified how. A changed file (size or
  last-write differs) is pushed again. Never stores contents or checksums of other people's files beyond what verify
  needs.
- The same record also keeps, **per file version** (path + size + last-write), survives restarts (*call*):
  "push in progress" (Ferry started writing this version on the PS5 — the only case where resume is allowed, see
  below), "incomplete upload" (held), and the owner's **Cancel / Skip** and a **Failed** result. A remembered choice
  stands until the file changes or the owner presses Retry, so rescans never bring a skipped file back.

### Push behaviour (Core)

- Order: oldest ready file first (*call*), one at a time.
- Target exists on the PS5 (*owner*, after the builder check — resuming data Ferry didn't write can corrupt a pkg:
  APPE adds new bytes after old content and the size check then passes):
  - the push record shows **Ferry started this exact version** (same size + last-write) and was interrupted →
    **resume** (APPE from the PS5's size); no APPE → restart from 0;
  - the record shows **Ferry pushed an earlier version** there → **send from 0, overwriting** (Ferry's own file);
  - **same size, no record** → mark sent (already there), no transfer; the optional read-back verify covers doubt;
  - **any other size, origin unknown** (smaller or bigger, no record) → **never touched**: the file shows "PS5 already
    has a different <name> — choose" with **Overwrite / Skip** in the queue; the owner decides.
  - Accepted cost: if `%AppData%\Ferry\push` is lost, Ferry asks about those files instead of resuming.
- Mid-file errors: existing queue schedule (5 attempts, 1/2/4/8 s), resume from the PS5's size. Connection loss that
  turns out to be the PS5 going offline drops back to the offline schedule without using up attempts.
- **Verify**: size on the PS5 (SIZE, or the listing when SIZE is missing) must equal the staged size, else the file is
  Failed ("size mismatch"). Optional read-back SHA-256 (setting per site, **off**): reads the whole file back; slow on
  big pkgs, as the roadmap notes.
- After success: the staged file stays; status "sent" (with time).

### UI (App)

- **Site editor** (PS5 kind only): "Staging folder" (folder picker, default `C:\FerryStaging\<name>`, created on save),
  "Push to (PS5 folder)" (default `/data/ferry`), "Push" on/off, "Verify by reading back (slow)" off.
- **Overview PS5 card**: Online/Offline from the last preflight; one line of push status — "3 waiting · pushing
  x.pkg 34%", "All sent", "PS5 offline — 3 waiting", "Login refused — check the site", "Target folder problem:
  …", or "Push off"; a Push on/off toggle; "Open staging folder"; **"Rescan now"** (*owner*: the watcher can miss
  files).
- **Queue page**: push items appear as rows tagged "Push → PS5 name", with the same progress/pause/cancel/retry as
  other rows, plus Overwrite/Skip for the bigger-file case.
- **Browse** on a PS5 site: the busy status line above the remote pane while waiting for the lease.
- Server page: no new controls. *Call:* if a server user's root is a staging folder (or contains one), the user row
  shows a small "→ PS5 <name>" hint so the owner sees where those uploads go.

## Testing (what the plan must cover; loopback + fake clocks)

- **PS5 fake**: a loopback single-connection FTP server (Ferry's own server in LegacyMode or a dedicated
  fake) that **records concurrent TCP connections**, can refuse new connections (offline), can answer 550 (offline
  simulation), can drop mid-transfer, and can run with or without SIZE/APPE.
- **Key test (owner)**: push + Browse listing + a forced retry running together → **max concurrent connections == 1**.
- **Key test (owner)**: Browse during a push shows "PS5 busy: pushing <name> (<n>%)" (not an error) and lists
  normally after the push releases the lease.
- Offline: preflight refuses → "PS5 offline" within ~2 s (fake clock), no attempts used.
- **PS5 comes back online** (*owner*): fake refuses, the fake clock advances through the 10/30/60 s schedule, the
  fake starts accepting → the push starts on the next re-check, and the state log has one line per change.
- Login refused (530) → "login refused", Push stops, no offline loop. Missing target folder → one MKD → push works;
  MKD refused → "target folder problem: <reply>", Push paused. 550 mid-file → per-file rules.
- "Rescan now" finds a file the watcher never reported.
- Site names with forbidden characters/reserved names give a valid staging path.
- Detection: half-uploaded file via Ferry's server (connection dropped) is **not** pushed; completed upload is pushed;
  local drop waits 5 s stable + no open handle; ignored names/Hidden+System/links never pushed; nothing outside the
  staging folder is ever read.
- Resume: drop mid-file → resumes with APPE from the PS5's size; no-APPE server → restarts from 0; verify size.
- A smaller or bigger file Ferry didn't write → waits for Overwrite/Skip, never APPE (would corrupt); Ferry's own
  earlier version → sent from 0; same size, no record → marked sent without transfer.
- Skip / Cancel / Failed and "incomplete upload" holds survive a rescan and a restart; a changed file clears them.
- Sent record survives restart; changed file is pushed again; staged files are never deleted.
- Idle release: Browse releases the PS5 connection after 10 s idle (fake clock) and reconnects on next use.
- PC sites unchanged: Browse keeps its connection and parallel transfers exactly as today.

## Left to the builder (plan)

- Class names, where the lease registry lives, how the queue worker acquires the lease (wrapper around the remote
  factory vs. a hook in `TransferQueue`), event shapes, JSON layout of the sent record, exact UI layout within the
  existing Style C components, and how the PS5 fake is built (reuse Ferry's server vs. a small dedicated fake).
