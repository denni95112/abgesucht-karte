using SeenMap.Core;

namespace SeenMap.Server;

/// <param name="IsDemo">Made-up drones, nothing is kept or sent.</param>
public sealed record Mode(bool IsDemo);

/// <summary>Two made-up drones that search fields near Emden. One flies lines, the other one looks around too flat and too fast.</summary>
public sealed class Demo(Clock clock) : IUavBos
{
    private readonly double begin = clock.Now - 14 * 60;
    public bool IsConfigured => true;
    private static readonly GeoPoint Home = new(53.4040, 7.2620);
    private const string Mission = "11111111-1111-4111-8111-111111111111";

    /// <summary>Search area of the demo, for the button "Beispiel nehmen".</summary>
    public static readonly IReadOnlyList<GeoPoint> Area = [.. new Vec[] { new(-30, 20), new(560, 60), new(600, 420), new(260, 520), new(-60, 430) }.Select(Home.Move)];

    public Task<IReadOnlyList<Drone>> Drones(CancellationToken stop) => Task.FromResult<IReadOnlyList<Drone>>([new("demo-1", "Florian Übung 1", "Matrice 30T"), new("demo-2", "Florian Übung 2", "Matrice 4T"), new("demo-3", "Nachbareinheit", "Mavic 3T")]);

    public Task<IReadOnlyList<Sample>> History(string device, double from, double to, CancellationToken stop)
    {
        if (device == "demo-3") return Task.FromResult<IReadOnlyList<Sample>>([]);
        var first = Math.Ceiling((Math.Max(from, begin) - begin) / 2) * 2 + begin;
        var samples = new List<Sample>();
        for (var time = first; time <= Math.Min(to, clock.Now); time += 2)
            if (time > from) samples.Add(device == "demo-1" ? Lines(time) : Around(time));
        return Task.FromResult<IReadOnlyList<Sample>>(samples);
    }

    /// <summary>Lines of 500 m to the east and back, 30 m apart, 50 m high, camera straight down.</summary>
    private Sample Lines(double time)
    {
        const double length = 520, speed = 5, beside = 30, turn = 8;
        var seconds = time - begin;
        var line = (int)(seconds / (length / speed + turn)) % 14;
        var along = Math.Min(length, seconds % (length / speed + turn) * speed);
        var isBack = line % 2 == 1;
        // One line was forgotten: a gap that has to be found
        var north = 40 + (line >= 4 ? line + 1 : line) * beside;
        var place = Home.Move(new(isBack ? length - along : along, north));
        return new(time, place.Latitude, place.Longitude, 50, along < length ? speed : 0, isBack ? -90 : 90, "53-0-0", -90, 1, 1, null, null);
    }

    /// <summary>Hovers here and there and looks around.</summary>
    private Sample Around(double time)
    {
        var seconds = time - begin;
        var stay = (int)(seconds / 90);
        var place = Home.Move(new(380 + 60 * Math.Sin(stay * 2.1), 330 + 70 * Math.Cos(stay * 1.7)));
        return new(time, place.Latitude, place.Longitude, 40, 0.3, Angles.Turn(seconds * 4 % 360), "89-0-0", stay % 3 == 2 ? -20 : -45, 180.0 / 317, 2, null, null);
    }

    // ---- Missions: nothing leaves this computer ----
    private readonly Dictionary<string, string> drawn = [];
    public Task<IReadOnlyList<Mission>> Missions(CancellationToken stop) => Task.FromResult<IReadOnlyList<Mission>>([new(Mission, "Übung Personensuche, Musterstadt")]);
    public Task<IReadOnlyList<DrawnArea>> Areas(string mission, CancellationToken stop) => Task.FromResult<IReadOnlyList<DrawnArea>>([new("Suchsektor B", Area)]);
    public Task<MapLayer> Layer(string mission, string name, string description, CancellationToken stop) => Task.FromResult(new MapLayer("demo-layer", null));
    public Task<IReadOnlyList<string>> Draw(string mission, IReadOnlyList<Shape> shapes, MapLayer? layer, CancellationToken stop)
    {
        lock (drawn)
            return Task.FromResult<IReadOnlyList<string>>([.. shapes.Select(shape =>
            {
                var id = $"demo-{drawn.Count}";
                drawn[id] = shape.Description;
                return id;
            })]);
    }
    public Task<IReadOnlyList<(string Id, string Description)>> Find(string mission, string mark, CancellationToken stop)
    {
        lock (drawn) return Task.FromResult<IReadOnlyList<(string, string)>>([.. drawn.Where(item => item.Value.Contains(mark)).Select(item => (item.Key, item.Value))]);
    }
    public Task<bool> Change(string mission, string element, Shape? shape, CancellationToken stop) => Task.FromResult(true);
    public Task Remove(string mission, string element, CancellationToken stop)
    {
        lock (drawn) drawn.Remove(element);
        return Task.CompletedTask;
    }
}
