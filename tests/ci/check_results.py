"""Fail closed on absent, empty, failed or skipped JUnit acceptance results."""
import sys
import json
import xml.etree.ElementTree as ET
from pathlib import Path

REQUIRED_JSON_CASES = {
    'management-resilience.json': {f'{service}-{phase}' for service in ('ai-service', 'mailhog')
                                   for phase in ('management-during-outage', 'recovered')} | {'api-hosted-worker-restart'},
    'deployment-security.json': {'https-liveness', 'https-readiness', 'https-web-csp-hsts', 'http-to-https',
                                 'cors-allowed-origin', 'cors-denied-origin'},
    'rollback-rehearsal.json': {'pre-upgrade-backup', 'upgraded-data-preserved', 'candidate-restart',
                               'previous-app-model-compatible-with-upgraded-db', 'latest-backup-restored-to-new-db'},
    'storage-privacy.json': {'authenticated-object-write-read', 'anonymous-object-access-denied'},
}

TRX_NAMESPACE = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}


def trx_cases(root):
    if root.tag != '{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}TestRun':
        raise ValueError('Unrecognized TRX report')
    summary = root.find('t:ResultSummary', TRX_NAMESPACE)
    counters = root.find('t:ResultSummary/t:Counters', TRX_NAMESPACE)
    cases = root.findall('t:Results/t:UnitTestResult', TRX_NAMESPACE)
    if summary is None or summary.get('outcome') != 'Completed' or counters is None or not cases:
        raise ValueError('TRX run did not complete with executed test cases')
    if any(case.get('outcome') != 'Passed' or not case.get('testName') for case in cases):
        raise ValueError('TRX contains failed, skipped or unexecuted cases')
    if any(int(counters.get(key, '-1')) != len(cases) for key in ('total', 'executed', 'passed')):
        raise ValueError('TRX execution counters do not match the passing cases')
    for key, value in counters.attrib.items():
        if key not in ('total', 'executed', 'passed') and int(value) != 0:
            raise ValueError(f'TRX contains non-passing counter: {key}')
    names = [case.get('testName') for case in cases]
    if len(set(names)) != len(names):
        raise ValueError('TRX acceptance names must be unique')
    return set(names)


def check_report(path):
    path = Path(path)
    if not path.is_file():
        raise ValueError(f"Required report is missing: {path}")
    if path.suffix == '.json':
        results = json.loads(path.read_text(encoding='utf-8-sig'))
        if not isinstance(results, list) or not results:
            raise ValueError(f"Required report has no test cases: {path}")
        identifiers = []
        for result in results:
            if not isinstance(result, dict) or not result.get('case') or not result.get('owner'):
                raise ValueError(f"Required report has an invalid case or missing owner: {path}")
            if result.get('status') != 'passed':
                raise ValueError(f"Required case did not pass: {result['case']} [{result['owner']}]")
            identifiers.append(result['case'])
        if len(set(identifiers)) != len(identifiers):
            raise ValueError(f"Required report contains duplicate cases: {path}")
        expected = REQUIRED_JSON_CASES.get(path.name, set())
        if not expected.issubset(identifiers):
            raise ValueError(f"Required acceptance cases are absent: {path}")
        return len(results)
    root = ET.parse(path).getroot()
    if path.suffix == '.trx':
        return len(trx_cases(root))
    cases = list(root.iter("testcase"))
    if not cases:
        raise ValueError(f"Required report has no test cases: {path}")
    for suite in root.iter():
        if suite.tag in ("testsuites", "testsuite"):
            for field in ("failures", "errors", "skipped", "disabled"):
                if int(suite.attrib.get(field, 0)) > 0:
                    raise ValueError(f"Required report contains {field}: {path}")
    for case in cases:
        if any(case.find(tag) is not None for tag in ("failure", "error", "skipped")):
            raise ValueError(f"Required case did not pass: {case.attrib.get('name', '<unnamed>')}")
    return len(cases)


if __name__ == "__main__":
    if len(sys.argv) < 2:
        raise SystemExit("At least one required JUnit report is mandatory")
    try:
        for report in sys.argv[1:]:
            print(f"PASS {report}: {check_report(report)} non-skipped test cases")
    except (OSError, ValueError, ET.ParseError) as error:
        raise SystemExit(str(error)) from error
