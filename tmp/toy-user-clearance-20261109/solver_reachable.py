import solver_maxrects as core
import json,math,time,copy
from pathlib import Path

b=Path(__file__).resolve().parent
r=json.loads(core.REPORT.read_text(encoding='utf-8-sig'))
original=json.loads((b/'solver-geometry.json').read_text(encoding='utf-8-sig'))
start=time.monotonic()
for policy in ['whole-footprint-inset','renderer-centre-inset']:
    g=copy.deepcopy(original)
    if policy=='whole-footprint-inset':
        # pack() adds .05m: these yield the requested .55m full-footprint margin.
        g['floor'].update(minX=-4.01,maxX=3.99,maxZ=3.50)
    else:
        g['rendererCentreLimits']=dict(minX=-3.96,maxX=3.94,maxZ=3.45)
    for n in range(9):
        gap=[.10,.08,.05][n%3];mode=3 if n<6 else 0
        s,f=core.pack(r,g,31+n*193,.012,gap,mode)
        if not s:
            print('fail',policy,n,f,flush=True);continue
        ts=s['toys'];same=0
        for t in ts:
            p=t['boundsCenter'];u=min((u for u in ts if u is not t),key=lambda u:math.hypot(p['x']-u['boundsCenter']['x'],p['z']-u['boundsCenter']['z']))
            same+=u['type']==t['type']
        s.update(geometryFile=str(b/'solver-geometry.json'),reachabilityPolicy=policy,nearestAnySameTypeFraction=same/len(ts),elapsedSeconds=time.monotonic()-start)
        (b/'solver-solution-reachable.json').write_text(json.dumps(s,indent=2),encoding='utf-8')
        print('SUCCESS',policy,n,'nearest same',same/len(ts),'seconds',time.monotonic()-start,flush=True)
        raise SystemExit(0)
print('No reachable solution',time.monotonic()-start)
