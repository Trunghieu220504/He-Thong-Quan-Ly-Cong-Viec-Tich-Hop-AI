"""Assemble release evidence only from complete, passing candidate-bound inputs."""
import argparse
import hashlib
import json
from pathlib import Path

from release_gate import REPORTS, validate_release


def collect(candidate, directory, approval, commit, branch, job_results, output):
    output = Path(output)
    # A failed rerun must not leave a previous successful evidence file behind.
    output.unlink(missing_ok=True)
    if branch != 'develop':
        raise ValueError('Release evidence can only be assembled on develop')
    if not job_results or any(job.get('result') != 'success' for job in job_results.values()):
        raise ValueError('All prerequisite CI jobs must succeed before evidence assembly')
    release = json.loads(Path(candidate).read_text(encoding='utf-8-sig'))
    review = json.loads(Path(approval).read_text(encoding='utf-8-sig'))
    evidence = {
        'branch': branch, 'commit': commit, 'images': release['images'],
        'deployment': release['deployment'],
        'model': {key: release['model'][key] for key in ('version', 'sha256')},
        'ciConclusion': 'success', 'releaseGate': 'success',
        'prerequisites': review.get('prerequisites'), 'triage': review.get('triage'),
        'reports': {name: hashlib.sha256((Path(directory) / name).read_bytes()).hexdigest()
                    for name in REPORTS},
    }
    validate_release(release, Path(candidate).resolve().parent, evidence, commit, directory)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(evidence, indent=2), encoding='utf-8')
    return evidence


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--candidate', required=True)
    parser.add_argument('--reports-directory', required=True)
    parser.add_argument('--approval', required=True)
    parser.add_argument('--commit', required=True)
    parser.add_argument('--branch', required=True)
    parser.add_argument('--job-results', required=True)
    parser.add_argument('--output', default='artifacts/release-evidence.json')
    args = parser.parse_args()
    collect(args.candidate, args.reports_directory, args.approval, args.commit, args.branch,
            json.loads(args.job_results), args.output)
