using Xunit.Abstractions;

namespace SeenMap.Core.Tests;

public class HeightTests(ITestOutputHelper output)
{
    [Fact]
    public void Places_in_UTM()
    {
        // Calculated with PROJ (cs2cs EPSG:4326 EPSG:25832)
        foreach (var (latitude, longitude, east, north) in Known)
        {
            var place = Utm.From(new(latitude, longitude));
            Assert.Equal(east, place.X, 0.01);
            Assert.Equal(north, place.Y, 0.01);
        }
    }
    private static readonly (double, double, double, double)[] Known = [(53.4045, 7.262, 384460.303, 5918676.464), (53.7, 6.7, 348166.326, 5952600.984), (52.0, 10.5, 602972.982, 5762100.49), (47.5, 12.9, 793702.76, 5268104.926)];

    /// <summary>A real file of the survey office, only on the development computer.</summary>
    [Fact]
    public void Trees_and_houses_stand_out()
    {
        const string folder = "/data/scratch/lgln";
        if (!File.Exists($"{folder}/dom.tif")) return;
        float[] Load(string name, int level)
        {
            var file = File.ReadAllBytes($"{folder}/{name}.tif");
            var picture = HeightFile.Read(file.AsSpan(0, 16384))[level];
            output.WriteLine($"{name} {picture.Width} x {picture.Height}, {picture.MetresPerPixel} m, {picture.West} {picture.North}, {picture.Tiles.Sum(tile => tile.Length)} Byte");
            return HeightFile.Unpack(picture, [.. picture.Tiles.Select(tile => file[(int)tile.Offset..(int)(tile.Offset + tile.Length)])]);
        }
        foreach (var level in new[] { 0, 1 })
        {
            var (surface, ground) = (Load("dom", level), Load("dgm", level));
            var above = surface.Zip(ground, (a, b) => a < -100 || b < -100 ? float.NaN : a - b).ToList();
            output.WriteLine($"Boden {ground.Where(h => h > -100).Min():F2} bis {ground.Max():F2} m, Oberfläche bis {surface.Max():F2} m, ohne Wert {above.Count(float.IsNaN)}");
            output.WriteLine($"über 2 m: {above.Count(h => h > 2) * 100.0 / above.Count:F1} %, unter -1 m: {above.Count(h => h < -1) * 100.0 / above.Count:F2} %");
        }
    }

    [Fact]
    public void Squares_find_their_heights()
    {
        var origin = new GeoPoint(53.4045, 7.262);
        // A wood of 10 m in the north-east quarter of every kilometre, a corner without data in the south-west
        var (surface, ground) = (new short[HeightTile.Side * HeightTile.Side], new short[HeightTile.Side * HeightTile.Side]);
        for (var y = 0; y < HeightTile.Side; y++)
            for (var x = 0; x < HeightTile.Side; x++) surface[y * HeightTile.Side + x] = x >= 250 && y < 250 ? (short)100 : x < 20 && y >= 480 ? HeightTile.Unknown : (short)3;
        var cells = Outline.Cells([new(-900, -900), new(900, -900), new(900, 900), new(-900, 900)]).ToList();
        var tiles = Relief.Tiles(cells, origin);
        Assert.InRange(tiles.Count, 4, 9);
        var relief = new Relief(cells, origin, tiles.ToDictionary(tile => tile, tile => new HeightTile(tile.East, tile.North, surface, ground)));
        var wrong = 0;
        foreach (var cell in cells)
        {
            var place = Utm.From(origin.Move(Raster.Middle(cell.X, cell.Y)));
            var (x, y) = (place.X % 1000, place.Y % 1000);
            if ((x > 500 && y > 500) != relief.Hidden.Contains(cell)) wrong += Math.Abs(x - 500) < 4 || Math.Abs(y - 500) < 4 || Math.Min(x, y) < 4 || Math.Max(x, y) > 996 ? 0 : 1;
        }
        Assert.Equal(0, wrong);
        Assert.InRange(relief.Unknown, 40, 300);
        // Half of them is missing
        Assert.InRange(new Relief(cells, origin, tiles.Take(tiles.Count / 2).ToDictionary(tile => tile, tile => new HeightTile(tile.East, tile.North, surface, ground))).Unknown, 10000, 120000);
    }

