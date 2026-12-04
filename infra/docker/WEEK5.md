# Week 5 Docker stack

From the repository root, copy `infra/docker/.env.example` to `infra/docker/.env` and replace both passwords with private values. Do not commit `.env`.

```powershell
docker compose -p pmai-smoke -f infra/docker/docker-compose.yml -f infra/docker/docker-compose.smoke.yml up -d --build --wait
docker compose -p pmai-smoke -f infra/docker/docker-compose.yml -f infra/docker/docker-compose.smoke.yml ps
pwsh tests/smoke/smoke-test.ps1 -Mode Week5
```

Web: http://localhost:3000; API readiness: http://localhost:5000/health/ready; MailHog: http://localhost:8025. The API applies migrations when `Database__MigrateOnStartup=true`. `VITE_API_URL` is embedded into the web build and must be reachable from the browser.

Use the same project name on every Compose command. This keeps the database volume separate from unrelated Compose projects. Published ports must be free. Changing POSTGRES_PASSWORD does not change a password already stored in an existing volume; do not delete an existing volume to fix authentication errors.

The API image checks HTTP /health/ready, including database connectivity. The web image checks nginx HTTP and MailHog checks its HTTP UI. The API runs as the built-in non-root app user.

The smoke script and push/PR CI default to Week5 and fail if the contracted endpoints are missing. Baseline covers Identity, Projects, Tasks, Sprints, RiskAI and Dashboard. Week5 additionally asserts estimated hours, edits, notifications and unread counts, ownership checks, and Done progress. Week6 includes Week5 plus task deletion, stale-version conflicts (409), TaskDueSoon delivery, and sprint task detachment. All modes verify UTC normalization and negative authorization cases.

Notifications are polled for up to 30 seconds. TaskDueSoon allows 360 seconds by default for the normal five-minute scanner and ten-second outbox polling. The optional smoke Compose override reduces these intervals to two seconds and one second respectively for disposable test stacks; CI uses it with `-DueSoonTimeoutSeconds 45`. See [smoke acceptance](../../tests/smoke/README.md) for prerequisites and commands.

To check the AI outage path, stop only this project's ai-service, run the script with -AiState Unavailable, then start ai-service again. Each run creates unique users and a project; use a disposable database.

CI builds all images, waits for the stack, verifies HTTP and the API user, runs Week5 with AI on and off, uploads container logs and both smoke transcripts, and removes only its own disposable stack. Notifications migration validation is required alongside the other DbContexts. `workflow_dispatch` can select Baseline, Week5 or Week6; missing Week6 dependencies cause failure, never a skip or fallback. Attach the successful Actions run and its `docker-smoke-logs` artifact to the PR for acceptance.
