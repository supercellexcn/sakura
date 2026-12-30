# sakura build script: Release build, then run the assertion tests by default.
# Usage: .\build.ps1            (build + tests)
#        .\build.ps1 -SkipTest  (build only)
# Edit $DefaultDotnetCandidates below to change the default dotnet.exe lookup.
param(
    [string]$DotnetExe = "",
    [switch]$SkipTest,
    [switch]$NoRestore
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$DefaultDotnetCandidates = @(
    (Join-Path (Split-Path -Parent $Root) "dotnet\dotnet.exe"),
    "D:\dotnet\dotnet.exe"
)

if (-not $DotnetExe) {
    if ($env:SAKURA_DOTNET -and (Test-Path $env:SAKURA_DOTNET)) {
        $DotnetExe = $env:SAKURA_DOTNET
    } else {
        foreach ($candidate in $DefaultDotnetCandidates) {
            if (Test-Path $candidate) { $DotnetExe = $candidate; break }
        }
    }
}
if (-not $DotnetExe) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $DotnetExe = $cmd.Source }
}
if (-not $DotnetExe -or -not (Test-Path $DotnetExe)) {
    throw "dotnet.exe not found. Install the .NET SDK or pass -DotnetExe."
}

$env:DOTNET_CLI_HOME = Join-Path $Root ".dotnet-home"
$env:NUGET_PACKAGES = Join-Path $Root ".nuget"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"

Push-Location $Root
try {
    $solution = Join-Path $Root "Sakura.sln"
    if (-not $NoRestore) {
        & $DotnetExe restore $solution
        if ($LASTEXITCODE -ne 0) { throw "restore failed (exit $LASTEXITCODE)" }
    }
    & $DotnetExe build $solution -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw "build failed (exit $LASTEXITCODE)" }

    $exe = Join-Path $Root "src\Sakura.App\bin\Release\sakura.exe"
    if (Test-Path $exe) {
        $item = Get-Item $exe
        "sakura.exe: {0:N0} bytes" -f $item.Length
    }

    if (-not $SkipTest) {
        $tests = Join-Path $Root "tests\Sakura.Tests\bin\Release\Sakura.Tests.exe"
        & $tests
        if ($LASTEXITCODE -ne 0) { throw "tests failed (exit $LASTEXITCODE)" }
    }
} finally {
    Pop-Location
}
