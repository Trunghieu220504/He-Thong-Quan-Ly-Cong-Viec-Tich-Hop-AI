# Smoke acceptance (PMS-198)

Use PowerShell 7 and a disposable Docker database. Each run creates unique users
and a project. Pushes and pull requests targeting `develop` or `main` run Week5
with AI available and unavailable. Manual CI runs also offer Baseline and Week6.

| Mode | Coverage |
| --- | --- |
| Baseline | Auth, project roles, task creation/status/assignment, sprint lifecycle/burndown, UTC dates, Dashboard totals and authorization, task/project risks with AI on/off |
| Week5 (default) | Baseline plus task estimates, persisted edits, Done progress, assignment/status notifications, unread counts and notification ownership |
| Week6 | Week5 plus deletion (204/404, roles, exclusion from lists/totals), stale PUT/status/assignee writes (409, saved data preserved), planned/active sprint detachment and completed-sprint denial, TaskDueSoon delivery/read state |

## Run locally

Configure `infra/docker/.env` as described in [the stack guide](../../infra/docker/WEEK5.md).
Use the same Compose project name and files for every command:

```powershell
$compose = @('-p', 'pmai-smoke', '-f', 'infra/docker/docker-compose.yml', '-f', 'infra/docker/docker-compose.smoke.yml')
docker compose @compose up -d --build --wait --wait-timeout 180
pwsh -NoProfile -File tests/smoke/smoke-test.ps1 -Mode Week5 -AiState Available
docker compose @compose stop ai-service
pwsh -NoProfile -File tests/smoke/smoke-test.ps1 -Mode Week5 -AiState Unavailable
docker compose @compose start ai-service
```

For Week6, replace `-Mode Week5` with `-Mode Week6 -DueSoonTimeoutSeconds 45`
in both smoke commands. Both AI states must pass. An explicit `-Mode Baseline`
is useful for diagnosis but does not satisfy Week5/Week6 acceptance.

The script exits 0 only after every assertion passes and exits 1 on HTTP,
assertion or notification timeout failures. CI invokes it in a child `pwsh`
process, closes the transcript, then propagates that process's exit code.

## Week6 prerequisites

Checked against `origin/develop` at `05591aa`: task deletion and the `version`
concurrency contract are merged. TaskDueSoon and sprint detachment are on
`feature/PMS-174-deadline-sprint` (PMS-184 through PMS-187) and must be integrated
before a full Week6 run can pass. The script does not skip missing endpoints or
substitute mocked notifications. Week5 remains the CI default as requested.

Week6 sends the version returned by GET in a PUT/PATCH JSON body. It expects
`DELETE /api/tasks/{taskId}` and `DELETE /api/sprints/{id}/tasks/{taskId}` to return
204. A task due in one hour must produce an unread `TaskDueSoon` notification
for its assignee through the real scanner and outbox.

Normal notification polling allows 30 seconds (`-NotificationTimeoutSeconds`).
Due reminders allow 360 seconds (`-DueSoonTimeoutSeconds`) for the normal
five-minute scanner plus outbox processing. The smoke-only Compose override
sets `TaskDeadlineScan__Interval=00:00:02` and
`Outbox__Processor__PollInterval=00:00:01`; CI limits due reminders to 45 seconds.
The override does not change the application's production defaults.

## Review evidence

CI always uploads `docker-smoke-logs`, including `compose.log`, `containers.txt`,
`smoke-ai-available.log` and `smoke-ai-unavailable.log` for steps reached by the
run. Each transcript records the selected mode, individual assertions and the
final PASS or FAIL. Attach the Actions run URL and artifact to the PR. A local
pass alone does not establish green CI on `develop`.

Dashboard/project-risk checks added for PMS-192 remain active in all modes:
member and Viewer reads, outsider denial, missing JWT, unknown projects,
persisted totals, matching predictions with AI available and HTTP 503 during
an AI outage.
