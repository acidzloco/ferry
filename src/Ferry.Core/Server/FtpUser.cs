namespace Ferry.Core.Server;

public sealed record FtpUser(string Name, string PasswordHash, string RootPath, bool ReadOnly)
{
    /// <summary>The paired device this account was made for (null = made by hand). Kept when the account is edited, so
    /// removing the device always finds it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DeviceId { get; init; }
}
