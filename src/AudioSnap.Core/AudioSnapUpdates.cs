using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AudioSnap.Core;

public enum UpdateState { Current, NoEligibleRelease, ManualUpdateAvailable, Busy, Unavailable }

public sealed record ManualRelease(Version Version, bool IsPreview, Uri Page, bool HasPortable, bool HasSetup);

public sealed record UpdateCheck(UpdateState State, string Message, ManualRelease? Release = null);

/// <summary>
/// Opt-in metadata check only. Never downloads or stages packages, verifies a payload,
/// runs an installer, mutates app files, or changes a release channel.
/// </summary>
public sealed class AudioSnapUpdates : IDisposable
{
    public const string Repository = "Degenerate-Apps/AudioSnap";
    public const long RepositoryId = 1500001070;
    public static Uri OfficialReleases { get; } = new("https://github.com/" + Repository + "/releases");
    public static Uri ProvenanceHelp { get; } = new("https://github.com/" + Repository + "/blob/main/RELEASE-ENGINEERING.md");
    public const string ManualTrustNote = "No authenticated in-app install is available. A checksum checks file integrity; it does not verify who built it. Verify GitHub build provenance separately.";
    private const int MetadataLimit = 1024 * 1024, IdentityLimit = 64 * 1024, ReleaseLimit = 20;
    private static readonly Uri IdentityUri = new("https://api.github.com/repos/" + Repository);
    private static readonly Uri FeedUri = new(IdentityUri.AbsoluteUri + "/releases?per_page=20");
    private static readonly Regex TagPattern = new(@"\Av(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly HttpClient http;
    private int checking;

    /// <summary>Custom handler is only an integration seam; production always creates a no-redirect/no-cookie client.</summary>
    public AudioSnapUpdates(HttpMessageHandler? handler = null)
    {
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AudioSnap-update-check");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    /// <summary>Call only after a user clicks Check for updates. User can separately open the returned official release page.</summary>
    public async Task<UpdateCheck> CheckAsync(Version installed, bool includePreviews = false, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(installed);
        if (installed.Build < 0 || installed.Revision > 0)
            throw new ArgumentException("Installed version must contain three components.", nameof(installed));
        installed = new(installed.Major, installed.Minor, installed.Build);
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref checking, 1, 0) != 0)
            return new(UpdateState.Busy, "An update check is already running.");
        try
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
            request.CancelAfter(TimeSpan.FromSeconds(15));
            using var identity = await ReadAsync(IdentityUri, IdentityLimit, request.Token).ConfigureAwait(false);
            var id = identity.RootElement;
            if (!UniqueObject(id) ||
                !id.TryGetProperty("id", out var number) || number.ValueKind != JsonValueKind.Number ||
                !number.TryGetInt64(out var repositoryId) || repositoryId != RepositoryId ||
                !string.Equals(Text(id, "full_name"), Repository, StringComparison.OrdinalIgnoreCase) ||
                !Flag(id, "private", false))
                return new(UpdateState.Unavailable, "GitHub did not report the expected public AudioSnap repository.");

            using var feed = await ReadAsync(FeedUri, MetadataLimit, request.Token).ConfigureAwait(false);
            var releases = feed.RootElement;
            if (releases.ValueKind != JsonValueKind.Array || releases.GetArrayLength() > ReleaseLimit)
                return new(UpdateState.Unavailable, "GitHub returned unexpected release metadata.");
            ManualRelease? latest = null;
            var tags = new HashSet<string>(StringComparer.Ordinal);
            foreach (var release in releases.EnumerateArray())
            {
                if (!UniqueObject(release)) return new(UpdateState.Unavailable, "GitHub returned ambiguous release metadata.");
                if (!Flag(release, "draft", false)) continue;
                bool preview = Flag(release, "prerelease", true);
                if ((!preview && !Flag(release, "prerelease", false)) || (preview && !includePreviews)) continue;
                string? tag = Text(release, "tag_name");
                if (tag is null || tag.Length > 40 || !TagPattern.IsMatch(tag) ||
                    !Version.TryParse(tag[1..], out var version) || tag != "v" + version) continue;
                if (!tags.Add(tag))
                    return new(UpdateState.Unavailable, "GitHub returned duplicate release metadata.");

                // The release page is constructed, never read from the response.
                Uri page = new(OfficialReleases.AbsoluteUri + "/tag/" + tag);
                var candidate = new ManualRelease(version, preview, page,
                    HasAsset(release, tag, $"AudioSnap-{version}-Portable-win-x64.zip"),
                    HasAsset(release, tag, $"AudioSnap-{version}-Setup-win-x64.exe"));
                if (latest is null || version > latest.Version) latest = candidate;
            }
            if (latest is null)
                return new(UpdateState.NoEligibleRelease, includePreviews ? "No published Windows release was found." :
                    "No stable Windows release was found. Preview releases are excluded.");
            if (!latest.HasPortable && !latest.HasSetup)
                return new(UpdateState.Unavailable, "The newest release did not report a recognized Windows package. No older download was selected.");
            if (latest.Version <= installed)
                return new(UpdateState.Current, "No newer release was found for this channel.", latest);
            return new(UpdateState.ManualUpdateAvailable,
                $"AudioSnap {latest.Version} is available as a manual {(latest.IsPreview ? "preview" : "release")}. Nothing was downloaded or installed.", latest);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        { return new(UpdateState.Unavailable, "GitHub is rate-limiting update checks. Try again later or open the official releases page."); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return new(UpdateState.Unavailable, "The update check timed out. No changes were made."); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
        { return new(UpdateState.Unavailable, "The official AudioSnap release information could not be checked. No changes were made."); }
        finally { Volatile.Write(ref checking, 0); }
    }

    private async Task<JsonDocument> ReadAsync(Uri uri, int ceiling, CancellationToken token)
    {
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        // Official endpoints are fixed. Failure, including redirects, never follows a different URL.
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("Update metadata is unavailable.", null, response.StatusCode);
        if (response.Content.Headers.ContentLength > ceiling) throw new IOException("Oversized update metadata.");
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            int count = await source.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, ceiling + 1 - (int)memory.Length)), token).ConfigureAwait(false);
            if (count == 0) break;
            memory.Write(buffer, 0, count);
            if (memory.Length > ceiling) throw new IOException("Oversized update metadata.");
        }
        return JsonDocument.Parse(memory.ToArray(), new JsonDocumentOptions { MaxDepth = 12 });
    }

    private static bool UniqueObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        return value.EnumerateObject().All(entry => names.Add(entry.Name));
    }

    private static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var prop) &&
        prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private static bool Flag(JsonElement value, string name, bool expected) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var prop) &&
        prop.ValueKind == (expected ? JsonValueKind.True : JsonValueKind.False);

    private static bool HasAsset(JsonElement release, string tag, string name)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array || assets.GetArrayLength() > 32) return false;
        var entries = assets.EnumerateArray().Where(x => Text(x, "name") == name).ToArray();
        if (entries.Length != 1) return false;
        var item = entries[0];
        string? address = Text(item, "browser_download_url");
        return UniqueObject(item) && Text(item, "state") == "uploaded" && item.TryGetProperty("size", out var size) &&
            size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out long bytes) && bytes is > 0 and <= 1024L * 1024 * 1024 &&
            string.Equals(address, OfficialReleases.AbsoluteUri + "/download/" + tag + "/" + name, StringComparison.Ordinal);
    }

    public void Dispose() => http.Dispose();
}
