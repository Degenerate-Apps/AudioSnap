using System.Text;
using AudioSnap.Dsp;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL " + name);
    Console.WriteLine("PASS " + name);
    checks++;
}
void Throws<T>(Action operation, string name) where T : Exception
{
    bool thrown = false;
    try { operation(); } catch (T) { thrown = true; }
    Check(thrown, name);
}
const int rate = 48000;
EqPreset Make(double preamp = 0, params EqBand[] bands) => new("Fixture", preamp, bands);
static float[] Tone(double hz, int rate, int count, float gain = .1f) =>
    Enumerable.Range(0, count).Select(i => gain * (float)Math.Sin(2 * Math.PI * i * hz / rate)).ToArray();
static double Rms(float[] a, int start = 0) => Math.Sqrt(a.Skip(start).Average(x => (double)x * x));
static bool Near(double a, double b, double tolerance = 1e-7) => Math.Abs(a - b) <= tolerance;

var dry = Tone(1000, rate, rate);
var flat = new EqProcessor(GraphicEq.Create("Flat", new double[10]), rate, 1);
var wet = dry.ToArray();
var flatMeters = flat.Process(wet);
Check(dry.SequenceEqual(wet) && flatMeters.ClippedSamples == 0 && Near(flat.ResponseDb(1000), 0), "Flat graphic preset is sample-identical");
var peak = new EqProcessor(Make(0, new EqBand(FilterKind.Peak, 1000, 6, 1.4)), rate, 1);
wet = dry.ToArray();
peak.Process(wet);
Check(Near(20 * Math.Log10(Rms(wet, rate / 2) / Rms(dry, rate / 2)), 6, .01) && Near(peak.ResponseDb(1000), 6, .00001),
    "Peak filter realizes 6 dB at its center in actual processed audio and response graph");
Check(Math.Abs(peak.ResponseDb(50)) < .04 && Math.Abs(peak.ResponseDb(10000)) < .04, "Peak is local to the intended band");
Check(Near(peak.EstimateBoostDb(), 6, .01), "Headroom estimates peak boost, not a guaranteed limiter");
var cut = new EqProcessor(Make(0, new EqBand(FilterKind.Peak, 1000, -9, 2)), rate, 1);
Check(Near(cut.ResponseDb(1000), -9, .00001) && cut.EstimateBoostDb() < .0001, "Peak cut and no required positive boost allowance");
var low = new EqProcessor(Make(0, new EqBand(FilterKind.LowShelf, 250, 9)), rate, 1);
var high = new EqProcessor(Make(0, new EqBand(FilterKind.HighShelf, 3000, -6)), rate, 1);
Check(Near(low.ResponseDb(0), 9, .0001) && Near(low.ResponseDb(10000), 0, .01), "Low shelf boosts only its side of the spectrum");
Check(Near(high.ResponseDb(0), 0, .0001) && Near(high.ResponseDb(rate / 2), -6, .0001), "High shelf attenuates only its side of the spectrum");
var lowPass = new EqProcessor(Make(0, new EqBand(FilterKind.LowPass, 3000, 0)), rate, 1);
var highPass = new EqProcessor(Make(0, new EqBand(FilterKind.HighPass, 3000, 0)), rate, 1);
var notch = new EqProcessor(Make(0, new EqBand(FilterKind.Notch, 3000, 0, 2)), rate, 1);
Check(Near(lowPass.ResponseDb(3000), -3.0103, .01) && lowPass.ResponseDb(14000) < -30, "Low-pass cutoff and stop-band correct");
Check(Near(highPass.ResponseDb(3000), -3.0103, .01) && highPass.ResponseDb(100) < -50, "High-pass cutoff and stop-band correct");
Check(notch.ResponseDb(3000) < -95 && Math.Abs(notch.ResponseDb(200)) < .02, "Notch attenuates only its target band");

