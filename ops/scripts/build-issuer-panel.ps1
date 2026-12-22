param(
    [string]$Dotnet = '',
    [string]$Version = '1.1.0'
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$workspaceRoot = Split-Path -Parent $repoRoot
if ([string]::IsNullOrWhiteSpace($Dotnet)) {
    $bundled = Join-Path $workspaceRoot '.toolchains\dotnet10\dotnet.exe'
    if (Test-Path -LiteralPath $bundled -PathType Leaf) {
        $Dotnet = $bundled
    } else {
        $Dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    }
}
if (-not (Test-Path -LiteralPath $Dotnet -PathType Leaf)) { throw "dotnet host not found: $Dotnet" }

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$dist = Join-Path $repoRoot 'dist\issuer-panel'
$publish = Join-Path $dist 'publish'
$layoutName = "ZeroToolbox-IssuerPanel-$Version-win-x64"
$layout = Join-Path $dist $layoutName
$zip = Join-Path $dist "$layoutName.zip"
$deliverables = Join-Path $repoRoot 'dist\deliverables'
$deliveryZip = Join-Path $deliverables "$layoutName.zip"
$deliveryHashFile = Join-Path $deliverables "$layoutName.sha256.txt"

# Only replace this script's own ignored build outputs.
if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }
if (Test-Path -LiteralPath $layout) { Remove-Item -LiteralPath $layout -Recurse -Force }
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
New-Item -ItemType Directory -Path (Join-Path $publish 'ops'),(Join-Path $publish 'panel'),(Join-Path $layout 'ops'),(Join-Path $layout 'LICENSES'),$deliverables -Force | Out-Null

$singleFileProps = @(
    '-c','Release',
    '-r','win-x64',
    '--self-contained','true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:DebugType=none',
    '-p:DebugSymbols=false',
    "-p:Version=$Version",
    '--disable-build-servers'
)

Write-Host '[1/4] Publishing self-contained Ops...'
$opsProject = Join-Path $repoRoot 'ops\ZeroToolbox.Ops\ZeroToolbox.Ops.csproj'
& $Dotnet publish $opsProject @singleFileProps -o (Join-Path $publish 'ops')
if ($LASTEXITCODE -ne 0) { throw "Ops publish failed with exit code $LASTEXITCODE" }

Write-Host '[2/4] Publishing self-contained WPF panel...'
$panelProject = Join-Path $repoRoot 'ops\ZeroToolbox.IssuerPanel\ZeroToolbox.IssuerPanel.csproj'
& $Dotnet publish $panelProject @singleFileProps -o (Join-Path $publish 'panel')
if ($LASTEXITCODE -ne 0) { throw "Panel publish failed with exit code $LASTEXITCODE" }

$panelExe = Join-Path $publish 'panel\ZeroToolbox.IssuerPanel.exe'
$opsExe = Join-Path $publish 'ops\ZeroToolbox.Ops.exe'
foreach ($exe in @($panelExe,$opsExe)) {
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Expected published executable missing: $exe" }
    if ((Get-Item -LiteralPath $exe).Length -lt 10000000) { throw "Published executable is unexpectedly small: $exe" }
}
Copy-Item -LiteralPath $panelExe -Destination (Join-Path $layout 'ZeroToolbox.IssuerPanel.exe')
Copy-Item -LiteralPath $opsExe -Destination (Join-Path $layout 'ops\ZeroToolbox.Ops.exe')
Copy-Item -LiteralPath (Join-Path $repoRoot 'ops\packaging\README.txt') -Destination (Join-Path $layout 'README.txt')

$dotnetRoot = Split-Path -Parent $Dotnet
$license = Join-Path $dotnetRoot 'LICENSE.txt'
$thirdParty = Join-Path $dotnetRoot 'ThirdPartyNotices.txt'
foreach ($notice in @($license,$thirdParty)) {
    if (-not (Test-Path -LiteralPath $notice -PathType Leaf)) { throw "Runtime notice missing: $notice" }
}
Copy-Item -LiteralPath $license -Destination (Join-Path $layout 'LICENSES\dotnet-LICENSE.txt')
Copy-Item -LiteralPath $thirdParty -Destination (Join-Path $layout 'LICENSES\dotnet-ThirdPartyNotices.txt')

$files = @(
    'ZeroToolbox.IssuerPanel.exe',
    'ops\ZeroToolbox.Ops.exe',
    'README.txt',
    'LICENSES\dotnet-LICENSE.txt',
    'LICENSES\dotnet-ThirdPartyNotices.txt'
)
$innerHashes = foreach ($relative in $files) {
    $full = Join-Path $layout $relative
    $hash = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()
    '{0}  {1}' -f $hash,$relative
}
[System.IO.File]::WriteAllLines((Join-Path $layout 'SHA256SUMS.txt'),$innerHashes,(New-Object System.Text.UTF8Encoding($false)))

Write-Host '[3/4] Creating zip archive...'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($layout,$zip,[System.IO.Compression.CompressionLevel]::Optimal,$true)
if (-not (Test-Path -LiteralPath $zip -PathType Leaf)) { throw 'Zip archive was not created' }

Write-Host '[4/4] Recording hashes...'
$zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$sidecar = '{0}  {1}' -f $zipHash,(Split-Path -Leaf $zip)
[System.IO.File]::WriteAllLines($deliveryHashFile,@($sidecar),(New-Object System.Text.UTF8Encoding($false)))
Copy-Item -LiteralPath $zip -Destination $deliveryZip -Force

[pscustomobject]@{
    Version = $Version
    Layout = $layout
    Zip = $deliveryZip
    ZipBytes = (Get-Item -LiteralPath $deliveryZip).Length
    ZipSha256 = $zipHash
    PanelSha256 = (Get-FileHash -LiteralPath (Join-Path $layout 'ZeroToolbox.IssuerPanel.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
    OpsSha256 = (Get-FileHash -LiteralPath (Join-Path $layout 'ops\ZeroToolbox.Ops.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
    Sidecar = $deliveryHashFile
} | ConvertTo-Json
