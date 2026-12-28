using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Ferry.App.Map;
using Ferry.App.ViewModels;

namespace Ferry.App.Views;

/// <summary>The Overview: the live map with a card per connected device, and the device row under it. In a narrow window
/// the map gets small and the devices become a list.</summary>
public partial class OverviewPage : UserControl
{
    /// <summary>Below this width: small map, devices as a list.</summary>
    public const double WideWidth = 820;
    public const double NarrowMapHeight = 240;
    private const int MaxChips = 5; // this PC and four devices
    private static readonly Size ChipSize = new(158, 50);
    private static readonly Size PictureSize = new(190, 128);

    public static readonly StyledProperty<double> TileMaxWidthProperty = AvaloniaProperty.Register<OverviewPage, double>(nameof(TileMaxWidth), 250);
    /// <summary>A tile's width in the row; unlimited in the list.</summary>
    public double TileMaxWidth { get => GetValue(TileMaxWidthProperty); set => SetValue(TileMaxWidthProperty, value); }

    private OverviewViewModel? _vm;
    private Window? _window;
    private string _overlayKey = "";

    public OverviewPage()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        MapView.ViewChanged += RebuildOverlay;
        Root.AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        Root.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        Root.AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        Root.AddHandler(DragDrop.DropEvent, OnDrop);
        DataContextChanged += (_, _) => Attach(DataContext as OverviewViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window != null) _window.PropertyChanged += OnWindowChanged;
        Attach(DataContext as OverviewViewModel);
        UpdateActive();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window != null) _window.PropertyChanged -= OnWindowChanged;
        _window = null;
        if (_vm != null) _vm.DevicePresence.IsActive = false;
        Attach(null);
    }

    private void Attach(OverviewViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm != null)
        {
            _vm.Map.PropertyChanged -= OnMapChanged;
            _vm.PicturesChanged -= RebuildOverlay;
            if (_vm.Edit != null) _vm.Edit.PropertyChanged -= OnEditChanged;
        }
        _vm = vm;
        if (_vm != null)
        {
            _vm.Map.PropertyChanged += OnMapChanged;
            _vm.PicturesChanged += RebuildOverlay;
            if (_vm.Edit != null) _vm.Edit.PropertyChanged += OnEditChanged;
        }
        _overlayKey = "";
        ShowEdit();
        UpdateActive();
    }

    private void OnEditChanged(object? sender, PropertyChangedEventArgs e)
    {
        var wasEditing = EditBar.IsVisible;
        ShowEdit();
        if (wasEditing && !EditBar.IsVisible) EditMapButton.Focus();
        else if (!wasEditing && EditBar.IsVisible) EditLayer.Children.FirstOrDefault()?.Focus();
    }

    /// <summary>While editing: handles on the ports and the bar; no cards, headline or buttons in the way.</summary>
    private void ShowEdit()
    {
        var edit = _vm?.Edit;
        var editing = edit?.IsEditing == true;
        MapView.Backdrop = edit?.Picture;
        MapView.Animate = edit?.IsAnimated != false;
        EditMapButton.IsVisible = edit != null;
        MapButtons.IsVisible = HeadlineBox.IsVisible = Overlay.IsVisible = !editing;
        EditBar.IsVisible = editing;
        RebuildOverlay();
    }

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty) UpdateActive();
    }

    /// <summary>Devices are checked only while someone can see the page (not in the tray, not minimised).</summary>
    private void UpdateActive()
    {
        if (_vm != null)
            _vm.DevicePresence.IsActive = _window is { IsVisible: true } and not { WindowState: WindowState.Minimized };
    }

    private void OnMapChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MapViewModel.Scene)) RebuildOverlay();
    }

    private bool IsWide => Bounds.Width >= WideWidth;

    private void Arrange(double width)
    {
        var wide = width >= WideWidth;
        Root.RowDefinitions[0].Height = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(NarrowMapHeight);
        Root.RowDefinitions[1].Height = wide ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        MapView.FitWidthMode = !wide;
        MapView.ShowNames = wide;
        // Small map: the headline is a small card in the corner and the buttons go below Borneo.
        Headline.FontSize = wide ? 42 : 18;
        SubLine.FontSize = wide ? 14 : 12;
        HeadlineBox.Classes.Set("small", !wide);
        HeadlineBox.Margin = wide ? new Thickness(24, 18, 0, 0) : new Thickness(12, 0, 0, 10);
        HeadlineBox.VerticalAlignment = wide ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        MapButtons.VerticalAlignment = wide ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        MapButtons.Margin = wide ? new Thickness(0, 18, 20, 0) : new Thickness(0, 0, 12, 10);
        Grid.SetRow(EditBar, wide ? 0 : 1);
        EditBar.VerticalAlignment = wide ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        TilesScroll.HorizontalScrollBarVisibility = wide ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        TilesScroll.VerticalScrollBarVisibility = wide ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        var orientation = wide ? Orientation.Horizontal : Orientation.Vertical;
        if (Tiles.Orientation != orientation)
        {
            Tiles.Orientation = orientation;
            DevicesList.ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = orientation, Spacing = 12 });
        }
        TileMaxWidth = wide ? 250 : double.PositiveInfinity;
        ThisPcTile.Width = wide ? 250 : double.NaN;
        NoDevices.Width = wide ? 330 : double.NaN;
        RebuildOverlay();
    }

    // ---- drop files on a device ----

    private Control? _dropTarget;

    /// <summary>The port, card or tile under the pointer (this PC and the sea are none).</summary>
    private (Control Control, DeviceCardViewModel Card)? TargetOf(DragEventArgs e)
    {
        for (var v = this.InputHitTest(e.GetPosition(this)) as Visual; v != null; v = v.GetVisualParent())
        {
            if (v is Button { Tag: DeviceCardViewModel port } b) return (b, port);
            if (v is DeviceTile { DataContext: DeviceCardViewModel card } tile) return (tile, card);
        }
        return null;
    }

    private static List<string> PathsOf(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var target = _vm is { CanSend: true } && e.DataTransfer.Contains(DataFormat.File) ? TargetOf(e) : null;
        e.DragEffects = target == null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
        if (ReferenceEquals(target?.Control, _dropTarget)) return;
        ShowDropTarget(target?.Control);
        if (target is not { } t) return;
        var n = PathsOf(e).Count;
        DropText.Text = $"Send {n} {(n == 1 ? "file" : "files")} to {t.Card.Name}";
    }

    private void ShowDropTarget(Control? control)
    {
        _dropTarget?.Classes.Remove("drop");
        _dropTarget = control;
        control?.Classes.Add("drop");
        DropHint.IsVisible = control != null;
    }

    private void OnDragLeave(object? sender, DragEventArgs e) => ShowDropTarget(null);

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        ShowDropTarget(null);
        if (_vm is { CanSend: true } vm && TargetOf(e) is { } t) await vm.SendAsync(t.Card, PathsOf(e));
    }

    /// <summary>A button on every port, and a card with a line to it for this PC and the first connected devices. Rebuilt
    /// only when a port, a name, a state or the size changed (not on every ferry move).</summary>
    private void RebuildOverlay()
    {
        EditLayer.Update(MapView, _vm?.Edit);
        if (_vm is not { } vm || MapView.Bounds.Width < 10)
        {
            if (_vm == null) Overlay.Children.Clear();
            return;
        }
        var ports = vm.Map.Scene.Ports;
        var cards = vm.Devices.ToDictionary(d => d.Site.Id);
        var key = $"{MapView.Bounds.Size}|{IsWide}|{MapView.Backdrop != null}|" + string.Join("|", ports.Select(p =>
            $"{p.Id}{p.Name}{p.Place}{p.At}{p.IsOnline}{(cards.TryGetValue(p.Id, out var c) ? HashCode.Combine(c, c.Picture) : 0)}"));
        if (key == _overlayKey) return;
        _overlayKey = key;
        Overlay.Children.Clear();
        var view = MapView.View;
        Point P(MapPoint m) => new(m.X * view.Scale + view.OffsetX, m.Y * view.Scale + view.OffsetY);

        // This PC, then the devices with a last-seen screen (newest first, connected or not), then the connected ones.
        var pictures = vm.WithPicture.Select(d => d.Site.Id).ToList();
        int Rank(MapPort p) => p.IsThisDevice ? -1 : pictures.IndexOf(p.Id) is >= 0 and var i ? i : int.MaxValue;
        var chosen = IsWide ? ports.Where(p => p.IsThisDevice || p.IsOnline || pictures.Contains(p.Id)).OrderBy(Rank).Take(MaxChips).ToList() : [];
        var avoid = new List<Rect> { new(0, 0, 330, 104), new(MapView.Bounds.Width - 300, 0, 300, 62) }; // headline and buttons
        Rect Area((double X, double Y, double Width, double Height) a) => new(P(new(a.X, a.Y)), new Size(a.Width * view.Scale, a.Height * view.Scale));
        var abroad = new List<Rect>();
        if (MapView.Backdrop == null) // on the owner's picture there is no Malaysia to stay in
        {
            avoid.AddRange(MapLayout.Landmarks.Select(Area));
            avoid.AddRange(MapLayout.Places.Select(p => FerryMapControl.PlaceBox(p, view)));
            abroad.AddRange(MapLayout.Abroad.Select(Area));
        }
        var home = ports.FirstOrDefault(p => p.IsThisDevice);
        if (home != null) avoid.Add(MapView.TerminalBox(home.At));
        foreach (var p in ports)
        {
            var c = P(p.At);
            if (!chosen.Contains(p)) avoid.Add(new Rect(c.X - 11, c.Y - 11, 22, 22));
            avoid.Add(p.At.X < 400 ? new Rect(c.X - 100, c.Y - 9, 90, 18) : new Rect(c.X - 45, c.Y + 10, 90, 20)); // its name
            if (home == null || p.IsThisDevice || !p.IsOnline) continue;
            for (var t = 0.06; t < 1; t += 0.06)
            {
                var r = P(MapLayout.At(home.At, p.At, t, seaLanes: MapView.Backdrop == null));
                avoid.Add(new Rect(r.X - 8, r.Y - 24, 16, 34)); // ferries pass here
            }
        }
        // A picture without room for it becomes a small card, oldest first.
        var large = chosen.Where(p => Rank(p) is >= 0 and < int.MaxValue).Select(p => p.Id).ToList();
        Rect?[] places;
        while (true)
        {
            places = ChipLayout.Place([.. chosen.Select(p => (P(p.At), large.Contains(p.Id) ? PictureSize : ChipSize))], MapView.Bounds.Size, avoid,
                abroad, mayGoAbroad: large.Count == 0);
            if (large.Count == 0 || places.All(r => r != null)) break;
            large.RemoveAt(large.Count - 1);
        }
        for (var i = 0; i < chosen.Count; i++)
        {
            if (places[i] is not { } at) continue;
            var port = P(chosen[i].At);
            var line = new Line
            {
                StartPoint = port, EndPoint = new Point(Math.Clamp(port.X, at.X + 12, at.Right - 12), Math.Clamp(port.Y, at.Y, at.Bottom)),
                StrokeThickness = 1.3, StrokeDashArray = [3, 3], IsHitTestVisible = false,
            };
            line.Bind(Shape.StrokeProperty, this.GetResourceObservable("Ferry.Map.Route"));
            Overlay.Children.Add(line);
            var isHome = chosen[i].IsThisDevice;
            if (!isHome && !cards.ContainsKey(chosen[i].Id)) continue;
            var chip = new Button
            {
                Classes = { "chip" }, Width = at.Width, Height = at.Height, IsTabStop = false, // its port is the tab stop
                Content = isHome ? vm.ThisPc : cards[chosen[i].Id],
                ContentTemplate = (IDataTemplate)Resources[isHome ? "ThisPcChip" : large.Contains(chosen[i].Id) ? "PictureChip" : "DeviceChip"]!,
                Command = isHome ? vm.OpenBrowseCommand : cards[chosen[i].Id].OpenCommand,
                Tag = isHome ? null : cards[chosen[i].Id], // drop target
            };
            Canvas.SetLeft(chip, at.X);
            Canvas.SetTop(chip, at.Y);
            Overlay.Children.Add(chip);
        }
        foreach (var p in ports)
        {
            if (!p.IsThisDevice && !cards.ContainsKey(p.Id)) continue;
            var c = P(p.At);
            var button = new Button { Classes = { "port" }, Command = p.IsThisDevice ? vm.OpenBrowseCommand : cards[p.Id].OpenCommand,
                Tag = p.IsThisDevice ? null : cards[p.Id] };
            var text = $"{p.Name}, {(p.Place.Length > 0 ? p.Place + ", " : "")}{(p.IsThisDevice ? "this PC" : p.IsOnline ? "connected" : "not connected")}";
            ToolTip.SetTip(button, text);
            AutomationProperties.SetName(button, text);
            Canvas.SetLeft(button, c.X - 16);
            Canvas.SetTop(button, c.Y - 16);
            Overlay.Children.Add(button);
        }
    }
}
