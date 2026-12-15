# Gap Analysis: PSD VPN Pro v2.0.0 vs Top 100 PC & Mobile VPNs

**Author:** Prabhu Kannan (PSD Technologies) | `prabhukannanmail@gmail.com`  
**Scope:** Comparison of PSD VPN Pro v2.0.0 against the Top 100 commercial and open-source PC/Mobile VPNs (Mullvad, Proton VPN, IVPN, NordVPN, ExpressVPN, Surfshark, Windscribe, AirVPN, AmneziaVPN, Sing-box, Orbot, RethinkDNS, Blokada, Tailscale, etc.).

---

## 1. What PSD VPN Pro v2.0.0 Already Has
- 14 locked core interfaces (`IVpnTunnelEngine`, `IWireGuardManager`, `IOpenVpnManager`, `IObfuscationEngine`, `IKillSwitchService`, `ISplitTunnelService`, `IDnsPrivacyEngine`, `IServerDirectoryService`, `IMultiHopRouter`, `ILeakAuditService`, `IProfileImporter`, `IPortablePathResolver`, `IThemeRegistry`, `IExperienceModeService`).
- 107 countries / 336 state-city directory entries, 11,000 DNS blocklist rules, 1,051 UI themes, 4-tier Adaptive UI (`Basic`, `Moderate`, `Recommended`, `Advanced`), True Portable Mode (`doLocalConf.xml` / `--portable`), and Redmi Note 4 Android APK (`minSdk 23`, `arm64-v8a` + `armeabi-v7a`).

## 2. Missing Features Identified Against Top-100 VPNs
1. **Out-of-the-Box Real Global System Tunneling (Zero External Setup)**:
   - *Top-100 Standard*: Users click Connect and the entire OS routes through a real encrypted tunnel without installing external `wireguard.exe` or renting a VPS.
   - *Gap*: `VpnTunnelEngine` previously ran in simulation mode when `wireguard.exe`/`openvpn.exe` were absent.
   - *Fix*: Embed **Tor** (`tor.exe`, 3-hop decentralized onion routing with country `ExitNodes`) + **Sing-box** (`sing-box.exe` + `wintun.dll` system-wide TUN adapter with `auto_route: true` and `strict_route: true`) directly in `runtimes/win-x64/`, plus live `sing-box` / `wireguard.exe` / `openvpn.exe` execution for imported profiles.
2. **Windows Background Taskbar / System Tray Operation**:
   - *Top-100 Standard*: Closing or minimizing the window keeps the VPN connected in the Windows System Tray with right-click quick actions (Connect Fastest, Disconnect, Kill Switch, Open, Exit) and balloon notifications.
   - *Gap*: Closing `MainWindow` previously exited the application.
   - *Fix*: Add native Windows System Tray (`NotifyIcon`) with minimize-to-tray, close-to-tray, live connection status icon/tooltip, and quick-action context menu.
3. **Android Persistent Background Notification Bar with Interactive Shortcuts**:
   - *Top-100 Standard*: Android VPNs (`Orbot`, `Proton VPN`, `Mullvad`, `RethinkDNS`) run as a persistent foreground service in the notification shade with one-tap action buttons (**Disconnect**, **Reconnect / Fastest**, **Kill Switch / Ad-Block**), live throughput/server info, and `START_STICKY` background survival.
   - *Gap*: `PSDVpnService` had a basic notification without interactive action shortcuts or live packet-loop stats.
   - *Fix*: Add `PendingIntent` broadcast/service action shortcuts (`ACTION_DISCONNECT`, `ACTION_CONNECT_FASTEST`, `ACTION_TOGGLE_ADBLOCK`), live throughput/elapsed-time updates, and `VpnService` packet loop with on-device DNS sinkhole + IPv6 leak guard.
4. **Live Public IP & GeoIP Verification**:
   - *Top-100 Standard*: Displays the actual external public IPv4/GeoIP before and after connecting (`api.ipify.org` / `ipapi.co`) and runs real DNS/IPv6 leak checks.
   - *Gap*: `LeakAuditService` only checked local preferences/state.
   - *Fix*: Perform live HTTP public IP lookup + DNS/IPv6 check in `LeakAuditService` and display the live Exit IP in the Quick Connect hero card.
5. **Session Uptime Timer & Network/Wi-Fi Auto-Protect Monitor**:
   - *Top-100 Standard*: Shows live connection duration (`HH:MM:SS`) and monitors OS network interface changes (`NetworkChange.NetworkAvailabilityChanged`) to auto-protect untrusted networks.
   - *Gap*: No live session timer or OS network change listener.
   - *Fix*: Add `ConnectedDuration` timer and `NetworkChange` listener in `MainViewModel`.
