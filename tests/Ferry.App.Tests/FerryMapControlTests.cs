using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Ferry.App.Map;

namespace Ferry.App.Tests;

public class FerryMapControlTests
{
    private static readonly Guid Rig = Guid.NewGuid();
    private static readonly Guid FileId = Guid.NewGuid();

    private static MapPort Port(Guid id, string name, int slot, bool online = true) => new(id, name, MapLayout.Slots[slot].Place,
        MapLayout.Slots[slot].At, DeviceLook.Pc, online, id == Guid.Empty, MapLayout.Slots[slot].IsGold);

    private static readonly MapPort[] Ports = [Port(Guid.Empty, "FERRY-PC", 0), Port(Rig, "Rig 4090", 1)];
    private static MapScene Moving(double? progress) => new(Ports, [new(FileId, Guid.Empty, Rig, progress, "video.mkv")], []);
    private static MapScene Idle(params Guid[] arrived) => new(Ports, [], [], arrived.ToHashSet());

    private static (Window Window, FerryMapControl Map) Show(MapScene scene, double w = 1060, double h = 620)
    {
        var map = new FerryMapControl { Scene = scene };
        var window = new Window { Content = map, Width = w, Height = h, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, map);
    }

    private static byte[] Shot(Window w)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = w.CaptureRenderedFrame()!;
        using var m = new MemoryStream();
        frame.Save(m, PngBitmapEncoderOptions.Default);
        return m.ToArray();
    }

    [AvaloniaFact]
    public void The_land_is_drawn_once_for_a_hundred_frames()
    {
        var (window, map) = Show(Moving(0.4));
        Shot(window);
        Assert.Equal(1, map.LandBuilds);
        for (var i = 0; i < 100; i++) { map.Step(TimeSpan.FromMilliseconds(33)); Shot(window); }
        Assert.Equal(1, map.LandBuilds);
        window.Width = 900;
        Shot(window);
        Assert.Equal(2, map.LandBuilds);
        window.RequestedThemeVariant = ThemeVariant.Light;
        Shot(window);
        Assert.Equal(3, map.LandBuilds);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(1.0, false), InlineData(1.25, false), InlineData(1.5, false), InlineData(2.0, false), InlineData(3.0, true)]
    public void The_land_lies_under_its_ports_at_every_display_scale(double scaling, bool fitWidth)
    {
        var (window, map) = Show(Idle());
        map.FitWidthMode = fitWidth;
        window.SetRenderScaling(scaling);
        using var shot = SkiaSharp.SKBitmap.Decode(Shot(window));
        Assert.Equal((int)(1060 * scaling), shot.Width);
        SkiaSharp.SKColor At(double x, double y) => shot.GetPixel(
            (int)((x * map.View.Scale + map.View.OffsetX) * scaling), (int)((y * map.View.Scale + map.View.OffsetY) * scaling));
        var land = At(800, 370); // inside Sarawak
        Assert.True(land.Green > 90, $"no land in Sarawak: {land}");
        Assert.Equal(land, At(170, 260)); // inside the peninsula
        Assert.True(At(420, 330).Green < 60, "land in the middle of the sea");
        window.Close();
    }

    [AvaloniaFact]
    public void Frames_run_only_while_a_ferry_moves_in_sight()
    {
        var (window, map) = Show(Idle());
        Assert.False(map.IsRunning);
        map.Scene = Moving(0.4);
        Assert.True(map.IsRunning);
        map.Animate = false;
        Assert.False(map.IsRunning);
        map.Animate = true;
        Assert.True(map.IsRunning);
        window.WindowState = WindowState.Minimized;
        Dispatcher.UIThread.RunJobs();
        Assert.False(map.IsRunning);
        window.WindowState = WindowState.Normal;
        Dispatcher.UIThread.RunJobs();
        Assert.True(map.IsRunning);
        map.IsVisible = false;
        Assert.False(map.IsRunning);
        map.IsVisible = true;
        Assert.True(map.IsRunning);
        window.Close();
        Assert.False(map.IsRunning);
    }

    [AvaloniaFact]
    public void A_hidden_page_stops_the_frames()
    {
        var map = new FerryMapControl { Scene = Moving(0.4) };
        var page = new Border { Child = map };
        var window = new Window { Content = page, Width = 600, Height = 400 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(map.IsRunning);
        page.IsVisible = false;
        map.Step(TimeSpan.FromMilliseconds(33));
        Assert.False(map.IsRunning);
        page.IsVisible = true;
        Shot(window);
        Assert.True(map.IsRunning);
        window.Close();
    }

    [AvaloniaFact]
    public void The_ferry_eases_to_the_reported_position_and_never_past_it()
    {
        var (window, map) = Show(Moving(0.2));
        Assert.Equal(0.2, map.ShownProgress(FileId)!.Value, 0.001);
        map.Scene = Moving(0.6);
        var last = 0.2;
        for (var i = 0; i < 200; i++)
        {
            map.Step(TimeSpan.FromMilliseconds(33));
            var now = map.ShownProgress(FileId)!.Value;
            Assert.InRange(now, last, 0.6);
            last = now;
        }
        Assert.Equal(0.6, last, 0.01);
        map.Scene = Moving(0.1); // the transfer started over
        Assert.Equal(0.1, map.ShownProgress(FileId)!.Value, 0.001);
        map.Animate = false;
        map.Scene = Moving(0.9);
        Assert.Equal(0.9, map.ShownProgress(FileId)!.Value, 0.001);
        window.Close();
    }

    [AvaloniaFact]
    public void Only_a_finished_file_gets_a_ring()
    {
        var (window, map) = Show(Moving(0.4));
        map.Scene = Idle();
        Assert.Equal(0, map.Rings);
        map.Scene = Moving(0.4);
        map.Scene = Idle(FileId);
        Assert.Equal(1, map.Rings);
        Assert.True(map.IsRunning);
        for (var i = 0; i < 100; i++) map.Step(TimeSpan.FromMilliseconds(33));
        Assert.Equal(0, map.Rings);
        Assert.False(map.IsRunning);
        window.Close();
    }

    [AvaloniaFact]
    public void Odd_scenes_do_not_break_it()
    {
        var (window, map) = Show(new MapScene(Ports, [new(Guid.NewGuid(), Guid.NewGuid(), Rig, 0.5, "x"), new(Guid.NewGuid(), Guid.Empty, Rig, double.NaN, ""),
            new(Guid.NewGuid(), Guid.Empty, Rig, null, new string('w', 400))], [new(Guid.NewGuid(), Rig, 4), new(Guid.Empty, Rig, 4)]));
        Shot(window);
        map.Scene = MapScene.Empty;
        Shot(window);
        window.Close();
        var (tiny, _) = Show(Moving(0.5), 1, 1);
        Shot(tiny);
        tiny.Close();
    }

    [AvaloniaFact]
    public void Dark_light_and_the_ferry_look_different()
    {
        var (window, map) = Show(Idle());
        var dark = Shot(window);
        map.Scene = Moving(0.5);
        Assert.NotEqual(dark, Shot(window));
        map.Scene = Idle();
        window.RequestedThemeVariant = ThemeVariant.Light;
        Assert.NotEqual(dark, Shot(window));
        window.Close();
    }

    [Fact]
    public void Ferry_names_move_below_then_hide_when_they_would_overlap()
    {
        var above = new Rect(0, 0, 100, 16);
        var below = new Rect(0, 60, 100, 16);
        Assert.Equal([0, 1, -1], FerryMapControl.PlaceLabels([(above, below), (above, below), (above, below)], []));
        Assert.Equal([1], FerryMapControl.PlaceLabels([(above, below)], [above]));
    }

    [AvaloniaFact]
    public void Idle_ferry_bobs_when_disconnected_and_sails_when_connected()
    {
        var (window, map) = Show(Idle());
        Assert.False(map.IsRunning);
        map.ShowIdleFerry = true;
        Assert.True(map.IsRunning);
        var t0 = Shot(window);
        map.Step(TimeSpan.FromMilliseconds(400));
        Assert.NotEqual(t0, Shot(window));

        var peer = Guid.NewGuid();
        map.Scene = new MapScene([.. Ports[..1], Port(peer, "iPhone", 1, online: true)], [], []);
        map.Step(TimeSpan.FromMilliseconds(500));
        var sailing = Shot(window);
        Assert.NotEqual(t0, sailing);
        window.Close();
    }

    /// <summary>FERRY_SCREENSHOTS=folder writes the map in both themes and both shapes, to look at.</summary>
    [AvaloniaFact]
    public void Screenshots()
    {
        if (Environment.GetEnvironmentVariable("FERRY_SCREENSHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        var phone = Guid.NewGuid();
        var ps5 = Guid.NewGuid();
        var scene = new MapScene([.. Ports[..1], Port(phone, "Phone", 1), Port(Rig, "Rig 4090", 2), Port(ps5, "PS5", 4, online: false)],
            [new(Guid.NewGuid(), Guid.Empty, phone, 0.35, "holiday.mp4"), new(Guid.NewGuid(), Rig, Guid.Empty, 0.6, "backup.zip"), new(Guid.NewGuid(), phone, Guid.Empty, null, "receiving")],
            [new(Guid.Empty, phone, 4)]);
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            foreach (var (name, w, h, fit) in new[] { ("pc", 1240.0, 600.0, false), ("phone", 412.0, 330.0, true) })
            {
                var (window, map) = Show(scene, w, h);
                window.RequestedThemeVariant = theme;
                map.FitWidthMode = fit;
                map.ShowNames = !fit;
                File.WriteAllBytes(Path.Combine(dir, $"map-{name}-{theme}.png"), Shot(window));
                window.Close();
            }
    }
}
