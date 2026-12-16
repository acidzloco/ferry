# Ferry.Core Implementation Plan (Plan 1 of 3)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A platform-neutral .NET 10 library holding everything Ferry does without a UI: FTP/FTPS/SFTP client, our own FTP/FTPS server, transfer queue with resume/retry, and saved sites. (PS5 = a normal FTP site on port 2121; no PS5-specific code in v1.)

**Architecture:** `Ferry.Core` exposes one client abstraction (`IRemoteFileSystem`) with FluentFTP and SSH.NET implementations, a self-written async FTP/FTPS server (`FtpServer` → `FtpSession` per connection, jailed `VirtualFileSystem`), and a `TransferQueue` that moves streams between a local folder and any `IRemoteFileSystem`. Platform-specific bits (secret storage, notifications) sit behind interfaces implemented later by the Desktop/Android heads (Plans 2 and 3).

**Tech Stack:** .NET 10 (SDK 10.0.203), C# latest, FluentFTP (latest stable, MIT), SSH.NET (latest stable, MIT), xUnit + FluentAssertions-free plain `Assert`, `System.Net.Sockets`, `System.Net.Security.SslStream`, `System.Security.Cryptography`.

**Spec:** `docs/superpowers/specs/2026-12-16-ferry-ftp-design.md`

## Global Constraints

- Target `net10.0` only. **No Windows-only APIs in Ferry.Core** (no DPAPI, no registry, no WinForms) — macOS head comes later.
- Client and server are one app: Core exposes both; nothing here may assume only one is running.
- Server defaults: control port **2121**, passive range **40000–40100** (was 50000–50100; changed — see ledger), no anonymous login, "require TLS for non-LAN clients" **ON**.
- Passwords stored as **PBKDF2-SHA256, 100 000 iterations, 16-byte salt, 32-byte hash**. Never plain text in any JSON.
- PS5 (user decision 2026-12-16): just a normal FTP site on port **2121**; no payload sender / LAN scan in v1. Client must auto-fall back to LIST when a server has no MLSD, and every site has `MaxConnections` (user sets 1 for PS5).
- Transfer queue default parallelism **2**; a site's `MaxConnections` caps it.
- All file offsets/sizes are `long` (files > 4 GB are normal: PS5 dumps).
- Filenames are UTF-8 end to end.
- Repo: `C:\ai\ferry_ftp` is its **own git repo** (not the parent `C:\ai` repo).

## Review Focus

1. **Path escape on the server** — `CWD ..`, `RETR ../../x`, `\` separators, absolute `C:\` paths, `%2e%2e`: every one must stay inside the user's root or get `550`. → Task 6 `VirtualFileSystemTests.Escape_attempts_are_rejected` (theory).
2. **Bad resume** — remote/partial file *larger* than source, or same size but different file: must restart from 0, never append garbage. → Task 9 `ResumePlannerTests`.
3. **Non-ASCII / spaces in names** (`lagu raya 2026.mp3`, `ジ.txt`, `😀.bin`) through LIST parsing and MLSD and server listing. → Task 8 `FtpRemoteTests.Unicode_and_space_names_roundtrip_legacy_server` and Task 7 server test.
4. **Connection drop mid-transfer of a > 4 GB-offset file** — retry resumes at the right `long` offset, no duplicated bytes. → Task 10 `TransferQueueTests.Drop_mid_transfer_resumes_without_duplicates` (uses a flaky stream wrapper; offset test uses a sparse 5 GB file sized via `SetLength`).
5. **PASV address behind NAT/Tailscale** — server must answer PASV/EPSV with the IP the client actually connected to (local endpoint of the control socket), not `0.0.0.0` or another NIC. → Task 7 `FtpServerTests.Pasv_reports_control_connection_address`.

---

## File Structure

```
ferry_ftp/
  Ferry.sln
  Directory.Build.props                 # net10.0, nullable, latest LangVersion, warnings-as-errors
  src/Ferry.Core/
    Ferry.Core.csproj
    Remote/
      RemoteEntry.cs                    # record: Name, FullPath, IsDirectory, Size, Modified
      ConnectionProfile.cs              # record + Protocol enum
      IRemoteFileSystem.cs
      ICertificateTrust.cs              # fingerprint TOFU callback + FingerprintMismatchException
      FtpRemote.cs                      # FluentFTP
      SftpRemote.cs                     # SSH.NET
      RemoteFactory.cs
    Server/
      FtpServerOptions.cs
      FtpUser.cs / UserStore.cs         # PBKDF2
      PasswordHasher.cs
      VirtualFileSystem.cs              # path jail
      ListFormatter.cs                  # LIST (unix) + MLSD facts
      PassivePortPool.cs
      LoginThrottle.cs
      NetworkClassifier.cs              # IsLan(IPAddress)
      CertificateProvider.cs            # self-signed cert, fingerprint
      FtpSession.cs                     # command loop
      FtpServer.cs                      # listener, session list, events
      NetworkInfo.cs                    # LAN + Tailscale IPs
    Transfer/
      TransferItem.cs                   # + TransferState, TransferDirection
      ConflictPolicy.cs
      ResumePlanner.cs
      TransferQueue.cs
    Sites/
      Site.cs
      ISecretStore.cs / InMemorySecretStore.cs
      SiteStore.cs
  tests/Ferry.Core.Tests/
    Ferry.Core.Tests.csproj
    TestUtil/TempDir.cs, TestServer.cs, FlakyStream.cs
    (one *Tests.cs per unit below)
