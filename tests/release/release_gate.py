"""Release checks, not a deployment command or a replacement for trusted CI provenance."""
import argparse
import hashlib
import json
import re
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'tests/ci'))
from check_results import check_report
from security_probe import origin

REPORTS = ('ai-supplied.xml', 'browser-e2e.xml', 'management-resilience.json',
           'api-roles.json', 'smoke-ai-available.json', 'smoke-ai-unavailable.json',
           'deployed-artifact-e2e.xml', 'previous-deployed-artifact-e2e.xml',
           'deployment-security.json', 'storage-privacy.json', 'rollback-rehearsal.json')
PREREQUISITES = {'PMS-236', 'PMS-237', 'PMS-215', 'PMS-225', 'PMS-227', 'PMS-234'}
IMAGE = re.compile(r'[^\s@]+@sha256:[a-f0-9]{64}')


def load_json(path):
    return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def validate_artifact(release, directory):
    if release.get('branch') != 'develop' or not re.fullmatch(r'[a-f0-9]{40}', release.get('commit', '')):
        raise ValueError('Release requires an exact develop commit, not a branch name or dirty worktree build')
    images = release.get('images', {})
    if set(images) != {'api', 'web', 'ai'} or not all(isinstance(v, str) and IMAGE.fullmatch(v) for v in images.values()):
        raise ValueError('API, web and AI images must be pinned by sha256 digest')
    model = release.get('model', {})
    if not model.get('version') or not re.fullmatch(r'[a-f0-9]{64}', model.get('sha256', '')) or not model.get('file'):
        raise ValueError('Exact owner-supplied model version, sha256 and file are required')
    artifact = (Path(directory) / model['file']).resolve()
    if not artifact.is_file():
        raise ValueError('Model artifact is missing or its sha256 differs from the approved model')
    with artifact.open('rb') as stream:
        if hashlib.file_digest(stream, 'sha256').hexdigest() != model['sha256']:
            raise ValueError('Model artifact is missing or its sha256 differs from the approved model')
    return artifact


def validate_release(release, directory, evidence, develop_sha, reports_directory, now=None, expected_deployment=None):
    validate_artifact(release, directory)
    if release['commit'] != develop_sha:
        raise ValueError('Candidate is not the exact develop commit verified by the trusted workflow')
    if evidence.get('commit') != develop_sha or evidence.get('branch') != 'develop':
        raise ValueError('CI evidence belongs to a different source revision')
    if evidence.get('images') != release['images'] or evidence.get('model') != {
        key: release['model'][key] for key in ('version', 'sha256')
    }:
        raise ValueError('CI evidence does not bind the tested image digests and model to this release')
    if evidence.get('ciConclusion') != 'success' or evidence.get('releaseGate') != 'success':
        raise ValueError('Trusted CI and required release gate must both succeed')
    deployment = release.get('deployment', {})
    if set(deployment) != {'webUrl', 'apiUrl', 'httpUrl'}:
        raise ValueError('Exact deployment origins must be recorded with the candidate')
    origin(deployment['webUrl'])
    origin(deployment['apiUrl'])
    origin(deployment['httpUrl'], 'http')
    if evidence.get('deployment') != deployment or (expected_deployment is not None and deployment != expected_deployment):
        raise ValueError('Deployment target differs from the target bound to the tested artifacts')
    prerequisites = evidence.get('prerequisites', {})
    if set(prerequisites) != PREREQUISITES or any(value != 'accepted' for value in prerequisites.values()):
        raise ValueError('All release prerequisites require actual accepted results')
    triage = evidence.get('triage', {})
    if triage.get('commit') != develop_sha or not triage.get('reviewer') or not isinstance(triage.get('issues'), list):
        raise ValueError('Explicit, revision-bound defect triage is required; absence is not zero defects')
    try:
        assessed = datetime.fromisoformat(triage['assessedAt'].replace('Z', '+00:00'))
        if assessed.tzinfo is None:
            raise ValueError('Defect triage must include a timezone')
        age = (now or datetime.now(timezone.utc)) - assessed
        if age < timedelta(0) or age > timedelta(hours=24):
            raise ValueError('Defect triage is stale or in the future')
    except (KeyError, TypeError) as error:
        raise ValueError('Defect triage timestamp is required') from error
    for issue in triage['issues']:
        if not isinstance(issue, dict) or not issue.get('id') or not issue.get('owner'):
            raise ValueError('Each defect requires an ID and a confirmed owner')
        if issue.get('state') not in ('open', 'closed') or issue.get('severity') not in ('blocker', 'critical', 'major', 'minor'):
            raise ValueError('Unknown defect state/severity cannot be accepted')
        if issue['state'] == 'open' and issue['severity'] in ('blocker', 'critical'):
            raise ValueError(f"Unresolved release-blocking defect: {issue['id']}")
    for name in REPORTS:
        report = Path(reports_directory) / name
        expected = evidence.get('reports', {}).get(name)
        if not isinstance(expected, str) or not re.fullmatch(r'[a-f0-9]{64}', expected) or not report.is_file():
            raise ValueError(f'Required hashed acceptance evidence is missing: {name}')
        if hashlib.sha256(report.read_bytes()).hexdigest() != expected:
            raise ValueError(f'Acceptance report differs from trusted CI evidence: {name}')
        check_report(report)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--candidate', required=True)
    parser.add_argument('--evidence', required=True)
    parser.add_argument('--develop-sha', required=True)
    parser.add_argument('--reports-directory', required=True)
    parser.add_argument('--web-url', required=True)
    parser.add_argument('--api-url', required=True)
    parser.add_argument('--http-url', required=True)
    parser.add_argument('--report', default='artifacts/release-preflight.json')
    options = parser.parse_args()
    failure = None
    try:
        validate_release(load_json(options.candidate), Path(options.candidate).resolve().parent,
                         load_json(options.evidence), options.develop_sha, options.reports_directory,
                         expected_deployment={'webUrl': options.web_url, 'apiUrl': options.api_url, 'httpUrl': options.http_url})
    except (OSError, ValueError, TypeError) as error:
        failure = str(error)
    report = Path(options.report)
    report.parent.mkdir(parents=True, exist_ok=True)
    report.write_text(json.dumps([{'case': 'release-evidence-preflight', 'owner': 'Integration @Xuanhoa1310',
                                  'status': 'failed' if failure else 'passed', 'reason': failure,
                                  'scope': 'Evidence validation only; not a deployment or production acceptance.'}], indent=2), encoding='utf-8')
    if failure:
        raise SystemExit(f'RELEASE BLOCKED: {failure}')
    print('PASS release evidence checks; deployment still requires the approved target and trusted workflow.')
