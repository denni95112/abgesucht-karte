using SeenMap.Core;

namespace SeenMap.Server;

/// <summary>What was entered for a search, as it is kept. Times in seconds since 1970.</summary>
public sealed record SearchInput
{
    public string Name { get; init; } = "";
    /// <summary>What was seen from then on counts.</summary>
    public required double Since { get; init; }
    public Watching Watching { get; init; } = Watching.Thermal;
    public double Needed { get; init; } = new Rules().Needed;
    /// <summary>Corners of the search area. Null: only what was seen is shown.</summary>
    public IReadOnlyList<GeoPoint>? Area { get; init; }
    /// <summary>Side of a field, metres.</summary>
    public double Side { get; init; } = 100;
    /// <summary>The fields are turned by it, degrees clockwise.</summary>
    public double Angle { get; init; }
    /// <summary>These drones do not belong to the search.</summary>
    public IReadOnlyList<string> Without { get; init; } = [];
}

/// <param name="Place">Null: no position.</param>
/// <param name="Views">What it sees right now, one outline per lens.</param>
/// <param name="Counts">What it sees goes into the map.</param>
/// <param name="Text">How well it searches, or why it does not count.</param>
/// <param name="Age">Seconds since the last sample, null: none during this search.</param>
public sealed record DroneView(string Id, string Name, string Model, double[]? Place, double? Heading, double? Height, IReadOnlyList<IReadOnlyList<double[]>> Views, bool Counts, bool IsGood, string Text, double? Age, bool IsOut);

/// <param name="Seen">0 to 1, the part that was seen well.</param>
/// <param name="Ticked">0 to 1, not seen by a camera, but searched on foot.</param>
/// <param name="Hidden">0 to 1, under trees and houses, and nobody was there on foot.</param>
/// <param name="Full">The drones have nothing more to do here.</param>
/// <param name="Done">Ticked by hand.</param>
public sealed record FieldView(string Name, IReadOnlyList<double[]> Ring, double Seen, double Ticked, double Faint, double Hidden, double? Last, bool Full, bool Done, string Note);
/// <param name="Fields">In which it lies, the one with the largest part first.</param>
public sealed record GapView(double[] Place, double Size, IReadOnlyList<string> Fields, IReadOnlyList<IReadOnlyList<double[]>> Rings);
/// <param name="Rest">Square metres that are open in pieces too small for the list.</param>
/// <param name="Note">What is not known about trees and houses.</param>
public sealed record AreaView(IReadOnlyList<double[]> Ring, double Size, double Seen, double Ticked, double Faint, double Hidden, double? Last, IReadOnlyList<FieldView> Fields, IReadOnlyList<GapView> Gaps, int GapCount, double Rest, string? Note);
/// <param name="Bounds">South, west, north, east.</param>
public sealed record PictureView(string Version, double[] Bounds);

/// <summary>Everything the page shows. Places are latitude, longitude.</summary>
/// <param name="Problem">Why something is missing.</param>
/// <param name="IsLoading">No fault, it is just coming.</param>
public sealed record SearchView(long Id, long Version, SearchInput Input, double Now, double? EndedAt, AreaView? Area, PictureView? Picture, IReadOnlyList<DroneView> Drones, double SeenArea, string? Problem, bool IsLoading)
{
    public DrawingView? Drawing { get; init; }
}

/// <summary>Who looked at a place, and how well.</summary>
public sealed record SpotView(string Level, double Chance, double Seconds, int Passes, int Directions, double? Last, string Text);

/// <summary>The search on which everybody works. There is only one at a time.</summary>
public sealed class SearchService
{
    /// <summary>After such a pause the drone has started again, perhaps from somewhere else, seconds.</summary>
    private const double NewFlight = 120;
    private const int MostGaps = 40;
    /// <summary>Steeper than this the direction hardly matters, degrees.</summary>
    private const double Steep = -80;

    private sealed record Kept(long Id, long Version, SearchInput Input, double? EndedAt);

    /// <summary>One drone in this search.</summary>
    private sealed class Tracked(Drone drone)
    {
        public Drone Drone { get; set; } = drone;
        public Flight? Flight;
        public CameraType? Camera;
        public Direction? Direction;
        public double? Heading;
        /// <summary>When the flight got its last sample.</summary>
        public double AddedAt;
        /// <summary>Of the last sample, see Look. NaN: not known.</summary>
        public double Zero = double.NaN;
        /// <summary>Of the visible camera, the last one that was reported.</summary>
        public double? Zoom;
        public Sample? Last;
    }

