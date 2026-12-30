using System.Net;
using System.Text;
using System.Text.Json;
using SeenMap.Core;

namespace SeenMap.Server.Tests;

/// <summary>What really goes to UAV-BOS and what comes back, as openapi.json describes it.</summary>
public class UavBosTests
{
    private sealed class Api(Func<HttpRequestMessage, string, object?> answer) : HttpMessageHandler
    {
        public List<(string Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(stop);
            Requests.Add(($"{request.Method} {request.RequestUri!.PathAndQuery}", body));
            Assert.Equal("key", request.Headers.GetValues("X-API-Key").Single());
            var value = answer(request, body);
            return value is HttpStatusCode status ? new(status) : new(HttpStatusCode.OK) { Content = new StringContent(value as string ?? JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
        }
    }

    private static UavBos Client(Api api)
    {
        var settings = new SettingsStore(new(new(Directory.CreateTempSubdirectory("seen-test-").FullName)));
        settings.Update(current => current with { UavBosUrl = "http://uav-bos.test", UavBosKey = "key" });
        return new(new(api), settings, new());
    }

    [Fact]
    public async Task Samples_come_in_pages_and_the_newest_first()
    {
        const string sample = """
            {"recorded_at":"2026-12-01T10:00:0X.500Z","position":{"latitude":53.4,"longitude":7.2},"altitude":{"height_m":48.5,"elevation_m":50},"speed":{"horizontal_mps":4.2},
             "attitude":{"heading_deg":-90,"pitch_deg":1,"roll_deg":0},"gimbals":[{"payload_index":"53-0-0","pitch_deg":-75,"roll_deg":0,"yaw_deg":-85,"zoom_factor":5,"thermal_zoom_factor":1,"laser_target":{"distance_m":51.2,"latitude":53.4,"longitude":7.1998}}]}
            """;
        const string empty = """{"recorded_at":"2026-12-01T10:00:01Z","position":null,"altitude":{},"speed":null,"attitude":null,"gimbals":null}""";
        var api = new Api((request, _) => request.RequestUri!.Query.Contains("offset=0")
            ? $$$"""{"data":[{{{sample.Replace('X', '4')}}},{{{sample.Replace('X', '2')}}}],"page":{"has_more":true}}""" : $$$"""{"data":[{{{empty}}}],"page":{"has_more":false}}""");
        var samples = await Client(api).History("drone 1", 1796118000, 1796119000, default);
        Assert.Equal(2, api.Requests.Count);
        Assert.StartsWith("GET /v1/devices/drone%201/telemetry/history?start=2026-12-01T09:40:00Z&end=2026-12-01T09:56:40Z&limit=10000&offset=0", api.Requests[0].Request);
        Assert.Equal([1.0, 2.5, 4.5], samples.Select(item => item.Time - 1796119200));
        Assert.Equal(new(1796119202.5, 53.4, 7.2, 48.5, 4.2, -90, "53-0-0", -75, 5, 1, 51.2, new GeoPoint(53.4, 7.1998), samples[1].Level), samples[1]);
        Assert.Equal((null, null, null), (samples[0].Place, samples[0].Payload, samples[0].Pitch));
    }

    [Fact]
    public async Task Change_of_a_part_has_one_closed_ring()
    {
        var api = new Api((_, body) => body.Contains("gone") ? HttpStatusCode.NotFound : new { data = new { } });
        var client = Client(api);
        Assert.True(await client.Change("m", "e", new("A1: offen", "Text", [new(53.1, 7.1), new(53.2, 7.1), new(53.2, 7.3)], "#0a7d58", 0.3, 2, "diagonal"), default));
        Assert.Equal("PATCH /v1/missions/m/map-elements/e", api.Requests[0].Request);
        Assert.Equal("""{"title":"A1: offen","description":"Text","is_visible":true,"style":{"color":"#0a7d58","fill_color":"#0a7d58","fill_opacity":0.3,"weight":2,"fill_pattern":"diagonal"},"geometry":{"type":"Polygon","coordinates":[[[7.1,53.1],[7.1,53.2],[7.3,53.2],[7.1,53.1]]]}}""", api.Requests[0].Body);
        await client.Change("m", "e", null, default);
        Assert.Equal("""{"is_visible":false}""", api.Requests[1].Body);
        Assert.False(await client.Change("m", "e", new("gone", "", [new(53.1, 7.1), new(53.2, 7.1), new(53.2, 7.3)], "#0a7d58", 0.3, 2), default));
    }

    [Fact]
    public async Task Areas_of_others_can_be_the_search_area()
    {
        var api = new Api((_, _) => """
            {"data":[
              {"id":"1","title":"Suchsektor B","description":null,"is_visible":true,"is_active":true,"geometry":{"type":"Polygon","coordinates":[[[7.1,53.1],[7.1,53.2],[7.3,53.2],[7.1,53.1]]]}},
              {"id":"2","title":null,"name":"Kreis","is_visible":true,"radius_m":300,"geometry":{"type":"Point","coordinates":[7.2,53.4]}},
              {"id":"3","title":"A1: offen","description":"[AK-12345678-FA1]","is_visible":true,"geometry":{"type":"Polygon","coordinates":[[[7.1,53.1],[7.1,53.2],[7.3,53.2],[7.1,53.1]]]}},
              {"id":"4","title":"Marker","is_visible":true,"radius_m":null,"geometry":{"type":"Point","coordinates":[7.2,53.4]}},
              {"id":"5","title":"Verborgen","is_visible":false,"geometry":{"type":"Polygon","coordinates":[[[7.1,53.1],[7.1,53.2],[7.3,53.2],[7.1,53.1]]]}},
              {"id":"6","title":"Kaputt","is_visible":true,"geometry":{"type":"Polygon","coordinates":[[[7.1],["x",53.2],null]]}},
              {"id":"7","title":"Ohne","is_visible":true,"geometry":null}
            ],"page":{"has_more":false}}
            """);
        var areas = await Client(api).Areas("m", default);
        Assert.Equal(["Suchsektor B", "Kreis"], areas.Select(area => area.Name));
        Assert.Equal(3, areas[0].Ring.Count);
        Assert.Equal(300, areas[1].Ring[9].From(new(53.4, 7.2)).X, 1.0);
    }

    [Fact]
    public async Task Fine_outline_is_taken_with_fewer_corners()
    {
        var world = new World();
        world.Areas.Add(new("Ufer", [.. Enumerable.Range(0, 2000).Select(i => World.Home.Move(Vec.Towards(i * 0.18, 300 + i % 2)))]));
        // 1000 m long and less than a metre wide: it can not be made simpler, and it is no search area
        world.Areas.Add(new("Strich", [.. Enumerable.Range(0, 200).Select(i => World.Home.Move(new(i * 5, i % 2 * 0.1))), .. Enumerable.Range(0, 200).Select(i => World.Home.Move(new(1000 - i * 5, 0.9 + i % 2 * 0.1)))]));
        world.Areas.Add(new("Punkt", [.. new Vec[] { new(0, 0), new(5, 0), new(0, 5) }.Select(World.Home.Move)]));
        await using var station = new Station(world);
        var client = await station.Ready();
        var area = Assert.Single((await client.Get($"/api/areas?mission={World.Mission}")).EnumerateArray());
        var ring = area.GetProperty("ring");
        Assert.InRange(ring.GetArrayLength(), 20, 200);
        Assert.InRange(area.GetProperty("size").GetDouble(), 270000, 290000);
        await client.Put("/api/search", station.Input().With("area", ring));
        Assert.InRange((await client.Get("/api/search")).GetProperty("area").GetProperty("size").GetDouble(), 265000, 290000);
    }
}
