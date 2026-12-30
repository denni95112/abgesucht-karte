using System.Net.Http.Json;
using System.Text.Json;
using SeenMap.Core;

namespace SeenMap.Server.Tests;

public class DrawingTests
{
    private static async Task<(Station Station, HttpClient Client)> Searching(World? world = null)
    {
        world ??= new();
        var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input());
        return (station, client);
    }

    private static Task Draw(HttpClient client, bool fields = true, bool seen = true, string mission = World.Mission) => client.Put("/api/drawing", new { mission, fields, seen });
    private static async Task<string> Told(HttpClient client) => (await client.Get("/api/search")).GetProperty("drawing") is { ValueKind: JsonValueKind.Object } drawing ? drawing.Text("text") : "";

    private static async Task Told(HttpClient client, string text)
    {
        for (var i = 0; i < 120; i++)
        {
            if ((await Told(client)).Contains(text)) return;
            await Task.Delay(100);
        }
        throw new TimeoutException($"{text}: {await Told(client)}");
    }

    /// <summary>Every part stands there exactly once.</summary>
    private static bool IsOnce(World world) => world.Map.Values.Select(element => element.Shape.Description[^14..]).Distinct().Count() == world.Map.Count;

    [Fact]
    public async Task Nothing_is_drawn_without_a_click_then_the_same_parts_are_changed()
    {
        var world = new World { Send = (_, time) => World.At(time, World.Line(time)) };
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input().With("since", World.Now));
        await Task.Delay(1500);
        Assert.Equal(0, world.Imports);
        Assert.Contains("läuft nicht mehr", await client.PutAsJsonAsync("/api/drawing", new { mission = "other", fields = true }).Refused());
        Assert.Contains("Wähle", await client.PutAsJsonAsync("/api/drawing", new { mission = World.Mission }).Refused());
        await Draw(client);
        await Told(client, "Übertragen, Stand");
        Assert.Equal(["A1: offen", "A2: offen", "A3: offen", "A4: offen", "B1: offen", "B2: offen", "B3: offen", "B4: offen"], world.Titles);
        Assert.All(world.Map.Values, element => Assert.Equal($"layer of {World.Mission}", element.Layer));
        var ids = world.Map.Keys.ToHashSet();
        // Somebody notices that the drone has already searched for ten minutes
        await client.Put("/api/search", station.Input().Of(await client.Get("/api/search")));
        await Station.Until(() => world.Titles.Count(title => title.Contains(" % gesehen")) == 8 && world.Titles.Contains("Von Drohnen gesehen"), "changed");
        await Station.Until(() => world.Map.Values.Count(element => element.Shape.Pattern == "diagonal") == 8, "striped");
        Assert.True(ids.IsSubsetOf(world.Map.Keys)); // the same elements
        Assert.Equal(9, world.Map.Count);
        Assert.True(IsOnce(world));
        // Ticked by hand
        await client.Tick("A1", "Trupp 2");
        await Station.Until(() => world.Titles.Contains("A1: abgesucht"), "ticked");
        // Somebody deletes a part in UAV-BOS: it comes back
        Assert.True(world.Map.TryRemove(world.Map.First(element => element.Value.Shape.Title.StartsWith("B1")).Key, out var _));
        await client.Tick("B1");
        await Station.Until(() => world.Titles.Contains("B1: abgesucht"), "drawn again");
        // The end of the search leaves the result, the next search does not touch it
        await client.Delete("/api/search");
        await Task.Delay(1200);
        var titles = world.Titles;
        await client.Put("/api/search", station.Input().With("since", World.Now));
        await Station.Until(() => Told(client).Result == "", "not chosen any more");
        Assert.Equal(titles, world.Titles);
        Assert.Equal(9, world.Map.Count);
    }

    [Fact]
    public async Task Gap_in_the_middle_is_never_drawn_as_seen()
    {
        // All around a square, the middle of it was never in the picture
        var world = new World();
        world.Send = (_, time) => (time * 4 % 480) switch
        {
            < 120 and var way => World.At(time, new(way - 60, 40)), < 240 and var way => World.At(time, new(60, way - 80)),
            < 360 and var way => World.At(time, new(300 - way, 160)), var way => World.At(time, new(-60, 520 - way))
        };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await client.Put("/api/search", station.Input().With("area", null).Of(await client.Get("/api/search")));
        await Station.Until(client, view => view.GetProperty("seenArea").GetDouble() > 10000, "seen");
        await Draw(client, fields: false);
        await Station.Until(() => world.Map.Count > 1, "cut in two");
        await Told(client, "Uhr.");
        await Task.Delay(1500);
        bool IsSeen(double east, double north) => world.Map.Values.Where(element => element.IsVisible).Any(element => Outline.Holds([.. element.Shape.Ring.Select(point => point.From(World.Home))], new(east, north)));
        Assert.True(IsSeen(0, 40) && IsSeen(60, 100) && IsSeen(0, 160) && IsSeen(-60, 100));
        Assert.False(IsSeen(0, 100) || IsSeen(20, 90) || IsSeen(-20, 110));
    }

    [Fact]
    public async Task Wood_lies_over_the_seen_area()
    {
        var world = new World { Send = (_, time) => World.At(time, World.Line(time)), Trees = place => place.Y > 100 };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Station.Until(client, view => view.GetProperty("area").GetProperty("hidden").GetDouble() > 0.4 && view.Seen() > 0.15, "both known");
        await Draw(client);
        await Station.Until(() => world.Titles.Contains("Von oben nicht zu beurteilen") && world.Titles.Contains("Von Drohnen gesehen"), "drawn");
        await Station.Until(() => world.Map.Values.Any(element => element.Shape is { Pattern: "grid", Title: "Von oben nicht zu beurteilen" }), "hatched");
        var wood = world.Map.Values.First(element => element.Shape.Title == "Von oben nicht zu beurteilen").Shape.Ring.Select(point => point.From(World.Home)).ToList();
        Assert.True(Outline.Holds(wood, new(0, 150)));
        Assert.False(Outline.Holds(wood, new(0, 50)));
        // The wood is not green below it either, and neither is the one beside the area
        await Station.Until(() => world.Map.Values.Any(element => element.Shape.Title == "Von Drohnen gesehen"), "seen");
        Assert.All(world.Map.Values.Where(element => element.IsVisible && element.Shape.Title == "Von Drohnen gesehen"), element =>
            Assert.All(new[] { 120, 150, 190, 210 }, north => Assert.False(Outline.Holds([.. element.Shape.Ring.Select(point => point.From(World.Home))], new(0, north)))));
        Assert.Contains("A1: Bäume und Gebäude, nur zu Fuß", world.Titles); // nothing was seen there
        Assert.All(world.Map.Values.Where(element => element.Shape.Title.Contains("zu Fuß")), element => Assert.Equal(Drawer.Hidden, element.Shape.Colour)); // not green
    }

    [Fact]
    public async Task Lost_answer_is_looked_up_and_nothing_stays_twice()
    {
        var world = new World { AnswerIsLost = TimeSpan.Zero };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Told(client, "antwortet nicht");
        await Told(client, "Übertragen, Stand");
        Assert.Equal((1, 8), (world.Imports, world.Map.Count));
        await client.Delete("/api/drawing?remove=true");
        await Station.Until(() => world.Map.IsEmpty && Told(client).Result == "", "removed");

        // It appears so late that everything was drawn a second time
        world.AnswerIsLost = TimeSpan.FromSeconds(4);
        await Draw(client);
        await Told(client, "Übertragen, Stand");
        Assert.Equal(8, world.Map.Count);
        await Station.Until(() => world.Map.Count == 16, "appears late");
        await Station.Until(() => world.Map.Count == 8 && IsOnce(world), "the second ones are gone");
    }

    [Fact]
    public async Task Click_during_a_drawing_counts()
    {
        var world = new World { DrawingTakes = TimeSpan.FromSeconds(2) };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Station.Until(() => world.Imports == 1, "on its way");
        await client.Delete("/api/drawing?remove=true");
        await Station.Until(() => world.Created == 8, "drawn all the same");
        await Station.Until(() => world.Map.IsEmpty && Told(client).Result == "", "and removed");
        // The other way: it stays as the result, and the next one takes it over
        await Draw(client);
        await Station.Until(() => world.Imports == 2, "on its way");
        await client.Delete("/api/drawing");
        await Station.Until(() => world.Map.Count == 8, "drawn");
        await Task.Delay(1500);
        Assert.Equal((8, ""), (world.Map.Count, await Told(client)));
        await Draw(client);
        await Told(client, "Übertragen, Stand");
        Assert.Equal((2, 8), (world.Imports, world.Map.Count));
    }

    [Fact]
    public async Task What_UAV_BOS_does_not_take_is_told_and_does_not_hold_up_the_rest()
    {
        var world = new World { NotTaken = "A2" };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Told(client, "1 Teil hat UAV-BOS nicht angenommen");
        Assert.Equal(7, world.Map.Count);
        var imports = world.Imports;
        await Task.Delay(2500);
        Assert.InRange(imports, 1, 3);
        Assert.Equal(imports, world.Imports);
        // Another mission, while the old one can not be changed any more
        world.RemovingFails = 403;
        await client.Delete("/api/drawing?remove=true");
        async Task<string> Left() => (await client.Get("/api/search")).GetProperty("drawing") is { ValueKind: JsonValueKind.Object } drawing ? drawing.GetProperty("left").GetString() ?? "" : "";
        await Station.Until(() => Left().Result.StartsWith("In Übung steht vielleicht noch ein Teil der alten Karte"), "told");
        (world.NotTaken, world.RemovingFails) = (null, null);
        await Draw(client, mission: World.Other);
        await Station.Until(() => world.Map.Values.Count(element => element.Mission == World.Other) == 8, "drawn there");
        // Told until somebody has read it, not only until the next click
        Assert.StartsWith("In Übung", await Left());
        await client.Delete("/api/drawing/left");
        Assert.Equal("", await Left());
    }

    // ---- Findings of the review on 2026-12-26 ----
    [Fact]
    public async Task Refused_change_leaves_nothing_old_behind()
    {
        var world = new World { Send = (_, time) => World.At(time, World.Line(time)) };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Station.Until(client, view => view.Seen() > 0.3, "seen");
        await Draw(client);
        await Station.Until(() => world.Titles.Count(title => title.Contains(" % gesehen")) == 8, "drawn");
        await Told(client, "Übertragen, Stand");
        // The beginning was wrong: nothing of it counts, but UAV-BOS takes no change
        world.ChangingFails = 422;
        world.Send = (_, _) => null;
        await client.Put("/api/search", station.Input().With("since", World.Now).Of(await client.Get("/api/search")));
        await Station.Until(() => world.Titles.Count(title => title.EndsWith(": offen")) == 8, "drawn anew");
        await Station.Until(() => !world.Map.Values.Any(element => element.IsVisible && element.Shape.Title.Contains("gesehen")), "nothing is seen there");
        Assert.Equal(8, world.Titles.Count);
    }

    [Fact]
    public async Task Field_with_a_gap_is_not_called_seen()
    {
        // One field of 400 m, line by line, and a piece of about 60 x 90 m is left out
        var world = new World();
        var begin = Math.Floor(World.Now / 2) * 2 - 6000;
        world.Send = (_, time) =>
        {
            var (line, along) = ((int)((time - begin) / 110), (time - begin) % 110 * 4 - 10);
            return time < begin || line is 6 or 7 && along is > 150 and < 260 ? null : line >= 14 ? World.At(time, Vec.Zero, 0) : World.At(time, new(10 + line * 30, along));
        };
        await using var station = new Station(world);
        var client = await station.Ready();
        double[][] square = [Station.Corner(0, 0), Station.Corner(400, 0), Station.Corner(400, 400), Station.Corner(0, 400)];
        await client.Put("/api/search", station.Input().With("since", begin).With("area", square).With("side", 400));
        var view = await Station.Until(client, view => view.Seen() > 0.95, "nearly all");
        Assert.NotEmpty(view.GetProperty("area").GetProperty("gaps").EnumerateArray());
        Assert.False(view.Field("A1").GetProperty("full").GetBoolean());
        await Draw(client, seen: false);
        await Station.Until(() => world.Titles.SequenceEqual(["A1: über 90 % gesehen"]), "not all of it");
        Assert.Contains("A1: über 90 % gesehen", await client.GetStringAsync("/api/karte.kml"));
    }

    [Fact]
    public async Task What_has_to_go_goes_whatever_is_clicked_afterwards()
    {
        var world = new World();
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Told(client, "Übertragen, Stand");
        // Away from the first mission, into the second one, and there it stays as the result
        world.RemovingFails = 500;
        world.RemovingFailsIn = World.Mission;
        await client.Delete("/api/drawing?remove=true");
        await Draw(client, mission: World.Other);
        await Station.Until(() => world.Map.Values.Count(element => element.Mission == World.Other) == 8, "the old mission does not hold it up");
        await Told(client, "In der vorigen Mission steht noch ein Teil");
        await client.Delete("/api/drawing");
        world.RemovingFails = null;
        await Station.Until(() => world.Map.Count == 8 && world.Map.Values.All(element => element.Mission == World.Other), "only the result is left");
        await Station.Until(() => Told(client).Result == "", "nothing to say any more");

        // Without an answer, removed at once, and it appears later
        world.AnswerIsLost = TimeSpan.FromSeconds(3);
        await Draw(client);
        await Station.Until(() => world.AnswerIsLost is null, "sent");
        await client.Delete("/api/drawing?remove=true");
        await Station.Until(() => world.Map.Values.Any(element => element.Mission == World.Mission), "appears");
        await Station.Until(() => world.Map.Values.All(element => element.Mission != World.Mission), "is found and removed");
    }

    // ---- Findings of the second review on 2026-12-26 ----
    /// <summary>Ticked by mistake, and just then the answer gets lost.</summary>
    [Fact]
    public async Task Tick_that_was_taken_back_does_not_stay_there()
    {
        var world = new World();
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Told(client, "Übertragen, Stand");
        world.ChangeAnswerIsLost = true;
        await client.Tick("B2");
        await Station.Until(() => !world.ChangeAnswerIsLost, "sent");
        Assert.Contains("B2: abgesucht", world.Titles);
        await client.Tick("B2", done: false);
        await Station.Until(() => world.Titles.Contains("B2: offen"), "taken back");
        await Told(client, "Übertragen, Stand");
        Assert.Equal(8, world.Map.Count);
    }

    [Fact]
    public async Task One_bad_part_does_not_take_the_others_with_it()
    {
        var world = new World { Bad = shape => shape.Title.StartsWith("A3") };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Station.Until(() => world.Map.Count == 7, "the others");
        await Told(client, "1 Teil hat UAV-BOS nicht angenommen, sie fehlen dort");
        Assert.Equal((7, true), (world.Map.Count, IsOnce(world)));
        // Looks different by now, and is taken
        world.Bad = null;
        await client.Tick("A3");
        await Station.Until(() => world.Titles.Contains("A3: abgesucht"), "tried again");
        // Nothing at all is taken: then nothing is told as transferred
        world.Bad = _ => true;
        await client.Delete("/api/drawing?remove=true");
        await Station.Until(() => world.Map.IsEmpty, "removed");
        await Draw(client);
        await Told(client, "Nichts übertragen. 8 Teile hat UAV-BOS nicht angenommen");
    }

    [Fact]
    public async Task One_broken_part_does_not_hold_up_the_others()
    {
        var world = new World { Breaks = "A1" };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Told(client, "Übertragen, Stand");
        foreach (var field in new[] { "A1", "B1", "B2", "B3", "B4", "A4" }) await client.Tick(field);
        await Station.Until(() => world.Titles.Count(title => title.EndsWith(": abgesucht")) == 5, "the others");
        await Told(client, "antwortet nicht. Dort steht der Stand von");
        world.Breaks = null;
        await Station.Until(() => world.Titles.Contains("A1: abgesucht"), "and this one afterwards");
        await Told(client, "Übertragen, Stand");
    }

    /// <summary>Left as the result, taken up again while UAV-BOS does not answer, and then it has to go.</summary>
    [Fact]
    public async Task What_was_left_there_before_goes_too()
    {
        var world = new World();
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Told(client, "Übertragen, Stand");
        await client.Delete("/api/drawing");
        await Task.Delay(1200);
        world.DrawingFails = 0;
        await client.Delete("/api/drawing?remove=true"); // nothing is chosen any more
        Assert.Equal(8, world.Map.Count);
        await Draw(client);
        await client.Delete("/api/drawing?remove=true");
        await Station.Until(() => world.Map.IsEmpty && Told(client).Result == "", "removed");
    }

    // ---- Findings of the third review on 2026-12-26 ----
    /// <summary>Ticked by mistake, left as the result, taken back, other fields, transferred again. One removal gets no answer, or only the seen areas are transferred.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Old_fields_go_when_the_map_is_taken_up_again(bool withFields, bool isLost)
    {
        var world = new World();
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Told(client, "Übertragen, Stand");
        await client.Tick("B3");
        await Station.Until(() => world.Titles.Contains("B3: abgesucht"), "ticked");
        await client.Delete("/api/drawing");
        await client.Tick("B3", done: false);
        await client.Put("/api/search", station.Input().With("side", 100).Of(await client.Get("/api/search")));
        await Task.Delay(1200);
        if (isLost) world.RemovingFails = 0;
        await Draw(client, fields: withFields);
        if (isLost)
        {
            await Told(client, "antwortet nicht");
            world.RemovingFails = null;
        }
        await Station.Until(() => world.Titles.SequenceEqual(withFields ? ["A1: offen", "A2: offen"] : []), "only the new ones");
        await Told(client, "Übertragen, Stand");
    }

    [Fact]
    public async Task Late_import_after_an_answered_one_is_found()
    {
        var world = new World { AnswerIsLost = TimeSpan.FromSeconds(5) };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Station.Until(() => world.Created == 8, "drawn the second time");
        await Told(client, "Übertragen, Stand");
        await client.Delete("/api/drawing?remove=true");
        await Station.Until(() => world.Map.IsEmpty, "removed");
        await Station.Until(() => world.Created == 16, "the first one appears");
        await Station.Until(() => world.Map.IsEmpty, "and is removed, too");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_that_can_not_be_removed_does_not_hold_up_the_others(bool isAll)
    {
        var world = new World { Send = (_, time) => World.At(time, World.Line(time)) };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Station.Until(client, view => view.Seen() > 0.3, "seen");
        await Draw(client);
        await Station.Until(() => world.Titles.Contains("Von Drohnen gesehen") && world.Titles.Count(title => title.Contains(" % gesehen")) == 8, "drawn");
        world.RemoveBreaks = isAll ? "A1" : "B1";
        world.Send = (_, _) => null;
        if (isAll) await client.Delete("/api/drawing?remove=true");
        // Larger fields, and nothing was seen since the new beginning
        else await client.Put("/api/search", station.Input().With("side", 100).With("since", World.Now).Of(await client.Get("/api/search")));
        await Station.Until(() => isAll ? world.Map.Count == 1 : !world.Titles.Contains("Von Drohnen gesehen") && world.Titles.Contains("A2: offen") && !world.Titles.Contains("B4: offen"), "the others");
        await Told(client, "antwortet nicht");
    }

    [Fact]
    public async Task What_was_understood_is_not_told_again_and_nothing_is_forgotten()
    {
        var world = new World();
        var (station, client) = await Searching(world);
        await using var _ = station;
        async Task<string> Left() => (await client.Get("/api/search")).GetProperty("drawing") is { ValueKind: JsonValueKind.Object } drawing ? drawing.GetProperty("left").GetString() ?? "" : "";
        foreach (var mission in new[] { World.Mission, World.Other })
        {
            world.RemovingFails = null;
            await Draw(client, mission: mission);
            await Station.Until(() => world.Map.Values.Count(element => element.Mission == mission) == 8, "drawn");
            await Told(client, "Übertragen, Stand");
            world.RemovingFails = 403;
            await client.Delete("/api/drawing?remove=true");
            await Station.Until(() => Left().Result.Contains(mission == World.Mission ? "Übung" : "Andere"), "told");
        }
        Assert.StartsWith("In Andere und in Übung steht vielleicht noch", await Left());
        await client.Delete("/api/drawing/left");
        // An import without an answer into a mission that is closed then
        (world.AnswerIsLost, world.RemovingFails) = (TimeSpan.FromSeconds(1), null);
        world.Map.Clear();
        await Draw(client);
        await Station.Until(() => world.AnswerIsLost is null, "sent");
        await client.Delete("/api/drawing?remove=true");
        world.RemovingFails = 403;
        await Station.Until(() => Left().Result != "", "told once");
        await Task.Delay(1500);
        await client.Delete("/api/drawing/left");
        await Task.Delay(5000);
        Assert.Equal("", await Left());
    }

    [Fact]
    public async Task Late_import_goes_when_another_mission_is_chosen()
    {
        var world = new World { AnswerIsLost = TimeSpan.FromSeconds(6) };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Station.Until(() => world.Created == 8, "drawn the second time");
        await Told(client, "Übertragen, Stand");
        await Draw(client, mission: World.Other);
        await Station.Until(() => world.Created == 24 && world.Map.Values.All(element => element.Mission == World.Other), "only in the other one");
        Assert.Equal(8, world.Map.Count);
    }

    /// <summary>UAV-BOS allows about 60 requests in a minute, and the drones need them, too.</summary>
    [Fact]
    public async Task Refused_map_is_not_tried_all_the_time()
    {
        var world = new World { Bad = _ => true };
        await using var station = new Station(world, budget: 28);
        var client = await station.Ready();
        await client.Put("/api/search", station.Input().With("side", 25));
        await Draw(client);
        await Told(client, "Nichts übertragen. 32 Teile hat UAV-BOS nicht angenommen");
        Assert.InRange(world.Imports, 3, 10);
        var before = world.Imports;
        await Task.Delay(3000);
        Assert.InRange(world.Imports, before, before + 1);
    }

    [Fact]
    public async Task Small_pieces_that_are_not_drawn_are_told()
    {
        // Eight places far from each other, 20 s each: too small to be drawn
        var world = new World();
        world.Send = (_, time) => (int)((time - world.Begin) / 40) is var i && i is >= 0 and < 8 && (time - world.Begin) % 40 < 20 ? World.At(time, new(i % 4 * 100, i / 4 * 150), height: 38) : null;
        var (station, client) = await Searching(world);
        await using var _ = station;
        await client.Put("/api/search", station.Input().With("area", null).Of(await client.Get("/api/search")));
        await Station.Until(client, view => view.GetProperty("seenArea").GetDouble() > 3000, "seen");
        await Draw(client, fields: false);
        await Told(client, "Kleine gesehene Stücke fehlen dort, zusammen ");
    }

    [Fact]
    public async Task Missing_right_is_told_and_drawn_as_soon_as_it_is_there()
    {
        var world = new World { DrawingFails = 403 };
        var (station, client) = await Searching(world);
        await using var _ = station;
        await Draw(client);
        await Told(client, "map_elements:write");
        await Task.Delay(5000); // more often than a part is tried
        world.DrawingFails = null;
        await Told(client, "Übertragen, Stand");
        Assert.Equal(8, world.Map.Count);
    }

    [Fact]
    public async Task Two_computers_draw_into_the_same_mission()
    {
        var world = new World();
        var (one, first) = await Searching(world);
        var (two, second) = await Searching(world);
        await using var _ = one;
        await using var __ = two;
        await Draw(first);
        await Draw(second);
        await Told(first, "Übertragen, Stand");
        await Told(second, "Übertragen, Stand");
        Assert.Equal(16, world.Map.Count);
        await first.Delete("/api/drawing?remove=true");
        await Station.Until(() => world.Map.Count == 8 && Told(first).Result == "", "only the own ones are removed");
        await Told(second, "Übertragen, Stand");
    }
}
