#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Archive,
    [Parameter(Mandatory)][string] $Work
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -cne 'Degenerate-Apps/AudioSnap' -or -not $env:RUNNER_TEMP) {
    throw 'Portable smoke only runs in the disposable first-party GitHub-hosted Windows job.'
}
$temporaryRoot = [IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
$workPath = [IO.Path]::GetFullPath($Work)
if (-not $workPath.StartsWith($temporaryRoot, [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $workPath)) {
    throw 'Smoke needs a new directory beneath RUNNER_TEMP.'
}
[void](New-Item -Path $workPath -ItemType Directory)
$extract = Join-Path $workPath 'extracted'
Expand-Archive -LiteralPath $Archive -DestinationPath $extract
$exe = Join-Path $extract 'AudioSnap.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Portable ZIP is missing its executable.' }
# Reject a dressed-up launcher or incorrect architecture before executing any smoke.
$reader = [IO.BinaryReader]::new([IO.File]::OpenRead($exe))
try {
    if ($reader.ReadUInt16() -ne 0x5a4d) { throw 'AudioSnap.exe is not a PE executable.' }
    [void]$reader.BaseStream.Seek(0x3c, [IO.SeekOrigin]::Begin)
    $pe = $reader.ReadInt32()
    if ($pe -lt 0x40 -or $pe -gt $reader.BaseStream.Length - 6) { throw 'Invalid PE offset.' }
    [void]$reader.BaseStream.Seek($pe, [IO.SeekOrigin]::Begin)
    if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) { throw 'AudioSnap.exe is not x64.' }
} finally { $reader.Dispose() }
$report = Join-Path $env:RUNNER_TEMP ('audiosnap-smoke-' + [guid]::NewGuid().ToString('N') + '.json')
$profile = Join-Path $workPath 'isolated-profile'
[void](New-Item -Path $profile -ItemType Directory)
$info = [Diagnostics.ProcessStartInfo]::new($exe)
$info.WorkingDirectory = $extract
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
foreach ($argument in @('--smoke-test', '--report', $report)) { $info.ArgumentList.Add($argument) }
foreach ($name in @('APPDATA', 'LOCALAPPDATA', 'USERPROFILE')) { $info.Environment[$name] = $profile }
$process = [Diagnostics.Process]::Start($info)
try {
    $until = [Diagnostics.Stopwatch]::StartNew()
    while (-not $process.HasExited) {
        if ($until.Elapsed.TotalSeconds -ge 25) { throw 'Packaged smoke timed out.' }
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { throw 'Packaged smoke opened a main window.' }
        Start-Sleep -Milliseconds 15
    }
    if ($process.ExitCode -ne 0) { throw "Packaged smoke exited $($process.ExitCode)." }
} finally {
    if (-not $process.HasExited) { $process.Kill($true); [void]$process.WaitForExit(3000) }
    $process.Dispose()
}
if (-not (Test-Path -LiteralPath $report -PathType Leaf) -or (Get-Item -LiteralPath $report).Length -gt 4096) {
    throw 'Packaged smoke did not produce a bounded report.'
}
$result = Get-Content -Raw -LiteralPath $report | ConvertFrom-Json
if ($result.schema -isnot [long] -or $result.schema -ne 1 -or $result.result -cne 'ok' -or
    $result.runtime -cne 'win-x64' -or $result.backend -cne 'synthetic' -or
    $result.outputStarted -isnot [bool] -or $result.outputStarted -or
    $result.microphoneStarted -isnot [bool] -or $result.microphoneStarted -or
    $result.endpointEnumeration -cnotin @('not-run', 'zero', 'nonzero')) {
    throw 'Packaged smoke report failed the hidden/no-capture contract.'
}
if (@(Get-ChildItem -LiteralPath $profile -Force).Count -gt 0) { throw 'Smoke wrote its isolated profile.' }
Write-Host "Packaged x64 executable exited successfully with no observed window. Synthetic backend; enumeration: $($result.endpointEnumeration)."
$report