```

---

### Task 1: Solution scaffold + `PasswordHasher`

**Files:**
- Create: `Ferry.sln`, `Directory.Build.props`, `.gitignore` (dotnet template), `src/Ferry.Core/Ferry.Core.csproj`, `tests/Ferry.Core.Tests/Ferry.Core.Tests.csproj`
- Create: `src/Ferry.Core/Server/PasswordHasher.cs`
- Test: `tests/Ferry.Core.Tests/PasswordHasherTests.cs`

**Interfaces:**
- Produces: `static class PasswordHasher { string Hash(string password); bool Verify(string password, string stored); }` — stored format `pbkdf2-sha256$100000$<b64 salt>$<b64 hash>`.

- [ ] **Step 1:** `cd C:\ai\ferry_ftp && git init`, `dotnet new sln -n Ferry`, `dotnet new classlib -o src/Ferry.Core -f net10.0`, `dotnet new xunit -o tests/Ferry.Core.Tests -f net10.0`, add both to sln, add project reference test→core, `dotnet add src/Ferry.Core package FluentFTP`, `dotnet add src/Ferry.Core package SSH.NET`. `Directory.Build.props`: `Nullable=enable`, `LangVersion=latest`, `TreatWarningsAsErrors=true`, `ImplicitUsings=enable`.
- [ ] **Step 2: Write failing tests**

```csharp
[Fact] public void Hash_then_verify_roundtrips()
{ var h = PasswordHasher.Hash("rahsia123"); Assert.True(PasswordHasher.Verify("rahsia123", h)); }
[Fact] public void Wrong_password_fails()
{ Assert.False(PasswordHasher.Verify("x", PasswordHasher.Hash("rahsia123"))); }
[Fact] public void Format_is_pinned()
{ var p = PasswordHasher.Hash("a").Split('$'); Assert.Equal("pbkdf2-sha256", p[0]); Assert.Equal("100000", p[1]);
  Assert.Equal(16, Convert.FromBase64String(p[2]).Length); Assert.Equal(32, Convert.FromBase64String(p[3]).Length); }
