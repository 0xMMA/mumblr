using System.Buffers.Binary;
using Mumblr.Core.Audio;

namespace Mumblr.Core.Tests;

public class PcmDownmixerTests
{
    [Fact]
    public void Passes_through_mono_16k_unchanged_in_length()
    {
        var downmixer = new PcmDownmixer(16_000, 1);
        var input = new float[1600];

        var pcm = downmixer.Convert(input);

        pcm.Length.ShouldBe(1600 * PcmFormat.BytesPerSample);
    }

    [Fact]
    public void Resamples_48k_stereo_down_to_16k_mono()
    {
        var downmixer = new PcmDownmixer(48_000, 2);
        var input = new float[4800 * 2]; // 100 ms

        var pcm = downmixer.Convert(input);

        // 100 ms at 16 kHz is 1600 samples; allow one sample of phase slack.
        (pcm.Length / PcmFormat.BytesPerSample).ShouldBeInRange(1599, 1601);
    }

    [Fact]
    public void Keeps_the_sample_rate_stable_across_many_chunks()
    {
        var downmixer = new PcmDownmixer(44_100, 2);
        var chunk = new float[441 * 2]; // 10 ms
        var total = 0;

        for (var i = 0; i < 100; i++) // one second
            total += downmixer.Convert(chunk).Length / PcmFormat.BytesPerSample;

        total.ShouldBeInRange(15_990, 16_010);
    }

    private static float[] Tone(double hertz, int sampleRate, double seconds) =>
        [.. Enumerable.Range(0, (int)(sampleRate * seconds)).Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * hertz * i / sampleRate)))];

    private static short[] Samples(byte[] pcm) =>
        [.. Enumerable.Range(0, pcm.Length / 2).Select(i => BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2)))];

    /// <summary>How loud it is after the filter has settled, against what went in.</summary>
    private static double Gain(double hertz, int sampleRate)
    {
        var samples = Samples(new PcmDownmixer(sampleRate, 1).Convert(Tone(hertz, sampleRate, 0.5)))[400..];
        return Math.Sqrt(samples.Average(s => (double)s * s)) / (0.5 / Math.Sqrt(2) * short.MaxValue);
    }

    [Theory]
    [InlineData(48_000)]
    [InlineData(44_100)]
    [InlineData(96_000)]
    public void What_16k_cannot_carry_is_filtered_out_instead_of_folding_back_into_the_speech(int sampleRate)
    {
        // 10 kHz is in every s. Taking every third sample turned it into a 6 kHz tone just as loud.
        Gain(10_000, sampleRate).ShouldBeLessThan(0.005);
        Gain(14_000, sampleRate).ShouldBeLessThan(0.005);
    }

    [Theory]
    [InlineData(48_000)]
    [InlineData(44_100)]
    [InlineData(8_000)]
    public void Speech_itself_passes_unchanged(int sampleRate)
    {
        foreach (var hertz in new[] { 120, 1_000, 3_000 })
            Gain(hertz, sampleRate).ShouldBe(1.0, 0.01, $"{hertz} Hz");
    }

    [Fact]
    public void The_upper_end_of_speech_is_still_there() => Gain(6_500, 48_000).ShouldBe(1.0, 0.05);

    [Theory]
    [InlineData(48_000)]
    [InlineData(44_100)]
    [InlineData(192_000)]
    [InlineData(8_000)]
    public void Where_the_driver_cuts_its_buffers_makes_no_difference(int sampleRate)
    {
        var tone = Tone(1_000, sampleRate, 0.3);
        var whole = new PcmDownmixer(sampleRate, 1).Convert(tone);

        var downmixer = new PcmDownmixer(sampleRate, 1);
        var pieces = new List<byte>();
        for (int at = 0, size = 1; at < tone.Length; at += size, size = size * 7 % 499 + 1)
            pieces.AddRange(downmixer.Convert(tone.AsSpan(at, Math.Min(size, tone.Length - at))));

        pieces.ToArray().ShouldBe(whole);
    }

    [Fact]
    public void Averages_the_channels()
    {
        var downmixer = new PcmDownmixer(16_000, 2);

        var pcm = downmixer.Convert([1.0f, 0.0f, 1.0f, 0.0f]);

        BinaryPrimitives.ReadInt16LittleEndian(pcm).ShouldBeInRange((short)16_000, (short)16_500);
    }

    [Fact]
    public void Reports_rms_for_the_level_meter()
    {
        var downmixer = new PcmDownmixer(16_000, 1);

        downmixer.Convert(new float[100]);
        downmixer.LastRms.ShouldBe(0f);

        downmixer.Convert(Enumerable.Repeat(0.5f, 100).ToArray());
        downmixer.LastRms.ShouldBe(0.5f, 0.01f);
    }

    [Fact]
    public void Clips_instead_of_wrapping_around()
    {
        var downmixer = new PcmDownmixer(16_000, 1);

        var pcm = downmixer.Convert([5.0f, -5.0f]);

        BinaryPrimitives.ReadInt16LittleEndian(pcm).ShouldBe(short.MaxValue);
    }

    [Fact]
    public void Empty_input_produces_no_output()
    {
        var downmixer = new PcmDownmixer(48_000, 2);

        downmixer.Convert([]).ShouldBeEmpty();
    }
}