    private readonly Database database;
    private readonly Clock clock;
    private readonly Lock gate = new();
    private readonly Dictionary<string, Tracked> drones = [];
    private Kept? current;
    private Raster raster = new(0);
    private Area? area;
    private GeoPoint? origin;
    private IReadOnlyList<Tick> ticks = [];
    /// <param name="Cells">Squares of the search area in it.</param>
    private sealed record Tick(long Id, string Note, IReadOnlySet<(int X, int Y)> Cells);
    /// <param name="Raster">Version of the map from which it was calculated.</param>
    /// <param name="Next">Not again before, steady clock.</param>
    private sealed record Calculated(string Key, long Raster, double Next, AreaView? Area, Picture.Drawn? Picture, double Seen);
    private Calculated? last;
    private string? problem;
    private bool isLoading;
    private string coverKey = ""; // area for which trees and houses were looked up
    private bool isCovered;
    private Relief? relief;
    private string? coverNote;
    /// <summary>Square kilometres in which drones have started, with a place in it: their heights are needed, too.</summary>
    private readonly Dictionary<(int East, int North), GeoPoint> starts = [];
    private IReadOnlySet<(int East, int North)> surveyed = new HashSet<(int, int)>();
    private const double FarthestStart = 15000; // metres
    private const int MostStarts = 8;
    /// <summary>The search was started with "now" before the clock was compared with UAV-BOS.</summary>
    private (double Now, double Steady)? unsure;

    public SearchService(Database database, Clock clock)
    {
        (this.database, this.clock) = (database, clock);
        lock (gate)
        {
            Open();
            // The program was started again before the clock was compared
            if (Json.Read<double[]>(database.First("SELECT value FROM setting WHERE name = 'unsure'", row => row.GetString(0))) is not [var id, var then, var steady] || id != current?.Id) return;
            // The computer still runs and nobody has set its clock: then it can still be calculated
            if (Clock.Steady >= steady && Math.Abs(clock.Now - Clock.Steady - (then - steady)) < 5) unsure = (then, steady);
            else hint = "Als die Suche begann, war die Uhr noch nicht verglichen. Prüfe unter „Angaben ändern“, ob der Beginn stimmt.";
        }
    }

    private string? hint;
    private void Sure() => database.Execute("DELETE FROM setting WHERE name = 'unsure'");

    /// <summary>Counts everything that was entered.</summary>
    public int Changes { get; private set; }

    /// <summary>Id of the search that is shown, also when it has ended.</summary>
    public long? Current
    {
        get { lock (gate) return current?.Id; }
    }

    /// <summary>Its beginning as it was entered.</summary>
    public double? Began
    {
        get { lock (gate) return current?.Input.Since; }
    }

    /// <summary>
    /// Samples from so long before the beginning are loaded, too. They count for nothing on the map, but they tell where a drone
    /// that is already in the air has started, and whether its camera is turned. Seconds.
    /// </summary>
    private const double Lead = 2700;

    /// <summary>The search for which samples are wanted, null without one. Since: from then on, before its beginning. Until: it has ended then, what was flown before it still belongs to it.</summary>
    public (long Id, double Since, double? Until, IReadOnlyList<string> Without)? Wanted
    {
        get { lock (gate) return current is { } it && (it.EndedAt is null || clock.Now - it.EndedAt < FinishedFor) ? (it.Id, it.Input.Since - Lead, it.EndedAt, it.Input.Without) : null; }
    }
    /// <summary>So long after the end a search is still completed, seconds.</summary>
    private const double FinishedFor = 86400;

    private void Open()
    {
        current = database.First("SELECT id, version, value, ended_at FROM search ORDER BY id DESC LIMIT 1", row => new Kept(row.GetInt64(0), row.GetInt64(1), Json.Read<SearchInput>(row.GetString(2))!, row.Number(3)));
        Frame();
        Replay();
    }

