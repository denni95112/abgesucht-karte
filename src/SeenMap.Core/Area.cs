namespace SeenMap.Core;

/// <summary>Outline of squares as rings, the inner ones are holes and run the other way round.</summary>
public static class Outline
{
    public static IReadOnlyList<IReadOnlyList<Vec>> Of(IReadOnlySet<(int X, int Y)> cells, double size)
    {
        // Every edge without a neighbour, the square always on the left
        var edges = new Dictionary<(int X, int Y), List<(int X, int Y)>>();
        void Add((int, int) from, (int, int) to)
        {
            if (!edges.TryGetValue(from, out var list)) edges[from] = list = [];
            list.Add(to);
        }
        foreach (var (x, y) in cells)
        {
            if (!cells.Contains((x, y - 1))) Add((x, y), (x + 1, y));
            if (!cells.Contains((x + 1, y))) Add((x + 1, y), (x + 1, y + 1));
            if (!cells.Contains((x, y + 1))) Add((x + 1, y + 1), (x, y + 1));
            if (!cells.Contains((x - 1, y))) Add((x, y + 1), (x, y));
        }
        var rings = new List<IReadOnlyList<Vec>>();
        while (edges.Count > 0)
        {
            var start = edges.Keys.First();
            var ring = new List<Vec>();
            var (at, before) = (start, start);
            do
            {
                ring.Add(new Vec(at.X, at.Y) * size);
                // Where two squares only touch at a corner the way goes on to the right: so no ring passes the same corner twice
                var ways = edges[at];
                var next = ways.Count == 1 || at == before ? ways[^1] : ways.MinBy(way => (at.X - before.X) * (way.Y - at.Y) - (at.Y - before.Y) * (way.X - at.X));
                ways.Remove(next);
                if (ways.Count == 0) edges.Remove(at);
                (before, at) = (at, next);
            }
            while (at != start && edges.ContainsKey(at));
            rings.Add(ring);
        }
        return rings;
    }

    /// <summary>
    /// The same for a map that knows no holes. A part with a hole is cut in two through it: a hole that is not shown would say
    /// that everything was seen there.
    /// </summary>
    /// <param name="smallest">Smaller holes are left out, square metres.</param>
    /// <returns>One ring for each part, the largest part first.</returns>
    public static IReadOnlyList<IReadOnlyList<Vec>> WithoutHoles(IReadOnlySet<(int X, int Y)> cells, double size, double smallest)
    {
        var result = new List<IReadOnlyList<Vec>>();
        var parts = new Stack<IReadOnlyList<(int X, int Y)>>(Groups(cells));
        while (parts.TryPop(out var part))
        {
            var rings = Of(part.ToHashSet(), size).OrderBy(Size).ToList();
            if (Size(rings[0]) > -smallest)
            {
                result.Add(rings[^1]);
                continue;
            }
            var column = (int)Math.Floor((rings[0].Min(point => point.X) + rings[0].Max(point => point.X)) / 2 / size);
            foreach (var half in new[] { part.Where(cell => cell.X < column), part.Where(cell => cell.X >= column) })
                foreach (var group in Groups(half.ToHashSet())) parts.Push(group);
        }
        return [.. result.OrderByDescending(Size)];
    }

    /// <summary>Square metres, negative for a hole.</summary>
    public static double Size(IReadOnlyList<Vec> ring) => Enumerable.Range(0, ring.Count).Sum(i => ring[i].X * ring[(i + 1) % ring.Count].Y - ring[(i + 1) % ring.Count].X * ring[i].Y) / 2;

    /// <summary>Fewer points: nothing moves by more than this distance.</summary>
    public static IReadOnlyList<Vec> Simple(IReadOnlyList<Vec> ring, double metres)
    {
        if (ring.Count < 5) return ring;
        // From the two points that lie farthest apart, so that a closed ring keeps its shape
        var far = Enumerable.Range(0, ring.Count).MaxBy(i => ring[i].DistanceTo(ring[0]));
        var result = new List<Vec>();
        Keep(ring, 0, far, metres, result);
        Keep(ring, far, ring.Count, metres, result);
        return result.Count >= 3 ? result : ring;
    }

