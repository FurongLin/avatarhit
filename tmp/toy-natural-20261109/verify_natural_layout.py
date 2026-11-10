from pathlib import Path
import json, math, re, collections

BASE=Path(__file__).resolve().parent
ROOT=BASE.parent.parent
SOURCE=ROOT/'tmp/toy-user-clearance-20261109'
EPS=0.00001
CLEARANCE=0.8

def overlap(a,b,margin=0):
    return (a['minX']<b['maxX']+margin-EPS and a['maxX']>b['minX']-margin+EPS and
            a['minZ']<b['maxZ']+margin-EPS and a['maxZ']>b['minZ']-margin+EPS)

def docs(text):
    return {m[2]:(m[1],m[3]) for m in re.finditer(r'^--- !u!(\d+) &(-?\d+)(?: stripped)?\n(.*?)(?=^--- !u!|\Z)',text,re.M|re.S)}

def unity_shapes_for_units(units):
    source=json.loads((BASE/'unity-footprints-before.json').read_text(encoding='utf-8-sig'))
    before={u['hierarchy']:u for u in source['toys']}
    assert len(before)==380 and set(before)=={u['hierarchy'] for u in units}
    shapes={}
    for unit in units:
        old=before[unit['hierarchy']]
        assert abs(unit['position']['y']-old['position']['y'])<EPS
        dx=unit['position']['x']-old['position']['x']
        dz=unit['position']['z']-old['position']['z']
        half=old['footprintHalf'];c=old['footprintCos'];sn=old['footprintSin']
        assert abs(c*c+sn*sn-1)<0.00001
        centre=(old['footprintCentre']['x']+dx,old['footprintCentre']['y']+dz)
        shapes[unit['hierarchy']]={'centre':centre,'half':(half['x'],half['y']),'cos':c,'sin':sn,
            'reach':(half['x']*abs(c)+half['y']*abs(sn),half['x']*abs(sn)+half['y']*abs(c))}
    return source,shapes

def footprints_overlap(a,b,gap=0.0):
    # Direct translation of ToyClusterLayout.FootprintsOverlap, including its broad phase.
    ar=(a['cos'],-a['sin']);af=(a['sin'],a['cos'])
    br=(b['cos'],-b['sin']);bf=(b['sin'],b['cos'])
    delta=(b['centre'][0]-a['centre'][0],b['centre'][1]-a['centre'][1])
    reach=(a['reach'][0]+b['reach'][0]+gap,a['reach'][1]+b['reach'][1]+gap)
    if abs(delta[0])>=reach[0] or abs(delta[1])>=reach[1]:return False
    dot=lambda a,b:a[0]*b[0]+a[1]*b[1]
    for axis in (ar,af,br,bf):
        ra=a['half'][0]*abs(dot(ar,axis))+a['half'][1]*abs(dot(af,axis))
        rb=b['half'][0]*abs(dot(br,axis))+b['half'][1]*abs(dot(bf,axis))
        if abs(dot(delta,axis))>=ra+rb+gap:return False
    return True

def obb_forward_distance(shape,eye,forward):
    dot=lambda a,b:a[0]*b[0]+a[1]*b[1]
    right=(shape['cos'],-shape['sin']);front=(shape['sin'],shape['cos'])
    reach=shape['half'][0]*abs(dot(right,forward))+shape['half'][1]*abs(dot(front,forward))
    return dot((shape['centre'][0]-eye['x'],shape['centre'][1]-eye['z']),forward)-reach

