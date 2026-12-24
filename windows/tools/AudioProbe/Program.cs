// AudioProbe · runs Dock Wave's audio engine for N seconds (default 15) and prints, once a second, what it hears:
// the status, loudness, the 48 bands, the last note, and this process's CPU and memory. It never plays anything.
// Before that it checks the analysis on made-up numbers (no sound involved): the bands against a plain DFT of the
// Swift's own sums, and Tick's beats and notes. Usage: AudioProbe [seconds] [--skip exe,exe]
// --skip leaves those built-in apps out (as the menu does), e.g. to time the engine on apps that are all silent.
// Needs: DockWave.Audio. Gives: a console tool only.
using System.Diagnostics;
using DockWave.Audio;

int seconds = args.Length > 0 && int.TryParse(args[0], out var n) && n > 0 ? n : 15;
int skipAt = Array.IndexOf(args, "--skip");
string[] skip = skipAt >= 0 && skipAt + 1 < args.Length ? args[skipAt + 1].Split(',') : Array.Empty<string>();
const float gain = 1.3f;                    // Sensitivity.medium
const string levels = " .:-=+*#%@";        // band level 0 ... 1
Console.OutputEncoding = System.Text.Encoding.UTF8;
var me = Process.GetCurrentProcess();
int cores = Environment.ProcessorCount;

Console.WriteLine($"AudioProbe: {seconds} s, gain {gain} (medium), {cores} logical cores");
Console.WriteLine("Check, bands: " + Checks.Analysis());
Console.WriteLine("Check, Tick:  " + Checks.Tick());

var scan = Stopwatch.StartNew();
var engine = new AudioEngine();
var apps = engine.BuiltInApps;
scan.Stop();
Console.WriteLine($"Installed ({apps.Count(a => a.Installed)} of {apps.Count}, scanned in {scan.ElapsedMilliseconds} ms): " +
                  string.Join(", ", apps.Where(a => a.Installed).Select(a => $"{a.Name} [{a.Exe}]")));
engine.StatusChanged += st => Console.WriteLine($"  [status] {st}");
if (skip.Length > 0) engine.SetApps(skip, Array.Empty<string>());

me.Refresh();
int threadsBefore = me.Threads.Count;
engine.Start();
var clock = Stopwatch.StartNew();
TimeSpan cpuAt = me.TotalProcessorTime, cpuStart = cpuAt;
double wallAt = 0, next = 1;
while (clock.Elapsed.TotalSeconds < seconds)
{
    engine.Tick(gain);                      // ~60 a second, as the overlay's frames
    Thread.Sleep(15);
    double now = clock.Elapsed.TotalSeconds;
    if (now < next) continue;
    next += 1;
    me.Refresh();
    var cpu = me.TotalProcessorTime;
    double core = (cpu - cpuAt).TotalSeconds / (now - wallAt) * 100;
    cpuAt = cpu; wallAt = now;
    var bandLine = new string(engine.Bands.Select(v => levels[Math.Clamp((int)(v * levels.Length), 0, levels.Length - 1)]).ToArray());
    string side = engine.OnsetSide switch { -1 => "L", 1 => "R", _ => "C" };
    Console.WriteLine($"{(int)Math.Round(now),3}s  loud {engine.Loudness:0.000}  |{bandLine}|  notes {engine.OnsetCount} str {engine.OnsetStrength:0.00} " +
                      $"place {engine.OnsetPlace:0.00} side {side}  beats {engine.BeatCount}  CPU {core:0.00}% of a core ({core / cores:0.000}% total)  " +
                      $"mem {me.PrivateMemorySize64 / 1048576.0:0.0} MB private, {me.WorkingSet64 / 1048576.0:0.0} MB ws  | {engine.Status}");
}
double listened = clock.Elapsed.TotalSeconds;
me.Refresh();
double avg = (me.TotalProcessorTime - cpuStart).TotalSeconds / listened * 100;
var (packets, fed, wakes) = engine.Counters;
Console.WriteLine($"Listening to: {(engine.ListeningTo.Count == 0 ? "nothing" : string.Join("; ", engine.ListeningTo))}");
Console.WriteLine($"Listed exes running: {(engine.LastScan.Length == 0 ? "none" : engine.LastScan)}");
Console.WriteLine($"CPU while listening, with 60 Ticks a second: {avg:0.00}% of a core ({avg / cores:0.000}% total); " +
                  $"audio thread: {packets / listened:0} packets/s, {wakes / listened:0} wakes/s, {fed} silent frames fed in");

