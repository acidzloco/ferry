# Phone screen host — Phase 1 (view only) — design (v0.14)

Status: draft, approved by owner ("go fasa 1") · 2026-12-22 · scope: PC views the phone's screen over the LAN, view only

## Goal

A PC running Ferry (existing viewer) sees the phone's screen. No sound, no input control in Phase 1. Phase 2
(control) needs an AccessibilityService and is NOT part of this design.

## Privacy promise change (deliberate, owner-approved)

Today the phone never captures its screen and the manifest test forbids
`FOREGROUND_SERVICE_MEDIA_PROJECTION`. A screen host needs:

- `android.permission.FOREGROUND_SERVICE_MEDIA_PROJECTION` in the manifest; the foreground service gets
  `foregroundServiceType="dataSync|mediaProjection"`.
- Android's **MediaProjection consent dialog** on every start ("Start recording or casting?") — the owner accepts it on
  the phone; it cannot be skipped or remembered.
- The service type `mediaProjection` runs only while "Share this phone's screen" is on; the persistent notification
  says so; Stop ends the VirtualDisplay, the encoder and the server at once.
- ManifestTests: the forbidden list keeps RECORD_AUDIO and CAMERA; `FOREGROUND_SERVICE_MEDIA_PROJECTION` moves to the
  allowlist with a comment; the "never asks for screen capture" test becomes "asks for screen capture only through the
  system prompt, only while the owner starts sharing". README / SECURITY.md / AUDIT.md privacy wording updated the same
  way.

## What is reused (no wire changes)

`Ferry.Screen.Host.ScreenServer` — the same server the PC runs: TLS, pinned certificate, `AllowedDevices` device-key
sign-in, `ShareCodes`, approval request (`IScreenApprover`), login throttle, `IScreenSource`, handshake v1. The PC's
existing viewer (`ScreenClient` / `ScreenViewerViewModel`) is the client; its trust dialog pins the phone's screen
certificate on first accept (same as any host).

Phone side supplies:

| Piece | Phase 1 |
|---|---|
| `IScreenSource` | `AndroidScreenSource` (Ferry.Android): MediaProjection → `VirtualDisplay` on a `MediaCodec` H.264 surface encoder → frames as `EncodedFrame` (pts ms, key flag from the codec buffer). `RequestKeyframe` → `PARAMETER_KEY_REQUEST_SYNC_FRAME`, `SetBitrate` → `PARAMETER_KEY_VIDEO_BITRATE`, `Stop` releases codec + display + projection. |
| audio | Phase 2 (done 2026-12-22): `AndroidAudioSource` (Ferry.Android) — AudioPlaybackCapture (USAGE_MEDIA/GAME/UNKNOWN, own uid excluded; never the microphone) on the same MediaProjection → 20 ms stereo frames → Opus (`Ferry.Screen.Sound`), silent frames skipped. `IPlatform.AudioSourceFactory()` returns null unless the owner granted RECORD_AUDIO at capture start; ScreenServer's existing audio path does the rest. |
| input | none (`inputFactory: null`, `guard: null`) |
| monitors | none (`monitors: null` → single implicit "Phone screen") |
| accounts | the phone-host account: `UserStore` at `AppPaths.Users` with the same user + password hash; the plaintext password stays in the Keystore secret store (`PhoneHost.PasswordSecretKey`). Starting screen sharing requires the phone host account to exist (it is the same "ferry" user). |
| allowed devices | `AllowedDevices` at `AppPaths` (`screen-devices.json` on the phone); "Always allow" in the approval sheet adds the PC's P-256 device key |
| share codes | `ShareCodes` (in memory; a 6-digit guest code can be set from the PC approval sheet flow if needed later — Phase 1 leaves it unused) |
| certificate | `CertificateProvider.LoadOrCreate(AppPaths.Certificate)` — the same player the FTP host uses; PC pins `CertificateProvider.Fingerprint` as the site's ScreenFingerprint |
| approver | `IScreenApprover` implemented over `MobileDialogService` sheet: "PC name (ip) wants to view your screen — Allow once / Always allow / Deny", 30 s auto-deny |
| port | 2122 (same as the PC); announced in mDNS TXT `screen=2122` while running (0 when off) |

