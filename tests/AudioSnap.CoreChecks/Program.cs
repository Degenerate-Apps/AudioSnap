using AudioSnap.Core;
using static AudioSnap.Core.AudioDirection;

int count = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine($"PASS {name}");
    count++;
}
AudioScene Scene(params SceneTarget[] targets) => new("Party", targets);
var sound = new AudioEndpoint("usb:001", "Headphones", Playback, true, 28, false);
var mic = new AudioEndpoint("usb:002", "Microphone", Microphone, true, 48, true);
var secondary = new AudioEndpoint("usb:003", "Other headphones", Playback, true, 14, false);
var otherRole = new DefaultEndpoint(Playback, AudioRole.Console, sound.Id);
var backend = new Fake(sound, mic, secondary);
backend.Defaults.Add(otherRole);
var engine = new SceneEngine(backend);
var plan = engine.Preview(Scene(new(sound.Id, Playback, 35), new(mic.Id, Microphone, 37, false)));
Check(plan.CanApply && plan.Changes.Count == 2 && backend.Attempt == 0, "Preview is read-only and contains exact playback + mic diff");
var applied = engine.Apply(plan);
Check(applied.Status == SceneStatus.Success && applied.Receipt is not null, "explicit Apply commits both fake changes");
Check(backend.Writes.Select(c => (c.After.Id, c.After.VolumePercent, c.After.IsMuted)).SequenceEqual(new[]
{
    (sound.Id, (double?)35, (bool?)false), (mic.Id, (double?)37, (bool?)true), (mic.Id, (double?)37, (bool?)false)
}), "level writes precede unmutes, with no transient volume overshoot");
Check(engine.Undo(applied.Receipt!).Status == SceneStatus.Success && backend.State[sound.Id] == sound && backend.State[mic.Id] == mic,
    "session Undo restores exact playback and microphone controls");
Check(engine.Undo(applied.Receipt!).Status == SceneStatus.Blocked, "a consumed receipt cannot be reapplied");

backend.ResetWrites();
plan = engine.Preview(Scene(new(sound.Id, Playback, 20), new("missing", Microphone, 50)));
Check(!plan.CanApply && engine.Apply(plan).Status == SceneStatus.Blocked && backend.Attempt == 0, "missing requested endpoint blocks all writes");
backend.State[mic.Id] = mic with { IsActive = false };
Check(!engine.Preview(Scene(new SceneTarget(mic.Id, Microphone, 30))).CanApply, "disconnected endpoint fails plan rather than name fallback");
backend.State[mic.Id] = mic;
Check(!engine.Preview(Scene(new SceneTarget(mic.Id, Playback, 30))).CanApply, "wrong direction fails closed");
Check(!engine.Preview(Scene(new(sound.Id, Playback, 31), new(sound.Id, Playback, 32))).CanApply, "duplicate target is rejected");
Check(!engine.Preview(Scene(new SceneTarget(mic.Id, Microphone, double.NaN))).CanApply, "non-finite target is rejected");
var clamp = engine.Preview(Scene(new SceneTarget(mic.Id, Microphone, 110)));
Check(clamp.CanApply && clamp.Notes.Count == 1 && clamp.Changes[0].After.VolumePercent == 100, "numerical clamps are explicit and visible");
Check(!engine.Preview(Scene(new SceneTarget(sound.Id, Playback, 71))).CanApply, "large audible playback jump is blocked");
backend.State[sound.Id] = sound with { VolumePercent = 70, IsMuted = true };
Check(!engine.Preview(Scene(new SceneTarget(sound.Id, Playback, IsMuted: false))).CanApply, "cannot unmute loud playback target");
backend.State[sound.Id] = sound;

var blockedRoute = engine.Preview(Scene(new(secondary.Id, Playback, 15, MakeDefaultFor: AudioRole.Console), new(mic.Id, Microphone, 30)));
Check(!blockedRoute.CanApply && blockedRoute.Reasons[0].Contains("Windows Sound Settings") &&
    engine.Apply(blockedRoute).Status == SceneStatus.Blocked && backend.Attempt == 0, "unsupported routing blocks volume changes and names the manual alternative");
