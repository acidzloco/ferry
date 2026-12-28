using System.Net;

namespace Ferry.Core.Server;

/// <summary>A sign-in that worked or one that was refused.</summary>
public enum FtpSignInResult { SignedIn, Refused }

/// <summary>
/// One sign-in attempt on the FTP server, for the Logbook. <paramref name="Detail"/>: "TLS" or "plain" for a
/// sign-in; a short fixed reason for a refusal ("login incorrect", "shared folder not allowed", "account already in
/// use", "untrusted network", "too many connections") — never the password, a share code or a folder on this PC.
/// Reporting only: the server's replies and behaviour are unchanged.
/// </summary>
public sealed record FtpSignInReport(FtpSignInResult Result, string? User, IPAddress From, string? Detail = null);

/// <summary>
/// A file the FTP server moved: <paramref name="Upload"/> is a client writing it here (download is the other way),
/// <paramref name="Path"/> is the client's own (virtual) path — never the real folder on this PC —
/// <paramref name="Bytes"/> what actually moved and <paramref name="Ok"/> whether it finished. Reporting only.
/// </summary>
public sealed record FtpTransferReport(string User, IPAddress From, string Path, bool Upload, long Bytes, bool Ok);
