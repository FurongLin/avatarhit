from pathlib import Path
import datetime
import hashlib
import json
import shutil
import subprocess

work=Path(__file__).resolve().parent
root=work.parents[1]
record=root/'修改记录'/'2026-11-10_SplitLogsAutoDashboard'
record.mkdir(parents=True,exist_ok=True)
read=lambda name:json.loads((work/name).read_text(encoding='utf-8-sig'))
counts=read('migration-counts.json')
browser=read('browser_qa.json')
refresh=read('browser-refresh-verification.json')
exporter=read('ReportTests/report-exporter-tests.json')
assert counts['passed'] and browser['passed'] and refresh['passed']
assert counts['residual_root_data_csv']==[]
assert counts['commands_total']==27 and counts['unique_trial_keys']==27
assert counts['file_count_by_mode']=={'Debug':12,'Experiment':4}
assert (root/'Assets/Resources/StudyDashboardTemplate.txt.meta').exists()
assert (root/'Assets/script/StudyDashboardReport.cs.meta').exists()

for name in ['migration-plan.json','migration-verification.json','migration-counts.json','migration-operations.json',
             'cache-seed.json','browser_qa.json','browser-refresh-verification.json','build.log',
             'migrate_logs.py','migrate_logs.ps1','complete_migration.ps1','seed_timeline_cache.py',
             'browser_qa.mjs','browser_refresh.mjs','UserStudy.before.cs.txt','README_CN.before.txt','analysis_readme.before.txt']:
    shutil.copy2(work/name,record/name)
shutil.copy2(work/'ReportTests/report-exporter-tests.json',record/'report-exporter-tests.json')
shutil.copy2(root/'Assets/script/UserStudy.cs',record/'UserStudy.after.cs.txt')
shutil.copy2(root/'Assets/script/StudyDashboardReport.cs',record/'StudyDashboardReport.cs.txt')
shutil.copy2(root/'Assets/Resources/StudyDashboardTemplate.txt',record/'StudyDashboardTemplate.txt')
shutil.copy2(root/'ExperimentData/README_CN.txt',record/'README_CN.after.txt')
shutil.copy2(root/'ExperimentData/Analysis/使用说明.txt',record/'analysis_readme.after.txt')

patches=[]
for before,after in [(work/'UserStudy.before.cs.txt',root/'Assets/script/UserStudy.cs'),
                     (work/'README_CN.before.txt',root/'ExperimentData/README_CN.txt'),
                     (work/'analysis_readme.before.txt',root/'ExperimentData/Analysis/使用说明.txt'),
                     (root/'tmp/condition-dashboard-20261110/dashboard.template.html',root/'Assets/Resources/StudyDashboardTemplate.txt')]:
    result=subprocess.run(['git','diff','--no-index','--',str(before),str(after)],capture_output=True)
    assert result.returncode in (0,1)
    patches.append(result.stdout)
(record/'changes.patch').write_bytes(b'\n'.join(patches))

report={
    'completed_utc':datetime.datetime.now(datetime.timezone.utc).isoformat(),
    'migration':counts,
    'original_bytes_preserved':'Every original CSV SHA256 was reproduced from ordered partition blocks; see migration-verification.json.',
    'automatic_update':'Unity publishes the fixed HTML after saved completed/abandoned tasks and on exit. Browser reload reads the updated same file.',
    'build':'Assembly-CSharp: 0 warnings, 0 errors',
    'exporter_tests':exporter,
    'browser_checks':len(browser['checks']),
    'same_html_refresh':refresh,
    'independent_integration_review':'Mode switch, flush/publish order, shared header, close/destroy and isolated report errors reviewed; no issue found.',
    'visual_review':'Desktop report layout inspected; existing browser layout and narrow viewport checks passed.',
    'runtime_scope':'Compiled actual Unity project; tested production report exporter and browser reload. No new headset experiment was run.',
    'files':[]
}
for relative in ['Assets/script/UserStudy.cs','Assets/script/StudyDashboardReport.cs','Assets/script/StudyDashboardReport.cs.meta',
                 'Assets/Resources/StudyDashboardTemplate.txt','Assets/Resources/StudyDashboardTemplate.txt.meta',
                 'ExperimentData/Analysis/condition_dashboard.html','ExperimentData/header_translation.csv']:
    p=root/relative
    report['files'].append({'path':relative,'bytes':p.stat().st_size,'sha256':hashlib.sha256(p.read_bytes()).hexdigest()})
