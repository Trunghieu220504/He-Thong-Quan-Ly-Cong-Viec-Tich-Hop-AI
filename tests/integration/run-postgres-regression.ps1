#Requires -Version 7.0
[CmdletBinding()]
param([switch]$BrowserE2E)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$run = [Guid]::NewGuid().ToString('N').Substring(0,12)
$name = "pmai-regression-$run"
$password = [Guid]::NewGuid().ToString('N')
$containers = [System.Collections.Generic.List[string]]::new()
$api = $null
$saved = @{}
foreach ($key in @('WORKFLOW_REQUIRE_POSTGRES','WORKFLOW_TEST_POSTGRES','WORKFLOW_TEST_SMTP_PORT','WORKFLOW_TEST_MAILHOG_URL','VITE_API_URL','VITE_USE_MOCK','E2E_API_URL')) {
    $saved[$key] = [Environment]::GetEnvironmentVariable($key)
}
New-Item -ItemType Directory -Force "$root/artifacts/test-results" | Out-Null
function Invoke-Docker {
    & docker @args
    if ($LASTEXITCODE -ne 0) { throw "Disposable Docker operation failed: $($args[0])" }
}
try {
    $postgres = Invoke-Docker run --rm -d --name "$name-postgres" -e POSTGRES_USER=workflow_tests -e POSTGRES_DB=workflow_tests -e "POSTGRES_PASSWORD=$password" -p 127.0.0.1::5432 postgres:16-alpine
    $containers.Add($postgres.Trim())
    $mailhog = Invoke-Docker run --rm -d --name "$name-mailhog" -p 127.0.0.1::1025 -p 127.0.0.1::8025 mailhog/mailhog:v1.0.1
    $containers.Add($mailhog.Trim())
    $ready = $false
    for ($attempt=0; $attempt -lt 60; $attempt++) {
        & docker exec $postgres pg_isready -U workflow_tests -d workflow_tests 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) { $ready=$true; break }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) { throw 'Disposable PostgreSQL did not become ready.' }
    $dbPort = (Invoke-Docker port $postgres 5432).Trim().Split(':')[-1]
    $smtpPort = (Invoke-Docker port $mailhog 1025).Trim().Split(':')[-1]
    $mailPort = (Invoke-Docker port $mailhog 8025).Trim().Split(':')[-1]
    $env:WORKFLOW_TEST_POSTGRES = "Host=127.0.0.1;Port=$dbPort;Database=workflow_tests;Username=workflow_tests;Password=$password"
    $env:WORKFLOW_REQUIRE_POSTGRES = 'true'
    $env:WORKFLOW_TEST_SMTP_PORT = $smtpPort
    $env:WORKFLOW_TEST_MAILHOG_URL = "http://127.0.0.1:$mailPort"
    & dotnet test "$root/tests/Api.Tests/Api.Tests.csproj" --no-restore -v minimal --logger 'trx;LogFileName=api-postgres.trx' --results-directory "$root/artifacts"
    if ($LASTEXITCODE -ne 0) { throw 'PostgreSQL API regression failed.' }
    if ($BrowserE2E) {
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $listener.Start()
        $port = $listener.LocalEndpoint.Port
        $listener.Stop()
        $base = "http://127.0.0.1:$port"
        $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
        $start.WorkingDirectory = $root
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        foreach ($argument in @("$root/src/Host/ProjectManagementAI.Api/bin/Debug/net10.0/ProjectManagementAI.Api.dll", '--urls', $base)) { $start.ArgumentList.Add($argument) }
        $settings = @{
            ASPNETCORE_ENVIRONMENT='Integration'
            ConnectionStrings__Default=$env:WORKFLOW_TEST_POSTGRES
            Jwt__SecretKey=([Guid]::NewGuid().ToString('N')+[Guid]::NewGuid().ToString('N'))
            Database__MigrateOnStartup='true'
            Integration__Enabled='false'
            Cors__AllowedOrigins__0='http://127.0.0.1:4173'
            Smtp__Host='127.0.0.1'
            Smtp__Port=$smtpPort
            RiskScan__Enabled='false'
            TaskDeadlineScan__Enabled='false'
        }
        foreach ($key in $settings.Keys) { $start.Environment[$key]=$settings[$key] }
        $api = [Diagnostics.Process]::Start($start)
        $ready=$false
        for ($attempt=0; $attempt -lt 60; $attempt++) {
            if ($api.HasExited) { throw 'Disposable browser API exited before readiness.' }
            try { Invoke-RestMethod "$base/health/ready" -TimeoutSec 2 | Out-Null; $ready=$true; break }
            catch { Start-Sleep -Seconds 1 }
        }
        if (-not $ready) { throw 'Disposable browser API did not become ready.' }
        $env:VITE_API_URL=$base
        $env:E2E_API_URL=$base
        $env:VITE_USE_MOCK='false'
        & npm run build --prefix "$root/web"
        if ($LASTEXITCODE -ne 0) { throw 'Browser candidate build failed.' }
        & npm run test:e2e --prefix "$root/web"
        if ($LASTEXITCODE -ne 0) { throw 'Real PostgreSQL browser acceptance failed.' }
    }
} finally {
    if ($api -and -not $api.HasExited) { $api.Kill($true); $api.WaitForExit() }
    foreach ($container in $containers) { & docker stop --time 10 $container | Out-Null }
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key,$saved[$key],'Process') }
}