// the engine alone, without Ticks
me.Refresh();
var aloneAt = me.TotalProcessorTime;
Thread.Sleep(5000);
me.Refresh();
double alone = (me.TotalProcessorTime - aloneAt).TotalSeconds / 5 * 100;
Console.WriteLine($"CPU while listening, engine alone (5 s): {alone:0.00}% of a core ({alone / cores:0.000}% total)");

// after Stop(): nothing of the engine's should be left running
engine.Stop();
Thread.Sleep(500);
me.Refresh();
var offCpu = me.TotalProcessorTime;
Thread.Sleep(3000);
me.Refresh();
double off = (me.TotalProcessorTime - offCpu).TotalSeconds / 3 * 100;
Console.WriteLine($"After Stop(): CPU {off:0.000}% of a core, running {engine.IsRunning}, status \"{engine.Status}\", " +
                  $"process threads {me.Threads.Count} (before Start {threadsBefore}), listening to {engine.ListeningTo.Count} apps");

// Start and Stop again: they can repeat
engine.Start();
var again = Stopwatch.StartNew();
while (again.Elapsed.TotalSeconds < 1.5) { engine.Tick(gain); Thread.Sleep(15); }
string againStatus = engine.Status;
engine.Stop();
Console.WriteLine($"Second Start/Stop: status while on \"{againStatus}\", after \"{engine.Status}\", running {engine.IsRunning}");
engine.Dispose();

static class Checks
{
    /// One made-up frame (noise on the left, a 984.375 Hz tone plus a little noise on the right) through the port's
    /// analysis, against AudioEngine.swift's bandsOf done the long way: Hann window, a plain DFT per signal in doubles,
    /// ×2 as vDSP's real FFT gives, the band's loudest bin × the treble tilt.
    public static string Analysis()
    {
        const int N = 2048, B = 48;
        var rnd = new Random(7);
        float[] L = new float[N], R = new float[N];
        for (int i = 0; i < N; i++)
        {
            L[i] = (float)(rnd.NextDouble() * 2 - 1) * 0.3f;
            R[i] = 0.5f * MathF.Sin(2 * MathF.PI * 984.375f * i / 48000) + (float)(rnd.NextDouble() * 2 - 1) * 0.05f;
        }
        float[] m = new float[B], l = new float[B], r = new float[B];
        float rms = new Spectrum().Analyse(L, R, m, l, r);

        var cos = new double[N]; var sin = new double[N];
        for (int i = 0; i < N; i++) { cos[i] = Math.Cos(2 * Math.PI * i / N); sin[i] = Math.Sin(2 * Math.PI * i / N); }
        double[] Bands(Func<int, double> x)
        {
            var mags = new double[N / 2];
            var w = new double[N];
            for (int i = 0; i < N; i++) w[i] = x(i) * 0.5 * (1 - cos[i]);
            for (int k = 1; k < N / 2; k++)
            {
                double re = 0, im = 0;
                for (int i = 0; i < N; i++) { int t = (k * i) % N; re += w[i] * cos[t]; im -= w[i] * sin[t]; }
                mags[k] = 2 * Math.Sqrt(re * re + im * im);
            }
            double binHz = 48000.0 / N;
            var o = new double[B];
            for (int b = 0; b < B; b++)
            {
                double f0 = 40 * Math.Pow(400, (double)b / B), f1 = 40 * Math.Pow(400, (double)(b + 1) / B);
                int i0 = Math.Max(1, (int)(f0 / binHz)), i1 = Math.Max(i0 + 1, Math.Min(N / 2, (int)(f1 / binHz)));
                double mx = 0; for (int i = i0; i < i1; i++) mx = Math.Max(mx, mags[i]);
                o[b] = mx * (1 + (double)b / B * 3);
            }
            return o;
        }
        var rl = Bands(i => L[i]); var rr = Bands(i => R[i]); var rm = Bands(i => (L[i] + R[i]) / 2.0);
        double Err(float[] got, double[] want) { double top = want.Max(), e = 0; for (int b = 0; b < B; b++) e = Math.Max(e, Math.Abs(got[b] - want[b]) / top); return e; }
        double rmsWant = Math.Sqrt(Enumerable.Range(0, N).Sum(i => Math.Pow((L[i] + R[i]) / 2.0, 2)) / N);
        int toneBand = Array.IndexOf(r, r.Max()), toneWant = Array.IndexOf(rr, rr.Max());
        double worst = Math.Max(Err(m, rm), Math.Max(Err(l, rl), Err(r, rr)));
        return $"{(worst < 1e-4 && toneBand == toneWant && Math.Abs(rms - rmsWant) < 1e-5 ? "pass" : "FAIL")} — largest band error " +
               $"{worst:0.0e0} of the top band (mix {Err(m, rm):0.0e0}, left {Err(l, rl):0.0e0}, right {Err(r, rr):0.0e0}); " +
               $"tone in band {toneBand} (expected {toneWant}), value {r[toneBand]:0.0} vs {rr[toneWant]:0.0}; rms {rms:0.00000} vs {rmsWant:0.00000}";
    }

