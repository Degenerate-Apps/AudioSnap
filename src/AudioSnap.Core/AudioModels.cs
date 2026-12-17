namespace AudioSnap.Core;

public enum AudioDirection { Playback, Microphone }
public enum AudioRole { Console, Multimedia, Communications }

public sealed record AudioEndpoint(string Id, string Name, AudioDirection Direction, bool IsActive, double? VolumePercent, bool? IsMuted);
public sealed record DefaultEndpoint(AudioDirection Direction, AudioRole Role, string? EndpointId);
public sealed record AudioSnapshot(IReadOnlyList<AudioEndpoint> Endpoints, IReadOnlyList<DefaultEndpoint> Defaults);
public sealed record SceneTarget(string EndpointId, AudioDirection Direction, double? VolumePercent = null, bool? IsMuted = null, AudioRole? MakeDefaultFor = null);
public sealed record AudioScene(string Name, IReadOnlyList<SceneTarget> Targets);
public sealed record SceneChange(AudioEndpoint Before, AudioEndpoint After);
public enum SceneStatus { Success, NoChanges, Blocked, Stale, RolledBack, RecoveryRequired }

/// <summary>Transport contract: compare current endpoint identity and controls before a one-control write.
/// Unknown must be returned if the completed state could not be confirmed; never promise atomic Windows hardware writes.</summary>
public interface IAudioBackend
{
    AudioSnapshot ReadSnapshot();
    WriteResult CompareAndWrite(AudioEndpoint expected, AudioEndpoint desired);
    bool CanWriteLevels => false;
}

public enum WriteResult { Applied, Unchanged, Unknown }

public sealed class ScenePlan
{
    internal ScenePlan(SceneEngine owner, AudioScene scene, IReadOnlyList<SceneChange> changes, IReadOnlyList<string> reasons, IReadOnlyList<string> notes)
    { Owner = owner; Scene = scene; Changes = changes; Reasons = reasons; Notes = notes; }

    internal SceneEngine Owner { get; }
    internal AudioScene Scene { get; }
    public string Name => Scene.Name;
    public IReadOnlyList<SceneChange> Changes { get; }
    public IReadOnlyList<string> Reasons { get; }
    public IReadOnlyList<string> Notes { get; }
    public bool CanApply => Reasons.Count == 0;
}

public sealed class SceneReceipt
{
    internal SceneReceipt(SceneEngine owner, IReadOnlyList<SceneChange> changes) { Owner = owner; Changes = changes; }
    internal SceneEngine Owner { get; }
    internal bool Used { get; set; }
    public IReadOnlyList<SceneChange> Changes { get; }
}

public sealed record SceneResult(SceneStatus Status, string Message, SceneReceipt? Receipt = null);
