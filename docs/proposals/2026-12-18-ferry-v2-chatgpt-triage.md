# Ferry V2 — triage of ChatGPT's "Universal Device Platform" spec (2026-12-18)

Input: ChatGPT conversation PDF (`ferryv2.pdf`, 52 pages): Ferry V2 = Hybrid Decentralized
"Universal Connectivity Layer" — FDP protocol, QUIC primary transport, rendezvous + relay
services, plugin SDK, sync engine, device identity (DeviceId = SHA-256(SPKI)), capability
based authorization, 5-layer architecture, new project layout, milestone plan P0–P7.

Verdict: **vision is fine as a direction, do not adopt as the v2 plan now.** It is a
platform rewrite proposal that conflicts with the agreed v0.12 backlog ("docs only" two
remote-screen items) and with v0.11's own decision to *cut* "own relay (option A)". Keep
it as a future architecture doc; take a few cheap ideas.

## Take now (cheap, fits current code)

1. **Device identity that outlives the IP** — we already have P-256 device keys + cert
   fingerprint pinning in Ferry.Screen. Generalise the same key as `DeviceId =
   SHA256(SPKI)` (base32) later; write the ADR only, no code yet.
2. **Capabilities are declarations, not permissions** — a static table of what each site
   kind can do (PC: files/screen; phone: files/view; PS5: browse + stage-and-push) is
   useful for UI hints and for MCP tool scoping. No new protocol.
3. **LAN discovery (mDNS)** — optional: `_ferry._tcp` advertisement so PC/phone show up in
   Sites without typing the IP (PS5 has no mDNS — keep manual). Small, testable.
4. **Security statements to copy into AUDIT.md/SECURITY.md** — no silent downgrade to a
   weaker transport; relay is never a trusted device; per-session approval time-limited
   and scoped; fail closed. They match what we already do.
5. **Unified action idea for MCP** — MCP already has approval + idempotency + audit; one
   future step is exposing the same actions (transfer, screen view) through one capability
   catalog. Docs only for now.

## Defer (real ideas, wrong time)

- **Own relay / rendezvous service** — cut in v0.12 on purpose: hosting, abuse, rate limits,
  CGNAT; Tailscale subnet router already covers "outside the house" (docs/PS5-REMOTE-PLAY.md
  + README).
- **QUIC as primary transport** — .NET/Android runtime support and a transport rewrite of
  the working TLS/TCP screen + FTP/SFTP stack; revisit only when a measured problem needs it.
- **Sync engine (manifests, block-level delta, conflict copies)** — its own product; would
  dwarf v0.12.
- **Plugin SDK / third-party plugins** — needs sandboxing and a stable API first.
- **Linux / macOS platform adapters** — no owner demand yet; keep the code portable.

## Do not do

- Re-layout `src/` into Ferry.Protocol / Ferry.Transport / Ferry.Rendezvous / … — rename
  churn on 1,400+ tests for a folder shape.
- **Clipboard sync, session recording, file drag-and-drop into remote screen** — ChatGPT
  lists them under "Remote Control V2". Clipboard sync is a data-exfiltration channel and
  the audit brief keeps it out; the rest is scope creep for v2.
- Treat ChatGPT's assistant-rendered names ("ACIDZ-PC") or invented port/serial numbers
  as facts — nothing in that spec was tested against the repo.

## Gemini review — agreed, added to the sequence

Gemini reached the same verdict independently. Two things it added that go in the record:

- **Fix AUDIT.md deferred findings before any V2 platform work** (v0.13): FTP PASV data-channel binding
  behind NAT, reparse points / OneDrive placeholders, screen handshake timeout, sound stopping when
  sharing stops, duplicate queue entries on transfer pause/resume.
- **Stream priority / anti-head-of-line** is a keeper concept when QUIC arrives: control/input >
  screen/audio > file transfer > background sync, and **no privileged operations in QUIC 0-RTT**
  (replay). Concept only until there is a QUIC transport.
- Neutral names in any public doc: the "ACIDZ-PC" example in the PDF must not be copied into
  docs/specs.

Agreed sequence: **v0.12** Remote screen v2 (monitor picker + input control) → **v0.13** AUDIT.md
deferred findings + LAN discovery (mDNS) + QR/code pairing on the existing P-256 identity →
**V2.0** FDP over QUIC + sync engine + universal action API (own relay only if there is real demand
for users who will not install Tailscale).

## Bottom line

Agreed direction stays: **v0.12 = Remote screen v2 (monitor picker + input control, per
session Allow)**, then the small items above only if they stay docs-only or tiny. If the
owner wants V2-as-platform, it needs its own ADRs + threat model and a clean cut from
v0.11 — not a merged spec written in a chat.
