namespace Ferry.Core.Ai;

/// <summary>A tool call Ferry won't carry out; the message is what the AI is told (plain text, no paths it didn't send).</summary>
public sealed class AiRefusedException(string message, bool disconnect = false) : Exception(message)
{
    /// <summary>The owner chose "Deny and disconnect this AI": the session ends after this reply.</summary>
    public bool Disconnect { get; } = disconnect;
}

/// <summary>The fixed replies the AI gets.</summary>
public static class AiText
{
    public const string OutsideReach = "refused: outside the AI folders and sites";
    public const string ReadOnly = "refused: read-only";
    public const string OneAtATime = "refused: waiting for the owner on your previous request";
    public const string Denied = "denied by the owner";
    public const string Timeout = "no answer from the owner (60 s)";
    public const string TooMany = "refused: more than 10,000 files";
    public const string Changed = "changed since approval";
    public const string NotEmpty = "refused: only empty folders can be deleted";
    public const string Exists = "refused: the target already exists";

    public static string Unreachable(string location) => $"failed: couldn't reach {location}";
    public static string NotFound(string location, string path) => SafeText.Escape($"failed: not found: {location} {path}");
    public static string Failed(string tool) => $"failed: {tool} didn't complete";
    public static string Busy(string target) => $"busy: {target} is being written";
}
