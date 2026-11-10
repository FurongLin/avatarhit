$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..')).TrimEnd('\', '/')
$dataRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'ExperimentData'))
if ([IO.Path]::GetDirectoryName($dataRoot) -ne $projectRoot) { throw 'Unexpected data directory.' }
$suffix = '_' + [char]0x4E2D + [char]0x6587 + [char]0x6CE8 + [char]0x91CA + '.csv'
function Get-StreamHash([string] $Path, [bool] $PayloadOnly) {
    $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    $digest = [Security.Cryptography.SHA256]::Create()
    try {
        if ($PayloadOnly) {
            do { $next = $stream.ReadByte() } while ($next -ne 10 -and $next -ne -1)
            if ($next -eq -1) { throw ('Missing CSV header terminator: ' + $Path) }
        }
        return [BitConverter]::ToString($digest.ComputeHash($stream)).Replace('-', '').ToLowerInvariant()
    } finally { $digest.Dispose(); $stream.Dispose() }
}
$entries = @()
foreach ($file in @(Get-ChildItem -LiteralPath $dataRoot -File | Where-Object { $_.Name.EndsWith($suffix) } | Sort-Object Name)) {
    $source = [IO.Path]::GetFullPath($file.FullName)
    $englishName = $file.Name.Substring(0, $file.Name.Length - $suffix.Length) + '.csv'
    $englishPath = [IO.Path]::GetFullPath((Join-Path $dataRoot $englishName))
    if ([IO.Path]::GetDirectoryName($source) -ne $dataRoot -or
        [IO.Path]::GetDirectoryName($englishPath) -ne $dataRoot -or
        $englishName -notmatch '^.+_\d{8}_\d{6}_\d{3}_(events|commands)\.csv$') { throw 'Unexpected duplicate path.' }
    $english = Get-Item -LiteralPath $englishPath
    $payloadHash = Get-StreamHash $source $true
    if ($payloadHash -ne (Get-StreamHash $englishPath $true)) { throw ('Payload mismatch: ' + $file.Name) }
    $entries += [ordered]@{
        removedFile = $source; removedBytes = $file.Length; removedLastWriteUtc = $file.LastWriteTimeUtc.ToString('o')
        retainedFile = $englishPath; retainedBytes = $english.Length; retainedLastWriteUtc = $english.LastWriteTimeUtc.ToString('o')
        retainedSha256 = Get-StreamHash $englishPath $false
        identicalPayloadSha256 = $payloadHash; status = 'verified, pending removal'
    }
}
$manifest = [ordered]@{ dataDirectory = $dataRoot; count = $entries.Count; entries = $entries }
$manifestPath = Join-Path $PSScriptRoot 'cleanup-manifest.json'
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
foreach ($entry in $entries) {
    $current = Get-Item -LiteralPath $entry.removedFile
    $english = Get-Item -LiteralPath $entry.retainedFile
    if ($current.Length -ne $entry.removedBytes -or $current.LastWriteTimeUtc.ToString('o') -ne $entry.removedLastWriteUtc -or
        $english.Length -ne $entry.retainedBytes -or $english.LastWriteTimeUtc.ToString('o') -ne $entry.retainedLastWriteUtc) {
        throw ('CSV changed during verification: ' + $current.Name)
    }
    Remove-Item -LiteralPath $entry.removedFile
    $entry.status = 'removed duplicate; English data retained'
    $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
}
foreach ($entry in $entries) {
    if ((Get-StreamHash $entry.retainedFile $false) -ne $entry.retainedSha256) { throw 'Retained CSV changed.' }
}
$manifest['completedUtc'] = [DateTime]::UtcNow.ToString('o')
$manifest['englishFilesUnchanged'] = $true
$removedBytes = 0L
foreach ($entry in $entries) { $removedBytes += $entry.removedBytes }
$manifest['removedBytes'] = $removedBytes
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
Write-Output ('Removed ' + $entries.Count + ' verified duplicate files; English CSV SHA256 hashes unchanged. Bytes removed: ' + $manifest.removedBytes)
