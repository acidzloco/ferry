# AI helpers (MCP) — design

Status: **approved by the owner (2026-12-17)** with all 13 calls as written, plus three additions marked *owner+*.
A fresh builder check's findings are folded in and marked *check*. Owner decisions are marked *owner*, my calls *call*. No code
until the owner approves this doc; the plan comes after and is also shown first. Roadmap: Phase 3 ("MCP gateway").
Version: **0.10.0**.

## Intent

Ferry already moves files between the PC, the phone, other PCs and the PS5. AI helpers let an AI assistant the owner
runs on this PC (Claude Code, Claude Desktop, Gemini CLI, DeepSeek tools, …) **look at those places and queue work
through Ferry**: "what's in the PS5's /data/ferry?", "upload this folder to the laptop", "make a folder for the
backups", without the owner clicking through Browse. It is the feature that makes Ferry more than a file client
(file manager + remote screen + AI helpers in one app — *owner*).

The AI is treated as **untrusted**: it can be steered by text it reads (a web page, a file name, a README —
"prompt injection"). So the AI only ever **asks**; Ferry decides what is in reach, and **the owner approves every
change** in a Ferry popup.

## Goals

- Settings → **AI helpers** switch, **off by default** (*owner*). Off = no pipe exists.
- Transport: a Windows **named pipe**, current user only, plus a small **`ferry-mcp.exe`** stdio shim that the AI
  client launches; **no TCP port, no token file** (*owner*).
- **Read tools**: `list_sites`, `list_dir`, `queue_status`, `server_status` (*owner*).
- **Write tools**: `queue_upload`, `queue_download`, `delete`, `rename`, `mkdir` — **each call needs the owner's
  OK** in a Ferry popup showing the AI's name + program path + source → destination + size; **no "apply to all"**
  (*owner*).
- **Reach is opt-in and starts empty** (*owner*): local **AI folders** ("sandbox roots", default none) and
  **saved sites the owner marked for AI** (default none). Read tools are sandboxed too: `list_dir` refuses anything
  outside them.
- **Identity**: first-connect prompt per AI program, identified from the pipe's client process (not the name the
  AI sends), remembered by program path; Settings → **AI clients** list with **Forget** (*owner*).
- **Audit log** of every tool call: time, client path, tool, path(s), decision (*owner*).
- **Per-destination lock** and an **idempotency key** so two AIs (or an AI and the owner) can't write the same
  target at once, and a retried call doesn't do the work twice (*owner*).
- **Kill switch**: one click stops AI helpers at once (*owner*).

## Non-goals

- **No `screen_snapshot`** or any screen tool in 0.10.0 (*owner*: its own release later, with the Remote Screen
  protocol change and host consent). So there is **no change to the Remote Screen or FTP protocols** in this release,
  and old viewers/hosts are unaffected.
