#Requires -Version 7.5
<#
.SYNOPSIS
  Checks the MitReminder v1 exchange contract and its examples offline.
  The fight and position matrix tests syntax only. A game client is not required.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$schema = Join-Path $PSScriptRoot 'mitreminder-v1.schema.json'

function Read-Example([string]$name) {
    $file = Join-Path $PSScriptRoot "examples/$name.json"
    if ((Get-Item -LiteralPath $file).Length -gt 524288) { throw "$name exceeds 512 KiB" }
    if (-not (Test-Json -LiteralPath $file -SchemaFile $schema)) { throw "Invalid example $name" }
    $profile = Get-Content -LiteralPath $file -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
    $events = @{}
    foreach ($event in $profile.events) {
        if ($events.ContainsKey($event.id)) { throw "Duplicate event in $name" }
        $events[$event.id] = $event
        if ($event.phase -ne 'P1' -and -not $profile.phaseStarts[$event.phase]) {
            throw "Missing phase origin in $name"
        }
    }
    foreach ($row in ($profile.uses + $profile.review)) {
        if ($row.Contains('event') -and -not $events.ContainsKey($row.event)) { throw "Missing event in $name" }
        if ($row.Contains('covers')) {
            $first = $events[$row.event]
            foreach ($id in $row.covers) {
                $hit = $events[$id]
                if (-not $hit -or $id -eq $row.event -or $first.phase -ne $hit.phase -or
                    $first['branch'] -ne $hit['branch'] -or $hit.atMs -lt $first.atMs) {
                    throw "Invalid coverage in $name"
                }
            }
        }
    }
    return $profile
}

$plan = Read-Example 'm12s'
$open = Read-Example 'needs-review'
$fake = Read-Example 'fake-melee'
$party = Read-Example 'top-party'
$cast = $plan.events | Where-Object id -CEQ 'p1-fixer-1-cast'
$hit = $plan.events | Where-Object id -CEQ 'p1-fixer-1'
if ($cast.kind -cne 'cast' -or $cast.atMs -ne 10200 -or $cast.damageType -cne 'none') {
    throw 'Keep the cast separate from the damaging action'
}
if ($hit.damageType -cne 'magical' -or $hit.area -cne 'aoe') {
    throw 'The Fixer should show magic damage and AoE'
}
$buster = $plan.events | Where-Object kind -CEQ 'tankbuster'
$stack = $plan.events | Where-Object id -CEQ 'p1-stack-1'
if ($buster.area -cne 'aoe' -or $buster.damageType -cne 'magical' -or $buster.atMs -ne $stack.atMs) {
    throw 'Keep the AoE tankbuster distinct from the simultaneous stack'
}
if ($plan.uses.Count -ne 3 -or $plan.review.Count -ne 0) { throw 'Expected three assigned presses' }
$presses = foreach ($use in $plan.uses) {
    $event = $plan.events | Where-Object id -CEQ $use.event
    $time = $event.atMs + $use.offsetMs
    "$($event.phase) $($use.slot) $($use.action) $time"
}
if (($presses -join ',') -cne 'P1 M1 Feint 12200,P1 M2 Feint 94800,P2 R2 Addle 12200') {
    throw "Wrong press times or positions in m12s.json ($presses)"
}
$linked = $plan.events | Where-Object id -CEQ $plan.uses[1].covers[0]
if ($linked.id -cne 'p1-fixer-2' -or ($linked.atMs - 94800) -ne 12300) {
    throw 'The second Feint should cover the later hit with one press'
}
if ($open.uses.Count -ne 0 -or $open.review.Count -ne 3) { throw 'Unresolved rows became reminders' }
if ($fake.jobs.M1 -cne 'RDM' -or $fake.uses.Count -ne 0 -or $fake.review.Count -ne 1 -or
    $fake.review[0].slot -cne 'M1' -or $fake.review[0].action -cne 'Feint' -or
    $fake.review[0].reason -notmatch 'Addle') { throw 'Fake melee needs review on the original slot' }
