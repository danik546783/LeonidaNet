# VPS Deployment Status — 15.12.2026

## ✅ DONE — relay stack live on 82.24.145.109

| Component | State |
|---|---|
| `leonidanet-relay@27019/27020/27021` | active, enabled, NRestarts=0 |
| `leonida-relay-monitor` | active; MYRL PING probe; summary all `ok` (avg 0.1–0.2 ms) |
| `menyoo-relay` binary | v4.1.1 Linux x86_64 (MYRL v1), `/opt/leonidanet/menyoo-relay` |
| External UDP probe (Windows → VPS) | PONG on all 3 ports, RTT ≈ 121–138 ms |
| Tests | pytest 90/90 passed; dotnet build 0 errors |

## Key fixes this session
1. **Probe protocol LNPING → MYRL PING** (`relay_monitor.py`, `RelayProbe.cs`):
   real relay ignores non-MYRL packets; MYRL PING (kind=14) gets PONG (kind=15).
   Old LNPING probes caused monitor restart loops.
2. **deploy_vps.ps1 rewritten for hostile network path**: tar.gz bundle → base64 →
   3.5K-char chunks over short ssh commands (20 s apart) + finalize with retry loop.
   (stdin > ~2 KB gets RST; args > ~7K chars hang; rapid connections get banned.)
3. `setup.sh` pinned to relay v4.1.1 (v4.3.0 ships no Linux relay asset).

## Notes
- Local VPN interference previously broke SSH — disable VPN before deploys.
- Relay v4.1.1 vs launcher/server v4.3.0: wire protocol MYRL v1 compatible for PING;
  full game-protocol compatibility not yet verified end-to-end (see MP_WIRE_PROTOCOL.md).
- Launcher rebuild required to pick up RelayProbe.cs change.