namespace SeenMap.Core;

/// <summary>One lens at zoom 1.</summary>
/// <param name="Width">Angle from the left to the right edge of the picture, degrees.</param>
/// <param name="Columns">Pixels from left to right in the picture that the crew watches.</param>
/// <param name="Ratio">Height of the picture divided by its width.</param>
/// <param name="Native">Pixels from left to right on the sensor.</param>
/// <param name="Optical">Zoom that comes from a lens, from and to. Everything beyond is only cut out of the picture and shows no more.</param>
public sealed record Lens(bool IsThermal, double Width, int Columns, double Ratio, int Native, IReadOnlyList<(double From, double To)> Optical)
{
    /// <summary>Half of the width in one metre distance.</summary>
    public double Side(double zoom) => Math.Tan(Width * Math.PI / 360) / Math.Max(1, zoom);

    /// <summary>Pixels from left to right that really show something.</summary>
    public double Pixels(double zoom)
    {
        zoom = Math.Max(1, zoom);
        var lens = Optical.Where(range => range.From <= zoom).Select(range => Math.Min(range.To, zoom)).DefaultIfEmpty(1).Max();
        return Math.Min(Columns, Native * lens / zoom);
    }
}

/// <summary>Can the camera look to the side while the nose of the drone points elsewhere?</summary>
public enum Pan
{
    None,
    /// <summary>It can, but follows the nose as long as nobody turns it.</summary>
    Follows,
    /// <summary>It turns freely, only the laser tells where to.</summary>
    Free
}

/// <summary>A camera under a drone.</summary>
/// <param name="Payload">Type and subtype as DJI counts them, "53-0".</param>
/// <param name="VisibleUnit">Number that UAV-BOS reports for the picture of the wide lens.</param>
/// <param name="ThermalUnit">Number that it reports while the thermal picture is not enlarged.</param>
/// <param name="IsRounded">The visible zoom comes as a whole number.</param>
/// <param name="IsTried">Compared with real flights, not only taken from the data sheet.</param>
public sealed record CameraType(string Payload, string Name, Lens Visible, Lens? Thermal, Pan Pan = Pan.None, double VisibleUnit = 1, double ThermalUnit = 1, bool IsRounded = false, bool IsTried = false)
{
    /// <summary>Real zoom from the reported number. A rounded one counts as the narrowest picture that it can mean.</summary>
    public double VisibleZoom(double reported) => Math.Max(1, reported / VisibleUnit) is var zoom && IsRounded && zoom > 1 ? zoom + 0.5 : zoom;
    public double ThermalZoom(double reported) => Math.Max(1, reported / ThermalUnit);
}

/// <summary>Where the camera was and where it looked at one moment.</summary>
/// <param name="Time">Seconds since 1970.</param>
/// <param name="Place">Metres from the reference point of the search.</param>
/// <param name="Height">Above the take-off point, metres.</param>
/// <param name="Heading">Direction of the view, degrees from north, clockwise. NaN: nobody knows.</param>
/// <param name="Pitch">0 = level, -90 = straight down, beyond that backwards.</param>
/// <param name="VisibleZoom">1 = the whole picture of the wide lens. NaN: not known.</param>
/// <param name="ThermalZoom">1 = the whole thermal picture.</param>
/// <param name="Laser">Metres to the middle of the picture, measured. Null: nothing measured.</param>
/// <param name="Zero">How high above sea level its height 0 lies, as the drone tells it. It can be off by many metres, but it stays the same from one start to the next. NaN: not known.</param>
public readonly record struct Look(double Time, Vec Place, double Height, double Heading, double Pitch, double VisibleZoom, double ThermalZoom, double? Laser, double Zero = double.NaN);

/// <summary>What one lens sees of the ground, for any place on it.</summary>
public sealed class View
{
    private readonly double fx, fy, fz, rx, ry, ux, uy, uz; // forward, right (always level), up
    private readonly double side, top, pixels;
    /// <summary>The direction is not known: only the circle below the drone counts that is in the picture whatever it is. How far the camera is away from straight down, NaN: the direction is known.</summary>
    private readonly double tilt = double.NaN;
    /// <summary>Angle of the middle of the picture below the horizon ahead, radians. More than a quarter turn: it looks backwards.</summary>
    private readonly double down;
    public Vec Place { get; }
    public bool IsThermal { get; }
    /// <summary>Above the ground that is seen, metres.</summary>
    public double Height { get; }

    public View(Look look, Lens lens, double zoom, double height)
    {
        (Place, Height, IsThermal) = (look.Place, height, lens.IsThermal);
        side = lens.Side(zoom);
        top = side * lens.Ratio;
        pixels = lens.Pixels(zoom) / (2 * side);
        if (double.IsNaN(look.Heading))
        {
            tilt = Math.Abs(look.Pitch + 90) * Math.PI / 180;
            look = look with { Heading = 0, Pitch = -90 };
        }
        down = -look.Pitch * Math.PI / 180;
        var (sinHeading, cosHeading) = Math.SinCos(look.Heading * Math.PI / 180);
        var (sinPitch, cosPitch) = Math.SinCos(look.Pitch * Math.PI / 180);
        (fx, fy, fz) = (sinHeading * cosPitch, cosHeading * cosPitch, sinPitch);
        (rx, ry) = (cosHeading, -sinHeading);
        (ux, uy, uz) = (-sinHeading * sinPitch, -cosHeading * sinPitch, cosPitch);
    }

