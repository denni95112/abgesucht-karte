using System.Buffers.Binary;

namespace SeenMap.Core;

/// <summary>UTM zone 32 north on GRS 80, as the survey offices use it (EPSG:25832).</summary>
public static class Utm
{
    private const double A = 6378137, F = 1 / 298.257222101, Scale = 0.9996, Meridian = 9, FalseEast = 500000;

    /// <summary>East and north, metres. Krueger's series, better than a millimetre.</summary>
    public static Vec From(GeoPoint place)
    {
        const double radian = Math.PI / 180;
        const double n = F / (2 - F);
        var radius = A / (1 + n) * (1 + n * n / 4 + n * n * n * n / 64);
        var (a1, a2, a3) = (n / 2 - 2 * n * n / 3 + 5 * n * n * n / 16, 13 * n * n / 48 - 3 * n * n * n / 5, 61 * n * n * n / 240);
        var (latitude, away) = (place.Latitude * radian, (place.Longitude - Meridian) * radian);
        var e = 2 * Math.Sqrt(n) / (1 + n);
        var t = Math.Sinh(Math.Atanh(Math.Sin(latitude)) - e * Math.Atanh(e * Math.Sin(latitude)));
        var (xi, eta) = (Math.Atan2(t, Math.Cos(away)), Math.Atanh(Math.Sin(away) / Math.Sqrt(1 + t * t)));
        double east = eta, north = xi;
        foreach (var (factor, i) in new[] { (a1, 2), (a2, 4), (a3, 6) })
        {
            east += factor * Math.Cos(i * xi) * Math.Sinh(i * eta);
            north += factor * Math.Sin(i * xi) * Math.Cosh(i * eta);
        }
        return new(FalseEast + Scale * radius * east, Scale * radius * north);
    }
}

/// <summary>
/// Reads the height models of the survey office: GeoTIFF with tiles of 32 bit numbers, packed with LZW, and smaller versions of
/// the picture in the same file. Only what these files use, everything else is refused.
/// </summary>
public static class HeightFile
{
    /// <param name="Tiles">Offset and length of each part in the file.</param>
    public sealed record Picture(int Width, int Height, int TileSide, IReadOnlyList<(long Offset, int Length)> Tiles, double West, double North, double MetresPerPixel);

    /// <summary>What is in the file, the largest picture first.</summary>
    /// <param name="head">Beginning of the file, the tables stand there.</param>
    public static IReadOnlyList<Picture> Read(ReadOnlySpan<byte> head)
    {
        if (head.Length < 16 || head[0] != 'I' || head[1] != 'I' || Short(head, 2) != 42) throw new InvalidDataException("Keine Höhendatei");
        var pictures = new List<Picture>();
        double west = 0, north = 0, metres = 0;
        var width = 0;
        for (var at = Long(head, 4); at != 0;)
        {
            var count = Short(head, at);
            var values = new Dictionary<int, double[]>();
            for (var i = 0; i < count; i++)
            {
                var entry = at + 2 + 12 * i;
                var (tag, type, number) = (Short(head, entry), Short(head, entry + 2), Long(head, entry + 4));
                var size = type switch { 3 => 2, 4 => 4, 12 => 8, _ => 0 };
                if (size == 0 || number > 10000) continue;
                var from = size * number <= 4 ? entry + 8 : Long(head, entry + 8);
                var list = new double[number];
                for (var k = 0; k < number; k++)
                    list[k] = type switch { 3 => Short(head, from + 2 * k), 4 => (uint)Long(head, from + 4 * k), _ => BinaryPrimitives.ReadDoubleLittleEndian(head[(from + 8 * k)..]) };
                values[tag] = list;
            }
            double One(int tag, double other = 0) => values.TryGetValue(tag, out var list) ? list[0] : other;
            if (One(258) != 32 || One(339) != 3 || One(259) != 5 || One(317, 1) != 1 || One(322) != One(323)) throw new InvalidDataException("Unbekannte Art von Höhendatei");
            if (pictures.Count == 0) (metres, west, north, width) = (One(33550), values[33922][3], values[33922][4], (int)One(256));
            pictures.Add(new((int)One(256), (int)One(257), (int)One(322), [.. values[324].Zip(values[325], (offset, length) => ((long)offset, (int)length))], west, north, metres * width / One(256)));
            at = Long(head, at + 2 + 12 * count);
        }
        return pictures;
    }

