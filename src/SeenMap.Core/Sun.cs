namespace SeenMap.Core;

/// <summary>Is there light enough for the visible camera?</summary>
public static class Sun
{
    /// <summary>Lower than this below the horizon and a person on the ground can not be made out any more, degrees.</summary>
    private const double Dusk = -3;

    public static bool IsDark(double time, GeoPoint place) => Height(time, place) < Dusk;

    /// <summary>Above the horizon, degrees. Good to a tenth of a degree (Astronomical Almanac, low precision).</summary>
    /// <param name="time">Seconds since 1970.</param>
    public static double Height(double time, GeoPoint place)
    {
        const double radian = Math.PI / 180;
        var days = time / 86400 - 10957.5; // since noon of 2000-01-01
        var (length, anomaly) = (280.460 + 0.9856474 * days, (357.528 + 0.9856003 * days) * radian);
        var ecliptic = (length + 1.915 * Math.Sin(anomaly) + 0.020 * Math.Sin(2 * anomaly)) * radian;
        var tilt = (23.439 - 0.0000004 * days) * radian;
        var (up, right) = (Math.Asin(Math.Sin(tilt) * Math.Sin(ecliptic)), Math.Atan2(Math.Cos(tilt) * Math.Sin(ecliptic), Math.Cos(ecliptic)));
        var hour = (280.46062 + 360.98564737 * days + place.Longitude) * radian - right;
        var latitude = place.Latitude * radian;
        return Math.Asin(Math.Sin(latitude) * Math.Sin(up) + Math.Cos(latitude) * Math.Cos(up) * Math.Cos(hour)) / radian;
    }
}
