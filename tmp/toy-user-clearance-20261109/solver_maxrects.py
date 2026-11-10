import json, math, random, time, argparse
from pathlib import Path
from collections import defaultdict, Counter

BASE = Path(__file__).resolve().parent
REPORT = BASE.parent / 'toy-mixed-20261109/report.json'

def intersect(a,b):
    return a[0] < b[2]-1e-8 and a[2] > b[0]+1e-8 and a[1] < b[3]-1e-8 and a[3] > b[1]+1e-8

def split_free(free, used):
    out=[]
    for r in free:
        if not intersect(r,used): out.append(r); continue
        if used[0] > r[0]+1e-8: out.append((r[0],r[1],used[0],r[3]))
        if used[2] < r[2]-1e-8: out.append((used[2],r[1],r[2],r[3]))
        if used[1] > r[1]+1e-8: out.append((r[0],r[1],r[2],used[1]))
        if used[3] < r[3]-1e-8: out.append((r[0],used[3],r[2],r[3]))
    out=[r for r in out if r[2]-r[0]>0.012 and r[3]-r[1]>0.012]
    kept=[]
    for i,r in enumerate(out):
        if any(i!=j and q[0]<=r[0]+1e-8 and q[1]<=r[1]+1e-8 and q[2]>=r[2]-1e-8 and q[3]>=r[3]-1e-8 and (q!=r or j<i) for j,q in enumerate(out)):
            continue
        kept.append(r)
    return kept

def radius(p,eye,floor):
    return math.sqrt((p[0]-eye['x'])**2+(floor-eye['y'])**2+(p[1]-eye['z'])**2)*math.tan(math.radians(15))

def make_items(report, geom):
    items=[]
    for index,t in enumerate(report['toys']):
        c,s=t['boundsCenter'],t['boundsSize']
        box=[c['x']-s['x']/2,c['z']-s['z']/2,c['x']+s['x']/2,c['z']+s['z']/2]
        g=geom.get('footprints',{}).get(t['hierarchy'])
        if g:
            box=[min(box[0],g['minX']),min(box[1],g['minZ']),max(box[2],g['maxX']),max(box[3],g['maxZ'])]
        cx,cz=(box[0]+box[2])/2,(box[1]+box[3])/2
        items.append(dict(index=index,toy=t,w=box[2]-box[0],h=box[3]-box[1],old=(cx,cz),render=(c['x']-cx,c['z']-cz),root=(t['position']['x']-cx,t['position']['z']-cz)))
    return items

def groups_for(items,rng):
    by=defaultdict(list)
    for t in items: by[t['toy']['type'].lower()].append(t)
    groups=[]
    for typ,remaining in by.items():
        remaining=remaining[:]
        rng.shuffle(remaining)
        while remaining:
            count=3 if len(remaining)==3 else min(2,len(remaining))
            group=[remaining.pop()]
            while len(group)<count:
                choices=[x for x in remaining if x['toy']['color']!=group[0]['toy']['color']] or remaining
                # Keep already nearby mixed-color copies paired when possible.
                mate=min(choices,key=lambda x:math.dist(x['old'],group[0]['old'])+rng.random()*.08)
                remaining.remove(mate);group.append(mate)
            groups.append(group)
    return groups

def patterns(group,gap,pad):
    variants=[]
    orders=[group,group[::-1]] if len(group)>1 else [group]
    for order in orders:
        for vertical in [False,True]:
            widths=[t['h'] if vertical else t['w'] for t in order]
            depths=[t['w'] if vertical else t['h'] for t in order]
            length=sum(widths)+gap*(len(order)-1)
            depth=max(depths)
            cursor=pad; positions=[]
            for t,w,h in zip(order,widths,depths):
                x,z=cursor+w/2,pad+depth/2
                positions.append((t,(z,x) if vertical else (x,z)))
                cursor+=w+gap
            variants.append((depth+2*pad,length+2*pad,positions) if vertical else (length+2*pad,depth+2*pad,positions))
        if len(order)==3:
            a,b,c=order
            w=max(a['w']+gap+b['w'],c['w'])
            h=max(a['h'],b['h'])+gap+c['h']
            pos=[(a,(pad+a['w']/2,pad+a['h']/2)),(b,(pad+a['w']+gap+b['w']/2,pad+b['h']/2)),(c,(pad+c['w']/2,pad+max(a['h'],b['h'])+gap+c['h']/2))]
            variants.append((w+2*pad,h+2*pad,pos))
    return variants