if (@($party.uses.slot | Sort-Object -Unique).Count -ne 8) { throw 'Expected all eight positions in top-party.json' }
Write-Output 'Passed all four examples, including times, linked hits, unresolved rows, fake melee and full-party assignments.'

$matrix = 0
foreach ($fight in 'M9S','M10S','M11S','M12S','UCOB','UWU','TEA','DSR','TOP','FRU','DMU') {
    foreach ($slot in 'MT','OT','H1','H2','M1','M2','R1','R2') {
        $draft = @{
            format = 'MitReminder'
            version = 1
            fight = $fight
            profile = 'Test group'
            events = @()
            uses = @()
            review = @(@{ ref = 'A1'; slot = $slot; reason = 'Confirm action and timing.' })
        }
        if (-not (Test-Json -Json ($draft | ConvertTo-Json -Depth 8 -Compress) -SchemaFile $schema)) {
            throw "Missing fight or position $fight $slot"
        }
        $matrix++
    }
}
Write-Output "Passed $matrix fight and position combinations."

$plan.events += @(@{
    id = 'test-physical'
    phase = 'P2'
    atMs = 30000
    name = 'Test hit'
    kind = 'tankbuster'
    damageType = 'physical'
    area = 'single'
})
$original = $plan | ConvertTo-Json -Depth 12
if (-not (Test-Json -Json $original -SchemaFile $schema)) { throw 'Rejected a physical single-target TB' }
Write-Output 'Accepted a physical single-target tankbuster alongside a magical AoE tankbuster.'

$invalid = [ordered]@{
    'unknown version'           = { $p.version = 2 }
    'unknown fight'             = { $p.fight = 'M8S' }
    'blank name'                = { $p.profile = '  ' }
    'phase zero'                = { $p.events[0].phase = 'P0' }
    'missing phase origins'     = { $p.Remove('phaseStarts') }
    'only a P1 origin for P2'   = { $p.phaseStarts = @{P1='Pull'} }
    'negative event time'       = { $p.events[0].atMs = -1 }
    'fractional milliseconds'   = { $p.events[0].atMs = 5.3 }
    'preparation after pull'    = { $p.events[0].kind = 'preparation' }
    'new fake melee slot'       = { $p.uses[0].slot = 'FM' }
    'D1 without a mapping'      = { $p.uses[0].slot = 'D1' }
    'unknown job'               = { $p.jobs.M1 = 'XYZ' }
    'damage and area conflated' = { $p.events[-1].damageType = 'aoe' }
    'damage in area field'      = { $p.events[-1].area = 'physical' }
    'single-target raidwide'    = { $p.events[1].area = 'single' }
    'damage on a cast marker'   = { $p.events[0].damageType = 'physical' }
    'macro in action field'     = { $p.uses[0].action = '/ac Feint' }
    'missing offset'            = { $p.uses[0].Remove('offsetMs') }
    'positive offset'           = { $p.uses[0].offsetMs = 1000 }
    'excessive offset'          = { $p.uses[0].offsetMs = -60001 }
    'duplicate use'             = { $p.uses += @($p.uses[0]) }
    'duplicate covered hit'     = { $p.uses[1].covers *= 2 }
    'shared selected role'      = { $p.selectedSlot = 'M1' }
    'shared pop-up position'    = { $p.popupXY = @(10,10) }
    'unsupported inheritance'   = { $p.inherits = 'base' }
    'embedded download'         = { $p.url = 'https://example.invalid/' }
    'invisible question'        = { $p.review = @(@{ref='G3';reason=[string][char]0}) }
    'unknown review target'     = { $p.review = @(@{ref='G3';reason='Check';target='D2'}) }
    'coverage without an event' = { $p.review = @(@{ref='G3';reason='Check';covers=@('p1-fixer-2')}) }
}
foreach ($test in $invalid.Keys) {
    $p = $original | ConvertFrom-Json -AsHashtable
    & $invalid[$test]
    $json = $p | ConvertTo-Json -Depth 12 -Compress
    if (Test-Json -Json $json -SchemaFile $schema -ErrorAction SilentlyContinue) { throw "Accepted $test" }
}
Write-Output "Rejected all $($invalid.Count) invalid profiles."