## Phone flow

1. Settings → "Share this phone's screen" → **Start** → `IPlatform` asks the system for MediaProjection consent
   (Activity result; Android 14+: start the foreground service with type `mediaProjection` first, then
   `getMediaProjection(resultCode, data)`).
2. `PhoneScreenHost.StartAsync(context)` builds `ScreenServer` with the pieces above, starts it, sets
   `PhoneHost`'s advertisement `screen=2122` (the phone keeps hosting FTP only if the FTP host is also on), shows the
   persistent notification "Ferry · sharing your screen".
3. A viewer connects → TLS → sign-in (user/password or device key) → approval sheet on the phone → stream.
4. **Stop** (button, notification, screen turned off, app killed) → server stops, projection + encoder released,
   announcement withdraws `screen=0`, notification goes; state is NOT remembered across launches (always off by
   default).

## PC side

- mDNS: the phone's TXT now carries `screen=2122`; the "Found on your network" Add prefills `ScreenPort` (already) and
  the site kind PC/Other so the **View screen** button appears.
- Capability table note: a phone that shares its screen is viewable like a PC; `SiteKinds.HasScreen` stays
  `PC or Other` — a phone site added from discovery with a screen port uses kind Other (or PC), owner may set it.
- Viewer behaves like any host: pin certificate, sign in (Ferry user + password or approved device key), see the phone
  in portrait/landscape as captured.

## Out of scope (Phase 2+)

Input control (AccessibilityService), away-from-home via Tailscale
(works the same if reachable), multi-display, quality presets (bitrate fixed 4 Mbps default, 30 fps, max 1080p side).

## Lifecycle limits

- Android 15: `mediaProjection` foreground service has no 6 h dataSync cap; the system may still stop it (screen off,
  user revokes) → `StoppedBySystem` stops the host cleanly.
- Rotation/resolution change: `AndroidScreenSource` restarts the codec + VirtualDisplay at the new size (new keyframe);
  Phase 1 does not rotate mid-stream more than the encoder restart.
- Battery: 30 fps H.264 hardware encode; the notification tells the owner sharing is on.

## Tests

- Mobile: `PhoneScreenHostTests` — with a fake `IScreenSource` and a fake capture consent: start → server listens →
  a `ScreenClient` (Ferry.Screen viewer, fake decoder, pinned cert from the test) logs in with the phone user →
  approval sheet allow → receives VideoConfig + a frame; deny → closed with 403; stop → port closed and announcement
  withdrawn; no account → error text; consent cancelled → nothing starts.
- ManifestTests updated (mediaProjection permission allowlisted + service type list).
- Android head: `AndroidScreenSource` unit-testable seams (consent result + codec factory injected) where possible;
  the real MediaProjection/MediaCodec path is checked on the Honor (PTP-N49) by hand: start sharing → PC View screen →
  stream visible → rotate → stop → notification gone.
- Capability/README/AUDIT/SECURITY wording as above.

## Work items

1. Ferry.Mobile: `PhoneScreenHost` (state, Start/Stop, approval sheet approver, AllowedDevices/ShareCodes/UserStore
   wiring, `IMobileScreenCapture` seam on `IPlatform`), settings card, mDNS `screen` port through
   `PhoneHost.Advertisement`/`LanDiscovery.Announce`.
2. Ferry.Android: MediaProjection consent (Activity result) + foreground service type `mediaProjection` +
   `AndroidScreenSource` (MediaCodec surface H.264) + `IPlatform.RequestScreenCaptureAsync()`.
3. Manifest + ManifestTests + docs (README/SECURITY/AUDIT privacy wording, USER-GUIDE phone section).
4. Rebuild APK; live test with the PC viewer.
