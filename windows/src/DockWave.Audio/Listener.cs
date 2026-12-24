// Dock Wave · the audio thread: one WASAPI process-loopback capture per listed app that's running, mixed and fed to
// the analysis (rebuildTap, take and analyse in AudioEngine.swift). It sleeps until sound arrives, an app opens,
// quits or starts making sound, or the menu's list changes, so it costs next to nothing while nothing plays.
// A Windows capture keeps delivering a packet every 10 ms while its app is silent (the Mac's one tap had no such
// cost): an app that has made no sound for a second is read every 50 ms instead of at every packet (its 100 ms buffer
// holds them), so a quiet browser or player doesn't wake the thread 100 times a second. The moment one of its packets
// holds sound it is read at every packet again.
// Needs: Native.cs (WASAPI), MusicApps.cs (which apps), Analysis.cs (Mixer, Spectrum). Gives: Listener, Capture.
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DockWave.Audio;

/// One app's capture: its root process and everything that process starts (a browser's tabs and audio service).
internal sealed class Capture : IDisposable
{
    public readonly AppRoot App;
    public IAudioClient? Client;
    public IAudioCaptureClient? Reader;
    public SafeWaitHandle? Process;   // signalled when the app quits
    public readonly AutoResetEvent Ready = new(false);   // signalled at each packet (waited on only while Live)
    public bool Quit;
    public long Pos = -1;             // where its next packet goes on the mix's timeline (-1: not placed yet)
    public double LastSound = double.NegativeInfinity;   // when a packet last held sound
    public bool Live;                 // made sound in the last second: read at every packet

    public Capture(AppRoot app) { App = app; }
    public (int, long) Key => (App.Pid, App.Created);

    public void Dispose()
    {
        try { Client?.Stop(); } catch (COMException) { }
        if (Reader != null) { Marshal.FinalReleaseComObject(Reader); Reader = null; }
        if (Client != null) { Marshal.FinalReleaseComObject(Client); Client = null; }
        Process?.Dispose(); Process = null;
        Ready.Dispose();
    }
}

internal sealed unsafe class Listener
{
    const double Debounce = 0.3;          // as refreshFilter(): a burst of changes rebuilds the captures once
    const double SoundHold = 2.0;         // how long after the last sound the status still says "Listening to"
    const double SilenceAfter = 0.05;     // no packets for this long: feed silence, as the Mac's tap keeps delivering zeros
    const long BufferHns = 1_000_000;     // 100 ms of capture buffer: slack if the thread is held up; packets come every ~10 ms
    const double QuietAfter = 1.0;        // an app silent this long is read on the timer, not at every packet (Windows only)
    const double QuietPoll = 0.05;        // how often a quiet app is read: half its buffer

    readonly AudioEngine eng;
    readonly AutoResetEvent wake = new(false);
    volatile bool stopping;
    int refreshAsked, devicesAsked;
    readonly List<Capture> caps = new();
    readonly Dictionary<(int, long), (string name, string why)> failed = new();   // apps that couldn't be listened to
    readonly Dictionary<(int, long), int> faults = new();                         // read errors in a row, per app
    readonly Mixer mix = new();
    readonly Spectrum spectrum = new();
    readonly float[] frameL = new float[Spectrum.FftSize], frameR = new float[Spectrum.FftSize];
    readonly float[] outM = new float[AudioEngine.BandCount], outL = new float[AudioEngine.BandCount], outR = new float[AudioEngine.BandCount];
    readonly int ownPid = Environment.ProcessId;
    readonly SoundWatch watch;
    IMMDeviceEnumerator? devices;
    readonly List<IAudioSessionManager2> sessionLists = new();
    IntPtr hwnd;
    uint shellMsg;
    string? watchError;

    IntPtr[] handles = Array.Empty<IntPtr>();
    readonly List<Capture> waitCaps = new();    // the captures whose process handles are in `handles`, from firstProcess on
    int firstProcess = 1, quietCaps;
    double lastDrain;
    bool handlesDirty = true;
    double refreshDue = double.PositiveInfinity, lastData, lastSound = double.NegativeInfinity;
    int silenceFed;
    bool settled = true, statusDirty = true, soundShown;
    public long Packets, FedFrames, Wakes;   // for AudioProbe: packets read, silent frames fed in, times the thread woke

