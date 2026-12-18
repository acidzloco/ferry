# Ferry for Android — client v0.11.0 (design, approved 2026-12-18)

Owner brief 2026-12-18 (roadmap Phase 4, "Android client first, server later, still ONE app"). Workflow as before:
this doc → owner review → plan → one native session, test-first → one fresh Opus reviewer on the whole branch → owner
go to merge. No push (GitHub push/scrub after Android is merged).

## 1. What it is and why

Ferry on the phone, doing what the phone needs: reach the PCs and the PS5 from the sofa. Four things:

1. **Sites + Browse/transfer** over FTP / FTPS / SFTP with `Ferry.Core`, the same engine as the PC (same pinning, same
   queue, resume, conflict rules). Local files go through `IFileSystem` (Android storage framework, SAF, and an
   optional "All files" mode for sideload). Saved passwords are sealed with an Android Keystore key.
2. **PS5 browse** over FTP, like Browse on the PC: list, download, upload, rename, delete. File transfers only; Push
   (stage-and-push) stays on the PC.
3. **Remote screen viewer** for a Windows host (the 4090), using `Ferry.Screen`'s `ScreenClient` as it is: TLS +
   certificate pin, device key login, share code / password with "Always allow" on the host, mute saved per site.
   The device key lives in the Android Keystore.