    private static int Short(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    private static int Long(ReadOnlySpan<byte> data, int at) => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data[at..]));

    /// <summary>Heights of a picture row by row from the north, from its packed parts.</summary>
    public static float[] Unpack(Picture picture, IReadOnlyList<byte[]> tiles)
    {
        var heights = new float[picture.Width * picture.Height];
        var across = (picture.Width + picture.TileSide - 1) / picture.TileSide;
        var row = picture.TileSide * 4;
        for (var i = 0; i < tiles.Count; i++)
        {
            var values = Unpack(tiles[i], row * picture.TileSide);
            var (west, north) = (i % across * picture.TileSide, i / across * picture.TileSide);
            for (var y = 0; y < picture.TileSide && north + y < picture.Height; y++)
                for (var x = 0; x < picture.TileSide && west + x < picture.Width; x++)
                    heights[(north + y) * picture.Width + west + x] = BinaryPrimitives.ReadSingleLittleEndian(values.AsSpan(y * row + 4 * x));
        }
        return heights;
    }

    /// <summary>LZW as TIFF has it: codes of 9 to 12 bits, the highest bit first.</summary>
    private static byte[] Unpack(byte[] packed, int size)
    {
        const int clear = 256, end = 257, most = 4096;
        var result = new byte[size];
        // A word is a place in the result and a length: it always stands there already
        var (starts, lengths) = (new int[most], new int[most]);
        int count = 258, bits = 9, buffer = 0, held = 0, at = 0, before = -1, beforeAt = 0, beforeLength = 0;
        for (var i = 0; at < size;)
        {
            while (held < bits)
            {
                if (i >= packed.Length) throw new InvalidDataException("Höhendatei ist abgeschnitten");
                buffer = buffer << 8 | packed[i++];
                held += 8;
            }
            var code = buffer >> held - bits & (1 << bits) - 1;
            held -= bits;
            buffer &= (1 << held) - 1;
            if (code == end) break;
            if (code == clear)
            {
                (count, bits, before) = (258, 9, -1);
                continue;
            }
            if (code > count || code == count && before < 0 || before < 0 && code >= 256) throw new InvalidDataException("Höhendatei ist beschädigt");
            var start = at;
            if (code < 256) result[at++] = (byte)code;
            else
            {
                // The word that is only just being made is the one before with its own first byte
                var (from, length) = code < count ? (starts[code], lengths[code]) : (beforeAt, beforeLength + 1);
                for (var k = 0; k < length && at < size; k++) result[at++] = result[from + k];
            }
            if (before >= 0 && count < most) (starts[count], lengths[count++]) = (beforeAt, beforeLength + 1);
            (before, beforeAt, beforeLength) = (code, start, at - start);
            // One earlier than necessary, that is how TIFF does it
            if (count + 1 >= 1 << bits && bits < 12) bits++;
        }
        return at == size ? result : throw new InvalidDataException("Höhendatei ist abgeschnitten");
    }
}

/// <summary>Heights of one square kilometre in points of 2 m, in decimetres above sea level, row by row from the north.</summary>
/// <param name="East">Kilometre of its western edge in UTM.</param>
/// <param name="North">Kilometre of its southern edge.</param>
/// <param name="Surface">With trees and houses.</param>
public sealed record HeightTile(int East, int North, short[] Surface, short[] Ground)
{
    public const int Side = 500;
    public const short Unknown = short.MinValue;

    public static HeightTile From(int east, int north, float[] surface, float[] ground)
    {
        if (surface.Length != Side * Side || ground.Length != surface.Length) throw new InvalidDataException("Höhendatei hat eine andere Größe");
        // Places without a value are -9999
        static short[] Pack(float[] heights) => [.. heights.Select(height => height is > -500 and < 3000 ? (short)Math.Round(height * 10) : Unknown)];
        return new(east, north, Pack(surface), Pack(ground));
    }

    /// <returns>Metres above sea level, null: not known.</returns>
    public (double Surface, double Ground)? At(Vec utm)
    {
        var (x, y) = ((int)Math.Floor((utm.X - East * 1000) / 2), (int)Math.Floor(((North + 1) * 1000 - utm.Y) / 2));
        if (x is < 0 or >= Side || y is < 0 or >= Side) return null;
        var (surface, ground) = (Surface[y * Side + x], Ground[y * Side + x]);
        return surface == Unknown || ground == Unknown ? null : (surface / 10.0, ground / 10.0);
    }
}