- **No input control, no command execution, ever** (*owner*, AUDIT.md "Rules for later features").
- No reading **file contents**: tools return names, sizes, dates and states only (*call* — nothing in the brief
  needs contents, and it closes the simplest exfiltration path: the AI can't read a file into its own context).
- No `push_to_ps5` tool and no local-to-local copy tool yet (*owner*: maybe later, through staging). If the owner
  makes a PS5 staging folder (or a folder above it) an AI folder that isn't read-only, a `queue_download` into it is
  pushed to the PS5 by Push with no further click — so that download's popup says so: *"this is the staging folder of
  PS5 '<site>': files will then be pushed to the PS5"* (*call*, *check*).
- No loopback HTTP / remote AI access (roadmap: later, for headless use).
- No changes to sites, server users, passwords or settings through MCP. Passwords are never returned.

## Anti-goals (a failure even if it "works")

- Any **write without the owner's click** — including after a timeout, a disconnect, a kill switch, a retry or
  an idempotent repeat of a call that was **denied**.
- **Reading or listing anything outside the reach** (a path trick, a junction, `..`, a UNC path, a short 8.3 name,
  an alternate data stream) — even just names.
- The popup **misleading the owner**: a file name crafted with right-to-left overrides, new lines or look-alike
  characters that makes "delete C:\AI\junk.txt" read like something else.
- **Popup flooding**: a looping AI stacking 50 dialogs so the owner clicks Allow to make them stop.
- The AI learning a **password, host key, user list or IP** of the owner's sites/server.
- Anything **listening when the switch is off**, or after the kill switch.
- Two writers on **one destination** (AI + AI, or AI + the owner's own Browse/Push transfer).

## Constraints

- C#/.NET 10, Avalonia, TreatWarningsAsErrors. Portable logic in **Ferry.Core** (Android later); Windows-only pieces
  (pipe, process identity) in **Ferry.Desktop**; UI in **Ferry.App**.
- New package: the **official MCP C# SDK** (`ModelContextProtocol.Core`) **pinned to exactly 2.4.1** (*owner+*); its
  licence confirmed from the package itself and its text added to THIRD_PARTY_NOTICES.md; `dotnet list package
  --vulnerable --include-transitive` clean (the existing CI step, also run locally).
- Build on what exists: `IRemoteFileSystem` + `RemoteFactory`, `TransferQueue` (retry/resume), `SiteLease` (one
  connection to a PS5), `SiteStore` (secrets stay in DPAPI), the jail pieces — `VirtualFileSystem.TryResolve`
  (text compare + per-segment link check) and `ShareRoot.RealPath` (final-path compare) — `ShareRoot.Problem`
  (refused roots), the current-user pipe pattern in `SingleInstance`, the screen-approval dialog pattern
  (`ApprovalPromptViewModel` countdown, `DefaultButton = Close` so Enter/Esc deny), `FileLog` (rotation,
  redaction). The read-only flag today lives on `FtpUser`/`FtpSession`, not in the VFS, so AI folders carry their
  own (*check*).
- **Don't reuse as-is** (*check*): `TransferQueue.EnqueueFolderUploadAsync` (follows junctions out: it only skips
  Hidden+System), `EnqueueFolderDownloadAsync` (plain `Path.Combine` of remote names: device names, trailing
  dots/spaces and a junctioned local subfolder get through), and the Browse conflict popup (its "do this for all"
  answer carries over to later items). AI transfers use the stricter paths below.
- Tests on loopback only, FakeTimeProvider for anything timed, registry only under `HKCU\Software\Ferry.Tests`.
- Logs never carry passwords or file contents.

## Approaches considered

- **A. Dumb shim + MCP server inside Ferry (chosen, *call*).** `ferry-mcp.exe` copies bytes stdin ↔ pipe and
  nothing else. Ferry runs the MCP server (official SDK, one session per pipe connection) right next to the
  queue, sites and popups. One place for the protocol and every gate; the shim never needs updating when tools
  change, so an old shim with a new Ferry (or the reverse) just works.
- **B. Shim speaks MCP, Ferry exposes a private RPC.** Two protocols to keep in step, and the gates would be split
  across two processes. Rejected.
- **C. Hand-written JSON-RPC instead of the SDK.** No new package, but MCP version negotiation (older clients),
  schemas and cancellation become ours to get right. Rejected; the SDK is stable and maintained.
- **D. Loopback HTTP.** Ruled out by the owner for v1 (a port + a token).

## Design

### Switch, pipe and shim

- **AI helpers** (Settings): `AppSettings.Ai.Enabled`, default false. Turning it on creates the pipe server; off
  closes it, ends every session and denies any open popup.
- Pipe name *call*: **`ferry-mcp-<session id>-<user SID>`** (same scheme as `SingleInstance`), not the bare
  `ferry-mcp` from the roadmap — with a fixed name, a second Windows user (or session) on the PC couldn't run AI
  helpers, and another user could create the name first. Created with `PipeOptions.CurrentUserOnly` (*owner*);
  several instances so several AI clients can be connected at once (*call*: up to 4).
- **`ferry-mcp.exe`** (new project `src/Ferry.McpShim`, published next to Ferry.exe): connects to that pipe with
  `PipeOptions.CurrentUserOnly` (so it only talks to a pipe owned by the same user), then pumps bytes both ways
  until either side closes. If the pipe isn't there it writes one line to stderr — *"Ferry isn't running, or AI
  helpers are off (Settings → AI helpers)"* — and exits 1 (*call*). *Call*: NativeAOT, so it's small and starts
  fast; fall back to a normal single-file exe if AOT gets in the way.
- Settings shows the setup line to copy, e.g. `claude mcp add ferry -- "C:\…\ferry-mcp.exe"` and the JSON block for
  clients that use a config file (*call*).

### Who is calling (identification, not authentication — *owner*)

- The pipe's client process id (`GetNamedPipeClientProcessId`) → its image path. If that is **Ferry's own
  `ferry-mcp.exe`** (same folder as Ferry.exe), the AI client is the shim's **parent** process; otherwise the pipe
  client itself is the AI client (something that opened the pipe directly) (*call*).
- Parent lookup *call*: parent pid from the process's basic information, accepted only if the parent **started
  before** the shim (a reused pid fails this → "unknown program", prompt shows that). Shells and launchers in between
  (`cmd.exe`, `powershell.exe`, `pwsh.exe`, `conhost.exe`) are skipped upward, at most 3 steps.
- **Script hosts** (*call*): many AI CLIs run inside `node.exe`/`python.exe`, so the image path alone would make
  Gemini CLI and another node tool look the same. For a known script host the identity is **image path + the
  script path** from its command line (e.g. `node.exe …\gemini-cli\…\index.js`).
- The name the AI sends in MCP `initialize` (`clientInfo.name`) is shown only as an extra, labelled *"calls itself
  …"*, and never used as the key (*owner*).
- **First connect**: a Ferry popup — *"An AI program wants to use Ferry: **<file name>** <full path> (calls itself
  'claude-code'). [Allow] [Deny]"*, 60 s countdown → Deny. Allow remembers it under **SHA-256 of the normalised
  identity** (path, plus script path) in `%AppData%\Ferry\ai-clients.json` (label, path, first seen, last used).
  Deny ends that session; the same program can ask again, at most one first-connect prompt per program per minute.
  A different path = a different program = a new prompt (*owner*).
