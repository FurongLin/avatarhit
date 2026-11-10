from pathlib import Path
import re
import hashlib

folder = Path(__file__).resolve().parent
root = folder.parent.parent
sources = {
    'corrections': root / 'Assets/script/SceneVisionCorrections.cs',
    'model': root / 'Assets/script/SceneVisionModel.cs',
}
requests = {
    'corrections': ['TryResolveCorrectionToy', 'ToyKindConflicts', 'CorrectionToySchema', 'BoxNumberIsSourceLocation', 'TryExplicitCorrectionDestination'],
    'model': ['TryReadPoint', 'PointSchema', 'NumberArray'],
}
literal = re.compile(r'//[^\n]*|/\*[\s\S]*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'')
methods = []
manifest = []
for group, names in requests.items():
    source = sources[group].read_text(encoding='utf-8-sig')
    masked = literal.sub(lambda m: ' ' * len(m.group()), source)
    for name in names:
        signature = re.search(r'^    (?:static )?(?:bool|JObject) ' + name + r'\(', source, re.M)
        if signature is None:
            raise RuntimeError('Actual method not found: ' + name)
        start = source.index('{', signature.start())
        depth = 0
        end = None
        for index in range(start, len(masked)):
            if masked[index] == '{':
                depth += 1
            elif masked[index] == '}':
                depth -= 1
                if depth == 0:
                    end = index + 1
                    break
        if end is None:
            raise RuntimeError('Unbalanced actual method: ' + name)
        method = source[signature.start():end]
        methods.append(method)
        manifest.append(f'{name}: {sources[group].relative_to(root)} sha256={hashlib.sha256(method.encode()).hexdigest()}')

corrections = sources['corrections'].read_text(encoding='utf-8-sig')
guard = re.search(r'found = (answer != null && answer.Value<bool\?>\("found"\) == true && TryReadPoint\(answer, out x, out y\));', corrections)
if guard is None:
    raise RuntimeError('Actual caller found guard was not found.')
guard_expression = guard.group(1)
methods.append('''
    bool ResolveChecked(JObject answer, CapturedView view, bool notThisToy, out Transform target, out Vector2 confirmedPixel)
    {
        target = null;
        confirmedPixel = Vector2.zero;
        float x = 0f, y = 0f;
        try
        {
            // The following expression is extracted from the real FindCorrectedTarget caller.
            bool found = ''' + guard_expression + ''';
            return found && TryResolveCorrectionToy(answer, view, notThisToy, out target, out confirmedPixel, out string _);
        }
        catch (Exception)
        {
            target = null;
            confirmedPixel = Vector2.zero;
            return false;
        }
    }
''')
(folder / 'ExtractedMethods.cs').write_text('using Newtonsoft.Json.Linq;\nusing System.Text.RegularExpressions;\n\npartial class Harness\n{\n' + '\n\n'.join(methods) + '\n}\n', encoding='utf-8')
(folder / 'extraction_manifest.txt').write_text('\n'.join(manifest) + '\nCaller guard: ' + guard_expression + '\n', encoding='utf-8')
print('Extracted', len(manifest), 'actual methods and the caller found guard.')
