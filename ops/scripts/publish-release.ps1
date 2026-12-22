[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string]$Version,

    [Parameter(Mandatory)]
    [string]$ApiBaseUrl,

    [Parameter(Mandatory)]
    [ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')]
    [string]$ReleaseRepo,

    [Parameter(Mandatory)]
    [string]$PrivateKeyFile,

    [Parameter(Mandatory)]
    [string]$AdminTokenFile,

    [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string]$MinVersion = '1.0.0',

    # Publish the self-contained single-exe distribution and its ZIP wrapper.
    [switch]$SingleFile,

    [switch]$Mandatory,
    [string]$TargetCommit = '',
    [string]$ReleaseNotesFile = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw 'GitHub CLI (gh) is required. Install it and run gh auth login, or upload the ZIP manually and use register-release.ps1.'
}
& gh auth status 2>$null
if ($LASTEXITCODE -ne 0) { throw 'gh is not authenticated. Run gh auth login first.' }
$tag = "v$Version"
$ErrorActionPreference = 'Continue'
& gh release view $tag --repo $ReleaseRepo *> $null
$releaseExists = $LASTEXITCODE -eq 0
$ErrorActionPreference = 'Stop'
if ($releaseExists) { throw "Release $tag already exists; refusing to overwrite. Use register-release.ps1 to retry registration only." }

& (Join-Path $PSScriptRoot 'build-release.ps1') -Version $Version -ApiBaseUrl $ApiBaseUrl -ReleaseRepo $ReleaseRepo -SingleFile:$SingleFile.IsPresent
$output = Join-Path $root "dist\releases\$Version"
$appZip = Join-Path $output "ZeroToolbox-$Version-win-x64.zip"
$launcherZip = Join-Path $output "ZeroToolbox-Launcher-$Version-win-x64.zip"
$portableExe = Join-Path $output "ZeroToolbox-$Version-win-x64.exe"
if ($SingleFile.IsPresent) {
    if (-not (Test-Path -LiteralPath $portableExe -PathType Leaf)) { throw 'Single-file raw exe is missing from the build output.' }
    $releaseAssets = @($portableExe, $appZip)
} else {
    $releaseAssets = @($appZip, $launcherZip)
}
if (-not [string]::IsNullOrWhiteSpace($ReleaseNotesFile)) {
    $notesFile = (Resolve-Path -LiteralPath $ReleaseNotesFile).Path
} else {
    $notesFile = Join-Path $output "RELEASE-NOTES-$Version.md"
    if ($SingleFile.IsPresent) {
        @(
            "# ZeroToolbox $Version"
            ''
            '- Windows x64 single-file client: download the standalone ZeroToolbox exe and double-click it. The .NET 10 Desktop Runtime is bundled.'
            '- The ZIP in this release contains the same single exe for tooling that prefers archives.'
            '- Rithmic browser features use the Microsoft Edge WebView2 Runtime; RithmicData is a per-user cache created when needed.'
            '- Verify the exe and ZIP hashes against SHA256SUMS.txt. Update manifests are signed offline with ECDSA P-256.'
        ) | Set-Content -LiteralPath $notesFile -Encoding utf8
    } else {
        @(
            "# ZeroToolbox $Version"
            ''
            '- Windows x64 client and launcher; requires the .NET 10 Desktop Runtime.'
            '- Verify archive hashes against SHA256SUMS.txt. Update manifests are signed offline with ECDSA P-256.'
        ) | Set-Content -LiteralPath $notesFile -Encoding utf8
    }
}
$target = $TargetCommit
if ([string]::IsNullOrWhiteSpace($target)) {
    $target = (& git -C $root rev-parse HEAD 2>$null)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($target)) { throw 'Cannot resolve current Git commit. Run from the repository or pass -TargetCommit.' }
    $target = $target.Trim()
}

Write-Host "Creating GitHub draft release $tag ..."
& gh release create $tag @releaseAssets --repo $ReleaseRepo --target $target --title "ZeroToolbox $Version" --notes-file $notesFile --draft
if ($LASTEXITCODE -ne 0) { throw 'Failed to create GitHub draft release.' }
Write-Host 'Publishing release assets ...'
& gh release edit $tag --repo $ReleaseRepo --draft=false
if ($LASTEXITCODE -ne 0) { throw 'Release is still a draft. Publish it after fixing gh permissions, then run register-release.ps1.' }

$metadata = Get-Content -LiteralPath (Join-Path $output 'release-metadata.json') -Raw -Encoding utf8 | ConvertFrom-Json
$probe = Join-Path $output 'published-probe.zip'
$downloaded = $false
for ($attempt = 1; $attempt -le 6; $attempt++) {
    try {
        Invoke-WebRequest -Uri $metadata.url -OutFile $probe -MaximumRedirection 8 -TimeoutSec 180
        $downloaded = $true
        break
    } catch {
        Write-Warning "Release asset not downloadable yet (attempt $attempt/6): $($_.Exception.Message)"
        Start-Sleep -Seconds (5 * $attempt)
    }
}
if (-not $downloaded) { throw 'Release published but public download probe failed. Retry with register-release.ps1 later.' }
$probeHash = (Get-FileHash -LiteralPath $probe -Algorithm SHA256).Hash.ToLowerInvariant()
$probeSize = (Get-Item -LiteralPath $probe).Length
Remove-Item -LiteralPath $probe -Force
if ($probeHash -ne $metadata.sha256 -or $probeSize -ne $metadata.size) { throw 'Public download hash or size differs from local build; refusing registration.' }
Write-Host 'Public ZIP download probe passed.'
if ($SingleFile.IsPresent) {
    $probeExe = Join-Path $output 'published-probe.exe'
    $downloaded = $false
    for ($attempt = 1; $attempt -le 6; $attempt++) {
        try {
            Invoke-WebRequest -Uri $metadata.exe_url -OutFile $probeExe -MaximumRedirection 8 -TimeoutSec 300
            $downloaded = $true
            break
        } catch {
            Write-Warning "Standalone exe not downloadable yet (attempt $attempt/6): $($_.Exception.Message)"
            Start-Sleep -Seconds (5 * $attempt)
        }
    }
    if (-not $downloaded) { throw 'Release published but public standalone exe probe failed. Retry with register-release.ps1 later.' }
    $probeExeHash = (Get-FileHash -LiteralPath $probeExe -Algorithm SHA256).Hash.ToLowerInvariant()
    $probeExeSize = (Get-Item -LiteralPath $probeExe).Length
    Remove-Item -LiteralPath $probeExe -Force
    if ($probeExeHash -ne $metadata.exe_sha256 -or $probeExeSize -ne $metadata.exe_size) { throw 'Public standalone exe hash or size differs from local build; refusing registration.' }
    Write-Host 'Public standalone exe download probe passed.'
}
Write-Host 'Signing and registering ...'
& (Join-Path $PSScriptRoot 'register-release.ps1') -Version $Version -ApiBaseUrl $ApiBaseUrl -PrivateKeyFile $PrivateKeyFile -AdminTokenFile $AdminTokenFile -MinVersion $MinVersion -Mandatory:$Mandatory.IsPresent
