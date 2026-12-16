# Remote Screen v1 (view-only) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Ferry Windows viewer watches another Ferry PC's screen over the trusted network, only after the host user allows it.

**Architecture:** A platform-neutral `Ferry.Screen` library (protocol, auth, server, client) sits on top of Ferry.Core (NetworkTrust, UserStore, certificate, LoginThrottle). A Windows-only `Ferry.Screen.Windows` library does capture (DXGI Desktop Duplication) and H.264 (Media Foundation) behind interfaces, so the server and client are tested with fakes and the Android viewer can reuse the client later. Ferry.App gets a host page, an approval dialog and a viewer window.

**Tech Stack:** .NET 10, Avalonia 12.2, DXGI Desktop Duplication + D3D11 video processor, Media Foundation H.264 MFTs, SslStream, ECDSA P-256. **New dependency (owner-approved, pinned 3.9.0):** Vortice.Direct3D11, Vortice.DXGI and Vortice.MediaFoundation (MIT, thin COM bindings). Without them the plan needs about 600 lines of hand-written COM interop for IMFTransform, IMFSample, IMFMediaType, IDXGIOutputDuplication and related interfaces.

**Spec:** `docs/proposals/2026-12-16-remote-screen-brief.md` (host-authorised model; owner defaults: Windows viewer first, port 2122).

## Global Constraints

- Own code only, MIT. No RustDesk, moonlight-common-c or chiaki code. Only OS APIs plus the named MIT wrappers.
- **Nothing is captured or encoded before the host allows the session.** Capture is released on Stop, Deny, revoke, disconnect or idle.
- Mode **Off** by default: port 2122 is not listening.
- Only Local, Tailscale or HomeLan connections are accepted, decided by `NetworkTrust.Classify` before TLS. This ignores `AcceptFrom`: screen sharing is never available from Anywhere.
- TLS 1.2/1.3 with the FTP server's certificate (`CertificateProvider`). The viewer pins the fingerprint in the site's `PinnedFingerprint`. A first contact goes through `ICertificateTrust`. A mismatch throws `FingerprintMismatchException` and is never trusted automatically.
- Auth uses one of three methods:
  - a Ferry server user password (`UserStore.Authenticate`);
  - a 6-digit share code, single use, valid for 5 minutes;
  - a paired device key: an ECDSA P-256 signature over nonce ‖ host certificate fingerprint.
  Failures count in a `LoginThrottle`.
- Approval dialog offers **Allow once / Always allow this device / Deny**. With no answer after 30 s it counts as Deny.
- Modes:
  - **Off.**
  - **Ask every time:** the dialog appears for everyone, paired devices included.
  - **Only my allowed devices:** paired devices connect without a dialog; everyone else still gets one.
- One viewer at a time; others get Busy, and that is logged. A connection with no reads or acks for 10 s is dropped.
- Limits are checked before any allocation: 64 KB per message header and control message, 8 MB per frame. A protocol version mismatch is rejected.
- Logs carry device name, IP and session id, never passwords, codes, keys or frame data.
- Stream: at most 1920 px on the long edge, 15–20 fps, 2–4 Mbit/s adaptive, an IDR every 2 s and on request.
- Tests bind to loopback, and **no test captures the real desktop**. Real capture is only verified by the owner with the harness (Task 5).
- UI: minimal pages in the current style. Style C restyles them later. No other existing view changes.

## Owner approval conditions (2026-12-16, binding)

