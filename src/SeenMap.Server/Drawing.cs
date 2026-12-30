using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SeenMap.Core;

namespace SeenMap.Server;

/// <param name="Mission">Empty: nothing is chosen.</param>
/// <param name="Failed">Somebody has to know it.</param>
/// <param name="Left">What could not be removed from UAV-BOS, until somebody has read it.</param>
public sealed record DrawingView(string Mission, string Name, bool Fields, bool Seen, string Text, bool Failed, string? Left);

/// <summary>
/// Carries fields and seen areas into a mission of UAV-BOS, on a layer of their own. Only after a click. Every part is one
/// element that is changed again and again, and its mark stands in the description: after a lost answer it is found by it and
/// never stays twice. What stands there remains true when the connection is gone: seen is seen.
/// </summary>
public sealed partial class Drawer(SearchService search, IUavBos uavBos, Database database, Clock clock, IConfiguration configuration, ILogger<Drawer> log) : BackgroundService
{
    private readonly double every = configuration.GetValue("DrawEvery", 10.0); // seconds between two rounds
    private readonly double retry = configuration.GetValue("DrawAgain", 20.0);
    /// <summary>UAV-BOS allows about 60 requests in a minute for everything, the drones take up to 30 of them.</summary>
    private readonly int budget = configuration.GetValue("DrawBudget", 28);
    private const int MostInARound = 4;
    private const int MostAreas = 40;
    private const double SmallestArea = 400; // square metres
    /// <summary>What UAV-BOS has answered to but not drawn after so many tries counts as refused.</summary>
    private const int Tries = 3;
    /// <summary>A refused part is tried again after so many times <see cref="retry"/>, sooner if it looks different by then.</summary>
    private const int Later = 30, Sooner = 3;
    private const string LayerName = "Abgesucht";
    public const string Done = "#0a7d58", Open = "#de540a", Hidden = "#28303a";

    private sealed record Choice(long Search, string Mission, string Name, bool Fields, bool Seen);
    /// <param name="Element">Null: drawn perhaps, but no answer has come.</param>
    /// <param name="Look">What was sent last, empty if nobody knows how it looks there.</param>
    private sealed record Part(string Name, string? Element, string Look);

    private readonly Lock gate = new();
    private readonly SemaphoreSlim signal = new(0);
    private int revision;
    private double notBefore, importedAt = double.NegativeInfinity; // steady clock
    private readonly List<double> checks = []; // steady clock: look for a drawing that appears late
    private bool mustLook = true; // whether something is there that nobody has noted, after a click and after the start
    private readonly Queue<double> spent = []; // steady clock: requests of the last minute
    private HashSet<string>? sentLast; // parts of the only import without an answer: once all of them are found, nothing of it can appear any more
    private int refusedInARow; // single parts, without one that was taken
    private readonly Dictionary<string, int> tries = [];
    private readonly Dictionary<string, double> sentAt = [], removedAt = []; // steady clock: last try for a part, for an element that has to go
    private readonly Dictionary<string, int> unchanged = []; // parts whose change was refused, so often
    private readonly HashSet<string> broken = []; // parts whose last change ended with a fault of UAV-BOS, they come last
    private readonly Dictionary<string, (string Look, double At)> refusals = []; // parts that UAV-BOS does not take, and when, steady clock
    private readonly Dictionary<(long Search, string Mission), double> removeAt = [], lookAt = []; // steady clock: next try for the parts of another choice, next look for some that can still appear
    private readonly HashSet<string> abandoned = []; // elements that could not be removed
    private int most = int.MaxValue; // parts in one import, fewer after a refused one
    private MapLayer? layer;
    private string layerOf = "";
    private string? problem;
    private int left, refused; // parts: not up to date yet, not taken
    private bool isNothing; // not a single part stands there
    private double? updated;
    private double tooSmall; // square metres that were seen but are not drawn
    private bool isOldLeft; // something of another choice could not be removed yet

    private Choice? Chosen => Json.Read<Choice>(database.First("SELECT value FROM setting WHERE name = 'drawing'", row => row.GetString(0)));
    private long Noted => database.First("SELECT COUNT(*) FROM drawn", row => row.GetInt64(0));

