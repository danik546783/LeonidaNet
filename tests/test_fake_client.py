"""tests/test_fake_client.py — юнит-тесты упаковщика tools/fake_client.py (ROADMAP §5.1).

Проверяют байтовые смещения и guard-правила по C-заголовку
_ref_repos/menyoo-dx12/crates/menyoo-mp-proto/include/menyoo_mp_proto.h.

Запуск:
  python -m pytest tests/test_fake_client.py
"""

from __future__ import annotations

import math
import random
import struct
import sys
from pathlib import Path

import pytest

# Подключаем tools/fake_client.py как модуль
TOOLS_DIR = Path(__file__).resolve().parents[1] / "tools"
sys.path.insert(0, str(TOOLS_DIR))

import fake_client as fc  # noqa: E402


# ---------------------------------------------------------------------------
# Побайтовые примитивы (little-endian)
# ---------------------------------------------------------------------------

def test_put_get_primitives_roundtrip():
    buf = bytearray(32)
    fc.put_u16(buf, 0, 0xABCD)
    fc.put_u32(buf, 2, 0xDEADBEEF)
    fc.put_u64(buf, 6, 0x0102030405060708)
    fc.put_f32(buf, 14, -3.25)
    assert fc.get_u16(buf, 0) == 0xABCD
    assert fc.get_u32(buf, 2) == 0xDEADBEEF
    assert fc.get_u64(buf, 6) == 0x0102030405060708
    assert fc.get_f32(buf, 14) == -3.25
    # Чистый little-endian: 0xABCD → [CD, AB]
    assert bytes(buf[0:2]) == b"\xCD\xAB"


def test_i8_signed_seat():
    buf = bytearray(4)
    fc.put_i8(buf, 0, -1)
    assert fc.get_i8(buf, 0) == -1
    fc.put_i8(buf, 1, 7)
    assert fc.get_i8(buf, 1) == 7


# ---------------------------------------------------------------------------
# Guard-правила (mycp_f32_is_finite / is_valid_pos3 / is_valid_vel3)
# ---------------------------------------------------------------------------

def test_f32_is_finite_rejects_nan_and_inf():
    assert fc.f32_is_finite(1.0)
    assert fc.f32_is_finite(float("-inf")) is False
    assert fc.f32_is_finite(float("inf")) is False
    assert fc.f32_is_finite(float("nan")) is False


def test_is_valid_pos3_bounds():
    assert fc.is_valid_pos3((1000.0, -2000.0, 30.0))
    # |coord| < 100000 (MYCP_MAX_WORLD_COORD)
    assert not fc.is_valid_pos3((100000.0, 0.0, 0.0))
    assert not fc.is_valid_pos3((float("nan"), 0.0, 0.0))
    assert not fc.is_valid_pos3((1.0e9, 0.0, 0.0))


def test_is_valid_vel3_bounds():
    assert fc.is_valid_vel3((10.0, -10.0, 0.0))
    # |vel| < 1000 (MYCP_MAX_WORLD_VEL)
    assert not fc.is_valid_vel3((1000.0, 0.0, 0.0))
    assert not fc.is_valid_vel3((float("nan"), 0.0, 0.0))


def test_room_code_alphabet_and_parse():
    assert fc.room_code_is_valid_raw(b"K7M9P2")
    assert not fc.room_code_is_valid_raw(b"K7M9PI")  # 'I' вне алфавита
    assert not fc.room_code_is_valid_raw(b"K7M9P")   # короче 6
    # «k7m-9p2» → тот же код (myrl_room_code_parse)
    assert fc.room_code_parse("k7m-9p2") == b"K7M9P2"
    assert fc.room_code_parse("K7M9P2") == b"K7M9P2"
    assert fc.room_code_parse("K7M9PI") is None      # 'I' невалидна
    assert fc.room_code_parse("K7M9P") is None       # слишком короткий
    # Случайные коды всегда валидны
# ---------------------------------------------------------------------------
# MYCP v3: HELLO / STATE / BYE (фиксированные 160 байт)
# ---------------------------------------------------------------------------

def test_state_packet_is_exactly_160_bytes():
    pkt = fc.encode_state_packet(fc.MYCP_PKT_STATE, 1234, "TESTBOT", (1.0, 2.0, 3.0), (0.1, 0.0, 0.0))
    assert len(pkt) == 160
    assert pkt[0:4] == b"MYCP"
    assert pkt[4] == 3   # версия
    assert pkt[5] == 2   # kind STATE


