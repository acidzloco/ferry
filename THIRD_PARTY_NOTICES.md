# Third-party notices

Ferry is MIT-licensed and uses the following packages, under the MIT and BSD-3-Clause licenses. None of their code is
copied into Ferry's sources; they are referenced as NuGet packages. Each package's full license text ships inside its
NuGet package and at the URLs below; the BSD-3-Clause text of Concentus is reproduced in full at the end of this file,
as that license asks. This file ships next to Ferry.exe.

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
| Concentus | 2.2.3 | BSD-3-Clause (full text below) | Remote screen sound: Opus encode/decode, pure managed C# port of the Opus reference library (no native code used) — https://github.com/lostromb/concentus |

Remote screen is Ferry's own code. It does not contain code from RustDesk, Moonlight / moonlight-common-c, chiaki or
any other AGPL/GPL project; it uses Windows APIs (DXGI Desktop Duplication, Media Foundation) directly or through the
MIT-licensed Vortice bindings above. The H.264 encoders/decoders are the ones Windows ships (Media Foundation);
Ferry bundles no codec.

Remote screen sound captures only what the PC plays (WASAPI loopback of the default output device); Ferry never opens
a microphone.

Checked with `dotnet list package --vulnerable --include-transitive`: no known vulnerable packages (2026-12-16).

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
