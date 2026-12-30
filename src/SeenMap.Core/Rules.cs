namespace SeenMap.Core;

/// <summary>How well a place was seen.</summary>
public enum Level : byte
{
    None,
    /// <summary>It was in the picture, but too far away, too flat, too short or not certainly on the screen.</summary>
    Faint,
    /// <summary>Whoever watched the picture would probably have found a person who lies there in the open.</summary>
    Seen
}

/// <summary>Which picture the crew watches. DJI does not tell it, so the crew says it.</summary>
public enum Watching { Thermal, Visible, Both }

/// <summary>
/// From when on a place counts as seen. "It was in the picture" is not enough (Morse, Engh, Goodrich 2010): pixels, angle and
/// time count, and every one of them can only make it worse. Unknown always counts as not seen: a gap that is shown costs
/// minutes, one that is hidden can cost a life. Reasons and sources: docs/GRUNDLAGEN.md.
/// </summary>
/// <param name="Needed">Chance to notice somebody who lies there in the open, 0 to 1, from which on it is seen.</param>
public sealed record Rules(double Needed = 0.63)
{
    /// <summary>Width of a person who lies on the ground, metres.</summary>
    public const double Person = 0.5;
    /// <summary>
    /// Pixels across a person. Thermal: 7 (7 cm in a pixel) is what fawn rescue and research ask for, below 2 nobody notices
    /// anything. The visible picture needs far more, since a person does not stand out from the ground: 2.5 and 10 cm in a pixel.
    /// </summary>
    public static double FewestPixels(bool isThermal) => isThermal ? 2 : 5;
    private static double EnoughPixels(bool isThermal) => isThermal ? 7 : 20;
    /// <summary>Angle above the ground under which a place is seen, degrees. Flat, grass and ditches hide a person.</summary>
    public const double Flattest = 10, Steep = 60;
    /// <summary>With the best view 63 % are noticed after so many seconds: 1 - exp(-t / 5).</summary>
    public const double Seconds = 5;
    /// <summary>Part of the picture from the middle that counts, at its edge nobody looks.</summary>
    public const double Middle = 0.9;
    /// <summary>While the visible camera is zoomed in further than this, nobody watches the thermal picture beside it for certain.</summary>
    public const double Zoomed = 3;

    /// <summary>So much a second in this view counts, 0 to 1.</summary>
    public static double Weight(double pixels, double angle, bool isThermal) =>
        Math.Clamp((pixels - FewestPixels(isThermal)) / (EnoughPixels(isThermal) - FewestPixels(isThermal)), 0, 1) * Math.Clamp((angle - Flattest) / (Steep - Flattest), 0, 1);

    /// <summary>Chance from the collected seconds.</summary>
    public static double Chance(double seconds) => 1 - Math.Exp(-seconds / Seconds);

    /// <summary>The other way round.</summary>
    public double NeededSeconds { get; } = -Math.Log(1 - Math.Clamp(Needed, 0.05, 0.99)) * Seconds;
}