    /// <summary>A row of trees from west to east, 10 m high, and the drone looks over it from the south.</summary>
    [Theory]
    [InlineData(-45, 0, 10)] // as far behind it as it is high
    [InlineData(-30, 0, 17)]
    [InlineData(-90, 0, 0)] // from above nothing is hidden beside it
    [InlineData(-45, 8, 18)] // the ground behind it lies 8 m lower: a dyke with trees
    public void Behind_a_row_of_trees_nothing_is_seen(double pitch, double lower, double shadow)
    {
        var origin = new GeoPoint(53.4045, 7.262);
        var cells = Outline.Cells([new(-200, -200), new(200, -200), new(200, 200), new(-200, 200)]).ToList();
        var home = Utm.From(origin);
        // The frames are turned against each other by 1.4 degrees
        var north = (Utm.From(origin.Move(new(0, 100))) - home) * 0.01;
        HeightTile Tile((int East, int North) tile)
        {
            var (surface, ground) = (new short[HeightTile.Side * HeightTile.Side], new short[HeightTile.Side * HeightTile.Side]);
            for (var i = 0; i < surface.Length; i++)
            {
                var place = new Vec(tile.East * 1000 + i % HeightTile.Side * 2 + 1, (tile.North + 1) * 1000 - i / HeightTile.Side * 2 - 1) - home;
                var y = place.X * north.X + place.Y * north.Y;
                ground[i] = (short)(y > 10 ? -lower * 10 : 0);
                surface[i] = (short)(y is > 0 and < 10 ? 100 : ground[i]);
            }
            return new(tile.East, tile.North, surface, ground);
        }
        var relief = new Relief(cells, origin, Relief.Tiles(cells, origin).ToDictionary(tile => tile, Tile));
        Assert.True(relief.Hidden.Count is > 150 and < 260);
        // The row goes on beside the area
        Assert.All(relief.HiddenBeside, cell => Assert.True(Math.Abs((cell.X + 0.5) * 5) > 200 && cell.Y is >= -1 and <= 2));
        Assert.True(relief.HiddenBeside.Count > 60);
        // The middle of the picture is 10 m behind the trees
        var height = 50.0;
        var place = new Vec(2.5, 20 - (pitch > -89 ? height / Math.Tan(-pitch * Math.PI / 180) : 0));
        var raster = new Raster(0);
        raster.Add(new View(new(1000, place, height, 0, pitch, 1, 1, null), Cameras.Find("53-0-0")!.Thermal!, 1, height), 1000, 10, true, relief);
        double Hidden() => Enumerable.Range(2, 8).TakeWhile(y => raster.At(0, y).Any == 0).Count() * Raster.Size;
        Assert.Equal(shadow, Hidden(), 5.0);
        // In front of them, and far enough behind them
        Assert.True(raster.At(0, -1).Any > 0 || pitch < -80);
        Assert.True(raster.At(0, 7).Any > 0 || pitch < -80);
        // Nothing is known: everything as before
        var other = new Raster(0);
        other.Add(new View(new(1000, place, height, 0, pitch, 1, 1, null), Cameras.Find("53-0-0")!.Thermal!, 1, height), 1000, 10, true);
        Assert.True(other.At(0, 2).Any > 0);
    }

    // ---- Findings of the second review on 2026-12-26 ----
    /// <summary>Flat in the south, from there on it rises (or falls) over 100 m to another height.</summary>
    private static Relief Slope(double other)
    {
        var origin = new GeoPoint(53.4045, 7.262);
        var cells = Outline.Cells([new(-200, -300), new(200, -300), new(200, 300), new(-200, 300)]).ToList();
        var home = Utm.From(origin);
        var north = (Utm.From(origin.Move(new(0, 100))) - home) * 0.01;
        return new(cells, origin, Relief.Tiles(cells, origin).ToDictionary(tile => tile, tile =>
        {
            var ground = new short[HeightTile.Side * HeightTile.Side];
            for (var i = 0; i < ground.Length; i++)
            {
                var place = new Vec(tile.East * 1000 + i % HeightTile.Side * 2 + 1, (tile.North + 1) * 1000 - i / HeightTile.Side * 2 - 1) - home;
                ground[i] = (short)(Math.Clamp((place.X * north.X + place.Y * north.Y) / 100, 0, 1) * other * 10);
            }
            return new HeightTile(tile.East, tile.North, ground, ground);
        }));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(-30)]
    [InlineData(70)]
    [InlineData(-70)]
    public void Height_above_the_ground_is_known_without_a_laser(double other)
    {
        var m4t = Cameras.Find("89-0-0")!;
        Look At(double time, double north, double height, double? laser = null) => new(1000 + time, new(0, north), height, 0, -90, 1, 1, laser);
        double height = other + 45; // above the take-off place, so 45 m above the other ground
        Flight Fly(bool sawStart, double? laser, double count = 1)
        {
            var flight = new Flight(m4t, new Raster(0), Watching.Thermal, Slope(other));
            if (sawStart) for (var time = 0; time < 10; time += 2) flight.Add(At(time, -200, 0));
            for (var time = 10; time < 60; time += 2) flight.Add(At(time, 200, height, time < 10 + 2 * count ? laser : null));
            return flight;
        }
        Assert.Equal(45, Fly(true, null).Now!.Value.Height, 0.5);
        Assert.False(Fly(true, null).IsStartUnknown);
        // A fault of the laser, once and again and again
        Assert.Equal(45, Fly(true, 200).Now!.Value.Height, 0.5);
        var doubtful = Fly(true, 200, 10);
        Assert.True(doubtful.IsDoubtful && doubtful.Now!.Value.Height == 0);
        // It was already in the air: the laser tells it, as long as it is not too far off
        if (Math.Abs(other) < 60)
        {
            var late = Fly(false, 45);
            Assert.False(late.IsStartUnknown);
            Assert.Equal(45, late.Now!.Value.Height, 0.5);
        }
        else Assert.True(Fly(false, 45, 10) is { IsDoubtful: true, Now.Height: 0 });
        Assert.True(Fly(false, null).IsStartUnknown);
    }

