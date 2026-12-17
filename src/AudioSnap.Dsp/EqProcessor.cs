using System.Numerics;

namespace AudioSnap.Dsp;

/// <param name="InputPeak">Maximum absolute sanitized input in this block.</param>
/// <param name="OutputPeak">Maximum absolute pre-saturation output in this block, including any comparison trim.</param>
/// <param name="ClippedSamples">Individual channel samples whose magnitudes exceed full scale before output saturation.</param>
/// <param name="InvalidInputSamples">NaN, infinity or out-of-bound input samples sanitized by the processor.</param>
public readonly record struct EqMeters(double InputPeak, double OutputPeak, long ClippedSamples, long InvalidInputSamples)
{
    public double OutputPeakDbFs => OutputPeak == 0 ? double.NegativeInfinity : 20 * Math.Log10(OutputPeak);
    public double InputPeakDbFs => InputPeak == 0 ? double.NegativeInfinity : 20 * Math.Log10(InputPeak);
}

/// <summary>
/// Streaming in-place EQ over interleaved normalized floats. One instance per stream; no global audio or device access.
/// Not thread-safe. Create/change a processor away from audio callbacks, then transfer ownership between blocks.
/// </summary>
public sealed class EqProcessor
{
    private readonly Biquad[] filters;
    private readonly State[] state;
    private readonly double preamp;
    public const double MaximumCenterRatio = 0.49;
    public int SampleRate { get; }
    public int Channels { get; }
    public EqPreset Preset { get; }
    public IReadOnlyList<EqBand> SkippedBands { get; }

    public EqProcessor(EqPreset preset, int sampleRate, int channels)
    {
        if (sampleRate is < EqLimits.MinSampleRate or > EqLimits.MaxSampleRate) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (channels is < 1 or > EqLimits.MaxChannels) throw new ArgumentOutOfRangeException(nameof(channels));
        Preset = EqLimits.Snapshot(preset);
        SampleRate = sampleRate;
        Channels = channels;
        preamp = Amplitude(Preset.PreampDb);
        var valid = new List<Biquad>();
        var skipped = new List<EqBand>();
        foreach (var band in Preset.Bands)
        {
            // Never clamp a saved frequency into a different audible frequency on a lower-rate file.
            if (band.FrequencyHz > sampleRate * MaximumCenterRatio) { skipped.Add(band); continue; }
            if (EqLimits.UsesGain(band.Kind) && band.GainDb == 0) continue;
            valid.Add(Biquad.Design(band, sampleRate));
        }
        filters = valid.ToArray();
        state = new State[filters.Length * channels];
        SkippedBands = Array.AsReadOnly(skipped.ToArray());
    }

    /// <summary>Clear filter history after seeking or changing sources, not between normal blocks.</summary>
    public void Reset() => Array.Clear(state);

    /// <summary>
    /// Processes full frames without allocations. Bypass preserves normal input sample bits with zero trim and
    /// still updates wet filter history, so toggling does not restart the filters. The monitor output defaults to
    /// full-scale saturation; clipped sample count and peak always describe the original, unclamped output.
    /// </summary>
    public EqMeters Process(Span<float> interleaved, bool bypass = false, double comparisonTrimDb = 0, bool clampOutput = true)
    {
        if (interleaved.Length % Channels != 0) throw new ArgumentException("A buffer must contain complete interleaved frames.", nameof(interleaved));
        if (!EqLimits.InRange(comparisonTrimDb, -EqLimits.MaxComparisonAttenuationDb, 0))
            throw new ArgumentOutOfRangeException(nameof(comparisonTrimDb), "Comparison trim is attenuation only.");
        double trim = Amplitude(comparisonTrimDb), inputPeak = 0, outputPeak = 0;
        long clipped = 0, invalid = 0;
        for (int i = 0; i < interleaved.Length; i++)
        {
            double dry = interleaved[i];
            if (!double.IsFinite(dry)) { dry = 0; invalid++; }
            else if (Math.Abs(dry) > 64) { dry = Math.CopySign(64, dry); invalid++; }
            inputPeak = Math.Max(inputPeak, Math.Abs(dry));
            double wet = dry * preamp;
            int offset = (i % Channels) * filters.Length;
            for (int f = 0; f < filters.Length; f++) wet = filters[f].Apply(wet, ref state[offset + f]);
            double signal = (bypass ? dry : wet) * trim;
            double peak = Math.Abs(signal);
            outputPeak = Math.Max(peak, outputPeak);
            if (peak > 1) clipped++;
            interleaved[i] = (float)(clampOutput ? Math.Clamp(signal, -1, 1) : signal);
        }
        return new(inputPeak, outputPeak, clipped, invalid);
    }

    /// <summary>Theoretical response of the active filters/preamp, independent of signal history.</summary>
    public double ResponseDb(double frequencyHz)
    {
        if (!EqLimits.InRange(frequencyHz, 0, SampleRate * 0.5))
            throw new ArgumentOutOfRangeException(nameof(frequencyHz));
        Complex z = Complex.FromPolarCoordinates(1, -2 * Math.PI * frequencyHz / SampleRate), z2 = z * z;
        double db = Preset.PreampDb;
        foreach (var filter in filters)
        {
            var gain = ((filter.B0 + filter.B1 * z + filter.B2 * z2) /
                (1 + filter.A1 * z + filter.A2 * z2)).Magnitude;
            db += 20 * Math.Log10(Math.Max(gain, 1e-20));
        }
        return db;
    }

