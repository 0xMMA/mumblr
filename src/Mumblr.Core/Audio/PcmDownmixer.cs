using System.Buffers.Binary;

namespace Mumblr.Core.Audio;

/// <summary>
/// Converts the device's native capture format (interleaved 32 bit float, any sample rate,
/// any channel count) into 16 kHz mono PCM16. Stateful: the filter's history carries across blocks,
/// so where the driver cuts its buffers cannot be heard.
///
/// Going down to 16 kHz needs a low-pass first. Without one everything a microphone hears above
/// 8 kHz - the hiss of an s, the noise of the room - folds back into the range speech is recognised by.
/// </summary>
public sealed class PcmDownmixer
{
    /// <summary>Where the filter lets go, as a share of the highest frequency the slower side can carry.</summary>
    private const double Cutoff = 0.92;

    /// <summary>Zero crossings on each side of the centre: more is a steeper filter and a longer delay.</summary>
    private const int Lobes = 18;

    /// <summary>Kaiser window, about 60 dB down outside the passband.</summary>
    private const double Beta = 6.0;

    private readonly int sourceSampleRate;
    private readonly int sourceChannels;

    /// <summary>
    /// The filter, once per position an output sample can have between two source frames: one for
    /// 48 kHz, 160 for 44.1. Null when the device already runs at 16 kHz and nothing is to be done.
    /// </summary>
    private readonly float[][]? phases;

    /// <summary>One output sample is this many source frames on, in units of 1/phases.</summary>
    private readonly int step;

    /// <summary>What is still needed of the blocks before; begins as silence.</summary>
    private float[] history;
    private int index;
    private int phase;

    public PcmDownmixer(int sourceSampleRate, int sourceChannels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceSampleRate, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceChannels, 1);

        this.sourceSampleRate = sourceSampleRate;
        this.sourceChannels = sourceChannels;

        var divisor = (int)System.Numerics.BigInteger.GreatestCommonDivisor(sourceSampleRate, PcmFormat.SampleRate);
        step = sourceSampleRate / divisor;
        history = [];

        if (sourceSampleRate != PcmFormat.SampleRate)
        {
            phases = Filter(PcmFormat.SampleRate / divisor);
            history = new float[phases[0].Length - 1];
        }
    }

    /// <summary>Root mean square of the most recent <see cref="Convert"/> call, 0..1.</summary>
    public float LastRms { get; private set; }

    /// <summary>Converts one block of interleaved float samples. Returns 16 kHz mono PCM16 bytes.</summary>
    public byte[] Convert(ReadOnlySpan<float> interleaved)
    {
        var frameCount = interleaved.Length / sourceChannels;
        if (frameCount == 0)
        {
            LastRms = 0f;
            return [];
        }

        var source = new float[history.Length + frameCount];
        history.CopyTo(source, 0);
        double sumOfSquares = 0;

        for (var frame = 0; frame < frameCount; frame++)
        {
            var sum = 0f;
            var offset = frame * sourceChannels;
            for (var channel = 0; channel < sourceChannels; channel++)
                sum += interleaved[offset + channel];

            var value = sum / sourceChannels;
            source[history.Length + frame] = value;
            sumOfSquares += value * (double)value;
        }

        LastRms = (float)Math.Sqrt(sumOfSquares / frameCount);

        return phases is null ? ToPcm16(source) : Resample(source, phases);
    }

    private byte[] Resample(float[] source, float[][] filter)
    {
        var length = filter[0].Length;
        var output = new List<byte>((int)((long)source.Length * filter.Length / step + 1) * PcmFormat.BytesPerSample);
        Span<byte> scratch = stackalloc byte[PcmFormat.BytesPerSample];

        while (index + length <= source.Length)
        {
            var taps = filter[phase];
            var sample = 0f;
            for (var i = 0; i < length; i++)
                sample += source[index + i] * taps[i];

            BinaryPrimitives.WriteInt16LittleEndian(scratch, ToPcm16(sample));
            output.AddRange(scratch);

            phase += step;
            index += phase / filter.Length;
            phase %= filter.Length;
        }

        // From the first frame the next output sample needs. It can lie past the end of this block when
        // the device is much faster than 16 kHz; then the start of the next one is skipped.
        var keep = Math.Min(index, source.Length);
        history = source[keep..];
        index -= keep;

        return [.. output];
    }

    /// <summary>A windowed sinc, cut at the slower of the two rates and sampled at every phase.</summary>
    private float[][] Filter(int count)
    {
        // In cycles per source frame. Upwards there is nothing to fold back, only images to keep out.
        var cutoff = Cutoff * 0.5 * Math.Min(1.0, (double)PcmFormat.SampleRate / sourceSampleRate);
        var reach = (int)Math.Ceiling(Lobes / (2 * cutoff));

        var result = new float[count][];
        for (var p = 0; p < count; p++)
        {
            var taps = new double[2 * reach];
            for (var i = 0; i < taps.Length; i++)
            {
                var distance = i - (reach - 1) - (double)p / count;
                var edge = distance / reach;
                var window = Math.Abs(edge) >= 1 ? 0 : Bessel(Beta * Math.Sqrt(1 - edge * edge)) / Bessel(Beta);
                var x = 2 * cutoff * distance;
                taps[i] = (x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x)) * window;
            }

            // Every phase to the same gain, or a steady tone would carry a ripple at the output rate.
            var sum = taps.Sum();
            result[p] = [.. taps.Select(tap => (float)(tap / sum))];
        }

        return result;
    }

    /// <summary>The modified Bessel function the Kaiser window is made of, order zero.</summary>
    private static double Bessel(double x)
    {
        double sum = 1, term = 1;
        for (var k = 1; term > sum * 1e-12; k++)
        {
            term *= x / (2 * k) * (x / (2 * k));
            sum += term;
        }

        return sum;
    }

    private static byte[] ToPcm16(float[] samples)
    {
        var bytes = new byte[samples.Length * PcmFormat.BytesPerSample];
        for (var i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * PcmFormat.BytesPerSample), ToPcm16(samples[i]));

        return bytes;
    }

    private static short ToPcm16(float sample) =>
        (short)Math.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue);

    public int SourceSampleRate => sourceSampleRate;
    public int SourceChannels => sourceChannels;
}
