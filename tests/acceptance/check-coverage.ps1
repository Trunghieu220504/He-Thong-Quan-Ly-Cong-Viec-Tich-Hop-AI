#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$ReportPath = 'artifacts/acceptance-gaps.json',
    [string[]]$ManifestPath = @("$PSScriptRoot/required-coverage.json")
)
$ErrorActionPreference = 'Stop'
$requirements = @(
    foreach ($manifest in $ManifestPath) {
        $entries = @(Get-Content -Raw -LiteralPath $manifest | ConvertFrom-Json)
        if ($entries.Count -eq 0) { throw "Acceptance inventory must not be empty: $manifest" }
        $entries
    }
)
if ($requirements.Count -eq 0) { throw 'Acceptance inventory must not be empty.' }
$ids = @($requirements.id | Sort-Object -Unique)
if ($ids.Count -ne $requirements.Count) { throw 'Duplicate acceptance IDs.' }
$results = @()
foreach ($requirement in $requirements) {
    if (-not $requirement.id -or -not $requirement.owner -or -not $requirement.reason) {
        throw 'Each missing acceptance area must have an ID, module owner and concrete reason.'
    }
    if ($requirement.status -notin @('missing','unverified')) {
        throw 'A manifest status cannot declare acceptance passed; executable tests are required.'
    }
    # Inventory entries stay blocking until replaced with executable acceptance in CI.
    $reproduction = "pwsh -File tests/acceptance/check-coverage.ps1; inspect case $($requirement.id) and implement its real API/browser tests."
    if ($requirement.reproduce) { $reproduction = $requirement.reproduce }
    $results += [ordered]@{
        case = $requirement.id
        owner = $requirement.owner
        status = $requirement.status
        reason = $requirement.reason
        reproduce = $reproduction
    }
    Write-Output "::error title=Missing acceptance [$($requirement.owner)]::$($requirement.id): $($requirement.reason)"
}
$parent = Split-Path -Parent $ReportPath
if ($parent) { New-Item -ItemType Directory -Force $parent | Out-Null }
ConvertTo-Json -InputObject $results -Depth 8 | Set-Content -LiteralPath $ReportPath -Encoding utf8
if ($results.Count -gt 0) { throw "$($results.Count) required acceptance areas are missing; release is blocked." }
