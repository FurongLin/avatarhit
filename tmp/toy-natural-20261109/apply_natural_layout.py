from pathlib import Path
import json,re,math,sys,runpy,hashlib,os
import numpy as np

BASE=Path(__file__).resolve().parent
ROOT=BASE.parent.parent
solution_path=Path(sys.argv[1])
solution=json.loads(solution_path.read_text(encoding='utf-8'))
SOURCE=ROOT/'tmp/toy-user-clearance-20261109'
geometry=json.loads((SOURCE/'solver-geometry.json').read_text(encoding='utf-8'))
report=json.loads((ROOT/'tmp/toy-mixed-20261109/report.json').read_text(encoding='utf-8-sig'))
scene=ROOT/'Assets/Scenes/1.unity'
original=scene.read_bytes()
assert original==(BASE/'scene-before-natural-repair.unity').read_bytes(), 'Current scene changed since this repair backup; review before applying'
assert solution['toyCount']==380
# Candidate declarations are informational; verify all constraints from reconstructed scene geometry below.
assert {t['hierarchy'] for t in solution['toys']}=={t['hierarchy'] for t in geometry['units']}
v=runpy.run_path(str(SOURCE/'extract_geometry.py'),init_globals={'SCENE_PATH':scene,'REPORT_PATH':BASE/'before-layout-report.json','GEOMETRY_OUTPUT':BASE/'geometry-before.json'})
unit_by_path={u['hierarchy']:u for u in geometry['units']}
all_roots={tuple(u['transform']) for u in geometry['units']}
updates={}
for toy in solution['toys']:
    unit=unit_by_path[toy['hierarchy']];key=tuple(unit['transform'])
    parent=v['resolve'](v['parent'][key])
    ancestor=parent
    while ancestor in v['transforms']:
        assert ancestor not in all_roots, 'Nested independently moved units require joint transforms'
        ancestor=v['resolve'](v['parent'].get(ancestor,('s',0)))
    matrix=v['world'](parent) if parent in v['transforms'] else np.eye(4)
    local=np.linalg.inv(matrix)@np.array([toy['position'][k] for k in ['x','y','z']]+[1.0])
    old=v['transforms'][key]['m_LocalPosition']
    assert abs(local[1]-old['y'])<0.00001
    updates[key]={'x':float(local[0]),'y':float(old['y']),'z':float(local[2])}

text=original.decode('utf-8-sig')
nl='\r\n' if b'\r\n' in original else '\n'
fmt=lambda x:format(float(x),'.9g')
for key,position in updates.items():
    if key[0]!='s':continue
    pattern=rf'^--- !u!4 &{key[1]}\r?\n.*?(?=^--- !u!|\Z)'
    match=re.search(pattern,text,re.M|re.S);assert match,key
    body=match.group(0)
    loc=re.search(r'(?m)^  m_LocalPosition: \{x: ([^,]+), y: ([^,]+), z: ([^}]+)\}',body);assert loc,key
    replacement='  m_LocalPosition: {x: '+fmt(position['x'])+', y: '+loc[2]+', z: '+fmt(position['z'])+'}'
    body=body[:loc.start()]+replacement+body[loc.end():]
    text=text[:match.start()]+body+text[match.end():]

prefab_updates={(key[1],'m_LocalPosition.'+axis):fmt(position[axis])
                for key,position in updates.items() if key[0]=='p' for axis in ['x','z']}
instance_id=v['instance'][1]
match=re.search(rf'^--- !u!1001 &{instance_id}\r?\n.*?(?=^--- !u!|\Z)',text,re.M|re.S);assert match
body=match.group(0);seen=set()
guid='befb745f60db89d4baf55a38e76e4068'
pattern=(r'(?m)(^    - target: \{fileID: (\d+), guid: '+guid+r', type: 3\}\r?\n'
         r'      propertyPath: (m_LocalPosition\.[xz])\r?\n      value: )([^\r\n]*)')
def replace(m):
    key=(int(m[2]),m[3])
    if key not in prefab_updates:return m[0]
    assert key not in seen, 'Duplicate prefab position override'
    seen.add(key)
    return m[1]+prefab_updates[key]
body=re.sub(pattern,replace,body)
missing=set(prefab_updates)-seen
if missing:
    additions=''
    for fid,prop in sorted(missing):
        additions+=nl.join([f'    - target: {{fileID: {fid}, guid: {guid}, type: 3}}',
                           '      propertyPath: '+prop,'      value: '+prefab_updates[(fid,prop)],
                           '      objectReference: {fileID: 0}',''])
    anchor='    m_Modifications:'+nl;assert body.count(anchor)==1
    body=body.replace(anchor,anchor+additions,1)
