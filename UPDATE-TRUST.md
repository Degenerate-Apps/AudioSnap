# AudioSnap update checks and trust boundary

AudioSnap's app update check is **manual and read-only**. Click Check for updates
to query the two exact public GitHub metadata URLs for `Degenerate-Apps/AudioSnap`.
The repository identity must be public with immutable ID `1500001070`.
No redirect, external asset URL, draft, unexpected channel, file size or name is
accepted. Stable-only is the caller default; Preview is opt-in. Opening the
official releases page is a separate user action, available even offline as a
link. The checked metadata is not an authenticity proof.

`AudioSnap.Core.AudioSnapUpdates` never downloads an asset, writes files or
registry, stages, mutates, relaunches, or executes an update. It does not
start from the background or depend on Windows or device access. Download the portable ZIP from the official release page; this preview does not ship an installer. Treat a checksum as an
integrity check, not proof of publisher identity. Use [the release engineering
procedure](RELEASE-ENGINEERING.md#no-paid-provenance-and-publication-sequence)
for independent GitHub artifact-attestation verification where offered. No
shell command or third-party verifier is run by AudioSnap.

## Why no managed installation yet

A checksum supplied beside the payload is not a publisher trust anchor.

AudioSnap's released v0.1.0 portable ZIP was attested by its specific hosted
GitHub Actions workflow; that is not Windows Authenticode and does not authorize
new assets or an installer automatically. This change deliberately avoids new
keys or credential storage. Managed updates require a separately reviewed
app-specific signature trust or local verifier for exact attestation repository,
workflow, source ref/digest and subject; then test package identity, clean upgrade,
blocked incompatible install, busy and rollback on disposable Windows. Do not
use unattended downloads or quiet installer invocation until that gate is green.

Run the no-network fixture with `dotnet run --project tests/AudioSnap.UpdateChecks -c Release`.

The application groups Settings, Appearance, Updates and Help & About in the
sidebar. Updates defaults to stable. The preview opt-in is session-only and
does not contact GitHub by itself. The check can be canceled, and offline and
timeout results do not keep a stale offer. Browser links are separate actions
to the official release listing and build-verification guide only.
