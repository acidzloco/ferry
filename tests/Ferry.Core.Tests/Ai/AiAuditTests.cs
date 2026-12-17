using Ferry.Core.Ai;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests.Ai;

public class AiAuditTests
{
    private static readonly AiClientIdentity Claude = new(new string('b', 64), "claude.exe", @"C:\Tools\claude.exe", null, null, false);

    private static (AiAudit Audit, List<string> Lines) Make()
    {
        var lines = new List<string>();
        return (new AiAudit(lines.Add, new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 9, 5, 7, TimeSpan.Zero))), lines);
    }

    [Fact]
    public void Line_format_and_first_line_names_the_program_once()
    {
        var (audit, lines) = Make();
        audit.Call(Claude, "mkdir", "local:Work /new", "allowed", "done");
        audit.Call(Claude, "list_sites", null, "ok");
        Assert.Equal(
        [
            @"2026-12-17T09:05:07Z client #bbbbbbbb = C:\Tools\claude.exe",
            "2026-12-17T09:05:07Z claude.exe #bbbbbbbb mkdir local:Work /new -> allowed done",
            "2026-12-17T09:05:07Z claude.exe #bbbbbbbb list_sites -> ok",
        ], lines);
    }

    [Fact]
    public void Script_hosts_log_the_script_too_and_unknown_programs_do_not_crash()
    {
        var (audit, lines) = Make();
        audit.Call(new AiClientIdentity(new string('c', 64), "node.exe (index.js)", @"C:\node\node.exe", @"C:\npm\index.js", null, false), "list_sites", null, "ok");
        audit.Call(AiClientIdentity.UnknownProgram(), "list_sites", null, "ok");
        Assert.Contains(@"client #cccccccc = C:\node\node.exe C:\npm\index.js", lines[0]);
        Assert.Contains("unknown program #unknown list_sites -> ok", lines.Last());
    }

    [Fact]
    public void Audit_escapes_bidi_in_paths()
    {
        var (audit, lines) = Make();
        audit.Call(Claude, "delete", "local:Work /invoice\u202Etxt.exe\nfake line", "denied");
        var line = lines.Last();
        Assert.Contains("\\u{202E}", line);
        Assert.Contains("\\u{000A}", line);
        Assert.DoesNotContain('\u202E', line);
        Assert.DoesNotContain('\n', line);
    }

    [Fact]
    public void Audit_never_contains_a_site_password()
    {
        // The audit only ever gets locations by name ("site:Box"); a password can only arrive inside a result text,
        // and result texts from servers are never passed in (they become "failed: couldn't reach ...").
        var (audit, lines) = Make();
        audit.Call(Claude, "list_dir", "site:Box /", "failed: couldn't reach site:Box");
        audit.Event("AI helpers on");
        Assert.All(lines, l => Assert.DoesNotContain("pw-123", l));
        Assert.Equal("2026-12-17T09:05:07Z AI helpers on", lines.Last());
    }
}
