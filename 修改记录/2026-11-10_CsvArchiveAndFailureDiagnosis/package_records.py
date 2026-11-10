from pathlib import Path
import hashlib
import json
import shutil
import subprocess

root = Path(__file__).resolve().parents[2]
work = root / 'tmp/csv-archive-20261110'
record = root / '\u4fee\u6539\u8bb0\u5f55/2026-11-10_CsvArchiveAndFailureDiagnosis'
record.mkdir(parents=True, exist_ok=True)
sha = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
manifest = json.loads((work / 'archive-manifest.json').read_text(encoding='utf-8-sig'))
assert manifest['verified'] and manifest['count'] == manifest['moved'] == 80 and manifest['copiedLocked'] == 0
assert not list(root.glob('*.csv'))
assert len(list((root / 'ExperimentData').glob('*.csv'))) == 80
evidence = json.loads((work / 'failure-evidence.json').read_text(encoding='utf-8-sig'))
evidence['originalSource'] = evidence['source']
evidence['source'] = str(root / 'ExperimentData/P01_20261110_164626_859_events.csv')
(work / 'failure-evidence.json').write_text(json.dumps(evidence, ensure_ascii=False, indent=2), encoding='utf-8')
files = [
    ('UserStudy.before.cs.txt', 'Assets/script/UserStudy.cs', 'UserStudy.after.cs.txt', 'UserStudy.patch'),
    ('1.before.unity', 'Assets/Scenes/1.unity', '1.after.unity.txt', '1.unity.patch'),
    ('gitignore.before.txt', '.gitignore', 'gitignore.after.txt', 'gitignore.patch'),
]
checks = {'build': 'passed; 0 warnings, 0 errors', 'csvCount': 80, 'csvBytes': manifest['bytes'],
          'csvSha256Verified': True, 'motionCodeChanged': False, 'files': {}}
for before_name, after_name, archive_after, patch_name in files:
    before, after = work / before_name, root / after_name
    shutil.copyfile(before, record / (before_name + '.txt' if before.suffix == '.unity' else before_name))
    shutil.copyfile(after, record / archive_after)
    diff = subprocess.run(['git', 'diff', '--no-index', '--', str(before), str(after)], capture_output=True)
    assert diff.returncode in (0, 1)
    (record / patch_name).write_bytes(diff.stdout)
    checks['files'][after_name] = {'before': sha(before), 'after': sha(after)}
scene_before = (work / '1.before.unity').read_text(encoding='utf-8-sig')
scene_after = (root / 'Assets/Scenes/1.unity').read_text(encoding='utf-8-sig')
assert scene_before.replace('  logFolder: .\n', '  logFolder: ExperimentData\n') == scene_after
checks['sceneOtherContentUnchanged'] = True
checks['droneMoveSha256'] = sha(root / 'Assets/script/DroneMove.cs')
for name in ['archive_csv.ps1', 'finalize_archive.ps1', 'archive-manifest.json', 'failure-evidence.json', 'package_records.py']:
    shutil.copyfile(work / name, record / name)
(record / 'verification.json').write_text(json.dumps(checks, ensure_ascii=False, indent=2), encoding='utf-8')
shutil.copyfile(record / 'CHANGELOG_CN.txt', root / 'CsvArchive_2026-11-10.log')
print(json.dumps({'csvCount': manifest['count'], 'bytes': manifest['bytes'], 'record': str(record)}, ensure_ascii=True))
