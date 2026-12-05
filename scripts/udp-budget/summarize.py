"""Summarize attempted UDP datagrams received by the loopback relay in the recorded UTC sampling windows."""

import argparse
import calendar
import csv
import json
from datetime import datetime
from math import ceil
from pathlib import Path


NANOSECONDS = 1_000_000_000
IPV4_UDP_HEADER_BYTES = 28
FLOWS = ('host.up', 'host.down', 'guest.up', 'guest.down')


def timestamp_ns(stamp):
    whole, fraction = stamp.removesuffix('Z').split('.')
    seconds = calendar.timegm(datetime.fromisoformat(whole).timetuple())
    return seconds * NANOSECONDS + int(fraction.ljust(9, '0'))


def nearest_rank(values, percentile):
    return values[ceil(len(values) * percentile) - 1] if values else None


def peak_second(rows):
    left = 0
    current = peak = 0
    for timestamp, size in rows:
        current += size
        while timestamp - rows[left][0] >= NANOSECONDS:
            current -= rows[left][1]
            left += 1
        peak = max(peak, current)
    return peak


def measure(rows, seconds):
    sizes = sorted(size for _, size in rows)
    count = len(sizes)
    payload = sum(sizes)
    ipv4 = payload + count * IPV4_UDP_HEADER_BYTES
    return {
        'datagrams': count,
        'datagrams_per_second': count / seconds,
        'payload_bytes': payload,
        'payload_bytes_per_second': payload / seconds,
        'ipv4_udp_bytes': ipv4,
        'ipv4_udp_bytes_per_second': ipv4 / seconds,
        'packet_payload_mean': payload / count if count else None,
        'packet_payload_p50': nearest_rank(sizes, .50),
        'packet_payload_p95': nearest_rank(sizes, .95),
        'packet_payload_max': sizes[-1] if sizes else None,
        'peak_rolling_1s_payload_bytes': peak_second(rows),
    }


def summarize(directory, excluded):
    raw_windows = json.loads((directory / 'windows.json').read_text(encoding='utf-8-sig'))
    with (directory / 'udp.csv').open(encoding='utf-8', newline='') as stream:
        packets = sorted((int(row['unix_ns']), row['peer'] + '.' + row['direction'],
                          int(row['udp_payload_bytes'])) for row in csv.DictReader(stream))
    assert packets and all(flow in FLOWS and 0 <= size <= 65507 for _, flow, size in packets)
    result = {}
    for name, window in raw_windows.items():
        if name in excluded:
            continue
        start, end = map(timestamp_ns, window)
        seconds = (end - start) / NANOSECONDS
        assert packets[0][0] < start < end <= packets[-1][0]
        selected = [(ts, flow, size) for ts, flow, size in packets if start <= ts < end]
        flows = {f: [(ts, size) for ts, flow, size in selected if flow == f] for f in FLOWS}
        assert selected
        if not name.startswith('native-'):
            assert all(bool(rows) == (not f.startswith('guest.') or name != 'host-idle')
                       for f, rows in flows.items())
        result[name] = {
            'utc': window,
            'seconds': seconds,
            'total': measure([(ts, size) for ts, _, size in selected], seconds),
            'flows': {f: measure(rows, seconds) for f, rows in flows.items()},
        }
        assert result[name]['total']['payload_bytes'] == sum(r['payload_bytes'] for r in result[name]['flows'].values())
    return result


def compare(hc, sc):
    result = {}
    for name, hc_window in hc.items():
        if name not in sc:
            continue
        suffix = 'bytes' if name == 'guest-entry' else 'bytes_per_second'
        sc_window = sc[name]
        def ratios(hc_stats, sc_stats):
            row = {}
            for basis in ('payload', 'ipv4_udp'):
                key = f'{basis}_{suffix}'
                baseline = hc_stats[key]
                candidate = sc_stats[key]
                row[key] = {'hc': baseline, 'sc': candidate, 'limit': 1.5 * baseline,
                            'sc_over_hc': candidate / baseline if baseline else None}
            return row

        result[name] = ratios(hc_window['total'], sc_window['total'])
        result[name]['flows'] = {f: ratios(hc_window['flows'][f], sc_window['flows'][f]) for f in FLOWS}
    return result


parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('hc', type=Path)
parser.add_argument('sc', type=Path)
parser.add_argument('--exclude-hc', action='append', default=[])
parser.add_argument('--out', type=Path)
args = parser.parse_args()
hc = summarize(args.hc, args.exclude_hc)
sc = summarize(args.sc, [])
summary = {'hc_run': args.hc.name, 'sc_run': args.sc.name, 'hc_excluded': args.exclude_hc,
           'hc': hc, 'sc': sc, 'comparison': compare(hc, sc)}
if args.out:
    args.out.write_text(json.dumps(summary, indent=2) + '\n', encoding='utf-8')
print(json.dumps(summary['comparison'], indent=2))