1. **Vortice:** pin the stable **3.9.0** (no 4.x beta). List it in `THIRD_PARTY_NOTICES.md`, and run `dotnet list package --vulnerable --include-transitive` after adding it (Tasks 5 and 6).
2. **DXGI:** enumerate the adapter that owns each output (hybrid-GPU laptops). Treat `DXGI_ERROR_SESSION_DISCONNECTED` like `DXGI_ERROR_ACCESS_LOST`, as capture lost (Task 5).
3. **`Ferry.Screen` has no Vortice or Avalonia references.** It uses portable .NET `ECDsa` P-256 and `RandomNumberGenerator`, with a fresh 32-byte random nonce for every challenge (Tasks 1–4).
4. **Share code:** burned after **3** wrong attempts, on top of the 5-minute expiry and the IP throttle (Task 2/3).
5. **DeviceName** from `Hello` is capped at 64 characters, with control and format characters stripped and whitespace trimmed (falls back to "Unknown device"), before it reaches the popup, the allowed-devices list or the log. Duplicate names are allowed; the id is the key (Task 2/3).
6. **`Site.ScreenPort`** defaults to 2122 when missing from an old sites.json (Task 8, backward-compatible load test).
7. **Channel binding:** one helper produces the host fingerprint string (`CertificateProvider.Fingerprint`, the same canonical format as `PinnedFingerprint`). Both the host check and the client signature use it, and a test covers it (Task 2/4).
8. **`ScreenHarness --capture`** needs the explicit flag and prints a warning. Tests and CI never call it (Task 5).

## Review Focus

1. **The host user is away when the dialog appears.** After 30 s it auto-denies and capture is never started (Task 3 test).
2. **The viewer's Wi-Fi drops mid-stream.** Capture is released and the host page clears the session within 10 s (Task 3 test).
3. **A device is revoked during its own active session.** The stream ends immediately (Task 3 test).
4. **Monitor unplugged, resolution changed, Win+L, or a UAC secure desktop appears mid-stream.** Desktop Duplication reports access lost. The capture recreates itself or reports "screen unavailable"; there is no crash and no frozen session (Task 5 test with a fake duplication that throws access-lost).
5. **A slow link (Tailscale over mobile data).** Frames are dropped rather than queued, so latency stays bounded and the bitrate steps down (Task 4 `AdaptiveRate` and backlog tests).

---

### Task 1: Ferry.Screen project and protocol

**Files:**
- Create `src/Ferry.Screen/Ferry.Screen.csproj` (net10.0, references Ferry.Core).
- Create `src/Ferry.Screen/Protocol/ScreenMessage.cs` and `ScreenCodec.cs`.
- Create `tests/Ferry.Screen.Tests/` (net10.0-windows, xunit.v3 like the other test projects).
- Add both projects to `Ferry.sln`.

**Interfaces (produces):**
- `const int ScreenProtocol.Version = 1`
- Message records:
  - `Hello(int Version, string DeviceName, byte[] DevicePublicKey)`
  - `AuthChallenge(byte[] Nonce, string[] Methods)`
  - `AuthResponse(string Method /* "key"|"password"|"code" */, string? User, string? Secret, byte[]? Signature)`
  - `AuthResult(bool Ok, string? Reason)`
  - `Waiting()` (the host is deciding)
  - `VideoConfig(string Codec, int Width, int Height, int Fps, int MaxBitrate)`
  - `Frame(long PtsMs, bool Key, ReadOnlyMemory<byte> Data)`
  - `RequestKeyframe()`
  - `Ack(long PtsMs)`
  - `Bye(string Reason)`
- `ScreenCodec.WriteAsync(Stream, ScreenMessage, CancellationToken)` and `ScreenCodec.ReadAsync(Stream, CancellationToken) -> ScreenMessage`.
- Wire format: `u8 type | u32 headerLen | header (UTF-8 JSON) | u32 payloadLen | payload`. Only `Frame` has a payload.
- `ScreenProtocolException : IOException` for oversize, bad type, bad JSON or version mismatch.

- [ ] Tests `ScreenCodecTests`:
  - Every message round-trips.
  - `headerLen` 64 KB+1 throws before allocating (a stream that reports more than 64 KB but supplies 10 bytes throws `ScreenProtocolException`, not `OutOfMemoryException` and not a hang).
  - A `Frame` payload of 8 MB+1 throws.
  - A truncated stream throws `EndOfStreamException` quickly.
  - An unknown type throws.
- [ ] RED → implement → GREEN → `dotnet test Ferry.sln` → commit `feat(screen): protocol and limits`.

### Task 2: Share codes, device keys, allowed devices

