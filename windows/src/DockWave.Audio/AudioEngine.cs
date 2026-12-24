// Dock Wave · listens to music and video apps through WASAPI process loopback (sound only, never the screen)
// and turns it into frequency bands. The Windows port of AudioEngine.swift: same numbers, same names, same ranges.
// Needs: Listener.cs (the audio thread), MusicApps.cs, Analysis.cs, IAudioSource (Core). Gives: AudioEngine.
using System.Diagnostics;
using DockWave.Core;

namespace DockWave.Audio;

public sealed class AudioEngine : IAudioSource
{
    public const int BandCount = IAudioSource.BandCount;   // 48
    /// Smoothed band levels 0...1 (bass first) and overall loudness 0...1. Read on the frame thread; Tick updates the
    /// arrays in place, so a reference taken once stays current.
    readonly float[] bands = new float[BandCount];
    /// The same, for the left and right channels on their own (the left side of the Dock follows the left channel).
    readonly float[] bandsL = new float[BandCount], bandsR = new float[BandCount];
    public float[] Bands => bands;
    public float[] BandsL => bandsL;
    public float[] BandsR => bandsR;
    public float Loudness { get; private set; }
    /// Goes up by one on each beat (a bass hit well above the recent bass level).
    public int BeatCount { get; private set; }
    /// 0 = deep, bass-heavy sound ... 1 = bright, treble-heavy sound (slowly smoothed).
    public float Brightness { get; private set; } = 0.4f;
    float bassAvg;
    double lastBeatTime = Now();
    /// Goes up by one on each new note anywhere in the sound (a drum, a guitar note, a vocal line), found by
    /// spectral flux: how much every band rose since the last frame, against its own recent average.
    public int OnsetCount { get; private set; }
    /// How strong the last note was (0...1), and where it sat (0 = bass ... 1 = treble).
    public float OnsetStrength { get; private set; }
    public float OnsetPlace { get; private set; }
    /// Which channel the last note was in: -1 left, 1 right, 0 both (centre).
    public int OnsetSide { get; private set; }
    readonly float[] prevV = new float[BandCount];
    float fluxAvg = 0.05f;
    double lastOnset = Now();

    string status = "Starting…";
    public string Status => Volatile.Read(ref status);
    /// Raised on the thread that called Start() when it has a SynchronizationContext (the UI thread), as the Mac
    /// raises it on the main thread; otherwise on the audio thread.
    public event Action<string>? StatusChanged;

    // what the audio thread hands to Tick: the newest frame's bands and loudness, swapped under a short lock
    readonly object rawLock = new();
    readonly float[] raw = new float[BandCount], rawL = new float[BandCount], rawR = new float[BandCount];
    float rawLoud;
    readonly float[] r = new float[BandCount], rl = new float[BandCount], rr = new float[BandCount];   // Tick's copies
    float peak = 1e-3f; // running maximum for auto-gain

    readonly object gate = new();
    Thread? thread;
    Listener? listener;
    SynchronizationContext? context;
    AppFilter filter = AppFilter.Default;
    string[] listening = Array.Empty<string>();
    string lastScan = "";

    internal static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    // MARK: which apps

    /// The built-in list, with whether each is installed on this PC (cached; see MusicApps.BuiltIn).
    public IReadOnlyList<MusicApp> BuiltInApps => MusicApps.BuiltIn();

    /// Built-in apps switched off in the menu (their MusicApp.Exe) and apps the user added (exe names), applied as
    /// refreshFilter() applies them: debounced, and without interrupting apps that stay on the list.
    public void SetApps(IReadOnlyCollection<string> disabledBuiltIns, IReadOnlyCollection<string> extraExes)
    {
        Volatile.Write(ref filter, new AppFilter(disabledBuiltIns, extraExes));
        lock (gate) listener?.RequestRefresh();
    }

    internal AppFilter Filter => Volatile.Read(ref filter);

    /// The apps being listened to now, as "Chrome (chrome.exe, pid 1234)": for details beside the status line.
    public IReadOnlyList<string> ListeningTo => Volatile.Read(ref listening);
    /// The last process check: each listed exe that is running, how many processes it has and which is its root.
    public string LastScan => Volatile.Read(ref lastScan);
    public bool IsRunning { get { lock (gate) return thread != null; } }
    /// The status lines that mean all is well (the menu shows these with a tick, the rest with a warning).
    public static bool IsOkStatus(string s) =>
        (s.StartsWith("Listening to", StringComparison.Ordinal) || s.StartsWith("Waiting for music", StringComparison.Ordinal))
        && !s.Contains("Couldn't", StringComparison.Ordinal) && !s.Contains("Won't", StringComparison.Ordinal);

    // MARK: start and stop

    public void Start()
    {
        lock (gate)
        {
            if (thread != null) return;
            context = SynchronizationContext.Current;
            Task.Run(MusicApps.BuiltIn);   // so the menu's first look at the installed apps doesn't wait for the scan
            listener = new Listener(this);
            thread = new Thread(listener.Run) { IsBackground = true, Name = "Dock Wave audio" };
            thread.SetApartmentState(ApartmentState.MTA);   // the captures and watchers are free-threaded COM objects
            thread.Start();
        }
    }