text=text[:match.start()]+body+text[match.end():]
encoded=(b'\xef\xbb\xbf' if original.startswith(b'\xef\xbb\xbf') else b'')+text.encode('utf-8')
(BASE/'scene-natural-layout.unity').write_bytes(encoded)

proposed={t['hierarchy']:t for t in solution['toys']}
for toy in report['toys']:
    p=proposed[toy['hierarchy']]
    toy['position']=p['position']
    toy['boundsCenter'].update(p['boundsCenter'])
eye=report['rigPosition'];floor=report['floorHeight']
nearest_same_color=nearest_any_same=other_type_sum=0
for toy in report['toys']:
    point=toy['boundsCenter']
    radius=math.sqrt((point['x']-eye['x'])**2+(floor-eye['y'])**2+(point['z']-eye['z'])**2)*math.tan(math.radians(15))
    matching=[u for u in report['toys'] if u['type'].lower()==toy['type'].lower() and
              math.hypot(u['boundsCenter']['x']-point['x'],u['boundsCenter']['z']-point['z'])<=radius+1e-7]
    assert len(matching)>=2,toy['hierarchy']
    toy['radiusAtRigHeight']=radius
    toy['sameTypeAtRigHeight']=len(matching)
    toy['neighborsAtRigHeight']=[u['name'] for u in matching]
    standing_radius=math.sqrt((point['x']-eye['x'])**2+(floor-eye['y']-1.65)**2+(point['z']-eye['z'])**2)*math.tan(math.radians(15))
    distance=lambda u:math.hypot(u['boundsCenter']['x']-point['x'],u['boundsCenter']['z']-point['z'])
    toy['radiusWithStandingHead']=standing_radius
    toy['sameTypeWithStandingHead']=sum(u['type'].lower()==toy['type'].lower() and distance(u)<=standing_radius for u in report['toys'])
    other_types=[u for u in report['toys'] if u['type'].lower()!=toy['type'].lower() and distance(u)<=radius]
    toy['otherTypesInRegion']=len({u['type'].lower() for u in other_types})
    toy['otherTypeToysInRegion']=len(other_types)
    other_type_sum+=toy['otherTypesInRegion']
    closest_same=min((u for u in report['toys'] if u is not toy and u['type'].lower()==toy['type'].lower()),key=distance)
    toy['nearestSameTypeHasSameColor']=closest_same['color']==toy['color']
    nearest_same_color+=toy['nearestSameTypeHasSameColor']
    closest=min((u for u in report['toys'] if u is not toy),key=distance)
    nearest_any_same+=closest['type'].lower()==toy['type'].lower()
report['result']='Restored natural mixed distribution with local forward-clearance repair; serialized transforms independently checked.'
report['standingClearanceDepth']=0.8
report['minimumFootprintZ']=min(t['physicalBounds']['minZ'] for t in solution['toys'])
report['toysInStandingClearance']=0
report['minToyForwardDistance']=report['minimumFootprintZ']-report['rigPosition']['z']
report['atLeastTwoCandidates']=380
report['atLeastThreeCandidates']=sum(t['sameTypeAtRigHeight']>=3 for t in report['toys'])
report['nearestSameTypeSameColorFraction']=nearest_same_color/380
report['nearestToySameTypeFraction']=nearest_any_same/380
report['meanOtherTypesInRegion']=other_type_sum/380
(BASE/'natural-layout-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
after=runpy.run_path(str(SOURCE/'extract_geometry.py'),init_globals={
    'SCENE_PATH':BASE/'scene-natural-layout.unity',
    'REPORT_PATH':BASE/'natural-layout-report.json','GEOMETRY_OUTPUT':BASE/'geometry-after.json'})
from verify_natural_layout import verify
verification=verify(after['geometry'],report,BASE/'scene-natural-layout.unity')
print('Independent mapped-scene verification:',json.dumps(verification))
assert scene.read_bytes()==original, 'Scene changed during calculation; do not overwrite'
if '--dry-run' in sys.argv:
    print('Dry-run passed; scene file was not changed.')
    raise SystemExit(0)
os.replace(BASE/'scene-natural-layout.unity',scene)
assert scene.read_bytes()==encoded
print('Applied natural layout:',len(updates),'transforms; prefab added position overrides',len(missing))
print('Scene SHA256:',hashlib.sha256(encoded).hexdigest())
