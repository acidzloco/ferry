namespace Ferry.App.Services;

/// <summary>Starts Ferry when the user signs in (Windows: HKCU Run key). Other platforms: no-op.</summary>
public interface IStartupRegistration
{
    /// <summary>True when the OS will start this copy of Ferry at sign-in.</summary>
    bool IsRegistered { get; }

    /// <summary>Registers (or repairs) when enabled, removes when disabled.</summary>
    void Apply(bool enabled);
}

public sealed class NoStartup : IStartupRegistration
{
    public static NoStartup Instance { get; } = new();
    public bool IsRegistered => false;
    public void Apply(bool enabled) { }
}