    /// <summary>Radius of this circle on the ground, metres.</summary>
    private double Circle(double part) => Height * Math.Tan(Math.Max(0, Math.Atan(part * Math.Min(side, top)) - tilt));

    /// <summary>What is known about this place on the ground.</summary>
    /// <param name="PixelsPerMetre">On something that stands across the view.</param>
    /// <param name="Angle">Under which the place is seen, 90 = straight from above.</param>
    public readonly record struct Spot(double PixelsPerMetre, double Angle);

    /// <param name="part">Of the picture from its middle that counts.</param>
    /// <returns>Null: outside of the picture.</returns>
    public Spot? At(Vec ground, double part = 1)
    {
        var (x, y, z) = (ground.X - Place.X, ground.Y - Place.Y, -Height);
        if (!double.IsNaN(tilt))
        {
            var flat = Math.Sqrt(x * x + y * y);
            return flat >= Circle(part) ? null : new(pixels / Math.Sqrt(flat * flat + Height * Height), Math.Atan2(Height, flat) * 180 / Math.PI);
        }
        var depth = x * fx + y * fy + z * fz;
        if (depth <= 0.1 || Math.Abs(x * rx + y * ry) > part * side * depth || Math.Abs(x * ux + y * uy + z * uz) > part * top * depth) return null;
        return new(pixels / depth, Math.Atan2(Height, Math.Sqrt(x * x + y * y)) * 180 / Math.PI);
    }

    /// <summary>Middle of the picture on the ground, null if it lies at the horizon or above.</summary>
    public Vec? Middle => fz > -0.02 ? null : Place + new Vec(fx, fy) * (Height / -fz);

    /// <summary>Lower and upper edge of the picture on the ground, metres ahead of the drone. What is too flat does not count.</summary>
    public (double Near, double Far) Edges(double part)
    {
        if (!double.IsNaN(tilt)) return (-Circle(part), Circle(part));
        const double flattest = Rules.Flattest * Math.PI / 180;
        var half = Math.Atan(part * top);
        if (down + half <= flattest || down - half >= Math.PI - flattest) return (0, 0);
        return (Height / Math.Tan(Math.Min(down + half, Math.PI - flattest)), Height / Math.Tan(Math.Max(down - half, flattest)));
    }

    /// <summary>The seen ground as a polygon, for the map.</summary>
    /// <param name="farthest">Beyond this distance nothing counts, metres on the ground.</param>
    public IReadOnlyList<Vec> Outline(double farthest)
    {
        // Along the edge of the picture. What looks over the horizon ends at the farthest distance in its direction
        const int steps = 8;
        var ring = new List<Vec>();
        if (!double.IsNaN(tilt))
        {
            for (var i = 0; i < 4 * steps; i++) ring.Add(Place + Vec.Towards(i * 90.0 / steps, Math.Min(Circle(1), farthest)));
            return ring;
        }
        void Add(double right, double up)
        {
            var (x, y, z) = (fx + rx * right * side + ux * up * top, fy + ry * right * side + uy * up * top, fz + uz * up * top);
            var flat = Math.Sqrt(x * x + y * y);
            var reach = z < 0 ? Height * flat / -z : double.PositiveInfinity;
            ring.Add(Place + (flat < 1e-9 ? Vec.Zero : new Vec(x, y) * (Math.Min(reach, farthest) / flat)));
        }
        for (var i = 0; i < steps; i++) Add(-1 + 2.0 * i / steps, 1);
        for (var i = 0; i < steps; i++) Add(1, 1 - 2.0 * i / steps);
        for (var i = 0; i < steps; i++) Add(1 - 2.0 * i / steps, -1);
        for (var i = 0; i < steps; i++) Add(-1, -1 + 2.0 * i / steps);
        return ring;
    }

    /// <summary>Distance on the ground at which a person is still so large in the picture and is seen so steeply, metres.</summary>
    public double Farthest()
    {
        if (Height < 1 || !double.IsNaN(tilt) && Circle(1) <= 0) return 0;
        var slant = pixels * Rules.Person / Rules.FewestPixels(IsThermal);
        return slant <= Height ? 0 : Math.Min(Math.Sqrt(slant * slant - Height * Height), Height / Math.Tan(Rules.Flattest * Math.PI / 180));
    }

    /// <summary>Smallest square around everything that counts.</summary>
    public (Vec Low, Vec High) Box(double farthest)
    {
        var ring = Outline(farthest);
        // Between two points of the ring a cut off picture reaches a little farther
        const double more = 5;
        return (new(ring.Min(point => point.X) - more, ring.Min(point => point.Y) - more), new(ring.Max(point => point.X) + more, ring.Max(point => point.Y) + more));
    }
}