**Files:**
- Create `src/Ferry.Screen/Auth/ShareCodes.cs`, `DeviceIdentity.cs`, `AllowedDevices.cs`.
- Tests: `ShareCodeTests`, `DeviceIdentityTests`, `AllowedDevicesTests`.

**Interfaces (produces):**
- `ShareCodes(TimeProvider? time = null)`:
  - `string Issue()` returns 6 digits from `RandomNumberGenerator`. Issuing a new code replaces the old one.
  - `bool TryUse(string code)` succeeds once, within 5 minutes, using a fixed-time compare.
  - `DateTimeOffset? ExpiresAt`.
- `DeviceIdentity.LoadOrCreate(ISecretStore store)`:
  - Holds an ECDSA P-256 private key under the secret key `screen-device-key`, stored as PKCS#8 base64.
  - `byte[] PublicKey` (SPKI) and `byte[] Sign(byte[] nonce, string hostFingerprint)`.
  - `static bool Verify(byte[] spki, byte[] nonce, string hostFingerprint, byte[] signature)`.
- `AllowedDevices(string jsonPath)` with records `AllowedDevice(string Id, string Name, string PublicKeySpki, DateTime AddedUtc)`:
  - `Find(byte[] spki)`
  - `Add(string name, byte[] spki)`
  - `Rename(string id, string name)`
  - `Revoke(string id)`
  - `event Action<AllowedDevice>? Revoked`
  - The file is `%AppData%\Ferry\screen-devices.json`. It holds public keys only, so it is not secret.

- [ ] Tests:
  - A code is used once, then refused.
  - After `time.Advance(5 min + 1 s)` a code is refused.
  - Issuing a new code invalidates the old one.
  - A signature fails to verify for a different nonce or a different host fingerprint (channel binding).
  - The identity survives a reload from the store.
  - Revoke raises `Revoked` and `Find` then returns null.
  - Rename persists.
- [ ] RED → GREEN → suite → commit `feat(screen): share codes, device keys, allowed devices`.

### Task 3: ScreenServer (host) with approval gate

**Files:**
- Create `src/Ferry.Screen/Host/ScreenServer.cs`, `ScreenServerOptions.cs`, `IScreenSource.cs`, `IScreenApprover.cs`.
- Test: `ScreenServerTests` with `FakeScreenSource` and `FakeApprover`.

**Interfaces:**
- Consumes `NetworkTrust`, `UserStore`, `LoginThrottle`, `X509Certificate2`, and the Task 1–2 types.
- Produces:
  - `enum ScreenMode { Off, AskEveryTime, OnlyAllowedDevices }`
  - `ScreenServerOptions { int Port = 2122; IPAddress BindAddress = Any; ScreenMode Mode = Off; NetworkTrust Trust; TimeSpan ApprovalTimeout = 30 s; TimeSpan IdleTimeout = 10 s; ScreenScope Scope = AllMonitors }`
  - `record ScreenScope(int? MonitorIndex)`, where null means all monitors.
  - `interface IScreenSource { VideoConfig Start(ScreenScope scope, int maxBitrate); ValueTask<EncodedFrame?> NextAsync(CancellationToken ct); void RequestKeyframe(); void SetBitrate(int bps); void Stop(); }` with `record EncodedFrame(long PtsMs, bool Key, ReadOnlyMemory<byte> Data)`.
  - `Func<IScreenSource>` factory, so a new source is made per session.
  - `enum Approval { AllowOnce, AlwaysAllow, Deny }`
  - `interface IScreenApprover { Task<Approval> AskAsync(string deviceName, IPAddress ip, CancellationToken ct); }`
  - `ScreenServer`:
    - `StartAsync`, `StopAsync`, `ApplyMode(ScreenMode)` (Off stops listening).
    - `SessionInfo? Active` with `(Guid Id, string Device, IPAddress Ip, DateTime SinceUtc)`.
    - `StopSharing()`, `event Action? ActiveChanged`, `event Action<string>? Activity`.
  - Handles `AllowedDevices.Revoked` by ending that device's session.
  - `SetScope(ScreenScope)`: during a session it stops the source, starts it with the new scope, sends a new `VideoConfig`, and the next frame is a keyframe.

