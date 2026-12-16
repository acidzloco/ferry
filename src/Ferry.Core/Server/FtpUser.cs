namespace Ferry.Core.Server;

public sealed record FtpUser(string Name, string PasswordHash, string RootPath, bool ReadOnly);