    [Fact]
    public void New_start_somewhere_else_counts_from_there()
    {
        var flight = new Flight(Cameras.Find("89-0-0")!, new Raster(0), Watching.Thermal, Slope(20));
        var time = 1000.0;
        void Stay(double north, double height, double seconds) { for (var end = time + seconds; time < end; time += 2) flight.Add(new(time, new(0, north), height, 0, -90, 1, 1, null)); }
        Stay(-200, 0, 10);
        Stay(-200, 50, 10);
        Assert.Equal(50, flight.Now!.Value.Height, 0.5);
        // Lands 20 m higher, the battery is changed, and the height begins at 0 again
        Stay(200, 0, 20);
        Assert.Null(flight.Now);
        Stay(200, 50, 10);
        Assert.Equal(50, flight.Now!.Value.Height, 0.5);
        Stay(-200, 50, 10);
        Assert.Equal(70, flight.Now!.Value.Height, 0.5);
    }

    // ---- Findings of the third review on 2026-12-26 ----
    [Theory]
    [InlineData(20)]
    [InlineData(-20)]
    public void Coming_down_on_other_ground_is_no_new_start_but_a_landing_is(double other)
    {
        foreach (var hasZero in new[] { false, true })
        {
            var flight = new Flight(Cameras.Find("89-0-0")!, new Raster(0), Watching.Thermal, Slope(other));
            var (time, zero) = (1000.0, 45.0);
            void Stay(double north, double height, double seconds) { for (var end = time + seconds; time < end; time += 2) flight.Add(new(time, new(0, north), height, 0, -90, 1, 1, null, hasZero ? zero : double.NaN)); }
            Stay(-200, 0, 10);
            Stay(200, other + 50, 10);
            Assert.Equal(50, flight.Now!.Value.Height, 0.5);
            Stay(200, other + 2, 6);
            Assert.Null(flight.Now);
            Stay(200, other + 50, 10);
            Assert.Equal(50, flight.Now!.Value.Height, 0.5);
            // At the height of the take-off place over other ground: only one that lies higher or as high is touched there
            if (other < 0) { Stay(200, 0.3, 20); Assert.Equal(20.3, flight.Now!.Value.Height, 0.5); }
            // Lands there, the motors are off for a moment
            Stay(200, other, 4);
            zero += other + 1;
            Stay(200, 0, 4);
            Assert.Null(flight.Now);
            Stay(200, 50, 10);
            Assert.Equal(50, flight.Now!.Value.Height, 0.5);
        }
    }

    [Fact]
    public void Broken_files_are_refused()
    {
        Assert.Throws<InvalidDataException>(() => HeightFile.Read("<html>Wartung</html>"u8));
        var picture = new HeightFile.Picture(4, 4, 4, [(0, 3)], 0, 0, 1);
        Assert.Throws<InvalidDataException>(() => HeightFile.Unpack(picture, [[0x80, 0x00, 0x01]]));
        Assert.Throws<InvalidDataException>(() => HeightFile.Unpack(picture, [[0xFF, 0xFF, 0xFF]]));
    }
}
