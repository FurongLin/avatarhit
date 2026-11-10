import solver_maxrects as core
import json,time,math
from pathlib import Path
b=Path(__file__).resolve().parent;r=json.loads(core.REPORT.read_text(encoding='utf-8-sig'));g=json.loads((b/'solver-geometry.json').read_text(encoding='utf-8-sig'))
g['rendererCentreLimits']=dict(minX=-3.96,maxX=3.90,maxZ=3.45)
start=time.monotonic()
for n in range(30):
    mode=[1,2,0][n%3];seed=7+n*127
    s,f=core.pack(r,g,seed,.004,.020,mode)
    if not s:
        print('fail',n,f,flush=True);continue
    ts=s['toys'];same=0
    for t in ts:
        p=t['boundsCenter'];u=min((u for u in ts if u is not t),key=lambda u:math.hypot(p['x']-u['boundsCenter']['x'],p['z']-u['boundsCenter']['z']))
        same+=u['type']==t['type']
    s.update(geometryFile=str(b/'solver-geometry.json'),reachabilityPolicy='renderer-centre-inset',rendererCentreLimits=g['rendererCentreLimits'],nearestAnySameTypeFraction=same/len(ts),elapsedSeconds=time.monotonic()-start)
    (b/'solver-solution-reachable.json').write_text(json.dumps(s,indent=2),encoding='utf-8')
    print('SUCCESS',n,'nearest same',same/len(ts),'seconds',time.monotonic()-start,flush=True);raise SystemExit(0)
print('No reachable solution',time.monotonic()-start)
