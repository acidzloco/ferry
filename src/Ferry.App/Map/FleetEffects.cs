using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Ferry.App.Map;

/// <summary>
/// Water, fire and wreckage for the fleet. Everything is worked out from the clock and a seed: no particle lists, nothing
/// kept between frames, and the same moment always looks the same.
/// </summary>
internal static class FleetEffects
{
    // One round: the shell flies, hits, the ship breaks and goes down, wreckage floats, the ship comes back.
    public const double CycleSeconds = 11;
    private const double Hit = 2.0, Crack = 2.7, Gone = 6.4, Rise = 8.6, Up = 9.9;

    private static readonly IBrush Glow = Soft(("#FFFFFFFF", 0), ("#FFFFE9A8", .25), ("#99FF9A2E", .55), ("#00FF5A00", 1));
    private static readonly IBrush Fire = Soft(("#FFFFE27A", 0), ("#D9FF9A24", .35), ("#73EC4A14", .68), ("#00B3200A", 1));
    private static readonly IBrush Smoke = Soft(("#D9D5D9DD", 0), ("#A6B4BBC2", .5), ("#0099A2AA", 1));
    private static readonly IBrush Soot = Soft(("#F0383C42", 0), ("#B34A5057", .5), ("#005A6068", 1));
    private static readonly IBrush Spray = Soft(("#FFFFFFFF", 0), ("#CCE6F7FF", .5), ("#00BFE8FF", 1));
    private static readonly IBrush Mist = Soft(("#B38CFFD9", 0), ("#6650D9AE", .5), ("#0030A080", 1));
    private static readonly IBrush Iron = new ImmutableRadialGradientBrush(
        [new ImmutableGradientStop(0, Color.Parse("#FFB8C2CC")), new ImmutableGradientStop(.35, Color.Parse("#FF4B535B")), new ImmutableGradientStop(1, Color.Parse("#FF0B0D10"))],
        center: new RelativePoint(.35, .3, RelativeUnit.Relative), gradientOrigin: new RelativePoint(.35, .3, RelativeUnit.Relative), radiusX: RelativeScalar.Middle, radiusY: RelativeScalar.Middle);
    private static readonly IBrush Foam = new ImmutableSolidColorBrush(Color.Parse("#E6F6FCFF"));
    private static readonly IBrush Shade = new ImmutableSolidColorBrush(Color.Parse("#66000A14"));
    private static readonly IBrush[] Wood = [Solid("#8A5530"), Solid("#5A3320"), Solid("#C08A50")];
    private static readonly IBrush[] Steel = [Solid("#8E9BA7"), Solid("#4A5561"), Solid("#C9502F")];
    private static readonly IPen Spark = new ImmutablePen(Solid("#FFFFD27A"), 1.4, lineCap: PenLineCap.Round);
    private static readonly IPen Ripple = new ImmutablePen(Solid("#CCEAF8FF"), 1.3);
    private static readonly Geometry Column = Geometry.Parse("M-.5,0 Q-.2,-.08 -.16,-.35 Q-.22,-.62 -.12,-.8 Q-.1,-.98 0,-1 Q.12,-.96 .1,-.78 Q.22,-.6 .15,-.35 Q.2,-.08 .5,0 Z");
    private static readonly Geometry Flame = Geometry.Parse("M0,.05 C-.42,.05 -.5,-.3 -.26,-.55 C-.2,-.4 -.12,-.42 -.12,-.6 C-.1,-.8 .02,-.9 .06,-1.05 C.12,-.8 .3,-.7 .24,-.45 C.34,-.5 .34,-.58 .35,-.62 C.52,-.3 .42,.05 0,.05 Z");
    private static readonly IBrush[] Flames = [Solid("#D9E2431A"), Solid("#F2FF8A1F"), Solid("#FFFFE070")];
    private static readonly Geometry Tongue = Geometry.Parse("M0,-.28 Q.55,-.5 1,0 Q.55,.5 0,.28 Z");