    public DrawingView? View
    {
        get
        {
            var (choice, abandoned) = (Chosen, Left);
            DrawingView? Tell(string text, bool isFault) => new(choice?.Mission ?? "", choice?.Name ?? "", choice?.Fields == true, choice?.Seen == true, text, isFault, abandoned);
            if (choice is null) return Noted > 0 ? Tell(problem is null ? "Die Karte wird gerade aus UAV-BOS entfernt." : $"{problem} Ein Teil der Karte steht noch dort.", problem is not null) : abandoned is null ? null : Tell("", false);
            if (problem is not null) return Tell($"{problem}{(updated is { } then && !isNothing ? $" Dort steht der Stand von {Clock.TimeOfDay(then)} Uhr." : "")}", true);
            if (updated is not { } time) return Tell("Wird übertragen…", false);
            if (isNothing && left > 0 && refused == 0) return Tell("Wird übertragen…", false);
            var text = isNothing ? left > 0 ? $"Noch nichts übertragen, {Parts(left)} folgen noch." : "Nichts übertragen." : $"Übertragen, Stand {Clock.TimeOfDay(time)} Uhr.{(left > 0 ? $" {Parts(left)} folgen noch." : "")}";
            if (refused > 0) text += $" {Parts(refused)} hat UAV-BOS nicht angenommen, sie fehlen dort.";
            if (tooSmall >= 1000) text += $" Kleine gesehene Stücke fehlen dort, zusammen {(tooSmall < 1e4 ? $"{Math.Round(tooSmall / 100) * 100:F0} m²" : $"{(tooSmall / 1e4).ToString("F1", German)} ha")}.";
            if (isOldLeft) text += " In der vorigen Mission steht noch ein Teil der alten Karte.";
            return Tell(text, refused > 0 || isOldLeft);
        }
    }

    /// <summary>Kept until somebody has read it, also when another mission is chosen or the program starts again.</summary>
    private string? Left => database.Query("SELECT value FROM setting WHERE name LIKE 'left %' ORDER BY value", row => row.GetString(0)) is { Count: > 0 } missions
        ? $"In {string.Join(" und in ", missions)} steht vielleicht noch ein Teil der alten Karte. Sieh in UAV-BOS nach und lösche ihn dort von Hand (Ebene „{LayerName}“)." : null;
    public void Understood() => database.Execute("DELETE FROM setting WHERE name LIKE 'left %'");
    /// <summary>Told once for every element.</summary>
    private void Abandon(int began, string mission, string element)
    {
        if (abandoned.Add(element)) Write(began, () => database.Execute("INSERT OR REPLACE INTO setting (name, value) VALUES (@0, @1)", $"left {mission}", NameOf(mission)));
    }
    private string NameOf(string mission) => database.First("SELECT value FROM setting WHERE name = @0", row => row.GetString(0), $"mission {mission}") ?? "einer Mission";

    private static readonly System.Globalization.NumberFormatInfo German = new() { NumberDecimalSeparator = "," };
    private static string Parts(int count) => count == 1 ? "1 Teil" : $"{count} Teile";

    public async Task Start(string mission, bool fields, bool seen, CancellationToken stop)
    {
        if (!fields && !seen) throw new InputException("Wähle, was übertragen wird.");
        if (search.Current is not { } running) throw new InputException("Es läuft keine Suche.");
        var name = (await uavBos.Missions(stop)).FirstOrDefault(item => item.Id == mission)?.Name ?? throw new InputException("Diese Mission läuft nicht mehr.");
        Click(() =>
        {
            // An import that can still appear there has to go, too
            if (Chosen is { } old && (old.Search, old.Mission) != (running, mission) && LateOf(old.Search, old.Mission) is not null) LookLater(old);
            database.Execute("INSERT OR REPLACE INTO setting (name, value) VALUES (@0, @1)", $"mission {mission}", name);
            database.Execute("INSERT OR REPLACE INTO setting (name, value) VALUES ('drawing', @0)", Json.Write(new Choice(running, mission, name, fields, seen)));
        });
    }

