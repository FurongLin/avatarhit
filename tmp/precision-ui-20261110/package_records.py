from pathlib import Path
import difflib
import hashlib
import json
import shutil

root = Path(__file__).resolve().parents[2]
work = root / 'tmp/precision-ui-20261110'
record = root / '\u4fee\u6539\u8bb0\u5f55/2026-11-10_PrecisionAndRearWallUI'
record.mkdir(parents=True, exist_ok=True)
sha = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
manifest = {'files': {}, 'tests': {}, 'limits': 'No headset visual check or live VLM accuracy evaluation.'}
for name in ['SceneVision', 'SceneVisionCorrections', 'SceneVisionShowing', 'SceneVisionCapture', 'VisionDebugOverlay']:
    before = work / (name + '.before.cs.txt')
    after = root / ('Assets/script/' + name + '.cs')
    shutil.copyfile(before, record / before.name)
    shutil.copyfile(after, record / (name + '.after.cs.txt'))
    (record / (name + '.patch')).write_text(''.join(difflib.unified_diff(
        before.read_text(encoding='utf-8-sig').splitlines(True), after.read_text(encoding='utf-8-sig').splitlines(True),
        fromfile='before/' + name + '.cs', tofile='after/' + name + '.cs')), encoding='utf-8')
    manifest['files'][str(after.relative_to(root))] = {'before': sha(before), 'after': sha(after)}
before, after = work / '1.before.unity', root / 'Assets/Scenes/1.unity'
shutil.copyfile(before, record / '1.before.unity.txt')
shutil.copyfile(after, record / '1.after.unity.txt')
(record / '1.unity.patch').write_text(''.join(difflib.unified_diff(
    before.read_text(encoding='utf-8-sig').splitlines(True), after.read_text(encoding='utf-8-sig').splitlines(True),
    fromfile='before/1.unity', tofile='after/1.unity')), encoding='utf-8')
manifest['files']['Assets/Scenes/1.unity'] = {'before': sha(before), 'after': sha(after)}
assembly_sha = sha(root / 'Temp/bin/Debug/Assembly-CSharp.dll')
total = 0
for name in ['base-regression-results.json', 'color-history-results.json', 'spatial-regression-results.json', 'box-destination-check.json']:
    data = json.loads((work / name).read_text(encoding='utf-8-sig'))
    assert data['failed'] == 0, name
    assert data.get('assemblySha256') == assembly_sha, name + ': stale assembly'
    manifest['tests'][name] = {'passed': data['passed'], 'failed': data['failed']}
    total += data['passed']
assert total == 159
manifest['testTotal'] = total
manifest['assemblySha256'] = assembly_sha
manifest['build'] = 'passed; 0 warnings, 0 errors'
for p in work.iterdir():
    if p.is_file() and (p.suffix in ['.json', '.log', '.py'] or p.name in ['ColorTextureProbe.shader.txt', 'MaterialTextureProbe.cs.txt']):
        shutil.copyfile(p, record / p.name)
for folder in ['ColorHistoryChecks', 'SpatialRegression', 'BoxDestinationCheck']:
    target = record / folder
    target.mkdir(exist_ok=True)
    for p in (work / folder).iterdir():
        if p.is_file() and p.suffix in ['.cs', '.csproj']:
            shutil.copyfile(p, target / p.name)
target = record / 'BaseRegression'
target.mkdir(exist_ok=True)
for p in (root / 'tmp/correction-execution-spatial-20261110/RegressionHarness').iterdir():
    if p.is_file() and p.suffix in ['.cs', '.csproj']:
        shutil.copyfile(p, target / p.name)
(record / 'verification.json').write_text(json.dumps(manifest, indent=2, ensure_ascii=False), encoding='utf-8')
log = (record / 'CHANGELOG_CN.txt').read_text(encoding='utf-8')
log += '\n\u6700\u7ec8\u5b9a\u5411\u56de\u5f52\u7ed3\u679c\uff1a159/159 \u901a\u8fc7\u3002\n'
(root / 'VLM_PrecisionAndRearWallUI_2026-11-10.log').write_text(log, encoding='utf-8')
print(json.dumps({'record': str(record), 'passed': total, 'files': len(list(record.rglob('*')))}, ensure_ascii=True))