    private static ImmutableSolidColorBrush Solid(string c) => new(Color.Parse(c));
    private static ImmutableRadialGradientBrush Soft(params (string Colour, double At)[] stops) =>
        new([.. stops.Select(s => new ImmutableGradientStop(s.At, Color.Parse(s.Colour)))], radiusX: RelativeScalar.Middle, radiusY: RelativeScalar.Middle);

    private static double Rnd(int seed, int i, int part)
    {
        var h = unchecked((uint)(seed * 73856093 ^ i * 19349663 ^ part * 83492791) * 2654435761u);
        h ^= h >> 15;
        return unchecked(h * 2246822519u) / (double)uint.MaxValue;
    }

    private static double Ease(double from, double to, double t)
    {
        var x = Math.Clamp((t - from) / (to - from), 0, 1);
        return x * x * (3 - 2 * x);
    }

    private static void Puff(DrawingContext ctx, IBrush brush, Point at, double rx, double ry, double opacity)
    {
        if (opacity <= .01 || rx <= 0) return;
        using (ctx.PushOpacity(Math.Min(1, opacity))) ctx.DrawEllipse(brush, null, at, rx, ry);
    }

    /// <summary>A ship in the water: the part below the waterline shows faintly, foam runs along the hull, a wake follows it.</summary>
    public static void Afloat(DrawingContext ctx, Rect box, Point at, int dir, double k, double clock, bool sailing, Action<double> hull)
    {
        double left = dir > 0 ? box.X : -box.Right, stern = at.X - dir * box.Width * .44, bow = at.X + dir * box.Width * .43;
        if (sailing)
            for (var i = 0; i < 9; i++) // the wake widens and fades behind the stern
            {
                var f = (i / 9.0 + clock * .55) % 1;
                Puff(ctx, Spray, new Point(stern - dir * f * 46 * k, at.Y + 1.5 * k + Math.Sin(i * 2.4) * 3 * k * f), (4 + 9 * f) * k, (1.6 + 2.6 * f) * k, .75 * (1 - f));
            }
        hull(.28);
        using (ctx.PushClip(new Rect(at.X - box.Width, at.Y + box.Y - 40 * k, box.Width * 2, box.Height + 40 * k + 1.5 * k)))
            hull(1);
        for (var i = 0; i < 13; i++)
        {
            var f = i / 12.0;
            var swell = Math.Sin(clock * 2.6 + i * 1.7);
            Puff(ctx, Foam, new Point(at.X + left + box.Width * (.07 + .86 * f), at.Y + (1.6 + .5 * swell) * k), (4.2 + swell) * k, (1.05 + .3 * swell) * k, .5 + .2 * swell);
        }
        if (!sailing) return;
        for (var i = 0; i < 6; i++) // bow wave
        {
            var f = (i / 6.0 + clock * 1.3) % 1;
            Puff(ctx, Spray, new Point(bow - dir * f * 13 * k, at.Y - Math.Sin(f * Math.PI) * 4.5 * k + k), (3.6 - f) * k, (2.8 - f) * k, .95 * (1 - f * .7));
        }
    }

    /// <summary>The whole round at <paramref name="t"/> seconds. <paramref name="box"/> is the ship around <paramref name="at"/>, its waterline.</summary>
    public static void Shelled(DrawingContext ctx, double t, int seed, Rect box, Point at, int dir, double k, Point muzzle, bool steel, string? sink, double sway,
        Action<Point, double, double> hull, Action afloat)
    {
        var hitAt = at + new Vector(0, -Math.Min(box.Height * .3, 16 * k));
        if (t < Crack || t >= Up)
            afloat();
        else if (t < Gone)
        {
            if (sink == "ghost") Vanish(ctx, t, seed, box, at, k, sway, hull);
            else if (sink is "roll" or "dive") GoUnder(ctx, t, seed, box, at, dir, k, sink == "roll", sway, hull);
            else Sinking(ctx, t, seed, box, at, dir, k, sway, hull);
        }
        else if (t >= Rise)
        {
            var up = Ease(Rise, Up, t);
            if (sink == "ghost") hull(at, sway, up); // out of the mist, not out of the water
            else // back from the deep, stern last, water pouring off
                Below(ctx, at, box, k, () => hull(at + new Vector(0, (1 - up) * (box.Height + 14 * k)), (1 - up) * -.35 * dir, 1));
            for (var i = 0; i < 12; i++)
                Puff(ctx, Spray, at + new Vector((i / 11.0 - .5) * box.Width * .9, Math.Sin(t * 9 + i * 2) * 2 * k), 8 * k, 3.4 * k, Math.Sin(up * Math.PI));
        }

        Gun(ctx, t, seed, muzzle, hitAt, k);
        if (t < Hit) Shell(ctx, t / Hit, muzzle, hitAt, at.Y, k);
        else
        {
            if (t < Gone + .4 && sink != "ghost") Burning(ctx, t, seed, at, hitAt, box, k);
            Blast(ctx, t - Hit, seed, hitAt, at.Y, k, steel ? Steel : Wood);
        }
        if (t is > Crack and < Up && sink is not ("ghost" or "dive")) Wreckage(ctx, t, seed, at, box, k, steel ? Steel : Wood);
    }

