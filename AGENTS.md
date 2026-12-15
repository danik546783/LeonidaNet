# AGENTS.md — LeonidaNet Project Rules

## Communication & Reasoning
- **Internal Reasoning:** Think strictly in English. Keep reasoning concise and action-oriented; call tools immediately without long deliberation.
- **User Responses:** Always write final summaries, reports, and explanations to the user strictly in **Russian**.

## Project Overview & Stack
- **Project:** `LeonidaNet` (`danik546783/LeonidaNet`, Telegram `@nok01101`) — Windows cooperative launcher & relay hub for GTA VI (`Larp` + `Vodka` + `Menyoo DX12`).
- **Build & Runtime:** Python 3.13 (`%LOCALAPPDATA%\LeonidaNet\Python313\python.exe`), PyInstaller (`LeonidaNet.exe`), control package in `dist\LeonidaNet-Control\`.

## Strict Engineering Rules
1. **No Graphics / FPS Tweaks:** NEVER modify game graphics settings, resolution, or FPS configs in the launcher.
2. **Supported Co-op Builds:**
   - **Larp:** Must download via direct URL in `manifest.json` (primary) or GTAHub (`git.gtahub.st`) releases API (fallback). Do NOT use deleted GitHub Larp repos.
   - **Vodka:** Replaced `Darner`. Download from its GitHub repository/releases. Do NOT reintroduce `Darner`.
3. **Relay Protocol (2s Direct UDP Polling):**
   - Launcher polls relay servers (`27019`, `27020`, `27021`) directly via read-only UDP status packets every 2s (`request_id` monotonic check).
   - Status probes MUST NEVER register or refresh peers. Keep 25s peer inactivity timeout and clean-leave removal.
4. **Nicknames & Admin Protection:**
   - Allow Latin characters only; auto-save nickname across restarts.
   - Block reserved admin/creator names for regular players; unlock creator privileges strictly via `%LOCALAPPDATA%\LeonidaNet\creator.key`.
5. **Release Policy (CRITICAL):**
   - **NEVER publish, edit, or delete a GitHub Release without an explicit direct command from the user.**
   - Accumulate fixes into major versions (`v3.1.0`, `v4.0.0`, etc.); avoid micro-patch releases (`v3.0.1`).
   - Do NOT bump the launcher version in `manifest.json` until explicitly instructed to roll out auto-update.

## Codex-Style Verification Gate (MANDATORY BEFORE FINISHING)
You MUST NOT claim a task is complete until every applicable check below exits with status `0` and is verified in tool output:
1. **Diff & Hygiene Check:** Run `git status` and `git diff` to verify all edits are minimal, clean, free of leftover temp files, and obey all rules above.
2. **Full Unit Test Suite:** Run the entire test suite (`pytest` / `unittest`) using `%LOCALAPPDATA%\LeonidaNet\Python313\python.exe` and confirm **0 failures** (all tests pass).
3. **Packaged Binary & Self-Check:** Whenever launcher source code or bundled assets change:
   - Rebuild `LeonidaNet.exe` via PyInstaller.
   - Run the packaged `LeonidaNet.exe` self-check command and verify exit code `0`.
   - Sync the updated binary and docs into `dist\LeonidaNet-Control\`.
4. **Network / Relay Live Probe (if server/network touched):** Send a real UDP status probe to active relay endpoints and verify valid response and latency.
5. **Evidence-Based Final Report (in Russian):** State exact test pass counts, binary build status, `manifest.json` target version, and confirm that no GitHub Release was published.

## Relay Infrastructure (VPS Migration, December 2026)
- The three LeonidaNet relays (`27019`, `27020`, `27021`) now run on the dedicated Ubuntu VPS `82.24.145.109` (replaces the former Playit.gg tunnels and the short-lived `169.40.37.158`, which is decommissioned).
- Deployment bundle: `deploy_vps/` (`relay_monitor.py`, `leonidanet-relay@.service`, `setup.sh`). Upload to `root@82.24.145.109:/opt/leonidanet/` together with `menyoo-relay.exe`, then run `bash setup.sh` (idempotent; systemd instances run 24/7 on `0.0.0.0`). `menyoo-server` additionally listens on UDP `27025`.
- Launcher defaults live in `manifest.json` (`relays`) and the `GetRelayEndpoints` fallback in `src/LeonidaNet.Launcher/MainWindow.xaml.cs`; both point at `82.24.145.109:27019-27021`. Keep `launcher_version` at `v2.0.0` until `v3.1.0` is finalized.
