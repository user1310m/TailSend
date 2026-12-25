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

    New-Item -ItemType Directory -Path $dist -Force | Out-Null
    $projects = @(
        @{ Project = 'src\TailSend.App\TailSend.App.csproj'; Name = 'TailSend.exe' },
        @{ Project = 'src\TailSend.Cli\TailSend.Cli.csproj'; Name = 'TailSend.Cli.exe' }
    )

    foreach ($item in $projects) {
        Write-Host "Publishing $($item.Name) (win-x64)..."
        Publish-SingleFile -Project $item.Project -Runtime 'win-x64' -OutputDirectory $dist
        if (-not (Test-Path -LiteralPath (Join-Path $dist $item.Name))) {
            throw "dist\$($item.Name) was not found after publishing."
        }
    }

    Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination (Join-Path $dist 'README.md') -Force

    $checksumLines = @()
    foreach ($name in @('TailSend.Cli.exe', 'TailSend.exe')) {
        $file = Get-Item -LiteralPath (Join-Path $dist $name)
        $hash = Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256
        $checksumLines += "$($hash.Hash.ToLowerInvariant())  $name"
        Write-Host ''
        Write-Host "Done: $($file.FullName)"
        Write-Host ("Size: {0:N1} MB" -f ($file.Length / 1MB))
        Write-Host "SHA-256: $($hash.Hash)"
    }

    $checksumPath = Join-Path $dist 'SHA256SUMS.txt'
    [IO.File]::WriteAllText($checksumPath, ($checksumLines -join "`n") + "`n", [Text.Encoding]::ASCII)
}
finally {
    Pop-Location
}
