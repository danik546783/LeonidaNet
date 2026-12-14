#!/usr/bin/env python3
"""fake_client.py — LeonidaNet консольный бот-тестировщик (ROADMAP §5.1).

Имитирует 1–5 виртуальных игроков по протоколу menyoo-mp-proto:
  * MYCP v3 (магия b"MYCP", версия 3): HELLO (kind 1), STATE (kind 2, 160 B),
    BYE (kind 3), EVENT (kind 4), CHAT (kind 9);
  * MYRL v1 (магия b"MYRL", версия 1): JOIN_ROOM (kind 3), HEARTBEAT (kind 7),
    LEAVE_ROOM (kind 8), PING (kind 14) — для relay-режима.

Байтовые смещения и guard-правила взяты из C99-заголовка
  _ref_repos/menyoo-dx12/crates/menyoo-mp-proto/include/menyoo_mp_proto.h
  (byte-for-byte ABI-совместимость с Rust-крейтом menyoo-mp-proto).

Только стандартная библиотека: asyncio, socket, struct, argparse, math, random.

Пример запуска:
  python tools/fake_client.py --host 127.0.0.1 --port 27025 --count 3
  python tools/fake_client.py --mode relay --port 27019 --room K7M9P2 --count 5 --cheat-test
"""

from __future__ import annotations

import argparse
import asyncio
import math
import random
import struct
import sys
import time
from typing import Optional, Sequence, Tuple

# =========================================================================
# Протокольные константы (menyoo_mp_proto.h)
# =========================================================================

MYCP_MAGIC = b"MYCP"
MYCP_PROTO_VER = 3
MYRL_MAGIC = b"MYRL"
MYRL_PROTO_VER = 1

# MYCP v3 packet kinds (1..=10)
MYCP_PKT_HELLO = 1
MYCP_PKT_STATE = 2
MYCP_PKT_BYE = 3
MYCP_PKT_EVENT = 4
MYCP_PKT_CHAT = 9

# MYCP v3 event sub-kinds (PKT_EVENT)
MYCP_EVT_WEAPON_SHOT = 1
MYCP_EVT_EXPLOSION = 2
MYCP_EVT_QUICK_CHAT = 3
MYCP_EVT_TELEPORT_INVITE = 4
MYCP_EVT_DAMAGE_HIT = 5
MYCP_EVT_EMOTE_TRIGGER = 6
MYCP_EVT_SUMMON_ALL = 7

# MYRL v1 message kinds
MYRL_MSG_CREATE_ROOM = 1
MYRL_MSG_JOIN_ROOM = 3
MYRL_MSG_ROOM_JOINED = 4
MYRL_MSG_PEER_INTRO = 5
MYRL_MSG_RELAY_FORWARD = 6
MYRL_MSG_HEARTBEAT = 7
MYRL_MSG_LEAVE_ROOM = 8
MYRL_MSG_ROOM_ERROR = 9
MYRL_MSG_PING = 14
MYRL_MSG_PONG = 15

# Platform tags
MYCP_PLATFORM_UNKNOWN = 0
MYCP_PLATFORM_PC_WINDOWS = 1

# Limits & caps
MYCP_STATE_PACKET_SIZE = 160
MYCP_MAX_UDP_PAYLOAD = 1200
MYCP_MAX_WORLD_COORD = 100000.0
MYCP_MAX_WORLD_VEL = 1000.0
MYCP_MAX_CHAT_NAME_BYTES = 24
MYCP_MAX_CHAT_TEXT_BYTES = 120
MYRL_MAX_RELAY_NAME_BYTES = 23
MYRL_HEADER_SIZE = 8

# Action flags (локомоция)
MYCP_ACT_WALK = 1 << 0

ROOM_CODE_ALPHABET = (
    "ABCDEFGH" "JKLMN" "PQRSTUVWXYZ" "23456789"
)

# Дом Jason по умолчанию — спавн хаб-точки (координаты хабов задаёт сервер в
# KV `hubs`; для локального теста переопределяется флагом --spawn).
DEFAULT_SPAWN: Tuple[float, float, float] = (0.0, 0.0, 0.0)
DEFAULT_RADIUS = 15.0  # метры, радиус круга вокруг спавна
DEFAULT_SPEED = 1.5    # м/с, «пешком по кругу»


# =========================================================================
# Побайтовые примитивы (little-endian, как mycp_put_*_le в C-заголовке)
# =========================================================================

def put_u16(buf: bytearray, off: int, value: int) -> None:
    struct.pack_into("<H", buf, off, value & 0xFFFF)


def put_u32(buf: bytearray, off: int, value: int) -> None:
    struct.pack_into("<I", buf, off, value & 0xFFFFFFFF)


def put_u64(buf: bytearray, off: int, value: int) -> None:
    struct.pack_into("<Q", buf, off, value & 0xFFFFFFFFFFFFFFFF)


