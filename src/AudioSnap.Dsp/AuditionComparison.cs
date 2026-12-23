using System.Text;

namespace AudioSnap.Dsp;

/// <summary>Render a short, offline, dry/preset comparison. No endpoint access, no playback or source writes.</summary>
public static class AuditionComparison
{
    public const int MaxExcerptSeconds = 10;
    public const double GapSeconds = 0.5, FadeSeconds = 0.005, PeakCeilingDbFs = -1;
    public sealed record Result(int SampleRate, int Channels, int ExcerptFrames, int GapFrames,
        double DryTrimDb, double EqTrimDb, double SharedHeadroomDb, double DryRms, double EqRms,
        double DryPeak, double EqPeak, long ModeledClipSamples, int SkippedBands)
    {
        public double ExcerptSeconds => ExcerptFrames / (double)SampleRate;
    }

    /// <summary>Writes PCM16 RIFF WAVE: identical source excerpt A (dry), silence, B (current EQ).
    /// Attenuation-only RMS match and common peak headroom; not LUFS or true-peak limiting.
    /// Source must be mono/stereo and is never modified. Destination must be a different writable stream.</summary>
    public static Result Render(Stream source, Stream destination, EqPreset preset, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        if (ReferenceEquals(source, destination) || !destination.CanWrite)
            throw new ArgumentException("Use a separate writable destination.", nameof(destination));
        cancellationToken.ThrowIfCancellationRequested();
        using var wav = WavReader.Open(source, leaveOpen: true);
        if (wav.Channels is not (1 or 2)) throw new InvalidDataException("A/B export supports mono and stereo WAV only.");
        var eq = new EqProcessor(preset, wav.SampleRate, wav.Channels);
        int frames = checked((int)Math.Min(wav.FrameCount, (long)MaxExcerptSeconds * wav.SampleRate));
        int count = checked(frames * wav.Channels);
        var dry = new float[count];
        const int blockFrames = 2048;
        for (int offset=0; offset<frames; offset+=blockFrames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int n=Math.Min(blockFrames,frames-offset);
            if(wav.ReadFrames(dry.AsSpan(offset*wav.Channels,n*wav.Channels))!=n)
                throw new InvalidDataException("Incomplete WAV excerpt.");
        }
        var wet = (float[])dry.Clone();
        long modeledClips=0;
        for (int offset=0; offset<frames; offset+=blockFrames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int n=Math.Min(blockFrames,frames-offset);
            modeledClips+=eq.Process(wet.AsSpan(offset*wav.Channels,n*wav.Channels),clampOutput:false).ClippedSamples;
        }
        if (wet.Any(x => !float.IsFinite(x))) throw new InvalidDataException("EQ produced an unusable comparison output.");

        // Same short end fades on both sides; prevents hard edit clicks between excerpt and silence.
        int fade = Math.Min(frames / 2, Math.Max(1, (int)(FadeSeconds * wav.SampleRate)));
        for (int frame = 0; frame < frames; frame++)
        {
            if(frame%blockFrames==0)cancellationToken.ThrowIfCancellationRequested();
            float g = fade == 0 ? 0f : Math.Min(1f, Math.Min(frame, frames - 1 - frame) / (float)fade);
            for (int ch = 0; ch < wav.Channels; ch++)
            {
                int i = frame * wav.Channels + ch;
                dry[i] *= g;
                wet[i] *= g;
            }
        }
        var compare = new CompareLevel();
        compare.Accumulate(dry, wet);
        var (dryTrim, wetTrim) = compare.Attenuation();
        double dryGain = EqProcessor.Amplitude(dryTrim), wetGain = EqProcessor.Amplitude(wetTrim);
        double peak = 0;
        for (int i = 0; i < count; i++)
            peak = Math.Max(peak, Math.Max(Math.Abs(dry[i] * dryGain), Math.Abs(wet[i] * wetGain)));
        double ceiling = EqProcessor.Amplitude(PeakCeilingDbFs);
        double sharedGain = peak > ceiling ? ceiling / peak : 1;
        double sharedDb = 20 * Math.Log10(sharedGain);
        dryGain *= sharedGain;
        wetGain *= sharedGain;
        int gap = (int)(GapSeconds * wav.SampleRate);
        int dataBytes = checked((2*frames+gap)*wav.Channels*2);
        cancellationToken.ThrowIfCancellationRequested();
        using var writer = new BinaryWriter(destination, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8); writer.Write(36 + dataBytes); writer.Write("WAVE"u8);
        writer.Write("fmt "u8); writer.Write(16); writer.Write((ushort)1); writer.Write((ushort)wav.Channels);
        writer.Write(wav.SampleRate); writer.Write(wav.SampleRate * wav.Channels * 2);
        writer.Write((ushort)(wav.Channels * 2)); writer.Write((ushort)16);
        writer.Write("data"u8); writer.Write(dataBytes);
        var a = Write(writer, dry, dryGain, cancellationToken);
        for (int i = 0; i < gap * wav.Channels; ++i) { if(i%4096==0)cancellationToken.ThrowIfCancellationRequested();writer.Write((short)0); }
        var b = Write(writer, wet, wetGain, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        writer.Flush();
        return new(wav.SampleRate, wav.Channels, frames, gap, dryTrim, wetTrim, sharedDb,
            a.Rms,b.Rms,a.Peak,b.Peak,modeledClips,eq.SkippedBands.Count);
    }

    private static (double Rms, double Peak) Write(BinaryWriter writer, float[] samples, double gain, CancellationToken cancellationToken)
    {
        double square = 0, peak = 0;
        for(int i=0;i<samples.Length;i++)
        {
            if(i%4096==0)cancellationToken.ThrowIfCancellationRequested();
            float sample=samples[i];
            // Bound before conversion even if rounding crosses the sample-peak policy by one LSB.
            double x = Math.Clamp(sample * gain, -1, 1);
            var pcm = (short)Math.Clamp(Math.Round(x * 32767, MidpointRounding.ToEven), -32767, 32767);
            writer.Write(pcm);
            double actual = pcm / 32768d;
            square += actual * actual;
            peak = Math.Max(peak, Math.Abs(actual));
        }
        return (Math.Sqrt(square / samples.Length), peak);
    }
}
