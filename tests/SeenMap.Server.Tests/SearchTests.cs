using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SeenMap.Core;

namespace SeenMap.Server.Tests;

public class SearchTests
{
    /// <summary>A drone that has searched the line from the beginning on.</summary>
    private static World Flying() => new() { Send = (_, time) => World.At(time, World.Line(time)) };

    [Fact]
    public async Task Only_who_knows_the_password_sees_something()
    {
        await using var station = new Station();
        var stranger = station.NewClient();
        Assert.False((await stranger.Get("/api/session")).GetProperty("setUp").GetBoolean());
        await station.Ready();
        foreach (var path in new[] { "/api/search", "/api/picture", "/api/settings", "/api/missions", "/api/karte.kml", "/api/at?latitude=53&longitude=7" })
            Assert.Equal(401, (int)(await stranger.GetAsync(path)).StatusCode);
        Assert.Contains("schon eingerichtet", await stranger.PostAsJsonAsync("/api/setup", new { password = "etwas anderes" }).Refused());
        // Another page can not send anything
        var other = station.CreateClient();
        Assert.Equal(403, (int)(await other.PostAsJsonAsync("/api/login", new { password = Station.Password })).StatusCode);
    }

    [Fact]
    public async Task What_was_flown_since_the_beginning_is_on_the_map()
    {
        await using var station = new Station(Flying());
        var client = await station.Ready();
        Assert.Equal(JsonValueKind.Undefined, (await client.Get("/api/search")).ValueKind);
        await client.Put("/api/search", station.Input());
        var view = await Station.Until(client, view => view.Seen() > 0.3, "seen");
        // The strip in the middle, the edges are open
        Assert.InRange(view.Seen(), 0.3, 0.45);
        Assert.Equal(8, view.GetProperty("area").GetProperty("fields").GetArrayLength());
        Assert.Equal(2, view.GetProperty("area").GetProperty("gapCount").GetInt32());
        Assert.InRange(view.Field("A2").GetProperty("seen").GetDouble(), 0.3, 0.45);
        Assert.Equal("zählt gut", view.Drone("a").Text("text"));
        Assert.NotEmpty(view.Drone("a").GetProperty("views").EnumerateArray());

        // Who has looked here?
        async Task<JsonElement> At(double east, double north) => Station.Corner(east, north) is var place ? await client.Get(FormattableString.Invariant($"/api/at?latitude={place[0]}&longitude={place[1]}")) : default;
        Assert.Equal("seen", (await At(0, 100)).Text("level"));
        Assert.InRange((await At(0, 100)).GetProperty("last").GetDouble(), World.Now - 60, World.Now);
        Assert.Equal("none", (await At(45, 100)).Text("level"));

        // The picture has exactly the bounds that are told
        var bytes = await client.GetByteArrayAsync("/api/picture");
        Assert.Equal("PNG", Encoding.ASCII.GetString(bytes, 1, 3));
        var bounds = view.GetProperty("picture").GetProperty("bounds").EnumerateArray().Select(value => value.GetDouble()).ToArray();
        var size = new GeoPoint(bounds[2], bounds[3]).From(new(bounds[0], bounds[1]));
        int Four(int at) => bytes[at] << 24 | bytes[at + 1] << 16 | bytes[at + 2] << 8 | bytes[at + 3];
        Assert.Equal(Four(16) * Raster.Size, size.X, 0.5);
        Assert.Equal(Four(20) * Raster.Size, size.Y, 0.5);

        var kml = await client.GetStringAsync("/api/karte.kml");
        Assert.Contains("A1: ", kml);
        Assert.Contains("Von Drohnen gesehen 1", kml);
        Assert.DoesNotContain("innerBoundaryIs", kml);
    }

    [Fact]
    public async Task Earlier_beginning_loads_what_was_flown_before_and_a_later_one_forgets_it()
    {
        var world = new World();
        // Only in the first two minutes somebody flew in the east
        world.Send = (_, time) => World.At(time, World.Line(time, time < world.Begin + 120 ? 35 : 0));
        await using var station = new Station(world);
        var client = await station.Ready();
        var input = station.Input().With("since", world.Begin + 200);
        await client.Put("/api/search", input);
        var view = await Station.Until(client, view => view.Seen() > 0.3, "the later part");
        Assert.Equal(0, view.Field("B2").GetProperty("faint").GetDouble() + view.Field("B2").GetProperty("seen").GetDouble() > 0.5 ? 1 : 0);
        var before = view.Seen();
        await client.Put("/api/search", input.With("since", world.Begin).Of(view));
        view = await Station.Until(client, view => view.Seen() > before + 0.15, "the earlier part, too");
        await client.Put("/api/search", input.Of(view));
        view = await Station.Until(client, view => view.Seen() < before + 0.05, "only the later part");
    }

