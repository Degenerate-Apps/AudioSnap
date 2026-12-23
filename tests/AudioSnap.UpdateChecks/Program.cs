using System.Net;
using System.Text;
using System.Text.Json;
using AudioSnap.Core;

const string api = "https://api.github.com/repos/Degenerate-Apps/AudioSnap";
const string web = "https://github.com/Degenerate-Apps/AudioSnap/releases";
int assertions = 0;
void Check(bool value, string label)
{
    if (!value) throw new Exception("FAIL " + label);
    Console.WriteLine("PASS " + label);
    assertions++;
}
string Identity(long id = 1500001070, string name = "Degenerate-Apps/AudioSnap", bool hidden = false) =>
    JsonSerializer.Serialize(new { id, full_name = name, @private = hidden });
string Asset(string tag, string name, string? url = null, string state = "uploaded", long size = 45) =>
    JsonSerializer.Serialize(new { name, state, size, browser_download_url = url ?? web + "/download/" + tag + "/" + name });
string Release(string tag, bool preview = false, bool draft = false, string[]? assets = null) =>
    $$"""{"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(preview ? "true" : "false")}},"html_url":"https://not-used.invalid/","assets":[{{string.Join(",",assets ?? [Asset(tag, "AudioSnap-" + tag[1..] + "-Portable-win-x64.zip"), Asset(tag,"SHA256SUMS.txt")])}}]}""";
HttpResponseMessage Response(string json, HttpStatusCode status = HttpStatusCode.OK) =>
    new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
Mock Route(string feed, string? identity = null) => new((uri, _) => Task.FromResult(uri.AbsoluteUri switch
{
    api => Response(identity ?? Identity()),
    api + "/releases?per_page=20" => Response(feed),
    _ => throw new InvalidOperationException("Unexpected update transport"),
}));
var installed = new Version(0, 1, 0);
var transport = Route("[" + Release("v0.1.0", preview: true) + "]");
using (var client = new AudioSnapUpdates(transport))
{
    Check(transport.Requests.Count == 0, "Creating the Updates service makes no network request");
    Check((await client.CheckAsync(installed)).State == UpdateState.NoEligibleRelease, "Stable-only default excludes the published preview");
    var preview = await client.CheckAsync(installed, includePreviews: true);
    Check(preview is { State: UpdateState.Current, Release.IsPreview: true }, "Opt-in preview is considered without offering a reinstall");
    Check(transport.Requests.SequenceEqual(new[] { api, api + "/releases?per_page=20", api, api + "/releases?per_page=20" }),
        "An explicit check makes only two canonical GitHub metadata requests");
}
using (var client = new AudioSnapUpdates(Route("[" + Release("v0.1.1") + "," + Release("v0.1.2", preview: true) + "," + Release("v99.0.0", draft: true) + "]")))
{
    var current = await client.CheckAsync(new(0, 1, 0, 0));
    Check(current is { State: UpdateState.ManualUpdateAvailable, Release.Version.Build: 1, Release.HasPortable: true, Release.HasSetup: false }
        && current.Release.Page.AbsoluteUri == web + "/tag/v0.1.1", "Manual stable offer is newer, canonical, and portable-only when setup is absent");
    var preview = await client.CheckAsync(installed, includePreviews: true);
    Check(preview is { State: UpdateState.ManualUpdateAvailable, Release.Version.Build: 2, Release.IsPreview: true }, "Preview opt-in selects the newer non-draft numeric release");
}
var tag = "v0.1.1";
string portable = "AudioSnap-0.1.1-Portable-win-x64.zip", setup = "AudioSnap-0.1.1-Setup-win-x64.exe";
using (var client = new AudioSnapUpdates(Route("[" + Release(tag, assets: [Asset(tag, setup), Asset(tag, "SHA256SUMS.txt")]) + "]")))
{
    var manual = await client.CheckAsync(installed);
    Check(manual is { State: UpdateState.ManualUpdateAvailable, Release.HasPortable: false, Release.HasSetup: true }, "Recognizing an installer never authorizes downloading or executing it");
}
foreach (var identity in new[] { Identity(id: 9), Identity(name: "owner/AudioSnap"), Identity(hidden: true) })
{
    var mock = Route("[]", identity);
    using var client = new AudioSnapUpdates(mock);
    Check((await client.CheckAsync(installed)).State == UpdateState.Unavailable && mock.Requests.Count == 1, "Unexpected repo ID/name/privacy is rejected before release metadata");
}
foreach (var asset in new[] {
    Asset(tag, portable, "https://github.com/evil/AudioSnap/releases/download/v0.1.1/" + portable),
    Asset(tag, portable, web + "/download/v0.1.2/" + portable),
    Asset(tag, portable, web + "/download/" + tag + "/" + portable + "?parameter=1"),
    Asset(tag, portable, state: "new"),
    Asset(tag, portable, size: 0),
})
{
    using var client = new AudioSnapUpdates(Route("[" + Release(tag, assets: [asset, Asset(tag, "SHA256SUMS.txt")]) + "]"));
    Check((await client.CheckAsync(installed)).State == UpdateState.Unavailable, "Wrong asset identity, tag, extra query, state or length is excluded");
}
using (var client = new AudioSnapUpdates(Route("[" + Release(tag, assets: [Asset(tag, portable), Asset(tag, portable)]) + "]")))
    Check((await client.CheckAsync(installed)).State == UpdateState.Unavailable, "Duplicate asset names do not create a package offer");
