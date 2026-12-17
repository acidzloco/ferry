# Remote screen sound Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The viewer hears what the host PC plays (host switch, off by default), in sync with the picture, with Mute.

**Architecture:** New opt-in `AudioState`/`Audio` messages on the existing TLS channel (feature `"audio"`). Host: WASAPI
loopback → 48 kHz stereo → Opus (Concentus) → a two-lane session writer that sends audio before video; both streams
stamped from one session clock. Viewer: a dedicated network reader routes audio to `ScreenAudio` (Opus decode +
`AvSync` + `JitterBuffer`) which an `IAudioOutput` (NAudio WASAPI) pulls from; video keeps today's decode path and
"ack after decode".

**Tech Stack:** .NET 10, Concentus 2.2.3 (Ferry.Screen, portable), NAudio.Wasapi 3.3.0 + NAudio.Core 3.3.0
(Ferry.Screen.Windows only), Avalonia 12 / CommunityToolkit.Mvvm, xunit (Screen) / xunit.v3 (App).

**Spec:** `docs/superpowers/specs/2026-12-16-remote-screen-sound-design.md`

## Global Constraints

- Branch `feat/remote-sound` from `main` (v0.6.0). No push. Merge/tag only on the owner's go.
- **No microphone, ever**: only the render-endpoint loopback is opened. No audio written to disk; logs never carry
  sample data.
- Host switch label **"Share sound (what this PC plays)"**, hint **"Viewers hear this PC's speakers/headphones output.
  Never the microphone."**, default **off**, saved in settings.
- Format: 48 000 Hz, 2 channels, 16-bit into Opus, 20 ms frames (960 samples/channel), application "audio",
  96 000 bit/s.
- Protocol `Version` stays 1; feature string `"audio"`; `Audio` payload ≤ 4096 bytes checked before allocation; audio
  messages only after the first `VideoConfig`; only to viewers that advertised `"audio"`.
- A/V: audio delay = measured video lag + jitter margin 60–100 ms, clamped 0…400 ms; never wait more than 400 ms;
  offset (+ = sound behind) kept within −45…+125 ms in normal operation.
- Sound stops (capture stopped) on real lock / secure desktop / sign-in, not on encoder hiccups; never before the first
  video frame was sent.
- Device change: log `sound device changed`, no `AudioState` resend, pts continuous.
- **Owner (plan review): every ms-sensitive test uses an injected `TimeProvider` (`FakeTimeProvider` from
  Microsoft.Extensions.TimeProvider.Testing 11.1.0, already in the test projects) — no `Thread.Sleep`, no wall-clock
  waits for timing assertions.** This covers AvSync, JitterBuffer, offset, the session clock (Tasks 3/5: `ScreenServer`
  takes an optional `TimeProvider` for its session clock; fake sources advance the fake clock instead of sleeping),
  and the Task 10 end-to-end sync test (driven by the fake clock, not 10 s of real time).
- Version goes to **0.7.0** in Task 10 (`Directory.Build.props`, `VersionTests`, screenshots re-rendered).
- Tests use synthetic tones/fakes only; the real-sound probe (`ScreenHarness --sound`) is run by the owner only.
- `TreatWarningsAsErrors` is on: use the NAudio 3.3.0 types that are **not** `[Obsolete]` (check at build; if
  `WasapiLoopbackCapture`/`WasapiOut` are obsolete, use `WasapiRecorder`/`WasapiPlayer`).
- Copy (exact): approval dialog "… wants to view your screen **with sound**." when sound would be sent; notice/tray
  "{device} is viewing your screen · with sound" while sound is being sent; viewer readout "sound {n} ms behind" /
  "sound {n} ms ahead"; mute tooltips "Mute sound" / "Unmute sound".

## Review Focus

1. Host has no output device, or it disappears mid-session → picture continues, sound quietly stops, logged once
   (test in Task 8).
2. Viewer PC has no output device → picture streams, status shows "no sound device", no exception (test in Task 9).
3. Viewer window closed while sound plays → output disposed, reader ends, no exception or lingering thread (Task 9).
4. Host turns the switch on while an old (no `"audio"`) viewer watches → nothing sent and the notice does **not** say
   "with sound" (Task 5).
