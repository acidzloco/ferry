using System.Xml.Linq;

namespace Ferry.Mobile.Tests;

/// <summary>The Android manifest (checked as source here; the built APK is checked with aapt2 in Task 12/15).</summary>
public class ManifestTests
{
    private static readonly XNamespace AndroidNs = "http://schemas.android.com/apk/res/android";

    private static readonly string[] Allowed =
    [
        "android.permission.INTERNET", "android.permission.ACCESS_NETWORK_STATE", "android.permission.MANAGE_EXTERNAL_STORAGE",
        "android.permission.FOREGROUND_SERVICE", "android.permission.FOREGROUND_SERVICE_DATA_SYNC",
        "android.permission.POST_NOTIFICATIONS", "android.permission.WAKE_LOCK",
        "android.permission.CHANGE_WIFI_MULTICAST_STATE", // mDNS LAN discovery (multicast lock)
        "android.permission.FOREGROUND_SERVICE_MEDIA_PROJECTION", // screen host Phase 1: only while the owner shares the screen
        "android.permission.CAMERA", // the pairing scanner, only while it is open
        "android.permission.RECORD_AUDIO", // screen host Phase 2: AudioPlaybackCapture (apps playing, never the microphone)
    ];

    private static string RepoFile(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Ferry.sln"))) return Path.Combine(dir.FullName, relative);
        throw new FileNotFoundException("Repo root not found from " + AppContext.BaseDirectory);
    }

    private static XDocument Manifest() => XDocument.Load(RepoFile("src/Ferry.Android/AndroidManifest.xml"));

    [Fact]
    public void The_manifest_has_no_camera_or_microphone_service_and_only_listed_permissions()
    {
        var perms = Manifest().Descendants("uses-permission").Select(e => (string)e.Attribute(AndroidNs + "name")!).ToList();
        Assert.NotEmpty(perms);
        // RECORD_AUDIO is in the list for AudioPlaybackCapture only (never the microphone, and no microphone FGS type);
        // the microphone itself is never an audio source on the phone.
        Assert.DoesNotContain(perms, p => p is "android.permission.FOREGROUND_SERVICE_MICROPHONE"
            or "android.permission.FOREGROUND_SERVICE_CAMERA");
        Assert.All(perms, p => Assert.Contains(p, Allowed));
        // CAMERA would otherwise make a camera a condition for installing Ferry.
        var features = Manifest().Descendants("uses-feature").ToDictionary(e => (string)e.Attribute(AndroidNs + "name")!, e => (string?)e.Attribute(AndroidNs + "required"));
        Assert.Equal("false", features["android.hardware.camera"]);
        Assert.Equal("false", features["android.hardware.camera.autofocus"]);
    }

    [Fact]
    public void Ferry_is_offered_for_one_and_many_shared_files()
    {
        // The activity is declared by attributes; the build merges them into the manifest.
        var source = File.ReadAllText(RepoFile("src/Ferry.Android/MainActivity.cs"));
        Assert.Contains("[IntentFilter([Intent.ActionSend, Intent.ActionSendMultiple], Categories = [Intent.CategoryDefault], DataMimeType = \"*/*\")]", source);
        Assert.Equal(1, source.Split("[IntentFilter(").Length - 1);
    }

    [Fact]
    public void Backup_is_off()
    {
        var app = Manifest().Descendants("application").Single();
        Assert.Equal("false", (string?)app.Attribute(AndroidNs + "allowBackup"));
        Assert.Equal("@xml/data_extraction_rules", (string?)app.Attribute(AndroidNs + "dataExtractionRules"));
        var rules = XDocument.Load(RepoFile("src/Ferry.Android/Resources/xml/data_extraction_rules.xml"));
        foreach (var section in new[] { "cloud-backup", "device-transfer" })
        {
            var s = rules.Descendants(section).Single();
            Assert.Contains(s.Elements("exclude"), e => (string?)e.Attribute("domain") == "root");
            Assert.Empty(s.Elements("include"));
        }
    }

    [Fact]
    public void The_transfer_service_is_data_sync_and_media_projection_only()
    {
        var services = Manifest().Descendants("service").ToList();
        var transfer = Assert.Single(services, s => (string?)s.Attribute(AndroidNs + "name") == "io.github.acidzloco.ferry.TransferService");
        Assert.Equal("dataSync|mediaProjection", (string?)transfer.Attribute(AndroidNs + "foregroundServiceType"));
        Assert.Equal("false", (string?)transfer.Attribute(AndroidNs + "exported"));

        var control = Assert.Single(services, s => (string?)s.Attribute(AndroidNs + "name") == "io.github.acidzloco.ferry.FerryControlService");
        Assert.Equal("android.permission.BIND_ACCESSIBILITY_SERVICE", (string?)control.Attribute(AndroidNs + "permission"));
        Assert.Equal(2, services.Count);
    }
}
