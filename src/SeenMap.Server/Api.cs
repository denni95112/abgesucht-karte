using System.Reflection;
using SeenMap.Core;

namespace SeenMap.Server;

public sealed record PasswordBody(string? Password, string? Current);
public sealed record ConnectionBody(string? Url, string? Key);
public sealed record SearchBody(long? Id, long? Version, string? Name, double? Since, string? Watching, double? Needed, double[][]? Area, double? Side, double? Angle);
public sealed record DroneBody(bool? IsOut);
public sealed record TickBody(long? Id, long? Version, bool? Done, string? Note);
public sealed record DrawBody(string? Mission, bool? Fields, bool? Seen);

/// <summary>Something the user can correct.</summary>
public class InputException(string message) : Exception(message);

/// <summary>Somebody else was faster.</summary>
public sealed class ConflictException(string message) : InputException(message);

public static class Api
{
    public static readonly string Version = typeof(Api).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    private const int ShortestPassword = 8;
    private const int MostCorners = 200;
    private const double SmallestArea = 400; // square metres

    /// <summary>Why the program must not be stopped right now, null if it may.</summary>
    private static string? Busy(Database database) => database.First("SELECT COUNT(*) FROM search WHERE ended_at IS NULL", row => row.GetInt64(0)) == 0 ? null : "Es läuft eine Suche. Beende sie, bevor du aktualisierst.";

    public static void Map(WebApplication app)
    {
        var open = app.MapGroup("/api");
        open.MapGet("/session", (HttpContext context, Login login, Mode mode, Updates updates) => new { version = Version, demo = mode.IsDemo, setUp = mode.IsDemo || login.IsSetUp, loggedIn = mode.IsDemo || login.IsValid(context.User), hasUpdate = !mode.IsDemo && context.User.Identity?.IsAuthenticated == true && updates.HasNew });
        open.MapPost("/setup", async (PasswordBody body, Login login, HttpContext context) =>
        {
            if (login.IsSetUp) throw new InputException("Das Programm ist schon eingerichtet.");
            login.SetPassword(Long(body.Password));
            await login.SignIn(context);
        });
        open.MapPost("/login", async (PasswordBody body, Login login, HttpContext context) =>
        {
            if (login.Check(context.Connection.RemoteIpAddress?.ToString() ?? "", body.Password ?? "") is { } problem) throw new InputException(problem);
            await login.SignIn(context);
        });
        open.MapPost("/logout", (HttpContext context) => Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(context, Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme));

        open.MapGet("/beschaeftigt", (HttpContext context, Database database) => Updates.Busy(context, Busy(database)));

        var api = app.MapGroup("/api").RequireAuthorization();
        MapSearch(api);
        MapSettings(api);
        api.MapGet("/update", (Updates updates) => Results.Json(updates.View, Json.Options));
        // The restart takes a minute: never in the middle of an operation
        api.MapPost("/update", (UpdateBody body, Updates updates, Database database) => updates.Ask(body.Action, Busy(database)));
        app.Map("/api/{**rest}", () => Results.Json(new { error = "Diese Abfrage gibt es nicht." }, statusCode: 404));
    }

    private static string Long(string? password) => password is { Length: >= ShortestPassword } ? password : throw new InputException($"Das Passwort braucht mindestens {ShortestPassword} Zeichen.");
    private static double Between(double? value, double lowest, double highest, string name) =>
        value is { } number && double.IsFinite(number) && number >= lowest && number <= highest ? number : throw new InputException($"{name}: Erlaubt sind {lowest:0.##} bis {highest:0.##}.");
    /// <summary>One line without control characters: it also goes into KML and to UAV-BOS.</summary>
    private static string Short(string? text, int length)
    {
        var value = string.Concat((text ?? "").Where(letter => !char.IsControl(letter) && letter is not ('\uFFFE' or '\uFFFF'))).Trim();
        value = value[..Math.Min(length, value.Length)];
        // Half of an emoji is no text
        return string.Concat(value.EnumerateRunes().Where(rune => rune != System.Text.Rune.ReplacementChar)).Trim();
    }
    private static GeoPoint Place(double[]? value) => value is [var latitude, var longitude] && latitude is > -85 and < 85 && longitude is >= -180 and <= 180 ? new(latitude, longitude) : throw new InputException("Diesen Ort gibt es nicht.");

