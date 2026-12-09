# LeonidaNet Launcher

[Download the latest Windows launcher](https://github.com/danik546783/LeonidaNet/releases/latest/download/LeonidaNet.exe) or visit the [download portal](https://danik546783.github.io/LeonidaNet/).

1. Choose your Windows game folder or configured Larp runner and enter a nickname. For Larp, run its own `configure.cmd` first to select your game data.
2. Click **Install / Update Mod**. LeonidaNet downloads Menyoo from its official release, verifies the ZIP against the SHA-256 in `manifest.json`, and installs it beside the engine. You can also select a local ZIP or its extracted folder. Existing settings are merged, and replaced files are backed up beside the mod.
3. Click **Play** on the desired relay. In **F7 → Online**, keep **Proximity Traffic & NPC Sync** off. The launcher writes the nickname and selected relay to the Menyoo co-op settings before starting the game.

Play tries `PlayGTAVI.exe`, `Launcher.exe`, and `start.bat` before the native game executable. A configured Larp installation uses its own launch script. You can override auto-detection with **Settings · Game executable**. The selected folder is the working directory. An early exit displays the filename and exit code.

## Project configuration

The launcher and portal read `manifest.json` for downloads and community links. Update the mod URL, version and SHA-256 together. The runner link points to the Windows NVIDIA full package. The portal displays the banner from `status.json` and finds the launcher asset in the latest stable GitHub release.

Local preferences are stored under `%LOCALAPPDATA%\LeonidaNet\launcher_config.json`. The launcher checks its release feed for updates and offers to restart after installing a newer version.

## Build on Windows

Use x64 Python 3.13+ with Tk. From the repository root run

```powershell
python -m pip install -r requirements.txt
python -m unittest -v
.\build.ps1 -Python python
```

The spec packages the launcher, icon and runtime dependencies. Menyoo and Larp are acquired separately. The build runs the packaged launcher's self-test in a temporary folder. Set `MENYOO_RELAY_EXE` to an existing relay executable to include the optional loopback test.
