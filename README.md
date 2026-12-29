<div align="center">

<p><a href="https://th3dstudio.com/" target="_blank" rel="noopener"><img src=".github/assets/hero-banner.svg" alt="TH3D EZFinder - Windows Subnet Scanner and Bulk Firmware Updater" width="100%"></a></p>

<p>
  <a href="https://github.com/th3dstudio/EZFinder/releases" target="_blank" rel="noopener"><img src="https://img.shields.io/badge/Windows_EXE-Releases-db6c04?style=for-the-badge" alt="GitHub Releases"></a>
  <a href="https://th3dstudio.com/" target="_blank" rel="noopener"><img src="https://img.shields.io/badge/TH3D_Store-TH3DStudio.com-008b9c?style=for-the-badge" alt="TH3D Studio Store"></a>
  <a href="https://th3dstudio.com/support/" target="_blank" rel="noopener"><img src="https://img.shields.io/badge/Docs_%26_Guides-Support_Portal-006f7d?style=for-the-badge" alt="TH3D Support Portal"></a>
  <a href="https://community.th3dstudio.com/" target="_blank" rel="noopener"><img src="https://img.shields.io/badge/Discourse_Forum-Maker_Community-181a1f?style=for-the-badge" alt="TH3D Maker Community Discourse Forum"></a>
</p>

</div>

---

> [!IMPORTANT]
> **One Standalone Windows Tool for Your TH3D Network Devices**
>
> **TH3D EZFinder** (`EZFinder.exe`) is a single-file, zero-install Windows 10/11 application that scans your local subnet to discover **TH3D EZHome smart devices**, **OctoPrint / EZPi** kits, and **Klipper (Mainsail / Fluidd / Moonraker)** printers, with safe **bulk firmware updating** for all EZPlug and EZBulb hardware.

---

<p><img src=".github/assets/header-features.svg" alt="Features and Capabilities" width="100%"></p>

