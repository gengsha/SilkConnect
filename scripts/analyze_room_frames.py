"""Compare bounded LateUpdate wall-clock intervals with Unity and room samples."""
import argparse
import json
import statistics
from pathlib import Path


def columns(names, rows):
    return [dict(zip(names, row, strict=True)) for row in rows]


def number(value, divisor):
    return None if value is None else round(value / divisor, 3)


def timing_summary(intervals):
    # Keep short slices visible without estimating tail percentiles from a handful of samples.
    p = statistics.quantiles(intervals, n=100, method='inclusive') if len(intervals) >= 100 else None
    return {'intervalCount': len(intervals), 'durationSeconds': round(sum(intervals) / 1_000, 3),
            'p95Ms': number(p[94], 1) if p else None, 'p99Ms': number(p[98], 1) if p else None,
            'maxMs': number(max(intervals), 1) if intervals else None,
            'overMs': {str(ms): sum(value > ms for value in intervals) for ms in (30, 50, 60, 80)}}


def gc_sample(row):
    # Direct LateUpdate samples only. Older traces have no mode, threshold or transition readings.
    return {key: row.get(key) for key in ('unityFrame', 'localOperable', 'sceneTransition', 'gcMode',
                                         'gcThresholdMiB', 'monoUsedBytes', 'monoHeapBytes')}


def gen0_delta(start, end):
    left, right = start.get('gcGen0Cumulative'), end.get('gcGen0Cumulative')
    return right - left if left is not None and right is not None and 0 <= left <= right else None


def inspect(path, threshold):
    trace = json.loads(path.read_text(encoding='utf-8-sig'))
    counters = trace['frameCounters']
    frames = columns(counters['columns'], counters['rows'])
    phases = columns(trace['framePhaseColumns'], trace['framePhases'])
    frame_ids = [row['unityFrame'] for row in frames]
    if frame_ids != [row['unityFrame'] for row in phases] or any(
            left + 1 != right for left, right in zip(frame_ids, frame_ids[1:])):
        raise ValueError(f'{path}: missing or misaligned Unity frames')
    ticks_per_ms = counters['stopwatchFrequency'] / 1_000
    times = [row['lateUpdateTicks'] for row in frames]
    intervals = [(right - left) / ticks_per_ms for left, right in zip(times, times[1:])]
    if len(intervals) < 100 or min(intervals) <= 0:
        raise ValueError(f'{path}: insufficient or invalid intervals')
    # A LateUpdate-to-LateUpdate interval straddles a Unity frame boundary.
    # Keep both possible engine frames for exact phase comparisons.
    offset = counters['engineFrameOffset']
    lookup = {row['unityFrame'] + offset: row for row in frames}
    engine_names = [row['name'] for row in counters['engine'] if row['unit'] == 'TimeNanoseconds']
    long, collections, operable, operable_no_gen0 = [], [], [], []
    deltas = []
    for i, elapsed in enumerate(intervals, 1):
        start, end = frames[i - 1], frames[i]
        delta = gen0_delta(start, end)
        deltas.append(delta)
        if start.get('localOperable') and end.get('localOperable'):
            operable.append(elapsed)
            if delta == 0:
                operable_no_gen0.append(elapsed)
        if elapsed <= threshold and not delta:
            continue
        engine = {str(frame): {name: number(lookup.get(frame, {}).get(name), 1e6) for name in engine_names}
                  for frame in (start['unityFrame'], end['unityFrame'])}
        used = {str(frame): lookup.get(frame, {}).get('GC Used Memory')
                for frame in (start['unityFrame'], end['unityFrame'])}
        detail = {'endingUnityFrame': end['unityFrame'], 'wallMs': number(elapsed, 1), 'gen0Delta': delta,
                  'start': gc_sample(start), 'end': gc_sample(end),
                  'unityUnscaledDeltaMs': number(end['unityUnscaledDeltaSeconds'], .001),
                  'engineMsByUnityFrame': engine, 'engineUsedHeapBytesByUnityFrame': used, 'roomPhases': phases[i]}
        if elapsed > threshold:
            long.append(detail)
        # A count increase identifies an interval, not the caller or the duration of a GC pause.
        if delta:
            collections.append(detail)
    allocation = [row['mainThreadAllocatedBytesCumulative'] for row in frames]
    heap = [row['GC Used Memory'] for row in frames if row.get('GC Used Memory') is not None]
    return {
        **timing_summary(intervals),
        'operableBothEnds': timing_summary(operable),
        'operableBothEndsNoGen0Increase': timing_summary(operable_no_gen0),
        'gen0Delta': sum(deltas) if None not in deltas else None,
        'gcIncrementalAtStart': counters.get('gcIncrementalAtStart'),
        'firstSample': gc_sample(frames[0]), 'lastSample': gc_sample(frames[-1]),
        'collectionIntervals': collections,
        'mainThreadAllocationCounter': ('unsupported' if not counters['hasMainThreadAllocationCounter'] else
                                        'flat' if len(set(allocation)) < 2 else 'varying'),
        'sampledUsedHeapBytes': dict(min=min(heap), max=max(heap)) if heap else None,
        'roomDrainMaxMs': max(row['roomDrainMs'] for row in phases),
        'roomQueuePeakDepth': max(row['roomQueueDepth'] for row in phases),
        'longIntervals': long,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path, help='frame trace JSON file or directory of *-[01].json traces')
    parser.add_argument('--threshold-ms', type=float, default=30)
    parser.add_argument('--out', type=Path)
    args = parser.parse_args()
    paths = [args.source] if args.source.is_file() else sorted(args.source.glob('*-[01].json'))
    if not paths:
        parser.error('no frame traces found')
    report = {path.stem: inspect(path, args.threshold_ms) for path in paths}
    if args.out:
        args.out.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    for name, row in report.items():
        print(name, *(f'{key}={row[key]}' for key in ('intervalCount', 'p95Ms', 'p99Ms', 'maxMs', 'overMs', 'gen0Delta')))


if __name__ == '__main__':
    main()
