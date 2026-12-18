# Ferry V3 — voice-first AI operations (vision sketch, for later)

Owner's goal (2026-12-18): "v3 AI fully — talk into the mic and it can do everything remotely."
This is a direction note, not a plan. It builds on v0.12 (remote screen control) and v0.13
(capabilities / audit fixes); do not start before those.

## What "mic only, everything remotely" means in Ferry terms

Voice is the **input**; the work is still done by Ferry's existing (and planned) action surface:

```
mic (phone / PC) → speech-to-text → intent → Ferry actions (MCP / action catalog)
     → approval gate → execute on the target device (files, screen view, input, sync)
     → spoken/text reply
```

Nothing new on the wire is needed for the first step: Ferry already has an MCP gateway
(`Ferry.McpShim`, `ferry-mcp.exe`, approval per write, audit log) and a remote path
(Tailscale + Ferry server). Voice simply becomes another client of the same action API —
same rule as ChatGPT's "Unified Actions": AI gets capability, not authority.

## Building blocks

1. **Audio capture**: push-to-talk button in Ferry (phone + desktop) first, wake word later.
   Never an always-open microphone; show a recording indicator; ship no cloud call by default.
2. **Speech-to-text**: local-first options — whisper.cpp / faster-whisper (desktop, GPU ok),
   Vosk small model (phone offline, worse accuracy). Cloud STT stays optional and off.
3. **Intent → actions**: LLM maps the transcript to Ferry tool calls (move file, list folder,
   open stream, view screen, "pick monitor 2", "type this in Notepad", etc.).
   The tool list is the capability catalog from v0.13 — nothing outside it.
4. **Approval gate (not optional)**: the AI states its plan first ("send X from PC to phone,
   2.1 GB, replace Y?") and waits; destructive/external actions always ask. Same approval
   cards as the MCP gateway. A spoken "yes" is not enough for delete/overwrite unless the host
   turns on voice confirmation for that session.
5. **Remote control**: mouse/keyboard injection is whatever v0.12 ships — voice/LLM may drive
   it only while the host has turned control on for that session (visible banner + stop
   hotkey stay). The AUDIT rule "AI helpers never get input control" must be re-decided by
   the owner explicitly before any voice→input path exists; default: voice may request
   control, the host clicks Allow.
6. **TTS reply**: local (Piper) or text-only; a voice reply is convenience, not a channel
   for secrets (never read passwords aloud).
7. **Remote path**: phone mic → Tailscale → home Ferry server → actions; latency budget for
   STT + LLM (~1–2 s) is fine for commands, not for real-time control.

## Review notes from Gemini (2026-12-18) — merged

Gemini framed v3 as a **voice channel for remote support** (talking while helping). That is a
different feature from **voice command** (mic → speech-to-text → AI uses MCP actions). Ferry
can have both, but keep them separate and both opt-in:

- Voice call (person ↔ person) = a new opt-in stream with its own feature flag (`"voice"` in
  `Hello.Features`), never mixed with the system-audio loopback: `Screen audio` stays playback
  only, the mic is never folded into it (the v1 "never the microphone" promise stays true).
- Voice command (person → AI) needs no audio on the wire at all if STT runs on the device
  holding the mic — only text/actions travel. Prefer that: audio never leaves the device.

Gemini's guardrails, accepted:
- Both sides opt in (Join Voice / Unmute), push-to-talk default, no auto-answer, mic OFF every
  session by default; visible "Mic LIVE" indicator + one-click/hotkey mute on host and viewer.
- AI helpers / MCP never touch the mic or any audio stream.
- Echo: if host plays the shared system audio while its mic is open, the viewer's voice loops
  back — needs AEC (WebRTC-style) or mute/ducking loopback while voice is live.
- Opus is already 20 ms frames in `Ferry.Screen` audio (`AudioState.FrameMs = 20`) — reuse the
  codec and jitter buffer, keep frames small for Tailscale/mobile.
- Android: request `RECORD_AUDIO` only when the user presses the voice button (runtime
  permission), and declare `foregroundServiceType="microphone"` (+ `FOREGROUND_SERVICE_MICROPHONE`)
  for Android 14+.

## Guardrails (non-negotiable, same spirit as v1 AUDIT)

- Push-to-talk default, mic indicator, one-tap stop; no microphone while screen sharing is idle.
- AI proposes, human confirms; per-action scope and expiry; full audit log (no secrets).
- No password typing, no reading credential fields, no clipboard dump via voice.
- If the model is unavailable, Ferry still works — voice is additive, never a dependency.
- Local-first: default to local STT + local/self-hosted LLM; cloud models are an explicit
  setting, not the default.

## Rough phases

- **P1 (desktop)**: push-to-talk → STT → MCP tool call (files/transfer/screen view) with
  approval card; read back what happened. No input injection yet.
- **P2**: voice can ask for remote control (v0.12 feature) behind the normal Allow gate;
  "type in Notepad / click there" through the same input protocol.
- **P3 (phone)**: phone mic → home PC actions over Tailscale; offline small-model fallback
  for simple commands.
- **P4 (optional)**: wake word; speech-to-speech realtime models; plugin actions.

## Open questions for the owner

- Is voice allowed to click Allow for its own requests (hands-free), or always a human click?
- Which LLM runs the intent step — local, or a paid API? Budget/latency?
- Is wake-word wanted at all, or push-to-talk only?
- Should the phone be able to operate the PC's input (v0.12 input control) or only files/screen?