4. **Sound** (optional, per the host's switch): Opus decoded with Concentus (already used on the PC), played with
   Android `AudioTrack`. **No microphone, ever.**

Success: the owner can install the APK, add the PC (Ferry server) and the PS5, browse and move files both ways with
resume, and open the 4090's screen with sound, without touching anything on the PC side. An old PC Ferry (0.7–0.10)
must work with the new viewer.

## 2. Goals, non-goals, anti-goals

**Goals:** the four features above; portrait, touch-first, Style C look; all logic that can be tested runs in
`dotnet test` on Windows; Android-only code is thin glue behind interfaces with fakes; a short device checklist for
the owner.

**Non-goals (v0.11.0):**
- Ferry **server on Android** (later: foreground service + battery rules).
- **Push / staging** on the phone; AI helpers on the phone; Overview page; Server page.
- Android as a **screen host** (MediaProjection, AudioPlaybackCapture): not built. AudioPlaybackCapture also needs
  `RECORD_AUDIO`, which this app must never request.
- Devices tab with RustDesk / Moonlight / chiaki-ng launch buttons (roadmap Phase 4 item): left for a later release,
  since the brief doesn't list it.
- Sites sync between PC and phone (add sites by hand on the phone; QR import could come later).
- Input control of the remote PC (view only, as on the PC viewer).
- Play Store release. This is a sideload APK.

**Anti-goals (a failure even if it works):**
- Any change to the **host protocol** or anything a PC must update for the phone to work.
- Passwords, codes, keys, file contents, frame data or audio data in logs (same rule as the PC).
- `RECORD_AUDIO`, `CAMERA` or a MediaProjection service type anywhere in the merged manifest.
- A device key or saved password that can be read back out of the app's files without the Keystore.
- Desktop behaviour changing because of the Android work (the PC suite stays green and untouched in behaviour).

## 3. Constraints (from the brief and the project rules)

- .NET SDK 10.0.405, `net10.0-android` (API 36). Avalonia 12.2.2. TreatWarningsAsErrors stays on.
- Host side unchanged. `ScreenProtocol.Version`, messages and the auth flow stay as they are.
- Concentus managed only (`AttemptToUseNativeLibrary = false`, as the PC does).
- Every timing-sensitive test uses `FakeTimeProvider`. Test servers bind to loopback only.
- Screenshots are rendered off-screen with Avalonia.Headless (`FERRY_SCREENSHOTS`), never captured from a desktop or phone.
- Secrets never in code, JSON or logs. Sites JSON stays secret-free; passwords go to `ISecretStore`.
- Logs never carry passwords, codes, keys, file contents, frame data or audio data.
- Machine-wide installs (workload, SDK packages) are the owner's (section 10).

## 4. Approaches

### UI (owner asked me to pick and justify)

| | What | Trade-off |
|---|---|---|
| **A. Avalonia.Android, new portrait views, reuse Ferry.App's view models and Style C tokens** (my pick) | One new portable project `Ferry.Mobile` (Avalonia, net10.0) with phone views; a thin `Ferry.Android` head | Same XAML, styles, bindings and MVVM as the PC; view models `ConnectionViewModel`, `RemotePaneViewModel`, `QueueViewModel`, `SitesViewModel`, `SiteEditorViewModel`, `ScreenViewerViewModel` reused as they are; views testable headless on Windows with screenshots. Cost: APK carries Avalonia + Skia (~25–35 MB). |
| B. Share the desktop views as they are | Run Ferry.App's pages on the phone | The PC pages are wide two-pane layouts with mouse/keyboard gestures (drag-drop, F2, Del). Portrait would be cramped and the desktop windows (viewer window, banner, tray) don't exist on Android. Rejected. |
| C. Native Android UI (.NET for Android layouts) or MAUI, reusing view models | Second UI stack | Duplicate styles, no headless tests for the views, MAUI brings its own MVVM/navigation stack for no gain. Rejected. |

**Pick A.** Views are new (portrait), and the shared parts are what costs effort to get right: view models, Core, Screen and Style C tokens.
`Ferry.Mobile` references `Ferry.App` for its view models and `Themes/Tokens.axaml`. Moving the view models into a
separate assembly would touch every desktop file for no user-visible gain, so they stay where they are. The unused
desktop pages come along in the assembly (a few MB).

### Local storage

| | What | Trade-off |
|---|---|---|
| **SAF folders + optional "All files"** (my pick) | Default: the user picks folders with the system picker (persisted permission), served by a `SafFileSystem`. Settings → "All files access" (MANAGE_EXTERNAL_STORAGE, sideload only) adds "Phone storage" served by the existing `LocalDiskFileSystem` | Works without the scary permission; All-files gives full speed and plain paths. Two backends to test, but both sit behind `IFileSystem` and one composite. |
| All files only | Only `LocalDiskFileSystem` over `/storage/emulated/0` | Simplest, but requires the special permission for everything, and a later Play build would need SAF anyway. |
| SAF only | Only picked folders | Clean, but slower for big folder walks, and some apps' providers can't resume. |

### Device key

| | What | Trade-off |
|---|---|---|
| **Non-exportable EC P-256 key generated in AndroidKeyStore** (my pick; it is what the brief asks for) | Signing happens inside the Keystore (StrongBox when the phone has it). `ScreenClient` takes an `IDeviceSigner` instead of the concrete `DeviceIdentity` | The key can never leave the phone. Small refactor in `Ferry.Screen`. Java returns DER signatures, so the code must convert them to the 64-byte r‖s form the host verifies (.NET's default). |
| Keystore-sealed PKCS#8 (keep `DeviceIdentity`, store its key via the Keystore-sealed `ISecretStore`) | No refactor | The key is decrypted into app memory to sign. Fallback only if the Keystore signer misbehaves on a device. |

## 5. Design

### 5.1 Projects

```
src/Ferry.Core          (net10.0)  + SafFileSystem over ISafDocuments, CompositeFileSystem, SealedSecretFile over ISealer
src/Ferry.Screen        (net10.0)  + IDeviceSigner, EcdsaSignature.DerToP1363, AnnexB/H264 access-unit helpers,
                                     PixelSwizzle (RGBA→BGRA), PcmPump (pull loop for IAudioOutput impls)
src/Ferry.App           (net10.0)  unchanged in behaviour: DeviceIdentity implements IDeviceSigner; ConnectionViewModel
                                     takes an optional local IFileSystem for its TransferQueue (default = today's disk)
src/Ferry.Mobile        (net10.0)  NEW: MobileApp, phone views, MobileDialogService (sheets/overlays),
                                     PhoneFilesPaneViewModel (local pane over IFileSystem), shell/navigation VM,
                                     IPlatform (what the head supplies)
src/Ferry.Android       (net10.0-android) NEW head: MainActivity, Keystore sealer + signer, SAF documents binding,
                                     MediaCodec decoder, AudioTrack output, transfer foreground service, permissions
tests/Ferry.Mobile.Tests (net10.0) NEW: xunit.v3 + Avalonia.Headless + FakeTimeProvider; views, VMs, screenshots
```

`Ferry.sln` gets `Ferry.Mobile` and its tests. Leaving out `Ferry.Android` (and CI) means `dotnet build/test Ferry.sln` keeps working on a machine
without the Android workload. The APK is built with its own command (`dotnet publish src/Ferry.Android -c Release`).

`IPlatform` (Ferry.Mobile) is everything Android-only, so tests run on fakes:
`ISecretStore Secrets`, `IDeviceSigner DeviceKey`, `IFileSystem PhoneFiles` (the composite),
`IStorageAccess` (pick folder, list granted trees, request/forget All-files), `Func<IScreenDecoder> Decoder`,
`Func<IAudioOutput> Audio`, `ITransferKeepAlive` (start/stop the foreground service), `AppPaths` (private files dir).

### 5.2 Screens (portrait, Style C tokens: dark `#0f1215`, cards `#171d24`, mint `#5fe3c0`, amber folders, violet PS5)

Bottom navigation with four tabs: **Sites · Files · Queue · Settings**. Sites opens first.

```
┌────────────────────────────┐   ┌────────────────────────────┐   ┌────────────────────────────┐
│ Ferry                 ⚙    │   │ ◀ Gaming PC     Phone|PC   │   │ 4090 · streaming   🔊  ✕  │
│ ┌────────────────────────┐ │   │ /Games/clips          ⋮    │   │                            │
│ │ ▣ Gaming PC        PC  │ │   │ ▸ 📁 2026-12             │   │   (picture, pinch to zoom, │
│ │ 192.168.1.20 · FTPS    │ │   │ ▸ 📁 raw                 │   │    drag to pan, double-tap │
│ │ [ Browse ] [ Screen ]  │ │   │   🎬 match.mp4   1.2 GB  │   │    to fit; rotates to      │
│ └────────────────────────┘ │   │   🎬 win.mp4   310 MB    │   │    landscape full screen)  │
│ ┌────────────────────────┐ │   │                            │   │                            │
│ │ ◆ PS5              PS5 │ │   │ [ ⬇ Download to Phone ]   │   │ Host screen locked —       │
│ │ 192.168.1.30:2121 FTP  │ │   │                            │   │ waiting…  (when paused)    │
│ │ [ Browse ]             │ │   ├────────────────────────────┤   └────────────────────────────┘
│ └────────────────────────┘ │   │ Sites  Files  Queue  Set.  │
│        [ + Add site ]      │   └────────────────────────────┘
├────────────────────────────┤
│ Sites  Files  Queue  Set.  │
└────────────────────────────┘
```

- **Sites:** one card per site (PC / PS5 / Other). PC and Other cards get *Browse* and *Screen*; PS5 cards get *Browse*
  only (`SiteKinds.HasScreen`). Long-press or ⋮ opens Edit / Delete. The site editor is a full-screen sheet with the same
  fields as the PC editor minus Push/staging/AI (PS5 preset = FTP 2121, no staging).
- **Files:** one pane at a time with a **Phone | Remote** switch (the PC shows both side by side; a phone can't).
  Tap a folder to open it; tap a file to select it; long-press for multi-select. The action bar on Remote is
  *Download to Phone* into the Phone pane's current folder; on Phone it is *Upload* into the Remote pane's current
  folder. Breadcrumb, rename, new folder and delete come from the ⋮ menu. Conflicts use the same Overwrite / Resume /
  Rename / Skip choices as the PC (sheet).
- **Phone pane roots:** granted SAF folders ("Download/Ferry", "DCIM", …) + "Phone storage" when All-files is on +
  *Add folder…* (system picker).
- **Queue:** the PC's queue rows (progress, speed, pause/resume/cancel/retry), touch-sized.
- **Screen viewer:** full screen. The app is locked to portrait except this page, which follows the sensor
  (landscape is how a PC screen fits). Buttons: mute (only when the host sends sound), close. Pinch-zoom / pan /
  double-tap fit. It uses `ScreenViewerViewModel` unchanged, so it gets credentials/share-code prompts, the pin
  check, "waiting for the host to allow", paused text and mute saved to `Site.ScreenMuted`.
- **Settings:** All files access (on/off, opens the system page), granted folders (forget), default download folder,
  device name shown to hosts, version, licences, **Device check** (5.8), log file share.

### 5.3 Local files: `IFileSystem` on Android

- **`CompositeFileSystem`** (Core): routes paths by root prefix to the backend that owns them; `Combine`/`Parent`
  never leave a root. Roots: `saf:<n>/…` for granted trees, `/storage/emulated/0/…` (and SD cards) for All-files.
- **`SafFileSystem`** (Core, pure .NET) over **`ISafDocuments`** (head): document id lookup by walking children with
  a small id cache, `List` from child queries (name, size, mime, last-modified, flags), `OpenRead(offset)` = "r" + seek,
  `OpenWrite` = "w"/"wt"/"wa", `OpenWriteAt(offset)` = "rw" + seek + truncate, `SetLength` = "rw" + truncate,
  `Move` within a folder = rename (overwrite = delete target first; not atomic, documented), across folders = move
  document when the provider supports it, else copy + delete. Errors map to System.IO exceptions as
  `IFileSystem` requires. `ResolveLink` = null (SAF has no links). `IsProtected` = false; dot-files are shown.
- **Resume:** a provider that refuses "rw" makes `OpenWriteAt(offset > 0)` throw `ResumeNotSupportedException`
  (it exists for remote servers today); the queue then restarts that download from 0, the same as it does for a
  server without APPE. The queue's local download path needs a test-first check that it handles this exception.
- **All files:** `LocalDiskFileSystem` as on Windows (paths are POSIX; it already uses `IFileSystem.Combine`).
  `PhoneFilesPaneViewModel` lists through the composite; it replaces `LocalPaneViewModel`'s direct `System.IO` use
  on the phone (the desktop keeps its own pane).
- The transfer queue gets the composite as its local `IFileSystem` (through the new optional parameter on
  `ConnectionViewModel`), unchanged otherwise (`.ferrypart`, resume, approval checks).
- The PC's `BrowseViewModel` is not reused: it builds a `LocalPaneViewModel` and checks folders with `System.IO`.
  Ferry.Mobile's `FilesViewModel` combines the same `ConnectionViewModel`, `RemotePaneViewModel` and `QueueViewModel` with
  `PhoneFilesPaneViewModel`, and its upload path asks the composite `IFileSystem` whether an item is a folder.

### 5.4 Secrets and the device key

- **`SealedSecretFile`** (Core): the `ISecretStore` behind `secrets.dat` in the app's private files dir: a
  versioned format, atomic write (temp + rename), and a damaged file means "no secrets" (logged without contents).
  It seals bytes through **`ISealer`**. The head's `KeystoreSealer` uses an AES-256-GCM key in AndroidKeyStore
  (alias `ferry-secrets`, non-exportable, no user-auth binding, random 12-byte IV per write).
- **`KeystoreDeviceSigner : IDeviceSigner`** (head): EC P-256 in AndroidKeyStore (alias `ferry-screen-device`,
  PURPOSE_SIGN, SHA-256, StrongBox when available, else TEE). `PublicKey` = the key's X.509 SubjectPublicKeyInfo
  (same DER the host stores). `Sign(nonce, fingerprint)` signs `ChannelBinding.SignedData(...)` with SHA256withECDSA
  and converts DER → 64-byte r‖s (`EcdsaSignature.DerToP1363`, Ferry.Screen, tested against the host's
  `DeviceIdentity.Verify`).
- `ScreenClient(…, IDeviceSigner identity, …)` replaces the concrete type. The desktop passes `DeviceIdentity` as before.
- `android:allowBackup="false"` and data-extraction rules that exclude everything. Keystore keys don't travel in
  backups, so restored secrets would be unreadable anyway. Clearing app data or reinstalling makes a new device key;
  the host then asks for a share code again (documented).

### 5.5 Remote screen viewer

- `ScreenClient` unchanged apart from the signer type → same Hello (`Version`, features paused/audio) → **old hosts
  work** (pre-sound hosts ignore the audio feature; the paused feature was there from 0.5). A test runs the client
  against the existing `ScreenServer` test host with audio off and on, plus a host fake that never sends
  `AudioState` (older host).
- **`MediaCodecDecoder : IScreenDecoder`** (head): `video/avc`, `KEY_LOW_LATENCY` (API 30+), synchronous decode
  on the viewer's decode thread, output to an `ImageReader` (RGBA_8888), copied into BGRA with `PixelSwizzle`
  (shared, tested). The host sends ≤1920 on the long edge at 30 fps (`WindowsScreenSource` default), so the copy is
  ~250 MB/s. Frames before the first IDR are dropped and a keyframe is requested (the shared `AnnexB` helper finds
  SPS/PPS/IDR, tested on frames from the PC encoder tests). The decoder keeps 3 reusable BGRA buffers. That is safe
  because the view copies a frame into its `WriteableBitmap` before the next one arrives, as the PC viewer window does
  today (the plan pins this with a test).
- Configuration changes (`VideoConfig` with a new size) recreate the codec. A codec error means a keyframe request,
  then a recreate. Three failures in a row end the session with "This phone can't decode the host's video".
- Leaving the app (background) closes the viewer session (`Bye "viewer closed"`). It doesn't keep a screen stream
  running unseen.

### 5.6 Sound

- `ScreenAudio` + `OpusFrameDecoder` (Concentus) unchanged. **`AudioTrackOutput : IAudioOutput`** (head): 48 kHz
  stereo PCM16, USAGE_MEDIA, low-latency performance mode, on a writer thread driven by the shared **`PcmPump`**
  (pulls `read`, writes blocking, stops on dispose; muted = silence written so the stream keeps moving, matching the
  PC contract). `LatencyMs` comes from the track's buffer size. Audio focus: losing focus mutes locally (not saved);
  regaining unmutes unless the user muted.
- Manifest: no `RECORD_AUDIO`, no `CAMERA`, no `FOREGROUND_SERVICE_MEDIA_PROJECTION` /
  `FOREGROUND_SERVICE_MICROPHONE`. A test reads `src/Ferry.Android/AndroidManifest.xml` and fails if any appear;
  the device checklist re-checks the **merged** manifest of the built APK (`aapt2 dump permissions`).

### 5.7 Transfers in the background

- While the queue has running items, the head runs a **foreground service** (`dataSync` type, notification "Ferry
  · 2 transfers · 45 %", tap opens Queue). It also holds a Wi-Fi lock and a partial wake lock, and stops when the queue is idle.
  Android 15 caps dataSync services at about 6 h a day; when the system stops it, the items pause and resume later
  (queue's existing retry). Permissions: `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_DATA_SYNC`, `POST_NOTIFICATIONS`
  (asked the first time a transfer starts), `WAKE_LOCK`.
- Shared `TransferKeepAlive` logic (start when work appears, stop after idle, test with FakeTimeProvider) lives in
  Ferry.Mobile; the head only starts/stops the service.

### 5.8 Device check (instead of instrumented tests)

No emulator image is installed and the owner's phone is the real target. Settings → **Device check** runs each
Android-only part once and shows pass/fail with the reason. It logs no secrets.
1. Keystore signer: make/load key, sign a nonce, verify with the shared `DeviceIdentity.Verify` (DER→P1363 path).
2. Keystore sealer: seal + open a random value; reopen after app restart (owner restarts the app once).
3. SAF: in a granted folder, write 1 MB, read it back, resume-write at 512 KB ("rw"), rename, delete.
4. MediaCodec: decode a bundled 2-second H.264 clip (made by the PC's own `MfH264Encoder` in a test, committed as an
   asset), check size and a known pixel colour.
5. AudioTrack: play a 1-second 440 Hz tone at low volume (output only).
6. Manifest: lists the app's granted/declared permissions; shows a red line if RECORD_AUDIO or CAMERA appear.

### 5.9 Sites, settings, paths, logs on the phone

- Same `SiteStore` JSON schema in the app's private files dir. Desktop-only fields (staging, push, AI) are kept
  untouched if present and hidden in the phone editor.
- `AppSettings` subset (All-files on, granted trees, default download folder, device name). Device name defaults
  to the phone model (e.g. "Pixel 9"), editable.
- `FileLog` to the private dir, same redaction rules; Settings → *Share log* hands the file to the share sheet.

## 6. Compatibility

- Hosts: any PC Ferry with remote screen (0.5+) works. Sound needs a 0.7+ host with its sound switch on.
- No change to what a PC writes or expects. The only shared-code change is `IDeviceSigner` (a type swap; the desktop
  passes the same object) and the new helpers/backends listed in 5.1. The desktop suites must stay green.

## 7. Testing (on Windows, `dotnet test Ferry.sln`)

- **Core:** `SafFileSystem` against an in-memory `FakeSafDocuments` (incl. providers without "rw", without move,
  name clashes, deleted-under-us), `CompositeFileSystem` routing/escape rules, `SealedSecretFile` (round trip,
  damaged file, atomic write, version), queue restarts from 0 on local `ResumeNotSupportedException`.
- **Screen:** `DerToP1363` (vectors: short r/s with leading zeros, 33-byte r with sign byte, malformed DER refused)
  verified by `DeviceIdentity.Verify`; `ScreenClient` with a fake `IDeviceSigner` against the existing test host;
  old-host fake; `AnnexB` on frames from the encoder tests; `PixelSwizzle`; `PcmPump` (pull cadence, mute writes
  silence, dispose stops) with fakes.
- **Mobile:** Avalonia.Headless view tests for each page (bindings, Phone|Remote switch, multi-select, conflict
  sheet, credentials sheet, viewer page states, PS5 card without Screen), `PhoneFilesPaneViewModel` over an
  in-memory `IFileSystem`, `TransferKeepAlive` with FakeTimeProvider, a manifest permission test, off-screen
  screenshots of each page at 1080×2400 (portrait) and the viewer at 2400×1080.

## 8. Device checks the owner runs (after the plan's last task)

1. Install: `adb install -r Ferry-0.11.0.apk` (or copy and open the APK). First run, no crash, portrait.
2. Settings → Device check: all six pass (restart once for item 2).
3. Add the PC (FTPS) → trust prompt → browse → download a 1 GB file to a granted folder; kill Wi-Fi halfway →
   resumes. Upload a folder back. Same with SFTP to a server you have.
4. All files on → "Phone storage" appears → download there; All files off → it disappears.
5. Add the PS5 (FTP 2121) → browse `/data`, download a small file, upload one, rename, delete.
6. Screen: 4090 host → first time asks password/share code → host popup → Always allow → stream; close and reopen
   → no prompt (key login). Rotate. Pinch-zoom. Lock the PC → "Host screen locked — waiting…".
7. Sound: host sound on → hear it in step; mute → reopen → still muted; another app's sound takes focus → mutes.
8. Background: start a 1 GB download, screen off → notification shows progress, completes. Viewer → home →
   host shows the viewer left.
9. `aapt2 dump permissions` on the APK → no RECORD_AUDIO / CAMERA / media-projection types.

## 9. Risks and unknowns

- **FTPS session reuse on Android's TLS stack:** FTP servers that *require* TLS session resumption on the data
  channel (FileZilla Server's default) may refuse transfers from .NET on Android. Ferry's own server doesn't require
  it. Device check item 3 covers Ferry; others are listed as a known limit if it fails.
- **ImageReader RGBA output** from a hardware decoder is supported on most phones but not guaranteed; fallback is
  `ByteBuffer` output with the codec's YUV format converted in shared code (added only if the Device check fails).
- **FluentAvaloniaUI on Android:** Ferry.Mobile doesn't use FA controls; Ferry.App's assembly still references it.
  The plan's first task confirms the APK starts; if the reference breaks startup, the fallback is to move the six view
  models into a small `Ferry.App.Core` assembly.
- **Avalonia gestures** (pinch/pan) on the viewer: confirmed on the device; double-tap fit is the minimum.
- APK size ~30–40 MB (Avalonia + Skia + the managed runtime, trimmed).

## 10. Build prerequisites (what to install, owner's call)

Found on this PC: SDK 10.0.405 ✔, JDK 21 (Temurin, `JAVA_HOME` = `C:\AI\tools\jdk-21.0.12.1+1`) ✔,
Android SDK at `C:\Android\sdk` with platform **android-34**, build-tools **34.0.0**, platform-tools (adb 37) and
cmdline-tools ✔. **No .NET workloads installed.** `ANDROID_HOME` not set.

To install:
1. `dotnet workload install android` (admin shell; matches SDK 10.0.405's workload set).
2. Android SDK packages for `net10.0-android` (API 36):
   `C:\Android\sdk\cmdline-tools\latest\bin\sdkmanager.bat "platforms;android-36" "build-tools;36.0.0"`
   (or let the build fetch them once: `dotnet build src/Ferry.Android -t:InstallAndroidDependencies
   -p:AndroidSdkDirectory=C:\Android\sdk -p:AcceptAndroidSDKLicenses=True`).
3. Set user env `ANDROID_HOME=C:\Android\sdk` (or I pass `-p:AndroidSdkDirectory` on each build).
4. JDK 21 stays as is (supported by .NET 10 Android).
5. A phone with USB or wireless debugging for installs; no emulator needed.
6. **Signing:** v0.11.0 test builds are signed with the Android debug key. A release key is made by you
   (`keytool -genkeypair …`); its path and password come from env vars at build time, never from the repo.

**minSdk: 30 (Android 11)** is my call. It gives MANAGE_EXTERNAL_STORAGE, low-latency MediaCodec and modern AudioTrack
with no legacy storage branch. targetSdk 36.

## 11. Left to the builder (decided in the plan)

Exact view layouts within Style C; task order; names of internal helpers; the AnnexB clip size; how much of the PC
queue row is shown on small screens; the log retention size on the phone.

## 12. Calls I made (check these)

1. UI = Avalonia.Android with new portrait views; Ferry.Mobile references Ferry.App's view models (no split).
2. Storage = SAF picked folders by default + optional All-files mode, one composite `IFileSystem`.
3. Device key = non-exportable Keystore EC key; `ScreenClient` takes `IDeviceSigner`.
4. Secrets = AES-GCM Keystore key sealing `secrets.dat`; no backup.
5. App locked to portrait; the viewer page rotates to landscape full screen.
6. Viewer closes when the app goes to the background; transfers continue in a foreground service.
7. Losing audio focus mutes locally without saving.
8. minSdk 30, targetSdk 36; debug-signed test APK; package id `io.github.acidzloco.ferry`.
9. `Ferry.Android` stays out of `Ferry.sln`/CI so desktop builds don't need the workload.
10. No Devices-tab launch buttons, no QR site import, no server, no Push in 0.11.0.
11. Device check page replaces instrumented tests.

## 13. Owner approval and additions (2026-12-18)

Approved: all 11 calls as written; minSdk 30 (no phone older than Android 11). Added by the owner:
1. **SAF upload source without seek / "rw":** an upload whose phone-side source can't seek restarts from 0 (like a
   server without APPE); it never just fails. With a test.
2. **Back button:** in the viewer it closes the session; in Files it goes up one folder; at a root it switches back to
   the Sites tab, and on Sites it exits cleanly. Never a hang.
3. **FTPS session-reuse failure** (FileZilla Server's default and similar) shows a clear message in the UI, not the
   raw error.
4. **Fixed build command:** `dotnet build src/Ferry.Android -c Release`; the test APK goes to
   `publish\android-0.11.0\Ferry-0.11.0.apk` with its SHA-256 next to it.
5. **(Gemini) `CompositeFileSystem`** rejects `..` segments, NUL/control characters and absolute or drive-rooted paths
   inside `saf:` paths too: nothing escapes a granted tree.

Prerequisites done by the owner: SDK 10.0.405, `platforms;android-36` + `build-tools;36.0.0`, `ANDROID_HOME=C:\Android\sdk`
(user env); `dotnet workload install android` is installing (owner confirms before the first APK build).

