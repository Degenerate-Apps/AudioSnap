using System.Diagnostics;
using System.Runtime.Versioning;

namespace AudioSnap.Windows;

/// <summary>For an explicit user click only. Never invokes a router, device manager, or elevated shell.</summary>
[SupportedOSPlatform("windows10.0.22000")]
public static class WindowsSoundSettings
{
    public static void Open()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            throw new PlatformNotSupportedException("Windows 11 Sound Settings is unavailable.");
        using var settings = Process.Start(new ProcessStartInfo(WindowsAudioReader.SoundSettingsUri) { UseShellExecute = true });
    }
}
