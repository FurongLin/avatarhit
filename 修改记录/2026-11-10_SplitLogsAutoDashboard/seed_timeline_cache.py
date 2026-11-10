"""Seed compact per-mode event detail caches from the previously verified dashboard."""
from pathlib import Path
import collections
import json

work=Path(__file__).resolve().parent
root=work.parents[1]
old=json.loads((root/'tmp/condition-dashboard-20261110/dashboard_data.json').read_text(encoding='utf-8'))
groups=collections.defaultdict(list)
for row in old['trials']:
    groups[(row['mode'],row['session_id'])].append({
        'condition':row['condition'],'run':row['run'],'command':row['command'],
        'events':[{k:e[k] for k in ['event_id','time_utc','event','detail','trial_elapsed_s']} for e in row['events']]})
total_events=0
for (mode,session),trials in groups.items():
    folder=root/'ExperimentData/Analysis/.cache'/('Experiment' if mode=='experiment' else 'Debug')
    folder.mkdir(parents=True,exist_ok=True)
    target=folder/(session+'.json')
    assert not target.exists(), f'Refusing to replace an existing runtime cache: {target}'
    target.write_text(json.dumps({'version':1,'mode':mode,'session_id':session,'trials':trials},ensure_ascii=False,indent=2),encoding='utf-8')
    total_events+=sum(len(t['events']) for t in trials)
report={'sessions_by_mode':len(groups),'trials':len(old['trials']),'timeline_events':total_events,
        'source':'tmp/condition-dashboard-20261110/dashboard_data.json',
        'note':'Only event-detail cache; report aggregates always read mode-specific commands.csv.'}
(work/'cache-seed.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
print(json.dumps(report))
