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

    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    # Only for integration testing against a local Wrangler instance. Never
    # use this switch for an artifact you intend to distribute.
    [switch]$AllowLoopbackDevelopment,

    # All-in-one self-contained ZeroToolbox.exe distribution. Without this
    # switch, keep building the historical framework-dependent multi-file zip.
    [switch]$SingleFile
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$api = $ApiBaseUrl.TrimEnd('/')
$apiUri = $null
if (-not [Uri]::TryCreate($api, [UriKind]::Absolute, [ref]$apiUri)) {
    throw 'ApiBaseUrl must be an absolute origin.'
}
$loopbackDevelopment = $AllowLoopbackDevelopment.IsPresent -and
    $apiUri.Scheme -eq 'http' -and $apiUri.IsLoopback
if (($apiUri.Scheme -ne 'https' -and -not $loopbackDevelopment) -or [string]::IsNullOrEmpty($apiUri.Host) -or
    -not [string]::IsNullOrEmpty($apiUri.UserInfo) -or -not [string]::IsNullOrEmpty($apiUri.Query) -or
    $api -match 'REPLACE_ME') {
    throw 'ApiBaseUrl must be a real HTTPS origin, e.g. https://zero-toolbox-auth.<subdomain>.workers.dev (HTTP loopback is allowed only with -AllowLoopbackDevelopment).'
}
if ($ReleaseRepo -match 'REPLACE_ME') { throw 'ReleaseRepo must be a real GitHub owner/repository.' }
$singleFileDistribution = $SingleFile.IsPresent

$dotnet = Join-Path (Split-Path $root -Parent) '.toolchains\dotnet10\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) {
    $dotnetCommand = Get-Command dotnet -ErrorAction Stop
    $dotnet = $dotnetCommand.Source
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$prefix = "https://github.com/$ReleaseRepo/releases/download/"
$output = Join-Path $root "dist\releases\$Version"
$appOut = Join-Path $output 'app'
$launcherOut = Join-Path $output 'launcher'
$bundleOut = Join-Path $output 'bundle'
$appZip = Join-Path $output "ZeroToolbox-$Version-win-x64.zip"
$launcherZip = Join-Path $output "ZeroToolbox-Launcher-$Version-win-x64.zip"
if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }
New-Item -ItemType Directory -Path $appOut -Force | Out-Null
if (-not $singleFileDistribution) {
    New-Item -ItemType Directory -Path $launcherOut, $bundleOut -Force | Out-Null
}

function Invoke-Dotnet {
    param([Parameter(Mandatory)][string[]]$Arguments)
    & $dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed with exit code $LASTEXITCODE." }
}

# MSBuild incremental publish can reuse Core.dll from an earlier build with
# placeholder endpoint metadata when only Version or an assembly-metadata
# property changes. Start release builds from clean generated intermediates.
$projectsToClean = @('ZeroToolbox.Core', 'ZeroToolbox.Toolbox')
if (-not $singleFileDistribution) { $projectsToClean += 'ZeroToolbox.Launcher' }
foreach ($project in $projectsToClean) {
    foreach ($artifact in @('bin', 'obj')) {
        $generated = Join-Path $root "client\$project\$artifact"
        if (Test-Path -LiteralPath $generated) { Remove-Item -LiteralPath $generated -Recurse -Force }
    }
}

$modeName = if ($singleFileDistribution) { 'single-file self-contained' } else { 'multi-file framework-dependent' }
Write-Host "[1/4] Publishing ZeroToolbox $Version ($modeName) ..."
$selfContained = if ($singleFileDistribution) { 'true' } else { 'false' }
$publishArguments = @(
    'publish', (Join-Path $root 'client\ZeroToolbox.Toolbox\ZeroToolbox.Toolbox.csproj'),
    '-c', $Configuration, '-r', 'win-x64', '--self-contained', $selfContained,
    '-o', $appOut, "-p:Version=$Version", ("-p:DefaultApiBaseUrl=$api"), ("-p:ReleaseUrlPrefix=$prefix"),
    '-p:DebugType=None', '-p:DebugSymbols=false', '-v:minimal', '--nologo'
)
if ($singleFileDistribution) {
    $publishArguments += @(
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true', '-p:SingleFileDistribution=true'
    )
}
Invoke-Dotnet -Arguments $publishArguments

