"""Merge the two legacy drivers/manifest.json files into one package manifest."""
import json
import sys
from pathlib import Path

src, out = Path(sys.argv[1]), Path(sys.argv[2])
bt = json.loads((src / "BluetoothOneClickRepair/drivers/manifest.json").read_text(encoding="utf-8-sig"))
pr = json.loads((src / "PrinterOneClickRepair/drivers/manifest.json").read_text(encoding="utf-8-sig"))

packages = [
    {
        "id": "intel-ax200-bluetooth",
        "category": "bluetooth",
        "name": "Intel AX200 无线蓝牙驱动",
        "vendor": "Intel Corporation",
        "version": "24.10.0.4",
        "hardware": "USB\\VID_8087&PID_0029",
        "root": "drivers\\intel_ax200_bluetooth_24.10.0.4",
        "inf": "drivers\\intel_ax200_bluetooth_24.10.0.4\\extracted\\drivers\\ibtusb\\CCP\\Win10_UWDRelease\\x64\\ibtusb.inf",
        "installer": "drivers\\intel_ax200_bluetooth_24.10.0.4\\installer\\BT-24.10.0-64UWD-Win10-Win11.exe",
        "installer_url": "https://downloadmirror.intel.com/874350/BT-24.10.0-64UWD-Win10-Win11.exe",
        "support_page": "https://www.intel.com/content/www/us/en/download/874349/intel-wireless-bluetooth-driver-for-intel-wi-fi-6-ax200.html",
        "files": bt["files"],
    },
    {
        "id": "hp-cp1020-driverstore",
        "category": "printer",
        "name": "HP LaserJet CP1020/CP1025 打印驱动",
        "vendor": "Hewlett-Packard",
        "version": "DriverStore 2015",
        "hardware": "USBPRINT\\Hewlett-PackardHP_La4C5D / VID_03F0",
        "root": "drivers\\hp_cp1025_cp1020",
        "inf": "drivers\\hp_cp1025_cp1020\\driverstore_cp1020_2015\\CP1020.INF",
        "installer": "drivers\\hp_cp1025_cp1020\\installers\\LJCP1025_Series_Full_Solution_Ver4_2.exe",
        "installer_alt": "drivers\\hp_cp1025_cp1020\\installers\\HP_LaserJet_CP1025_HB-pd-zhcn.exe",
        "installer_url": "",
        "support_page": "https://support.hp.com/cn-zh/drivers",
        "files": pr["files"],
    },
]
manifest = {
    "project": "Reusual",
    "schema": 2,
    "generated_from": [bt.get("generated_at"), pr.get("generated_at")],
    "purpose": "Core drivers only. Standalone installers omitted.",
    "packages": packages,
}
out.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
print("packages:", [(p["id"], len(p["files"])) for p in packages])
