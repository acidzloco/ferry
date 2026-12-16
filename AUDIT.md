# Ferry — audit brief

For reviewers (Gemini, DeepSeek, anyone). **Report findings; do not edit the code.** One editor per file:
fixes go through the author, each with a failing test first. Put findings in `docs/audit/<your-name>.md` using the
format at the bottom.

## What Ferry is

One app with **both** an FTP/FTPS/SFTP client and an FTP/FTPS server (never two apps). Windows now, Android next,
macOS later. Use cases: PC ↔ PC on the LAN, phone outside the house → home PC over Tailscale, PC → PS5 running
nexHEN's `ftpsrv` (plain FTP, port 2121, one connection).

- Design: `docs/superpowers/specs/2026-12-16-ferry-ftp-design.md`
- Plans: `docs/superpowers/plans/2026-12-16-ferry-core.md` (Core), `…-ferry-desktop.md` (Windows UI)

## Map

| Where | What to read |
|---|---|
| `src/Ferry.Core/Server/FtpSession.cs` | Command loop, AUTH TLS, PASV/EPSV/PORT, transfers, path checks. **Highest risk.** |
| `src/Ferry.Core/Server/VirtualFileSystem.cs` | Path jail: `..`, drive letters, `:` streams, junctions/symlinks out of the root. |
| `src/Ferry.Core/Server/{UserStore,PasswordHasher,LoginThrottle,NetworkClassifier}.cs` | Auth, PBKDF2, brute-force limits, what counts as "LAN" (TLS required otherwise). |
| `src/Ferry.Core/Remote/{FtpRemote,SftpRemote}.cs` | Client side, certificate / host-key pinning (trust on first use). |
| `src/Ferry.Core/Transfer/TransferQueue.cs` | Parallel transfers, resume, retries, conflicts (`NeedsDecision`), `.ferrypart` files. |
| `src/Ferry.App/ViewModels/ConnectionViewModel.cs` | Where the user is asked to trust a cert and the pin is saved. |
| `src/Ferry.App/ViewModels/ServerViewModel.cs` | Server page: start/stop, users, TLS-off warning. |
| `src/Ferry.Desktop/DpapiSecretStore.cs` | Saved passwords (Windows DPAPI, current user). |

## Threat model (what must hold)

1. A logged-in server user can never read or write outside their folder (`..`, `C:\`, `\\server\share`, `file::$DATA`,
   junctions, symlinks, very long paths, Unicode tricks).
2. Passwords never leave the machine in plain text from outside the LAN: non-LAN clients must AUTH TLS before USER/PASS.
3. A wrong password is slow to brute-force (throttle) and never logged.
4. A data connection is only accepted from the same IP as the control connection (no FTP bounce / PASV theft).
5. A server whose certificate/host key changed is never trusted silently.
6. Resume never corrupts a file: Ferry only resumes bytes it wrote itself.
7. Saved site passwords are only in `secrets.dat` (DPAPI), never in `sites.json` or logs.
8. A slow, stuck or malicious client cannot exhaust the server (connection limits, login timeout, stall timeout, 4 KB line limit).

## Known and accepted (don't re-report unless you think the grade is wrong)

Deferred minors from the Core review:
- A file-system exception ends that client's session without a reply.
- With 2+ connections, Pause→Resume can rarely start the same file twice.
- SFTP upload resume doesn't check the remote size first.
- Loopback counts as LAN (a local tunnel like ngrok bypasses "TLS required"); `PROT C` is allowed for non-LAN.
- Username timing differences; a successful login resets that IP's failure count; throttle table never pruned.
- LIST argument parsing: names with leading `-` or double spaces.
- A failed `FtpServer.StartAsync` leaves `IsRunning` true (the UI disposes and recreates the server).
- Total retry backoff is ~15 s.

Every decision taken during the build is in the git history; the ones that change behaviour are listed in the final
message of each plan (the ledgers are not committed).

## Run it

```
dotnet test Ferry.sln                      # Core + App tests, all must pass
dotnet run --project src/Ferry.Desktop     # the app
```
SFTP tests need a local SSH server: see README ("SFTP integration tests").

## Finding format

```
### <short title>
- Severity: Critical / Important / Minor
- File: path:line
- What happens: <input or situation> → <wrong result>
- How to reproduce: <steps or a test sketch>
- Suggested fix (optional)
```
Critical = data loss, escape from the shared folder, credentials exposed, remote crash. Important = wrong behaviour a
normal user will hit. Minor = everything else.
