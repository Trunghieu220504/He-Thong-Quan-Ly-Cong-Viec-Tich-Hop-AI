#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$ReportPath = 'artifacts/coverage-results.json',
    [string[]]$ManifestPath = @("$PSScriptRoot/required-coverage.json"),
    [string]$ReportsDirectory = 'artifacts',
    [string]$Commit = $env:GITHUB_SHA
)
$ErrorActionPreference = 'Stop'
if (-not $Commit) {
    $Commit = & git -C "$PSScriptRoot/../.." rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine the source commit.' }
}
$arguments = @("$PSScriptRoot/../ci/coverage_gate.py", '--commit', $Commit,
    '--reports-directory', $ReportsDirectory, '--report', $ReportPath)
foreach ($manifest in $ManifestPath) { $arguments += @('--manifest', $manifest) }
& python @arguments
if ($LASTEXITCODE -ne 0) { throw 'Required acceptance is incomplete; see the coverage results.' }
