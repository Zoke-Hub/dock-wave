// Dock Wave · the sound analysis of AudioEngine.swift (bandsOf, analyse), and the mixer that turns one capture per
// app into the one stereo stream the Mac's tap gave (its stereo mixdown of all the tapped processes).
// Needs: nothing outside this file. Gives: Spectrum (the bands and beats), Mixer (used by Listener.cs).
namespace DockWave.Audio;

/// 48 log-spaced bands from 40 Hz to 16 kHz for the mix and for each channel on its own, from one 2048-sample
/// frame with a Hann window, exactly as bandsOf() computes them with vDSP.
internal sealed class Spectrum
{
    public const int FftSize = 2048;
    public const float SampleRate = 48000;        // the format the captures are opened in (process loopback has none)
    const int N = FftSize, Half = FftSize / 2, Bands = AudioEngine.BandCount;

    readonly float[] window = new float[N];
    readonly float[] re = new float[N], im = new float[N];
    readonly float[] cos = new float[Half], sin = new float[Half];
    readonly int[] rev = new int[N];
    readonly float[] magM = new float[Half], magL = new float[Half], magR = new float[Half];
    readonly int[] lo = new int[Bands], hi = new int[Bands];
    readonly float[] tilt = new float[Bands];

    public Spectrum()
    {
        // vDSP .hanningDenormalized: 0.5 · (1 − cos(2πn/N)), peak 1
        for (int n = 0; n < N; n++) window[n] = (float)(0.5 * (1 - Math.Cos(2 * Math.PI * n / N)));
        for (int k = 0; k < Half; k++) { cos[k] = (float)Math.Cos(-2 * Math.PI * k / N); sin[k] = (float)Math.Sin(-2 * Math.PI * k / N); }
        int bits = 11;
        for (int i = 0; i < N; i++) { int r = 0; for (int b = 0; b < bits; b++) r |= ((i >> b) & 1) << (bits - 1 - b); rev[i] = r; }
        // log-spaced bands from 40 Hz to 16 kHz (the bins each one spans, worked out once with the Swift's own sums)
        float binHz = SampleRate / FftSize;
        for (int b = 0; b < Bands; b++)
        {
            float f0 = 40 * MathF.Pow(400, (float)b / Bands);
            float f1 = 40 * MathF.Pow(400, (float)(b + 1) / Bands);
            int i0 = Math.Max(1, (int)(f0 / binHz)), i1 = Math.Max(i0 + 1, Math.Min(Half, (int)(f1 / binHz)));
            lo[b] = i0; hi[b] = i1;
            tilt[b] = 1 + (float)b / Bands * 3;   // tilt so treble isn't always flat
        }
    }

    /// One frame of the left and right channels → the bands of the mix ((l + r) / 2), of the left and of the right,
    /// and the mix's RMS loudness. The Swift runs one FFT per signal; here the left and right go through one
    /// complex FFT together and the mix's spectrum is their average (the same sums, since the FFT is linear).
    public float Analyse(float[] left, float[] right, float[] outMix, float[] outL, float[] outR)
    {
        bool any = false;
        for (int n = 0; n < N && !any; n++) any = left[n] != 0 || right[n] != 0;
        if (!any)
        {   // silence: every band and the loudness are exactly 0, as the FFT would give; found before any of the
            // windowing, so a paused player costs one look at the samples
            Array.Clear(outMix); Array.Clear(outL); Array.Clear(outR);
            return 0;
        }
        double sq = 0;
        for (int n = 0; n < N; n++)
        {
            float l = left[n], r = right[n], m = (l + r) / 2;
            sq += m * m;
            re[rev[n]] = l * window[n]; im[rev[n]] = r * window[n];
        }
        float rms = (float)Math.Sqrt(sq / N);
        Fft();
        // split the two real spectra apart; vDSP's real FFT gives twice the textbook values, kept here
        for (int k = 1; k < Half; k++)
        {
            float ar = re[k], ai = im[k], br = re[N - k], bi = im[N - k];
            float lr = (ar + br) / 2, li = (ai - bi) / 2;      // left channel's bin
            float rr = (ai + bi) / 2, ri = (br - ar) / 2;      // right channel's bin
            magL[k] = 2 * MathF.Sqrt(lr * lr + li * li);
            magR[k] = 2 * MathF.Sqrt(rr * rr + ri * ri);
            float mr = (lr + rr) / 2, mi = (li + ri) / 2;
            magM[k] = 2 * MathF.Sqrt(mr * mr + mi * mi);
        }
        Bandify(magM, outMix); Bandify(magL, outL); Bandify(magR, outR);
        return rms;
    }