    private static void MapSearch(RouteGroupBuilder api)
    {
        api.MapGet("/search", (SearchService search, Drawer drawer) => Results.Json(search.View() is { } view ? view with { Drawing = drawer.View } : null));
        api.MapPut("/search", (SearchBody body, SearchService search, Clock clock) =>
        {
            var since = body.Since ?? clock.Now;
            if (since > clock.Now + 90) throw new InputException("Der Beginn liegt in der Zukunft.");
            // A search that runs longer can still be changed, as long as its beginning stays
            if (clock.Now - since > 3 * 86400 && search.Began != since) throw new InputException("Der Beginn liegt über drei Tage zurück.");
            IReadOnlyList<GeoPoint>? area = null;
            if (body.Area is { Length: > 0 } corners)
            {
                if (corners.Length is < 3 or > MostCorners) throw new InputException($"Das Suchgebiet braucht 3 bis {MostCorners} Ecken.");
                area = [.. corners.Select(Place)];
                var ring = area.Select(point => point.From(area[0])).ToList();
                if (Outline.IsCrossed(ring)) throw new InputException("Die Linien des Suchgebiets kreuzen sich. Zieh die Ecken zurecht oder lösche die letzte.");
                var size = Math.Abs(Outline.Size(ring));
                if (size < SmallestArea) throw new InputException("Das Suchgebiet ist zu klein. Tippe die Ecken weiter auseinander.");
                if (size > 20e6) throw new InputException("Das Suchgebiet ist größer als 20 km². Teile es auf.");
            }
            search.Set(new()
            {
                Name = Short(body.Name, 80), Since = Math.Min(since, clock.Now), Needed = body.Needed is null ? new Rules().Needed : Between(body.Needed, 0.3, 0.95, "Strenge"),
                Watching = Enum.TryParse<Watching>(body.Watching ?? "thermal", true, out var watching) && Enum.IsDefined(watching) ? watching : throw new InputException("Wähle, welches Bild ihr anseht."),
                Area = area, Side = Between(body.Side ?? 100, 25, 1000, "Feldgröße in Metern"), Angle = Between(body.Angle ?? 0, -90, 90, "Drehung")
            }, body.Id, body.Version, body.Since is null);
        });
        api.MapDelete("/search", (SearchService search) => search.End());
        api.MapPost("/search/reopen", (SearchService search) => search.Reopen());
        api.MapPut("/fields/{name}", (string name, TickBody body, SearchService search) => search.Mark(body.Id, body.Version, name, body.Done == true, Short(body.Note, 200)));
        api.MapPut("/drones/{id}", (string id, DroneBody body, SearchService search) => search.Leave(id[..Math.Min(100, id.Length)], body.IsOut == true));
        api.MapGet("/picture", (SearchService search) => search.Png() is { } png ? Results.Bytes(png, "image/png") : Results.NoContent());
        api.MapGet("/at", (double latitude, double longitude, SearchService search) => search.At(Place([latitude, longitude])));
        api.MapGet("/karte.kml", (SearchService search, Clock clock) =>
        {
            if (search.Shapes(500, 400) is not var (_, _, fields, seen, hidden, _)) throw new InputException("Es gibt noch nichts zu speichern.");
            var shapes = fields.Select(field => new Shape(Drawer.Title(field), field.Note, [.. field.Ring.Select(point => new GeoPoint(point[0], point[1]))],
                    Drawer.ColourOf(field), 0.12, 2))
                .Concat(seen.Select((ring, i) => new Shape($"Von Drohnen gesehen {i + 1}", "", ring, Drawer.Done, 0.3, 1)))
                .Concat(hidden.Select((ring, i) => new Shape($"Von oben nicht zu beurteilen {i + 1}", "Bäume, Büsche oder Gebäude. Höhendaten: LGLN (CC BY 4.0)", ring, Drawer.Hidden, 0.35, 1)));
            return Results.File(System.Text.Encoding.UTF8.GetBytes(Kml.Write($"Abgesucht, Stand {Clock.Day(clock.Now)} {Clock.TimeOfDay(clock.Now)} Uhr", shapes)), "application/vnd.google-earth.kml+xml", $"Abgesucht {Clock.Day(clock.Now)} {Clock.TimeOfDay(clock.Now).Replace(':', '-')}.kml");
        });

        api.MapGet("/missions", async (IUavBos uavBos, CancellationToken stop) =>
        {
            try
            {
                return await uavBos.Missions(stop);
            }
            catch (ServiceException error)
            {
                throw new InputException(error.Status == 403 ? "Dem Key fehlt das Recht missions:read." : $"{error.Message}.");
            }
        });
        api.MapGet("/areas", async (string mission, IUavBos uavBos, CancellationToken stop) =>
        {
            try
            {
                return (await uavBos.Areas(mission, stop)).Select(area =>
                {
                    var from = area.Ring[0];
                    var ring = area.Ring.Select(point => point.From(from)).ToList();
                    // Not more corners than can be taken: the finest that is enough
                    IReadOnlyList<Vec> simple = ring;
                    for (var metres = 1.0; simple.Count > MostCorners / 2 && metres < 1000; metres *= 1.5) simple = Outline.Simple(ring, metres);
                    return new { area.Name, size = Math.Abs(Outline.Size(ring)), ring = simple.Select(from.Move).Select(point => new[] { Math.Round(point.Latitude, 6), Math.Round(point.Longitude, 6) }).ToArray() };
                }).Where(area => area.size >= SmallestArea && area.ring.Length <= MostCorners).OrderByDescending(area => area.size).Take(50);
            }
            catch (ServiceException error)
            {
                throw new InputException(error.Status == 403 ? "Dem Key fehlt das Recht missions:read." : $"{error.Message}.");
            }
        });
        api.MapPut("/drawing", async (DrawBody body, Drawer drawer, CancellationToken stop) =>
        {
            try
            {
                await drawer.Start(body.Mission ?? "", body.Fields == true, body.Seen == true, stop);
            }
            catch (ServiceException error)
            {
                throw new InputException($"{error.Message}.");
            }
        });
        api.MapDelete("/drawing/left", (Drawer drawer) => drawer.Understood());
        api.MapDelete("/drawing", (bool? remove, Drawer drawer) => drawer.Stop(remove == true));
        api.MapGet("/options", (Clock clock, Mode mode) => new { now = clock.Now, example = mode.IsDemo ? Demo.Area.Select(point => new[] { point.Latitude, point.Longitude }) : null });
    }

