namespace SeenMap.Core;

/// <summary>
/// Height of the drone above the ground that it sees. The device only tells the height above its take-off place. The laser in
/// the middle of the picture measures the ground, and where it did not, the height data of the survey office tell how much
/// higher or lower the ground lies than at the take-off place. Without both a dyke, a hill or a valley would move everything
/// that is seen by many metres.
/// </summary>
/// <param name="relief">Null: no height data.</param>
/// <param name="start">Take-off place, null: nobody saw the start.</param>
public sealed class Ground(Relief? relief = null, Vec? start = null)
{
    private const double Size = 60; // metres
    private const int Kept = 9;
    /// <summary>Flatter than this a small error of the angle is a large one of the height, degrees.</summary>
    private const double Flattest = 15;
    /// <summary>Without height data a larger difference to the take-off place is more likely a fault, metres.</summary>
    private const double Most = 60;
    /// <summary>With height data: so much higher something can stand on the ground, so much lower it can lie by faults of all kinds. Metres.</summary>
    private const double Higher = 40, Lower = 15;
    private const double Nearest = 3, Farthest = 1200; // range of the laser, metres
    /// <summary>So many refused values in a row that agree with each other are no fault any more.</summary>
    private const int Doubts = 3;

    private readonly Dictionary<(int X, int Y), List<double>> heights = [];
    private readonly double? started = start is { } place ? relief?.Floor(place) : null;
    private readonly List<double> homes = [];
    private readonly List<double> refused = [];

    /// <summary>Take-off place above sea level. If nobody saw the start, the laser tells it: what it hits lies on known ground.</summary>
    private double? Home => homes.Count == 0 ? started : homes.Order().ElementAt(homes.Count / 2) is var told && started is { } known && (homes.Count < Doubts || Math.Abs(told - known) < Doubtless) ? known : told;
    /// <summary>The laser and the height data of a slope fit to each other no better than this, metres. More is a start from a roof, or the height that the drone reports has run away.</summary>
    private const double Doubtless = 3;
    /// <summary>The laser has measured something that can not fit to the height of the drone: nobody knows how high it is.</summary>
    public bool IsDoubtful => refused.Count >= Doubts;
    /// <summary>There are height data, but nobody knows how high the take-off place lies.</summary>
    public bool IsStartUnknown => relief is { IsEmpty: false } && Home is null;

    public void Add(Look look)
    {
        if (look.Laser is not { } metres || metres < Nearest || metres > Farthest || look.Pitch > -Flattest || look.Pitch < -180 + Flattest) return;
        var down = metres * Math.Sin(-look.Pitch * Math.PI / 180);
        var place = Ahead(look, metres * Math.Cos(look.Pitch * Math.PI / 180));
        var floor = relief?.Floor(place);
        var isGood = started is { } home && floor is { } known ? down - (home + look.Height - known) is > -Higher and < Lower : Math.Abs(down - look.Height) <= Most;
        if (!isGood)
        {
            var difference = down - look.Height;
            if (refused.Count > 0 && Math.Abs(refused[^1] - difference) > 10) refused.Clear();
            refused.Add(difference);
            return;
        }
        refused.Clear();
        // What hits a tree or a house tells nothing about the ground
        if (relief?.At(place) is var (surface, there) && surface - there < 0.5)
        {
            homes.Add(there + down - look.Height);
            if (homes.Count > 25) homes.RemoveAt(0);
        }
        var key = Key(place);
        if (!heights.TryGetValue(key, out var list)) heights[key] = list = [];
        list.Add(down - look.Height);
        if (list.Count > Kept) list.RemoveAt(0);
    }

    /// <summary>Without a direction only what lies below the drone counts.</summary>
    private static Vec Ahead(Look look, double metres) => double.IsNaN(look.Heading) ? look.Place : look.Place + Vec.Towards(look.Heading, metres);

    private static (int X, int Y) Key(Vec place) => ((int)Math.Floor(place.X / Size), (int)Math.Floor(place.Y / Size));

    /// <returns>So many metres the ground lies below the take-off point there, 0 where nothing is known.</returns>
    private double Below(Vec place)
    {
        // The height data know every place, the laser only knew others nearby
        if (Home is { } home && relief?.Floor(place) is { } floor) return home - floor;
        var (x, y) = Key(place);
        var near = new List<double>();
        for (var i = -1; i <= 1; i++)
            for (var k = -1; k <= 1; k++)
                if (heights.TryGetValue((x + i, y + k), out var list)) near.AddRange(list);
        if (near.Count == 0) return 0;
        near.Sort();
        // A tree or a roof is measured too high, never too low
        return near[(int)(near.Count * 0.6)];
    }