def verify(geometry,report,scene_path):
    units=geometry['units'];bounds=geometry['footprints'];floor=geometry['floor'];eye=geometry['rigPosition']
    assert len(units)==380 and len(bounds)==380
    assert {u['hierarchy'] for u in units}==set(bounds)
    original=json.loads((ROOT/'tmp/toy-mixed-20261109/report.json').read_text(encoding='utf-8-sig'))
    original_by={u['hierarchy']:u for u in original['toys']}
    baseline=json.loads((SOURCE/'solver-geometry.json').read_text(encoding='utf-8-sig'))
    original_bounds=baseline['footprints']
    unchanged={u['hierarchy'] for u in units if math.hypot(u['position']['x']-original_by[u['hierarchy']]['position']['x'],u['position']['z']-original_by[u['hierarchy']]['position']['z'])<EPS}
    names=list(bounds);rectangles=[bounds[n] for n in names]
    inherited_pairs=[];aabb_pairs=[]
    unity_source,shapes=unity_shapes_for_units(units)
    forward=(unity_source['userForward']['x'],unity_source['userForward']['y'])
    assert all(abs(unity_source['rigPosition'][axis]-eye[axis])<EPS for axis in ('x','y','z'))
    unity_overlaps=[]
    for i,n in enumerate(names):
        shape=shapes[n];cx,cz=shape['centre'];rx,rz=shape['reach']
        assert obb_forward_distance(shape,eye,forward)>=CLEARANCE-EPS,('Unity OBB standing clearance',n)
        assert cx-rx>=floor['minX']+.05-EPS and cx+rx<=floor['maxX']-.05+EPS,('Unity OBB side floor boundary',n)
        assert cz+rz<=floor['maxZ']-.05+EPS,('Unity OBB back floor boundary',n)
        for m in names[i+1:]:
            if footprints_overlap(shape,shapes[m]):unity_overlaps.append([n,m])
    assert not unity_overlaps,('Unity OBB SAT overlaps',unity_overlaps[:20])
    for i,a in enumerate(rectangles):
        assert a['minZ']>=eye['z']+CLEARANCE-EPS, ('Standing-area violation',a)
        assert a['minX']>=floor['minX']+.05-EPS and a['maxX']<=floor['maxX']-.05+EPS
        assert a['maxZ']<=floor['maxZ']-.05+EPS
        for j in range(i+1,len(rectangles)):
            if overlap(a,rectangles[j]):
                pair=[names[i],names[j]];aabb_pairs.append(pair)
                if names[i] in unchanged and names[j] in unchanged and overlap(original_bounds[names[i]],original_bounds[names[j]]):inherited_pairs.append(pair)
        assert not any(overlap(a,b,.03) for b in geometry['obstacles']),'Static obstacle overlap'
    drone=json.loads((SOURCE/'solver-drone-obstacles.json').read_text())
    counts=[]
    for toy in units:
        p=toy['boundsCenter'];point={'minX':p['x'],'maxX':p['x'],'minZ':p['z'],'maxZ':p['z']}
        assert not any(overlap(point,o,.04) for o in drone['verticalColumn']),'Drone descent blocked'
        assert not any(overlap(point,o,.55) for o in drone['hoverBody']),'Drone hover blocked'
        if toy['type'].lower()=='teddy':
            a=bounds[toy['hierarchy']]
            assert a['minX']>=-2.3-EPS and a['maxX']<=2.3+EPS and a['maxZ']<=1.7+EPS
            shape=shapes[toy['hierarchy']];cx,cz=shape['centre'];rx,rz=shape['reach']
            assert cx-rx>=-2.3-EPS and cx+rx<=2.3+EPS and cz-rz>=-3.4-EPS and cz+rz<=1.7+EPS,('Unity OBB Teddy area',toy['hierarchy'])
        radius=math.sqrt((p['x']-eye['x'])**2+(floor['height']-eye['y'])**2+(p['z']-eye['z'])**2)*math.tan(math.radians(15))
        count=sum(u['type'].lower()==toy['type'].lower() and math.hypot(p['x']-u['boundsCenter']['x'],p['z']-u['boundsCenter']['z'])<=radius+EPS for u in units)
        assert count>=2,toy['hierarchy']
        counts.append(count)
    before=(BASE/'scene-before-natural-repair.unity').read_text(encoding='utf-8-sig')
    after=scene_path.read_text(encoding='utf-8-sig')
    a,b=docs(before),docs(after);assert set(a)==set(b)
    for fid in ['2118670905','1355386251','65433676','453515624']:assert a[fid]==b[fid]
    roots={str(u['transform'][1]) for u in units if u['transform'][0]=='s'}
    prefab_roots={str(u['transform'][1]) for u in units if u['transform'][0]=='p'}
    changed=[(k,b[k][0]) for k in b if a[k]!=b[k]]
    assert all(typ in ['4','1001'] for _,typ in changed)
    for fid,typ in changed:
        if typ=='4':
            assert fid in roots, ('Unrelated transform changed',fid)
            clean=lambda s:re.sub(r'^  m_LocalPosition:.*\n','',s,flags=re.M)
            assert clean(a[fid][1])==clean(b[fid][1])
            ypos=lambda s:re.search(r'^  m_LocalPosition: \{x: [^,]+, y: ([^,]+), z:',s,re.M)[1]
            assert ypos(a[fid][1])==ypos(b[fid][1]), ('Toy vertical placement changed',fid)
        else:
            assert fid=='1714212955', ('Unrelated prefab instance changed',fid)
            pattern=(r'(?m)^    - target: \{fileID: (\d+), guid: befb745f60db89d4baf55a38e76e4068, type: 3\}\n'
                     r'      propertyPath: m_LocalPosition\.[xz]\n      value: [^\n]*\n      objectReference: \{fileID: 0\}\n')
            def clean_prefab(s):
                return re.sub(pattern,lambda m:'' if m[1] in prefab_roots else m[0],s)
            assert clean_prefab(a[fid][1])==clean_prefab(b[fid][1]),'Unrelated prefab property changed'
    assert 'selectionRegionHalfAngleDegrees: 15' in after
    preserved=0
    for unit in units:
        old=original_by[unit['hierarchy']]['position'];new=unit['position']
        assert abs(old['y']-new['y'])<0.00001
        if math.hypot(old['x']-new['x'],old['z']-new['z'])<0.00001:preserved+=1
    result={'toy_count':380,'at_least_two_same_type':380,'minimum_same_type_count':min(counts),
            'unity_obb_sat_overlaps':0,'toy_aabb_overlaps':len(aabb_pairs),'inherited_aabb_overlap_pairs':inherited_pairs,'aabb_diagnostic_pairs':aabb_pairs,'new_aabb_overlaps':len(aabb_pairs)-len(inherited_pairs),'static_obstacle_overlaps':0,'drone_descent_obstructions':0,'drone_hover_obstructions':0,
            'standing_clearance_depth':CLEARANCE,'minimum_footprint_z':min(t['minZ'] for t in rectangles),
            'minimum_unity_obb_footprint_z':min(s['centre'][1]-s['reach'][1] for s in shapes.values()),
            'minimum_unity_obb_forward_distance':min(obb_forward_distance(s,eye,forward) for s in shapes.values()),
            'minimum_forward_footprint_distance':min(t['minZ'] for t in rectangles)-eye['z'],
            'standing_area_violations':0,'rig_and_tracking_unchanged':True,'toy_scale_and_rotation_unchanged':True,
            'natural_original_positions_preserved':preserved,'changed_yaml_types':dict(collections.Counter(typ for _,typ in changed)),
            'validation':'Serialized transforms verified. Actual Unity-exported oriented footprints are translated by each serialized position delta and checked with the C# four-axis SAT, full floor boundary, and forward support distance. Axis-aligned overlaps are diagnostic only.'}
    (BASE/'mapped-scene-verification.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
    return result
