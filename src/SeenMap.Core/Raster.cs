namespace SeenMap.Core;

/// <summary>What is known about a square of ground.</summary>
public struct Cell
{
    /// <summary>Seconds in the picture, each one counted by how good the view was.</summary>
    public float Good;
    /// <summary>In the picture at all, seconds.</summary>
    public float Any;
    /// <summary>End of the last look that counted, seconds since the reference time. 0: never.</summary>
    public float Last;
    /// <summary>Times at which it was seen again after a while.</summary>
    public ushort Passes;
    /// <summary>From which of the eight directions, one bit each.</summary>
    public byte Directions;
}

/// <summary>Squares of the ground, stored only where something was seen.</summary>
public sealed class Raster(double since)
{
    /// <summary>Side of a square, metres.</summary>
    public const double Size = 5;
    private const int Side = 64;
    /// <summary>After so many seconds another look is another pass.</summary>
    private const double Again = 60;

    private readonly Dictionary<(int X, int Y), Cell[]> tiles = [];

    /// <summary>Reference time of <see cref="Cell.Last"/>, seconds since 1970.</summary>
    public double Since => since;
    /// <summary>Counts the changes.</summary>
    public long Version { get; private set; }
    public bool IsEmpty => tiles.Count == 0;

    public static (int X, int Y) CellAt(Vec place) => ((int)Math.Floor(place.X / Size), (int)Math.Floor(place.Y / Size));
    public static Vec Middle(int x, int y) => new((x + 0.5) * Size, (y + 0.5) * Size);

    public Cell At(int x, int y) => tiles.TryGetValue((x >> 6, y >> 6), out var tile) ? tile[(y & Side - 1) * Side + (x & Side - 1)] : default;

    public Level LevelAt(int x, int y, Rules rules) => LevelOf(At(x, y), rules);
    public static Level LevelOf(Cell cell, Rules rules) => cell.Good >= rules.NeededSeconds ? Level.Seen : cell.Any > 0 ? Level.Faint : Level.None;

    private ref Cell Touch(int x, int y)
    {
        if (!tiles.TryGetValue((x >> 6, y >> 6), out var tile)) tiles[(x >> 6, y >> 6)] = tile = new Cell[Side * Side];
        return ref tile[(y & Side - 1) * Side + (x & Side - 1)];
    }

    /// <summary>How much a second in this picture counts for a place, 0: only in the picture. Null: not in it, or a person would not be seen at all.</summary>
    private static (double Weight, double Angle)? Judge(View view, bool isCertain, Vec place)
    {
        if (view.At(place, Rules.Middle) is not { } spot || spot.Angle < Rules.Flattest) return null;
        var pixels = spot.PixelsPerMetre * Rules.Person;
        return pixels < Rules.FewestPixels(view.IsThermal) ? null : (isCertain ? Rules.Weight(pixels, spot.Angle, view.IsThermal) : 0, spot.Angle);
    }

    /// <summary>Everything that is in these pictures has been looked at for some seconds.</summary>
    /// <param name="pictures">At the same moment side by side: the better one counts, a second stays a second. IsCertain false: it is not known whether somebody watched it.</param>
    /// <param name="relief">What stands around there, null: nothing is known.</param>
    public void Add(IReadOnlyList<(View View, bool IsCertain)> pictures, double time, double seconds, Relief? relief = null)
    {
        var last = Math.Max((float)(time - since), 0.001f);
        for (var i = 0; i < pictures.Count; i++)
        {
            var (view, isCertain) = pictures[i];
            var farthest = view.Farthest();
            if (farthest <= 0) continue;
            var (low, high) = view.Box(farthest);
            var (fromX, fromY) = CellAt(low);
            var (toX, toY) = CellAt(high);
            for (var y = fromY; y <= toY; y++)
                for (var x = fromX; x <= toX; x++)
                {
                    var middle = Middle(x, y);
                    if (Judge(view, isCertain, middle) is not var (weight, angle)) continue;
                    // What the pictures before this one have already given
                    double? given = null;
                    for (var k = 0; k < i; k++) if (Judge(pictures[k].View, pictures[k].IsCertain, middle) is var (other, _)) given = Math.Max(given ?? 0, other);
                    if (weight <= given || relief?.IsBehind(x, y, view.Place, view.Height) == true) continue;
                    ref var cell = ref Touch(x, y);
                    if (given is null) cell.Any += (float)seconds;
                    if (weight <= 0) continue;
                    if (cell.Good == 0 || last - cell.Last > Again) cell.Passes++;
                    cell.Good += (float)(seconds * (weight - (given ?? 0)));
                    cell.Last = Math.Max(cell.Last, last);
                    var way = middle - view.Place;
                    if (angle < 75) cell.Directions |= (byte)(1 << (int)Math.Round((Math.Atan2(way.X, way.Y) / Math.PI + 1) * 4) % 8);
                }
        }
        Version++;
    }

    public void Add(View view, double time, double seconds, bool isCertain, Relief? relief = null) => Add([(view, isCertain)], time, seconds, relief);

    /// <summary>All squares where something was seen.</summary>
    public IEnumerable<(int X, int Y, Cell Cell)> Cells()
    {
        foreach (var ((tileX, tileY), tile) in tiles)
            for (var i = 0; i < tile.Length; i++)
                if (tile[i].Any > 0) yield return (tileX * Side + i % Side, tileY * Side + i / Side, tile[i]);
    }
}