    void Bandify(float[] mags, float[] output)
    {
        for (int b = 0; b < Bands; b++)
        {
            float m = 0;
            for (int i = lo[b]; i < hi[b]; i++) if (mags[i] > m) m = mags[i];
            output[b] = m * tilt[b];
        }
    }

    /// In-place radix-2 FFT of re + i·im (already in bit-reversed order).
    void Fft()
    {
        for (int size = 2; size <= N; size <<= 1)
        {
            int half = size >> 1, step = N / size;
            for (int start = 0; start < N; start += size)
                for (int j = 0, t = 0; j < half; j++, t += step)
                {
                    int a = start + j, b = a + half;
                    float wr = cos[t], wi = sin[t];
                    float xr = re[b] * wr - im[b] * wi, xi = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - xr; im[b] = im[a] - xi;
                    re[a] += xr; im[a] += xi;
                }
        }
    }
}

/// Sums every app's capture into one stereo stream. Each capture writes at its own place on a shared timeline; the
/// timeline runs as far as the furthest capture has got, and one that starts late or falls behind is lined up with
/// the newest sound, so a slow or silent app never holds the others back.
internal sealed unsafe class Mixer
{
    const int Size = 1 << 15, Mask = Size - 1;     // 0.68 s at 48 kHz: far more than is ever waiting
    const float Quiet = 1e-4f;                     // −80 dB: anything above counts as sound for the status line
    readonly float[] l = new float[Size], r = new float[Size];
    long readPos, writeHead;

    public long Waiting => writeHead - readPos;

    /// Adds one packet (interleaved stereo float, or null for silence) at the capture's place. True if it held sound.
    public bool Add(ref long pos, float* p, int n)
    {
        if (n <= 0) return false;
        if (n > Size / 2) n = Size / 2;
        if (pos < readPos) pos = Math.Max(readPos, writeHead - n);   // new, or fell behind: line up with the newest sound
        long end = pos + n;
        if (end - readPos > Size) readPos = end - Size;              // never expected (it is read after every packet)
        Extend(end);
        bool loud = false;
        if (p != null)
            for (int i = 0; i < n; i++)
            {
                int k = (int)((pos + i) & Mask);
                float a = p[2 * i], b = p[2 * i + 1];
                l[k] += a; r[k] += b;
                if (!loud && (a > Quiet || a < -Quiet || b > Quiet || b < -Quiet)) loud = true;
            }
        pos = end;
        return loud;
    }

    /// Silence on the timeline when no capture delivers anything, as the Mac's tap keeps delivering zeros.
    public void AddSilence(int n) => Extend(writeHead + n);

    void Extend(long end)
    {
        for (long f = writeHead; f < end; f++) { int k = (int)(f & Mask); l[k] = 0; r[k] = 0; }
        if (end > writeHead) writeHead = end;
    }

    /// The next frame of `n` samples, then steps on by `hop` (the Swift's 50 % overlap). False until there is one.
    public bool Read(float[] left, float[] right, int n, int hop)
    {
        if (writeHead - readPos < n) return false;
        for (int i = 0; i < n; i++) { int k = (int)((readPos + i) & Mask); left[i] = l[k]; right[i] = r[k]; }
        readPos += hop;
        return true;
    }

    public void Reset() { readPos = writeHead = 0; }
}