    /// <param name="remove">False: what stands in UAV-BOS stays there as the result.</param>
    public void Stop(bool remove) => Click(() =>
    {
        // Only this one stays: what has to go from another mission still has to go
        if (Chosen is { } choice)
            // To remove: also what was left there before and is not noted
            if (remove) LookLater(choice);
            else database.Execute("DELETE FROM drawn WHERE search = @0 AND mission = @1", choice.Search, choice.Mission);
        database.Execute("DELETE FROM setting WHERE name = 'drawing'");
    });

    /// <summary>"?" is no part but only makes the program look for what stands there without being noted.</summary>
    private void LookLater(Choice choice) => database.Execute("INSERT OR REPLACE INTO drawn (search, mission, part, element, look, sent) VALUES (@0, @1, '?', NULL, '', @2)", choice.Search, choice.Mission, LateOf(choice.Search, choice.Mission));

    /// <summary>What runs right now is given up, and the next round begins at once.</summary>
    private void Click(Action change)
    {
        lock (gate)
        {
            revision++;
            change();
            (problem, updated, left, refused, notBefore) = (null, null, 0, 0, 0);
            isOldLeft = false;
            tries.Clear();
            unchanged.Clear();
            broken.Clear();
            refusals.Clear();
            removeAt.Clear();
            lookAt.Clear();
            removedAt.Clear();
            (most, refusedInARow, mustLook, sentLast) = (int.MaxValue, 0, true, null);
        }
        signal.Release();
    }

    /// <summary>Writes only as long as nobody has clicked since.</summary>
    private bool Write(int began, Action change)
    {
        lock (gate)
        {
            if (revision != began) return false;
            change();
            return true;
        }
    }

    /// <summary>One request, or some. False: too many in the last minute, the next round goes on.</summary>
    private bool Spend(int requests = 1)
    {
        while (spent.TryPeek(out var time) && time < Clock.Steady - 60) spent.Dequeue();
        if (spent.Count + requests > budget) return false;
        for (var i = 0; i < requests; i++) spent.Enqueue(Clock.Steady);
        return true;
    }