    private static void Keep(IReadOnlyList<Vec> ring, int from, int to, double metres, List<Vec> result)
    {
        var (a, b) = (ring[from], ring[to % ring.Count]);
        var (best, at) = (metres, -1);
        for (var i = from + 1; i < to; i++)
            if (Beside(ring[i], a, b) is var away && away > best) (best, at) = (away, i);
        if (at < 0)
        {
            result.Add(a);
            return;
        }
        Keep(ring, from, at, metres, result);
        Keep(ring, at, to, metres, result);
    }

    private static double Beside(Vec point, Vec a, Vec b)
    {
        var (side, way) = (b - a, point - a);
        return side.Length < 1e-9 ? way.Length : Math.Abs(side.X * way.Y - side.Y * way.X) / side.Length;
    }

    /// <summary>The part of an area inside of a rectangle that may be turned. Parts of one that is bent hang together by a line.</summary>
    /// <param name="right">Direction of the first side, <paramref name="up"/> of the other one, both 1 long.</param>
    public static IReadOnlyList<Vec> Cut(IReadOnlyList<Vec> ring, Vec right, double west, double east, Vec up, double south, double north)
    {
        static IReadOnlyList<Vec> Side(IReadOnlyList<Vec> ring, Vec way, double limit)
        {
            // What lies farther in this direction than the limit goes
            var result = new List<Vec>();
            for (var i = 0; i < ring.Count; i++)
            {
                var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                var (reachA, reachB) = (a.X * way.X + a.Y * way.Y - limit, b.X * way.X + b.Y * way.Y - limit);
                if (reachA <= 0) result.Add(a);
                if (reachA < 0 && reachB > 0 || reachA > 0 && reachB < 0) result.Add(a + (b - a) * (reachA / (reachA - reachB)));
            }
            return result;
        }
        return Side(Side(Side(Side(ring, right, east), right * -1, -west), up, north), up * -1, -south);
    }

    /// <summary>Two sides cross each other: nobody can say what is inside.</summary>
    public static bool IsCrossed(IReadOnlyList<Vec> ring)
    {
        static double Turn(Vec a, Vec b, Vec c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        for (var i = 0; i < ring.Count; i++)
            for (var k = i + 2; k < ring.Count; k++)
            {
                if (i == 0 && k == ring.Count - 1) continue; // neighbours
                var (a, b, c, d) = (ring[i], ring[i + 1], ring[k], ring[(k + 1) % ring.Count]);
                if (Turn(a, b, c) * Turn(a, b, d) < 0 && Turn(c, d, a) * Turn(c, d, b) < 0) return true;
            }
        return false;
    }

    public static bool Holds(IReadOnlyList<Vec> ring, Vec place)
    {
        var inside = false;
        for (int i = 0, k = ring.Count - 1; i < ring.Count; k = i++)
            if (ring[i].Y > place.Y != ring[k].Y > place.Y && place.X < (ring[k].X - ring[i].X) * (place.Y - ring[i].Y) / (ring[k].Y - ring[i].Y) + ring[i].X) inside = !inside;
        return inside;
    }

    /// <summary>All squares whose middle lies in the ring.</summary>
    public static IEnumerable<(int X, int Y)> Cells(IReadOnlyList<Vec> ring)
    {
        var (low, high) = (Raster.CellAt(new(0, ring.Min(point => point.Y))).Y, Raster.CellAt(new(0, ring.Max(point => point.Y))).Y);
        var cuts = new List<double>();
        for (var y = low; y <= high; y++)
        {
            var middle = (y + 0.5) * Raster.Size;
            cuts.Clear();
            for (int i = 0, k = ring.Count - 1; i < ring.Count; k = i++)
                if (ring[i].Y > middle != ring[k].Y > middle) cuts.Add((ring[k].X - ring[i].X) * (middle - ring[i].Y) / (ring[k].Y - ring[i].Y) + ring[i].X);
            cuts.Sort();
            for (var i = 0; i + 1 < cuts.Count; i += 2)
                for (var x = (int)Math.Ceiling(cuts[i] / Raster.Size - 0.5); (x + 0.5) * Raster.Size < cuts[i + 1]; x++) yield return (x, y);
        }
    }

    /// <summary>Squares that hang together by their sides, the largest group first.</summary>
    /// <param name="corners">A common corner is enough, too: a slanting strip is one piece then.</param>
    public static IReadOnlyList<IReadOnlyList<(int X, int Y)>> Groups(IReadOnlySet<(int X, int Y)> cells, bool corners = false)
    {
        var steps = corners ? Steps : Steps[..4];
        var groups = new List<IReadOnlyList<(int X, int Y)>>();
        var seen = new HashSet<(int X, int Y)>();
        foreach (var start in cells)
        {
            if (!seen.Add(start)) continue;
            var group = new List<(int X, int Y)> { start };
            for (var i = 0; i < group.Count; i++)
                foreach (var (x, y) in steps)
                    if ((group[i].X + x, group[i].Y + y) is var next && cells.Contains(next) && seen.Add(next)) group.Add(next);
            groups.Add(group);
        }
        return [.. groups.OrderByDescending(group => group.Count)];
    }
    private static readonly (int X, int Y)[] Steps = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, 1), (1, -1), (-1, -1)];
}

