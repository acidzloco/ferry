using System.Security.Cryptography;
using System.Text;

namespace Ferry.Screen.Auth;

/// <summary>
/// One 6-digit guest code at a time: single use, valid 5 minutes, burned after 3 wrong guesses
/// (on top of the per-IP login throttle).
/// </summary>
public sealed class ShareCodes(TimeProvider? time = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    public const int MaxWrongAttempts = 3;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private string? _code;
    private DateTimeOffset _expires;
    private int _wrong;

    /// <summary>When the current code stops working; null when there is none.</summary>
    public DateTimeOffset? ExpiresAt
    {
        get { lock (_gate) return Current() ? _expires : null; }
    }

    /// <summary>Makes a new code; the previous one stops working.</summary>
    public string Issue()
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        lock (_gate)
        {
            _code = code;
            _expires = _time.GetUtcNow() + Lifetime;
            _wrong = 0;
        }
        return code;
    }

    public void Revoke()
    {
        lock (_gate) _code = null;
    }

    public bool TryUse(string? attempt)
    {
        lock (_gate)
        {
            if (!Current()) return false;
            var ok = attempt is { Length: 6 }
                && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(_code!), Encoding.UTF8.GetBytes(attempt));
            if (ok) { _code = null; return true; }
            if (++_wrong >= MaxWrongAttempts) _code = null;
            return false;
        }
    }

    private bool Current()
    {
        if (_code != null && _time.GetUtcNow() > _expires) _code = null;
        return _code != null;
    }
}
