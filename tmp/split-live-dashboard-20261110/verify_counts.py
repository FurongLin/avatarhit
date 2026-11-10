from pathlib import Path
import csv
import json
from collections import Counter

work = Path(__file__).resolve().parent
root = work.parents[1]
data = root / 'ExperimentData'
rows = []
by_mode = {}
for mode in ('Debug', 'Experiment'):
    mode_rows = []
    for source in sorted((data / mode).glob('*_commands.csv')):
        with source.open(encoding='utf-8-sig', newline='') as stream:
            mode_rows.extend(csv.DictReader(stream))
    by_mode[mode] = len(mode_rows)
    rows.extend((mode, row) for row in mode_rows)
assert by_mode == {'Debug': 11, 'Experiment': 16}
assert len(rows) == 27
keys = [(row['session_id'], row['condition'], row['run'], row['command']) for _, row in rows]
assert len(set(keys)) == 27
latest = [row for mode, row in rows if mode == 'Experiment' and row['session_id'] == 'P01_20261110_164626_859']
assert len(latest) == 15
assert Counter(row['condition'] for row in latest) == {'Post-hoc': 5, 'During (no feedback)': 5, 'During (feedback)': 5}
report = {
    'commands_total': 27, 'commands_by_mode': by_mode,
    'unique_trial_keys': 27, 'latest_formal_trials': 15,
    'latest_formal_by_condition': dict(Counter(row['condition'] for row in latest)),
    'file_count_by_mode': {mode: len(list((data / mode).glob('*.csv'))) for mode in ('Debug', 'Experiment')},
    'residual_root_data_csv': [p.name for p in data.glob('P*_*.csv')],
    'header_translation_unchanged_at_root': (data / 'header_translation.csv').exists(),
    'analysis_directory_retained': (data / 'Analysis').is_dir(),
    'passed': True,
}
(work / 'migration-counts.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(report, ensure_ascii=False, indent=2))
