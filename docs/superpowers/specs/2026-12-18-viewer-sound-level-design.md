# Viewer sound level — design (v0.12.1)

Status: approved 2026-12-19 with range 0–400 % (+12 dB) — owner's range as reported by DeepSeek's 2026-12-18 notes,
confirmed by the owner's go to proceed. Roadmap v0.12 backlog item 3.

## Why

During the v0.12.0 two-PC test the viewer was quiet. The owner had set the host's Windows volume low because an
external amp makes the host loud. Turning the host volume up made the viewer loud too. The viewer has only Mute, so
the viewer cannot fix this without changing the host.

## What the code does today (checked)

- `WasapiLoopbackSource` never reads the endpoint volume: no `AudioEndpointVolume`, no
  `GetMasterVolumeLevelScalar`. It takes the loopback buffers as they come, then `PcmConverter` and Opus.
- So any volume in the stream comes from Windows. Where the loopback tap sits depends on the driver:
  - **Software endpoint volume** (the audio engine applies the volume; common on Realtek, USB and HDMI): the tap is
    after the volume, so the stream follows the host slider. **The owner's Trading PC behaves like this.**
  - **Hardware endpoint volume** (`QueryHardwareSupport` reports `ENDPOINT_HARDWARE_SUPPORT_VOLUME`): the tap is
    before the volume, so the stream stays at full level whatever the host slider says.
- Viewer path: `ScreenAudio.Read` (jitter buffer → 16-bit stereo) is pulled by `IAudioOutput`: `WasapiAudioOutput`
  on Windows, `AudioTrackOutput` + `PcmPump` on Android. Mute is applied in the output and saved per site
  (`Site.ScreenMuted`, `SiteStore.Update(..., muted)`).
- The phone uses the same `ScreenViewerViewModel` and `ScreenAudio` as the PC (`MobileComposition.ViewScreen`). Its
  viewer screen is `Ferry.Mobile/Views/ViewerView.axaml`, which has Mute / Unmute buttons.

## Goals

- A **Sound level** control on the viewer: 0–400 %, default 100 %. 200 % (+6 dB) is not enough for a host whose
  Windows volume is kept low for an external amp, hence up to 400 % (+12 dB).
- Above 100 %, loud peaks are **softly limited** instead of clipping hard.
- At 100 %, the sound is **bit-for-bit** what it is today.
- Desktop viewer and phone viewer, both in 0.12.1.

## Non-goals

- No host change and no protocol change. `Version` stays 1, and 0.11 / 0.12.0 peers work unchanged.
- No host capture gain (dividing by the master volume). Out of this release; see "Later" below.
- No change to Mute behaviour. 0 % is quiet but is not Mute. Mute stays its own button and its own saved value.
- No equaliser, no normaliser/AGC, no per-channel balance.

## Anti-goals (a failure even if it works)

- Any audible change at 100 %.
- Clicks or a pumping "breathing" effect when the slider moves or the limiter works.
- Moving the slider resets A/V sync or the jitter buffer. The level must be a pure sample multiply.
- The level changes the sound an AI/MCP helper can see. Helpers don't get sound today; keep it that way.

## Approaches

1. **Viewer gain in `ScreenAudio.Read` (chosen).** One place, shared by the PC and the phone. It runs after the
   jitter buffer, so sync and timing are untouched. Testable headless with the existing fake clock. Trade-off: it
   cannot add back detail lost at the host. That's fine because the capture is float and the host volume is applied
   in float, so nothing is lost before Opus except loudness. Opus at a lower level does cost some quality, which is
   inaudible at normal host volumes.
2. **Gain in each output** (`WasapiAudioOutput.Pull`, `PcmPump`). Same effect, but written twice, and Android
   AudioTrack's own `setVolume` caps at 1.0 (no boost). Rejected.
3. **Host capture gain (÷ master volume).** It would fix the cause: the viewer would get full level whatever the
   host slider says. But it touches the host, it must skip hardware-volume devices (or it boosts twice), it cannot
   recover a muted or 0 % host, and it changes what every viewer hears. The owner asked not to touch host or protocol
   in this release. Kept for later.

## Design

### Gain and limiter (`Ferry.Screen/Viewer/ScreenAudio.cs`)

