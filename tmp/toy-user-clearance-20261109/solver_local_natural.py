import json, math, random, time
from pathlib import Path
from collections import Counter
import numpy as np

BASE=Path(__file__).resolve().parent
G=json.loads((BASE/'solver-geometry.json').read_text(encoding='utf-8-sig'))
D=json.loads((BASE/'solver-drone-obstacles.json').read_text(encoding='utf-8-sig'))
T=G['units'];N=len(T);E=G['rigPosition'];F=G['floor'];ZMIN=E['z']+.8;TAN=math.tan(math.radians(15))
OB=np.array([[o['minX']-.03,o['minZ']-.03,o['maxX']+.03,o['maxZ']+.03] for o in G['obstacles']])
DR=np.array([[o['minX']-D[k+'CenterMargin'],o['minZ']-D[k+'CenterMargin'],o['maxX']+D[k+'CenterMargin'],o['maxZ']+D[k+'CenterMargin']] for k in ['verticalColumn','hoverBody'] for o in D[k]])
TYPE=np.array([t['type'] for t in T]);COLOR=[t['color'] for t in T]
OLDRECT=np.array([[G['footprints'][t['hierarchy']][k] for k in ['minX','minZ','maxX','maxZ']] for t in T])
OLD=(OLDRECT[:,:2]+OLDRECT[:,2:])/2;HALF=(OLDRECT[:,2:]-OLDRECT[:,:2])/2
OLDRENDER=np.array([[t['boundsCenter']['x'],t['boundsCenter']['z']] for t in T])
ROOTOFF=np.array([[t['position']['x'],t['position']['z']] for t in T])-OLD
RENDEROFF=OLDRENDER-OLD

def rad(p):return np.sqrt((p[...,0]-E['x'])**2+(F['height']-E['y'])**2+(p[...,1]-E['z'])**2)*TAN
def in_rects(p,rects):
    return ((p[0]>rects[:,0]+1e-6)&(p[0]<rects[:,2]-1e-6)&(p[1]>rects[:,1]+1e-6)&(p[1]<rects[:,3]-1e-6)).any()
def collisions(a,boxes,gap=0):
    return ((a[0]<boxes[:,2]+gap-1e-8)&(a[2]>boxes[:,0]-gap+1e-8)&(a[1]<boxes[:,3]+gap-1e-8)&(a[3]>boxes[:,1]-gap+1e-8)).any()

FORCED={i for i in range(N) if OLDRECT[i,1]<ZMIN-1e-6 or in_rects(OLDRENDER[i],DR)}

