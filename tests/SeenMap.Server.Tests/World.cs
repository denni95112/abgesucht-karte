using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SeenMap.Core;

namespace SeenMap.Server.Tests;

/// <summary>Stand-in for UAV-BOS and the survey office.</summary>
public sealed class World : IUavBos, IHeightSource
{
    public static readonly GeoPoint Home = new(53.4040, 7.2620);
    public static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    public double Begin { get; } = Math.Floor(Now) - 600;
    public bool IsConfigured { get; set; } = true;

    // ---- Drones ----
    public List<Drone> Fleet { get; } = [new("a", "Florian 1", "Matrice 30T")];
    /// <summary>What the drone sends at this time, null: nothing.</summary>
    public Func<string, double, Sample?> Send { get; set; } = (_, _) => null;
    /// <summary>Status of an answer, 0: none comes.</summary>
    public int? TelemetryFails { get; set; }
    public ConcurrentQueue<(string Device, double From, double To)> Asked { get; } = [];
    /// <summary>Status with which this drone is refused.</summary>
    public Func<string, int?> Refuses { get; set; } = _ => null;
    /// <summary>The next answer with samples waits for it.</summary>
    public TaskCompletionSource? Hold { get; set; }
    public int Lists { get; private set; }

    public Task<IReadOnlyList<Drone>> Drones(CancellationToken stop)
    {
        Lists++;
        return Task.FromResult<IReadOnlyList<Drone>>([.. Fleet]);
    }

    public async Task<IReadOnlyList<Sample>> History(string device, double from, double to, CancellationToken stop)
    {
        if ((TelemetryFails ?? Refuses(device)) is { } status) throw new ServiceException("UAV-BOS antwortet nicht", status);
        Asked.Enqueue((device, from, to));
        if (Hold is { } hold) await hold.Task;
        var samples = new List<Sample>();
        for (var time = Math.Ceiling(Math.Floor(from) / 2) * 2; time <= Math.Min(to, Now); time += 2)
            if (Send(device, time) is { } sample) samples.Add(sample);
        return samples;
    }

    /// <summary>A sample of the M30T, straight down.</summary>
    public static Sample At(double time, Vec place, double height = 50, string? payload = "53-0-0", double pitch = -90, double? heading = 0) =>
        Home.Move(place) is var at ? new(time, at.Latitude, at.Longitude, height, 4, heading, payload, pitch, 1, 1, null, null) : null!;

    /// <summary>To the north and back over 200 m with 4 m/s, always on the same line.</summary>
    public static Vec Line(double time, double east = 0) => new(east, 200 - Math.Abs(time * 4 % 400 - 200));

    // ---- Heights ----
    /// <summary>Something 10 m high stands on these places, metres from Home. Null: there are no data for this part of the country.</summary>
    public Func<Vec, bool>? Trees { get; set; }
    public bool HeightsFail { get; set; }
    public int HeightsLoaded => Loaded.Count;
    public ConcurrentBag<(int East, int North)> Loaded { get; } = [];
    /// <summary>Metres above sea level.</summary>
    public Func<Vec, double> Floor { get; set; } = _ => 0;

    public Task<IReadOnlyList<HeightSource>> Find(GeoPoint low, GeoPoint high, CancellationToken stop)
    {
        if (HeightsFail) throw new ServiceException("LGLN antwortet nicht");
        if (Trees is null) return Task.FromResult<IReadOnlyList<HeightSource>>([]);
        var (first, last) = (Utm.From(low), Utm.From(high));
        return Task.FromResult<IReadOnlyList<HeightSource>>([.. from east in Enumerable.Range((int)(first.X / 1000), (int)(last.X / 1000) - (int)(first.X / 1000) + 1)
            from north in Enumerable.Range((int)(first.Y / 1000), (int)(last.Y / 1000) - (int)(first.Y / 1000) + 1) select new HeightSource(east, north, 2021, "", "")]);
    }

    public Task<HeightTile> Load(HeightSource source, CancellationToken stop)
    {
        Loaded.Add((source.East, source.North));
        var (home, above) = (Utm.From(Home), new short[HeightTile.Side * HeightTile.Side]);
        var ground = new short[above.Length];
        // The frames are turned against each other by 1.4 degrees, over 200 m that is 5 m
        for (var i = 0; i < above.Length; i++)
        {
            var place = new Vec(source.East * 1000 + i % HeightTile.Side * 2 + 1, (source.North + 1) * 1000 - i / HeightTile.Side * 2 - 1) - home;
            ground[i] = (short)(Floor(place) * 10);
            above[i] = (short)(ground[i] + (Trees!(place) ? 100 : 0));
        }
        return Task.FromResult(new HeightTile(source.East, source.North, above, ground));
    }

