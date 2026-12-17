using System.Text.Json;

namespace AudioSnap.Dsp;

public enum FilterKind { Peak, LowShelf, HighShelf, LowPass, HighPass, Notch }

public sealed record EqBand(FilterKind Kind, double FrequencyHz, double GainDb, double Q = 0.7071067811865476);
public sealed record EqPreset(string Name, double PreampDb, IReadOnlyList<EqBand> Bands);

public static class EqLimits
{
    public const int MaxBands = 24, MaxPresetBytes = 32 * 1024, MaxNameLength = 80;
    public const int MinSampleRate = 8000, MaxSampleRate = 192000, MaxChannels = 8;
    public const double MinFrequencyHz = 20, MaxFrequencyHz = 20000, MaxBandGainDb = 18, MaxPreampDb = 24;
    public const double MinQ = 0.1, MaxQ = 12, MaxComparisonAttenuationDb = 36;
    public static bool UsesGain(FilterKind kind) => kind is FilterKind.Peak or FilterKind.LowShelf or FilterKind.HighShelf;

    // Never keep the caller's mutable collection inside a realtime processor.
    public static EqPreset Snapshot(EqPreset value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrWhiteSpace(value.Name) || value.Name.Length > MaxNameLength || value.Name.Any(char.IsControl))
            throw new ArgumentException("Preset name must be nonblank and no longer than 80 characters.", nameof(value));
        int count = value.Bands?.Count ?? -1;
        if (!InRange(value.PreampDb, -MaxPreampDb, MaxPreampDb) || count is < 0 or > MaxBands)
            throw new ArgumentException("Preamp or band count is out of range.", nameof(value));
        var copy = new EqBand[count];
        for (int i = 0; i < copy.Length; i++)
        {
            var band = value.Bands![i];
            if (band is null || !Enum.IsDefined(band.Kind) || !InRange(band.FrequencyHz, MinFrequencyHz, MaxFrequencyHz) ||
                !InRange(band.GainDb, -MaxBandGainDb, MaxBandGainDb) || !InRange(band.Q, MinQ, MaxQ) ||
                (!UsesGain(band.Kind) && band.GainDb != 0))
                throw new ArgumentException($"Band {i + 1} is invalid. Pass and notch filters do not have a gain control.", nameof(value));
            copy[i] = band;
        }
        return new(value.Name, value.PreampDb, Array.AsReadOnly(copy));
    }
    internal static bool InRange(double value, double low, double high) => double.IsFinite(value) && value >= low && value <= high;
}

public static class GraphicEq
{
    // Regular octave spacing around 1 kHz. Nominal Q is approximately one octave wide.
    public static IReadOnlyList<double> FrequenciesHz { get; } = Array.AsReadOnly<double>([31.25, 62.5, 125, 250, 500, 1000, 2000, 4000, 8000, 16000]);
    public const double BandQ = 1.4142135623730951;
    public static EqPreset Create(string name, IReadOnlyList<double> gainsDb, double preampDb = 0)
    {
        ArgumentNullException.ThrowIfNull(gainsDb);
        if (gainsDb.Count != FrequenciesHz.Count) throw new ArgumentException("Ten graphic EQ sliders are required.", nameof(gainsDb));
        return EqLimits.Snapshot(new(name, preampDb,
            FrequenciesHz.Select((f, i) => new EqBand(FilterKind.Peak, f, gainsDb[i], BandQ)).ToArray()));
    }
}

/// <summary>Portable EQ data only. No routes, device identifiers, paths or executable fields.</summary>
public static class PresetJson
{
    public const string Format = "audiosnap-eq";
    public const int Version = 1;
    private static readonly string[] RootKeys = ["format", "version", "name", "preampDb", "bands"];
    private static readonly string[] BandKeys = ["kind", "frequencyHz", "gainDb", "q"];

    public static EqPreset Read(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        // Bounded even for non-seekable streams and a falsified length.
        var bytes = new byte[EqLimits.MaxPresetBytes + 1];
        int length = 0;
        while (length < bytes.Length)
        {
            int count = source.Read(bytes, length, bytes.Length - length);
            if (count == 0) break;
            length += count;
        }
        if (length > EqLimits.MaxPresetBytes) throw new InvalidDataException("Preset exceeds 32 KiB.");
        int offset = length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
        try
        {
            using var doc = JsonDocument.Parse(bytes.AsMemory(offset, length - offset), new JsonDocumentOptions { MaxDepth = 5 });
            var root = doc.RootElement;
            RequireKeys(root, RootKeys);
            if (String(root, "format") != Format || !root.GetProperty("version").TryGetInt32(out var version) || version != Version)
                throw new InvalidDataException("Unsupported preset format or version.");
            var arr = root.GetProperty("bands");
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() > EqLimits.MaxBands)
                throw new InvalidDataException("Preset contains too many bands or no band array.");
            var bands = new List<EqBand>(arr.GetArrayLength());
            foreach (var band in arr.EnumerateArray())
            {
                RequireKeys(band, BandKeys);
                string kind = String(band, "kind");
                if (!Enum.TryParse<FilterKind>(kind, ignoreCase: false, out var type) || type.ToString() != kind)
                    throw new InvalidDataException("Unknown EQ band type.");
                bands.Add(new(type, Number(band, "frequencyHz"), Number(band, "gainDb"), Number(band, "q")));
            }
            return EqLimits.Snapshot(new(String(root, "name"), Number(root, "preampDb"), bands));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("Invalid EQ preset.", ex);
        }
    }

    public static void Write(Stream destination, EqPreset preset)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var clean = EqLimits.Snapshot(preset);
        using var json = new Utf8JsonWriter(destination, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteString("format", Format);
        json.WriteNumber("version", Version);
        json.WriteString("name", clean.Name);
        json.WriteNumber("preampDb", clean.PreampDb);
        json.WriteStartArray("bands");
        foreach (var band in clean.Bands)
        {
            json.WriteStartObject();
            json.WriteString("kind", band.Kind.ToString());
            json.WriteNumber("frequencyHz", band.FrequencyHz);
            json.WriteNumber("gainDb", band.GainDb);
            json.WriteNumber("q", band.Q);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
        json.Flush();
    }

    private static void RequireKeys(JsonElement value, string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected a preset object.");
        var observed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
            if (!allowed.Contains(field.Name, StringComparer.Ordinal) || !observed.Add(field.Name))
                throw new InvalidDataException("Unexpected or duplicate preset field.");
        if (observed.Count != allowed.Length) throw new InvalidDataException("Preset is missing a field.");
    }
    private static string String(JsonElement value, string field) => value.GetProperty(field).GetString() ?? throw new InvalidDataException("Expected a preset string.");
    private static double Number(JsonElement value, string field) => value.GetProperty(field).GetDouble();
}