    private static void Below(DrawingContext ctx, Point at, Rect box, double k, Action draw)
    {
        // Only what is above the sea surface: the sea hides the rest.
        using (ctx.PushClip(new Rect(at.X - box.Width * 1.5, at.Y - box.Width * 1.6, box.Width * 3, box.Width * 1.6 + 1.5 * k))) draw();
    }

    private static void Sinking(DrawingContext ctx, double t, int seed, Rect box, Point at, int dir, double k, double sway, Action<Point, double, double> hull)
    {
        var tip = Ease(Crack, Crack + 2.3, t);
        var down = Math.Pow(Math.Clamp((t - Crack - .5) / (Gone - Crack - .5), 0, 1), 1.7);
        var deep = box.Width * .5 + box.Height * .55;
        double w = box.Width, tear = 3.2 * k;
        foreach (var end in new[] { -1, 1 }) // left half, right half: each stands up on its broken end
        {
            var turn = end * -tip * (end == dir ? .95 : .72) + sway;
            var depth = deep * Math.Clamp(down * (end == dir ? 1.12 : 1), 0, 1.1);
            var half = new StreamGeometry(); // the jagged break, in the ship's own space
            using (var g = half.Open())
            {
                g.BeginFigure(new Point(end * w, -w * 1.2), true);
                g.LineTo(new Point(0, -w * 1.2));
                for (var i = 0; i <= 14; i++) g.LineTo(new Point((i % 2 == 0 ? tear : -tear) * (.6 + .6 * Rnd(seed, i, 3)), -w * 1.2 + i * w * 1.8 / 14));
                g.LineTo(new Point(end * w, w * .6));
                g.EndFigure(true);
            }
            Below(ctx, at, box, k, () =>
            {
                using (ctx.PushTransform(Matrix.CreateRotation(turn) * Matrix.CreateTranslation(at.X + end * tip * 5 * k, at.Y + depth)))
                using (ctx.PushGeometryClip(half))
                    hull(default, 0, 1);
            });
        }
        for (var i = 0; i < 16; i++) // the sea boils where it goes in
        {
            var f = (Rnd(seed, i, 5) + t * (.7 + Rnd(seed, i, 6) * .6)) % 1;
            var x = (Rnd(seed, i, 7) - .5) * w * (.35 + .4 * (1 - down));
            Puff(ctx, Spray, at + new Vector(x, 1.5 * k - Math.Sin(f * Math.PI) * 6 * k), (2.5 + 4.5 * f) * k, (1.8 + 2 * f) * k, tip * (1 - f));
        }
    }

