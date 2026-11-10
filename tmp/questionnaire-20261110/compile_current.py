import json
from pathlib import Path
import subprocess

root = Path(__file__).resolve().parents[2]
work = Path(__file__).resolve().parent
rsp = root / 'Library/Bee/artifacts/1900b0aE.dag/Assembly-CSharp.rsp'
lines = rsp.read_text(encoding='utf-8-sig').splitlines()
lines = [line for line in lines if not line.startswith(('-out:', '-refout:'))]
for path in sorted((root / 'Assets/script').glob('*.cs')):
    rel = path.relative_to(root).as_posix()
    if not any(line.strip('"').replace('\\', '/') == rel for line in lines):
        lines.append('"' + rel + '"')
lines += ['-out:"' + (work / 'Assembly-CSharp.dll').as_posix() + '"',
          '-refout:"' + (work / 'Assembly-CSharp.ref.dll').as_posix() + '"']
out = work / 'Assembly-CSharp.rsp'
out.write_text('\n'.join(lines), encoding='utf-8')
editor = Path('C:/Program Files/Unity/Hub/Editor/6000.3.8f1/Editor/Data')
result = subprocess.run([str(editor / 'NetCoreRuntime/dotnet.exe'), str(editor / 'DotNetSdkRoslyn/csc.dll'), '@' + str(out)],
                        cwd=root, capture_output=True, text=True, encoding='utf-8', errors='replace')
(work / 'compiler-output.txt').write_text(result.stdout + result.stderr, encoding='utf-8')
summary = {'unityVersion': '6000.3.8f1', 'compiler': 'Unity bundled Roslyn with current project Bee response file',
           'exitCode': result.returncode, 'errors': [s for s in result.stdout.splitlines() if 'error ' in s],
           'editorImportVerified': False}
(work / 'compile-results.json').write_text(json.dumps(summary, indent=2), encoding='utf-8')
print(json.dumps(summary, indent=2))