var nyquist = new EqProcessor(Make(0, new EqBand(FilterKind.Peak, 18000, 6), new EqBand(FilterKind.Peak, 3900, 0)), 8000, 1);
Check(nyquist.SkippedBands.Count == 1 && nyquist.SkippedBands[0].FrequencyHz == 18000 && nyquist.Preset.Bands.Count == 2, "Unusable near/over Nyquist band skipped without changing preset");
var worst = new EqProcessor(Make(0, new EqBand(FilterKind.Peak, 20, 18, 12), new EqBand(FilterKind.LowShelf, 20, 18, .1)), 192000, 1);
var impulse = new float[192000]; impulse[0] = .01f; worst.Process(impulse, clampOutput: false);
Check(impulse.All(float.IsFinite) && Math.Abs(impulse[^1]) < .0001, "Extreme supported poles settle and remain finite");
var extremeConfigurations = (
    from fs in new[] { 8000, 44100, 48000, 96000, 192000 }
    from kind in Enum.GetValues<FilterKind>()
    from centre in new[] { 20d, Math.Min(20000, fs * .489) }
    from q in new[] { EqLimits.MinQ, EqLimits.MaxQ }
    from gain in new[] { -18d, 18d }
    select (fs, kind, centre, q, gain)).ToArray();
Check(extremeConfigurations.All(config =>
{
    var (fs, kind, centre, q, gain) = config;
    var eq = new EqProcessor(Make(0, new EqBand(kind, centre, EqLimits.UsesGain(kind) ? gain : 0, q)), fs, 1);
    var signal = new float[256]; signal[0] = .01f; eq.Process(signal, clampOutput: false);
    return signal.All(float.IsFinite) && double.IsFinite(eq.ResponseDb(centre));
}), $"{extremeConfigurations.Length} extreme band configurations compile stable finite filters");
var stereo = new EqProcessor(Make(0, new EqBand(FilterKind.Peak, 1000, 6)), rate, 2);
var channels = new[] { 1f, 0, 0, 0, 0, 0, 0, 0 };
stereo.Process(channels);
Check(channels[1] == 0 && channels[3] == 0 && channels[5] == 0 && channels[7] == 0, "Per-channel states do not bleed");
var one = new EqProcessor(Make(0, new EqBand(FilterKind.Peak, 1000, 6)), rate, 1);
var split = new EqProcessor(one.Preset, rate, 1);
var a = dry.ToArray(); var b = dry.ToArray(); one.Process(a);
split.Process(b.AsSpan(0, 213)); split.Process(b.AsSpan(213));
Check(a.SequenceEqual(b), "Block sizes do not change the result");
split.Reset(); b = dry.ToArray();
split.Process(b.AsSpan(0, 500), bypass: true); split.Process(b.AsSpan(500));
Check(b.AsSpan(0, 500).SequenceEqual(dry.AsSpan(0, 500)) && b.AsSpan(500).SequenceEqual(a.AsSpan(500)), "Bypass is exact and keeps the wet state warm");
var hot = new EqProcessor(Make(6), rate, 1);
var hotSamples = new float[] { .8f, -.9f, .1f, float.NaN, float.PositiveInfinity, 1e20f };
var meter = hot.Process(hotSamples);
Check(meter.ClippedSamples == 3 && meter.InvalidInputSamples == 3 && meter.OutputPeak > 1 && meter.OutputPeakDbFs > 0 &&
    hotSamples.Max() == 1 && hotSamples.Min() == -1 && hotSamples[3] == 0 && hotSamples[4] == 0, "Measured overload and invalid sample handling precede explicit playback saturation");