    /// <summary>In one piece: a small boat turns over, a submarine or a sea dragon noses down.</summary>
    private static void GoUnder(DrawingContext ctx, double t, int seed, Rect box, Point at, int dir, double k, bool roll, double sway, Action<Point, double, double> hull)
    {
        var over = Ease(Crack, Crack + (roll ? 1.9 : 1.4), t);
        var down = Math.Pow(Math.Clamp((t - Crack - (roll ? 1.3 : .3)) / (Gone - Crack - (roll ? 1.3 : .3)), 0, 1), 1.6);
        var turn = roll ? -dir * over * 2.9 : dir * over * .5;
        var deep = roll ? box.Height * .5 + 16 * k : box.Height + box.Width * .35;
        Below(ctx, at, box, k, () => hull(at + new Vector(roll ? 0 : dir * down * 26 * k, down * deep), turn + sway * (1 - over), 1));
        for (var i = 0; i < 16; i++)
        {
            var f = (Rnd(seed, i, 5) + t * (.7 + Rnd(seed, i, 6) * .6)) % 1;
            Puff(ctx, Spray, at + new Vector((Rnd(seed, i, 7) - .5) * box.Width * (.8 - .4 * down), 1.5 * k - Math.Sin(f * Math.PI) * 6 * k), (2.5 + 4.5 * f) * k, (1.8 + 2 * f) * k, over * (1 - f));
        }
    }

    /// <summary>A ghost ship can't sink: it thins out into green mist.</summary>
    private static void Vanish(DrawingContext ctx, double t, int seed, Rect box, Point at, double k, double sway, Action<Point, double, double> hull)
    {
        var gone = Ease(Crack, Gone - .8, t);
        hull(at + new Vector(Math.Sin(t * 7) * 2.5 * k * gone, -8 * k * gone), sway, 1 - gone);
        for (var i = 0; i < 22; i++)
        {
            var f = (Rnd(seed, i, 5) + t * .35) % 1;
            var p = at + new Vector((Rnd(seed, i, 7) - .5) * box.Width * 1.1 + Math.Sin(t + i) * 5 * k, -Rnd(seed, i, 8) * box.Height * .8 - 14 * f * k);
            Puff(ctx, Mist, p, (8 + 12 * f) * k, (5 + 7 * f) * k, Math.Sin(Math.Clamp((t - Crack) / (Gone - Crack), 0, 1) * Math.PI) * Math.Sin(f * Math.PI) * .7);
        }
    }

    private static void Gun(DrawingContext ctx, double t, int seed, Point muzzle, Point target, double k)
    {
        if (t > 2.2) return;
        var aim = target.X >= muzzle.X ? -.5 : Math.PI + .5;
        if (t < .28)
        {
            var f = 1 - t / .28;
            Puff(ctx, Glow, muzzle, (16 + 22 * f) * k, (16 + 22 * f) * k, f);
            using (ctx.PushTransform(Matrix.CreateScale((14 + 20 * f) * k, 11 * k) * Matrix.CreateRotation(aim) * Matrix.CreateTranslation(muzzle.X, muzzle.Y)))
            using (ctx.PushOpacity(Math.Min(1, f * 1.4))) ctx.DrawGeometry(Fire, null, Tongue);
        }
        for (var i = 0; i < 9; i++)
        {
            var f = Math.Clamp(t / (1.3 + Rnd(seed, i, 11) * .9), 0, 1);
            var reach = (6 + 24 * Rnd(seed, i, 12)) * (1 - Math.Pow(1 - f, 3)) * k;
            var a = aim + (Rnd(seed, i, 13) - .5) * .9;
            var r = (3 + 8 * f) * k;
            Puff(ctx, Smoke, muzzle + new Vector(Math.Cos(a) * reach, Math.Sin(a) * reach - 10 * f * k), r, r * .85, .8 * (1 - f) * Math.Min(1, t * 14));
        }
    }

    private static void Shell(DrawingContext ctx, double u, Point from, Point to, double sea, double k)
    {
        var arc = Math.Clamp(Math.Abs(to.X - from.X) * .32, 44 * k, 150 * k);
        Point On(double f) => new(from.X + (to.X - from.X) * f, from.Y + (to.Y - from.Y) * f - Math.Sin(f * Math.PI) * arc);
        for (var i = 20; i > 0; i--) // smoke first, fire close behind the ball
        {
            var f = u - i * .011;
            if (f <= 0) continue;
            var age = i / 20.0;
            Puff(ctx, age < .4 ? Fire : Smoke, On(f), (3.4 + 3.2 * age) * k, (3.4 + 3.2 * age) * k, .85 * (1 - age));
        }
        var ball = On(u);
        ctx.DrawEllipse(Shade, null, new Point(ball.X, from.Y + (to.Y - from.Y) * u + 16 * k), 4.5 * k, 1.5 * k); // its shadow on the sea
        Puff(ctx, Glow, ball, 11 * k, 11 * k, .55);
        ctx.DrawEllipse(Iron, null, ball, 4.6 * k, 4.6 * k);
    }