def run(seed):
    rng=random.Random(seed)
    positions=OLD.copy();centres=OLDRENDER.copy();boxes=OLDRECT.copy();placed=np.array([i not in FORCED for i in range(N)])
    original_fixed=placed.copy()
    def valid(i,point):
        box=np.r_[point-HALF[i],point+HALF[i]]
        if box[0]<F['minX']+.05 or box[2]>F['maxX']-.05 or box[1]<ZMIN+.005 or box[3]>F['maxZ']-.05:return None
        if T[i]['type']=='Teddy' and (box[0]<-2.3 or box[2]>2.3 or box[3]>1.7):return None
        rp=point+RENDEROFF[i]
        if in_rects(rp,DR) or collisions(box,OB) or collisions(box,boxes[placed],.012):return None
        return box,rp
    def place(i,point,v):
        positions[i]=point;boxes[i]=v[0];centres[i]=v[1];placed[i]=True
    def unsupported():
        indices=np.flatnonzero(placed);out=[]
        for i in indices:
            peers=indices[(TYPE[indices]==TYPE[i])&(indices!=i)]
            if not len(peers) or not (np.linalg.norm(centres[peers]-centres[i],axis=1)<=rad(centres[i])+1e-7).any():out.append(i)
        return out
    # Some rare types (all five trains here) were entirely inside the cleared strip. Seed one
    # irregular pair for that type before placing the remaining copies beside existing peers.
    for typ in set(TYPE.tolist()):
        if (placed&(TYPE==typ)).any():continue
        pool=[i for i in FORCED if TYPE[i]==typ]
        pool.sort(key=lambda i:-(HALF[i,0]*HALF[i,1]))
        i,j=pool[:2];done=False
        for trial in range(6000):
            point=np.array([rng.uniform(F['minX']+.3,F['maxX']-.3),rng.uniform(ZMIN+.3,F['maxZ']-.3)])
            v=valid(i,point)
            if v is None:continue
            for inner in range(100):
                angle=rng.random()*math.tau;distance=rad(v[1])*(.35+.5*rng.random())
                rp=v[1]+np.array([math.cos(angle),math.sin(angle)])*distance;p2=rp-RENDEROFF[j];v2=valid(j,p2)
                if v2 is None or collisions(v2[0],v[0][None,:],.012) or distance>.97*min(rad(v[1]),rad(rp)):continue
                place(i,point,v);place(j,p2,v2);done=True;break
            if done:break
        if not done:return None,dict(stage='seed_type',type=typ)
    initial_demands=unsupported()
    # First repair retained toys whose only former buddy was in the cleared strip.
    while True:
        needs=unsupported()
        if not needs:break
        target=needs[0]
        options=[i for i in FORCED if not placed[i] and TYPE[i]==TYPE[target]]
        options.sort(key=lambda i:HALF[i,0]*HALF[i,1])
        best=None
        for i in options:
            for attempt in range(4500):
                angle=rng.random()*math.tau;distance=rad(centres[target])*math.sqrt(rng.random())*.93
                rp=centres[target]+np.array([math.cos(angle),math.sin(angle)])*distance
                point=rp-RENDEROFF[i];v=valid(i,point)
                if v is None or distance>.97*min(rad(rp),rad(centres[target])):continue
                coverage=sum(TYPE[j]==TYPE[i] and np.linalg.norm(rp-centres[j])<=.97*min(rad(rp),rad(centres[j])) for j in needs)
                score=coverage*10-.03*np.linalg.norm(point-OLD[i])+rng.random()*.1
                if best is None or score>best[0]:best=(score,i,point,v)
                if coverage>=2:break
            if best is not None:break
        if best is None:return None,dict(stage='retained_buddy',target=T[target]['hierarchy'],placed=int(placed.sum()))
        _,i,p,v=best;place(i,p,v)
    # Keep legal toys exactly where they were. Sample continuous, irregular locations for the moved toys.
    remaining=[i for i in FORCED if not placed[i]]
    remaining.sort(key=lambda i:-(HALF[i,0]*HALF[i,1])*(1+rng.random()*.15))
    for i in remaining:
        peers=np.flatnonzero(placed&(TYPE==TYPE[i]));best=None;valid_count=0
        if not len(peers):return None,dict(stage='missing_type',type=TYPE[i])
        for attempt in range(11000):
            buddy=int(rng.choice(peers.tolist()));bp=centres[buddy];radius=rad(bp)
            angle=rng.random()*math.tau;distance=radius*(.35+.55*math.sqrt(rng.random()))
            rp=bp+np.array([math.cos(angle),math.sin(angle)])*distance
            point=rp-RENDEROFF[i];v=valid(i,point)
            if v is None:continue
            ds=np.linalg.norm(centres[peers]-rp,axis=1)
            if not (ds<=.97*np.minimum(rad(rp),rad(centres[peers]))).any():continue
            allidx=np.flatnonzero(placed);distances=np.linalg.norm(centres[allidx]-rp,axis=1);nearest=int(allidx[np.argmin(distances)])
            same_nearest=TYPE[nearest]==TYPE[i]
            near_others=len(set(TYPE[allidx[(distances<=rad(rp))&(TYPE[allidx]!=TYPE[i])]].tolist()))
            score=.05*np.linalg.norm(point-OLD[i])+(.6 if same_nearest else 0)-.025*near_others+rng.random()*.04
            if best is None or score<best[0]:best=(score,point,v)
            valid_count+=1
            if valid_count>=36:break
        if best is None:return None,dict(stage='remaining',item=T[i]['hierarchy'],placed=int(placed.sum()))
        _,p,v=best;place(i,p,v)
    assert placed.all() and not unsupported()
    records=[]
    for i,t in enumerate(T):
        pos=t['position'].copy();pos['x']=float(positions[i,0]+ROOTOFF[i,0]);pos['z']=float(positions[i,1]+ROOTOFF[i,1])
        radius=rad(centres[i]);same=int(((TYPE==TYPE[i])&(np.linalg.norm(centres-centres[i],axis=1)<=radius+1e-7)).sum())
        records.append(dict(index=i,name=t['name'],hierarchy=t['hierarchy'],type=t['type'],color=t['color'],oldPosition=t['position'],position=pos,physicalBounds=dict(zip(['minX','minZ','maxX','maxZ'],map(float,boxes[i]))),boundsCenter=dict(x=float(centres[i,0]),z=float(centres[i,1])),sameTypeCount=same,moved=i in FORCED))
    # Original fixed-fixed AABB intersections are retained only: Unity's original oriented SAT report was zero.
    new_overlaps=[];old_fixed_overlaps=0
    for i in range(N):
        for j in range(i+1,N):
            if collisions(boxes[i],boxes[j:j+1]):
                if i in FORCED or j in FORCED:new_overlaps.append([i,j])
                else:old_fixed_overlaps+=1
    assert not new_overlaps
    nearest_same_type=nearest_same_color=0
    for i in range(N):
        dist=np.linalg.norm(centres-centres[i],axis=1);dist[i]=float('inf');near=int(np.argmin(dist));nearest_same_type+=TYPE[near]==TYPE[i]
        dist[TYPE!=TYPE[i]]=float('inf');near=int(np.argmin(dist));nearest_same_color+=COLOR[near]==COLOR[i]
    return dict(seed=seed,method='local continuous random repair; legal original positions retained',boundaryMinZ=ZMIN,toyCount=N,movedCount=len(FORCED),unchangedCount=int(original_fixed.sum()),originalFixedBuddyDemands=len(initial_demands),minimumSameTypeCount=min(t['sameTypeCount'] for t in records),minimumFootprintZ=float(boxes[:,1].min()),newAabbOverlaps=0,retainedOriginalFixedAabbIntersections=old_fixed_overlaps,nearestAnySameTypeFraction=float(nearest_same_type/N),nearestSameTypeSameColorFraction=nearest_same_color/N,toys=records),None

if __name__=='__main__':
    start=time.monotonic();print('Forced to move',len(FORCED),'retain',N-len(FORCED),flush=True)
    for attempt in range(6):
        solution,fail=run(2147+attempt*193)
        if solution:
            solution['elapsedSeconds']=time.monotonic()-start
            (BASE/'solver-solution-local-natural.json').write_text(json.dumps(solution,indent=2),encoding='utf-8')
            print(json.dumps({k:v for k,v in solution.items() if k!='toys'},indent=2));break
        print('Failed',attempt,fail,flush=True)