def put_i8(buf: bytearray, off: int, value: int) -> None:
    struct.pack_into("<b", buf, off, value)


def put_f32(buf: bytearray, off: int, value: float) -> None:
    struct.pack_into("<f", buf, off, value)


def get_u16(buf: bytes, off: int) -> int:
    return struct.unpack_from("<H", buf, off)[0]


def get_u32(buf: bytes, off: int) -> int:
    return struct.unpack_from("<I", buf, off)[0]


def get_u64(buf: bytes, off: int) -> int:
    return struct.unpack_from("<Q", buf, off)[0]


def get_i8(buf: bytes, off: int) -> int:
    return struct.unpack_from("<b", buf, off)[0]


def get_f32(buf: bytes, off: int) -> float:
    return struct.unpack_from("<f", buf, off)[0]


def f32_is_finite(value: float) -> bool:
    """Аналог mycp_f32_is_finite: отбрасывает NaN и ±Inf (IEEE-754 bitmask)."""
    bits = struct.unpack("<I", struct.pack("<f", value))[0]
    return (bits & 0x7F800000) != 0x7F800000


def is_valid_pos3(pos: Sequence[float]) -> bool:
    """mycp_is_valid_pos3: finite + |coord| < MYCP_MAX_WORLD_COORD."""
    return (
        all(f32_is_finite(v) for v in pos)
        and all(abs(v) < MYCP_MAX_WORLD_COORD for v in pos)
    )


def is_valid_vel3(vel: Sequence[float]) -> bool:
    """mycp_is_valid_vel3: finite + |vel| < MYCP_MAX_WORLD_VEL."""
    return (
        all(f32_is_finite(v) for v in vel)
        and all(abs(v) < MYCP_MAX_WORLD_VEL for v in vel)
    )


def room_char_valid(ch: str) -> bool:
    return ch in ROOM_CODE_ALPHABET


def room_code_is_valid_raw(code: bytes) -> bool:
    return len(code) == 6 and all(chr(b) in ROOM_CODE_ALPHABET for b in code)


def room_code_parse(text: str) -> Optional[bytes]:
    """Аналог myrl_room_code_parse: «k7m-9p2» / «K7M9P2» → 6 валидных байт."""
    out = bytearray()
    for ch in text:
        if ch in "- \t\r\n":
            continue
        c = ch.upper()
        if not room_char_valid(c) or len(out) >= 6:
            return None
        out.append(ord(c))
    return bytes(out) if len(out) == 6 else None


def random_room_code(rng: random.Random) -> bytes:
    return "".join(rng.choice(ROOM_CODE_ALPHABET) for _ in range(6)).encode("ascii")


# =========================================================================
# MYCP v3: фиксированный 160-байтовый пакет HELLO / STATE / BYE
#
# Раскладка (menyoo_mp_proto.h: mycp_state_encode / mycp_state_decode):
#   [0..4)   magic "MYCP"          [4]      version = 3
#   [5]      kind (1/2/3)          [6..8)   flags u16
#   [8..12)  peer_id u32           [12..24) name (12 B, NUL-pad)
#   [24..32) ped_model u64
#   [32..44) pos f32×3             [44..56) vel f32×3
#   [56..60) heading_deg f32       [60..68) veh_model u64
#   [68..80) veh_pos f32×3         [80..84) veh_heading f32
#   [84..88) weapon_hash u32       [88..92) weather_id i32
#   [92]     hour                  [93]     minute
#   [94..96) seq u16               [96..98) veh_pitch_q i16
#   [98..100) veh_roll_q i16       [100..103) veh_rgb 3 B
#   [103]    seat_idx i8           [104..108) ride_host_peer_id u32
#   [108..110) action_flags u16    [110]     health_pct u8
#   [111]    has_veh_rgb u8        [112..124) aim_pos f32×3
#   [124..128) tx_stamp_ms u32     [128]     platform u8
#   [129]    stance u8             [130..132) veh_steer_rad_q i16
#   [132]    veh_throttle_brake i8 [133]     protag_slot u8
#   [134..136) veh_flags u16       [136]     armor_pct u8
#   [137]    wanted_level u8       [138..140) state_bag_rev u16
#   [140..144) walk_arch_hash u32  [144..150) room_code 6 B
#   [150..152) veh_yaw_rate_q i16  [152..158) ragdoll_vel_q i16×3
#   [158]    door_mask u8          [159]     tire_burst_mask u8
# =========================================================================