def test_state_packet_byte_offsets_match_header():
    """Смещения по mycp_state_encode: magic/ver/kind/flags/peer_id/name."""
    pkt = fc.encode_state_packet(
        fc.MYCP_PKT_STATE,
        peer_id=0x11223344,
        name="BOTNAME",
        pos=(10.5, 20.25, 30.125),
        vel=(1.0, -2.0, 0.5),
        heading_deg=90.0,
        seq=0xBEEF,
    )
    # [8..12) peer_id u32 LE
    assert fc.get_u32(pkt, 8) == 0x11223344
    # [12..24) имя, NUL-паддинг
    assert pkt[12:19] == b"BOTNAME"
    assert pkt[19:24] == b"\x00" * 5
    # [32..44) pos f32×3 LE
    assert struct.unpack_from("<3f", pkt, 32) == (10.5, 20.25, 30.125)
    # [44..56) vel f32×3
    assert struct.unpack_from("<3f", pkt, 44) == (1.0, -2.0, 0.5)
    # [56..60) heading_deg
    assert struct.unpack_from("<f", pkt, 56)[0] == 90.0
    # [88..92) weather_id = -1 (i32)
    assert struct.unpack_from("<i", pkt, 88)[0] == -1
    # [92]/[93) hour/minute
    assert pkt[92] == 12 and pkt[93] == 0
    # [94..96) seq
    assert fc.get_u16(pkt, 94) == 0xBEEF
    # [103] seat_idx = -1 (i8)
    assert fc.get_i8(pkt, 103) == -1
    # [110] health_pct
    assert pkt[110] == 100
    # [128] platform, [129] stance
    assert pkt[128] == fc.MYCP_PLATFORM_PC_WINDOWS
    assert pkt[129] == 0
    # [144..150) room_code — по умолчанию нули
    assert pkt[144:150] == b"\x00" * 6


def test_state_packet_room_code_offset():
    pkt = fc.encode_state_packet(
        fc.MYCP_PKT_STATE, 1, "X", (0.0, 0.0, 0.0), (0.0, 0.0, 0.0),
        room_code=b"K7M9P2",
    )
    assert pkt[144:150] == b"K7M9P2"


def test_state_packet_rejects_bad_kind_and_room():
    with pytest.raises(ValueError):
        fc.encode_state_packet(999, 1, "X", (0, 0, 0), (0, 0, 0))  # kind вне 1/2/3
    with pytest.raises(ValueError):
        fc.encode_state_packet(fc.MYCP_PKT_STATE, 1, "X", (0, 0, 0), (0, 0, 0), room_code=b"abc")


def test_state_packet_roundtrip_decode():
    pkt = fc.encode_state_packet(
        fc.MYCP_PKT_HELLO,
        peer_id=777,
        name="ROUNDTRIP",
        pos=(100.0, 200.0, 30.0),
        vel=(0.0, 0.0, 0.0),
        heading_deg=-45.0,
        seq=42,
        tx_stamp_ms=123456,
    )
    info = fc.decode_state_packet(pkt)
    assert info["kind"] == fc.MYCP_PKT_HELLO
    assert info["peer_id"] == 777
    assert info["name"] == "ROUNDTRIP"
    assert info["pos"] == [100.0, 200.0, 30.0]
    assert info["heading_deg"] == -45.0
    assert info["seq"] == 42
    assert info["tx_stamp_ms"] == 123456
    assert info["platform"] == fc.MYCP_PLATFORM_PC_WINDOWS


def test_decode_rejects_nan_position_like_anticheat():
    """Античит-сценарий: серверная guard-валидация обязана отклонить NaN pos."""
    pkt = fc.encode_state_packet(
        fc.MYCP_PKT_STATE, 1, "CHEATER", (float("nan"), 0.0, 0.0), (0.0, 0.0, 0.0)
    )
    with pytest.raises(ValueError):
        fc.decode_state_packet(pkt)


def test_decode_rejects_giant_coordinates():
    pkt = fc.encode_state_packet(
        fc.MYCP_PKT_STATE, 1, "CHEATER", (1.0e9, 0.0, 0.0), (0.0, 0.0, 0.0)
    )
    with pytest.raises(ValueError):
        fc.decode_state_packet(pkt)


def test_decode_rejects_bad_magic_and_truncation():
    pkt = bytearray(fc.encode_state_packet(fc.MYCP_PKT_STATE, 1, "X", (0, 0, 0), (0, 0, 0)))
    pkt[0] = 0xFF
    with pytest.raises(ValueError):
        fc.decode_state_packet(bytes(pkt))
    with pytest.raises(ValueError):
        fc.decode_state_packet(b"\x00" * 10)  # слишком короткий


# ---------------------------------------------------------------------------
# MYCP v3: EVENT (kind 4)
# ---------------------------------------------------------------------------

