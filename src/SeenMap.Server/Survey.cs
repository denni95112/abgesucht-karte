using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using SeenMap.Core;

namespace SeenMap.Server;

/// <param name="Year">Of the flight over it.</param>
public sealed record HeightSource(int East, int North, int Year, string Surface, string Ground);

public interface IHeightSource
{
    /// <summary>The newest files for this part of the country, none outside of Lower Saxony.</summary>
    Task<IReadOnlyList<HeightSource>> Find(GeoPoint low, GeoPoint high, CancellationToken stop);
    Task<HeightTile> Load(HeightSource source, CancellationToken stop);
}

/// <summary>
/// Open height data of the survey office of Lower Saxony (LGLN, CC BY 4.0): surface with trees and houses, and bare ground. Of
/// every file only the small version with points of 2 m is loaded, about 1 MB for a square kilometre.
/// </summary>
public sealed partial class Lgln(HttpClient http) : IHeightSource
{
    private const int Head = 16384;
    private const int Largest = 8_000_000; // bytes

    [GeneratedRegex(@"^d[og]m1_32_(\d{3})_(\d{4})_1_ni_(\d{4})$")]
    private static partial Regex Name();

    private async Task<byte[]> Get(string address, (long From, int Length)? part, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (part is var (from, length)) request.Headers.Range = new RangeHeaderValue(from, from + length - 1);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.StatusCode != (part is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)) throw new ServiceException($"LGLN antwortet mit HTTP {(int)response.StatusCode}", (int)response.StatusCode);
            if (response.Content.Headers.ContentLength is not (> 0 and <= Largest) && part is not null) throw new ServiceException("LGLN schickt etwas anderes als erwartet", 422);
            return await response.Content.ReadAsByteArrayAsync(limit.Token);
        }
        catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !stop.IsCancellationRequested)
        {
            throw new ServiceException("LGLN antwortet nicht");
        }
    }

    public async Task<IReadOnlyList<HeightSource>> Find(GeoPoint low, GeoPoint high, CancellationToken stop)
    {
        async Task<Dictionary<(int, int, int), string>> Files(string kind)
        {
            var box = string.Create(CultureInfo.InvariantCulture, $"{low.Longitude:F5},{low.Latitude:F5},{high.Longitude:F5},{high.Latitude:F5}");
            using var answer = Parse(await Get($"https://{kind}.stac.lgln.niedersachsen.de/search?bbox={box}&limit=1000", null, stop));
            var files = new Dictionary<(int, int, int), string>();
            foreach (var item in answer.RootElement.List("features"))
                if (Name().Match(item.Text("id") ?? "") is { Success: true } match && item.At("assets").At($"{kind}1-tif").Text("href") is { } href && href.StartsWith("https://"))
                    files[(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value))] = href;
            return files;
        }
        var (surface, ground) = (await Files("dom"), await Files("dgm"));
        // Both of the same flight, otherwise a new dyke would be a wood
        return [.. surface.Where(file => ground.ContainsKey(file.Key)).GroupBy(file => (file.Key.Item1, file.Key.Item2)).Select(files => files.MaxBy(file => file.Key.Item3))
            .Select(file => new HeightSource(file.Key.Item1, file.Key.Item2, file.Key.Item3, file.Value, ground[file.Key]))];
    }

    private static JsonDocument Parse(byte[] text)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new ServiceException("LGLN schickt etwas anderes als erwartet", 422);
        }
    }

    public async Task<HeightTile> Load(HeightSource source, CancellationToken stop)
    {
        async Task<float[]> Heights(string address)
        {
            var picture = HeightFile.Read(await Get(address, (0, Head), stop)).FirstOrDefault(picture => picture is { Width: HeightTile.Side, Height: HeightTile.Side }) ?? throw new InvalidDataException("Höhendatei ohne die Stufe von 2 m");
            if (Math.Abs(picture.West - source.East * 1000) > 0.5 || Math.Abs(picture.North - (source.North + 1) * 1000) > 0.5) throw new InvalidDataException("Höhendatei liegt woanders");
            var parts = new List<byte[]>();
            foreach (var (offset, length) in picture.Tiles) parts.Add(await Get(address, (offset, length), stop));
            return HeightFile.Unpack(picture, parts);
        }
        try
        {
            return HeightTile.From(source.East, source.North, await Heights(source.Surface), await Heights(source.Ground));
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException or KeyNotFoundException)
        {
            throw new ServiceException("LGLN schickt etwas anderes als erwartet", 422);
        }
    }
}

/// <summary>
/// Finds out where trees and houses stand in the search area. Every square kilometre is loaded once and kept, afterwards it
/// goes without a connection. Until it is known the page says so.
/// </summary>
public sealed class Surveyor(SearchService search, IHeightSource source, DataFolder folder, ILogger<Surveyor> log) : BackgroundService
{
    private const double Again = 60; // seconds after a fault
    private double notBefore; // steady clock
    private string failed = ""; // area for which it failed

    private string Folder => folder.File("hoehen");
    private string FileOf(int east, int north) => Path.Combine(Folder, $"{east}_{north}.hoe");

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                if (search.Uncovered is not var (key, origin, cells, starts, isCovered) || key == failed && notBefore > Clock.Steady) continue;
                try
                {
                    await Survey(key, origin, cells, starts, isCovered, stop);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    log.LogWarning("Höhendaten: {Message}", error.Message);
                    (failed, notBefore) = (key, Clock.Steady + Again);
                    search.Survey(key, null, "Bäume und Gebäude sind noch nicht geladen, dafür braucht es Internet. Die Karte kann dort zu viel Grün zeigen.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The program ends
        }
    }