/// <summary>What stands in the search area and around it: where no camera can judge anything, and what it hides behind it.</summary>
public sealed class Relief
{
    /// <summary>Lower things are grass, reed at the edge or a fence, metres.</summary>
    private const double Lowest = 2;
    /// <summary>So many of the nine points of a square have to be covered.</summary>
    private const int Enough = 4;
    /// <summary>What sticks out this little hides nobody, and the data are no better, metres.</summary>
    private const double Tolerance = 0.5;
    /// <summary>Around the area things are loaded, too, a wood beside it hides something in it. Metres.</summary>
    public const double Margin = 100;
    private const int Side = 64;

    /// <summary>One block of squares. Top: highest point, Floor: ground, both metres above sea level, NaN where nothing is known.</summary>
    private sealed record Block(float[] Top, float[] Floor);

    private readonly Dictionary<(int X, int Y), Block> blocks = [];
    private readonly Frame frame;
    private readonly IReadOnlyDictionary<(int East, int North), HeightTile> tiles;
    private float highest = float.NegativeInfinity;

    /// <summary>Squares of the area under trees, bushes and houses.</summary>
    public IReadOnlySet<(int X, int Y)> Hidden { get; }
    /// <summary>The same beside the area, as far as it is known.</summary>
    public IReadOnlySet<(int X, int Y)> HiddenBeside { get; }
    /// <summary>So many squares of the area without height data.</summary>
    public int Unknown { get; }

    /// <summary>The squares of the area and those around it.</summary>
    private static HashSet<(int X, int Y)> Around(IEnumerable<(int X, int Y)> cells)
    {
        // By blocks of so many squares: exact enough for an edge
        const int step = (int)(Margin / Raster.Size);
        var parts = cells.Select(cell => ((int)Math.Floor(cell.X / (double)step), (int)Math.Floor(cell.Y / (double)step))).ToHashSet();
        var result = new HashSet<(int, int)>();
        foreach (var part in parts.SelectMany(part => from x in Enumerable.Range(-1, 3) from y in Enumerable.Range(-1, 3) select (part.Item1 + x, part.Item2 + y)).ToHashSet())
            for (var x = 0; x < step; x++)
                for (var y = 0; y < step; y++) result.Add((part.Item1 * step + x, part.Item2 * step + y));
        return result;
    }

    /// <summary>Kilometres of UTM that are needed for this area.</summary>
    public static IReadOnlySet<(int East, int North)> Tiles(IEnumerable<(int X, int Y)> cells, GeoPoint origin)
    {
        var frame = new Frame(origin);
        return Around(cells).Select(cell => frame.At(cell, 0, 0)).Select(place => ((int)Math.Floor(place.X / 1000), (int)Math.Floor(place.Y / 1000))).ToHashSet();
    }

    public Relief(IReadOnlyCollection<(int X, int Y)> cells, GeoPoint origin, IReadOnlyDictionary<(int East, int North), HeightTile> tiles)
    {
        frame = new(origin);
        this.tiles = tiles;
        var (hidden, beside) = (new HashSet<(int, int)>(), new HashSet<(int, int)>());
        var inside = cells.ToHashSet();
        double[] steps = [-1.6, 0, 1.6];
        foreach (var cell in Around(cells))
        {
            int covered = 0, known = 0;
            double top = double.NegativeInfinity, floor = 0;
            foreach (var x in steps)
                foreach (var y in steps)
                    if (frame.At(cell, x, y) is var place && tiles.TryGetValue(((int)Math.Floor(place.X / 1000), (int)Math.Floor(place.Y / 1000)), out var tile) && tile.At(place) is var (surface, ground))
                    {
                        known++;
                        (top, floor) = (Math.Max(top, surface), floor + ground);
                        if (surface - ground >= Lowest) covered++;
                    }
            var isInside = inside.Contains(cell);
            if (covered >= Enough) (isInside ? hidden : beside).Add(cell);
            if (isInside && covered < Enough && known < 9 - Enough) Unknown++;
            if (known == 0) continue;
            var key = (cell.X >> 6, cell.Y >> 6);
            if (!blocks.TryGetValue(key, out var block))
            {
                blocks[key] = block = new(new float[Side * Side], new float[Side * Side]);
                Array.Fill(block.Top, float.NaN);
                Array.Fill(block.Floor, float.NaN);
            }
            var at = (cell.Y & Side - 1) * Side + (cell.X & Side - 1);
            (block.Top[at], block.Floor[at]) = ((float)top, (float)(floor / known));
            highest = Math.Max(highest, block.Top[at]);
        }
        (Hidden, HiddenBeside, IsLevel) = (hidden, beside, IsFlat(tiles.Values));
    }