def test_event_explosion_offsets():
    evt = fc.encode_event(fc.MYCP_EVT_EXPLOSION, 55, pos=(1.0, 2.0, 3.0), tag=7)
    assert len(evt) == 28            # header 12 + payload 16
    assert evt[0:4] == b"MYCP"
    assert evt[5] == 4               # PKT_EVENT
    assert evt[6] == fc.MYCP_EVT_EXPLOSION
    assert fc.get_u32(evt, 8) == 55
    assert struct.unpack_from("<3f", evt, 12) == (1.0, 2.0, 3.0)
    assert fc.get_u32(evt, 24) == 7
    back = fc.decode_event(evt)
    assert back["pos"] == [1.0, 2.0, 3.0]
    assert back["tag"] == 7


def test_event_emote_offsets():
    evt = fc.encode_event(fc.MYCP_EVT_EMOTE_TRIGGER, 9, anim_id=4096)
    assert len(evt) == 14            # header 12 + payload 2
    assert struct.unpack_from("<H", evt, 12)[0] == 4096
    assert fc.decode_event(evt)["anim_id"] == 4096


def test_event_weapon_shot_offsets():
    start = (10.0, 20.0, 30.0)
    end = (11.0, 21.0, 31.0)
    evt = fc.encode_event(fc.MYCP_EVT_WEAPON_SHOT, 3, start=start, end=end, weapon_hash=0xCAFE)
    assert len(evt) == 40            # header 12 + payload 28
    assert struct.unpack_from("<3f", evt, 12) == start
    assert struct.unpack_from("<3f", evt, 24) == end
    assert fc.get_u32(evt, 36) == 0xCAFE
    back = fc.decode_event(evt)
    assert back["weapon_hash"] == 0xCAFE


def test_event_rejects_nan_explosion_pos():
    with pytest.raises(ValueError):
        fc.encode_event(fc.MYCP_EVT_EXPLOSION, 1, pos=(float("nan"), 0.0, 0.0))
    with pytest.raises(ValueError):
        fc.encode_event(123, 1)      # неизвестный sub-kind


# ---------------------------------------------------------------------------
# MYCP v3: CHAT (kind 9)
# ---------------------------------------------------------------------------

def test_chat_offsets_and_roundtrip():
    pkt = fc.encode_chat(42, "ALICE", "hello world", seq=7)
    assert pkt[0:4] == b"MYCP"
    assert pkt[4] == 3
    assert pkt[5] == 9               # PKT_CHAT
    assert pkt[6] == fc.MYCP_PLATFORM_PC_WINDOWS
    assert fc.get_u32(pkt, 8) == 42
    assert fc.get_u16(pkt, 12) == 7
    assert pkt[14] == 5              # nlen = len("ALICE")
    assert pkt[15] == 11             # tlen = len("hello world")
    assert pkt[16:21] == b"ALICE"
    assert pkt[21:32] == b"hello world"
    info = fc.decode_chat(pkt)
    assert info["sender_peer_id"] == 42
    assert info["name"] == "ALICE"
    assert info["text"] == "hello world"
    assert info["seq"] == 7


def test_chat_rejects_empty_and_overlong_text():
    with pytest.raises(ValueError):
        fc.encode_chat(1, "A", "")            # пустой текст
    with pytest.raises(ValueError):
        fc.encode_chat(1, "A", "x" * 121)     # > MYCP_MAX_CHAT_TEXT_BYTES


def test_chat_utf8_multibyte():
    pkt = fc.encode_chat(1, "БОТ", "привет")
    info = fc.decode_chat(pkt)
    assert info["name"] == "БОТ"
    assert info["text"] == "привет"
    # nlen/tlen — в байтах UTF-8, не в символах
    assert pkt[14] == 6 and pkt[15] == 12
    # nlen/tlen — в байтах UTF-8, не в символах
    assert pkt[14] == 6 and pkt[15] == 12


# ---------------------------------------------------------------------------
# MYRL v1: заголовок, JOIN_ROOM, HEARTBEAT, LEAVE_ROOM, PING
# ---------------------------------------------------------------------------

def test_myrl_header_layout():
    hdr = fc.myrl_write_header(fc.MYRL_MSG_PING, 12)
    assert hdr[0:4] == b"MYRL"
    assert hdr[4] == 1               # MYRL_PROTO_VER
    assert hdr[5] == 14              # PING
    assert struct.unpack_from("<H", hdr, 6)[0] == 12
    info = fc.decode_myrl_header(hdr + b"\x00" * 12)
    assert info == {"msg_kind": 14, "payload_len": 12}


def test_join_room_offsets():
    pkt = fc.encode_join_room(b"K7M9P2", 0xAABBCCDD, "NICK")
    assert pkt[0:4] == b"MYRL"
    assert pkt[5] == fc.MYRL_MSG_JOIN_ROOM
    # payload: room_code[+8..14) platform[+14] nlen[+15] peer_id[+16..20)
    #           lan_port[+20..22) reserved[+22..24) name[+24..)
    assert pkt[8:14] == b"K7M9P2"
    assert pkt[14] == fc.MYCP_PLATFORM_PC_WINDOWS
    assert pkt[15] == 4              # nlen("NICK")
    assert fc.get_u32(pkt, 16) == 0xAABBCCDD
    assert pkt[24:28] == b"NICK"
    hdr = fc.decode_myrl_header(pkt)
    assert hdr["payload_len"] == 16 + 4