    /// <summary>Approximate positive peak gain over the response curve. Transient clips must still be measured.</summary>
    public double EstimateBoostDb()
    {
        double peak = Math.Max(ResponseDb(0), ResponseDb(SampleRate * 0.5));
        double limit = SampleRate * 0.5;
        const int points = 2048;
        for (int i = 0; i <= points; i++)
            peak = Math.Max(peak, ResponseDb(10 * Math.Pow(limit / 10, i / (double)points)));
        foreach (var band in Preset.Bands)
            if (band.FrequencyHz <= SampleRate * MaximumCenterRatio) peak = Math.Max(peak, ResponseDb(band.FrequencyHz));
        return Math.Max(0, peak);
    }
    internal static double Amplitude(double db) => Math.Pow(10, db / 20);

    private struct State { public double Z1, Z2; }
    private readonly record struct Biquad(double B0, double B1, double B2, double A1, double A2)
    {
        public double Apply(double x, ref State s)
        {
            double y = B0 * x + s.Z1;
            double z1 = B1 * x - A1 * y + s.Z2, z2 = B2 * x - A2 * y;
            // Flush inaudibly tiny tails so silence never leaves denormal state in the renderer.
            s.Z1 = Math.Abs(z1) < 1e-30 ? 0 : z1;
            s.Z2 = Math.Abs(z2) < 1e-30 ? 0 : z2;
            return y;
        }

        public static Biquad Design(EqBand band, int rate)
        {
            // Biquad designs follow Robert Bristow-Johnson's Audio EQ Cookbook.
            double w = 2 * Math.PI * band.FrequencyHz / rate;
            double c = Math.Cos(w), alpha = Math.Sin(w) / (2 * band.Q);
            double a = Math.Pow(10, band.GainDb / 40), s = 2 * Math.Sqrt(a) * alpha;
            double p = a + 1, m = a - 1;
            var (b0, b1, b2, a0, a1, a2) = band.Kind switch
            {
                FilterKind.Peak => (1 + alpha * a, -2 * c, 1 - alpha * a, 1 + alpha / a, -2 * c, 1 - alpha / a),
                FilterKind.LowPass => ((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + alpha, -2 * c, 1 - alpha),
                FilterKind.HighPass => ((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + alpha, -2 * c, 1 - alpha),
                FilterKind.Notch => (1, -2 * c, 1, 1 + alpha, -2 * c, 1 - alpha),
                FilterKind.LowShelf => (a * (p - m * c + s), 2 * a * (m - p * c), a * (p - m * c - s),
                    p + m * c + s, -2 * (m + p * c), p + m * c - s),
                FilterKind.HighShelf => (a * (p + m * c + s), -2 * a * (m + p * c), a * (p + m * c - s),
                    p - m * c + s, 2 * (m - p * c), p - m * c - s),
                _ => throw new ArgumentOutOfRangeException(nameof(band)),
            };
            var filter = new Biquad(b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);
            // Jury stability inequalities for the normalized real second-order denominator.
            if (!double.IsFinite(filter.B0) || !double.IsFinite(filter.B1) || !double.IsFinite(filter.B2) ||
                !(Math.Abs(filter.A2) < 1 && 1 + filter.A1 + filter.A2 > 0 && 1 - filter.A1 + filter.A2 > 0))
                throw new InvalidOperationException("The requested EQ filter does not have stable poles.");
            return filter;
        }
    }
}

/// <summary>Integrated electrical RMS estimate over the same dry/wet excerpt, not LUFS or a peak guarantee.</summary>
public sealed class CompareLevel
{
    private double dryMeanSquare, wetMeanSquare;
    public long SampleCount { get; private set; }
    public void Accumulate(ReadOnlySpan<float> dry, ReadOnlySpan<float> wet)
    {
        if (dry.Length != wet.Length) throw new ArgumentException("Compare the same frames in both versions.");
        for (int i = 0; i < dry.Length; i++)
        {
            if (!float.IsFinite(dry[i]) || !float.IsFinite(wet[i])) continue;
            if (SampleCount == long.MaxValue) return;
            SampleCount++;
            double a = dry[i], b = wet[i];
            dryMeanSquare += (a * a - dryMeanSquare) / SampleCount;
            wetMeanSquare += (b * b - wetMeanSquare) / SampleCount;
        }
    }
    public (double BypassTrimDb, double EqTrimDb) Attenuation()
    {
        // Don't turn a near-silent excerpt into an exaggerated comparison trim.
        if (SampleCount == 0 || dryMeanSquare < 1e-9 || wetMeanSquare < 1e-9) return (0, 0);
        double delta = 10 * Math.Log10(wetMeanSquare / dryMeanSquare);
        return (Math.Clamp(delta, -EqLimits.MaxComparisonAttenuationDb, 0), Math.Clamp(-delta, -EqLimits.MaxComparisonAttenuationDb, 0));
    }
    public void Reset() { dryMeanSquare = wetMeanSquare = 0; SampleCount = 0; }
}
