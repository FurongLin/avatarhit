from pathlib import Path
import json, hashlib, shutil, datetime

base = Path(__file__).resolve().parent
root = base.parent.parent
records = root / '修改记录/2026-11-09_NaturalLayout'
unity = json.loads((base / 'report.json').read_text(encoding='utf-8-sig'))
mapped = json.loads((base / 'mapped-scene-verification.json').read_text(encoding='utf-8'))
solution_path = root / 'tmp/toy-user-clearance-20261109/solver-solution-local-natural-fast.json'
solution = json.loads(solution_path.read_text(encoding='utf-8'))
assert unity['toyCount'] == unity['atLeastTwoCandidates'] == 380
assert unity['footprintOverlaps'] == unity['toysInStandingClearance'] == 0
assert unity['minToyForwardDistance'] >= 0.8
assert mapped['unity_obb_sat_overlaps'] == 0
expected = {t['hierarchy']: t['position'] for t in solution['toys']}
for toy in unity['toys']:
    assert max(abs(toy['position'][axis] - expected[toy['hierarchy']][axis]) for axis in 'xyz') < 0.00002
summary = {
    'completed_utc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
    'scene': 'Assets/Scenes/1.unity',
    'scene_sha256': hashlib.sha256((root / 'Assets/Scenes/1.unity').read_bytes()).hexdigest(),
    'original_natural_positions_preserved': mapped['natural_original_positions_preserved'],
    'teddy_original_positions_preserved': solution['teddyUnchangedCount'],
    'unity_editor': {key: unity[key] for key in ('toyCount', 'atLeastTwoCandidates', 'atLeastThreeCandidates',
        'footprintOverlaps', 'minToyForwardDistance', 'toysInStandingClearance', 'halfAngleDegrees',
        'nearestToySameTypeFraction', 'nearestSameTypeSameColorFraction', 'meanOtherTypesInRegion', 'rigPosition')},
    'serialized_independent_checks': mapped,
    'editor_build': {'errors': 0, 'warnings': 0},
    'visual_review': 'Reloaded the scene in Unity, checked natural mixing and empty standing strip, and restored the expanded hierarchy.',
    'headset_runtime_test_performed': False
}
(records / 'verification.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
shutil.copy2(base / 'report.json', records / 'unity-report.json')
shutil.copy2(base / 'report.txt', records / 'unity-report.txt')
shutil.copy2(solution_path, base / 'chosen-solution.json')
result = f'''\n最终结果（Unity 已载入并现场复核）
场景已保存：Assets/Scenes/1.unity
SHA256：{summary['scene_sha256']}
历史自然位置保留 203/380；20/20 Teddy 全部保留；其余 177 件局部散放。
Unity 实测：380/380 件圈内至少两个同类（包含自身）；292/380 至少三个同类。
Unity 旋转占地 SAT 重叠 0；站位空区违规 0；最近完整占地前向距离 {unity['minToyForwardDistance']:.6f}m。
原 15 度半角保留；最近邻同类占比 {unity['nearestToySameTypeFraction']:.2%}，圈内平均其他类型 {unity['meanOtherTypesInRegion']:.2f} 种。
独立序列化检查：静态障碍与无人机通道违规均 0；用户/追踪层级、玩具 Y/旋转/缩放未改。
编辑器代码构建 0 错误、0 警告。已在 Unity 查看实际自然混排、站位空区，并恢复层级展开。
本轮未进行头显实际操作测试。
详细验证：修改记录/2026-11-09_NaturalLayout/verification.json
'''
for path in (root / 'NaturalLayout_2026-11-09.log', records / 'CHANGELOG_CN.txt'):
    with path.open('a', encoding='utf-8') as output:
        output.write(result)
print(json.dumps({key: summary[key] for key in ('scene', 'scene_sha256', 'original_natural_positions_preserved', 'teddy_original_positions_preserved')}, ensure_ascii=False))
print('Saved root log and new change-record folder; Unity positions match the chosen solution for all 380 toys.')
