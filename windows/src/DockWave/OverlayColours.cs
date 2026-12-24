// Dock Wave · the looks' colours: the chosen ones, their 1.5 s fade, the slow drift that keeps them living,
// and the mood colours. Needs: Rgb and Palette, the audio bands. Gives: SetColours, LivingColours,
// ApplyMoodColour.
using DockWave.Core;
using static DockWave.Native;

namespace DockWave;

public sealed partial class OverlayController
{
    // ---------------------------------------------------------------- colours

    /// The chosen colours (a preset, gradient, custom pick or the wallpaper's). They are never shown flat:
    /// `LivingColours` turns them into a gradient whose hues and shades drift gently with time and the music.
    /// `fade`: cross-fade from what is on screen now (a new cover) instead of switching at once (a menu pick).
    public void SetColours(Rgb[] cs, bool fade = false) => Post(() => SetColoursNow(cs, fade));
    private void SetColoursNow(Rgb[] cs, bool fade)
    {
        var nw = cs.Length == 0 ? new[] { Rgb.FromHex("8FE3FF") } : cs;
        if (nw.SequenceEqual(baseColours)) return;             // the same colours again: a running fade carries on
        // the old side is what is on screen (after the drift and any fade already running); a menu pick ends a fade
        colourFade = fade && colours.Length == 3 ? ((Rgb[])colours.Clone(), t) : null;
        baseColours = nw;
        LivingColours();
    }
    private (Rgb[] from, double start)? colourFade;
    private const double ColourFadeTime = 1.5;

    private void LivingColours()
    {
        Rgb a = baseColours[0], b = baseColours.Length > 1 ? baseColours[1] : baseColours[0];
        if (baseColours.Length == 1)                           // one colour: its own lighter and deeper neighbour
        {
            var (h, sa, br) = a.Hsb();
            b = Rgb.FromHsb((h + 0.06) % 1, Math.Min(1, sa * 1.1), br * 0.88);
        }
        double lift = Audio.Loudness;
        Rgb Drift(Rgb c, double phase)
        {
            var (h, sa, br) = c.Hsb();
            double dh = 0.022 * Math.Sin(t * 0.27 + phase) + 0.012 * Bass;
            double nh = (h + dh + 1) % 1;
            return Rgb.FromHsb(nh, Math.Min(1, Math.Max(0, sa * (0.92 + 0.1 * Math.Sin(t * 0.19 + phase * 2)))),
                               Math.Min(1, br * (0.9 + 0.08 * Math.Sin(t * 0.41 + phase) + 0.08 * lift)));
        }
        if (baseColours.Length >= 3) b = baseColours[2];
        Rgb c1 = Drift(a, 0), c3 = Drift(b, 2.1);
        Rgb c2 = baseColours.Length >= 3 ? Drift(baseColours[1], 1.05) : c1.Blend(0.5, c3);   // the mix between them
        if (colourFade is { } f)
        {
            // a new cover: from the snapshot to the new colours, which keep drifting, over 1.5 s, easing in and out
            double p = (t - f.start) / ColourFadeTime;
            if (p >= 1) colourFade = null;
            else
            {
                double k = p * p * (3 - 2 * p);
                c1 = f.from[0].Blend(k, c1); c2 = f.from[1].Blend(k, c2); c3 = f.from[2].Blend(k, c3);
            }
        }
        livingColours[0] = c1; livingColours[1] = c2; livingColours[2] = c3;
        colours = livingColours;
    }
    private readonly Rgb[] livingColours = new Rgb[3], moodColours = new Rgb[2];

    // Mood: how energetic the music is (loudness and how often it beats) picks a place on a calm-to-wild
    // path of colour pairs: teal and indigo, violet and pink, rose and amber, magenta and orange. Bright,
    // treble-heavy music leans the pair warmer. Each beat gives a small hue nudge that settles back,
    // so the colour breathes with the rhythm instead of spinning round the wheel.
    private double energy = 0.2, beatRate, kick; private int lastBeat;
    private static readonly (double a, double b)[] moodPath = { (0.50, 0.68), (0.74, 0.90), (0.95, 1.10), (0.86, 1.07) };
    private void ApplyMoodColour()
    {
        if (Audio.BeatCount != lastBeat) { lastBeat = Audio.BeatCount; kick = Math.Min(0.1, kick + 0.035); beatRate += 1; }
        beatRate *= 0.995;                                           // ~beats in the last few seconds
        kick *= 0.95;
        double target = Math.Min(1, Audio.Loudness * 1.2 + Math.Min(1, beatRate / 12) * 0.5);
        energy += (target - energy) * 0.008;
        double pos = energy * (moodPath.Length - 1); int i = Math.Min(moodPath.Length - 2, (int)pos); double f = pos - i;
        double warm = (Audio.Brightness - 0.4) * 0.06;
        double h1 = moodPath[i].a * (1 - f) + moodPath[i + 1].a * f + kick - warm;
        double h2 = moodPath[i].b * (1 - f) + moodPath[i + 1].b * f + kick * 0.5 - warm;
        double sat = 0.5 + 0.38 * energy;
        static double Wrap(double h) => (h % 1 + 1) % 1;
        moodColours[0] = Rgb.FromHsb(Wrap(h1), sat, 1); moodColours[1] = Rgb.FromHsb(Wrap(h2), Math.Min(1, sat + 0.08), 0.95);
        baseColours = moodColours;
    }
    private double Bass { get { var b = Audio.Bands; double sum = 0; for (int i = 0; i < 6 && i < b.Length; i++) sum += b[i]; return sum / 6; } }
}