    /// <summary>Height above the ground in the middle of the picture. 0: nobody knows.</summary>
    public double Above(Look look)
    {
        if (IsDoubtful || IsStartUnknown && !relief!.IsLevel) return 0;
        var height = look.Height;
        for (var i = 0; i < 2; i++)
        {
            var reach = look.Pitch > -3 ? 0 : Math.Min(500, Math.Max(1, height) / Math.Tan(Math.Clamp(-look.Pitch, 3, 177) * Math.PI / 180));
            height = look.Height + Below(Ahead(look, reach));
        }
        return Math.Max(0, height);
    }

    /// <summary>Height above the ground straight below the drone, from the height data. Without them above the take-off place.</summary>
    private double? Under(Look look) => Home is { } home && relief?.Floor(look.Place) is { } floor ? home + look.Height - floor : null;

    /// <summary>In a valley a drone can fly lower than it has started, that is not on the ground.</summary>
    public bool IsLow(Look look, double lowest) => Under(look) is { } height ? height < lowest : Math.Abs(look.Height) < lowest;
}

/// <summary>
/// Where the camera looks. The nose of the drone tells it as long as the camera can not turn. If it can, the laser shows whether
/// it has been turned. The angle that the device itself reports is of no use, in real flights it was up to 30 degrees off.
/// </summary>
public sealed class Direction(Pan pan)
{
    /// <summary>Nearer the bearing says nothing, metres.</summary>
    private const double Nearest = 15;
    /// <summary>Turned, and not only a fault. In 380 slow samples the laser was within 3 degrees of the nose in 95 %.</summary>
    private const double Turned = 10;
    /// <summary>Such a camera turns 90 degrees to each side, more is a fault.</summary>
    private const double Farthest = 100;
    /// <summary>In a faster turn position and laser do not belong to the same moment, degrees in a second.</summary>
    private const double Slow = 5;
    /// <summary>So long a camera that was turned counts as still turned like that. After that nobody knows, until the laser measures again. Seconds.</summary>
    private const double Kept = 60;
    private (double Time, double Heading)? before;
    private (double Time, double Angle)? turned;

    /// <param name="heading">Nose of the drone.</param>
    /// <param name="target">Place that the laser has measured.</param>
    /// <param name="pitch">Beyond straight down the camera looks backwards, and the laser with it.</param>
    /// <returns>Null: nobody knows.</returns>
    public double? Of(double time, Vec place, double? heading, Vec? target, double pitch)
    {
        var bearing = target is { } there && (there - place) is { Length: > Nearest } way ? Math.Atan2(way.X, way.Y) * 180 / Math.PI + (pitch < -90 ? 180 : 0) : (double?)null;
        if (heading is not { } nose) return pan == Pan.None ? null : bearing;
        var isSlow = before is { } last && time > last.Time && Math.Abs(Angles.Turn(nose - last.Heading)) / (time - last.Time) <= Slow;
        before = (time, nose);
        if (pan == Pan.None) return nose;
        if (pan == Pan.Free) return bearing;
        if (bearing is { } seen && isSlow && Angles.Turn(seen - nose) is var angle && Math.Abs(angle) < Farthest) turned = Math.Abs(angle) > Turned ? (time, angle) : null;
        return turned is not { } side ? nose : time - side.Time <= Kept ? nose + side.Angle : null;
    }
}

/// <summary>Follows the camera of one flight and marks what it sees.</summary>
/// <param name="relief">Trees, houses and dykes, null: nothing is known.</param>
/// <param name="isDark">At this time the visible picture shows nothing. Null: it is always light.</param>
public sealed class Flight(CameraType camera, Raster raster, Watching watching, Relief? relief = null, Func<double, bool>? isDark = null)
{
    /// <summary>Between two samples that are farther apart nobody knows where the camera looked, seconds.</summary>
    private const double LongestGap = 6;
    private const double Step = 0.5; // seconds
    /// <summary>In a faster turn nobody recognizes anything, degrees in a second.</summary>
    private const double FastestTurn = 40;
    /// <summary>On the ground and just above it, metres.</summary>
    private const double Lowest = 3;
    /// <summary>So long without moving at the height of the take-off place, and it has landed, wherever that is. Seconds.</summary>
    private const double Landed = 10;

    private Ground ground = new(relief);
    private Look? before;
    private bool wasLow = true;
    private double still;
    /// <summary>Zero of the last start.</summary>
    private double zero = double.NaN;
    /// <summary>In 35 real flights it moved by up to 0.4 m between start and landing, metres.</summary>
    private const double Same = 0.5;
    private const double Near = 500; // metres