    private static void Blast(DrawingContext ctx, double t, int seed, Point at, double sea, double k, IBrush[] bits)
    {
        if (t > 2.4) return;
        for (var i = 0; i < 3; i++) // rings run out over the water
        {
            var f = Math.Clamp((t - i * .16) / 1.3, 0, 1);
            if (f is <= 0 or >= 1) continue;
            using (ctx.PushOpacity((1 - f) * .9)) ctx.DrawEllipse(null, Ripple, new Point(at.X, sea + 2 * k), (12 + 62 * f) * k, (3 + 14 * f) * k);
        }
        for (var i = 0; i < 5; i++) // columns of water
        {
            var f = (t - Rnd(seed, i, 21) * .15) / (.95 + .4 * Rnd(seed, i, 22));
            if (f is <= 0 or >= 1) continue;
            var h = Math.Sin(Math.Pow(f, .6) * Math.PI) * (30 + 34 * Rnd(seed, i, 23)) * k;
            using (ctx.PushOpacity(.9 * (1 - f * f)))
            using (ctx.PushTransform(Matrix.CreateScale((11 + 7 * f) * k * (i % 2 == 0 ? 1 : -1), h) * Matrix.CreateTranslation(at.X + (i - 2) * 11 * k, sea + 2 * k)))
                ctx.DrawGeometry(Foam, null, Column);
            for (var j = 0; j < 5; j++)
                Puff(ctx, Spray, new Point(at.X + ((i - 2) * 11 + (Rnd(seed, i, 60 + j) - .5) * (7 + 16 * f)) * k, sea - h * (.45 + .14 * j)), (2.4 + 3.4 * f) * k, (2.4 + 3 * f) * k, .9 * (1 - f));
        }
        for (var layer = 0; layer < 2; layer++) // soot behind, a rolling fireball of small flames in front
            for (var i = 0; i < 34; i++)
            {
                var f = Math.Clamp(t / (.45 + (layer == 0 ? 1.5 : .6) * Rnd(seed, i, 24)), 0, 1);
                var a = Rnd(seed, i, 25) * Math.Tau;
                var d = (2 + 27 * Math.Sqrt(Rnd(seed, i, 26))) * (1 - Math.Pow(1 - f, 3)) * k;
                var p = at + new Vector(Math.Cos(a) * d, Math.Sin(a) * d * .8 - (layer == 0 ? 34 : 15) * f * k);
                var r = (3.5 + 6.5 * Rnd(seed, i, 31) + (layer == 0 ? 6 : 2) * f) * k;
                if (layer == 0) Puff(ctx, Soot, p, r * 1.15, r, Math.Sin(f * Math.PI) * .6);
                else Puff(ctx, Fire, p, r, r * .95, 1 - Math.Pow(f, 1.6));
            }
        if (t < .55) Puff(ctx, Glow, at, 17 * k, 15 * k, 1 - t / .55);
        if (t < .3) Puff(ctx, Glow, at, (30 + 90 * t) * k, (30 + 90 * t) * k, 1 - t / .3);
        for (var i = 0; i < 26; i++) // sparks and wreckage thrown up, falling back
        {
            var a = -Math.PI * (.08 + .84 * Rnd(seed, i, 27));
            var v = (50 + 85 * Rnd(seed, i, 28)) * k;
            Point Thrown(double s) => new(at.X + Math.Cos(a) * v * s, at.Y + Math.Sin(a) * v * s + 72 * k * s * s);
            var p = Thrown(t);
            if (p.Y > sea + 3 * k) continue;
            if (i % 2 == 0)
            {
                if (t < 1) using (ctx.PushOpacity(1 - t)) ctx.DrawLine(Spark, Thrown(Math.Max(0, t - .05)), p);
                continue;
            }
            using (ctx.PushTransform(Matrix.CreateRotation(t * (6 + 9 * Rnd(seed, i, 29))) * Matrix.CreateTranslation(p.X, p.Y)))
                ctx.DrawRectangle(bits[i % bits.Length], null, new Rect(-3.4 * k, -1.1 * k, (4 + 4 * Rnd(seed, i, 30)) * k, 2.2 * k));
        }
    }

