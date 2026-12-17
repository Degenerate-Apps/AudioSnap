using AudioSnap.Core;
using AudioSnap.Windows;

if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ||
    Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
    Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") != "Degenerate-Apps/AudioSnap")
{
    Console.Error.WriteLine("Read-only native check is restricted to AudioSnap hosted Windows CI.");
    return 2;
}

var backend = new WindowsAudioReader();
if (backend.CanWriteLevels)
    throw new InvalidOperationException("This preview must not change real device levels.");
var snapshot = backend.ReadSnapshot();
if (snapshot.Defaults.Select(x => (x.Direction, x.Role)).Distinct().Count() != 6 ||
    snapshot.Defaults.Count != 6 ||
    snapshot.Endpoints.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count() != snapshot.Endpoints.Count ||
    snapshot.Endpoints.Any(e => string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.Name) ||
        e.VolumePercent is double volume && (!double.IsFinite(volume) || volume is < 0 or > 100)))
    throw new InvalidOperationException("Core Audio snapshot did not satisfy the read-only inventory contract.");
Console.WriteLine($"Windows reported {snapshot.Endpoints.Count} endpoints and six default-role records. No device settings were written.");
return 0;