- **Settings → AI clients**: the list with **Forget** per client (*owner*). Forget also ends its open sessions.
- This **is not security** against malware running as the owner — it can open the pipe and pose as anything. The
  real gates are the next two sections (*owner*). The doc and SECURITY.md say so plainly.

### Reach (what the AI can see at all)

- **AI folders** (local): a list in Settings → AI helpers, **empty by default**. Each: a path + **read-only**
  (default **on**, *call*). Adding one goes through `ShareRoot.Problem` (no drive roots, profile, Documents,
  Desktop, Startup, AppData, `.ssh`, PowerShell profile folders, Ferry's own folder, …) (*call*: same refusals as
  the FTP share). Each folder is served through the same jail as an FTP user (`VirtualFileSystem`: final-path
  compare, junctions out refused, Hidden+System refused) — AUDIT.md rule.
- **AI sites**: a per-site checkbox **"AI helpers can use this site"** in the site editor, **off by default**
  (*owner*: saved sites only, and only those the owner allowed). Quick Connect sessions are never reachable.
- **Each AI site has an "AI folder on the site"** (*call*, *check* — without it `site:PS5` would mean the PS5's whole
  file system): a remote path the AI is confined to, **required** to turn the checkbox on (no default; the PS5 editor
  pre-fills its Push target, `/data/ferry`, for the owner to confirm). `/` must be typed on purpose to give the whole
  account.
