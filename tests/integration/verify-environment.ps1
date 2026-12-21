#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EnvFile,
    [string]$PreviousApiImage,
    [switch]$Acceptance,
    [switch]$BrowserE2E,
    [switch]$ProductChain,
    [string]$ReportDirectory = 'artifacts'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$envPath = (Resolve-Path -LiteralPath $EnvFile).Path
$project = 'pmai-verify-' + [Guid]::NewGuid().ToString('N').Substring(0, 12)
$compose = @('compose', '--env-file', $envPath, '-p', $project,
    '-f', (Join-Path $root 'infra/docker/compose.integration.yml'),
    '-f', (Join-Path $root 'infra/docker/compose.verify.yml'))
function Invoke-Compose {
    & docker @compose @args
    if ($LASTEXITCODE -ne 0) { throw "Compose operation failed: $($args[0])" }
}
function Get-Fingerprint([string]$Database) {
    $sql = Get-Content -Raw (Join-Path $PSScriptRoot 'database-fingerprint.sql')
    $result = $sql | & docker @compose exec -T postgres psql -U pmai -d $Database -At -v ON_ERROR_STOP=1
    if ($LASTEXITCODE -ne 0) { throw 'Database fingerprint failed.' }
    return ($result -join "`n")
}
try {
    Invoke-Compose config -q
    if ($PreviousApiImage) {
        $previous = $env:PREVIOUS_API_IMAGE
        try {
            $env:PREVIOUS_API_IMAGE = $PreviousApiImage
            & docker @compose -f (Join-Path $root 'infra/docker/compose.previous-api.yml') up -d --build --wait --wait-timeout 240
            if ($LASTEXITCODE -ne 0) { throw 'Previous API startup failed.' }
        } finally { $env:PREVIOUS_API_IMAGE = $previous }
    } else {
        Write-Warning 'No PreviousApiImage: historical schema upgrade is NOT verified; only clean migration and populated restart.'
        Invoke-Compose up -d --build --wait --wait-timeout 240
    }
    $apiBinding = Invoke-Compose port api 5000
    $base = 'http://' + ($apiBinding | Select-Object -Last 1).Trim()
    Invoke-RestMethod "$base/health" | Out-Null
    Invoke-RestMethod "$base/health/ready" | Out-Null
    # Exercise a real synthetic user and project through the API; no fixture password is printed.
    $password = [Guid]::NewGuid().ToString('N') + 'Aa1!'
    $email = "upgrade-$project@example.test"
    Invoke-RestMethod "$base/api/auth/register" -Method Post -ContentType 'application/json' -Body (@{
        email = $email; password = $password; displayName = 'Synthetic Upgrade User'
    } | ConvertTo-Json) | Out-Null
    $tokens = Invoke-RestMethod "$base/api/auth/login" -Method Post -ContentType 'application/json' -Body (@{
        email = $email; password = $password
    } | ConvertTo-Json)
    $headers = @{ Authorization = "Bearer $($tokens.accessToken)" }
    $created = Invoke-RestMethod "$base/api/projects/" -Method Post -Headers $headers -ContentType 'application/json' -Body '{"name":"Synthetic upgrade preservation","description":"PMS-235"}'
    if ($PreviousApiImage) {
        Invoke-Compose up -d --build --wait --wait-timeout 240
        $apiBinding = Invoke-Compose port api 5000
        $base = 'http://' + ($apiBinding | Select-Object -Last 1).Trim()
        Invoke-RestMethod "$base/api/projects/$($created.id)" -Headers $headers | Out-Null
        Write-Host 'PASS: project created by the previous API survives schema upgrade.'
    }
    $before = Get-Fingerprint pmai
    Invoke-Compose up -d --force-recreate --wait --wait-timeout 240 api
    $apiBinding = Invoke-Compose port api 5000
    $base = 'http://' + ($apiBinding | Select-Object -Last 1).Trim()
    if ((Get-Fingerprint pmai) -cne $before) { throw 'Populated migration/seed restart changed existing data.' }
    Invoke-RestMethod "$base/api/projects/$($created.id)" -Headers $headers | Out-Null
    Invoke-Compose exec -T postgres pg_dump -U pmai -d pmai -Fc -f /tmp/integration.dump
    Invoke-Compose exec -T postgres createdb -U pmai restored
    Invoke-Compose exec -T postgres pg_restore -U pmai -d restored --exit-on-error --no-owner /tmp/integration.dump
    if ((Get-Fingerprint restored) -cne $before) { throw 'Restored database does not match the source data and migration history.' }
    & docker @compose -f (Join-Path $root 'infra/docker/compose.restored-api.yml') up -d --force-recreate --wait --wait-timeout 240 api
    if ($LASTEXITCODE -ne 0) { throw 'API did not start against the restored database.' }
    $apiBinding = Invoke-Compose port api 5000
    $base = 'http://' + ($apiBinding | Select-Object -Last 1).Trim()
    Invoke-RestMethod "$base/api/projects/$($created.id)" -Headers $headers | Out-Null
    $storageTest = @'
set -eu
mc alias set local http://storage:9000 "$STORAGE_ACCESS_KEY" "$STORAGE_SECRET_KEY" >/dev/null
printf 'synthetic-private-file' >/tmp/fixture
mc cp /tmp/fixture "local/$STORAGE_BUCKET/private-fixture"
test "$(mc cat "local/$STORAGE_BUCKET/private-fixture")" = 'synthetic-private-file'
mc anonymous get "local/$STORAGE_BUCKET" | grep -q 'private'
'@
    Invoke-Compose run --rm --no-deps --entrypoint /bin/sh storage-init -ec $storageTest
    $python = @'
import os, smtplib, urllib.request, urllib.error
from email.message import EmailMessage
try:
    urllib.request.urlopen('http://storage:9000/' + os.environ['STORAGE_BUCKET'] + '/private-fixture')
    raise AssertionError('Anonymous object access must be denied')
except urllib.error.HTTPError as error:
    assert error.code == 403, error.code
message = EmailMessage()
message['From'] = 'sender@example.test'
message['To'] = 'recipient@example.test'
message['Subject'] = 'PMS-235 synthetic SMTP probe'
message.set_content('Synthetic integration data only')
with smtplib.SMTP('mailhog', 1025, timeout=5) as smtp:
    smtp.send_message(message)
'@
    Invoke-Compose exec -T ai-service python -c $python
    # Persist only checks completed above, never a placeholder acceptance pass.
    New-Item -ItemType Directory -Force $ReportDirectory | Out-Null
    @(
        @{case='authenticated-object-write-read';owner='Integration @Xuanhoa1310';status='passed'},
        @{case='anonymous-object-access-denied';owner='Integration @Xuanhoa1310';status='passed'}
    ) | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $ReportDirectory 'storage-privacy.json') -Encoding utf8
    $mailBinding = Invoke-Compose port mailhog 8025
    $mail = Invoke-RestMethod ('http://' + ($mailBinding | Select-Object -Last 1).Trim() + '/api/v2/messages')
    if ($mail.total -lt 1) { throw 'SMTP probe was not captured.' }
    $verificationFailed = $false
    if ($ProductChain) {
        try {
            & (Join-Path $root 'tests/acceptance/management-resilience.ps1') -BaseUrl $base -ComposeArguments $compose -ReportPath (Join-Path $ReportDirectory 'management-resilience.json')
        } catch {
            $verificationFailed = $true
            Write-Warning 'Product-chain availability checks are incomplete or failed; see the owner report. This is not evidence of durable alert delivery.'
        }
    }
    if ($BrowserE2E) {
        $previousApi = $env:VITE_API_URL
        $previousMock = $env:VITE_USE_MOCK
        $previousE2E = $env:E2E_API_URL
        try {
            $env:VITE_API_URL = $base
            $env:E2E_API_URL = $base
            $env:VITE_USE_MOCK = 'false'
            & npm run build --prefix (Join-Path $root 'web')
            if ($LASTEXITCODE -ne 0) { throw 'Frontend integration build failed.' }
            & npm run test:e2e --prefix (Join-Path $root 'web')
            if ($LASTEXITCODE -ne 0) { throw 'Browser acceptance failed; see browser JUnit report.' }
        } catch {
            $verificationFailed = $true
            Write-Warning 'Browser acceptance failed; see browser JUnit report.'
        } finally {
            $env:VITE_API_URL = $previousApi
            $env:VITE_USE_MOCK = $previousMock
            $env:E2E_API_URL = $previousE2E
        }
    }
    if ($Acceptance) {
        $failed = $verificationFailed
        try {
            & (Join-Path $root 'tests/acceptance/api-roles.ps1') -BaseUrl $base -ReportPath (Join-Path $ReportDirectory 'api-roles.json')
        } catch { $failed = $true; Write-Warning 'API role acceptance failed; see machine-readable owner report.' }
        # Smoke exits on failure; isolate it so disposable-stack cleanup always runs.
        $pwsh = (Get-Process -Id $PID).Path
        & $pwsh -NoProfile -File (Join-Path $root 'tests/smoke/smoke-test.ps1') -BaseUrl $base -Mode Week5 -AiState Available -ReportPath (Join-Path $ReportDirectory 'smoke-ai-available.json')
        if ($LASTEXITCODE -ne 0) { $failed = $true }
        Invoke-Compose stop ai-service
        & $pwsh -NoProfile -File (Join-Path $root 'tests/smoke/smoke-test.ps1') -BaseUrl $base -Mode Week5 -AiState Unavailable -ReportPath (Join-Path $ReportDirectory 'smoke-ai-unavailable.json')
        if ($LASTEXITCODE -ne 0) { $failed = $true }
        if ($failed) { throw 'Full API acceptance failed; Baseline is not an acceptance substitute.' }
    }
    if ($verificationFailed) { throw 'Product-chain availability or browser acceptance is incomplete or failed.' }
    Write-Host 'PASS: migrations, populated restart, database backup/restore, authenticated API, private object storage and captured SMTP.'
} catch {
    New-Item -ItemType Directory -Force $ReportDirectory | Out-Null
    & docker @compose ps -a | Set-Content (Join-Path $ReportDirectory 'integration-containers.txt')
    throw
} finally {
    # Only the unique disposable project created by this invocation is removed.
    & docker @compose down --volumes --remove-orphans
    if ($LASTEXITCODE -ne 0) { Write-Warning "Cleanup failed for disposable project $project" }
}