    /// <summary>The search area with its fields.</summary>
    private void Frame()
    {
        Changes++;
        last = null;
        ticks = [];
        (area, origin) = (null, null);
        if (current is not { } search) return;
        origin = search.Input.Area?[0];
        if (search.Input.Area is { Count: > 2 } ring) area = new([.. ring.Select(point => point.From(origin!.Value))], search.Input.Side, search.Input.Angle);
        // The same area as before: nothing has to be looked up again
        if (area is not null)
        {
            var key = Json.Write(search.Input.Area);
            if (key != coverKey) (coverKey, isCovered, relief, coverNote) = (key, false, null, "Bäume und Gebäude werden geladen…");
            if (relief is not null) (area.Hidden, area.HiddenBeside) = (relief.Hidden, relief.HiddenBeside);
            ReadTicks();
        }
    }

    private void ReadTicks()
    {
        var inside = area!.Cells.ToHashSet();
        ticks = database.Query("SELECT id, note, ring FROM ticked WHERE search = @0 ORDER BY id", row => new Tick(row.GetInt64(0), row.GetString(1),
            Outline.Cells([.. Json.Read<List<GeoPoint>>(row.GetString(2))!.Select(point => point.From(origin!.Value))]).Where(inside.Contains).ToHashSet()), current!.Id);
        area.Ticked = ticks.SelectMany(tick => tick.Cells).ToHashSet();
    }

    /// <summary>Calculates everything again from the kept samples.</summary>
    private void Replay()
    {
        Changes++;
        last = null;
        foreach (var tracked in drones.Values) (tracked.Flight, tracked.Last, tracked.Camera, tracked.Direction, tracked.Heading, tracked.Zoom) = (null, null, null, null, null, null);
        raster = new(current?.Input.Since ?? 0);
        if (current is not { } search) return;
        origin = search.Input.Area?[0];
        foreach (var (device, sample) in database.Query("SELECT device, time, latitude, longitude, height, speed, heading, payload, pitch, visible_zoom, thermal_zoom, laser, target_latitude, target_longitude, level FROM look WHERE search = @0 AND time >= @1 ORDER BY device, time",
            row => (row.GetString(0), new Sample(row.GetDouble(1), row.Number(2), row.Number(3), row.Number(4), row.Number(5), row.Number(6), row.Text(7), row.Number(8), row.Number(9), row.Number(10), row.Number(11), row.Number(12) is { } latitude && row.Number(13) is { } longitude ? new(latitude, longitude) : null, row.Number(14))), search.Id, search.Input.Since - Lead)) Follow(device, sample);
    }

    /// <param name="id">Search that was open in the form, null for a new one.</param>
    /// <param name="isNow">Its beginning was not typed, it begins with the click.</param>
    public void Set(SearchInput input, long? id, long? version, bool isNow = false)
    {
        lock (gate)
        {
            var running = current is { EndedAt: null } ? current : null;
            if (id is null && running is not null) throw new ConflictException("Auf einem anderen Gerät läuft schon eine Suche. Ihre Angaben werden jetzt angezeigt.");
            if (id is not null && running?.Id != id) throw new ConflictException("Diese Suche wurde auf einem anderen Gerät beendet.");
            if (running is not null && running.Version != version) throw new ConflictException("Jemand hat die Angaben inzwischen auf einem anderen Gerät geändert. Prüfe sie und trage deine Änderung noch einmal ein.");
            if (running is null) database.Execute("INSERT INTO search (started_at, value) VALUES (@0, @1)", clock.Now, Json.Write(input));
            else
            {
                // Said for every drone by itself
                input = input with { Without = running.Input.Without };
                database.Execute("UPDATE search SET value = @0, version = version + 1 WHERE id = @1", Json.Write(input), running.Id);
            }
            if (running is not null && running.Input.Since == input.Since && running.Input.Watching == input.Watching && (running.Input.Area ?? []).SequenceEqual(input.Area ?? []))
            {
                // Only the name, the fields or how strict it is: what was seen stays the same
                current = running with { Version = running.Version + 1, Input = input };
                var from = origin;
                Frame();
                origin ??= from;
                return;
            }
            if (running is null)
            {
                unsure = isNow && !clock.IsObserved ? (clock.Now, Clock.Steady) : null;
                hint = null;
                if (unsure is var (now, steady)) database.Execute("INSERT OR REPLACE INTO setting (name, value) VALUES ('unsure', @0)", Json.Write(new[] { database.First("SELECT max(id) FROM search", row => row.GetInt64(0)), now, steady }));
                else Sure();
                starts.Clear();
                drones.Clear();
                (problem, isLoading) = (null, false);
            }
            Open();
        }
    }

