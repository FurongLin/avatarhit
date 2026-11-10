from solver_local_sat import *

def solve(seed):
    rng=random.Random(seed)
    positions=OLD.copy();centres=OLDRENDER.copy();boxes=OLDRECT.copy()
    moving=set(FORCED);placed=np.array([i not in moving for i in range(N)])
    fixed=placed.copy()
    def physical(i,p):
        box=np.r_[p+BOXOFF[i]-HALF[i],p+BOXOFF[i]+HALF[i]]
        obb=np.r_[p-REACH[i],p+REACH[i]]
        if min(box[0],obb[0])<F['minX']+.05 or max(box[2],obb[2])>F['maxX']-.05:return None
        if min(box[1],obb[1])<ZMIN+.003 or max(box[3],obb[3])>F['maxZ']-.05:return None
        if TYPE[i]=='Teddy' and (min(box[0],obb[0])<-2.3 or max(box[2],obb[2])>2.3 or obb[1]<-3.4 or max(box[3],obb[3])>1.7):return None
        rp=p+RENDEROFF[i]
        if in_rects(rp,DR) or collisions(box,OB):return None
        return box,rp
    def hits(i,p):return set(map(int,sat_indices(i,p,np.flatnonzero(placed),positions)))
    def put(i,p,v):positions[i]=p;boxes[i]=v[0];centres[i]=v[1];placed[i]=True
    def evict(indices):
        for k in indices:placed[k]=False;fixed[k]=False;moving.add(k)
    def unsupported():
        out=[];ids=np.flatnonzero(placed)
        for i in ids:
            peers=ids[(TYPE[ids]==TYPE[i])&(ids!=i)]
            if not len(peers) or not (np.linalg.norm(centres[peers]-centres[i],axis=1)<=rad(centres[i])+1e-7).any():out.append(i)
        return out
    # Plan the rare all-moving type together in an irregular rear-floor patch. The larger
    # rear pointing radius gives the long trains room while keeping all bears untouched.
    for typ in sorted(set(TYPE.tolist())):
        if (placed&(TYPE==typ)).any():continue
        pool=[i for i in moving if TYPE[i]==typ]
        pool.sort(key=lambda i:-np.prod(OH[i]))
        best=None
        for trial in range(140):
            anchor=np.array([rng.uniform(-3.1,3.1),rng.uniform(.5,2.95)])
            group=[];allhit=set();failed=False
            for i in pool:
                candidate=None
                for attempt in range(700):
                    if not group:rp=anchor+np.array([rng.uniform(-.45,.45),rng.uniform(-.45,.45)])
                    else:
                        g=rng.choice(group);bp=g[2][1];angle=rng.random()*math.tau
                        rp=bp+np.array([math.cos(angle),math.sin(angle)])*rad(bp)*(.4+.5*rng.random())
                    p=rp-RENDEROFF[i];v=physical(i,p)
                    if v is None:continue
                    h=hits(i,p)
                    if any(TYPE[k]=='Teddy' for k in h) or len(h|allhit)>12:continue
                    temp=positions.copy()
                    for k,q,_ in group:temp[k]=q
                    if len(sat_indices(i,p,[g[0] for g in group],temp)):continue
                    if group and not any(np.linalg.norm(rp-w[2][1])<.95*min(rad(rp),rad(w[2][1])) for w in group):continue
                    cost=len(h|allhit)*10+sum(np.prod(OH[k]) for k in h|allhit)*2+rng.random()*.1
                    if candidate is None or cost<candidate[0]:candidate=(cost,p,v,h)
                if candidate is None:failed=True;break
                _,p,v,h=candidate;group.append((i,p,v));allhit|=h
            if failed:continue
            cost=len(allhit)+sum(np.prod(OH[k]) for k in allhit)
            if best is None or cost<best[0]:best=(cost,group,allhit)
            if len(allhit)<=5:break
        if best is None:return None,{'stage':'group','type':typ}
        _,group,h=best;evict(h)
        for i,p,v in group:put(i,p,v)
        print('Group',typ,'evicted',len(h),'fixed',fixed.sum(),flush=True)
    iterations=0
    while not placed.all() or unsupported():
        iterations+=1
        if iterations>340:return None,{'stage':'iteration_limit','placed':int(placed.sum())}
        needs=unsupported()
        orphan_fixed=[i for i in needs if fixed[i] and TYPE[i]!='Teddy']
        if orphan_fixed:
            evict(orphan_fixed)
            needs=unsupported()
        # A retained orphan can join another natural cluster if all its old buddies moved.
        # Avoid making new isolated objects just to preserve one original location.
        pending=[i for i in moving if not placed[i]]
        if not pending:
            candidates=[i for i in needs if fixed[i] and TYPE[i]!='Teddy']
            if not candidates:return None,{'stage':'orphan_moved','needs':needs}
            evict([candidates[0]]);continue
        # Need repairs get priority when there is still a pending peer of that type.
        target=next((j for j in needs if any(TYPE[i]==TYPE[j] for i in pending)),None)
        if target is not None:
            order=sorted([i for i in pending if TYPE[i]==TYPE[target]],key=lambda i:np.prod(OH[i]))
        else:order=sorted(pending,key=lambda i:-np.prod(OH[i])*(1+rng.random()*.08))[:1]
        chosen=None
        for i in order:
            peers=np.flatnonzero(placed&(TYPE==TYPE[i]));best=None;count=0
            if not len(peers):return None,{'stage':'no_peers','type':TYPE[i]}
            for attempt in range(4000):
                buddy=target if target is not None else int(rng.choice(peers.tolist()))
                bp=centres[buddy];angle=rng.random()*math.tau
                distance=rad(bp)*(.25+.68*math.sqrt(rng.random()))
                rp=bp+np.array([math.cos(angle),math.sin(angle)])*distance
                if distance>.96*min(rad(bp),rad(rp)):continue
                p=rp-RENDEROFF[i];v=physical(i,p)
                if v is None:continue
                h=hits(i,p)
                if h and (any(not fixed[k] or TYPE[k]=='Teddy' for k in h) or len(h)>3):continue
                # Don't evict the sole same-type peer the candidate relies on.
                remaining_peers=np.array([j for j in peers if j not in h],dtype=int)
                if not len(remaining_peers) or not (np.linalg.norm(centres[remaining_peers]-rp,axis=1)<=.96*np.minimum(rad(rp),rad(centres[remaining_peers]))).any():continue
                ds=np.linalg.norm(centres[np.flatnonzero(placed)]-rp,axis=1)
                ids=np.flatnonzero(placed);near=int(ids[np.argmin(ds)])
                damage=sum(1 for k in h if len([j for j in range(N) if placed[j] and j not in h and TYPE[j]==TYPE[k] and np.linalg.norm(centres[j]-centres[k])<=rad(centres[k])])<2)
                score=len(h)*15+damage*3+sum(np.prod(OH[k])*4 for k in h)*1500+(.7 if TYPE[near]==TYPE[i] else 0)+.035*np.linalg.norm(p-OLD[i])+rng.random()*.08
                if best is None or score<best[0]:best=(score,i,p,v,h)
                if not h:count+=1
                if count>=22:break
            if best is not None:chosen=best;break
        if chosen is None:
            if target is not None and fixed[target] and TYPE[target]!='Teddy':evict([target]);continue
            return None,{'stage':'placement','item':T[order[0]]['name'],'target':None if target is None else T[target]['name'],'placed':int(placed.sum()),'fixed':int(fixed.sum())}
        _,i,p,v,h=chosen
        if h:print('Extra eviction for',T[i]['name'],[T[k]['name'] for k in h],flush=True)
        evict(h);put(i,p,v)
        if iterations%10==0:print('Progress',int(placed.sum()),'fixed',int(fixed.sum()),'unsupported',len(unsupported()),flush=True)
    records=[];samecounts=[]
    for i,t in enumerate(T):
        pos=t['position'].copy();pos['x']=float(positions[i,0]+ROOTOFF[i,0]);pos['z']=float(positions[i,1]+ROOTOFF[i,1])
        same=int(((TYPE==TYPE[i])&(np.linalg.norm(centres-centres[i],axis=1)<=rad(centres[i])+1e-7)).sum());samecounts.append(same)
        records.append(dict(index=i,name=t['name'],hierarchy=t['hierarchy'],type=t['type'],color=t['color'],oldPosition=t['position'],position=pos,physicalBounds=dict(zip(['minX','minZ','maxX','maxZ'],map(float,boxes[i]))),boundsCenter=dict(x=float(centres[i,0]),z=float(centres[i,1])),sameTypeCount=same,moved=i in moving))
    satpairs=[(i,int(j)) for i in range(N) for j in sat_indices(i,positions[i],range(i+1,N),positions,gap=0)]
    assert not satpairs,satpairs
    near_type=near_color=0
    for i in range(N):
        ds=np.linalg.norm(centres-centres[i],axis=1);ds[i]=float('inf');near_type+=TYPE[np.argmin(ds)]==TYPE[i]
        ds[TYPE!=TYPE[i]]=float('inf');near_color+=COLOR[np.argmin(ds)]==COLOR[i]
    return dict(seed=seed,method='local irregular continuous repair from original natural layout; exact Unity SAT',boundaryMinZ=ZMIN,toyCount=N,movedCount=len(moving),unchangedCount=int(fixed.sum()),teddyUnchangedCount=int(sum(fixed[i] and TYPE[i]=='Teddy' for i in range(N))),minimumSameTypeCount=min(samecounts),minimumFootprintZ=float(boxes[:,1].min()),minimumObbFootprintZ=float((positions[:,1]-REACH[:,1]).min()),unitySatOverlaps=0,nearestAnySameTypeFraction=float(near_type/N),nearestSameTypeSameColorFraction=float(near_color/N),toys=records),None

if __name__=='__main__':
    start=time.monotonic()
    for seed in [2049,3245,7129]:
        sol,err=solve(seed)
        if sol:
            sol['elapsedSeconds']=time.monotonic()-start
            (BASE/'solver-solution-local-natural-weighted.json').write_text(json.dumps(sol,indent=2),encoding='utf-8')
            print(json.dumps({k:v for k,v in sol.items() if k!='toys'},indent=2));break
        print('FAIL',err,flush=True)