def encode_state_packet(
    kind: int,
    peer_id: int,
    name: str,
    pos: Sequence[float],
    vel: Sequence[float],
    heading_deg: float = 0.0,
    seq: int = 0,
    *,
    platform: int = MYCP_PLATFORM_PC_WINDOWS,
    room_code: bytes = b"\x00" * 6,
    health: int = 100,
    armor: int = 100,
    hour: int = 12,
    minute: int = 0,
    tx_stamp_ms: int = 0,
    action_flags: int = MYCP_ACT_WALK,
    stance: int = 0,
    ped_model: int = 0,
    flags: int = 0,
) -> bytes:
    """Сборка 160-байтового пакета HELLO/STATE/BYE по смещениям C-заголовка."""
    if kind not in (MYCP_PKT_HELLO, MYCP_PKT_STATE, MYCP_PKT_BYE):
        raise ValueError(f"недопустимый kind фиксированного пакета: {kind}")
    if len(room_code) != 6:
        raise ValueError("room_code должен быть ровно 6 байт")
    buf = bytearray(MYCP_STATE_PACKET_SIZE)
    buf[0:4] = MYCP_MAGIC
    buf[4] = MYCP_PROTO_VER
    buf[5] = kind
    put_u16(buf, 6, flags)
    put_u32(buf, 8, peer_id)
    buf[12:24] = name.encode("utf-8")[:12].ljust(12, b"\x00")
    put_u64(buf, 24, ped_model)
    for i in range(3):
        put_f32(buf, 32 + i * 4, pos[i])
        put_f32(buf, 44 + i * 4, vel[i])
    put_f32(buf, 56, heading_deg)
    struct.pack_into("<i", buf, 88, -1)              # weather_id = -1
    buf[92] = min(hour, 23)
    buf[93] = min(minute, 59)
    put_u16(buf, 94, seq & 0xFFFF)
    put_i8(buf, 103, -1)                            # seat_idx = -1 (пешком)
    put_u16(buf, 108, action_flags & 0xFFFF)
    buf[110] = min(max(health, 0), 100)
    put_u32(buf, 124, tx_stamp_ms & 0xFFFFFFFF)
    buf[128] = platform
    buf[129] = min(max(stance, 0), 2)               # MYCP_STANCE_PRONE = 2
    put_u16(buf, 138, 0)                            # state_bag_rev
    buf[144:150] = room_code
    return bytes(buf)


def decode_state_packet(buf: bytes) -> dict:
    """Разбор + guard-проверки аналога mycp_state_decode. Кидает ValueError."""
    if len(buf) < MYCP_STATE_PACKET_SIZE or len(buf) > MYCP_MAX_UDP_PAYLOAD:
        raise ValueError("неверная длина фиксированного пакета")
    if buf[0:4] != MYCP_MAGIC:
        raise ValueError("неверная магия MYCP")
    if buf[4] != MYCP_PROTO_VER:
        raise ValueError("неверная версия MYCP")
    kind = buf[5]
    if kind not in (MYCP_PKT_HELLO, MYCP_PKT_STATE, MYCP_PKT_BYE):
        raise ValueError(f"пакет kind={kind} не является HELLO/STATE/BYE")
    pos = [get_f32(buf, 32 + i * 4) for i in range(3)]
    vel = [get_f32(buf, 44 + i * 4) for i in range(3)]
    heading = get_f32(buf, 56)
    room_code = bytes(buf[144:150])
    if room_code != b"\x00" * 6 and not room_code_is_valid_raw(room_code):
        raise ValueError("невалидный room_code в STATE")
    if not is_valid_pos3(pos):
        raise ValueError("позиция отклонена guard-правилом (finite/|c|<100000)")
    if not is_valid_vel3(vel):
        raise ValueError("скорость отклонена guard-правилом (finite/|v|<1000)")
    if not f32_is_finite(heading):
        raise ValueError("heading не finite")
    return {
        "kind": kind,
        "flags": get_u16(buf, 6),
        "peer_id": get_u32(buf, 8),
        "name": buf[12:24].split(b"\x00")[0].decode("utf-8", "replace"),
        "ped_model": get_u64(buf, 24),
        "pos": pos,
        "vel": vel,
        "heading_deg": heading,
        "seq": get_u16(buf, 94),
        "health": buf[110],
        "tx_stamp_ms": get_u32(buf, 124),
        "platform": buf[128],
        "room_code": room_code,
    }


# =========================================================================
# MYCP v3: EVENT (kind 4)
#   Header: magic4 [0..4) + ver [4] + kind [5] + evt_kind [6] + peer_id u32 [8..12)
# =========================================================================