/// <summary>A field of the search area that can be given to somebody.</summary>
/// <param name="Name">Column and row, "B4". A1 is in the north-west.</param>
/// <param name="Ring">Corners, cut off at the edge of the area.</param>
/// <param name="Cells">Squares of the field that belong to the area.</param>
public sealed record Field(string Name, IReadOnlyList<Vec> Ring, IReadOnlyList<(int X, int Y)> Cells);

/// <summary>Place that nobody has seen, inside of the search area.</summary>
/// <param name="Place">In the gap, near its middle.</param>
/// <param name="Size">Square metres.</param>
/// <param name="Fields">In which it lies, the one with the largest part first.</param>
public sealed record Gap(Vec Place, double Size, IReadOnlyList<string> Fields, IReadOnlyList<IReadOnlyList<Vec>> Rings);

/// <summary>What is known about some squares, as parts from 0 to 1. Every square is only in one of the first five.</summary>
/// <param name="Seen">By a camera, well enough.</param>
/// <param name="Ticked">Not by a camera, but somebody has searched it on foot.</param>
/// <param name="Hidden">Trees or houses stand there, no camera can judge it, and nobody was there on foot.</param>
/// <param name="Faint">In the picture, but not good enough.</param>
/// <param name="None">Never in a picture.</param>
/// <param name="Covered">Lies in a ticked place, seen or not.</param>
/// <param name="Last">End of the last good look, seconds since 1970, null: never.</param>
public sealed record Share(double Seen, double Ticked, double Hidden, double Faint, double None, double Covered, double? Last)
{
    /// <summary>The drones have nothing more to do here, as long as no gap reaches into it. A little is always missing at the edges of the pictures.</summary>
    public bool IsNearlyAll => Faint + None <= 0.05;
    /// <summary>Ticked by hand. A little can be missing if the fields were cut in another way since.</summary>
    public bool IsDone => Covered >= 0.98;
}

/// <summary>The search area with its fields.</summary>
public sealed class Area
{
    /// <summary>Smaller ones are the edge of a picture and no gap, square metres.</summary>
    public const double SmallestGap = 400;
    private const int MostFields = 400;

    public IReadOnlyList<Vec> Ring { get; }
    public IReadOnlyList<Field> Fields { get; }
    /// <summary>Square metres.</summary>
    public double Size { get; }
    private readonly Dictionary<(int X, int Y), string> fieldOf = [];
    /// <summary>Squares that nobody can judge from the air.</summary>
    public IReadOnlySet<(int X, int Y)> Hidden { get; set; } = new HashSet<(int, int)>();
    /// <summary>The same around the area, as far as it is known.</summary>
    public IReadOnlySet<(int X, int Y)> HiddenBeside { get; set; } = new HashSet<(int, int)>();
    /// <summary>Squares that somebody has searched on foot.</summary>
    public IReadOnlySet<(int X, int Y)> Ticked { get; set; } = new HashSet<(int, int)>();
    public IEnumerable<(int X, int Y)> Cells => fieldOf.Keys;
    public bool Holds((int X, int Y) cell) => fieldOf.ContainsKey(cell);

