using System.Diagnostics;
using Xunit.Abstractions;

namespace SeenMap.Core.Tests;

public class RasterTests(ITestOutputHelper output)
{
    private static readonly CameraType M30T = Cameras.Find("53-0-0")!;
    private static readonly Rules Usual = new();

    /// <summary>Straight to the north, a sample every two seconds.</summary>
    private static Raster Fly(double height, double speed, double pitch, double zoom = 1, double gapAt = -1, Watching watching = Watching.Thermal, double length = 400)
    {
        var raster = new Raster(0);
        var flight = new Flight(M30T, raster, watching);
        for (var time = 0.0; time * speed <= length; time += 2)
            if (time < gapAt || time > gapAt + 10 || gapAt < 0) flight.Add(new(1000 + time, new(0, time * speed), height, 0, pitch, zoom, 1, null));
        return raster;
    }

    private static Level At(Raster raster, double x, double y) => Raster.CellAt(new(x, y)) is var cell ? raster.LevelAt(cell.X, cell.Y, Usual) : 0;

    [Fact]
    public void Slow_and_low_is_seen_fast_or_high_is_not()
    {
        // 34 m of ground in the picture: at 5 m/s for 6 s
        Assert.Equal(Level.Seen, At(Fly(50, 5, -90), 0, 200));
        Assert.Equal(Level.Seen, At(Fly(50, 5, -90), 15, 200));
        Assert.Equal(Level.None, At(Fly(50, 5, -90), 30, 200));
        Assert.Equal(Level.Faint, At(Fly(50, 12, -90), 0, 200));
        Assert.Equal(Level.Faint, At(Fly(120, 5, -90), 0, 200)); // a person has three pixels
        Assert.Equal(Level.Faint, At(Fly(50, 5, -10), 0, 380)); // over the grass
        // Twice makes it good
        var raster = Fly(50, 8, -90);
        Assert.Equal(Level.Faint, At(raster, 0, 200));
        var again = new Flight(M30T, raster, Watching.Thermal);
        for (var time = 0; time < 50; time += 2) again.Add(new(2000 + time, new(0, time * 8), 50, 0, -90, 1, 1, null));
        Assert.Equal(Level.Seen, At(raster, 0, 200));
        Assert.Equal(2, raster.At(0, 40).Passes);
    }

    [Fact]
    public void What_is_unknown_is_not_seen()
    {
        // Ten seconds without data
        var raster = Fly(50, 5, -90, gapAt: 40);
        Assert.Equal(Level.Seen, At(raster, 0, 100));
        Assert.Equal(Level.None, At(raster, 0, 225));
        // Somebody looks through the zoom of the visible camera: the thermal picture was perhaps not watched
        Assert.Equal(Level.Faint, At(Fly(50, 5, -90, zoom: 8), 0, 200));
        // Zoomed in the visible picture is narrow
        Assert.Equal(Level.None, At(Fly(50, 5, -90, zoom: 8, watching: Watching.Visible), 15, 200));
        // On the ground nothing is seen
        Assert.True(Fly(1.5, 0.5, -90).IsEmpty);
    }

    /// <summary>
    /// The Norwegian police searches like this (white paper on search techniques): 100 m high, 75 degrees down, lines 50 m
    /// apart, 2 to 5 m/s, counted strip 60 m. What works there must not be a gap here, and twice as fast not good.
    /// </summary>
    [Theory]
    [InlineData(3, true)]
    [InlineData(10, false)]
    public void Practice_of_the_norwegian_police_counts(double speed, bool isGood)
    {
        var m4t = Cameras.Find("89-0-0")!;
        var raster = new Raster(0);
        for (var line = 0; line < 4; line++)
        {
            var flight = new Flight(m4t, raster, Watching.Thermal);
            for (var time = 0.0; time * speed < 500; time += 2) flight.Add(new(1000 + line * 1000 + time, new(line * 50, line % 2 == 0 ? time * speed : 500 - time * speed), 100, line % 2 * 180, -75, 1, 1, null));
        }
        var area = new Area([new(0, 100), new(150, 100), new(150, 400), new(0, 400)], 100, 0);
        var share = area.All(raster, Usual);
        output.WriteLine($"{speed} m/s: {share.Seen:P0} gut, {share.Faint:P0} schwach");
        if (isGood) Assert.True(share.Seen > 0.95); else Assert.True(share.Seen < 0.3);
    }