var linearWet = new[] { .8f }; var preMeter = hot.Process(linearWet, clampOutput: false);
Check(linearWet[0] > 1 && preMeter.ClippedSamples == 1, "Unclamped float path preserves measured overload for analysis");
Check(Near(new EqProcessor(Make(-6), rate, 1).ResponseDb(1000), -6), "Preamp reduction appears in modeled response");
var levels = new CompareLevel();
var loud = dry.Select(x => x * 2).ToArray();
levels.Accumulate(dry.AsSpan(0, 250), loud.AsSpan(0, 250));
levels.Accumulate(dry.AsSpan(250), loud.AsSpan(250));
var trims = levels.Attenuation();
Check(trims.BypassTrimDb == 0 && Near(trims.EqTrimDb, -6.020599913, .000001), "RMS matching attenuates louder EQ, never boosts dry");
var matched = new EqProcessor(Make(20 * Math.Log10(2)), rate, 1);
a = dry.ToArray(); matched.Process(a, comparisonTrimDb: trims.EqTrimDb);
Check(Near(Rms(a), Rms(dry), 1e-7), "Applying match trim compares at equal RMS");
levels.Reset(); levels.Accumulate(loud, dry);
Check(levels.Attenuation().EqTrimDb == 0 && levels.Attenuation().BypassTrimDb < -6, "Louder dry path is attenuated for A/B");
levels.Reset(); levels.Accumulate(new float[10], new float[10]);
Check(levels.Attenuation() == (0d, 0d), "Silence does not create automatic gain");
Throws<ArgumentException>(() => stereo.Process(new float[3]), "Reject partial interleaved frames");
Throws<ArgumentOutOfRangeException>(() => hot.Process(new float[3], comparisonTrimDb: 1), "Comparison cannot boost playback");
Throws<ArgumentOutOfRangeException>(() => new EqProcessor(Make(), 441000, 1), "Reject unsupported sample rate");
Throws<ArgumentException>(() => new EqProcessor(Make(0, new EqBand(FilterKind.Peak, 800, 2, double.NaN)), rate, 1), "Reject nonfinite coefficient input");
Throws<ArgumentException>(() => new EqProcessor(Make(0, new EqBand(FilterKind.LowPass, 800, 2)), rate, 1), "Reject misleading applied gain on pass filters");
var mutable = new List<EqBand> { new(FilterKind.Peak, 1000, 6) };
var immutable = new EqProcessor(new("Immutable", 0, mutable), rate, 1); mutable.Clear();
Check(immutable.Preset.Bands.Count == 1, "Processor snapshots caller-provided mutable presets");

using var saved = new MemoryStream();
PresetJson.Write(saved, one.Preset);
saved.Position = 0;
var reread = PresetJson.Read(saved);
Check(reread.Name == one.Preset.Name && reread.PreampDb == one.Preset.PreampDb && reread.Bands.SequenceEqual(one.Preset.Bands), "Strict portable schema round-trips");
void RejectJson(string value, string reason) => Throws<InvalidDataException>(
    () => PresetJson.Read(new MemoryStream(Encoding.UTF8.GetBytes(value))), reason);
var goodJson = Encoding.UTF8.GetString(saved.ToArray());
RejectJson(goodJson.Replace("\"version\": 1", "\"version\": 2"), "Reject unknown preset version");
RejectJson(goodJson.Replace("\"version\": 1", "\"version\": 1, \"version\": 1"), "Reject duplicate fields");
RejectJson(goodJson.Replace("\"version\": 1", "\"version\": 1, \"playbackDevice\": \"fixture\""), "Reject route or device fields");
RejectJson(goodJson.Replace("\"Peak\"", "\"0\""), "Reject numeric string filter type");
RejectJson(goodJson.Replace("\"frequencyHz\": 1000", "\"frequencyHz\": 1e400"), "Reject nonfinite JSON number");
RejectJson(goodJson + new string(' ', EqLimits.MaxPresetBytes), "Reject oversized preset before parsing");
using var marked = new MemoryStream(new byte[] { 239, 187, 191 }.Concat(saved.ToArray()).ToArray());
Check(PresetJson.Read(marked).Name == one.Preset.Name, "Optional BOM is counted and accepted");

