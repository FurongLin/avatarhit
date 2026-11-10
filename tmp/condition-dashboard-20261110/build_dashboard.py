"""Build the offline HTML from verified CSV analysis and the standalone template."""
from pathlib import Path
import datetime
import hashlib
import json

work = Path(__file__).resolve().parent
root = work.parents[1]
out = root / 'ExperimentData' / 'Analysis'
out.mkdir(parents=True, exist_ok=True)
data = json.loads((work / 'dashboard_data.json').read_text(encoding='utf-8'))
template = (work / 'dashboard.template.html').read_text(encoding='utf-8')
assert template.count('__DASHBOARD_DATA__') == 1
assert data['review']['default_total']['trials'] == 15
assert data['review']['counter_checks']['matches'] == data['review']['counter_checks']['total'] == 189
embedded = json.dumps(data, ensure_ascii=False, separators=(',', ':')).replace('<', '\\u003c').replace('>', '\\u003e').replace('&', '\\u0026')
html = template.replace('__DASHBOARD_DATA__', embedded)
target = out / 'condition_dashboard.html'
target.write_text(html, encoding='utf-8')
(out / '使用说明.txt').write_text('''实验 condition 交互图表

双击 condition_dashboard.html，在浏览器中打开。所有图表和数据均已内嵌，可离线使用。

默认显示 P01_20261110_164626_859 会话的 15 个正式实验任务，排除同一会话开头的 3 条调试记录。可切换会话、模式和 condition；点击任务查看事件明细。

目前真正的首次选错率、最终正确率无法计算：日志中的预期目标及正确性评分均为空。页面的“发生纠正的任务占比”是观测指标，不代表真正选错率；没有纠正也不能证明没有选错。

“接受纠正次数”来自 corrected 事件，不表示最终物体或盒子已经正确。“执行失败”来自 cannot_execute/task_failed，可以发生在最后完成的任务中。completed 只代表流程结束，不代表正确率 100%。

这是一份已有记录的交互快照，不会自动读取以后新生成的 CSV。筛选只改变显示，不修改原始实验数据。当前仅 P01 一个参与者，不据此推断统计显著性。

原始数据：本目录上一级的 *_commands.csv；模式区分、关键事件和计数核对来自对应 *_events.csv。原始文件均保留不变。
''', encoding='utf-8-sig')
manifest = {
    'built_utc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
    'output': str(target), 'bytes': target.stat().st_size,
    'sha256': hashlib.sha256(target.read_bytes()).hexdigest(),
    'source_sessions': [s['id'] for s in data['sessions']],
    'all_trials': len(data['trials']), 'default_trials': data['review']['default_total']['trials'],
    'event_counter_reconciliations': data['review']['counter_checks'],
    'source_snapshot': []
}
for session in data['sessions']:
    for field in ('command_file', 'event_file'):
        source = root / 'ExperimentData' / session[field]
        with source.open('rb') as stream:
            sha = hashlib.file_digest(stream, 'sha256').hexdigest()
        manifest['source_snapshot'].append({'name': source.name, 'bytes': source.stat().st_size, 'sha256': sha})
archive = json.loads((root / 'tmp/csv-header-only-20261110/cleanup-manifest.json').read_text(encoding='utf-8-sig'))
known = {Path(e['retainedFile']).name: e['retainedSha256'] for e in archive['entries']}
assert all(known[f['name']] == f['sha256'] for f in manifest['source_snapshot'])
manifest['source_files_unchanged'] = True
(work / 'build_manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')
print(str(target))
print(f"{len(data['trials'])} trials embedded; default 15; {target.stat().st_size} bytes; all 12 source CSV hashes unchanged.")