    // ---- Missions ----
    public const string Mission = "11111111-1111-4111-8111-111111111111", Other = "22222222-2222-4222-8222-222222222222";
    public List<string> Running { get; } = [Mission, Other];
    public sealed record Element(string Mission, Shape Shape, string? Layer, bool IsVisible, int Changes);
    public ConcurrentDictionary<string, Element> Map { get; } = [];
    /// <summary>Status with which an import is refused, 0: it is lost.</summary>
    public int? DrawingFails { get; set; }
    /// <summary>The import works but no answer comes. The elements appear after this time.</summary>
    public TimeSpan? AnswerIsLost { get; set; }
    /// <summary>Parts with this in their title are not taken.</summary>
    public string? NotTaken { get; set; }
    public int? ChangingFails { get; set; }
    /// <summary>The next change works, but its answer gets lost.</summary>
    public bool ChangeAnswerIsLost { get; set; }
    /// <summary>Changes of parts with this in their title end with a fault.</summary>
    public string? Breaks { get; set; }
    /// <summary>An import with one of these is refused as a whole.</summary>
    public Func<Shape, bool>? Bad { get; set; }
    public int? RemovingFails { get; set; }
    /// <summary>Removing a part with this in its title always ends with a fault.</summary>
    public string? RemoveBreaks { get; set; }
    /// <summary>Only in this mission, null: everywhere.</summary>
    public string? RemovingFailsIn { get; set; }
    public TimeSpan DrawingTakes { get; set; }
    public int Imports { get; private set; }
    public int Created { get; private set; }

    public Task<IReadOnlyList<Mission>> Missions(CancellationToken stop) => Task.FromResult<IReadOnlyList<Mission>>([.. Running.Select(id => new Mission(id, id == Mission ? "Übung" : "Andere"))]);
    public List<DrawnArea> Areas { get; } = [];
    Task<IReadOnlyList<DrawnArea>> IUavBos.Areas(string mission, CancellationToken stop) => Task.FromResult<IReadOnlyList<DrawnArea>>([.. Areas]);
    public Task<MapLayer> Layer(string mission, string name, string description, CancellationToken stop) => Task.FromResult(new MapLayer($"layer of {mission}", "map"));

    public async Task<IReadOnlyList<string>> Draw(string mission, IReadOnlyList<Shape> shapes, MapLayer? layer, CancellationToken stop)
    {
        Imports++;
        if (DrawingFails is { } status) throw new ServiceException("refused", status);
        if (Bad is { } bad && shapes.Any(bad)) throw new ServiceException("refused", 422);
        await Task.Delay(DrawingTakes, stop);
        List<string> Add() => shapes.Where(shape => NotTaken is null || !shape.Title.Contains(NotTaken)).Select(shape =>
        {
            var id = Guid.NewGuid().ToString();
            Created++;
            // KML knows no pattern
            Map[id] = new(mission, shape with { Pattern = "solid" }, layer?.Id, true, 0);
            return id;
        }).ToList();
        if (AnswerIsLost is { } later)
        {
            AnswerIsLost = null;
            _ = Task.Delay(later, CancellationToken.None).ContinueWith(_ => Add(), CancellationToken.None);
            throw new ServiceException("UAV-BOS antwortet nicht");
        }
        return Add();
    }

    public Task<IReadOnlyList<(string Id, string Description)>> Find(string mission, string mark, CancellationToken stop) =>
        Task.FromResult<IReadOnlyList<(string, string)>>([.. Map.Where(item => item.Value.Mission == mission && item.Value.Shape.Description.Contains(mark)).Select(item => (item.Key, item.Value.Shape.Description))]);

    public Task<bool> Change(string mission, string element, Shape? shape, CancellationToken stop)
    {
        if (ChangingFails is { } status && shape is not null) throw new ServiceException("refused", status);
        if (!Map.TryGetValue(element, out var there)) return Task.FromResult(false);
        if (Breaks is { } part && (shape ?? there.Shape).Title.Contains(part)) throw new ServiceException("fault", 500);
        Assert.Equal(mission, there.Mission);
        Map[element] = there with { Shape = shape ?? there.Shape, IsVisible = shape is not null, Changes = there.Changes + 1 };
        if (ChangeAnswerIsLost)
        {
            ChangeAnswerIsLost = false;
            throw new ServiceException("UAV-BOS antwortet nicht");
        }
        return Task.FromResult(true);
    }

    public Task Remove(string mission, string element, CancellationToken stop)
    {
        if (RemovingFails is { } status && (RemovingFailsIn ?? mission) == mission) throw new ServiceException("refused", status);
        if (RemoveBreaks is { } part && Map.TryGetValue(element, out var there) && there.Shape.Title.Contains(part)) throw new ServiceException("fault", 500);
        Map.TryRemove(element, out _);
        return Task.CompletedTask;
    }

