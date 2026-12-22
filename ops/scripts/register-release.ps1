[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string]$Version,

    [Parameter(Mandatory)]
    [string]$ApiBaseUrl,

    [Parameter(Mandatory)]
    [string]$PrivateKeyFile,

    [Parameter(Mandatory)]
    [string]$AdminTokenFile,

    [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string]$MinVersion = '1.0.0',

    [switch]$Mandatory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$metadataPath = Join-Path $root "dist\releases\$Version\release-metadata.json"
if (-not (Test-Path -LiteralPath $metadataPath -PathType Leaf)) {
    throw "Missing $metadataPath. Run build-release.ps1 first."
}
$metadata = Get-Content -LiteralPath $metadataPath -Raw -Encoding utf8 | ConvertFrom-Json
if ($metadata.version -ne $Version -or $metadata.platform -ne 'win-x64') { throw 'release-metadata.json version or platform mismatch.' }
if (-not (Test-Path -LiteralPath $metadata.app_zip -PathType Leaf)) { throw 'Application archive to sign is missing.' }
$actualHash = (Get-FileHash -LiteralPath $metadata.app_zip -Algorithm SHA256).Hash.ToLowerInvariant()
$actualSize = (Get-Item -LiteralPath $metadata.app_zip).Length
if ($actualHash -ne $metadata.sha256 -or $actualSize -ne $metadata.size) { throw 'Archive differs from build metadata; refusing to sign.' }
if ([string]::IsNullOrWhiteSpace($metadata.url) -or $metadata.url -notmatch '^https://github\.com/[^/]+/[^/]+/releases/download/') { throw 'Archive URL is not a GitHub Release HTTPS URL.' }
$privateKey = (Resolve-Path -LiteralPath $PrivateKeyFile).Path
$adminToken = (Resolve-Path -LiteralPath $AdminTokenFile).Path
$api = $ApiBaseUrl.TrimEnd('/')
$apiUri = $null
if (-not [Uri]::TryCreate($api, [UriKind]::Absolute, [ref]$apiUri) -or
    ($apiUri.Scheme -ne 'https' -and -not ($apiUri.Scheme -eq 'http' -and $apiUri.IsLoopback))) {
    throw 'Registration API must use HTTPS (plain HTTP is allowed only on loopback).'
}
if ($api -match 'REPLACE_ME') { throw 'Registration API is still a placeholder.' }

$dotnet = Join-Path (Split-Path $root -Parent) '.toolchains\dotnet10\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) {
    $dotnetCommand = Get-Command dotnet -ErrorAction Stop
    $dotnet = $dotnetCommand.Source
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$opsOut = Join-Path $root 'dist\tools\ops'
& $dotnet build (Join-Path $root 'ops\ZeroToolbox.Ops\ZeroToolbox.Ops.csproj') -c Release -o $opsOut -v:minimal --nologo
if ($LASTEXITCODE -ne 0) { throw 'Failed to build Ops tool.' }
$opsDll = Join-Path $opsOut 'ZeroToolbox.Ops.dll'
$envelopePath = Join-Path $root "dist\releases\$Version\envelope-v$Version.json"
$mandatoryText = if ($Mandatory.IsPresent) { 'true' } else { 'false' }

Write-Host "Signing $Version -> $($metadata.url)"
& $dotnet $opsDll sign-manifest --private-key $privateKey --out $envelopePath `
    --version $Version --platform 'win-x64' --url $metadata.url --sha256 $actualHash `
    --size ([string]$actualSize) --min-version $MinVersion --mandatory $mandatoryText `
    --published-at $metadata.published_at
if ($LASTEXITCODE -ne 0) { throw 'Manifest signing failed.' }

Write-Host 'Registering signed release (asset must already be publicly downloadable) ...'
& $dotnet $opsDll register --api $api --admin-token-file $adminToken --envelope $envelopePath
if ($LASTEXITCODE -ne 0) { throw 'Registration failed; release is not active. Fix the server and rerun this registration command.' }
Write-Host "Done: v$Version is active. Existing clients receive it on their next online check."