    [Fact]
    public async Task Pause_of_the_connection_is_told_and_filled_afterwards()
    {
        var world = Flying();
        await using var station = new Station(world);
        var client = await station.Ready();
        world.TelemetryFails = 0;
        await client.Put("/api/search", station.Input());
        var view = await Station.Until(client, view => view.GetProperty("problem").ValueKind == JsonValueKind.String, "told");
        Assert.Contains("wird nachgeladen", view.Text("problem"));
        Assert.Equal(0, view.Seen());
        world.TelemetryFails = null;
        await Station.Until(client, view => view.Seen() > 0.3 && view.GetProperty("problem").ValueKind == JsonValueKind.Null, "filled");
        world.TelemetryFails = 403;
        view = await Station.Until(client, view => view.GetProperty("problem").ValueKind == JsonValueKind.String, "told");
        Assert.Contains("telemetry:read", view.Text("problem"));
    }

    [Fact]
    public async Task Program_can_be_restarted_in_the_middle()
    {
        var world = Flying();
        double seen;
        string folder;
        await using (var station = new Station(world))
        {
            folder = station.Folder;
            var client = await station.Ready();
            await client.Put("/api/search", station.Input());
            seen = (await Station.Until(client, view => view.Seen() > 0.3, "seen")).Seen();
            await client.Tick("A1", "Hundestaffel");
        }
        world.TelemetryFails = 0; // UAV-BOS is not there when the program starts
        await using var again = new Station(world, folder);
        var next = await again.Ready();
        var view = await next.Get("/api/search");
        Assert.Equal(seen, view.Seen(), 0.02);
        Assert.Equal((true, "Hundestaffel"), (view.Field("A1").GetProperty("done").GetBoolean(), view.Field("A1").Text("note")));
        world.TelemetryFails = null;
        await Station.Until(next, view => view.Drone("a").Text("text") == "zählt gut", "goes on");
    }

    [Fact]
    public async Task What_nobody_knows_does_not_count()
    {
        var world = new World();
        world.Fleet.Clear();
        world.Fleet.AddRange([new("none", "Ohne Kamera", ""), new("other", "Andere Kamera", ""), new("free", "H20T", ""), new("night", "Tageslicht", ""), new("blind", "Ohne Richtung", "")]);
        world.Send = (device, time) => device switch
        {
            "none" => World.At(time, World.Line(time), payload: null),
            "other" => World.At(time, World.Line(time), payload: "20-0-0"),
            "free" => World.At(time, World.Line(time), payload: "43-0-0", pitch: -60),
            "night" => World.At(time, World.Line(time)) with { ThermalZoom = null },
            _ => World.At(time, World.Line(time), heading: null, pitch: -60)
        };
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        var view = await Station.Until(client, view => view.GetProperty("drones").EnumerateArray().Count(drone => drone.GetProperty("age").ValueKind == JsonValueKind.Number) == 5, "all known");
        Assert.Equal(0, view.Seen());
        Assert.Contains("kennt die Blickrichtung", view.Drone("none").Text("text"));
        Assert.Contains("nicht hinterlegt", view.Drone("other").Text("text"));
        Assert.Contains("Laser einschalten", view.Drone("free").Text("text"));
        Assert.Contains("noch nicht erprobt", view.Drone("free").Text("text"));
        Assert.Contains("unvollständig", view.Drone("night").Text("text"));
        Assert.Contains("Richtung", view.Drone("blind").Text("text"));
        Assert.All(view.GetProperty("drones").EnumerateArray(), drone => Assert.False(drone.GetProperty("isGood").GetBoolean()));
    }

