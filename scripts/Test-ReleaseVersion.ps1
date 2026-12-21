<#
.SYNOPSIS
  Fails unless a plugin's versions agree: the csproj's <Version>, the first "## " heading of its
  CHANGELOG.md and, when given, the release tag's version.

.PARAMETER Plugin
  The plugin folder under plugins/ (Provenance, Keystroke, Tenpai, Gambit).
.PARAMETER Version
  The tag's version without the "-testing" suffix (0.29.0 or 0.29.0.0). Optional.
.PARAMETER Root
  The repository root to read from. Defaults to this script's repository.

.NOTES
  Three and four part versions are compared as four parts, so 0.29.0 equals 0.29.0.0.
  Runs on Windows PowerShell 5.1 and PowerShell 7.
#>
param(
    [Parameter(Mandatory)] [string] $Plugin,
    [string] $Version = "",
    [string] $Root = (Join-Path $PSScriptRoot "..")
)

$ErrorActionPreference = "Stop"

function ConvertTo-FourPartVersion([string] $text, [string] $what) {
    if ($text -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw "$what '$text' is not a version of three or four numbers" }
    $parts = @($text.Split('.'))
    if ($parts.Count -eq 3) { $parts += '0' }
    return ($parts | ForEach-Object { [string][int]$_ }) -join '.'
}

$csprojPath = Join-Path $Root "plugins/$Plugin/$Plugin.csproj"
$changelogPath = Join-Path $Root "plugins/$Plugin/CHANGELOG.md"
if (-not (Test-Path $csprojPath)) { throw "No project at plugins/$Plugin/$Plugin.csproj" }
if (-not (Test-Path $changelogPath)) { throw "No changelog at plugins/$Plugin/CHANGELOG.md" }

$csprojVersion = ([xml](Get-Content -Raw -Encoding UTF8 $csprojPath)).Project.PropertyGroup |
    ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
if (-not $csprojVersion) { throw "plugins/$Plugin/$Plugin.csproj has no <Version>" }

$heading = Get-Content -Encoding UTF8 $changelogPath | Where-Object { $_ -match '^## ' } | Select-Object -First 1
if (-not $heading) { throw "plugins/$Plugin/CHANGELOG.md has no '## <version>' heading" }
if ($heading -notmatch '^##\s+v?(?<v>\d+\.\d+\.\d+(\.\d+)?)(\s|$)') {
    throw "The first heading of plugins/$Plugin/CHANGELOG.md, '$heading', doesn't start with a version"
}
$changelogVersion = $Matches.v

$found = [ordered]@{}
if ($Version) { $found["the tag"] = $Version }
$found["plugins/$Plugin/$Plugin.csproj <Version>"] = $csprojVersion
$found["the first heading of plugins/$Plugin/CHANGELOG.md"] = $changelogVersion

$normalised = @($found.Keys | ForEach-Object { ConvertTo-FourPartVersion $found[$_] $_ })
if (@($normalised | Select-Object -Unique).Count -ne 1) {
    $lines = $found.Keys | ForEach-Object { "  ${_}: $($found[$_])" }
    throw ("$Plugin's versions don't agree:`n" + ($lines -join "`n") + "`nBump them together before releasing.")
}
Write-Host "$Plugin versions agree: $($normalised[0]) ($(@($found.Keys) -join ', '))"
