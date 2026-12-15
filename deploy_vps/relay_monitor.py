#!/usr/bin/env python3
"""LeonidaNet relay monitor — read-only health-лог и авто-restart для 3 релеев.

Запускается как systemd-сервис (leonida-relay-monitor.service) на том же VPS.
Протокол пробы: MYRL v1 PING (kind=14, payload nonce u32 + client_ms u64 LE) —
тот же статус-пакет, что у лаунчера (src/LeonidaNet.Core/Net/RelayProbe.cs).
Реальный menyoo-relay игнорирует не-протокольные пакеты (LNPING), поэтому проба
обязана быть валидным MYRL-пакетом; ответ PONG (kind=15) = релеи живы.
Пиры НЕ регистрируются.

Логика:
  * каждые PROBE_INTERVAL сек — проба 127.0.0.1:27019/27020/27021;
  * раз в LOG_EVERY_SEC — сводная строка (online/RTT avg/max, пакеты);
  * 3 подряд неудачные пробы -> systemctl restart leonidanet-relay@<port>,
    счётчик сбрасывается, действие пишется в лог;
  * лог самобритвенно усекается при превышении LOG_MAX_BYTES.

Только stdlib. Python 3.8+.
"""
from __future__ import annotations

import os
import socket
import struct
import subprocess
import time

PORTS = (27019, 27020, 27021)
PROBE_TARGET = "127.0.0.1"
PROBE_INTERVAL = 2.0
PROBE_TIMEOUT = 0.7
# MYRL v1 PING: magic "MYRL" + ver=1 + kind=14 + payload_len=12 (u16 LE).
# Реальный menyoo-relay игнорирует не-протокольные пакеты, поэтому проба — валидный MYRL PING.
MYRL_PING_HEADER = b"MYRL" + bytes([1, 14]) + struct.pack("<H", 12)
LOG_PATH = os.environ.get("LEONIDA_RELAY_MONITOR_LOG", "/var/log/leonida-relay-monitor.log")
LOG_EVERY_SEC = 60
LOG_MAX_BYTES = 2 * 1024 * 1024
FAIL_RESTART_THRESHOLD = 3


def log(line: str) -> None:
    ts = time.strftime("%Y-%m-%d %H:%M:%S", time.localtime())
    try:
        if os.path.exists(LOG_PATH) and os.path.getsize(LOG_PATH) > LOG_MAX_BYTES:
            with open(LOG_PATH, "rb") as f:
                tail = f.read(LOG_MAX_BYTES // 2)
            with open(LOG_PATH, "wb") as f:
                f.write(tail)
        with open(LOG_PATH, "a", encoding="utf-8") as f:
            f.write(f"[{ts}] {line}\n")
    except OSError:
        pass


def probe(port: int, seq: int) -> float | None:
    """Вернуть RTT мс или None, если ответа не было."""
    # MYRL v1 PING: header + nonce u32 + client_ms u64 (LE); пиры не регистрируются
    payload = MYRL_PING_HEADER + struct.pack("<I", seq & 0xFFFFFFFF) + struct.pack(
        "<Q", int(time.time() * 1000)
    )
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.settimeout(PROBE_TIMEOUT)
            t0 = time.monotonic()
            s.sendto(payload, (PROBE_TARGET, port))
            s.recvfrom(2048)
            return (time.monotonic() - t0) * 1000.0
    except (socket.timeout, OSError):
        return None


def restart_service(port: int) -> None:
    unit = f"leonidanet-relay@{port}.service"
    log(f"ACTION restart {unit} (3 consecutive probe failures)")
    try:
        subprocess.run(["systemctl", "restart", unit], check=False,
                       capture_output=True, timeout=30)
    except (OSError, subprocess.TimeoutExpired) as exc:
        log(f"ACTION restart FAILED: {exc}")


def main() -> None:
    log(f"monitor started (ports={','.join(map(str, PORTS))}, "
        f"interval={PROBE_INTERVAL}s)")
    seq = 0
    fails = {p: 0 for p in PORTS}
    window: dict[int, list[float]] = {p: [] for p in PORTS}
    last_summary = 0.0
    while True:
        now = time.time()
        for port in PORTS:
            seq += 1
            rtt = probe(port, seq)
            if rtt is None:
                fails[port] += 1
                if fails[port] >= FAIL_RESTART_THRESHOLD:
                    restart_service(port)
                    fails[port] = 0
            else:
                fails[port] = 0
                window[port].append(rtt)
        if now - last_summary >= LOG_EVERY_SEC:
            last_summary = now
            parts = []
            for port in PORTS:
                rs = window[port]
                if rs:
                    parts.append(
                        f"{port}:ok n={len(rs)} avg={sum(rs)/len(rs):.1f}ms "
                        f"max={max(rs):.1f}ms"
                    )
                else:
                    parts.append(f"{port}:DOWN")
                window[port] = []
            log("summary " + " | ".join(parts))
        time.sleep(PROBE_INTERVAL)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        log("monitor stopped")