# Third-party notices

Ferry is MIT-licensed and uses the following packages, all under the MIT License. None of their code is copied into
Ferry's sources; they are referenced as NuGet packages. Each package's full license text ships inside its NuGet package
and at the URLs below.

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

Remote screen is Ferry's own code. It does not contain code from RustDesk, Moonlight / moonlight-common-c, chiaki or
any other AGPL/GPL project; it uses Windows APIs (DXGI Desktop Duplication, Media Foundation) directly or through the
MIT-licensed Vortice bindings above. The H.264 encoders/decoders are the ones Windows ships (Media Foundation);
Ferry bundles no codec.

Checked with `dotnet list package --vulnerable --include-transitive`: no known vulnerable packages (2026-12-16).
