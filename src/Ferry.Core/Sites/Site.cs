using Ferry.Core.Remote;

namespace Ferry.Core.Sites;

/// <summary>A saved connection. The password lives in the platform secret store, never here.</summary>
public sealed record Site(Guid Id, string Name, ConnectionProfile ProfileWithoutSecret, string? Folder, string? LastRemotePath, string? LastLocalPath);
