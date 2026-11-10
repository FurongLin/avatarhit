"""Read experiment logs without changing them; emit small data for an offline dashboard."""
from pathlib import Path
import collections
import csv
import datetime
import json
import statistics

ROOT = Path(__file__).resolve().parents[2]
OUT = Path(__file__).resolve().parent
DATA = ROOT / 'ExperimentData'
csv.field_size_limit(20_000_000)

TIMELINE = {'command_start', 'command', 'initial_selection', 'task_started', 'corrected',
    'correction_too_late', 'correction_unclear', 'correction_failed', 'cannot_execute',
    'task_failed', 'task_completed', 'command_done', 'cancelled', 'stopped'}
MARKERS = {'experiment_introduction', 'experiment_start', 'experiment_complete',
           'experiment_exit', 'exit_to_menu', 'condition_start', 'condition_done'}
COUNTER_MAP = {'corrections': ['corrected'], 'late_corrections': ['correction_too_late'],
               'unclear_corrections': ['correction_unclear', 'correction_failed'],
               'failures': ['cannot_execute', 'task_failed'], 'inputs': ['command'],
               'cancels': ['cancelled'], 'stops': ['stopped']}

sessions, trials, checks = [], [], []
for command_file in sorted(DATA.glob('*_commands.csv')):
    session_id = command_file.name.removesuffix('_commands.csv')
    event_file = command_file.with_name(session_id + '_events.csv')
    with command_file.open(encoding='utf-8-sig', newline='') as stream:
        commands = [{**row, 'source_file': command_file.name, 'csv_line': line,
                     'mode': 'unknown', 'events': []}
                    for line, row in enumerate(csv.DictReader(stream), 2)]
    indexed = {(row['condition'], row['run'], row['command']): row for row in commands}
    if len(indexed) != len(commands):
        raise ValueError('Ambiguous session/condition/run/command identity: ' + session_id)
    event_counts, markers, row_count = collections.Counter(), [], 0
    counts_by_key = collections.defaultdict(collections.Counter)
    # The source logs experiment_start before any formal command. Debug choice has no
    # explicit mode event, so pre-start command records are labelled by this protocol.
    active_mode = 'debug'
    active_command = None
    with event_file.open(encoding='utf-8-sig', newline='') as stream:
        for event in csv.DictReader(stream):
            row_count += 1
            kind = event['event']
            event_counts[kind] += 1
            if kind == 'experiment_start':
                active_mode = 'experiment'
            if kind in MARKERS:
                markers.append({k: event[k] for k in ['event_id', 'time_utc', 'event', 'detail', 'condition', 'run', 'trial']})
            key = (event['condition'], event['run'], event['trial'])
            row = indexed.get(key)
            if kind == 'command_start':
                active_command = key
                if row is not None:
                    row['mode'] = active_mode
                    row['mode_evidence'] = {'event_id': event['event_id'], 'time_utc': event['time_utc'],
                        'basis': 'command_start follows experiment_start within active experiment' if active_mode == 'experiment'
                        else 'command_start outside experiment_start/complete interval; source code only starts formal trials after experiment_start'}
            if row is not None and key == active_command:
                counts_by_key[key][kind] += 1
                if kind in TIMELINE:
                    row['events'].append({k: event[k] for k in ['event_id', 'time_utc', 'event', 'detail', 'trial_elapsed_s']})
            if kind == 'command_done':
                active_command = None
            if kind in {'experiment_complete', 'experiment_exit', 'exit_to_menu'}:
                active_mode = 'debug'
                active_command = None
    for row in commands:
        key = (row['condition'], row['run'], row['command'])
        for column, kinds in COUNTER_MAP.items():
            actual = sum(counts_by_key[key][kind] for kind in kinds)
            expected = int(row[column])
            checks.append({'session_id': session_id, 'condition': row['condition'], 'run': row['run'],
                           'command': row['command'], 'column': column, 'csv': expected, 'events': actual,
                           'match': expected == actual})
    sessions.append({'id': session_id, 'participant': commands[0]['participant'] if commands else '',
        'event_file': event_file.name, 'command_file': command_file.name,
        'event_file_bytes': event_file.stat().st_size, 'command_file_bytes': command_file.stat().st_size,
        'event_rows': row_count, 'event_counts': dict(event_counts), 'markers': markers,
        'trial_count': len(commands), 'formal_trial_count': sum(r['mode'] == 'experiment' for r in commands),
        'debug_trial_count': sum(r['mode'] == 'debug' for r in commands),
        'experiment_complete': event_counts['experiment_complete'] > 0})
    trials.extend(commands)
    print(f'{session_id}: {row_count} events; {len(commands)} trials; formal={sessions[-1]["formal_trial_count"]}', flush=True)

