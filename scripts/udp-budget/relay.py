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
parser.add_argument('--separate-fronts', action='store_true', help='bind one explicit role port per client')
args = parser.parse_args()
if not 0 <= args.jitter_ms <= args.delay_ms <= 1000 or not 0 <= args.loss < 1:
    parser.error('expected 0 <= jitter <= delay <= 1000 ms and 0 <= loss < 1')
base = args.directory
loopback = '127.0.0.1'
selector = selectors.DefaultSelector()
fronts = {}
for role in ('host', 'guest') if args.separate_fronts else ('shared',):
    front = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    front.bind((loopback, 0))
    fronts[front] = role
    selector.register(front, selectors.EVENT_READ)
peers = {}
current_by_role = {}
retired_clients = set()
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
    'separate_fronts': args.separate_fronts,
}))
with (base / 'udp.csv').open('w', encoding='utf-8', buffering=1) as attempted, \
        (base / 'udp-disposition.csv').open('w', encoding='utf-8', buffering=1) as disposition:
    attempted.write('unix_ns,direction,peer,udp_payload_bytes\n')
    disposition.write('arrival_unix_ns,forward_unix_ns,direction,peer,udp_payload_bytes,dropped,scheduled_delay_ms,reason\n')

    def discard(row, reason):
        _, _, _, _, data, arrived, direction, peer, delay = row
        disposition.write(f'{arrived},,{direction},{peer},{len(data)},1,{delay:.4f},{reason}\n')
    listening = {role: front.getsockname()[1] for front, role in fronts.items()}
    if args.separate_fronts:
        ready = base / 'relay-ports.json'
        temporary = ready.with_suffix('.tmp')
        temporary.write_text(json.dumps(listening))
        temporary.replace(ready)
    else:
        (base / 'relay.ready').write_text(str(listening['shared']))
    while not (base / 'relay.stop').exists():
        clock = time.monotonic_ns()
        while pending and pending[0][0] <= clock:
            row = heapq.heappop(pending)
            _, _, output, address, data, arrived, direction, peer, delay = row
            try:
                if address is None:
                    output.send(data)
                else:
                    output.sendto(data, address)
            except (ConnectionResetError, ConnectionRefusedError):
                discard(row, 'endpoint-closed')
            else:
                disposition.write(f'{arrived},{time.time_ns()},{direction},{peer},{len(data)},0,{delay:.4f},\n')
            clock = time.monotonic_ns()
        timeout = min(.05, max(0, pending[0][0] - clock) / 1e9) if pending else .05
        for key, _ in selector.select(timeout=timeout):
            if key.fileobj.fileno() < 0:
                continue
            try:
                data, sender = key.fileobj.recvfrom(65535)
            except (ConnectionResetError, ConnectionRefusedError):
                # Windows can surface an ICMP port-unreachable as a UDP reset.
                continue
            arrived = time.time_ns()
            if key.fileobj in fronts:
                front = key.fileobj
                role = fronts[front]
                client = front, sender
                if client in retired_clients:
                    attempted.write(f'{arrived},up,{role},{len(data)}\n')
                    disposition.write(f'{arrived},,up,{role},{len(data)},1,0,retired-client\n')
                    continue
                if client not in peers:
                    if role == 'shared' and len(peers) >= 2:
                        raise RuntimeError(f'unexpected third client {sender}')
                    peer = ('host' if not peers else 'guest') if role == 'shared' else role
                    if role != 'shared' and (old := current_by_role.get(peer)) is not None:
                        old_socket, _ = peers.pop(old)
                        selector.unregister(old_socket)
                        retired_clients.add(old)
                        # Queued traffic for a retired client must never reach its replacement.
                        kept = []
                        for row in pending:
                            if row[2] is old_socket or (row[2] is old[0] and row[3] == old[1]):
                                discard(row, 'retired-client')
                            else:
                                kept.append(row)
                        pending[:] = kept
                        heapq.heapify(pending)
                        old_socket.close()
                    backend = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
                    backend.bind((loopback, 0))
                    backend.connect((loopback, args.target))
                    peers[client] = backend, peer
                    current_by_role[peer] = client
                    selector.register(backend, selectors.EVENT_READ, (front, sender, peer))
                output, peer = peers[client]
                address = None
                direction = 'up'
            else:
                output, address, peer = key.data
                direction = 'down'
            attempted.write(f'{arrived},{direction},{peer},{len(data)}\n')
            rng = random_by_flow[peer, direction]
            if rng.random() < args.loss:
                disposition.write(f'{arrived},,{direction},{peer},{len(data)},1,0,simulated-loss\n')
            else:
                delay = args.delay_ms + rng.uniform(-args.jitter_ms, args.jitter_ms)
                sequence += 1
                heapq.heappush(pending, (time.monotonic_ns() + int(delay * 1e6), sequence,
                                         output, address, data, arrived, direction, peer, delay))
    for row in pending:
        discard(row, 'relay-stopped')
    (base / 'relay.peers.json').write_text(json.dumps({role: address[1] for (_, address), (_, role) in peers.items()}))