    [Fact]
    public async Task Drone_of_somebody_else_can_be_left_out()
    {
        await using var station = new Station(Flying());
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        var view = await Station.Until(client, view => view.Seen() > 0.3, "seen");
        await client.Put("/api/drones/a", new { isOut = true });
        var without = await client.Get("/api/search");
        Assert.Equal(0, without.Seen());
        Assert.True(without.Drone("a").GetProperty("isOut").GetBoolean());
        // Somebody else has had the form open all the time: both count
        await client.Put("/api/search", station.Input().With("name", "Nordufer").Of(view));
        view = await client.Get("/api/search");
        Assert.Equal(("Nordufer", true), (view.GetProperty("input").Text("name"), view.Drone("a").GetProperty("isOut").GetBoolean()));
        await client.Put("/api/drones/a", new { isOut = false });
        await Station.Until(client, view => view.Seen() > 0.3, "counts again");
    }

    [Fact]
    public async Task Two_people_do_not_overwrite_each_other()
    {
        await using var station = new Station(Flying());
        var (one, two) = (await station.Ready(), await station.Ready());
        await one.Put("/api/search", station.Input());
        Assert.Contains("läuft schon", await two.PutAsJsonAsync("/api/search", station.Input()).Refused(409));
        var view = await two.Get("/api/search");
        await one.Put("/api/search", station.Input().With("name", "Nordufer").Of(view));
        Assert.Contains("inzwischen", await two.PutAsJsonAsync("/api/search", station.Input().Of(view)).Refused(409));
        await one.Delete("/api/search");
        Assert.Contains("beendet", await two.PutAsJsonAsync("/api/search", station.Input().Of(await two.Get("/api/search"))).Refused(409));
        // Ended by mistake
        Assert.NotEqual(JsonValueKind.Null, (await two.Get("/api/search")).GetProperty("endedAt").ValueKind);
        await two.Post("/api/search/reopen", new { });
        Assert.Equal("Nordufer", (await one.Get("/api/search")).GetProperty("input").Text("name"));
        await one.Delete("/api/search");
        await one.Put("/api/search", station.Input().With("since", World.Now));
        view = await one.Get("/api/search");
        Assert.Equal(0, view.Seen());
    }

    [Fact]
    public async Task What_was_searched_on_foot_stays_whatever_is_changed()
    {
        await using var station = new Station();
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        await client.Tick("B2", " Trupp\u0007 2 \n");
        var view = await client.Get("/api/search");
        Assert.True(view.Field("B2").GetProperty("done").GetBoolean());
        Assert.Equal(0, view.Seen()); // cameras have seen nothing
        Assert.Equal(0.125, view.GetProperty("area").GetProperty("ticked").GetDouble(), 0.005);
        Assert.DoesNotContain("B2", view.GetProperty("area").GetProperty("gaps")[0].GetProperty("fields").EnumerateArray().Select(name => name.GetString()));
        Assert.Equal("Trupp 2", view.Field("B2").Text("note"));
        Assert.Contains("gibt es nicht", await client.PutAsJsonAsync("/api/fields/Z9", new { done = true, id = 1, version = 1 }).Refused());
        // B2 lies 50 to 100 m from the northern edge in the east. Smaller fields: four of them are done now, and B2 is another place
        await client.Put("/api/search", station.Input().With("side", 25).Of(view));
        Assert.Contains("inzwischen", await client.PutAsJsonAsync("/api/fields/B2", new { done = true, id = 1, version = view.GetProperty("version").GetInt64() }).Refused(409)); // another device still shows the old fields
        view = await client.Get("/api/search");
        string[] Done() => [.. view.GetProperty("area").GetProperty("fields").EnumerateArray().Where(field => field.GetProperty("done").GetBoolean()).Select(field => field.Text("name"))];
        Assert.Equal(["C3", "D3", "C4", "D4"], Done());
        Assert.Equal("Trupp 2", view.Field("D4").Text("note"));
        // Larger ones: only a part of B1 is done, and it is said
        await client.Put("/api/search", station.Input().With("side", 100).Of(view));
        view = await client.Get("/api/search");
        Assert.Empty(Done());
        Assert.Equal(0.25, view.Field("A1").GetProperty("ticked").GetDouble(), 0.01);
        // A corner is moved by 3 m, the first one: all squares move with it
        double[][] moved = [Station.Corner(-53, -2), .. Station.Square[1..]];
        await client.Put("/api/search", station.Input().With("area", moved).Of(view));
        view = await client.Get("/api/search");
        Assert.Equal(0.12, view.GetProperty("area").GetProperty("ticked").GetDouble(), 0.01);
        // One large field, and the tick is only a small part of it: taken back it is gone all the same
        await client.Put("/api/search", station.Input().With("side", 200).Of(view));
        await client.Tick((await client.Get("/api/search")).GetProperty("area").GetProperty("fields")[0].Text("name"), done: false);
        view = await client.Get("/api/search");
        Assert.Equal(0, view.GetProperty("area").GetProperty("ticked").GetDouble());
        await client.Put("/api/search", station.Input().Of(view));
        await client.Tick("B2", "Trupp 2");
        view = await client.Get("/api/search");
        // And back: everything as it was, and the tick can be taken back
        await client.Put("/api/search", station.Input().Of(view));
        view = await client.Get("/api/search");
        Assert.Equal(["B2"], Done());
        await client.Tick("B2", done: false);
        view = await client.Get("/api/search");
        Assert.Empty(Done());
        Assert.Equal(0, view.GetProperty("area").GetProperty("ticked").GetDouble());
    }