    /// <summary>
    /// The clock of a computer can be wrong until it is compared with UAV-BOS for the first time. If a search was started before
    /// with "now", it began at another time than it says, and a flight of yesterday would count.
    /// </summary>
    public void Settle()
    {
        lock (gate)
        {
            if (unsure is not var (then, steady) || !clock.IsObserved) return;
            unsure = null;
            Sure();
            var off = clock.Now - (Clock.Steady - steady) - then;
            if (current is not { } search || Math.Abs(off) < 5) return;
            var input = search.Input with { Since = search.Input.Since + off };
            // It may have ended in the meantime, by the same wrong clock
            database.Execute("UPDATE search SET value = @0, started_at = started_at + @1, ended_at = ended_at + @1, version = version + 1 WHERE id = @2", Json.Write(input), off, search.Id);
            database.Execute("UPDATE ticked SET at = at + @0 WHERE search = @1", off, search.Id);
            Open();
        }
    }

    /// <summary>A drone belongs to the search or not. That changes no other input, so whoever has the form open can go on.</summary>
    public void Leave(string device, bool isOut)
    {
        lock (gate)
        {
            if (current is not { EndedAt: null } running) throw new InputException("Es läuft keine Suche.");
            if (running.Input.Without.Contains(device) == isOut) return;
            var input = running.Input with { Without = isOut ? [.. running.Input.Without, device] : [.. running.Input.Without.Where(id => id != device)] };
            database.Execute("UPDATE search SET value = @0 WHERE id = @1", Json.Write(input), running.Id);
            current = running with { Input = input };
            Replay();
        }
    }

    public void End()
    {
        lock (gate)
        {
            if (current is not { EndedAt: null } running) return;
            database.Execute("UPDATE search SET ended_at = @0 WHERE id = @1", clock.Now, running.Id);
            current = running with { EndedAt = clock.Now };
            Changes++;
        }
    }

    /// <summary>Ended by mistake: it goes on.</summary>
    public void Reopen()
    {
        lock (gate)
        {
            if (current is not { EndedAt: not null } ended) throw new InputException("Es gibt keine beendete Suche.");
            database.Execute("UPDATE search SET ended_at = NULL WHERE id = @0", ended.Id);
            current = ended with { EndedAt = null };
            Changes++;
        }
    }

    /// <param name="id">Search and version that were seen when it was ticked: with other fields "B4" is another place.</param>
    public void Mark(long? id, long? version, string field, bool isDone, string note)
    {
        lock (gate)
        {
            if (current is not { EndedAt: null } running) throw new InputException("Es läuft keine Suche.");
            if (running.Id != id || running.Version != version) throw new ConflictException("Jemand hat die Angaben inzwischen auf einem anderen Gerät geändert. Prüfe, ob das Feld noch dasselbe ist, und hake es dann noch einmal ab.");
            var place = area?.Fields.FirstOrDefault(item => item.Name == field) ?? throw new InputException("Dieses Feld gibt es nicht.");
            // What reaches in only a little belongs to the field beside it
            foreach (var tick in ticks.Where(tick => place.Cells.Count(tick.Cells.Contains) is var both && both > 0 && (both > place.Cells.Count / 5 || both > tick.Cells.Count / 2))) database.Execute("DELETE FROM ticked WHERE id = @0", tick.Id);
            if (isDone) database.Execute("INSERT INTO ticked (search, ring, at, note) VALUES (@0, @1, @2, @3)", running.Id, Json.Write(place.Ring.Select(origin!.Value.Move).ToList()), clock.Now, note);
            ReadTicks();
            Changes++;
            last = null;
        }
    }

    // ---- Trees and houses ----
    /// <summary>Squares of the search area for which it is not known yet whether something stands there, and square kilometres in which drones have started.</summary>
    /// <remarks>IsCovered: only the starts are missing.</remarks>
    public (string Key, GeoPoint Origin, IReadOnlyList<(int X, int Y)> Cells, IReadOnlyDictionary<(int East, int North), GeoPoint> Starts, bool IsCovered)? Uncovered
    {
        get { lock (gate) return area is null || isCovered && starts.Keys.All(surveyed.Contains) ? null : (coverKey, origin!.Value, [.. area.Cells], starts.ToDictionary(), isCovered); }
    }

