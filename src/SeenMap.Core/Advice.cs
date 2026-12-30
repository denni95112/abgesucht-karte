namespace SeenMap.Core;

/// <summary>How well does the drone search right now, and what would make it better? One thing at a time, the most important first.</summary>
/// <param name="IsGood">What it sees counts well.</param>
public sealed record Advice(bool IsGood, string Text)
{
    private const double GoodWeight = 0.45;

    /// <param name="speed">Over the ground, m/s.</param>
    public static Advice Of(CameraType camera, Look look, double height, double speed, Watching watching, bool isDark, Rules rules)
    {
        if (height < 3) return new(false, "am Boden");
        var isThermal = watching != Watching.Visible && camera.Thermal is not null;
        if (!isThermal && isDark) return new(false, watching == Watching.Visible ? "zu dunkel: Das Tageslichtbild zählt nur schwach" : "keine Wärmebildkamera, und es ist dunkel");
        // Whoever looks at both and zooms in searches with the visible picture, as long as it is light
        var isZoomed = isThermal && !(look.VisibleZoom <= Rules.Zoomed);
        if (isZoomed && watching == Watching.Both && !isDark && !double.IsNaN(look.VisibleZoom)) isThermal = false;
        else if (isZoomed)
            return new(false, double.IsNaN(look.VisibleZoom) ? "Tageslicht-Zoom unbekannt: Das Wärmebild zählt nur schwach" : "Tageslicht-Zoom an: Das Wärmebild zählt nur schwach");
        var (lens, zoom) = isThermal ? (camera.Thermal!, look.ThermalZoom) : (camera.Visible, look.VisibleZoom);
        var view = new View(look, lens, zoom, height);
        if (view.Middle is not { } middle || view.At(middle) is not { } spot || spot.Angle < 25) return new(false, "Blick zu flach: Kamera steiler nach unten");
        var pixels = spot.PixelsPerMetre * Rules.Person;
        if (pixels < 2 * Rules.FewestPixels(isThermal)) return new(false, isThermal ? $"zu weit weg für das Wärmebild: höchstens {Farthest(lens, zoom):F0} m Abstand" : "zu weit weg: tiefer fliegen oder heranzoomen");
        var weight = Rules.Weight(pixels, spot.Angle, isThermal);
        // At this speed a place is just long enough in the picture when the drone flies over it once
        var (near, far) = view.Edges(Rules.Middle);
        var ahead = double.IsNaN(look.Heading) ? new Vec(0, 1) : Vec.Towards(look.Heading);
        const int parts = 12;
        var good = Enumerable.Range(0, parts).Sum(i => view.At(look.Place + ahead * (near + (far - near) * (i + 0.5) / parts)) is { } place ? Rules.Weight(place.PixelsPerMetre * Rules.Person, place.Angle, isThermal) : 0) * (far - near) / parts;
        var fastest = good / rules.NeededSeconds;
        if (speed > 1 && speed > fastest && fastest >= 2) return new(false, $"zu schnell: höchstens {Math.Floor(fastest):F0} m/s");
        return weight >= GoodWeight && (speed <= 1 || speed <= fastest) ? new(true, "zählt gut") : !isThermal && look.VisibleZoom > 1.5 && weight >= GoodWeight ? new(false, "zu schnell für diesen Zoom: langsamer oder herauszoomen") : spot.Angle < 45 ? new(false, "zählt langsam: steiler nach unten schauen") : new(false, "zählt langsam: näher heran");
    }

    /// <summary>Distance with 5 pixels across a person, rounded down to 5 m.</summary>
    private static double Farthest(Lens lens, double zoom) => Math.Floor(lens.Pixels(zoom) / (2 * lens.Side(zoom)) * Rules.Person / 5 / 5) * 5;
}
