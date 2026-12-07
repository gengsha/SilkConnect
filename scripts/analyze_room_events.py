"""Attribute a debug.motion roomEvents capture to frame intervals using Stopwatch ticks."""

import argparse
import bisect
import json
import math
from collections import Counter
from pathlib import Path


def millis(ticks, frequency):
    return round(ticks * 1000 / frequency, 3)


def covered_ticks(spans):
    covered = 0
    end = 0
    for start, stop in sorted(spans):
        covered += max(0, stop - max(start, end))
        end = max(end, stop)
    return covered


def analyze(path, threshold):
    report = json.loads(path.read_text(encoding="utf-8-sig"))
    trace = report["roomEventTrace"]
    if trace["version"] != 1 or trace["ticksPerSecond"] <= 0:
        raise ValueError(f"Unsupported room event trace in {path}")
    frequency = trace["ticksPerSecond"]
    frames = [dict(zip(trace["frameColumns"], row, strict=True)) for row in trace["frames"]]
    events = [dict(zip(trace["eventColumns"], row, strict=True)) for row in trace["events"]]
    ticks = [frame["ticks"] for frame in frames]
    if len(ticks) < 2 or any(left >= right for left, right in zip(ticks, ticks[1:])):
        raise ValueError(f"Trace needs at least two strictly ordered frame markers: {path}")
    durations = [right - left for left, right in zip(ticks, ticks[1:])]
    hits = {i: [] for i, elapsed in enumerate(durations) if elapsed * 1000 >= frequency * threshold}
    for event in events:
        start = event["startTicks"]
        end = start + event["elapsedTicks"]
        first = max(0, bisect.bisect_right(ticks, start) - 1)
        last = bisect.bisect_left(ticks, end) - 1 if end > start else first
        for i in range(first, min(last + 1, len(durations))):
            if i not in hits or start >= ticks[i + 1] or end < ticks[i]:
                continue
            left, right = max(start, ticks[i]), min(end, ticks[i + 1])
            hits[i].append((left, right, event))

    def describe(span):
        left, right, event = span
        return {**event, "overlapMs": millis(right - left, frequency),
                "handlerMs": millis(event["elapsedTicks"], frequency),
                "queueWaitMs": (millis(event["queueWaitTicks"], frequency)
                                if event["queueWaitTicks"] >= 0 else None)}

    long_frames = []
    for i in sorted(hits, key=durations.__getitem__, reverse=True):
        overlapping = hits[i]
        main = [span for span in overlapping if span[2]["unityFrame"] >= 0]
        background = [span for span in overlapping if span[2]["unityFrame"] < 0]
        covered = covered_ticks((left, right) for left, right, _ in main)
        longest = lambda spans: sorted(spans, key=lambda span: span[1] - span[0], reverse=True)[:12]
        def stage_totals(spans):
            totals = Counter()
            counts = Counter()
            for left, right, event in spans:
                key = (event["stage"], event["combatKind"] or event["channel"])
                totals[key] += right - left
                counts[key] += 1
            return [{"stage": stage, "kind": kind, "calls": counts[(stage, kind)],
                     "overlapMs": millis(elapsed, frequency)}
                    for (stage, kind), elapsed in totals.most_common(12)]
        queue_waits = [span for span in overlapping if span[2]["queueWaitTicks"] >= 0]
        long_frames.append({
            "fromFrame": frames[i]["unityFrame"], "toFrame": frames[i + 1]["unityFrame"],
            "ms": millis(durations[i], frequency),
            "gcDelta": [frames[i + 1][name] - frames[i][name] for name in ("gcGen0", "gcGen1", "gcGen2")],
            "coveredMainThreadMs": millis(covered, frequency),
            "outsideMeasuredMainThreadMs": millis(durations[i] - covered, frequency),
            "mainEvents": [describe(span) for span in longest(main)],
            "mainStageTotals": stage_totals(main),
            "backgroundEvents": [describe(span) for span in longest(background)],
            "backgroundStageTotals": stage_totals(background),
            "longestQueueWait": describe(max(queue_waits, key=lambda span: span[2]["queueWaitTicks"]))
            if queue_waits else None,
        })
    stage_counts = Counter(event["stage"] for event in events)
    return {
        "path": str(path.resolve()), "originUtc": trace["originUtc"], "originTicks": trace["originTicks"],
        "ticksPerSecond": frequency, "frameIntervals": len(durations),
        "maxFrameMs": millis(max(durations), frequency), "overwrittenEvents": trace["overwrittenEvents"],
        "stageCounts": dict(sorted(stage_counts.items())),
        "queueWaitSamples": sum(event["queueWaitTicks"] >= 0 for event in events),
        "clientApplyOutcomes": Counter(event["outcome"] for event in events if event["stage"] == "client.apply"),
        "longFrames": long_frames,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("traces", type=Path, nargs="+")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--threshold-ms", type=float, default=33.0)
    args = parser.parse_args()
    if not math.isfinite(args.threshold_ms) or args.threshold_ms <= 0:
        parser.error("--threshold-ms must be positive and finite")
    report = {"thresholdMs": args.threshold_ms, "traces": [analyze(path, args.threshold_ms) for path in args.traces]}
    args.output.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    for trace in report["traces"]:
        print(f'{Path(trace["path"]).name}: {trace["frameIntervals"]} intervals, '
              f'{len(trace["longFrames"])} long frames, max {trace["maxFrameMs"]:.3f} ms, '
              f'{sum(trace["stageCounts"].values())} events, {trace["overwrittenEvents"]} overwritten')


if __name__ == "__main__":
    main()