5. A burst of queued audio after a network stall → host lane drops oldest audio (bounded), viewer trims to target; no
   growing delay (Tasks 3 and 7).

---

### Task 1: Protocol messages and Opus/PCM building blocks

**Files:**
- Modify: `src/Ferry.Screen/Protocol/ScreenMessage.cs`, `src/Ferry.Screen/Protocol/ScreenCodec.cs`,
  `src/Ferry.Screen/Ferry.Screen.csproj` (Concentus 2.2.3, exact pin)
- Create: `src/Ferry.Screen/Audio/AudioFormat.cs`, `src/Ferry.Screen/Audio/OpusFrameCodec.cs`
- Test: `tests/Ferry.Screen.Tests/ScreenCodecTests.cs`, `tests/Ferry.Screen.Tests/OpusFrameCodecTests.cs`

**Interfaces:**
- Produces:
  - `MessageType` gains `AudioState, Audio` appended after `Paused` (values 12, 13).
  - `public sealed record AudioState(bool On, string Codec = "opus", int SampleRate = 48000, int Channels = 2, int FrameMs = 20) : ScreenMessage`
  - `public sealed record Audio(long PtsMs, [property: JsonIgnore] ReadOnlyMemory<byte> Data) : ScreenMessage`
  - `ScreenProtocol.FeatureAudio = "audio"`, `ScreenProtocol.MaxAudioBytes = 4096`
  - `public static class AudioFormat { SampleRate = 48000; Channels = 2; FrameMs = 20; FrameSamples = 960; Bitrate = 96_000; MaxPacket = 1275 }`
  - `public sealed class OpusFrameEncoder { int Encode(ReadOnlySpan<short> stereo960, Span<byte> packet); }`
  - `public sealed class OpusFrameDecoder { int Decode(ReadOnlySpan<byte> packet, Span<short> stereo960); int Conceal(Span<short> stereo960); }` (returns samples per channel)

- [ ] **Step 1: Write the failing tests**
  - `Audio_round_trips_with_its_payload` (pts 1234, 300 random bytes).
  - `Audio_payload_over_4_KiB_is_refused_before_allocating` — header claims 4097 → `ScreenProtocolException("Audio packet too large.")`, and the stream position shows the payload was not read.
  - `Payload_on_a_non_payload_message_is_refused` (AudioState with payloadLen 1).
  - `AudioState_round_trips` (On=false, defaults).
  - `Unknown_json_fields_are_skipped` — a `Hello` with an extra `"x":1` field decodes; the codec's `JsonSerializerOptions` sets `UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip` explicitly.
  - `Opus_round_trip_keeps_a_tone` — 1 kHz sine at −12 dBFS, 50 frames encode→decode; after the first 5 frames the decoded RMS is within ±1.5 dB of the input and every packet ≤ 1275 bytes.
  - `Conceal_gives_a_full_frame` — returns 960.