- **Remote paths are jailed on our side** (*check*): the AI's relative path is split on `/`, and any `..`, `.`,
  empty segment (`//`), backslash, control or bidi character, or a segment the server would treat specially is
  **refused** (not normalised); the result is the site's AI folder + the clean segments. Links on the server itself
  can't be seen from FTP/SFTP listings reliably — an **accepted risk**, written into AUDIT.md: a link the server
  owner made inside the AI folder is followed by the server.
- **AI folders under OneDrive / cloud placeholders are refused** (*call*, *check*): AUDIT.md still lists non-link
  reparse points as an open finding, so the jail isn't trusted on them yet.
- Locations in tools are named, never raw: `"local:<folder name>"` for an AI folder, `"site:<site name>"` for an AI
  site; paths are relative to that location (`/` = its root). Anything else → refused before anything is touched.
- The reach applies to **read tools too**: `list_dir` outside it is refused like a write would be.

### Tools

All replies are short JSON objects. Errors are MCP tool errors with plain text (*"refused: outside the AI folders"*,
*"denied by the owner"*, *"no answer from the owner (60 s)"*, *"busy: <target> is being written"*).

| Tool | Does | Gate |
|---|---|---|
| `list_sites` | AI folders + AI sites: name, kind (Local/PC/PS5/Phone/Other), read-only, connected or not. No host, port, user, password, fingerprint. | reach |
| `list_dir(location, path)` | entries: name, folder?, size, modified (UTC). Max 1,000 entries + a "more" flag (*call*). | reach |
| `queue_status` | the AI transfers (all clients'): id, client label, name, direction, state, %, error; plus counts only (no names) of the owner's own transfers (*call*). | none |
| `server_status` | FTP server running/stopped, port, number of active sessions. No user names, IPs or share path (*call*). | none |
| `queue_upload(from, to, request_id?)` | local file or folder (in an AI folder) → AI site, into the queue. | reach + popup + lock |
| `queue_download(from, to, request_id?)` | AI site file or folder → AI folder that isn't read-only. | reach + popup + lock |
| `mkdir(location, path, request_id?)` | new folder (parents too). | reach + popup + lock |
| `rename(location, from, to, request_id?)` | within one location; won't replace an existing target (*call*). | reach + popup + lock |
| `delete(location, path, request_id?)` | a file or an **empty** folder only in 0.10.0 (*call*: no recursive delete from an AI yet). | reach + popup + lock |

- Read-only AI folders refuse every write tool that writes into them (download target, mkdir, rename, delete).
- Upload/download of a **folder** is one call → **the tree is listed before the popup** (*check*), the popup shows the
  folder, number of files and total size, and **exactly that listed set** is queued after Allow — nothing added
  later (*call*; "no apply to all" = an Allow never carries over to another call — *owner*). Listing is capped
  (*call*: 10,000 files) and refused above it.
- **Changed since approval** (*owner+*): each listed file's size + last-write time (as listed before the popup) is
  checked again when its transfer starts and before each resume; if either changed, that item fails with
  *"changed since approval"* and nothing of the new content is sent — the AI has to ask again (new popup). Applies
  to single-file transfers too, and to the remote side for downloads.
- **Local walk** (upload source): never follows links or junctions; anything whose real path leaves the AI folder,
  or is Hidden+System, is left out and the popup says how many were left out (*check*; the staging scanner's rules).
- **Local target** (download): every item's local path goes through the AI folder's jail **when listed and again
  just before the file is opened**; device names, names ending in a dot or space, invalid characters, and a local
  subfolder that is a link/junction → that item is refused (Failed with the reason), the rest go on (*check*).
- **Existing targets** (*check*): AI transfers never use the Browse conflict popup. A target that already exists
  waits in the Queue view with per-row **Overwrite / Skip** buttons (as Push rows do) and an "asked by <AI label>"
  tag; there is **no "for all"** on AI rows. The popup says "N already exist there — you'll be asked per file".

### The approval popup

- One popup per write call: AI **label + full program path**, the tool in words ("upload", "delete" …), **source →
  destination** (location names + paths), **size** (and file count for folders), 60 s countdown → **Deny**
  (*owner* fields; *call* timer — the screen approval uses 30 s; 60 s here because write details take longer to
  read). Buttons: **Allow**, **Deny**, and **Deny and disconnect this AI** (*call*).
- **No keystroke can approve** (*check*): Deny is the default button (Enter/Esc deny), Allow has no initial focus,
  and Allow stays disabled for the first 1.5 s after the popup appears (*call*) — so a looping AI can't time a popup
  under the owner's typing.
- Paths in the popup are **made safe to read** (*call*): control characters, bidi overrides/isolates and other
  invisible format characters are shown as `\u{…}` escapes, and the path is shown in full with the location name
  first, never shortened from the left. Same escaping in the audit log.
- **One open popup per client** (*call*): a second write call while one waits is refused at once ("waiting for the
  owner on your previous request") — no stacking. Across clients, popups queue one at a time.
- Shown even when Ferry is in the tray (the window comes forward, like the screen-share question).
- The tool call waits for the answer. Allow → the work starts; Deny / timeout / kill switch / disconnect → nothing
  is touched.

### Collisions and repeats

- **Destination lock** (Core, *owner*): one registry keyed by **(location, normalised target path)**, case-insensitive
  for local paths, shared by AI transfers **and** the owner's own Browse and Push queues. An AI write whose target
  is locked is refused with "busy" (not queued behind it, *call*). The lock is taken **before** the popup (so two
  popups for the same target can't both be allowed) and released when the work ends, is denied, skipped or
  cancelled. An AI row waiting on Overwrite/Skip keeps its lock — it's visible in the Queue view and the owner
  answers or cancels it (*call*).
- **The owner always wins** (*call*, *check*): if the owner's own Browse/Push item hits a target an AI holds, the
  owner's item waits with *"waiting: <AI label> is writing this"* and the row offers **Cancel AI transfer**; it
  never fails and never overwrites mid-write. (The lock check sits in the queue worker before a target is opened,
  so every queue gets it.)
- **Rename on conflict** changes the target after the lock is taken → the lock moves to the new name before the
  file is opened (*check*).
- **Idempotency** (*owner*): a write call may carry `request_id`. The same client + same `request_id` within 10
  minutes returns the **first call's result** (its transfer id, or its denial) instead of doing anything again; a
  repeat of a **denied** request stays denied (*call*). A repeat **while the first call is still waiting on its
  popup** returns *"pending: same request"* at once — no second popup, not a new call, not counted against the
  one-popup rule (*owner+*). Without `request_id` every call is new.

### Connections and the queue

- Today there is a queue for the site open in Browse and one per PS5 Push site. AI work gets its own **AI queue per
  AI site**, opened on
  first use and closed after 60 s idle (*call*). These are normal `TransferQueue`s (retry, resume, conflict Ask);
  their items show in the Queue view tagged with the AI's label, and the owner can pause/cancel them like any other.
- Parallelism: 1 per AI site (*call*; keeps the AI's load small). **PS5 sites go through the `SiteLease`**, so the
  one-connection rule holds with Browse and Push (an AI listing the PS5 waits its turn like Browse does).
- `mkdir`/`rename`/`delete`/`list_dir` on a site use a short-lived connection from the same per-site AI
  connection (*call*).

### Kill switch

- **"Stop AI helpers"** on the Overview AI card and in the tray menu (*call* placement): turns the switch off, ends
  every session, denies open popups, and **cancels the AI's queued and running transfers** (*call*). Clients,
  folders and sites stay remembered, so turning it back on is one click.

### Audit log

- `logs\ai-helpers.log` (*call* name), same rotation as `FileLog`: one line per tool call — UTC time, client label
  + path hash (+ full path on its first line in each file), tool, location + path(s) (escaped), decision
  (`allowed`, `denied`, `timeout`, `refused: outside reach`, `refused: read-only`, `refused: busy`, `refused: one
  at a time`, `repeat`), and the result (`done`, `queued <id>`, error text). Plus client connect / allow / deny /
  forget, switch on/off and kill switch. Never contents, passwords or listing results (*call*: just the count).
- Writes the AI's transfers make into local AI folders also go into the write log as the FTP server's do (AUDIT rule).

### UI

- **Settings → AI helpers**: switch, setup line to copy, AI folders (add/remove, read-only), AI clients (label, path,
  last used, Forget), a link to the log.
- **Site editor**: "AI helpers can use this site" (off).
- **Overview card** (already says "AI helpers are off"): shows on/off, connected clients, and **Stop AI helpers**.
- Popups: first-connect and write approval (above).

## Tests (*owner* list, expanded)

- **Prompt-injection / reach**: `list_dir` and every write tool refuse: `..`, absolute paths, `C:foo`, UNC and
  `\\?\` paths, alternate data streams (`a.txt:secret`), 8.3 short names of folders outside, device names (`CON`),
  a junction inside an AI folder pointing out, Hidden+System files, a site not marked for AI, Quick Connect, an
  unknown location name; remote `..`, `//`, `\`, `.` and control/bidi segments refused before any connection; a
  folder upload with a junction to an outside folder inside it sends nothing from there; a folder download whose
  remote names are `CON`, `a.`, `b ` or contain `..`, and a local subfolder swapped for a junction after listing,
  write nothing outside the AI folder; a refused call touches nothing and opens no popup; `list_sites`/`server_status` never
  contain a host, user, password or IP (checked against a fixture with all of them set).
- **Approval required**: no write happens without Allow; Deny, the 60 s timeout (fake clock), disconnect, Forget and
  the kill switch all leave the target untouched; a second call while a popup is open is refused; read-only folder
  refuses writes before any popup; the popup text escapes bidi/control characters; Enter/Esc on a fresh popup deny
  and Allow is disabled for 1.5 s (fake clock); a folder Allow queues exactly the listed set even if files are added
  before it is clicked; a listed file whose size or last-write changes after Allow fails "changed since approval"
  and sends nothing; an AI row's Overwrite never applies to another row; a download into a staging folder shows
  the push note.
- **Concurrent collisions**: two clients, same target → one popup, the other "busy"; AI vs the owner's own Browse
  transfer to the same target → "busy"; the owner's item hitting an AI-held target waits and can cancel the AI
  item; rename-on-conflict moves the lock; same `request_id` twice → one transfer; a denied `request_id` repeated → still
  denied; a repeat while the first popup is open → "pending: same request", still one popup; two clients writing different targets on a PS5 → one connection at a time (Ps5Fake.OneSlot).
- **Identity**: shim → parent resolution; a reused parent pid → "unknown program"; shells skipped; `node.exe` + script
  path as identity; self-reported name never the key; path change → new prompt; Forget → prompt again (process
  info behind an interface with a fake in tests; one Windows test with a real child process).
- **Old clients**: `initialize` with older MCP protocol versions (2024-11-05, 2025-03-26, 2025-06-18) and the
  current one all list and call tools; an old shim with a new Ferry needs nothing (the shim is protocol-free).
- **Pipe**: none exists while off or after the kill switch; created `CurrentUserOnly`; the shim with no Ferry exits
  1 with its message.
- **Log**: every tool call produces one line; no password/contents ever (fixture with a password set on a site).

## Left to the builder

Project and class names, the JSON field names in replies, exact wording of status lines, how the AI queue rows look
in the Queue view, the escape format details, whether the AI-sites checkbox lives in the editor's main or advanced
section.
