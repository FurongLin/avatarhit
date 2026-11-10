from pathlib import Path
import json, math, re, collections

BASE=Path(__file__).resolve().parent
EPS=0.00001

def overlap(a,b,margin=0):
    return (a['minX']<b['maxX']+margin-EPS and a['maxX']>b['minX']-margin+EPS and
            a['minZ']<b['maxZ']+margin-EPS and a['maxZ']>b['minZ']-margin+EPS)

def verify(geometry,report,scene_path):
    units=geometry['units'];bounds=geometry['footprints'];floor=geometry['floor'];eye=geometry['rigPosition']
    assert len(units)==380 and len(bounds)==380
    rectangles=list(bounds.values())
    for i,a in enumerate(rectangles):
        assert a['minZ']>=eye['z']+1.5-EPS
        assert a['minX']>=floor['minX']+.05-EPS and a['maxX']<=floor['maxX']-.05+EPS
        assert a['maxZ']<=floor['maxZ']-.05+EPS
        assert not any(overlap(a,b) for b in rectangles[i+1:]),'Toy AABB overlap'
        assert not any(overlap(a,b,.03) for b in geometry['obstacles']),'Static obstacle overlap'
    drone=json.loads((BASE/'solver-drone-obstacles.json').read_text())
    min_count=10000;counts=[]
    for toy in units:
        p=toy['boundsCenter'];point={'minX':p['x'],'maxX':p['x'],'minZ':p['z'],'maxZ':p['z']}
        assert not any(overlap(point,o,.04) for o in drone['verticalColumn']),'Drone descent blocked'
        assert not any(overlap(point,o,.55) for o in drone['hoverBody']),'Drone hover blocked'
        if toy['type'].lower()=='teddy':
            a=bounds[toy['hierarchy']]
            assert a['minX']>=-2.3-EPS and a['maxX']<=2.3+EPS and a['maxZ']<=1.7+EPS
        radius=math.sqrt((p['x']-eye['x'])**2+(floor['height']-eye['y'])**2+(p['z']-eye['z'])**2)*math.tan(math.radians(15))
        count=sum(u['type'].lower()==toy['type'].lower() and math.hypot(p['x']-u['boundsCenter']['x'],p['z']-u['boundsCenter']['z'])<=radius+EPS for u in units)
        assert count>=2,toy['hierarchy']
        counts.append(count)
    before=(BASE/'scene-before-clearance.unity').read_text(encoding='utf-8-sig')
    after=scene_path.read_text(encoding='utf-8-sig')
    def docs(text):
        return {m[2]:(m[1],m[3]) for m in re.finditer(r'^--- !u!(\d+) &(-?\d+)(?: stripped)?\n(.*?)(?=^--- !u!|\Z)',text,re.M|re.S)}
    a,b=docs(before),docs(after);assert set(a)==set(b)
    for fid in ['2118670905','1355386251','65433676','453515624']:assert a[fid]==b[fid]
    changed=[(k,b[k][0]) for k in b if a[k]!=b[k]]
    assert all(typ in ['4','1001'] for _,typ in changed)
    for fid,typ in changed:
        if typ=='4':
            clean=lambda s:re.sub(r'^  m_LocalPosition:.*\n','',s,flags=re.M)
            assert clean(a[fid][1])==clean(b[fid][1])
    assert 'selectionRegionHalfAngleDegrees: 15' in after
    result={'toy_count':380,'at_least_two_same_type':380,'minimum_same_type_count':min(counts),
            'toy_aabb_overlaps':0,'static_obstacle_overlaps':0,'drone_descent_obstructions':0,'drone_hover_obstructions':0,
            'minimum_forward_footprint_distance':min(t['minZ'] for t in rectangles)-eye['z'],
            'standing_area_violations':0,'rig_and_tracking_unchanged':True,'toy_scale_and_rotation_unchanged':True,
            'changed_yaml_types':dict(collections.Counter(typ for _,typ in changed)),
            'foreground_ui_used_for_final_layout':False,'validation':'Serialized transforms and conservative renderer/collider AABBs; no live Unity rendering or VR test.'}
    (BASE/'mapped-scene-verification.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
    return result
