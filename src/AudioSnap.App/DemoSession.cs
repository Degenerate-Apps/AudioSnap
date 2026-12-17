namespace AudioSnap.App;

// Deliberately in-memory. This file contains no platform endpoints or persistence.
internal enum Kind { Playback, Microphone }
internal sealed record Endpoint(string Id, string Name, Kind Kind, int Volume, bool Muted, bool Connected);
internal sealed record Target(string EndpointId, int Volume, bool Muted);
internal sealed record Scene(string Name, string Detail, string Symbol, Target[] Targets);
internal sealed record Change(Endpoint Before, Target After);
internal sealed record Plan(Scene Scene, int Revision, Change[] Changes, string[] Missing)
{
    public bool CanApply => Changes.Length > 0 && Missing.Length == 0;
}
internal sealed class DemoSession
{
    private Endpoint[] endpoints =
    [
        new("usb", "USB gaming headset", Kind.Playback, 44, false, true),
        new("speakers", "Desktop speakers", Kind.Playback, 28, false, true),
        new("mic", "USB desk microphone", Kind.Microphone, 70, false, true),
        new("dock", "HDMI dock audio", Kind.Playback, 60, false, false)
    ];
    private Endpoint[]? undo;
    private int revision;
    internal static readonly Scene[] Scenes =
    [
        new("Game night", "Headset forward • microphone ready", "01", [new("usb", 62, false),new("mic", 78, false)]),
        new("Quiet desk", "Softer speakers • mic muted", "02", [new("speakers", 16, false),new("mic", 0, true)]),
        new("Docked setup", "HDMI audio • dock disconnected", "03", [new("dock", 52, false),new("mic", 50, false)])
    ];
    public IReadOnlyList<Endpoint> Endpoints => endpoints;
    public bool CanUndo => undo is not null;
    public Plan Preview(Scene scene)
    {
        var changes = new List<Change>();
        var missing = new List<string>();
        foreach (var target in scene.Targets)
        {
            var endpoint = endpoints.Single(e => e.Id == target.EndpointId);
            if (!endpoint.Connected) missing.Add(endpoint.Name);
            else if (endpoint.Volume != target.Volume || endpoint.Muted != target.Muted)
                changes.Add(new(endpoint, target));
        }
        return new(scene, revision, changes.ToArray(), missing.ToArray());
    }
    public bool Apply(Plan plan)
    {
        if (plan.Revision != revision || !plan.CanApply) return false;
        undo = endpoints.ToArray();
        endpoints = endpoints.Select(e =>
        {
            var c = plan.Changes.SingleOrDefault(c => c.Before.Id == e.Id);
            return c is null ? e : e with { Volume = c.After.Volume, Muted = c.After.Muted };
        }).ToArray();
        revision++;
        return true;
    }
    public bool Undo()
    {
        if (undo is null) return false;
        endpoints = undo; undo = null; revision++; return true;
    }
}