    /// <param name="found">Null: nothing new.</param>
    /// <param name="note">What is missing.</param>
    /// <param name="asked">Square kilometres that were looked up, also those without data. Null: it is not finished.</param>
    public void Survey(string key, Relief? found, string? note, IReadOnlySet<(int East, int North)>? asked = null)
    {
        lock (gate)
        {
            if (key != coverKey || area is null) return;
            (coverNote, isCovered) = (note, isCovered || asked is not null);
            surveyed = asked ?? surveyed;
            Changes++;
            if (found is null) return;
            relief = found;
            (area.Hidden, area.HiddenBeside) = (found.Hidden, found.HiddenBeside);
            // What lay behind something was counted as seen up to now
            Replay();
        }
    }

    // ---- What the drones send ----
    public void Know(IReadOnlyList<Drone> list, string? trouble, bool isOnlyLoading = false)
    {
        lock (gate)
        {
            (problem, isLoading) = (trouble, isOnlyLoading);
            foreach (var drone in list)
                if (drones.TryGetValue(drone.Id, out var known)) known.Drone = drone; else drones[drone.Id] = new(drone);
        }
    }

    /// <summary>New samples, or older ones that are loaded afterwards.</summary>
    /// <param name="since">As it was wanted when they were asked for.</param>
    /// <returns>False: the search is another one by now, they are not kept.</returns>
    public bool Take(long id, double since, string device, IReadOnlyList<Sample> samples)
    {
        lock (gate)
        {
            if (current is not { } running || running.Id != id || running.Input.Since - Lead != since) return false;
            var known = drones.GetValueOrDefault(device)?.Last?.Time ?? double.NegativeInfinity;
            var times = samples.Any(sample => sample.Time <= known)
                ? database.Query("SELECT time FROM look WHERE search = @0 AND device = @1 AND time >= @2 AND time <= @3", row => row.GetDouble(0), id, device, samples.Min(sample => sample.Time), samples.Max(sample => sample.Time)).ToHashSet() : [];
            var fresh = samples.Where(sample => sample.Time >= since && !(sample.Time > running.EndedAt) && !times.Contains(sample.Time)).DistinctBy(sample => sample.Time).OrderBy(sample => sample.Time).ToList();
            if (fresh.Count == 0) return true;
            database.Batch("INSERT OR IGNORE INTO look (search, device, time, latitude, longitude, height, speed, heading, payload, pitch, visible_zoom, thermal_zoom, laser, target_latitude, target_longitude, level) VALUES (@0, @1, @2, @3, @4, @5, @6, @7, @8, @9, @10, @11, @12, @13, @14, @15)",
                fresh.Select(sample => new object?[] { id, device, sample.Time, sample.Latitude, sample.Longitude, sample.Height, sample.Speed, sample.Heading, sample.Payload, sample.Pitch, sample.VisibleZoom, sample.ThermalZoom, sample.Laser, sample.Target?.Latitude, sample.Target?.Longitude, sample.Level }));
            // The order counts, for the way between two samples and for the height of the ground
            if (fresh[0].Time <= known) Replay();
            else foreach (var sample in fresh) Follow(device, sample);
            return true;
        }
    }

