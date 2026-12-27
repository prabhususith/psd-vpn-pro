# PSD VPN Pro

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Platform: Windows x64 / ARM64](https://img.shields.io/badge/Windows-x64%20%7C%20ARM64-0078D6.svg)](https://github.com/prabhususith/psd-vpn-pro/releases/tag/v2.4.0)
[![Platform: Android 6.0+](https://img.shields.io/badge/Android-6.0%2B%20(API%2023%2B)-3DDC84.svg)](https://github.com/prabhususith/psd-vpn-pro/releases/tag/v2.4.0)
[![Tests: 5218 xUnit + 10 Android](https://img.shields.io/badge/Tests-5228%20Passing-22C55E.svg)](#verification--test-results)

**PSD VPN Pro** is a zero-log, multi-protocol, open-source privacy and security suite for **Windows Desktop** (`net8.0-windows` WPF) and **Android** (standalone APK for Xiaomi Redmi Note 4 and Android 6.0+ devices).

- **Author & Organization**: Prabhu Kannan (PSD Technologies)
- **Support**: `prabhukannanmail@gmail.com`
- **License**: [MIT License](LICENSE)

---

## Downloads (Release v2.4.0)

| Platform | Package | Architecture / Requirements | Direct Download |
| :--- | :--- | :--- | :--- |
| **Windows Setup EXE (Installer)** | `PSDVpnPro-Setup-2.4.0-x64.exe` | Windows 10/11 x64 Wizard Installer (includes Start Menu/Desktop shortcuts + Tor + Sing-box + Wintun) | [Download Setup EXE](https://github.com/prabhususith/psd-vpn-pro/releases/download/v2.4.0/PSDVpnPro-Setup-2.4.0-x64.exe) |
| **Windows MSI (Enterprise)** | `PSDVpnPro-Setup-2.4.0-x64.msi` | Windows 10/11 x64 MSI Package (silent/GPO deployment ready) | [Download MSI](https://github.com/prabhususith/psd-vpn-pro/releases/download/v2.4.0/PSDVpnPro-Setup-2.4.0-x64.msi) |
| **Windows Portable (Recommended)** | `PSDVpnPro-Portable-win-x64.zip` | Windows 10/11 x64, includes `doLocalConf.xml` + `tor.exe` + `sing-box.exe` + `wintun.dll` | [Download ZIP](https://github.com/prabhususith/psd-vpn-pro/releases/download/v2.4.0/PSDVpnPro-Portable-win-x64.zip) |
| **Windows Standalone EXE** | `PSDVpnPro.exe` | Windows 10/11 x64 (`0x8664` PE, single-file self-contained) | [Download EXE](https://github.com/prabhususith/psd-vpn-pro/releases/download/v2.4.0/PSDVpnPro.exe) |
| **Windows ARM64 Portable** | `PSDVpnPro-Portable-win-arm64.zip` | Windows 11 ARM64 (`0xAA64` PE) | [Download ARM64 ZIP](https://github.com/prabhususith/psd-vpn-pro/releases/download/v2.4.0/PSDVpnPro-Portable-win-arm64.zip) |
| **Android Mobile APK** | `PSDVpnPro-RedmiNote4.apk` | Android 6.0+ (`minSdk 23`, `arm64-v8a` + `armeabi-v7a`, Xiaomi Redmi Note 4 ready) | [Download APK](https://github.com/prabhususith/psd-vpn-pro/releases/download/v2.4.0/PSDVpnPro-RedmiNote4.apk) |
| **Engineering Handbook** | `PSD_Vpn_Pro_Engineering_Handbook.pdf` | Architecture, Top-100 R&D Synthesis, Protocols & Security | [Download PDF](https://github.com/prabhususith/psd-vpn-pro/releases/download/v2.4.0/PSD_Vpn_Pro_Engineering_Handbook.pdf) |
| **Verification Report** | `PSD_Vpn_Pro_Verification_Report.pdf` | Build Gates, Binary PE Audits & Test Results | [Download PDF](https://github.com/prabhususith/psd-vpn-pro/releases/download/v2.4.0/PSD_Vpn_Pro_Verification_Report.pdf) |

> **All Releases**: [github.com/prabhususith/psd-vpn-pro/releases](https://github.com/prabhususith/psd-vpn-pro/releases)

---

## Key Features

### 1. Out-of-the-Box Global Tunnel + Multi-Protocol Engine
- **Zero-Account Privacy Mode (Tor + Sing-box TUN)**: Bundles official open-source `tor.exe` (3-hop onion routing with country `ExitNodes`) and `sing-box.exe` (`wintun.dll` system-wide TUN adapter with `auto_route` and `find_process` bypass) for immediate global IP protection with no account or VPS required.
- **Multi-Protocol Support**:
  - **WireGuard** (Curve25519 keypair generator + Rosenpass-style Post-Quantum PSK)
  - **AmneziaWG** (DPI-bypass junk packets `Jc`/`Jmin`/`Jmax`/`S1`/`S2` and header randomization `H1`-`H4`)
  - **OpenVPN** (UDP/TCP, `tls-crypt`, `.ovpn` parser)
  - **Sing-box / Xray VLESS-Reality / Shadowsocks (AEAD-2022) / Tor-Orbot Bridge**
- **Unified Profile Importer**: Import `.conf`, `.ovpn`, `ss://`, `vless://`, and Sing-box/Xray JSON profiles.

### 2. Verified 100+ Country & State/City Directory
- **107 Countries / 336 State & City Locations** (`shared/servers/locations.index.json`).
- **Live Exit Verification**: 54 countries (171 locations, 3,006 running exit relays) verified against Tor's Onionoo directory and labeled `Working` in the server table, with a **Working Only** filter and **Fastest Server** selector.

### 3. Zero-Leak Security & Privacy Suite
- **System-Wide Kill Switch**: Deterministic `netsh advfirewall` rules (standard and permanent modes) blocking non-tunnel traffic while preserving loopback, DHCP, and optional LAN bypass.
- **App & CIDR Split Tunneling**: Full IPv4/IPv6 CIDR bit-masked matching and per-app exclusion/inclusion (`VpnService.Builder.addDisallowedApplication` on Android).
- **On-Device DNS Privacy & Blocklist Engine**: DoH / DoT / DNSCrypt / Custom DNS + **11,000+ categorized rules** (`ads`, `trackers`, `malware`, `phishing`) evaluated in O(1) lookup.
- **IPv6 & WebRTC Leak Guard + Live Public IP Audit**: Built-in self-test verifying exit IP, DNS alignment, IPv6 guard, and Kill Switch state.
- **RAM-Only Ephemeral Mode**: Optionally run without writing preferences, profiles, or logs to disk.

### 4. Background Operation & Adaptive UX
- **Windows System Tray**: Closing or minimizing keeps the tunnel active in the Windows System Tray with right-click shortcuts (**Connect Fastest**, **Disconnect**, **Toggle Kill Switch**, **Open**, **Exit**).
- **Android Persistent Notification Bar**: `START_STICKY` foreground `VpnService` with interactive notification shortcuts (**Disconnect/Connect**, **Fastest**, **Ad-Block: ON/OFF**), live uptime, and 16 KiB low-RAM `PacketBufferPool` tuned for 2GB-4GB RAM devices like Xiaomi Redmi Note 4.
- **4-Tier Adaptive UI**: `Basic`, `Moderate`, `Recommended`, `Advanced`.
- **True Portable Mode**: Place `doLocalConf.xml` beside `PSDVpnPro.exe` (or pass `--portable`) to store all config, profiles, and logs in `.\config\` instead of `%APPDATA%`.
- **Theme Studio**: Windows System Default + 1,050 themes (`shared/themes/themes.index.json`) with WCAG 2.1 contrast calculation.

---

## Repository Structure

```text
PSD vpn pro/
├── PSDVpnPro.sln
├── LICENSE
├── README.md
├── RELEASE_REPORT.md
├── docs/
│   ├── TOP_100_VPN_RND.md
│   └── GAP_ANALYSIS_TOP_100.md
├── shared/
│   ├── servers/locations.index.json
│   ├── blocklists/
│   └── themes/themes.index.json
├── src/
│   ├── PSDVpnPro.Core/          # Core interfaces, protocols, security, routing, config
│   └── PSDVpnPro.Desktop/       # WPF net8.0-windows desktop client + System Tray
├── mobile/
│   └── PSDVpn.Android/          # Kotlin Material 3 Android app (minSdk 23, Redmi Note 4)
├── tests/
│   └── PSDVpnPro.Tests/         # 5,211 xUnit tests (core + 10 sharded validation suites)
└── dist/
    └── installer/               # PowerShell & Inno Setup installer scripts
```

---

## Build from Source

### Windows Desktop (.NET 8 SDK)
```powershell
dotnet restore PSDVpnPro.sln
dotnet test tests/PSDVpnPro.Tests/PSDVpnPro.Tests.csproj
dotnet publish src/PSDVpnPro.Desktop/PSDVpnPro.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

### Android APK (JDK 17 + Android SDK)
```powershell
cd mobile\PSDVpn.Android
.\gradlew.bat testReleaseUnitTest assembleRelease
```

---

## Verification & Test Results
- **Windows Core & Sharded xUnit Suite**: `5,218 passed, 0 failed, 0 skipped`
- **Android Release JUnit4 Suite**: `10 passed, 0 failed, 0 skipped`
- **Binary Verification**:
  - `PSDVpnPro.exe`: PE Machine `0x8664` (x64)
  - `PSDVpnPro-Portable-win-arm64.zip` inner EXE: PE Machine `0xAA64` (ARM64)
  - `PSDVpnPro-RedmiNote4.apk`: Signed release APK (`minSdk 23`, `targetSdk 34`, `arm64-v8a` + `armeabi-v7a`)

---

## License

This project is licensed under the **MIT License** — see the [LICENSE](LICENSE) file for full details.

Copyright (c) 2026 **Prabhu Kannan (PSD Technologies)** (`prabhukannanmail@gmail.com`).
