using Xunit.Abstractions;

namespace SeenMap.Core.Tests;

public class CameraTests(ITestOutputHelper output)
{
    private static readonly CameraType M30T = Cameras.Find("53-0-0")!;
    private static Look At(double height, double pitch, double heading = 0, double zoom = 1, double? laser = null) => new(0, Vec.Zero, height, heading, pitch, zoom, 1, laser);
    private static View View(double height, double pitch, double heading = 0) => new(At(height, pitch, heading), M30T.Thermal!, 1, height);

    [Fact]
    public void Straight_down_it_is_a_rectangle_below_the_drone()
    {
        // Thermal picture of the M30T in 50 m height: 42 m wide, 34 m high
        var ring = View(50, -90).Outline(1000);
        Assert.Equal(42.2, ring.Max(point => point.X) - ring.Min(point => point.X), 0.3);
        Assert.Equal(33.8, ring.Max(point => point.Y) - ring.Min(point => point.Y), 0.3);
        var spot = View(50, -90).At(Vec.Zero)!.Value;
        Assert.Equal(90, spot.Angle, 1);
        Assert.Equal(640 / 42.2, spot.PixelsPerMetre, 0.1);
        Assert.NotNull(View(50, -90).At(new(20.9, 0)));
        Assert.Null(View(50, -90).At(new(21.4, 0)));
        Assert.Null(View(50, -90).At(new(0, 17.2)));
    }

    [Fact]
    public void Looks_to_where_the_nose_points()
    {
        var view = View(50, -45, 90);
        Assert.Equal(50, view.Middle!.Value.X, 0.01);
        Assert.Equal(0, view.Middle.Value.Y, 0.01);
        Assert.NotNull(view.At(new(50, 10)));
        Assert.Null(view.At(new(-10, 0)));
        // Farther away the picture is wider, and a person is smaller in it
        Assert.NotNull(view.At(new(90, 40)));
        Assert.Null(view.At(new(35, 26)));
        Assert.True(view.At(new(90, 0))!.Value.PixelsPerMetre < view.At(new(35, 0))!.Value.PixelsPerMetre);
        Assert.Equal(45, view.At(new(50, 0))!.Value.Angle, 0.01);
    }

    [Fact]
    public void Over_the_horizon_it_ends_somewhere()
    {
        var view = View(50, -5);
        Assert.All(view.Outline(300), point => Assert.True(point.Length < 301));
        Assert.Null(View(50, 5).Middle);
        // Beyond straight down it looks backwards
        Assert.True(View(50, -110).Middle!.Value.Y < -15);
        Assert.NotNull(View(50, -110).At(new(0, -18)));
    }

    /// <summary>Every place in the outline is in the picture and the other way round.</summary>
    [Theory]
    [InlineData(-90, 0)]
    [InlineData(-60, 33)]
    [InlineData(-35, 200)]
    [InlineData(-100, 120)]
    public void Outline_and_picture_are_the_same(double pitch, double heading)
    {
        var view = View(40, pitch, heading);
        var ring = view.Outline(400);
        var different = 0;
        for (var x = -200; x <= 200; x += 3)
            for (var y = -200; y <= 200; y += 3)
                if (view.At(new(x, y)) is not null != Outline.Holds(ring, new(x, y))) different++;
        Assert.InRange(different, 0, 12);
    }

    [Fact]
    public void Zoom_is_understood_as_each_camera_reports_it()
    {
        var m4t = Cameras.Find("89-0-0")!;
        // From real flights: 180/317 is the wide lens, 20160/317 the largest zoom, 112
        Assert.Equal(1, m4t.VisibleZoom(0.5678233438), 0.001);
        Assert.Equal(7, m4t.VisibleZoom(3.975), 0.01);
        Assert.Equal(112, m4t.VisibleZoom(63.5962145), 0.01);
        Assert.Equal((1, 2), (m4t.ThermalZoom(2), m4t.ThermalZoom(4)));
        // Whole numbers: 2 can be 2.5, and the narrower picture counts
        Assert.Equal((1, 2.5), (M30T.VisibleZoom(1), M30T.VisibleZoom(2)));
        // 70 mm lens of the M4T, 28 degrees wide
        Assert.Equal(27, 2 * Math.Atan(m4t.Visible.Side(2.92)) * 180 / Math.PI, 0.5);
    }

