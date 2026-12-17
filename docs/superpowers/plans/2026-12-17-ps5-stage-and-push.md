# PS5 Stage-and-Push Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Files staged on the PC (phone uploads through Ferry's server, or local drops) are pushed to a PS5 site one at a
time over a single, shared, leased FTP connection, with fast offline handling, safe resume and remembered choices.

**Architecture:** Core gets a `Ferry.Core.Push` namespace: a per-site `SiteLease`, a greeting `Ps5Preflight`, a
`PushRemote` decorator (MKD-once + error typing), a `PushRecord` (per-version marks in %AppData%), a `StagingScanner`
(ready-file detection) and a `PushService` (state machine) that feeds one file at a time into the existing
`TransferQueue`, which gains an item gate so the lease is held for a whole file. The FTP server raises in-process
file-write events. The App wires Browse (PS5 sites) to the same lease with a 10 s idle release, and adds the site
fields, the PS5 card status/actions and push rows on the Queue page.

**Tech Stack:** .NET 10, C#, FluentFTP (existing), Avalonia 12 + FluentAvalonia + CommunityToolkit.Mvvm, xunit 2.9
(Core/Screen tests, `CancellationToken.None`), xunit.v3 (App tests, `TestContext.Current.CancellationToken`),
Microsoft.Extensions.TimeProvider.Testing (`FakeTimeProvider`).

**Spec:** `docs/superpowers/specs/2026-12-17-ps5-stage-and-push-design.md` (approved with owner rulings).

## Global Constraints

- Lease, preflight-under-lease and Browse 10 s idle release apply to **PS5 sites only**; PC/phone/other sites behave
  exactly as today (tests must prove it).
- Never more than **one** concurrent TCP connection to a PS5 from Ferry (push + browse + retry + preflight).
- Preflight = TCP connect **and** a `220` greeting within **2 s**; refused/timeout → `Offline`, connected-no-greeting →
  `NotAnswering`; neither uses a retry attempt.
- Offline re-check schedule **10 s → 30 s → 60 s (then every 60 s)**; back to 10 s on a new failure or a newly staged
  file. One log line **per push-state change**, never per retry/re-check.