**Flow:**
1. Accept, then check trust: untrusted connections are closed with no bytes sent, and logged.
2. TLS (server certificate).
3. `Hello`: a version mismatch gets `Bye`.
4. Busy check: if a session is active, send `Bye("busy")` and log it.
5. `AuthChallenge(nonce)`. Key auth applies if the device is in AllowedDevices; otherwise password or code. Throttle per IP.
6. Approval: paired device in OnlyAllowedDevices mode skips it; otherwise send `Waiting()` and call `AskAsync` with the timeout.
7. AlwaysAllow calls `AllowedDevices.Add(deviceName, hello key)`.
8. Only now call `source.Start`, then `VideoConfig`, then the frame loop.

- [ ] Tests (fake source records Start/Stop; real TLS on loopback; `NetworkTrust` with fake adapters as in `NetworkTrustTests`):
  1. Mode Off: the port refuses the connection.
  2. Untrusted peer: closed before TLS, Activity says "Refused", and `Start` is never called.
  3. Wrong password, used code and expired code are each refused; 5 failures block the IP.
  4. Deny, and also an approval timeout (30 s, made short in the test), each give `AuthResult(false)` with Start never called (Review Focus 1).
  5. AllowOnce streams frames, and a later connection from the same key is asked again.
  6. AlwaysAllow stores the key; in OnlyAllowedDevices mode the next connection does not call the approver; in AskEveryTime mode it does.
  7. A second viewer gets busy while the first is active.
  8. The client socket is killed mid-stream: Stop is called, `Active` becomes null within IdleTimeout + 1 s, and the log has no frame data (Review Focus 2).
  9. Revoking the device during its stream stops it immediately (Review Focus 3).
  10. `StopSharing` ends the stream with `Bye("stopped by host")`.
  11. A client that sends plain (non-TLS) bytes is closed without a session.
  12. `SetScope` mid-session gives a new `VideoConfig` and the next frame is key.
- [ ] RED → GREEN → suite → commit `feat(screen): host server with approval gate`.

### Task 4: ScreenClient (viewer) and flow control

**Files:**
- Create `src/Ferry.Screen/Viewer/ScreenClient.cs` and `src/Ferry.Screen/Host/AdaptiveRate.cs`.
- Tests: `ScreenClientTests` (end to end against `ScreenServer` + fake source), `AdaptiveRateTests`.

**Interfaces (produces):**
- `ScreenClient(string host, int port, string? pinnedFingerprint, ICertificateTrust trust, DeviceIdentity identity, string deviceName)`
  - `Task<VideoConfig> ConnectAsync(ScreenCredentials creds, IProgress<string> status, CancellationToken ct)` with `record ScreenCredentials(string? User, string? Password, string? Code)`. It tries key auth first; status reports "Waiting for the host to allow…".
  - `IAsyncEnumerable<EncodedFrame> FramesAsync(CancellationToken ct)`, which acks every frame.
  - `RequestKeyframe()`, `string? AcceptedFingerprint`, `DisposeAsync` (sends `Bye`).
- `AdaptiveRate(int min = 1_000_000, int max = 4_000_000)` with `int OnSample(TimeSpan ackLag, bool dropped)`:
  - Step down 25% when lag exceeds 500 ms or a frame was dropped.
  - Step up 10% after 5 s of lag under 150 ms.
  - Always clamped to [min, max].
- Server rule: at most 2 un-acked frames in flight. While over that, new frames are dropped (not queued), the next sent frame is a keyframe, and `AdaptiveRate` adjusts the source.

- [ ] Tests:
  - An unknown certificate calls `trust`; declining throws `AuthenticationException`.
  - A pinned fingerprint mismatch throws `FingerprintMismatchException` with no auth bytes sent.
  - The first connect with a code, choosing AlwaysAllow, means the second connect with no credentials succeeds through the key.
  - Frames arrive in order.
  - A slow reader (the test never reads frames) makes the server drop frames and its memory stays flat: frames sent ≤ acked + 2 (Review Focus 5).
  - AdaptiveRate stepping and clamping.