public class WavWriterTests
{
    /// <summary>Takes so many bytes and then no more, the last write in part, as a full disk does.</summary>
    private sealed class SmallDisk : MemoryStream
    {
        public long Room { get; set; } = long.MaxValue;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            var fits = (int)Math.Min(buffer.Length, Math.Max(0, Room - Position));
            base.Write(buffer[..fits]);
            if (fits < buffer.Length)
                throw new IOException("full");
        }
    }

    [Fact]
    public void A_write_that_failed_half_way_leaves_nothing_behind()
    {
        var disk = new SmallDisk();
        using (var writer = new WavWriter(disk, ownsStream: false))
        {
            writer.Write([1, 1, 1, 1]);
            disk.Room = disk.Length + 3;
            Should.Throw<IOException>(() => writer.Write([2, 2, 2, 2]));
            disk.Room = long.MaxValue;
            writer.Write([3, 3]);
            writer.DataBytes.ShouldBe(6);
        }

        disk.ToArray()[44..50].ShouldBe([1, 1, 1, 1, 3, 3]);
    }

    [Fact]
    public void A_header_that_failed_does_not_get_the_next_words_written_over_it()
    {
        var disk = new SmallDisk();
        using var writer = new WavWriter(disk, ownsStream: false);
        writer.Write([1, 1]);
        disk.Room = 10;
        Should.Throw<IOException>(writer.Checkpoint);
        disk.Room = long.MaxValue;
        writer.Write([2, 2]);

        disk.ToArray()[..4].ShouldBe("RIFF"u8.ToArray());
        disk.ToArray()[44..].ShouldBe([1, 1, 2, 2]);
    }

    [Fact]
    public void Of_a_stretch_that_is_not_all_there_it_reads_what_there_is()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [.. new byte[44], 1, 1, 2, 2, 3]);
            WavWriter.ReadPcm(path, 2, 100).ShouldBe([2, 2]);
            WavWriter.ReadPcm(path, 50, 100).ShouldBeEmpty();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Writes_a_riff_header_for_16k_mono_pcm16()
    {
        var pcm = new byte[320];

        var wav = WavWriter.ToWavBytes(pcm);

        System.Text.Encoding.ASCII.GetString(wav, 0, 4).ShouldBe("RIFF");
        System.Text.Encoding.ASCII.GetString(wav, 8, 4).ShouldBe("WAVE");
        BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(22, 2)).ShouldBe((ushort)1); // channels
        BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(24, 4)).ShouldBe(16_000u);
        BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(34, 2)).ShouldBe((ushort)16); // bits
        BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(40, 4)).ShouldBe((uint)pcm.Length);
        wav.Length.ShouldBe(44 + pcm.Length);
    }

    [Fact]
    public void Patches_the_sizes_when_the_file_is_closed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mumblr-{Guid.NewGuid():N}.wav");
        try
        {
            using (var writer = new WavWriter(path))
            {
                writer.Write(new byte[160]);
                writer.Write(new byte[160]);
                writer.DataBytes.ShouldBe(320);
            }

            var bytes = File.ReadAllBytes(path);
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(40, 4)).ShouldBe(320u);
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4)).ShouldBe((uint)(36 + 320));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Duration_matches_the_byte_count()
    {
        PcmFormat.Duration(32_000).ShouldBe(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void A_recording_that_is_still_running_can_be_played_and_read()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mumblr-{Guid.NewGuid():N}.wav");
        try
        {
            using var writer = new WavWriter(path);
            writer.Write([.. Enumerable.Repeat((byte)1, 320)]);
            writer.Checkpoint();
            writer.Write([.. Enumerable.Repeat((byte)2, 320)]);
            writer.Checkpoint();

            ReadShared(path)[40..44].ShouldBe(BitConverter.GetBytes(640));
            WavWriter.ReadPcm(path, 160, 480).ShouldBe([.. Enumerable.Repeat((byte)1, 160), .. Enumerable.Repeat((byte)2, 160)]);

            writer.Write(new byte[320]);
            writer.Dispose();
            ReadShared(path).Length.ShouldBe(44 + 960);
            ReadShared(path)[40..44].ShouldBe(BitConverter.GetBytes(960));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_crash_costs_five_seconds_at_most()
    {
        using var stream = new MemoryStream();
        using var writer = new WavWriter(stream, ownsStream: false);

        for (var second = 1; second <= 12; second++)
        {
            writer.Write(new byte[PcmFormat.BytesPerSecond]);

            // Nobody has closed it, and what the header does not know of is not played.
            stream.Length.ShouldBe(44 + (second * PcmFormat.BytesPerSecond));
            var known = BitConverter.ToInt32(stream.ToArray(), 40);
            known.ShouldBeGreaterThan(0);
            (second - (known / PcmFormat.BytesPerSecond)).ShouldBeLessThan(5);
        }
    }

    private static byte[] ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }
}
