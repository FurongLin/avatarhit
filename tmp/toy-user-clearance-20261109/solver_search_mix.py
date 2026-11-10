import solver_maxrects as core
import json,math,time
from pathlib import Path

b=Path(__file__).resolve().parent
r=json.loads(core.REPORT.read_text(encoding='utf-8-sig'))
g=json.loads((b/'solver-geometry.json').read_text(encoding='utf-8-sig'))
best=None
start=time.monotonic()
for n in range(12):
    gap=[.10,.14,.18][n%3]
    s,f=core.pack(r,g,31+n*193,.012,gap,3)
    if not s:
        print('fail',n,f,flush=True);continue
    ts=s['toys'];same=0
    for t in ts:
        p=t['boundsCenter'];u=min((u for u in ts if u is not t),key=lambda u:math.hypot(p['x']-u['boundsCenter']['x'],p['z']-u['boundsCenter']['z']))
        same+=u['type']==t['type']
    fraction=same/len(ts)
    print('success',n,'gap',gap,'nearest same',fraction,flush=True)
    if best is None or fraction<best[0]:
        best=(fraction,s)
        s['geometryFile']=str(b/'solver-geometry.json');s['nearestAnySameTypeFraction']=fraction;s['elapsedSeconds']=time.monotonic()-start
        (b/'solver-mixed-solution.json').write_text(json.dumps(s,indent=2),encoding='utf-8')
    if fraction<=.25:break
print('BEST',best[0] if best else None,'seconds',time.monotonic()-start)