plan = engine.Preview(Scene(new SceneTarget(sound.Id, Playback, MakeDefaultFor: AudioRole.Console)));
Check(plan.CanApply && engine.Apply(plan).Status == SceneStatus.NoChanges, "already-selected default is a read-only requirement, not a write");
plan = engine.Preview(Scene(new SceneTarget(sound.Id, Playback, 31, MakeDefaultFor: AudioRole.Console)));
backend.Defaults[0] = otherRole with { EndpointId = secondary.Id };
Check(engine.Apply(plan).Status == SceneStatus.Stale && backend.Attempt == 0, "default role changing after preview blocks all writes");
backend.Defaults[0] = otherRole;
plan = engine.Preview(Scene(new SceneTarget(sound.Id, Playback, 34)));
backend.State[sound.Id] = sound with { VolumePercent = 32 };
Check(engine.Apply(plan).Status == SceneStatus.Stale && backend.Attempt == 0, "external level edit invalidates existing preview");
backend.State[sound.Id] = sound;

backend.FailAt = 2;
plan = engine.Preview(Scene(new(sound.Id, Playback, 25), new(mic.Id, Microphone, 36)));
var failure = engine.Apply(plan);
Check(failure.Status == SceneStatus.RolledBack && backend.State[sound.Id] == sound && backend.State[mic.Id] == mic,
    "failure halfway through restores earlier changes");
backend.ResetWrites();
backend.UnknownAt = 2;
plan = engine.Preview(Scene(new(sound.Id, Playback, 25), new(mic.Id, Microphone, 36)));
failure = engine.Apply(plan);
Check(failure.Status == SceneStatus.RolledBack && backend.State[sound.Id] == sound && backend.State[mic.Id] == mic,
    "lost acknowledgement with observed our value compensates both controls");
backend.ResetWrites();
backend.FailAt = 2;
backend.DuringFailure = () => backend.State[sound.Id] = sound with { VolumePercent = 32 };
plan = engine.Preview(Scene(new(sound.Id, Playback, 25), new(mic.Id, Microphone, 36)));
failure = engine.Apply(plan);
Check(failure.Status == SceneStatus.RecoveryRequired && backend.State[sound.Id].VolumePercent == 32,
    "rollback cannot overwrite a concurrent outside edit and reports unconfirmed restoration");

backend.ResetWrites();
backend.State[sound.Id] = sound;
applied = engine.Apply(engine.Preview(Scene(new SceneTarget(sound.Id, Playback, 34))));
backend.State[sound.Id] = sound with { VolumePercent = 30 };
int writes = backend.Attempt;
Check(engine.Undo(applied.Receipt!).Status == SceneStatus.Stale && backend.Attempt == writes && backend.State[sound.Id].VolumePercent == 30,
    "Undo does not overwrite an outside edit");
var reader = new Fake(sound) { CanWriteLevels = false };
var readOnly = new SceneEngine(reader);
Check(!readOnly.Preview(Scene(new SceneTarget(sound.Id, Playback, 10))).CanApply && reader.Attempt == 0,
    "native read-only capability must never advertise Apply");
Check(engine.Apply(readOnly.Preview(Scene(new SceneTarget(sound.Id, Playback)))).Status == SceneStatus.Blocked, "plans are scoped to their originating engine");
Console.WriteLine($"{count} assertions passed. No Windows audio device was opened.");

sealed class Fake(params AudioEndpoint[] endpoints) : IAudioBackend
{
    public Dictionary<string, AudioEndpoint> State { get; } = endpoints.ToDictionary(e => e.Id, StringComparer.Ordinal);
    public List<DefaultEndpoint> Defaults { get; } = [];
    public List<SceneChange> Writes { get; } = [];
    public int Attempt { get; private set; }
    public int FailAt { get; set; }
    public int UnknownAt { get; set; }
    public Action? DuringFailure { get; set; }
    public bool CanWriteLevels { get; set; } = true;
    public AudioSnapshot ReadSnapshot() => new(State.Values.ToArray(), Defaults.ToArray());
    public WriteResult CompareAndWrite(AudioEndpoint expected, AudioEndpoint desired)
    {
        Attempt++;
        if (Attempt == FailAt) { DuringFailure?.Invoke(); return WriteResult.Unchanged; }
        if (!State.TryGetValue(expected.Id, out var current) || current != expected) return WriteResult.Unchanged;
        if ((expected.VolumePercent == desired.VolumePercent) == (expected.IsMuted == desired.IsMuted))
            throw new Exception("Must change exactly one control.");
        State[desired.Id] = desired;
        Writes.Add(new(expected, desired));
        return Attempt == UnknownAt ? WriteResult.Unknown : WriteResult.Applied;
    }
    public void ResetWrites() { Attempt = FailAt = UnknownAt = 0; DuringFailure = null; Writes.Clear(); }
}
