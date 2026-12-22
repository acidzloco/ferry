# Device capabilities by site kind

**Declarations, not permissions.** This table says what a kind of site can be expected to do, so the
UI can hide buttons that make no sense and MCP tool scoping can be documented. It never authorizes
anything: every check stays where it already is — login, trusted-network rules, pinned
certificates, `AllowedDevices` + the per-session approval dialog, the AI reach/jail and its approval
popup, the write log. If this table and a check disagree, the check wins — fix the table.

The code's only in-code use is `SiteKinds.HasScreen` (`src/Ferry.Core/Sites/Site.cs`), set by the
owner on the site (or the PS5 preset); the kind is never guessed from the name or the port.

## Table

| Capability | PC | Phone | PS5 | Other |
|---|---|---|---|---|
| Browse files (FTP / FTPS / SFTP client) | yes | yes | yes (plain FTP, `anonymous`, one connection) | yes |
| View remote screen (`SiteKinds.HasScreen`) | yes | no | no | yes |
| Screen sound (Opus, host loopback) | with the screen | — | — | with the screen |
| Screen input control | only when the host allows it for that session (never saved; banner + Ctrl+Alt+F12 stop) | — | — | same as PC |
| Card Play launcher | Moonlight | — | chiaki-ng / Orbit Play (opt-in) / PXPlay / PS Remote Play | — |
| Card RustDesk button | yes (if installed) | — | — | — |
| Stage folder + Push to console | — | — | yes (`StagingFolder`, `PushTarget`, off by default) | — |
| AI helpers (MCP) may use this site | owner opts in per site (`AiEnabled` + `AiRemoteFolder`), write verbs need the approval popup | same | same (write verbs exercised on the console's ftpsrv: LIST, STOR, APPE, SIZE, MKD, RNFR/RNTO, RMD, DELE) | same |
| LAN discovery (`_ferry._tcp`, planned) | advertise + browse | advertise + browse | manual (PS5 has no Ferry agent) | manual |

## Notes

- **Phone** is the site kind for a phone the owner browses — Ferry's Android app is a client, not a
  screen host, so a phone site has files only.
- **PS5** has no Ferry agent: files come from the console's own FTP server (`ftpsrv`), screen work
  is the Play launcher, and pushing is the stage-and-push pipeline over one connection.
- **Other** is the escape hatch for a PC-like box that isn't a PC card (e.g. a Linux host with SFTP);
  it keeps the PC capabilities.
- Permissions that are *not* per kind: trusted network, share jail, read-only vs read-write user,
  session caps, brute-force throttle, AI reach. Those are per host/user policy and live in the
  service layer.
