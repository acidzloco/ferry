using Ferry.Core.Remote;

namespace Ferry.App.Services;

/// <summary>Asks the user about an unknown certificate / host key.</summary>
public sealed class DialogCertificateTrust(IDialogService dialogs) : ICertificateTrust
{
    public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => dialogs.TrustAsync(host, fingerprintSha256, changed: false);
}

/// <summary>For background transfer connections: they carry the pin, so anything unknown is refused without asking.</summary>
public sealed class NeverTrust : ICertificateTrust
{
    public static NeverTrust Instance { get; } = new();
    public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(false);
}
