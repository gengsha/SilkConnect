"""Compare bounded LateUpdate wall-clock intervals with Unity and room samples."""
import argparse
import json
import statistics
from pathlib import Path


def columns(names, rows):
    return [dict(zip(names, row, strict=True)) for row in rows]


def number(value, divisor):
    return None if value is None else round(value / divisor, 3)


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
    p = statistics.quantiles(intervals, n=100, method='inclusive')
    # A LateUpdate-to-LateUpdate interval straddles a Unity frame boundary.
    # Keep both possible engine frames for exact phase comparisons.
    offset = counters['engineFrameOffset']
    lookup = {row['unityFrame'] + offset: row for row in frames}
    engine_names = [row['name'] for row in counters['engine'] if row['unit'] == 'TimeNanoseconds']
    long = []
    for i, elapsed in enumerate(intervals, 1):
        if elapsed <= threshold:
            continue
        start, end = frames[i - 1], frames[i]
        engine = {str(frame): {name: number(lookup.get(frame, {}).get(name), 1e6) for name in engine_names}
                  for frame in (start['unityFrame'], end['unityFrame'])}
        long.append({'endingUnityFrame': end['unityFrame'], 'wallMs': number(elapsed, 1),
                     'gen0Delta': end['gcGen0Cumulative'] - start['gcGen0Cumulative'],
                     'unityUnscaledDeltaMs': number(end['unityUnscaledDeltaSeconds'], .001),
                     'engineMsByUnityFrame': engine, 'roomPhases': phases[i]})
    allocation = [row['mainThreadAllocatedBytesCumulative'] for row in frames]
    heap = [row['GC Used Memory'] for row in frames if row.get('GC Used Memory') is not None]
    return {
        'intervalCount': len(intervals), 'durationSeconds': round(sum(intervals) / 1_000, 3),
        'p95Ms': number(p[94], 1), 'p99Ms': number(p[98], 1), 'maxMs': number(max(intervals), 1),
        'overMs': {str(ms): sum(value > ms for value in intervals) for ms in (30, 60, 80)},
        'gen0Delta': frames[-1]['gcGen0Cumulative'] - frames[0]['gcGen0Cumulative'],
        'mainThreadAllocationCounter': ('unsupported' if not counters['hasMainThreadAllocationCounter'] else
                                        'flat' if len(set(allocation)) < 2 else 'varying'),
        'sampledUsedHeapBytes': dict(min=min(heap), max=max(heap)) if heap else None,
        'roomDrainMaxMs': max(row['roomDrainMs'] for row in phases),
        'roomQueuePeakDepth': max(row['roomQueueDepth'] for row in phases),
        'longIntervals': long,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    parser.add_argument('--threshold-ms', type=float, default=30)
    parser.add_argument('--out', type=Path)
    args = parser.parse_args()
    paths = sorted(args.directory.glob('*-[01].json'))
    if not paths:
        parser.error('no frame traces found')
    report = {path.stem: inspect(path, args.threshold_ms) for path in paths}
    if args.out:
        args.out.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    for name, row in report.items():
        print(name, *(f'{key}={row[key]}' for key in ('intervalCount', 'p95Ms', 'p99Ms', 'maxMs', 'overMs', 'gen0Delta')))


if __name__ == '__main__':
    main()