- Reply mapping: login 530/534 → `LoginRefused`, Push stops (site's Push switched off); 550 on the target folder →
  MKD once (parents too) → on failure `TargetProblem: <reply>`, Push paused; 550 on STOR/APPE into an existing folder
  at file start → `TargetProblem`; 550 on SIZE/listing of a file → file absent (normal); mid-file errors → existing
  per-file rules (5 attempts, 1/2/4/8 s).
- Resume (APPE) **only** when the push record marks this exact version (relative path + size + last-write UTC)
  `InProgress`; record shows an earlier version Ferry pushed → overwrite from 0; same size and no record → mark sent;
  any other size with no record → **Overwrite / Skip asked**, never touched.
- Ignored in staging: `*.ferrypart`, `*.tmp`, names starting with `.`, Hidden+System files, reparse points (never
  followed; walk stays inside the staging folder's real path).
- Server uploads push only after a **Completed** write event **and** 5 s stable + exclusive open; `Incomplete` holds
  are persisted and beat the local-drop rule until a Completed event or "Push anyway". Local drops: 5 s stable + no
  open handle.
- Staged files are never deleted by Ferry. Defaults: staging `C:\FerryStaging\<sanitized site name>`, Push-to
  `/data/ferry`, Push off, read-back verify off. Push record at `%AppData%\Ferry\push\<site id>.json`.
- Exact UI strings: `PS5 busy: pushing <name> (<n>%)`, `PS5 offline`, `PS5 not answering (busy?)`,
  `Login refused — check the site`, `target folder problem: <reply>`, `PS5 already has a different <name> — choose`,
  `waiting for the upload to finish`, `All sent`, `Push off`, buttons `Rescan now`, `Push anyway`, `Open staging folder`.
- Tests: loopback only, fake clocks for anything timed, no real PS5. Logs never contain file contents.
- Version after the last task: **0.9.0**. Release build `-warnaserror` 0 warnings. No push to GitHub.

## Review Focus

1. A staged file that **changes while it is being pushed** (phone re-uploads) must not be marked sent with the old
   size — it is pushed again as a new version. → test in Task 8.
2. **Push switched off or Ferry closed mid-file** → the item pauses, the lease is released at once, and on the next
   start the record's `InProgress` mark resumes it with APPE. → tests in Task 8.
3. **A staged file deleted while waiting or queued** → dropped quietly (no Failed row, no retry loop). → test in Task 8.
4. **Unicode and long names** (Malay/Japanese game names, >100 chars) staged → pushed with the same name under the
   target folder (FtpRemote is UTF-8). → test in Task 8.
5. **Staging folder changed in the site editor while files wait** → the service restarts on the new folder; the old
   folder's files are no longer pushed; record entries keyed by relative path stay. → test in Task 9.

---

### Task 1: SiteLease and registry

**Files:**
- Create: `src/Ferry.Core/Push/SiteLease.cs`
- Test: `tests/Ferry.Core.Tests/Push/SiteLeaseTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record LeaseHolder(string What, int? Percent);`
  - `public sealed class SiteLease { LeaseHolder? Holder { get; } event Action? Changed; Task<LeaseHandle> AcquireAsync(string what, CancellationToken ct); }`
  - `public sealed class LeaseHandle : IAsyncDisposable { void Report(int percent); void Rename(string what); }`
    (dispose releases once; double dispose is a no-op).
  - `public sealed class SiteLeaseRegistry { SiteLease Get(Guid siteId); }` (same instance per id).

- [ ] **Step 1: Write failing tests** — `Only_one_holder_at_a_time_and_waiters_go_in_order` (second/third `AcquireAsync`
  not completed until the first handle is disposed; then FIFO), `Holder_is_visible_with_progress_and_raises_Changed`
  (`Holder == new LeaseHolder("pushing a.pkg", 34)` after `Report(34)`; `Changed` fired on acquire/report/release),
  `A_cancelled_waiter_does_not_take_the_lease_later`, `Registry_returns_the_same_lease_per_site`.
- [ ] **Step 2: Run** `dotnet test tests/Ferry.Core.Tests --filter FullyQualifiedName~SiteLeaseTests` — Expected: build
  error (types missing).
- [ ] **Step 3: Implement** with a `SemaphoreSlim(1,1)` and a `Lock` for `Holder`.
- [ ] **Step 4: Run** the same filter — Expected: PASS.
- [ ] **Step 5: Commit** `feat(push): per-site connection lease`.

### Task 2: PS5 fake for tests (single connection, counts connections)

**Files:**
- Create: `tests/Ferry.Core.Tests/TestUtil/Ps5Fake.cs` (self-contained: only Ferry.Core + BCL, so App tests can link it)
- Modify: `tests/Ferry.App.Tests/Ferry.App.Tests.csproj` — `<Compile Include="..\Ferry.Core.Tests\TestUtil\Ps5Fake.cs" Link="TestUtil\Ps5Fake.cs" />`
- Test: `tests/Ferry.Core.Tests/Push/Ps5FakeTests.cs`

**Interfaces:**
- Produces: `public sealed class Ps5Fake : IAsyncDisposable` — a loopback TCP proxy in front of Ferry's own
  `FtpServer` (`LegacyMode = true`, `MaxConnections = 1`, plain FTP, `BindAddress = Loopback`, one user `ps5`/`ps5`,
  root = a temp folder):
  - `static Task<Ps5Fake> StartAsync(bool appe = true, bool size = true)` (disable via `DisabledCommands`)
  - `int Port`, `string Root`, `int MaxConcurrent`, `int Current`, `int Accepted`
  - `Offline` (bool; true = proxy refuses: closes its listener so connects are refused), `Silent` (accept, never
    forward → no greeting), `void DropAfter(long bytes)` (cuts the next data-carrying connection pair after N bytes),
    `void DenyFolder(string virtualPath)` (make it read-only so MKD/STOR answer 550), `ConnectionProfile Profile`
    (host 127.0.0.1, port, user/pass, MaxConnections 1).

- [ ] **Step 1: Write failing tests** — `Counts_concurrent_connections` (two raw TCP clients → `MaxConcurrent == 2`
  at the proxy even though the server refuses one), `Offline_refuses_connects`, `Silent_accepts_without_greeting`,
  `Serves_a_real_ftp_login_through_the_proxy` (FtpRemote connect + list root).
- [ ] **Step 2: Run** `--filter FullyQualifiedName~Ps5FakeTests` — Expected: build error.
- [ ] **Step 3: Implement** (proxy counts control *and* data connections — PASV data ports are proxied too, rewriting
  the 227 reply to the proxy's own data listener).
- [ ] **Step 4: Run** — Expected: PASS. Build `tests/Ferry.App.Tests` — Expected: compiles with the linked file.
- [ ] **Step 5: Commit** `test: loopback PS5 fake that counts connections`.

### Task 3: Ps5Preflight

**Files:**
- Create: `src/Ferry.Core/Push/Ps5Preflight.cs`
- Test: `tests/Ferry.Core.Tests/Push/Ps5PreflightTests.cs`

**Interfaces:**
- Consumes: `Ps5Fake` (Task 2).
- Produces: `public enum PreflightResult { Online, Offline, NotAnswering }`;
  `public static class Ps5Preflight { static readonly TimeSpan Timeout = 2 s; static Task<PreflightResult> CheckAsync(string host, int port, TimeProvider time, CancellationToken ct); }`
  (connects, reads one line, `Online` only if it starts with `220`, then closes the socket before returning).

- [ ] **Step 1: Write failing tests** — `Online_when_the_greeting_arrives`, `Offline_when_refused`,
  `NotAnswering_when_no_greeting_within_2_s` (Silent fake; `FakeTimeProvider.Advance(2 s)` completes it; assert it did
  not complete before the advance), `Closes_its_connection_before_returning` (`fake.Current == 0` after the call).
- [ ] **Step 2: Run** `--filter FullyQualifiedName~Ps5PreflightTests` — Expected: build error.
- [ ] **Step 3: Implement** — timeout via `Task.Delay(Timeout, time, ct)` raced with connect+read.
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(push): greeting preflight with 2 s timeout`.

### Task 4: TransferQueue item gate, failure, same-size-done, read-back verify

**Files:**
- Modify: `src/Ferry.Core/Transfer/TransferQueue.cs`, `src/Ferry.Core/Transfer/TransferItem.cs`
- Create: `src/Ferry.Core/Transfer/ItemGate.cs`
- Test: `tests/Ferry.Core.Tests/TransferQueueGateTests.cs`

**Interfaces:**
- Produces:
  - `public interface IItemLease : IAsyncDisposable { Task<bool> StillAvailableAsync(CancellationToken ct); }`
  - `public delegate ValueTask<IItemLease> ItemGate(TransferItem item, CancellationToken ct);`
  - `public sealed class SiteUnavailableException(string reason) : Exception(reason)`
  - `TransferQueue` ctor gains `ItemGate? gate = null` (last parameter). With a gate: entered **before** the attempt
    loop and held until the item settles; the worker's connection is disposed at the end of every item, before the
    gate is released. Gate throws `SiteUnavailableException` → item `Paused`, `Error = reason`, `Attempts` unchanged.
    A connect/transient failure inside an attempt → `StillAvailableAsync`; false → item `Paused` with
    `Error = "PS5 offline"`, that attempt not counted.
  - `TransferQueue.EnqueueUpload(string localPath, string remotePath, Action<TransferItem>? configure = null)`
    (configure runs before the item is queued).
  - `TransferItem`: `public Exception? Failure { get; internal set; }` (set on Failed), `public bool SameSizeIsDone
    { get; set; }` (existing target not started by Ferry with equal size → `Skipped` and `AlreadyThere = true`),
    `public bool AlreadyThere { get; internal set; }`, `public bool VerifyReadBack { get; set; }` (after the size
    check read the remote back and compare SHA-256 with the local file; mismatch → `IOException("Checksum
    mismatch after upload.")`), `internal bool TargetStarted` becomes settable by Core callers (already internal).
  - `public event Action<TransferItem>? ItemSettled` (state left Running/Queued for Completed, Failed, Skipped,
    Cancelled, Paused or NeedsDecision) and `public event Action<TransferItem>? TargetWriteStarted` (first
    `OpenWriteAsync` of the item succeeded).

- [ ] **Step 1: Write failing tests** (MemoryRemote + a recording gate) — `Gate_is_held_for_the_whole_item_including_retries`
  (FlakyStream fails twice; gate entered once, released once, after `Completed`),
  `Connection_is_closed_before_the_gate_is_released`, `Gate_refusal_pauses_without_using_an_attempt`,
  `Transient_failure_with_site_gone_pauses_without_counting`, `Same_size_existing_target_is_marked_already_there`,
  `Read_back_verify_catches_a_corrupt_copy` (MemoryRemote mutates one byte after write → Failed "Checksum mismatch"),
  `Failure_holds_the_exception`, `Ungated_queue_keeps_its_connection_between_items` (today's behaviour, connect count 1
  for two items).
- [ ] **Step 2: Run** `--filter FullyQualifiedName~TransferQueueGateTests` — Expected: build error.
- [ ] **Step 3: Implement** in `RunItemAsync`/`WorkerAsync`/`UploadOnceAsync`.
- [ ] **Step 4: Run** the filter, then all of `tests/Ferry.Core.Tests` — Expected: PASS (existing queue tests unchanged).
- [ ] **Step 5: Commit** `feat(queue): item gate, failure, already-there and read-back verify`.

### Task 5: PushRemote — MKD once, typed login/target errors

**Files:**
- Create: `src/Ferry.Core/Push/PushRemote.cs`, `src/Ferry.Core/Push/PushErrors.cs`
- Modify: `src/Ferry.Core/Transfer/TransferQueue.cs` (`IsPermanent` includes the two new exceptions)
- Test: `tests/Ferry.Core.Tests/Push/PushRemoteTests.cs`

**Interfaces:**
- Consumes: `Ps5Fake` (Task 2).
- Produces: `public sealed class LoginRefusedException(string reply, Exception inner)`,
  `public sealed class TargetFolderProblemException(string reply, Exception? inner)` (message = `target folder
  problem: <reply>`); `internal sealed class PushRemote(IRemoteFileSystem inner) : IRemoteFileSystem` —
  `ConnectAsync` maps 530/534 to `LoginRefusedException`; `OpenWriteAsync` on a missing parent (`StatAsync(parent)
  == null`) runs MKD for each missing parent **once per item**, then retries the open; MKD failure or a 550 on the
  open into an existing folder → `TargetFolderProblemException(server reply text)`; everything else passes through.

- [ ] **Step 1: Write failing tests** — `Missing_target_folders_are_created_once` (push to `/data/ferry/games/a.bin`
  on an empty fake → folders exist, file written), `Denied_folder_gives_target_folder_problem_with_the_reply`,
  `Stor_550_into_existing_folder_is_a_target_problem`, `Wrong_password_is_login_refused`,
  `Missing_file_on_size_is_not_an_error` (`StatAsync` of an absent file → null).
- [ ] **Step 2: Run** `--filter FullyQualifiedName~PushRemoteTests` — Expected: build error.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(push): MKD-once target folders and typed login/target errors`.

### Task 6: Server file-write events

**Files:**
- Modify: `src/Ferry.Core/Server/FtpServer.cs`, `src/Ferry.Core/Server/FtpSession.cs`
- Create: `src/Ferry.Core/Server/FileWriteEvent.cs`
- Test: `tests/Ferry.Core.Tests/FileWriteEventTests.cs`

**Interfaces:**
- Produces: `public enum FileWriteStage { Started, Completed, Incomplete }`,
  `public sealed record FileWriteEvent(string PhysicalPath, FileWriteStage Stage);`, `FtpServer.event
  Action<FileWriteEvent>? FileWrite` — STOR/APPE raise `Started` once the file is opened, then `Completed` or
  `Incomplete` after it is closed (same point that records STOR vs STOR (incomplete)); RNTO raises `Completed` for the
  new physical path. Raised whether or not a WriteLog is configured.

- [ ] **Step 1: Write failing tests** — `Stor_raises_started_then_completed`, `Dropped_upload_raises_incomplete`
  (close the data connection mid-transfer via `RawFtp`), `Appe_and_rnto_raise_completed`, `Refused_stor_raises_nothing`.
- [ ] **Step 2: Run** `--filter FullyQualifiedName~FileWriteEventTests` — Expected: build error.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(server): in-process file-write events`.

### Task 7: PushRecord, StagingPaths and StagingScanner

**Files:**
- Create: `src/Ferry.Core/Push/PushRecord.cs`, `src/Ferry.Core/Push/StagingPaths.cs`, `src/Ferry.Core/Push/StagingScanner.cs`
- Test: `tests/Ferry.Core.Tests/Push/PushRecordTests.cs`, `tests/Ferry.Core.Tests/Push/StagingScannerTests.cs`

**Interfaces:**
- Produces:
  - `public enum PushMark { InProgress, Sent, Incomplete, Skipped, Cancelled, Failed, Asked }`
  - `public sealed record PushEntry(string RelativePath, long Size, DateTime LastWriteUtc, PushMark Mark, DateTimeOffset At, string? Note);`
  - `public sealed class PushRecord { static PushRecord Load(string path); PushEntry? Get(string rel); void Set(PushEntry e); void Remove(string rel); void Save(); }`
    (JSON, written to `<path>.tmp` then replaced; relative paths use `/`; case-insensitive keys).
  - `public static class StagingPaths { static string Sanitize(string siteName); static string DefaultFor(string siteName); }`
    (`C:\FerryStaging\<Sanitize(name)>`; forbidden chars → `_`, trailing dots/spaces trimmed, reserved device names
    get a `_` suffix, empty → `PS5`).
  - `public sealed record StagedFile(string FullPath, string RelativePath, long Size, DateTime LastWriteUtc);`
  - `public sealed class StagingScanner(string stagingRoot, PushRecord record, TimeProvider time)` —
    `IReadOnlyList<StagedFile> Ready()` (oldest last-write first), `IReadOnlyList<StagedFile> Held()`,
    `void OnServerWrite(FileWriteEvent e)` (ignores paths outside the root), `void PushAnyway(string rel)`,
    `static bool IsIgnored(string name, FileAttributes a)`. Ready = not ignored, not a reparse point, not Hidden+System,
    inside the real root, no record mark for this version other than `InProgress`, not being written by the server,
    no persisted `Incomplete` (unless pushed-anyway), unchanged (size + last-write) for ≥ 5 s on `time`, and
    `FileShare.None` open succeeds. `Incomplete` events persist `PushMark.Incomplete`; `Completed` clears it.

- [ ] **Step 1: Write failing tests** — record: `Round_trips_and_survives_reload`, `Version_change_means_no_mark`;
  paths: `Sanitize` theory (`"PS5:Pro?"`→`"PS5_Pro_"`, `"CON"`→`"CON_"`, `"PS5. "`→`"PS5"`, `""`→`"PS5"`);
  scanner: `Ignores_partials_tmp_dotfiles_and_hidden_system`, `Does_not_follow_a_junction_out_of_staging`,
  `Local_drop_is_ready_after_5_s_stable` (not at 4.9 s), `Open_file_is_not_ready`,
  `Server_upload_waits_for_completed_and_stability`, `Incomplete_upload_is_held_across_a_rescan_and_a_reload`,
  `Push_anyway_releases_a_held_file`, `Sent_or_skipped_version_is_not_ready_until_it_changes`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~PushRecordTests|FullyQualifiedName~StagingScannerTests"` — Expected: build error.
- [ ] **Step 3: Implement** (`Directory.EnumerateFiles` with `EnumerationOptions { AttributesToSkip = ReparsePoint,
  RecurseSubdirectories = true }` plus a real-path check like `ShareRoot.RealPath`).
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(push): push record and staging scanner`.

### Task 8: PushService (state machine)

**Files:**
- Create: `src/Ferry.Core/Push/PushService.cs`, `src/Ferry.Core/Push/PushStatus.cs`
- Modify: `src/Ferry.Core/Sites/Site.cs` (fields below — needed by the service)
- Test: `tests/Ferry.Core.Tests/Push/PushServiceTests.cs`

**Interfaces:**
- Consumes: Tasks 1, 3, 4, 5, 6, 7.
- Produces:
  - `Site` gains `string? StagingFolder`, `string PushTarget { get; init; } = "/data/ferry"`, `bool PushEnabled`,
    `bool PushVerifyReadBack` (all `init`; old sites.json load with defaults).
  - `public enum PushStatus { Off, AllSent, Pushing, Offline, NotAnswering, LoginRefused, TargetProblem }`
  - `public sealed class PushService : IAsyncDisposable` — ctor `(Site site, ConnectionProfile profile, SiteLease lease,
    PushRecord record, StagingScanner scanner, TimeProvider time, Func<ConnectionProfile, IRemoteFileSystem>? remoteFactory = null,
    Func<string, int, CancellationToken, Task<PreflightResult>>? preflight = null)`;
    `TransferQueue Queue` (parallelism 1, gate = lease `"pushing <name>"` + preflight, progress → `LeaseHandle.Report`);
    `PushStatus Status`, `string StatusText`, `int Waiting`, `IReadOnlyList<StagedFile> Held`;
    `event Action? Changed`; `event Action<string>? Log` (once per status change);
    `void Start()`, `Task SetEnabledAsync(bool on)` (off: pause the running item, release the lease),
    `void RescanNow()`, `void PushAnyway(string rel)`, `void Resolve(Guid itemId, ConflictAction overwriteOrSkip)`,
    `void OnServerWrite(FileWriteEvent e)`.
  - Per item `configure`: record `InProgress` for this version → `TargetStarted = true`; record shows another version
    `Sent`/`InProgress` → `Conflict = Overwrite`; else `Conflict = Ask`, `SameSizeIsDone = true`;
    `VerifyReadBack = site.PushVerifyReadBack`; remote path = `PushTarget + "/" + rel`.
  - Settled: Completed → `Sent` (re-check the staged version; changed during push → not sent, pushed again);
    Skipped+AlreadyThere → `Sent` (note "already there"); NeedsDecision → `Asked` (row shows `PS5 already has a
    different <name> — choose`), lease already released, next file; Failed with `LoginRefusedException` →
    `LoginRefused`, `PushEnabled` treated as off until `SetEnabledAsync(true)`; `TargetFolderProblemException` →
    `TargetProblem`, paused; other Failed → `Failed` mark; Paused by gate → `Offline`/`NotAnswering`, re-check on the
    10/30/60 s schedule, then `Queue.Resume(id)`; Cancelled → `Cancelled` mark; deleted staged file → item removed,
    record entry removed, no Failed.
  - `TargetWriteStarted` → record `InProgress` for that version.

- [ ] **Step 1: Write failing tests** (Ps5Fake + FakeTimeProvider + temp staging):
  `Pushes_a_staged_file_and_marks_it_sent`, `Max_one_connection_while_pushing_with_a_retry` (DropAfter mid-file →
  resume → `fake.MaxConcurrent == 1`), `Offline_then_back_online_starts_the_push` (Offline; advance 10 s, 30 s, 60 s;
  `Log` has exactly one "PS5 offline" line; set online, advance → pushed, one "pushing" line),
  `Not_answering_goes_on_the_offline_schedule`, `Login_refused_stops_push_without_an_offline_loop`
  (`fake.Accepted` stops growing after advancing 5 minutes), `Missing_target_folder_is_created`,
  `Denied_target_folder_pauses_with_target_problem`, `Resume_only_for_ferrys_own_interrupted_version`,
  `Ferrys_earlier_version_is_overwritten_from_zero`, `Unknown_smaller_file_asks_and_is_never_appended`,
  `Same_size_unknown_file_is_marked_sent_without_transfer`, `Skip_is_remembered_across_rescan_and_restart`,
  `Push_off_mid_file_pauses_and_releases_the_lease`, `Restart_mid_file_resumes_with_appe`,
  `File_changed_during_push_is_pushed_again` (Review Focus 1), `Deleted_staged_file_is_dropped_quietly` (RF 3),
  `Unicode_and_long_names_keep_their_name` (RF 4), `Half_uploaded_file_via_ferry_server_is_not_pushed`
  (real `FtpServer` with a user rooted at the staging folder, data connection dropped).
- [ ] **Step 2: Run** `--filter FullyQualifiedName~PushServiceTests` — Expected: build error.
- [ ] **Step 3: Implement.** The loop waits on a signal (a `FileSystemWatcher` on the staging folder, a server
  write event, `RescanNow`) or the next schedule tick; the 60 s rescan uses `time`. The watcher only signals — the
  scanner decides readiness, so a missed watcher event costs at most one rescan period.
- [ ] **Step 4: Run** the filter, then all Core tests — Expected: PASS.
- [ ] **Step 5: Commit** `feat(push): PushService state machine`.

### Task 9: App wiring — Browse lease, push services, site editor

**Files:**
- Modify: `src/Ferry.App/ViewModels/ConnectionViewModel.cs`, `BrowseViewModel.cs`, `SiteEditorViewModel.cs`,
  `Views/Dialogs/SiteEditorView.axaml`, `Views/BrowsePage.axaml` (busy line), `Services/AppPaths.cs`
  (`PushRecords => Root\push`), `ViewModels/MainViewModel.cs` (owns `SiteLeaseRegistry`, a `PushHub`)
- Create: `src/Ferry.App/Services/PushHub.cs`
- Test: `tests/Ferry.App.Tests/Ps5PushAppTests.cs`

**Interfaces:**
- Consumes: Tasks 1–8.
- Produces:
  - `ConnectionViewModel(..., SiteLeaseRegistry leases, TimeProvider? time = null)`; for a PS5 site:
    `UseBrowserAsync` acquires the lease (`"browsing"`), sets `[ObservableProperty] string? BusyStatus` to
    `PS5 busy: pushing <name> (<n>%)` while another holder has it (null otherwise), opens the browse connection if
    closed, and releases the connection **and** the lease after **10 s** idle; the Browse queue gets the same lease as
    its gate (`"transferring <name>"`). PC/other sites: unchanged code path.
  - `public sealed class PushHub(SiteStore sites, SiteLeaseRegistry leases, AppPaths paths, Func<Site, ConnectionProfile> profileFor, TimeProvider time)` —
    `profileFor` fills the password from the secret store the same way Browse does when it opens a saved site;
    one `PushService` per PS5 site with `PushEnabled` or waiting files; recreated when the site's staging folder,
    target or profile changes (RF 5); `void AttachServer(FtpServer? server)` (called by `ServerViewModel` on start /
    stop) forwards `FtpServer.FileWrite`; `IReadOnlyList<PushService> Services`; `event Action? Changed`.
  - Site editor (PS5 kind only): `StagingFolder` (default `StagingPaths.DefaultFor(Name)`, folder created on save),
    `PushTarget` (default `/data/ferry`, must start with `/`), `PushEnabled`, `PushVerifyReadBack`.

- [ ] **Step 1: Write failing tests** — **key**: `Push_browse_and_retry_never_open_two_connections` (Ps5Fake;
  PushService pushing a large file with one DropAfter retry while Browse lists every 200 ms → `MaxConcurrent == 1`);
  **key**: `Browse_during_a_push_shows_busy_then_lists` (BusyStatus == `PS5 busy: pushing big.bin (<n>%)` with
  0 < n < 100 while pushing; listing completes after the push; BusyStatus null); `Browse_releases_the_ps5_after_10_s_idle`
  (fake clock; `fake.Current == 0` after 10 s, reconnects on next list); `Pc_site_browse_keeps_its_connection`
  (MemoryRemote/TestServer: no lease, no idle close); `Changing_the_staging_folder_restarts_the_service` (RF 5);
  `Ps5_editor_defaults_and_validation`.
- [ ] **Step 2: Run** `dotnet test tests/Ferry.App.Tests --filter FullyQualifiedName~Ps5PushAppTests` — Expected: build error.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the filter, then all App tests — Expected: PASS.
- [ ] **Step 5: Commit** `feat(app): PS5 browse lease, push hub and site fields`.

### Task 10: PS5 card, Queue push rows, server user hint

**Files:**
- Modify: `src/Ferry.App/ViewModels/OverviewViewModel.cs` (`DeviceCardViewModel`), `Views/OverviewPage.axaml`,
  `ViewModels/QueueViewModel.cs`, `Views/QueuePage.axaml` (or the existing queue view), `ViewModels/UserRowViewModel.cs`,
  `Views/ServerPage.axaml`
- Test: `tests/Ferry.App.Tests/Ps5PushUiTests.cs`

**Interfaces:**
- Consumes: `PushHub`, `PushService` (Tasks 8–9).
- Produces: `DeviceCardViewModel` (PS5): `string? PushLine` (`3 waiting · pushing x.pkg 34%`, `All sent`,
  `PS5 offline — 3 waiting`, `PS5 not answering (busy?)`, `Login refused — check the site`,
  `target folder problem: <reply>`, `Push off`), `bool PushOn` (toggle → `SetEnabledAsync`), commands
  `OpenStagingFolder` (via `IAppLauncher`, folder only), `RescanNow`, and a held list with `Push anyway`.
  `QueueViewModel.AttachPush(PushService)` — rows tagged `Push → <site name>`; NeedsDecision rows from push show
  inline **Overwrite / Skip** (no pop-up dialog) calling `PushService.Resolve`. `UserRowViewModel.PushHint`
  (`→ PS5 <name>` when the user's root is or contains a staging folder).

- [ ] **Step 1: Write failing tests** — `Card_shows_each_push_state_text` (theory over PushStatus),
  `Card_toggle_turns_push_on_and_off`, `Rescan_now_finds_a_file_the_watcher_missed`, `Held_file_push_anyway`,
  `Queue_shows_push_rows_with_inline_overwrite_skip` (no dialog service call), `Server_user_row_shows_the_ps5_hint`.
- [ ] **Step 2: Run** `--filter FullyQualifiedName~Ps5PushUiTests` — Expected: build error / FAIL.
- [ ] **Step 3: Implement** (Style C components; card at 900×560 still fits — extend the existing per-page size test).
- [ ] **Step 4: Run** the filter, then all App tests — Expected: PASS.
- [ ] **Step 5: Commit** `feat(app): PS5 card push status, queue push rows, server hint`.

### Task 11: Docs, version, screenshots, live checklist

**Files:**
- Modify: `README.md` (section "PS5 push (stage-and-push)" + "PS5 push on the real console" checklist: staging
  default, server user rooted at the staging folder, phone upload → push, console off → `PS5 offline` within ~2 s,
  console back → push starts, Browse during push shows busy, pull the network cable mid-pkg → resume), `AUDIT.md`
  (threat-model lines: staging walk never leaves the folder, never pushes half uploads, one connection, record in
  %AppData%), `Directory.Build.props` (0.9.0), `tests/Ferry.App.Tests/VersionTests.cs` (`Version_is_0_9_0`),
  `docs/screenshots/*` (re-render off-screen; demo data gets one PS5 site with Push on and 2 waiting files).
- Test: `VersionTests`, `ScreenshotTests`.

- [ ] **Step 1: Write the failing test** — `Version_is_0_9_0`.
- [ ] **Step 2: Run** `--filter FullyQualifiedName~VersionTests` — Expected: FAIL (0.8.1).
- [ ] **Step 3: Implement** the version bump and docs; re-render screenshots with `FERRY_SCREENSHOTS` set to the
  absolute `docs/screenshots` path.
- [ ] **Step 4: Run** the full suite `dotnet test Ferry.sln` and `dotnet build Ferry.sln -c Release -warnaserror` —
  Expected: all pass, 0 warnings.
- [ ] **Step 5: Commit** `docs: PS5 push docs, live checklist, screenshots; 0.9.0`.
