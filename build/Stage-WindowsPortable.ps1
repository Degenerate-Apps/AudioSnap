#Requires -Version 7.4
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -cne 'Degenerate-Apps/AudioSnap' -or -not $env:RUNNER_TEMP) {
    throw 'Staging requires the disposable first-party hosted Windows runner.'
}
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
Push-Location $root
try {
    $app = 'src/AudioSnap.App/AudioSnap.App.csproj'
    $ui = 'tests/AudioSnap.UiChecks/AudioSnap.UiChecks.csproj'
    $version = ([xml](Get-Content -Raw -LiteralPath $app)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    if ($version -cnotmatch '\A(?:0|[1-9][0-9]{0,5})\.(?:0|[1-9][0-9]{0,5})\.(?:0|[1-9][0-9]{0,5})\z') { throw 'Expected a numeric app version.' }
    if ($env:GITHUB_REF_TYPE -ceq 'tag' -and $env:GITHUB_REF_NAME -cne "v$version") { throw 'Tag and app version differ.' }
    $git = (git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $git -cne $env:GITHUB_SHA) { throw 'Checkout does not match GitHub event.' }
    function Invoke-Dotnet([string[]]$arguments) {
        & dotnet @arguments
        if ($LASTEXITCODE -ne 0) { throw "dotnet $($arguments[0]) failed ($LASTEXITCODE)." }
    }
    # Versioned lockfiles are mandatory: never make or change the audited graph in CI.
    foreach ($project in @($app,$ui)) {
        Invoke-Dotnet @('restore',$project,'-m:1','-p:Configuration=Release','--locked-mode','-p:NuGetAudit=true','-p:NuGetAuditMode=all','-p:WarningsAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905')
    }
    Invoke-Dotnet @('build',$ui,'-m:1','-c','Release','--no-restore')
    Invoke-Dotnet @('run','--project',$ui,'-c','Release','--no-build','--no-restore')
    foreach ($project in @('tests/AudioSnap.CoreChecks/AudioSnap.CoreChecks.csproj','tests/AudioSnap.Dsp.Tests/AudioSnap.Dsp.Tests.csproj','tests/AudioSnap.NativeReadChecks/AudioSnap.NativeReadChecks.csproj','tests/AudioSnap.UpdateChecks/AudioSnap.UpdateChecks.csproj')) {
        Invoke-Dotnet @('build',$project,'-m:1','-c','Release','-p:NuGetAudit=true','-p:NuGetAuditMode=all','-p:WarningsAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905')
        Invoke-Dotnet @('run','--project',$project,'-c','Release','--no-build','--no-restore')
    }
    $stage = Join-Path $env:RUNNER_TEMP 'audiosnap-stage'
    if (Test-Path -LiteralPath $stage) { throw 'Staging requires a new directory.' }
    $publish = Join-Path $stage 'publish'
    $out = Join-Path $stage 'out'
    [void](New-Item -Path $out -ItemType Directory)
    Invoke-Dotnet @('restore',$app,'-m:1','-r','win-x64','-p:AudioSnapPortableRestore=true','-p:Configuration=Release','-p:SelfContained=true','--locked-mode','-p:NuGetAudit=true','-p:NuGetAuditMode=all','-p:WarningsAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905')
    Invoke-Dotnet @('publish',$app,'-m:1','-c','Release','-r','win-x64','-p:AudioSnapPortableRestore=true','--self-contained','true','--no-restore','-p:PublishSingleFile=false','-p:PublishTrimmed=false','-p:PublishReadyToRun=false','-p:DebugType=none','-o',$publish)
    $managed = Join-Path $publish 'AudioSnap.Windows.dll'
    $imageText = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($managed))
    if ($imageText.Contains('SetMasterVolumeLevelScalar', [StringComparison]::Ordinal) -or
        $imageText.Contains('AUDIOSNAP_SYNTHETIC_PROBE', [StringComparison]::Ordinal)) {
        throw 'Production assembly contains native test-only setters.'
    }
    $exe = Join-Path $publish 'AudioSnap.exe'
    if ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -cne "$version.0") { throw 'Packaged executable version mismatch.' }
    foreach ($leaf in @('README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md')) {
        Copy-Item -LiteralPath (Join-Path $root $leaf) -Destination $publish
    }
    $licenseDst = Join-Path $publish 'licenses'
    Copy-Item -LiteralPath (Join-Path $root 'licenses') -Destination $licenseDst -Recurse
    $assets = Get-Content -Raw -LiteralPath (Join-Path $root 'src/AudioSnap.App/obj/project.assets.json') | ConvertFrom-Json -AsHashtable
    function Get-RestoredPackage([string]$relative) {
        foreach ($base in $assets.packageFolders.Keys) {
            $candidate = Join-Path $base $relative
            if (Test-Path -LiteralPath $candidate -PathType Container) { return $candidate }
        }
        throw "A required restored package is missing: $relative."
    }
    foreach ($id in @('avalonia.angle.windows.natives','skiasharp','skiasharp.nativeassets.win32','harfbuzzsharp','harfbuzzsharp.nativeassets.win32')) {
        $matches = @($assets.libraries.Keys | Where-Object { $_.StartsWith("$id/", [StringComparison]::OrdinalIgnoreCase) })
        if ($matches.Count -ne 1) { throw "Expected precisely one locked package for $id." }
        $pkg = Get-RestoredPackage ($matches[0].ToLowerInvariant())
        $notices = @(Get-ChildItem -LiteralPath $pkg -File | Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)(\.txt)?$' })
        if ($notices.Count -eq 0) { throw "Missing package license for $id." }
        foreach ($notice in $notices) {
            Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $licenseDst "$id-$($notice.Name)")
        }
    }
    $runtimeConfig = Get-Content -Raw -LiteralPath (Join-Path $publish 'AudioSnap.runtimeconfig.json') | ConvertFrom-Json
    $framework = @($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object { $_.name -ceq 'Microsoft.NETCore.App' })
    if ($framework.Count -ne 1 -or $framework[0].version -cnotmatch '\A10\.0\.[0-9]+\z') { throw 'Expected an exact bundled .NET runtime.' }
    $runtime = Get-RestoredPackage "microsoft.netcore.app.runtime.win-x64/$($framework[0].version)"
    foreach ($leaf in @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')) {
        Copy-Item -LiteralPath (Join-Path $runtime $leaf) -Destination (Join-Path $licenseDst "Microsoft.NETCore.App-$leaf")
    }
    $relative = "AudioSnap-$version-Portable-win-x64.zip"
    $zip = Join-Path $out $relative
    [IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    $result = & (Join-Path $PSScriptRoot 'Test-WindowsPortable.ps1') -Archive $zip -Work (Join-Path $stage 'smoke')
    Move-Item -LiteralPath $result -Destination (Join-Path $out 'smoke.json')
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Value "$hash  $relative" -Encoding ascii
    Set-Content -LiteralPath (Join-Path $out 'build-info.txt') -Value "source=$git","tag-or-ref=$env:GITHUB_REF","run=$env:GITHUB_RUN_ID","sdk=$(dotnet --version)","zip_sha256=$hash" -Encoding ascii
    Write-Host "Verified $relative from $git, SHA256 $hash."
} finally { Pop-Location }
