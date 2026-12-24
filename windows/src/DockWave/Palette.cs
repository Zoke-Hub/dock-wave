// Dock Wave · colours: presets, gradients, a custom colour, or the wallpaper's strongest colour.
// Needs: Settings.cs (the colour mode). Gives: Rgb, Palette, WallpaperColour (Strongest is also used by Cover.cs).
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DockWave;

/// An sRGB colour, 0...1 per channel (NSColor in sRGB on the Mac).
public readonly record struct Rgb(double R, double G, double B)
{
    public static Rgb FromHex(string hex)
    {
        uint v = 0;
        try { v = Convert.ToUInt32(hex.Replace("#", "").Trim(), 16); } catch { }
        return new Rgb(((v >> 16) & 0xff) / 255.0, ((v >> 8) & 0xff) / 255.0, (v & 0xff) / 255.0);
    }
    public string Hex => $"{(int)Math.Round(Math.Clamp(R, 0, 1) * 255):X2}{(int)Math.Round(Math.Clamp(G, 0, 1) * 255):X2}{(int)Math.Round(Math.Clamp(B, 0, 1) * 255):X2}";
    public Color ToColor() => Color.FromArgb((int)Math.Round(Math.Clamp(R, 0, 1) * 255), (int)Math.Round(Math.Clamp(G, 0, 1) * 255), (int)Math.Round(Math.Clamp(B, 0, 1) * 255));
    public static Rgb From(Color c) => new(c.R / 255.0, c.G / 255.0, c.B / 255.0);

    /// hue, saturation, brightness, as NSColor.getHue(_:saturation:brightness:alpha:) gives them (hue 0..<1)
    public (double h, double s, double b) Hsb()
    {
        double mx = Math.Max(R, Math.Max(G, B)), mn = Math.Min(R, Math.Min(G, B)), d = mx - mn;
        double h = 0;
        if (d > 0)
        {
            if (mx == R) h = (G - B) / d % 6;
            else if (mx == G) h = (B - R) / d + 2;
            else h = (R - G) / d + 4;
            h /= 6; if (h < 0) h += 1;
        }
        return (h, mx > 0 ? d / mx : 0, mx);
    }
    /// NSColor(hue:saturation:brightness:alpha:)
    public static Rgb FromHsb(double h, double s, double v)
    {
        h = (h % 1 + 1) % 1; s = Math.Clamp(s, 0, 1); v = Math.Clamp(v, 0, 1);
        double f = h * 6; int i = (int)Math.Floor(f) % 6; double p = f - Math.Floor(f);
        double a = v * (1 - s), b = v * (1 - s * p), c = v * (1 - s * (1 - p));
        return i switch { 0 => new(v, c, a), 1 => new(b, v, a), 2 => new(a, v, c), 3 => new(a, b, v), 4 => new(c, a, v), _ => new(v, a, b) };
    }
    /// NSColor.blended(withFraction:of:), which mixes in Apple's Generic RGB (gamma 1.8), not sRGB: plain sRGB mixing
    /// comes out up to 18/255 off the Mac, this within about 1/255 (Mac handover 2026-12-23, "Cover colour.md" §5).
    public Rgb Blend(double f, Rgb o)
    {
        var (a0, a1, a2) = ToGeneric(this); var (b0, b1, b2) = ToGeneric(o);
        return FromGeneric(a0 + (b0 - a0) * f, a1 + (b1 - a1) * f, a2 + (b2 - a2) * f);
    }
    private static double Lin(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    private static double Srgb(double l) => l <= 0.0031308 ? 12.92 * l : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
    private static double G18(double v) => Math.Pow(Math.Clamp(v, 0, 1), 1 / 1.8);
    private static (double, double, double) ToGeneric(Rgb c)
    {
        double r = Lin(c.R), g = Lin(c.G), b = Lin(c.B);
        return (G18(0.9749 * r + 0.0273 * g - 0.0022 * b), G18(-0.0200 * r + 1.0542 * g - 0.0342 * b), G18(0.0017 * r + 0.0016 * g + 0.9968 * b));
    }
    private static Rgb FromGeneric(double x, double y, double z)
    {
        x = Math.Pow(x, 1.8); y = Math.Pow(y, 1.8); z = Math.Pow(z, 1.8);
        return new(Srgb(Math.Clamp(1.0252 * x - 0.0265 * y + 0.0013 * z, 0, 1)),
                   Srgb(Math.Clamp(0.0194 * x + 0.9480 * y + 0.0326 * z, 0, 1)),
                   Srgb(Math.Clamp(-0.0018 * x - 0.0014 * y + 1.0032 * z, 0, 1)));
    }
}

public static class Palette
{
    public static readonly (string name, Rgb colour)[] Presets =
    {
        ("Ice", Rgb.FromHex("8FE3FF")), ("Rose", Rgb.FromHex("FF7AB6")), ("Amber", Rgb.FromHex("FFC15E")),
        ("Violet", Rgb.FromHex("B69CFF")), ("Mint", Rgb.FromHex("7CF2C2")), ("White", Rgb.FromHex("F4F7FA")),
    };
    public static readonly (string name, Rgb[] colours)[] Gradients =
    {
        ("Mac light", new[] { Rgb.FromHex("7FD4FF"), Rgb.FromHex("B892FF"), Rgb.FromHex("FF8FCB") }),   // the look stills' colours
        ("Ice to Violet", new[] { Rgb.FromHex("8FE3FF"), Rgb.FromHex("B69CFF") }),
        ("Amber to Rose", new[] { Rgb.FromHex("FFC15E"), Rgb.FromHex("FF5E8A") }),
        ("Mint to Ice", new[] { Rgb.FromHex("7CF2C2"), Rgb.FromHex("6FB8FF") }),
    };
    /// the swatch for "Changes with the music"
    public static readonly Rgb[] MoodSwatch = { Rgb.FromHex("8FE3FF"), Rgb.FromHex("B69CFF"), Rgb.FromHex("FF7AB6"), Rgb.FromHex("FFC15E") };
}

// IDesktopWallpaper (shobjidl.h): every method is listed so the order matches the COM table.
[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDesktopWallpaper
{
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
    uint GetMonitorDevicePathCount();
    Native.RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
    void SetBackgroundColor(uint color);
    uint GetBackgroundColor();
    void SetPosition(int position);
    int GetPosition();
    void SetSlideshow(IntPtr items);
    IntPtr GetSlideshow();
    void SetSlideshowOptions(int options, uint slideshowTick);
    void GetSlideshowOptions(out int options, out uint slideshowTick);
    void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, int direction);
    int GetStatus();
    void Enable(bool enable);
}
[ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")] internal class DesktopWallpaperClass { }

/// Keeps the wallpaper colour current: re-reads it when the picture changes (checked every few seconds, and at once
/// when Windows says the wallpaper changed). A slideshow is followed through the picture Windows is showing now.
public sealed class WallpaperColour
{
    public Rgb[]? Whole { get; private set; }
    public Rgb[]? BehindDock { get; private set; }
    public Action? OnChange;
    /// set by the app so "behind the taskbar" knows where to look: the screen and the taskbar's place on it, in pixels
    public (Native.RECT screen, Native.RECT taskbar)? DockRegion;

    private System.Windows.Forms.Timer? timer;
    private string lastKey = "";
    private bool busy;
    private readonly SynchronizationContext ui;

    public WallpaperColour() { ui = SynchronizationContext.Current ?? new SynchronizationContext(); }

    public void Start()
    {
        if (timer != null) return;
        timer = new System.Windows.Forms.Timer { Interval = 4000 };
        timer.Tick += (_, _) => Refresh(false);
        timer.Start();
        Refresh(true);
    }
    /// Dock Wave switched off: the wallpaper isn't watched either.
    public void Stop() { timer?.Stop(); timer?.Dispose(); timer = null; }

    private const int DWPOS_FIT = 3, DWPOS_FILL = 4;      // the two wallpaper positions handled specially
    private const int DSS_SLIDESHOW = 0x2;

    /// Where the picture is, what's on the main screen, and how it's fitted to it.
    private static (string? file, Rgb? solid, int position, DateTime mod) Locate()
    {
        var spi = new char[1024];
        Native.SystemParametersInfo(Native.SPI_GETDESKWALLPAPER, (uint)spi.Length, spi, 0);
        string spiPath = new string(spi).TrimEnd('\0');
        string? file = null; int pos = DWPOS_FILL; bool slideshow = false; uint bg = Native.GetSysColor(Native.COLOR_DESKTOP);
        try
        {
            var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
            try
            {
                var main = Native.MonitorRect(Native.PrimaryMonitor());
                string? id = null;
                for (uint i = 0; i < dw.GetMonitorDevicePathCount(); i++)
                {
                    var m = dw.GetMonitorDevicePathAt(i);
                    var r = dw.GetMonitorRECT(m);
                    if (r.Left == main.Left && r.Top == main.Top) { id = m; break; }
                }
                var p = dw.GetWallpaper(id);
                if (!string.IsNullOrEmpty(p)) file = p;
                pos = dw.GetPosition();
                slideshow = (dw.GetStatus() & DSS_SLIDESHOW) != 0;
                bg = dw.GetBackgroundColor();
            }
            finally { Marshal.ReleaseComObject(dw); }
        }
        catch { }
        // the picture Windows is actually showing, rewritten on every change (slideshows and Spotlight too)
        var shown = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
        if (slideshow || file == null || !File.Exists(file)) file = File.Exists(shown) ? shown : (File.Exists(spiPath) ? spiPath : null);
        if (string.IsNullOrEmpty(spiPath) && !slideshow) file = null;      // a solid colour, no picture
        var solid = file == null ? new Rgb((bg & 0xff) / 255.0, ((bg >> 8) & 0xff) / 255.0, ((bg >> 16) & 0xff) / 255.0) : (Rgb?)null;
        DateTime mod = default;
        try { if (file != null) mod = File.GetLastWriteTimeUtc(file); } catch { }
        return (file, solid, pos, mod);
    }

    public void Refresh(bool force)
    {
        if (busy) return;
        var (file, solid, pos, mod) = Locate();
        var region = DockRegion;
        string key = $"{file}|{solid}|{pos}|{mod.Ticks}|{region?.taskbar}";
        if (!force && key == lastKey) return;
        lastKey = key;
        busy = true;
        // decoding a big picture takes a moment: done off the menu's thread, the result applied back on it
        Task.Run(() =>
        {
            Rgb[]? whole = null, behind = null;
            try
            {
                using var img = file != null ? LoadThumbnail(file) : SolidImage(solid ?? new Rgb(0.5, 0.5, 0.5));
                if (img != null)
                {
                    whole = Strongest(img, null);
                    if (region is { } r)
                    {
                        // the band of the picture behind the taskbar and a little around it, as a fraction of the screen
                        var sc = r.screen; var tb = r.taskbar;
                        double bx0 = tb.Left - 40, bx1 = tb.Right + 40, by0 = tb.Top - 30, by1 = tb.Bottom + 30;
                        var crop = new RectangleF((float)((bx0 - sc.Left) / sc.Width), (float)((by0 - sc.Top) / sc.Height),
                                                  (float)((bx1 - bx0) / sc.Width), (float)((by1 - by0) / sc.Height));
                        behind = Strongest(img, ScreenToPicture(crop, pos, img.Width, img.Height, sc.Width, sc.Height));
                    }
                    else behind = whole;
                }
            }
            catch { }
            ui.Post(_ =>
            {
                busy = false;
                if (whole != null) { Whole = whole; BehindDock = behind; OnChange?.Invoke(); }
            }, null);
        });
    }

    /// A screen fraction mapped onto the picture, for the way Windows fits it (Fill crops the picture to cover the
    /// screen; Fit shows it whole; the others are taken as stretched). The Mac's pictures are always stretched.
    private static RectangleF ScreenToPicture(RectangleF f, int pos, int iw, int ih, int sw, int sh)
    {
        double ia = (double)iw / ih, sa = (double)sw / sh;
        double x = f.X, y = f.Y, w = f.Width, h = f.Height;
        if (pos == DWPOS_FILL)
        {
            // the picture is scaled to cover; the part shown is centred
            if (ia > sa) { double vis = sa / ia; x = (1 - vis) / 2 + x * vis; w *= vis; }
            else { double vis = ia / sa; y = (1 - vis) / 2 + y * vis; h *= vis; }
        }
        else if (pos == DWPOS_FIT)
        {
            // the picture is scaled to fit; bars beside or above it
            if (ia > sa) { double occ = sa / ia; y = (y - (1 - occ) / 2) / occ; h /= occ; }
            else { double occ = ia / sa; x = (x - (1 - occ) / 2) / occ; w /= occ; }
        }
        return new RectangleF((float)x, (float)y, (float)w, (float)h);
    }

    /// The picture at most 256 px on its long side (the Mac's thumbnail size).
    private static Bitmap? LoadThumbnail(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return LoadThumbnail(fs);
    }
    /// The same from a picture's bytes (the Cover colour's album art or thumbnail).
    internal static Bitmap? LoadThumbnail(Stream fs)
    {
        using var src = Image.FromStream(fs, false, false);
        double k = 256.0 / Math.Max(src.Width, src.Height);
        int w = Math.Max(1, (int)Math.Round(src.Width * Math.Min(1, k))), h = Math.Max(1, (int)Math.Round(src.Height * Math.Min(1, k)));
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(src, new Rectangle(0, 0, w, h));
        return bmp;
    }
    private static Bitmap SolidImage(Rgb c)
    {
        var bmp = new Bitmap(64, 36, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp); g.Clear(c.ToColor());
        return bmp;
    }

    /// The picture's two most vibrant main colours (not a muddy average), made bright enough to glow, for a gradient.
    public static Rgb[] Strongest(Bitmap img, RectangleF? crop)
    {
        const int w = 64, h = 36;
        using var small = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var source = new Rectangle(0, 0, img.Width, img.Height);
        if (crop is { } c)
        {
            // CGRect.integral, then CGImage.cropping (which keeps only the part inside the picture)
            int x0 = (int)Math.Floor(c.X * img.Width), y0 = (int)Math.Floor(c.Y * img.Height);
            int x1 = (int)Math.Ceiling((c.X + c.Width) * img.Width), y1 = (int)Math.Ceiling((c.Y + c.Height) * img.Height);
            x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(img.Width, x1); y1 = Math.Min(img.Height, y1);
            if (x1 > x0 && y1 > y0) source = Rectangle.FromLTRB(x0, y0, x1, y1);
        }
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;     // CG's "medium" quality
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(img, new Rectangle(0, 0, w, h), source, GraphicsUnit.Pixel);
        }
        var px = new byte[w * h * 4];
        var data = small.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        for (int row = 0; row < h; row++) Marshal.Copy(data.Scan0 + row * data.Stride, px, row * w * 4, w * 4);
        small.UnlockBits(data);
        // 24 hue buckets, each pixel weighted by how vivid it is
        var weight = new double[24]; var sums = new (double h, double s, double b)[24];
        for (int i = 0; i < px.Length; i += 4)
        {
            var (hue, sat, bri) = new Rgb(px[i + 2] / 255.0, px[i + 1] / 255.0, px[i] / 255.0).Hsb();     // BGRA in memory
            double wgt = sat * sat * bri;
            if (!(wgt > 0.02)) continue;
            int b = Math.Min(23, (int)(hue * 24));
            weight[b] += wgt;
            sums[b].h += hue * wgt; sums[b].s += sat * wgt; sums[b].b += bri * wgt;
        }
        var ranked = Enumerable.Range(0, 24).OrderByDescending(i => weight[i]).ToArray();   // equal weights keep bucket order
        int best = ranked[0];
        if (!(weight[best] > 1)) return new[] { Rgb.FromHex("F4F7FA"), Rgb.FromHex("C9D3DE") };   // grey or black-and-white picture: soft whites
        Rgb Colour(int b)
        {
            double wt = weight[b];
            return Rgb.FromHsb(sums[b].h / wt, Math.Min(0.85, Math.Max(0.45, sums[b].s / wt)), Math.Max(0.85, sums[b].b / wt));
        }
        // the second colour: the strongest hue at least 3 buckets (45 degrees) away, if it carries real weight
        int? far = null;
        foreach (var b in ranked.Skip(1))
        {
            int dd = Math.Abs(b - best);
            if (Math.Min(dd, 24 - dd) >= 3 && weight[b] > weight[best] * 0.15) { far = b; break; }
        }
        var a = Colour(best);
        if (far is int fb) return new[] { a, Colour(fb) };
        // one-colour picture: a lighter and a deeper shade of it
        var (hu, sa, br) = a.Hsb();
        return new[] { Rgb.FromHsb(hu, sa * 0.55, 1), Rgb.FromHsb(hu, Math.Min(1, sa * 1.15), br * 0.9) };
    }
}