if ($singleFileDistribution) {
    # Publish can copy optional XML documentation and native import libraries
    # beside the bundle. They are not runtime dependencies; remove everything
    # except the exe, then gate that truly isolated file with the self-test.
    Get-ChildItem -LiteralPath $appOut -Force | Where-Object { $_.Name -ne 'ZeroToolbox.exe' } | Remove-Item -Recurse -Force
    $publishedFiles = @(Get-ChildItem -LiteralPath $appOut -Force -File)
    if ($publishedFiles.Count -ne 1 -or $publishedFiles[0].Name -ne 'ZeroToolbox.exe') {
        throw 'Single-file publish must produce exactly one file: ZeroToolbox.exe.'
    }
    Write-Host '[2/4] Single-file distribution needs no separate launch stage or bundle merge.'
} else {
    Write-Host '[2/4] Publishing launcher ...'
    Invoke-Dotnet -Arguments @(
        'publish', (Join-Path $root 'client\ZeroToolbox.Launcher\ZeroToolbox.Launcher.csproj'),
        '-c', $Configuration, '-r', 'win-x64', '--self-contained', 'false',
        '-o', $launcherOut, "-p:Version=$Version", '-p:DebugType=None', '-p:DebugSymbols=false',
        '-v:minimal', '--nologo'
    )
}

