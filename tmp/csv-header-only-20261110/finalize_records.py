from pathlib import Path
import csv
import datetime
import hashlib
import json
import re
import shutil
import subprocess

work = Path(__file__).resolve().parent
root = work.parent.parent
data = root / 'ExperimentData'
manifest_path = work / 'cleanup-manifest.json'
manifest = json.loads(manifest_path.read_text(encoding='utf-8-sig'))

def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()

assert manifest['count'] == 12
for entry in manifest['entries']:
    removed = Path(entry['removedFile'])
    retained = Path(entry['retainedFile'])
    assert removed.parent == data and retained.parent == data
    assert not removed.exists()
    assert retained.stat().st_size == entry['retainedBytes']
    assert digest(retained) == entry['retainedSha256']
manifest.update(completedUtc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                englishFilesUnchanged=True, removedBytes=sum(e['removedBytes'] for e in manifest['entries']))
manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')

source = (root / 'Assets/script/UserStudy.cs').read_text(encoding='utf-8-sig')
before = (work / 'UserStudy.before.cs.txt').read_text(encoding='utf-8-sig')
def header(text, name):
    value = re.search(r'string ' + name + r' = ([\s\S]*?);', text).group(1)
    return ''.join(re.findall(r'"([^"]*)"', value)).split(',')

expected = {'events': header(source, 'eventHeader'), 'commands': header(source, 'trialHeader')}
assert expected['events'] == header(before, 'eventHeader')
assert expected['commands'] == header(before, 'trialHeader')
translations = dict(re.findall(r'\["([^"]+)"\] = "([^"]+)"', source))
reference = data / 'header_translation.csv'
assert reference.read_bytes().startswith(b'\xef\xbb\xbf')
with reference.open(encoding='utf-8-sig', newline='') as stream:
    reader = csv.DictReader(stream)
    assert reader.fieldnames == ['file_type', 'column_index', 'english_title', 'chinese_title']
    rows = list(reader)
assert len(rows) == 100
for file_type, fields in expected.items():
    group = [row for row in rows if row['file_type'] == file_type]
    assert len(group) == len(fields)
    for index, (row, field) in enumerate(zip(group, fields), 1):
        assert row == dict(file_type=file_type, column_index=str(index), english_title=field, chinese_title=translations[field])
assert not list(data.glob('*_中文注释.csv'))
assert len(list(data.glob('*_events.csv'))) == 6
assert len(list(data.glob('*_commands.csv'))) == 6
assert len(list(data.glob('*.csv'))) == 13
assert all(token not in source for token in ['eventsChinese', 'trialsChinese', 'TranslateCsvHeader'])

report = {
    'checkedUtc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
    'eventsColumns': 68, 'commandsColumns': 32, 'referenceRows': 100,
    'referenceContainsOnlyFieldDefinitions': True, 'referenceUtf8Bom': True,
    'englishHeadersUnchanged': True, 'englishDataFilesRetained': 12,
    'englishDataSha256Unchanged': True, 'chineseDataDuplicatesRemoved': 12,
    'bytesRemoved': manifest['removedBytes'],
    'build': 'dotnet build Assembly-CSharp.csproj --no-restore -p:BuildProjectReferences=false -v:minimal: 0 warnings, 0 errors',
    'generation': 'Invoked compiled production WriteCsvHeaderReference via reflection; checked existing English CSV headers.',
    'review': 'Independent review: English Log and WriteTrial bodies unchanged except removal of Chinese duplicate writes.',
    'runtimeScope': 'No new headset experiment or Unity Play session was run.',
    'sourceSha256': digest(root / 'Assets/script/UserStudy.cs'),
    'referenceSha256': digest(reference)
}
(work / 'verification.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')

record = root / '修改记录' / '2026-11-10_CsvHeaderOnly'
record.mkdir(parents=True, exist_ok=True)
for name in ['UserStudy.before.cs.txt', 'README_CN.before.txt', 'cleanup-manifest.json', 'verification.json', 'build.log']:
    shutil.copy2(work / name, record / name)
shutil.copy2(root / 'Assets/script/UserStudy.cs', record / 'UserStudy.after.cs.txt')
shutil.copy2(data / 'README_CN.txt', record / 'README_CN.after.txt')
patches = []
for old, new in [(work / 'UserStudy.before.cs.txt', root / 'Assets/script/UserStudy.cs'),
                 (work / 'README_CN.before.txt', data / 'README_CN.txt')]:
    result = subprocess.run(['git', 'diff', '--no-index', '--', str(old), str(new)], capture_output=True)
    assert result.returncode in (0, 1)
    patches.append(result.stdout)
(record / 'changes.patch').write_bytes(b'\n'.join(patches))
note = '''实验 CSV 表头对照调整

按本次要求：去掉含重复数据的中文 CSV，只留一份 title 中英文对照表，不在对照表保存实验数据。

修改结果
1. Assets/script/UserStudy.cs 不再创建或写入中文数据副本。
2. 每次会话仍保存 *_events.csv 与 *_commands.csv 两份英文原始数据。
3. ExperimentData/header_translation.csv 为所有会话共用的固定文件。只含文件类型、列序号、英文表头、中文含义；共 100 行字段说明（events 68 行，commands 32 行）。内容不变时不重写，表头变化时刷新。
4. 已删除 6 次会话的 12 份中文副本。删除前逐份校验去除首行后的数据 SHA256 与对应英文文件一致；删除后校验英文文件 SHA256 未变。没有另存重复数据备份。
5. ExperimentData/README_CN.txt 已更新。目录现有 12 份英文实验数据与 1 份表头对照 CSV。

验证
dotnet 编译：0 个警告、0 个错误。
调用编译后的实际导出方法生成对照表，验证 UTF-8 BOM、100 个字段、列序号及翻译；没有参与者数据行。
独立代码复核：英文数据列和行内容、采样逻辑不变。
本次未新开 Unity Play 或头显实验。

过程说明
清理脚本在完成删除和数据校验后，统计总字节数时发生 PowerShell OrderedDictionary 属性访问错误。已修正统计方式，并通过最终校验脚本重新确认所有删除结果及英文文件 SHA256，补齐记录。

仅改实验日志导出及说明文件；上一次“直接投放、不闪回”的 DroneMove.cs 保持不变。
'''
(record / '修改说明.txt').write_text(note, encoding='utf-8-sig')
log = f'''CsvHeaderOnly 2026-11-10
Result: completed
Changed: Assets/script/UserStudy.cs; ExperimentData/README_CN.txt
Created: ExperimentData/header_translation.csv (100 field definitions, no experiment data)
Removed: 12 verified Chinese data duplicates; {manifest['removedBytes']} bytes
Retained: 12 English CSV data files, SHA256 unchanged
Build: 0 warnings, 0 errors
Verification: tmp/csv-header-only-20261110/verification.json
Records: 修改记录/2026-11-10_CsvHeaderOnly
Note: cleanup summary calculation fixed; final verification and manifest completed.
'''
(root / 'CsvHeaderOnly_2026-11-10.log').write_text(log, encoding='utf-8-sig')
print(json.dumps(report, ensure_ascii=False, indent=2))
print('Records: ' + str(record))