    // ---- Findings of the review on 2026-12-26 ----
    [Fact]
    public async Task Old_height_of_the_ground_does_not_survive_a_new_start()
    {
        var world = new World();
        // First from a hill, the laser says that the ground lies 40 m lower. Then from the field, and the first samples are incomplete
        world.Send = (_, time) => (time - world.Begin) switch
        {
            < 60 => World.At(time, Vec.Zero, height: 20) with { Laser = 60 },
            < 400 => null,
            < 410 => World.At(time, Vec.Zero, height: 40) with { Latitude = null, Pitch = null },
            _ => World.At(time, new(0, 100), height: 40)
        };
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input().With("area", null));
        await Station.Until(client, view => view.GetProperty("seenArea").GetDouble() > 0, "seen");
        // From 40 m the picture is 17 m wide on each side, from 80 m it would be 34 m
        async Task<string> At(double east) => (await client.Get(FormattableString.Invariant($"/api/at?latitude={Station.Corner(east, 100)[0]}&longitude={Station.Corner(east, 100)[1]}"))).Text("level");
        await Task.Delay(1500);
        Assert.Equal(("seen", "none"), (await At(12), await At(26)));
    }

    [Fact]
    public async Task Pause_of_days_does_not_stop_the_loading()
    {
        var world = new World();
        var begin = Math.Floor(World.Now) - 2.5 * 86400;
        world.Send = (_, time) => time < begin + 1800 ? World.At(time, World.Line(time)) : time > World.Now - 900 ? World.At(time, World.Line(time, 35)) : null;
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input().With("since", begin));
        await Station.Until(client, view => view.Field("A2").GetProperty("seen").GetDouble() > 0.3 && view.Field("B2").GetProperty("seen").GetDouble() > 0.6, "both days");
    }

    [Theory]
    [InlineData(404)]
    [InlineData(500)]
    public async Task Drone_without_an_answer_does_not_hold_up_the_others(int status)
    {
        var world = Flying();
        world.Fleet.Insert(0, new("bad", "Reserve", "Matrice 30T"));
        world.Refuses = device => device == "bad" ? status : null;
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        var view = await Station.Until(client, view => view.Seen() > 0.3 && view.GetProperty("problem").ValueKind == JsonValueKind.String, "the other one");
        Assert.StartsWith("Reserve: UAV-BOS schickt gerade keine Werte", view.Text("problem"));
        world.Refuses = _ => null;
        await Station.Until(client, view => view.GetProperty("problem").ValueKind == JsonValueKind.Null, "back again", 25);
    }

    [Fact]
    public async Task Clicks_while_samples_are_on_their_way_lose_nothing()
    {
        var world = Flying();
        world.Hold = new();
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        await Station.Until(() => !world.Asked.IsEmpty, "asked");
        // Begins later, by mistake, and back
        await client.Put("/api/search", station.Input().With("since", World.Now - 5).Of(await client.Get("/api/search")));
        var hold = world.Hold;
        world.Hold = null;
        hold.SetResult();
        await Task.Delay(1500);
        await client.Put("/api/search", station.Input().Of(await client.Get("/api/search")));
        await Station.Until(client, view => view.Seen() > 0.3, "all of it");
    }

    [Fact]
    public async Task Ended_search_is_completed()
    {
        var world = Flying();
        world.TelemetryFails = 0;
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        await Station.Until(client, view => view.GetProperty("problem").ValueKind == JsonValueKind.String, "no connection");
        await client.Delete("/api/search");
        var end = World.Now;
        await Station.Until(client, view => view.GetProperty("problem").GetString()?.Contains("beendeten Suche fehlen noch") == true, "told");
        world.TelemetryFails = null;
        var view = await Station.Until(client, view => view.Seen() > 0.3, "loaded afterwards");
        Assert.Contains("letzten Werte", view.Text("problem"));
        // What is flown after the end does not belong to it
        await Task.Delay(3000);
        view = await client.Get("/api/search");
        Assert.True(view.GetProperty("area").GetProperty("last").GetDouble() <= end + 0.5);
        Assert.Equal("keine neuen Werte", view.Drone("a").Text("text"));
    }

    [Fact]
    public async Task Somebody_who_flies_far_away_does_not_take_the_picture()
    {
        var world = new World();
        world.Fleet.Add(new("b", "Andere", "Matrice 30T"));
        world.Send = (device, time) => World.At(time, World.Line(time) + new Vec(0, device == "b" ? 30000 : 0));
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        var view = await Station.Until(client, view => view.Seen() > 0.3 && view.GetProperty("drones").EnumerateArray().Any(drone => drone.Text("id") == "b" && drone.GetProperty("isGood").GetBoolean()), "both");
        var bounds = view.GetProperty("picture").GetProperty("bounds").EnumerateArray().Select(value => value.GetDouble()).ToArray();
        Assert.InRange(new GeoPoint(bounds[2], bounds[3]).From(new(bounds[0], bounds[1])).Length, 200, 3500);
        Assert.Equal(200, (int)(await client.GetAsync("/api/picture")).StatusCode);
    }

    // ---- Findings of the second review on 2026-12-26 ----
    /// <summary>The clock of the computer is a day behind, and a search is started before UAV-BOS has told the time.</summary>
    [Theory]
    [InlineData(26)]
    [InlineData(-2)]
    public void Search_that_begins_now_begins_now_also_with_a_wrong_clock(double hours)
    {
        var database = new Database(new(Directory.CreateTempSubdirectory("seen-test-").FullName));
        var clock = new Clock();
        var search = new SearchService(database, clock);
        search.Set(new() { Since = clock.Now }, null, null, true);
        search.Settle();
        Assert.Equal(1, search.View()!.Version); // nothing is known yet
        clock.Observe(DateTimeOffset.UtcNow.AddHours(hours), TimeSpan.Zero);
        search.Settle();
        Assert.Equal(clock.Now, search.View()!.Input.Since, 3.0);
        // Typed by hand it stays
        search.End();
        clock = new();
        search = new(database, clock);
        var typed = clock.Now - 600;
        search.Set(new() { Since = typed }, null, null);
        clock.Observe(DateTimeOffset.UtcNow.AddHours(hours), TimeSpan.Zero);
        search.Settle();
        Assert.Equal(typed, search.View()!.Input.Since);
    }

    [Fact]
    public async Task Clock_is_compared_before_anybody_starts()
    {
        await using var station = new Station();
        await station.Ready();
        await Station.Until(() => station.Services.GetRequiredService<Clock>().IsObserved, "compared");
        Assert.Equal(1, station.World.Lists);
    }

    /// <summary>The drone has started in the valley long before the search, and searches 30 m higher. The laser is off.</summary>
    [Fact]
    public async Task Start_before_the_search_tells_the_height()
    {
        var world = new World { Trees = _ => false, Floor = place => Math.Clamp((place.Y + 2000) / 1000, 0, 1) * 30 };
        // From 3 km south, where it has started 25 minutes ago
        world.Send = (_, time) => (time - world.Begin + 900) switch
        {
            < 0 => null, < 60 => World.At(time, new(0, -3000), height: 0), < 700 and var way => World.At(time, new(0, -3000 + (way - 60) * 4.7), height: 75), _ => World.At(time, World.Line(time), height: 75)
        };
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        // 45 m above the ground: 19 m wide to each side, 9 tenths of it count. From 75 m it would be 28 m
        var view = await Station.Until(client, view => view.Seen() > 0.2 && world.Loaded.Contains(Relief.TileOf(World.Home.Move(new(0, -3000)))), "seen, and the heights of the start are loaded");
        await Task.Delay(2500);
        async Task<string> At(double east) => (await client.Get(FormattableString.Invariant($"/api/at?latitude={Station.Corner(east, 100)[0]}&longitude={Station.Corner(east, 100)[1]}"))).Text("level");
        Assert.Equal(("seen", "none"), (await At(12), await At(23)));
        view = await client.Get("/api/search");
        Assert.Equal("zählt gut", view.Drone("a").Text("text"));
        // What it saw on its way before the beginning does not count
        await client.Put("/api/search", station.Input().With("area", null).Of(view));
        var way = Station.Corner(0, -400);
        Assert.Equal("none", (await client.Get(FormattableString.Invariant($"/api/at?latitude={way[0]}&longitude={way[1]}"))).Text("level"));
        Assert.Equal("seen", await At(0));
    }

    [Fact]
    public async Task Fault_of_the_laser_changes_nothing()
    {
        // Every second value: 8 m away, but the place lies 90 m behind the drone
        var world = new World();
        world.Send = (_, time) => World.At(time, World.Line(time), pitch: -60) is var sample && time % 4 < 2 ? sample with { Laser = 8, Target = World.Home.Move(World.Line(time) + new Vec(5, -90)) } : sample;
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        var view = await Station.Until(client, view => view.Seen() > 0.25, "seen");
        Assert.Equal("zählt gut", view.Drone("a").Text("text"));
    }

    [Fact]
    public async Task Another_area_is_never_shown_as_if_trees_were_known()
    {
        var world = Flying();
        world.HeightsFail = true;
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        var view = await Station.Until(client, view => view.GetProperty("area").GetProperty("note").GetString()?.Contains("zu viel Grün") == true, "warned");
        double[][] larger = [Station.Corner(-60, 0), .. Station.Square[1..]];
        await client.Put("/api/search", station.Input().With("area", larger).Of(view));
        view = await client.Get("/api/search");
        Assert.NotNull(view.GetProperty("area").GetProperty("note").GetString());
        // Tried at once and not only after a minute
        world.HeightsFail = false;
        world.Trees = _ => false;
        larger[0] = Station.Corner(-70, 0);
        await client.Put("/api/search", station.Input().With("area", larger).Of(view));
        await Station.Until(client, view => view.GetProperty("area").GetProperty("note").ValueKind == JsonValueKind.Null, "loaded");
    }

    /// <summary>Trees in the next square kilometre can hide something in this one.</summary>
    [Fact]
    public async Task Heights_beside_the_area_are_loaded()
    {
        var world = new World { Trees = _ => false };
        // The area ends 40 m before the edge of a square kilometre
        var home = Utm.From(World.Home);
        var east = Math.Ceiling(home.X / 1000) * 1000 - home.X - 40;
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input().With("area", new[] { Station.Corner(east - 200, 0), Station.Corner(east, 0), Station.Corner(east, 200), Station.Corner(east - 200, 200) }));
        await Station.Until(client, view => view.GetProperty("area").GetProperty("note").ValueKind == JsonValueKind.Null, "loaded");
        Assert.Contains(world.Loaded, tile => tile.East == (int)Math.Ceiling(home.X / 1000));
    }

    [Fact]
    public async Task Without_drones_the_list_is_not_asked_all_the_time()
    {
        var world = new World();
        world.Fleet.Clear();
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        await Task.Delay(5000);
        Assert.Equal(1, world.Lists);
    }

    [Fact]
    public async Task Under_trees_nothing_is_seen()
    {
        var world = Flying();
        world.Trees = place => place.Y > 100; // the northern half
        string folder;
        await using (var station = new Station(world))
        {
            folder = station.Folder;
            var client = await station.Ready();
            world.HeightsFail = true;
            await client.Put("/api/search", station.Input());
            var view = await Station.Until(client, view => view.Seen() > 0.3, "seen without heights");
            var before = view.Seen();
            await Station.Until(client, view => view.GetProperty("area").GetProperty("note").GetString()?.Contains("zu viel Grün") == true, "told");
            // With the next area it works again
            world.HeightsFail = false;
        }
        await using (var station = new Station(world, folder))
        {
            var client = await station.Ready();
            var view = await Station.Until(client, view => view.GetProperty("area").GetProperty("hidden").GetDouble() > 0.4, "trees");
            Assert.Equal(0.5, view.GetProperty("area").GetProperty("hidden").GetDouble(), 0.05);
            Assert.Equal(JsonValueKind.Null, view.GetProperty("area").GetProperty("note").ValueKind);
            Assert.Equal(1, view.Field("A1").GetProperty("hidden").GetDouble(), 0.01);
            Assert.Equal(0, view.Field("A1").GetProperty("seen").GetDouble());
            Assert.Equal(0, view.Field("A4").GetProperty("hidden").GetDouble());
            Assert.InRange(view.Field("A4").GetProperty("seen").GetDouble(), 0.3, 0.45);
            // No work for a drone
            Assert.All(view.GetProperty("area").GetProperty("gaps").EnumerateArray(), gap => Assert.DoesNotContain("A1", gap.GetProperty("fields").EnumerateArray().Select(name => name.GetString())));
            var place = Station.Corner(0, 170);
            Assert.Equal("hidden", (await client.Get(FormattableString.Invariant($"/api/at?latitude={place[0]}&longitude={place[1]}"))).Text("level"));
            // Other fields in the same area need nothing new
            var loaded = world.HeightsLoaded;
            await client.Put("/api/search", station.Input().With("side", 100).Of(view));
            Assert.Equal(0.5, (await client.Get("/api/search")).GetProperty("area").GetProperty("hidden").GetDouble(), 0.05);
            Assert.Equal(loaded, world.HeightsLoaded);
        }
        // Without a connection what was loaded once is enough
        world.HeightsFail = true;
        await using var again = new Station(world, folder);
        var next = await again.Ready();
        await Station.Until(next, view => view.GetProperty("area").GetProperty("hidden").GetDouble() > 0.4, "from the folder");
    }

    [Fact]
    public async Task Where_there_are_no_heights_it_is_told()
    {
        await using var station = new Station(Flying());
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        var view = await Station.Until(client, view => view.GetProperty("area").GetProperty("note").GetString()?.Contains("keine Höhendaten") == true, "told");
        Assert.Equal(0, view.GetProperty("area").GetProperty("hidden").GetDouble());
        await Station.Until(client, view => view.Seen() > 0.3, "and seen all the same");
    }

    [Theory]
    [InlineData("side", 5, "Feldgröße")]
    [InlineData("needed", 2, "Strenge")]
    [InlineData("watching", "7", "welches Bild")]
    [InlineData("since", 4e9, "Zukunft")]
    [InlineData("since", 1e9, "drei Tage")]
    public async Task Nonsense_is_refused(string name, object value, string text)
    {
        await using var station = new Station();
        var client = await station.Ready();
        Assert.Contains(text, await client.PutAsJsonAsync("/api/search", station.Input().With(name, value)).Refused());
    }

    [Fact]
    public async Task Impossible_areas_are_refused()
    {
        await using var station = new Station();
        var client = await station.Ready();
        async Task<string> Try(params double[][] area) => await client.PutAsJsonAsync("/api/search", station.Input().With("area", area)).Refused();
        Assert.Contains("3 bis", await Try(Station.Corner(0, 0), Station.Corner(100, 0)));
        Assert.Contains("kreuzen", await Try(Station.Corner(0, 0), Station.Corner(100, 100), Station.Corner(100, 0), Station.Corner(0, 100)));
        Assert.Contains("zu klein", await Try(Station.Corner(0, 0), Station.Corner(10, 0), Station.Corner(0, 10)));
        Assert.Contains("größer als", await Try(Station.Corner(0, 0), Station.Corner(20000, 0), Station.Corner(0, 20000)));
        Assert.Contains("gibt es nicht", await Try([200, 0], [1, 1], [2, 2]));
        // Without an area only what was seen
        await client.Put("/api/search", station.Input().With("area", null));
        Assert.Equal(JsonValueKind.Null, (await client.Get("/api/search")).GetProperty("area").ValueKind);
    }
}
