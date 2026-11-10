$ErrorActionPreference = 'Stop'
function Get-SharedHash([string] $Path) {
    $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    $digest = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($digest.ComputeHash($stream)).Replace('-', '') }
    finally { $digest.Dispose(); $stream.Dispose() }
}
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..')).TrimEnd('\', '/')
$archiveRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'ExperimentData'))
$expectedPrefix = $projectRoot + [IO.Path]::DirectorySeparatorChar
if (-not $archiveRoot.StartsWith($expectedPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Archive destination must remain inside this project.'
}
New-Item -ItemType Directory -Path $archiveRoot -Force | Out-Null
$pattern = '^.+_\d{8}_\d{6}_\d{3}_(events|commands)(_[^.]*)?\.csv$'
$files = @(Get-ChildItem -LiteralPath $projectRoot -File -Filter '*.csv' | Where-Object { $_.Name -match $pattern } | Sort-Object Name)
$entries = @()
foreach ($file in $files) {
    $source = [IO.Path]::GetFullPath($file.FullName)
    $destination = [IO.Path]::GetFullPath((Join-Path $archiveRoot $file.Name))
    if ([IO.Path]::GetDirectoryName($source) -ne $projectRoot -or [IO.Path]::GetDirectoryName($destination) -ne $archiveRoot) {
        throw ('Unexpected file path: ' + $source)
    }
    if (Test-Path -LiteralPath $destination) { throw ('Archive already contains: ' + $file.Name) }
    $hash = Get-SharedHash $source
    $snapshot = Get-Item -LiteralPath $source
    if ($snapshot.Length -ne $file.Length -or $snapshot.LastWriteTimeUtc -ne $file.LastWriteTimeUtc) {
        throw ('Log changed during archival inspection: ' + $file.Name)
    }
    $entries += [ordered]@{
        name = $file.Name
        source = $source
        destination = $destination
        bytes = $file.Length
        sha256 = $hash
        lastWriteUtc = $file.LastWriteTimeUtc.ToString('o')
        operation = 'pending'
    }
}
$plan = [ordered]@{ destination = $archiveRoot; count = $entries.Count; entries = $entries }
$plan | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'archive-plan.json') -Encoding UTF8
Write-Output ('Archiving ' + $entries.Count + ' completed CSV files into ' + $archiveRoot)
foreach ($entry in $entries) {
    $current = Get-Item -LiteralPath $entry.source
    if ($current.Length -ne $entry.bytes -or $current.LastWriteTimeUtc.ToString('o') -ne $entry.lastWriteUtc) {
        throw ('Log changed before archival: ' + $entry.name)
    }
    try {
        Move-Item -LiteralPath $entry.source -Destination $entry.destination
        $entry.operation = 'moved'
    }
    catch [IO.IOException] {
        # A reader such as Excel can keep an old file open. Archive an identical copy without closing their app.
        $sourceStream = [IO.File]::Open($entry.source, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
        $archiveStream = [IO.File]::Open($entry.destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $sourceStream.CopyTo($archiveStream) }
        finally { $archiveStream.Dispose(); $sourceStream.Dispose() }
        $entry.operation = 'copied; original kept because another process prevents moving it'
        if ((Get-SharedHash $entry.source) -ne $entry.sha256) { throw ('Open log changed: ' + $entry.name) }
    }
    $after = Get-Item -LiteralPath $entry.destination
    if ($after.Length -ne $entry.bytes -or (Get-SharedHash $entry.destination) -ne $entry.sha256) {
        throw ('Content verification failed: ' + $entry.name)
    }
}
$plan['verified'] = $true
$totalBytes = 0L
foreach ($entry in $entries) { $totalBytes += $entry.bytes }
$plan['bytes'] = $totalBytes
$plan['moved'] = @($entries | Where-Object { $_.operation -eq 'moved' }).Count
$plan['copiedLocked'] = @($entries | Where-Object { $_.operation -ne 'moved' }).Count
$plan['completedUtc'] = [DateTime]::UtcNow.ToString('o')
$plan | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'archive-manifest.json') -Encoding UTF8
Write-Output ('Verified ' + $entries.Count + ' files with unchanged SHA256 hashes. Total bytes: ' + $plan.bytes)
