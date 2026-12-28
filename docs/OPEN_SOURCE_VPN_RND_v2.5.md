# Open-Source Free VPN Region Expansion R&D (v2.5.0)

**Product:** PSD VPN Pro v2.5.0  
**Author:** Prabhu Kannan (PSD Technologies) | `prabhukannanmail@gmail.com`

---

## 1. Live Multi-Source Directory Findings
Before implementing v2.5.0, three live open-source VPN/exit networks were probed directly:

1. **Tor Onionoo (`https://onionoo.torproject.org/details?running=true&flag=Exit`)**:
   - **3,017** live running exit relays across **52** countries.
   - Strongest coverage in North America (`US`), Europe (`NL`, `DE`, `SE`, `AT`, `FR`, `RO`, `NO`, `PL`, `CH`, `LU`, `DK`, `FI`, `IS`, `GB`), and Asia-Pacific (`SG`, `HK`, `ID`, `AU`).
2. **RiseupVPN / LEAP (`https://api.black.riseup.net/3/config/eip-service.json`)**:
   - **16** live open-source non-profit gateways across **6** cities (`Amsterdam`, `Miami`, `Montreal`, `New York City`, `Paris`, `Seattle`).
3. **VPNGate Academic Relay Network (`https://www.vpngate.net/api/iphone/`)**:
   - **92** live public relays across **7** countries (`KR`: 42, `JP`: 40, `TH`: 4, `US`: 2, `FR`: 2, `RO`: 1, `VN`: 1), adding high-availability Asia-Pacific coverage in **Japan (`JP`)**, **South Korea (`KR`)**, and **Thailand (`TH`)**.

## 2. Enhancements Implemented in v2.5.0 (PC & Mobile)
- **Expanded Working Region Coverage**: Merged Tor Onionoo + RiseupVPN + VPNGate into both PC and Android server directories (`55+` verified working countries, `180+` working PC locations, `80+` working Android locations).
- **Live Open-Source Relay Sync (`Sync Live Relays`)**: Both PC (`ServerDirectoryService.SyncLiveOpenSourceRelaysAsync`) and Android (`ServerDirectory.syncLiveOpenSourceRelaysAsync`) can refresh live exit relay counts directly from Onionoo + VPNGate at runtime.
- **SOCKS5 Circuit Readiness Handshake**: `VpnTunnelEngine.cs` verifies the local SOCKS5 listener (`0x05, 0x01, 0x00`) immediately after Tor reaches `Bootstrapped 100%`.