    /// Stops listening entirely: the audio thread closes every capture, watcher and its window, then ends.
    public void Stop()
    {
        lock (gate)
        {
            if (thread == null) return;
            listener!.RequestStop();
            if (thread != Thread.CurrentThread) thread.Join(TimeSpan.FromSeconds(5));
            thread = null; listener = null;
        }
        SetStatus("Off");
    }

    public void Dispose() => Stop();

    // MARK: from the audio thread

    internal void SetStatus(string s)
    {
        if (string.Equals(Volatile.Read(ref status), s, StringComparison.Ordinal)) return;
        Volatile.Write(ref status, s);
        var h = StatusChanged;
        if (h == null) return;
        var ctx = context;
        if (ctx != null) ctx.Post(_ => h(s), null); else h(s);
    }

    internal void Publish(float[] mix, float[] left, float[] right, float rms)
    {
        lock (rawLock) { Array.Copy(mix, raw, BandCount); Array.Copy(left, rawL, BandCount); Array.Copy(right, rawR, BandCount); rawLoud = rms; }
    }

    internal void ClearRaw()
    {
        lock (rawLock) { Array.Clear(raw); Array.Clear(rawL); Array.Clear(rawR); rawLoud = 0; }
    }

    internal (long packets, long fedFrames, long wakes) Counters { get { var l = listener; return l == null ? default : (l.Packets, l.FedFrames, l.Wakes); } }

    internal void SetListening(string[] apps) => Volatile.Write(ref listening, apps);
    internal void SetScan(string s) => Volatile.Write(ref lastScan, s);

    // MARK: once a frame

    /// Called every display frame: rises fast, falls slowly, gain follows the music's own level.
    public void Tick(float gain)
    {
        float l;
        lock (rawLock) { Array.Copy(raw, r, BandCount); Array.Copy(rawL, rl, BandCount); Array.Copy(rawR, rr, BandCount); l = rawLoud; }
        float maxNow = Max(r);
        peak = MathF.Max(MathF.Max(maxNow, peak * 0.99f), 1e-3f);
        float flux = 0, fluxPlace = 0;
        // left and right: the same peak as the mix (louder side reads louder), each channel on its own
        float sidePeak = MathF.Max(MathF.Max(peak, Max(rl)), Max(rr));
        for (int i = 0; i < BandCount; i++)
        {
            float vl = MathF.Min(1, MathF.Pow(rl[i] / sidePeak, 0.6f) * gain), vr = MathF.Min(1, MathF.Pow(rr[i] / sidePeak, 0.6f) * gain);
            bandsL[i] += (vl - bandsL[i]) * (vl > bandsL[i] ? 0.55f : 0.12f);
            bandsR[i] += (vr - bandsR[i]) * (vr > bandsR[i] ? 0.55f : 0.12f);
        }
        for (int i = 0; i < BandCount; i++)
        {
            float v = MathF.Min(1, MathF.Pow(r[i] / peak, 0.6f) * gain);
            bands[i] += (v - bands[i]) * (v > bands[i] ? 0.55f : 0.12f);
            float rise = MathF.Max(0, v - prevV[i]); prevV[i] = v;
            flux += rise; fluxPlace += rise * i;
        }
        flux /= BandCount;
        double t0 = Now();
        // a note: the rise clearly above its recent average, and not within 0.16 s of the last one (fast solos fit;
        // the Swift's comment says 0.11 s, its code 0.16 s, and the code is what was tuned)
        if (flux > MathF.Max(0.022f, fluxAvg * 1.9f) && t0 - lastOnset > 0.16)
        {
            OnsetCount++; lastOnset = t0;
            OnsetStrength = MathF.Min(1, flux / MathF.Max(0.03f, fluxAvg * 3.2f));
            OnsetPlace = flux > 0 ? fluxPlace / (flux * BandCount) / BandCount : 0;
            float ml = Sum(bandsL), mr = Sum(bandsR), bal = (ml - mr) / MathF.Max(0.001f, ml + mr);
            OnsetSide = bal > 0.18f ? -1 : bal < -0.18f ? 1 : 0;
        }
        fluxAvg += (flux - fluxAvg) * 0.04f;
        float bassNow = (bands[0] + bands[1] + bands[2] + bands[3] + bands[4] + bands[5]) / 6;
        double now = Now();
        if (bassNow > MathF.Max(0.25f, bassAvg * 1.45f) && now - lastBeatTime > 0.28) { BeatCount++; lastBeatTime = now; }
        bassAvg += (bassNow - bassAvg) * 0.05f;
        float total = Sum(bands);
        if (total > 0.5f)
        {
            float c = 0;
            for (int i = 0; i < BandCount; i++) c += i * bands[i];
            float centroid = c / total / BandCount;
            Brightness += (MathF.Min(1, MathF.Max(0, (centroid - 0.25f) * 2.2f)) - Brightness) * 0.01f;
        }
        float lv = MathF.Min(1, l * 6 * gain);
        Loudness += (lv - Loudness) * (lv > Loudness ? 0.5f : 0.08f);
    }

    static float Max(float[] a) { float m = a[0]; for (int i = 1; i < a.Length; i++) if (a[i] > m) m = a[i]; return m; }
    static float Sum(float[] a) { float s = 0; for (int i = 0; i < a.Length; i++) s += a[i]; return s; }
}
