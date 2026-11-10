$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..')).TrimEnd('\', '/')
$dataRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'ExperimentData'))
$stagingRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'staging'))
if ([IO.Path]::GetDirectoryName($dataRoot) -ne $projectRoot) { throw 'Unexpected data directory.' }
if ([IO.Path]::GetDirectoryName($stagingRoot) -ne $PSScriptRoot.TrimEnd('\', '/')) { throw 'Unexpected staging directory.' }
$planPath = Join-Path $PSScriptRoot 'migration-plan.json'
$oldPlan = Get-Content -LiteralPath $planPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($oldPlan.files.Count -ne 12 -or $oldPlan.destination_files -ne 16) { throw 'Unexpected inventory; inspect the migration plan.' }

function Assert-ExpectedPath([string] $Path, [string] $Parent) {
    $resolved = [IO.Path]::GetFullPath($Path)
    if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::GetFullPath($Parent)) { throw ('Path outside expected directory: ' + $resolved) }
    if ([IO.Path]::GetFileName($resolved) -notmatch '^.+_\d{8}_\d{6}_\d{3}_(events|commands)\.csv$') { throw ('Unexpected filename: ' + $resolved) }
}
function Get-SharedHash([string] $Path) {
    $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    $digest = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($digest.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $digest.Dispose(); $stream.Dispose() }
}
function Assert-SourceUnchanged($Entry) {
    Assert-ExpectedPath $Entry.source $dataRoot
    $current = Get-Item -LiteralPath $Entry.source
    if ($current.Length -ne $Entry.source_bytes -or (Get-SharedHash $Entry.source) -ne $Entry.source_sha256) {
        throw ('Source CSV changed: ' + $Entry.source)
    }
}

# Preflight every original and destination before staging or moving anything.
foreach ($entry in $oldPlan.files) {
    Assert-SourceUnchanged $entry
    foreach ($output in $entry.outputs) {
        $folder = if ($output.mode -eq 'debug') { 'Debug' } elseif ($output.mode -eq 'experiment') { 'Experiment' } else { throw 'Unknown mode.' }
        Assert-ExpectedPath $output.destination (Join-Path $dataRoot $folder)
        Assert-ExpectedPath $output.staging (Join-Path $stagingRoot $folder)
        if (Test-Path -LiteralPath $output.destination) { throw ('Destination already exists: ' + $output.destination) }
    }
}
& python (Join-Path $PSScriptRoot 'migrate_logs.py') --prepare
if ($LASTEXITCODE -ne 0) { throw 'Partition staging or byte reconstruction failed.' }
$plan = Get-Content -LiteralPath $planPath -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $plan.prepared) { throw 'Expected a verified prepared plan.' }
New-Item -ItemType Directory -Path (Join-Path $dataRoot 'Debug'), (Join-Path $dataRoot 'Experiment') -Force | Out-Null
$operations = @()
foreach ($entry in $plan.files) {
    Assert-SourceUnchanged $entry
    if ($entry.operation -eq 'move') {
        $output = $entry.outputs[0]
        Move-Item -LiteralPath $entry.source -Destination $output.destination
        $operations += [ordered]@{ operation = 'moved original'; source = $entry.source; destination = $output.destination }
    } elseif ($entry.operation -eq 'split') {
        foreach ($output in $entry.outputs) {
            $folder = if ($output.mode -eq 'debug') { 'Debug' } else { 'Experiment' }
            Assert-ExpectedPath $output.staging (Join-Path $stagingRoot $folder)
            if ((Get-SharedHash $output.staging) -ne $output.sha256) { throw 'Staged partition changed.' }
            Move-Item -LiteralPath $output.staging -Destination $output.destination
            $operations += [ordered]@{ operation = 'moved verified partition'; source = $output.staging; destination = $output.destination }
        }
    } else { throw 'Unknown migration operation.' }
    $operations | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'migration-operations.json') -Encoding UTF8
}

# Verify all final destination files reconstruct the originals, before removing
# any mixed root file. No recursive filesystem operations are used.
& python (Join-Path $PSScriptRoot 'migrate_logs.py') --verify-output
if ($LASTEXITCODE -ne 0) { throw 'Final destination verification failed; mixed originals were retained.' }
foreach ($entry in $plan.files | Where-Object operation -EQ 'split') {
    Assert-SourceUnchanged $entry
    Remove-Item -LiteralPath $entry.source
    $operations += [ordered]@{ operation = 'removed verified mixed original'; source = $entry.source }
    $operations | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'migration-operations.json') -Encoding UTF8
}
& python (Join-Path $PSScriptRoot 'migrate_logs.py') --verify-final
if ($LASTEXITCODE -ne 0) { throw 'Migration final verification failed.' }
Write-Output 'Migration complete: Debug and Experiment separated; exact original CSV bytes reconstruct from final outputs.'
