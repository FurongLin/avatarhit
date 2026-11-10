import solver_maxrects as core
import json,math,time
from pathlib import Path
b=Path(__file__).resolve().parent;r=json.loads(core.REPORT.read_text(encoding='utf-8-sig'));g=json.loads((b/'solver-geometry.json').read_text(encoding='utf-8-sig'))
g['rendererCentreLimits']=dict(minX=-3.96,maxX=3.90,maxZ=3.45)
best=None;start=time.monotonic()
for n in range(18):
    gap=[.02,.035,.05][n%3]
    s,f=core.pack(r,g,31+n*193,.004,gap,3)
    if not s:
        print('fail',n,'placed',f['placed'],flush=True);continue
    ts=s['toys'];same=0
    for t in ts:
        p=t['boundsCenter'];u=min((u for u in ts if u is not t),key=lambda u:math.hypot(p['x']-u['boundsCenter']['x'],p['z']-u['boundsCenter']['z']))
        same+=u['type']==t['type']
    ratio=same/len(ts);print('SUCCESS',n,'nearest same',ratio,flush=True)
    if best is None or ratio<best[0]:
        best=(ratio,s);s.update(geometryFile=str(b/'solver-geometry.json'),reachabilityPolicy='renderer-centre-inset',rendererCentreLimits=g['rendererCentreLimits'],nearestAnySameTypeFraction=ratio,elapsedSeconds=time.monotonic()-start)
        (b/'solver-solution-reachable-mixed.json').write_text(json.dumps(s,indent=2),encoding='utf-8')
    if ratio<=.33:break
print('BEST',best[0] if best else None,'seconds',time.monotonic()-start)
