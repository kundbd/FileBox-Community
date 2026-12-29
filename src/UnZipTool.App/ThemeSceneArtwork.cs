using System.Windows;
using System.Windows.Media;

namespace UnZipTool.App;

/// <summary>Local vector backdrops shared by the workspace, the bottom dock and secondary windows.</summary>
internal static class ThemeSceneArtwork
{
    private static readonly Lazy<DrawingImage> OfficeDay = new(() => Draw(false, false));
    private static readonly Lazy<DrawingImage> OfficeNight = new(() => Draw(false, true));
    private static readonly Lazy<DrawingImage> TideDay = new(() => Draw(true, false));
    private static readonly Lazy<DrawingImage> TideNight = new(() => Draw(true, true));

    internal static DrawingImage Office(bool dark) => dark ? OfficeNight.Value : OfficeDay.Value;
    internal static DrawingImage Tide(bool dark) => dark ? TideNight.Value : TideDay.Value;

    // The extra vertical space lets the dock sample a continuation of the same scene.
    private static readonly Rect Frame = new(0, 0, 1536, 1136);

    private static DrawingImage Draw(bool tide, bool dark)
    {
        var group = new DrawingGroup { ClipGeometry = new RectangleGeometry(Frame) };
        using (var context = group.Open())
        {
            if (tide) DrawTide(context, dark);
            else DrawOffice(context, dark);
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static Color Tone(uint value) =>
        Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    private static SolidColorBrush Ink(uint color) => new(Tone(color));
    private static LinearGradientBrush Gradient(uint first, uint second, double angle = 90) =>
        new(Tone(first), Tone(second), angle);

    private static void Glow(DrawingContext dc, double x, double y, double rx, double ry, uint color)
    {
        var core = Tone(color);
        var end = core;
        end.A = 0;
        var glow = new RadialGradientBrush(core, end);
        dc.DrawEllipse(glow, null, new Point(x, y), rx, ry);
    }

    private static void DrawOffice(DrawingContext dc, bool dark)
    {
        var sky = dark ? Gradient(0xFF131934u, 0xFF395279u, 120) : Gradient(0xFFD6E6FFu, 0xFFF6F6FFu, 112);
        dc.DrawRectangle(sky, null, Frame);
        Glow(dc, 760, 257, 860, 435, dark ? 0x644AA6FBu : 0xFFFFFFFFu);
        Glow(dc, 1450, 566, 470, 410, dark ? 0x7F796EBBu : 0xFFC3D8F9u);

        // Distant buildings sit beyond soft, luminous window frames.
        for (int i = 0; i < 24; i++)
        {
            var top = 385 + i * 83 % 184;
            dc.DrawRoundedRectangle(Gradient(dark ? 0x55324F7Au : 0x378DAAD3u, 0x0082ADE0u), null,
                new Rect(i * 68 - 25, top, 96, 320), 10, 10);
        }
        foreach (var x in new[] { 142, 432, 804, 1178, 1496 })
        {
            Glow(dc, x + 18, 370, 63, 984, dark ? 0x76203459u : 0x66A0B9E2u);
            Glow(dc, x, 340, 47, 986, dark ? 0x6434507Fu : 0xFFFFFFFFu);
            dc.DrawRectangle(Gradient(dark ? 0xB11D2B46u : 0xA5FFFFFFu, dark ? 0x52212D51u : 0x7CDAE8FCu, 0),
                null, new Rect(x - 10, 0, 25, 690));
        }
        foreach (var y in new[] { 295, 631 })
        {
            Glow(dc, 760, y, 1860, 37, dark ? 0x58101B35u : 0xFFFFFFFFu);
            dc.DrawRectangle(Ink(dark ? 0x4416213Bu : 0x6AFFFFFFu), null, new Rect(0, y - 6, 1536, 12));
        }

        dc.DrawRectangle(Gradient(dark ? 0xFF2C3859u : 0xFFF6F9FFu, dark ? 0xFF121932u : 0xFFC3D4F0u),
            null, new Rect(0, 665, 1536, 471));
        dc.DrawRectangle(Gradient(dark ? 0x850C1630u : 0x7DB3C9EBu, 0x00000000u), null, new Rect(0, 665, 1536, 38));
        for (var i = 0; i < 6; i++)
        {
            var x = 100 + i * 309;
            var offset = (x - 900) * .54;
            dc.DrawLine(new Pen(Ink(dark ? 0x27496D91u : 0x3CFFFFFFu), 3), new Point(x, 665), new Point(x + offset, 1136));
        }
        Glow(dc, 864, 843, 810, 296, dark ? 0x453F6796u : 0xC4FFFFFFu);
        dc.DrawGeometry(Gradient(dark ? 0x151194DDu : 0x75FFFFFFu, 0x00FFFFFFu), null,
            Geometry.Parse("M530 665H863L293 1136H0Z M931 665H1170L765 1136H393Z"));
        DrawPlant(dc, dark);
        for (var i = 0; i < 21; i++)
        {
            var r = 10 + i * 27 % 43;
            Glow(dc, (i * 457 + 66) % 1536, (i * 167 + 137) % 632, r, r,
                dark ? 0x76FFCF9Du : 0xE6FFFFFFu);
        }
    }

    private static void DrawPlant(DrawingContext dc, bool dark)
    {
        Glow(dc, 87, 782, 157, 29, dark ? 0x89081524u : 0x977185ABu);
        var stem = new Pen(Ink(dark ? 0x80457980u : 0x80719B93u), 5);
        foreach (var (x, y, angle) in new[] {
            (36, 371, -27), (159, 400, 27), (-14, 484, -55), (222, 463, 53),
            (55, 526, -16), (178, 556, 45), (-9, 593, -57), (110, 470, 8) })
        {
            dc.DrawLine(stem, new Point(86, 701), new Point(x, y));
            dc.PushTransform(new RotateTransform(angle, x, y));
            Glow(dc, x, y, 64, 123, dark ? 0xDE317386u : 0xDD5D9D92u);
            Glow(dc, x - 8, y - 21, 40, 84, dark ? 0x8B62B39Au : 0xD4ACCC91u);
            dc.Pop();
        }
        dc.DrawGeometry(Gradient(dark ? 0xFF6686A6u : 0xFFFAFCFFu, dark ? 0xFF233C61u : 0xFFA4BCD8u, 20), null,
            Geometry.Parse("M14 640Q86 652 158 640L139 765Q132 785 86 785Q40 785 33 765Z"));
        dc.DrawEllipse(Ink(dark ? 0xFF3B5C79u : 0xFF91AECBu), new Pen(Ink(dark ? 0xFF819ABBu : 0xFFFDFEFFu), 6),
            new Point(86, 641), 72, 10);
    }

    private static void DrawTide(DrawingContext dc, bool dark)
    {
        var sky = Gradient(dark ? 0xFF071A35u : 0xFF80C2EEu, dark ? 0xFF376180u : 0xFFFFE1CAu);
        sky.GradientStops.Add(new GradientStop(Tone(dark ? 0xFF174878u : 0xFFC5EBFEu), .57));
        dc.DrawRectangle(sky, null, new Rect(0, 0, 1536, 584));
        Glow(dc, 900, 423, 279, 228, dark ? 0x6B8CC7FFu : 0xFFFFECD5u);
        dc.DrawEllipse(Ink(dark ? 0xFFEAF7FFu : 0xFFFFF8D9u), null, new Point(891, 432), 56, 56);
        dc.DrawGeometry(Ink(dark ? 0xC22A5478u : 0x7AA1B9D7u), null,
            Geometry.Parse("M0 584V467Q80 397 254 481T530 507Q676 474 826 562Q880 581 930 567Q1080 494 1272 496T1536 376V584Z"));
        dc.DrawGeometry(Ink(dark ? 0xDF133859u : 0x9481A6BEu), null,
            Geometry.Parse("M0 584V551Q155 481 323 554T691 568L765 583H1006Q1220 529 1340 493T1536 481V584Z"));
        dc.DrawRectangle(Gradient(dark ? 0xFF32678Eu : 0xFF7BCAD9u, dark ? 0xFF0C213Au : 0xFF4E9BC4u), null, new Rect(0, 584, 1536, 552));
        Glow(dc, 891, 606, 236, 190, dark ? 0x996FBEFEu : 0xE8FFF4DBu);
        for (var i = 0; i < 58; i++)
        {
            var y = 591 + i * 9;
            var x = i * 337 % 1521;
            dc.DrawLine(new Pen(Ink(0x48FFFFFFu), 2), new Point(x, y), new Point(x + 54 + i % 7 * 20, y));
        }
        for (int i = 0; i < 9; i++)
        {
            var y = 588 + i * 13;
            dc.DrawLine(new Pen(Ink(0x7DFFFFFFu), 3), new Point(846 + i * 29 % 37, y), new Point(914 + i * 19 % 36, y));
        }
    }
}
