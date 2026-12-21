#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$runner = Join-Path $root 'tests/acceptance/management-resilience.ps1'
$reportRoot = Join-Path $root 'artifacts/harness-tests'
New-Item -ItemType Directory -Force $reportRoot | Out-Null
$compose = @('compose', '-p', 'pmai-verify-012345abcdef', '-f', 'unused-test-compose.yml')
# These doubles test the fault-injection harness itself, never business acceptance.
$script:calls = [System.Collections.Generic.List[string]]::new()
$script:services = @('ai-service','mailhog','worker')
$script:state = 'Todo'
$script:rejectEdit = $false
$script:stoppedService = ''
$script:mockState = @{
    calls = $script:calls
    services = $script:services
    status = 'Todo'
    rejectEdit = $false
    stoppedService = ''
}
function docker {
    $global:LASTEXITCODE = 0
    $mockState.calls.Add(($args -join ' '))
    if ($args[0] -eq 'inspect') { return 'false' }
    if ($args -contains '--services') { return $mockState.services }
    if ($args -contains '--quiet') { return 'disposable-container' }
    if ($args -contains 'stop') { $mockState.stoppedService = $args[-1] }
    if ($args -contains 'start') { $mockState.stoppedService = '' }
}
function Invoke-WebRequest {
    param($Uri, $Method, $Headers, $SkipHttpErrorCheck, $TimeoutSec, $ContentType, $Body)
    $path = ([Uri]$Uri).AbsolutePath
    $status = 200
    $content = '{}'
    if ($path -eq '/api/auth/register') { $status=201 }
    elseif ($path -eq '/api/auth/login') { $content='{"accessToken":"unit-test-token"}' }
    elseif ($path -eq '/api/projects/') { $status=201; $content='{"id":"unit-project"}' }
    elseif ($path -eq '/api/projects/unit-project/tasks') { $status=201; $content='{"id":"unit-task"}' }
    elseif ($path -eq '/api/tasks/unit-task/status') {
        if ($mockState.rejectEdit) { $status=500 }
        else { $mockState.status = ($Body | ConvertFrom-Json).status }
    }
    elseif ($path -eq '/api/tasks/unit-task/risk') {
        if ($mockState.stoppedService -eq 'ai-service') { $status=503 }
        else { $content='{"risk":"low"}' }
    }
    elseif ($path -eq '/api/tasks/unit-task') { $content=ConvertTo-Json @{id='unit-task';version=1;status=$mockState.status} }
    return @{StatusCode=$status;Content=$content;Headers=@{'Content-Type'='application/json'}}
}
function Assert($condition, $message) { if (-not $condition) { throw $message } }
$rejected = $false
try {
    & $runner -BaseUrl http://harness.invalid -ComposeArguments @('compose','-p','production') -ReportPath "$reportRoot/unsafe.json"
} catch { $rejected = $true }
Assert $rejected 'Non-disposable project was not rejected.'
Assert ($script:calls.Count -eq 0) 'Unsafe project reached Docker.'

& $runner -BaseUrl http://harness.invalid -ComposeArguments $compose -ReportPath "$reportRoot/pass.json"
$results = @(Get-Content -Raw "$reportRoot/pass.json" | ConvertFrom-Json)
Assert ($results.Count -eq 5) 'Expected AI/SMTP outage/recovery and API-hosted-worker restart.'
Assert (@($results | Where-Object status -ne 'passed').Count -eq 0) 'Happy-path harness failed.'

$script:services = @('ai-service')
$mockState.services = $script:services
$rejected = $false
try { & $runner -BaseUrl http://harness.invalid -ComposeArguments $compose -ReportPath "$reportRoot/missing.json" }
catch { $rejected = $true }
Assert $rejected 'Missing SMTP was silently accepted.'
$results = @(Get-Content -Raw "$reportRoot/missing.json" | ConvertFrom-Json)
Assert (@($results | Where-Object { $_.status -eq 'missing' -and $_.case -eq 'mailhog-stop-recovery' }).Count -eq 1) 'Missing SMTP has no structured report.'

$script:rejectEdit = $true
$mockState.rejectEdit = $true
$rejected = $false
try { & $runner -BaseUrl http://harness.invalid -ComposeArguments $compose -ReportPath "$reportRoot/failed.json" }
catch { $rejected = $true }
Assert $rejected 'Failed management edit was silently accepted.'
Assert ($mockState.stoppedService -eq '') 'Dependency was not restarted after a failed edit.'
$results = @(Get-Content -Raw "$reportRoot/failed.json" | ConvertFrom-Json)
Assert (@($results | Where-Object status -eq 'failed').Count -gt 0) 'Failed edit has no structured report.'
Write-Host 'PASS fault-injection harness unit tests (not product acceptance).'
