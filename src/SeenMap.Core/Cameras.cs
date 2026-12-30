namespace SeenMap.Core;

/// <summary>
/// Cameras of DJI drones that fire brigades and aid organisations carry. Angles from the data sheets of DJI, units of the zoom
/// from real flights where there were any. Sources and calculation: docs/GRUNDLAGEN.md.
/// </summary>
public static class Cameras
{
    /// <summary>Pixels of the live picture on the controller and on every screen behind it.</summary>
    private const int Live = 1920;
    /// <summary>Sensors with 48 megapixels join four pixels in bad light.</summary>
    private const int Native = 4000;

    private static Lens Visible(double width, params (double, double)[] optical) => new(false, width, Live, 9.0 / 16, Native, [(1, 1), .. optical]);
    private static Lens Thermal(double width, int columns = 640, params (double, double)[] optical) => new(true, width, columns, 512.0 / 640, columns, [(1, 1), .. optical]);

    public static readonly IReadOnlyList<CameraType> All =
    [
        // The camera can turn to the side. An enlarged thermal picture is not reported: always 1
        new("53-0", "M30T", Visible(71.5, (4.7, 16.9)), Thermal(45.8), Pan.Follows, IsRounded: true, IsTried: true),
        // The visible zoom is reported in a unit of its own: 180/317 is the wide lens with 24 mm, 1260/317 the one with 168 mm
        new("89-0", "M4T", Visible(69.6, (2.92, 2.92), (7, 7)), Thermal(35.8), VisibleUnit: 180.0 / 317, ThermalUnit: 2, IsTried: true),
        new("99-0", "M4TD", Visible(69.6, (2.92, 2.92), (7, 7)), Thermal(35.8), VisibleUnit: 180.0 / 317, ThermalUnit: 2),
        new("67-0", "M3T", Visible(71.5, (6.75, 6.75)), Thermal(45.8), ThermalUnit: 2),
        new("81-0", "M3TD", Visible(69.6, (6.75, 6.75)), Thermal(45.8), ThermalUnit: 2),
        new("43-0", "H20T", Visible(70.5, (1.3, 23)), Thermal(31.8), Pan.Free),
        new("61-0", "H20N", Visible(66.2, (1.3, 23)), Thermal(35.5, 640, (3.7, 3.7)), Pan.Free, ThermalUnit: 2),
        new("83-0", "H30T", Visible(69.7, (1.4, 33.7)), Thermal(35.5, 1280), Pan.Free, ThermalUnit: 2)
    ];

    /// <param name="payload">"53-0-0", the last number is the place under the drone.</param>
    public static CameraType? Find(string? payload) => payload?.Split('-') is [var type, var kind, ..] ? All.FirstOrDefault(camera => camera.Payload == $"{type}-{kind}") : null;
}
