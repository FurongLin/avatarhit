from pathlib import Path
import difflib
import hashlib
import json
import shutil

root = Path(__file__).resolve().parents[2]
work = Path(__file__).resolve().parent
record = root / '修改记录/2026-11-10_DroneOverhead'
record.mkdir(parents=True, exist_ok=True)
run = work / 'UnityFixture/tmp/drone-overhead-20261110/20261110_144222'
report = json.loads((run / 'report.json').read_text(encoding='utf-8-sig'))
assert report['result'] == 'passed'
assert report['sourceSceneUnchanged'] and report['originalSceneRestored']
scene = root / 'Assets/Scenes/1.unity'
assert scene.read_bytes() == (work / 'scene-before.unity').read_bytes()
assert hashlib.sha256(scene.read_bytes()).hexdigest() == report['sourceSceneSha256']
for name in ('report.json', 'motion.csv'):
    shutil.copy2(run / name, record / name)
shutil.copy2(work / 'unity-batch-2.log', record / 'unity-batch.log')
shutil.copy2(work / 'DroneMove.before.cs', record / 'DroneMove.before.cs.txt')
current = root / 'Assets/script/DroneMove.cs'
shutil.copy2(current, record / 'DroneMove.after.cs.txt')
diff = ''.join(difflib.unified_diff(
    (work / 'DroneMove.before.cs').read_text(encoding='utf-8-sig').splitlines(True),
    current.read_text(encoding='utf-8-sig').splitlines(True),
    fromfile='DroneMove.before.cs', tofile='Assets/script/DroneMove.cs'))
(record / 'DroneMove.patch').write_text(diff, encoding='utf-8')
meta = root / 'Assets/Editor/DroneOverheadVerification.cs.meta'
if not meta.exists():
    shutil.copy2(work / 'UnityFixture/Assets/Editor/DroneOverheadVerification.cs.meta', meta)

lines = [
    '无人机高位飞行与绳索抓放修复记录',
    '日期：2026-11-10（Europe/London，当前为 UTC）',
    '',
    '问题原因',
    '旧规划在最后一段把无人机本体降到目标附近，再执行绳索下放。原事件 1371/1372 报 Cap 时，实际正在归还 Teddy (2)，机身 Y 约 1.115 m，还没有进入下放状态。界面已显示下一只 Teddy (14)，容易误以为它抓取失败。',
    '从箱子上开始新任务时，向下射线还可能把箱底或玩具表面当成房间地板，造成巡航高度基准变化。',
    '',
    '修改内容',
    '1. 以场景固定 Floor/Ceiling 计算房间高度。当前地板 Y=0.03 m，工作悬停机身 Y=1.83 m，即地板上方 1.8 m。',
    '2. 抓取、放置和展示目标时，机身保持高位；抓放高度由绳索改变。天花板空间或绳长不足时明确报告原因。',
    '3. 飞行继续检查机身与收起后的爪/载物包络；放下物体时单独用被抓 Rigidbody 的现有复合碰撞体做垂直扫掠，并持续复查。',
    '4. 切换任务后先收绳再飞。规划使用收绳后的空爪位置，避免当前长绳造成路线误拒绝。',
    '5. 失败信息区分空中路线和绳索下放，并输出完整障碍层级路径，方便查到具体 Bottle/Cap。',
    '',
    '验证',
    '运行时代码 dotnet build：0 警告、0 错误。Editor 验证脚本独立编译：0 警告、0 错误。',
    'Unity 6000.3.8f1 隔离后台运行：三段真实物理搬运全部通过。使用原场景的玩具、网格、碰撞体和物理设置；飞行/抓取代码与当前项目一致。',
]
for p in report['phases']:
    labels = {'wrong_teddy_to_box_1': 'Teddy (2) → box 1',
              'return_wrong_teddy': 'Teddy (2) → 原地归还',
              'corrected_teddy_to_box_1': 'Teddy (14) → box 1'}
    lines.append(f"- {labels[p['name']]}：{p['result']}；最低飞行高度 {p['minFlightRootY']:.3f} m；抓放期间机身最大位移 {p['maxWinchWorkRootDrift']:.4f} m；最终水平偏差 {p['planarPlacementError'] * 100:.2f} cm。")
lines += [
    '三段均记录到绳索伸长完成抓取和放置，均输出 Task completed；归还原先失败位置后成功继续搬运 Teddy (14)。',
    '',
    '验证范围与边界',
    '测试直接调用 DroneMove 后端，未调用语音/VLM，也未进行头显端到端测试或本轮画面检查。夹具移除 XR/语音/VLM 集成，避免启动外部服务。',
    '夹具仅为复现把无人机初始姿态和归还前朝向设置为日志值；生产逻辑没有增加玩具朝向锁定或姿态恢复。',
    '首轮后台测试曾受 Unity Search 索引延迟回调异常影响，验证工具已改用 EditorApplication.update，并加入启动/运行超时；第二轮成功完成并退出。',
    '原 Assets/Scenes/1.unity 与修改前备份逐字节一致，SHA256：' + report['sourceSceneSha256'],
    '',
    '文件',
    '运行时代码：Assets/script/DroneMove.cs',
    '验证工具：Assets/Editor/DroneOverheadVerification.cs（菜单 Tools/Robots/Verify Overhead Transfer (Play Mode)）',
    '本目录保留：代码修改前后快照、补丁、report.json、motion.csv、Unity 后台日志。',
    '根目录日志：DroneOverhead_2026-11-10.log',
]
content = '\n'.join(lines) + '\n'
(record / 'CHANGELOG_CN.txt').write_text(content, encoding='utf-8-sig')
(root / 'DroneOverhead_2026-11-10.log').write_text(content, encoding='utf-8-sig')
print(json.dumps({'result': report['result'], 'phases': len(report['phases']),
                  'sourceSceneUnchanged': True, 'record': str(record)}, ensure_ascii=False))
