// Dock Wave · the tray glyph (the logo's bars and floor, from dockpulse-menubar.svg), the colour swatches and the
// status icons in the menu, all drawn as vectors at the screen's own size so they stay sharp.
// Needs: Palette.cs (Rgb), Native.cs. Gives: Icons (for TrayApp.cs).
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using static DockWave.Native;

namespace DockWave;

internal static class Icons
{
    /// The menu-bar glyph, in its SVG's own units (viewBox 20 40 216 176): five rounded bars and the floor.
    private static readonly (float x, float y, float w, float h, float r)[] Glyph =
    {
        (44, 116, 24, 40, 12), (80, 90, 24, 66, 12), (116, 66, 24, 90, 12), (152, 100, 24, 56, 12), (188, 124, 24, 32, 12),
        (38, 170, 180, 14, 7),
    };

    /// The taskbar's theme: Windows' own "SystemUsesLightTheme" (the taskbar and Start), followed live.
    public static bool TaskbarIsLight()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return k?.GetValue("SystemUsesLightTheme") is int v && v != 0;
    }

    /// The tray icon: white on a dark taskbar, dark on a light one, `size` pixels square.
    public static IntPtr TrayIcon(int size, bool lightTaskbar)
    {
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            // bars 36 units apart: scaled so they land 3 px apart at 16 px, and each bar starts on a whole pixel
            float step = Math.Max(3, (float)Math.Round(size * 3 / 16.0));
            float k = step / 36f;
            float drawnW = 180 * k, drawnH = (184 - 66) * k;
            float ox = (float)Math.Round((size - drawnW) / 2 + 6 * k) - 6 * k - 38 * k;
            float oy = (float)Math.Round((size - drawnH) / 2) - 66 * k;
            using var brush = new SolidBrush(lightTaskbar ? Color.FromArgb(255, 0x1C, 0x1C, 0x1E) : Color.White);
            foreach (var (x, y, w, h, r) in Glyph) g.FillPath(brush, Rounded(ox + x * k, oy + y * k, w * k, h * k, r * k));
        }
        return ToIcon(bmp);
    }

    /// A 14 DIP colour swatch for the Colour menu: one colour, or a left-to-right gradient of several.
    public static IntPtr Swatch(Rgb[] cs, double scale)
    {
        int n = (int)Math.Round(16 * scale);
        return MenuBitmap(n, g =>
        {
            float inset = (float)(2 * scale), r = (float)(3.5 * scale);
            var rect = new RectangleF(inset, inset, n - 2 * inset, n - 2 * inset);
            using var path = Rounded(rect.X, rect.Y, rect.Width, rect.Height, r);
            if (cs.Length > 1)
            {
                using var lg = new LinearGradientBrush(new PointF(rect.Left - 0.5f, 0), new PointF(rect.Right + 0.5f, 0), cs[0].ToColor(), cs[^1].ToColor());
                var blend = new ColorBlend(cs.Length) { Colors = cs.Select(c => c.ToColor()).ToArray(), Positions = cs.Select((_, i) => i / (float)(cs.Length - 1)).ToArray() };
                lg.InterpolationColors = blend;
                g.FillPath(lg, path);
            }
            else { using var b = new SolidBrush(cs[0].ToColor()); g.FillPath(b, path); }
            using var pen = new Pen(Color.FromArgb(64, 0, 0, 0), (float)(0.5 * scale));
            g.DrawPath(pen, path);
        });
    }

    /// The status lines' icons, from Windows' own icon font (Segoe Fluent Icons): a filled tick, or a warning sign.
    public static IntPtr StatusIcon(bool ok, double scale)
    {
        int n = (int)Math.Round(16 * scale);
        return MenuBitmap(n, g =>
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            string family = FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
            using var font = new Font(family, (float)(12 * scale), GraphicsUnit.Pixel);
            using var b = new SolidBrush(ok ? Color.FromArgb(0x6C, 0xCB, 0x5F) : Color.FromArgb(0xFC, 0xB9, 0x00));
            using var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(ok ? "" : "", font, b, new RectangleF(0, 0, n, n), fmt);
        });
    }

    private static GraphicsPath Rounded(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        r = Math.Min(r, Math.Min(w, h) / 2);
        if (r <= 0.01f) { p.AddRectangle(new RectangleF(x, y, w, h)); return p; }
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// A 32-bit bitmap with premultiplied alpha, as menus want for their item images.
    private static IntPtr MenuBitmap(int n, Action<Graphics> draw)
    {
        using var bmp = new Bitmap(n, n, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; draw(g); }
        var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = n, biHeight = -n, biPlanes = 1, biBitCount = 32 };
        var hbm = CreateDIBSection(IntPtr.Zero, ref bi, 0, out var bits, IntPtr.Zero, 0);
        var data = bmp.LockBits(new Rectangle(0, 0, n, n), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        var row = new byte[n * 4];
        for (int y = 0; y < n; y++) { Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length); Marshal.Copy(row, 0, bits + y * n * 4, row.Length); }
        bmp.UnlockBits(data);
        return hbm;
    }

    /// An icon handle from a 32-bit picture with its own alpha.
    private static IntPtr ToIcon(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var colour = CreateDIBSection(IntPtr.Zero, ref bi, 0, out var bits, IntPtr.Zero, 0);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var row = new byte[w * 4];
        for (int y = 0; y < h; y++) { Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length); Marshal.Copy(row, 0, bits + y * w * 4, row.Length); }
        bmp.UnlockBits(data);
        var mask = CreateBitmap(w, h, 1, 1, IntPtr.Zero);
        var ii = new ICONINFO { fIcon = true, hbmColor = colour, hbmMask = mask };
        var icon = CreateIconIndirect(ref ii);
        DeleteObject(colour); DeleteObject(mask);
        return icon;
    }
}
