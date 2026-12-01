using System.IO;
using System.Media;

namespace Kroki.Ui;

public enum SoundKind
{
    Attention,
    Finished
}

public static class Tone
{
    private const int Rate = 44100;
    private const double Tau = Math.PI * 2;
    private static readonly Dictionary<SoundKind, SoundPlayer> Cache = new();

    public static bool Enabled { get; set; } = true;

    public static void Play(SoundKind kind)
    {
        if (!Enabled)
            return;
        try
        {
            if (!Cache.TryGetValue(kind, out var player))
            {
                player = new SoundPlayer(Build(kind));
                player.Load();
                Cache[kind] = player;
            }
            player.Play();
        }
        catch
        {
        }
    }

    private static MemoryStream Build(SoundKind kind)
    {
        var buffer = new float[Rate * 5 / 2];
        if (kind == SoundKind.Attention)
        {
            Strike(buffer, 0.00, 587.33, 1.30, 0.30);
            Strike(buffer, 0.00, 293.66, 1.05, 0.09);
            Strike(buffer, 0.15, 739.99, 1.30, 0.27);
            Strike(buffer, 0.30, 880.00, 1.60, 0.30);
            Strike(buffer, 0.30, 440.00, 1.40, 0.08);
        }
        else
        {
            Strike(buffer, 0.00, 523.25, 0.90, 0.24);
            Strike(buffer, 0.09, 659.25, 1.00, 0.24);
            Strike(buffer, 0.18, 783.99, 1.10, 0.24);
            Strike(buffer, 0.27, 1046.50, 1.70, 0.26);
            Strike(buffer, 0.27, 261.63, 1.60, 0.10);
        }

        Space(buffer);
        return Encode(buffer);
    }

    private static void Strike(float[] buffer, double start, double frequency, double length, double volume)
    {
        int offset = (int)(start * Rate);
        int count = Math.Min((int)(length * Rate), buffer.Length - offset);
        for (int index = 0; index < count; index++)
        {
            double t = (double)index / Rate;
            double attack = Math.Min(1.0, t / 0.005);
            double release = t > length - 0.14 ? Math.Max(0, (length - t) / 0.14) : 1.0;
            double value = Math.Sin(Tau * frequency * t)
                           + Math.Sin(Tau * frequency * 2.0 * t) * 0.36 * Math.Exp(-3.2 * t)
                           + Math.Sin(Tau * frequency * 3.01 * t) * 0.15 * Math.Exp(-4.5 * t)
                           + Math.Sin(Tau * frequency * 4.16 * t) * 0.07 * Math.Exp(-5.8 * t)
                           + Math.Sin(Tau * frequency * 5.43 * t) * 0.03 * Math.Exp(-7.4 * t);
            buffer[offset + index] += (float)(value * Math.Exp(-2.5 * t) * attack * release * volume);
        }
    }

    private static void Space(float[] buffer)
    {
        var wet = new float[buffer.Length];
        int[] taps = { 1557, 1861, 2281, 2711 };
        double[] gains = { 0.34, 0.29, 0.24, 0.19 };
        for (int tap = 0; tap < taps.Length; tap++)
        {
            int delay = taps[tap];
            for (int index = delay; index < buffer.Length; index++)
                wet[index] += (buffer[index - delay] + wet[index - delay] * 0.62f) * (float)gains[tap];
        }

        float peak = 0;
        for (int index = 0; index < buffer.Length; index++)
        {
            buffer[index] = buffer[index] * 0.82f + wet[index] * 0.55f;
            peak = Math.Max(peak, Math.Abs(buffer[index]));
        }

        if (peak <= 0.0001f)
            return;
        float scale = 0.86f / peak;
        for (int index = 0; index < buffer.Length; index++)
            buffer[index] *= scale;
    }

    private static MemoryStream Encode(float[] samples)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, true);
        int dataLength = samples.Length * 2;
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataLength);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8.ToArray());
        writer.Write(dataLength);
        foreach (var sample in samples)
            writer.Write((short)(Math.Clamp(sample, -1f, 1f) * short.MaxValue));
        writer.Flush();
        return new MemoryStream(stream.ToArray());
    }
}
