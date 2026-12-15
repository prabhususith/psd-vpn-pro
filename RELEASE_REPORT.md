# PSD VPN Pro - Release & Verification Report

**Product:** PSD VPN Pro (Desktop 2.0.0 / Android 1.0.0)  
**Author & Organization:** Prabhu Kannan (PSD Technologies) | `prabhukannanmail@gmail.com`  
**License:** MIT License (`LICENSE`)

---

## 1. Deliverable Artifacts

| Artifact | Path | Size (Bytes) | SHA-256 |
| :--- | :--- | ---: | :--- |
| Windows x64 Single-File Executable | `dist/PSDVpnPro.exe` | 161,946,682 | `36F6507150A342316E4B6DA4F226CD02499D1112DCDEE53705DE25FC11D6BED9` |
| Windows x64 Portable Archive | `dist/PSDVpnPro-Portable-win-x64.zip` | 65,764,982 | `62934F2AFE858DD3D34F331E92E70F91B3DC1AF0DB7C4876615776DA464DF3AA` |
| Windows ARM64 Portable Archive | `dist/PSDVpnPro-Portable-win-arm64.zip` | 61,554,471 | `0D936EB5BEAC8F720F3CD38DAD62AA57B375AECE293568DD4A6CC1836F0D6756` |
| Android Release APK (Redmi Note 4) | `dist/apk/PSDVpnPro-RedmiNote4.apk` | 1,877,717 | `E585E090C93C5DB355F46D74809F719610594454AB3C511CB65D5187B55ADC6F` |
| PowerShell Installer Script | `dist/installer/install-psdvpnpro.ps1` | - | - |
| Inno Setup Installer Script | `dist/installer/PSDVpnPro.iss` | - | - |
| Engineering Handbook PDF | `dist/PSD_Vpn_Pro_Engineering_Handbook.pdf` | - | - |
| Verification Report PDF | `dist/PSD_Vpn_Pro_Verification_Report.pdf` | - | - |

---

## 2. Binary & PE Header Verification

- **`dist/PSDVpnPro.exe` (win-x64)**:
  - Published via `dotnet publish src/PSDVpnPro.Desktop/PSDVpnPro.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`
  - PE COFF Machine Field: `0x8664` (`AMD64` / x64), PE signature verified (`PE\0\0`).
- **`PSDVpnPro.exe` inside `dist/PSDVpnPro-Portable-win-arm64.zip` (win-arm64)**:
  - Published via `dotnet publish src/PSDVpnPro.Desktop/PSDVpnPro.Desktop.csproj -c Release -r win-arm64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`
  - Extracted binary size: `174,980,023` bytes.
  - PE COFF Machine Field: `0xAA64` (`ARM64`), PE signature verified (`PE\0\0`).
- **Portable Package Contents**:
  - `dist/PSDVpnPro-Portable-win-x64.zip`: `PSDVpnPro.exe`, `doLocalConf.xml` (`<PSDVpnProPortable enabled="true" />`), `LICENSE`, `README.md`, and `shared/` (`servers/locations.index.json`, `blocklists/`, `themes/themes.index.json`).
  - `dist/PSDVpnPro-Portable-win-arm64.zip`: `PSDVpnPro.exe`, `doLocalConf.xml` (`<PSDVpnProPortable enabled="true" />`), `LICENSE`, and `shared/`.

---

## 3. Android APK Verification (Xiaomi Redmi Note 4)

- **Target Configuration (`mobile/PSDVpn.Android/app/build.gradle.kts`)**:
  - `applicationId`: `com.psdtechnologies.psdvpnpro`
  - `minSdk`: `23` (Android 6.0 Marshmallow), `targetSdk`: `34`, `compileSdk`: `34`
  - `ndk.abiFilters`: `arm64-v8a`, `armeabi-v7a`
  - Release build: `isMinifyEnabled = true`, `isShrinkResources = true`, signed with `psd-release.jks`.
- **ZIP Archive Inspection (`dist/apk/PSDVpnPro-RedmiNote4.apk`)**:
  - Total entries: `761`
  - Verified core entries: `classes.dex` (1,482,872 bytes), `AndroidManifest.xml` (8,508 bytes), `resources.arsc` (718,300 bytes), `META-INF/CERT.SF`, `META-INF/CERT.RSA`.
  - Pure Kotlin/Java DEX payload with no native JNI `.so` dependencies, supporting both `arm64-v8a` and `armeabi-v7a` ABIs on low-RAM devices.

---

## 4. Test Suite Verification

- **.NET 8 xUnit Suite (`tests/PSDVpnPro.Tests/PSDVpnPro.Tests.csproj`)**:
  - **Result:** `5,209 / 5,209` passed (`0` failed, `0` skipped).
- **Android JUnit4 Suite (`mobile/PSDVpn.Android`)**:
  - **Command:** `.\gradlew.bat testReleaseUnitTest`
  - **Result:** `6 / 6` unit tests passed.

---

## 5. Shared Assets & Feature Inventory

- **Server Directory (`shared/servers/locations.index.json`)**: `107` countries, `336` state/city locations.
- **DNS Blocklists (`shared/blocklists/`)**: `11,000` rules across `ads.json`, `trackers.json`, `malware.json`, and `phishing.json`.
- **Theme Registry (`shared/themes/themes.index.json`)**: `1,051` themes (Windows System Default + 120+ built-in + indexed palettes).
- **Portable Mode**: Enabled via `doLocalConf.xml` beside `PSDVpnPro.exe` or `--portable` CLI argument.
