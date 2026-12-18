namespace Ferry.Screen.Viewer;

/// <summary>The decoder gave up for good (e.g. three codec errors in a row); the message is shown to the user as is.</summary>
public sealed class DecoderFailedException(string message) : Exception(message);