    private void Follow(string device, Sample sample)
    {
        if (!drones.TryGetValue(device, out var tracked)) drones[device] = tracked = new(new(device, "Drohne", ""));
        tracked.Last = sample;
        tracked.Heading = null;
        if (current!.Input.Without.Contains(device)) return;
        // Another start, perhaps from another height, unless the drone tells that it is still the same. Samples without a position in between do not count as flying
        var zero = sample.Level - sample.Height ?? double.NaN;
        if (tracked.Flight is not null && sample.Time - tracked.AddedAt > NewFlight && sample is { Place: { } again, Height: not null, Pitch: not null } && !Flight.IsSame(zero, tracked.Zero))
        {
            tracked.Flight.Pause(again.From(origin!.Value));
            tracked.Direction = new(tracked.Camera!.Pan);
        }
        tracked.Zoom = sample.VisibleZoom ?? tracked.Zoom;
        if (sample.Payload is not null && Cameras.Find(sample.Payload) is var found && (found != tracked.Camera || tracked.Direction is null))
            (tracked.Camera, tracked.Direction, tracked.Flight) = (found, found is null ? null : new(found.Pan), null);
        if (sample.Place is not { } geo || tracked.Camera is not { } camera) return;
        origin ??= geo;
        var (from, place) = (origin.Value, geo.From(origin.Value));
        if (sample.Height is > -3 and < 3 && area is not null && !area.Holds(Raster.CellAt(place)) && starts.Count < MostStarts && place.Length < FarthestStart) starts.TryAdd(Relief.TileOf(geo), geo);
        // A measured place that contradicts its own distance is a fault, and the distance with it
        if (sample is { Target: { } hit, Laser: { } metres, Pitch: { } tilt } && Math.Abs(hit.From(geo).Length - Math.Abs(metres * Math.Cos(tilt * Math.PI / 180))) > Math.Max(20, 0.2 * metres)) sample = sample with { Laser = null, Target = null };
        // Asked for every sample, it remembers whether the camera has been turned
        tracked.Heading = tracked.Direction!.Of(sample.Time, place, sample.Heading, sample.Target?.From(from), sample.Pitch ?? 0);
        if (sample.Height is not { } height || sample.Pitch is not { } pitch) return;
        (tracked.AddedAt, tracked.Zero) = (sample.Time, zero);
        tracked.Flight ??= new(camera, raster, current.Input.Watching, area is null ? null : relief, time => Sun.IsDark(time, from));
        // Without a value nobody knows how narrow the picture is: then it does not count
        if ((current.Input.Watching != Watching.Thermal && sample.VisibleZoom is null) || (current.Input.Watching != Watching.Visible && camera.Thermal is not null && sample.ThermalZoom is null)) return;
        // While the thermal picture counts an unknown zoom only matters for whether somebody watched it: the last one, or not certain
        tracked.Flight.Add(new(sample.Time, place, height, tracked.Heading ?? double.NaN, pitch, tracked.Zoom is { } zoom ? camera.VisibleZoom(zoom) : double.NaN, camera.ThermalZoom(sample.ThermalZoom ?? camera.ThermalUnit), sample.Laser, zero));
    }

    // ---- What the page shows ----
    /// <summary>Notes of everybody who was in this field, not of those who only touched its edge.</summary>
    private string NoteOf(IReadOnlyCollection<(int X, int Y)> cells) =>
        ticks.Count == 0 ? "" : string.Join(", ", ticks.Where(tick => tick.Note != "" && cells.Count(tick.Cells.Contains) > cells.Count / 20).Select(tick => tick.Note).Distinct());
    private Rules Rules => new(current?.Input.Needed ?? new Rules().Needed);
    private double[] Pair(Vec metres) => origin!.Value.Move(metres) is var place ? [Math.Round(place.Latitude, 6), Math.Round(place.Longitude, 6)] : [];
    private List<double[]> Places(IEnumerable<Vec> line) => line.Select(Pair).ToList();

    private Calculated Calculate()
    {
        var key = $"{current!.Id}-{current.Version}-{Changes}";
        // A large area on a small computer: new samples wait, so that at most a quarter of its time goes into this
        if (last is { } known && known.Key == key && (known.Raster == raster.Version || Clock.Steady < known.Next)) return known;
        var began = Clock.Steady;
        var rules = Rules;
        AreaView? view = null;
        if (area is not null)
        {
            var all = area.All(raster, rules);
            var gaps = area.Gaps(raster, rules, out var rest);
            var open = gaps.SelectMany(gap => gap.Fields).ToHashSet();
            view = new(Places(area.Ring), area.Size, all.Seen, all.Ticked, all.Faint, all.Hidden, all.Last,
                [.. area.Fields.Select(field => area.ShareOf(field.Cells, raster, rules) is var share ? new FieldView(field.Name, Places(field.Ring), share.Seen, share.Ticked, share.Faint, share.Hidden, share.Last, share.IsNearlyAll && !open.Contains(field.Name), share.IsDone, NoteOf(field.Cells)) : null!)],
                [.. gaps.Take(MostGaps).Select(gap => new GapView(Pair(gap.Place), gap.Size, gap.Fields, [.. gap.Rings.Select(ring => Places(Outline.Simple(ring, 4)))]))], gaps.Count, rest, coverNote);
        }
        var picture = origin is null ? null : Picture.Of(raster, rules, area);
        var seen = raster.Cells().Count(cell => Raster.LevelOf(cell.Cell, rules) == Level.Seen) * Raster.Size * Raster.Size;
        return last = new(key, raster.Version, Clock.Steady + 3 * (Clock.Steady - began), view, picture, seen);
    }

