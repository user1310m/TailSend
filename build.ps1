param(
    [switch]$Installer,
    [string]$InnoSetupPath = ''
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$localSource = Join-Path $root '.packages\source'
$hasLocalSource = $false
if (Test-Path -LiteralPath $localSource) {
    $hasLocalSource = @(Get-ChildItem -LiteralPath $localSource -Filter '*.nupkg' -ErrorAction SilentlyContinue).Count -gt 0
}
if ($hasLocalSource) {
    $env:NUGET_PACKAGES = Join-Path $root '.packages\global'
}

function Publish-SingleFile {
    param(
        [string]$Project,
        [string]$Runtime,
        [string]$OutputDirectory
    )

    $restoreArgs = @(
        'restore', $Project,
        '-r', $Runtime, '--nologo', '-v:minimal',
        '-p:SelfContained=true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true'
    )
    if ($hasLocalSource) {
        $restoreArgs += @('--source', $localSource)
    }

    dotnet @restoreArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to restore $Project ($Runtime)."
    }

    dotnet publish $Project `
        -c Release -r $Runtime --self-contained true --no-restore --nologo `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $OutputDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to publish $Project ($Runtime)."
    }
}

function Find-Iscc {
    param([string]$ExplicitPath)

    if ($ExplicitPath) {
        if (Test-Path -LiteralPath $ExplicitPath) {
            return (Resolve-Path -LiteralPath $ExplicitPath).Path
        }
        throw "ISCC.exe was not found at $ExplicitPath."
    }

    $command = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($command) {
        return $command.Source
    }

    $patterns = @(
        (Join-Path $env:ProgramFiles 'Inno Setup*\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup*\ISCC.exe')
    )
    foreach ($pattern in $patterns) {
        $found = Get-ChildItem -Path $pattern -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found) {
            return $found.FullName
        }
    }

    return $null
}

Push-Location $root
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'dotnet was not found. .NET SDK 10 is required to build TailSend.'
    }

    # The project does not use workload components. Disable the workload resolver
    # for this build process only, so broken SDK workload metadata cannot block it.
    if (-not $env:MSBuildEnableWorkloadResolver) {
        $env:MSBuildEnableWorkloadResolver = 'false'
    }

    if ($hasLocalSource) {
        Write-Host 'Using the local NuGet source from .packages\source.'
    }

    Write-Host 'Building the fake Tailscale CLI...'
    dotnet build 'src\TailSend.FakeTailscale\TailSend.FakeTailscale.csproj' `
        -c Release --nologo -v:minimal
    if ($LASTEXITCODE -ne 0) {
        throw 'Failed to build the fake Tailscale CLI.'
    }

    Write-Host 'Building tests...'
    dotnet build 'src\TailSend.Tests\TailSend.Tests.csproj' `
        -c Release --nologo -v:minimal
    if ($LASTEXITCODE -ne 0) {
        throw 'Failed to build tests.'
    }

    Write-Host 'Running tests...'
    dotnet run --project 'src\TailSend.Tests\TailSend.Tests.csproj' `
        -c Release --no-build
    if ($LASTEXITCODE -ne 0) {
        throw 'Tests failed.'
    }

    $version = [regex]::Match(
        (Get-Content -Raw -LiteralPath 'src\TailSend.App\TailSend.App.csproj'),
        '<Version>([^<]+)</Version>').Groups[1].Value.Trim()
    if (-not $version) {
        throw 'Could not read Version from src\TailSend.App\TailSend.App.csproj.'
    }
    Write-Host "TailSend version: $version"

    if (Test-Path -LiteralPath $dist) {
        Remove-Item -LiteralPath $dist -Recurse -Force
    }
    New-Item -ItemType Directory -Path $dist -Force | Out-Null

    $projects = @(
        @{ Project = 'src\TailSend.App\TailSend.App.csproj'; Name = 'TailSend.exe' },
        @{ Project = 'src\TailSend.Cli\TailSend.Cli.csproj'; Name = 'TailSend.Cli.exe' }
    )
    $docs = @('README.md', 'LICENSE', 'CHANGELOG.md')

    foreach ($runtime in @('win-x64', 'win-arm64')) {
        $outDir = Join-Path $dist $runtime
        New-Item -ItemType Directory -Path $outDir -Force | Out-Null

        foreach ($item in $projects) {
            Write-Host "Publishing $($item.Name) ($runtime)..."
            Publish-SingleFile -Project $item.Project -Runtime $runtime -OutputDirectory $outDir
            if (-not (Test-Path -LiteralPath (Join-Path $outDir $item.Name))) {
                throw "$runtime\$($item.Name) was not found after publishing."
            }
        }

        foreach ($doc in $docs) {
            Copy-Item -LiteralPath (Join-Path $root $doc) -Destination (Join-Path $outDir $doc) -Force
        }

        $zipPath = Join-Path $dist "TailSend-$version-$runtime.zip"
        Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
        if (-not (Test-Path -LiteralPath $zipPath)) {
            throw "Archive was not created: $zipPath"
        }
        Write-Host "Portable archive: $zipPath"
    }

    Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination (Join-Path $dist 'README.md') -Force

    if ($Installer) {
        $iscc = Find-Iscc -ExplicitPath $InnoSetupPath
        if (-not $iscc) {
            throw 'ISCC.exe was not found. Install Inno Setup 7 or pass -InnoSetupPath.'
        }
        Write-Host "Using Inno Setup compiler: $iscc"

        foreach ($arch in @('x64', 'arm64')) {
            $issArgs = @("/DMyAppVersion=$version", (Join-Path $root 'installer\TailSend.iss'))
            if ($arch -eq 'arm64') {
                $issArgs = @('/DArm64=1') + $issArgs
            }

            Write-Host "Building installer ($arch)..."
            & $iscc @issArgs
            if ($LASTEXITCODE -ne 0) {
                throw "Inno Setup failed to build the $arch installer."
            }
        }
    }
    else {
        Write-Host 'Installers skipped. Pass -Installer to build them with Inno Setup.'
    }

    $checksumLines = @()
    $assets = Get-ChildItem -LiteralPath $dist -File |
        Where-Object { $_.Name -like 'TailSend-*.zip' -or $_.Name -like 'TailSend-Setup-*.exe' } |
        Sort-Object Name
    if (-not $assets) {
        throw 'No release assets were found in dist.'
    }

    foreach ($asset in $assets) {
        $hash = Get-FileHash -LiteralPath $asset.FullName -Algorithm SHA256
        $checksumLines += "$($hash.Hash.ToLowerInvariant())  $($asset.Name)"
        Write-Host ''
        Write-Host "Asset: $($asset.FullName)"
        Write-Host ("Size: {0:N1} MB" -f ($asset.Length / 1MB))
        Write-Host "SHA-256: $($hash.Hash)"
    }

    $checksumPath = Join-Path $dist 'SHA256SUMS.txt'
    [IO.File]::WriteAllText($checksumPath, ($checksumLines -join "`n") + "`n", [Text.Encoding]::ASCII)
    Write-Host ''
    Write-Host "Checksums written to $checksumPath"
}
finally {
    Pop-Location
}
