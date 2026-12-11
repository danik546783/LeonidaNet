# Project data is an allowlist. Menyoo is fetched from its publisher on demand.
from pathlib import Path
from PyInstaller.utils.hooks import collect_data_files

root = Path(SPECPATH)
a = Analysis([str(root / "launcher.py")], pathex=[str(root)], binaries=[],
             datas=[(str(root / "leonida.ico"), "."), (str(root / "manifest.json"), "."),
                    (str(root / "assets" / "logo.png"), "assets"),
                    (str(root / "assets" / "banner.png"), "assets"),
                    (str(root / "jason_house_save"), "jason_house_save")] + collect_data_files("customtkinter"))
pyz = PYZ(a.pure)
exe = EXE(pyz, a.scripts, a.binaries, a.datas, [], name="LeonidaNet",
          console=False, upx=False, icon=str(root / "leonida.ico"))
