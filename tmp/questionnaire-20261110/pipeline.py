import argparse
import json
from pathlib import Path
import urllib.request
import urllib.error

ROOT = Path(__file__).resolve().parents[2]

def call(argv=None, params=None, endpoint=None):
    descriptor = json.loads((ROOT / 'Library/Pipeline/.unity-pipeline-port').read_text(encoding='utf-8-sig'))
    url = 'http://127.0.0.1:' + str(descriptor['port']) + (endpoint or '/api/exec')
    body = None if endpoint else json.dumps({'argv': argv, 'timeout': 45000, 'verbose': True}).encode()
    headers = {'Authorization': 'Bearer ' + descriptor['evalToken'], 'Content-Type': 'application/json'}
    request = urllib.request.Request(url, data=body, headers=headers)
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    try:
        with opener.open(request, timeout=55) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        return json.load(error)

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('command', nargs='*')
    parser.add_argument('--eval-file')
    parser.add_argument('--endpoint')
    parser.add_argument('--output')
    args, extra = parser.parse_known_args()
    argv = args.command + extra
    if args.eval_file:
        argv = ['script', 'eval', '--code', Path(args.eval_file).read_text(encoding='utf-8-sig')]
    result = call(argv, endpoint=args.endpoint)
    rendered = json.dumps(result, ensure_ascii=False, indent=2)
    if args.output:
        Path(args.output).write_text(rendered, encoding='utf-8')
    print(rendered)
