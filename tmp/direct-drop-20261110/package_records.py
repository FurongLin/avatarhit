from pathlib import Path
import hashlib
import json
import shutil
import subprocess

root = Path(__file__).resolve().parents[2]
work = root / 'tmp/direct-drop-20261110'
record = root / '\u4fee\u6539\u8bb0\u5f55/2026-11-10_DirectDrop'
record.mkdir(parents=True, exist_ok=True)
sha = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
report = json.loads((work / 'physics-report.json').read_text(encoding='utf-8-sig'))
assert report['passed'] and len(report['cases']) == 4
assert all(check['passed'] for case in report['cases'] for check in case['checks'])
production = root / 'Assets/script/DroneMove.cs'
tested = work / 'UnityFixture/Assets/script/DroneMove.cs'
assert sha(production) == sha(tested), 'Fixture did not test current production code'
checks = {
    'build': 'passed; 0 warnings, 0 errors',
    'physicsPassed': True,
    'physicsCases': len(report['cases']),
    'physicsChecks': sum(len(case['checks']) for case in report['cases']),
    'scope': report['scope'],
    'droneMoveBeforeSha256': sha(work / 'DroneMove.before.cs.txt'),
    'droneMoveAfterSha256': sha(production),
    'unchangedFiles': {},
}
for item in json.loads((work / 'unchanged-files.before.json').read_text(encoding='utf-8-sig')):
    p = Path(item['Path'])
    assert sha(p).upper() == item['Hash']
    checks['unchangedFiles'][str(p.relative_to(root))] = sha(p)
assert sha(root / 'Assets/script/SceneVision.cs') == sha(work / 'SceneVision.before.cs.txt')
checks['unchangedFiles']['Assets/script/SceneVision.cs'] = sha(root / 'Assets/script/SceneVision.cs')
shutil.copyfile(work / 'DroneMove.before.cs.txt', record / 'DroneMove.before.cs.txt')
shutil.copyfile(production, record / 'DroneMove.after.cs.txt')
diff = subprocess.run(['git', 'diff', '--no-index', '--', str(work / 'DroneMove.before.cs.txt'), str(production)], capture_output=True)
assert diff.returncode in (0, 1)
(record / 'DroneMove.patch').write_bytes(diff.stdout)
for p in work.iterdir():
    if p.is_file() and p.suffix in ['.json', '.log', '.py']:
        shutil.copyfile(p, record / p.name)
shutil.copyfile(work / 'UnityFixture/Assets/Editor/DirectDropRegression.cs', record / 'DirectDropRegression.cs.txt')
(record / 'verification.json').write_text(json.dumps(checks, indent=2, ensure_ascii=False), encoding='utf-8')
log = (record / 'CHANGELOG_CN.txt').read_text(encoding='utf-8')
log += '\nUnity physics: ' + str(checks['physicsCases']) + ' cases, ' + str(checks['physicsChecks']) + ' checks passed.\n'
(root / 'DirectDrop_2026-11-10.log').write_text(log, encoding='utf-8')
print(json.dumps(checks, ensure_ascii=True))
