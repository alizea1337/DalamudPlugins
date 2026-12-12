$ErrorActionPreference='Stop'
$lab="$PSScriptRoot/bin/Release/net10.0/navlab.exe"
$logs=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
function Test-ArrivalCount([string]$line) {
  $actual=& $lab arrivals $logs 2026-12-11
  if ($LASTEXITCODE -ne 0 -or ($actual -join " ") -notmatch $line -or ($actual -join " ") -match 'privateText') { throw "Unexpected output for $line - $actual" }
}
New-Item -ItemType Directory -Path $logs | Out-Null
try {
    '12:00:00.000 [nav] plan asked: --no-fly privateText' | Set-Content "$logs/provenance-2026-12-05.log"
    '12:00:00.000 [nav] Cruise -> Land' | Set-Content "$logs/session-2026-12-05.log","$logs/provenance-2026-12-04.log","$logs/provenance-2026-12-12.log"
    Test-ArrivalCount 'insufficient'
    6..11 | ForEach-Object { '12:00:00.000 [nav] TakeOff -> Cruise' | Set-Content ("$logs/provenance-2026-12-{0:00}.log" -f $_) }
    @(
    '12:00:00.000 [nav] Cruise -> Land'
    '12:00:01.000 [travel] privateText: right above or below the target'
    '12:00:02.000 [travel] privateText: still in the air; landing first'
    '12:00:03.000 [travel] descent retry 2 of 4'
    '12:00:04.000 [travel] privateText: coming down on open ground'
    '12:00:05.000 [fish] landing fallback: routing to the fishing stand'
    '12:00:06.000 [gather] landing fallback: trying open ground joined to the stand'
    '12:00:07.000 [other] landing fallback: privateText'
    ) | Add-Content "$logs/provenance-2026-12-11.log"
    Test-ArrivalCount 'plans=1 no-fly=1 cruise=6 land=1'
    Test-ArrivalCount 'W8=1 W9=1 W19=1 W20=1 W22=2'
    Test-ArrivalCount 'hover=0 drop=0 retry=1 timeout=0 stand=1 open=1'
    'Arrival audit passed'
} finally {
    Get-ChildItem -LiteralPath $logs -File -Filter '*.log' | Remove-Item
    Remove-Item -LiteralPath $logs
}