    [Fact]
    public void Visible_picture_needs_light_and_more_pixels()
    {
        Raster Fly(double height, double zoom, bool isDark)
        {
            var raster = new Raster(0);
            var flight = new Flight(M30T, raster, Watching.Visible, isDark: _ => isDark);
            for (var time = 0; time < 40; time += 2) flight.Add(new(1000 + time, Vec.Zero, height, 0, -90, zoom, 1, null));
            return raster;
        }
        Assert.Equal(Level.Seen, At(Fly(50, 1, false), 0, 0));
        Assert.Equal(Level.Faint, At(Fly(50, 1, true), 0, 0));
        Assert.Equal(Level.Faint, At(Fly(110, 1, false), 0, 0)); // 8 cm in a pixel
        Assert.Equal(Level.Seen, At(Fly(110, 5, false), 0, 0));
        // The thermal camera does not care
        var night = new Raster(0);
        var thermal = new Flight(M30T, night, Watching.Both, isDark: _ => true);
        for (var time = 0; time < 20; time += 2) thermal.Add(new(1000 + time, Vec.Zero, 50, 0, -90, 1, 1, null));
        Assert.Equal(Level.Seen, At(night, 0, 0));
    }

    [Fact]
    public void A_fast_turn_is_only_a_blur()
    {
        var raster = new Raster(0);
        var flight = new Flight(M30T, raster, Watching.Thermal);
        for (var i = 0; i < 10; i++) flight.Add(new(1000 + 2 * i, Vec.Zero, 50, i % 2 * 170, -45, 1, 1, null));
        Assert.True(raster.IsEmpty);
    }

    [Fact]
    public void Area_with_fields_and_gaps()
    {
        // 200 x 300 m, flown on the line in the middle only
        var raster = Fly(50, 4, -90);
        var area = new Area([new(-100, 50), new(100, 50), new(100, 350), new(-100, 350)], 100, 0);
        Assert.Equal(60000, area.Size);
        Assert.Equal(["A1", "B1", "A2", "B2", "A3", "B3"], area.Fields.Select(field => field.Name));
        Assert.True(Outline.Holds(area.Fields[0].Ring, new(-99, 349))); // A1 is in the north-west
        var all = area.All(raster, Usual);
        Assert.InRange(all.Seen, 0.13, 0.22);
        Assert.True(all.Last > 1080);
        var gaps = area.Gaps(raster, Usual, out _);
        Assert.Equal(2, gaps.Count); // on both sides
        Assert.InRange(gaps[0].Size, 22000, 27000);
        Assert.All(gaps, gap => Assert.NotEqual(Level.Seen, At(raster, gap.Place.X, gap.Place.Y)));
        // Searched on foot: no gap any more, but not seen by a camera either
        IReadOnlySet<(int, int)> Fields(params string[] names) => area.Fields.Where(field => names.Contains(field.Name)).SelectMany(field => field.Cells).ToHashSet();
        area.Ticked = Fields("A1", "A2", "A3");
        Assert.True(area.Gaps(raster, Usual, out _).Count < gaps.Count);
        var share = area.ShareOf(area.Fields[0].Cells, raster, Usual);
        Assert.True(share is { IsDone: true, IsNearlyAll: true, Covered: 1, None: 0, Faint: 0 } && share.Seen < 0.5);
        area.Ticked = new HashSet<(int, int)>();
        Assert.Equal(3, gaps[0].Fields.Count);
        // A wood in the west of A1: neither seen nor a gap
        area.Hidden = Outline.Cells([new(-100, 250), new(-50, 250), new(-50, 350), new(-100, 350)]).ToHashSet();
        var field = area.ShareOf(area.Fields[0].Cells, raster, Usual);
        Assert.Equal(0.5, field.Hidden, 0.01);
        area.Ticked = Fields("B1", "A2", "B2", "A3", "B3");
        Assert.Equal(1, field.Hidden + field.Seen + area.Gaps(raster, Usual, out _).Sum(gap => gap.Size) / 10000, 0.01);
        area.Ticked = Fields("A1");
        Assert.Equal((0, 1), (area.ShareOf(area.Fields[0].Cells, raster, Usual).Hidden, area.ShareOf(area.Fields[0].Cells, raster, Usual).Covered));
        area.Ticked = new HashSet<(int, int)>();
        area.Hidden = new HashSet<(int, int)>();
        // Half a field at the edge belongs to it only as far as the area goes
        var corner = new Area([new(0, 0), new(150, 0), new(0, 150)], 100, 0);
        Assert.Equal(corner.Size, corner.Fields.Sum(field => field.Cells.Count * 25.0));
        // and is drawn like that, turned or not
        foreach (var angle in new[] { 0, 20, -45 })
        {
            var turned = new Area([new(0, 0), new(150, 0), new(0, 150)], 40, angle);
            Assert.Equal(150 * 150 / 2, turned.Fields.Sum(field => Math.Abs(Outline.Size(field.Ring))), 100.0); // but for slivers without a square
            Assert.Equal(turned.Size, turned.Fields.Sum(field => field.Cells.Count * 25.0));
            Assert.All(turned.Fields, field => Assert.All(field.Cells, cell => Assert.True(Outline.Holds(field.Ring, Raster.Middle(cell.X, cell.Y)))));
        }
        // Lines that cross
        Assert.True(Outline.IsCrossed([new(0, 0), new(100, 100), new(100, 0), new(0, 100)]));
        Assert.False(Outline.IsCrossed([new(0, 0), new(100, 0), new(20, 20), new(0, 100)]));
    }

