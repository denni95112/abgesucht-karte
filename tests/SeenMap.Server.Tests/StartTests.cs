using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SeenMap.Core;

namespace SeenMap.Server.Tests;

/// <summary>Findings of the third review on 2026-12-26: starts, heights and the clock.</summary>
public class StartTests
{
    [Fact]
    public async Task A_search_that_runs_for_days_can_still_be_changed()
    {
        await using var station = new Station(new World());
        var client = await station.Ready();
        var since = Math.Floor(World.Now - 3.2 * 86400);
        var search = station.Services.GetRequiredService<SearchService>();
        search.Set(new() { Since = since, Area = [.. Station.Square.Select(c => new GeoPoint(c[0], c[1]))], Side = 50 }, null, null);
        var view = await client.Get("/api/search");
        await client.Put("/api/search", station.Input().With("since", since).With("name", "Neuer Name").Of(view));
    }

    [Fact]
    public void Typed_beginning_after_the_start_stays()
    {
        var database = new Database(new(Directory.CreateTempSubdirectory("seen-test-").FullName));
        var clock = new Clock();
        var search = new SearchService(database, clock);
        // the computer is 26 h behind: the crew starts with "now", sees the wrong day and types the right time
        search.Set(new() { Since = clock.Now }, null, null, true);
        var right = clock.Now + 26 * 3600 - 300; // what a watch shows, minus 5 minutes
        search.Set(new() { Since = Math.Min(right, clock.Now) }, search.Current, 1);
        clock.Observe(DateTimeOffset.UtcNow.AddHours(26), TimeSpan.Zero);
        search.Settle();
        Assert.Equal(clock.Now, search.View()!.Input.Since, 400.0);
    }

    [Theory]
    [InlineData(26)]
    [InlineData(-2)]
    public void Search_that_ended_before_the_clock_was_right(double hours)
    {
        var database = new Database(new(Directory.CreateTempSubdirectory("seen-test-").FullName));
        var clock = new Clock();
        var search = new SearchService(database, clock);
        search.Set(new() { Since = clock.Now }, null, null, true);
        search.End();
        clock.Observe(DateTimeOffset.UtcNow.AddHours(hours), TimeSpan.Zero);
        search.Settle();
        var view = search.View()!;
        Assert.True(view.EndedAt >= view.Input.Since - 1, $"ended {(view.EndedAt - view.Input.Since) / 3600:F1} h after its beginning");
    }

    /// <summary>Program restarted before UAV-BOS told the time.</summary>
    [Fact]
    public void Restart_before_the_clock_was_right()
    {
        var database = new Database(new(Directory.CreateTempSubdirectory("seen-test-").FullName));
        var clock = new Clock();
        var search = new SearchService(database, clock);
        search.Set(new() { Since = clock.Now }, null, null, true);
        clock = new();
        search = new(database, clock);
        clock.Observe(DateTimeOffset.UtcNow.AddHours(26), TimeSpan.Zero);
        search.Settle();
        Assert.Equal(clock.Now, search.View()!.Input.Since, 60.0);
    }

    private sealed class Heights(Func<int, int, bool> fails) : IHeightSource
    {
        public List<(int, int)> Loaded = [];
        public Task<IReadOnlyList<HeightSource>> Find(GeoPoint low, GeoPoint high, CancellationToken stop)
        {
            var (a, b) = (Utm.From(low), Utm.From(high));
            var list = new List<HeightSource>();
            for (var e = (int)(a.X / 1000); e <= (int)(b.X / 1000); e++) for (var n = (int)(a.Y / 1000); n <= (int)(b.Y / 1000); n++) list.Add(new(e, n, 2021, "", ""));
            return Task.FromResult<IReadOnlyList<HeightSource>>(list);
        }
        public Task<HeightTile> Load(HeightSource s, CancellationToken stop)
        {
            if (fails(s.East, s.North)) throw new ServiceException("LGLN schickt etwas anderes als erwartet", 422);
            lock (Loaded) Loaded.Add((s.East, s.North));
            return Task.FromResult(new HeightTile(s.East, s.North, new short[250000], new short[250000]));
        }
    }

    private static Sample Ground(double time, GeoPoint place, double height = 0) => new(time, place.Latitude, place.Longitude, height, 0, 0, "53-0-0", 0, 1, 1, null, null);

