from pathlib import Path
import csv, json
from collections import deque, Counter

root = Path(__file__).resolve().parents[2]
src = root / 'P01_20261110_164626_859_events.csv'
csv.field_size_limit(100_000_000)
keep = ['event_id','time_utc','condition','run','trial','trial_elapsed_s','event','detail','utterance',
        'source_name','destination_name','source_position_x','source_position_y','source_position_z',
        'drone_position_x','drone_position_y','drone_position_z','drone_busy','drone_awaiting_correction']
recent = deque(maxlen=25)
pending = []
failures = []
states = []
counts = Counter()
with src.open(encoding='utf-8-sig', newline='') as f:
    for row in csv.DictReader(f):
        counts[row['event']] += 1
        item = {k:row.get(k,'') for k in keep}
        for fail, remaining in list(pending):
            fail['after'].append(item)
            pending.remove((fail,remaining))
            if remaining > 1: pending.append((fail,remaining-1))
        if row['event'] == 'task_failed':
            fail = {'failure':item, 'before':list(recent), 'after':[]}
            failures.append(fail)
            pending.append((fail, 20))
        if row['event'] in ['robot_state','task_failed','command','corrected','task_started','trial_start','trial_end']:
            states.append(item)
        recent.append(item)
out = {'source':str(src),'counts':dict(counts),'failures':failures,'relevantStates':states}
target = root / 'tmp/csv-archive-20261110/failure-evidence.json'
target.write_text(json.dumps(out,indent=2,ensure_ascii=False),encoding='utf-8')
print(json.dumps({'file':str(target),'failures':[f['failure'] for f in failures], 'counts':dict(counts)},ensure_ascii=False))
