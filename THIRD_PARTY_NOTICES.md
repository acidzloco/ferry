# Third-party notices

Ferry is MIT-licensed and uses the following packages, under the MIT, BSD-3-Clause and Apache-2.0 licenses. None of
their code is copied into Ferry's sources; they are referenced as NuGet packages. Each package's full license text ships
inside its NuGet package and at the URLs below; the BSD-3-Clause text of Concentus and the Apache-2.0 text of the MCP
C# SDK and ZXing.Net are reproduced in full at the end of this file, as those licenses ask.

**Apache-2.0 components in an MIT app:** Ferry is MIT-licensed; it includes two Apache-2.0 components, the MCP C# SDK
(`ModelContextProtocol.Core`) and ZXing.Net, both used unmodified. Neither package ships a NOTICE file (checked in the
2.4.1 and 0.16.11 nupkg). This file ships next to Ferry.exe.

| Package | Version | License | Used for |
|---|---|---|---|
| Avalonia (+ Avalonia.Desktop, Avalonia.Fonts.Inter) | 12.2.2 | MIT | UI framework |
| FluentAvaloniaUI | 3.1.0 | MIT | Fluent-style controls |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | MVVM helpers |
| FluentFTP | 55.1.0 | MIT | FTP/FTPS client |
| SSH.NET (+ BouncyCastle.Cryptography 2.7.0, MIT) | 2026.0.1 | MIT | SFTP client |
| System.Security.Cryptography.ProtectedData | 11.0.1 | MIT | DPAPI secret store (Windows) |
| Vortice.Direct3D11, Vortice.DXGI (+ Vortice.DirectX 3.9.0, Vortice.Mathematics 2.1.0) | 3.9.0 | MIT | Remote screen: DXGI Desktop Duplication capture (Windows) — https://github.com/amerkoleci/Vortice.Windows |
| Vortice.MediaFoundation | 3.9.0 | MIT | Remote screen: H.264 encode/decode through Windows Media Foundation — https://github.com/amerkoleci/Vortice.Windows |
| SharpGen.Runtime, SharpGen.Runtime.COM | 2.4.2-beta (pulled in by Vortice 3.9.0) | MIT | COM interop runtime used by Vortice — https://github.com/SharpGenTools/SharpGenTools |
| NAudio.Wasapi, NAudio.Core | 3.3.0 | MIT (© Mark Heath) | Remote screen sound: WASAPI loopback of the output device and playback (Windows) — https://github.com/naudio/NAudio |
| ModelContextProtocol.Core | 2.4.1 | Apache-2.0 (© Model Context Protocol a Series of LF Projects, LLC.; full text below) | AI helpers: the MCP server side (official C# SDK) — https://github.com/modelcontextprotocol/csharp-sdk |
| Microsoft.Extensions.AI.Abstractions (10.11.0), Microsoft.Extensions.Logging.Abstractions, System.Net.ServerSentEvents (10.0.14) | (pulled in by ModelContextProtocol.Core) | MIT | Used by the MCP SDK |
| ZXing.Net | 0.16.11 | Apache-2.0 (© Michael Jahn and the ZXing authors; full text below) | Pairing: draws and reads the QR code — https://github.com/micjahn/ZXing.Net |
| Concentus | 2.2.3 | BSD-3-Clause (full text below) | Remote screen sound: Opus encode/decode, pure managed C# port of the Opus reference library (no native code used) — https://github.com/lostromb/concentus |

**Map data:** the coastline on the Overview is made with Natural Earth (1:10m countries, public domain) by
`tools/make_malaysia_map.py` — https://www.naturalearthdata.com

Remote screen is Ferry's own code. It does not contain code from RustDesk, Moonlight / moonlight-common-c, chiaki or
any other AGPL/GPL project; it uses Windows APIs (DXGI Desktop Duplication, Media Foundation) directly or through the
MIT-licensed Vortice bindings above. The H.264 encoders/decoders are the ones Windows ships (Media Foundation);
Ferry bundles no codec.

**Apps Ferry can start (not bundled, not shipped, no code included):** the **Play** button on a card only launches a
program you already installed on the same PC (or, later, on the phone) and passes nothing to it. If the app is not
installed the button stays off. These are other people's projects under their own licences:

| App | Project | Licence | What Ferry does |
|---|---|---|---|
| Moonlight | https://github.com/moonlight-stream/moonlight-qt | GPL-3.0 | starts the installed `Moonlight.exe` |
| **chiaki-ng** | https://github.com/chiaki-ng/chiaki-ng | AGPL-3.0 | starts the installed `chiaki.exe` for a PS5 site's **Play** |
| **Orbit Play** | https://github.com/saawant12/orbit-play-ps5 | AGPL-3.0 (app), GPL-3.0-or-later (PS5 helper) | starts the installed `OrbitPlay.exe` for a PS5 site's **Play** (opt-in: never picked automatically while another PS5 client is installed) |
| PXPlay | https://github.com/streamingdv/PSPlay-Application-Hosting | paid licence, its own EULA | starts the installed `PXPlay.exe` for a PS5 site's **Play** (and its Android app on the phone) |
| PS Remote Play | Sony Interactive Entertainment | Sony's terms | starts the installed `RemotePlay.exe` |
| RustDesk | https://github.com/rustdesk/rustdesk | AGPL-3.0 | starts the installed `rustdesk.exe` from a PC card's **RustDesk** button |

Ferry never downloads, bundles, modifies or redistributes any of them, and shows no official logos. A PS5 card's **Play**
starts one of the installed clients; when more than one is installed a small **▾** next to it picks which. For the
console-side setup of chiaki-ng (offline account activation, account id, Remote Play PIN) see
[`docs/PS5-REMOTE-PLAY.md`](docs/PS5-REMOTE-PLAY.md). Orbit Play is an alternative client (beta): its account setup is
experimental and can break saves — do not use it on the profile that owns your save data.

Remote screen sound captures only what the PC plays (WASAPI loopback of the default output device); Ferry never opens
a microphone.

Checked with `dotnet list package --vulnerable --include-transitive`: no known vulnerable packages (2026-12-16).

## Ferry for Android (the APK)

The Android app (`src/Ferry.Android`, test APK `Ferry-<version>.apk`) uses the packages above that the shared code needs
(Avalonia, CommunityToolkit.Mvvm, FluentFTP, SSH.NET + BouncyCastle, Concentus, …) plus the ones below, which only the
APK contains. The full list comes from `dotnet list src/Ferry.Android package --include-transitive`. The app shows this
file and the native-library notices under Settings → Notices.

**Apache-2.0 components in an MIT app:** the `Xamarin.AndroidX.*`, `Xamarin.Kotlin*`, `Xamarin.KotlinX.*`,
`Xamarin.Google.Guava.ListenableFuture`, `Xamarin.JSpecify` and `Xamarin.Jetbrains.Annotations` packages are Microsoft's
MIT-licensed .NET bindings around Google's, JetBrains' and the JSpecify authors' Apache-2.0 Java/Kotlin libraries, used
unmodified. The NOTICE each binding package ships (`THIRD-PARTY-NOTICES.txt`) is the Apache License 2.0 text, reproduced
in full at the end of this file.

**Native graphics libraries:** `SkiaSharp.NativeAssets.Android` and `HarfBuzzSharp.NativeAssets.Android` (MIT,
© Microsoft) contain native builds of Skia (BSD-3-Clause), HarfBuzz (Old MIT), FreeType (FreeType License), libpng,
expat, ICU, the DNG SDK, libjpeg-turbo, libwebp, zlib and others. Their notices, as shipped in those packages, are in
[`docs/notices/SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt`](docs/notices/SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt)
and inside the app. The Windows build uses the Windows builds of the same SkiaSharp/HarfBuzzSharp packages (through
Avalonia), and the same notices apply to it.

| Package | Version | License | Used for |
|---|---|---|---|
| Avalonia.Android | 12.2.2 | MIT | Avalonia on Android (activity, input, rendering surface) |
| HarfBuzzSharp.NativeAssets.Android | 8.3.1.3 | MIT | HarfBuzz text shaping, native arm64 library (notices above) |
| SkiaSharp.NativeAssets.Android | 3.119.4 | MIT | Skia graphics, native arm64 library (notices above) |
| Xamarin.AndroidX.Activity | 1.12.4.1 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Annotation | 1.9.1.7 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Annotation.Experimental | 1.5.1.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Annotation.Jvm | 1.9.1.7 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.AppCompat | 1.7.1.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.AppCompat.AppCompatResources | 1.7.1.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Arch.Core.Common | 2.2.0.20 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Arch.Core.Runtime | 2.2.0.20 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Collection | 1.5.0.5 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Collection.Jvm | 1.5.0.5 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Compose.Runtime.Annotation | 1.10.4.1 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Compose.Runtime.Annotation.Android | 1.10.4.1 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Concurrent.Futures | 1.3.0.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Core | 1.17.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Core.Core.Ktx | 1.17.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Core.ViewTree | 1.0.0.5 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.CursorAdapter | 1.0.0.36 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.CustomView | 1.2.0.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.DocumentFile | 1.1.0.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.DrawerLayout | 1.2.0.20 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Emoji2 | 1.6.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Emoji2.ViewsHelper | 1.6.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Fragment | 1.8.9.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Interpolator | 1.0.0.36 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Lifecycle.Common | 2.10.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Lifecycle.Common.Jvm | 2.10.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Lifecycle.LiveData.Core | 2.10.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Lifecycle.Process | 2.10.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Lifecycle.Runtime | 2.10.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Lifecycle.Runtime.Android | 2.10.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Lifecycle.ViewModel | 2.10.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Lifecycle.ViewModel.Android | 2.10.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Lifecycle.ViewModelSavedState | 2.10.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Lifecycle.ViewModelSavedState.Android | 2.10.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Loader | 1.1.0.36 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.NavigationEvent | 1.0.2.1 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.NavigationEvent.Android | 1.0.2.1 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.ProfileInstaller.ProfileInstaller | 1.4.1.7 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.ResourceInspection.Annotation | 1.0.1.24 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.SavedState | 1.4.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.SavedState.SavedState.Android | 1.4.0.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Startup.StartupRuntime | 1.2.0.7 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Tracing.Tracing | 1.3.0.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Tracing.Tracing.Android | 1.3.0.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.VectorDrawable | 1.2.0.10 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.VectorDrawable.Animated | 1.2.0.10 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.VersionedParcelable | 1.2.1.5 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.ViewPager | 1.1.0.6 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Window | 1.5.1.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Window.WindowCore | 1.5.1.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.AndroidX.Window.WindowCore.Jvm | 1.5.1.2 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.Google.Guava.ListenableFuture | 1.0.0.31 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.JSpecify | 1.0.0.6 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.Jetbrains.Annotations | 26.1.0.1 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.Kotlin.StdLib | 2.3.10.1 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.KotlinX.Coroutines.Android | 1.10.2.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.KotlinX.Coroutines.Core | 1.10.2.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.KotlinX.Coroutines.Core.Jvm | 1.10.2.3 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.KotlinX.Serialization.Core | 1.10.0.1 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |
| Xamarin.KotlinX.Serialization.Core.Jvm | 1.10.0.1 | MIT AND Apache-2.0 (bindings MIT; Java/Kotlin library Apache-2.0) | Pulled in by Avalonia.Android (AppCompat, DocumentFile, Window) |

The phone uses the platform's own MediaCodec for H.264 and AudioTrack for sound; Ferry bundles no codec and never
opens the microphone on the phone either. The camera (Camera2) runs only while the pairing scanner is open.


## Concentus 2.2.3 — BSD-3-Clause

```
Copyright (c) by various holding parties, including (but not limited to): 
Skype Limited, Xiph.Org Foundation, CSIRO, Microsoft Corporation,
Jean-Marc Valin, Gregory Maxwell, Mark Borgerding, Timothy B. Terriberry,
Logan Stromberg. All rights are reserved by their respective holders.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this
  list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice,
  this list of conditions and the following disclaimer in the documentation
  and/or other materials provided with the distribution.

* Neither the name of Internet Society, IETF or IETF Trust, nor the
   names of specific contributors, may be used to endorse or promote
   products derived from this software without specific prior written
   permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.


This repository and its redistributable packages contain independently compiled
versions of the Opus C reference library, which is maintained by Xiph.org and the
Opus open-source contributors. The source code for these libraries is freely available
at https://gitlab.xiph.org/xiph/opus/-/tags/v1.5.2, and all binaries are being
redistributed to you under the same terms of the general Opus license dictated above.
```

## Apache License 2.0 — ModelContextProtocol.Core 2.4.1, ZXing.Net 0.16.11, and the NOTICE of the Android binding packages above

© Model Context Protocol a Series of LF Projects, LLC.
https://github.com/modelcontextprotocol/csharp-sdk

```
                                 Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS

   APPENDIX: How to apply the Apache License to your work.

      To apply the Apache License to your work, attach the following
      boilerplate notice, with the fields enclosed by brackets "[]"
      replaced with your own identifying information. (Don't include
      the brackets!)  The text should be enclosed in the appropriate
      comment syntax for the file format. We also recommend that a
      file or class name and description of purpose be included on the
      same "printed page" as the copyright notice for easier
      identification within third-party archives.

   Copyright [yyyy] [name of copyright owner]

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.
```
