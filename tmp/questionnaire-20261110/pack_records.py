import difflib
import hashlib
import json
from pathlib import Path
import shutil

root = Path(__file__).resolve().parents[2]
work = Path(__file__).resolve().parent
record = root / '修改记录/2026-11-10_Questionnaire'
validation = record / 'validation'
validation.mkdir(parents=True, exist_ok=True)
files = [root / 'Assets/script' / name for name in ('UserStudy.cs', 'VoiceManager.cs', 'StudyPanel.cs',
         'StudyQuestionnaireData.cs', 'StudyQuestionnairePanel.cs', 'StudyQuestionnaireWeb.cs')]
files += [root / 'Assets/Resources/StudyQuestionnaireWebTemplate.txt']
manifest = []
for source in files:
    before = work / 'before' / source.name
    after_text = source.read_text(encoding='utf-8-sig')
    before_text = before.read_text(encoding='utf-8-sig') if before.exists() else ''
    (record / (source.name + '.after.txt')).write_text(after_text, encoding='utf-8')
    if before.exists():
        shutil.copy2(before, record / (source.name + '.before.txt'))
    patch = ''.join(difflib.unified_diff(before_text.splitlines(True), after_text.splitlines(True),
                   fromfile='before/' + source.name, tofile='after/' + source.name))
    (record / (source.name + '.patch')).write_text(patch, encoding='utf-8')
    manifest.append({'path': source.relative_to(root).as_posix(), 'sha256': hashlib.sha256(source.read_bytes()).hexdigest()})
for name in ('data-regression-results.json', 'web-regression-results.json', 'compile-results.json', 'compiler-output.txt'):
    shutil.copy2(work / name, validation / name)
ui_dir = work / 'UnityUiValidation/Results'
ui_result = ui_dir / 'ui-validation.json'
if ui_result.exists():
    for source in ui_dir.iterdir():
        if source.suffix in ('.json', '.png'):
            shutil.copy2(source, validation / source.name)
    ui = json.loads(ui_result.read_text(encoding='utf-8-sig'))
else:
    ui = {'passed': False, 'status': 'not_run'}
summary = {
    'date': '2026-11-10', 'source_manifest': manifest,
    'data': json.loads((work / 'data-regression-results.json').read_text(encoding='utf-8-sig')),
    'web': json.loads((work / 'web-regression-results.json').read_text(encoding='utf-8-sig')),
    'compiler': json.loads((work / 'compile-results.json').read_text(encoding='utf-8-sig')),
    'unity_ui': ui,
    'not_run': ['Original main-scene Play Mode integration', 'XR Simulator', 'Quest or Link real headset',
                'Real microphone and hand tracking'],
    'original_editor': 'Basic health reachable; main-thread commands timed out. Existing Editor was not restarted.'
}
(record / 'verification.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps({'data_passed': summary['data']['passed'], 'web_passed': summary['web']['passed'],
                  'compile_exit_code': summary['compiler']['exitCode'], 'ui': ui.get('failed', ui.get('status')),
                  'source_files': len(manifest)}, ensure_ascii=False))
