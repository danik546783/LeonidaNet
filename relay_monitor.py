"""User-mode UDP front end for the bundled IPv4 MYRL relay."""

import json
import selectors
import socket
import struct
import subprocess
import time
from contextlib import ExitStack
from dataclasses import dataclass


PEER_TIMEOUT = 25
STATUS_MAGIC = b'LNET_STAT'
STATUS_QUERY = struct.Struct('!9sQ')


def kind(data):
    if (len(data) >= 8 and data[:5] == b"MYRL\x01"
            and int.from_bytes(data[6:8], "little") == len(data) - 8):
        return data[5]
    return 0


@dataclass
class Channel:
    sock: socket.socket
    address: tuple
    last_seen: float
    request: tuple = ()


class Membership:
    def __init__(self):
        self.peers = {}

    def request(self, channel, data):
        op = kind(data)
        if op == 1 and len(data) >= 16 and len(data) == 16 + data[13]:
            channel.request = (2, int.from_bytes(data[8:12], "little"), b"")
        elif op == 3 and len(data) >= 24 and len(data) == 24 + data[15]:
            channel.request = (4, int.from_bytes(data[16:20], "little"), data[8:14])
        elif (op == 8 and len(data) == 20) or (op == 6 and len(data) > 24):
            peer = int.from_bytes(data[16:20], "little")
            previous = self.peers.get(peer)
            if previous and previous[:2] == (data[8:14], channel.address):
                if op == 8:
                    del self.peers[peer]
                else:
                    self.peers[peer] = (previous[0], channel.address, time.time())

    def reply(self, channel, data, now):
        op = kind(data)
        code = data[8:14]
        if op == 9:
            channel.request = ()
        if len(code) != 6 or not code.isalnum():
            return
        if op == 7 and len(data) == 24:
            peer = int.from_bytes(data[16:20], "little")
            # Only a successfully registered session can renew its membership.
            previous = self.peers.get(peer)
            if not previous or previous[:2] != (code, channel.address):
                return
        elif ((op == 2 and len(data) == 36)
              or (op == 4 and len(data) >= 40 and len(data) == 40 + 52 * data[15])):
            if not channel.request:
                return
            expected, peer, requested_code = channel.request
            if op != expected or (requested_code and requested_code != code):
                return
            channel.request = ()
        else:
            return
        if peer:
            self.peers[peer] = (code, channel.address, now)

    def snapshot(self, now):
        self.peers = {peer: record for peer, record in self.peers.items()
                      if 0 <= now - record[2] < PEER_TIMEOUT}
        return {peer: [code.decode("ascii").upper(), seen]
                for peer, (code, _, seen) in self.peers.items()}


def public_endpoints(data, clients):
    """Keep the original client's IPv4 address in MYRL NAT introductions."""
    op = kind(data)
    if op == 2 and len(data) == 36:
        offsets = [16]
    elif op == 4 and len(data) >= 40 and len(data) == 40 + 52 * data[15]:
        offsets = [20, *range(48, len(data), 52)]
    elif op == 5 and len(data) == 68:
        offsets = [24]
    else:
        return data
    result = bytearray(data)
    for offset in offsets:
        if data[offset] != 4 or data[offset + 4:offset + 8] != b"\x7f\0\0\1":
            continue
        client = clients.get(int.from_bytes(data[offset + 2:offset + 4], "little"))
        if client:
            address, port = client
            struct.pack_into("<H4s", result, offset + 2, port, socket.inet_aton(address))
    return result


def serve(executable, port, publish, *, backend_port=None):
    backend = ("127.0.0.1", backend_port or port + 10000)
    channels, clients = {}, {}
    members = Membership()
    with ExitStack() as stack:
        front = stack.enter_context(socket.socket(socket.AF_INET, socket.SOCK_DGRAM))
        front.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        front.bind(("0.0.0.0", port))
        selector = stack.enter_context(selectors.DefaultSelector())
        selector.register(front, selectors.EVENT_READ)
        relay = subprocess.Popen([executable, "--bind", "%s:%d" % backend, "--peer-timeout-secs",
                                  str(PEER_TIMEOUT), "--metrics-interval-secs", "0"],
                                 stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                 creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            line = relay.stdout.readline()
            if b"listening on " not in line:
                raise OSError("Relay startup failed: " + line.decode(errors="replace").strip())
            next_sample = 0
            while relay.poll() is None:
                now = time.monotonic()
                if now >= next_sample:
                    publish(members.snapshot(time.time()))
                    for address, channel in list(channels.items()):
                        if now - channel.last_seen >= PEER_TIMEOUT + 5:
                            clients.pop(channel.sock.getsockname()[1])
                            selector.unregister(channel.sock)
                            channel.sock.close()
                            del channels[address]
                    next_sample = now + 2
                for key, _ in selector.select(max(0, next_sample - now)):
                    try:
                        if key.fileobj is front:
                            data, address = front.recvfrom(65535)
                            if data.startswith(STATUS_MAGIC):
                                if len(data) == STATUS_QUERY.size:
                                    _, request_id = STATUS_QUERY.unpack(data)
                                    peers = members.snapshot(time.time())
                                    response = dict(request_id=request_id, players=len(peers), max_players=15,
                                                    rooms=sorted({code for code, _ in peers.values()}))
                                    front.sendto(json.dumps(response, separators=(",", ":")).encode(), address)
                                continue
                            channel = channels.get(address)
                            if channel is None:
                                # Windows select() has a 512-socket limit.
                                if len(channels) >= 500 or not kind(data):
                                    continue
                                sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
                                try:
                                    sock.connect(backend)
                                    channel = Channel(sock, address, now)
                                    selector.register(sock, selectors.EVENT_READ, channel)
                                except OSError:
                                    sock.close()
                                    raise
                                channels[address] = channel
                                clients[sock.getsockname()[1]] = address
                            channel.last_seen = time.monotonic()
                            members.request(channel, data)
                            channel.sock.send(data)
                        else:
                            channel = key.data
                            data = channel.sock.recv(65535)
                            members.reply(channel, data, time.time())
                            front.sendto(public_endpoints(data, clients), channel.address)
                    except ConnectionResetError:
                        # Windows reports an ICMP port-unreachable on the next UDP read.
                        continue
        finally:
            relay.terminate()
            relay.wait()
            relay.stdout.close()
            for channel in channels.values():
                channel.sock.close()