- [ ] RED → GREEN → suite → commit `feat(screen): viewer client, acks and adaptive bitrate`.

### Task 5: Windows capture (DXGI Desktop Duplication)

**Files:**
- Create `src/Ferry.Screen.Windows/Ferry.Screen.Windows.csproj` (net10.0-windows; Vortice.Direct3D11 and Vortice.DXGI).
- Create `Capture/DesktopDuplicationCapture.cs`, `Capture/IDuplication.cs` (seam over the DXGI output duplication), `Capture/FrameComposer.cs`, `Capture/CursorBlender.cs`, `Capture/Nv12.cs`.
- Create `tools/ScreenHarness/` (console app).
- Tests: `FrameComposerTests`, `CursorBlenderTests`, `Nv12Tests`, `DesktopDuplicationCaptureTests` (fake `IDuplication`).

**Interfaces (produces):**
- `DesktopDuplicationCapture(ScreenScope scope, int maxLongEdge = 1920)` with:
  - `CapturedFrame? Next(TimeSpan timeout)`, giving BGRA on the CPU at the scaled size, cursor blended in;
  - `event Action<string>? Unavailable`;
  - `Dispose`.
- All monitors: each output is duplicated and copied into one composed texture laid out by desktop coordinates, then scaled on the GPU with the D3D11 video processor and read back through a staging texture.
- `Nv12.FromBgra(ReadOnlySpan<byte> bgra, int w, int h, Span<byte> nv12)`, BT.709 limited range.

**Rules:**
- `DXGI_ERROR_ACCESS_LOST` (mode change, Win+L, UAC): dispose and recreate the duplication, retrying up to 5 times with a 1 s backoff. Meanwhile `Next` returns null and `Unavailable("screen locked or changing")` fires once.
- `WAIT_TIMEOUT`: reuse the last frame.

- [ ] Tests, all synthetic and never the real desktop:
  - The composer places a 2-monitor layout (one of them at negative X) correctly.
  - Scaling keeps the aspect ratio with a long edge ≤ 1920.
  - The cursor blends at the hotspot with alpha, and is clipped at the edges.
  - NV12 of pure red, green, blue and white is within ±2 of the BT.709 reference.
  - A fake duplication that throws access-lost twice then recovers: `Unavailable` fires once and frames resume, with no exception (Review Focus 4).
- [ ] Harness: `ScreenHarness --pattern` encodes a test pattern only, so I can run it. `ScreenHarness --capture 10s out.h264` captures the real screen; **the owner runs it on the rig**, and I don't run it.
- [ ] RED → GREEN → suite → commit `feat(screen-win): desktop duplication capture`.

### Task 6: Media Foundation H.264 encoder and decoder

**Files:**
- Create `src/Ferry.Screen.Windows/Codec/MfH264Encoder.cs`, `MfH264Decoder.cs` and `WindowsScreenSource.cs` (an `IScreenSource` that chains capture → NV12 → encoder on a dedicated thread at the target fps).
- Add Vortice.MediaFoundation.
- Tests: `MfCodecTests`.

**Interfaces (produces):**
- `MfH264Encoder(int w, int h, int fps, int bitrate)`:
  - `EncodedFrame? Encode(ReadOnlySpan<byte> nv12, long ptsMs)`, `ForceKeyframe()`, `SetBitrate(int)`, `bool IsHardware`.
  - Prefers the hardware MFT (async event model, `MF_TRANSFORM_ASYNC_UNLOCK`); falls back to the Microsoft software MFT.
  - Settings: low latency mode, CBR, GOP = fps × 2, no B-frames.
- `MfH264Decoder()` with `DecodedFrame? Decode(EncodedFrame f)` returning BGRA, w and h. It handles format changes (resolution switch on scope change).