    public Listener(AudioEngine eng)
    {
        this.eng = eng;
        watch = new SoundWatch(RequestRefresh, () => { Interlocked.Exchange(ref devicesAsked, 1); Wake(); });
    }

    public void RequestStop() { stopping = true; Wake(); }
    /// Re-pick the apps listened to (debounced): an app opened, quit or started making sound, or the menu changed.
    public void RequestRefresh() { Interlocked.Exchange(ref refreshAsked, 1); Wake(); }
    void Wake() { try { wake.Set(); } catch (ObjectDisposedException) { } }

    public void Run()
    {
        try
        {
            OpenWatchers();
            Rebuild();
            while (!stopping)
            {
                if (handlesDirty) BuildHandles();
                uint r = Native.MsgWaitForMultipleObjectsEx((uint)handles.Length, handles, Timeout(), Native.QS_ALLINPUT, Native.MWMO_INPUTAVAILABLE);
                if (stopping) break;
                Wakes++;
                if (r == Native.WAIT_FAILED) throw new Win32Exception(Marshal.GetLastWin32Error(), "MsgWaitForMultipleObjectsEx failed");
                Pump();
                double now = AudioEngine.Now();
                if (r >= firstProcess && r < handles.Length) CheckQuits(now);
                if (Interlocked.Exchange(ref devicesAsked, 0) == 1) WatchSessions();
                if (Interlocked.Exchange(ref refreshAsked, 0) == 1) refreshDue = now + Debounce;
                Drain(now);
                UpdateLive(now);
                FeedSilence(now);
                // 50 % overlap, as take() does
                while (mix.Read(frameL, frameR, Spectrum.FftSize, Spectrum.FftSize / 2))
                    eng.Publish(outM, outL, outR, spectrum.Analyse(frameL, frameR, outM, outL, outR));
                if (now >= refreshDue) { refreshDue = double.PositiveInfinity; Rebuild(); }
                UpdateStatus(now);
            }
        }
        catch (Exception e) { eng.SetStatus("Couldn't listen: " + e.Message); }
        finally { Teardown(); }
    }

    uint Timeout()
    {
        double now = AudioEngine.Now(), due = refreshDue;
        if (caps.Count > 0 && !settled) due = Math.Min(due, lastData + SilenceAfter);
        if (soundShown) due = Math.Min(due, lastSound + SoundHold);
        if (quietCaps > 0) due = Math.Min(due, lastDrain + QuietPoll);
        if (double.IsPositiveInfinity(due)) return Native.INFINITE;
        return (uint)Math.Clamp(Math.Ceiling((due - now) * 1000), 0, 60_000);
    }

    void BuildHandles()
    {
        waitCaps.Clear();
        var list = new List<IntPtr> { wake.SafeWaitHandle.DangerousGetHandle() };
        foreach (var c in caps)
            if (c.Live && list.Count < 63) list.Add(c.Ready.SafeWaitHandle.DangerousGetHandle());
        firstProcess = list.Count;
        foreach (var c in caps)
            if (c.Process != null && !c.Quit && list.Count < 63) { list.Add(c.Process.DangerousGetHandle()); waitCaps.Add(c); }
        handles = list.ToArray();
        handlesDirty = false;
    }

    void Pump()
    {
        while (Native.PeekMessageW(out var msg, IntPtr.Zero, 0, 0, Native.PM_REMOVE)) { Native.TranslateMessage(ref msg); Native.DispatchMessageW(ref msg); }
    }

    /// A listed app quit: rebuild once the burst of quitting settles.
    void CheckQuits(double now)
    {
        foreach (var c in waitCaps)
            if (!c.Quit && c.Process != null && Native.WaitForSingleObject(c.Process, 0) == 0) { c.Quit = true; handlesDirty = true; refreshDue = now + Debounce; }
    }

