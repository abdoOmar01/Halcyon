namespace Halcyon.Core;

/// <summary>
/// Halcyon's few sound effects, synthesized rather than shipped as files: short, soft and glassy.
/// Every function returns a complete WAV file (16-bit mono PCM, 44.1 kHz) whose peak is <see cref="Peak"/> of full scale.
/// </summary>
public static class SoundSynth
{
    public const int Rate = 44100;

    /// <summary>The loudest any sound gets, as a fraction of full scale (about −18 dBFS): present but never loud.</summary>
    public const double Peak = 0.13;

    /// <summary>A download finished: two bell-like notes, E6 then B6.</summary>
    public static byte[] Chime()
    {
        var s = new double[Samples(0.62)];
        Bell(s, 0.000, 1318.5, 0.40, 1.0);
        Bell(s, 0.090, 1975.5, 0.42, 0.8);
        return Wav(s);
    }

    /// <summary>The Tab Overview opening (rising) or closing (falling): a breath of filtered air.</summary>
    public static byte[] Swish(bool rising)
    {
        var s = new double[Samples(0.26)];
        var rng = new Random(7); // fixed seed: the same sound every time
        double lp1 = 0, lp2 = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var t = (double)i / s.Length;
            var sweep = rising ? t : 1 - t;
            var centre = 600 * Math.Pow(4, sweep); // 600 → 2400 Hz
            // A band-pass from two one-pole low-passes: the difference of a wide and a narrow one.
            var a1 = Alpha(centre * 1.6);
            var a2 = Alpha(centre / 1.6);
            var noise = rng.NextDouble() * 2 - 1;
            lp1 += a1 * (noise - lp1);
            lp2 += a2 * (noise - lp2);
            s[i] = (lp1 - lp2) * Math.Pow(Math.Sin(Math.PI * t), 1.5); // smooth swell and fall
        }
        return Wav(s);
    }

    /// <summary>A tab closing: a tiny glass tick.</summary>
    public static byte[] Tick()
    {
        var s = new double[Samples(0.05)];
        for (var i = 0; i < s.Length; i++)
        {
            var t = (double)i / Rate;
            s[i] = Math.Sin(2 * Math.PI * 2400 * t) * Math.Exp(-t / 0.008)
                 + 0.35 * Math.Sin(2 * Math.PI * 5200 * t) * Math.Exp(-t / 0.002); // the click on top
        }
        return Wav(s);
    }

    /// <summary>
    /// A bubble popping, <paramref name="size"/> 0 (smallest) to 1 (biggest): a quick upward glide, lower for big bubbles.
    /// The New Tab page plays its own copy of this through Web Audio (halcyon.js) so there's no delay; this one is its reference.
    /// </summary>
    public static byte[] Pop(double size)
    {
        size = Math.Clamp(size, 0, 1);
        var from = 900 - 350 * size;   // small: 900 Hz, big: 550 Hz
        var to = 1500 - 500 * size;    // small: 1500 Hz, big: 1000 Hz
        var s = new double[Samples(0.09)];
        double phase = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var t = (double)i / Rate;
            var f = to + (from - to) * Math.Exp(-t / 0.012);
            phase += 2 * Math.PI * f / Rate;
            s[i] = Math.Sin(phase) * Math.Exp(-t / 0.02);
        }
        return Wav(s);
    }

    private static int Samples(double seconds) => (int)(seconds * Rate);

    private static double Alpha(double cutoff) => 1 - Math.Exp(-2 * Math.PI * cutoff / Rate);

    /// <summary>Adds a bell note: a sine plus a quiet inharmonic partial that dies away faster, which gives the glassy ring.</summary>
    private static void Bell(double[] s, double start, double freq, double decay, double gain)
    {
        var first = (int)(start * Rate);
        for (var i = first; i < s.Length; i++)
        {
            var t = (double)(i - first) / Rate;
            s[i] += gain * (Math.Sin(2 * Math.PI * freq * t) * Math.Exp(-t / (decay / 3))
                          + 0.25 * Math.Sin(2 * Math.PI * freq * 2.76 * t) * Math.Exp(-t / (decay / 8)));
        }
    }

    /// <summary>Fades the ends (no clicks), scales to <see cref="Peak"/> and wraps the samples in a WAV file.</summary>
    internal static byte[] Wav(double[] s)
    {
        var fade = Math.Min(s.Length / 4, (int)(0.003 * Rate));
        for (var i = 0; i < fade; i++)
        {
            var g = (double)i / fade;
            s[i] *= g;
            s[^(i + 1)] *= g;
        }
        var max = s.Length == 0 ? 0 : s.Max(Math.Abs);
        var scale = max > 0 ? Peak / max : 0;

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        var data = s.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(data);
        foreach (var x in s) w.Write((short)Math.Round(x * scale * short.MaxValue));
        w.Flush();
        return ms.ToArray();
    }
}
