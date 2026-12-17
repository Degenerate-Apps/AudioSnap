namespace AudioSnap.Core;

/// <summary>In-process, best-effort compensating transaction. Windows endpoint state may change outside this process.</summary>
public sealed class SceneEngine(IAudioBackend backend)
{
    private readonly object gate = new();
    public const double MaximumPlaybackIncrease = 15;
    public const double UnmuteCeiling = 60;
    private const int MaximumTargets = 32;
    private const double Epsilon = 0.01;

    public ScenePlan Preview(AudioScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        lock (gate)
        {
            if (scene.Targets is null || scene.Targets.Count > MaximumTargets || string.IsNullOrWhiteSpace(scene.Name) || scene.Name.Length > 120)
                return Plan(new AudioScene("Invalid scene", []), [], ["Invalid scene name or too many endpoints."], []);
            var frozen = scene with { Targets = Array.AsReadOnly(scene.Targets.ToArray()) };
            try { return Build(frozen, backend.ReadSnapshot()); }
            catch (Exception ex) when (ExpectedFailure(ex))
            { return Plan(frozen, [], ["Windows audio state could not be read. No changes were made."], []); }
        }
    }

    public SceneResult Apply(ScenePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        lock (gate)
        {
            if (!ReferenceEquals(this, plan.Owner) || !plan.CanApply)
                return new(SceneStatus.Blocked, "This scene is blocked. No changes were made.");
            ScenePlan fresh;
            try { fresh = Build(plan.Scene, backend.ReadSnapshot()); }
            catch (Exception ex) when (ExpectedFailure(ex)) { return new(SceneStatus.Stale, "Windows audio state could not be refreshed. Preview again."); }
            if (!fresh.CanApply || !SameChanges(plan.Changes, fresh.Changes))
                return new(SceneStatus.Stale, "Audio state changed since Preview. Preview again before applying.");
            if (plan.Changes.Count == 0) return new(SceneStatus.NoChanges, "The requested state is already active.");
            return Execute(plan.Changes, createReceipt: true);
        }
    }

    public SceneResult Undo(SceneReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        lock (gate)
        {
            if (!ReferenceEquals(this, receipt.Owner) || receipt.Used)
                return new(SceneStatus.Blocked, "This Undo is no longer available.");
            AudioSnapshot snapshot;
            try { snapshot = backend.ReadSnapshot(); }
            catch (Exception ex) when (ExpectedFailure(ex)) { return new(SceneStatus.Stale, "Windows audio state is unavailable. Nothing was restored."); }
            foreach (var change in receipt.Changes)
                if (!Unique(snapshot, change.After, out var actual) || !SameState(change.After, actual!))
                    return new(SceneStatus.Stale, "An endpoint disconnected or its controls changed after Apply. Nothing was restored.");
            var reverse = receipt.Changes.Select(c => new SceneChange(c.After, c.Before)).ToArray();
            var result = Execute(reverse, createReceipt: false);
            if (result.Status is SceneStatus.Success or SceneStatus.RecoveryRequired) receipt.Used = true;
            return result;
        }
    }