    /// <summary>No other start in between. False: nobody knows.</summary>
    public static bool IsSame(double zero, double other) => Math.Abs(zero - other) < Same;

    /// <summary>For a long time nobody has seen what it did, and it does not tell that it is still the same flight. If it stood on the ground before, it has started there, otherwise nobody knows where.</summary>
    public void Pause(Vec place)
    {
        if (!(wasLow && before is { } last && last.Place.DistanceTo(place) < Near)) (ground, zero) = (new(relief), double.NaN);
        (before, wasLow, still) = (null, true, 0);
    }

    /// <summary>What the camera saw at the last sample, for the map. Null: on the ground.</summary>
    public (Look Look, double Height)? Now { get; private set; }
    /// <summary>Nobody knows how high it is, nothing counts.</summary>
    public bool IsDoubtful => ground.IsDoubtful;
    /// <summary>Nobody knows how high the take-off place lies compared with the ground here.</summary>
    public bool IsStartUnknown => ground.IsStartUnknown;

    public void Add(Look look)
    {
        if (before is { } old && look.Time <= old.Time) return;
        var last = before;
        before = look;
        still = last is { } earlier && look.Time - earlier.Time <= LongestGap && (double.IsNaN(look.Zero) ? look.Height == 0 : Math.Abs(look.Height) < 1 && !IsSame(look.Zero, zero)) && look.Place.DistanceTo(earlier.Place) < 1 ? still + look.Time - earlier.Time : 0;
        // It has come down and then reports exactly 0: the motors are off. The same after a pause
        var isOff = look.Height == 0 && (wasLow || last is { } former && look.Time - former.Time > LongestGap);
        if (isOff || ground.IsLow(look, Lowest) || still >= Landed)
        {
            // The next start can be somewhere else, and all heights count from there. As long as it reports another height it has only come down on other ground, and they go on
            if (Math.Abs(look.Height) < Lowest && !IsSame(look.Zero, zero)) (ground, zero) = (new(relief, look.Place), look.Zero);
            (Now, wasLow) = (null, true);
            return;
        }
        ground.Add(look);
        Now = (look, ground.Above(look));
        var isUp = !wasLow;
        wasLow = false;
        // What was flown before the search only tells where it has started and how the camera stood
        if (last is not { } from || !isUp || look.Time - from.Time > LongestGap || from.Time < raster.Since) return;
        var seconds = look.Time - from.Time;
        var isKnown = !double.IsNaN(look.Heading) && !double.IsNaN(from.Heading);
        var (turn, tilt) = (isKnown ? Angles.Turn(look.Heading - from.Heading) : 0, look.Pitch - from.Pitch);
        if (Math.Max(Math.Abs(turn), Math.Abs(tilt)) / seconds > FastestTurn) return;
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Max(seconds / Step, Math.Max(Math.Abs(turn), Math.Abs(tilt)) / 4)));
        for (var i = 0; i < steps; i++)
        {
            var part = (i + 0.5) / steps;
            var between = new Look(from.Time + seconds * part, from.Place + (look.Place - from.Place) * part, from.Height + (look.Height - from.Height) * part, isKnown ? from.Heading + turn * part : double.NaN, from.Pitch + tilt * part,
                // The narrower picture of the two: nobody knows when it was zoomed
                Math.Max(from.VisibleZoom, look.VisibleZoom), Math.Max(from.ThermalZoom, look.ThermalZoom), null);
            Mark(between, seconds / steps);
        }
    }

    private void Mark(Look look, double seconds)
    {
        var height = ground.Above(look);
        raster.Add([.. Lenses(look).Select(lens => (new View(look, lens.Lens, lens.Zoom, height), lens.IsCertain))], look.Time, seconds, relief);
    }

    private IEnumerable<(Lens Lens, double Zoom, bool IsCertain)> Lenses(Look look)
    {
        // Whoever zooms with the visible camera does not watch the thermal picture beside it. Not known counts as zoomed
        if (watching != Watching.Visible && camera.Thermal is { } thermal) yield return (thermal, look.ThermalZoom, look.VisibleZoom <= Rules.Zoomed);
        if (watching != Watching.Thermal) yield return (camera.Visible, look.VisibleZoom, isDark?.Invoke(look.Time) != true);
    }

    /// <summary>What lies in the picture right now, one outline per lens that counts.</summary>
    public IReadOnlyList<IReadOnlyList<Vec>> Outlines() => Now is not var (look, height) ? [] :
        [.. from lens in Lenses(look) let view = new View(look, lens.Lens, lens.Zoom, height) let farthest = view.Farthest() where farthest > 0 select view.Outline(farthest)];
}