- [ ] **Step 2: Run** `dotnet test tests/Ferry.Screen.Tests --filter "FullyQualifiedName~ScreenCodecTests|FullyQualifiedName~OpusFrameCodecTests"` — Expected: compile errors / FAIL.
- [ ] **Step 3: Implement.** Codec: payload allowed for `Frame` (≤ MaxFrameBytes) and `Audio` (≤ MaxAudioBytes), both checked before the payload buffer is rented/allocated. Opus via Concentus `OpusCodecFactory`, application Audio, bitrate 96 000, complexity 5 (*call*; the plan's soak checks encode time).
- [ ] **Step 4: Run** the same filter — Expected: PASS; then `dotnet test tests/Ferry.Screen.Tests` — all PASS.
- [ ] **Step 5: Commit** `feat(screen): audio protocol messages and Opus frame codec`.

### Task 2: Session writer with an audio-first lane

**Files:**
- Create: `src/Ferry.Screen/Host/SessionWriter.cs`
- Modify: `src/Ferry.Screen/Host/ScreenServer.cs` (`Send`, `CleanupAsync` Bye go through the writer)
- Test: `tests/Ferry.Screen.Tests/SessionWriterTests.cs`

**Interfaces:**
- Produces: `internal sealed class SessionWriter(Stream stream) : IAsyncDisposable`
  - `Task SendAsync(ScreenMessage m)` — control/video lane, FIFO, completes when written.
  - `void QueueAudio(ScreenMessage m)` — `AudioState` or `Audio`; lane bound 25 messages (500 ms); when full the oldest `Audio` is dropped (an `AudioState` is never dropped).
  - `int DroppedAudio { get; }`
  - `Task CompleteAsync(TimeSpan timeout)` — writes what is queued, then stops.
  - One pump task does all writes; before each control/video message it drains the audio lane.

- [ ] **Step 1: Write the failing tests**
  - `Audio_queued_behind_a_big_frame_goes_out_before_the_next_frame` — stream that records message order and blocks the first write until released: send Frame A (big), queue Audio, send Frame B; order is A, Audio, B.
  - `Audio_state_and_packets_keep_their_order`.
  - `A_full_audio_lane_drops_the_oldest_packet_not_the_state` — 30 Audio + 1 AudioState while blocked → 25 written after release, AudioState among them, `DroppedAudio` = 6.
  - `Bye_from_cleanup_goes_through_the_writer` — existing server Off→Bye behaviour: run `ScreenServerTests` unchanged.
- [ ] **Step 2: Run** `dotnet test tests/Ferry.Screen.Tests --filter FullyQualifiedName~SessionWriterTests` — Expected: FAIL (type missing).
- [ ] **Step 3: Implement** `SessionWriter` (two `Channel<ScreenMessage>`s) and switch `ScreenServer.Session.Send` and the cleanup `Bye` to it.
- [ ] **Step 4: Run** `dotnet test tests/Ferry.Screen.Tests` — Expected: all PASS (existing server tests prove nothing regressed).
- [ ] **Step 5: Commit** `refactor(screen): one writer per session with an audio-first lane`.

### Task 3: Session clock for wire pts

**Files:**
- Modify: `src/Ferry.Screen/Host/ScreenServer.cs:478,550` (`_ptsBase` / `Admit`)
- Test: `tests/Ferry.Screen.Tests/ScreenServerTests.cs`

**Interfaces:**
- Produces: inside `Session`: `long SessionMs` (ms since the first `VideoConfig` was sent, `Stopwatch`); on every video source `Start` (first and after `SetScope`) `_ptsBase = SessionMs` at that moment; `Admit` keeps `Max(_lastPts + 1, frame.PtsMs + _ptsBase)`. Task 5 stamps audio with `SessionMs` mapping.

- [ ] **Step 1: Write the failing test** `Wire_pts_after_a_monitor_switch_keeps_real_time` — `FakeTimeProvider` session clock; fake source whose second `Start` advances the fake clock by 300 ms and stamps `PtsMs` from its own Start; after `SetScope`, the first new frame's wire pts − last old frame's wire pts ≥ 280 ms (today: ~1).
- [ ] **Step 2: Run** `dotnet test tests/Ferry.Screen.Tests --filter FullyQualifiedName~Wire_pts_after_a_monitor_switch` — Expected: FAIL (difference ≈ 1–40 ms).
- [ ] **Step 3: Implement** the session clock.
- [ ] **Step 4: Run** `dotnet test tests/Ferry.Screen.Tests` — Expected: all PASS.
- [ ] **Step 5: Commit** `fix(screen): wire pts follow one session clock across monitor switches`.

### Task 4: Audio source contract and lock signal

**Files:**
- Modify: `src/Ferry.Screen/Host/ScreenTypes.cs`, `src/Ferry.Screen.Windows/Codec/WindowsScreenSource.cs`
- Modify fakes: `tests/Ferry.Screen.Tests/TestUtil/ScreenFakes.cs` (add `FakeAudioSource`, `FakeScreenSource.ScreenLocked`)
- Test: `tests/Ferry.Screen.Tests/CaptureTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record EncodedAudio(long PtsMs, ReadOnlyMemory<byte> Data);` — PtsMs = ms since this source's `Start` at the packet's first sample.
  - `public interface IAudioSource { void Start(); ValueTask<EncodedAudio> NextAsync(CancellationToken ct); void Stop(); event Action<string>? DeviceChanged; event Action<string>? Unavailable; }` — `NextAsync` simply waits during silence; `Stop` is final (a new one comes from the factory).
  - `IScreenSource` gains default member `bool ScreenLocked => false;` — `WindowsScreenSource` returns `!SecureScreenCheck.UserDesktopShowing()` (its own cached check instance).
  - `ScreenServerOptions`: `public bool ShareSound { get; set; }` (default false, read live each loop), `public bool SendAudio { get; set; } = true` (false only to model a pre-sound host in tests).
  - `IScreenApprover.AskAsync(string deviceName, IPAddress ip, bool withSound, CancellationToken ct)`.
  - `ScreenServer` constructor: new optional last parameter `Func<IAudioSource>? audioFactory = null`; new `public bool ActiveHasSound { get; }` (raises `ActiveChanged` when it changes).

- [ ] **Step 1: Write the failing test** `Windows_source_reports_lock_from_the_secure_screen_check` (inject the check `Func<bool>` like `DesktopDuplicationCapture` does).
- [ ] **Step 2: Run** it — Expected: compile FAIL.
- [ ] **Step 3: Implement** the contract changes; update all `IScreenApprover` implementations/fakes to the new signature (passing `withSound: false` until Task 5).
- [ ] **Step 4: Run** `dotnet test` (whole solution) — Expected: all PASS.
- [ ] **Step 5: Commit** `feat(screen): audio source contract, lock signal, sound options`.

### Task 5: Host sends sound

**Files:**
- Modify: `src/Ferry.Screen/Host/ScreenServer.cs`
- Test: `tests/Ferry.Screen.Tests/ScreenServerAudioTests.cs`

**Interfaces:**
- Consumes: Tasks 1–4.
- Produces: `Session.WantsAudio = options.SendAudio && hello.Features contains "audio"`. Each loop iteration evaluates
  `canSound = WantsAudio && options.ShareSound && audioFactory != null && !_source.ScreenLocked && !ended`.
  **Start** only when `canSound` and the last loop iteration actually sent a frame (owner: after a pause, sound waits
  for the first frame sent again — not just `ScreenLocked`); **stop** when `!canSound` (a null-frame hiccup alone does
  not stop it).
  On false→true: create + `Start()` a source, `_audioBase = SessionMs`, `QueueAudio(new AudioState(true))`, start a pump
  (`Audio(packet.PtsMs + _audioBase, data)` → `QueueAudio`), log `Remote screen: sound on for {name}`. On true→false:
  `Stop()`, `QueueAudio(new AudioState(false))` unless the session is ending, log `Remote screen: sound off for {name}`.
  `DeviceChanged` → log `Remote screen: sound device changed` only. `Unavailable(reason)` → log **once per session**
  `Remote screen: sound unavailable: {reason}` (no device → reason `no output device`), sound stays off for this session, picture continues.

- [ ] **Step 1: Write the failing tests** (loopback server + `ScreenClient` or raw codec reader as in `ScreenServerTests`)
  - `Switch_off_sends_no_sound_and_never_starts_the_source` — audio viewer, ShareSound=false, 40 frames → no AudioState/Audio; `FakeAudioSource.Started == 0`.
  - `Viewer_without_the_audio_feature_gets_no_sound` — ShareSound=true, Features=["paused"] → none; `ActiveHasSound == false`.
  - `Sound_starts_after_the_first_frame_with_state_then_packets` — order: VideoConfig, Frame, …, AudioState(true), Audio…; no audio message before the first Frame.
  - `Locked_at_connect_sends_no_sound_until_unlocked` — `ScreenLocked = true` from start → no AudioState; unlock → AudioState(true).
  - `Lock_stops_the_capture_and_unlock_restarts_it` — Started/Stopped counters and AudioState(false)/(true).
  - `After_a_pause_sound_waits_for_the_first_new_frame` — locked → unlocked but source still returns null → no
    AudioState(true) until a frame has been sent again.
  - `No_output_device_is_logged_once` — Unavailable raised 3 times → one `sound unavailable: no output device` line.
  - `An_encoder_hiccup_does_not_stop_sound` — fake video returns null for 3 frames while not locked → still one source, no AudioState(false).
  - `Toggle_mid_session` — on → AudioState(true) + packets; off → AudioState(false), source stopped, no more Audio.
  - `Audio_and_video_share_one_timeline_across_a_monitor_switch` — fake video and audio stamp from their own Start; after `SetScope` (300 ms restart) audio wire pts and video wire pts produced at the same moment differ ≤ 40 ms.
  - `Device_change_is_logged_without_a_new_state` — raise DeviceChanged → log line, no extra AudioState, pts keep increasing.
  - `No_output_device_keeps_the_picture` — fake raises Unavailable("no output device") at Start → frames continue, no AudioState.
  - `Old_viewer_never_sees_with_sound` — approver receives `withSound == false` for a viewer without `"audio"`; `true` for one with it when ShareSound is on.
- [ ] **Step 2: Run** `dotnet test tests/Ferry.Screen.Tests --filter FullyQualifiedName~ScreenServerAudioTests` — Expected: FAIL.
- [ ] **Step 3: Implement** in `ScreenServer.Session`.
- [ ] **Step 4: Run** `dotnet test tests/Ferry.Screen.Tests` — Expected: all PASS.
- [ ] **Step 5: Commit** `feat(screen): host shares sound when switched on`.

### Task 6: Viewer reader split and audio events

**Files:**
- Modify: `src/Ferry.Screen/Viewer/IScreenConnection.cs`, `src/Ferry.Screen/Viewer/ScreenClient.cs`
- Modify fakes: `tests/Ferry.App.Tests/ScreenViewerViewModelTests.cs` (`FakeConnection`)
- Test: `tests/Ferry.Screen.Tests/ScreenClientTests.cs`

**Interfaces:**
- Produces:
  - `IScreenConnection`: `event Action<AudioState>? AudioStateChanged; event Action<Audio>? AudioReceived;` — raised on the network reader thread, immediately on arrival.
  - `ScreenClient` constructor gains last parameter `bool wantAudio = false`; Hello features = `["paused"]` + `"audio"` when wantAudio.
  - After `ConnectAsync`, one reader task reads all messages: audio → events; `Frame`/`VideoConfig`/`Paused`/`Bye` → an ordered `Channel` that `FramesAsync` consumes (ConfigChanged/PausedChanged still raised in order from `FramesAsync`); acks still sent when the consumer takes the next frame.

- [ ] **Step 1: Write the failing tests**
  - `Audio_arrives_while_the_consumer_is_still_decoding` — consumer holds frame 1 on a gate (never asks for frame 2); host sends 5 Audio right after; all 5 `AudioReceived` fire while the gate is still closed (ordering, no timing threshold; awaited with a 5 s safety timeout only).
  - `Frames_are_still_acked_only_after_the_consumer_takes_them` — host sees no Ack for frame 1 until the consumer asks for frame 2.
  - `New_viewer_with_an_old_host_streams_without_sound` (server `SendAudio = false`) — frames flow, no audio events.
  - `Hello_advertises_audio_only_when_asked`.
- [ ] **Step 2: Run** `dotnet test tests/Ferry.Screen.Tests --filter FullyQualifiedName~ScreenClientTests` — Expected: FAIL.
- [ ] **Step 3: Implement** the reader split.
- [ ] **Step 4: Run** `dotnet test` (whole solution) — Expected: all PASS.
- [ ] **Step 5: Commit** `feat(viewer): network reader separate from decoding; audio events`.

### Task 7: A/V sync and jitter buffer

**Files:**
- Create: `src/Ferry.Screen/Viewer/AvSync.cs`, `src/Ferry.Screen/Viewer/JitterBuffer.cs`, `src/Ferry.Screen/Viewer/ScreenAudio.cs`, `src/Ferry.Screen/Viewer/IAudioOutput.cs`
- Test: `tests/Ferry.Screen.Tests/AvSyncTests.cs`, `tests/Ferry.Screen.Tests/JitterBufferTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class AvSync` — constants `MarginMinMs = 60, MarginMaxMs = 100, MaxDelayMs = 400`.
    - `void VideoShown(long pts, long localMs)`; `void Reset()`; `void Underrun()` (margin +20, max 100); margin decays −10 per 10 s without underrun, min 60.
    - `long DelayFor(long audioPts, long arrivalMs)` — the algorithm below.
    - `int OffsetMs { get; }` — `delay − effectiveLag` of the last call (+ = sound behind).
  - `public sealed class JitterBuffer` — holds decoded 20 ms frames with play times. `void Add(long pts, short[] pcm, long playAtMs)`; `int Read(Span<short> stereo, long nowMs, Func<short[]?>? conceal)`; `int QueuedMs { get; }`; `void Clear()`.
  - `public interface IAudioOutput : IDisposable { void Start(Func<Span<short>, int> read); bool Muted { get; set; } int LatencyMs { get; } }` (48 kHz stereo 16-bit; muted = output silence but keep calling `read`).
  - `public sealed class AudioUnavailableException(string reason) : Exception(reason)` (same file) — thrown by an output's `Start` when the PC has no sound device.
  - `public sealed class ScreenAudio(TimeProvider time)` — `OnState(AudioState)`, `OnAudio(Audio, long arrivalMs)`, `OnVideoShown(long pts, long localMs)`, `Reset()`, `int Read(Span<short> stereo)`, `bool Playing`, `int OffsetMs`.

  `AvSync.DelayFor` algorithm (decides values the tests pin):
  ```
  netMin       = min over (arrival − pts) of audio and video since Reset
  videoLag     = max(0, (lastShown.local − lastShown.pts) − netMin)          // how late the picture is
  stallLag     = max(0, (arrival − netMin) − lastShown.pts − 40)             // picture not advancing
  effective    = max(videoLag, stallLag)
  delay        = clamp(effective + margin, 0, 400)                          // > 400: log offset, rate-limited
  playAt       = arrival + delay   (anchored for a continuous run; re-anchor on Reset, pts gap > 200 ms,
                                    |new − anchored delay| > 40 ms, or overflow)
  ```
  JitterBuffer: late frame (playAt + 20 < now) dropped; queued > delay + 100 ms → drop oldest to target; empty when a frame is due → conceal up to 3 frames, then silence.

- [ ] **Step 1: Write the failing tests**
  - `Video_lag_0_gives_60_to_100_ms_delay`, `Video_lag_200_gives_about_260_ms`, `Video_lag_800_is_capped_at_400`.
  - `Offset_stays_in_lip_sync_range_in_normal_operation` — 10 s simulation, video lag varying 0–150 ms, network jitter ±15 ms → every `OffsetMs` in −45…+125.
  - `Dropped_video_frames_do_not_let_sound_run_ahead` — video stops advancing for 300 ms → delay grows with the stall (≤ 400).
  - `Long_silence_then_sound_restarts_within_the_buffer_window` — 30 s pts gap → first new frame plays ≤ 100 ms after arrival; no frames dropped.
  - `Reset_reanchors` (scope switch / paused→back).
  - `Reordered_packets_play_in_pts_order`, `Late_packet_is_dropped`, `Overflow_trims_to_target`, `Underrun_conceals_three_frames_then_silence`.
  - `Clock_drift_one_percent_stays_bounded` — host 1 % faster for 60 s → queued ≤ 200 ms.
- [ ] **Step 2: Run** `dotnet test tests/Ferry.Screen.Tests --filter "FullyQualifiedName~AvSyncTests|FullyQualifiedName~JitterBufferTests"` — Expected: FAIL.
- [ ] **Step 3: Implement** with an injected clock (no `Thread.Sleep` in tests).
- [ ] **Step 4: Run** the same filter, then `dotnet test tests/Ferry.Screen.Tests` — Expected: all PASS.
- [ ] **Step 5: Commit** `feat(viewer): A/V sync and jitter buffer`.

### Task 8: Windows capture and playback (NAudio)

**Files:**
- Modify: `src/Ferry.Screen.Windows/Ferry.Screen.Windows.csproj` (NAudio.Wasapi 3.3.0, NAudio.Core 3.3.0, exact pins)
- Create: `src/Ferry.Screen.Windows/Audio/PcmConverter.cs`, `src/Ferry.Screen.Windows/Audio/WasapiLoopbackSource.cs`, `src/Ferry.Screen.Windows/Audio/WasapiAudioOutput.cs`
- Modify: `tools/ScreenHarness/Program.cs` (`--sound <seconds>`)
- Test: `tests/Ferry.Screen.Tests/WindowsAudioTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class PcmConverter(int inRate, int inChannels)` — `void Push(ReadOnlySpan<float> interleaved)`; `bool TryTakeFrame(Span<short> stereo960)`; downmix >2 ch to stereo (front L/R + 0.5×centre), mono duplicated, resample with NAudio `WdlResampler`, float→short with clipping.
  - `public sealed class WasapiLoopbackSource : IAudioSource` — default render endpoint only (`MMDeviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)`); constructor `(Func<ILoopbackCapture>? captureFactory = null, IEndpointNotifier? notifier = null, TimeProvider? time = null)` so tests inject fakes; zero-filled buffers and missing callbacks are both silence (no packets); default-device change → restart capture on the new default, raise `DeviceChanged`, pts keep the same clock.
  - `public sealed class WasapiAudioOutput : IAudioOutput` — shared mode on the default render device; throws `AudioUnavailableException` from `Start` when there is none.
  - Harness `--sound <seconds>`: per second prints callbacks, zero-buffers, packets, peak dBFS. Nothing saved.

- [ ] **Step 1: Write the failing tests** (fakes only, no real device)
  - `Converter_44100_5_1_float_gives_48k_stereo_frames` — 1 s of 44.1 kHz 6-ch tone → 50 frames (±1), tone RMS within ±1 dB on L/R.
  - `Zero_buffers_send_nothing` and `Missing_callbacks_send_nothing`.
  - `Default_device_change_restarts_capture_and_keeps_pts` — fake notifier fires; `DeviceChanged` raised once; next packet pts > previous.
  - `No_render_device_raises_unavailable_once`.
  - `Source_never_opens_a_capture_endpoint` — the factory is asked only for loopback on a render endpoint (fake records `DataFlow`).
- [ ] **Step 2: Run** `dotnet test tests/Ferry.Screen.Tests --filter FullyQualifiedName~WindowsAudioTests` — Expected: FAIL.
- [ ] **Step 3: Implement** (thin NAudio adapters behind `ILoopbackCapture` / `IEndpointNotifier`).
- [ ] **Step 4: Run** `dotnet test tests/Ferry.Screen.Tests` and `dotnet build -c Release` — Expected: PASS, 0 warnings.
- [ ] **Step 5: Commit** `feat(screen-win): WASAPI loopback source, playback, harness --sound`.

### Task 9: App — switch, notices, viewer mute and readout

**Files:**
- Modify: `src/Ferry.App/Services/AppSettings.cs` (`ScreenSettings.ShareSound`), `src/Ferry.App/ViewModels/RemoteScreenViewModel.cs`, `src/Ferry.App/Views/RemoteScreenPage.axaml`
- Modify: `src/Ferry.App/ViewModels/ApprovalPromptViewModel.cs`, `src/Ferry.App/Views/Dialogs/ApproveScreenDialog.axaml`, `src/Ferry.App/Services/DialogService.cs`, `src/Ferry.App/Views/SharingBannerWindow.axaml`, `src/Ferry.App/Views/SharingIndicator.cs`
- Modify: `src/Ferry.Core/Sites/Site.cs` (`public bool ScreenMuted { get; init; }`), `src/Ferry.App/ViewModels/ScreenViewerViewModel.cs`, `src/Ferry.App/Views/ScreenViewerWindow.axaml`, `src/Ferry.App/AppServices.cs`, `src/Ferry.App/App.axaml.cs`, `src/Ferry.Desktop/Program.cs`
- Test: `tests/Ferry.App.Tests/RemoteScreenViewModelTests.cs`, `ScreenViewerViewModelTests.cs`, `SitesViewModelTests.cs`, `PagesTests.cs`

**Interfaces:**
- Consumes: Tasks 4–8.
- Produces:
  - `RemoteScreenViewModel.ShareSound` (saved; sets `ScreenServerOptions.ShareSound` live); `SessionText` = "{device} is viewing your screen" + " · with sound" while `server.ActiveHasSound`.
  - `ApprovalPromptViewModel(string device, string ip, bool withSound, int seconds = 30)`; `Question` ends "wants to view your screen with sound." when withSound.
  - `ScreenViewerTarget` gains `bool Muted`; `ScreenViewerViewModel` constructor gains `Action<bool>? saveMuted = null, Func<IAudioOutput>? createAudio = null`; properties `IsMuted`, `HasSound`, `SoundText`; `ToggleMuteCommand`.
  - `App.CreateAudioSource : Func<IAudioSource>?`, `App.CreateAudioOutput : Func<IAudioOutput>?` set by Desktop `Program`.

- [ ] **Step 1: Write the failing tests**
  - `Share_sound_is_off_by_default_and_saved` and `Turning_share_sound_on_reaches_the_running_server`.
  - `Approval_says_with_sound_only_when_sound_would_be_sent`.
  - `Notice_says_with_sound_while_sound_is_sent` (and not for an old viewer).
  - `Mute_silences_output_but_keeps_reading` — fake output: after mute, written samples are zero and `read` still called; unmute → non-zero again.
  - `Mute_is_remembered_per_site` — toggle → `saveMuted(true)`; a target with `Muted = true` starts muted; a new site starts unmuted.
  - `Sound_readout_shows_offset_while_playing` — status contains "sound 60 ms behind" with a fake audio stream; hidden when no sound.
  - `Viewer_without_a_sound_device_still_streams` — `createAudio` throws `AudioUnavailableException` → picture streams, status contains "no sound device".
  - `Closing_the_viewer_disposes_the_output` — fake output `Disposed == true`, no exception.
  - `Remote_screen_page_fits_900x560_with_the_sound_switch` (existing `Page_fits_900x560` theory covers "screen").
- [ ] **Step 2: Run** `dotnet test tests/Ferry.App.Tests --filter "FullyQualifiedName~Sound|FullyQualifiedName~Mute|FullyQualifiedName~Approval|FullyQualifiedName~Notice"` — Expected: FAIL.
- [ ] **Step 3: Implement**; viewer `ReceiveAsync` calls `ScreenAudio.OnVideoShown(pts, localMs)` when a decoded picture is delivered, `Reset()` on ConfigChanged and on paused→back. Header: speaker button left of Refresh.
- [ ] **Step 4: Run** `dotnet test` (whole solution) — Expected: all PASS.
- [ ] **Step 5: Commit** `feat(app): share-sound switch, with-sound notices, viewer mute and A/V readout`.

### Task 10: End-to-end check, notices, docs

**Files:**
- Modify: `Directory.Build.props` (0.7.0), `docs/screenshots/*.png`, `THIRD_PARTY_NOTICES.md`, `src/Ferry.Desktop/Ferry.Desktop.csproj` (ship `THIRD_PARTY_NOTICES.md` next to the exe), `README.md` (sound section + owner checklist)
- Test: `tests/Ferry.Screen.Tests/SoakTests.cs`, `tests/Ferry.App.Tests/VersionTests.cs` (notices shipped)

- [ ] **Step 1: Write the failing tests**
  - `Sound_and_picture_stay_in_sync_end_to_end` — loopback server+client, fake video source stamping frames and a fake audio source making a click every 500 ms aligned with a "flash" frame; over 10 s with 0–150 ms injected video delay, measured offset at the viewer stays in −45…+125 ms.
  - Encode speed: not a unit test (CPU time can't come from a fake clock, and a wall-clock threshold is the flaky
    kind the owner ruled out). `ScreenHarness --sound` also prints mean Opus encode time per 20 ms frame; target
    < 2 ms, read by the owner on this PC.
  - `Version_is_0_7_0` (VersionTests: `AppVersionText` = "Ferry 0.7.0").
  - `Notices_ship_with_the_exe` — published/build output folder of Ferry.Desktop contains `THIRD_PARTY_NOTICES.md` that includes "Concentus" and the BSD clause "Redistributions in binary form must reproduce".
- [ ] **Step 2: Run** them — Expected: FAIL (notices not shipped / text missing).
- [ ] **Step 3: Implement**: `Directory.Build.props` Version 0.7.0, re-render screenshots (`FERRY_SCREENSHOTS`); notices say "MIT and BSD-3-Clause", list Concentus 2.2.3 (BSD-3-Clause, full text) and NAudio.Wasapi/NAudio.Core 3.3.0 (MIT); README owner checklist (YouTube lip-sync, MT5 alert, headphones mid-session, Win+L with sound, `ScreenHarness --sound 20` silence behaviour).
- [ ] **Step 4: Run** `dotnet test`, `dotnet build -c Release`, `dotnet list package --vulnerable --include-transitive` — Expected: all PASS, 0 warnings, no vulnerable packages.
- [ ] **Step 5: Commit** `docs: sound notices, README checklist; e2e sync test`.
