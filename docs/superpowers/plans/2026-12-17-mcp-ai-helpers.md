# AI Helpers (MCP) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An AI assistant on this PC can list the owner's chosen folders and sites, read queue/server status and
queue uploads, downloads, mkdir, rename and delete through Ferry. It connects via `ferry-mcp.exe` → a current-user
named pipe. Every write waits for the owner's click, and nothing outside the owner's chosen reach is touched or even
listed.

**Architecture:**
- **Ferry.Core `Ferry.Core.Ai`** holds the portable logic:
  - reach and path jails (`AiReach`, `RemotePathJail`, `JailedFileSystem`, `AiTree`);
  - destination locks, wired into `TransferQueue`;
  - client identity (`AiClientResolver` over an `IProcessInfo`, plus `AiClientStore`);
  - per-site AI connections and queues (`AiSiteConnections`);
  - the tool logic with approvals, idempotency and audit (`AiHelpers`);
  - the session/kill-switch host (`AiHelpersHost`) and the MCP SDK binding (`McpBinding`).
- **Ferry.Desktop** adds the Windows pieces: `WindowsProcessInfo` and `McpPipeHost`.
- **New `src/Ferry.McpShim`** builds `ferry-mcp.exe`, a byte pump stdin/stdout ↔ pipe.
- **Ferry.App** adds the Settings section, the site-editor fields, the two approval dialogs, AI queue rows, the
  Overview card and the tray item.

**Tech Stack:** .NET 10, C#, Avalonia 12 + FluentAvalonia + CommunityToolkit.Mvvm, `ModelContextProtocol.Core` 2.4.1
(new), xunit 2.9 (Core/Screen tests, `CancellationToken.None`), xunit.v3 (App tests,
`TestContext.Current.CancellationToken`), `FakeTimeProvider`.

**Spec:** `docs/superpowers/specs/2026-12-17-mcp-ai-helpers-design.md` (approved; owner additions marked *owner+*).

## Global Constraints

- **Switch and pipe**
  - The AI helpers switch is **off by default**. While off, after the kill switch, or after turning off, **no pipe
    exists**.
  - Pipe name `ferry-mcp-<session id>-<user SID>`, created with `PipeOptions.CurrentUserOnly`, max **4** instances.
  - The shim connects with `PipeOptions.CurrentUserOnly`. With no pipe it writes exactly `Ferry isn't running, or AI
    helpers are off (Settings → AI helpers)` to stderr and exits **1**.
- **Reach starts empty**
  - AI folders: none by default. Each new one is **read-only by default**. It is refused if
    `ShareRoot.Problem(path) != null` or it is under OneDrive (or a cloud-placeholder reparse point).
  - AI sites: per-site `AiEnabled` is **off by default**. Turning it on requires a non-blank `AiRemoteFolder`. In the
    PS5 editor that field is pre-filled with the site's Push target. Quick Connect is never reachable.
