using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using SeenMap.Core;

namespace SeenMap.Server;

public sealed record Drone(string Id, string Name, string Model);

/// <summary>A sample as UAV-BOS sends it. Everything can be missing.</summary>
/// <param name="Height">Above the take-off point.</param>
/// <param name="Heading">Nose of the aircraft, degrees from north.</param>
/// <param name="Payload">Camera, "53-0-0". Null: this device tells nothing about its camera.</param>
/// <param name="Laser">Metres to the middle of the picture.</param>
/// <param name="Target">The place there.</param>
public sealed record Sample(double Time, double? Latitude, double? Longitude, double? Height, double? Speed, double? Heading, string? Payload, double? Pitch, double? VisibleZoom, double? ThermalZoom, double? Laser, GeoPoint? Target, double? Level = null)
{
    /// <summary>Without GPS a drone reports the position 0, 0.</summary>
    public GeoPoint? Place => Latitude is { } latitude && Longitude is { } longitude && (latitude != 0 || longitude != 0) ? new(latitude, longitude) : null;
}

/// <summary>Running mission.</summary>
public sealed record Mission(string Id, string Name);

/// <summary>A layer of the map of a mission. An element must lie on the same map as its layer.</summary>
public sealed record MapLayer(string Id, string? Map);

/// <summary>A polygon on the map of a mission.</summary>
/// <param name="Ring">There are no holes: the API does not take them.</param>
/// <param name="Colour">#rrggbb</param>
/// <param name="Pattern">solid, diagonal and so on.</param>
public sealed record Shape(string Title, string Description, IReadOnlyList<GeoPoint> Ring, string Colour, double Fill, int Weight, string Pattern = "solid");

/// <summary>An area that somebody has drawn on the map of a mission.</summary>
/// <param name="Ring">Without holes.</param>
public sealed record DrawnArea(string Name, IReadOnlyList<GeoPoint> Ring);

public interface IUavBos
{
    bool IsConfigured { get; }
    Task<IReadOnlyList<Drone>> Drones(CancellationToken stop);
    /// <returns>The oldest sample first.</returns>
    Task<IReadOnlyList<Sample>> History(string device, double from, double to, CancellationToken stop);
    Task<IReadOnlyList<Mission>> Missions(CancellationToken stop);
    /// <summary>Areas and circles on the map of the mission that can be a search area, not the own ones.</summary>
    Task<IReadOnlyList<DrawnArea>> Areas(string mission, CancellationToken stop);
    /// <summary>The layer with this name, a new one if there is none. The API can not delete layers, so there must be only one.</summary>
    Task<MapLayer> Layer(string mission, string name, string description, CancellationToken stop);
    /// <returns>IDs of the new elements, in the order of the shapes. Fewer: the others were not taken.</returns>
    Task<IReadOnlyList<string>> Draw(string mission, IReadOnlyList<Shape> shapes, MapLayer? layer, CancellationToken stop);
    /// <summary>Everything in the mission whose description holds this text.</summary>
    Task<IReadOnlyList<(string Id, string Description)>> Find(string mission, string mark, CancellationToken stop);
    /// <param name="shape">Null: only hide it.</param>
    /// <returns>False: it is not there any more.</returns>
    Task<bool> Change(string mission, string element, Shape? shape, CancellationToken stop);
    Task Remove(string mission, string element, CancellationToken stop);
}

/// <summary>Another service gave no useful answer. The message never contains a key.</summary>
/// <param name="status">HTTP status, 0 without an answer.</param>
/// <param name="wait">Seconds after which the service wants to be asked again, 0: not told.</param>
public sealed class ServiceException(string message, int status = 0, double wait = 0) : Exception(message)
{
    public int Status { get; } = status;
    public double Wait { get; } = wait;
}

/// <summary>Reads from the API of UAV-BOS. Only what belongs to the own layer is written there, and only after a click.</summary>
public sealed class UavBos(HttpClient http, SettingsStore settings, Clock clock) : IUavBos
{
    private const int PageSize = 10000;

    public bool IsConfigured => settings.Current is { UavBosUrl: not "", UavBosKey: not "" };