def encode_event(
    evt_kind: int,
    peer_id: int,
    *,
    pos: Optional[Sequence[float]] = None,
    tag: int = 0,
    anim_id: int = 0,
    start: Optional[Sequence[float]] = None,
    end: Optional[Sequence[float]] = None,
    weapon_hash: int = 0,
) -> bytes:
    buf = bytearray(MYCP_MAX_UDP_PAYLOAD)
    buf[0:4] = MYCP_MAGIC
    buf[4] = MYCP_PROTO_VER
    buf[5] = MYCP_PKT_EVENT
    buf[6] = evt_kind
    put_u32(buf, 8, peer_id)
    if evt_kind == MYCP_EVT_EMOTE_TRIGGER:
        put_u16(buf, 12, anim_id & 0xFFFF)
        return bytes(buf[:14])
    if evt_kind == MYCP_EVT_EXPLOSION:
        if pos is None:
            raise ValueError("для EXPLOSION нужны pos")
        if not is_valid_pos3(pos):
            raise ValueError("позиция взрыва не проходит guard")
        for i in range(3):
            put_f32(buf, 12 + i * 4, pos[i])
        put_u32(buf, 24, tag)
        return bytes(buf[:28])
    if evt_kind == MYCP_EVT_WEAPON_SHOT:
        if start is None or end is None:
            raise ValueError("для WEAPON_SHOT нужны start/end")
        for i in range(3):
            put_f32(buf, 12 + i * 4, start[i])
            put_f32(buf, 24 + i * 4, end[i])
        put_u32(buf, 36, weapon_hash)
        return bytes(buf[:40])
    raise ValueError(f"неподдерживаемый sub-kind события: {evt_kind}")


def decode_event(buf: bytes) -> dict:
    if len(buf) < 12 or buf[0:4] != MYCP_MAGIC or buf[4] != MYCP_PROTO_VER:
        raise ValueError("неверный EVENT-пакет")
    if buf[5] != MYCP_PKT_EVENT:
        raise ValueError("ожидался PKT_EVENT")
    evt_kind = buf[6]
    peer_id = get_u32(buf, 8)
    result: dict = {"evt_kind": evt_kind, "peer_id": peer_id}
    if evt_kind == MYCP_EVT_EMOTE_TRIGGER:
        if len(buf) < 14:
            raise ValueError("короткий EMOTE_TRIGGER")
        result["anim_id"] = get_u16(buf, 12)
    elif evt_kind == MYCP_EVT_EXPLOSION:
        if len(buf) < 28:
            raise ValueError("короткий EXPLOSION")
        result["pos"] = [get_f32(buf, 12 + i * 4) for i in range(3)]
        result["tag"] = get_u32(buf, 24)
        if not is_valid_pos3(result["pos"]):
            raise ValueError("позиция взрыва не проходит guard")
    elif evt_kind == MYCP_EVT_WEAPON_SHOT:
        if len(buf) < 40:
            raise ValueError("короткий WEAPON_SHOT")
        result["start"] = [get_f32(buf, 12 + i * 4) for i in range(3)]
        result["end"] = [get_f32(buf, 24 + i * 4) for i in range(3)]
        result["weapon_hash"] = get_u32(buf, 36)
    else:
        raise ValueError(f"неподдерживаемый sub-kind события: {evt_kind}")
    return result


# =========================================================================
# MYCP v3: CHAT (kind 9)
#   [0..4) magic  [4] ver  [5] kind  [6] platform  [7] flags
#   [8..12) sender_peer_id u32  [12..14) seq u16
#   [14] nlen  [15] tlen  [16..16+nlen) name  [16+nlen..16+nlen+tlen) text
# =========================================================================

def encode_chat(
    sender_peer_id: int,
    name: str,
    text: str,
    seq: int = 0,
    *,
    platform: int = MYCP_PLATFORM_PC_WINDOWS,
    flags: int = 0,
) -> bytes:
    name_b = name.encode("utf-8")
    text_b = text.encode("utf-8")
    if len(name_b) > MYCP_MAX_CHAT_NAME_BYTES:
        raise ValueError("имя длиннее MYCP_MAX_CHAT_NAME_BYTES")
    if len(text_b) == 0 or len(text_b) > MYCP_MAX_CHAT_TEXT_BYTES:
        raise ValueError("текст чата пуст или длиннее MYCP_MAX_CHAT_TEXT_BYTES")
    buf = bytearray(16 + len(name_b) + len(text_b))
    buf[0:4] = MYCP_MAGIC
    buf[4] = MYCP_PROTO_VER
    buf[5] = MYCP_PKT_CHAT
    buf[6] = platform
    buf[7] = flags
    put_u32(buf, 8, sender_peer_id)
    put_u16(buf, 12, seq & 0xFFFF)
    buf[14] = len(name_b)
    buf[15] = len(text_b)
    buf[16:16 + len(name_b)] = name_b
    buf[16 + len(name_b):16 + len(name_b) + len(text_b)] = text_b
    return bytes(buf)