- [ ] Tests (run on any Windows with Media Foundation; synthetic frames):
  - Encode 60 frames of a moving pattern, decode them, and get PSNR ≥ 30 dB.
  - The first frame and frame 40 (at 20 fps) are key; `ForceKeyframe` makes the next frame key.
  - Lowering `SetBitrate` reduces the bytes per frame.
  - A resolution change mid-stream is decoded.
  - If no hardware MFT exists, the encoder falls back to software and says so.
- [ ] RED → GREEN → suite → commit `feat(screen-win): Media Foundation H.264 encode/decode`.

### Task 7: Host UI: Remote screen page, approval dialog, tray

**Files:**
- Create `src/Ferry.App/ViewModels/RemoteScreenViewModel.cs`, `src/Ferry.App/Views/RemoteScreenPage.axaml`, `src/Ferry.App/Views/ApproveScreenDialog.axaml`.
- Modify:
  - `MainViewModel.Pages` (a new "Remote screen" item);
  - `AppSettings` (`Screen { Mode = Off, Port = 2122, MonitorIndex = null }`);
  - `AppServices`, `App.axaml.cs` (tray item "Stop screen sharing", visible only while a session is active);
  - `Program.cs` (`App.CreateScreenSource = () => new WindowsScreenSource(...)`).
- Tests: `RemoteScreenViewModelTests`, plus a headless page test.

**Behaviour:**
- Mode picker Off / Ask every time / Only my allowed devices. Switching to Off stops the listener and any session.
- Port number with the FTP port shown next to it.
- Share monitor picker: All monitors / Monitor N.
- "New share code" shows the code big, with a 5:00 countdown.
- Allowed devices list with Rename and Revoke.
- Active session card (device, IP, since) with **Stop sharing**.
- The approval dialog shows the window first (like `DialogService`), offers Allow once / Always allow this device / Deny, and counts down 30 s.

- [ ] Tests:
  - Mode persists, and Off ends the session.
  - Revoke removes the device and ends its session.
  - The share code is never written to settings or the log.
  - The dialog result maps to `Approval`; a timeout gives Deny.
  - The tray item is visible only while a session is active.
- [ ] RED → GREEN → suite → commit `feat(app): remote screen host page and approval`.

### Task 8: Viewer UI

**Files:**
- Create `src/Ferry.App/ViewModels/ScreenViewerViewModel.cs` and `src/Ferry.App/Views/ScreenViewerWindow.axaml`.
- Modify `SitesViewModel` and its page: a **View screen** button per site, which uses the site host and port 2122 or the site's `ScreenPort`.
- Add `ScreenPort` (default 2122) to `Site`. `App` gets `CreateDecoder`.
- Tests: `ScreenViewerViewModelTests` with a fake client and fake decoder.

**Behaviour:**
- Connect status: Connecting → Waiting for host → Streaming. A Deny shows "The host declined."
- A credentials prompt (user/password or share code) appears only when key auth is refused.
- Frames go into a `WriteableBitmap` with aspect fit.
- Status line shows fps, Mbit/s and latency.
- Buttons: Disconnect and Refresh (requests a keyframe).
- The pin is saved to the site through `SiteStore` on first accept.

- [ ] Tests:
  - The state flow for Allow, Deny and host Stop.
  - A fingerprint mismatch shows the error and never sends credentials.
  - A pin is saved after the user accepts.
  - Closing the window disposes the client (Bye sent).
- [ ] RED → GREEN → suite → commit `feat(app): screen viewer window`.

### Task 9: Soak, docs, publish

- [ ] Loopback soak test (fake source at 20 fps, real TLS, 5 min, behind `FERRY_SOAK=1`): no growth in handles or managed memory above 20 MB.
- [ ] README: a "Remote screen" section covering modes, the share code, allowed devices, revoke, the trusted-networks-only rule, and that there is no control yet. Add a manual checklist for the owner on the rig: harness capture, 4090 → laptop view, Win+L, unplugging a monitor, Deny, timeout, revoke mid-stream, Tailscale from outside.
- [ ] Release build with 0 warnings; publish the single-file exe and SHA-256 → commit `docs: remote screen`.

v2 (input control) gets its own plan after v1 has been used on the rig.