    /// <summary>When an import into this mission stayed without an answer the last time: until some minutes later all of it can still appear, whatever was drawn since.</summary>
    private double? LateOf(long id, string mission) => Json.Read<double?>(database.First("SELECT value FROM setting WHERE name = @0", row => row.GetString(0), $"late {id} {mission}"));
    private bool IsLate(long id, string mission) => LateOf(id, mission) is { } then && Math.Abs(clock.Now - then) < 15 * retry;
    private void CheckLater() => checks.AddRange([Clock.Steady + retry, Clock.Steady + 3 * retry, Clock.Steady + 15 * retry]);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (Chosen is { } last && IsLate(last.Search, last.Mission)) CheckLater();
        try
        {
            while (true)
            {
                int began;
                lock (gate) began = revision;
                try
                {
                    if (notBefore <= Clock.Steady && await Round(began, stop)) Write(began, () => problem = null);
                }
                catch (ServiceException error)
                {
                    log.LogWarning("Karte in UAV-BOS: {Message}", error.Message);
                    Write(began, () =>
                    {
                        notBefore = Clock.Steady + Math.Max(retry, error.Wait);
                        problem = error.Status switch
                        {
                            401 => "UAV-BOS lehnt den Key ab.",
                            403 => "Dem Key fehlt das Recht map_elements:write, oder die Mission gehört einer anderen Einheit.",
                            404 => "Diese Mission gibt es nicht mehr.",
                            400 or 422 => "UAV-BOS nimmt die Karte nicht an.",
                            429 => "UAV-BOS nimmt gerade keine weiteren Anfragen an.",
                            _ => "UAV-BOS antwortet nicht."
                        };
                    });
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    log.LogError(error, "Karte in UAV-BOS");
                    Write(began, () => (problem, notBefore) = ("Das Übertragen ist fehlgeschlagen, Einzelheiten stehen im Protokoll.", Clock.Steady + retry));
                }
                await signal.WaitAsync(TimeSpan.FromSeconds(every), stop);
            }
        }
        catch (OperationCanceledException)
        {
            // The program ends. What stands in UAV-BOS remains true
        }
    }

    private List<Part> Drawn(Choice choice) => database.Query("SELECT part, element, look FROM drawn WHERE search = @0 AND mission = @1", row => new Part(row.GetString(0), row.Text(1), row.GetString(2)), choice.Search, choice.Mission);

    /// <summary>Two computers can draw into the same mission, so the number of the search alone would not do.</summary>
    private string Token(long id)
    {
        database.Execute("INSERT OR IGNORE INTO setting (name, value) VALUES ('installation', @0)", Guid.NewGuid().ToString("N"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{database.First("SELECT value FROM setting WHERE name = 'installation'", row => row.GetString(0))} {id}")))[..8];
    }
    private string Mark(long id, string part) => $"[AK-{Token(id)}-{part}]";
    [GeneratedRegex(@"\[AK-\w+-(\w+)\]")]
    private static partial Regex Marked();

    private static string LookOf(Shape? shape) => shape is null ? "hidden" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Json.Write(shape))))[..16];

    /// <summary>
    /// Before every request that touches an element: an answer can be lost, somebody can click, the power can go. Then nobody
    /// knows how it looks there, and it is sent again.
    /// </summary>
    private bool Unsure(int began, long id, string mission, string part) => Write(began, () => database.Execute("UPDATE drawn SET look = '' WHERE search = @0 AND mission = @1 AND part = @2", id, mission, part));

    /// <returns>False: somebody has clicked in between, or there is nothing to say.</returns>
    private async Task<bool> Round(int began, CancellationToken stop)
    {
        bool IsObsolete() { lock (gate) return revision != began; }
        var choice = Chosen;
        // Another search has begun: the result of the old one stays there
        if (choice is not null && search.Current is { } now && now != choice.Search)
        {
            Write(began, () => Stop(false));
            return false;
        }
        await RemoveOthers(choice, began, stop);
        if (IsObsolete()) return false;
        if (choice is null) return true;
        if (search.Shapes(MostAreas, SmallestArea) is not var (searchId, _, fields, seen, hidden, small) || searchId != choice.Search) return true;

        var wanted = Wanted(choice, fields, seen, hidden);
        var missing = Missing(choice, wanted);
        if (missing.Count > 0 || mustLook || checks.Any(time => time <= Clock.Steady))
        {
            var asked = Clock.Steady;
            // Noted before the request: without an answer they can have been drawn all the same
            if (!Write(began, () =>
                {
                    foreach (var name in missing.Keys) database.Execute("INSERT OR IGNORE INTO drawn (search, mission, part, element, look) VALUES (@0, @1, @2, NULL, '')", choice.Search, choice.Mission, name);
                })) return false;
            if (!await Adopt(choice, began, stop)) return false;
            checks.RemoveAll(time => time <= asked); // only now: without an answer it has to be asked again
            missing = Missing(choice, wanted);
        }
        // An import without an answer can still appear, so another one has to wait
        if (missing.Count > 0 && importedAt <= Clock.Steady - retry && !await Create(choice, missing.OrderBy(entry => tries.GetValueOrDefault(entry.Key)).Take(most).ToDictionary(), missing, began, stop)) return false;

        // Changes: first what is not true any more, then the fields, then what has waited longest
        var changed = Drawn(choice).Where(part => part.Element is not null && LookOf(wanted.GetValueOrDefault(part.Name)) != part.Look)
            .OrderBy(part => broken.Contains(part.Name) ? 3 : wanted.GetValueOrDefault(part.Name) is null ? 0 : part.Name.StartsWith('S') ? 2 : 1).ThenBy(part => sentAt.GetValueOrDefault(part.Name)).ToList();
        ServiceException? fault = null;
        foreach (var part in changed.Take(MostInARound))
        {
            var shape = wanted.GetValueOrDefault(part.Name);
            if (IsObsolete()) return false;
            // A field that does not exist any more goes, a seen area that is not needed is only hidden
            var isThere = shape is not null || part.Name.StartsWith('S');
            sentAt[part.Name] = Clock.Steady;
            if (!Spend(2) || !Unsure(began, choice.Search, choice.Mission, part.Name)) return false;
            try
            {
                if (isThere) isThere = await uavBos.Change(choice.Mission, part.Element!, shape, stop);
                else await uavBos.Remove(choice.Mission, part.Element!, stop);
            }
            catch (ServiceException error) when (error.Status >= 500)
            {
                // One bad part must not hold up the others
                broken.Add(part.Name);
                fault ??= error;
                continue;
            }
            catch (ServiceException error) when (error.Status is 400 or 422 && isThere)
            {
                // It must not go on telling something old: away with it, and it is drawn anew
                log.LogWarning("Karte in UAV-BOS, {Part}: {Message}", part.Name, error.Message);
                unchanged[part.Name] = unchanged.GetValueOrDefault(part.Name) + 1;
                await uavBos.Remove(choice.Mission, part.Element!, stop);
                isThere = false;
            }
            broken.Remove(part.Name);
            // Deleted by hand: it comes back in the next round. A look tells whether it is really gone
            if (!Write(began, () =>
                {
                    mustLook |= !isThere;
                    if (isThere) database.Execute("UPDATE drawn SET look = @0 WHERE search = @1 AND mission = @2 AND part = @3", LookOf(shape), choice.Search, choice.Mission, part.Name);
                    else database.Execute("DELETE FROM drawn WHERE search = @0 AND mission = @1 AND part = @2", choice.Search, choice.Mission, part.Name);
                })) return false;
        }
        if (fault is not null) throw fault;
        return Write(began, () =>
        {
            var there = Drawn(choice).Where(part => part.Element is not null).Select(part => part.Name).ToHashSet();
            var (open, all) = (Missing(choice, wanted), wanted.Where(entry => entry.Value is not null).Select(entry => entry.Key).ToList());
            (left, updated, tooSmall) = (Math.Max(0, changed.Count - MostInARound) + open.Count, clock.Now, choice.Seen ? small : 0);
            (refused, isNothing) = (all.Count(name => !there.Contains(name) && !open.ContainsKey(name)), all.Count > 0 && !all.Any(there.Contains));
        });
    }

    /// <summary>What belongs to another choice goes, if it was not left there on purpose. It must not hold up the present one.</summary>
    private async Task RemoveOthers(Choice? choice, int began, CancellationToken stop)
    {
        var rows = database.Query("SELECT search, mission, part, element, sent FROM drawn", row => new Old(row.GetInt64(0), row.GetString(1), row.GetString(2), row.Text(3), row.Number(4)))
            .Where(row => choice is null || row.Search != choice.Search || row.Mission != choice.Mission).ToList();
        void Delete(Old row) => database.Execute("DELETE FROM drawn WHERE search = @0 AND mission = @1 AND part = @2", row.Search, row.Mission, row.Part);
        ServiceException? fault = null;

        /// <returns>False: it is still there, and one after the other has its turn.</returns>
        async Task<bool> Remove(string mission, string element)
        {
            removedAt[element] = Clock.Steady;
            try
            {
                await uavBos.Remove(mission, element, stop);
                return true;
            }
            catch (ServiceException error) when (error.Status is >= 400 and < 500 and not 401 and not 429)
            {
                // The mission is closed, for example
                log.LogWarning("Karte in UAV-BOS, ein Teil bleibt stehen: {Message}", error.Message);
                Abandon(began, mission, element);
                return true;
            }
            catch (ServiceException error) when (error.Status >= 500)
            {
                fault ??= error;
                return false;
            }
        }

        try
        {
            // Parts without an element: one question for all of them, what is found goes by its mark. Also if nothing was sent, the same search can have been left there before
            foreach (var group in rows.Where(row => row.Element is null).GroupBy(row => (row.Search, row.Mission)).Where(group => Math.Max(removeAt.GetValueOrDefault(group.Key), lookAt.GetValueOrDefault(group.Key)) <= Clock.Steady).ToList())
            {
                if (!Spend(3)) return;
                var known = rows.Select(row => row.Element).ToHashSet();
                var isDone = true;
                try
                {
                    var found = (await uavBos.Find(group.Key.Mission, $"[AK-{Token(group.Key.Search)}-", stop)).Select(item => item.Id).Where(id => !known.Contains(id) && !abandoned.Contains(id)).OrderBy(id => removedAt.GetValueOrDefault(id)).ToList();
                    foreach (var id in found.Take(2 * MostInARound)) isDone &= await Remove(group.Key.Mission, id);
                    isDone &= found.Count <= 2 * MostInARound;
                }
                catch (ServiceException error) when (error.Status is >= 400 and < 500 and not 401 and not 429)
                {
                    // Closed or gone: nobody knows whether something stands there
                    Abandon(began, group.Key.Mission, $"look {group.Key.Mission}");
                }
                if (!isDone) continue;
                // It can still appear
                if (group.Any(row => row.Sent is { } sent && Math.Abs(clock.Now - sent) < 15 * retry)) lookAt[group.Key] = Clock.Steady + retry;
                else if (!Write(began, () => { foreach (var row in group) Delete(row); })) return;
            }
            foreach (var row in rows.Where(row => row.Element is not null && removeAt.GetValueOrDefault((row.Search, row.Mission)) <= Clock.Steady).OrderBy(row => removedAt.GetValueOrDefault(row.Element!)).Take(MostInARound))
            {
                if (!Spend() || !Unsure(began, row.Search, row.Mission, row.Part)) return;
                if (await Remove(row.Mission, row.Element!) && !Write(began, () => Delete(row))) return;
            }
        }
        catch (ServiceException error) when (choice is not null && error.Status is not (401 or 429))
        {
            fault = error; // no answer at all: that must not hold up the present map
        }
        if (fault is null)
        {
            if (rows.Count == 0) Write(began, () => isOldLeft = false);
            return;
        }
        if (choice is null) throw fault;
        log.LogWarning("Alte Karte in UAV-BOS: {Message}", fault.Message);
        foreach (var row in rows) removeAt[(row.Search, row.Mission)] = Clock.Steady + retry;
        Write(began, () => isOldLeft = true);
    }
    private sealed record Old(long Search, string Mission, string Part, string? Element, double? Sent);

    private Dictionary<string, Shape> Missing(Choice choice, Dictionary<string, Shape?> wanted)
    {
        var there = Drawn(choice).Where(part => part.Element is not null).Select(part => part.Name).ToHashSet();
        bool IsRefused(string name, Shape shape) => refusals.TryGetValue(name, out var refusal) && Clock.Steady < refusal.At + retry * (refusal.Look == LookOf(shape) ? Later : Sooner);
        return wanted.Where(entry => entry.Value is not null && !there.Contains(entry.Key) && !IsRefused(entry.Key, entry.Value)).ToDictionary(entry => entry.Key, entry => entry.Value!);
    }

    /// <summary>Trees and houses are left in it, that must not look finished.</summary>
    private static bool IsForFeet(FieldView field) => field.Hidden >= 0.05;
    /// <summary>In steps of ten percent, otherwise every field would be sent again and again.</summary>
    public static string Title(FieldView field) => $"{field.Name}: {(field.Done ? "abgesucht"
        : field.Full ? !IsForFeet(field) ? "gesehen" : field.Seen + field.Ticked < 0.1 ? "Bäume und Gebäude, nur zu Fuß" : "gesehen bis auf Bäume und Gebäude, Rest zu Fuß"
        : field.Seen < 0.1 ? "offen" : $"über {Math.Floor(field.Seen * 10 + 0.001) * 10:F0} % gesehen")}";
    public static string ColourOf(FieldView field) => field.Done || field.Full && !IsForFeet(field) ? Done : field.Full ? Hidden : Open;

    /// <summary>All parts as they should look. Null: hidden.</summary>
    private Dictionary<string, Shape?> Wanted(Choice choice, IReadOnlyList<FieldView> fields, IReadOnlyList<IReadOnlyList<GeoPoint>> seen, IReadOnlyList<IReadOnlyList<GeoPoint>> hidden)
    {
        var parts = new Dictionary<string, Shape?>();
        if (choice.Fields)
            foreach (var field in fields)
            {
                var isDone = field.Done || field.Full && !IsForFeet(field);
                var note = field.Note == "" ? "" : $" {field.Note}.";
                parts[$"F{field.Name}"] = new(Title(field), $"{(field.Done ? "Zu Fuß abgesucht, von Hand abgehakt." : "Anteil, den Drohnenkameras gut gesehen haben. Unter Bäumen und in Gebäuden sieht keine Kamera etwas.")}{(!field.Done && IsForFeet(field) ? $" Bäume und Gebäude: etwa {Math.Max(1, Math.Round(field.Hidden * 10)) * 10:F0} % des Felds, dort muss jemand zu Fuß suchen." : "")}{note} {Mark(choice.Search, $"F{field.Name}")}",
                    [.. field.Ring.Select(point => new GeoPoint(point[0], point[1]))], ColourOf(field), isDone ? 0.3 : 0.12, 2, isDone || !field.Full && field.Seen < 0.1 ? "solid" : "diagonal");
            }
        if (choice.Seen)
            for (var i = 0; i < MostAreas; i++)
                parts[$"S{i + 1}"] = i < seen.Count ? new("Von Drohnen gesehen", $"Hier hat eine Drohnenkamera gut hingesehen. Unter Bäumen und in Gebäuden sieht sie nichts. {Mark(choice.Search, $"S{i + 1}")}", seen[i], Done, 0.3, 1) : null;
        // Over the seen areas, so that nobody takes a wood for searched
        if (choice.Seen)
            for (var i = 0; i < MostAreas; i++)
                if (i < hidden.Count) parts[$"H{i + 1}"] = new("Von oben nicht zu beurteilen", $"Hier stehen Bäume, Büsche oder Gebäude. Keine Drohnenkamera sieht, was darunter ist. Höhendaten: LGLN. {Mark(choice.Search, $"H{i + 1}")}", hidden[i], Hidden, 0.35, 1, "grid");
        return parts;
    }

    /// <summary>
    /// Everything that is there with a mark of this search belongs to its part, the rest goes. The marks count, not the order of
    /// an answer: a field with the element of another one would be wrong without anybody seeing it.
    /// </summary>
    private async Task<bool> Adopt(Choice choice, int began, CancellationToken stop)
    {
        if (!Spend()) return false;
        var parts = Drawn(choice).ToDictionary(part => part.Name, part => part.Element);
        var extra = new List<string>();
        foreach (var (id, description) in await uavBos.Find(choice.Mission, $"[AK-{Token(choice.Search)}-", stop))
        {
            var name = Marked().Match(description).Groups[1].Value;
            if (!parts.TryGetValue(name, out var element) || element is not null && element != id) extra.Add(id);
            else if (element is null)
            {
                parts[name] = id;
                if (!Write(began, () => database.Execute("UPDATE drawn SET element = @0, look = '' WHERE search = @1 AND mission = @2 AND part = @3", id, choice.Search, choice.Mission, name))) return false;
            }
        }
        // Looked up again until nothing is left, also when a removal fails
        if (!Write(began, () =>
            {
                mustLook = extra.Count > 0;
                if (sentLast is null || !sentLast.All(name => parts.GetValueOrDefault(name) is not null)) return;
                sentLast = null;
                database.Execute("DELETE FROM setting WHERE name = @0", $"late {choice.Search} {choice.Mission}");
            })) return false;
        foreach (var id in extra.OrderBy(id => removedAt.GetValueOrDefault(id)).Take(MostInARound))
        {
            if (!Spend() || !Write(began, () => { })) return false;
            removedAt[id] = Clock.Steady;
            await uavBos.Remove(choice.Mission, id, stop);
        }
        return true;
    }

    /// <param name="missing">Those that are drawn now.</param>
    /// <param name="all">Everything that is missing.</param>
    private async Task<bool> Create(Choice choice, Dictionary<string, Shape> missing, Dictionary<string, Shape> all, int began, CancellationToken stop)
    {
        if (!Spend(layerOf == choice.Mission && layer is not null ? 2 : 4)) return false; // the import, perhaps once more without a layer, and the layer: to look for it and to make it
        var target = await LayerOf(choice.Mission, stop);
        if (!Write(began, () =>
            {
                foreach (var name in missing.Keys) tries[name] = tries.GetValueOrDefault(name) + 1;
                foreach (var name in missing.Keys) database.Execute("UPDATE drawn SET sent = @0 WHERE search = @1 AND mission = @2 AND part = @3", clock.Now, choice.Search, choice.Mission, name);
            })) return false;
        importedAt = Clock.Steady;
        var isOnlyOne = !IsLate(choice.Search, choice.Mission);
        if (!Write(began, () => sentLast = null)) return false;
        try
        {
            await uavBos.Draw(choice.Mission, [.. missing.Values], target, stop);
        }
        catch (ServiceException error)
        {
            // Without an answer it was perhaps drawn, or appears later
            if (error.Status is 0 or >= 500)
            {
                CheckLater();
                database.Execute("INSERT OR REPLACE INTO setting (name, value) VALUES (@0, @1)", $"late {choice.Search} {choice.Mission}", Json.Write(clock.Now));
                if (isOnlyOne) Write(began, () => sentLast = [.. missing.Keys]);
            }
            // Not the fault of the parts
            if (error.Status is not (400 or 422))
            {
                Write(began, () => { foreach (var name in missing.Keys) tries[name]--; });
                throw;
            }
            // One bad part must not take the others with it: half as many the next time, until it is alone
            log.LogWarning("Karte in UAV-BOS, {Count} Teile: {Message}", missing.Count, error.Message);
            importedAt = double.NegativeInfinity;
            return Write(began, () =>
            {
                most = Math.Max(1, missing.Count / 2);
                foreach (var name in missing.Keys) tries[name]--;
                if (missing.Count > 1)
                {
                    signal.Release();
                    return;
                }
                refusals[missing.Keys.First()] = (LookOf(missing.Values.First()), Clock.Steady);
                // Not one is taken: then it is not the fault of the parts, and nobody has to try them all
                if (++refusedInARow >= Tries && Drawn(choice).All(part => part.Element is null)) foreach (var (name, shape) in all) refusals[name] = (LookOf(shape), Clock.Steady);
            });
        }
        refusedInARow = 0;
        // Answered: whatever is clicked meanwhile, nothing more of it can appear, unless an earlier import stayed without an answer
        if (!IsLate(choice.Search, choice.Mission)) foreach (var name in missing.Keys) database.Execute("UPDATE drawn SET sent = 0 WHERE search = @0 AND mission = @1 AND part = @2", choice.Search, choice.Mission, name);
        if (!await Adopt(choice, began, stop)) return false;
        importedAt = double.NegativeInfinity; // answered: what is missing now was not taken
        return Write(began, () =>
        {
            if (most < int.MaxValue / 2) most *= 2;
            foreach (var part in Drawn(choice).Where(part => part.Element is not null && missing.ContainsKey(part.Name)))
            {
                tries.Remove(part.Name);
                refusals.Remove(part.Name);
                // KML knows no pattern: such a part is changed right away, if UAV-BOS takes that
                if (missing[part.Name] is var shape && (shape.Pattern == "solid" || unchanged.GetValueOrDefault(part.Name) >= Tries)) database.Execute("UPDATE drawn SET look = @0 WHERE search = @1 AND mission = @2 AND part = @3", LookOf(shape), choice.Search, choice.Mission, part.Name);
            }
            foreach (var (name, shape) in missing.Where(entry => tries.GetValueOrDefault(entry.Key) >= Tries))
            {
                refusals[name] = (LookOf(shape), Clock.Steady);
                tries.Remove(name);
            }
        });
    }

    /// <returns>Null: it goes without.</returns>
    private async Task<MapLayer?> LayerOf(string mission, CancellationToken stop)
    {
        if (layerOf == mission && layer is not null) return layer;
        try
        {
            (layer, layerOf) = (await uavBos.Layer(mission, LayerName, "Was die Kameras der Drohnen gesehen haben und was noch offen ist. Aus der Abgesucht-Karte.", stop), mission);
            return layer;
        }
        catch (ServiceException error) when (error.Status is not (401 or 403 or 429))
        {
            log.LogWarning("Ebene in UAV-BOS: {Message}", error.Message);
            return null;
        }
    }
}
