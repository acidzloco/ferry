using Avalonia.Headless.XUnit;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Mobile.Tests;

public class DeviceCheckTests
{
    private const string Secret = "device-check-secret";

    [Fact]
    public void Signer_check_passes_with_a_good_signer_and_fails_with_a_wrong_key()
    {
        Assert.True(DeviceChecks.Signer(() => new FakeSigner()).Passed);
        Assert.False(DeviceChecks.Signer(() => new FakeSigner(wrongKey: true)).Passed);
    }

    [Fact]
    public void Sealer_check_round_trips_and_leaves_nothing_behind()
    {
        var store = new InMemorySecretStore();
        Assert.True(DeviceChecks.Sealer(() => store).Passed);
        Assert.Null(store.Get("device-check"));
    }

    private static SafFileSystem Saf(FakeSafDocuments docs) => new("saf:k1", FakeSafDocuments.Tree, docs, "Download");

    [Fact]
    public void Storage_check_passes_and_cleans_up()
    {
        var docs = new FakeSafDocuments();
        var r = DeviceChecks.Storage(Saf(docs), "saf:k1");
        Assert.True(r.Passed, r.Detail);
        Assert.Empty(docs.Names());
    }

    [Fact]
    public void Storage_check_reports_restart_instead_of_failing_without_rw()
    {
        var docs = new FakeSafDocuments { NoReadWrite = true };
        var r = DeviceChecks.Storage(Saf(docs), "saf:k1");
        Assert.True(r.Passed, r.Detail);
        Assert.Contains("no resume here, restarts from 0", r.Detail);
        Assert.Empty(docs.Names());
    }

    [Fact]
    public void Storage_check_fails_on_a_revoked_folder()
    {
        var r = DeviceChecks.Storage(Saf(new FakeSafDocuments { Revoked = true }), "saf:k1");
        Assert.False(r.Passed);
        Assert.Contains("no longer has access", r.Detail);
    }

    private sealed class SolidDecoder(int w, int h, byte b, byte g, byte r) : IScreenDecoder
    {
        public int Frames;
        public DecodedFrame? Decode(EncodedFrame frame)
        {
            Frames++;
            var px = new byte[w * h * 4];
            for (var i = 0; i < px.Length; i += 4) { px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255; }
            return new DecodedFrame(frame.PtsMs, w, h, px);
        }
        public void Dispose() { }
    }

    private static byte[] Clip() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "check-clip.h264"));

    [Fact]
    public void Decoder_check_passes_on_the_right_size_and_colour()
    {
        var decoder = new SolidDecoder(320, 240, 0xC0, 0xE3, 0x5F);
        var r = DeviceChecks.Decoder(() => decoder, Clip());
        Assert.True(r.Passed, r.Detail);
        Assert.Equal(60, decoder.Frames);
    }

    [Fact]
    public void Decoder_check_fails_on_the_wrong_size_or_colour()
    {
        Assert.False(DeviceChecks.Decoder(() => new SolidDecoder(320, 240, 0, 0, 0xFF), Clip()).Passed);
        Assert.False(DeviceChecks.Decoder(() => new SolidDecoder(640, 480, 0xC0, 0xE3, 0x5F), Clip()).Passed);
    }

    [Fact]
    public async Task Tone_check_passes_when_the_device_pulls_sound()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudio();
        var running = DeviceChecks.Tone(() => audio, time);
        Assert.NotNull(audio.Read);
        var buffer = new short[960];
        Assert.Equal(960, audio.Read!(buffer));
        Assert.Contains(buffer, s => s != 0);
        Assert.All(buffer, s => Assert.InRange(Math.Abs((int)s), 0, (int)(short.MaxValue * 0.21)));
        time.Advance(TimeSpan.FromSeconds(1));
        var r = await running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(r.Passed, r.Detail);
        Assert.True(audio.Disposed);
    }

    [Fact]
    public void Permission_check_says_what_the_camera_is_for_and_refuses_background_camera_and_microphone()
    {
        var fine = DeviceChecks.Permissions(["android.permission.INTERNET", "android.permission.CAMERA", "android.permission.RECORD_AUDIO",
            "android.permission.FOREGROUND_SERVICE_MEDIA_PROJECTION"]);
        Assert.True(fine.Passed);
        Assert.Contains("only while the pairing scanner is open", fine.Detail);
        Assert.Contains("never saved or sent", fine.Detail);
        foreach (var bad in new[] { "android.permission.FOREGROUND_SERVICE_CAMERA", "android.permission.FOREGROUND_SERVICE_MICROPHONE" })
        {
            var r = DeviceChecks.Permissions(["android.permission.INTERNET", bad]);
            Assert.False(r.Passed);
            Assert.Contains(bad, r.Detail);
        }
    }

    [Fact]
    public void No_check_detail_contains_secret_or_signature_bytes()
    {
        var store = new InMemorySecretStore();
        store.Set("site:1", Secret);
        var signer = new FakeSigner();
        var details = new[]
        {
            DeviceChecks.Signer(() => signer).Detail,
            DeviceChecks.Sealer(() => store).Detail,
            DeviceChecks.Storage(Saf(new FakeSafDocuments()), "saf:k1").Detail,
        };
        var key = Convert.ToBase64String(signer.PublicKey);
        foreach (var d in details)
        {
            Assert.DoesNotContain(Secret, d);
            Assert.DoesNotContain(key[..16], d);
            Assert.DoesNotMatch("[A-Za-z0-9+/]{40,}", d); // no base64 blobs
            Assert.DoesNotMatch("([0-9A-Fa-f]{2}[ :-]?){24,}", d); // no hex dumps
        }
    }

    [AvaloniaFact]
    public async Task A_key_store_that_fails_to_open_is_a_failed_check_not_a_crash()
    {
        using var platform = new FakePlatform { DeviceKeyFactory = () => throw new InvalidOperationException("Keystore unavailable") };
        var app = Ui.Compose(platform);
        platform.SecretsFactory = () => throw new InvalidOperationException("Keystore unavailable"); // broke after start
        var check = new DeviceCheckViewModel(app, new FakeTimeProvider(), Clip());
        var run = check.RunCommand.ExecuteAsync(null);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!run.IsCompleted && DateTime.UtcNow < until)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            ((FakeTimeProvider)check.Time).Advance(TimeSpan.FromSeconds(1));
        }
        await run;
        Assert.Equal(6, check.Results.Count);
        Assert.False(check.Results[0].Passed);
        Assert.False(check.Results[1].Passed);
    }

    [AvaloniaFact]
    public async Task The_device_check_page_runs_every_check()
    {
        using var platform = new FakePlatform();
        platform.FakeStorage.Trees.Add(new GrantedTree("k1", FakeSafDocuments.Tree, "Download"));
        var app = Ui.Compose(platform);
        var check = new DeviceCheckViewModel(app, new FakeTimeProvider(), Clip());
        var run = check.RunCommand.ExecuteAsync(null);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!run.IsCompleted && DateTime.UtcNow < until)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            ((FakeTimeProvider)check.Time).Advance(TimeSpan.FromSeconds(1));
        }
        await run;
        Assert.Equal(["Device key", "Secret store", "Storage", "Video decoder", "Sound", "Permissions"], check.Results.Select(r => r.Name));
    }
}
