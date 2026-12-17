# Security Audit Pass Implementation Plan

> Executed inline (superpowers:executing-plans), one branch `security/audit-pass`, fresh reviewer at the end.

**Goal:** Close the audit backlog before any GitHub push: pin the FTP server's bounce rules with tests, harden and fuzz the path jail and line parser, bound the two tables that can grow (login throttle, viewer inbox), fix two sound/status follow-ups from 0.7.1, and add release hygiene (SECURITY.md, CI, history/screenshot/log privacy checks, AUDIT.md threat model).

**Scope source:** the owner's audit brief of 2026-12-17 (8 items), plus the backlog recorded in memory/AUDIT.md.

## Global Constraints
- Test-first per fix: a test that fails before the change (or, for already-enforced rules, a pinning test mutation-checked against the code).
- Timing tests use FakeTimeProvider, never wall-clock thresholds.
- Test servers bind to loopback only; test registry writes only under HKCU\Software\Ferry.Tests; never capture the real screen or audio.
- Nothing pushed to GitHub; history is not rewritten (findings in history are reported, not fixed by rewrite).
- Logs never carry passwords, codes, keys, frame or audio data.
- Release build 0 warnings; `dotnet list package --vulnerable --include-transitive` clean.
- Version 0.8.0 at the end (Directory.Build.props, VersionTests); merge + tag only on the owner's go.

## Tasks
1. **FTP bounce rules (Rule 4) tests** — PORT/EPRT to another IP → 504; port < 1024 → 504; EPRT IPv6 to an IPv4 client → 504; PASV data connection from a different IP → 425, same IP accepted; active mode back to own address works.
2. **Path jail edge cases + fuzz** — refuse reserved device names (CON, PRN, AUX, NUL, COM0-9, LPT0-9, with or without extension, superscript digits), segments ending in dot or space; long paths (> 260) inside the root work, outside refused; 8.3 short-name alias of a junction to outside refused; Unicode look-alikes (fullwidth dots/slashes) stay inside; fuzz `VirtualFileSystem.TryResolve` (never throws, every success inside the root) and the session line parser (oversize, NUL, mixed case, missing args, invalid UTF-8 → server keeps answering with valid reply codes). Junction/symlink TOCTOU by a local actor → accepted risk in AUDIT.md.
3. **LoginThrottle eviction** — entries with no failures in the window are dropped; a hard cap on tracked IPs evicts the oldest; existing behaviour tests stay green.
4. **Viewer inbox bound** — `ScreenClient` inbox bounded by count and bytes, oldest frames dropped; a host flooding frames cannot grow viewer memory without bound.
5. **Sound off on short pauses** — a picture pause shorter than a loop tick still stops sound (and logs "sound off"); resumes with the picture.
6. **Viewer lag readout** — "lag N ms" uses a drift-following network minimum (like AvSync's) so it stays meaningful over hours.
7. **Release hygiene** — SECURITY.md (scope, private reporting via GitHub, no secrets in issues), `.github/workflows/ci.yml` (Release build with warnings as errors, tests, vulnerable-package scan), git-history scan for personal paths/IPs/names/emails (report), screenshot privacy check, log-secrets test.
8. **AUDIT.md** — threat model update: accepted risks, deferred findings, what was verified.

### Added by the owner mid-run (shared-user confinement)
9. **Jail by every verb** — RETR/REST/STOR/APPE/DELE/RNFR/SIZE/MDTM on a Hidden+System file named directly (desktop.ini, Thumbs.db, hidden folders) refused like the listing hides them; the Task 2 cases (8.3, trailing dot/space, ADS, device names, > 260, \\?\) pinned through the live server too; a junction swapped in mid-session refused.
10. **Unsafe share roots** — a user's root may not be a drive root, %SystemRoot%, %ProgramFiles%(x86), %ProgramData%, C:\Users or a whole user profile (refused in UserStore, so UI or JSON can't expose the PC).
11. **Non-LAN data channel** — outside the LAN, data commands need PROT P; a PROT C client is refused before any data moves.
12. **Read-only matrix** — every write verb (STOR, APPE, STOU, DELE, RNFR, RNTO, MKD, XMKD, RMD, XRMD, SITE CHMOD) refused for a read-only user; no command creates a folder.
13. **Write activity log + per-user cap** — every write logged as who/when/verb/virtual path (never contents); a per-user concurrent-session cap so one shared login can't serve several people at once (per-IP cap exists).
14. **Shared folder size** — the Server page shows the used space of each user's folder (report only).

## Review Focus
1. A client on the same LAN connecting to someone else's PASV port before them (data hijack race) — refused, and the real client gets 425 rather than another user's data.
2. Names Windows treats specially (CON.txt, "a.", "a ", COM¹, \\?\ prefixes) reaching File APIs through STOR/RETR/DELE/RNTO/MKD.
3. A viewer connected to a buggy or hostile host that sends frames faster than it decodes for minutes.
4. A login brute force spread across many source addresses (throttle table size, memory).
5. Log lines and screenshots shipped in the repo carrying personal data (user names, home paths, LAN addresses).
