from pathlib import Path
import re
import hashlib

folder = Path(__file__).resolve().parent
root = folder.parent.parent
sources = {
    'scene': root / 'Assets/script/SceneVision.cs',
    'showing': root / 'Assets/script/SceneVisionShowing.cs',
}
requests = {
    'scene': ['SourcePointInsideRegion', 'SourceSelectionInsideRegion', 'IsUnscopedConfirmation', 'TryPrepareRegionExecution', 'HasTransferAction'],
    'showing': ['TryRegionExecutionFallback'],
}
literal = re.compile(r'//[^\n]*|/\*[\s\S]*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'')
methods = []
manifest = []
for group, names in requests.items():
    source = sources[group].read_text(encoding='utf-8-sig')
    masked = literal.sub(lambda m: ' ' * len(m.group()), source)
    for name in names:
        signature = re.search(r'^    (?:static )?bool ' + name + r'\(', source, re.M)
        if signature is None:
            raise RuntimeError('Actual method not found: ' + name)
        start = source.index('{', signature.start())
        depth = 0
        for index in range(start, len(masked)):
            if masked[index] == '{': depth += 1
            elif masked[index] == '}':
                depth -= 1
                if depth == 0:
                    end = index + 1
                    break
        else:
            raise RuntimeError('Unbalanced method: ' + name)
        method = source[signature.start():end]
        methods.append(method)
        manifest.append(f'{name}: {sources[group].relative_to(root)} sha256={hashlib.sha256(method.encode()).hexdigest()}')

showing = sources['showing'].read_text(encoding='utf-8-sig')
scene = sources['scene'].read_text(encoding='utf-8-sig')
for name in ['YesReply', 'NoReply', 'ContinueReply']:
    declaration = re.search(r'    private static readonly Regex ' + name + r' = new Regex\([\s\S]*?RegexOptions.IgnoreCase\);', showing)
    if declaration is None: raise RuntimeError('Missing actual regex: ' + name)
    methods.insert(0, declaration.group())
    manifest.append(f'{name}: actual regex declaration sha256={hashlib.sha256(declaration.group().encode()).hexdigest()}')
declaration = re.search(r"    private static readonly char\[\] TerminalPunctuation = .*?;", scene)
if declaration is None: raise RuntimeError('Missing actual punctuation declaration')
methods.insert(0, declaration.group())

fallback = next(method for method in methods if 'bool TryRegionExecutionFallback(' in method)
assert not re.search(r'StudyTask|TaskFor|expectedTarget|meantToy', fallback)
(folder / 'RegressionMethods.cs').write_text('using System.Text.RegularExpressions;\n\npartial class Harness\n{\n' + '\n\n'.join(methods) + '\n}\n', encoding='utf-8')
(folder / 'regression_manifest.txt').write_text('\n'.join(manifest) + '\n', encoding='utf-8')
print('Extracted 6 actual production methods and 4 actual confirmation declarations; no method rewrites.')