    // ---- Findings of the review on 2026-12-26 ----
    /// <summary>A strip that was never in the picture is a gap in whatever direction it runs.</summary>
    [Fact]
    public void Slanting_strip_is_a_gap()
    {
        for (var angle = 0; angle < 180; angle += 15)
        {
            // Two lines 48 m apart, the picture is 38 m wide
            var raster = new Raster(0);
            foreach (var side in new[] { -24, 24 })
            {
                var flight = new Flight(M30T, raster, Watching.Thermal);
                for (var time = 0; time < 300; time += 2) flight.Add(new(1000 + time, Vec.Towards(angle, time * 3 - 450) + Vec.Towards(angle + 90, side), 50, angle, -90, 1, 1, null));
            }
            var area = new Area([.. new Vec[] { new(-20, -300), new(20, -300), new(20, 300), new(-20, 300) }.Select(point => Vec.Towards(angle + 90, point.X) + Vec.Towards(angle, point.Y))], 100, angle);
            var gaps = area.Gaps(raster, Usual, out var rest);
            Assert.InRange(gaps.Sum(gap => gap.Size), 2500, 9000);
            Assert.Equal((1 - area.All(raster, Usual).Seen) * area.Size, gaps.Sum(gap => gap.Size) + rest, 1.0);
        }
        // Too small for the list: at least their sum
        var small = new Area([new(0, 0), new(15, 0), new(15, 15), new(0, 15)], 100, 0);
        Assert.Empty(small.Gaps(new(0), Usual, out var left));
        Assert.Equal(225, left);
    }

    [Fact]
    public void Two_pictures_side_by_side_are_not_twice_the_time()
    {
        Cell Fly(Watching watching)
        {
            var raster = new Raster(0);
            var flight = new Flight(M30T, raster, watching);
            for (var time = 0; time <= 4; time += 2) flight.Add(new(1000 + time, Vec.Zero, 30, 0, -90, 1, 1, null));
            return raster.At(0, 0);
        }
        var (thermal, visible, both) = (Fly(Watching.Thermal), Fly(Watching.Visible), Fly(Watching.Both));
        Assert.Equal(4, both.Any, 0.01);
        Assert.Equal(Math.Max(thermal.Good, visible.Good), both.Good, 0.01);
        Assert.True(both.Good <= 4.01);
    }

    [Fact]
    public void Unknown_zoom_counts_as_zoomed()
    {
        var raster = new Raster(0);
        var flight = new Flight(M30T, raster, Watching.Thermal);
        for (var time = 0; time < 20; time += 2) flight.Add(new(1000 + time, Vec.Zero, 50, 0, -90, double.NaN, 1, null));
        Assert.Equal(Level.Faint, At(raster, 0, 0));
        Assert.Contains("unbekannt", Advice.Of(M30T, new(0, Vec.Zero, 50, 0, -90, double.NaN, 1, null), 50, 0, Watching.Thermal, false, Usual).Text);
    }

