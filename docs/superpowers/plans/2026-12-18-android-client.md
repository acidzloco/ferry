# Ferry for Android (client v0.11.0) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A sideload Ferry APK that saves sites, browses and transfers FTP/FTPS/SFTP (PCs and the PS5) with phone storage, and views a Windows host's screen with sound. No host-side change.

**Architecture:** All logic that can be tested lives in net10.0 projects: Ferry.Core gets the phone storage backends (`SafFileSystem`, `CompositeFileSystem`) and `SealedSecretFile`. Ferry.Screen gets `IDeviceSigner` and the viewer helpers. The new Ferry.Mobile holds the portrait Avalonia views, reusing Ferry.App's view models. A thin `Ferry.Android` head (net10.0-android) implements the Android-only interfaces (Keystore, SAF, MediaCodec, AudioTrack, foreground service) and is checked on the owner's phone with a Device check page.

**Tech Stack:** .NET SDK 10.0.405, Avalonia 12.2.2 (+ Avalonia.Android 12.2.2), CommunityToolkit.Mvvm, FluentFTP, SSH.NET, Concentus 2.2.3, xunit (Core/Screen) / xunit.v3 + Avalonia.Headless (App/Mobile), FakeTimeProvider.

**Spec:** `docs/superpowers/specs/2026-12-18-android-client-design.md` (approved 2026-12-18 with the owner's five additions, section 13).

## Global Constraints

- Branch `feat/android` from main. No merge, tag or push until the owner has verified on the phone.
- Host side unchanged: `ScreenProtocol.Version`, messages and auth flow are not edited; PC Ferry 0.5+ must work with the new viewer.
- `net10.0-android` (API 36), `SupportedOSPlatformVersion` 30, targetSdk 36, ApplicationId `io.github.acidzloco.ferry`, debug-key signed test APK.
- Fixed build command: `dotnet build src/Ferry.Android -c Release`. It writes `publish\android-0.11.0\Ferry-0.11.0.apk` and `publish\android-0.11.0\Ferry-0.11.0.apk.sha256`.
- `Ferry.Android` is not in `Ferry.sln` or CI; `dotnet build/test Ferry.sln -c Release` must keep working without the Android workload.
- TreatWarningsAsErrors stays on everywhere.
- Concentus managed only (`OpusCodecFactory.AttemptToUseNativeLibrary = false`).
- Merged manifest: never `RECORD_AUDIO`, `CAMERA`, `FOREGROUND_SERVICE_MEDIA_PROJECTION`, `FOREGROUND_SERVICE_MICROPHONE`. No microphone, ever.
- Allowed permissions: `INTERNET`, `ACCESS_NETWORK_STATE`, `MANAGE_EXTERNAL_STORAGE`, `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_DATA_SYNC`, `POST_NOTIFICATIONS`, `WAKE_LOCK`.
- `android:allowBackup="false"` plus data-extraction rules that exclude everything.
- Secrets never in code, JSON or logs; logs never carry passwords, codes, keys, file contents, frame data or audio data.
- Every timing-sensitive test uses `FakeTimeProvider`; test servers bind to loopback only.
- Screenshots only off-screen via Avalonia.Headless with `FERRY_SCREENSHOTS`; never a desktop or phone capture.
- Desktop behaviour unchanged; the desktop suites stay green at every task.
- Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Task 12 onward needs the Android workload: if `dotnet workload list` doesn't show `android` when Task 12 starts, stop and ask the owner.

## Review Focus

1. A SAF provider that de-duplicates a new file's name ("clip (1).mkv") must never make Ferry write to, or report, the wrong name. The clash is treated as "exists" (Task 4 test).
2. A granted folder is revoked, or an SD card is removed, while browsing or transferring: items fail with "Ferry no longer has access to <folder>", the root disappears from the Phone pane, and nothing crashes (Tasks 4 and 11 tests).
3. The host changes resolution mid-stream, or frames arrive before an IDR after a keyframe request: the viewer waits for the next IDR and never feeds garbage to the codec (Task 2 test).
4. The app is killed with a `.ferrypart` left in a SAF folder: the next download of that file resumes from it, or restarts from 0 when the provider has no "rw" (Task 5 test).
5. Back or background while a sheet is open (trust, credentials, conflict): the sheet resolves as cancelled, the waiting task ends, and nothing hangs (Task 8 test).

---

### Task 1: `IDeviceSigner` and DER signatures (Ferry.Screen)

**Files:**
- Create: `src/Ferry.Screen/Auth/IDeviceSigner.cs`, `src/Ferry.Screen/Auth/EcdsaSignature.cs`
- Modify: `src/Ferry.Screen/Auth/DeviceIdentity.cs` (implements `IDeviceSigner`), `src/Ferry.Screen/Viewer/ScreenClient.cs` (ctor parameter type), callers in `src/Ferry.App` that construct `ScreenClient` (type only)
- Test: `tests/Ferry.Screen.Tests/EcdsaSignatureTests.cs`, `tests/Ferry.Screen.Tests/ScreenClientTests.cs`

**Interfaces:**
- Produces: `public interface IDeviceSigner { byte[] PublicKey { get; } byte[] Sign(ReadOnlySpan<byte> nonce, string hostFingerprint); }` (PublicKey = SubjectPublicKeyInfo DER; Sign returns IEEE P1363 r‖s, 64 bytes for P-256)
- Produces: `public static class EcdsaSignature { public static byte[] DerToP1363(ReadOnlySpan<byte> der, int fieldBytes = 32); }`. It throws `CryptographicException` on malformed DER, trailing bytes, or r/s longer than `fieldBytes` after stripping a leading 0x00.
- Produces: `ScreenClient(string host, int port, string? pinnedFingerprint, ICertificateTrust trust, IDeviceSigner identity, string deviceName, bool wantAudio = false)`

- [ ] **Step 1: Write the failing tests**

```csharp
// EcdsaSignatureTests
[Fact] public void Der_from_a_keystore_style_signer_verifies_on_the_host()
{   using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var nonce = RandomNumberGenerator.GetBytes(32); const string fp = "AA:BB";
    var der = key.SignData(ChannelBinding.SignedData(nonce, fp), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    var p1363 = EcdsaSignature.DerToP1363(der);
    Assert.Equal(64, p1363.Length);
    Assert.True(DeviceIdentity.Verify(key.ExportSubjectPublicKeyInfo(), nonce, fp, p1363)); }
[Theory, MemberData(nameof(ShortAndSignedIntegers))] // r/s of 31 bytes (left-padded) and 33 bytes with a 0x00 sign byte
public void Short_and_sign_padded_integers_become_32_bytes_each(byte[] der, byte[] expected) =>
    Assert.Equal(expected, EcdsaSignature.DerToP1363(der));
[Theory, MemberData(nameof(Malformed))] // wrong tag, bad length, trailing byte, 34-byte r, empty
public void Malformed_der_is_refused(byte[] der) => Assert.Throws<CryptographicException>(() => EcdsaSignature.DerToP1363(der));

// ScreenClientTests
[Fact] public async Task A_der_signer_logs_in_by_key_after_always_allow()   // a fake IDeviceSigner that signs DER then converts;
// same flow as Code_then_always_allow_lets_the_device_back_in_by_key, second connect needs no code.
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.Screen.Tests -c Release --filter "FullyQualifiedName~EcdsaSignatureTests|FullyQualifiedName~A_der_signer"`
Expected: build FAIL (`EcdsaSignature`, `IDeviceSigner` not defined)

- [ ] **Step 3: Implement** `EcdsaSignature.DerToP1363` with `System.Formats.Asn1.AsnReader` (SEQUENCE of two INTEGERs, unsigned big-endian, left-pad to `fieldBytes`). Add `IDeviceSigner`, have `DeviceIdentity` implement it, and change `ScreenClient`'s parameter type. Desktop callers keep passing `DeviceIdentity`.

- [ ] **Step 4: Run the tests above, then the whole Screen + App suites**

Run: `dotnet test tests/Ferry.Screen.Tests -c Release` then `dotnet test tests/Ferry.App.Tests -c Release`
Expected: PASS, all green

- [ ] **Step 5: Commit** `feat(screen): IDeviceSigner, so a phone can sign with a Keystore key (DER → r‖s)`

---

### Task 2: Viewer helpers for a platform decoder and audio sink (Ferry.Screen)

**Files:**
- Create: `src/Ferry.Screen/Viewer/AnnexB.cs`, `src/Ferry.Screen/Viewer/KeyframeGate.cs`, `src/Ferry.Screen/Viewer/PixelSwizzle.cs`, `src/Ferry.Screen/Viewer/PcmPump.cs`
- Create: `tests/Ferry.Screen.Tests/TestUtil/CheckClip.cs`, asset `src/Ferry.Mobile/Assets/check-clip.h264` (written by the helper; Ferry.Mobile is created in Task 8, so here the file is just committed at that path)
- Test: `tests/Ferry.Screen.Tests/ViewerHelpersTests.cs`

**Interfaces:**
- Produces: `public static class AnnexB { public static IReadOnlyList<(int Type, int Offset, int Length)> Units(ReadOnlySpan<byte> data); public static bool HasIdr(ReadOnlySpan<byte> data); public static (byte[] Sps, byte[] Pps)? ParameterSets(ReadOnlySpan<byte> data); }`. Offsets point at the NAL header and lengths exclude the start code; `ParameterSets` returns each unit with its 4-byte start code (MediaCodec csd-0/csd-1 form).
- Produces: `public sealed class KeyframeGate { public bool Accept(EncodedFrame f); public void Reset(); public bool NeedsKeyframe { get; } }`. It refuses everything until a frame with an IDR arrives, and `Reset()` (new VideoConfig or codec error) refuses again until the next IDR.
- Produces: `public static class PixelSwizzle { public static void RgbaToBgra(ReadOnlySpan<byte> src, int srcStride, Span<byte> dst, int width, int height); }` (dst stride = width*4)
- Produces: `public interface IPcmSink { void Write(ReadOnlySpan<short> samples); }` and `public sealed class PcmPump(Func<Memory<short>, int> read, IPcmSink sink, int frameSamples = AudioFormat.FrameSamples * AudioFormat.Channels) : IDisposable { public void Start(); public bool Muted { get; set; } }`. It runs a writer thread that pulls a frame and writes it (silence when muted, `read` still called); `Dispose` stops within 1 s.
- Produces (test util): `CheckClip.Write(string path)` = 60 frames, 320×240, 30 fps, solid `#5FE3C0`, encoded by `MfH264Encoder`, Annex B concatenated; `CheckClip.Frames(byte[] clip)` splits it back into access units.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Units_and_parameter_sets_come_from_a_real_keyframe()    // first frame of MfH264Encoder output
{   var key = EncodeOne(); Assert.True(AnnexB.HasIdr(key));
    var ps = AnnexB.ParameterSets(key); Assert.NotNull(ps);
    Assert.Equal(7, ps!.Value.Sps[4] & 0x1F); Assert.Equal(8, ps.Value.Pps[4] & 0x1F); }
[Fact] public void Gate_drops_frames_until_an_idr_and_again_after_reset()  // P, IDR, P accepted; Reset; P refused, IDR accepted
[Fact] public void Swizzle_swaps_red_and_blue_and_honours_the_source_stride() // 3x2 with stride 16
[Fact] public void Pump_pulls_at_frame_size_and_writes_silence_when_muted()   // fake sink records; read fills 1s; Muted → zeros, read still called
[Fact] public void Pump_stops_within_a_second_of_dispose()
[Fact] public void The_check_clip_decodes_on_the_pc_to_the_known_colour()      // MfH264Decoder over CheckClip.Frames(asset): 320x240,
                                                                                 // centre pixel within ±12 per channel of 5F E3 C0 (BGRA order)
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.Screen.Tests -c Release --filter "FullyQualifiedName~ViewerHelpersTests"`
Expected: build FAIL (types not defined)

- [ ] **Step 3: Implement** the four helpers. Generate the asset once with `FERRY_WRITE_CHECK_CLIP=<repo>\src\Ferry.Mobile\Assets\check-clip.h264` through a skipped-unless-set test, `Write_check_clip_when_asked`, and commit the file. Use `Vector128` shuffle in `PixelSwizzle` when `Vector128.IsHardwareAccelerated`, with a scalar tail.

- [ ] **Step 4: Run the tests above, then the whole Screen suite.** Expected: PASS

- [ ] **Step 5: Commit** `feat(screen): Annex B, keyframe gate, RGBA→BGRA and PCM pump for platform viewers; decoder check clip`

---

### Task 3: `CompositeFileSystem` and path rules (Ferry.Core) — owner addition 5

**Files:**
- Create: `src/Ferry.Core/Storage/CompositeFileSystem.cs`, `src/Ferry.Core/Storage/PhonePaths.cs`
- Test: `tests/Ferry.Core.Tests/Storage/CompositeFileSystemTests.cs`

**Interfaces:**
- Produces: `public sealed record FsRoot(string Path, string Name, IFileSystem Backend);` (Path is `saf:<key>` or an absolute POSIX folder like `/storage/emulated/0`)
- Produces: `public sealed class CompositeFileSystem(IReadOnlyList<FsRoot> roots) : IFileSystem { public IReadOnlyList<FsRoot> Roots { get; } }`. Every call validates and routes to the root that owns the path. `Parent(rootPath)` returns null, and `Combine` refuses names that `PhonePaths.IsValidName` rejects.
- Produces: `public static class PhonePaths { public static bool IsValidName(string name); public static bool TryRelative(string rootPath, string path, out string relative); public const string SafScheme = "saf:"; }`
- Rules: a path must be the root itself or `root + "/" + segments`. Each segment is non-empty, not `.` or `..`, has no char < 0x20, no 0x7F, no `\`, no `:`, no `/`. So `saf:k//x`, `saf:k/../x`, `saf:k/C:/x`, `saf:k/a\b`, `saf:k/a\0b` and `/storage/emulated/0/../x` are refused, and so is any path under no root. A refusal throws `UnauthorizedAccessException("Outside the granted folders.")`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("saf:k1/../x")] [InlineData("saf:k1//x")] [InlineData("saf:k1/./x")] [InlineData("saf:k1/C:/x")]
[InlineData("saf:k1/a\\b")] [InlineData("saf:k1/a\u0001b")] [InlineData("saf:k1/\u007f")] [InlineData("saf:k9/x")]
[InlineData("/storage/emulated/0/../x")] [InlineData("/data/data/io.github.acidzloco.ferry/files/secrets.dat")] [InlineData("C:/x")]
public void Paths_outside_a_granted_root_are_refused(string path)
{   var fs = Composite();   // roots: saf:k1 → in-memory A, /storage/emulated/0 → in-memory B
    Assert.Throws<UnauthorizedAccessException>(() => fs.Stat(path));
    Assert.Throws<UnauthorizedAccessException>(() => fs.OpenWrite(path, FsWriteMode.Truncate)); }
[Fact] public void A_nul_inside_a_saf_path_is_refused()  // [Fact]: xunit 2 mangles NUL in InlineData
[Theory] [InlineData("..")] [InlineData("a/b")] [InlineData("a\\b")] [InlineData("")] [InlineData("C:")]
public void Combine_refuses_names_that_would_leave_the_folder(string name) =>
    Assert.Throws<UnauthorizedAccessException>(() => Composite().Combine("saf:k1/docs", name));
[Fact] public void Calls_reach_the_backend_that_owns_the_root()   // write saf:k1/a.txt lands in A as "a.txt"; B untouched
[Fact] public void A_root_has_no_parent_and_parents_never_leave_it()
[Fact] public void Move_between_two_roots_is_refused_with_IOException()  // the queue only renames inside one folder
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.Core.Tests -c Release --filter "FullyQualifiedName~CompositeFileSystemTests"`
Expected: build FAIL

- [ ] **Step 3: Implement** `PhonePaths` and `CompositeFileSystem`. Backends receive paths in their own form. Routing passes `saf:k1/docs/a.txt` unchanged to the SAF backend (it owns `saf:k1`), and disk paths go unchanged to `LocalDiskFileSystem`.

- [ ] **Step 4: Run the tests above, then the whole Core suite.** Expected: PASS

- [ ] **Step 5: Commit** `feat(core): CompositeFileSystem with phone path rules (no escaping a granted folder)`

---

### Task 4: `SafFileSystem` over `ISafDocuments` (Ferry.Core)

**Files:**
- Create: `src/Ferry.Core/Storage/ISafDocuments.cs`, `src/Ferry.Core/Storage/SafFileSystem.cs`
- Create: `tests/Ferry.Core.Tests/TestUtil/FakeSafDocuments.cs`
- Test: `tests/Ferry.Core.Tests/Storage/SafFileSystemTests.cs`

**Interfaces:**
- Produces:
```csharp
[Flags] public enum SafFlags { None = 0, Write = 1, Delete = 2, Rename = 4, Move = 8, ReadWrite = 16 }
public sealed record SafDoc(string Id, string Name, bool IsFolder, long Size, DateTime? ModifiedUtc, SafFlags Flags);
public enum SafOpen { Read, Write, Truncate, Append, ReadWrite }   // "r", "w", "wt", "wa", "rw"
public interface ISafDocuments
{
    SafDoc Root(string treeUri);
    IReadOnlyList<SafDoc> Children(string treeUri, string folderId);
    SafDoc Create(string treeUri, string parentId, string name, bool folder);   // returns the doc as the provider named it
    Stream Open(string treeUri, string docId, SafOpen mode);                    // NotSupportedException when the mode isn't offered
    string Rename(string treeUri, string docId, string newName);                // new id
    void Delete(string treeUri, string docId);
    string? Move(string treeUri, string docId, string fromParentId, string toParentId); // null = provider can't move
}
public sealed class SafFileSystem(string rootPath, string treeUri, ISafDocuments docs) : IFileSystem
```
- Behaviour:
  - Ids are resolved by walking `Children` by exact name, with a cache of path → id. A not-found clears the cache and re-walks once.
  - `IsProtected` is false and `IsLink` false; `ResolveLink` returns null.
  - `Create` returning a different name than asked (provider de-duplicated) → delete that doc, throw `IOException("<name> already exists")`.
  - `OpenWrite(CreateNew)` on an existing file → IOException. `Truncate` on an existing file → `Truncate` mode, and on a new one `Create` then `Write`. `Append` → `Append` mode.
  - `OpenRead(offset)` → `Read` stream. `offset > 0` on a stream with `CanSeek == false` throws `ResumeNotSupportedException(path)` (owner addition 1, used in Task 5).
  - `OpenWriteAt(path, 0)` = Truncate (create if missing). `OpenWriteAt(path, offset > 0)` needs `ReadWrite`, then seek and `SetLength(offset)`; a `NotSupportedException` from `Open` becomes `ResumeNotSupportedException(path)`.
  - `SetLength` uses `ReadWrite` or throws IOException.
  - `Move` in the same folder = Rename (overwrite → delete the target first). Across folders = `Move`, or copy + delete when it returns null.
  - Errors map as: provider `SecurityException`/`UnauthorizedAccessException` → `UnauthorizedAccessException("Ferry no longer has access to <root name>.")`; missing → `FileNotFoundException`/`DirectoryNotFoundException`.

- [ ] **Step 1: Write the failing tests** (FakeSafDocuments: in-memory tree with per-provider switches `Dedupe`, `NoReadWrite`, `NoMove`, `NoSeek`, `Revoked`)

```csharp
[Fact] public void Write_list_read_rename_delete_round_trip()
[Fact] public void A_provider_that_renames_a_new_file_is_a_clash_and_leaves_nothing_behind()   // Dedupe: "a.txt" exists → CreateNew/Truncate-new
                                                                                               // throws IOException, no "a (1).txt" left
[Fact] public void Resume_write_keeps_the_first_bytes_and_truncates_after_them()              // 1000 bytes, OpenWriteAt(400) → length 400 then appends
[Fact] public void Without_rw_a_resume_write_says_resume_is_not_supported()                   // NoReadWrite → ResumeNotSupportedException
[Fact] public void Reading_from_an_offset_on_a_stream_that_cannot_seek_says_resume_is_not_supported() // NoSeek
[Fact] public void A_revoked_folder_fails_with_a_clear_access_message()                        // Revoked → UnauthorizedAccessException, message names the root
[Fact] public void A_file_deleted_behind_our_back_is_found_missing_after_one_rewalk()
[Fact] public void Move_falls_back_to_copy_and_delete_when_the_provider_cannot_move()          // NoMove, across folders
[Fact] public void Overwriting_rename_replaces_the_target()                                    // .ferrypart → final, target existed
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.Core.Tests -c Release --filter "FullyQualifiedName~SafFileSystemTests"`
Expected: build FAIL

- [ ] **Step 3: Implement** `ISafDocuments` and `SafFileSystem` as specified above. The fake lives in TestUtil.

- [ ] **Step 4: Run the tests above, then the whole Core suite.** Expected: PASS

- [ ] **Step 5: Commit** `feat(core): SafFileSystem over the Android storage framework (fake-tested)`

---

### Task 5: The queue restarts from 0 when phone storage can't resume (Ferry.Core) — owner addition 1

**Files:**
- Modify: `src/Ferry.Core/Transfer/TransferQueue.cs` (local download and upload paths)
- Test: `tests/Ferry.Core.Tests/TransferQueuePhoneStorageTests.cs`

**Interfaces:**
- Consumes: `ResumeNotSupportedException` (Ferry.Core.Remote), `SafFileSystem` + `FakeSafDocuments` (Task 4), the existing `TransferItem.ForceRestart`.
- Produces: no new API. A download whose local `OpenWriteAt(part, offset>0)` throws `ResumeNotSupportedException` restarts that item from 0 (fresh `.ferrypart`). An upload whose local `OpenRead(path, offset>0)` throws it restarts from 0 with the remote truncated (`offset == 0`). Neither ends in `Failed` because of it.

- [ ] **Step 1: Write the failing tests** (queue over an in-memory remote and a `SafFileSystem` on `FakeSafDocuments`)

```csharp
[Fact] public async Task A_download_into_a_folder_without_rw_resume_restarts_from_zero_and_completes()
{ // .ferrypart of 400 bytes present, provider NoReadWrite → item Completed, local file == remote bytes, no .ferrypart left }
[Fact] public async Task An_upload_from_a_source_that_cannot_seek_restarts_from_zero_and_completes()
{ // remote already holds 400 of 1000 bytes (earlier attempt), provider NoSeek → Completed, remote == 1000 local bytes }
[Fact] public async Task A_ferrypart_left_by_a_killed_app_is_resumed_when_the_folder_allows_rw()   // Review Focus 4
[Fact] public async Task A_restart_happens_once_per_attempt_not_in_a_loop()   // NoReadWrite + NoSeek: one restart, then normal retry rules
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.Core.Tests -c Release --filter "FullyQualifiedName~TransferQueuePhoneStorageTests"`
Expected: FAIL. At least the upload test ends `Failed` or loops; record in the ledger which tests already pass because of the existing `ForceRestart` path.

- [ ] **Step 3: Implement** the smallest change: treat `ResumeNotSupportedException` from the local side the same way as from the remote (`ForceRestart`), on both the download and upload paths.

- [ ] **Step 4: Run the tests above, then the whole Core suite.** Expected: PASS

- [ ] **Step 5: Commit** `fix(core): phone storage that can't resume restarts the transfer from 0 instead of failing`

---

### Task 6: `SealedSecretFile` over `ISealer` (Ferry.Core)

**Files:**
- Create: `src/Ferry.Core/Sites/ISealer.cs`, `src/Ferry.Core/Sites/SealedSecretFile.cs`
- Test: `tests/Ferry.Core.Tests/Sites/SealedSecretFileTests.cs`

**Interfaces:**
- Produces: `public interface ISealer { byte[] Seal(byte[] plain); byte[] Open(byte[] sealedBytes); }`. `Open` throws `CryptographicException` when the data is damaged or was sealed by another key.
- Produces: `public sealed class SealedSecretFile(string path, ISealer sealer, ILog? log = null) : ISecretStore`
  - File = `"FSS1"` magic + sealed UTF-8 JSON `{ "key": "secret", ... }`.
  - Writes go to `path + ".tmp"`, then a replace.
  - A missing file = empty. A damaged file or a failed `Open` = empty plus one log line `"secrets.dat could not be read; starting empty"`, with no content. The damaged file is kept as `secrets.dat.bad` and never overwritten silently.
  - Thread-safe with a lock.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Set_get_remove_survive_a_new_instance()           // fake sealer = XOR + checksum, throws on bad checksum
[Fact] public void A_damaged_file_starts_empty_keeps_a_copy_and_logs_no_secret()  // log lines contain neither key names' secrets nor bytes
[Fact] public void A_file_sealed_by_another_key_starts_empty()
[Fact] public void The_file_never_holds_the_secret_in_clear()       // raw bytes don't contain the UTF-8 of the secret
[Fact] public void A_crash_between_temp_write_and_replace_keeps_the_old_secrets()  // temp left behind, real file intact → old values
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.Core.Tests -c Release --filter "FullyQualifiedName~SealedSecretFileTests"`
Expected: build FAIL

- [ ] **Step 3: Implement** `ISealer` and `SealedSecretFile` as specified above.

- [ ] **Step 4: Run the tests above, then the whole Core suite.** Expected: PASS

- [ ] **Step 5: Commit** `feat(core): SealedSecretFile — ISecretStore sealed by a platform key`

---

### Task 7: Clear FTPS session-reuse message; local file system for the connection (Ferry.App) — owner addition 3

**Files:**
- Modify: `src/Ferry.App/Services/RemoteErrors.cs`, `src/Ferry.App/ViewModels/ConnectionViewModel.cs` (Error text; optional `IFileSystem? local` passed to both `new TransferQueue(...)` calls), `src/Ferry.App/ViewModels/TransferRowViewModel.cs` (row error text)
- Test: `tests/Ferry.App.Tests/RemoteErrorsTests.cs`, `tests/Ferry.App.Tests/ConnectionLocalFileSystemTests.cs`

**Interfaces:**
- Produces: `public static string Describe(Exception e)` in `RemoteErrors`, returning `TlsReuseText` for a session-reuse refusal and `e.Message` otherwise.
- Produces: `public const string TlsReuseText = "This server requires TLS session reuse on data connections, which Ferry can't do from this device. Turn off \"require TLS session resumption\" on the server (FileZilla Server: Server → Configure → FTP over TLS), or use SFTP.";`
- Detection: an `FtpException` (or one in its inner chain) with a reply code of 425, 450, 522 or 534 whose message contains "session" plus "resum" or "reuse" (case-insensitive).
- Produces: `ConnectionViewModel(..., Ferry.Core.Ai.DestinationLocks? locks = null, IFileSystem? local = null)` (last parameter, default null = today's disk).
- `TransferRowViewModel.Error` shows `RemoteErrors.Describe(item.Failure)` when `Failure` is set, else `item.Error`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData(425, "Unable to build data connection: TLS session of data connection not resumed.")]
[InlineData(450, "TLS session of data connection has not resumed or the session does not match the control connection")]
[InlineData(522, "SSL connection failed: session reuse required")]
public void Session_reuse_refusals_get_the_clear_text(int code, string reply) =>
    Assert.Equal(RemoteErrors.TlsReuseText, RemoteErrors.Describe(new FtpCommandException(code.ToString(), reply)));
[Fact] public void Other_errors_keep_their_message()                 // 530 Login incorrect → unchanged
[Fact] public void A_listing_refused_for_session_reuse_shows_the_clear_text_on_the_connection()  // fake remote throws → vm.Error == TlsReuseText
[Fact] public void A_failed_row_shows_the_clear_text()
[Fact] public async Task Transfers_use_the_local_file_system_given_to_the_connection()  // in-memory IFileSystem receives the download
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.App.Tests -c Release --filter "FullyQualifiedName~RemoteErrorsTests|FullyQualifiedName~ConnectionLocalFileSystemTests"`
Expected: build FAIL

- [ ] **Step 3: Implement** `Describe`, route `ConnectionViewModel`'s two `Error = e.Message` sites and the row error text through it, and add the optional `local` parameter.

- [ ] **Step 4: Run the tests above, then the whole App suite.** Expected: PASS

- [ ] **Step 5: Commit** `feat(app): clear message when a server demands TLS session reuse; connection takes a local IFileSystem`

---

### Task 8: Ferry.Mobile shell, back rules and sheets — owner addition 2

**Files:**
- Create: `src/Ferry.Mobile/Ferry.Mobile.csproj` (net10.0; refs Ferry.App, Ferry.Core, Ferry.Screen; Avalonia 12.2.2, CommunityToolkit.Mvvm; `AvaloniaResource Include="Assets\**"`), `MobileApp.axaml(.cs)`, `Views/MainView.axaml(.cs)`, `ViewModels/ShellViewModel.cs`, `Services/IPlatform.cs`, `Services/MobileDialogService.cs`, `Views/Sheets/*.axaml` (Confirm, Prompt, Error, Trust, Conflict, ScreenCredentials)
- Create: `tests/Ferry.Mobile.Tests/Ferry.Mobile.Tests.csproj` (net10.0, xunit.v3 3.2.2, Avalonia.Headless.XUnit 12.2.2, Avalonia.Skia 12.2.2, Microsoft.Extensions.TimeProvider.Testing 11.1.0), `TestUtil/FakePlatform.cs`, `ShellTests.cs`, `SheetTests.cs`
- Modify: `Ferry.sln` (add both)

**Interfaces:**
- Produces:
```csharp
public enum MobileTab { Sites, Files, Queue, Settings }
public enum Orientation { Portrait, Sensor }
public interface IPlatform
{
    ISecretStore Secrets { get; }  IDeviceSigner DeviceKey { get; }  IStorageAccess Storage { get; }
    Func<IScreenDecoder> Decoder { get; }  Func<IAudioOutput> Audio { get; }  ITransferKeepAlive KeepAlive { get; }
    AppPaths Paths { get; }  string DefaultDeviceName { get; }  IReadOnlyList<string> DeclaredPermissions { get; }
    void SetOrientation(Orientation o);  void SetFullScreen(bool on);
}
public sealed record GrantedTree(string Key, string Uri, string Name);
public interface IStorageAccess
{   Task<GrantedTree?> PickTreeAsync(); IReadOnlyList<GrantedTree> PersistedTrees(); void Forget(GrantedTree tree);
    ISafDocuments Documents { get; } bool AllFilesGranted { get; } void RequestAllFiles(); event Action? Changed;
    IReadOnlyList<(string Path, string Name)> DiskRoots(); }
public interface ITransferKeepAlive { void Start(string text); void Update(string text); void Stop(); }
public sealed partial class ShellViewModel : ObservableObject
{   MobileTab Tab { get; set; }  object? Overlay { get; }   // viewer page VM when open
    bool HandleBack();          // true = handled; false = let Android finish the activity
    void OnBackgrounded();      // closes the viewer (and resolves any sheet it is waiting on as cancelled)
    Task OpenViewerAsync(ScreenViewerViewModel viewer); Task CloseViewerAsync(); }
public sealed class MobileDialogService : IDialogService   // sheets in MainView's overlay layer
{   bool CancelTop();  // resolves the top sheet as cancelled (false/null/Deny); used by back/background
}
```
- Back rules, in order:
  1. An open sheet → cancel it.
  2. The viewer open → `CloseViewerAsync` (fire and forget; the session ends with `Bye` within ScreenClient's own 1–2 s timeouts).
  3. Files tab with the active pane not at its root → up one folder.
  4. Files at its root, Queue or Settings → Sites.
  5. Sites → `false`.
- `HandleBack` never awaits network work on the UI thread. Back is wired through `TopLevel.BackRequested` (`e.Handled = shell.HandleBack()`).
- Not supported on the phone (host and AI prompts): `ApproveScreenAsync` → Deny, `ApproveAiClientAsync`/`ApproveAiWriteAsync` → Deny, `EditUserAsync` → null.

- [ ] **Step 1: Write the failing tests** (`[AvaloniaFact]`)

```csharp
[AvaloniaFact] public void Back_cancels_an_open_sheet_first()              // ConfirmAsync pending → HandleBack true → task result false
[AvaloniaFact] public async Task Back_closes_the_viewer_and_its_session()  // fake IScreenConnection disposed, Overlay null, within FakeTime 0
[AvaloniaFact] public void Back_in_files_goes_up_then_to_sites_then_exits() // path saf:k/a/b → saf:k/a → saf:k → root list → Sites → false
[AvaloniaFact] public void Back_from_queue_or_settings_goes_to_sites()
[AvaloniaFact] public async Task Background_closes_the_viewer_and_a_credentials_sheet_it_waits_on() // Review Focus 5: StartAsync completes
[AvaloniaFact] public void Host_and_ai_prompts_are_denied_on_the_phone()
[AvaloniaFact] public void Each_sheet_renders_its_title_and_buttons()      // Trust shows fingerprint; Conflict shows Overwrite/Resume/Rename/Skip
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.Mobile.Tests -c Release`
Expected: build FAIL (project/types missing)

- [ ] **Step 3: Implement** the project. `MobileApp` composes the services from `IPlatform`:
  `SiteStore(paths.Sites, platform.Secrets)`, `FileLog(paths.Logs)`, `AvaloniaUiDispatcher` (Ferry.App), and a new
  `Services/AvaloniaTicker.cs : ITicker` (DispatcherTimer, 500 ms). It also loads the Fluent theme + `avares://Ferry.App/Themes/Tokens.axaml` + mobile styles: 48 dp touch targets, radius 16 cards. Then `MainView` (content + bottom nav + overlay layer), `ShellViewModel`, `MobileDialogService` and the sheets. The Files tab content is a placeholder until Task 10.

- [ ] **Step 4: Run** `dotnet test tests/Ferry.Mobile.Tests -c Release` then `dotnet build Ferry.sln -c Release`. Expected: PASS, 0 warnings

- [ ] **Step 5: Commit** `feat(mobile): Ferry.Mobile shell, sheets and back-button rules`

---

### Task 9: Sites, site editor and the screen viewer page (Ferry.Mobile)

**Files:**
- Create: `src/Ferry.Mobile/Views/SitesView.axaml(.cs)`, `Views/Sheets/SiteEditorSheet.axaml(.cs)`, `Views/ViewerView.axaml(.cs)`, `Views/ZoomPanImage.cs`, `ViewModels/MobileComposition.cs`
- Modify: `src/Ferry.App/ViewModels/SiteEditorViewModel.cs` (add `PushAvailable`)
- Test: `tests/Ferry.Mobile.Tests/SitesTests.cs`, `tests/Ferry.Mobile.Tests/ViewerTests.cs`, `tests/Ferry.App.Tests/SiteEditorPushAvailableTests.cs`

**Interfaces:**
- Consumes: `SitesViewModel(store, dialogs, viewScreen)`, `SiteRowViewModel`, `ScreenViewerViewModel(target, connect, createDecoder, dialogs, ui, savePin, time, saveMuted, createAudio, log)`, `ShellViewModel.OpenViewerAsync`, `IPlatform`.
- Produces: `public bool PushAvailable { get; init; } = true;` on `SiteEditorViewModel`. When false, `IsValid` skips the PS5 staging/push-target rules, and the phone editor hides the staging, push and AI fields.
- Produces: `MobileComposition.ViewScreen(ScreenViewerTarget target, Action<string> savePin, Action<bool> saveMuted)`. It builds `ScreenClient(host, port, pin, trust, platform.DeviceKey, deviceName, wantAudio: true)`, then `ScreenViewerViewModel` with `platform.Decoder` and `platform.Audio`, then `shell.OpenViewerAsync`. It also calls `SetOrientation(Sensor)` and `SetFullScreen(true)`, and on close `SetOrientation(Portrait)` and `SetFullScreen(false)`.
- `ZoomPanImage`: shows a `WriteableBitmap`, pinch zooms (1×–4×), drag pans when zoomed, double-tap fits. Its `Show(DecodedFrame)` copies synchronously into the bitmap (the contract the pooled decoder buffers rely on, spec 5.5).

- [ ] **Step 1: Write the failing tests**

```csharp
[AvaloniaFact] public void A_ps5_card_has_browse_but_no_screen_button()
[AvaloniaFact] public void A_pc_card_has_browse_and_screen()
[Fact] public void A_ps5_site_saves_without_a_staging_folder_when_push_is_not_available()   // App test: PushAvailable=false → IsValid
[Fact] public void The_desktop_editor_still_requires_staging_for_a_ps5()                     // App test: default → invalid without staging
[AvaloniaFact] public void The_phone_editor_hides_push_staging_and_ai_fields()
// Owner note (2026-12-18): a PS5 site made on the phone (no staging folder) loads cleanly on the desktop — Push off,
// Browse works — and the desktop editor still requires a staging folder before Push can be enabled. App tests:
[Fact] public void A_phone_made_ps5_site_loads_on_the_desktop_with_push_off_and_browse_available()
[Fact] public void The_desktop_editor_requires_staging_before_push_can_be_enabled_on_a_phone_made_site()
[AvaloniaFact] public async Task Screen_opens_the_viewer_rotatable_full_screen_and_closing_restores_portrait() // FakePlatform records calls
[AvaloniaFact] public void The_viewer_copies_each_frame_before_returning()     // Show(frame) then mutate frame.Bgra → bitmap pixel unchanged
[AvaloniaFact] public void Viewer_states_render()                              // Connecting, Waiting, paused text, Ended with reason, mute shown only with sound
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.Mobile.Tests -c Release --filter "FullyQualifiedName~SitesTests|FullyQualifiedName~ViewerTests"` and `dotnet test tests/Ferry.App.Tests -c Release --filter "FullyQualifiedName~SiteEditorPushAvailableTests"`
Expected: FAIL / build FAIL

- [ ] **Step 3: Implement** the views, `PushAvailable`, `MobileComposition.ViewScreen` and `ZoomPanImage`. Pins and mutes are saved through `SiteStore.UpdateScreen`.

- [ ] **Step 4: Run the Mobile and App suites.** Expected: PASS

- [ ] **Step 5: Commit** `feat(mobile): sites, phone site editor and the screen viewer page`

---

### Task 10: Files (Phone | Remote), queue page, keep-alive (Ferry.Mobile)

**Files:**
- Create: `src/Ferry.Mobile/ViewModels/PhoneFilesPaneViewModel.cs`, `ViewModels/FilesViewModel.cs`, `ViewModels/TransferKeepAlive.cs`, `Views/FilesView.axaml(.cs)`, `Views/QueueView.axaml(.cs)`
- Test: `tests/Ferry.Mobile.Tests/FilesTests.cs`, `tests/Ferry.Mobile.Tests/KeepAliveTests.cs`

**Interfaces:**
- Consumes: `FilePaneViewModel` (abstract: `ListAsync`, `ParentOf`, `Combine`, `SplitPath`, `CreateDirectoryCoreAsync`, `RenameCoreAsync`, `DeleteCoreAsync`, `TransferVerb`), `ConnectionViewModel(..., local:)`, `RemotePaneViewModel`, `QueueViewModel`, `CompositeFileSystem`.
- Produces: `public sealed class PhoneFilesPaneViewModel(IDialogService dialogs, Func<CompositeFileSystem> fs) : FilePaneViewModel`
  - Path `""` lists the roots (name = `FsRoot.Name`), and `ParentOf(root)` = `""`.
  - Everything goes through the composite, and `TransferVerb` is "Upload".
  - `bool IsAtRoot` is true for `""`. `bool GoUp()` serves the back rules.
- Produces: `public sealed partial class FilesViewModel { bool ShowPhone { get; set; } PhoneFilesPaneViewModel Phone; RemotePaneViewModel Remote; QueueViewModel Queue; ConnectionViewModel Connection; Task OpenSiteAsync(Site site); Task UploadSelectedAsync(); Task DownloadSelectedAsync(); bool GoUp(); }`
  - Upload targets `Remote.Path`. Download targets `Phone.Path`, or the default download root when `Phone.Path == ""`.
  - It asks the composite whether a source is a folder (`Stat(p)?.IsFolder`) to choose between folder and file upload.
- Produces: `public sealed class TransferKeepAlive(ITransferKeepAlive platform, TimeProvider time)`, with `void Update(int running, long done, long total)` called on each queue tick:
  - It starts when `running > 0`, with text `$"Ferry · {running} transfer(s) · {pct} %"` (`"transfer"` when 1).
  - Updates are at most once per second.
  - It stops 10 s after `running` drops to 0, and starts again if work comes back before then (no stop).

- [ ] **Step 1: Write the failing tests**

```csharp
[AvaloniaFact] public async Task The_phone_pane_lists_roots_then_folders_through_the_composite()
[AvaloniaFact] public async Task Download_lands_in_the_phone_folder_shown()            // in-memory remote + composite; file appears in saf root backend
[AvaloniaFact] public async Task Upload_of_a_phone_folder_walks_it_through_the_composite()
[AvaloniaFact] public void The_switch_shows_one_pane_and_its_action()                  // Phone → "Upload", Remote → "Download to Phone"
[AvaloniaFact] public async Task Long_press_starts_multi_select_and_download_takes_all_selected()
[AvaloniaFact] public async Task A_revoked_root_fails_the_item_with_the_access_message() // Review Focus 2 (queue row text)
[Fact] public void Keep_alive_starts_updates_once_a_second_and_stops_ten_seconds_after_idle()  // FakeTimeProvider
[Fact] public void Work_returning_within_ten_seconds_keeps_the_service_running()
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.Mobile.Tests -c Release --filter "FullyQualifiedName~FilesTests|FullyQualifiedName~KeepAliveTests"`
Expected: build FAIL

- [ ] **Step 3: Implement** the panes, the switch, the touch-sized queue rows (pause/resume/cancel/retry from `QueueViewModel`) and the keep-alive. Wire `ShellViewModel`'s Files back rule to `FilesViewModel.GoUp()`.

- [ ] **Step 4: Run the Mobile suite.** Expected: PASS

- [ ] **Step 5: Commit** `feat(mobile): Files with Phone|Remote panes over phone storage, queue page, transfer keep-alive`

---

### Task 11: Settings, phone storage composer, Device check (Ferry.Mobile)

**Files:**
- Create: `src/Ferry.Mobile/Services/MobileSettings.cs`, `Services/PhoneStorage.cs`, `ViewModels/PhoneSettingsViewModel.cs`, `ViewModels/DeviceCheckViewModel.cs`, `Services/DeviceChecks.cs`, `Views/SettingsView.axaml(.cs)`, `Views/DeviceCheckView.axaml(.cs)`
- Test: `tests/Ferry.Mobile.Tests/PhoneStorageTests.cs`, `tests/Ferry.Mobile.Tests/DeviceCheckTests.cs`, `tests/Ferry.Mobile.Tests/MobileSettingsTests.cs`

**Interfaces:**
- Produces: `public sealed record MobileSettings(string? DeviceName, string? DefaultDownloadRoot, IReadOnlyList<GrantedTree> Trees)` with `Load(string path)` / `Save(string path)`. It holds JSON only and no secrets. A damaged file means defaults.
- Produces: `public sealed class PhoneStorage(IStorageAccess access, Func<MobileSettings> settings)` with `CompositeFileSystem Current()`:
  - It rebuilds when `access.Changed` fires.
  - Roots are the trees that are still persisted (`SafFileSystem("saf:"+Key, Uri, access.Documents)`), plus `DiskRoots()` as `LocalDiskFileSystem` roots only while `AllFilesGranted`.
  - A tree in the settings but no longer persisted is dropped from both (Review Focus 2).
- Produces: `public sealed record CheckResult(string Name, bool Passed, string Detail);` and `public static class DeviceChecks` with:
  - `CheckResult Signer(IDeviceSigner s)`: sign a random nonce, then `DeviceIdentity.Verify`.
  - `CheckResult Sealer(ISecretStore s)`: set, get and remove `"device-check"`.
  - `CheckResult Storage(IFileSystem fs, string folder)`: write 1 MiB, read it back, `OpenWriteAt(512 KiB)` (or note "no resume here, restarts from 0" on `ResumeNotSupportedException`), rename, delete.
  - `CheckResult Decoder(Func<IScreenDecoder> d, byte[] clip)`: decode the clip, then check 320×240 and the centre pixel within ±12 of `5F E3 C0`.
  - `Task<CheckResult> Tone(Func<IAudioOutput> a, TimeProvider t)`: 1 s of 440 Hz at 20% amplitude, passing when `read` was pulled.
  - `CheckResult Permissions(IReadOnlyList<string> declared)`: fails when any of `android.permission.RECORD_AUDIO`, `android.permission.CAMERA`, `android.permission.FOREGROUND_SERVICE_MEDIA_PROJECTION` or `android.permission.FOREGROUND_SERVICE_MICROPHONE` is present.
- `Detail` never contains the signature, secret or file bytes.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Storage_roots_follow_granted_trees_and_all_files()          // grant/revoke via fake access + Changed
[Fact] public void A_tree_revoked_in_system_settings_disappears_from_the_roots()
[Fact] public void Settings_round_trip_and_a_damaged_file_gives_defaults()
[Fact] public void Signer_check_passes_with_a_good_signer_and_fails_with_a_wrong_key()
[Fact] public void Storage_check_reports_restart_instead_of_failing_without_rw()
[Fact] public void Decoder_check_fails_on_the_wrong_size_or_colour()           // fake decoder returning a red 320x240 frame → fail
[Fact] public void Permission_check_flags_record_audio_and_camera()
[Fact] public void No_check_detail_contains_secret_or_signature_bytes()
[AvaloniaFact] public void Settings_page_shows_all_files_switch_trees_and_device_check()
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Ferry.Mobile.Tests -c Release --filter "FullyQualifiedName~PhoneStorageTests|FullyQualifiedName~DeviceCheckTests|FullyQualifiedName~MobileSettingsTests"`
Expected: build FAIL

- [ ] **Step 3: Implement** the settings, `PhoneStorage`, the six checks and both pages. Settings → *Share log* calls a platform share hook. Add `void ShareFile(string path)` to `IPlatform`, and to `FakePlatform` in this task.

- [ ] **Step 4: Run the Mobile suite, then** `dotnet test Ferry.sln -c Release`. Expected: PASS

- [ ] **Step 5: Commit** `feat(mobile): settings, phone storage roots and the Device check page`

---

### Task 12: `Ferry.Android` head — project, manifest, activity, fixed build command — owner addition 4

**Precondition:** `dotnet workload list` shows `android`; otherwise stop and ask the owner.

**Files:**
- Create: `src/Ferry.Android/Ferry.Android.csproj`, `AndroidManifest.xml`, `MainActivity.cs`, `AndroidPlatform.cs` (stub members throw `NotImplementedException` until Task 13/14, except `Paths`, `DefaultDeviceName`, `DeclaredPermissions`, `SetOrientation`, `SetFullScreen`, `ShareFile`), `Resources/xml/data_extraction_rules.xml`, `Resources/mipmap-*/` (Ferry logo from `src/Ferry.App/Assets`)
- Test: `tests/Ferry.Mobile.Tests/ManifestTests.cs`

**Interfaces:**
- csproj:
  - `TargetFramework` = `net10.0-android`, `SupportedOSPlatformVersion` 30, `OutputType` Exe.
  - `ApplicationId` = `io.github.acidzloco.ferry`, `ApplicationDisplayVersion` = `$(Version)`, `ApplicationVersion` = 1100.
  - `AndroidPackageFormat` apk, `TrimMode` partial.
  - It references Ferry.Mobile and `Avalonia.Android` 12.2.2.
  - Target `PublishTestApk` (`AfterTargets="SignAndroidPackage"`, `Condition="'$(Configuration)'=='Release'"`) copies `$(ApplicationId)-Signed.apk` to `$(MSBuildThisFileDirectory)..\..\publish\android-0.11.0\Ferry-$(Version).apk` and writes `<file>.sha256` as `<hex> *Ferry-<version>.apk` via MSBuild `GetFileHash` (SHA256). If `dotnet build` doesn't run `SignAndroidPackage`, hook the target the build does run and ledger it; the command itself stays fixed.
- Manifest:
  - Only the Global Constraints permissions.
  - `allowBackup="false"`, `android:dataExtractionRules`.
  - The activity is portrait with `configChanges` for orientation/screenSize. A `foregroundServiceType="dataSync"` service is declared (class from Task 14).
- `MainActivity : AvaloniaMainActivity<MobileApp>`:
  - It wires `AndroidPlatform` into `MobileApp`.
  - `OnStop` calls `shell.OnBackgrounded()`.
  - `BackRequested` is wired in Ferry.Mobile (Task 8), so nothing extra is needed here.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact] public void The_manifest_never_asks_for_the_microphone_camera_or_screen_capture()
{   var xml = XDocument.Load(RepoFile("src/Ferry.Android/AndroidManifest.xml"));
    var perms = xml.Descendants("uses-permission").Select(e => (string)e.Attribute(AndroidNs + "name")!).ToList();
    Assert.DoesNotContain(perms, p => p is "android.permission.RECORD_AUDIO" or "android.permission.CAMERA"
        or "android.permission.FOREGROUND_SERVICE_MEDIA_PROJECTION" or "android.permission.FOREGROUND_SERVICE_MICROPHONE");
    Assert.All(perms, p => Assert.Contains(p, Allowed)); }  // Allowed = Global Constraints list
[Fact] public void Backup_is_off()
```

- [ ] **Step 2: Run to verify it fails** — `dotnet test tests/Ferry.Mobile.Tests -c Release --filter "FullyQualifiedName~ManifestTests"` → FAIL (file missing)

- [ ] **Step 3: Implement** the head as specified above.

- [ ] **Step 4: Verify**
  - `dotnet test tests/Ferry.Mobile.Tests -c Release --filter "FullyQualifiedName~ManifestTests"` → PASS
  - `dotnet build src/Ferry.Android -c Release` → 0 warnings, and `publish\android-0.11.0\Ferry-0.11.0.apk` plus `.sha256` exist with a matching hash.
  - `C:\Android\sdk\build-tools\36.0.0\aapt2.exe dump permissions publish\android-0.11.0\Ferry-0.11.0.apk` lists no forbidden permission. Record its output in the ledger.
  - Ledger every third-party trim warning ID that had to be `NoWarn`ed in the head (head only).

- [ ] **Step 5: Commit** `feat(android): Android head, manifest without mic/camera, fixed build command writing the APK + SHA-256`

---

### Task 13: Keystore and storage glue (Ferry.Android)

**Files:**
- Create: `src/Ferry.Android/Platform/KeystoreSealer.cs`, `Platform/KeystoreDeviceSigner.cs`, `Platform/AndroidSafDocuments.cs`, `Platform/AndroidStorageAccess.cs`
- Modify: `src/Ferry.Android/AndroidPlatform.cs` (`Secrets = new SealedSecretFile(paths.Secrets, new KeystoreSealer())`, `DeviceKey`, `Storage`)

**Interfaces:**
- `KeystoreSealer : ISealer`: AndroidKeyStore AES-256-GCM key, alias `ferry-secrets`, created on first use, non-exportable, no user-auth binding. Format = 12-byte IV + ciphertext+tag. A wrong key or tamper → `CryptographicException`.
- `KeystoreDeviceSigner : IDeviceSigner`:
  - AndroidKeyStore EC `secp256r1`, alias `ferry-screen-device`, `PURPOSE_SIGN`, `DIGEST_SHA256`. Try `setIsStrongBoxBacked(true)` first and fall back on `StrongBoxUnavailableException`.
  - `PublicKey` = `certificate.PublicKey.GetEncoded()` (SPKI DER).
  - `Sign` = `Signature("SHA256withECDSA")` over `ChannelBinding.SignedData(...)`, then `EcdsaSignature.DerToP1363`.
- `AndroidSafDocuments : ISafDocuments` over `ContentResolver` + `DocumentsContract`:
  - Children are queried with the columns id, name, mime, size, last-modified and flags.
  - `Open` modes map to `"r","w","wt","wa","rw"` through `OpenFileDescriptor`. A `FileNotFoundException` on `"rw"` → `NotSupportedException`.
  - `Java.Lang.SecurityException` → `UnauthorizedAccessException`.
- `AndroidStorageAccess : IStorageAccess`:
  - `PickTreeAsync` = `ACTION_OPEN_DOCUMENT_TREE` plus `TakePersistableUriPermission` (read|write). `Key` = the first 8 hex characters of the SHA-256 of the URI.
  - `PersistedTrees` comes from `ContentResolver.PersistedUriPermissions`.
  - `AllFilesGranted` = `Environment.IsExternalStorageManager`. `RequestAllFiles` opens `ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION` for the package.
  - `Changed` is raised on activity resume.
  - `DiskRoots` = `/storage/emulated/0` ("Phone storage") plus any mounted SD volume path ("SD card").

- [ ] **Step 1: Build check** — `dotnet build src/Ferry.Android -c Release`. Expected: 0 warnings; APK and hash refreshed.
- [ ] **Step 2: Shared-logic tests still green** — `dotnet test Ferry.sln -c Release`. Expected: PASS
- [ ] **Step 3: Ledger** the device-check items this task's code serves (1 signer, 2 sealer, 3 storage) as "owner device check pending".
- [ ] **Step 4: Commit** `feat(android): Keystore sealer and device key, SAF documents and storage access`

---

### Task 14: Video, sound and transfer service glue (Ferry.Android)

**Files:**
- Create: `src/Ferry.Android/Platform/MediaCodecDecoder.cs`, `Platform/AudioTrackOutput.cs`, `Platform/TransferService.cs`, `Platform/AndroidKeepAlive.cs`
- Modify: `src/Ferry.Android/AndroidPlatform.cs` (`Decoder`, `Audio`, `KeepAlive`), `AndroidManifest.xml` (service class name)

**Interfaces:**
- `MediaCodecDecoder : IScreenDecoder`:
  - Uses `video/avc` with `KEY_LOW_LATENCY = 1`, configured with csd-0/csd-1 from `AnnexB.ParameterSets` of the first keyframe. Input goes through `KeyframeGate`.
  - Output goes to an `ImageReader(w, h, RGBA_8888, 3)` surface and is copied with `PixelSwizzle` into one of 3 pooled BGRA buffers.
  - `Decode` waits for output up to 50 ms and otherwise returns null.
  - A config size change → recreate. A `CodecException` → reset the gate and recreate. Three in a row → throw `IOException("This phone can't decode the host's video.")`.
- `AudioTrackOutput : IAudioOutput`:
  - `AudioTrack.Builder` with USAGE_MEDIA, CONTENT_TYPE_MUSIC, 48 kHz, stereo, PCM16, `PERFORMANCE_MODE_LOW_LATENCY`, MODE_STREAM. A `PcmPump` writes blocking.
  - `LatencyMs` = bufferSizeInFrames × 1000 / 48000.
  - Audio focus `AUDIOFOCUS_GAIN`: a loss sets a local mute flag that is not saved, and a gain clears it unless the user muted.
  - No output device → `AudioUnavailableException`.
- `TransferService`: foreground service of type `dataSync` with notification channel "Transfers". The notification tap opens the Queue tab. It holds a `WifiLock(WIFI_MODE_FULL_HIGH_PERF)` and a partial `WakeLock`, released in `OnDestroy`.
- `AndroidKeepAlive : ITransferKeepAlive`: start/update/stop the service. The first `Start` asks for `POST_NOTIFICATIONS` (API 33+). A system stop (`onTimeout`, Android 15) pauses running items via the queue.

- [ ] **Step 1: Build check** — `dotnet build src/Ferry.Android -c Release`. Expected: 0 warnings; APK + hash refreshed; `aapt2 dump permissions` unchanged (no forbidden permission).
- [ ] **Step 2: Shared-logic tests still green** — `dotnet test Ferry.sln -c Release`. Expected: PASS
- [ ] **Step 3: Ledger** device-check items 4 (decoder), 5 (tone) and the owner checklist rows 6–8 as pending.
- [ ] **Step 4: Commit** `feat(android): MediaCodec decoder, AudioTrack output (no mic), dataSync transfer service`

---

### Task 15: Version 0.11.0, docs, notices, screenshots, final build

**Files:**
- Modify: `Directory.Build.props` (`<Version>0.11.0</Version>`), `tests/Ferry.App.Tests/VersionTests.cs` (`Version_is_0_11_0`), `README.md` (Android section: build command, install, Device check, the checklist "Android (on the phone)" from spec section 8, prerequisites), `AUDIT.md` (map rows for Ferry.Mobile / Ferry.Android / Storage SAF / Sealed secrets; threat items: SAF escape, Keystore keys, manifest permissions, revoked trees, FTPS reuse), `SECURITY.md` (Android in scope; sideload only), `THIRD_PARTY_NOTICES.md` (Avalonia.Android and every new transitive package in the head, e.g. `Xamarin.AndroidX.*` — Apache-2.0 text already present; list each with its licence)
- Create: `tests/Ferry.Mobile.Tests/ScreenshotTests.cs` → `docs/screenshots/android-*.png`

- [ ] **Step 1: Failing version test** — rename to `Version_is_0_11_0` with `"0.11.0"` → run → FAIL; bump `Directory.Build.props` → PASS.
- [ ] **Step 2: Screenshots** — Sites, Files (Phone and Remote), Queue, Settings, Device check, site editor (PS5), viewer (landscape), rendered off-screen at 412×915 DIP × 2.625 (viewer 915×412) when `FERRY_SCREENSHOTS` is set; check each image by eye.
- [ ] **Step 3: Notices** — list the head's package graph (`dotnet list src/Ferry.Android package --include-transitive`); every package gets its licence line; Apache-2.0 NOTICE files included if present.
- [ ] **Step 4: Final verification**
  - `dotnet build Ferry.sln -c Release` → 0 warnings
  - `dotnet test Ferry.sln -c Release` → all green (report Screen/Core/App/Mobile counts)
  - `dotnet list Ferry.sln package --vulnerable --include-transitive` and `dotnet list src/Ferry.Android package --vulnerable --include-transitive` → none
  - `dotnet build src/Ferry.Android -c Release` → `publish\android-0.11.0\Ferry-0.11.0.apk` + `.sha256` match
  - `aapt2 dump permissions` → allowed list only
- [ ] **Step 5: Commit** `docs: Ferry for Android (README, AUDIT, SECURITY, notices), version 0.11.0`

---

After Task 15: one fresh Opus reviewer on the whole branch (`git merge-base main HEAD`..HEAD), then ONE fix pass (each fix RED→GREEN, suite green). Then the build + test report with rulings, deferred minors, APK path + SHA-256 and the owner's device checklist (spec section 8). No merge or tag until the owner has verified on the phone.