def test_heartbeat_offsets_and_decode():
    pkt = fc.encode_heartbeat(b"K7M9P2", 999, 54321)
    assert len(pkt) == 24            # 8 header + 16 payload
    assert pkt[5] == fc.MYRL_MSG_HEARTBEAT
    info = fc.decode_heartbeat(pkt)
    assert info["room_code"] == b"K7M9P2"
    assert info["peer_id"] == 999
    assert info["tx_stamp_ms"] == 54321


def test_leave_room_offsets():
    pkt = fc.encode_leave_room(b"AB2C3D", 5)
    assert len(pkt) == 20            # 8 header + 12 payload
    assert pkt[5] == fc.MYRL_MSG_LEAVE_ROOM
    assert pkt[8:14] == b"AB2C3D"
    assert fc.get_u32(pkt, 16) == 5


def test_ping_payload_layout():
    pkt = fc.encode_ping(0x1234, 0xDEADBEEFCAFE)
    assert len(pkt) == 20            # 8 header + 12 payload
    assert struct.unpack_from("<I", pkt, 8)[0] == 0x1234
    assert struct.unpack_from("<Q", pkt, 12)[0] == 0xDEADBEEFCAFE


def test_myrl_rejects_bad_room_code():
    with pytest.raises(ValueError):
        fc.encode_join_room(b"K7M9PI", 1, "X")   # 'I' вне алфавита
    with pytest.raises(ValueError):
        fc.encode_heartbeat(b"TOOLONG", 1, 0)


def test_myrl_header_rejects_truncated_payload():
    pkt = fc.encode_heartbeat(b"K7M9P2", 1, 100)
    with pytest.raises(ValueError):
        fc.decode_myrl_header(pkt[:10])  # payload обрезан
def test_myrl_header_rejects_truncated_payload():
    pkt = fc.encode_heartbeat(b"K7M9P2", 1, 100)
    with pytest.raises(ValueError):
        fc.decode_myrl_header(pkt[:10])  # payload обрезан


# ---------------------------------------------------------------------------
# CLI и бот-логика
# ---------------------------------------------------------------------------

def test_parse_args_defaults():
    args = fc.parse_args([])
    assert args.host == "127.0.0.1"
    assert args.port == 27025
    assert args.count == 3
    assert args.rate == 25.0
    assert not args.cheat_test


def test_parse_args_full():
    args = fc.parse_args([
        "--host", "127.0.0.1", "--port", "27019", "--count", "5",
        "--mode", "relay", "--room", "k7m-9p2", "--rate", "20", "--cheat-test",
    ])
    assert args.count == 5
    assert args.mode == "relay"
    assert args.room == "k7m-9p2"
    assert args.cheat_test


def test_parse_args_validation():
    with pytest.raises(SystemExit):
        fc.parse_args(["--count", "6"])
    with pytest.raises(SystemExit):
        fc.parse_args(["--rate", "60"])
    with pytest.raises(SystemExit):
        fc.parse_args(["--mode", "relay"])  # без --room


def test_bot_unique_names_and_hwids():
    bots = [
        fc.FakePlayerBot(i, "127.0.0.1", 27025, rng=random.Random(100 + i))
        for i in range(5)
    ]
    names = {b.name for b in bots}
    hwids = {b.hwid for b in bots}
    peer_ids = {b.peer_id for b in bots}
    assert len(names) == 5
    assert len(hwids) == 5
    assert len(peer_ids) == 5
    assert all(len(h) == 16 for h in hwids)


def test_cheat_state_packet_survives_encoding():
    """NaN упаковывается без исключения — валидацию выполняет серверная сторона."""
    bot = fc.FakePlayerBot(0, "127.0.0.1", 27025, cheat_test=True, rng=random.Random(1))
    captured = []

    class FakeTransport:
        def sendto(self, data, addr=None):
            captured.append(data)

        def close(self):
            pass

    bot.transport = FakeTransport()  # type: ignore[assignment]
    bot.started = 0.0
    bot._send_cheat_state()
    assert len(captured) == 1
    pkt = captured[0]
    assert len(pkt) == 160
    # Позиция — либо NaN, либо |1e9| ≥ MYCP_MAX_WORLD_COORD
    pos = struct.unpack_from("<3f", pkt, 32)
    assert math.isnan(pos[0]) or abs(pos[0]) >= fc.MYCP_MAX_WORLD_COORD


if __name__ == "__main__":
    sys.exit(pytest.main([__file__, "-v"]))