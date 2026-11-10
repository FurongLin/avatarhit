$ErrorActionPreference = 'Stop'
$planPath = Join-Path $PSScriptRoot 'archive-plan.json'
$plan = Get-Content -LiteralPath $planPath -Raw -Encoding UTF8 | ConvertFrom-Json
$totalBytes = 0L
$moved = 0
$copied = 0
foreach ($entry in $plan.entries) {
    $file = Get-Item -LiteralPath $entry.destination
    if ($file.Length -ne $entry.bytes -or (Get-FileHash -LiteralPath $entry.destination -Algorithm SHA256).Hash -ne $entry.sha256) {
        throw ('Archived content differs: ' + $entry.name)
    }
    $totalBytes += $entry.bytes
    if (Test-Path -LiteralPath $entry.source) {
        $entry.operation = 'copied; original retained because another process prevents moving it'
        $copied++
    } else {
        $entry.operation = 'moved'
        $moved++
    }
}
$plan | Add-Member -NotePropertyName verified -NotePropertyValue $true
$plan | Add-Member -NotePropertyName bytes -NotePropertyValue $totalBytes
$plan | Add-Member -NotePropertyName moved -NotePropertyValue $moved
$plan | Add-Member -NotePropertyName copiedLocked -NotePropertyValue $copied
$plan | Add-Member -NotePropertyName completedUtc -NotePropertyValue ([DateTime]::UtcNow.ToString('o'))
$plan | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'archive-manifest.json') -Encoding UTF8
Write-Output ('Verified ' + $plan.count + ' unchanged CSV files; moved=' + $moved + '; open-file copies=' + $copied + '; bytes=' + $totalBytes)
