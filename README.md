[![English](https://img.shields.io/badge/English-2563eb)](README.md) [![Русский](https://img.shields.io/badge/Русский-555)](README.ru.md)

# LeonidaNet

[![Latest Release v2.0.0](https://img.shields.io/github/v/release/danik546783/LeonidaNet?label=Latest%20Release&color=2563eb)](https://github.com/danik546783/LeonidaNet/releases/latest) [![Platform Windows DX12](https://img.shields.io/badge/Platform-Windows%20DX12-0078d4)](https://danik546783.github.io/LeonidaNet/) [![Telegram @nok01101](https://img.shields.io/badge/Telegram-%40nok01101-229ed9)](https://t.me/nok01101) [![Portal](https://img.shields.io/badge/LeonidaNet-Portal-6554c0)](https://danik546783.github.io/LeonidaNet/)

Install a Windows runner and Menyoo DX12, then join a GTA VI co-op relay from the same launcher. [Download LeonidaNet.exe](https://github.com/danik546783/LeonidaNet/releases/latest/download/LeonidaNet.exe) · [Open the portal](https://danik546783.github.io/LeonidaNet/)

## Quick start

1. Download and open **LeonidaNet.exe**. In **Install Build**, choose **Larp** or **Darner**. Select a compatible build, an installation folder and your GTA VI game data folder.
2. Select **Install Runner** and **Install Menyoo DX12 Mod**, then click **Install selected components**. If your runner is already configured, select only Menyoo. You can also install Menyoo from a local ZIP or extracted folder.
3. In **Play**, confirm your runner or game folder and enter a nickname. For Larp, choose the **Series S** or **Series X** preset.
4. Click **Play** on a relay card. The launcher writes your nickname and that card’s `host:port` to `menyooStuff/menyooConfig.ini` before launch. In the game, open **F7 → Online** and keep **Proximity Traffic & NPC Sync** off.

## Features

- **One-click installation** installs the selected runner and mod together. The installer checks the downloaded Menyoo ZIP against the manifest’s SHA-256 and backs up replaced mod files.
- **Larp presets and NVIDIA VRAM Fix** let you switch between Series S and Series X or apply the NVIDIA memory profile for your selected preset.
- **Live relay hub** displays each server’s endpoint and latency. Refresh loads the remote relay list and probes each host and port. Three Playit.gg endpoints are built in for use when the manifest is unavailable.
- **English and Russian UI** lets you switch languages in the launcher. At startup the launcher checks GitHub Releases. Click the update in the status bar to see download progress. The launcher verifies the Windows executable and any published SHA-256, saves the previous version as `LeonidaNet.exe.bak`, and restarts.

## Configuration

The launcher and [download portal](https://danik546783.github.io/LeonidaNet/) use `manifest.json` for downloads and community links. Each entry in `relays` has a `name`, `host` and numeric `port`. When updating Menyoo, change the download URL, version and SHA-256 together. The portal gets its announcement from `status.json`.

Preferences are saved in `%LOCALAPPDATA%\LeonidaNet\launcher_config.json`. For an existing Larp installation, run its `configure.cmd` to select the game data. To override executable detection, use **Settings → Game executable**.

## Build on Windows

From the repository root, use x64 Python 3.13 or later with Tk.

```powershell
python -m pip install -r requirements.txt
.\build.ps1 -Python python
```

The build runs the packaged launcher's self-test. Set `MENYOO_RELAY_EXE` to a relay executable to include the optional loopback check.

[Telegram · @nok01101](https://t.me/nok01101)