    /// Tick on made-up bands, in real time (its timings use the clock): a left-side bass hit every 0.5 s for 3 s.
    public static string Tick()
    {
        const float gain = 1.3f;            // Sensitivity.medium
        var e = new AudioEngine();          // never started: only Publish and Tick
        float[] quiet = new float[48], hit = new float[48], hitR = new float[48];
        for (int b = 0; b < 48; b++) { quiet[b] = 0.02f; hit[b] = b < 8 ? 1f : 0.05f; hitR[b] = 0.02f; }
        var clock = Stopwatch.StartNew();
        double nextHit = 0.5;
        int hitsSent = 0, frames = 0;
        while (clock.Elapsed.TotalSeconds < 3)
        {
            double t = clock.Elapsed.TotalSeconds;
            bool on = t >= nextHit && t < nextHit + 0.05;
            if (t >= nextHit + 0.05) { nextHit += 0.5; hitsSent++; }
            // a loud first moment sets the auto-gain's peak (and is too soon after start to count), as music starting would
            if (t < 0.05) { e.Publish(hit, hit, hit, 0.2f); e.Tick(gain); frames++; Thread.Sleep(15); continue; }
            e.Publish(on ? hit : quiet, on ? hit : quiet, on ? hitR : quiet, on ? 0.2f : 0.003f);
            e.Tick(gain);
            frames++;
            Thread.Sleep(15);
        }
        bool ok = e.BeatCount == hitsSent && e.OnsetCount == hitsSent && e.OnsetSide == -1 && e.OnsetPlace < 0.3f
                  && !float.IsNaN(e.Loudness) && e.Bands.All(v => v >= 0 && v <= 1);
        return $"{(ok ? "pass" : "FAIL")} — {hitsSent} hits sent over {frames} frames: beats {e.BeatCount}, notes {e.OnsetCount}, " +
               $"last note strength {e.OnsetStrength:0.00} place {e.OnsetPlace:0.00} side {e.OnsetSide}, loudness {e.Loudness:0.000}, brightness {e.Brightness:0.000}";
    }
}