def decode_chat(buf: bytes) -> dict:
    if len(buf) < 16 or buf[0:4] != MYCP_MAGIC or buf[4] != MYCP_PROTO_VER:
        raise ValueError("неверный CHAT-пакет")
    if buf[5] != MYCP_PKT_CHAT:
        raise ValueError("ожидался PKT_CHAT")
    nlen = buf[14]
    tlen = buf[15]
    if tlen == 0 or len(buf) < 16 + nlen + tlen:
        raise ValueError("короткий или пустой CHAT")
    return {
        "platform": buf[6],
        "flags": buf[7],
        "sender_peer_id": get_u32(buf, 8),
        "seq": get_u16(buf, 12),
        "name": buf[16:16 + nlen].decode("utf-8", "replace"),
        "text": buf[16 + nlen:16 + nlen + tlen].decode("utf-8", "replace"),
    }


# =========================================================================
# MYRL v1: заголовок + JOIN_ROOM / HEARTBEAT / LEAVE_ROOM / PING
#   Header: magic "MYRL" [0..4)  ver=1 [4]  msg_kind [5]  payload_len u16 [6..8)
#   JOIN_ROOM payload: room_code[6] +14 platform +15 nlen +16 peer_id u32
#                     +20 lan_port u16 +22 reserved u16 +24 name (всего 16+nlen)
#   HEARTBEAT payload: room_code[6] +14 reserved u16 +16 peer_id +20 tx_stamp (16 B)
#   LEAVE_ROOM payload: room_code[6] +14 reserved u16 +16 peer_id (12 B)
#   PING payload: nonce u32 + client_ms u64 (12 B)
# =========================================================================

def myrl_write_header(msg_kind: int, payload_len: int) -> bytes:
    hdr = bytearray(MYRL_HEADER_SIZE)
    hdr[0:4] = MYRL_MAGIC
    hdr[4] = MYRL_PROTO_VER
    hdr[5] = msg_kind
    struct.pack_into("<H", hdr, 6, payload_len & 0xFFFF)
    return bytes(hdr)


def encode_join_room(
    room_code: bytes,
    peer_id: int,
    name: str,
    *,
    platform: int = MYCP_PLATFORM_PC_WINDOWS,
    local_lan_port: int = 0,
) -> bytes:
    if not room_code_is_valid_raw(room_code):
        raise ValueError("невалидный room_code")
    name_b = name.encode("utf-8")
    nlen = min(len(name_b), MYRL_MAX_RELAY_NAME_BYTES)
    payload = bytearray(16 + nlen)
    payload[0:6] = room_code               # кадр [+8..14)
    payload[6] = platform                  # кадр [+14]
    payload[7] = nlen                      # кадр [+15]
    put_u32(payload, 8, peer_id)           # кадр [+16..20)
    put_u16(payload, 12, local_lan_port)   # кадр [+20..22)
    put_u16(payload, 14, 0)                # кадр [+22..24)
    payload[16:16 + nlen] = name_b[:nlen]  # кадр [+24..)
    return myrl_write_header(MYRL_MSG_JOIN_ROOM, len(payload)) + bytes(payload)


def encode_heartbeat(room_code: bytes, peer_id: int, tx_stamp_ms: int) -> bytes:
    if not room_code_is_valid_raw(room_code):
        raise ValueError("невалидный room_code")
    payload = bytearray(16)
    payload[0:6] = room_code
    put_u16(payload, 6, 0)
    put_u32(payload, 8, peer_id)
    put_u32(payload, 12, tx_stamp_ms & 0xFFFFFFFF)
    return myrl_write_header(MYRL_MSG_HEARTBEAT, len(payload)) + bytes(payload)


def encode_leave_room(room_code: bytes, peer_id: int) -> bytes:
    if not room_code_is_valid_raw(room_code):
        raise ValueError("невалидный room_code")
    payload = bytearray(12)
    payload[0:6] = room_code
    put_u16(payload, 6, 0)
    put_u32(payload, 8, peer_id)
    return myrl_write_header(MYRL_MSG_LEAVE_ROOM, len(payload)) + bytes(payload)


def encode_ping(nonce: int, client_ms: int) -> bytes:
    payload = bytearray(12)
    put_u32(payload, 0, nonce)
    put_u64(payload, 4, client_ms)
    return myrl_write_header(MYRL_MSG_PING, len(payload)) + bytes(payload)


def decode_myrl_header(buf: bytes) -> dict:
    """Аналог myrl_decode_header."""
    if len(buf) < MYRL_HEADER_SIZE or buf[0:4] != MYRL_MAGIC:
        raise ValueError("неверная магия MYRL")
    if buf[4] != MYRL_PROTO_VER:
        raise ValueError("неверная версия MYRL")
    plen = get_u16(buf, 6)
    if len(buf) < MYRL_HEADER_SIZE + plen:
        raise ValueError("пакет короче заголованного payload_len")
    return {"msg_kind": buf[5], "payload_len": plen}