    public List<string> Titles => [.. Map.Values.Where(element => element.IsVisible).Select(element => element.Shape.Title).Order()];
}

/// <summary>The whole program with an empty database.</summary>
/// <param name="budget">Requests in a minute for drawing.</param>
public sealed class Station(World? world = null, string? folder = null, int budget = 100000) : WebApplicationFactory<Program>
{
    public const string Password = "Testpasswort";
    public World World { get; } = world ?? new();
    public string Folder { get; } = folder ?? Directory.CreateTempSubdirectory("seen-test-").FullName;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Data", Folder);
        builder.UseSetting("AskEvery", "1");
        builder.UseSetting("DrawEvery", "0.5");
        builder.UseSetting("DrawAgain", "1");
        builder.UseSetting("DrawBudget", budget.ToString());
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureTestServices(services => services.AddSingleton<IUavBos>(World).AddSingleton<IHeightSource>(World));
    }

    public HttpClient NewClient()
    {
        var client = CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Requested-With", "test");
        return client;
    }

    public async Task<HttpClient> Ready()
    {
        var client = NewClient();
        await client.Post(Services.GetRequiredService<Login>().IsSetUp ? "/api/login" : "/api/setup", new { password = Password });
        return client;
    }

    public static readonly double[][] Square = [Corner(-50, 0), Corner(50, 0), Corner(50, 200), Corner(-50, 200)];
    public static double[] Corner(double east, double north) => World.Home.Move(new(east, north)) is var place ? [place.Latitude, place.Longitude] : [];

    /// <summary>100 x 200 m around the line of the drone, fields of 50 m.</summary>
    public Dictionary<string, object?> Input() => new() { ["since"] = World.Begin, ["watching"] = "thermal", ["area"] = Square, ["side"] = 50, ["angle"] = 0 };

    /// <summary>Waits until the page shows this.</summary>
    public static async Task<JsonElement> Until(HttpClient client, Func<JsonElement, bool> condition, string what, int seconds = 12)
    {
        JsonElement view = default;
        for (var i = 0; i < seconds * 10; i++)
        {
            view = await client.Get("/api/search");
            if (view.ValueKind == JsonValueKind.Object && condition(view)) return view;
            await Task.Delay(100);
        }
        throw new TimeoutException($"{what}: {(view.ValueKind == JsonValueKind.Object ? view.GetRawText()[..Math.Min(1500, view.GetRawText().Length)] : "no search")}");
    }

    public static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 120; i++)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        throw new TimeoutException(what);
    }
}

internal static class Extensions
{
    public static async Task<JsonElement> Read(this Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        return text is "" or "null" ? default : JsonDocument.Parse(text).RootElement;
    }

    public static Task<JsonElement> Get(this HttpClient client, string path) => client.GetAsync(path).Read();
    public static Task<JsonElement> Post(this HttpClient client, string path, object body) => client.PostAsJsonAsync(path, body).Read();
    public static Task<JsonElement> Put(this HttpClient client, string path, object body) => client.PutAsJsonAsync(path, body).Read();
    public static Task<JsonElement> Delete(this HttpClient client, string path) => client.DeleteAsync(path).Read();

    /// <summary>Ticks a field as the page does it.</summary>
    public static async Task Tick(this HttpClient client, string field, string note = "", bool done = true)
    {
        var view = await client.Get("/api/search");
        await client.Put($"/api/fields/{field}", new { id = view.GetProperty("id").GetInt64(), version = view.GetProperty("version").GetInt64(), done, note });
    }

    /// <summary>The request is refused with a text for the user.</summary>
    public static async Task<string> Refused(this Task<HttpResponseMessage> request, int status = 422)
    {
        using var response = await request;
        Assert.Equal(status, (int)response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
    }

    public static string Text(this JsonElement element, string name) => element.GetProperty(name).GetString()!;
    public static double Seen(this JsonElement view) => view.GetProperty("area").GetProperty("seen").GetDouble();
    public static JsonElement Drone(this JsonElement view, string id) => view.GetProperty("drones").EnumerateArray().First(drone => drone.Text("id") == id);
    public static JsonElement Field(this JsonElement view, string name) => view.GetProperty("area").GetProperty("fields").EnumerateArray().First(field => field.Text("name") == name);
    public static Dictionary<string, object?> With(this Dictionary<string, object?> input, string name, object? value) => new(input) { [name] = value };
    public static Dictionary<string, object?> Of(this Dictionary<string, object?> input, JsonElement view) => input.With("id", view.GetProperty("id").GetInt64()).With("version", view.GetProperty("version").GetInt64());
}