    /// <param name="side">Side of a field, metres. Larger if there would be too many.</param>
    /// <param name="angle">The fields are turned by it, degrees clockwise.</param>
    public Area(IReadOnlyList<Vec> ring, double side, double angle)
    {
        Ring = ring;
        var cells = Outline.Cells(ring).ToList();
        Size = cells.Count * Raster.Size * Raster.Size;
        // In the turned frame
        var (right, up) = (Vec.Towards(90 + angle), Vec.Towards(angle));
        double Across(Vec point) => point.X * right.X + point.Y * right.Y;
        double Along(Vec point) => point.X * up.X + point.Y * up.Y;
        var (west, east, south, north) = (ring.Min(Across), ring.Max(Across), ring.Min(Along), ring.Max(Along));
        side = Math.Max(side, Math.Sqrt((east - west) * (north - south) / MostFields));
        var columns = Math.Max(1, (int)Math.Ceiling((east - west) / side - 0.05));
        var rows = Math.Max(1, (int)Math.Ceiling((north - south) / side - 0.05));
        var parts = new Dictionary<(int Column, int Row), List<(int X, int Y)>>();
        foreach (var cell in cells)
        {
            var middle = Raster.Middle(cell.X, cell.Y);
            var key = (Math.Clamp((int)((Across(middle) - west) / side), 0, columns - 1), Math.Clamp((int)((north - Along(middle)) / side), 0, rows - 1));
            if (!parts.TryGetValue(key, out var list)) parts[key] = list = [];
            list.Add(cell);
        }
        Fields = [.. parts.OrderBy(part => part.Key.Row).ThenBy(part => part.Key.Column).Select(part => new Field($"{Letters(part.Key.Column)}{part.Key.Row + 1}",
            // The outer ones take what little sticks out over them
            Outline.Cut(ring, right, west + part.Key.Column * side, part.Key.Column == columns - 1 ? east : west + (part.Key.Column + 1) * side, up, part.Key.Row == rows - 1 ? south : north - (part.Key.Row + 1) * side, north - part.Key.Row * side) is { Count: > 2 } edge ? edge : Outline.Of(part.Value.ToHashSet(), Raster.Size)[0], part.Value))];
        foreach (var field in Fields) foreach (var cell in field.Cells) fieldOf[cell] = field.Name;
    }

    private static string Letters(int column) => column < 26 ? $"{(char)('A' + column)}" : $"{(char)('A' + column / 26 - 1)}{(char)('A' + column % 26)}";

    /// <summary>How much of these squares was seen.</summary>
    public Share ShareOf(IReadOnlyCollection<(int X, int Y)> cells, Raster raster, Rules rules)
    {
        int seen = 0, ticked = 0, hidden = 0, faint = 0, covered = 0;
        var last = 0f;
        foreach (var (x, y) in cells)
        {
            var isTicked = Ticked.Contains((x, y));
            if (isTicked) covered++;
            var isHidden = Hidden.Contains((x, y));
            var cell = raster.At(x, y);
            var level = isHidden ? Level.None : Raster.LevelOf(cell, rules);
            if (!isHidden) last = Math.Max(last, cell.Last);
            if (level == Level.Seen) seen++; else if (isTicked) ticked++; else if (isHidden) hidden++; else if (level == Level.Faint) faint++;
        }
        double count = Math.Max(1, cells.Count);
        return new(seen / count, ticked / count, hidden / count, faint / count, (cells.Count - seen - ticked - hidden - faint) / count, covered / count, last > 0 ? raster.Since + last : null);
    }

    public Share All(Raster raster, Rules rules) => ShareOf(fieldOf.Keys, raster, rules);

    /// <summary>What nobody has seen well, the largest first. What was searched on foot is none, and what lies under trees is no work for a drone.</summary>
    /// <param name="rest">What is open in smaller pieces, all together, square metres.</param>
    public IReadOnlyList<Gap> Gaps(Raster raster, Rules rules, out double rest)
    {
        var open = fieldOf.Where(entry => !Ticked.Contains(entry.Key) && !Hidden.Contains(entry.Key) && raster.LevelAt(entry.Key.X, entry.Key.Y, rules) != Level.Seen).Select(entry => entry.Key).ToHashSet();
        var groups = Outline.Groups(open, true).ToLookup(group => group.Count * Raster.Size * Raster.Size >= SmallestGap);
        rest = groups[false].Sum(group => group.Count) * Raster.Size * Raster.Size;
        return [.. groups[true].Select(group =>
        {
            // A long gap can be bent: the square of it that lies next to its middle
            var middle = new Vec(group.Average(cell => cell.X), group.Average(cell => cell.Y));
            var near = group.MinBy(cell => new Vec(cell.X, cell.Y).DistanceTo(middle));
            var fields = group.GroupBy(cell => fieldOf[cell]).OrderByDescending(part => part.Count()).Select(part => part.Key).ToList();
            return new Gap(Raster.Middle(near.X, near.Y), group.Count * Raster.Size * Raster.Size, fields, Outline.Of(group.ToHashSet(), Raster.Size));
        })];
    }
}
