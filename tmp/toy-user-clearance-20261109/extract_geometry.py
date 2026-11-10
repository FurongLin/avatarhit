from pathlib import Path
import re, json, math
import yaml
import numpy as np

BASE=Path(__file__).resolve().parent
ROOT=BASE.parent.parent

def read_docs(path, prefix):
    text=path.read_text(encoding='utf-8-sig')
    result={}
    for m in re.finditer(r'^--- !u!(\d+) &(-?\d+)(?: stripped)?\n(.*?)(?=^--- !u!|\Z)',text,re.M|re.S):
        data=yaml.load(m[3],Loader=yaml.CSafeLoader)
        result[(prefix,int(m[2]))]={'type':int(m[1]),'data':next(iter(data.values()))}
    return result

scene=read_docs(Path(globals().get('SCENE_PATH', ROOT/'Assets/Scenes/1.unity')),'s')
prefab=read_docs(ROOT/'Assets/KidsRoom/KidsRoom.prefab','p')
objs={**prefab,**scene}
guid='befb745f60db89d4baf55a38e76e4068'
instance=next(k for k,v in scene.items() if v['type']==1001 and v['data']['m_SourcePrefab'].get('guid')==guid)
mod=scene[instance]['data']['m_Modification']
aliases={}
for k,v in scene.items():
    ref=v['data'].get('m_CorrespondingSourceObject',{})
    if ref.get('guid')==guid and ref.get('fileID'):
        aliases[k]=('p',ref['fileID'])
def resolve(k):return aliases.get(k,k)
def refid(d,prefix):return resolve((prefix,d.get('fileID',0)))

for change in mod['m_Modifications']:
    k=('p',change['target']['fileID'])
    if k not in objs:continue
    prop=change['propertyPath']
    if prop not in ['m_Name','m_IsActive','m_Enabled'] and not prop.startswith(('m_LocalPosition.','m_LocalScale.','m_LocalRotation.')):
        continue
    keys=prop.split('.')
    d=objs[k]['data']
    for field in keys[:-1]:d=d[field]
    value=change.get('value','')
    d[keys[-1]]=value if prop=='m_Name' else float(value)

transforms={k:v['data'] for k,v in objs.items() if v['type']==4 and 'm_GameObject' in v['data']}
go_transform={refid(d['m_GameObject'],k[0]):k for k,d in transforms.items()}
children={k:[refid(x,k[0]) for x in d.get('m_Children',[])] for k,d in transforms.items()}
parent={k:refid(d.get('m_Father',{}),k[0]) for k,d in transforms.items()}
for addition in mod['m_AddedGameObjects']:
    par=('p',addition['targetCorrespondingSourceObject']['fileID'])
    child=resolve(('s',addition['addedObject']['fileID']))
    if child in objs and objs[child]['type']==1:child=go_transform[child]
    if par in objs and objs[par]['type']==1:par=go_transform[par]
    if child not in children[par]:
        index=addition['insertIndex']
        if index<0:children[par].append(child)
        else:children[par].insert(index,child)
    parent[child]=par

def go_of(t):return refid(transforms[t]['m_GameObject'],t[0])
def name(t):return objs[go_of(t)]['data'].get('m_Name','')
paths={}
def path(t):
    if t in paths:return paths[t]
    p=resolve(parent.get(t,('s',0)))
    if p not in transforms:result=name(t)
    else:result=path(p)+'/'+name(t)+'#'+str(children[p].index(t))
    paths[t]=result
    return result
def vec(d,keys='xyz'):return np.array([float(d.get(k,0)) for k in keys])
worlds={}
def world(t):
    if t in worlds:return worlds[t]
    d=transforms[t]
    x,y,z,w=vec(d.get('m_LocalRotation',{}),'xyzw')
    rot=np.array([[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],
                  [2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],
                  [2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]])
    m=np.eye(4);m[:3,:3]=rot@np.diag(vec(d.get('m_LocalScale',{'x':1,'y':1,'z':1})))
    m[:3,3]=vec(d.get('m_LocalPosition',{}))
    p=resolve(parent.get(t,('s',0)))
    if p in transforms:m=world(p)@m
    worlds[t]=m
    return m