    public SearchView? View()
    {
        lock (gate)
        {
            if (current is not { } search) return null;
            var now = Calculate();
            var picture = now.Picture;
            return new(search.Id, search.Version, search.Input, clock.Now, search.EndedAt, now.Area, picture is null ? null : new($"{now.Key}-{now.Raster}", [.. Pair(picture.Low), .. Pair(picture.High)]),
                [.. drones.Values.Select(View).OrderByDescending(drone => drone.Age is < 60).ThenBy(drone => drone.Name)], now.Seen, problem ?? hint, isLoading);
        }
    }

    private DroneView View(Tracked tracked)
    {
        // What was flown before the beginning only tells where it has started
        var (sample, drone) = (tracked.Last?.Time >= current!.Input.Since ? tracked.Last : null, tracked.Drone);
        var age = sample is null ? null : (double?)Math.Max(0, clock.Now - sample.Time);
        var isOut = current.Input.Without.Contains(drone.Id);
        var isFresh = age is < 15 && current.EndedAt is null;
        var advice = isOut ? new(false, "gehört nicht zu dieser Suche")
            : sample is null ? new(false, "seit Beginn der Suche nicht geflogen")
            : sample.Payload is null && tracked.Camera is null ? new(false, "UAV-BOS kennt die Blickrichtung dieser Drohne nicht: zählt nicht")
            : tracked.Camera is not { } camera ? new Advice(false, $"Kamera {sample.Payload} ist nicht hinterlegt: zählt nicht")
            : !isFresh ? new(false, "keine neuen Werte")
            : tracked.Flight?.IsDoubtful == true ? new(false, "Höhe über dem Boden unklar, der Laser misst etwas anderes: zählt nicht")
            : tracked.Flight is { IsStartUnknown: true, Now.Height: < 3 } ? new(false, "Höhe des Startplatzes unbekannt: kurz den Laser einschalten, sonst zählt sie nicht")
            : tracked.Flight?.Now is var (look, height) && look.Time >= sample.Time ? tracked.Heading is null && look.Pitch > Steep
                ? new(false, camera.Pan == Pan.Follows ? "Kamera ist zur Seite gedreht, Richtung unbekannt: Laser einschalten oder Kamera geradeaus" : "Blickrichtung unbekannt: Laser einschalten oder senkrecht nach unten schauen")
                : Advice.Of(camera, look, height, sample.Speed ?? 0, current.Input.Watching, Sun.IsDark(look.Time, origin!.Value), Rules)
            : sample.Height < 3 ? new(false, "am Boden") : new(false, "Werte unvollständig: zählt gerade nicht");
        if (isFresh && !isOut && tracked.Flight is { Now.Height: >= 3, IsStartUnknown: true }) advice = advice with { Text = $"{advice.Text}. Höhe des Startplatzes unbekannt: in den Hügeln kurz den Laser einschalten" };
        if (tracked.Camera is { IsTried: false } untried && !isOut) advice = advice with { Text = $"{advice.Text} ({untried.Name} noch nicht erprobt)" };
        return new(drone.Id, drone.Name, drone.Model, sample?.Place is { } place ? [Math.Round(place.Latitude, 6), Math.Round(place.Longitude, 6)] : null, tracked.Heading ?? sample?.Heading, sample?.Height,
            isFresh && !isOut && tracked.Flight is not null ? [.. tracked.Flight.Outlines().Select(ring => Places(ring))] : [], !isOut && tracked.Flight is not null, advice.IsGood, advice.Text, age, isOut);
    }

    public byte[]? Png()
    {
        lock (gate) return current is null ? null : Calculate().Picture?.Png;
    }

