// ColourCheck: tests for the colours picked from a picture, the same ones as the end of the Mac's Tests/main.swift.
//   ColourCheck                    runs the tests
//   ColourCheck <picture> ...      prints each picture's colours: the wallpaper pick, then the cover's accents
// Needs: DockWave (WallpaperColour.Strongest, Accents, OKColour). Gives: a console tool only.
using System.Drawing;
using DockWave;

static class Program
{
    static int failed, passed;
    static void Check(string what, bool ok) { if (ok) passed++; else failed++; Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {what}"); }

    /// 64 × 36, upright stripes of the given widths
    static Bitmap Pic(params (string hex, int width)[] parts)
    {
        var bmp = new Bitmap(64, 36);
        using var g = Graphics.FromImage(bmp);
        int x = 0;
        foreach (var (hex, w) in parts) { using var b = new SolidBrush(Rgb.FromHex(hex).ToColor()); g.FillRectangle(b, x, 0, w, 36); x += w; }
        return bmp;
    }
    static string Hexes(Rgb[] cs) => string.Join(" ", cs.Select(c => c.Hex));
    static string Picked(params (string, int)[] p) { using var b = Pic(p); return Hexes(WallpaperColour.Strongest(b, null)); }
    static string Cover(params (string, int)[] p) { using var b = Pic(p); return Hexes(Accents.Of(b)); }
    static double[] Hues(params (string, int)[] p) { using var b = Pic(p); return Accents.Of(b).Select(c => OKColour.From(c.R, c.G, c.B).Hue).ToArray(); }
    static bool Near(double a, double b) => Math.Abs(Math.IEEERemainder(a - b, 360)) < 20;

    static int Main(string[] files)
    {
        foreach (var f in files)
        {
            using var img = new Bitmap(f);
            Console.WriteLine($"{Hexes(WallpaperColour.Strongest(img, null))} | {Hexes(Accents.Of(img))}  {Path.GetFileName(f)}");
        }
        if (files.Length > 0) return 0;

        Check("two colours", Picked(("C83232", 40), ("2850B4", 24)) == "D93636 3060D9");
        Check("one colour", Picked(("C83232", 64)) == "FF9696 C31B1B");
        Check("grey", Picked(("808080", 64)) == "F4F7FA C9D3DE");

        const double red = 27, blue = 262, yellow = 105;       // where they sit on the OKLCH wheel
        var skin = Hues(("C89878", 58), ("E02020", 6));        // a small red title beside a lot of skin
        Check("a small accent leads over skin", skin.Length == 3 && Near(skin[1], red));
        var mixed = Hues(("2050D0", 40), ("E02020", 8), ("C89878", 16));
        Check("both accents found", mixed.Length == 3 && mixed.Any(h => Near(h, red)) && mixed.Any(h => Near(h, blue)));
        var title = Hues(("101418", 48), ("E8E020", 11), ("E02020", 5));      // a big yellow title and a small red badge
        Check("the bigger accent leads", title.Length == 3 && Near(title[1], yellow) && Near(title[2], red));
        Check("skin is never a second colour", !mixed.Any(h => Near(h, 60)));
        Check("one accent: its own shades", Hues(("E02020", 64)).All(h => Near(h, red)));
        Check("grey cover: soft whites", Cover(("808080", 64)) == "C9D3DE F4F7FA C9D3DE");
        Check("black cover: soft whites", Cover(("000000", 64)) == "C9D3DE F4F7FA C9D3DE");
        Console.WriteLine($"{passed} of {passed + failed} passed");
        return failed == 0 ? 0 : 1;
    }
}
