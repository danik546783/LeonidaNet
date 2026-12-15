#!/usr/bin/env python3
"""MYRL v1 PING/PONG probe for LeonidaNet relays.

Usage:
  python3 probe_relay.py [host ...]        # default: 127.0.0.1
  python3 probe_relay.py 82.24.145.109     # external check
Ports probed: 27019, 27020, 27021. Exit code 0 if all targets answer PONG.
"""
import socket
import sys
import time

MAGIC = b"MYRL"
KIND_PING = 14
KIND_PONG = 15


def build_ping(nonce: int) -> bytes:
    # header: magic(4) ver(1) kind(1) len(2 LE) = 8 bytes; payload: nonce u32 + client_ms u64
    return MAGIC + bytes([1, KIND_PING, 12, 0]) + nonce.to_bytes(4, "little") + int(time.time() * 1000).to_bytes(8, "little")


def probe(host: str, port: int, timeout: float = 3.0):
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.settimeout(timeout)
    try:
        t0 = time.monotonic()
        s.sendto(build_ping(1), (host, port))
        data, _ = s.recvfrom(200)
        rtt = (time.monotonic() - t0) * 1000
        if len(data) >= 6 and data[:4] == MAGIC and data[5] == KIND_PONG:
            return True, rtt
        return False, rtt
    except socket.timeout:
        return False, -1.0
    finally:
        s.close()


def main() -> int:
    hosts = sys.argv[1:] or ["127.0.0.1"]
    ok_all = True
    for host in hosts:
        for port in (27019, 27020, 27021):
            ok, rtt = probe(host, port)
            ok_all &= ok
            tag = "PONG" if ok else ("TIMEOUT" if rtt < 0 else "BAD_REPLY")
            print(f"{host}:{port} {tag} rtt={rtt:.1f}ms" if ok else f"{host}:{port} {tag}")
    return 0 if ok_all else 1


if __name__ == "__main__":
    sys.exit(main())