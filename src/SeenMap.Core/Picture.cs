using System.IO.Compression;

namespace SeenMap.Core;

/// <summary>The squares as a picture for the map, one pixel each. PNG with a palette, written by hand: there is no other use for a library.</summary>
public static class Picture
{
    /// <summary>What a pixel shows. Inside of the search area what is still open is the strongest signal.</summary>
    private enum Tone : byte { Nothing, Seen, FaintA, FaintB, Open, OpenFaintA, OpenFaintB, HiddenA, HiddenB }

    // Red, green, blue, opacity. Open is twice as dark as seen on every ground, also without seeing colours, and faint is striped.
    // The legend in app.css shows the same
    private static readonly byte[][] Palette = [[0, 0, 0, 0], [10, 160, 130, 100], [10, 160, 130, 85], [10, 160, 130, 18], [190, 55, 0, 165], [190, 55, 0, 165], [190, 55, 0, 35], [40, 48, 56, 150], [40, 48, 56, 45]];

    /// <param name="Low">South-west corner of the picture, metres.</param>
    /// <param name="High">North-east corner.</param>
    public sealed record Drawn(byte[] Png, Vec Low, Vec High);

    private const int Largest = 4000; // pixels
    /// <summary>So far around the search area something is shown, squares. A drone somewhere else must not make the picture huge.</summary>
    private const int Around = 200;

    /// <returns>Null: nothing to show.</returns>
    public static Drawn? Of(Raster raster, Rules rules, Area? area)
    {
        var tones = new Dictionary<(int X, int Y), Tone>();
        foreach (var field in area?.Fields ?? [])
        {
            // The stripes run the other way than those of the faint ones
            foreach (var cell in field.Cells) tones[cell] = area!.Ticked.Contains(cell) ? Tone.Seen : area.Hidden.Contains(cell) ? ((cell.X - cell.Y) % 3 + 3) % 3 == 0 ? Tone.HiddenA : Tone.HiddenB : Tone.Open;
        }
        var (low, high) = Window(raster, tones.Keys);
        foreach (var (x, y, cell) in raster.Cells())
        {
            if (x < low.X || x > high.X || y < low.Y || y > high.Y) continue;
            // Trees and houses beside the area, too, as far as they are known
            if (area?.HiddenBeside.Contains((x, y)) == true)
            {
                tones[(x, y)] = ((x - y) % 3 + 3) % 3 == 0 ? Tone.HiddenA : Tone.HiddenB;
                continue;
            }
            var isStripe = ((x + y) % 4 + 4) % 4 < 2;
            var isOpen = tones.GetValueOrDefault((x, y)) == Tone.Open;
            if (tones.GetValueOrDefault((x, y)) is Tone.Seen or Tone.HiddenA or Tone.HiddenB) continue;
            tones[(x, y)] = Raster.LevelOf(cell, rules) == Level.Seen ? Tone.Seen : isOpen ? isStripe ? Tone.OpenFaintA : Tone.OpenFaintB : isStripe ? Tone.FaintA : Tone.FaintB;
        }
        if (tones.Count == 0) return null;
        var (west, east, south, north) = (tones.Keys.Min(cell => cell.X), tones.Keys.Max(cell => cell.X), tones.Keys.Min(cell => cell.Y), tones.Keys.Max(cell => cell.Y));
        var (width, height) = (east - west + 1, north - south + 1);
        var rows = new byte[height * (width + 1)]; // every row begins with its filter, 0
        foreach (var ((x, y), tone) in tones) rows[(north - y) * (width + 1) + 1 + x - west] = (byte)tone;
        return new(Write(width, height, rows), new Vec(west, south) * Raster.Size, new Vec(east + 1, north + 1) * Raster.Size);
    }

    private static ((int X, int Y) Low, (int X, int Y) High) Window(Raster raster, IReadOnlyCollection<(int X, int Y)> area)
    {
        if (area.Count > 0) return ((area.Min(cell => cell.X) - Around, area.Min(cell => cell.Y) - Around), (area.Max(cell => cell.X) + Around, area.Max(cell => cell.Y) + Around));
        // Without an area: around the place where most was seen
        var (x, y) = (raster.Cells().Select(cell => cell.X).Order().ToList(), raster.Cells().Select(cell => cell.Y).Order().ToList());
        if (x.Count == 0) return ((0, 0), (0, 0));
        var middle = (X: x[x.Count / 2], Y: y[y.Count / 2]);
        return ((middle.X - Largest / 2, middle.Y - Largest / 2), (middle.X + Largest / 2 - 1, middle.Y + Largest / 2 - 1));
    }

    private static byte[] Write(int width, int height, byte[] rows)
    {
        using var file = new MemoryStream();
        file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Part(file, "IHDR"u8, [.. Four(width), .. Four(height), 8, 3, 0, 0, 0]);
        Part(file, "PLTE"u8, [.. Palette.SelectMany(colour => colour[..3])]);
        Part(file, "tRNS"u8, [.. Palette.Select(colour => colour[3])]);
        using var packed = new MemoryStream();
        using (var pack = new ZLibStream(packed, CompressionLevel.Fastest, true)) pack.Write(rows);
        Part(file, "IDAT"u8, packed.ToArray());
        Part(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static byte[] Four(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static void Part(Stream file, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        file.Write(Four(data.Length));
        file.Write(name);
        file.Write(data);
        var check = 0xFFFFFFFFu;
        foreach (var value in name) check = Table[(check ^ value) & 255] ^ check >> 8;
        foreach (var value in data) check = Table[(check ^ value) & 255] ^ check >> 8;
        file.Write(Four((int)(check ^ 0xFFFFFFFFu)));
    }

    private static readonly uint[] Table = [.. Enumerable.Range(0, 256).Select(i =>
    {
        var value = (uint)i;
        for (var k = 0; k < 8; k++) value = (value & 1) != 0 ? 0xEDB88320u ^ value >> 1 : value >> 1;
        return value;
    })];
}
