using SeenMap.Core;

namespace SeenMap.Server;

/// <summary>
/// Loads what the drones have sent since the beginning of the search, and then goes on with it. Every question asks for all
/// samples since the last one, so nothing is missing after a pause of the connection. UAV-BOS allows about 60 questions in a
/// minute for everything.
/// </summary>
public sealed class Watcher(SearchService search, IUavBos uavBos, Clock clock, IConfiguration configuration, ILogger<Watcher> log) : BackgroundService
{
    private readonly double every = configuration.GetValue("AskEvery", 4.0); // seconds
    private const double ListEvery = 300;
    private const int MostInAMinute = 30;
    private const double Page = 24 * 3600; // seconds in one question

    /// <param name="From">Everything from here ...</param>
    /// <param name="To">... to here is loaded.</param>
    private sealed record Covered(double From, double To);

    private readonly Dictionary<string, Covered> covered = [];
    private readonly Dictionary<string, double> next = []; // steady clock
    private readonly Dictionary<string, double> lastSample = [];
    private readonly Queue<double> asked = []; // steady clock
    private readonly Dictionary<string, (string Name, int Status)> failing = []; // drones without an answer
    private const double Failing = 15; // seconds until such a one is asked again
    private IReadOnlyList<Drone> list = [];
    private double listAt = double.NegativeInfinity, pause;
    private string? trouble; // with the whole connection
    private long id;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                if (!uavBos.IsConfigured)
                {
                    search.Know([], "UAV-BOS ist noch nicht eingetragen. Das geht unter „Einstellungen“.");
                    continue;
                }
                // The clock is compared before anybody starts a search with "now", and the drones are known then
                if (!clock.IsObserved && pause <= Clock.Steady)
                    try
                    {
                        (listAt, list) = (Clock.Steady, await uavBos.Drones(stop));
                        if (!clock.IsObserved) clock.Observe(Clock.Date(clock.Now), TimeSpan.Zero); // it did not tell its time
                    }
                    catch (ServiceException error)
                    {
                        log.LogWarning("Drohnen: {Message}", error.Message);
                        pause = Clock.Steady + 5;
                        search.Know(list, trouble = error.Status switch { 401 => "UAV-BOS lehnt den Key ab.", 403 => "Dem Key fehlt das Recht devices:read.", _ => $"{error.Message}. Was seitdem geflogen wurde, fehlt noch auf der Karte und wird nachgeladen." });
                    }
                search.Settle();
                if (search.Wanted is not var (wanted, since, until, without) || pause > Clock.Steady) continue;
                try
                {
                    var isComplete = await Ask(wanted, since, until, without, stop);
                    // Without a question in this round what was told before still holds
                    var asking = list.Count(drone => !without.Contains(drone.Id));
                    var fault = trouble ?? (failing.Count == 0 ? null
                        : failing.Count >= asking && failing.Values.All(drone => drone.Status == 403) ? "Dem Key fehlt das Recht telemetry:read."
                        : $"{string.Join(", ", failing.Values.Select(drone => drone.Name).Order())}: UAV-BOS schickt gerade keine Werte. Was diese Drohne{(failing.Count > 1 ? "n sehen, fehlt" : " sieht, fehlt")} auf der Karte.");
                    var isLoading = fault is null && until is not null && !isComplete;
                    search.Know(list, isLoading ? "Die letzten Werte der beendeten Suche werden noch geladen." : fault, isLoading);
                }
                catch (ServiceException error)
                {
                    log.LogWarning("Drohnen: {Message}", error.Message);
                    pause = Clock.Steady + (error.Status == 429 ? Math.Max(20, error.Wait) : 5);
                    search.Know(list, trouble = error.Status switch
                    {
                        401 => "UAV-BOS lehnt den Key ab.", 403 => "Dem Key fehlt das Recht devices:read.", 429 => "UAV-BOS nimmt gerade keine weiteren Anfragen an.",
                        _ => $"{error.Message}. {(until is null ? "Was seitdem geflogen wurde, fehlt noch auf der Karte und wird nachgeladen." : "Die letzten Werte der beendeten Suche fehlen noch auf der Karte und werden nachgeladen.")}"
                    });
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    log.LogError(error, "Drohnen");
                    pause = Clock.Steady + 10;
                    search.Know(list, "Die Antwort von UAV-BOS ist nicht lesbar.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The program ends
        }
    }

