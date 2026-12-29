using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace UnZipTool.App.Controls;

/// <summary>Embedded 24-unit line icons. Only navigation controls draw the movable marker.</summary>
internal static class BoxDotArtwork
{
    internal sealed record Glyph(Geometry Outline, EllipseGeometry? Marker);

    private static readonly Lazy<IReadOnlyDictionary<string, Glyph>> Sprite = new(Load);
    internal static IReadOnlyDictionary<string, Glyph> Icons => Sprite.Value;

    private static IReadOnlyDictionary<string, Glyph> Load()
    {
        const string resource = "UnZipTool.App.Assets.BoxDot.filebox-icons.svg";
        using var stream = typeof(BoxDotArtwork).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing resource {resource}.");
        XNamespace svg = "http://www.w3.org/2000/svg";
        return XDocument.Load(stream).Descendants(svg + "symbol").ToDictionary(
            symbol => symbol.Attribute("id")!.Value[2..],
            symbol =>
            {
                var outline = Geometry.Parse(symbol.Element(svg + "path")!.Attribute("d")!.Value);
                outline.Freeze();
                EllipseGeometry? marker = null;
                if (symbol.Element(svg + "circle") is { } dot)
                {
                    var center = new Point((double)dot.Attribute("cx")!, (double)dot.Attribute("cy")!);
                    var radius = (double)dot.Attribute("r")!;
                    marker = new EllipseGeometry(center, radius, radius);
                    marker.Freeze();
                }
                return new Glyph(outline, marker);
            }, StringComparer.Ordinal);
    }

    private static string Map(string kind) => kind switch
    {
        "Create" => "pack",
        "Document" => "docs",
        "Image" => "images",
        "Records" => "history",
        "Appearance" => "theme",
        "Assistant" => "suggest",
        _ => kind.ToLowerInvariant()
    };

    internal static Pen Stroke(Brush brush, double width) => new(brush, width)
    {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };

    internal static void Draw(DrawingContext context, string kind, Brush ink, Brush accent,
        bool navigation, bool selected, double hover)
    {
        var glyph = Icons.TryGetValue(Map(kind), out var icon) ? icon : Icons["file"];
        context.DrawGeometry(null, Stroke(ink, 1.75), glyph.Outline);
        if (!navigation || glyph.Marker is not { } marker) return;
        var amount = selected ? 1 : Math.Clamp(hover, 0, 1);
        context.PushTransform(new TranslateTransform(1.2 * amount, -0.8 * amount));
        context.DrawGeometry(Blend(ink, accent, amount), null, marker);
        context.Pop();
    }

    private static Brush Blend(Brush from, Brush to, double amount)
    {
        if (amount <= 0) return from;
        if (amount >= 1 || from is not SolidColorBrush a || to is not SolidColorBrush b) return to;
        byte Mix(byte x, byte y) => (byte)Math.Round(x + (y - x) * amount);
        var result = new SolidColorBrush(Color.FromArgb(Mix(a.Color.A, b.Color.A),
            Mix(a.Color.R, b.Color.R), Mix(a.Color.G, b.Color.G), Mix(a.Color.B, b.Color.B)));
        result.Freeze();
        return result;
    }
}
