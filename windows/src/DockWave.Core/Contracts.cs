// Dock Wave for Windows: the contracts the three parts are built against.
//   DockWave.Audio  implements IAudioSource   (port of AudioEngine.swift)
//   DockWave.Render implements ILookSurface   (port of Looks.swift, Canvas.swift, MetalRenderer.swift)
//   DockWave        the tray app               (port of main.swift, Overlay.swift, Settings.swift, Palette.swift,
//                                               with the taskbar in place of DockTracker.swift)
// Change this file only at the join; a part that needs more keeps it inside its own project and says so.
// Needs: nothing. Gives: FrameState, ILookSurface, IAudioSource, MusicApp.
using System;
using System.Collections.Generic;

namespace DockWave.Core;

/// One frame of one place's looks: FrameState in Looks.swift, field for field, same meanings and units.
/// Sizes and places are in DIPs of the window the frame is drawn into (top-left origin), as points are on the Mac.
public sealed class FrameState
{
    public bool show = true, on = true;
    public double alpha = 1.0;
    public string edge = "bottom";                 // "bottom" | "top" | "left" | "right"
    public double ox, oy, W, H;
    public bool fs;
    public double reachW = 300.0;
    public double x0, y0, len, thick, radius, T;
    public double t, scale = 1.0, loud;
    public double[] bands = Array.Empty<double>(), bandsL = Array.Empty<double>(), bandsR = Array.Empty<double>(); // 0..1, bass first
    public double[][] colours = { new double[] { 127, 212, 255 } };                                                  // 0..255
    public string style = "wave", barLook = "frosted", waveLook = "silk", inner = "rim";
    public int beat; public double beatK, beatAt; public int beatSide;
    public bool centre, fsSides = true, fsLight = true;
    public bool outside = true, inside = true, glass = true;
    public bool calm;                              // Windows "Animation effects" off: comings and goings are plain fades
    // Windows only: the Dock box's own backdrop, drawn under the looks while the taskbar is cleared (TranslucentTB):
    // filled, with a 1 px outline (0..255), on the box's own shape (x0, y0, len, thick, radius)
    public bool backdrop;
    public bool keepSides;                         // Windows: side waves even within 100 of the screen's edge
    public double backdropCut;                     // DIPs off the box's top for the backdrop: it starts at the taskbar's top
    public double[] backdropFill = { 28, 28, 28 }, backdropLine = { 64, 64, 64 };

    public FrameState Clone()
    {
        var c = (FrameState)MemberwiseClone();
        c.bands = (double[])bands.Clone(); c.bandsL = (double[])bandsL.Clone(); c.bandsR = (double[])bandsR.Clone();
        c.colours = Array.ConvertAll(colours, x => (double[])x.Clone());
        return c;
    }
}

/// The looks of one place (the screen's edge the taskbar is on, or a Dock box), drawn into one window of the app.
/// Made for a window handle; draws through DirectComposition with per-pixel alpha. Each frame reads the window's
/// client size and DPI itself (as LooksView reads its bounds and backing scale). Called on the app's frame thread only.
public interface ILookSurface : IDisposable
{
    /// Draws one frame of `s` (null: shows nothing). LooksView.render.
    void Render(FrameState? s);
    /// Shows nothing until the next frame and forgets the looks' own state (LooksView.clear: looks.reset()).
    void Clear();
    int FramesDrawn { get; }
    /// The clock the looks' own timings use (switches, crossfades), in seconds. Replaceable for tests.
    Func<double> Clock { get; set; }
    /// Set when the GPU path could not start or was lost (MetalEngine.shared.failure); null when fine.
    string? Failure { get; }
}

/// A music, video or music-making app on the built-in Windows list.
public sealed record MusicApp(string Exe, string Name, string Kind, bool Installed); // Kind: browser | music | video | studio

/// What AudioEngine.swift gives the rest of the app, on Windows (WASAPI process loopback, one capture per listed
/// app that's running, mixed). Same numbers, same names, same ranges as the Swift properties.
public interface IAudioSource : IDisposable
{
    const int BandCount = 48;
    float[] Bands { get; }
    float[] BandsL { get; }
    float[] BandsR { get; }
    float Loudness { get; }
    int BeatCount { get; }
    float Brightness { get; }
    int OnsetCount { get; }
    float OnsetStrength { get; }
    float OnsetPlace { get; }
    int OnsetSide { get; }
    string Status { get; }
    event Action<string>? StatusChanged;
    /// The built-in list, with whether each is installed on this PC.
    IReadOnlyList<MusicApp> BuiltInApps { get; }
    /// Built-in apps switched off in the menu, and apps the user added (exe names, e.g. "spotify.exe").
    void SetApps(IReadOnlyCollection<string> disabledBuiltIns, IReadOnlyCollection<string> extraExes);
    void Start();
    /// Stops listening entirely (Dock Wave off): no captures, no threads left running.
    void Stop();
    /// Once a frame, as AudioEngine.tick(gain:).
    void Tick(float gain);
}