def decode_heartbeat(buf: bytes) -> dict:
    """Аналог myrl_decode_heartbeat."""
    hdr = decode_myrl_header(buf)
    if hdr["msg_kind"] != MYRL_MSG_HEARTBEAT or hdr["payload_len"] < 16:
        raise ValueError("ожидался HEARTBEAT")
    room_code = bytes(buf[8:14])
    if not room_code_is_valid_raw(room_code):
        raise ValueError("невалидный room_code")
    return {
        "room_code": room_code,
        "peer_id": get_u32(buf, 16),
        "tx_stamp_ms": get_u32(buf, 20),
    }
# =========================================================================
# Runtime: виртуальный игрок (asyncio UDP)
# =========================================================================

BOT_NAMES = (
    "KOVACS",
    "REYES",
    "DIMA",
    "SERGEI",
    "TONY",
    "MIKE",
    "IVAN",
    "PAVEL",
)

CHAT_LINES = (
    "привет, бот на связи",
    "бот тестирую релей, всё ок",
    "иду по кругу у дома Джейсона",
    "ping?",
    "сервер жив?",
    "проверяю STATE 25 Hz",
)


def make_hwid(rng: random.Random) -> str:
    """Псевдо-HWID бота: 16 hex-символов (аналог MachineGuid-бейджа)."""
    return "%016x" % rng.getrandbits(64)


