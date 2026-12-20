#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BaseUrl,
    [Parameter(Mandatory)][string[]]$ComposeArguments,
    [string]$ReportPath = 'artifacts/management-resilience.json'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# Restrict fault injection to the unique disposable stack owned by the integration runner.
$projectOption = [Array]::IndexOf($ComposeArguments, '-p')
if ($ComposeArguments[0] -ne 'compose' -or $projectOption -lt 0 -or
    $projectOption + 1 -ge $ComposeArguments.Length -or
    $ComposeArguments[$projectOption + 1] -notmatch '^pmai-verify-[a-f0-9]{12}$') {
    throw 'Fault injection requires an explicitly named disposable pmai-verify project.'
}
$base = $BaseUrl.TrimEnd('/')
$results = [System.Collections.Generic.List[object]]::new()
$stopped = [System.Collections.Generic.HashSet[string]]::new()
$currentOwner = 'Integration @Xuanhoa1310'
function Compose {
    & docker @ComposeArguments @args
    if ($LASTEXITCODE -ne 0) { throw "Disposable Compose operation failed: $($args[0])" }
}
function Request($method, $path, $token, $body, $expected) {
    $options = @{Uri="$base$path";Method=$method;Headers=@{};SkipHttpErrorCheck=$true;TimeoutSec=20}
    if ($token) { $options.Headers.Authorization = "Bearer $token" }
    if ($null -ne $body) { $options.ContentType='application/json'; $options.Body=ConvertTo-Json -InputObject $body }
    $response = Invoke-WebRequest @options
    if ([int]$response.StatusCode -ne $expected) {
        throw "$method $path returned $([int]$response.StatusCode), expected $expected"
    }
    if ($response.Content -and $response.Headers['Content-Type'] -match 'json') { $response.Content | ConvertFrom-Json }
}
function Record($name, $owner, $status, $reason) {
    $results.Add(@{case=$name;owner=$owner;status=$status;reason=$reason;
        scope='Management availability/persistence only; NOT proof of alert durability or model quality.';
        reproduce="Run verify-environment.ps1 -EnvFile <integration-env> -ProductChain; case: $name"})
}
try {
    $services = @(Compose config --services)
    $password = [Guid]::NewGuid().ToString('N') + 'Aa1!'
    $email = 'resilience-' + [Guid]::NewGuid().ToString('N') + '@example.test'
    Request POST '/api/auth/register' $null @{email=$email;password=$password;displayName='Synthetic Resilience User'} 201 | Out-Null
    $auth = Request POST '/api/auth/login' $null @{email=$email;password=$password} 200
    $token = $auth.accessToken
    $project = Request POST '/api/projects/' $token @{name='Synthetic resilience project';description='No model quality conclusion'} 201
    $task = Request POST "/api/projects/$($project.id)/tasks" $token @{title='Ordinary management task';priority='Low'} 201
    foreach ($service in @('ai-service','mailhog')) {
        $currentOwner = switch ($service) {
            'ai-service' { 'RiskAI @phuongdtrai; TaskManagement @Hai249' }
            'mailhog' { 'Notifications @Hai249; Integration @Xuanhoa1310' }
            'worker' { 'BuildingBlocks @Trunghieu220504; Integration @Xuanhoa1310' }
        }
        if ($service -notin $services) {
            Record "$service-stop-recovery" $currentOwner 'missing' 'Required runtime service is absent; no fake replacement is started.'
            continue
        }
        $failed = $false
        try {
            $stopped.Add($service) | Out-Null
            Compose stop $service
            $container = @(Compose ps --all --quiet $service)
            if ($container.Count -ne 1) { throw 'Expected exactly one disposable service container.' }
            $running = & docker inspect --format '{{.State.Running}}' $container[0]
            if ($LASTEXITCODE -ne 0 -or $running -ne 'false') { throw 'Fault injection did not stop the service.' }
            Request GET '/health' $null $null 200 | Out-Null
            $snapshot = Request GET "/api/tasks/$($task.id)" $token $null 200
            Request PATCH "/api/tasks/$($task.id)/status" $token @{status='InProgress';version=$snapshot.version} 200 | Out-Null
            $persisted = Request GET "/api/tasks/$($task.id)" $token $null 200
            if ($persisted.status -ne 'InProgress') { throw 'Management edit was not persisted during dependency outage.' }
            Request GET "/api/projects/$($project.id)" $token $null 200 | Out-Null
            if ($service -eq 'ai-service') {
                # This checks availability semantics, not any high-risk prediction.
                Request GET "/api/tasks/$($task.id)/risk" $token $null 503 | Out-Null
            }
            Record "$service-management-during-outage" $currentOwner 'passed' 'Ordinary project/task operations remain available with the dependency stopped.'
        } catch {
            $failed = $true
            Record "$service-management-during-outage" $currentOwner 'failed' $_.Exception.Message
        } finally {
            try {
                Compose start --wait --wait-timeout 90 $service
                $stopped.Remove($service) | Out-Null
                Request GET '/health/ready' $null $null 200 | Out-Null
                $persisted = Request GET "/api/tasks/$($task.id)" $token $null 200
                if (-not $failed -and $persisted.status -ne 'InProgress') { throw 'Persisted edit disappeared after dependency recovery.' }
                if ($service -eq 'ai-service') {
                    $risk = Request GET "/api/tasks/$($task.id)/risk" $token $null 200
                    if ($risk.risk -notin @('low','medium','high')) { throw 'Recovered AI returned an invalid risk label.' }
                }
                Record "$service-recovered" $currentOwner 'passed' 'Dependency restarted and ordinary management data remains accessible.'
                Request PATCH "/api/tasks/$($task.id)/status" $token @{status='Todo';version=$persisted.version} 200 | Out-Null
            } catch {
                Record "$service-recovered" $currentOwner 'failed' $_.Exception.Message
            }
        }
    }
    try {
        # Outbox, risk scanning and delivery workers are hosted in the API process on develop.
        Compose restart api
        $deadline = [DateTime]::UtcNow.AddSeconds(90)
        $ready = $false
        do {
            try { Request GET '/health/ready' $null $null 200 | Out-Null; $ready=$true }
            catch { Start-Sleep -Seconds 2 }
        } while (-not $ready -and [DateTime]::UtcNow -lt $deadline)
        if (-not $ready) { throw 'API-hosted workers did not recover with the API.' }
        $persisted = Request GET "/api/tasks/$($task.id)" $token $null 200
        if ($persisted.id -ne $task.id) { throw 'Task disappeared after API/hosted-worker restart.' }
        Record 'api-hosted-worker-restart' 'Integration @Xuanhoa1310; related module owners' 'passed' 'API and its hosted workers restarted; task data is accessible. Delivery deduplication requires separate acceptance.'
    } catch {
        Record 'api-hosted-worker-restart' 'Integration @Xuanhoa1310; related module owners' 'failed' $_.Exception.Message
    }
} catch {
    Record 'resilience-setup' $currentOwner 'failed' $_.Exception.Message
} finally {
    foreach ($service in @($stopped)) {
        try { Compose start --wait --wait-timeout 90 $service }
        catch { Record "$service-cleanup" 'Integration @Xuanhoa1310' 'failed' $_.Exception.Message }
    }
    $parent = Split-Path -Parent $ReportPath
    if ($parent) { New-Item -ItemType Directory -Force $parent | Out-Null }
    ConvertTo-Json -InputObject @($results.ToArray()) -Depth 8 | Set-Content -LiteralPath $ReportPath -Encoding utf8
}
if ($results.Count -eq 0 -or @($results | Where-Object status -ne 'passed').Count) {
    throw 'Management resilience acceptance is incomplete or failed; see owner/reproduction report.'
}
