"""Plan or stage byte-preserving Debug/Experiment partitions; no source deletes/moves.

All final filesystem moves/deletes are performed by migrate_logs.ps1 after verification.
"""
from pathlib import Path
import argparse
import base64
import collections
import csv
import datetime
import hashlib
import json

WORK = Path(__file__).resolve().parent
ROOT = WORK.parents[1]
DATA = ROOT / 'ExperimentData'
csv.field_size_limit(20_000_000)
MODES = {'debug': 'Debug', 'experiment': 'Experiment'}
PRIOR = ROOT / 'tmp/condition-dashboard-20261110/dashboard_data.json'


def parse(raw, columns):
    values = next(csv.reader([raw.decode('utf-8-sig')]))
    if len(values) != len(columns):
        raise ValueError('Expected a complete single-line CSV record, with unchanged column count.')
    return dict(zip(columns, values))


def digest_file(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def assert_within(path, parent):
    if path.resolve().parent != parent.resolve():
        raise ValueError(f'Unexpected target path: {path}')


def process_file(source, kind, choose_mode, prepare):
    initial = source.stat()
    modes, blocks, file_hash = {}, [], hashlib.sha256()
    handles = {}
    row_count = 0
    try:
        with source.open('rb') as stream:
            header = stream.readline()
            columns = next(csv.reader([header.decode('utf-8-sig')]))
            file_hash.update(header)
            for raw in stream:
                row_count += 1
                row = parse(raw, columns)
                mode = choose_mode(row)
                if mode not in MODES:
                    raise ValueError('Unclassified row: ' + source.name)
                file_hash.update(raw)
                if mode not in modes:
                    target = DATA / MODES[mode] / source.name
                    stage = WORK / 'staging' / MODES[mode] / source.name
                    assert_within(target, DATA / MODES[mode])
                    record = modes[mode] = {
                        'mode': mode, 'destination': str(target), 'staging': str(stage),
                        'rows': 0, 'bytes': len(header), 'event_counts': collections.Counter(),
                        'sha256_object': hashlib.sha256(header),
                    }
                    if prepare:
                        stage.parent.mkdir(parents=True, exist_ok=True)
                        handles[mode] = stage.open('wb')
                        handles[mode].write(header)
                record = modes[mode]
                record['rows'] += 1
                record['bytes'] += len(raw)
                record['sha256_object'].update(raw)
                if kind == 'events':
                    record['event_counts'][row['event']] += 1
                if mode in handles:
                    handles[mode].write(raw)
                if blocks and blocks[-1]['mode'] == mode:
                    blocks[-1]['rows'] += 1
                    blocks[-1]['bytes'] += len(raw)
                else:
                    blocks.append({'mode': mode, 'rows': 1, 'bytes': len(raw)})
        for handle in handles.values():
            handle.close()
        final = source.stat()
        if (initial.st_size, initial.st_mtime_ns) != (final.st_size, final.st_mtime_ns):
            raise ValueError('Source changed while inspected: ' + source.name)
        outputs = []
        for record in modes.values():
            record['sha256'] = record.pop('sha256_object').hexdigest()
            record['event_counts'] = dict(record['event_counts'])
            outputs.append(record)
        result = {'source': str(source), 'kind': kind, 'source_bytes': initial.st_size,
                  'source_mtime_ns': initial.st_mtime_ns, 'source_sha256': file_hash.hexdigest(),
                  'header_base64': base64.b64encode(header).decode('ascii'),
                  'header_bytes': len(header), 'source_rows': row_count, 'mode_blocks': blocks,
                  'operation': 'move' if len(outputs) == 1 else 'split', 'outputs': outputs}
        if prepare:
            verify_reconstruction(result, use_staging=True)
        return result
    finally:
        for handle in handles.values():
            if not handle.closed:
                handle.close()


def verify_reconstruction(entry, use_staging):
    header = base64.b64decode(entry['header_base64'])
    joined = hashlib.sha256(header)
    streams = {}
    try:
        for output in entry['outputs']:
            target = Path(output['staging'] if use_staging else output['destination'])
            assert target.stat().st_size == output['bytes'], str(target)
            assert digest_file(target) == output['sha256'], str(target)
            stream = target.open('rb')
            assert stream.read(len(header)) == header
            streams[output['mode']] = stream
        for block in entry['mode_blocks']:
            remaining = block['bytes']
            stream = streams[block['mode']]
            while remaining:
                chunk = stream.read(min(remaining, 1024 * 1024))
                if not chunk:
                    raise ValueError('Unexpected end of a split file.')
                joined.update(chunk)
                remaining -= len(chunk)
        assert all(stream.read(1) == b'' for stream in streams.values())
        assert joined.hexdigest() == entry['source_sha256'], entry['source']
    finally:
        for stream in streams.values():
            stream.close()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--prepare', action='store_true')
    parser.add_argument('--verify-final', action='store_true')
    parser.add_argument('--verify-output', action='store_true')
    args = parser.parse_args()
    plan_path = WORK / 'migration-plan.json'
    if args.verify_final or args.verify_output:
        plan = json.loads(plan_path.read_text(encoding='utf-8'))
        for entry in plan['files']:
            verify_reconstruction(entry, use_staging=False)
            if args.verify_final:
                assert not Path(entry['source']).exists(), entry['source']
        plan['completed_utc'] = datetime.datetime.now(datetime.timezone.utc).isoformat()
        plan['final_reconstruction_matches_original_bytes'] = True
        name = 'migration-verification.json' if args.verify_final else 'migration-output-verification.json'
        (WORK / name).write_text(json.dumps(plan, ensure_ascii=False, indent=2), encoding='utf-8')
        print('All output files reconstruct the original CSV bytes exactly.' + (' Original root files removed.' if args.verify_final else ''))
        return
    previous = json.loads(plan_path.read_text(encoding='utf-8')) if args.prepare else None
    previous_files = {f['source']: f for f in previous['files']} if previous else {}
    prior = json.loads(PRIOR.read_text(encoding='utf-8'))
    lookup = {(r['session_id'], r['condition'], r['run'], r['command']): r['mode'] for r in prior['trials']}
    files, session_summaries = [], []
    for commands in sorted(DATA.glob('*_commands.csv')):
        session_id = commands.name.removesuffix('_commands.csv')
        events = commands.with_name(session_id + '_events.csv')
        active_mode = 'debug'
        formal_flow = False
        active_trial_key = None
        transitions = []

        def event_mode(row):
            nonlocal active_mode, formal_flow, active_trial_key
            previous = active_mode
            event = row['event']
            if event in {'experiment_introduction', 'experiment_start'}:
                formal_flow = True
                active_mode = 'experiment'
            elif event == 'condition_start':
                active_mode = 'experiment' if formal_flow else 'debug'
            elif event == 'command_start':
                key = (session_id, row['condition'], row['run'], row['trial'])
                expected = lookup.get(key)
                if expected is None:
                    raise ValueError('No prior validated command classification for ' + str(key))
                if expected != active_mode:
                    raise ValueError('Mode disagrees with validated command evidence: ' + str(key))
                active_trial_key = key
            result = active_mode
            if event in {'experiment_exit', 'experiment_complete', 'exit_to_menu'}:
                formal_flow = False
                active_trial_key = None
            if previous != active_mode:
                transitions.append({k: row[k] for k in ['event_id', 'time_utc', 'event']}
                                   | {'from': previous, 'to': active_mode})
            return result

        stage_events = args.prepare and previous_files[str(events)]['operation'] == 'split'
        events_result = process_file(events, 'events', event_mode, stage_events)
        def command_mode(row):
            return lookup[(session_id, row['condition'], row['run'], row['command'])]
        stage_commands = args.prepare and previous_files[str(commands)]['operation'] == 'split'
        commands_result = process_file(commands, 'commands', command_mode, stage_commands)
        files.extend([events_result, commands_result])
        session_summaries.append({'session_id': session_id, 'transitions': transitions,
            'commands': {o['mode']: o['rows'] for o in commands_result['outputs']},
            'events': {o['mode']: o['rows'] for o in events_result['outputs']}})
    if len(files) != 12:
        raise ValueError('Expected current 12 CSV files; inspect new source inventory before migrating.')
    if previous:
        for entry in files:
            old = previous_files[entry['source']]
            for key in ('source_sha256', 'source_bytes', 'source_rows', 'mode_blocks', 'operation'):
                if entry[key] != old[key]:
                    raise ValueError('Source or classification changed since dryrun: ' + entry['source'])
    plan = {'created_utc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
            'prepared': args.prepare, 'project_root': str(ROOT), 'data_root': str(DATA),
            'classification': 'Commands use previously validated event mode evidence. Events enter Experiment at experiment_introduction, retain completion/exit cleanup, switch to Debug at a subsequent nonformal condition_start.',
            'files': files, 'sessions': session_summaries,
            'total_source_rows': sum(f['source_rows'] for f in files),
            'total_source_bytes': sum(f['source_bytes'] for f in files),
            'destination_files': sum(len(f['outputs']) for f in files),
            'pure_mode_files': sum(f['operation'] == 'move' for f in files),
            'mixed_mode_files': sum(f['operation'] == 'split' for f in files)}
    plan_path.write_text(json.dumps(plan, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({k: v for k, v in plan.items() if k != 'files'}, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