class FakePlayerBot:
    """Один виртуальный игрок: HELLO → STATE-цикл → (CHAT/EVENT) → BYE."""

    def __init__(
        self,
        index: int,
        host: str,
        port: int,
        *,
        relay_mode: bool = False,
        room_code: Optional[bytes] = None,
        cheat_test: bool = False,
        spawn: Sequence[float] = DEFAULT_SPAWN,
        radius: float = DEFAULT_RADIUS,
        rate_hz: float = 25.0,
        chat_interval: float = 12.0,
        heartbeat_interval: float = 5.0,
        rng: Optional[random.Random] = None,
    ) -> None:
        self.index = index
        self.host = host
        self.port = port
        self.relay_mode = relay_mode
        self.cheat_test = cheat_test
        self.spawn = tuple(spawn)  # type: ignore[arg-type]
        self.radius = radius
        self.rate_hz = rate_hz
        self.chat_interval = chat_interval
        self.heartbeat_interval = heartbeat_interval
        rng = rng or random.Random()
        self.rng = rng
        self.name = BOT_NAMES[index % len(BOT_NAMES)] + (
            "_" + str(index) if index >= len(BOT_NAMES) else ""
        )
        self.hwid = make_hwid(rng)
        self.peer_id = rng.getrandbits(31) | (1 << 31)  # ненулевой, стабильный
        self.room_code = room_code or b"\x00" * 6
        # Состояние движения по кругу (пешком, DEFAULT_SPEED м/с)
        self.angle = rng.uniform(0.0, math.tau)
        self.seq = 0
        self.chat_seq = 0
        self.transport = None  # type: ignore[assignment]
        self.started = 0.0
        self.state_count = 0
    # ------------------------------------------------------------------

    async def start(self) -> None:
        loop = asyncio.get_running_loop()
        self.transport, _proto = await loop.create_datagram_endpoint(
            lambda: _BotDatagramProtocol(self), remote_addr=(self.host, self.port)
        )
        self.started = time.monotonic()
        self._send_hello()
        print(
            f"[bot{self.index}] {self.name} peer_id={self.peer_id} hwid={self.hwid} "
            f"-> {self.host}:{self.port} ({'relay' if self.relay_mode else 'direct'})"
        )

    def _stamp_ms(self) -> int:
        return int((time.monotonic() - self.started) * 1000.0) & 0xFFFFFFFF

    def _send_hello(self) -> None:
        # HELLO = фиксированный 160-байтовый пакет kind=1 с уникальным ником и HWID.
        pkt = encode_state_packet(
            MYCP_PKT_HELLO,
            self.peer_id,
            self.name,
            self.spawn,
            (0.0, 0.0, 0.0),
            heading_deg=0.0,
            seq=self.seq,
            room_code=self.room_code,
            tx_stamp_ms=self._stamp_ms(),
        )
        assert self.transport is not None
        self.transport.sendto(pkt)
        self.state_count += 1

    def _send_state(self, pos: Sequence[float], vel: Sequence[float], heading: float) -> None:
        self.seq = (self.seq + 1) & 0xFFFF
        pkt = encode_state_packet(
            MYCP_PKT_STATE,
            self.peer_id,
            self.name,
            pos,
            vel,
            heading_deg=heading,
            seq=self.seq,
            room_code=self.room_code,
            tx_stamp_ms=self._stamp_ms(),
        )
        assert self.transport is not None
        self.transport.sendto(pkt)
        self.state_count += 1

    def _send_cheat_state(self) -> None:
        """--cheat-test: заведомо невалидный STATE (NaN либо гигантские координаты)."""
        if self.rng.random() < 0.5:
            pos = (float("nan"), self.spawn[1], self.spawn[2])
        else:
            pos = (self.spawn[0] + 1.0e9, self.spawn[1], self.spawn[2])
        self.seq = (self.seq + 1) & 0xFFFF
        pkt = encode_state_packet(
            MYCP_PKT_STATE,
            self.peer_id,
            self.name,
            pos,
            (0.0, 0.0, 0.0),
            seq=self.seq,
            room_code=self.room_code,
        )
        # NaN/гигантские значения доедут до сервера — тот обязан их отбросить guard-правилами.
        assert self.transport is not None
        self.transport.sendto(pkt)
        print(f"[bot{self.index}] cheat-test: отправлен невалидный STATE pos={pos}")

    def _send_chat(self) -> None:
        self.chat_seq = (self.chat_seq + 1) & 0xFFFF
        text = self.rng.choice(CHAT_LINES)
        pkt = encode_chat(self.peer_id, self.name, text, seq=self.chat_seq)
        assert self.transport is not None
        self.transport.sendto(pkt)
        print(f"[bot{self.index}] chat: {text}")

    def _send_event(self) -> None:
        evt = encode_event(
            MYCP_EVT_EXPLOSION,
            self.peer_id,
            pos=(self.spawn[0] + self.radius, self.spawn[1], self.spawn[2]),
            tag=self.rng.getrandbits(8),
        )
        assert self.transport is not None
        self.transport.sendto(evt)
        print(f"[bot{self.index}] event: EXPLOSION у круга")

    def _send_heartbeat(self) -> None:
        if self.relay_mode and room_code_is_valid_raw(self.room_code):
            pkt = encode_heartbeat(self.room_code, self.peer_id, self._stamp_ms())
            assert self.transport is not None
            self.transport.sendto(pkt)

    async def run(self, stop_event: asyncio.Event) -> None:
        """Основной цикл: STATE 20–30 Hz по кругу + периодические CHAT/EVENT/heartbeat."""
        state_dt = 1.0 / self.rate_hz
        # угловая скорость круга: v = ω·r → ω = DEFAULT_SPEED / radius
        omega = DEFAULT_SPEED / max(self.radius, 1.0)
        next_state = self.started
        next_chat = self.started + self.chat_interval
        next_event = self.started + self.chat_interval * 3
        next_hb = self.started + self.heartbeat_interval
        next_cheat = self.started + 30.0
        while not stop_event.is_set():
            now = time.monotonic()
            if now >= next_state:
                self.angle = (self.angle + omega * state_dt) % math.tau
                x = self.spawn[0] + math.cos(self.angle) * self.radius
                y = self.spawn[1] + math.sin(self.angle) * self.radius
                z = self.spawn[2]
                # Касательная к кругу = направление движения
                heading = math.degrees(self.angle + math.pi / 2.0)
                vel = (
                    -math.sin(self.angle) * DEFAULT_SPEED,
                    math.cos(self.angle) * DEFAULT_SPEED,
                    0.0,
                )
                self._send_state((x, y, z), vel, heading)
                next_state += state_dt
            if self.cheat_test and now >= next_cheat:
                self._send_cheat_state()
                next_cheat = now + 10.0
            if now >= next_chat:
                self._send_chat()
                next_chat = now + self.chat_interval
            if now >= next_event:
                self._send_event()
                next_event = now + self.chat_interval * 3
            if now >= next_hb:
                self._send_heartbeat()
                next_hb = now + self.heartbeat_interval
            await asyncio.sleep(0.001)

    async def shutdown(self) -> None:
        """Корректный выход: BYE (kind 3) + LEAVE_ROOM в relay-режиме."""
        if self.transport is None:
            return
        pkt = encode_state_packet(
            MYCP_PKT_BYE,
            self.peer_id,
            self.name,
            self.spawn,
            (0.0, 0.0, 0.0),
            room_code=self.room_code,
        )
        self.transport.sendto(pkt)
        if self.relay_mode and room_code_is_valid_raw(self.room_code):
            self.transport.sendto(encode_leave_room(self.room_code, self.peer_id))
        print(f"[bot{self.index}] {self.name}: BYE отправлен (state={self.state_count})")
        self.transport.close()
        self.transport = None


