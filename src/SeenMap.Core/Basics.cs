using System.Text.Json.Serialization;

namespace SeenMap.Core;

/// <summary>Metres or metres per second: X to the east, Y to the north.</summary>
public readonly record struct Vec(double X, double Y)
{
    public static readonly Vec Zero = new(0, 0);
    [JsonIgnore]
    public double Length => Math.Sqrt(X * X + Y * Y);
    public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec operator *(Vec a, double factor) => new(a.X * factor, a.Y * factor);
    public double DistanceTo(Vec other) => (this - other).Length;

    /// <summary>A step in this direction, degrees from north, clockwise.</summary>
    public static Vec Towards(double degrees, double metres = 1) => new(Math.Sin(degrees * Math.PI / 180) * metres, Math.Cos(degrees * Math.PI / 180) * metres);
}

/// <summary>Latitude and longitude in degrees.</summary>
public readonly record struct GeoPoint(double Latitude, double Longitude)
{
    private const double EarthRadius = 6371000;
    private const double Rad = Math.PI / 180;

    /// <summary>Metres from a reference point.</summary>
    public Vec From(GeoPoint reference) => new((Longitude - reference.Longitude) * Rad * Math.Cos(reference.Latitude * Rad) * EarthRadius, (Latitude - reference.Latitude) * Rad * EarthRadius);

    /// <summary>The point that lies these metres away.</summary>
    public GeoPoint Move(Vec metres) => new(Latitude + metres.Y / Rad / EarthRadius, Longitude + metres.X / Rad / EarthRadius / Math.Cos(Latitude * Rad));
}

public static class Angles
{
    /// <summary>Between -180 and 180.</summary>
    public static double Turn(double degrees) => degrees - 360 * Math.Floor((degrees + 180) / 360);
}
