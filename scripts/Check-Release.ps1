<#
.SYNOPSIS
  Checks that the committed HEAD is ready to release: versions agree, the Release build has no
  warnings, and (for Provenance) every test passes with the real solver and the shipped travel-time table is whole.

.DESCRIPTION
  Exports exactly the committed HEAD (git archive) into a temporary folder, so uncommitted work in
  this checkout can't slip in, and builds there, so the live dev build is left alone. For Provenance
  the local plugins/Provenance/Resources/raphael-cli.exe is copied in and the tests run with
  PROVENANCE_REQUIRE_RAPHAEL=1. Exits non-zero on any failure; the folder is removed either way.

.PARAMETER Plugin
  Provenance, Keystroke, Tenpai, Gambit or MitReminder.
.PARAMETER Version
  The version about to be tagged (optional); also checked against the csproj and the changelog.

.EXAMPLE
  scripts/Check-Release.ps1 -Plugin Provenance
#>
param(
    [Parameter(Mandatory)] [ValidateSet("Provenance", "Keystroke", "Tenpai", "Gambit", "MitReminder")] [string] $Plugin,
    [string] $Version = ""
)

$ErrorActionPreference = "Stop"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ("check-release-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$src = Join-Path $work "src"
$savedEnv = @{ PROVENANCE_REQUIRE_RAPHAEL = $env:PROVENANCE_REQUIRE_RAPHAEL; PROVENANCE_RAPHAEL_EXE = $env:PROVENANCE_RAPHAEL_EXE }
$failed = $false

function Invoke-Step([string] $name, [scriptblock] $action) {
    Write-Host ""
    Write-Host "== $name" -ForegroundColor Cyan
    & $action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$name failed (exit code $LASTEXITCODE)" }
}

try {
    $head = (git -C $repo rev-parse --short HEAD)
    if ($LASTEXITCODE -ne 0) { throw "Not a git checkout: $repo" }
    Write-Host "Checking $Plugin at $head (committed HEAD only) in $work"
    New-Item -ItemType Directory -Force $src | Out-Null

    Invoke-Step "Export HEAD" {
        $tar = Join-Path $work "head.tar"
        git -C $repo archive --format=tar -o $tar HEAD
        if ($LASTEXITCODE -ne 0) { throw "git archive failed" }
        # Windows' own tar (bsdtar): a GNU tar from Git Bash reads "C:" in a path as a remote host.
        $tarExe = Join-Path $env:SystemRoot "System32/tar.exe"
        if (-not (Test-Path $tarExe)) { $tarExe = "tar" }
        & $tarExe -xf $tar -C $src
    }

    Invoke-Step "Versions agree" {
        & (Join-Path $src "scripts/Test-ReleaseVersion.ps1") -Plugin $Plugin -Version $Version -Root $src
    }

    if ($Plugin -eq "Provenance") {
        Invoke-Step "Copy raphael-cli" {
            $exe = Join-Path $repo "plugins/Provenance/Resources/raphael-cli.exe"
            if (-not (Test-Path $exe)) {
                throw "plugins/Provenance/Resources/raphael-cli.exe is missing; the tests need it (build it as .github/actions/raphael-cli does)"
            }
            Copy-Item $exe (Join-Path $src "plugins/Provenance/Resources/raphael-cli.exe")
            $license = Join-Path $repo "plugins/Provenance/Resources/LICENSE-raphael.txt"
            if (Test-Path $license) { Copy-Item $license (Join-Path $src "plugins/Provenance/Resources/LICENSE-raphael.txt") }
        }
    }

    Invoke-Step "Release build, warnings as errors" {
        dotnet build (Join-Path $src "plugins/$Plugin/$Plugin.csproj") -c Release -warnaserror --disable-build-servers -nologo
    }

    if (Test-Path (Join-Path $src "plugins/$Plugin.Tests")) {
        Invoke-Step "Tests" {
            # Only Provenance's tests use the solver.
            if ($Plugin -eq "Provenance") {
                $env:PROVENANCE_REQUIRE_RAPHAEL = "1"
                $env:PROVENANCE_RAPHAEL_EXE = Join-Path $src "plugins/Provenance/Resources/raphael-cli.exe"
            }
            dotnet test (Join-Path $src "plugins/$Plugin.Tests") -c Release --disable-build-servers -nologo
        }
    } else {
        Write-Host ""
        Write-Host "No test project for $Plugin"
    }

    if ($Plugin -eq "Provenance") {
        Invoke-Step "Check jumps and drops in Limsa Lominsa Upper Decks" {
            dotnet run --project (Join-Path $src "tools/NavLab") -c Release -- jumps 128 --require-all-kinds --png (Join-Path $work "jumps-128.png")
        }
        # The shipped travel-time table: it reads, covers every zone it was built for, and still matches the game's zones and aetherytes.
        Invoke-Step "Check the travel-time table" {
            dotnet run --project (Join-Path $src "tools/NavLab") -c Release -- traveltable check --file (Join-Path $src "plugins/Provenance/Resources/travel-times.bin")
        }
        # The shipped Sightseeing volumes still match the game's layout files.
        Invoke-Step "Check the vista volume table" {
            dotnet run --project (Join-Path $src "tools/NavLab") -c Release -- vistatable check --out (Join-Path $src "plugins/Provenance/Resources/vista-spots.json")
        }
    }

    Write-Host ""
    Write-Host "$Plugin at $head is ready to release." -ForegroundColor Green
} catch {
    $failed = $true
    Write-Host ""
    Write-Host "Release check failed: $($_.Exception.Message)" -ForegroundColor Red
} finally {
    foreach ($name in $savedEnv.Keys) {
        if ($null -eq $savedEnv[$name]) { Remove-Item "env:$name" -ErrorAction SilentlyContinue }
        else { Set-Item "env:$name" -Value $savedEnv[$name] }
    }
    if (Test-Path $work) { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
    if (Test-Path $work) { Write-Host "Couldn't remove $work entirely; delete it by hand." -ForegroundColor Yellow }
}

if ($failed) { exit 1 }
exit 0
