# Security policy

## Reporting a vulnerability

Please report security problems **privately** through GitHub's
[private vulnerability reporting](../../security/advisories/new)
("Security" tab → "Report a vulnerability"). Do not open a public issue for them.

You can expect an acknowledgement within 7 days. Please give a fix time to ship before
you talk about the problem in public.

**Never put secrets in a report or an issue**: no passwords, one-time screen codes, private
keys, `secrets.dat`, `users.json` or `server.pfx` contents, real host names or public IP
addresses. Logs from `%AppData%\Ferry\logs` never contain passwords or codes, but they do contain
user names, folder paths and client IP addresses: don't post them in public — attach them to the
private report, after looking them over.

## In scope

- The FTP/FTPS server: escaping a user's shared folder, writing as a read-only user, logging
  in without the password, bypassing the login throttle, the TLS-outside-the-LAN rules,
  FTP bounce (PORT/EPRT/PASV) and resource exhaustion.
- The FTP/FTPS/SFTP client: a server making Ferry write outside the chosen download folder,
  accepting a changed host key or certificate without asking.
- Remote screen: viewing without approval, an approved session outliving "Stop sharing",
  sound shared when switched off, a malicious host or viewer crashing or exhausting the
  other side.
- Stored secrets: site passwords, device keys (DPAPI `secrets.dat`).
- AI helpers (MCP): an AI program reaching a folder or site the owner didn't add, writing without the owner's Allow
  (or after "changed since approval"), reading file contents, the pipe existing while AI helpers are off, an Allow
  covering more than its one request, a session outliving *Stop AI helpers*.

## Out of scope

- Someone who already has your Windows account or admin rights on the PC.
- Remote screen or plain FTP used on an untrusted network: both are meant for your own
  network (FTPS is required from outside it). See [AUDIT.md](AUDIT.md) for accepted risks.
- Problems in third-party apps Ferry can start (Moonlight, chiaki-ng, PS Remote Play).
- AI helpers identify the calling program by its path; that is **identification, not authentication**: another
  program running as you can connect too. The protections are the reach you set and the question before every
  change (see AUDIT.md, accepted risks). A link the AI site's own server made inside its AI folder is that server's.

## Licences

Ferry is MIT-licensed; it includes one Apache-2.0 component (the MCP C# SDK, `ModelContextProtocol.Core`) — see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Supported versions

Only the latest release gets security fixes.
