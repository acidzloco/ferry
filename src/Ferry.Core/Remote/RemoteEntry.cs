namespace Ferry.Core.Remote;

public sealed record RemoteEntry(string Name, string FullPath, bool IsDirectory, long Size, DateTimeOffset? Modified);
