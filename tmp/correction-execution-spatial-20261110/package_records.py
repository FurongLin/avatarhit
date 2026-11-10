from pathlib import Path
import difflib
import hashlib
import json
import shutil

root = Path(__file__).resolve().parents[2]
work = root / 'tmp/correction-execution-spatial-20261110'
record = root / '\u4fee\u6539\u8bb0\u5f55/2026-11-10_CorrectionExecution_HeldToy'
record.mkdir(parents=True, exist_ok=True)
sha = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
changed = ['SceneVision', 'SceneVisionCorrections', 'SceneVisionGestures', 'SceneVisionShowing']
manifest = {'changed': {}, 'unchanged': {}, 'validation': {}}
for name in changed:
    before = work / (name + '.before.cs.txt')
    current = root / ('Assets/script/' + name + '.cs')
    shutil.copyfile(before, record / before.name)
    shutil.copyfile(current, record / (name + '.after.cs.txt'))
    patch = difflib.unified_diff(before.read_text(encoding='utf-8-sig').splitlines(True),
                                 current.read_text(encoding='utf-8-sig').splitlines(True),
                                 fromfile='before/' + name + '.cs', tofile='after/' + name + '.cs')
    (record / (name + '.patch')).write_text(''.join(patch), encoding='utf-8')
    manifest['changed'][name] = {'beforeSha256': sha(before), 'afterSha256': sha(current)}
for name in ['SceneVisionCapture', 'DroneMove']:
    current = root / ('Assets/script/' + name + '.cs')
    before = work / (name + '.before.cs.txt')
    assert sha(current) == sha(before), name + ' unexpectedly changed'
    manifest['unchanged'][name] = sha(current)
manifest['unchanged']['Assets/Scenes/1.unity'] = sha(root / 'Assets/Scenes/1.unity')
result = json.loads((work / 'regression-results.json').read_text(encoding='utf-8-sig'))
assert result['failed'] == 0 and result['passed'] == 56
assert result['assemblySha256'] == sha(root / 'Temp/bin/Debug/Assembly-CSharp.dll')
manifest['validation'] = {'build': 'passed; 0 warnings, 0 errors', 'regressionPassed': result['passed'],
                          'assemblySha256': result['assemblySha256'],
                          'limits': 'No headset, live VLM accuracy or Unity physics test in this change.'}
for name in ['regression-results.json', 'regression-run.log']:
    shutil.copyfile(work / name, record / name)
test_record = record / 'RegressionHarness'
test_record.mkdir(exist_ok=True)
for source in (work / 'RegressionHarness').iterdir():
    if source.is_file() and source.suffix in ['.cs', '.csproj']:
        shutil.copyfile(source, test_record / source.name)
(record / 'verification.json').write_text(json.dumps(manifest, indent=2, ensure_ascii=False), encoding='utf-8')
shutil.copyfile(record / 'CHANGELOG_CN.txt', root / 'VLM_CorrectionExecution_2026-11-10.log')
print(json.dumps({'record': str(record), 'regressions': result['passed'], 'archiveFiles': len(list(record.rglob('*')))}, ensure_ascii=True))