[Fact] public void Same_password_gives_different_hashes() { Assert.NotEqual(PasswordHasher.Hash("a"), PasswordHasher.Hash("a")); }
[Fact] public void Malformed_stored_value_returns_false() { Assert.False(PasswordHasher.Verify("a", "garbage")); }
```

- [ ] **Step 3:** `dotnet test` → FAIL (type missing).
- [ ] **Step 4:** Implement with `Rfc2898DeriveBytes.Pbkdf2(...)` and `CryptographicOperations.FixedTimeEquals`.
- [ ] **Step 5:** `dotnet test` → all PASS.
- [ ] **Step 6:** Copy `docs/` already present; `git add -A && git commit -m "chore: scaffold Ferry solution; feat: PBKDF2 password hasher"`.

---

### Task 2: Remote model + `IRemoteFileSystem` contract

**Files:**
- Create: `Remote/RemoteEntry.cs`, `Remote/ConnectionProfile.cs`, `Remote/IRemoteFileSystem.cs`, `Remote/ICertificateTrust.cs`
- Test: `tests/Ferry.Core.Tests/ConnectionProfileTests.cs`

**Interfaces:**
- Produces:
  - `enum Protocol { Ftp, FtpsExplicit, FtpsImplicit, Sftp }`
  - `sealed record ConnectionProfile(string Host, int Port, Protocol Protocol, string User, string? Password = null, string? PrivateKeyPath = null, string? PinnedFingerprint = null, int MaxConnections = 2)` with `static int DefaultPort(Protocol p)` → Ftp/FtpsExplicit 21, FtpsImplicit 990, Sftp 22.
  - `sealed record RemoteEntry(string Name, string FullPath, bool IsDirectory, long Size, DateTimeOffset? Modified)`
  - `interface IRemoteFileSystem : IAsyncDisposable { Task ConnectAsync(CancellationToken ct); bool IsConnected { get; } Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct); Task<RemoteEntry?> StatAsync(string path, CancellationToken ct); Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct); Task<Stream> OpenWriteAsync(string path, long offset, CancellationToken ct); Task CreateDirectoryAsync(string path, CancellationToken ct); Task RenameAsync(string from, string to, CancellationToken ct); Task DeleteFileAsync(string path, CancellationToken ct); Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct); }` — `OpenWriteAsync` with `offset>0` appends/resumes, `offset==0` truncates.
  - `interface ICertificateTrust { Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256); }` and `sealed class FingerprintMismatchException(string host, string expected, string actual) : Exception`.

- [ ] **Step 1: Failing tests:** `DefaultPort(Protocol.Sftp)==22`, `DefaultPort(Protocol.FtpsImplicit)==990`, `DefaultPort(Protocol.Ftp)==21`; record equality of two identical profiles.
- [ ] **Step 2:** `dotnet test` → FAIL.
- [ ] **Step 3:** Implement the types above (no logic beyond `DefaultPort`).
- [ ] **Step 4:** `dotnet test` → PASS.
- [ ] **Step 5:** Commit `feat(core): remote file system contract and connection profile`.

---

### Task 3: Server building blocks — `NetworkClassifier`, `LoginThrottle`, `PassivePortPool`

**Files:**
- Create: `Server/NetworkClassifier.cs`, `Server/LoginThrottle.cs`, `Server/PassivePortPool.cs`
- Test: `NetworkClassifierTests.cs`, `LoginThrottleTests.cs`, `PassivePortPoolTests.cs`

**Interfaces:**
- Produces:
  - `static class NetworkClassifier { bool IsLan(IPAddress ip); bool IsTailscale(IPAddress ip); }` — LAN = loopback, 10/8, 172.16/12, 192.168/16, 169.254/16, IPv6 link-local/ULA (fc00::/7), and Tailscale CGNAT 100.64/10 + `fd7a:115c:a1e0::/48` (Tailscale counts as LAN because it is already encrypted). IPv4-mapped IPv6 is unwrapped first.
  - `sealed class LoginThrottle(int maxFailures = 5, TimeSpan? window = null /*5 min*/, TimeProvider? time = null) { bool IsBlocked(IPAddress ip); void RecordFailure(IPAddress ip); void RecordSuccess(IPAddress ip); }`
  - `sealed class PassivePortPool(int first, int last) { bool TryRent(out int port); void Return(int port); int Available { get; } }` — thread-safe; skips ports that fail to bind is the caller's job (session retries `TryRent`).

- [ ] **Step 1: Failing tests:**
  - Theory `IsLan`: true for `127.0.0.1, 10.1.2.3, 172.20.0.1, 192.168.1.50, 100.101.102.103, ::1, fe80::1, ::ffff:192.168.1.5`; false for `8.8.8.8, 172.32.0.1, 100.63.255.255, 2001:4860::1`.
  - `IsTailscale(100.64.0.1)==true`, `IsTailscale(192.168.1.1)==false`.
  - Throttle: 5 failures within window → `IsBlocked` true; advance `FakeTimeProvider` 6 min → false; success clears count.
  - Pool(50000,50002): three rents succeed with distinct ports, fourth `TryRent` false, `Return` then rent succeeds; `Available` tracks.
- [ ] **Step 2:** `dotnet test` → FAIL. (Add package `Microsoft.Extensions.TimeProvider.Testing` to tests.)
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** `dotnet test` → PASS.
- [ ] **Step 5:** Commit `feat(server): LAN classifier, login throttle, passive port pool`.

---

### Task 4: `UserStore` + `FtpServerOptions`

**Files:**
- Create: `Server/FtpUser.cs`, `Server/UserStore.cs`, `Server/FtpServerOptions.cs`
- Test: `UserStoreTests.cs`

**Interfaces:**
- Consumes: `PasswordHasher` (Task 1).
- Produces:
  - `sealed record FtpUser(string Name, string PasswordHash, string RootPath, bool ReadOnly)`
  - `sealed class UserStore { UserStore(string jsonPath); IReadOnlyList<FtpUser> Users; void AddOrUpdate(string name, string password, string rootPath, bool readOnly); bool Remove(string name); FtpUser? Authenticate(string name, string password); }` — persists to JSON on every change; names case-insensitive; `Authenticate` returns null on unknown user or wrong password.
  - `sealed class FtpServerOptions { int Port = 2121; int PassiveFirst = 50000; int PassiveLast = 50100; bool RequireTlsForNonLan = true; bool AllowImplicitTls = false; int ImplicitTlsPort = 990; bool LegacyMode = false; IPAddress BindAddress = IPAddress.Any; }` — `LegacyMode` (test aid emulating old homebrew servers like the PS5's ftpsrv) hides MLSD/MLST/EPSV from FEAT and answers them `502`.

- [ ] **Step 1: Failing tests:** add user → JSON file contains `"pbkdf2-sha256$"` and **not** the plain password; reload new `UserStore` from same path → `Authenticate` works; wrong password → null; `Authenticate("ALI", ...)` matches user `ali`; `Remove` → auth null.
- [ ] **Step 2:** FAIL. **Step 3:** Implement (`System.Text.Json`). **Step 4:** PASS.
- [ ] **Step 5:** Commit `feat(server): user store with hashed passwords and server options`.

---

### Task 5: `CertificateProvider` + `NetworkInfo`

**Files:**
- Create: `Server/CertificateProvider.cs`, `Server/NetworkInfo.cs`
- Test: `CertificateProviderTests.cs`

**Interfaces:**
- Produces:
  - `static class CertificateProvider { X509Certificate2 LoadOrCreate(string pfxPath); string Fingerprint(X509Certificate cert); }` — RSA 2048 self-signed, CN=`Ferry`, 10-year validity, saved as PFX (no password — file lives in app data); fingerprint = uppercase SHA-256 hex with `:` separators (`AB:CD:...`).
  - `static class NetworkInfo { IReadOnlyList<IPAddress> LanAddresses(); IPAddress? TailscaleAddress(); }` — from `NetworkInterface.GetAllNetworkInterfaces()`, up interfaces, IPv4, excluding loopback; Tailscale = first address where `NetworkClassifier.IsTailscale`.

- [ ] **Step 1: Failing tests:** `LoadOrCreate` on empty temp path creates file; second call returns cert with same thumbprint; `Fingerprint` matches regex `^([0-9A-F]{2}:){31}[0-9A-F]{2}$`; cert `HasPrivateKey`.
- [ ] **Step 2:** FAIL. **Step 3:** Implement with `CertificateRequest.CreateSelfSigned`, export/re-import PFX so the key is usable by `SslStream` on Windows. **Step 4:** PASS. (`NetworkInfo` has no unit test — it reads the real machine; exercised in Plan 2's UI.)
- [ ] **Step 5:** Commit `feat(server): self-signed TLS certificate and network info`.

---

### Task 6: `VirtualFileSystem` (path jail) + `ListFormatter`

**Files:**
- Create: `Server/VirtualFileSystem.cs`, `Server/ListFormatter.cs`
- Test: `VirtualFileSystemTests.cs`, `ListFormatterTests.cs`, `TestUtil/TempDir.cs`

**Interfaces:**
- Produces:
  - `sealed class VirtualFileSystem(string rootPath) { string Cwd { get; } /* virtual, starts "/" */ bool TryResolve(string ftpPath, out string physicalPath, out string virtualPath); bool TryChangeDirectory(string ftpPath); }` — virtual paths always `/`-separated, absolute from user root. Normalise: treat `\` as `/`, collapse `.`/`..` lexically **without** going above `/`… but any attempt whose lexical result would climb above root returns false (not clamped). Reject drive letters (`C:`), `:` anywhere, NUL. After resolving, `Path.GetFullPath(physical)` must start with `Path.GetFullPath(root) + separator` (or equal root); also reject if any existing segment is a reparse point (symlink/junction) pointing outside root.
  - `static class ListFormatter { string UnixLine(FileSystemInfo info); string MlsdLine(FileSystemInfo info); }` — Unix: `-rw-r--r-- 1 ferry ferry <size> <MMM dd HH:mm|MMM dd  yyyy> <name>` (time form if < 180 days old, invariant culture); MLSD: `type=file;size=N;modify=yyyyMMddHHmmss; name` (`type=dir` for dirs, UTC).

- [ ] **Step 1: Failing tests:**
  - Theory `Escape_attempts_are_rejected` → `TryResolve` false for `"../x"`, `"/../x"`, `"a/../../x"`, `"..\\x"`, `"C:\\Windows"`, `"/C:/Windows"`, `"a\0b"`.
  - `"sub/../file.txt"` resolves to `<root>\file.txt` and virtual `/file.txt`.
  - `TryChangeDirectory("sub")` then `Cwd=="/sub"`; `TryChangeDirectory("..")` → `"/"`; `TryChangeDirectory("..")` at root → false, Cwd stays `/`.
  - Junction test (`[SkippableFact]`-style: `if (!OperatingSystem.IsWindows()) return;`): create junction `root\link` → outside temp dir via `Directory.CreateSymbolicLink`; `TryResolve("link/x")` false.
  - ListFormatter: 1234-byte file modified 2026-12-01 10:05 (now=2026-12-16 injected via overload `UnixLine(info, DateTimeOffset now)`) → ends with `1234 Dec 01 10:05 a.txt`; MLSD line for dir starts with `type=dir;`; name `lagu raya.mp3` preserved verbatim.
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS.
- [ ] **Step 5:** Commit `feat(server): jailed virtual file system and listing formatters`.

---

### Task 7: `FtpSession` + `FtpServer` (plain FTP + FTPS)

**Files:**
- Create: `Server/FtpSession.cs`, `Server/FtpServer.cs`
- Test: `FtpServerTests.cs`, `TestUtil/TestServer.cs` (starts server on port 0-equivalent: pick free port via `TcpListener(IPAddress.Loopback,0)`, passive range from a free block, temp root, user `ali`/`rahsia123`)

**Interfaces:**
- Consumes: Tasks 3–6.
- Produces:
  - `sealed class FtpServer : IAsyncDisposable { FtpServer(FtpServerOptions options, UserStore users, X509Certificate2 certificate, ILogger<FtpServer>? log = null); Task StartAsync(CancellationToken ct); Task StopAsync(); bool IsRunning; IReadOnlyCollection<SessionInfo> Sessions; event Action<SessionInfo>? SessionChanged; event Action<string>? Activity; void Kick(Guid sessionId); }`
  - `sealed record SessionInfo(Guid Id, IPEndPoint Remote, string? User, bool Tls, string? CurrentTransfer, DateTimeOffset Since)`
- Command set (reply codes per RFC 959): `USER PASS QUIT NOOP SYST(215 UNIX Type: L8) FEAT OPTS UTF8 ON TYPE(A/I) MODE S STRU F PWD CWD CDUP PASV EPSV PORT EPRT LIST NLST MLSD MLST SIZE MDTM REST RETR STOR APPE DELE RMD MKD RNFR RNTO ABOR AUTH TLS PBSZ 0 PROT P/C`. Implicit TLS listener when `AllowImplicitTls`.
- Rules: `RequireTlsForNonLan` && `!NetworkClassifier.IsLan(remote)` && not TLS → `USER` answers `534 TLS required`. Throttled IP → `421` and close. ReadOnly user → `STOR/APPE/DELE/RMD/MKD/RNFR` = `550 Permission denied`. PASV/EPSV advertise `((IPEndPoint)controlSocket.LocalEndPoint).Address` (IPv4-mapped unwrapped). Data connection only accepted from the same remote IP as the control connection (anti-FXP/bounce); `PORT/EPRT` to a different IP → `504`. `REST n` + `STOR` opens file and seeks to n (truncating after n); `REST n` + `RETR` seeks. Transfers use 256 KB buffers. Idle control timeout 10 min.

- [ ] **Step 1: Failing tests** (drive with FluentFTP `AsyncFtpClient`, `ValidateAnyCertificate=true` for FTPS):
  - `Login_and_list_root` — upload nothing, create `a.txt` in root, `GetListing("/")` contains `a.txt` size correct.
  - `Upload_download_roundtrip_binary` — 3 MB random bytes, SHA-256 equal.
  - `Wrong_password_rejected` — connect throws `FtpAuthenticationException`.
  - `Five_bad_logins_then_blocked` — sixth attempt gets 421.
  - `ReadOnly_user_cannot_upload` — `UploadBytes` fails, file absent.
  - `Escape_via_protocol_rejected` — `RETR ../outside.txt` (file exists one level above root) → failure, reply 550.
  - `Resume_upload_with_rest` — upload first 1 MB, then `UploadFile(... FtpRemoteExists.Resume)` → final bytes equal source.
  - `Ftps_explicit_works` — `EncryptionMode.Explicit`, list + upload succeed, `SessionInfo.Tls==true`.
  - `Non_lan_without_tls_is_refused` — make the classifier injectable for this test: `FtpServer` internal ctor overload taking `Func<IPAddress,bool> isLan`; pass `_ => false`; plain login → `534`; FTPS login → OK.
  - `Pasv_reports_control_connection_address` — raw `TcpClient` to 127.0.0.1, login, send `PASV`, parse `227 (...)` → `127,0,0,1`.
  - `Unicode_names_list_and_transfer` — upload `lagu raya 2026.mp3`, `ジ.txt`, `😀.bin`; listing returns exact names; download equal.
  - `Kick_closes_session` — `Kick(id)` → client next command throws.
  - `LegacyMode_hides_mlsd` — options `LegacyMode=true`: FEAT lacks `MLSD`/`EPSV`; raw `MLSD` → `502`.
- [ ] **Step 2:** FAIL.
- [ ] **Step 3:** Implement `FtpServer` (accept loop, one `FtpSession` task per client, session registry) and `FtpSession` (line reader with UTF-8, max line 4 KB → `500` on overflow; command dispatch via `switch`; control stream swapped to `SslStream` on `AUTH TLS`; data channel wrapped in `SslStream` when `PROT P`, server-side TLS 1.2/1.3).
- [ ] **Step 4:** `dotnet test` → PASS (all server tests).
- [ ] **Step 5:** Commit `feat(server): FTP/FTPS server with jail, TLS policy, resume and kick`.

---

### Task 8: `FtpRemote` (client FTP/FTPS via FluentFTP) + `RemoteFactory`

**Files:**
- Create: `Remote/FtpRemote.cs`, `Remote/RemoteFactory.cs`
- Test: `FtpRemoteTests.cs`

**Interfaces:**
- Consumes: Task 2 contract; Task 7 `TestServer` as the counterpart.
- Produces:
  - `sealed class FtpRemote(ConnectionProfile profile, ICertificateTrust trust) : IRemoteFileSystem`
  - `static class RemoteFactory { IRemoteFileSystem Create(ConnectionProfile p, ICertificateTrust trust); }` — `Sftp` → `SftpRemote` (Task 11), others → `FtpRemote`.
- Behaviour: `AsyncFtpClient` with `EncryptionMode` from profile (None/Explicit/Implicit), `DataConnectionType=AutoPassive`, UTF-8. Cert validation: compute `CertificateProvider.Fingerprint(cert)`; if `PinnedFingerprint` null → `trust.ConfirmUnknownAsync` (false → abort connect); if set and different → throw `FingerprintMismatchException`. Listing: let FluentFTP pick MLSD when FEAT advertises it, else LIST with auto parser; `SocketKeepAlive=true`. `OpenWriteAsync(offset>0)` uses `OpenAppend`; `offset==0` uses `OpenWrite` with overwrite. Map FluentFTP's `FtpListItem` → `RemoteEntry` (skip `.`/`..`).

- [ ] **Step 1: Failing tests** against `TestServer`: `Legacy_server_list_upload_download` (TestServer `LegacyMode=true`: list/upload/download work → proves LIST fallback, no EPSV/MLSD); `Unicode_and_space_names_roundtrip_legacy_server` (`lagu raya 2026.mp3`, `ジ.txt`, `😀.bin` against LegacyMode server); connect+list; read with offset 1000 returns bytes from 1000; write offset 0 then offset N appends; rename; delete file; delete dir recursive; `StatAsync` missing → null; FTPS explicit with `PinnedFingerprint` = server fingerprint → OK; wrong pin → `FingerprintMismatchException`; unknown cert + trust returning false → connect throws, returning true → OK.
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS.
- [ ] **Step 5:** Commit `feat(client): FTP/FTPS remote with fingerprint pinning`.

---

### Task 9: `ResumePlanner` + `ConflictPolicy`

**Files:**
- Create: `Transfer/ConflictPolicy.cs`, `Transfer/ResumePlanner.cs`
- Test: `ResumePlannerTests.cs`

**Interfaces:**
- Produces:
  - `enum ConflictAction { Ask, Overwrite, Skip, Rename, Resume }`
  - `sealed record ResumeDecision(long StartOffset, bool Skip, string? NewTargetName)`
  - `static class ResumePlanner { ResumeDecision Plan(long sourceSize, DateTimeOffset? sourceModified, long? targetSize, DateTimeOffset? targetModified, ConflictAction action, Func<string,bool> nameExists, string targetName); }`
- Rules: target missing → offset 0. `Resume`: target < source → offset = targetSize; target == source → Skip (already complete); target > source → offset 0 (restart, never append). `Overwrite` → 0. `Skip` → Skip. `Rename` → `name (1).ext`, `name (2).ext`… first not existing. `Ask` → throw `InvalidOperationException` (UI must resolve before planning).

- [ ] **Step 1: Failing tests** covering every rule above, including `target > source → 0` and rename sequence `a.txt` → `a (1).txt` when `a.txt` exists, `a (2).txt` when both exist, and `archive.tar.gz` → `archive.tar (1).gz` (pinned: only last extension).
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS.
- [ ] **Step 5:** Commit `feat(transfer): resume planner and conflict policy`.

---

### Task 10: `TransferQueue`

**Files:**
- Create: `Transfer/TransferItem.cs`, `Transfer/TransferQueue.cs`
- Test: `TransferQueueTests.cs`, `TestUtil/FlakyStream.cs`

**Interfaces:**
- Consumes: `IRemoteFileSystem`, `ResumePlanner`.
- Produces:
  - `enum TransferDirection { Upload, Download }`, `enum TransferState { Queued, Running, Paused, Completed, Failed, Cancelled, Skipped }`
  - `sealed class TransferItem : INotifyPropertyChanged { Guid Id; TransferDirection Direction; string LocalPath; string RemotePath; long TotalBytes; long TransferredBytes; double BytesPerSecond; TimeSpan? Eta; TransferState State; string? Error; int Attempts; }`
  - `sealed class TransferQueue : IAsyncDisposable { TransferQueue(Func<IRemoteFileSystem> remoteFactory, int parallelism, ConflictAction defaultConflict = ConflictAction.Resume, TimeProvider? time = null); ObservableCollection<TransferItem> Items; TransferItem EnqueueUpload(string localPath, string remotePath); TransferItem EnqueueDownload(string remotePath, string localPath); Task EnqueueFolderUploadAsync(string localDir, string remoteDir, CancellationToken ct); Task EnqueueFolderDownloadAsync(string remoteDir, string localDir, CancellationToken ct); void Pause(Guid id); void Resume(Guid id); void Cancel(Guid id); void RetryFailed(); Task WhenIdleAsync(CancellationToken ct); }`
- Behaviour: `parallelism` workers, each with its own `IRemoteFileSystem` from the factory (FTP needs one connection per transfer). Downloads write to `<target>.ferrypart` and rename on completion. Retry up to 5 attempts with backoff 1 s, 2 s, 4 s, 8 s, 16 s (via `TimeProvider`), re-planning offset each attempt via `ResumePlanner` with `Resume`. After completion verify target size == source size else `Failed` (optional XCRC/HASH verify from the spec is deferred to Plan 2 as a setting; v1 = size check). Speed = bytes over last 3 s sliding window. Progress events throttled to ≤ 10 per second per item.

- [ ] **Step 1: Failing tests** (against `TestServer` and a fake in-memory `IRemoteFileSystem` where noted):
  - Upload + download 5 MB → content equal, states `Completed`.
  - `Drop_mid_transfer_resumes_without_duplicates` — fake remote whose read stream (`FlakyStream`) throws `IOException` after 2 MB once; final file equal to source, `Attempts==2`.
  - `Large_offset_resume` — fake remote reporting a 5 GB source and existing 4.5 GB `.ferrypart` (created sparse with `SetLength`) → first `OpenReadAsync` called with offset `4_831_838_208` (4.5 GiB).
  - Pause then Resume → completes; Cancel → `Cancelled`, `.ferrypart` removed.
  - Parallelism 1 → never more than one item `Running` (assert via state snapshot on `PropertyChanged`).
  - Folder upload of nested tree (3 levels, 10 files, one unicode name) → remote tree equal.
  - Five consecutive failures → `Failed` with `Error` set; `RetryFailed` re-queues it.
- [ ] **Step 2:** FAIL. **Step 3:** Implement (`Channel<TransferItem>` + worker tasks). **Step 4:** PASS.
- [ ] **Step 5:** Commit `feat(transfer): parallel transfer queue with resume, retry, pause`.

---

### Task 11: `SftpRemote` (SSH.NET)

**Files:**
- Create: `Remote/SftpRemote.cs`
- Test: `SftpRemoteTests.cs`

**Interfaces:**
- Consumes: Task 2 contract, `ICertificateTrust` (reused for SSH host keys).
- Produces: `sealed class SftpRemote(ConnectionProfile profile, ICertificateTrust trust) : IRemoteFileSystem`
- Behaviour: auth = password and/or private key (`PrivateKeyFile`, OpenSSH format; `.ppk` supported if the SSH.NET version reads it, else clear error "convert .ppk with PuTTYgen"). Host key: `HostKeyReceived` → SHA-256 fingerprint in same `AB:CD:…` format; same TOFU / mismatch rules as `FtpRemote`. `OpenReadAsync(offset)` → `SftpClient.Open(path, FileMode.Open, FileAccess.Read)` + `Seek`. `OpenWriteAsync(offset>0)` → `FileMode.OpenOrCreate`, `SetLength(offset)`, seek to offset; `offset==0` → `FileMode.Create`.

- [ ] **Step 1: Failing tests** — integration against local Windows OpenSSH Server. Test fixture reads env `FERRY_SFTP_TEST="host:port:user:password"`; if unset, tests `return` early with output "SFTP tests skipped" (document this). Cases: list home, write/read roundtrip 2 MB, append at offset, rename, delete, unknown host key + trust false → connect throws, wrong pin → `FingerprintMismatchException`. Pure unit test without server: fingerprint formatting of a known 32-byte array.
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS (with env set locally; skipped in plain `dotnet test`).
- [ ] **Step 5:** Commit `feat(client): SFTP remote with host-key pinning`.

---

### Task 12: Sites — `Site`, `ISecretStore`, `SiteStore`

**Files:**
- Create: `Sites/Site.cs`, `Sites/ISecretStore.cs`, `Sites/InMemorySecretStore.cs`, `Sites/SiteStore.cs`
- Test: `SiteStoreTests.cs`

**Interfaces:**
- Consumes: `ConnectionProfile`.
- Produces:
  - `sealed record Site(Guid Id, string Name, ConnectionProfile ProfileWithoutSecret, string? Folder /* group */, string? LastRemotePath, string? LastLocalPath)`
  - `interface ISecretStore { void Set(string key, string secret); string? Get(string key); void Remove(string key); }` — Desktop (DPAPI) and Android (Keystore) implementations come in Plans 2/3; `InMemorySecretStore` for tests.
  - `sealed class SiteStore(string jsonPath, ISecretStore secrets) { IReadOnlyList<Site> Sites; Site Save(string name, ConnectionProfile profile, string? folder = null); void Delete(Guid id); ConnectionProfile Resolve(Site site); /* re-attaches password from secrets */ void UpdatePin(Guid id, string fingerprint); void UpdateLastPaths(Guid id, string? remote, string? local); }` — password stored in `ISecretStore` under key `site:<id>`; JSON never contains it.

- [ ] **Step 1: Failing tests:** save site with password → JSON file does not contain password text; reload → `Resolve` returns profile with password; `Delete` removes secret too; `UpdatePin` persists; site with `MaxConnections=1` (PS5 at port 2121) round-trips.
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS.
- [ ] **Step 5:** Commit `feat(sites): site manager with secrets kept out of JSON`.

---

### Task 13: End-to-end smoke + README

**Files:**
- Create: `tests/Ferry.Core.Tests/EndToEndTests.cs`, `README.md`

- [ ] **Step 1: Failing test** `Client_and_server_in_one_process` — start `FtpServer` (FTPS required, `isLan: _ => false`), save a `Site` via `SiteStore`, resolve it, `TransferQueue` uploads a folder (incl. 20 MB file) and downloads it back elsewhere → trees byte-identical; server `Sessions` showed `Tls==true` while running.
- [ ] **Step 2:** `dotnet test` → FAIL until wiring issues fixed; fix them in the owning files.
- [ ] **Step 3:** `dotnet test` → all PASS; `dotnet build -c Release` → 0 warnings.
- [ ] **Step 4:** README: what Ferry.Core is, how to run tests, how to enable SFTP tests (`FERRY_SFTP_TEST`), Tailscale note, PS5 = normal FTP site on 2121.
- [ ] **Step 5:** Commit `test: end-to-end client+server smoke; docs: README`.

---

## Next plans (not in this plan)
- **Plan 2 — Ferry.App + Ferry.Desktop:** Avalonia shared UI (dual pane, queue, Server tab, Sites (PS5 preset = FTP :2121, 1 connection), Settings), `DpapiSecretStore`, dark Fluent theme. User tests laptop ↔ 4090 ↔ PS5.
- **Plan 3 — Ferry.Android:** Android workload, mobile views, foreground service for the server, `KeystoreSecretStore`, `MANAGE_EXTERNAL_STORAGE`, share-sheet.
