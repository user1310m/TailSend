$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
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

    Write-Host 'Restoring runtime packs...'
    $restoreArgs = @(
        'restore', 'src\TailSend.App\TailSend.App.csproj',
        '-r', 'win-x64', '--nologo', '-v:minimal',
        '-p:SelfContained=true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true'
    )

    $localSource = Join-Path $root '.packages\source'
    $hasLocalSource = $false
    if (Test-Path -LiteralPath $localSource) {
        $hasLocalSource = @(Get-ChildItem -LiteralPath $localSource -Filter '*.nupkg' -ErrorAction SilentlyContinue).Count -gt 0
    }
    if ($hasLocalSource) {
        $env:NUGET_PACKAGES = Join-Path $root '.packages\global'
        $restoreArgs += @('--source', $localSource)
        Write-Host 'Using the local NuGet source from .packages\source.'
    }

    dotnet @restoreArgs
    if ($LASTEXITCODE -ne 0) {
        throw 'Failed to restore runtime packs.'
    }

    Write-Host 'Publishing TailSend.exe...'
    $dist = Join-Path $root 'dist'
    New-Item -ItemType Directory -Path $dist -Force | Out-Null
    dotnet publish 'src\TailSend.App\TailSend.App.csproj' `
        -c Release -r win-x64 --self-contained true --no-restore --nologo `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $dist
    if ($LASTEXITCODE -ne 0) {
        throw 'Failed to publish the application.'
    }

    $exe = Join-Path $dist 'TailSend.exe'
    if (-not (Test-Path -LiteralPath $exe)) {
        throw 'dist\TailSend.exe was not found after publishing.'
    }

    Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination (Join-Path $dist 'README.md') -Force

    $file = Get-Item -LiteralPath $exe
    $hash = Get-FileHash -LiteralPath $exe -Algorithm SHA256
    $checksumPath = Join-Path $dist 'SHA256SUMS.txt'
    [IO.File]::WriteAllText($checksumPath, "$($hash.Hash.ToLowerInvariant())  TailSend.exe`n", [Text.Encoding]::ASCII)
    Write-Host ''
    Write-Host "Done: $($file.FullName)"
    Write-Host ("Size: {0:N1} MB" -f ($file.Length / 1MB))
    Write-Host "SHA-256: $($hash.Hash)"
}
finally {
    Pop-Location
}
