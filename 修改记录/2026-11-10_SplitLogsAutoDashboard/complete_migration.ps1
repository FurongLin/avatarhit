$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..')).TrimEnd('\', '/')
$dataRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'ExperimentData'))
if ([IO.Path]::GetDirectoryName($dataRoot) -ne $projectRoot) { throw 'Unexpected data root.' }
$plan = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'migration-plan.json') -Raw -Encoding UTF8 | ConvertFrom-Json
& python (Join-Path $PSScriptRoot 'migrate_logs.py') --verify-output
if ($LASTEXITCODE -ne 0) { throw 'Output reconstruction failed; residual originals retained.' }
$operationsPath = Join-Path $PSScriptRoot 'migration-operations.json'
$operations = @(Get-Content -LiteralPath $operationsPath -Raw -Encoding UTF8 | ConvertFrom-Json)
foreach ($entry in $plan.files) {
    $source = [IO.Path]::GetFullPath($entry.source)
    if ([IO.Path]::GetDirectoryName($source) -ne $dataRoot -or [IO.Path]::GetFileName($source) -notmatch '^.+_\d{8}_\d{6}_\d{3}_(events|commands)\.csv$') {
        throw ('Unexpected residual source path: ' + $source)
    }
    if (-not (Test-Path -LiteralPath $source)) { continue }
    if ($entry.operation -ne 'split') { throw 'Unexpected residual pure-mode original.' }
    $stream = [IO.File]::Open($source, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    $digest = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($digest.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $digest.Dispose(); $stream.Dispose() }
    if ((Get-Item -LiteralPath $source).Length -ne $entry.source_bytes -or $hash -ne $entry.source_sha256) { throw 'Residual source changed; refusing removal.' }
    Remove-Item -LiteralPath $source
    $operations += [ordered]@{ operation = 'removed verified residual mixed original'; source = $source }
    $operations | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $operationsPath -Encoding UTF8
}
& python (Join-Path $PSScriptRoot 'migrate_logs.py') --verify-final
if ($LASTEXITCODE -ne 0) { throw 'Final migration validation failed.' }
& python (Join-Path $PSScriptRoot 'verify_counts.py')
if ($LASTEXITCODE -ne 0) { throw 'Count validation failed.' }
