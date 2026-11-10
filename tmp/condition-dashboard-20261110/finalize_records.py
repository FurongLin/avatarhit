from pathlib import Path
import datetime
import hashlib
import json
import shutil

work = Path(__file__).resolve().parent
root = work.parents[1]
review = json.loads((work / 'metrics_review.json').read_text(encoding='utf-8'))
build = json.loads((work / 'build_manifest.json').read_text(encoding='utf-8'))
qa = json.loads((work / 'browser_qa.json').read_text(encoding='utf-8'))
assert qa['passed'] and not qa['pageErrors']
target = Path(build['output'])
assert hashlib.sha256(target.read_bytes()).hexdigest() == build['sha256']
record = root / '修改记录' / '2026-11-10_ConditionDashboard'
record.mkdir(parents=True, exist_ok=True)
for name in ('metrics_review.json', 'build_manifest.json', 'browser_qa.json', 'extract_metrics.py', 'build_dashboard.py', 'dashboard.template.html', 'browser_qa.mjs'):
    shutil.copy2(work / name, record / name)
lines = ['实验 condition 交互图表', '', '新增文件：ExperimentData/Analysis/condition_dashboard.html、使用说明.txt。',
    '所有图表和记录内嵌，离线打开；筛选不修改原始 CSV。没有更改 Unity 脚本或场景。', '',
    '默认统计：最近一次完整实验 P01_20261110_164626_859 的 15 条正式任务，排除同会话 3 条调试任务。',
    '总共可查看 6 个 session、27 条任务；早期 session 的 1 条放弃正式任务不混入默认统计。', '', '默认结果：']
for condition, stats in review['default_by_condition'].items():
    n = stats['trials']
    lines.append(f"{condition}：{n} 个任务；发生纠正 {stats['trials_with_any_correction_event']}/{n}；记录接受纠正 {stats['corrections']} 次；执行失败任务 {stats['trials_with_failure']}/{n}；平均耗时 {stats['seconds_mean']:.2f} 秒。")
lines += ['', '统计口径：',
    '真实首次选错率和最终正确率缺少预期目标/评分标签，显示 N/A，不能把缺失当成零。',
    '发生纠正的任务：corrections + late_corrections + unclear_corrections > 0。该占比不是实际选错率。',
    'corrections：corrected 事件次数，不保证目标正确或纠正后的任务已经完成。',
    'failures：cannot_execute/task_failed 次数。失败事件可能出现在最终 completed 的任务中。',
    '过晚纠正可能也记录 corrected，不把各类事件计数之和称为独立尝试总数。',
    'first_correction_s：首次 task_started 后的等待时间；seconds：从 command_start 到任务记录结束的总时长。',
    'Post-hoc 包含事后确认等待；During 自动在完成时结束，耗时包括条件操作机制。',
    'mode 根据 experiment_start 等事件边界推定，不是 commands CSV 中原有字段。',
    '当前仅 P01 一个参与者，图表用于描述性观察。', '', '验证：',
    '27 条任务的 7 项计数逐项与 events 核对，189 项全部一致。',
    '12 份原始 CSV 的 SHA256 与上次整理后的记录一致。',
    '浏览器功能与布局验证结果见 browser_qa.json；截图保存在 tmp/condition-dashboard-20261110。',
    '完整 HTML 为快照，不会自动读取将来的新增日志。']
(record / '修改说明.txt').write_text('\n'.join(lines) + '\n', encoding='utf-8-sig')
log = '\n'.join([
    'ConditionDashboard 2026-11-10', 'Result: completed',
    'Output: ExperimentData/Analysis/condition_dashboard.html',
    f"Generated UTC: {datetime.datetime.now(datetime.timezone.utc).isoformat()}",
    'Sources: 6 sessions, 27 trials; all 12 source CSV files unchanged',
    'Default: latest complete session, 15 formal trials, 5 per condition',
    'True error rate: unavailable because intended-target / accuracy labels are blank',
    'Observed correction involvement: 20%, 40%, 80%; accepted correction events: 1, 4, 8',
    'Execution failure trial rate: 0%, 20%, 20%',
    'Verification: 189 event counter reconciliations passed; browser QA passed',
    'Records: 修改记录/2026-11-10_ConditionDashboard',
]) + '\n'
(root / 'ConditionDashboard_2026-11-10.log').write_text(log, encoding='utf-8-sig')
print(str(record))
