# Ferry Phase 1b Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Server and transfer queue use an IFileSystem seam; plain FTP is trusted only on Private/Domain networks and the real Tailscale adapter; untrusted connections are refused by default.

**Architecture:** Core gets `IFileSystem` (+ LocalDisk impl) and `INetworkTrust` (+ adapter/profile provider abstraction); Ferry.Desktop supplies the Windows network-profile provider; App only wires providers (no UI changes).

**Tech Stack:** .NET 10, FluentFTP 55, xunit.v3; Windows Network List Manager via COM (`dynamic`).

**Spec:** `docs/superpowers/specs/2026-12-16-ferry-phase1b-design.md`

## Global Constraints
- No UI (axaml/view) changes. Settings additions are JSON-only.
- All existing tests stay green after every task; test servers bind loopback.
- Fail closed: unknown network profile = Untrusted.

## Review Focus
1. A symlink/junction inside a share reached through the new seam — still refused.
2. Laptop on café Wi-Fi (Public profile) with RequireTls on — a 192.168.x.x peer must need TLS / be refused.
3. A 100.64.x.x peer arriving on a non-Tailscale adapter (CGNAT/VPN) — Untrusted.
4. Network change while the server runs (Wi-Fi switch, Tailscale reconnect) — classification refreshes.
5. Resume of a partial download (`.ferrypart`) through the seam — same bytes as before.

---

### Task 1: IFileSystem + LocalDiskFileSystem + MemoryFileSystem (contract tests)
**Files:** Create `src/Ferry.Core/Storage/IFileSystem.cs`, `src/Ferry.Core/Storage/LocalDiskFileSystem.cs`, `tests/Ferry.Core.Tests/TestUtil/MemoryFileSystem.cs`; Test `tests/Ferry.Core.Tests/FileSystemContractTests.cs` (abstract base, two subclasses).
**Produces:** `record FsEntry(string Name, string Path, bool IsFolder, long Size, DateTime? ModifiedUtc, bool IsLink)`;
`interface IFileSystem { FsEntry? Stat(string path); IReadOnlyList<FsEntry> List(string folder); void CreateFolder(string path); Stream OpenRead(string path, long offset = 0); Stream OpenWrite(string path, FsWriteMode mode); void SetLength(string path, long length); void DeleteFile(string path); void DeleteFolder(string path, bool recursive); void Move(string from, string to, bool overwrite); string Combine(string folder, string name); string? Parent(string path); string FileName(string path); }`;
`enum FsWriteMode { CreateNew, Truncate, Append }`; `LocalDiskFileSystem.Instance`. List of missing folder throws DirectoryNotFoundException; access denied throws UnauthorizedAccessException.
- [ ] Contract tests: stat file/folder/missing; list; create nested; write/append/read at offset; set length; delete; move overwrite/no-overwrite; missing folder list throws; link detection (disk only: junction via `mklink /J` → IsLink).
- [ ] RED, implement, GREEN, suite, commit.

### Task 2: Server through the seam
**Files:** Modify `VirtualFileSystem.cs`, `FtpSession.cs`, `FtpServer.cs`, `FtpServerOptions.cs` (`IFileSystem FileSystem { get; set; } = LocalDiskFileSystem.Instance`); Test `tests/Ferry.Core.Tests/Server*` + new `ServerOnMemoryFileSystemTests.cs`.
- [ ] Test: server with MemoryFileSystem: login, MKD, STOR, LIST, SIZE, REST+RETR, RNFR/RNTO, DELE via the real FluentFTP client; no disk folder used.
- [ ] Test: link inside share still refused (existing test keeps passing through the seam).
- [ ] RED, implement, GREEN, suite, commit.

### Task 3: TransferQueue local side through the seam
**Files:** Modify `TransferQueue.cs` (ctor `IFileSystem? local = null`), `ResumePlanner` if it touches disk; Test `TransferQueueTests.cs`.
- [ ] Tests: download into MemoryFileSystem incl. pause/resume from `.ferrypart` gives identical bytes; upload from MemoryFileSystem; folder upload enumerates via the seam.
- [ ] RED, implement, GREEN, suite, commit.

### Task 4: Network trust classification
**Files:** Create `src/Ferry.Core/Server/NetworkTrust.cs` (`enum Trust { Local, Tailscale, HomeLan, Untrusted }`, `interface IAdapterInfo { AdapterFor(IPAddress local) → (bool IsTailscale, NetworkProfile Profile)? }`, `enum NetworkProfile { Unknown, Public, Private, Domain }`, `sealed class NetworkTrust(IAdapterInfo adapters) { Trust Classify(IPAddress local, IPAddress remote) }`, `SystemAdapterInfo` (NetworkInterface-based; Tailscale = description/name contains "Tailscale"; profile from an injectable `Func<string adapterId, NetworkProfile>`; refresh on `NetworkChange.NetworkAddressChanged`)); Create `src/Ferry.Desktop/WindowsNetworkProfiles.cs` (NLM COM); Modify `FtpSession` (TLS rule uses Trust), `FtpServer`/options (`NetworkTrust Trust`), `NetworkClassifier` kept for display only.
- [ ] Tests (fake IAdapterInfo): loopback Local; 100.64 remote on Tailscale adapter → Tailscale; 100.64 remote on Ethernet → Untrusted; 192.168 remote on Private → HomeLan; on Public → Untrusted; on Unknown → Untrusted; public remote on Private adapter (port-forward) → Untrusted. Server test: Untrusted plain-FTP login refused with RequireTls (fake trust).
- [ ] Desktop test: WindowsNetworkProfiles returns a known profile for at least one Up adapter on this PC.
- [ ] RED, implement, GREEN, suite, commit.

### Task 5: AcceptFrom (Trusted default)
**Files:** Modify `FtpServerOptions` (`AcceptFrom AcceptFrom = Trusted`), `FtpServer.AcceptLoopAsync` (refuse + Activity "Refused <ip> (untrusted network)"), `ServerSettings` (`AcceptFrom` JSON, ToOptions), App wiring of the Windows profile provider (`App.CreateAdapterInfo`, Program); README.
- [ ] Tests: Trusted refuses an Untrusted connection before the banner and logs it; Anywhere accepts (TLS rule still applies); settings default + JSON round trip.
- [ ] RED, implement, GREEN, suite, commit.

### Task 6: User rename + NRE mapping everywhere
**Files:** Modify `UserStore` (`Rename(old, new, password, root, readOnly)`), `ServerViewModel` edit path, `FtpRemote` (one wrapper for all ops); Tests `UserStoreTests`, `ServerViewModelTests`, `FtpRemoteTests`.
- [ ] Tests: rename → old name can't log in, new can; rename onto existing other user refused; Delete/Rename/CreateFolder/Stat after server died throw IOException (not NullReference).
- [ ] RED, implement, GREEN, suite, Release build, commit; README/AUDIT notes.
