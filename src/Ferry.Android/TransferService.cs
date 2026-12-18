using Android.App;
using Android.Content;
using Android.OS;
using Android.Runtime;

namespace Ferry.Android;

/// <summary>The data-sync foreground service that keeps transfers alive in the background (filled in by Task 14).
/// Declared in AndroidManifest.xml under this Java name.</summary>
[Register("io/github/acidzloco/ferry/TransferService")]
public sealed class TransferService : Service
{
    public override IBinder? OnBind(Intent? intent) => null;
}
