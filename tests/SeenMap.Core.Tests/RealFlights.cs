using System.Text.Json;

namespace SeenMap.Core.Tests;

/// <summary>Telemetry of real flights. Private, it only exists on the development computer and never comes into the repository.</summary>
internal static class RealFlights
{
    private static readonly string File = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "private-data/abgesucht/telemetry3.json");
    public static bool Exist => System.IO.File.Exists(File);

    public sealed record Real(string Id, CameraType Camera, IReadOnlyList<(Look Look, Vec? Target)> Looks);

    private static readonly Lazy<IReadOnlyList<Real>> all = new(() =>
    {
        using var stream = System.IO.File.OpenRead(File);
        using var document = JsonDocument.Parse(stream);
        var flights = new List<Real>();
        foreach (var flight in document.RootElement.EnumerateObject())
        {
            static double? Number(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
            GeoPoint? origin = null;
            CameraType? camera = null;
            var looks = new List<(Look, Vec?)>();
            foreach (var sample in flight.Value.EnumerateArray())
            {
                if (sample.GetProperty("gimbals").EnumerateArray().FirstOrDefault() is not { ValueKind: JsonValueKind.Object } gimbal) continue;
                var (position, laser) = (sample.GetProperty("position"), gimbal.GetProperty("laser_target"));
                if (Number(position, "latitude") is not { } latitude || Number(position, "longitude") is not { } longitude || Number(sample.GetProperty("altitude"), "height_m") is not { } height
                    || Number(sample.GetProperty("attitude"), "heading_deg") is not { } heading || Number(gimbal, "pitch_deg") is not { } pitch) continue;
                camera ??= Cameras.Find(gimbal.GetProperty("payload_index").GetString());
                if (latitude == 0 && longitude == 0) continue; // no GPS yet
                var place = new GeoPoint(latitude, longitude);
                origin ??= place;
                var time = DateTimeOffset.Parse(sample.GetProperty("recorded_at").GetString()!).ToUnixTimeMilliseconds() / 1000.0;
                if (camera is null) continue;
                looks.Add((new(time, place.From(origin.Value), height, heading, pitch, camera.VisibleZoom(Number(gimbal, "zoom_factor") ?? camera.VisibleUnit), camera.ThermalZoom(Number(gimbal, "thermal_zoom_factor") ?? camera.ThermalUnit), Number(laser, "distance_m")),
                    Number(laser, "latitude") is { } a && Number(laser, "longitude") is { } b ? new GeoPoint(a, b).From(origin.Value) : null));
            }
            if (camera is not null && looks.Count > 20) flights.Add(new(flight.Name, camera, looks));
        }
        return flights;
    });
    public static IReadOnlyList<Real> All => all.Value;
}
