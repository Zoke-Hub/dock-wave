// Dock Wave · the accent colours of a cover: vivid ones with a real place in the picture, not skin tones or small logos.
// The Mac's Accents.swift with the same numbers (0.9.8). Needs: Rgb.
// Gives: Accents.Of (used by Cover.cs), OKColour (colours by lightness, vividness and hue).
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DockWave;

public static class Accents
{
    private const int W = 160, H = 90;
    private const int Bins = 72;                               // 5 degrees of hue each
    private readonly record struct Accent(double Hue, double Score, OKColour Colour, bool Skin);

    /// The cover's accent colours: three, left to right, the leading one in the middle. Vivid colours with a real place
    /// in the picture (a title, a neon sign, a jacket), not skin and other warm tones, and not a small logo. Worked out
    /// in OKLCH, where equal steps look equal, so red, yellow and green compete fairly. A picture with fewer accents is
    /// filled up with shades of its own.
    public static Rgb[] Of(Bitmap img)
    {
        var px = Pixels(img);
        var inBin = new List<OKColour>[Bins];
        for (int b = 0; b < Bins; b++) inBin[b] = new();
        double seen = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            var c = OKColour.From(px[i + 2] / 255.0, px[i + 1] / 255.0, px[i] / 255.0);        // BGRA in memory
            if (!(c.L > 0.12)) continue;                       // black bars and shadows say nothing
            seen++;
            if (c.Chroma > 0.02 && c.L > 0.25) inBin[Math.Min(Bins - 1, (int)(c.Hue / 360 * Bins))].Add(c);
        }
        if (!(seen > 0)) return Plain();

        // each hue with its neighbours (25 degrees in all): how much of the picture is vividly that colour, and how vivid
        var found = new List<Accent>();
        for (int b = 0; b < Bins; b++)
        {
            var near = Enumerable.Range(-2, 5).SelectMany(d => inBin[(b + d + Bins) % Bins]).OrderByDescending(c => c.Chroma).ToList();
            if (near.Count <= 12) continue;
            double top = near[near.Count / 20].Chroma;         // its vivid end, a few stray pixels aside
            var vivid = near.TakeWhile(c => c.Chroma > top * 0.6).ToList();      // that colour itself, without its dull surroundings
            double area = vivid.Count / seen;
            var mean = new OKColour(vivid.Average(c => c.L), vivid.Average(c => c.A), vivid.Average(c => c.B));
            double chroma = mean.Chroma, hue = mean.Hue;
            // a logo or a badge is no accent of the picture; a title may be small, if it is really vivid
            if (!(area > (chroma > 0.125 ? 0.004 : 0.012))) continue;
            // skin, hair, wood and warm light are in nearly every thumbnail: anything else comes first unless it is slight
            bool skin = (chroma < 0.15 && hue is >= 33 and <= 95) || (chroma < 0.11 && hue is >= 5 and <= 33);
            found.Add(new(hue, Math.Pow(area, 0.75) * Math.Pow(chroma, 1.6) * (skin ? 0.3 : 1), mean, skin));
        }

        var picks = new List<Accent>();
        foreach (var f in found.OrderByDescending(f => f.Score))
        {
            if (picks.Count == 3 || !(f.Score > (picks.Count > 0 ? picks[0].Score : 0) * 0.13)) break;
            if (picks.Count > 0 && (f.Skin || f.Colour.Chroma < 0.045)) continue;               // skin or a muddy tone is never a second colour
            if (picks.All(p => Math.Abs(Math.IEEERemainder(f.Hue - p.Hue, 360)) > 35)) picks.Add(f);
        }
        if (picks.Count == 0 || !(picks[0].Colour.Chroma > 0.03)) return Plain();
        var main = picks[0].Colour.Glowing;
        var left = picks.Count == 3 ? picks[1].Colour.Glowing : main.Moved(-0.14, 0.95);         // else a deeper shade of it
        var right = picks.Count == 1 ? main.Moved(0.12, 0.7) : picks[^1].Colour.Glowing;         // else a lighter one
        return new[] { left.Colour, main.Colour, right.Colour };
    }

    private static Rgb[] Plain() => new[] { Rgb.FromHex("C9D3DE"), Rgb.FromHex("F4F7FA"), Rgb.FromHex("C9D3DE") };   // no colour: soft whites

    /// The picture stretched to W × H, as premultiplied BGRA bytes (see-through parts count as black, as on the Mac).
    private static byte[] Pixels(Bitmap img)
    {
        using var small = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(small))
        using (var edge = new ImageAttributes())
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;     // CG's "medium" quality
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            edge.SetWrapMode(WrapMode.TileFlipXY);                           // no dark rim from beyond the picture's edge
            g.DrawImage(img, new Rectangle(0, 0, W, H), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, edge);
        }
        var px = new byte[W * H * 4];
        var data = small.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        for (int row = 0; row < H; row++) Marshal.Copy(data.Scan0 + row * data.Stride, px, row * W * 4, W * 4);
        small.UnlockBits(data);
        return px;
    }
}

/// A colour as lightness, and a and b (OKLab): its chroma is how vivid it is, its hue where on the wheel.
public readonly record struct OKColour(double L, double A, double B)
{
    public double Chroma => Math.Sqrt(A * A + B * B);
    public double Hue { get { double d = Math.Atan2(B, A) * 180 / Math.PI; return d < 0 ? d + 360 : d; } }

    /// from an sRGB colour, 0...1 per channel
    public static OKColour From(double r, double g, double b)
    {
        static double Lin(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        r = Lin(r); g = Lin(g); b = Lin(b);
        double x = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double y = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double z = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return new(0.2104542553 * x + 0.7936177850 * y - 0.0040720468 * z,
                   1.9779984951 * x - 2.4285922050 * y + 0.4505937099 * z,
                   0.0259040371 * x + 0.7827717662 * y - 0.8086757660 * z);
    }

    /// bright and vivid enough to read as light on a dark taskbar, its hue kept
    public OKColour Glowing
    {
        get
        {
            double k = Math.Max(Chroma * 1.15, Math.Min(0.13, Chroma * 2.2)) / Math.Max(Chroma, 0.001);
            return new(Math.Min(0.9, Math.Max(0.66, L)), A * k, B * k);
        }
    }
    public OKColour Moved(double l, double chroma) => new(Math.Min(0.95, Math.Max(0.5, L + l)), A * chroma, B * chroma);

    private (double r, double g, double b) Linear
    {
        get
        {
            double x = Math.Pow(L + 0.3963377774 * A + 0.2158037573 * B, 3), y = Math.Pow(L - 0.1055613458 * A - 0.0638541728 * B, 3);
            double z = Math.Pow(L - 0.0894841775 * A - 1.2914855480 * B, 3);
            return (4.0767416621 * x - 3.3077115913 * y + 0.2309699292 * z, -1.2684380046 * x + 2.6097574011 * y - 0.3413193965 * z,
                    -0.0041960863 * x - 0.7034186147 * y + 1.7076147010 * z);
        }
    }
    /// as a screen colour; one too vivid for the screen loses vividness, never its hue
    public Rgb Colour
    {
        get
        {
            static bool Outside(double v) => v < -0.001 || v > 1.001;
            static double Srgb(double v) { v = Math.Min(1, Math.Max(0, v)); return v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055; }
            var c = this; var v = c.Linear;
            while ((Outside(v.r) || Outside(v.g) || Outside(v.b)) && c.Chroma > 0.01) { c = c with { A = c.A * 0.96, B = c.B * 0.96 }; v = c.Linear; }
            return new(Srgb(v.r), Srgb(v.g), Srgb(v.b));
        }
    }
}
