# Remote screen: sound — design

Status: draft for the owner's review (2026-12-16). Nothing is built until the owner approves this doc; the plan comes
after, and is also shown to the owner before any code.

## Intent

When someone views a PC with Ferry, they should also **hear what that PC plays**: YouTube and other video, trading
alerts from MT4/MT5 and the browser, and ordinary desktop sound. Picture and sound should stay together (clean A/V
sync). Today the remote screen is picture only. The 0.6.0 live test on the 4090 is the trigger ("kenapa sound x ada").

## Goals

- Host: one switch on the Remote screen page, **"Share sound (what this PC plays)"**, **OFF by default**, saved in
  settings. While it is on, the approval dialog and the corner notice say **"with sound"**.
- Viewer: plays the host's sound with a **Mute** button; the mute choice is remembered per saved site; a new site starts
  unmuted (if the host shares sound, you hear it).
- Sound follows the picture's privacy rules: **paused with the picture** while the host is locked / at UAC / at the
  sign-in screen, and gone when the session ends.
- Old Ferry on either side keeps working, picture only, exactly as today.

## Non-goals

- **No microphone, ever** (owner rule). Ferry never opens a capture endpoint other than the render loopback.
- No per-app sound (only "what this PC plays" on its default output device).
- No surround: downmixed to stereo.
- No sound without picture (sound only exists inside a remote-screen session).
- No Android viewer sound in this pass (the codec choice keeps it possible; Android viewer itself is later).
- No remote control, no audio recording/saving anywhere.

## Anti-goals (would be a failure even if it "works")

- Sound leaves the host while the switch is off, or before the host allowed the viewer, or while the host is locked.
- A Ferry 0.5/0.6 viewer or host breaks, disconnects or shows errors because of the new messages.
- Sound noticeably ahead of / behind the picture in a YouTube clip (lip-sync visibly off).
- Choppy sound on the home LAN under normal load.
- Tests that capture the owner's real sound. Tests use synthetic tones only; only the owner runs a real-sound probe.

## Constraints

- Ferry stays MIT. Only permissive dependencies; each added to `THIRD_PARTY_NOTICES.md` (with the full licence text
  where the licence requires reproducing it in binary distributions) and checked with `dotnet list package
  --vulnerable` (the Security Audit Pass will make that a CI step).
- `Ferry.Screen` stays portable (no Windows APIs). Windows audio code lives in `Ferry.Screen.Windows`.
- Remote screen remains trusted-network only; logs never contain audio data; nothing about sound is written to disk
  except the host switch and the viewer's per-site mute flag.
- Same TLS channel as the picture (no new port, no new firewall rule).

## Approaches considered