static byte[] Wave(int tag, int bits, int chans, int frequency, byte[] audio, bool extensible = false, bool duplicateData = false)
{
    using var stream = new MemoryStream();
    using var w = new BinaryWriter(stream);
    void Four(string id) => w.Write(Encoding.ASCII.GetBytes(id));
    void Chunk(string id, byte[] data) { Four(id); w.Write(data.Length); w.Write(data); if ((data.Length & 1) != 0) w.Write((byte)0); }
    Four("RIFF"); w.Write(0); Four("WAVE");
    using var f = new MemoryStream();
    using (var fmt = new BinaryWriter(f, Encoding.ASCII, leaveOpen: true))
    {
        fmt.Write((ushort)(extensible ? 0xfffe : tag)); fmt.Write((ushort)chans); fmt.Write(frequency);
        int align = chans * (bits / 8);
        fmt.Write(frequency * align); fmt.Write((ushort)align); fmt.Write((ushort)bits);
        if (extensible) {
            fmt.Write((ushort)22); fmt.Write((ushort)bits); fmt.Write(0);
            fmt.Write(new Guid(tag == 1 ? "00000001-0000-0010-8000-00aa00389b71" : "00000003-0000-0010-8000-00aa00389b71").ToByteArray());
        }
    }
    Chunk("fmt ", f.ToArray());
    Chunk("JUNK", new byte[] { 1, 2, 3 });
    Chunk("data", audio);
    if (duplicateData) Chunk("data", audio);
    stream.Position = 4; w.Write((int)stream.Length - 8);
    return stream.ToArray();
}
var wav = Wave(1, 16, 2, rate, [0, 128, 0, 0, 255, 127, 0, 64]);
using var input = new MemoryStream(wav);
using (var decode = WavReader.Open(input, leaveOpen: true))
{
    var decoded = new float[6];
    Check(decode.SampleRate == rate && decode.Channels == 2 && decode.FrameCount == 2 &&
        decode.ReadFrames(decoded) == 2 && decode.ReadFrames(decoded) == 0, "PCM stereo streams only actual available complete frames");
    Check(decoded[0] == -1 && decoded[1] == 0 && Near(decoded[2], 32767 / 32768d) && decoded[3] == .5f && decoded[4] == 0, "PCM normalization and channel order");
    decode.SeekFrame(1);
    Check(decode.ReadFrames(decoded.AsSpan(0, 2)) == 1 && Near(decoded[0], 32767 / 32768d), "Seek positions frame-aligned without rereading the header");
}
Check(input.CanRead, "leaveOpen preserves caller ownership");
using (var twentyFour = WavReader.Open(new MemoryStream(Wave(1, 24, 1, rate, [0, 0, 128, 0, 0, 64], extensible: true))))
{
    var decoded = new float[2];
    Check(twentyFour.ReadFrames(decoded) == 2 && decoded.SequenceEqual(new[] { -1f, .5f }), "Extensible PCM24 sign-extends negative samples");
}
using (var ieee = WavReader.Open(new MemoryStream(Wave(3, 32, 1, rate, BitConverter.GetBytes(float.NaN).Concat(BitConverter.GetBytes(1.5f)).ToArray(), extensible: true))))
{
    var decoded = new float[2];
    Check(ieee.ReadFrames(decoded) == 2 && decoded.SequenceEqual(new[] { 0f, 1.5f }), "Float WAV sanitizes NaN but retains finite over-range for meters");
}
using (var bytes = WavReader.Open(new MemoryStream(Wave(1, 8, 1, rate, [0, 128, 255]))))
{
    var decoded = new float[3];
    Check(bytes.ReadFrames(decoded) == 3 && decoded.SequenceEqual(new[] { -1f, 0f, 127f / 128 }), "Unsigned PCM8 and odd padding supported");
}
using (var thirtyTwo = WavReader.Open(new MemoryStream(Wave(1, 32, 1, rate, [0,0,0,128,0,0,0,64]))))
{
    var decoded = new float[2];
    Check(thirtyTwo.ReadFrames(decoded) == 2 && decoded.SequenceEqual(new[] { -1f, .5f }), "Signed PCM32 supported");
}
Throws<InvalidDataException>(() => WavReader.Open(new MemoryStream(wav[..^1])), "Truncated WAV rejected");
Throws<InvalidDataException>(() => WavReader.Open(new MemoryStream(Wave(1, 16, 2, rate, [1, 2]))), "WAV partial interleaved frame rejected");
Throws<InvalidDataException>(() => WavReader.Open(new MemoryStream(Wave(1, 16, 1, rate, [1, 2], duplicateData: true))), "Ambiguous duplicate WAV data rejected");
Throws<InvalidDataException>(() => WavReader.Open(new MemoryStream(Wave(7, 16, 1, rate, [1, 2]))), "Unsupported compressed WAV rejected");
var forged = wav.ToArray(); Array.Fill(forged, byte.MaxValue, 4, 4);
Throws<InvalidDataException>(() => WavReader.Open(new MemoryStream(forged)), "Forged WAV container size rejected before decoding");
using var truncatedLater = new MemoryStream(wav.ToArray());
using var tracked = WavReader.Open(truncatedLater, leaveOpen: true);
truncatedLater.SetLength(wav.Length - 1);
Throws<EndOfStreamException>(() => tracked.ReadFrames(new float[4]), "An unexpectedly changed stream is not read past EOF");
// A/B renderer tests use synthetic tones and re-open the actual exported PCM16 WAV.
static (AuditionComparison.Result Result,float[] Output) Audition(byte[] source,EqPreset preset)
{
    using var input=new MemoryStream(source);using var output=new MemoryStream();
    var r=AuditionComparison.Render(input,output,preset);
    output.Position=0;using var decoded=WavReader.Open(output,leaveOpen:true);
    var samples=new float[checked((int)decoded.FrameCount*decoded.Channels)];
    if(decoded.ReadFrames(samples)!=decoded.FrameCount)throw new Exception("Export decode incomplete");
    return (r,samples);
}
static byte[] FloatSamples(IEnumerable<float> samples)=>samples.SelectMany(BitConverter.GetBytes).ToArray();
var monoSource=Wave(3,32,1,rate,FloatSamples(Tone(1000,rate,rate,.9f)));
var monoAB=Audition(monoSource,Make(12));
var mr=monoAB.Result;var outputMono=monoAB.Output;
Check(outputMono.Length==rate*2+rate/2&&mr.ExcerptFrames==rate&&mr.GapFrames==rate/2,"Mono A/B is identical duration plus half-second gap");
Check(outputMono.AsSpan(rate,rate/2).ToArray().All(x=>x==0)&&outputMono[0]==0&&outputMono[rate-1]==0&&outputMono[rate+rate/2]==0&&outputMono[^1]==0,"Both excerpt boundaries fade and comparison gap is silent");
Check(Near(mr.DryTrimDb,0)&&Near(mr.EqTrimDb,-12,.01)&&mr.SharedHeadroomDb<0&&mr.ModeledClipSamples>0,"Hot boost attenuates EQ and applies common peak allowance, retains pre-trim clip reporting");
Check(Math.Abs(20*Math.Log10(mr.DryRms/mr.EqRms))<.01&&Math.Max(mr.DryPeak,mr.EqPeak)<=Math.Pow(10,-1d/20)+1e-5,"Exported PCM has matched electrical RMS and -1 dBFS sample peak ceiling");
Check(monoSource.SequenceEqual(Wave(3,32,1,rate,FloatSamples(Tone(1000,rate,rate,.9f)))),"Input fixture bytes unchanged after rendering");
var stereoTone=Enumerable.Range(0,rate).SelectMany(i=>new[]{.25f*(float)Math.Sin(2*Math.PI*i*100/rate),.25f*(float)Math.Sin(2*Math.PI*i*4000/rate)});
var stereoAB=Audition(Wave(3,32,2,rate,FloatSamples(stereoTone)),Make(0,new EqBand(FilterKind.LowShelf,250,12)));
var sr=stereoAB.Result;var sout=stereoAB.Output;
Check(sr.Channels==2&&sout.Length==(rate*2+rate/2)*2&&sr.EqTrimDb<0,"Stereo A/B preserves channel count and attenuation-only comparison");
double LeftRatio(int offset)=>Rms(sout.Skip(offset).Take(rate*2).Where((_,i)=>i%2==0).ToArray())/Rms(sout.Skip(offset).Take(rate*2).Where((_,i)=>i%2==1).ToArray());
Check(LeftRatio((rate+rate/2)*2)>LeftRatio(0)*2.5,"Actual exported EQ changes bass balance without channel mixing");
var silence=Audition(Wave(3,32,1,8000,FloatSamples(new float[800])),Make(18));
Check(silence.Output.All(x=>x==0)&&silence.Result.DryTrimDb==0&&silence.Result.EqTrimDb==0,"Silent source remains silent with no invented RMS gain");
var longAB=Audition(Wave(1,16,1,8000,new byte[11*8000*2]),Make());
Check(longAB.Result.ExcerptFrames==80000&&longAB.Output.Length==164000,"Long source uses first ten seconds only");
Throws<InvalidDataException>(()=>Audition(Wave(1,16,3,8000,new byte[6]),Make()),"Unsupported multi-channel source rejected rather than remapped");
Throws<InvalidDataException>(()=>Audition(wav[..^1],Make()),"Truncated input rejected before producing a comparison");
using var sameStream=new MemoryStream(monoSource);
Throws<ArgumentException>(()=>AuditionComparison.Render(sameStream,sameStream,Make()),"Comparison never targets its input stream");
var quiet=Audition(Wave(3,32,1,8000,FloatSamples(Tone(200,8000,800,.000001f))),Make(18));
Check(quiet.Result.DryTrimDb==0&&quiet.Result.EqTrimDb==0&&quiet.Output.All(float.IsFinite),"Near-silence never creates automatic gain and stays finite");
var lowerRate=Audition(Wave(3,32,1,8000,FloatSamples(Tone(200,8000,800,.2f))),Make(0,new EqBand(FilterKind.Peak,19000,15)));
Check(lowerRate.Result.SkippedBands==1&&Near(lowerRate.Result.DryRms,lowerRate.Result.EqRms),"High EQ bands are skipped honestly at lower sample rates");
var extremeAB=Audition(Wave(3,32,2,192000,FloatSamples(Enumerable.Range(0,96000).SelectMany(i=>new[]{.8f*(float)Math.Sin(i/4d),.2f*(float)Math.Sin(i/7d)}))),
    Make(24,Enumerable.Repeat(new EqBand(FilterKind.Peak,7000,18,12),EqLimits.MaxBands).ToArray()));