    [Fact]
    public void Only_a_lens_shows_more_a_cut_out_does_not()
    {
        // The thermal picture twice as large: half as wide, but a person has as many pixels as before
        var (whole, large) = (new View(At(50, -90), M30T.Thermal!, 1, 50), new View(At(50, -90), M30T.Thermal!, 2, 50));
        Assert.Equal(whole.At(Vec.Zero)!.Value.PixelsPerMetre, large.At(Vec.Zero)!.Value.PixelsPerMetre, 0.01);
        Assert.NotNull(whole.At(new(15, 0)));
        Assert.Null(large.At(new(15, 0)));
        // The zoom camera shows more, up to the end of its lens
        double Pixels(double zoom) => M30T.Visible.Pixels(zoom);
        Assert.Equal((1920, 1920, 1920), (Pixels(1), Pixels(5), Pixels(16.9)));
        Assert.Equal(4000 / 3.0, Pixels(3), 1); // cut out of the wide picture
        Assert.Equal(845, Pixels(80), 1);
    }

    [Fact]
    public void Laser_shows_that_the_camera_was_turned()
    {
        static Vec Hit(double bearing) => Vec.Towards(bearing, 100);
        var fixedCamera = new Direction(Pan.None);
        Assert.Equal(20, fixedCamera.Of(0, Vec.Zero, 20, Hit(80), -45));
        Assert.Null(fixedCamera.Of(1, Vec.Zero, null, Hit(80), -45));

        var follows = new Direction(Pan.Follows);
        Assert.Equal(20, follows.Of(0, Vec.Zero, 20, null, -45));
        Assert.Equal(20, follows.Of(2, Vec.Zero, 20, Hit(23), -45)); // a fault, not a turn
        Assert.Equal(65, follows.Of(4, Vec.Zero, 20, Hit(65), -45)!.Value, 0.01);
        Assert.Equal(67, follows.Of(6, Vec.Zero, 22, null, -45)!.Value, 0.01); // still turned
        Assert.Null(follows.Of(70, Vec.Zero, 22, null, -45)); // too long ago, and it can have been turned again
        Assert.Null(follows.Of(200, Vec.Zero, 30, null, -45));
        Assert.Equal(30, follows.Of(202, Vec.Zero, 30, Hit(30), -45)!.Value, 0.01); // and back
        Assert.Equal(90, follows.Of(204, Vec.Zero, 90, Hit(60), -45)!.Value, 0.01); // in a turn the laser is late
        Assert.Equal(90, follows.Of(206, Vec.Zero, 90, new(0, 5), -45)!.Value, 0.01); // too near

        var free = new Direction(Pan.Free);
        Assert.Null(free.Of(0, Vec.Zero, 20, null, -45));
        Assert.Equal(-90, free.Of(2, Vec.Zero, 20, Hit(270), -45)!.Value, 0.01);
    }

    // ---- Findings of the second review on 2026-12-26 ----
    /// <summary>The cameras of the M30T and of the H series can look backwards below the drone.</summary>
    [Fact]
    public void Beyond_straight_down_it_looks_backwards()
    {
        // The laser hits 40 m behind the drone, the camera has not been turned
        var follows = new Direction(Pan.Follows);
        Assert.Equal(20, follows.Of(0, Vec.Zero, 20, null, -110));
        Assert.Equal(20, follows.Of(2, Vec.Zero, 20, Vec.Towards(200, 40), -110)!.Value, 0.01);
        Assert.Equal(20, follows.Of(4, Vec.Zero, 20, null, -50));
        Assert.Equal(20, Angles.Turn(new Direction(Pan.Free).Of(0, Vec.Zero, 0, Vec.Towards(200, 40), -110)!.Value), 0.01);
        // More than such a camera can turn: a fault
        Assert.Equal(20, follows.Of(6, Vec.Zero, 20, Vec.Towards(186, 89), -46));
        // Lower and upper edge are the same as ahead, the other way round
        foreach (var pitch in new[] { -80, -65, -90, -40 })
        {
            var (near, far) = View(50, pitch).Edges(0.9);
            var (back, front) = View(50, -180 - pitch).Edges(0.9);
            Assert.Equal((-far, -near), (back, front), (a, b) => Math.Abs(a.Item1 - b.Item1) < 0.01 && Math.Abs(a.Item2 - b.Item2) < 0.01);
            Assert.NotNull(View(50, pitch).At(new(0, (near + far) / 2)));
        }
    }