by_path={path(t):t for t in transforms}
report=json.loads(Path(globals().get('REPORT_PATH', ROOT/'tmp/toy-mixed-20261109/report.json')).read_text(encoding='utf-8-sig'))
unit_roots={}
footprints={}
units=[]
for u in report['toys']:
    assert u['hierarchy'] in by_path,u['hierarchy']
    t=by_path[u['hierarchy']]
    actual=world(t)[:3,3]
    expected=vec(u['position'])
    assert np.linalg.norm(actual-expected)<0.00015,(u['hierarchy'],actual,expected)
    unit_roots[t]=u['hierarchy']
    centre=vec(u['boundsCenter']);half=vec(u['boundsSize'])/2
    footprints[u['hierarchy']]=[centre-half,centre+half]
    units.append({**u,'transform':list(t),'parent':list(parent[t])})

def active(t):
    p=t
    while p in transforms:
        if not objs[go_of(p)]['data'].get('m_IsActive',1):return False
        p=resolve(parent.get(p,('s',0)))
    return True
def ancestor_unit(t):
    while t in transforms:
        if t in unit_roots:return unit_roots[t]
        t=resolve(parent.get(t,('s',0)))
    return None
def below_named(t,prefix):
    while t in transforms:
        if name(t).startswith(prefix):return True
        t=resolve(parent.get(t,('s',0)))
    return False

colliders=[]
for k,v in objs.items():
    if v['type'] not in [65,135,136]:continue
    d=v['data']
    if not d.get('m_Enabled',1) or d.get('m_IsTrigger',0) or 'm_GameObject' not in d:continue
    go=refid(d['m_GameObject'],k[0]);t=go_transform.get(go)
    if t is None or not active(t):continue
    m=world(t);center=(m@np.r_[vec(d.get('m_Center',{})),1])[:3]
    if v['type']==65:
        extent=np.abs(m[:3,:3])@(vec(d['m_Size'])/2)
    elif v['type']==135:
        extent=np.ones(3)*float(d['m_Radius'])*max(np.linalg.norm(m[:3,:3],axis=0))
    else:
        axis=int(d.get('m_Direction',1));lengths=np.linalg.norm(m[:3,:3],axis=0)
        radius=float(d['m_Radius'])*max(lengths[j] for j in range(3) if j!=axis)
        segment=max(0,float(d['m_Height'])*lengths[axis]/2-radius)
        direction=m[:3,axis]/max(lengths[axis],1e-20)
        extent=np.ones(3)*radius+np.abs(direction)*segment
    lo,hi=center-extent,center+extent
    owner=ancestor_unit(t)
    if owner:
        footprints[owner]=[np.minimum(footprints[owner][0],lo),np.maximum(footprints[owner][1],hi)]
    elif not below_named(t,'ClawDrone'):
        colliders.append({'name':name(t),'hierarchy':path(t),'lo':lo,'hi':hi})

floor=max((x for x in colliders if x['name']=='Floor'),key=lambda x:np.prod((x['hi']-x['lo'])[[0,2]]))
fy=float(floor['hi'][1])
tallest=max(u['boundsSize']['y'] for u in units)
obstacles=[]
for c in colliders:
    if c is floor or c['hi'][1]<=fy+0.006 or c['lo'][1]>=fy+tallest+0.01:continue
    obstacles.append({'name':c['name'],'hierarchy':c['hierarchy'],'minX':float(c['lo'][0]),'maxX':float(c['hi'][0]),'minZ':float(c['lo'][2]),'maxZ':float(c['hi'][2])})
rects={p:{'minX':float(v[0][0]),'maxX':float(v[1][0]),'minZ':float(v[0][2]),'maxZ':float(v[1][2])} for p,v in footprints.items()}
geometry={'floor':{'minX':float(floor['lo'][0]),'maxX':float(floor['hi'][0]),'minZ':float(floor['lo'][2]),'maxZ':float(floor['hi'][2]),'height':fy},'obstacles':obstacles,'footprints':rects,'units':units,'rigPosition':report['rigPosition'],'clearance':1.5}
Path(globals().get('GEOMETRY_OUTPUT', BASE/'solver-geometry.json')).write_text(json.dumps(geometry,ensure_ascii=False,indent=2),encoding='utf-8')
print('Mapped',len(units),'units to scene/prefab transforms; all current world positions agree.')
print('Floor',geometry['floor'],'obstacles',len(obstacles),'footprint area',sum((v['maxX']-v['minX'])*(v['maxZ']-v['minZ']) for v in rects.values()))
print('Obstacle sample',[(o['name'],round(o['minX'],2),round(o['maxX'],2),round(o['minZ'],2),round(o['maxZ'],2)) for o in obstacles[:14]])
