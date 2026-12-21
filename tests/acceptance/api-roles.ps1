#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BaseUrl,
    [string]$ReportPath = 'artifacts/api-roles.json'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$base = $BaseUrl.TrimEnd('/')
$run = [Guid]::NewGuid().ToString('N')
$results = [System.Collections.Generic.List[object]]::new()
function Request($method, $path, $token, $body, $expected) {
    $options = @{ Uri="$base$path"; Method=$method; SkipHttpErrorCheck=$true; TimeoutSec=30; Headers=@{} }
    if ($token) { $options.Headers.Authorization = "Bearer $token" }
    if ($null -ne $body) { $options.ContentType='application/json'; $options.Body=ConvertTo-Json -InputObject $body -Depth 10 }
    $response = Invoke-WebRequest @options
    if ([int]$response.StatusCode -ne $expected) {
        # Never persist response bodies containing tokens or passwords.
        throw "$method $path returned $([int]$response.StatusCode); expected $expected"
    }
    if ($response.Content -and $response.Headers['Content-Type'] -match 'json') { $response.Content | ConvertFrom-Json }
}
function Case($name, $owner, [scriptblock]$test) {
    try {
        & $test | Out-Null
        $results.Add(@{case=$name; owner=$owner; status='passed'})
    } catch {
        $results.Add(@{case=$name; owner=$owner; status='failed'; reason=$_.Exception.Message;
            reproduce="pwsh -File tests/acceptance/api-roles.ps1 -BaseUrl <integration-api>; case: $name"})
        Write-Output "::error title=API acceptance [$owner]::$name failed"
    }
}
try {
    foreach ($systemRole in @('admin','pm','member')) {
        Case "system-role-refresh-$systemRole" Identity {
            if (-not $env:INTEGRATION_SEED_PASSWORD) { throw 'PMS-235 seeded role credentials are missing.' }
            $auth = Request POST '/api/auth/login' $null @{
                email="integration-$systemRole@example.test";password=$env:INTEGRATION_SEED_PASSWORD
            } 200
            $refreshed = Request POST '/api/auth/refresh' $null @{refreshToken=$auth.refreshToken} 200
            Request GET '/api/projects/' $refreshed.accessToken $null 200
            Request GET '/api/projects/' $auth.refreshToken $null 401
        }
    }
    $users = @{}
    foreach ($role in @('owner','admin','member','viewer','outside')) {
        $email = "acceptance-$role-$run@example.test"
        $password = [Guid]::NewGuid().ToString('N') + 'Aa1!'
        $user = Request POST '/api/auth/register' $null @{email=$email;password=$password;displayName="Test $role"} 201
        $auth = Request POST '/api/auth/login' $null @{email=$email;password=$password} 200
        $users[$role] = @{id=$user.id;token=$auth.accessToken;refresh=$auth.refreshToken}
    }
    foreach ($role in $users.Keys) {
        $u = $users[$role]
        Case "refresh-$role" Identity {
            $new = Request POST '/api/auth/refresh' $null @{refreshToken=$u.refresh} 200
            if (-not $new.accessToken -or -not $new.refreshToken) { throw 'Refresh returned empty tokens.' }
            Request GET '/api/projects/' $new.accessToken $null 200
            Request GET '/api/projects/' $u.refresh $null 401
            Request POST '/api/auth/refresh' $null @{refreshToken=$u.token} 401
        }
    }
    Case 'refresh-invalid' Identity { Request POST '/api/auth/refresh' $null @{refreshToken='not-a-token'} 401 }
    $owner = $users.owner.token
    $project = Request POST '/api/projects/' $owner @{name="Acceptance $run";description='Synthetic role matrix'} 201
    $id = $project.id
    foreach ($role in @('admin','member','viewer')) {
        Request POST "/api/projects/$id/members" $owner @{userId=$users[$role].id;role=$role} 201 | Out-Null
    }
    foreach ($role in @('owner','admin','member','viewer','outside')) {
        $token = $users[$role].token
        $readStatus = if ($role -eq 'outside') {403} else {200}
        Case "project-read-$role" Projects { Request GET "/api/projects/$id" $token $null $readStatus }
        if ($role -in @('member','viewer','outside')) {
            Case "member-management-denied-$role" Projects {
                Request POST "/api/projects/$id/members" $token @{userId=[Guid]::NewGuid().ToString();role='Member'} 403
            }
        }
        $createStatus = if ($role -in @('owner','admin')) {201} else {403}
        Case "sprint-create-$role" Sprints {
            Request POST "/api/projects/$id/sprints" $token @{name="Sprint $role";goal='Role matrix'} $createStatus
        }
    }
    $sprint = Request POST "/api/projects/$id/sprints" $owner @{name='Lifecycle';goal='Synthetic lifecycle'} 201
    Case 'sprint-complete-before-start' Sprints { Request POST "/api/sprints/$($sprint.id)/complete" $owner $null 409 }
    foreach ($role in @('member','viewer','outside')) {
        $token = $users[$role].token
        Case "sprint-start-denied-$role" Sprints { Request POST "/api/sprints/$($sprint.id)/start" $token $null 403 }
        Case "sprint-complete-denied-$role" Sprints { Request POST "/api/sprints/$($sprint.id)/complete" $token $null 403 }
    }
    Case 'sprint-owner-start' Sprints { Request POST "/api/sprints/$($sprint.id)/start" $owner $null 200 }
    Case 'sprint-double-start' Sprints { Request POST "/api/sprints/$($sprint.id)/start" $owner $null 409 }
    Case 'sprint-admin-complete' Sprints { Request POST "/api/sprints/$($sprint.id)/complete" $users.admin.token $null 200 }
    Case 'sprint-double-complete' Sprints { Request POST "/api/sprints/$($sprint.id)/complete" $owner $null 409 }
    Case 'sprint-completed-state-persisted' Sprints {
        $sprints = @(Request GET "/api/projects/$id/sprints" $owner $null 200)
        $persisted = @($sprints | Where-Object id -eq $sprint.id)
        if ($persisted.Count -ne 1 -or $persisted[0].status -ne 'Completed') { throw 'Completed Sprint state was not persisted.' }
    }
} catch {
    $results.Add(@{case='fixture-setup';owner='Integration / related module';status='failed';reason=$_.Exception.Message;
        reproduce='Run api-roles.ps1 against a clean integration stack.'})
} finally {
    $parent = Split-Path -Parent $ReportPath
    if ($parent) { New-Item -ItemType Directory -Force $parent | Out-Null }
    ConvertTo-Json -InputObject @($results.ToArray()) -Depth 8 | Set-Content -LiteralPath $ReportPath -Encoding utf8
}
if ($results.Count -eq 0 -or @($results | Where-Object status -ne 'passed').Count) { throw 'API role acceptance failed; see owner/reproduction report.' }
