namespace AudioSnap.Dsp;

/// <summary>Exact shape supported by the existing AudioSnap graphic/three-band editor.
/// Portable JSON can contain richer presets; those cannot be loaded here without losing data.</summary>
public sealed class EditorPreset
{
    public bool Parametric { get; }
    public EqPreset Preset { get; }
    private EditorPreset(bool parametric, EqPreset preset) { Parametric=parametric; Preset=preset; }

    public static EditorPreset Validate(EqPreset value)
    {
        var p=EqLimits.Snapshot(value);
        if(p.PreampDb < -12 || p.PreampDb > 6 || p.Bands.Any(b => b.GainDb < -12 || b.GainDb > 12))
            throw new InvalidDataException("Preset gain or preamp is outside this editor's exact control range.");
        bool graphic=p.Bands.Count==GraphicEq.FrequenciesHz.Count &&
            p.Bands.Select((b,i)=>b.Kind==FilterKind.Peak && b.FrequencyHz==GraphicEq.FrequenciesHz[i] && b.Q==GraphicEq.BandQ).All(x=>x);
        if(graphic)return new(false,p);
        bool parametric=p.Bands.Count==3 &&
            p.Bands[0].Kind==FilterKind.LowShelf && p.Bands[1].Kind==FilterKind.Peak &&
            p.Bands[2].Kind==FilterKind.HighShelf && p.Bands.All(b=>b.Q>=.2 && b.Q<=10);
        if(parametric)return new(true,p);
        throw new InvalidDataException("This preset uses bands, ordering, frequencies or Q outside the current editor. It was not loaded or simplified.");
    }
}