def pack(report, geom, seed, pad=.012,gap=.035,mode=0):
    rng=random.Random(seed);items=make_items(report,geom);groups=groups_for(items,rng)
    groups.sort(key=lambda g:(not any('teddy' in t['toy']['type'].lower() for t in g),-max(t['w']*t['h'] for t in g)))
    if mode==2:
        groups.sort(key=lambda g:(not any('teddy' in t['toy']['type'].lower() for t in g),-sum(t['w']*t['h'] for t in g)))
    if mode>=3:
        groups.sort(key=lambda g:(not any('teddy' in t['toy']['type'].lower() for t in g),-int(math.log(max(t['w']*t['h'] for t in g))/.6),rng.random()))
    f=geom.get('floor',dict(minX=-4.2,maxX=4.2,minZ=-5.6,maxZ=3.6))
    floor=(f['minX']+.05,max(f['minZ']+.05,report['rigPosition']['z']+1.5),f['maxX']-.05,f['maxZ']-.05)
    free=[floor]
    obstacles=[(o['minX']-.03,o['minZ']-.03,o['maxX']+.03,o['maxZ']+.03) for o in geom.get('obstacles',[])]
    for obstacle in obstacles:free=split_free(free,obstacle)
    placed=[];used_groups=[]
    for gi,group in enumerate(groups):
        best=None
        oldx=sum(t['old'][0] for t in group)/len(group);oldz=sum(t['old'][1] for t in group)/len(group)
        teddy=any('teddy' in t['toy']['type'].lower() for t in group)
        for w,h,positions in patterns(group,gap,pad):
            for fr in free:
                xlo,xhi=fr[0],fr[2]-w;zlo,zhi=fr[1],fr[3]-h
                if teddy:
                    xlo=max(xlo,-2.3);xhi=min(xhi,2.3-w);zhi=min(zhi,1.7-h)
                limits=geom.get('rendererCentreLimits')
                if limits:
                    for t,p in positions:
                        xlo=max(xlo,limits['minX']-p[0]-t['render'][0]);xhi=min(xhi,limits['maxX']-p[0]-t['render'][0])
                        zlo=max(zlo,limits.get('minZ',-100)-p[1]-t['render'][1]);zhi=min(zhi,limits['maxZ']-p[1]-t['render'][1])
                if xhi<xlo-1e-8 or zhi<zlo-1e-8:continue
                xs=[xlo,xhi];zs=[zlo,zhi]
                if mode!=1:
                    xs.append(max(xlo,min(xhi,oldx-w/2)));zs.append(max(zlo,min(zhi,oldz-h/2)))
                for x in set(xs):
                    for z in set(zs):
                        centres=[(t,(x+p[0]+t['render'][0],z+p[1]+t['render'][1])) for t,p in positions]
                        if len(group)>1 and any(not any(other is not t and math.dist(p,q)<=.95*min(radius(p,report['rigPosition'],report['floorHeight']),radius(q,report['rigPosition'],report['floorHeight'])) for other,q in centres) for t,p in centres):continue
                        dw,dh=fr[2]-fr[0]-w,fr[3]-fr[1]-h
                        movement=math.dist((x+w/2,z+h/2),(oldx,oldz))
                        score=(min(dw,dh),max(dw,dh),movement) if mode==1 else (min(dw,dh)+.025*movement,max(dw,dh),movement)
                        if mode>=3:
                            same=[p for t,p in placed if t['toy']['type']==group[0]['toy']['type']]
                            near=min((math.dist((x+w/2,z+h/2),p) for p in same),default=2)
                            score=(.30*min(dw,dh)+.03*max(dw,dh)+.5*max(0,.9-near)+.015*movement,movement)
                        if best is None or score<best[0]:best=(score,(x,z,x+w,z+h),[(t,(x+p[0],z+p[1])) for t,p in positions])
        if best is None:return None,dict(failed_group=gi,placed=sum(len(g) for g in used_groups),type=group[0]['toy']['type'],free_rectangles=len(free),floor=floor)
        _,box,positions=best;free=split_free(free,box);placed+=positions;used_groups.append(group)
    records=[]
    for t,p in placed:
        toy=t['toy'];pos=toy['position'].copy();pos['x']=p[0]+t['root'][0];pos['z']=p[1]+t['root'][1]
        records.append(dict(index=t['index'],name=toy['name'],hierarchy=toy['hierarchy'],type=toy['type'],color=toy['color'],oldPosition=toy['position'],position=pos,physicalBounds=dict(minX=p[0]-t['w']/2,maxX=p[0]+t['w']/2,minZ=p[1]-t['h']/2,maxZ=p[1]+t['h']/2),boundsCenter=dict(x=p[0]+t['render'][0],z=p[1]+t['render'][1])))
    records.sort(key=lambda t:t['index'])
    for t in records:
        p=(t['boundsCenter']['x'],t['boundsCenter']['z']);rad=radius(p,report['rigPosition'],report['floorHeight'])
        t['sameTypeCount']=sum(u['type']==t['type'] and math.dist(p,(u['boundsCenter']['x'],u['boundsCenter']['z']))<=rad+1e-7 for u in records)
    overlaps=sum(intersect((a['physicalBounds']['minX'],a['physicalBounds']['minZ'],a['physicalBounds']['maxX'],a['physicalBounds']['maxZ']),(b['physicalBounds']['minX'],b['physicalBounds']['minZ'],b['physicalBounds']['maxX'],b['physicalBounds']['maxZ'])) for i,a in enumerate(records) for b in records[i+1:])
    if overlaps or min(t['sameTypeCount'] for t in records)<2:raise RuntimeError('Internal verification failed')
    return dict(seed=seed,mode=mode,pad=pad,gap=gap,floor=floor,toyCount=len(records),overlaps=overlaps,minimumSameTypeCount=min(t['sameTypeCount'] for t in records),minimumFootprintZ=min(t['physicalBounds']['minZ'] for t in records),toys=records),None

def main():
    parser=argparse.ArgumentParser();parser.add_argument('--geometry',default=str(BASE/'solver-geometry.json'));parser.add_argument('--attempts',type=int,default=30);args=parser.parse_args()
    report=json.loads(REPORT.read_text(encoding='utf-8-sig'));gpath=Path(args.geometry);geom=json.loads(gpath.read_text(encoding='utf-8-sig')) if gpath.exists() else {}
    failures=[];start=time.monotonic()
    for n in range(args.attempts):
        mode=n%3;pad=.012 if n<12 else .006;gap=.035 if n<18 else .02
        result,fail=pack(report,geom,7+n*193,pad,gap,mode)
        if result:
            result['geometryFile']=str(gpath) if gpath.exists() else 'PROVISIONAL - NO OBSTACLES';result['elapsedSeconds']=time.monotonic()-start
            (BASE/'solver-solution.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
            print(json.dumps({k:v for k,v in result.items() if k!='toys'},indent=2));return
        failures.append(fail);print('attempt',n,fail,flush=True)
    (BASE/'solver-failures.json').write_text(json.dumps(failures,indent=2),encoding='utf-8')
    print('No complete solution',time.monotonic()-start)

if __name__=='__main__':main()