- **Path refusals** happen before anything is touched, opened or connected.
  - Refused segments: `..`, `.`, an empty middle segment (`//`), `\`, `:` (alternate data streams, drive-relative
    paths), control/format characters (bidi included).
  - Local paths also refuse: Windows device names, a trailing dot or space, invalid characters, and any link or
    junction segment.
  - A local path is accepted only if its **final real path** is inside the folder's real path.
- **No contents, no secrets**
  - No tool returns file contents.
  - `list_sites` and `server_status` never return a host, port of a site, user, password, fingerprint, IP or share
    path.
  - Logs never carry passwords or contents.
- **Approvals**
  - Every write tool opens one popup. There is **no apply-to-all**: an Allow covers exactly that call and, for a
    folder, exactly the files listed before the popup.
  - The popup counts down **60 s** to Deny, **starting when that popup is actually shown**, not while it waits
    behind another client's popup (*owner*, plan review). **Deny is the default button**, Allow has no initial focus, and Allow is
    disabled for **1.5 s**.
  - One open write popup per client; a second write call → `refused: waiting for the owner on your previous request`.
  - First-connect popup: 60 s → Deny. At most one per program per minute.
- **Changed since approval (*owner+*)**
  - Each approved file's size + last-write is checked again when its transfer starts and before each resume.
  - A change → the item fails with `changed since approval` and nothing is sent.
- **Idempotency**
  - Same client + same `request_id` within **10 min** → the first call's result.
  - A denied request repeats as denied.
  - A repeat while the first call still waits on its popup → outcome `pending` (*owner+*).
- **Destination locks**
  - The lock is keyed by (location, normalised target path): NFC, and case-insensitive for local paths.
  - It is shared by the AI, Browse and Push queues and taken **before** the popup.
  - An AI hitting a held target → `busy: <target> is being written`.
  - The owner hitting an AI-held target **waits**, showing `waiting: <AI label> is writing this`, and can cancel the
    AI item.
  - A rename on conflict moves the lock.
- **Limits:** delete = a file or an **empty** folder only. Rename never replaces. Folder listings are capped at
  **10,000** files (refused above). `list_dir` returns at most **1,000** entries plus `more`.
- **Identity**
  - The identity is the pipe client pid's image path. For Ferry's own shim it is the shim's parent, which must have
    **started before** the shim; `cmd.exe`, `powershell.exe`, `pwsh.exe` and `conhost.exe` are skipped upward, at
    most 3 steps.
  - Script hosts (`node.exe`, `python.exe`, `pythonw.exe`, `py.exe`, `bun.exe`, `deno.exe`) add their script path.
  - The key is SHA-256 (lowercase hex) of the normalised `imagePath` + `"|"` + `scriptPath`.
  - The self-reported `clientInfo.name` is display-only.
- **Package:** `ModelContextProtocol.Core` **exactly `2.4.1`** (licence **Apache-2.0**, from its nuspec).
  `dotnet list Ferry.sln package --vulnerable --include-transitive` must be clean.
- **Version:** **0.10.0**. The Remote Screen and FTP protocols are unchanged.
- **Owner rules:** loopback-only test servers; FakeTimeProvider for anything timed; registry only under
  `HKCU\Software\Ferry.Tests`; never touch the real `%AppData%\Ferry`; no screen capture of the desktop (screenshots
  through `FERRY_SCREENSHOTS`).

## Review Focus

- The AI client dies while its write popup is open (the pipe closes) → the popup closes, the lock is released,
  nothing is written. *(Task 9 test)*
- The owner turns AI helpers off while an AI item waits on Overwrite/Skip → the item is cancelled and the lock is
  released, so the owner's own transfer to that target proceeds. *(Task 9 test)*
- An AI folder is removed or set read-only while its transfers are queued → those items fail at open with the
  refusal; no write. *(Task 8 test)*
- An AI site is unticked while its AI queue or connection is open → new calls are refused, queued AI items are
  cancelled, the connection closes. *(Task 6 test)*
- The same target spelled in two Unicode forms (NFC vs NFD) or two cases on a local folder → one lock. *(Task 4
  test)*

## Files

- **Core:** `src/Ferry.Core/Ai/`:
  - `AiErrors.cs` (`AiRefusedException`, `AiText`)
  - `SafeText.cs`
  - `AiPaths.cs` (segment rules, `RemotePathJail`)
  - `AiReach.cs` (`AiFolder`, `AiLocation`)
  - `JailedFileSystem.cs`
  - `AiTree.cs`
  - `DestinationLocks.cs`
  - `AiClientResolver.cs` (`IProcessInfo`, `AiClientIdentity`)
  - `AiClientStore.cs`
  - `AiSiteConnections.cs`
  - `AiHelpers.cs` (+ `AiIdempotency.cs`, `AiAudit.cs`, `IAiApprover.cs`)
  - `AiHelpersHost.cs`
  - `McpBinding.cs`
  - `McpPipeName.cs`
  - Modified: `Sites/Site.cs`, `Sites/SiteStore.cs`, `Transfer/TransferItem.cs`, `Transfer/TransferQueue.cs`,
    `Ferry.Core.csproj`.
- **Desktop:** `src/Ferry.Desktop/WindowsProcessInfo.cs`, `src/Ferry.Desktop/McpPipeHost.cs`, `Program.cs`.
- **Shim:** `src/Ferry.McpShim/Ferry.McpShim.csproj` (AssemblyName `ferry-mcp`), `Program.cs`, which links
  `../Ferry.Core/Ai/McpPipeName.cs`. Added to `Ferry.sln`.
- **App:**
  - `Services/AppSettings.cs` (`AiSettings`), `Services/FileLog.cs` (file-name parameter), `Services/IDialogService.cs`
    + `DialogService.cs`
  - Dialogs `ApproveAiClientDialog.axaml`, `ApproveAiWriteDialog.axaml`
  - View models: `AiApprovalViewModel.cs`, `SettingsViewModel.cs` (+ `SettingsPage.axaml`), `SiteEditorViewModel.cs`
    (+ the editor view), `QueueViewModel.cs`, `TransferRowViewModel.cs`, `OverviewViewModel.cs` (+ `OverviewPage.axaml`)
  - `App.axaml.cs` (tray), `AppServices.cs`
- **Tests:**
  - `tests/Ferry.Core.Tests/Ai/*Tests.cs` and `tests/Ferry.Core.Tests/TestUtil/McpTestClient.cs`
  - `tests/Ferry.App.Tests/AiHelpers*Tests.cs`, `McpPipeHostTests.cs`, `WindowsProcessInfoTests.cs`,
    `McpShimTests.cs`
- **Docs:** `README.md`, `AUDIT.md`, `SECURITY.md`, `THIRD_PARTY_NOTICES.md`, `Directory.Build.props`.

---

### Task 1: MCP SDK in, binding skeleton, old-client compatibility

**Files:** Modify `src/Ferry.Core/Ferry.Core.csproj`, `THIRD_PARTY_NOTICES.md`. Create `src/Ferry.Core/Ai/McpBinding.cs`,
`tests/Ferry.Core.Tests/TestUtil/McpTestClient.cs`, `tests/Ferry.Core.Tests/Ai/McpBindingTests.cs`.

**Interfaces:**
- Produces:
  - `McpBinding.Create(Stream input, Stream output, IEnumerable<McpServerTool> tools) → McpServer`. ServerInfo name
    `"ferry"`, version = the assembly's 3-part version; tools only, no prompts or resources.
  - Test util `McpTestClient.ConnectAsync(Func<Stream, Stream, McpServer> serve, string? protocolVersion = null,
    string clientName = "test") → (McpClient Client, Task ServerRun)`. It uses two `System.IO.Pipelines.Pipe`s (or
    anonymous pipe streams), a small `IClientTransport` returning `new StreamClientSessionTransport(...)`, and
    `McpClientOptions.ProtocolVersion`.

- [ ] **Step 1: Write failing tests**:
  - `Lists_and_calls_a_tool_on_every_supported_protocol_version`: a `[Theory]` over `"2024-11-05"`, `"2025-03-26"`,
    `"2025-06-18"`, `"2025-11-25"` and `null` (latest). Uses one `echo` tool made with `McpServerTool.Create`.
    `ListToolsAsync` contains `echo`; `CallToolAsync("echo", {text:"hi"})` returns text `hi`.
  - `Server_info_is_ferry_with_the_app_version`.
- [ ] **Step 2: Run** `dotnet test tests/Ferry.Core.Tests --filter McpBindingTests`. Expected: build FAIL (types
  missing).
- [ ] **Step 3: Add the package and `McpBinding`.**
  - `<PackageReference Include="ModelContextProtocol.Core" Version="[2.4.1]" />` (exact pin).
  - Append its licence to THIRD_PARTY_NOTICES.md: Apache-2.0, copyright "ModelContextProtocol contributors" /
    Microsoft as the package says, with the full licence text.
  - Read the nupkg's licence/NOTICE; if a NOTICE file exists, include it verbatim.
- [ ] **Step 4: Run** the tests → PASS. Then run `dotnet build Ferry.sln -c Release` (0 warnings) and `dotnet list
  Ferry.sln package --vulnerable --include-transitive`. Expected: "no vulnerable packages".
- [ ] **Step 5: Commit** `feat(ai): MCP SDK 2.4.1 pinned, server binding, protocol-version tests`.

### Task 2: Reach — AI folders, AI sites, path rules

**Files:**
- Create `src/Ferry.Core/Ai/AiErrors.cs`, `SafeText.cs`, `AiPaths.cs`, `AiReach.cs`.
- Modify `Sites/Site.cs` and `Sites/SiteStore.cs`.
- Test `tests/Ferry.Core.Tests/Ai/AiReachTests.cs`, `AiPathsTests.cs`, `SafeTextTests.cs`, `SiteStoreAiTests.cs`.

**Interfaces:**
- Produces:
  - `sealed class AiRefusedException(string message) : Exception`.
  - `static class AiText` with consts:
    - `OutsideReach = "refused: outside the AI folders and sites"`
    - `ReadOnly = "refused: read-only"`
    - `OneAtATime = "refused: waiting for the owner on your previous request"`
    - `Denied = "denied by the owner"`
    - `Timeout = "no answer from the owner (60 s)"`
    - `TooMany = "refused: more than 10,000 files"`
    - `Changed = "changed since approval"`
    - `NotEmpty = "refused: only empty folders can be deleted"`
    - `Exists = "refused: the target already exists"`
  - `AiText.Busy(string target) => $"busy: {target} is being written"`.
  - `static class SafeText { string Escape(string s); }`: every char of `UnicodeCategory.Control` or `.Format`, plus
    U+2028/U+2029, becomes `\u{XXXX}` (uppercase hex, at least 4 digits). Everything else is unchanged.
  - `static class AiPaths`:
    - `IReadOnlyList<string> Segments(string relative, bool local)`: splits on `/`, ignores one leading and one
      trailing `/`, and throws `AiRefusedException(AiText.OutsideReach)` on any rule in Global Constraints.
      `"/"` and `""` → an empty list (the root).
    - `static string RemoteJoin(string remoteRoot, IReadOnlyList<string> segments)` → a `/`-joined remote path.
  - `sealed record AiFolder(string Name, string Path, bool ReadOnly = true)`.
  - `abstract record AiLocation(string Token, bool ReadOnly)`, with:
    - `AiLocalLocation(AiFolder Folder, string RealRoot)`, whose `Token = "local:" + Folder.Name`;
    - `AiSiteLocation(Site Site, string RemoteRoot)`, whose `Token = "site:" + Site.Name` and `ReadOnly = false`.
  - `sealed class AiReach(Func<IReadOnlyList<AiFolder>> folders, Func<IReadOnlyList<Site>> sites)`:
    - `AiLocation Resolve(string location)`: throws OutsideReach for an unknown token, a site without `AiEnabled`, or
      a blank `AiRemoteFolder`.
    - `IReadOnlyList<AiLocation> All()`.
    - `static string? FolderProblem(string path)`: returns `ShareRoot.Problem(path)`; `"OneDrive folders can't be AI
      folders yet"` when the real path is under `%OneDrive%`/`%OneDriveConsumer%`/`%OneDriveCommercial%` or has a
      non-link reparse point on the way; otherwise null.
  - `Site`: `public bool AiEnabled { get; init; }`, `public string? AiRemoteFolder { get; init; }`.
  - `SiteStore.UpdateAi(Guid id, bool enabled, string? remoteFolder)`: throws `ArgumentException` when enabled and
    the folder is blank. `Save(...)` keeps both fields.

- [ ] **Step 1: Write failing tests.**
  - `AiPathsTests.Refuses` `[Theory]`: refused for both modes: `"../x"`, `"a/../b"`, `"a//b"`, `"./a"`, `"a\\b"`,
    `"C:foo"`, `"a.txt:secret"`, `"a\u202Eb"`, `"a\nb"`.
  - Local only: `"CON"`, `"con.txt"`, `"a."`, `"b "`, `"a<b"`.
  - Remote allows `"CON"`, `"a."` and `"b "`. Also `Root_is_empty_segments`.
  - `RemoteJoin("/data/ferry", ["games","x.pkg"]) == "/data/ferry/games/x.pkg"`; with root `"/"` →
    `"/games/x.pkg"`.
  - `SafeTextTests`:
    - `Escape("a\u202Eb\nc") == "a\\u{202E}b\\u{000A}c"`;
    - plain text, emoji and CJK are unchanged;
    - `\u200B` is escaped.
  - `AiReachTests`:
    - unknown token, a site with `AiEnabled=false`, and a `"site:"` whose folder is blank → OutsideReach;
    - `local:` resolves to its folder;
    - `All()` lists only AI folders and AI sites;
    - `FolderProblem` refuses the profile root, `Documents` and `%OneDrive%\x`, and accepts a temp subfolder.
  - `SiteStoreAiTests`:
    - `UpdateAi(id, true, " ")` throws;
    - a round-trip through save/load keeps `AiEnabled`/`AiRemoteFolder`;
    - an older sites.json without the fields loads with AI off.
- [ ] **Step 2: Run** `dotnet test tests/Ferry.Core.Tests --filter "FullyQualifiedName~Ai|SiteStoreAi"`. Expected:
  build FAIL.
- [ ] **Step 3: Implement** the types above. OneDrive detection reads the three environment variables, and checks
  `FileAttributes.ReparsePoint` without `LinkTarget` on each existing ancestor.
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ai): reach — AI folders, AI sites with their own remote folder, path rules`.

### Task 3: Jailed local file system and pre-popup tree listing

**Files:** Create `src/Ferry.Core/Ai/JailedFileSystem.cs`, `AiTree.cs`. Test `tests/Ferry.Core.Tests/Ai/JailedFileSystemTests.cs`,
`AiTreeTests.cs` (junctions via `Directory.CreateSymbolicLink` or `mklink /J`; skip with a clear reason if the OS refuses).

**Interfaces:**
- Consumes: `AiPaths`, `AiText`, `ShareRoot.RealPath` (internal → accessible in Core), `VirtualFileSystem` rules.
- Produces:
  - `sealed class JailedFileSystem(Func<IReadOnlyList<AiFolder>> folders, IFileSystem? inner = null) : IFileSystem`.
    It covers **all current AI folders**, so one instance serves every AI queue, and a folder removed or made
    read-only in Settings takes effect at the next call.
    - Every member re-checks its path(s) on each call: the path must be inside one of the folders by final real path,
      with no link segment, no Hidden+System, and the local segment rules on the part below that folder.
    - It throws `UnauthorizedAccessException(AiText.OutsideReach)`, or `UnauthorizedAccessException(AiText.ReadOnly)`
      for writes into a read-only folder.
    - Also has `string ToPhysical(AiFolder folder, IReadOnlyList<string> segments)`, checked the same way.
  - `sealed record AiTreeFile(string Relative, long Size, DateTimeOffset? LastWriteUtc)` (Relative uses `/`).
  - `sealed record AiTree(IReadOnlyList<AiTreeFile> Files, int LeftOut, long TotalBytes)`.
  - `static AiTree AiTree.ListLocal(JailedFileSystem fs, string physicalFolder, int cap = 10_000)`:
    - never enters links;
    - leaves out Hidden+System items and items whose real path is outside, and counts them in `LeftOut`;
    - more than `cap` files → `AiRefusedException(AiText.TooMany)`.
  - `static Task<AiTree> AiTree.ListRemoteAsync(IRemoteFileSystem remote, string remoteFolder, int cap,
    CancellationToken ct)`: a name failing `AiPaths.Segments(name, local: false)` → left out.

- [ ] **Step 1: Write failing tests:**
  - `A_folder_removed_or_made_read_only_takes_effect_at_the_next_call`.
  - `A_junction_inside_pointing_out_is_refused_for_every_operation`: Stat, List, OpenRead, OpenWriteAt, CreateFolder,
    Move, DeleteFile.
  - `Read_only_refuses_every_write_but_allows_reads`.
  - `A_folder_swapped_for_a_junction_after_listing_is_refused_at_open`: list, then replace the subfolder with a
    junction to outside, then `OpenWriteAt` throws.
  - `Hidden_system_files_are_refused_and_left_out_of_trees`.
  - `ListLocal_does_not_walk_a_junction_and_counts_it_left_out`.
  - `ListLocal_refuses_more_than_the_cap`, with cap 3 and 4 files.
  - `ListRemote_leaves_out_names_with_dot_dot_or_bidi` (fake `IRemoteFileSystem` returning `".."`, `"a\u202Eb"`,
    `"ok.bin"`).
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~JailedFileSystem|AiTree"`. Expected: FAIL.
- [ ] **Step 3: Implement.** `JailedFileSystem` delegates to `LocalDiskFileSystem` after the check.
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ai): jailed local file system and tree listing for approvals`.

### Task 4: Destination locks and the queue (owner wins, changed since approval)

**Files:** Create `src/Ferry.Core/Ai/DestinationLocks.cs`. Modify `Transfer/TransferItem.cs`, `Transfer/TransferQueue.cs`.
Test `tests/Ferry.Core.Tests/Ai/DestinationLocksTests.cs`, `tests/Ferry.Core.Tests/TransferQueueLockTests.cs`.

**Interfaces:**
- Produces:
  - `readonly record struct DestinationKey(string Location, string Path)`:
    - `static DestinationKey Local(string physicalPath)`: full path, NFC, upper-invariant;
    - `static DestinationKey Remote(Guid siteId, string path)`: NFC, case kept.
  - `sealed class DestinationHolder(string label, Action cancel)` with `Label`, `Cancel()`.
  - `sealed class DestinationLock : IDisposable` with `Key` and `void Move(DestinationKey to)`. `Move` throws
    `AiRefusedException(AiText.Busy(..))` if `to` is held by someone else.
  - `sealed class DestinationLocks`:
    - `DestinationLock? TryTake(DestinationKey key, DestinationHolder holder)`;
    - `DestinationHolder? HolderOf(DestinationKey key)`;
    - `Task<DestinationLock> TakeWhenFreeAsync(DestinationKey key, DestinationHolder holder, Action<string?> waiting,
      CancellationToken ct)`: calls `waiting("waiting: {label} is writing this")` while held, and `waiting(null)` when
      taken;
    - `event Action? Changed`.
  - `TransferItem` additions:
    - `public string? AskedBy { get; init; }`;
    - `public ApprovedSnapshot? Approved { get; init; }`, with `sealed record ApprovedSnapshot(long Size,
      DateTimeOffset? LastWriteUtc)`;
    - `public DestinationLock? Lock { get; set; }`;
    - `public string? WaitingFor { get; internal set; }` (raises PropertyChanged).
  - `TransferQueue` ctor gets optional `DestinationLocks? locks = null, Func<TransferItem, DestinationKey>? keyOf =
    null, DestinationHolder? owner = null`.
  - Worker rules, with both `locks` and `keyOf` set:
    - Before an item's **target** is opened, an item without `Lock` awaits `TakeWhenFreeAsync(keyOf(item), owner)`
      and keeps the lock until it settles.
    - Rename-on-conflict calls `Lock.Move` with the new key before opening.
    - Settling (Completed/Failed/Skipped/Cancelled) disposes `Lock`. NeedsDecision keeps it.
  - Before opening the **source** on every attempt, an item with `Approved` compares the source's size and
    last-write: local `Stat` for uploads, remote `StatAsync` for downloads. A mismatch → `Failed`, `Error =
    AiText.Changed`, no retry, nothing written.

- [ ] **Step 1: Write failing tests:**
  - `DestinationLocksTests`:
    - `Second_take_of_the_same_key_fails`;
    - `Nfc_and_nfd_spellings_are_one_key`;
    - `Local_keys_ignore_case_remote_keys_do_not`;
    - `TakeWhenFree_waits_reports_the_holder_and_takes_after_release`;
    - `Move_to_a_held_key_is_refused`.
  - `TransferQueueLockTests`:
    - `An_owner_item_waits_while_an_ai_holds_the_target_then_runs`: `WaitingFor` = `"waiting: Claude is writing
      this"`, then null, then Completed.
    - `Cancel_through_the_holder_frees_the_owner_item`.
    - `Rename_on_conflict_moves_the_lock`.
    - `Needs_decision_keeps_the_lock_until_skip`.
    - `Approved_upload_whose_source_changed_fails_and_sends_nothing`: touch the file after enqueue; the remote fake
      saw 0 bytes; Error = `changed since approval`.
    - `Approved_download_whose_remote_changed_fails`.
    - `A_resume_after_the_source_changed_fails_instead_of_appending`.
    - `Queues_without_locks_behave_as_before`: the existing queue tests pass unchanged.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~DestinationLocks|TransferQueueLock"`. Expected: FAIL.
- [ ] **Step 3: Implement.** The lock wait happens inside the item's run, after the gate, so a PS5 lease isn't held
  while waiting… *except*: if a gate is present, release order stays "connection, then gate". Waiting on a lock while
  holding the PS5 lease is acceptable, because the AI holder doesn't need that site's lease to finish a local write.
  Note this in the code comment.
- [ ] **Step 4: Run** the new tests plus the whole Core suite (`dotnet test tests/Ferry.Core.Tests`) → PASS.
- [ ] **Step 5: Commit** `feat(queue): destination locks (owner waits, AI refused), changed-since-approval check`.

### Task 5: Who is calling — resolver, client store, Windows process info

**Files:**
- Create `src/Ferry.Core/Ai/AiClientResolver.cs`, `AiClientStore.cs`, `McpPipeName.cs`, and
  `src/Ferry.Desktop/WindowsProcessInfo.cs`.
- Test `tests/Ferry.Core.Tests/Ai/AiClientResolverTests.cs`, `AiClientStoreTests.cs`, and
  `tests/Ferry.App.Tests/WindowsProcessInfoTests.cs`.

**Interfaces:**
- Produces:
  - `interface IProcessInfo { string? ImagePath(int pid); int? ParentId(int pid); DateTime? StartTimeUtc(int pid);
    string? CommandLine(int pid); }`.
  - `sealed record AiClientIdentity(string Key, string Label, string? ImagePath, string? ScriptPath, string? SelfName,
    bool Unknown)`:
    - `Label` = image file name, plus `" (" + script file name + ")"` for a script host;
    - an unknown program → `Label = "unknown program"`, `Unknown = true`, `Key = "unknown"`.
  - `sealed class AiClientResolver(IProcessInfo processes, string shimPath)`:
    `AiClientIdentity Resolve(int pipeClientPid, string? selfName = null)` (rules in Global Constraints).
    - The script path is the first argument after the host image that doesn't start with `-`, parsed with Windows
      command-line rules (quotes, backslash runs). For `python -m pkg` it becomes `-m pkg`.
    - Paths are normalised (`Path.GetFullPath`, upper-invariant) for the key only; the display keeps the original.
  - `sealed record AiClientRecord(string Key, string Label, string? ImagePath, string? ScriptPath, DateTimeOffset
    FirstSeenUtc, DateTimeOffset LastUsedUtc)`.
  - `sealed class AiClientStore(string jsonPath, TimeProvider time)`:
    - `Find(string key)`, `Remember(AiClientIdentity)`, `Touch(string key)`, `bool Forget(string key)`,
      `IReadOnlyList<AiClientRecord> All`, `event Action? Changed`;
    - atomic temp+move write; a damaged file → kept as `.bad`, loads empty.
  - `static class McpPipeName { string For(int sessionId, string userSid) => $"ferry-mcp-{sessionId}-{userSid}";
    string Current(); }`. `Current()` uses `Process.GetCurrentProcess().SessionId` + `WindowsIdentity` SID on
    Windows, otherwise `Environment.UserName`.
  - `sealed class WindowsProcessInfo : IProcessInfo`: `QueryFullProcessImageNameW`; `NtQueryInformationProcess`
    class 0 (`InheritedFromUniqueProcessId`) and class 60 (command line); `GetProcessTimes`. All with
    `PROCESS_QUERY_LIMITED_INFORMATION`; null on any failure.

- [ ] **Step 1: Write failing tests**, using a fake `IProcessInfo` table:
  - `A_direct_client_is_itself`.
  - `Ferrys_shim_resolves_to_its_parent`.
  - `A_parent_that_started_after_the_shim_is_unknown` (pid reuse).
  - `Shells_between_are_skipped_up_to_three`.
  - `Four_shells_is_unknown`.
  - `Node_identity_includes_the_script`: two different scripts under the same `node.exe` give different keys.
  - `Self_reported_name_never_changes_the_key`.
  - `Key_is_stable_across_case_and_dot_segments`.
  - `Command_line_parsing` `[Theory]`: `"\"C:\\a b\\node.exe\" \"C:\\x\\index.js\" --flag"` → `C:\x\index.js`;
    `node --inspect app.js` → `app.js`.
  - `AiClientStoreTests`: Remember/Find/Touch/Forget round-trip; a damaged file loads empty and keeps `.bad`;
    `Changed` fires.
  - App: `WindowsProcessInfoTests.Reads_a_child_process`: start `cmd.exe /c ping -n 3 127.0.0.1 >nul`, then:
    `ImagePath` ends with `cmd.exe`, `ParentId` == the test process id, `StartTimeUtc` ≥ ours, and `CommandLine`
    contains `ping`. Kill only that child in `finally`.
- [ ] **Step 2: Run** the Core and App filters for these classes. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ai): identify the calling program (shim parent, script hosts), remembered clients`.

### Task 6: AI connections and queues per AI site

**Files:** Create `src/Ferry.Core/Ai/AiSiteConnections.cs`. Test `tests/Ferry.Core.Tests/Ai/AiSiteConnectionsTests.cs`
(loopback `FtpServer` for PC kind; `Ps5Fake` with `OneSlot` for PS5 kind).

**Interfaces:**
- Consumes: `SiteStore`, `SiteLeaseRegistry`/`LeaseHandle`, `TransferQueue` (Task 4 ctor), `DestinationLocks`.
- Produces: `sealed class AiSiteConnections(Func<Guid, Site?> site, Func<Site, ConnectionProfile> profile,
  Func<ConnectionProfile, IRemoteFileSystem> factory, SiteLeaseRegistry leases, DestinationLocks locks, IFileSystem
  aiLocal, TimeProvider time) : IAsyncDisposable`, with:
  - `aiLocal` is Task 3's `JailedFileSystem`. It is passed as every AI queue's `local:`, so upload sources and download
    targets are re-checked when each file opens.
  - `static readonly TimeSpan Idle = 60 s`.
  - `TransferQueue QueueFor(Site site)`: parallelism 1. PS5 sites use an `ItemGate` taking the site's lease
    (`"AI helper: <name>"`). Locks use `keyOf = item => DestinationKey.Remote(site.Id, item.RemotePath)` for uploads
    and `DestinationKey.Local(item.LocalPath)` for downloads.
  - `Task<T> UseAsync<T>(Site site, Func<IRemoteFileSystem, Task<T>> work, CancellationToken ct)`: one short-lived
    connection per site. A PS5 takes the lease for the duration. The connection closes after `Idle` (fake clock),
    and immediately for a PS5 when the lease has waiters.
  - `IReadOnlyList<(Site Site, TransferQueue Queue)> Queues`, `event Action? QueuesChanged`.
  - `Task DropSiteAsync(Guid siteId)`: cancels its AI items, closes its connection, removes its queue.
  - `Task CancelAllAsync()`.
  - An idle queue (no items in Queued/Running/Paused/NeedsDecision for `Idle`) is disposed and removed.

- [ ] **Step 1: Write failing tests:**
  - `Listing_twice_reuses_one_connection_then_closes_after_idle`: USER count 1; `Advance(60 s)` → the server sees the
    close.
  - `Ps5_listing_takes_the_lease_and_waits_for_a_push`: lease held by a fake push → `UseAsync` waits, then runs; never
    2 connections (`Ps5Fake.MaxConcurrent == 1`).
  - `Two_ai_calls_on_one_ps5_never_open_two_connections`.
  - `DropSite_cancels_queued_ai_items_and_closes` *(Review Focus: AI site unticked)*.
  - `An_idle_queue_is_removed`.
- [ ] **Step 2: Run** `--filter AiSiteConnections`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS (three runs in a row, to catch timing flakes).
- [ ] **Step 5: Commit** `feat(ai): per-site AI connections and queues (PS5 through the lease)`.

### Task 7: Read tools, audit log, approver contract

**Files:**
- Create `src/Ferry.Core/Ai/IAiApprover.cs`, `AiAudit.cs`, `AiHelpers.cs` (read part).
- Modify `src/Ferry.App/Services/FileLog.cs`: add `string fileName = "ferry.log"` as the last ctor parameter (default
  keeps every caller).
- Test `tests/Ferry.Core.Tests/Ai/AiReadToolsTests.cs`, `AiAuditTests.cs`, and
  `tests/Ferry.App.Tests/FileLogTests.cs` (+1).

**Interfaces:**
- Produces:
  - `enum AiDecision { Allow, Deny, DenyAndDisconnect, TimedOut }`.
  - `sealed record AiWriteRequest(AiClientIdentity Client, string Action, string Source, string? Destination, long?
    Bytes, int? Files, int LeftOut, int AlreadyExist, string? StagingNote)`. All strings are already
    `SafeText.Escape`d.
  - `interface IAiApprover`:
    - `Task<AiDecision> ApproveClientAsync(AiClientIdentity client, CancellationToken ct)`: Allow, Deny or TimedOut;
    - `Task<AiDecision> ApproveWriteAsync(AiWriteRequest request, CancellationToken ct)`;
    - **the approver owns the 60 s countdown**, which starts when its dialog is shown, and returns `TimedOut` when it
      runs out (*owner*). The ct is only the session's: a disconnect or the kill switch cancels it, which closes the
      dialog or removes the request from the wait line, and counts as a deny. Core adds no timer of its own.
  - `sealed class AiAudit(Action<string> write, TimeProvider time)`:
    - `void Call(AiClientIdentity c, string tool, string? where, string decision, string? result = null)`. The line
      is `"{utc:yyyy-MM-ddTHH:mm:ssZ} {label} #{key[..8]} {tool} {where} -> {decision}{ result}"`, with `where`
      escaped.
    - `void Event(string text)` for connect/allow/deny/forget/on/off/kill.
    - The first line for each client key in this run also logs `client #{key[..8]} = {imagePath}[ {scriptPath}]`.
  - `sealed class AiCaller(AiClientIdentity identity)` with `Identity` and `internal int OpenPopups`. One per MCP
    session.
  - `AiHelpers` ctor: `AiHelpers(AiReach reach, AiSiteConnections conns, DestinationLocks locks, IAiApprover approver,
    AiAudit audit, Func<AiServerStatus> server, Func<int> ownerTransfers, Func<IReadOnlyList<Site>> pushSites,
    WriteLog? writeLog, TimeProvider time)`.
  - `writeLog` is the FTP server's write log, when the server has one. AI writes into **local** AI folders are recorded
    there with user `"AI:<label>"` and address `IPAddress.Loopback`:
    - verbs `STOR` (a download completed, on the queue's `ItemSettled`), `MKD`, `RNFR/RNTO`, `DELE`/`RMD`;
    - virtual path = `"/<folder name>/<relative>"`.
    This is the AUDIT rule "same write log as an FTP user".
  - Read members:
    - `IReadOnlyList<AiPlace> ListSites(AiCaller c)`, with `record AiPlace(string Location, string Kind, bool
      ReadOnly, bool Connected)`;
    - `Task<AiListing> ListDirAsync(AiCaller c, string location, string path, CancellationToken ct)`, with `record
      AiListing(IReadOnlyList<AiDirEntry> Entries, bool More)` and `record AiDirEntry(string Name, bool Folder, long
      Size, DateTimeOffset? ModifiedUtc)`;
    - `AiQueueStatus QueueStatus(AiCaller c)`, with `record AiQueueStatus(IReadOnlyList<AiTransferInfo> Ai, int
      OwnerTransfers)` and `record AiTransferInfo(Guid Id, string Client, string Name, string Direction, string State,
      int Percent, string? Error)`;
    - `AiServerStatus ServerStatus(AiCaller c)`, with `record AiServerStatus(bool Running, int Port, int Sessions)`.
  - Every read call writes one audit line (decision `ok` or the refusal text; the result is the entry count for
    lists, never names).

- [ ] **Step 1: Write failing tests:**
  - `List_sites_has_only_ai_reach_and_no_secrets`. The fixture has a site with host `10.9.8.7`, user `bob`, password
    `pw-123`, a fingerprint and an AI folder, plus a server share path. Serialise the result to JSON and assert none
    of `10.9.8.7`, `bob`, `pw-123`, the fingerprint or the share path appears. The same check on `ServerStatus`.
  - `List_dir_refuses_outside_reach` `[Theory]` over the AiPaths refusals plus `"site:NotAllowed"` and
    `"local:Nope"`. Nothing is listed and no connection is made (the fake factory counts 0).
  - `List_dir_caps_at_1000_with_more`.
  - `List_dir_of_an_ai_site_is_confined_to_its_remote_folder`: the remote fake records the path asked:
    `/data/ferry/x`.
  - `Queue_status_names_ai_items_and_only_counts_the_owners`.
  - `Every_read_call_writes_one_audit_line_without_names`.
  - `Audit_escapes_bidi_in_paths`.
  - `Audit_never_contains_a_site_password`.
  - App: `FileLogTests.Custom_file_name_is_used_and_rotated`.
- [ ] **Step 2: Run** `--filter "AiReadTools|AiAudit"` plus the App FileLog filter. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ai): read tools inside the reach, audit log`.

### Task 8: Write tools — approval, one-at-a-time, idempotency, locks, folder sets

**Files:** Create `src/Ferry.Core/Ai/AiIdempotency.cs`; extend `AiHelpers.cs`. Test `tests/Ferry.Core.Tests/Ai/AiWriteToolsTests.cs`,
`AiIdempotencyTests.cs` (fake approver with a `TaskCompletionSource` per request; FakeTimeProvider).

**Interfaces:**
- Produces:
  - `sealed record AiWriteResult(string Outcome, IReadOnlyList<Guid> TransferIds)`, where `Outcome` is `"done" |
    "queued" | "pending"`.
  - The `AiHelpers` write members, all `Task<AiWriteResult>` with a trailing `string? requestId, CancellationToken
    ct`:
    - `QueueUploadAsync(c, fromLocation, fromPath, toLocation, toPath, …)`: from `local:`, to `site:`;
    - `QueueDownloadAsync(c, fromLocation, fromPath, toLocation, toPath, …)`: from `site:`, to a not-read-only
      `local:`;
    - `MkdirAsync(c, location, path, …)`;
    - `RenameAsync(c, location, fromPath, toPath, …)`;
    - `DeleteAsync(c, location, path, …)`.
  - Refusals and the denial → `AiRefusedException` with the `AiText` message.
  - `sealed class AiIdempotency(TimeProvider time)`: `Task<AiWriteResult> RunAsync(string clientKey, string?
    requestId, Func<Task<AiWriteResult>> work)`. Window 10 min. A repeat of a running call that hasn't yet passed its
    popup → `new("pending", [])`. A repeat of a finished call → the same result, or the same exception rethrown.
  - Order inside each write:
    1. resolve reach and paths (refuse);
    2. read-only check;
    3. list the tree / stat the target (folders: `AiTree`);
    4. take every destination lock (any busy → release the taken ones, `Busy`);
    5. one-at-a-time check (`OpenPopups > 0` → `OneAtATime`);
    6. popup through `ApproveWriteAsync` with the session's ct; `TimedOut` → `AiText.Timeout`;
    7. on Allow, enqueue exactly the listed files with `AskedBy = label`, `Approved = snapshot` and `Lock`, or do the
       op;
    8. on Deny, timeout or cancel, release the locks and audit.
  - `StagingNote` = `"this is the staging folder of PS5 '<site>': files will then be pushed to the PS5"` when the
    local target is inside any PS5 site's `StagingFolder` (`pushSites`).
  - `DenyAndDisconnect` → throws Denied, and the session ends (Task 9).
  - mkdir creates parents. Rename refuses an existing target (`Exists`). Delete refuses a non-empty folder
    (`NotEmpty`). These ops run directly: through `JailedFileSystem` for local, through `conns.UseAsync` for sites.

- [ ] **Step 1: Write failing tests:**
  - `No_write_happens_without_allow` `[Theory]` over each tool × {Deny, the approver returns `TimedOut`, ct cancel}: the
    target is unchanged, the locks are free, there is an audit line.
  - `Allow_queues_exactly_the_listed_folder_set`: a file added after the listing but before Allow is not queued.
  - `Left_out_and_already_exist_counts_reach_the_popup`.
  - `Read_only_folder_refuses_before_any_popup`.
  - `A_second_write_while_a_popup_is_open_is_refused_one_at_a_time`.
  - `Two_clients_same_target_one_popup_other_busy`.
  - `Ai_write_to_a_target_the_owners_queue_is_writing_is_busy`.
  - `Same_request_id_twice_queues_once`.
  - `Denied_request_id_repeats_denied`.
  - `Repeat_while_popup_open_is_pending_and_still_one_popup` *(owner+)*.
  - `Request_ids_expire_after_10_minutes`.
  - `Download_into_staging_carries_the_push_note`.
  - `Delete_refuses_a_non_empty_folder` / `Rename_refuses_an_existing_target`.
  - `Mkdir_on_an_ai_site_stays_inside_its_remote_folder`.
  - `Popup_text_is_escaped`: a local file named `a\u202Etxt.exe` → the request's `Source` contains `\u{202E}`.
  - `Folder_removed_from_settings_fails_queued_items_at_open` *(Review Focus)*.
  - `Local_ai_writes_go_to_the_write_log`: mkdir, a completed download and delete each produce one line with user
    `AI:<label>`; site writes produce none.
- [ ] **Step 2: Run** `--filter "AiWriteTools|AiIdempotency"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS. Then run the full Core suite.
- [ ] **Step 5: Commit** `feat(ai): write tools behind the owner's approval — one at a time, locks, idempotency`.

### Task 9: Sessions, first connect, kill switch, MCP tools

**Files:** Create `src/Ferry.Core/Ai/AiHelpersHost.cs`; extend `McpBinding.cs`. Test `tests/Ferry.Core.Tests/Ai/AiHelpersHostTests.cs`,
`McpToolsTests.cs` (through `McpTestClient`).

**Interfaces:**
- Produces:
  - `McpBinding.Create(Stream input, Stream output, AiHelpers helpers, AiCaller caller) → McpServer`. It registers
    exactly `list_sites`, `list_dir`, `queue_status`, `server_status` (`ReadOnly = true`) and `queue_upload`,
    `queue_download`, `mkdir`, `rename`, `delete` (`Destructive = true` for delete and rename).
  - Parameters: `location`, `path`, `from_location`, `from_path`, `to_location`, `to_path`, `request_id` (optional).
    Each has a one-line description.
  - Replies are JSON text. An `AiRefusedException` → a tool result with `IsError = true` and its message.
  - `sealed class AiHelpersHost(AiHelpers helpers, AiClientResolver resolver, AiClientStore clients, IAiApprover
    approver, AiAudit audit, AiSiteConnections conns, TimeProvider time)`:
    - `bool Enabled { get; }`, `event Action? Changed`;
    - `IReadOnlyList<AiClientIdentity> Connected`;
    - `Task ServeAsync(Stream input, Stream output, int pipeClientPid, CancellationToken ct)`: resolve → if
      `clients.Find(key)` is null, `ApproveClientAsync` (the approver's 60 s from shown; one prompt per key per
      minute, otherwise the session closes at once) → Allow remembers, Deny ends → run the MCP server until disconnect.
    - `Task SetEnabledAsync(bool on)`;
    - `Task StopAllAsync()`: the kill switch. It sets Enabled false, cancels every session ct (which closes open
      popups as Deny), runs `conns.CancelAllAsync()`, and audits `kill switch`.
    - `Task ForgetAsync(string key)`: ends that client's sessions, then `clients.Forget`.
    - A session ends on `DenyAndDisconnect`.

- [ ] **Step 1: Write failing tests:**
  - `First_connect_asks_once_then_remembers`.
  - `Denied_first_connect_closes_the_session`.
  - `Second_first_connect_prompt_within_a_minute_is_not_shown`.
  - `Path_change_is_a_new_prompt`.
  - `Forget_ends_the_session_and_asks_again`.
  - `Kill_switch_denies_open_popup_cancels_ai_transfers_and_ends_sessions`.
  - `Client_disconnect_during_popup_closes_it_and_frees_the_lock` *(Review Focus)*.
  - `Turning_off_cancels_an_ai_item_waiting_on_overwrite_and_frees_its_target` *(Review Focus)*.
  - `Deny_and_disconnect_ends_the_session`.
  - `McpToolsTests`:
    - `Tools_listed_are_exactly_the_nine_with_annotations`;
    - `Refusal_is_a_tool_error_with_the_text`;
    - `Every_tool_round_trips_over_old_and_new_protocol_versions` (Theory over the four versions from Task 1);
    - `No_tool_named_like_exec_input_screen_or_read_file_exists`.
- [ ] **Step 2: Run** `--filter "AiHelpersHost|McpTools"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS, plus the full Core suite.
- [ ] **Step 5: Commit** `feat(ai): sessions, first-connect prompt, kill switch, MCP tool binding`.

### Task 10: Pipe host and `ferry-mcp.exe`

**Files:**
- Create `src/Ferry.Desktop/McpPipeHost.cs`, and `src/Ferry.McpShim/Ferry.McpShim.csproj` + `Program.cs`.
- Modify `Ferry.sln` and `src/Ferry.Desktop/Program.cs`.
- Test `tests/Ferry.App.Tests/McpPipeHostTests.cs` and `McpShimTests.cs`.

**Interfaces:**
- Consumes: `AiHelpersHost.ServeAsync`, `McpPipeName`, `WindowsProcessInfo`.
- Produces:
  - `sealed class McpPipeHost(Func<Stream, int, CancellationToken, Task> serve, string pipeName, int maxInstances =
    4) : IAsyncDisposable`:
    - `void Start()` listens on all instances (`PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`);
    - `Task StopAsync()` closes the listeners and every connection;
    - the client pid comes from `GetNamedPipeClientProcessId(SafePipeHandle, out uint)`.
  - App hook: `Ferry.App.App.CreateMcpPipe : Func<Func<Stream,int,CancellationToken,Task>, IAsyncDisposable>?`, set in
    `Program.cs` to `serve => { var h = new McpPipeHost(serve, McpPipeName.Current()); h.Start(); return h; }`.
  - The App starts it when `AiHelpersHost.Enabled` turns true and disposes it when false (Task 11 wiring).
  - Shim csproj:
    - `OutputType Exe`, `AssemblyName ferry-mcp`, `PublishAot true`, `InvariantGlobalization true`;
    - `<Compile Include="..\Ferry.Core\Ai\McpPipeName.cs" Link="McpPipeName.cs" />`;
    - no project references.
  - Shim behaviour:
    - connect with a 2 s timeout and `CurrentUserOnly`;
    - pump stdin → pipe and pipe → stdout until either ends;
    - exit 0;
    - on connect failure, write the Global Constraints message to stderr and exit 1.

- [ ] **Step 1: Write failing tests**, using a unique pipe name per test (`McpPipeName.For(...)` + a GUID suffix
  through a test-only overload on the host):
  - `No_pipe_exists_before_start_or_after_stop` (a client connect with a 200 ms timeout fails).
  - `Reports_the_connecting_process_id` (equals `Environment.ProcessId` for an in-test client).
  - `Pipe_is_current_user_only`: `GetAccessControl()` has the current user SID and no Everyone/Users/Authenticated
    Users entry.
  - `Four_clients_at_once_fifth_waits`.
  - `McpShimTests.Shim_without_ferry_exits_1_with_the_message`: run the shim from its build output via
    `ProjectReference ReferenceOutputAssembly=false`, pointing it at a pipe name through env `FERRY_MCP_PIPE` (test-only;
    the shim honours it only when set).
  - `McpShimTests.End_to_end_list_sites_through_the_real_shim`: start `McpPipeHost` + `AiHelpersHost`, launch the
    shim as a child with redirected stdio, and run an MCP client over its stdio (`StdioClientTransport` with the
    shim's path). `list_sites` returns `[]`; the identity resolves to this test process (the shim's parent).
- [ ] **Step 2: Run** `dotnet test tests/Ferry.App.Tests --filter "McpPipeHost|McpShim"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS. Then check that `dotnet publish src/Ferry.McpShim -c Release -r win-x64` (AOT) succeeds
  and the exe is under 10 MB. If AOT can't build on this machine, ledger a ruling and use `PublishSingleFile` +
  `SelfContained` + `PublishTrimmed`.
- [ ] **Step 5: Commit** `feat(ai): current-user pipe host and ferry-mcp.exe stdio shim`.

### Task 11: App — settings, site editor, dialogs, queue rows, Overview, tray

**Files:**
- `Services/AppSettings.cs`: `public AiSettings Ai { get; set; } = new();`, with `sealed class AiSettings { bool
  Enabled; List<AiFolder> Folders = []; }`.
- `AppServices.cs` (wiring), `ViewModels/SettingsViewModel.cs` + `Views/SettingsPage.axaml`,
  `ViewModels/SiteEditorViewModel.cs` + the editor view, `ViewModels/AiApprovalViewModel.cs`, `Services/DialogService.cs`
  + `IDialogService.cs`, `Views/Dialogs/ApproveAiClientDialog.axaml`, `ApproveAiWriteDialog.axaml`,
  `ViewModels/QueueViewModel.cs` + `TransferRowViewModel.cs`, `ViewModels/OverviewViewModel.cs` +
  `Views/OverviewPage.axaml`, `App.axaml.cs`.
- Tests: `tests/Ferry.App.Tests/AiHelpersSettingsTests.cs`, `AiApprovalDialogTests.cs`, `AiQueueRowsTests.cs`,
  `AiOverviewTests.cs`, `ScreenshotTests.cs` (+ AI shots).

**Interfaces:**
- Consumes: everything above.
- Produces (UI contract):
  - `IDialogService`: `Task<bool> ApproveAiClientAsync(AiClientIdentity c, CancellationToken ct)` and
    `Task<AiDecision> ApproveAiWriteAsync(AiWriteRequest r, CancellationToken ct)`. `DialogService` implements
    `IAiApprover` by delegating to these.
  - AI dialogs are shown **one at a time** across clients (`SemaphoreSlim(1)` in `DialogService`, because only one
    ContentDialog can be open). **Each dialog's 60 s starts when it is shown**; time spent waiting in line doesn't
    count (*owner*). A request whose ct is cancelled while waiting leaves the line without ever showing.
  - Both dialogs: `DefaultButton = Close` (Deny), no focus on Allow, Allow disabled until 1.5 s (`ITicker`/fake), a
    60 s countdown text like the screen approval, the window brought forward from the tray.
  - The write dialog also has a third button, "Deny and disconnect this AI".
  - `AiApprovalViewModel` holds the texts:
    - `Title` (`"<label> wants to <action>"`);
    - `Program` (the full path, plus `calls itself '<SelfName>'` when given);
    - `FromTo`, `SizeText` (bytes via `Format`, plus the file count);
    - `Notes` (left out N / N already exist — you'll be asked per file / staging note);
    - `CanAllow`, `SecondsLeft`.
  - `SettingsViewModel`:
    - `AiEnabled` (toggling calls `AiHelpersHost.SetEnabledAsync` and starts/stops the pipe);
    - `ObservableCollection<AiFolderRow> AiFolders` with `AddAiFolderCommand` (picker → `AiReach.FolderProblem` → an
      error dialog or add read-only) and `RemoveAiFolderCommand`;
    - `AiFolderRow.ReadOnly` (saved on change);
    - `ObservableCollection<AiClientRow> AiClients` with `ForgetAiClientCommand`;
    - `SetupLine` = `claude mcp add ferry -- "<dir of Ferry.exe>\ferry-mcp.exe"`, and `SetupJson` = `{"mcpServers":
      {"ferry": {"command": "<same path, JSON-escaped>"}}}`;
    - `OpenAiLogCommand`.
  - `SiteEditorViewModel`:
    - `AiEnabled`, `AiRemoteFolder`, `AiRemoteFolderError` ("Choose the folder on this site the AI may use" when
      enabled and blank). `IsValid` includes it.
    - Choosing PS5 kind pre-fills `AiRemoteFolder` from `PushTarget` when it's blank.
    - Saving calls `SiteStore.UpdateAi`. Unticking calls `AiSiteConnections.DropSiteAsync`.
  - Queue rows:
    - AI items show `Source = "AI: <AskedBy> → <site>"`, with per-row Overwrite/Skip when NeedsDecision. They never
      use the conflict dialog or `_forAll`.
    - Any row with `WaitingFor` shows it as the state text, plus `CancelAiTransferCommand` (calls
      `locks.HolderOf(key)?.Cancel()`).
  - Overview AI card: off text (existing); on → `"AI helpers on — N connected"`; plus a `StopAiHelpersCommand`
    button.
  - Tray: `App.CreateStopAiItem(AiHelpersHost)`: a "Stop AI helpers" item, visible only while enabled, same pattern
    as `CreateStopSharingItem`.
  - Audit file: `new FileLog(paths.Logs, fileName: "ai-helpers.log")`.

- [ ] **Step 1: Write failing tests:**
  - `AiHelpersSettingsTests`:
    - `Off_by_default_and_no_pipe_created`;
    - `Turning_on_starts_the_pipe_and_off_stops_it` (fake `CreateMcpPipe`);
    - `Adding_documents_or_onedrive_folder_shows_the_problem`;
    - `New_ai_folder_is_read_only`;
    - `Forget_removes_the_client_row`;
    - `Setup_line_points_next_to_Ferry_exe`.
  - Site editor:
    - `Ai_on_requires_a_remote_folder`;
    - `Ps5_prefills_the_ai_folder_from_push_target`;
    - `Unticking_drops_the_site`.
  - `AiApprovalDialogTests`:
    - `Enter_and_escape_deny` (Avalonia headless key input);
    - `Allow_is_disabled_for_1_5_s`;
    - `Countdown_reaches_zero_denies`;
    - `Texts_show_label_path_selfname_from_to_size_and_notes_escaped`;
    - `Two_requests_show_one_dialog_at_a_time`;
    - `Countdown_starts_when_shown_not_while_waiting`: the first dialog is open for 50 s (fake ticker), then closes;
      the second still shows 60 s;
    - `A_cancelled_waiting_request_never_shows`.
  - `AiQueueRowsTests`:
    - `Ai_row_overwrite_affects_only_that_row`;
    - `Owner_row_waiting_shows_the_ai_label_and_cancel_ai_works`;
    - `Ai_rows_never_open_the_conflict_dialog`.
  - `AiOverviewTests`:
    - `Card_shows_on_and_connected_count`;
    - `Stop_ai_helpers_runs_the_kill_switch`;
    - `Tray_item_visible_only_while_on`.
  - Screenshots (off-screen, via `FERRY_SCREENSHOTS`): Settings AI section, the write approval dialog, the Overview
    card on.
- [ ] **Step 2: Run** `dotnet test tests/Ferry.App.Tests --filter "AiHelpersSettings|AiApproval|AiQueueRows|AiOverview|SiteEditor"`.
  Expected: FAIL.
- [ ] **Step 3: Implement.** Follow the existing Push UI patterns (`IsPushDecision`, `CreateStopSharingItem`,
  `ApproveScreenAsync`).
- [ ] **Step 4: Run** → PASS. Then run the whole App suite (`dotnet test tests/Ferry.App.Tests`).
- [ ] **Step 5: Commit** `feat(app): AI helpers settings, site AI folder, approval dialogs, queue rows, Overview, tray`.

### Task 12: Docs, version, publish

**Files:** `Directory.Build.props` (`<Version>0.10.0</Version>`), `README.md`, `AUDIT.md`, `SECURITY.md`, `THIRD_PARTY_NOTICES.md` (check).

- [ ] **Step 1: Docs.**
  - README "AI helpers" section: what it is, the setup line, the reach, the approvals, the kill switch, "identification
    is not a password".
  - README manual checklist, real use:
    - Claude Code connects → first-connect prompt;
    - list a PS5 AI folder while Push runs → never two connections;
    - an upload asks once, Enter denies;
    - the kill switch mid-transfer.
  - Keep the **cable-pull resume** and **browse-during-push** items in the PS5 checklist (owner).
  - AUDIT.md:
    - threat-model rows for the AI;
    - accepted risk: "a link the site's server made inside the AI folder is followed by that server";
    - same-user malware can open the pipe → the gates are reach + approvals.
  - SECURITY.md: the same in short form, plus *"Ferry is MIT-licensed; it includes one Apache-2.0 component (the MCP
    C# SDK, `ModelContextProtocol.Core`) — see THIRD_PARTY_NOTICES.md"* (*owner*).
  - THIRD_PARTY_NOTICES.md: check that the full Apache-2.0 text is there, and the package's NOTICE file if it has
    one, plus the same "Apache-2.0 component in an MIT app" line.
- [ ] **Step 2: Version and checks.** Bump to 0.10.0. Run `dotnet build Ferry.sln -c Release` (0 warnings), the full
  `dotnet test Ferry.sln -c Release`, and `dotnet list Ferry.sln package --vulnerable --include-transitive` (clean).
- [ ] **Step 3: Publish a test build** to a new folder `publish/win-x64-0.10.0/`:
  - single-file `Ferry.exe` as before, and **`ferry-mcp.exe` in the same folder** (*owner*);
  - `THIRD_PARTY_NOTICES.md`;
  - `SHA256SUMS.txt` with the hashes of both exes and the notices.
  The setup line in Settings points next to Ferry.exe.
- [ ] **Step 4: Commit** `docs: AI helpers (README, AUDIT, SECURITY), version 0.10.0`.