    [Fact]
    public void After_landing_the_height_counts_from_the_new_place()
    {
        var raster = new Raster(0);
        var flight = new Flight(M30T, raster, Watching.Thermal);
        for (var time = 0; time < 20; time += 2) flight.Add(new(1000 + time, Vec.Zero, 20, 0, -90, 1, 1, 60)); // the ground lies 40 m lower
        flight.Add(new(1030, Vec.Zero, 0, 0, -90, 1, 1, null));
        for (var time = 0; time < 20; time += 2) flight.Add(new(1040 + time, new(500, 0), 40, 0, -90, 1, 1, null));
        Assert.Equal(40, flight.Now!.Value.Height);
        for (var time = 0; time < 20; time += 2) flight.Add(new(1070 + time, Vec.Zero, 40, 0, -90, 1, 1, null));
        Assert.Equal(40, flight.Now!.Value.Height);
    }

    /// <summary>Without a direction only the circle counts that is in the picture whatever it is.</summary>
    [Fact]
    public void Straight_down_the_direction_does_not_matter()
    {
        var h20t = Cameras.Find("43-0-0")!;
        Raster Fly(double heading, double pitch)
        {
            var raster = new Raster(0);
            var flight = new Flight(h20t, raster, Watching.Thermal);
            for (var time = 0; time < 20; time += 2) flight.Add(new(1000 + time, Vec.Zero, 50, heading, pitch, 1, 1, null));
            return raster;
        }
        Assert.Equal(Level.Seen, At(Fly(double.NaN, -90), 0, 0));
        Assert.True(Fly(double.NaN, -60).IsEmpty);
        // Never more than with any direction
        foreach (var pitch in new[] { -90, -86, -82 })
        {
            var unknown = Fly(double.NaN, pitch).Cells().Where(cell => Raster.LevelOf(cell.Cell, Usual) == Level.Seen).Select(cell => (cell.X, cell.Y)).ToHashSet();
            if (pitch < -84) Assert.NotEmpty(unknown);
            for (var heading = 0; heading < 360; heading += 30) Assert.Subset(Fly(heading, pitch).Cells().Where(cell => Raster.LevelOf(cell.Cell, Usual) == Level.Seen).Select(cell => (cell.X, cell.Y)).ToHashSet(), unknown);
        }
    }

    /// <summary>Whoever does what the page says has seen the line below the picture after one flight.</summary>
    [Fact]
    public void Advice_holds()
    {
        var random = new Random(1);
        var (good, fast) = (0, 0);
        for (var i = 0; i < 400; i++)
        {
            var camera = Cameras.Find(random.Next(2) == 0 ? "53-0-0" : "89-0-0")!;
            var (height, pitch, speed) = (20 + random.NextDouble() * 100, -90 + random.NextDouble() * 55, 1 + random.NextDouble() * 14);
            var look = new Look(0, Vec.Zero, height, 0, pitch, 1, 1, null);
            var advice = Advice.Of(camera, look, height, speed, Watching.Thermal, false, Usual);
            Level Fly(double at)
            {
                var raster = new Raster(0);
                var flight = new Flight(camera, raster, Watching.Thermal);
                for (var time = 0.0; time * at < 900; time += 1) flight.Add(look with { Time = 1000 + time, Place = new(2.5, time * at - 300) });
                return At(raster, 2.5, 200);
            }
            if (advice.IsGood)
            {
                good++;
                Assert.True(Fly(speed) == Level.Seen || Fly(speed * 0.85) == Level.Seen, $"{camera.Name} {height:F0} m {pitch:F0}° {speed:F1} m/s: {advice.Text}");
            }
            else if (advice.Text.StartsWith("zu schnell"))
            {
                fast++;
                Assert.NotEqual(Level.Seen, Fly(speed * 1.15));
                Assert.True(Fly(double.Parse(advice.Text.Split("höchstens ")[1].Split(' ')[0]) * 0.85) == Level.Seen, $"{camera.Name} {height:F0} m {pitch:F0}° {speed:F1} m/s: {advice.Text}");
            }
        }
        Assert.True(good > 40 && fast > 40, $"{good} {fast}");
    }