| | Codec / audio I/O | Trade-off | |
|---|---|---|---|
| **A** | **Opus via Concentus** (pure C#, BSD-3-style Xiph/Opus licence, stable 2.2.3) + **NAudio.Wasapi** (MIT, stable 3.3.0) for loopback capture and playback | Best quality per bit, 20 ms frames, low delay, built-in loss concealment; one new codec dependency (portable, works later on Android). | **Chosen (owner, agreeing with Gemini)** |
| B | AAC through Windows Media Foundation (already used for H.264) + NAudio | No new codec dependency, but more encoder delay (~2 AAC frames + MF buffering), awkward MF audio plumbing, Windows-only decode. | Rejected |
| C | Raw PCM | Zero codec work, but ~1.5 Mbit/s stereo: as big as the video itself and too heavy over Tailscale from outside. | Rejected |

Licence check done (2026-12-16): Concentus = 3-clause BSD text ("Copyright (c) by various holding parties, including
… Skype Limited, Xiph.Org Foundation, CSIRO, Microsoft Corporation, Jean-Marc Valin, …, Logan Stromberg"); pure
managed C#; depends on System.Memory and System.Numerics.Vectors; the optional native package `Concentus.Native` is NOT
used. NAudio.Wasapi = MIT, depends on NAudio.Core, Windows-only at run time. Versions are pinned exactly.

## Design (what the owner decided, plus my calls marked *call*)

### Audio format

- 48 kHz, stereo, 16-bit PCM into Opus, **20 ms frames** (960 samples), Opus application "audio" (music/video, not
  VoIP), **96 kbit/s** constant-ish bitrate (*call*: enough for music/YouTube, small next to the video).
- The loopback mix format (usually 48 kHz float, sometimes 44.1 kHz or more than 2 channels) is converted on the host:
  float → 16-bit, downmix to stereo, resample to 48 kHz with NAudio's managed resampler (*call*).
- Silence: WASAPI loopback delivers nothing while nothing plays. The host sends **no packets** during silence; the
  viewer treats a gap as silence, not as an error (*call*).

### Protocol (same TLS channel, opt-in like Paused)

- Viewer advertises `Hello.Features` += `"audio"`. Protocol `Version` stays 1.
- The host sends sound only if: the viewer advertised `"audio"` **and** the host switch is on **and** the session is
  allowed and streaming **and** the picture is not paused.
- New messages (types appended after `Paused`):
  - `AudioState(bool On, string Codec = "opus", int SampleRate = 48000, int Channels = 2, int FrameMs = 20)` — sent
    when sound starts (also mid-session when the host turns the switch on) and `On=false` when it stops (switch off).
  - `Audio(long Pts)` + **binary payload** (one Opus packet). Pts is on the **same wire timeline as the video frames**
    (owner: "audio Pts must go through the same _ptsBase mapping as video wire pts, including after SetScope/resync").
- **Session clock** (*call*, from the builder check): today wire pts = the video source's own clock (ms since *that
  source's* `Start`, stamped at encoder input) + `_ptsBase`, and on a monitor switch `_ptsBase = _lastPts + 1`, which
  loses the restart time. The server gets one session clock (a `Stopwatch` started when streaming starts). On every
  video source `Start` the server sets `_ptsBase = session ms at that Start` (still kept monotonic with
  `Max(_lastPts + 1, …)`); audio pts = session ms at the capture of the packet's first sample. Both therefore stay on one
  timeline across scope changes. Test: audio and video pts stay within one frame of each other across a monitor switch.
- **Order** (from the builder check): a new viewer's `ConnectAsync` rejects anything but Waiting/AuthResult/VideoConfig/
  Bye until the first `VideoConfig`, so `AudioState`/`Audio` are only ever sent **after the first `VideoConfig`**.
- **Host test switch**: like `SendPaused`, the server options get `SendAudio` so tests can play a pre-sound host.
- Codec limits, checked **before allocating**: `Audio` payload ≤ **4 KiB** (an Opus packet is at most 1275 bytes per
  frame); payloads are allowed only on `Frame` and `Audio`; an `Audio` before an `AudioState(On=true)` is ignored;
  unknown codec in `AudioState` → viewer stays silent (no error).
- The codec keeps reading unknown JSON fields as before; the plan adds an explicit setting + test so this can't silently
  change (it is what makes `Features` safe).
- Old host + new viewer: never sends AudioState → picture only. New host + old viewer: no `"audio"` feature → never
  gets audio messages (it would throw on an unknown type, which is why this gate is mandatory and tested).

### Host side

- `IAudioSource` (portable interface in `Ferry.Screen`): `Start()`, `NextAsync(ct) → AudioPacket?` (encoded), `Stop()`.
  Windows implementation in `Ferry.Screen.Windows`: NAudio WASAPI **loopback on the default render device** →
  convert → Concentus encoder.
- **Default device changes** (headphones plugged, output switched): listen for endpoint notifications and restart the
  loopback on the new default device; the viewer just hears a short gap. Owner: **log "sound device changed" only — no
  AudioState resend** (the codec config is unchanged) and **pts continuity kept** (session clock, no reset). If no
  output device exists, sound is quietly unavailable (logged once), the picture continues.
- **Silence behaviour of WASAPI loopback** differs by driver/Windows build (zero-filled buffers vs no callbacks at all);
  the source treats both as silence (no packets). Owner: confirm on this host with the owner-only
  `ScreenHarness --sound` probe (counts and levels only, nothing saved).
- **One writer per session** (new — today `Send()` writes straight to the SslStream and is safe only because the loop
  is the sole writer): all writes, including the `Bye` from cleanup, go through a single writer with two lanes; the
  **audio lane is always drained first**, then video. A large keyframe already being written can't be interrupted
  (*limitation*, measured in the plan's soak: on the LAN a 300 KB keyframe is ~25 ms; over slow links it can cause a
  short underrun, which the viewer conceals).
- **What stops sound** (*call*, from the builder check): the wire "Paused" also fires on encoder hiccups (a null frame
  after the first one), so sound does **not** follow every Paused. Sound stops — capture stopped, not just sending — on
  the real **lock / secure-desktop / sign-in** signal (the same checks the capture uses: SessionLock / input desktop),
  exposed by the screen source as "screen unavailable", and restarts when the screen is back. Sound also never starts
  before the first video frame has been sent. A session that ends sends no more audio.
- Switch toggled mid-session: on → start source, send `AudioState(On=true)`; off → stop source immediately, send
  `AudioState(On=false)`. Approval dialog and notice reflect the current state ("with sound").
- Logs: "sound on for X" / "sound off" / "sound device changed" / "sound unavailable: <reason>" — never sample data.

### Viewer side

- **Separate reader** (*call*, from the builder check): today `ScreenClient.FramesAsync` is the only reader and runs at
  the speed of H.264 decoding, which would make audio wait behind video and cancel the host's audio-first writer. The
  client gets one network reader that routes audio straight to the jitter buffer and video into the existing frame
  path; **acks stay "after decode"** so the host's flow control and AdaptiveRate behave exactly as today.
- `JitterBuffer` (portable, in `Ferry.Screen`): orders packets by pts, **target 60 ms, max 100 ms** of queued audio.
  - Late packet (its pts already played) → dropped.
  - Overflow (more than 100 ms queued, e.g. after a stall or clock drift) → drop oldest down to target.
  - Underrun → Opus loss concealment for up to 3 frames, then silence until packets arrive again.
  - **Resync on a gap** (owner): after silence the next packet's pts can jump far ahead (e.g. 30 s). The buffer
    re-anchors on that packet and starts playing within the buffer window — no waiting for the old timeline, no freeze,
    no mass drop. Test: 30 s silence then sound → playback restarts within ~100 ms of arrival.
- Decoder: Concentus (portable). Playback: NAudio WASAPI shared mode on the viewer's default output device, pulling
  20 ms blocks from the jitter buffer.
- **A/V sync — owner decision: sync wins (option A).** Video is shown as soon as it is decoded (unchanged). The viewer
  keeps a host-pts → local-time map from the video it shows; audio for pts *p* plays when video with pts *p* is (or
  would be) on screen:
  - audio delay = **measured video lag + jitter margin 60–100 ms, clamped 0…400 ms**;
  - video lag comes from what the viewer already measures (frame arrival/decode vs pts);
  - beyond 400 ms the delay does **not** pile up: sound runs slightly ahead of a very late picture and the offset is
    logged (rate-limited); sound never waits more than 400 ms;
  - while video isn't advancing (frames dropped / not decoded) sound is clamped to the current video pts, so it does
    not run far ahead — but still never held more than the 400 ms cap;
  - the buffer resets / re-anchors on: scope switch, picture paused → back, long silence gap, resync.
  - Offset convention (*call*): offset = how far the sound is **behind** the picture; normal operation keeps it within
    **−45 ms (ahead) … +125 ms (behind)**.
  - Viewer status line shows a small readout for debugging (*call* for wording: "sound 80 ms behind" / "sound 20 ms
    ahead", only while sound is playing).
  - Tests: video lag 0 → audio delay 60–100 ms; lag 200 ms → delay ≈ 200 ms + margin; lag 800 ms → clamped to 400 ms;
    offset stays in −45…+125 ms in normal operation; dropped frames don't let sound run ahead of the current video pts.
- **Mute**: a button in the viewer header (speaker icon + "Mute"/"Unmute"); muting stops playback output (packets are
  still received and discarded, so unmuting is instant). Remembered per saved site (`Site.ScreenMuted`, default false).
  The header shows a small "sound" indicator only when the host is sending sound.
- Paused (host locked): the existing overlay shows; sound is silent because the host stops sending.

### UI text

- Remote screen page (host): toggle **Share sound (what this PC plays)** with the hint "Viewers hear this PC's
  speakers/headphones output. Never the microphone." Default off.
- Approval dialog: "LAPTOP wants to view your screen **with sound**" when the switch is on.
- Corner notice: "LAPTOP is viewing your screen · with sound".
- Viewer header: 🔊 / 🔇 button with tooltip "Mute sound" / "Unmute sound".

## Testing (what the plan must cover; all synthetic, loopback only)

1. Switch **off** → the host sends no `AudioState`/`Audio`, even to an `"audio"` viewer (also: the source is never
   started).
2. **v1 viewer** (no `"audio"` feature) with the switch on → receives only frames/paused, never audio messages.
3. **Old host** (never sends audio) + new viewer → streams picture, no sound, no error.
4. **Mute** → no samples reach the output; unmute → output resumes; mute state saved per site and restored.
5. **Jitter buffer**: reordering, late packet dropped, overflow trims to target, underrun → concealment then silence,
   clock drift (host faster/slower by 1 %) stays bounded.
6. **Pause during lock**: when the picture pauses, audio stops (source stopped) and resumes with picture back; a
   session that ends while paused sends no further audio.
7. **Toggle mid-session**: on → AudioState(on) then packets; off → AudioState(off), source stopped, no more packets.
8. Codec limits: oversized audio payload rejected before allocation; payload on a non-payload message rejected; audio
   before AudioState ignored; unknown codec stays silent.
9. Writer priority: with a large frame queued, an audio packet queued after it is written before the next video frame.
10. A/V offset measured end-to-end with timestamped synthetic tone + frames: audio not ahead, ≤ ~100 ms behind.
11. Device change handling via a fake endpoint notifier (no real device needed): logged, no AudioState resend, pts
    continues.
12. Pts across a monitor switch: audio and video stay on one timeline (within one frame).
13. Jitter buffer resync: 30 s of silence, then sound → playback restarts within ~100 ms, no freeze, no mass drop.
14. Order: no AudioState/Audio before the first VideoConfig; sound doesn't start while the host is locked at connect.
15. A capture/encoder hiccup (null frame, wire Paused) does not stop sound; a real lock does.

Owner-only real-hardware checks (README checklist): YouTube clip lip-sync, an MT5 alert sound, plugging headphones
mid-session, Win+L with sound playing. A `ScreenHarness --sound <seconds>` probe reports levels and packet counts only
(no audio is saved), run by the owner only.

## Left to the builder (plan)

- Exact class names and file split; how the writer lanes are implemented (channel per lane is fine).
- Whether the per-site mute lives in `Site` or a viewer-settings file (prefer `Site.ScreenMuted`, same as
  `ScreenFingerprint`).
- Opus encoder complexity setting (pick one that keeps encode < 2 ms per 20 ms frame on the 1080 Ti PC's CPU).
- Exact package versions to pin (Concentus 2.2.3 or 2.2.2 if 2.2.3 shows any issue in the vulnerable scan or a
  quick smoke test; NAudio.Wasapi/Core 3.3.0), and confirming the restored Concentus package contains no native
  binaries.
- `THIRD_PARTY_NOTICES.md`: change "all under the MIT License" (no longer true) and add the Concentus/Opus BSD text;
  make sure the notices file ships next to the published `Ferry.exe`.