using (var client = new AudioSnapUpdates(Route("[" + Release("v0.1.2", assets: []) + "," + Release(tag) + "]")))
    Check((await client.CheckAsync(installed)).State == UpdateState.Unavailable, "An invalid newest release does not silently offer an older payload");
using (var client = new AudioSnapUpdates(Route("[{\"tag_name\":\"v0.1.1\",\"draft\":true,\"draft\":false}]")))
    Check((await client.CheckAsync(installed)).State == UpdateState.Unavailable, "Duplicate keys cannot change a release's draft or channel state");
using (var client = new AudioSnapUpdates(Route("[" + Release(tag) + "," + Release(tag) + "]")))
    Check((await client.CheckAsync(installed)).State == UpdateState.Unavailable, "Duplicate release tags fail closed");
using (var client = new AudioSnapUpdates(Route("[{\"tag_name\":\"nightly\"},{\"tag_name\":\"v1.0.0\",\"draft\":false}]")))
    Check((await client.CheckAsync(installed)).State == UpdateState.NoEligibleRelease, "Invalid and ambiguous channel metadata is rejected");
foreach (var response in new[] { "{}", "{not-json", new string('x', 1024 * 1024 + 1), "[" + string.Join(",", Enumerable.Repeat("{}", 21)) + "]" })
{
    using var client = new AudioSnapUpdates(Route(response));
    Check((await client.CheckAsync(installed)).State == UpdateState.Unavailable, "Malformed, oversized or over-count metadata is rejected safely");
}
var redirect = new Mock((_, _) =>
{
    var response = Response("", HttpStatusCode.MovedPermanently);
    response.Headers.Location = new("https://not-used.invalid/moved");
    return Task.FromResult(response);
});
using (var client = new AudioSnapUpdates(redirect))
    Check((await client.CheckAsync(installed)).State == UpdateState.Unavailable && redirect.Requests.Count == 1, "Redirect does not disclose or follow alternate origins");
using (var client = new AudioSnapUpdates(new Mock((_, _) => Task.FromResult(Response("", HttpStatusCode.TooManyRequests)))))
    Check((await client.CheckAsync(installed)).Message.Contains("rate-limiting"), "Rate limiting has a clear status and no changes");

var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var slow = new Mock(async (_, token) => { waiting.SetResult(); await Task.Delay(Timeout.Infinite, token); return Response("{}"); });
using (var cts = new CancellationTokenSource())
using (var client = new AudioSnapUpdates(slow))
{
    var pending = client.CheckAsync(installed, token: cts.Token);
    await waiting.Task;
    Check((await client.CheckAsync(installed)).State == UpdateState.Busy, "Serializes repeat manual requests while one is pending");
    cts.Cancel();
    bool propagated = false; try { await pending; } catch (OperationCanceledException) { propagated = true; }
    Check(propagated && slow.Requests.Count == 1, "User cancellation stops before the release feed");
}
Check(AudioSnapUpdates.OfficialReleases.AbsoluteUri == web && AudioSnapUpdates.ManualTrustNote.Contains("who built it"), "Offline manual entry and checksum/provenance distinction remain available");
Console.WriteLine($"{assertions} manual-only updater checks passed.");

sealed class Mock(Func<Uri, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public List<string> Requests { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri is not { } uri || uri.Host != "api.github.com" ||
            request.Headers.Authorization is not null || request.Headers.Contains("Cookie"))
            throw new InvalidOperationException("Unexpected request, origin or credentials.");
        Requests.Add(uri.AbsoluteUri);
        return respond(uri, token);
    }
}
