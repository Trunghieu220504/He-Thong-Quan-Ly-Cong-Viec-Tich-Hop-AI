#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateManifest,
    [Parameter(Mandatory)][string]$PreviousManifest,
    [Parameter(Mandatory)][string]$EnvFile,
    [Parameter(Mandatory)][string]$DevelopCommit,
    [string]$ReportPath = 'artifacts/rollback-rehearsal.json'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$candidatePath = (Resolve-Path -LiteralPath $CandidateManifest).Path
$previousPath = (Resolve-Path -LiteralPath $PreviousManifest).Path
$envPath = (Resolve-Path -LiteralPath $EnvFile).Path
$candidate = Get-Content -Raw -LiteralPath $candidatePath | ConvertFrom-Json
$previous = Get-Content -Raw -LiteralPath $previousPath | ConvertFrom-Json
$project = 'pmai-rollback-' + [Guid]::NewGuid().ToString('N').Substring(0,12)
$compose = @('compose','--env-file',$envPath,'-p',$project,
    '-f',"$root/infra/docker/compose.integration.yml",'-f',"$root/infra/docker/compose.verify.yml",
    '-f',"$root/infra/docker/compose.rollback-rehearsal.yml")
$results = [System.Collections.Generic.List[object]]::new()
$started = $false
$keys = @('MODEL_FILE','MODEL_VERSION','MODEL_SHA256','REHEARSAL_API_IMAGE','REHEARSAL_AI_IMAGE','REHEARSAL_MIGRATE','REHEARSAL_DATABASE')
$saved = @{}
foreach ($key in $keys) { $saved[$key] = [Environment]::GetEnvironmentVariable($key) }
function Compose {
    & docker @compose @args
    if ($LASTEXITCODE -ne 0) { throw "Rollback rehearsal Compose operation failed: $($args[0])" }
}
function Record($name) { $results.Add(@{case=$name;owner='Integration @Xuanhoa1310';status='passed';scope='Disposable API/model/database rehearsal, not a production deployment or web E2E result.'}) }
function Select-Release($release, $manifest, $migrate, $database) {
    $modelPath = $release.model.file
    if (-not [IO.Path]::IsPathRooted($modelPath)) { $modelPath = Join-Path (Split-Path $manifest -Parent) $modelPath }
    $env:MODEL_FILE = (Resolve-Path -LiteralPath $modelPath).Path
    $env:MODEL_VERSION = $release.model.version
    $env:MODEL_SHA256 = $release.model.sha256
    if ((Get-FileHash -LiteralPath $env:MODEL_FILE -Algorithm SHA256).Hash.ToLowerInvariant() -ne $env:MODEL_SHA256) { throw 'Model artifact hash mismatch.' }
    foreach ($name in @('api','web','ai')) {
        $image = $release.images.$name
        if ($image -notmatch '^\S+@sha256:[a-f0-9]{64}$') { throw 'Rehearsal only accepts digest-pinned images.' }
        & docker pull $image
        if ($LASTEXITCODE -ne 0) { throw 'Could not pull a release image.' }
        $revision = & docker image inspect --format '{{index .Config.Labels "org.opencontainers.image.revision"}}' $image
        if ($LASTEXITCODE -ne 0 -or $revision -ne $release.commit) { throw 'Image provenance revision differs from the selected release.' }
    }
    if ($release.branch -ne 'develop' -or $release.commit -notmatch '^[a-f0-9]{40}$') { throw 'Rehearsal requires a recorded develop source revision.' }
    $env:REHEARSAL_API_IMAGE = $release.images.api
    $env:REHEARSAL_AI_IMAGE = $release.images.ai
    $env:REHEARSAL_MIGRATE = $migrate
    $env:REHEARSAL_DATABASE = $database
}
function Fingerprint($database) {
    $sql = Get-Content -Raw "$root/tests/integration/database-fingerprint.sql"
    $data = $sql | & docker @compose exec -T postgres psql -U pmai -d $database -At -v ON_ERROR_STOP=1
    if ($LASTEXITCODE -ne 0) { throw 'Database fingerprint failed.' }
    return ($data -join "`n")
}
function BaseUrl {
    $binding = @(Compose port api 5000)
    return 'http://' + $binding[-1].Trim()
}
function Check-Data($token, $id) {
    $base = BaseUrl
    Invoke-RestMethod "$base/health" -TimeoutSec 15 | Out-Null
    Invoke-RestMethod "$base/health/ready" -TimeoutSec 15 | Out-Null
    $project = Invoke-RestMethod "$base/api/projects/$id" -Headers @{Authorization="Bearer $token"} -TimeoutSec 15
    if ($project.id -ne $id) { throw 'Project data was not preserved across release changes.' }
    # Verify the running AI artifact/version, not just a host-side checksum.
    $probe = @'
import os, urllib.request, json
body = json.dumps({}).encode()
request = urllib.request.Request('http://localhost:8000/predict-delay', data=body, headers={'Content-Type':'application/json'})
with urllib.request.urlopen(request, timeout=10) as response:
    result = json.load(response)
assert result['model_version'] == os.environ['MODEL_VERSION']
assert result['risk'] in ('low', 'medium', 'high')
'@
    Compose exec -T ai-service python -c $probe
}
try {
    if ($DevelopCommit -notmatch '^[a-f0-9]{40}$' -or $candidate.commit -ne $DevelopCommit) {
        throw 'Candidate source does not match the develop revision selected by the trusted CI run.'
    }
    if ($candidate.images.api -eq $previous.images.api -or $candidate.model.sha256 -eq $previous.model.sha256) {
        throw 'A real rollback rehearsal needs distinct previous application and model artifacts.'
    }
    Select-Release $previous $previousPath 'true' 'pmai'
    $started = $true
    Compose up -d --no-build --wait --wait-timeout 240
    $base = BaseUrl
    $credentials = @{email="rollback-$project@example.test";password=([Guid]::NewGuid().ToString('N') + 'Aa1!')}
    $registration = @{email=$credentials.email;password=$credentials.password;displayName='Synthetic Rollback User'}
    Invoke-RestMethod "$base/api/auth/register" -Method Post -ContentType application/json -Body ($registration | ConvertTo-Json) | Out-Null
    $auth = Invoke-RestMethod "$base/api/auth/login" -Method Post -ContentType application/json -Body ($credentials | ConvertTo-Json)
    $headers = @{Authorization="Bearer $($auth.accessToken)"}
    $before = Invoke-RestMethod "$base/api/projects/" -Method Post -Headers $headers -ContentType application/json -Body '{"name":"Synthetic before upgrade"}'
    Compose exec -T postgres pg_dump -U pmai -d pmai -Fc -f /tmp/before-upgrade.dump
    Record 'pre-upgrade-backup'
    Select-Release $candidate $candidatePath 'true' 'pmai'
    Compose up -d --no-build --force-recreate --wait --wait-timeout 240 api ai-service
    Check-Data $auth.accessToken $before.id
    $base = BaseUrl
    $after = Invoke-RestMethod "$base/api/projects/" -Method Post -Headers $headers -ContentType application/json -Body '{"name":"Synthetic after upgrade must not be lost"}'
    Compose exec -T postgres pg_dump -U pmai -d pmai -Fc -f /tmp/after-upgrade.dump
    $fingerprint = Fingerprint 'pmai'
    Record 'upgraded-data-preserved'
    $env:REHEARSAL_MIGRATE = 'false'
    Compose up -d --no-build --force-recreate --wait --wait-timeout 240 api ai-service
    Check-Data $auth.accessToken $after.id
    if ((Fingerprint 'pmai') -cne $fingerprint) { throw 'Application/model restart changed persisted data.' }
    Record 'candidate-restart'
    # Roll back application/model only. Never execute down migrations or restore an old backup over newer data.
    Select-Release $previous $previousPath 'false' 'pmai'
    Compose up -d --no-build --force-recreate --wait --wait-timeout 240 api ai-service
    Check-Data $auth.accessToken $before.id
    Check-Data $auth.accessToken $after.id
    if ((Fingerprint 'pmai') -cne $fingerprint) { throw 'Application rollback changed schema/history or dropped post-upgrade data.' }
    Record 'previous-app-model-compatible-with-upgraded-db'
    # Restore the latest backup into a NEW database and test the old app against it.
    Compose exec -T postgres createdb -U pmai rollback_restore
    Compose exec -T postgres pg_restore -U pmai -d rollback_restore --exit-on-error --no-owner /tmp/after-upgrade.dump
    if ((Fingerprint 'rollback_restore') -cne $fingerprint) { throw 'Latest-backup restore differs from the upgraded database.' }
    $env:REHEARSAL_DATABASE = 'rollback_restore'
    Compose up -d --no-build --force-recreate --wait --wait-timeout 240 api
    Check-Data $auth.accessToken $before.id
    Check-Data $auth.accessToken $after.id
    Record 'latest-backup-restored-to-new-db'
} catch {
    $results.Add(@{case='rollback-rehearsal';owner='Integration @Xuanhoa1310; related module owner';status='failed';
        reason=$_.Exception.Message;reproduce='Run rehearse-rollback.ps1 with the same approved candidate and previous release manifests on a clean disposable stack.'})
} finally {
    # Only this invocation's uniquely named disposable volumes can be removed.
    if ($started) {
        & docker @compose down --volumes --remove-orphans
        if ($LASTEXITCODE -ne 0) { $results.Add(@{case='cleanup';owner='Integration @Xuanhoa1310';status='failed';reason='Disposable rehearsal cleanup failed.'}) }
    }
    foreach ($key in $keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key], 'Process') }
    $parent = Split-Path -Parent $ReportPath
    if ($parent) { New-Item -ItemType Directory -Force $parent | Out-Null }
    ConvertTo-Json -InputObject @($results.ToArray()) -Depth 8 | Set-Content -LiteralPath $ReportPath -Encoding utf8
}
if ($results.Count -eq 0 -or @($results | Where-Object status -ne 'passed').Count) {
    throw 'Rollback compatibility is unproven or failed. Do not release, downgrade schema or overwrite live data with an old backup.'
}