    private static void Burning(DrawingContext ctx, double t, int seed, Point at, Point hit, Rect box, double k)
    {
        var alive = Math.Min(1, (t - Hit) * 3) * (1 - Ease(Gone - 1.3, Gone + .3, t));
        var foot = new Point(at.X, Math.Min(hit.Y + Ease(Crack, Gone - 1, t) * (at.Y - hit.Y), at.Y - 2 * k));
        for (var i = 0; i < 12; i++) // the smoke column leans with the wind
        {
            var f = (i / 12.0 + t * .30) % 1;
            var r = (4 + 13 * f) * k;
            Puff(ctx, Soot, foot + new Vector((-22 * f * f + Math.Sin(i * 2.2 + t) * 3) * k, (-8 - 66 * f) * k), r, r * .9, alive * .75 * (1 - f) * Math.Min(1, f * 6));
        }
        Puff(ctx, Glow, foot, box.Width * .22, 13 * k, alive * (.45 + .1 * Math.Sin(t * 17)));
        for (var layer = 0; layer < 3; layer++) // red outside, yellow heart
            for (var i = 0; i < 7; i++)
            {
                var flick = .78 + .22 * Math.Sin(t * (9 + 5 * Rnd(seed, i, 42)) + i * 2.1);
                var h = (13 + 13 * Rnd(seed, i, 41)) * flick * (1 - .3 * layer) * k * alive;
                var x = (i - 3) * box.Width * .042 + Math.Sin(t * 5 + i) * k;
                using (ctx.PushTransform(Matrix.CreateScale(h * .62 * (i % 2 == 0 ? 1 : -1), h) * Matrix.CreateRotation(-.12 + .1 * Math.Sin(t * 7 + i)) * Matrix.CreateTranslation(foot.X + x, foot.Y + 2 * k)))
                    ctx.DrawGeometry(Flames[layer], null, Flame);
            }
    }

    private static void Wreckage(DrawingContext ctx, double t, int seed, Point at, Rect box, double k, IBrush[] bits)
    {
        var seen = Ease(Crack + .8, Crack + 2.2, t) * (1 - Ease(Rise, Up - .2, t));
        if (seen <= 0) return;
        for (var i = 0; i < 9; i++)
        {
            var spread = .35 + .25 * Ease(Crack, Rise, t);
            var p = at + new Vector((Rnd(seed, i, 51) - .5) * 2 * box.Width * spread, (Rnd(seed, i, 52) * 9 - 1 + Math.Sin(t * 2.3 + i * 1.9) * .9) * k);
            using (ctx.PushOpacity(seen))
            {
                ctx.DrawEllipse(null, Ripple, p + new Vector(0, 1.2 * k), 6.5 * k, 1.7 * k);
                using (ctx.PushTransform(Matrix.CreateRotation(Math.Sin(t * 1.7 + i) * .22 + (i % 3 - 1) * .2) * Matrix.CreateTranslation(p.X, p.Y)))
                    if (i % 4 == 3) ctx.DrawEllipse(null, new Pen(bits[2], 1.8 * k), default, 3 * k, 2 * k);
                    else ctx.DrawRectangle(bits[i % 3], null, new Rect(-4.5 * k, -1.2 * k, (6 + 4 * Rnd(seed, i, 53)) * k, 2.4 * k), .6, .6);
            }
        }
        for (var i = 0; i < 14; i++) // air still coming up
        {
            var f = (Rnd(seed, i, 54) + t * .8) % 1;
            Puff(ctx, Spray, at + new Vector((Rnd(seed, i, 55) - .5) * box.Width * .5, (4 - 4 * f) * k), (1 + 2.6 * f) * k, (1 + 1.8 * f) * k, seen * (1 - f));
        }
    }
}
