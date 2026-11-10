from pathlib import Path
import re, json, hashlib, math

root = Path(__file__).resolve().parents[2]
work = Path(__file__).resolve().parent
before = (work / '1.before.unity').read_text(encoding='utf-8-sig')
after = (root / 'Assets/Scenes/1.unity').read_text(encoding='utf-8-sig')
pattern = r'^--- !u!4 &851375024\n.*?(?=^--- !u!|\Z)'
old = re.search(pattern, before, re.M | re.S).group(0)
new = re.search(pattern, after, re.M | re.S).group(0)
assert before.replace(old, '<UI_ANCHOR>') == after.replace(new, '<UI_ANCHOR>'), 'Scene changed outside UI anchor'
assert 'm_LocalPosition: {x: 0, y: 3.25, z: -5.88}' in new
assert 'm_LocalRotation: {x: 0, y: 1, z: 0, w: 0}' in new
assert 'm_LocalScale: {x: 3.2, y: 3.2, z: 3.2}' in new
height = 550 * .001 * 3.2
width = 440 * .001 * 3.2
eye = (.012324, 2.625368, -4.295214)
center = (0, 3.25 - height / 2, -5.88)
old_center = (-4.38, 2.9 - 550 * .001 * 4.5 / 2, -1.86)
distance = lambda a, b: math.sqrt(sum((x - y) ** 2 for x, y in zip(a, b)))
clearance = center[2] - (-6.0)
assert clearance >= .1
assert center[2] < -4.284
assert 3.25 < 3.43
front_to_user_dot = eye[2] - center[2]  # Yaw 180 gives readable local -Z the world +Z direction.
assert front_to_user_dot > 0
report = {
    'changedSceneTransform': 851375024,
    'allOtherSceneBytesEqualAfterNewlineNormalization': True,
    'anchorWorldPosition': [0, 3.25, -5.88],
    'anchorYawDegrees': 180,
    'anchorScale': 3.2,
    'canvasReadableFrontWorld': [0, 0, 1],
    'wallInteriorZ': -6.0,
    'wallClearanceMeters': round(clearance, 3),
    'panelWidthMeters': round(width, 3),
    'panelHeightMeters': round(height, 3),
    'panelCenter': center,
    'panelBottomY': round(3.25 - height, 3),
    'userStartPosition': [0, 1.515, -4.284],
    'observedEyePosition': eye,
    'oldEyeToPanelCenterMeters': round(distance(eye, old_center), 3),
    'newEyeToPanelCenterMeters': round(distance(eye, center), 3),
    'frontToEyeDotPositive': front_to_user_dot > 0,
    'sceneSha256': hashlib.sha256((root / 'Assets/Scenes/1.unity').read_bytes()).hexdigest(),
    'validationLimit': 'Source geometry verification only; no GUI/headset rendering was inspected.'
}
(work / 'ui-verification.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
print(json.dumps(report, indent=2))