class _BotDatagramProtocol(asyncio.DatagramProtocol):
    """Принимает ответы сервера/relay (ROOM_JOINED / ROOM_ERROR / PONG)."""

    def __init__(self, bot: Optional[FakePlayerBot]) -> None:
        self.bot = bot

    def connection_made(self, transport: asyncio.BaseTransport) -> None:
        # transport привязывается ботом через create_datagram_endpoint
        pass

    def datagram_received(self, data: bytes, addr: Tuple[str, int]) -> None:
        if self.bot is None:
            return
        try:
            if data[:4] == MYRL_MAGIC and len(data) >= 8:
                hdr = decode_myrl_header(data)
                if hdr["msg_kind"] == MYRL_MSG_ROOM_JOINED:
                    print(f"[bot{self.bot.index}] ROOM_JOINED от {addr}")
                elif hdr["msg_kind"] == MYRL_MSG_ROOM_ERROR and hdr["payload_len"] >= 2:
                    print(f"[bot{self.bot.index}] ROOM_ERROR code={data[8]} от {addr}")
                elif hdr["msg_kind"] == MYRL_MSG_PONG:
                    print(f"[bot{self.bot.index}] PONG от {addr}")
        except ValueError:
            pass

    def error_received(self, exc: Exception) -> None:
        if self.bot is not None:
            print(f"[bot{self.bot.index}] transport error: {exc}")

# =========================================================================
# CLI
# =========================================================================

def parse_args(argv: Optional[Sequence[str]] = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="LeonidaNet fake-client: 1–5 виртуальных игроков (ROADMAP §5.1)"
    )
    parser.add_argument("--host", default="127.0.0.1",
                        help="адрес сервера/relay (по умолчанию 127.0.0.1)")
    parser.add_argument("--port", type=int, default=27025,
                        help="порт назначения (27025 direct / 27019 relay)")
    parser.add_argument("--count", type=int, default=3, help="число ботов 1–5")
    parser.add_argument("--mode", choices=("direct", "relay"), default="direct",
                        help="direct = MYCP на сервер 27025; relay = MYRL-комнаты на 27019")
    parser.add_argument("--room", default=None, help="код комнаты вида K7M9P2 для relay-режима")
    parser.add_argument("--rate", type=float, default=25.0,
                        help="частота STATE, Hz (20–30 по правилу §5.1)")
    parser.add_argument("--chat-interval", type=float, default=12.0, help="период CHAT, с")
    parser.add_argument("--cheat-test", action="store_true",
                        help="посылать невалидные координаты (NaN/гигантские) для проверки античита")
    parser.add_argument("--spawn", type=float, nargs=3, default=list(DEFAULT_SPAWN),
                        metavar=("X", "Y", "Z"), help="точка спавна (район дома Джейсона)")
    parser.add_argument("--radius", type=float, default=DEFAULT_RADIUS,
                        help="радиус круга вокруг спавна, м")
    parser.add_argument("--duration", type=float, default=0.0,
                        help="секунд до авто-остановки (0 = работать до Ctrl+C)")
    args = parser.parse_args(argv)
    if not 1 <= args.count <= 5:
        parser.error("--count должен быть 1–5")
    if not 20.0 <= args.rate <= 30.0:
        parser.error("--rate должен быть 20–30 Hz (правило ROADMAP §5.1)")
    if args.mode == "relay" and not args.room:
        parser.error("для --mode relay обязателен --room K7M9P2")
    return args


async def run_bots(args: argparse.Namespace) -> int:
    stop_event = asyncio.Event()
    loop = asyncio.get_running_loop()

    bots: list[FakePlayerBot] = []
    rng = random.Random()
    room: Optional[bytes] = None
    if args.mode == "relay":
        room = room_code_parse(args.room or "")
        if room is None:
            print(f"невалидный код комнаты: {args.room}")
            return 2

    for i in range(args.count):
        bots.append(
            FakePlayerBot(
                i,
                args.host,
                args.port,
                relay_mode=args.mode == "relay",
                room_code=room,
                cheat_test=args.cheat_test,
                spawn=args.spawn,
                radius=args.radius,
                rate_hz=args.rate,
                chat_interval=args.chat_interval,
                rng=random.Random(rng.getrandbits(32)),
            )
        )

    for bot in bots:
        await bot.start()

    if args.duration > 0:
        loop.call_later(args.duration, stop_event.set)

    # Ctrl+C: отменяем main-таск, но даём finally отправить BYE
    try:
        await asyncio.gather(*(bot.run(stop_event) for bot in bots))
    except asyncio.CancelledError:
        print("\nCtrl+C — отправляю BYE всем ботам...")
    finally:
        for bot in bots:
            await bot.shutdown()
        await asyncio.sleep(0.1)  # дать UDP-пакетам уйти
    return 0


def main(argv: Optional[Sequence[str]] = None) -> int:
    args = parse_args(argv)
    print(
        f"fake_client: {args.count} бот(ов) -> {args.host}:{args.port} "
        f"режим={args.mode} rate={args.rate}Hz cheat={args.cheat_test}"
    )
    try:
        return asyncio.run(run_bots(args))
    except KeyboardInterrupt:
        # asyncio.run прерван пользователем до завершения finally-цепочки
        return 130


if __name__ == "__main__":
    sys.exit(main())
