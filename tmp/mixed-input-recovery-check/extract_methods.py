from pathlib import Path
import re
import hashlib

folder = Path(__file__).resolve().parent
root = folder.parent.parent
path = root / 'Assets/script/HandGestureInput.cs'
source = path.read_text(encoding='utf-8-sig')
literal = re.compile(r'//[^\n]*|/\*[\s\S]*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'')
masked = literal.sub(lambda m: ' ' * len(m.group()), source)
names = ['UpdateMultimodal', 'ResetMultimodalRequest', 'ConfigureMixedInputStartup', 'RecoverMixedInput', 'OnApplicationFocus', 'OnApplicationPause']
methods = []
manifest = []
for name in names:
    sig = re.search(r'^    void ' + name + r'\(', source, re.M)
    if sig is None:
        raise RuntimeError('Production method not found: ' + name)
    start = source.index('{', sig.start())
    depth = 0
    for i in range(start, len(masked)):
        if masked[i] == '{': depth += 1
        elif masked[i] == '}':
            depth -= 1
            if depth == 0:
                end = i + 1
                break
    else:
        raise RuntimeError('Unbalanced method: ' + name)
    method = source[sig.start():end]
    methods.append(method)
    manifest.append(f'{name}: {path.relative_to(root)} sha256={hashlib.sha256(method.encode()).hexdigest()}')
constants = re.findall(r'^    const (?:float|int) Multimodal[^;]+;', source, re.M)
(folder / 'ExtractedMethods.cs').write_text('partial class Harness\n{\n' + '\n'.join(constants) + '\n\n' + '\n\n'.join(methods) + '\n}\n', encoding='utf-8')
(folder / 'extraction_manifest.txt').write_text('\n'.join(manifest) + '\n', encoding='utf-8')
print(f'Extracted {len(methods)} actual production methods and {len(constants)} constant declarations.')