    /// <returns>Everything up to the end of the search is there.</returns>
    private async Task<bool> Ask(long wanted, double since, double? until, IReadOnlyList<string> without, CancellationToken stop)
    {
        if (wanted != id)
        {
            (id, trouble) = (wanted, null);
            covered.Clear();
            next.Clear();
            lastSample.Clear();
            failing.Clear();
        }
        // After the end what was still on its way gets a minute
        bool IsDone(Drone drone) => until is { } end && covered.TryGetValue(drone.Id, out var known) && known.From <= since + 1 && known.To >= end;
        if (until is not null && list.Count > 0 && list.Where(drone => !without.Contains(drone.Id)).All(IsDone)) return true;
        if (Clock.Steady - listAt > (list.Count == 0 ? 20 : ListEvery))
        {
            listAt = Clock.Steady;
            list = await uavBos.Drones(stop);
            search.Know(list, null);
        }
        bool Flies(string device) => lastSample.TryGetValue(device, out var time) && clock.Now - time < 300;
        // One that does not fly is only asked now and then
        var idle = Math.Max(15, 3 * list.Count);
        var wait = Math.Max(every, list.Count(drone => Flies(drone.Id)) * 60.0 / MostInAMinute);
        var limit = until ?? double.PositiveInfinity;
        // Who has waited longest comes first, so that everybody has a turn when there are many
        foreach (var drone in list.Where(drone => !without.Contains(drone.Id) && !IsDone(drone)).OrderBy(drone => next.GetValueOrDefault(drone.Id)).ToList())
        {
            if (search.Wanted is not { } still || still.Id != wanted || still.Since != since) return false;
            while (asked.TryPeek(out var time) && time < Clock.Steady - 60) asked.Dequeue();
            if (asked.Count >= MostInAMinute) return false;
            var known = covered.GetValueOrDefault(drone.Id);
            // The beginning was set earlier: what lies before is loaded, too
            var isEarlier = known is not null && since < known.From - 1;
            if (!isEarlier && next.GetValueOrDefault(drone.Id) > Clock.Steady) continue;
            // Earlier ones page by page backwards, new ones forwards
            var to = isEarlier ? known!.From : Math.Min(Math.Min(clock.Now, limit), (known?.To ?? since) + Page);
            var from = isEarlier ? Math.Max(since, to - Page) : Math.Min(to, known?.To ?? since);
            asked.Enqueue(Clock.Steady);
            IReadOnlyList<Sample> samples;
            try
            {
                samples = await uavBos.History(drone.Id, from, to, stop);
                failing.Remove(drone.Id);
                trouble = null;
            }
            catch (ServiceException error)
            {
                // The others have their turn first
                var isAll = error.Status is 0 or 401 or 429;
                next[drone.Id] = Clock.Steady + (isAll ? 0 : Failing);
                if (isAll) throw;
                trouble = null;
                log.LogWarning("{Drone}: {Message}", drone.Name, error.Message);
                failing[drone.Id] = (drone.Name, error.Status);
                continue;
            }
            // Changed in the meantime: then it is asked again
            if (!search.Take(wanted, since, drone.Id, samples)) return false;
            if (samples.Count > 0) lastSample[drone.Id] = Math.Max(lastSample.GetValueOrDefault(drone.Id), samples[^1].Time);
            // The last minute only up to the newest sample, not up to now: some can still be on their way
            var end = to < clock.Now - 60 ? to : samples.Count > 0 ? samples[^1].Time : Math.Max(from, to - 60);
            covered[drone.Id] = isEarlier ? new(from, known!.To) : new(known?.From ?? since, Math.Max(end, known?.To ?? 0));
            var isBehind = to < clock.Now - 60 && to < limit;
            next[drone.Id] = isBehind || isEarlier ? Clock.Steady : Clock.Steady + (Flies(drone.Id) ? wait : idle);
        }
        return until is not null && list.Where(drone => !without.Contains(drone.Id)).All(IsDone);
    }
}
