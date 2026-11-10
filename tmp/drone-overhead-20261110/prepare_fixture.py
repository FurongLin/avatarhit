from pathlib import Path
import json, shutil

root = Path(__file__).resolve().parents[2]
fixture = Path(__file__).resolve().parent / 'UnityFixture'
for sub in ('Assets/script', 'Assets/Editor', 'Assets/Scenes', 'Packages', 'ProjectSettings'):
    (fixture / sub).mkdir(parents=True, exist_ok=True)
for folder in ('KidsRoom', 'material', 'GeneratedRobotMaterials'):
    shutil.copytree(root / 'Assets' / folder, fixture / 'Assets' / folder, dirs_exist_ok=True)
    meta = root / 'Assets' / (folder + '.meta')
    if meta.exists(): shutil.copy2(meta, fixture / 'Assets' / meta.name)
files = ['Assets/Scenes/1.unity', 'Assets/Editor/DroneOverheadVerification.cs']
files += ['Assets/script/' + name + '.cs' for name in ('DroneMove','ClawDrone','RobotTaskRunner','RobotGraspGeometry','DroneDialogUI')]
for rel in files:
    shutil.copy2(root / rel, fixture / rel)
    if (root / (rel + '.meta')).exists(): shutil.copy2(root / (rel + '.meta'), fixture / (rel + '.meta'))
for name in ('ProjectVersion.txt','DynamicsManager.asset','TimeManager.asset','TagManager.asset'):
    shutil.copy2(root / 'ProjectSettings' / name, fixture / 'ProjectSettings' / name)
manifest = {'dependencies': {
    'com.unity.inputsystem': '1.18.0', 'com.unity.ugui': '2.0.0',
    'com.unity.modules.physics': '1.0.0', 'com.unity.modules.ui': '1.0.0',
    'com.unity.modules.imgui': '1.0.0', 'com.unity.modules.jsonserialize': '1.0.0',
    'com.unity.modules.uielements': '1.0.0', 'com.unity.modules.animation': '1.0.0',
    'com.unity.modules.audio': '1.0.0'}}
(fixture / 'Packages/manifest.json').write_text(json.dumps(manifest, indent=2), encoding='utf-8')
# These two unused integration surfaces let the unchanged drone scripts compile without
# starting microphone or headset SDKs. Flight, winch, colliders and meshes are the real project code/data.
(fixture / 'Assets/script/VerificationIntegrationStubs.cs').write_text(
    'public static class VoiceManager { public static bool KeyboardCaptured => false; }\n'
    'public sealed class OVRCameraRig : UnityEngine.MonoBehaviour { }\n', encoding='utf-8')
print(fixture)