- **Automatic subnet detection:** Detects your active IPv4 LAN subnet(s) automatically, with full editing support for CIDR (`192.168.1.0/24`) or IP ranges (`192.168.1.1-192.168.1.254`).
- **Multi-device discovery:** Finds TH3D EZHome plugs/bulbs, OctoPrint/EZPi servers, and Klipper hosts in seconds using parallel async probes.
- **One-click actions:** Open Web UI, copy IP address, or launch SSH directly for OctoPrint/EZPi and Klipper hosts.
- **Live firmware fetching:** Pulls official **[TH3D EZHome](https://github.com/th3dstudio/EZHome)** firmware directly from GitHub Releases (**Stable** or **Beta (Testing)**), or load binaries from a local folder.
- **Smart up-to-date detection:** Reads each EZHome device's version and leaves devices already running the selected release unchecked by default (manual re-flash still available).
- **Automatic self-update:** Checks `th3dstudio/EZFinder` GitHub Releases on startup and updates `EZFinder.exe` in place with one click (**Update & Restart**), verifying the executable header and size before replacing it.
- **Bulk flashing with pacing:** Update 1 to 8 EZHome devices at a time (default 4) with live per-device progress bars, phase labels, overall batch progress, a graceful **Cancel Remaining** button, and an activity log.
- **Bulk Power-On State control:** View each plug/bulb's current `PowerOnState` directly in the scan table and switch devices in bulk between **OFF after power outage (`0`)**, **Last Saved State (`3`)**, and **ON after power outage (`1`)** instantly over HTTP with no reboot required, plus an optional post-flash setting in **Advanced**.
- **Optional 5.0 Wi-Fi tuning:** Applies TH3D's rock-solid Wi-Fi settings (`WifiPower 200`, `SetOption127 1`, `SetOption41 30`, `SetOption56 1`, `SetOption57 1`) after flashing without wiping your user configuration.

---

<p><img src=".github/assets/header-devices.svg" alt="Supported Devices" width="100%"></p>

| Category | Device / Service | Detection | Bulk Firmware Update | Quick Actions |
| :--- | :--- | :--- | :--- | :--- |
| **EZHome** | `EZPlug V1`, `EZPlug+ V1`, `EZBulb V1` (ESP8266/ESP8285) | TCP `80` + Tasmota `Status 0` / `Module` (V1-V5) | Yes (`.bin.gz`, auto 2-step minimal staging) | Web UI, Copy IP |
| **EZHome** | `EZPlug V2` (ESP32-C3) | TCP `80` + Tasmota `Status 0` / `Module` (V4-V5) | Yes (`EZPlugV2.bin`, auto Safeboot switch) | Web UI, Copy IP |
| **Other Tasmota** | Non-EZHome Tasmota devices | Optional toggle (unchecked by default) | Manual selection only | Web UI, Copy IP |
| **OctoPrint** | EZPi / OctoPrint servers | TCP `80` / `5000` + `/api/version` | Discovery only (v1) | Web UI, Copy IP, SSH |
| **Klipper** | Mainsail / Fluidd / Moonraker | TCP `7125` (`/server/info`) + TCP `80` | Discovery only (v1) | Web UI, Copy IP, SSH |

---

<p><img src=".github/assets/header-safety.svg" alt="Built-In Safety Guardrails" width="100%"></p>

> [!WARNING]
> **Double-Check Before You Flash**
>
> Every selected device and its target firmware are shown in a mandatory confirmation dialog before any flashing begins. Manually overridden targets are highlighted so you can catch mismatches instantly.

- **Hard CPU architecture lock:** ESP8266/ESP8285 devices can only select/flash ESP8266 firmware (`EZPlug.bin.gz`, `EZPlugPlus.bin.gz`, `EZBulb.bin.gz`); ESP32-C3 devices can only select/flash `EZPlugV2.bin`.
- **Binary header validation:** Checks gzip magic, `0xE9` image header, `DOUT` / `1MB` flags (ESP8266), and ESP32-C3 `chip_id=5` before uploading. Rejects `EZPlugV2.factory.bin` for Web UI OTA.
- **Automatic pre-flash backups:** Downloads each device's configuration (`.dmp`) to `Documents\TH3D EZFinder\Backups\` before uploading firmware.
- **Safe ESP8266 & ESP32-C3 upload flow:** Automatically stages `EZHome-minimal.bin.gz` on ESP8266 devices when needed and switches ESP32-C3 devices into Safeboot (`/u4?u4=fct&api=`) before flashing.
- **Post-flash verification:** Polls each device after reboot to confirm it came back online on the new firmware version.
- **Optional web admin password:** Supports Tasmota devices protected with a web admin password.

---

<p><img src=".github/assets/header-building.svg" alt="Building From Source" width="100%"></p>

Requirements: **.NET 8 SDK** on Windows 10/11.

```powershell
# Run unit tests
dotnet test

# Build self-contained single-file EZFinder.exe
.\BuildRelease.bat
```

Output is written to `publish\EZFinder.exe`. No runtime installation is required on target Windows 10/11 machines.

---

<p><img src=".github/assets/header-community.svg" alt="Community and Support" width="100%"></p>

- **<a href="https://github.com/th3dstudio/EZHome" target="_blank" rel="noopener">TH3D EZHome Firmware</a>** - Unified Tasmota v16.1.0 firmware for EZPlug V1, EZPlug+ V1, EZBulb V1, and EZPlug V2.
- **<a href="https://community.th3dstudio.com/" target="_blank" rel="noopener">TH3D Maker Community (Discourse Forum)</a>** - Peer troubleshooting, smart plug automations, OctoPrint, and Klipper discussion.
- **<a href="https://th3dstudio.com/support/" target="_blank" rel="noopener">TH3D Support Portal</a>** - Official product guides and setup walkthroughs.
- **<a href="https://th3dstudio.com/contact-us/?topic=support" target="_blank" rel="noopener">Bug Reports &amp; US Technician Support</a>** - Report issues directly to TH3D Studio engineering.

### Brand Assets

Reusable EZFinder logos are stored in `.github/assets/`:

- [`logo-ezfinder.svg`](.github/assets/logo-ezfinder.svg) / [`logo-ezfinder.png`](.github/assets/logo-ezfinder.png) (`512x512` square emblem)
- [`logo-ezfinder-horizontal.svg`](.github/assets/logo-ezfinder-horizontal.svg) / [`logo-ezfinder-horizontal.png`](.github/assets/logo-ezfinder-horizontal.png) (`900x240` horizontal lockup)

See [`AGENTS.md`](AGENTS.md) for official TH3D Studio branding and README guidelines.

---

<p><img src=".github/assets/header-license.svg" alt="License and Credits" width="100%"></p>

**TH3D EZFinder** is open-source software released under the **GNU General Public License v3.0 (GPLv3)**. See [`LICENSE`](LICENSE) for full terms.

Copyright (C) 2026 **TH3D Studio LLC** - Hobart, Indiana.