    [Fact]
    public void Sun_stands_where_it_should()
    {
        var emden = new GeoPoint(53.37, 7.2);
        static double Time(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeSeconds();
        // Noon at the longest and the shortest day: 90 - 53.37 +- 23.44
        Assert.Equal(60.07, Sun.Height(Time("2026-06-21T11:33:00Z"), emden), 0.1);
        Assert.Equal(13.19, Sun.Height(Time("2026-12-21T11:29:00Z"), emden), 0.1);
        // Equinox: sunset around 18:35 CET, 17:35 UTC
        Assert.Equal(0, Sun.Height(Time("2026-03-20T17:36:00Z"), emden), 1.0);
        Assert.True(Sun.IsDark(Time("2026-12-26T00:40:00Z"), emden));
        Assert.False(Sun.IsDark(Time("2026-12-26T09:00:00Z"), emden));
    }

    /// <summary>
    /// The laser measures the middle of the picture. The height of the ground comes from what was measured before, as in the
    /// program, not from the same sample.
    /// </summary>
    [Fact]
    public void Middle_of_the_picture_is_where_the_laser_hits()
    {
        if (!RealFlights.Exist) return;
        var errors = new Dictionary<(string, int), List<(double Error, double Sideways, double Away)>>();
        foreach (var flight in RealFlights.All)
        {
            var ground = new Ground();
            foreach (var (look, target) in flight.Looks)
            {
                if (target is { } hit && look.Height > 5 && look.Pitch is < -10 and >= -95 && look.Laser > 3)
                {
                    var view = new View(look, flight.Camera.Visible, 1, ground.Above(look));
                    var middle = view.Middle!.Value;
                    var ahead = Vec.Towards(look.Heading);
                    var miss = middle - hit;
                    var key = (flight.Camera.Name, look.Pitch < -60 ? 60 : look.Pitch < -30 ? 30 : 10);
                    if (!errors.TryGetValue(key, out var list)) errors[key] = list = [];
                    list.Add((miss.Length, Math.Abs(miss.X * ahead.Y - miss.Y * ahead.X), hit.DistanceTo(look.Place)));
                }
                ground.Add(look);
            }
        }
        double Part(IEnumerable<double> values, double share) => values.Order().ToList() is var list ? list[(int)((list.Count - 1) * share)] : 0;
        foreach (var (key, list) in errors.OrderBy(entry => entry.Key)) output.WriteLine($"{key.Item1} steiler als {key.Item2}°: {list.Count} Messungen, Fehler {Part(list.Select(e => e.Error), 0.5):F1} / {Part(list.Select(e => e.Error), 0.9):F1} m, davon seitlich {Part(list.Select(e => e.Sideways), 0.5):F1} / {Part(list.Select(e => e.Sideways), 0.9):F1} m, Mitte {Part(list.Select(e => e.Away), 0.5):F0} m weg");
        foreach (var camera in new[] { "M30T", "M4T" })
        {
            Assert.True(Part(errors[(camera, 60)].Select(e => e.Error), 0.9) < 3);
            Assert.True(Part(errors[(camera, 30)].Select(e => e.Error), 0.5) < 3);
            Assert.True(Part(errors[(camera, 10)].Select(e => e.Error), 0.5) < 10);
        }
    }
}
