// Dock Wave · where the app gets its renderer and its sound from: the real DockWave.Render and DockWave.Audio parts.
// `--stubs` swaps in the stubs below, which the shell's own tests use (no drawing, made-up sound).
// Needs: DockWave.Render, DockWave.Audio. Gives: Wiring (the surfaces and sound Overlay.cs uses), StubSurface, StubAudio.
using System.Diagnostics;
using DockWave.Core;

namespace DockWave;

public static class Wiring
{
    /// Makes the looks' surface for one window (called on the frame thread).
    public static Func<IntPtr, ILookSurface> CreateSurface = hwnd => new DockWave.Render.LooksSurface(hwnd);
    /// Makes the sound source (called on the frame thread, which also starts, stops and ticks it).
    public static Func<IAudioSource> CreateAudio = () => new DockWave.Audio.AudioEngine();

    public static void UseStubs()
    {
        CreateSurface = hwnd => new StubSurface(hwnd);
        UseStubAudio();
    }
    /// The real renderer with the stub sound: the same frames every run, for measuring CPU and memory.
    public static void UseStubAudio() => CreateAudio = () => new StubAudio();
}

/// Draws nothing; counts the frames it was handed, so the tests can see the frame loop run.
public sealed class StubSurface : ILookSurface
{
    private int frames;
    public StubSurface(IntPtr _) { }                     // made for a window like the real one; it draws nothing
    public void Render(FrameState? s) { if (s != null) frames++; }
    public void Clear() { }
    public int FramesDrawn => frames;
    public Func<double> Clock { get; set; } = () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    public string? Failure => null;
    public void Dispose() { }
}

/// Moving fake bands and beats, and a short list of apps, so the whole app runs without the audio part.
/// `--stub-silent` keeps it quiet (for the 30 s rest at 15 fps).
public sealed class StubAudio : IAudioSource
{
    public static bool Silent;
    private readonly Stopwatch clock = new();
    private double lastBeatAt;
    private bool running;
    private string status = "Off";

    public float[] Bands { get; } = new float[IAudioSource.BandCount];
    public float[] BandsL { get; } = new float[IAudioSource.BandCount];
    public float[] BandsR { get; } = new float[IAudioSource.BandCount];
    public float Loudness { get; private set; }
    public int BeatCount { get; private set; }
    public float Brightness { get; private set; } = 0.4f;
    public int OnsetCount { get; private set; }
    public float OnsetStrength { get; private set; }
    public float OnsetPlace { get; private set; }
    public int OnsetSide { get; private set; }
    public string Status => status;
    public event Action<string>? StatusChanged;

    public IReadOnlyList<MusicApp> BuiltInApps { get; } = new[]
    {
        new MusicApp("chrome.exe", "Google Chrome", "browser", true),
        new MusicApp("msedge.exe", "Microsoft Edge", "browser", true),
        new MusicApp("firefox.exe", "Firefox", "browser", false),
        new MusicApp("spotify.exe", "Spotify", "music", true),
        new MusicApp("vlc.exe", "VLC", "video", true),
        new MusicApp("reaper.exe", "REAPER", "studio", false),
    };
    public IReadOnlyCollection<string> Disabled { get; private set; } = Array.Empty<string>();
    public IReadOnlyCollection<string> Extra { get; private set; } = Array.Empty<string>();
    public void SetApps(IReadOnlyCollection<string> disabledBuiltIns, IReadOnlyCollection<string> extraExes) { Disabled = disabledBuiltIns.ToArray(); Extra = extraExes.ToArray(); }

    public void Start() { running = true; clock.Start(); SetStatus("Listening"); }
    public void Stop() { running = false; clock.Stop(); SetStatus("Off"); Array.Clear(Bands); Array.Clear(BandsL); Array.Clear(BandsR); Loudness = 0; }
    private void SetStatus(string s) { status = s; StatusChanged?.Invoke(s); }

    public void Tick(float gain)
    {
        if (!running) return;
        double t = clock.Elapsed.TotalSeconds;
        float level = Silent ? 0 : (float)(0.35 + 0.2 * Math.Sin(t * 0.7));
        for (int i = 0; i < Bands.Length; i++)
        {
            double u = i / (double)(Bands.Length - 1);
            double v = level * (0.75 - 0.5 * u) * (0.6 + 0.4 * Math.Sin(t * (2.1 + 3 * u) + i * 0.4));
            Bands[i] = (float)Math.Clamp(v * gain, 0, 1);
            BandsL[i] = (float)Math.Clamp(v * gain * (1 + 0.2 * Math.Sin(t * 0.9)), 0, 1);
            BandsR[i] = (float)Math.Clamp(v * gain * (1 - 0.2 * Math.Sin(t * 0.9)), 0, 1);
        }
        Loudness = level;
        Brightness = (float)(0.4 + 0.15 * Math.Sin(t * 0.3));
        // a beat about twice a second, its place and side moving round
        if (!Silent && t - lastBeatAt >= 0.48)
        {
            lastBeatAt = t;
            BeatCount++; OnsetCount++;
            OnsetStrength = (float)(0.6 + 0.4 * Math.Abs(Math.Sin(t)));
            OnsetPlace = (float)(0.5 + 0.5 * Math.Sin(t * 1.3));
            OnsetSide = OnsetCount % 3 - 1;
        }
    }

    public void Dispose() => Stop();
}