Check(extremeAB.Output.All(float.IsFinite)&&Math.Max(extremeAB.Result.DryPeak,extremeAB.Result.EqPeak)<=Math.Pow(10,-1d/20)+1e-5,"Maximum active-band count with extreme gain and high-rate stereo remains bounded");
using var canceledSource=new MemoryStream(monoSource);
using var canceledOutput=new MemoryStream();
using var cancellation=new CancellationTokenSource();cancellation.Cancel();
Throws<OperationCanceledException>(()=>AuditionComparison.Render(canceledSource,canceledOutput,Make(),cancellation.Token),"Pre-canceled renderer creates no PCM output");
Check(canceledOutput.Length==0,"Canceled renderer never writes a WAV header");
using var interruptedSource=new MemoryStream(monoSource);
using var midCancel=new CancellationTokenSource();
using var interruptedOutput=new CancelOnWrite(midCancel);
Throws<OperationCanceledException>(()=>AuditionComparison.Render(interruptedSource,interruptedOutput,Make(),midCancel.Token),"Cancellation during destination write stops the renderer");
Check(interruptedOutput.Length>44&&interruptedOutput.Length<rate*2*2+rate,"Interrupted renderer does not complete the comparison");
Console.WriteLine($"A/B mono RMS A/B {20*Math.Log10(mr.DryRms):F3}/{20*Math.Log10(mr.EqRms):F3} dBFS; peak {20*Math.Log10(mr.DryPeak):F3}/{20*Math.Log10(mr.EqPeak):F3} dBFS, original modeled clips {mr.ModeledClipSamples}");
Console.WriteLine($"A/B stereo RMS A/B {20*Math.Log10(sr.DryRms):F3}/{20*Math.Log10(sr.EqRms):F3} dBFS; L/R ratio A/B {LeftRatio(0):F3}/{LeftRatio((rate+rate/2)*2):F3}");
var namedGraphic=GraphicEq.Create("Night listening",new[]{-1d,0.5,0,1,2,-1,0.25,0,0,-2},-6);
var namedParam=new EqPreset("Dialogue", -3.25,[new(FilterKind.LowShelf,91.3,2.75,.707),new(FilterKind.Peak,1001.25,-4.25,1.2345),new(FilterKind.HighShelf,8200,1.5,2.1)]);
static EqPreset Roundtrip(EqPreset preset)
{
    using var json=new MemoryStream();
    PresetJson.Write(json,preset);json.Position=0;return PresetJson.Read(json);
}
foreach(var p in new[]{namedGraphic,namedParam})
{
    var draft=EditorPreset.Validate(Roundtrip(p));
    Check(draft.Parametric==(p==namedParam)&&draft.Preset.Name==p.Name&&draft.Preset.PreampDb==p.PreampDb&&draft.Preset.Bands.SequenceEqual(p.Bands),
        $"Named {p.Name} preset retains every field through strict JSON/editor validation");
}
foreach(var p in new[]{
    namedGraphic with{PreampDb=7},
    namedGraphic with{Bands=namedGraphic.Bands.Select((b,i)=>i==0?b with{GainDb=13}:b).ToArray()},
    namedGraphic with{Bands=namedGraphic.Bands.Select((b,i)=>i==0?b with{FrequencyHz=30}:b).ToArray()},
    namedGraphic with{Bands=namedGraphic.Bands.Select((b,i)=>i==0?b with{Q=1}:b).ToArray()},
    namedParam with{Bands=namedParam.Bands.Reverse().ToArray()},
    namedParam with{Bands=namedParam.Bands.Select((b,i)=>i==1?b with{Q=11}:b).ToArray()},
    namedParam with{Bands=namedParam.Bands.Append(new(FilterKind.Notch,400,0)).ToArray()},
    Make(0,new EqBand(FilterKind.LowPass,1000,0))})
    Throws<InvalidDataException>(()=>EditorPreset.Validate(Roundtrip(p)),"Valid portable but nonrepresentable preset rejected without simplification");
var mutableImport=namedParam.Bands.ToList();
var immutableReview=EditorPreset.Validate(namedParam with{Bands=mutableImport});mutableImport.Clear();
Check(immutableReview.Preset.Bands.Count==3,"Validated import review snapshots mutable caller data");
Console.WriteLine($"{checks} deterministic, device-free checks passed.");


sealed class CancelOnWrite(CancellationTokenSource cancellation):MemoryStream
{
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        base.Write(buffer);
        if(Length>=512)cancellation.Cancel();
    }
    public override void Write(byte[] buffer,int offset,int count)
    {
        base.Write(buffer,offset,count);
        if(Length>=512)cancellation.Cancel();
    }
}