- New `public int LevelPercent { get; set; }`, clamped to 0–400, default 100. Lock-free read on the audio thread
  (volatile int).
- In `Read`, after `_buffer.Read(...)`:
  - **100:** return untouched (exact passthrough, no float round-trip).
  - **0–99:** `s * g` with `g = p / 100`, rounded, no limiter needed.
  - **101–400:** `s * g`, then a stateless soft limiter per sample. Below the knee (0.8 of full scale) nothing
    changes. Above it, `y = knee + (1 − knee) · tanh((|x| − knee) / (1 − knee))` with the sign kept, then clamp to
    the int16 range. It is stateless, so there's no attack/release pumping and no extra latency.
- **Smooth level changes:** ramp `g` from the old to the new value over one `Read` call (linear across the buffer),
  so a slider drag doesn't click.
- **Mapping:** linear percent → amplitude (200 % = +6 dB, 400 % = +12 dB). Builder's call: keep it linear; the label shows the
  percent.

### State: saved per site, like Mute

**Chosen: per site, saved.** The reason a viewer is quiet belongs to the host (its Windows volume, its amp, its
driver's tap point). That stays the same between sessions. A per-session level would mean dragging the slider again
on every connect. It also follows the existing Mute pattern, so there's no new concept.

- `Site.ScreenVolume` (`int`, default 100). An old site file without the field loads as 100. `SiteStore` uses
  System.Text.Json with default options, so an older Ferry reading a newer file ignores the field.
- `SiteStore.Update(..., volume: int?)`, next to `muted`.
- `ScreenViewerTarget` gains `Volume = 100`. `SitesViewModel` passes `site.ScreenVolume`.
- `ScreenViewerViewModel`: `[ObservableProperty] int SoundLevel`. On change it sets `audio.LevelPercent`. It's saved
  through a `saveVolume` callback (same shape as `saveMuted`), **debounced ~1 s and flushed on close**, so a drag
  doesn't write the sites file 50 times.
- New `SoundLevelText` → "Sound 150 %" for the tooltip / label.

### UI

- **Desktop** (`ScreenViewerWindow.axaml`): a small slider (~100 px) right of the Mute button, same `HasSound`
  visibility, tooltip "Sound level 150 %". Double-click on the slider resets it to 100 %. Style C tokens as for the
  other toolbar controls.
- **Phone** (`ViewerView.axaml`): a slider next to Mute/Unmute, same visibility. Phone hardware volume keys still
  work on top; the slider is for a quiet host.

```
[ Monitor ▾ ]  [ Allow control ]  [🔊 Mute]  ──●──── 150 %   sound 40 ms behind
```

### Tests (headless, no host/protocol touched)

- `ScreenAudio`: 100 % is bit-exact; 50 % halves (±1 rounding); 0 % gives all zeros; 200 % on quiet input doubles
  exactly below the knee; 400 % on quiet input quadruples below the knee; full-scale input at 400 % never leaves int16 and is monotonic (louder in = louder or
  equal out); the ramp gives no step larger than one ramp step at the buffer start; changing the level doesn't
  touch `OffsetMs` / `QueuedMs`.
- `ScreenViewerViewModel`: the level from the target reaches `ScreenAudio`; a change calls `saveVolume` once after
  the debounce (fake `TimeProvider`) and once on close if still pending; Mute and level stay independent.
- `SiteStore`: round-trips `ScreenVolume`; an old JSON without it loads 100.
- Mobile: a binding smoke test if the existing Mobile tests cover `ViewerView`; otherwise the VM tests cover it.

### Owner check (real hardware, short)

Host volume low (like the amp setup) → viewer at 400 % is louder and a loud song doesn't crackle. 100 % sounds like
0.12.0. The slider survives a reconnect. Phone: same, plus the volume keys still work.

## Later (not in 0.12.1)

- **Host "Send at full level"** (off by default): when the endpoint has software volume
  (`QueryHardwareSupport` without the volume flag), divide the captured float by the master volume scalar before
  Opus. Skip when hardware volume, muted, or below ~1 %. This is the real fix if +12 dB on the viewer isn't enough.
  It needs its own design (it changes every viewer's sound).

## Left to the builder

Exact knee/ramp constants within the rules above; slider styling; where the debounce timer lives; test names.