    private async Task<JsonElement> Send(HttpMethod method, string path, object? content, int seconds, CancellationToken stop)
    {
        var (address, key) = (settings.Current.UavBosUrl, settings.Current.UavBosKey);
        using var request = new HttpRequestMessage(method, $"{address}/v1/{path}");
        request.Headers.TryAddWithoutValidation("X-API-Key", key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (content is not null) request.Content = new StringContent(Json.Write(content), Encoding.UTF8, "application/json");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await http.SendAsync(request, limit.Token);
            if (response.Headers.Date is { } date) clock.Observe(date, watch.Elapsed);
            if (!response.IsSuccessStatusCode) throw new ServiceException($"UAV-BOS antwortet mit HTTP {(int)response.StatusCode}", (int)response.StatusCode, Math.Clamp(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0, 0, 300));
            if (response.StatusCode == HttpStatusCode.NoContent) return default;
            await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: limit.Token);
            return document.RootElement.Clone();
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException or InvalidDataException or UriFormatException or InvalidOperationException
                                          || (error is OperationCanceledException && !stop.IsCancellationRequested))
        {
            throw new ServiceException("UAV-BOS antwortet nicht");
        }
    }

    private async Task<List<JsonElement>> All(string path, int size, int seconds, CancellationToken stop)
    {
        var items = new List<JsonElement>();
        while (true)
        {
            var answer = await Send(HttpMethod.Get, $"{path}{(path.Contains('?') ? '&' : '?')}limit={size}&offset={items.Count}", null, seconds, stop);
            var page = answer.List("data");
            items.AddRange(page);
            if (page.Count == 0 || answer.At("page").At("has_more").ValueKind != JsonValueKind.True) return items;
        }
    }

    public async Task<IReadOnlyList<Drone>> Drones(CancellationToken stop) =>
        (from device in await All("devices", 1000, 15, stop)
         // One in maintenance can fly all the same, and nobody would see it here
         where device.Text("device_type") == "drone" && device.Text("status") is not ("decommissioned" or "retired") && device.Text("id") is not null
         let model = device.At("model").Text("name") ?? ""
         select new Drone(device.Text("id")!, device.Text("display_name") ?? device.Text("name") ?? model, model)).ToList();

    public async Task<IReadOnlyList<Sample>> History(string device, double from, double to, CancellationToken stop)
    {
        var path = $"devices/{Uri.EscapeDataString(device)}/telemetry/history?start={Iso(from)}&end={Iso(to)}";
        var samples = (await All(path, PageSize, 30, stop)).Select(Read).OfType<Sample>().ToList();
        samples.Reverse();
        return samples;
    }

    /// <summary>A sample as the API delivers it, null without a time.</summary>
    public static Sample? Read(JsonElement sample)
    {
        if (sample.Time("recorded_at") is not { } time) return null;
        var (position, gimbal) = (sample.At("position"), sample.List("gimbals").FirstOrDefault());
        var laser = gimbal.At("laser_target");
        return new(time, position.Number("latitude"), position.Number("longitude"), sample.At("altitude").Number("height_m"), sample.At("speed").Number("horizontal_mps"), sample.At("attitude").Number("heading_deg"),
            gimbal.Text("payload_index"), gimbal.Number("pitch_deg"), gimbal.Number("zoom_factor"), gimbal.Number("thermal_zoom_factor"), laser.Number("distance_m"),
            laser.Number("latitude") is { } latitude && laser.Number("longitude") is { } longitude ? new(latitude, longitude) : null, sample.At("altitude").Number("elevation_m"));
    }

    public async Task<IReadOnlyList<Mission>> Missions(CancellationToken stop) =>
        (from mission in await All("missions", 1000, 15, stop)
         where mission.Text("id") is not null && mission.Text("status") is "active" or "paused" && mission.Text("ended_at") is null
         orderby mission.Text("started_at") descending
         let name = mission.Text("keyword") ?? "Mission ohne Stichwort"
         let city = mission.Text("city")
         select new Mission(mission.Text("id")!, city is null ? name : $"{name}, {city}")).ToList();

    public async Task<IReadOnlyList<DrawnArea>> Areas(string mission, CancellationToken stop) =>
        (from element in await All(Elements(mission), 1000, 12, stop)
         where element.Text("description")?.Contains("[AK-") != true && element.At("is_visible").ValueKind != JsonValueKind.False && element.At("is_active").ValueKind != JsonValueKind.False
         let ring = Ring(element)
         where ring is not null
         select new DrawnArea(element.Text("title") ?? element.Text("name") ?? "Fläche ohne Namen", ring)).ToList();

    private static GeoPoint? Place(JsonElement point) =>
        point is { ValueKind: JsonValueKind.Array } && point.GetArrayLength() >= 2 && point[0].ValueKind == JsonValueKind.Number && point[1].ValueKind == JsonValueKind.Number ? new(point[1].GetDouble(), point[0].GetDouble()) : null;

    /// <returns>Null: no area.</returns>
    private static IReadOnlyList<GeoPoint>? Ring(JsonElement element)
    {
        var geometry = element.At("geometry");
        if (geometry.Text("type") == "Polygon" && geometry.List("coordinates") is [{ ValueKind: JsonValueKind.Array } outer, ..])
        {
            var ring = outer.EnumerateArray().Select(Place).OfType<GeoPoint>().ToList();
            if (ring.Count > 1 && ring[0] == ring[^1]) ring.RemoveAt(ring.Count - 1);
            return ring.Count >= 3 ? ring : null;
        }
        if (geometry.Text("type") == "Point" && element.Number("radius_m") is > 0 and < 5000 and var radius && Place(geometry.At("coordinates")) is { } middle)
            return [.. Enumerable.Range(0, 36).Select(i => middle.Move(Vec.Towards(i * 10, radius)))];
        return null;
    }

    private static string Elements(string mission) => $"missions/{Uri.EscapeDataString(mission)}/map-elements";

    public async Task<MapLayer> Layer(string mission, string name, string description, CancellationToken stop)
    {
        var path = $"missions/{Uri.EscapeDataString(mission)}/map-layers";
        static MapLayer? Read(JsonElement layer) => layer.Text("id") is { } id ? new(id, layer.At("map").Text("id")) : null;
        var known = (await Send(HttpMethod.Get, path, null, 12, stop)).List("data").Where(layer => layer.Text("name") == name && layer.At("is_active").ValueKind != JsonValueKind.False).Select(Read).FirstOrDefault();
        return known ?? Read((await Send(HttpMethod.Post, path, new { name, description }, 12, stop)).At("data")) ?? throw new ServiceException("UAV-BOS hat keine Ebene angelegt", 422);
    }

    private readonly HashSet<string> layerIsFine = []; // missions, only used by the one loop that draws

    /// <summary>New elements can only come as KML.</summary>
    public async Task<IReadOnlyList<string>> Draw(string mission, IReadOnlyList<Shape> shapes, MapLayer? layer, CancellationToken stop)
    {
        var text = Kml.Write("Abgesucht", shapes);
        var path = $"{Elements(mission)}/import";
        JsonElement answer;
        try
        {
            answer = await Send(HttpMethod.Post, path, layer is null ? new { kml = text } : new { kml = text, map_id = layer.Map, layer_id = layer.Id }, 45, stop);
        }
        catch (ServiceException error) when (layer is not null && error.Status is 400 or 422 && !layerIsFine.Contains(mission))
        {
            // The drawing is more important than its layer. If it is refused without one, too, the layer is not to blame
            try
            {
                answer = await Send(HttpMethod.Post, path, new { kml = text }, 45, stop);
            }
            catch (ServiceException again) when (again.Status is 400 or 422)
            {
                layerIsFine.Add(mission);
                throw;
            }
        }
        return answer.At("data").List("created").Select(element => element.Text("id")).OfType<string>().ToList();
    }

    public async Task<IReadOnlyList<(string Id, string Description)>> Find(string mission, string mark, CancellationToken stop) =>
        (from element in await All(Elements(mission), 1000, 12, stop)
         where element.Text("description")?.Contains(mark) == true && element.Text("id") is not null
         select (element.Text("id")!, element.Text("description")!)).ToList();

    public async Task<bool> Change(string mission, string element, Shape? shape, CancellationToken stop)
    {
        object change = shape is null ? new { is_visible = false } : new
        {
            title = shape.Title, description = shape.Description, is_visible = true,
            style = new { color = shape.Colour, fill_color = shape.Colour, fill_opacity = shape.Fill, weight = shape.Weight, fill_pattern = shape.Pattern },
            geometry = new { type = "Polygon", coordinates = new[] { shape.Ring.Append(shape.Ring[0]).Select(point => new[] { Math.Round(point.Longitude, 6), Math.Round(point.Latitude, 6) }).ToArray() } }
        };
        try
        {
            await Send(HttpMethod.Patch, $"{Elements(mission)}/{Uri.EscapeDataString(element)}", change, 10, stop);
            return true;
        }
        catch (ServiceException error) when (error.Status == 404)
        {
            return false;
        }
    }

    public async Task Remove(string mission, string element, CancellationToken stop)
    {
        try
        {
            await Send(HttpMethod.Delete, $"{Elements(mission)}/{Uri.EscapeDataString(element)}", null, 8, stop);
        }
        catch (ServiceException error) when (error.Status == 404)
        {
            // Somebody has deleted it by hand
        }
    }

    private static string Iso(double time) => Clock.Date(time).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
}

/// <summary>Reads answers of other services: whatever is missing or has another type is null.</summary>
public static class JsonElementExtensions
{
    public static JsonElement At(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    public static List<JsonElement> List(this JsonElement element, string name) =>
        element.At(name) is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray()] : [];

    public static double? Number(this JsonElement element, string name) =>
        element.At(name) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;

    /// <summary>Null also for an empty text.</summary>
    public static string? Text(this JsonElement element, string name) =>
        element.At(name) is { ValueKind: JsonValueKind.String } value && value.GetString()!.Trim() is { Length: > 0 } text ? text : null;

    public static double? Time(this JsonElement element, string name) =>
        DateTimeOffset.TryParse(element.Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? Clock.Seconds(time) : null;
}
