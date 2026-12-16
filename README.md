# Ferry

Your own WinSCP-style file mover: **FTP/FTPS/SFTP client and FTP/FTPS server in one app**,
for Windows and Android (macOS later). Move files between your PCs, phone and a jailbroken PS5
(nexHEN's ftpsrv on port 2121), on the LAN or from outside.

This repo currently contains **Ferry.Core** — everything except the UI:

| Area | What |
|---|---|
| `Remote/` | `IRemoteFileSystem` + `FtpRemote` (FluentFTP, FTP/FTPS) + `SftpRemote` (SSH.NET). TLS certs / SSH host keys are pinned on first use; a changed key throws `FingerprintMismatchException`. |
| `Server/` | Ferry's own FTP/FTPS server: per-user root folder (path jail), PBKDF2 passwords, TLS required for non-LAN clients, login throttling, resume (REST/APPE), kick. |
| `Transfer/` | Queue with N parallel connections, resume, auto-retry (5 attempts), pause/cancel, folder up/download. Downloads land as `*.ferrypart` until complete. Ferry only resumes data it wrote itself; an existing target waits in `NeedsDecision` until the user picks Overwrite / Skip / Rename. |
| `Sites/` | Saved sites; passwords go to an `ISecretStore` (DPAPI / Android Keystore in the app heads), never to JSON. |

## Run the tests

```
dotnet test
```

### SFTP integration tests (optional)

They need an SFTP server. A test-only one is in `tools/`:

```
python -m venv .venv && .venv\Scripts\pip install asyncssh
.venv\Scripts\python tools\sftp_test_server.py %TEMP%\sftproot 2222 tester rahsia123
set FERRY_SFTP_TEST=127.0.0.1:2222:tester:rahsia123
dotnet test
```

Without `FERRY_SFTP_TEST` the SFTP tests return early and print "SFTP tests skipped".

## Server defaults

- Control port **2121**, passive ports **40000–40100**. (Windows/Hyper-V often reserve ports in
  49152+; check yours with `netsh int ipv4 show excludedportrange protocol=tcp`.)
- Behind router port-forwarding, set `PassiveAddress` to your public IP so outside clients get it in PASV.
- Limits: 50 connections total, 10 per IP, 60 s to log in, a transfer with no progress for 90 s is aborted.
- For access from outside, the easy and safe way is **Tailscale** (works behind CGNAT, nothing to
  port-forward). Tailscale addresses count as "LAN". With plain port-forwarding, forward 2121 and
  40000–40100 and use **FTPS** — plain FTP from outside is refused.

## PS5

Just a normal FTP site: host = PS5 IP, port **2121**, protocol FTP, max connections **1**.