Write-Host '[3/4] Running candidate self-test ...'
$selfTestData = Join-Path $output 'selftest-data'
$selfTestExtract = Join-Path $output 'selftest-extract'
$selfTestInfo = New-Object System.Diagnostics.ProcessStartInfo
$selfTestInfo.FileName = Join-Path $appOut 'ZeroToolbox.exe'
$selfTestInfo.Arguments = '--self-test --expected-version "' + $Version + '" --data-dir "' + $selfTestData + '"'
$selfTestInfo.UseShellExecute = $false
$selfTestInfo.CreateNoWindow = $true
$selfTestInfo.RedirectStandardOutput = $true
$selfTestInfo.RedirectStandardError = $true
if ($singleFileDistribution) {
    # Prove the bundle carries its own runtime/native dependencies. Inherited
    # developer SDK variables must not mask a missing bundled component.
    $selfTestInfo.EnvironmentVariables['DOTNET_ROOT'] = 'Z:\no-dotnet-runtime'
    $selfTestInfo.EnvironmentVariables['DOTNET_ROOT_X64'] = 'Z:\no-dotnet-runtime'
    $selfTestInfo.EnvironmentVariables['DOTNET_MULTILEVEL_LOOKUP'] = '0'
    $selfTestInfo.EnvironmentVariables['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = $selfTestExtract
    $selfTestInfo.EnvironmentVariables['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot"
}
$selfTest = [System.Diagnostics.Process]::Start($selfTestInfo)
$selfTestStdout = $selfTest.StandardOutput.ReadToEndAsync()
$selfTestStderr = $selfTest.StandardError.ReadToEndAsync()
$selfTestTimeout = if ($singleFileDistribution) { 60000 } else { 30000 }
if (-not $selfTest.WaitForExit($selfTestTimeout)) {
    try { $selfTest.Kill() } catch { }
    throw "Candidate self-test timed out after $selfTestTimeout ms."
}
$selfTestExit = $selfTest.ExitCode
# A WPF WinExe does not block Windows PowerShell when called with '&'. Read
# redirected pipes from an explicitly awaited process so selftest is a real gate.
$selfTestOutput = $selfTestStdout.GetAwaiter().GetResult() + "`n" + $selfTestStderr.GetAwaiter().GetResult()
if ($selfTestExit -ne 0 -or $selfTestOutput -notmatch 'SELF_TEST_OK') {
    throw "Candidate self-test failed (exit=$selfTestExit): $($selfTestOutput.Trim())"
}
Write-Host ("Candidate self-test passed: " + $selfTestOutput.Trim().Replace("`n", ' | '))
$selfTest.Dispose()
if (Test-Path -LiteralPath $selfTestData) { Remove-Item -LiteralPath $selfTestData -Recurse -Force }
if (Test-Path -LiteralPath $selfTestExtract) { Remove-Item -LiteralPath $selfTestExtract -Recurse -Force }

$published = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ss.fffZ', [Globalization.CultureInfo]::InvariantCulture)
$url = "${prefix}v$Version/ZeroToolbox-$Version-win-x64.zip"
if ($singleFileDistribution) {
    # Keep a ZIP wrapper for existing tooling, and prefer the raw single exe.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($appOut, $appZip, [IO.Compression.CompressionLevel]::Optimal, $false)
    $portableExe = Join-Path $output "ZeroToolbox-$Version-win-x64.exe"
    Copy-Item -LiteralPath (Join-Path $appOut 'ZeroToolbox.exe') -Destination $portableExe -Force
    $exeInfo = Get-Item -LiteralPath $portableExe
    $exeHash = (Get-FileHash -LiteralPath $portableExe -Algorithm SHA256).Hash.ToLowerInvariant()
    $zipInfo = Get-Item -LiteralPath $appZip
    $zipHash = (Get-FileHash -LiteralPath $appZip -Algorithm SHA256).Hash.ToLowerInvariant()
    $metadata = [ordered]@{
        version         = $Version
        platform        = 'win-x64'
        distribution    = 'single-file-self-contained'
        url             = $url
        size            = $zipInfo.Length
        sha256          = $zipHash
        published_at    = $published
        api_base_url    = $api
        app_zip         = $appZip
        app_exe         = $portableExe
        exe_size        = $exeInfo.Length
        exe_sha256      = $exeHash
        exe_url         = "${prefix}v$Version/ZeroToolbox-$Version-win-x64.exe"
    }
    $metadata | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'release-metadata.json') -Encoding utf8
    @(
        "$exeHash  $(Split-Path $portableExe -Leaf)"
        "$zipHash  $(Split-Path $appZip -Leaf)"
    ) | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii
    Write-Host "Built: $portableExe ($($exeInfo.Length) bytes, SHA-256 $exeHash)"
    Write-Host "Archive: $appZip ($($zipInfo.Length) bytes, SHA-256 $zipHash)"
    Write-Host "Manifest metadata: version=$Version distribution=single-file-self-contained published_at=$published; min_version is chosen at signing time."
} else {
    # The public ZIP is one first-run bundle: the launcher adopts the neighbouring
    # app into the managed version store, after which transactional updates apply.
    # Merge launcher support files first and let the application publish win on
    # shared assemblies. In particular, ZeroToolbox.Core.dll contains the baked
    # API origin and download whitelist; the standalone launcher build uses the
    # contributor placeholders for those metadata values.
    foreach ($dir in @($launcherOut, $appOut)) {
        Get-ChildItem -LiteralPath $dir -File | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $bundleOut $_.Name) -Force
        }
    }

    # Packaging regression guard: the distributed Core assembly must carry the
    # release origin and update-download whitelist, never contributor defaults.
    $bundleCore = Join-Path $bundleOut 'ZeroToolbox.Core.dll'
    $coreMetadata = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($bundleCore))
    if ($coreMetadata.Contains('REPLACE_ME') -or -not $coreMetadata.Contains($api) -or -not $coreMetadata.Contains($prefix)) {
        throw 'Release bundle contains placeholder or mismatched API/download metadata.'
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($bundleOut, $appZip, [IO.Compression.CompressionLevel]::Optimal, $false)
    [IO.Compression.ZipFile]::CreateFromDirectory($launcherOut, $launcherZip, [IO.Compression.CompressionLevel]::Optimal, $false)

    Write-Host '[4/4] Writing checksums and unsigned manifest metadata ...'
    $appInfo = Get-Item -LiteralPath $appZip
    $appHash = (Get-FileHash -LiteralPath $appZip -Algorithm SHA256).Hash.ToLowerInvariant()
    $launcherInfo = Get-Item -LiteralPath $launcherZip
    $launcherHash = (Get-FileHash -LiteralPath $launcherZip -Algorithm SHA256).Hash.ToLowerInvariant()

    $metadata = [ordered]@{
        version         = $Version
        platform        = 'win-x64'
        distribution    = 'multi-file-framework-dependent'
        url             = $url
        size            = $appInfo.Length
        sha256          = $appHash
        published_at    = $published
        api_base_url    = $api
        app_zip         = $appZip
        launcher_zip    = $launcherZip
        launcher_size   = $launcherInfo.Length
        launcher_sha256 = $launcherHash
    }
    $metadata | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'release-metadata.json') -Encoding utf8
    @(
        "$appHash  $(Split-Path $appZip -Leaf)"
        "$launcherHash  $(Split-Path $launcherZip -Leaf)"
    ) | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii

    Write-Host "Built: $appZip ($($appInfo.Length) bytes, SHA-256 $appHash)"
    Write-Host "Launcher: $launcherZip ($($launcherInfo.Length) bytes, SHA-256 $launcherHash)"
    Write-Host "Manifest metadata: version=$Version published_at=$published; min_version is chosen at signing time."
}
