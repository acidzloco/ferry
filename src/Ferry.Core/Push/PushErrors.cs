using FluentFTP.Exceptions;

namespace Ferry.Core.Push;

/// <summary>The PS5 refused the site's login (530/534): a configuration problem, never retried as "offline".</summary>
public sealed class LoginRefusedException(string reply, Exception inner) : Exception($"login refused: {reply}", inner)
{
    public string Reply { get; } = reply;
}

/// <summary>The PS5 won't let Ferry create or write in the push target folder (missing and MKD refused, or STOR
/// refused at the start of a file): Push pauses for that site.</summary>
public sealed class TargetFolderProblemException(string reply, Exception? inner) : Exception($"target folder problem: {reply}", inner)
{
    public string Reply { get; } = reply;
}

internal static class FtpReplies
{
    /// <summary>"550 Permission denied." from the first FTP command error in the chain, or null.</summary>
    public static string? Of(Exception? e, params string[] codes)
    {
        for (; e != null; e = e.InnerException)
            if (e is FtpCommandException f && (codes.Length == 0 || codes.Contains(f.CompletionCode)))
                return $"{f.CompletionCode} {f.Message}".Trim();
        return null;
    }
}