    /// Reads every capture's waiting packets into the mix.
    void Drain(double now)
    {
        bool got = false;
        List<(Capture, string)>? broken = null;
        foreach (var c in caps)
        {
            var reader = c.Reader!;
            bool gotHere = false;
            while (true)
            {
                int hr = reader.GetNextPacketSize(out uint n);
                if (hr < 0) { (broken ??= new()).Add((c, Native.Describe("GetNextPacketSize", hr))); break; }
                if (n == 0) break;
                hr = reader.GetBuffer(out IntPtr p, out uint frames, out uint flags, out _, out _);
                if (hr == Native.AUDCLNT_S_BUFFER_EMPTY) break;
                if (hr < 0) { (broken ??= new()).Add((c, Native.Describe("GetBuffer", hr))); break; }
                bool silent = (flags & Native.AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                if (mix.Add(ref c.Pos, silent ? null : (float*)p, (int)frames)) { lastSound = now; c.LastSound = now; }
                reader.ReleaseBuffer(frames);
                gotHere = true; Packets++;
            }
            if (gotHere) { got = true; if (faults.Count > 0) faults.Remove(c.Key); }
        }
        if (got) { lastData = now; silenceFed = 0; settled = false; }
        if (broken == null) return;
        // a capture that stops working is closed and opened again at the next rebuild; three times in a row, it is given up
        foreach (var (c, why) in broken)
        {
            int n = faults.GetValueOrDefault(c.Key) + 1;
            faults[c.Key] = n;
            if (n >= 3) failed[c.Key] = (c.App.Name, why);
            c.Dispose(); caps.Remove(c);
        }
        handlesDirty = statusDirty = true;
        refreshDue = now + Debounce;
    }

    /// Which captures are read at every packet (sound in the last second) and which on the timer.
    void UpdateLive(double now)
    {
        quietCaps = 0;
        foreach (var c in caps)
        {
            bool live = now - c.LastSound < QuietAfter;
            if (live != c.Live) { c.Live = live; handlesDirty = true; }
            if (!live) quietCaps++;
        }
        lastDrain = now;
    }

    /// The Mac's tap delivers zeros while an app is silent, so its bands fall to nothing. A Windows capture may
    /// simply stop delivering; then silence is fed in for the time that passed, until the analysis has seen a whole
    /// frame of it, and the thread sleeps.
    void FeedSilence(double now)
    {
        if (caps.Count == 0 || settled || now - lastData < SilenceAfter) return;
        int n = (int)Math.Min((now - lastData) * Spectrum.SampleRate, Spectrum.FftSize);
        mix.AddSilence(n); FedFrames += n;
        lastData = now;
        silenceFed += n;
        if (silenceFed >= 2 * Spectrum.FftSize) settled = true;
    }

    /// Re-picks the apps listened to: a capture for each listed app's root process that is running, none for the rest.
    /// Apps already being listened to keep their capture, so one app opening never interrupts another.
    void Rebuild()
    {
        var roots = ProcessScan.FindRoots(eng.Filter, ownPid, out var summary);
        eng.SetScan(summary);
        var want = roots.ToDictionary(r => (r.Pid, r.Created));
        for (int i = caps.Count - 1; i >= 0; i--)
            if (!want.ContainsKey(caps[i].Key)) { caps[i].Dispose(); caps.RemoveAt(i); }
        foreach (var k in failed.Keys.Where(k => !want.ContainsKey(k)).ToList()) failed.Remove(k);
        foreach (var k in faults.Keys.Where(k => !want.ContainsKey(k)).ToList()) faults.Remove(k);
        foreach (var root in roots)
        {
            var key = (root.Pid, root.Created);
            if (failed.ContainsKey(key) || caps.Any(c => c.Key == key)) continue;
            var c = Open(root, out string? why);
            if (c != null) caps.Add(c); else failed[key] = (root.Name, why!);
        }
        if (caps.Count == 0) { mix.Reset(); eng.ClearRaw(); settled = true; }   // nothing to hear: the bands fall to nothing
        UpdateLive(AudioEngine.Now());     // new captures start quiet: read on the timer until they hold sound
        handlesDirty = statusDirty = true;
        eng.SetListening(caps.Select(c => $"{c.App.Name} ({c.App.Exe}, pid {c.App.Pid})").ToArray());
    }

    /// Opens a process-loopback capture of one app and its process tree, in the format chosen for the analysis.
    Capture? Open(AppRoot app, out string? why)
    {
        why = null;
        var c = new Capture(app);
        IntPtr prm = Marshal.AllocHGlobal(sizeof(Native.ProcessLoopbackParams));
        IntPtr pv = Marshal.AllocHGlobal(sizeof(Native.PropVariantBlob));
        IntPtr fmt = Marshal.AllocHGlobal(sizeof(Native.WaveFormatEx));
        bool freeParams = true;
        try
        {
            *(Native.ProcessLoopbackParams*)prm = new Native.ProcessLoopbackParams
            {
                ActivationType = Native.AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK, TargetProcessId = (uint)app.Pid,
                ProcessLoopbackMode = Native.PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE,
            };
            *(Native.PropVariantBlob*)pv = new Native.PropVariantBlob
            { vt = Native.VT_BLOB, cbSize = (uint)sizeof(Native.ProcessLoopbackParams), pBlobData = prm };
            var done = new ActivationDone();
            var iid = Native.IID_IAudioClient;
            int hr = Native.ActivateAudioInterfaceAsync(Native.VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, ref iid, pv, done, out var op);
            if (hr < 0) { why = Native.Describe("ActivateAudioInterfaceAsync", hr); return null; }
            try
            {
                if (!done.Done.Wait(5000)) { freeParams = false; why = "ActivateAudioInterfaceAsync didn't finish within 5 s"; return null; }
                hr = op.GetActivateResult(out int act, out object? client);
                if (hr < 0) { why = Native.Describe("GetActivateResult", hr); return null; }
                if (act < 0 || client == null) { why = Native.Describe("Process loopback activation", act); return null; }
                c.Client = (IAudioClient)client;
            }
            finally { Marshal.ReleaseComObject(op); }

            // process loopback has no mix format of its own, so pick one: 48 kHz, float, stereo
            *(Native.WaveFormatEx*)fmt = new Native.WaveFormatEx
            {
                wFormatTag = Native.WAVE_FORMAT_IEEE_FLOAT, nChannels = 2, nSamplesPerSec = (uint)Spectrum.SampleRate,
                wBitsPerSample = 32, nBlockAlign = 8, nAvgBytesPerSec = (uint)Spectrum.SampleRate * 8, cbSize = 0,
            };
            hr = c.Client.Initialize(Native.AUDCLNT_SHAREMODE_SHARED,
                Native.AUDCLNT_STREAMFLAGS_LOOPBACK | Native.AUDCLNT_STREAMFLAGS_EVENTCALLBACK |
                Native.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | Native.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                BufferHns, 0, fmt, IntPtr.Zero);
            if (hr < 0) { why = Native.Describe("Initialize", hr); return null; }
            hr = c.Client.SetEventHandle(c.Ready.SafeWaitHandle.DangerousGetHandle());
            if (hr < 0) { why = Native.Describe("SetEventHandle", hr); return null; }
            var cid = Native.IID_IAudioCaptureClient;
            hr = c.Client.GetService(ref cid, out object reader);
            if (hr < 0) { why = Native.Describe("GetService(IAudioCaptureClient)", hr); return null; }
            c.Reader = (IAudioCaptureClient)reader;
            var proc = Native.OpenProcess(Native.SYNCHRONIZE, false, app.Pid);
            if (proc.IsInvalid) proc.Dispose(); else c.Process = proc;   // without it, the next rebuild still sees the app go
            hr = c.Client.Start();
            if (hr < 0) { why = Native.Describe("Start", hr); return null; }
            return c;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException)
        {
            why = $"{e.GetType().Name} 0x{e.HResult:X8}: {e.Message}";
            return null;
        }
        finally
        {
            if (why != null) c.Dispose();
            if (freeParams) { Marshal.FreeHGlobal(prm); Marshal.FreeHGlobal(pv); }
            Marshal.FreeHGlobal(fmt);
        }
    }

    // MARK: hearing when apps open, quit or start making sound

    void OpenWatchers()
    {
        try
        {
            devices = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
            int hr = devices.RegisterEndpointNotificationCallback(watch);
            if (hr < 0) watchError = Native.Describe("RegisterEndpointNotificationCallback", hr);
            WatchSessions();
        }
        catch (COMException e) { watchError = Native.Describe("Watching the sound outputs", e.HResult); }
        try { MakeShellHook(); }
        catch (Win32Exception e) { watchError ??= $"{e.Message} ({e.NativeErrorCode})"; }
    }

    /// Asks every active output to say when an app starts making sound there (the Mac's process-list listener).
    void WatchSessions()
    {
        UnwatchSessions();
        if (devices == null) return;
        int hr = devices.EnumAudioEndpoints(Native.eRender, Native.DEVICE_STATE_ACTIVE, out var list);
        if (hr < 0) { watchError = Native.Describe("EnumAudioEndpoints", hr); return; }
        try
        {
            list.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (list.Item(i, out var dev) < 0) continue;
                try
                {
                    var iid = Native.IID_IAudioSessionManager2;
                    if (dev.Activate(ref iid, Native.CLSCTX_ALL, IntPtr.Zero, out object o) < 0) continue;
                    var mgr = (IAudioSessionManager2)o;
                    if (mgr.RegisterSessionNotification(watch) < 0) { Marshal.ReleaseComObject(mgr); continue; }
                    sessionLists.Add(mgr);
                    // the session list only starts telling once it has been read
                    if (mgr.GetSessionEnumerator(out object sessions) >= 0) Marshal.ReleaseComObject(sessions);
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
        }
        finally { Marshal.ReleaseComObject(list); }
    }

    void UnwatchSessions()
    {
        foreach (var m in sessionLists) { try { m.UnregisterSessionNotification(watch); } catch (COMException) { } Marshal.ReleaseComObject(m); }
        sessionLists.Clear();
    }

    // a hidden window that the shell tells about every app window that opens (NSWorkspace's didLaunchApplication)
    const string WindowClass = "DockWave.SoundWatch";
    static readonly Native.WndProc windowProc = WindowProc;   // lives as long as the window class that points at it
    static readonly ConcurrentDictionary<IntPtr, Listener> windows = new();
    static readonly object classLock = new();
    static ushort classAtom;

    void MakeShellHook()
    {
        IntPtr module = Native.GetModuleHandleW(null);
        lock (classLock)
            if (classAtom == 0)
            {
                var wc = new Native.WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(windowProc),
                    hInstance = module, lpszClassName = WindowClass,
                };
                classAtom = Native.RegisterClassExW(ref wc);
                if (classAtom == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassEx failed");
            }
        shellMsg = Native.RegisterWindowMessageW("SHELLHOOK");
        hwnd = Native.CreateWindowExW(0, WindowClass, "Dock Wave sound watch", Native.WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowEx failed");
        windows[hwnd] = this;
        if (!Native.RegisterShellHookWindow(hwnd)) throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterShellHookWindow failed");
    }

    static IntPtr WindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        // an app opened a window: it may be a listed app that just started
        if (windows.TryGetValue(h, out var me) && msg == me.shellMsg && (long)w == Native.HSHELL_WINDOWCREATED) me.RequestRefresh();
        return Native.DefWindowProcW(h, msg, w, l);
    }

    // MARK: status and teardown

    void UpdateStatus(double now)
    {
        bool sound = now - lastSound < SoundHold;
        if (sound != soundShown) { soundShown = sound; statusDirty = true; }
        if (!statusDirty) return;
        statusDirty = false;
        var names = caps.Select(c => c.App.Name).Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        var parts = new List<string>();
        if (names.Count > 0) parts.Add((sound ? "Listening to " : "Waiting for music in ") + JoinNames(names));
        else if (failed.Count == 0) parts.Add("No music apps running");
        if (failed.Count > 0)
        {
            var (name, why) = failed.Values.First();
            parts.Add($"Couldn't listen to {name}: {why}" + (failed.Count > 1 ? $" (and {failed.Count - 1} more)" : ""));
        }
        if (watchError != null) parts.Add("Won't notice apps opening: " + watchError);
        eng.SetStatus(string.Join(". ", parts));
    }

    static string JoinNames(List<string> n) => n.Count == 1 ? n[0] : string.Join(", ", n.Take(n.Count - 1)) + " and " + n[^1];

    /// Stop(): nothing is left behind, no captures, watchers, window or thread.
    void Teardown()
    {
        foreach (var c in caps) { try { c.Dispose(); } catch (Exception) { } }
        caps.Clear(); failed.Clear(); faults.Clear();
        try { UnwatchSessions(); } catch (Exception) { }
        if (devices != null)
        {
            try { devices.UnregisterEndpointNotificationCallback(watch); } catch (Exception) { }
            Marshal.ReleaseComObject(devices); devices = null;
        }
        if (hwnd != IntPtr.Zero)
        {
            Native.DeregisterShellHookWindow(hwnd);
            windows.TryRemove(hwnd, out _);
            Native.DestroyWindow(hwnd);
            hwnd = IntPtr.Zero;
            Pump();
        }
        mix.Reset();
        eng.ClearRaw();
        eng.SetListening(Array.Empty<string>());
        wake.Dispose();
    }
}