    private ScenePlan Build(AudioScene scene, AudioSnapshot snapshot)
    {
        var reasons = new List<string>(); var notes = new List<string>(); var changes = new List<SceneChange>();
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in scene.Targets)
        {
            if (target is null || string.IsNullOrWhiteSpace(target.EndpointId) || target.EndpointId.Length > 1024 ||
                !Enum.IsDefined(target.Direction) || !identifiers.Add(target.EndpointId))
            { reasons.Add("A scene has a missing, invalid, or duplicate endpoint."); continue; }
            if (!Unique(snapshot, target.EndpointId, target.Direction, out var endpoint) || !endpoint!.IsActive)
            { reasons.Add("A requested endpoint is missing, disconnected, or no longer the expected kind."); continue; }
            if (target.MakeDefaultFor is { } role &&
                (!Enum.IsDefined(role) ||
                    snapshot.Defaults.Count(r => r.Direction == target.Direction && r.Role == role) != 1 ||
                    !snapshot.Defaults.Any(r => r.Direction == target.Direction && r.Role == role && r.EndpointId == target.EndpointId)))
                reasons.Add($"Set {endpoint.Name} as the default in Windows Sound Settings, then preview again. AudioSnap does not reroute Windows audio.");
            if ((target.VolumePercent.HasValue && (!double.IsFinite(target.VolumePercent.Value) || !ValidVolume(endpoint.VolumePercent))) ||
                (target.IsMuted.HasValue && !endpoint.IsMuted.HasValue))
            { reasons.Add($"{endpoint.Name}: requested level or mute state is unavailable."); continue; }
            var desired = endpoint;
            if (target.VolumePercent is { } requested)
            {
                var bounded = Math.Clamp(requested, 0, 100);
                if (bounded != requested) notes.Add($"{endpoint.Name}: {requested:g} was limited to {bounded:g}%.");
                desired = desired with { VolumePercent = bounded };
            }
            if (target.IsMuted.HasValue) desired = desired with { IsMuted = target.IsMuted };
            if (SameState(endpoint, desired)) continue;
            if (!backend.CanWriteLevels)
                reasons.Add("This backend can show levels only. Apply is disabled.");
            if (endpoint.Direction == AudioDirection.Playback &&
                ((desired.IsMuted != true && desired.VolumePercent > endpoint.VolumePercent + MaximumPlaybackIncrease) ||
                 (endpoint.IsMuted == true && desired.IsMuted == false &&
                    (!ValidVolume(desired.VolumePercent) || desired.VolumePercent > UnmuteCeiling))))
                reasons.Add($"{endpoint.Name}: the playback increase is too large or would unmute above {UnmuteCeiling:g}%. Lower the target and preview again.");
            changes.Add(new(endpoint, desired));
        }
        return Plan(scene, changes, reasons, notes);
    }

    private SceneResult Execute(IReadOnlyList<SceneChange> changes, bool createReceipt)
    {
        var steps = Steps(changes);
        var done = new List<SceneChange>(steps.Count);
        foreach (var step in steps)
        {
            var result = Write(step);
            if (result == WriteResult.Applied) { done.Add(step); continue; }
            // A lost acknowledgement may still have changed a value. Roll it back only if its full intended endpoint
            // state is still present; otherwise report uncertainty and preserve any intervening outside changes.
            bool known = result == WriteResult.Unchanged;
            if (!known)
            {
                try
                {
                    if (Unique(backend.ReadSnapshot(), step.Before, out var observed))
                    {
                        if (SameState(observed!, step.After)) { done.Add(step); known = true; }
                        else if (SameState(observed!, step.Before)) known = true;
                    }
                }
                catch (Exception ex) when (ExpectedFailure(ex)) { }
            }
            bool complete = true;
            for (int i = done.Count - 1; i >= 0; i--)
            {
                var earlier = done[i];
                if (Write(new(earlier.After, earlier.Before)) != WriteResult.Applied) complete = false;
            }
            if (!complete || !known)
                return new(SceneStatus.RecoveryRequired, "The scene stopped, and restoration could not be confirmed. Check the affected controls in Windows Sound Settings.");
            return new(done.Count == 0 ? SceneStatus.Stale : SceneStatus.RolledBack,
                done.Count == 0 ? "The endpoint changed or refused the write. No scene controls were changed." :
                "An endpoint refused the change. Every confirmed scene change was restored.");
        }
        return new(SceneStatus.Success, createReceipt ? "Scene applied." : "Previous scene levels restored.",
            createReceipt ? new SceneReceipt(this, Array.AsReadOnly(changes.ToArray())) : null);
    }

    // Mutes first, exact bounded level changes second, unmutes last. Never change default device routing.
    private static List<SceneChange> Steps(IReadOnlyList<SceneChange> changes)
    {
        var steps = new List<SceneChange>(); var levels = new List<SceneChange>(); var unmutes = new List<SceneChange>();
        foreach (var change in changes)
        {
            var state = change.Before;
            if (state.IsMuted != true && change.After.IsMuted == true)
            { var next = state with { IsMuted = true }; steps.Add(new(state, next)); state = next; }
            if (!EqualVolume(state.VolumePercent, change.After.VolumePercent))
            { var next = state with { VolumePercent = change.After.VolumePercent }; levels.Add(new(state, next)); state = next; }
            if (state.IsMuted != change.After.IsMuted) unmutes.Add(new(state, change.After));
        }
        steps.AddRange(levels); steps.AddRange(unmutes);
        return steps;
    }

    private WriteResult Write(SceneChange change)
    {
        try { return backend.CompareAndWrite(change.Before, change.After); }
        catch (Exception ex) when (ExpectedFailure(ex)) { return WriteResult.Unknown; }
    }

    private ScenePlan Plan(AudioScene scene, List<SceneChange> changes, List<string> errors, List<string> notes) =>
        new(this, scene, changes.AsReadOnly(), errors.AsReadOnly(), notes.AsReadOnly());
    private static bool Unique(AudioSnapshot snapshot, AudioEndpoint expected, out AudioEndpoint? actual) =>
        Unique(snapshot, expected.Id, expected.Direction, out actual);
    private static bool Unique(AudioSnapshot snapshot, string id, AudioDirection direction, out AudioEndpoint? actual)
    {
        var hits = snapshot.Endpoints.Where(e => e.Id == id).Take(2).ToArray();
        actual = hits.Length == 1 && hits[0].Direction == direction ? hits[0] : null;
        return actual is not null;
    }
    private static bool SameChanges(IReadOnlyList<SceneChange> a, IReadOnlyList<SceneChange> b) =>
        a.Count == b.Count && a.Zip(b).All(pair => SameState(pair.First.Before, pair.Second.Before) && SameState(pair.First.After, pair.Second.After));
    private static bool SameState(AudioEndpoint a, AudioEndpoint b) =>
        a.Id == b.Id && a.Direction == b.Direction && a.IsActive == b.IsActive &&
        a.IsMuted == b.IsMuted && EqualVolume(a.VolumePercent, b.VolumePercent);
    private static bool EqualVolume(double? a, double? b) => a.HasValue && b.HasValue ?
        (double.IsNaN(a.Value) && double.IsNaN(b.Value)) || Math.Abs(a.Value - b.Value) <= Epsilon : a == b;
    private static bool ValidVolume(double? value) => value is >= 0 and <= 100;
    private static bool ExpectedFailure(Exception ex) => ex is IOException or InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException;
}
