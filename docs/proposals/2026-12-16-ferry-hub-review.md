# Ferry — next-step proposal (for review by Gemini and DeepSeek)

You are reviewing a **proposal**, not code. Please do not edit any files in the repo.
Reply with your findings in the format at the bottom. Disagreeing is welcome — say why.

## What Ferry is today

- A WinSCP-style app: FTP/FTPS/SFTP **client** and an FTP/FTPS **server** in ONE app.
- Windows version done: .NET 10 + Avalonia 12 + FluentAvalonia, 228 automated tests passing,
  single 54 MB exe. Android is next (same shared code), macOS later.
- PS5 (FW 13.6, nexHEN, ftpsrv on port 2121, 1 connection) is treated as a normal FTP site,
  with a "+ PS5" preset.
- Passwords stored with Windows DPAPI, never in JSON or logs. Server warns when plain FTP is
  allowed from outside the LAN.
- Code map and threat model: `AUDIT.md` in the repo root.

## Use cases driving this

1. From a phone **outside the home** → reach the home PC (RTX 4090) and move files.
2. From the home PC → PS5 (and from outside, phone → PC → PS5).
3. Several AIs (Claude, Gemini, DeepSeek) connect to Ferry **at the same time** to help
   (browse, queue transfers, check status).
4. The owner also uses RustDesk today and wants Ferry to feel just as easy from anywhere,
   and wonders about seeing the screen / playing games remotely.
5. Ferry will be published on GitHub (MIT) for the community.

The home ISP probably uses CGNAT, so plain port-forwarding is not reliable.

## Proposal

### 1. Outside access — two options, Claude recommends B

**A. RustDesk-style "Ferry ID".** Each device gets an ID; a small Ferry Relay program on a
cloud server (always online) introduces devices, tries a direct connection (hole punching),
otherwise relays the traffic.
- + No extra app for users.
- − Someone must host and secure the relay. Relayed speed is limited by the server's bandwidth
  (big PS5 .pkg files could be slow). Most build effort; new internet-facing attack surface.

**B. Tailscale underneath, Ferry hides it (recommended).** Install Tailscale once on each
device (free). Ferry lists the owner's devices by name and connects with one tap — no IPs.
- + Direct WireGuard, usually full speed; nothing of ours exposed to the internet; least work.
- − One extra app per device; depends on a third-party service.

### 2. PS5 bridge

Ferry's server on the home PC exposes the PS5 as a virtual folder (`/PS5`) and forwards to
ftpsrv on 2121. The phone (and the AIs) only ever talk to the PC. No subnet router needed.
Open points: PS5 allows 1 connection — how should the bridge queue/serialize access from
several clients? What happens if the PS5 is off?

### 3. "Home base" screen — launch the best tool, don't rebuild it

```
┌─ Ferry ───────────────────────────────┐
│  🖥  4090          online · Tailscale  │
│     [Files]  [Screen]  [Play]          │
│  🎮  PS5           online · via 4090   │
│     [Files]  [Play]                    │
│  📱  Phone         online              │
│     [Files]                            │
│  🤖  AI helpers: Claude, Gemini (MCP)  │
└───────────────────────────────────────┘
```

- **Files** — Ferry itself.
- **Screen** — opens RustDesk to that device (RustDesk can be started with an ID).
- **Play** — opens Moonlight (PC games, host runs Sunshine) or PS Remote Play / chiaki-ng (PS5).
- Ferry does **not** bundle these apps (licences: Sunshine/Moonlight are GPL, Ferry is MIT);
  it only opens them if installed.
- Building our own screen or game streaming was rejected: months/years of work to match
  RustDesk/Moonlight, and remote control is the riskiest feature security-wise.

### 4. MCP server inside Ferry (AI helpers)

- Off by default; a switch in Settings.
- **localhost only**, protected by a token; several AI clients at once.
- Tools: list sites, list remote folder, upload/download (into the normal queue),
  queue status, server status.
- **Delete / overwrite always needs the owner's OK** through a popup in Ferry.
- Optional later: a "screenshot" tool, off by default, owner must enable it explicitly
  (a screenshot can capture private things).

## Questions for you

1. A or B for outside access? Any better option we missed (ZeroTier, Headscale, WebRTC, …)?
2. PS5 bridge: how to share a 1-connection device between several clients safely?
3. MCP: transport (stdio vs HTTP/SSE vs streamable HTTP), token handling, and how to stop
   one AI's actions colliding with another's (two AIs uploading to the same file).
4. MCP security: what can a prompt-injected AI do with these tools, and what extra gate
   would you add?
5. Anything in the "home base" idea that would confuse community users or create
   licence/security problems?
6. What would you cut, and what's missing?

## Reply format

For each point:

```
### <short title>
Severity: critical | important | suggestion
Part: 1 / 2 / 3 / 4 / general
What: <the problem or idea, 2–4 lines>
Why: <the reason or evidence>
Suggest: <what to change>
```

End with: your pick for question 1, and the single change you think matters most.