    private bool TryGet(int x, int y, out float top, out float floor)
    {
        if (blocks.TryGetValue((x >> 6, y >> 6), out var block))
        {
            var at = (y & Side - 1) * Side + (x & Side - 1);
            (top, floor) = (block.Top[at], block.Floor[at]);
            return !float.IsNaN(top);
        }
        (top, floor) = (0, 0);
        return false;
    }

    /// <summary>Kilometre of UTM in which a place lies.</summary>
    public static (int East, int North) TileOf(GeoPoint place) => Utm.From(place) is var utm ? ((int)Math.Floor(utm.X / 1000), (int)Math.Floor(utm.Y / 1000)) : default;

    /// <summary>There are no height data at all.</summary>
    public bool IsEmpty => blocks.Count == 0;

    /// <summary>It is known whether something stands on this square.</summary>
    public bool Knows(int x, int y) => TryGet(x, y, out _, out _);

    /// <summary>Ground at a place, metres above sea level, also outside of the area as long as its square kilometre is there. Null: not known.</summary>
    public double? Floor(Vec place)
    {
        var cell = Raster.CellAt(place);
        if (TryGet(cell.X, cell.Y, out _, out var floor)) return floor;
        var utm = frame.At(cell, 0, 0);
        return tiles.TryGetValue(((int)Math.Floor(utm.X / 1000), (int)Math.Floor(utm.Y / 1000)), out var tile) ? tile.At(utm)?.Ground : null;
    }

    /// <summary>Surface and ground exactly there, metres above sea level. Null: not known.</summary>
    public (double Surface, double Ground)? At(Vec place)
    {
        var cell = Raster.CellAt(place);
        var middle = Raster.Middle(cell.X, cell.Y);
        var utm = frame.At(cell, place.X - middle.X, place.Y - middle.Y);
        return tiles.TryGetValue(((int)Math.Floor(utm.X / 1000), (int)Math.Floor(utm.Y / 1000)), out var tile) ? tile.At(utm) : null;
    }

    /// <summary>In all square kilometres that are known the ground is about equally high: then it does not matter much where a drone has started.</summary>
    public bool IsLevel { get; }
    private const double Level = 10; // metres

    private static bool IsFlat(IEnumerable<HeightTile> tiles)
    {
        // Every tenth point, without the highest and the lowest 2 %: a dyke, a ditch or a bridge
        var heights = tiles.SelectMany(tile => tile.Ground.Where((height, i) => i % 10 == 0 && height != HeightTile.Unknown)).Order().ToList();
        return heights.Count > 0 && heights[(int)(heights.Count * 0.98)] - heights[(int)(heights.Count * 0.02)] < Level * 10;
    }

    /// <summary>Something stands between this square and the drone.</summary>
    /// <param name="drone">Its place on the ground.</param>
    /// <param name="height">Above the ground there, metres.</param>
    public bool IsBehind(int x, int y, Vec drone, double height)
    {
        if (!TryGet(x, y, out _, out var floor)) return false;
        var from = Raster.Middle(x, y);
        var way = drone - from;
        var away = way.Length;
        var rise = height / Math.Max(away, 0.1); // metres that the view climbs with every metre towards the drone
        // Beyond it even the highest thing is too low
        var end = Math.Min(away, (highest - floor - Tolerance) / rise);
        for (var far = Raster.Size; far <= end; far += Raster.Size)
        {
            var at = Raster.CellAt(from + way * (far / away));
            if (TryGet(at.X, at.Y, out var top, out _) && top - floor > far * rise + Tolerance) return true;
        }
        return false;
    }

    /// <summary>From squares to UTM. The frames are turned against each other by up to 2 degrees.</summary>
    private sealed class Frame(GeoPoint origin)
    {
        private readonly Dictionary<(int, int), (Vec Corner, Vec East, Vec North)> frames = [];

        /// <param name="east">Metres from the middle of the square.</param>
        public Vec At((int X, int Y) cell, double east, double north)
        {
            var key = (cell.X >> 6, cell.Y >> 6);
            if (!frames.TryGetValue(key, out var frame))
            {
                const double side = Side * Raster.Size;
                var corner = new Vec(key.Item1 * side, key.Item2 * side);
                Vec Place(Vec metres) => Utm.From(origin.Move(metres));
                var from = Place(corner);
                frames[key] = frame = (from, (Place(corner + new Vec(side, 0)) - from) * (1 / side), (Place(corner + new Vec(0, side)) - from) * (1 / side));
            }
            var (x, y) = (((cell.X & Side - 1) + 0.5) * Raster.Size + east, ((cell.Y & Side - 1) + 0.5) * Raster.Size + north);
            return frame.Corner + frame.East * x + frame.North * y;
        }
    }
}
