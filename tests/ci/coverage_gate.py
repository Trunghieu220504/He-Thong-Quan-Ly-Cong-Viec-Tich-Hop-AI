"""Resolve reviewed acceptance mappings against reports from this CI invocation."""
import argparse
import hashlib
import json
import re
import xml.etree.ElementTree as ET
from pathlib import Path

from check_results import check_report, trx_cases


def report_path(directory, name):
    root = Path(directory).resolve()
    path = (root / name).resolve()
    if not path.is_relative_to(root) or path == root:
        raise ValueError('Acceptance reports must stay inside the report directory')
    return path


def passed_cases(path):
    check_report(path)
    if path.suffix == '.trx':
        return trx_cases(ET.parse(path).getroot())
    if path.suffix == '.json':
        return {case['case'] for case in json.loads(path.read_text(encoding='utf-8-sig'))}
    cases = [f"{case.get('classname', '')}::{case.get('name', '')}"
             for case in ET.parse(path).getroot().iter('testcase')]
    if len(set(cases)) != len(cases):
        raise ValueError('JUnit acceptance identifiers must be unique (classname::name)')
    return set(cases)


def evaluate(manifests, directory, commit):
    if not re.fullmatch(r'[a-f0-9]{40}', commit):
        raise ValueError('An exact source commit is required')
    requirements = []
    for manifest in manifests:
        entries = json.loads(Path(manifest).read_text(encoding='utf-8-sig'))
        if not isinstance(entries, list) or not entries:
            raise ValueError('Acceptance inventories must be nonempty lists')
        requirements.extend(entries)
    if not requirements:
        raise ValueError('At least one acceptance inventory is required')
    identifiers = [entry['id'] for entry in requirements]
    if len(set(identifiers)) != len(identifiers):
        raise ValueError('Duplicate acceptance IDs')
    results = []
    for requirement in requirements:
        if not all(requirement.get(key) for key in ('id', 'owner', 'reason')):
            raise ValueError('Each acceptance area requires an ID, owner and reason')
        if requirement.get('status') not in ('missing', 'unverified'):
            raise ValueError('Inventory status cannot declare acceptance passed')
        result = dict(case=requirement['id'], owner=requirement['owner'], commit=commit,
                      status='unverified', reason=requirement['reason'],
                      reproduce=requirement.get('reproduce', 'Implement and map executable acceptance tests'))
        mapping = requirement.get('acceptance')
        if mapping is not None:
            try:
                required = mapping['cases']
                if (not isinstance(required, list) or not required or
                        not all(isinstance(case, str) and case.strip() for case in required) or
                        len(set(required)) != len(required)):
                    raise ValueError('Acceptance mapping requires distinct, nonempty case identifiers')
                path = report_path(directory, mapping['report'])
                actual = passed_cases(path)
                if not set(required).issubset(actual):
                    raise ValueError('Mapped acceptance cases are absent from the passing report')
                result.update(status='passed', reason='Mapped executable cases passed in this CI invocation',
                              report=mapping['report'], cases=required,
                              sha256=hashlib.sha256(path.read_bytes()).hexdigest())
            except (OSError, ValueError, KeyError, TypeError, ET.ParseError) as error:
                result.update(status='failed', reason=str(error))
        results.append(result)
    return results


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--manifest', action='append', required=True)
    parser.add_argument('--reports-directory', default='artifacts')
    parser.add_argument('--commit', required=True)
    parser.add_argument('--report', default='artifacts/coverage-results.json')
    args = parser.parse_args()
    results = evaluate(args.manifest, args.reports_directory, args.commit)
    output = Path(args.report)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(results, indent=2), encoding='utf-8')
    gaps = [result for result in results if result['status'] != 'passed']
    for gap in gaps:
        print(f"::error title=Acceptance [{gap['owner']}]::{gap['case']}: {gap['reason']}")
    if gaps:
        raise SystemExit(f'{len(gaps)} acceptance areas remain unverified or failed')
    print(f'PASS: {len(results)} mapped acceptance areas at {args.commit}')