    private static string Address(string text)
    {
        var address = text.Trim().TrimEnd('/');
        if (address.EndsWith("/v1")) address = address[..^3];
        if (address == "") return "";
        if (!address.Contains("://")) address = "https://" + address;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.UserInfo == "" && uri.Query == "" ? address : throw new InputException("Das ist keine gültige Adresse.");
    }

    private static void MapSettings(RouteGroupBuilder api)
    {
        // The key is only shown as "entered"
        api.MapGet("/settings", (SettingsStore settings) => new { settings.Current.UavBosUrl, hasUavBosKey = settings.Current.UavBosKey != "" });
        api.MapPut("/connection", (ConnectionBody body, SettingsStore settings, Mode mode) =>
        {
            if (mode.IsDemo) throw new InputException("In der Vorführung wird nichts gespeichert.");
            var address = Address(body.Url ?? "");
            settings.Update(current => current with
            {
                UavBosUrl = address,
                // A key belongs to its address
                UavBosKey = body.Key?.Trim() is { Length: > 0 } key ? key : address == current.UavBosUrl ? current.UavBosKey : ""
            });
        });
        api.MapPost("/connection/test", async (IUavBos uavBos, CancellationToken stop) =>
        {
            if (!uavBos.IsConfigured) throw new InputException("Trage zuerst Adresse und Key ein.");
            try
            {
                var drones = await uavBos.Drones(stop);
                return new { text = drones.Count == 1 ? "Verbunden, 1 Drohne gefunden." : $"Verbunden, {drones.Count} Drohnen gefunden." };
            }
            catch (ServiceException error)
            {
                throw new InputException(error.Status switch { 401 => "UAV-BOS lehnt den Key ab.", 403 => "Dem Key fehlt das Recht devices:read.", _ => $"{error.Message}." });
            }
        });
        api.MapPut("/password", async (PasswordBody body, Login login, HttpContext context, Mode mode) =>
        {
            if (mode.IsDemo) throw new InputException("In der Vorführung gibt es kein Passwort.");
            if (!login.IsPassword(body.Current ?? "")) throw new InputException("Das bisherige Passwort stimmt nicht.");
            login.SetPassword(Long(body.Password));
            await login.SignIn(context);
        });
    }
}
