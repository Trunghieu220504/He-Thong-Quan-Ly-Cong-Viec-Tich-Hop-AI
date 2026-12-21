# Closing acceptance gaps

Inventory `status` remains `unverified` or `missing`; never edit it to `passed`.
After implementing a real acceptance test and reviewing its scope with the
module owner, add an `acceptance` mapping to that inventory entry:

```json
{
  "acceptance": {
    "report": "feature-workflow.xml",
    "cases": ["FeatureWorkflow::rejects foreign project access"]
  }
}
```

This fragment is a schema example, not an actual completed requirement.
JUnit identifiers are exact `classname::name` pairs; JSON identifiers are
exact `case` values. TRX identifiers are exact `UnitTestResult.testName` values.
Reports must be produced under `artifacts/` by executable tests in the current
integration or PostgreSQL backend job. Do not check passing reports into source.
All cases in a mapped report must pass without skips. Missing reports, missing
mapped cases, duplicate identifiers and paths outside that directory fail closed.

The coverage job downloads only the current run's integration and PostgreSQL artifacts and
records report hashes and the checkout SHA in `coverage-results.json`.
Unmapped requirements still block release. Milestones, labels and comments
are mapped to actual PostgreSQL HTTP tests in `api-postgres.trx`. This report
is generated with `WORKFLOW_REQUIRE_POSTGRES=true`, which rejects missing
database configuration rather than falling back to SQLite. Every test in the
report must execute and pass. Other requirements remain unmapped until their
full browser/model/storage/recovery acceptance is implemented and reviewed.
Storage test doubles and fixed-risk predictions do not close real-storage or
approved-model requirements.

## Release evidence

`collect_evidence.py` assembles `release-evidence.json` only on develop after
all prerequisite jobs succeed. Configure `RELEASE_CANDIDATE_MANIFEST` and
`RELEASE_APPROVAL_FILE` as repository variables naming reviewed checkout files.
The approval JSON must contain explicit `prerequisites` and revision-bound
`triage` fields following `release_gate.py`; it cannot omit triage to claim
zero defects. The candidate must reference the downloaded approved model at
`artifacts/release/model.joblib` (relative to the candidate manifest).

The collector validates every report required by `release_gate.REPORTS`,
including deployed candidate/previous-product E2E, deployment security,
storage privacy and rollback rehearsal. Missing external evidence still
blocks assembly; no placeholder reports or simulated acceptance are generated.
These reports must be added by actual candidate/previous-artifact acceptance
steps to the integration artifact before release readiness can succeed.
The readiness workflow consumes `release-evidence-results` from that exact
trusted CI run. It still never deploys the application.

## Integration prerequisites (PR #93)

The integration job requires these repository **variables**:

- `PHUONG_MODEL_URL`: approved model artifact over HTTPS.
- `PHUONG_MODEL_VERSION`: the approved artifact version.
- `PHUONG_MODEL_SHA256`: its SHA256, exactly 64 hexadecimal characters.
- `PREVIOUS_MERGED_API_IMAGE`: an existing previous API image pinned by digest.

These repository **secrets** may override credentials for a disposable stack:

- `INTEGRATION_POSTGRES_PASSWORD`
- `INTEGRATION_JWT_SECRET` (at least 32 characters)
- `INTEGRATION_STORAGE_ACCESS_KEY`
- `INTEGRATION_STORAGE_SECRET_KEY`
- `INTEGRATION_SEED_PASSWORD` (at least 12 characters, at most 72 UTF-8 bytes)

Configure them under repository Settings / Secrets and variables / Actions.
When absent, CI generates and masks unique credentials for that invocation's
disposable stack only. Production credentials are never generated or changed.
Do not put secret values into source, issue comments or passing-report fixtures.
The preflight writes `integration-prerequisites.json` listing missing or invalid
names without values, and uploads it even when acceptance cannot start.
Do not turn off this failure or fabricate a previous image/model to unblock CI.

The approved model variables and previous image remain mandatory external
inputs. Fetching source code alone does not provide or approve those artifacts.

## Reproduce current PostgreSQL and browser regression

```powershell
pwsh -NoProfile -File tests/integration/run-postgres-regression.ps1 -BrowserE2E
python tests/ci/check_results.py artifacts/api-postgres.trx artifacts/browser-e2e.xml
```

The runner creates its own PostgreSQL/MailHog containers and random credentials,
uses real Kestrel HTTP endpoints, and restores environment variables on exit.
It removes only the containers it created. API reports go to `artifacts/api-postgres.trx`;
desktop/mobile Playwright results go to `artifacts/browser-e2e.xml`.
This is not supplied-model, production deployment or full rollback acceptance.

The four red checks in run `50650833274` were: RiskAI design-time model
inspection, missing integration prerequisites, unresolved acceptance inventory,
and the dependent required release gate. RiskAI now has a design-time factory
so model inspection does not require API JWT configuration or database access.
The remaining acceptance conditions require the actual artifacts/configuration
and the executable tests described above; a code fix alone cannot certify them.
