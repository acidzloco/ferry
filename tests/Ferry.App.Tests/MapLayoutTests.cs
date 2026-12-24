using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Ferry.App.Map;

namespace Ferry.App.Tests;

public class MapLayoutTests
{
    private static readonly Dictionary<Guid, int> None = [];
    private static List<Guid> Ids(int n) => Enumerable.Range(0, n).Select(_ => Guid.NewGuid()).ToList();
    private static MapFerry Ferry(Guid from, Guid to) => new(Guid.NewGuid(), from, to, 0.5, "x");

    [Fact]
    public void Twelve_ports_in_order_and_only_Labuan_is_gold()
    {
        Assert.Equal(12, MapLayout.Slots.Count);
        Assert.Equal(["Kuala Lumpur", "Labuan", "Langkawi", "Pulau Pinang"], MapLayout.Places.Select(p => p.Name).Order());
        Assert.Equal("Kuantan", MapLayout.Slots[0].Place);
        Assert.Equal("Labuan", MapLayout.Slots[1].Place);
        Assert.Equal("Labuan", Assert.Single(MapLayout.Slots, s => s.IsGold).Place);
        Assert.All(MapLayout.Slots, s => Assert.True(s.At.X is > 0 and < MapLayout.Width && s.At.Y is > 0 and < MapLayout.Height));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void This_device_has_its_home_port_and_others_take_the_next_free(bool phone, int home)
    {
        var ids = Ids(2);
        var map = MapLayout.Assign(ids, None, phone);
        Assert.Equal(home, map[Guid.Empty]);
        Assert.Equal(1 - home, map[ids[0]]);
        Assert.Equal(2, map[ids[1]]);
    }

    [Fact]
    public void A_device_keeps_its_port_when_another_is_deleted()
    {
        var ids = Ids(3);
        var first = MapLayout.Assign(ids, None, false);
        var after = MapLayout.Assign([ids[1], ids[2]], first, false);
        Assert.Equal(first[ids[1]], after[ids[1]]);
        Assert.Equal(first[ids[2]], after[ids[2]]);
        Assert.Equal(1, MapLayout.Assign([ids[1], ids[2], Guid.NewGuid()], after, false).Single(p => p.Key != Guid.Empty && !ids.Contains(p.Key)).Value);
    }

    [Fact]
    public void Broken_saved_ports_are_given_out_again_and_only_twelve_fit()
    {
        var ids = Ids(13);
        var saved = new Dictionary<Guid, int> { [ids[0]] = 99, [ids[1]] = -1, [ids[2]] = 5, [ids[3]] = 5, [ids[4]] = 0 };
        var map = MapLayout.Assign(ids, saved, false);
        Assert.Equal(12, map.Count);
        Assert.Equal(12, map.Values.Distinct().Count());
        Assert.All(map.Values, v => Assert.InRange(v, 0, 11));
        Assert.Equal(0, map[Guid.Empty]);
        Assert.Equal(5, map[ids[2]]);
    }

    [Fact]
    public void A_ferry_starts_and_ends_at_its_ports_and_both_directions_share_the_route()
    {
        var a = MapLayout.Slots[0].At;
        var b = MapLayout.Slots[1].At;
        Assert.Equal(a, MapLayout.At(a, b, 0));
        Assert.Equal(b, MapLayout.At(a, b, 1));
        var there = MapLayout.At(a, b, 0.25);
        var back = MapLayout.At(b, a, 0.75);
        Assert.Equal(there.X, back.X, 0.01);
        Assert.Equal(there.Y, back.Y, 0.01);
        Assert.Equal(b, MapLayout.At(a, b, 1.7)); // never past the port
    }

    [Fact]
    public void Cover_fills_and_centres_and_fit_width_fits()
    {
        var cover = MapLayout.Cover(2120, 620);
        Assert.Equal(2, cover.Scale, 0.001);
        Assert.Equal(0, cover.OffsetX, 0.001);
        Assert.Equal(-310, cover.OffsetY, 0.001);
        Assert.Equal(0.5, MapLayout.FitWidth(530, 900).Scale, 0.001);
    }

    [Fact]
    public void Three_ferries_per_direction_then_a_count()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var (shown, more) = MapLayout.Limit([.. Enumerable.Range(0, 5).Select(_ => Ferry(a, b)), Ferry(b, a)]);
        Assert.Equal(3, shown.Count(f => f.From == a));
        Assert.Single(shown, f => f.From == b);
        Assert.Equal(new MapMore(a, b, 2), Assert.Single(more));
    }

    [AvaloniaFact]
    public void The_coastline_loads()
    {
        var (malaysia, neighbours) = MalaysiaMap.Paths;
        Assert.True(Geometry.Parse(malaysia).Bounds.Width > 800);
        Assert.True(Geometry.Parse(neighbours).Bounds.Width > 800);
    }

    [AvaloniaFact]
    public void Sea_routes_to_Penang_and_Langkawi_round_southern_Johor_and_stay_off_Malaysia_land()
    {
        var (malaysiaSvg, neighboursSvg) = MalaysiaMap.Paths;
        var malaysia = Geometry.Parse(malaysiaSvg);
        var neighbours = Geometry.Parse(neighboursSvg);

        var kuantan = MapLayout.Slots[0].At;
        var labuan = MapLayout.Slots[1].At;
        var kuching = MapLayout.Slots[2].At;
        var kotaBharu = MapLayout.Slots[8].At;
        var penang = MapLayout.Places.Single(p => p.Name == "Pulau Pinang").At;
        var langkawi = MapLayout.Places.Single(p => p.Name == "Langkawi").At;

        foreach (var (from, to) in new[] { (kuantan, penang), (kuantan, langkawi), (labuan, penang), (kuching, langkawi), (kotaBharu, penang) })
        {
            // Symmetry: forward and reverse share the exact same maritime lane
            var fwd = MapLayout.At(from, to, 0.35);
            var rev = MapLayout.At(to, from, 0.65);
            Assert.Equal(fwd.X, rev.X, 0.5);
            Assert.Equal(fwd.Y, rev.Y, 0.5);

            // Must sail south around Johor (Y > 435) before heading up Selat Melaka
            var pts = MapLayout.RoutePoints(from, to);
            Assert.Contains(pts, p => p.Y > 435);

            // Interior samples (away from the coastal port dots themselves) must stay off Malaysia AND neighbour land!
            for (var t = 0.08; t <= 0.92; t += 0.04)
            {
                var pt = MapLayout.At(from, to, t);
                Assert.False(malaysia.FillContains(new Avalonia.Point(pt.X, pt.Y)),
                    $"Route {from}->{to} crossed Malaysia land at t={t:0.00} ({pt.X:0.0}, {pt.Y:0.0})");
                Assert.False(neighbours.FillContains(new Avalonia.Point(pt.X, pt.Y)),
                    $"Route {from}->{to} crossed neighbour land at t={t:0.00} ({pt.X:0.0}, {pt.Y:0.0})");
            }
        }
    }
}