    /// <summary>The file for the place of the start is broken, those of the area are fine.</summary>
    [Fact]
    public async Task Broken_file_at_the_start_does_not_take_the_trees_away()
    {
        var folder = new DataFolder(Directory.CreateTempSubdirectory("seen-test-").FullName);
        var search = new SearchService(new Database(folder), new Clock());
        var far = World.Home.Move(new(0, -3000));
        search.Set(new() { Since = World.Now - 100, Area = [.. Station.Square.Select(c => new GeoPoint(c[0], c[1]))], Side = 50 }, null, null);
        search.Know([new("a", "a", "")], null);
        search.Take(search.Current!.Value, search.Wanted!.Value.Since, "a", [Ground(World.Now - 60, far)]);
        var bad = Relief.TileOf(far);
        var surveyor = new Surveyor(search, new Heights((e, n) => (e, n) == bad), folder, NullLogger<Surveyor>.Instance);
        await surveyor.StartAsync(default);
        await Task.Delay(4000);
        await surveyor.StopAsync(default);
        var relief = typeof(SearchService).GetField("relief", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(search);
        Assert.True(relief is not null, $"no heights for the area: {search.View()!.Area!.Note}");
    }

    /// <summary>Eight square kilometres of starts inside of a large area, the ninth start outside.</summary>
    [Fact]
    public void Starts_inside_the_area_do_not_use_up_the_places()
    {
        var folder = new DataFolder(Directory.CreateTempSubdirectory("seen-test-").FullName);
        var search = new SearchService(new Database(folder), new Clock());
        search.Set(new() { Since = World.Now - 9000, Area = [.. new Vec[] { new(-2000, -2000), new(2000, -2000), new(2000, 2000), new(-2000, 2000) }.Select(World.Home.Move)], Side = 400 }, null, null);
        search.Know([new("a", "a", "")], null);
        var time = World.Now - 8000;
        foreach (var x in new[] { -1500, -500, 500, 1500 }) foreach (var y in new[] { -1500, 500 }) search.Take(search.Current!.Value, search.Wanted!.Value.Since, "a", [Ground(time += 300, World.Home.Move(new(x, y)))]);
        var far = World.Home.Move(new(0, -4500));
        search.Take(search.Current!.Value, search.Wanted!.Value.Since, "a", [Ground(time += 300, far)]);
        Assert.Contains(Relief.TileOf(far), search.Uncovered!.Value.Starts.Keys);
    }

    /// <summary>Everything for the area is on the disk. A drone starts in the next kilometre while the survey office does not answer, then the program is started again (or the area gets another corner).</summary>
    [Theory]
    [InlineData("nothing")]
    [InlineData("restart")]
    [InlineData("corner")]
    public async Task Known_heights_stay_when_those_of_a_start_can_not_be_loaded(string then)
    {
        var folder = new DataFolder(Directory.CreateTempSubdirectory("seen-test-").FullName);
        var search = new SearchService(new Database(folder), new Clock());
        var far = World.Home.Move(new(0, -3000));
        var square = Station.Square.Select(c => new GeoPoint(c[0], c[1])).ToList();
        var world = new World { Trees = place => place.X > 0 };
        search.Set(new() { Since = World.Now - 100, Area = square, Side = 50 }, null, null);
        search.Know([new("a", "a", "")], null);
        async Task Work()
        {
            var surveyor = new Surveyor(search, world, folder, NullLogger<Surveyor>.Instance);
            await surveyor.StartAsync(default);
            await Task.Delay(3000);
            await surveyor.StopAsync(default);
        }
        await Work();
        var before = search.View()!.Area!;
        Assert.True(before.Hidden > 0.3, "trees are known");
        world.HeightsFail = true;
        search.Take(search.Current!.Value, search.Wanted!.Value.Since, "a", [Ground(World.Now - 60, far)]);
        if (then == "restart") search = new(new Database(folder), new Clock());
        if (then == "corner") search.Set(new() { Since = search.View()!.Input.Since, Area = [square[0], square[1], square[2], square[3].Move(new(1, 0))], Side = 50 }, search.Current, 1);
        await Work();
        var after = search.View()!.Area!;
        Assert.True(after.Hidden > 0.3 && after.Note?.Contains("Bäume") != true, $"trees {before.Hidden:P0} before, {after.Hidden:P0} now, note: {after.Note}");
    }

    /// <summary>What stands in the database survives, also in one of an earlier version.</summary>
    [Fact]
    public void Older_database_gets_the_new_column()
    {
        var folder = new DataFolder(Directory.CreateTempSubdirectory("seen-test-").FullName);
        var database = new Database(folder);
        database.Execute("ALTER TABLE look DROP COLUMN level");
        var search = new SearchService(new Database(folder), new Clock());
        search.Set(new() { Since = World.Now - 100 }, null, null);
        Assert.True(search.Take(search.Current!.Value, search.Wanted!.Value.Since, "a", [World.At(World.Now - 50, Vec.Zero) with { Level = 93.5 }]));
        _ = new SearchService(new Database(folder), new Clock());
    }

    /// <summary>Somebody goes back to the area of before while the program runs.</summary>
    [Fact]
    public async Task Trees_come_back_with_an_area_of_before()
    {
        var folder = new DataFolder(Directory.CreateTempSubdirectory("seen-test-").FullName);
        var search = new SearchService(new Database(folder), new Clock());
        var square = Station.Square.Select(c => new GeoPoint(c[0], c[1])).ToList();
        var world = new World { Trees = place => place.X > 0 };
        search.Set(new() { Since = World.Now - 100, Area = square, Side = 50 }, null, null);
        var surveyor = new Surveyor(search, world, folder, NullLogger<Surveyor>.Instance);
        await surveyor.StartAsync(default);
        await Station.Until(() => search.View()!.Area!.Hidden > 0.3, "trees");
        search.Set(new() { Since = search.View()!.Input.Since, Area = null }, search.Current, 1);
        search.Set(new() { Since = search.View()!.Input.Since, Area = square, Side = 50 }, search.Current, 2);
        await Station.Until(() => search.View()!.Area!.Hidden > 0.3 && search.View()!.Area!.Note is null, "trees again");
        await surveyor.StopAsync(default);
    }
}