    /// <summary>Whoever looks at both and zooms in searches with the visible picture.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(10, false)]
    [InlineData(1, true)]
    [InlineData(5, true)]
    public void Advice_for_both_pictures_holds(double zoom, bool isDark)
    {
        var good = 0;
        foreach (var speed in new[] { 0.5, 1.5, 3, 6, 12 })
            foreach (var height in new[] { 40, 80 })
            {
                var look = new Look(0, Vec.Zero, height, 0, -75, zoom, 1, null);
                var advice = Advice.Of(M30T, look, height, speed, Watching.Both, isDark, Usual);
                var raster = new Raster(0);
                var flight = new Flight(M30T, raster, Watching.Both, isDark: _ => isDark);
                for (var time = 0.0; time * speed < 400; time += 1) flight.Add(look with { Time = 1000 + time, Place = new(2.5, time * speed - 200) });
                if (!advice.IsGood) continue;
                good++;
                Assert.True(At(raster, 2.5, 100) == Level.Seen, $"{height} m {speed} m/s: {advice.Text}");
            }
        Assert.Equal(isDark && zoom > 3, good == 0);
    }

    [Fact]
    public void Outline_goes_around_with_holes()
    {
        var cells = new HashSet<(int, int)>();
        for (var x = 0; x < 20; x++) for (var y = 0; y < 20; y++) if (x is < 8 or > 11 || y is < 8 or > 11) cells.Add((x, y));
        var rings = Outline.Of(cells, 5).ToList();
        Assert.Equal(2, rings.Count);
        Assert.Equal((400 - 16) * 25, rings.Sum(Outline.Size));
        Assert.Equal(4, Outline.Simple(rings.MaxBy(Outline.Size)!, 2).Count);
    }

    /// <summary>All real flights together: does it stay fast, and is the result plausible?</summary>
    [Fact]
    public void Real_flights()
    {
        if (!RealFlights.Exist) return;
        double seconds = 0, watch = 0;
        foreach (var watching in new[] { Watching.Thermal, Watching.Visible })
        {
            var rows = new List<(string Name, double Minutes, double Seen, double Faint)>();
            foreach (var real in RealFlights.All)
            {
                var clock = Stopwatch.StartNew();
                var raster = new Raster(real.Looks[0].Look.Time);
                var flight = new Flight(real.Camera, raster, watching);
                foreach (var (look, _) in real.Looks) flight.Add(look);
                watch += clock.Elapsed.TotalSeconds;
                seconds += real.Looks[^1].Look.Time - real.Looks[0].Look.Time;
                var cells = raster.Cells().ToList();
                rows.Add((real.Camera.Name, (real.Looks[^1].Look.Time - real.Looks[0].Look.Time) / 60, cells.Count(cell => Raster.LevelOf(cell.Cell, Usual) == Level.Seen) * 25 / 1e4, cells.Count(cell => Raster.LevelOf(cell.Cell, Usual) == Level.Faint) * 25 / 1e4));
            }
            output.WriteLine($"{watching}: je Flug gut gesehen (ha) {string.Join(" ", rows.Select(row => $"{row.Seen:F1}/{row.Faint:F0}"))}");
            output.WriteLine($"   zusammen {rows.Sum(row => row.Seen):F0} ha gut, {rows.Sum(row => row.Faint):F0} ha schwach in {rows.Sum(row => row.Minutes):F0} min");
        }
        // How much of it is there only because of looks flatter than 30 degrees? They are made uncertain here, so they do not count
        foreach (var camera in new[] { "M30T", "M4T" })
        {
            HashSet<(int, int, int)> Seen(bool withFlat) => [.. RealFlights.All.Where(real => real.Camera.Name == camera).SelectMany((real, i) =>
            {
                var raster = new Raster(real.Looks[0].Look.Time);
                var flight = new Flight(real.Camera, raster, Watching.Thermal);
                foreach (var (look, _) in real.Looks) flight.Add(withFlat || look.Pitch < -30 ? look : look with { VisibleZoom = double.NaN });
                return raster.Cells().Where(cell => Raster.LevelOf(cell.Cell, Usual) == Level.Seen).Select(cell => (i, cell.X, cell.Y)).ToList();
            })];
            var (all, steep) = (Seen(true), Seen(false));
            output.WriteLine($"{camera}: {(all.Count - steep.Count) * 100.0 / all.Count:F0} % des Grüns nur aus Blicken flacher als 30°");
        }
        output.WriteLine($"{seconds / 3600:F1} Flugstunden in {watch:F1} s");
        Assert.True(watch / (seconds / 3600) < 5);
    }
}