(work/'final-verification.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
shutil.copy2(work/'final-verification.json',record/'final-verification.json')

note='''Debug 与正式实验分目录，HTML 随已保存任务自动更新

用户要求
把 Debug 和正式实验数据分别放进不同文件夹；希望新实验后直接打开或刷新同一个 HTML 就能看到新数据。

已完成
1. ExperimentData/Debug 保存调试 CSV；ExperimentData/Experiment 保存正式实验 CSV。
2. 历史 6 会话的 12 个 CSV 已整理为 Debug 12 个、Experiment 4 个。共 27 条任务无重复、无遗漏，其中 Debug 11、Experiment 16。最近完整实验仍为 15 条，三个 condition 各 5 条；另一条是早期放弃任务。
3. 混合历史文件按原运行模式拆分。原 session_id、event_id、字段内容保留；用各分区按原顺序重组后，SHA256 与每个原文件完全一致。根目录只留一份 header_translation.csv。
4. UserStudy 切换模式时先关闭旧 writer，下一次打开写入对应子目录；每个模式保持 events/commands 两个英文 CSV，字段和计数不变。
5. 新增 StudyDashboardReport 与 Resources/StudyDashboardTemplate.txt。任务保存后自动更新固定的 ExperimentData/Analysis/condition_dashboard.html。每次只扫描很小的 commands CSV，并使用 Analysis/.cache 下按模式分开的精简事件缓存，不扫描巨大状态采样文件。
6. 数据内嵌在更新后的 HTML 中，离线打开即可；新任务结束保存后，打开同一个 HTML 或按 F5 可看到新记录。HTML 本身不扫描文件夹，手动复制 CSV 不会触发 Unity 自动更新。正在进行的任务尚无汇总行，结束后才纳入。
7. 报告采用原子替换，生成异常保留旧 HTML；报告异常不会中断原始 CSV 写入。统计以 commands CSV 为准，事件缓存只用于查看详情。

验证
Unity 工程 dotnet 编译：0 警告、0 错误。
报告导出器独立检查 25 项通过，包含追加任务、模式隔离、去重、引号/BOM/空值、原子写入和失败保留旧报告。
实际历史数据 HTML 浏览器检查 33 项通过。
专门验证固定同一 URL：临时数据新增一条任务并发布后，页面刷新由 1 条变为 2 条，纠正次数 0 变为 2；Debug 的 9 次纠正仍独立显示。未把测试数据放入 ExperimentData。
独立复核模式切换、退出、OnDestroy、刷盘与发布顺序通过。未重新进行头显实验。

过程记录
迁移时旧 commands CSV 被 Excel 占用，已告知用户；用户关闭后，最后一个旧副本已安全清理。
只更新日志与报告功能，没有修改无人机行为、场景布局或 VLM 设置。
'''
(record/'修改说明.txt').write_text(note,encoding='utf-8-sig')
(root/'SplitLogsAutoDashboard_2026-11-10.log').write_text('''SplitLogsAutoDashboard 2026-11-10
Result: completed
Debug: ExperimentData/Debug; 12 CSV files, 11 tasks
Experiment: ExperimentData/Experiment; 4 CSV files, 16 tasks
Latest complete formal session: 15 tasks; 5 per condition
Migration: ordered partition reconstruction hashes exactly match all original files
Shared header reference: ExperimentData/header_translation.csv
Fixed report: ExperimentData/Analysis/condition_dashboard.html
Update: Unity publishes after saved tasks; reload same HTML to view new saved data
Validation: Unity build 0 warnings/0 errors; exporter 25 checks; browser 33 checks; same-file refresh verified
Headset experiment: not rerun
Records: 修改记录/2026-11-10_SplitLogsAutoDashboard
''',encoding='utf-8-sig')
print(str(record))
print('Completed: mode folders, fixed automatically updated report, migration verification, browser refresh proof, logs and records.')
