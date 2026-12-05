import argparse
import heapq
import json
import pathlib
import random
import selectors
import socket
import time

parser = argparse.ArgumentParser()
parser.add_argument('target', type=int)
parser.add_argument('directory', type=pathlib.Path)
parser.add_argument('--delay-ms', type=float, default=40)
parser.add_argument('--jitter-ms', type=float, default=10)
parser.add_argument('--loss', type=float, default=0.01)
parser.add_argument('--seed', type=int, default=410581)
args = parser.parse_args()
if not 0 <= args.jitter_ms <= args.delay_ms <= 1000 or not 0 <= args.loss < 1:
    parser.error('expected 0 <= jitter <= delay <= 1000 ms and 0 <= loss < 1')
base = args.directory
loopback = '127.0.0.1'
selector = selectors.DefaultSelector()
front = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
front.bind((loopback, 0))
selector.register(front, selectors.EVENT_READ)
peers = {}
# Give each flow an independent, repeatable loss and delay draw sequence.
random_by_flow = {(peer, direction): random.Random(args.seed + 2 * i + j)
                  for i, peer in enumerate(('host', 'guest'))
                  for j, direction in enumerate(('up', 'down'))}
pending = []
sequence = 0
(base / 'relay.conditions.json').write_text(json.dumps({
    'delay_ms_one_way': args.delay_ms,
    'uniform_jitter_ms_one_way': args.jitter_ms,
    'loss_probability': args.loss,
    'seed': args.seed,
}))
with (base / 'udp.csv').open('w', encoding='utf-8', buffering=1) as attempted, \
        (base / 'udp-disposition.csv').open('w', encoding='utf-8', buffering=1) as disposition:
    attempted.write('unix_ns,direction,peer,udp_payload_bytes\n')
    disposition.write('arrival_unix_ns,forward_unix_ns,direction,peer,udp_payload_bytes,dropped,scheduled_delay_ms\n')
    (base / 'relay.ready').write_text(str(front.getsockname()[1]))
    while not (base / 'relay.stop').exists():
        clock = time.monotonic_ns()
        while pending and pending[0][0] <= clock:
            _, _, output, address, data, arrived, direction, peer, delay = heapq.heappop(pending)
            if address is None:
                output.send(data)
            else:
                output.sendto(data, address)
            disposition.write(f'{arrived},{time.time_ns()},{direction},{peer},{len(data)},0,{delay:.4f}\n')
            clock = time.monotonic_ns()
        timeout = min(.05, max(0, pending[0][0] - clock) / 1e9) if pending else .05
        for key, _ in selector.select(timeout=timeout):
            data, sender = key.fileobj.recvfrom(65535)
            arrived = time.time_ns()
            if key.fileobj is front:
                if sender not in peers:
                    if len(peers) >= 2:
                        raise RuntimeError(f'unexpected third client {sender}')
                    backend = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
                    backend.bind((loopback, 0))
                    backend.connect((loopback, args.target))
                    peer = 'host' if not peers else 'guest'
                    peers[sender] = backend, peer
                    selector.register(backend, selectors.EVENT_READ, (sender, peer))
                output, peer = peers[sender]
                address = None
                direction = 'up'
            else:
                output = front
                address, peer = key.data
                direction = 'down'
            attempted.write(f'{arrived},{direction},{peer},{len(data)}\n')
            rng = random_by_flow[peer, direction]
            if rng.random() < args.loss:
                disposition.write(f'{arrived},,{direction},{peer},{len(data)},1,0\n')
            else:
                delay = args.delay_ms + rng.uniform(-args.jitter_ms, args.jitter_ms)
                sequence += 1
                heapq.heappush(pending, (time.monotonic_ns() + int(delay * 1e6), sequence,
                                         output, address, data, arrived, direction, peer, delay))
    (base / 'relay.peers.json').write_text(json.dumps({role: address[1] for address, (_, role) in peers.items()}))