    /// <summary>What is there for the area. Starts are added.</summary>
    private sealed record Known(string Key, IReadOnlyDictionary<(int East, int North), HeightTile> Tiles, IReadOnlySet<(int East, int North)> Asked, string? Note);
    private Known? known;

    private async Task Survey(string key, GeoPoint origin, IReadOnlyList<(int X, int Y)> cells, IReadOnlyDictionary<(int East, int North), GeoPoint> starts, bool isCovered, CancellationToken stop)
    {
        if (known?.Key != key || !isCovered)
        {
            if ((known?.Key == key ? known : await Load(key, origin, cells, stop)) is not { } area) return;
            // The trees do not wait for the places where the drones have started
            var relief = new Relief(cells, origin, area.Tiles);
            // A little is always missing at the edge of the country or on water
            known = area with { Note = relief.Unknown > cells.Count / 50 ? $"Für {(relief.Unknown >= cells.Count * 0.98 ? "dieses Gebiet" : "einen Teil des Gebiets")} gibt es keine Höhendaten. Bäume und Gebäude sind dort nicht berücksichtigt."
                : Relief.Tiles(cells, origin).Any(tile => !area.Tiles.ContainsKey(tile)) ? "Neben dem Gebiet fehlen Höhendaten. Was dort steht, kann am Rand etwas verdecken." : null };
            search.Survey(key, relief, known.Note, known.Asked);
        }
        var (tiles, asked, fault) = (known.Tiles.ToDictionary(), known.Asked.ToHashSet(), (Exception?)null);
        foreach (var (tile, place) in starts.Where(start => !known.Asked.Contains(start.Key)))
            try
            {
                var found = Kept(tile.East, tile.North);
                if (found is null && (await source.Find(place.Move(new(-1, -1)), place.Move(new(1, 1)), stop)).FirstOrDefault(file => (file.East, file.North) == tile) is { } file) Keep(found = await source.Load(file, stop));
                if (found is not null) tiles[tile] = found;
                asked.Add(tile);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                fault = error;
            }
        var isNew = tiles.Count > known.Tiles.Count;
        known = known with { Tiles = tiles, Asked = asked };
        if (fault is null && asked.Count == 0) return;
        search.Survey(key, isNew ? new(cells, origin, tiles) : null, fault is null ? known.Note : $"{known.Note} Für einen Startplatz ist die Höhe noch nicht geladen, dafür braucht es Internet. Was diese Drohne in den Hügeln sieht, zählt erst danach.".Trim(), asked);
        if (fault is null) return;
        log.LogWarning("Höhe des Startplatzes: {Message}", fault.Message);
        (failed, notBefore) = (key, Clock.Steady + Again);
    }

    /// <returns>Null: it is another area by now.</returns>
    private async Task<Known?> Load(string key, GeoPoint origin, IReadOnlyList<(int X, int Y)> cells, CancellationToken stop)
    {
        var needed = Relief.Tiles(cells, origin).ToHashSet();
        var tiles = new Dictionary<(int East, int North), HeightTile>();
        foreach (var tile in needed) if (Kept(tile.East, tile.North) is { } kept) tiles[tile] = kept;
        if (needed.Any(tile => !tiles.ContainsKey(tile)))
        {
            search.Survey(key, null, "Bäume und Gebäude werden geladen…");
            // As far as the heights around the area can reach, not only the area itself
            const int margin = (int)(2 * Relief.Margin / Raster.Size);
            var corners = new[] { (cells.Min(cell => cell.X) - margin, cells.Min(cell => cell.Y) - margin), (cells.Max(cell => cell.X) + margin, cells.Max(cell => cell.Y) + margin) }.Select(cell => origin.Move(Raster.Middle(cell.Item1, cell.Item2))).ToArray();
            var files = (await source.Find(corners[0], corners[1], stop)).Where(file => needed.Contains((file.East, file.North)) && !tiles.ContainsKey((file.East, file.North))).ToList();
            for (var i = 0; i < files.Count; i++)
            {
                var tile = await source.Load(files[i], stop);
                Keep(tile);
                tiles[(tile.East, tile.North)] = tile;
                if (search.Uncovered?.Key != key) return null;
                if (i + 1 < files.Count) search.Survey(key, null, $"Bäume und Gebäude werden geladen, {i + 1} von {files.Count}…");
            }
        }
        return new(key, tiles, needed, null);
    }

    private HeightTile? Kept(int east, int north)
    {
        try
        {
            using var file = new ZLibStream(File.OpenRead(FileOf(east, north)), CompressionMode.Decompress);
            short[] Read()
            {
                var heights = new short[HeightTile.Side * HeightTile.Side];
                file.ReadExactly(MemoryMarshal.AsBytes(heights.AsSpan()));
                return heights;
            }
            return new(east, north, Read(), Read());
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null; // not there, or the power went off while it was written
        }
    }

    private void Keep(HeightTile tile)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var name = FileOf(tile.East, tile.North);
            using (var file = new ZLibStream(File.Create($"{name}.neu"), CompressionLevel.Optimal))
            {
                file.Write(MemoryMarshal.AsBytes(tile.Surface.AsSpan()));
                file.Write(MemoryMarshal.AsBytes(tile.Ground.AsSpan()));
            }
            File.Move($"{name}.neu", name, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Höhendaten speichern: {Message}", error.Message); // it goes without
        }
    }
}
