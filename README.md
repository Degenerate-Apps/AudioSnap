![AudioSnap cover: Patch wearing gold headphones, Good sound. Bad decisions.](docs/images/audiosnap-cover.jpg)

# AudioSnap
**A Windows audio control room from Degenerate Apps.**

AudioSnap puts playback devices, microphones, Windows default roles, and custom EQ
in one place. The first preview is intentionally read-only on live audio devices.
It does not change your default endpoint or apply scene levels automatically.

![AudioSnap Devices view using two synthetic endpoints](docs/images/device-inventory-fixture.png)

*Rendered from the app with synthetic devices; no real hardware information is shown.*

## A look inside

![AudioSnap parametric EQ design preview with sample data and no audio playback](docs/images/eq-preview.png)

*Sample-mode app rendering: EQ draft controls and response curve. No real audio hardware is connected and no playback occurs.*

## What's in the preview

- **Devices:** on-demand Windows inventory of playback and recording endpoints.
  See current level, mute, and Console/Multimedia/Communications defaults. Open
  Windows Sound Settings explicitly when you want to change a route.
- **Scenes:** build an in-memory list of exact level and mute targets, then review
  the proposed differences. Offline or ambiguous targets stop the preview.
- **Appearance:** customize colors, typography, and optional bundled art; Save and Discard are explicit. Preferences sit outside the portable runtime.
- **Updates:** optional, manual read-only checks against the exact official public repository; no downloaded or installed updates.
- **EQ:** edit graphic or parametric settings, inspect a DSP-based response curve,
  estimate sample peaks and clipping from a chosen WAV without playing it, and
  import or export a named EQ preset (only exact graphic or three-band parametric editor shapes; review before applying), or export an offline dry/pause/EQ audition WAV (up to ten seconds, mono/stereo). A/B uses attenuation-only electrical RMS comparison plus shared sample-peak headroom; not LUFS, true-peak limiting, live playback or system EQ.

AudioSnap doesn't install a service or driver, change startup settings, capture
the microphone, or send device information or media anywhere. It doesn't
integrate with DegenHub. Opening Windows Sound Settings hands control back to Windows.
Scene drafts aren't saved across sessions in this preview.

## Try it

[**Download the v0.1.1 portable preview**](https://github.com/Degenerate-Apps/AudioSnap/releases/tag/v0.1.1) · Windows 11 x64 · Prerelease

Requires Windows 11 x64. Extract the portable release ZIP to a normal folder and
start `AudioSnap.exe`. Keep the accompanying files next to the executable.
The package includes the .NET runtime; there is no installer or separate
runtime download. Check the exact release notes for its SHA-256 and provenance.
The executable is not Authenticode-signed and may show an unknown-publisher warning.

## Build and test

The repository pins its .NET SDK in `global.json` and NuGet dependencies in
versioned lockfiles. CI builds and tests on hosted Windows before running the
extracted portable executable through its no-window, no-audio smoke path.
The UI checks use an isolated sample backend; they do not open your audio devices.

For component notices, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
