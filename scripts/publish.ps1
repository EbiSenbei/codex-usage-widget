[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$solution = Join-Path $repositoryRoot 'CodexUsageWidget.slnx'
$project = Join-Path $repositoryRoot 'src\CodexUsageWidget\CodexUsageWidget.csproj'
$releaseRoot = [IO.Path]::GetFullPath((Join-Path $repositoryRoot 'artifacts\release'))
$publishDirectory = [IO.Path]::GetFullPath((Join-Path $releaseRoot $Runtime))
$archivePath = Join-Path $releaseRoot "agent-usage-widget-$Runtime.zip"

if (-not $publishDirectory.StartsWith($releaseRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Unsafe publish directory: $publishDirectory"
}

if ([IO.Directory]::Exists($publishDirectory)) {
    [IO.Directory]::Delete($publishDirectory, $true)
}

[IO.Directory]::CreateDirectory($releaseRoot) | Out-Null

Push-Location $repositoryRoot
try {
    dotnet test $solution -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

    dotnet publish $project `
        -c Release `
        -r $Runtime `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:PublishTrimmed=false `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $publishDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

    # A pinned, verified fallback; runtime never downloads or updates executables.
    $bundleSource = Join-Path $repositoryRoot 'third-party\codex'
    $bundle = Get-Content (Join-Path $bundleSource 'bundle.json') -Raw | ConvertFrom-Json
    $asset = $bundle.$Runtime
    $cache = Join-Path $repositoryRoot 'artifacts\codex-cache'
    [IO.Directory]::CreateDirectory($cache) | Out-Null
    $download = Join-Path $cache $asset.asset
    if (-not (Test-Path -LiteralPath $download)) {
        Invoke-WebRequest "https://github.com/openai/codex/releases/download/$($bundle.tag)/$($asset.asset)" -OutFile $download
    }
    if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $asset.sha256) {
        throw "Bundled Codex checksum mismatch. Remove the cached archive and retry: $download"
    }
    $bundleDirectory = Join-Path $publishDirectory 'codex'
    [IO.Directory]::CreateDirectory($bundleDirectory) | Out-Null
    Expand-Archive -LiteralPath $download -DestinationPath $bundleDirectory
    $binaryName = $asset.asset -replace '\.zip$', ''
    $binaryPath = Join-Path $bundleDirectory $binaryName
    if (-not (Test-Path -LiteralPath $binaryPath)) { throw 'The official archive has no expected Codex entrypoint.' }
    Move-Item -LiteralPath $binaryPath -Destination (Join-Path $bundleDirectory 'codex.exe')
    $packageMetadataPath = Join-Path $bundleDirectory 'codex-package.json'
    if (Test-Path -LiteralPath $packageMetadataPath) {
        $packageMetadata = Get-Content -LiteralPath $packageMetadataPath -Raw | ConvertFrom-Json
        $packageMetadata.entrypoint = 'codex.exe'
        $packageMetadata | ConvertTo-Json | Set-Content -LiteralPath $packageMetadataPath -Encoding utf8
    }
    foreach ($name in @('LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES', 'bundle.json')) {
        Copy-Item -LiteralPath (Join-Path $bundleSource $name) -Destination $bundleDirectory
    }

    if ([IO.File]::Exists($archivePath)) {
        [IO.File]::Delete($archivePath)
    }

    Compress-Archive -Path (Join-Path $publishDirectory '*') -DestinationPath $archivePath
    Write-Host "Portable release created: $archivePath"
}
finally {
    Pop-Location
}