    /// <summary>"Has anybody looked here, and when?"</summary>
    public SpotView At(GeoPoint place)
    {
        lock (gate)
        {
            if (current is null || origin is null) throw new InputException("Es läuft keine Suche.");
            var at = Raster.CellAt(place.From(origin.Value));
            var cell = raster.At(at.X, at.Y);
            var level = Raster.LevelOf(cell, Rules);
            var chance = Rules.Chance(cell.Good);
            double? then = cell.Last > 0 ? raster.Since + cell.Last : null;
            var directions = System.Numerics.BitOperations.PopCount(cell.Directions);
            var foot = ticks.Where(tick => tick.Cells.Contains(at)).ToList();
            var byHand = foot.Count == 0 ? "" : $" Zu Fuß abgesucht{(foot.LastOrDefault(tick => tick.Note != "") is { } tick ? $": {tick.Note}" : "")}.";
            var text = level switch
            {
                Level.None => "Hier hat keine Kamera hingesehen.",
                Level.Faint when cell.Good <= 0 => "Nur im Bild: zu weit weg, zu flach oder nicht sicher am Bildschirm.",
                Level.Faint => "Nur schwach gesehen: zu kurz, zu flach oder zu weit weg.",
                _ => "Gut gesehen."
            };
            if (area?.Hidden.Contains(at) == true || area?.HiddenBeside.Contains(at) == true) return new("hidden", 0, cell.Any, cell.Passes, directions, then, "Hier stehen Bäume, Büsche oder ein Gebäude. Von oben ist das nicht zu beurteilen, auch wenn eine Kamera hingesehen hat." + byHand);
            if (level == Level.Seen) text = directions switch { 0 => "Gut gesehen, von oben.", 1 => "Gut gesehen, aus einer Richtung.", _ => $"Gut gesehen, aus {directions} Richtungen." };
            text += byHand;
            return new(level.ToString().ToLowerInvariant(), chance, cell.Any, cell.Passes, directions, then, text);
        }
    }

    /// <summary>Polygons for other maps: the fields and what was seen.</summary>
    /// <param name="smallest">Smaller ones are left out, square metres.</param>
    /// <returns>Left: seen, but in none of these polygons, square metres.</returns>
    public (long Id, bool IsRunning, IReadOnlyList<FieldView> Fields, IReadOnlyList<IReadOnlyList<GeoPoint>> Seen, IReadOnlyList<IReadOnlyList<GeoPoint>> Hidden, double Left)? Shapes(int most, double smallest)
    {
        // Squares of 10 m, seen if at least three of the four small ones are
        const int more = 2;
        long id;
        bool isRunning;
        GeoPoint from;
        AreaView? view;
        Dictionary<(int, int), int> counts = [], hidden = [];
        lock (gate)
        {
            if (current is null || origin is not { } place) return null;
            (id, isRunning, from, view) = (current.Id, current.EndedAt is null, place, Calculate().Area);
            foreach (var (x, y, cell) in raster.Cells())
                // Never green over trees and houses. Where nothing is known about them, only without an area or as long as there are no heights at all
                if (Raster.LevelOf(cell, Rules) == Level.Seen && (area is null || !area.Hidden.Contains((x, y)) && !area.HiddenBeside.Contains((x, y)) && (relief is not { IsEmpty: false } || area.Holds((x, y)) || relief.Knows(x, y)))) counts[(x >> 1, y >> 1)] = counts.GetValueOrDefault((x >> 1, y >> 1)) + 1;
            foreach (var (x, y) in area?.Hidden ?? new HashSet<(int, int)>()) hidden[(x >> 1, y >> 1)] = hidden.GetValueOrDefault((x >> 1, y >> 1)) + 1;
        }
        List<IReadOnlyList<Vec>> Rings(Dictionary<(int, int), int> squares) => [.. Outline.WithoutHoles(squares.Where(entry => entry.Value >= 3).Select(entry => entry.Key).ToHashSet(), Raster.Size * more, Area.SmallestGap).Take(most).Where(ring => Outline.Size(ring) >= smallest)];
        // Fewer points, as long as no two sides cross
        IReadOnlyList<IReadOnlyList<GeoPoint>> Places(List<IReadOnlyList<Vec>> rings) =>
            [.. rings.Select(ring => Outline.Simple(ring, 6) is var simple && !Outline.IsCrossed(simple) ? simple : ring).Select(ring => (IReadOnlyList<GeoPoint>)[.. ring.Select(from.Move)])];
        var seen = Rings(counts);
        return (id, isRunning, view?.Fields ?? [], Places(seen), Places(Rings(hidden)), Math.Max(0, counts.Values.Sum() * Raster.Size * Raster.Size - seen.Sum(Outline.Size)));
    }
}