def summarize(rows):
    def n(field): return sum(int(row[field] or 0) for row in rows)
    def observed(row): return sum(int(row[f] or 0) for f in ['corrections', 'late_corrections', 'unclear_corrections']) > 0
    accuracy_fields = ['initial_selection_error', 'initial_toy_correct', 'initial_box_correct', 'toy_correct', 'box_correct']
    return {
        'trials': len(rows), 'completed': sum(row['result'] == 'completed' for row in rows),
        'abandoned': sum(row['result'] == 'abandoned' for row in rows),
        'accuracy_fields': {field: {'yes': sum(row[field] == 'yes' for row in rows),
                                  'no': sum(row[field] == 'no' for row in rows),
                                  'unknown': sum(row[field] not in {'yes', 'no'} for row in rows)} for field in accuracy_fields},
        **{field: n(field) for field in ['corrections', 'late_corrections', 'unclear_corrections', 'failures', 'inputs', 'pointings', 'pointing_errors', 'stops', 'cancels', 'clarifications']},
        'trials_with_any_correction_event': sum(observed(row) for row in rows),
        'trials_with_accepted_correction': sum(int(row['corrections']) > 0 for row in rows),
        'trials_with_failure': sum(int(row['failures']) > 0 for row in rows),
        'seconds_total': round(sum(float(row['seconds']) for row in rows), 2),
        'seconds_mean': round(statistics.mean(float(row['seconds']) for row in rows), 3) if rows else None,
        'seconds_median': round(statistics.median(float(row['seconds']) for row in rows), 3) if rows else None,
        'first_correction_seconds_mean': round(statistics.mean(float(row['first_correction_s']) for row in rows if row['first_correction_s']), 3) if any(row['first_correction_s'] for row in rows) else None,
        'first_correction_seconds_valid_n': sum(bool(row['first_correction_s']) for row in rows),
    }

default_session = next(session['id'] for session in reversed(sessions) if session['experiment_complete'])
formal = [row for row in trials if row['mode'] == 'experiment' and row['session_id'] == default_session]
conditions = ['Post-hoc', 'During (no feedback)', 'During (feedback)']
review = {
    'created_utc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
    'default_session': default_session,
    'default_mode': 'experiment', 'formal_trials': len(formal), 'all_trials': len(trials),
    'formal_trials_scope': 'Latest complete session only; see all_sessions_formal_trials for all sessions.',
    'all_sessions_formal_trials': sum(row['mode'] == 'experiment' for row in trials),
    'formal_by_condition': {condition: summarize([row for row in formal if row['condition'] == condition]) for condition in conditions},
    'all_by_condition': {condition: summarize([row for row in trials if row['condition'] == condition]) for condition in conditions},
    'formal_total': summarize(formal),
    'counter_checks': {'total': len(checks), 'matches': sum(c['match'] for c in checks), 'mismatches': [c for c in checks if not c['match']]},
    'methodology': {
        'accuracy': 'All intended-target and accuracy fields are blank. True initial selection error and final correctness are unavailable; blank must not be zero.',
        'observed_correction_rate': 'Count trials where corrections + late_corrections + unclear_corrections > 0, divided by selected trial count. This is observed correction involvement, NOT true selection error rate.',
        'failure_rate': 'Count trials with failures > 0 divided by selected trial count. failures counts cannot_execute and task_failed events, not semantic selection errors.',
        'corrections': 'Counts corrected events for recognized target changes, not verified successful outcomes. Redo can log corrected before the replacement task starts. Multiple corrections per trial are possible.',
        'late_overlap': 'late_corrections can coexist with corrected for the same correction. Do not add these counters and call the sum distinct attempts or a success-rate denominator.',
        'unclear': 'unclear_corrections combines correction_unclear and correction_failed events.',
        'first_correction': 'first_correction_s starts at the first task_started event, not command/trial start; blank means no accepted correction timestamp.',
        'completion': 'completed records flow completion, not independently validated target correctness. Post-hoc waits for result confirmation; during conditions finish on robot success callback.',
        'time': 'seconds is wall-clock time from trial start; Post-hoc includes result review/confirmation.',
        'mode': 'Match each commands row to command_start via session/condition/run/trial; active experiment_start interval determines formal trials. Debug is inferred outside formal intervals because no explicit debug mode field is logged.',
        'sample': 'Only one participant P01 and one complete formal session, 5 trials per condition; descriptive comparison only.',
        'pointing': 'All pointings and pointing_errors are zero; pointing error rate is undefined, not 0%.'
    }
}
review['default_by_condition'] = review['formal_by_condition']
review['default_total'] = review['formal_total']
(OUT / 'metrics_review.json').write_text(json.dumps(review, ensure_ascii=False, indent=2), encoding='utf-8')
(OUT / 'dashboard_data.json').write_text(json.dumps({'sessions': sessions, 'trials': trials, 'review': review}, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(review['formal_by_condition'], ensure_ascii=False, indent=2))
print('Counter mismatches:', len(review['counter_checks']['mismatches']))
