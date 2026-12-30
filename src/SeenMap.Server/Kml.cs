using System.Globalization;
using System.Xml.Linq;
using SeenMap.Core;

namespace SeenMap.Server;

/// <summary>Polygons as KML, for UAV-BOS and as a file for other maps.</summary>
public static class Kml
{
    public static string Write(string name, IEnumerable<Shape> shapes)
    {
        XNamespace kml = "http://www.opengis.net/kml/2.2";
        XElement Ring(IReadOnlyList<GeoPoint> ring) => new(kml + "LinearRing", new XElement(kml + "coordinates",
            string.Join(' ', ring.Append(ring[0]).Select(point => string.Create(CultureInfo.InvariantCulture, $"{point.Longitude:F6},{point.Latitude:F6}")))));
        // Colours are written alpha, blue, green, red
        static string Colour(string colour, double opacity) => $"{(int)Math.Round(opacity * 255):x2}{colour[5..7]}{colour[3..5]}{colour[1..3]}";
        var document = new XElement(kml + "kml", new XElement(kml + "Document", new XElement(kml + "name", name), shapes.Select(shape => new XElement(kml + "Placemark",
            new XElement(kml + "name", shape.Title), new XElement(kml + "description", shape.Description),
            new XElement(kml + "Style", new XElement(kml + "LineStyle", new XElement(kml + "color", Colour(shape.Colour, 1)), new XElement(kml + "width", shape.Weight)), new XElement(kml + "PolyStyle", new XElement(kml + "color", Colour(shape.Colour, shape.Fill)))),
            new XElement(kml + "Polygon", new XElement(kml + "outerBoundaryIs", Ring(shape.Ring)))))));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + document.ToString(SaveOptions.DisableFormatting);
    }
}
