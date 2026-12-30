<p align="center">
  <img src="src/NexusTun.Desktop/Assets/nexustun_logo.png" width="88" alt="NexusTun">
</p>

<h1 align="center">NexusTun</h1>
<p align="center"><strong>Modern Windows client for Xray &amp; sing-box — 1-click TUN, Per-App Split Tunneling, Gaming Mode, and Kill Switch.</strong></p>
<p align="center">Windows 10/11 x64 · Portable · Xray &amp; sing-box · English &amp; Persian UI</p>
<p align="center">
  <a href="README.md">راهنمای فارسی</a> ·
  <a href="#quick-start">Quick start</a> ·
  <a href="https://github.com/NexusTun/NexusTun/releases">Releases</a> ·
  <a href="https://t.me/NexusTun">Telegram</a>
</p>

![NexusTun home screen showing connection controls, servers, and live traffic](docs/screenshots/home.en.png)

Import your subscription, pick a server, and choose which apps use the tunnel. NexusTun checks whether the connection works, remembers settings that worked on your network, and helps restore Windows network settings when you disconnect.

> ⭐ If you find **NexusTun** useful, consider giving the repository a **Star** at the top of the page to support future updates.

## Choose where your traffic goes

| Mode | Use it for | What happens |
| --- | --- | --- |
| **System Proxy** | Browsing and desktop apps | Apps that follow the Windows proxy use the selected server. Other apps can connect directly. |
| **TUN** | System-wide or per-app routing | A virtual adapter handles traffic according to your routing rules. Toggle **Split Tunneling** or **Kill Switch** directly from the home screen. |
| **Gaming** | Playing while other apps stay online | Select game executables to tunnel only those processes, or use a gaming profile across the system. |

## Quick start

You'll need a subscription URL or a compatible server configuration. NexusTun does not supply a VPN service.

1. Check [Releases](https://github.com/NexusTun/NexusTun/releases) for a Windows x64 portable ZIP. If a package isn't available yet, [build from source](#build-from-source).
2. Extract the entire archive to a writable folder. Keep the `bin` folder next to `NexusTun.exe`.
3. Run `NexusTun.exe`, add your subscription or paste a configuration link, then select a server.
4. Choose a mode and connect. Allow administrator access for TUN. Check the active mode and exit IP on the home screen.

## What NexusTun handles for you

### TUN setup and verification

**TunAutoPilot** tries compatible combinations of core, network stack, and MTU. It checks the core process, virtual adapter, and network reachability before saving a working profile for future connections.

If TUN cannot start, optional fallback can switch to System Proxy and show a warning. **Enabling the Kill Switch disables that fallback**, so a failed TUN attempt cannot silently reduce coverage to proxy-aware apps.

### Network recovery

- **DNS and proxy recovery** saves the previous Windows settings before changing them, restores them on disconnect, and checks for unfinished recovery at the next launch after an interruption.
- **Port conflicts** are handled by temporarily picking a free local port when the configured one is busy. Your saved port stays unchanged.
- **Routing presets** let you tunnel public traffic globally or reach Iranian destinations directly. Direct routes use your regular connection.
- **DNS options** include remote DNS over HTTPS, fallback resolvers, and Windows DNS cache clearing.

### Kill Switch scope

The optional TUN Kill Switch uses Windows Filtering Platform (WFP) to block direct IPv4 and IPv6 internet traffic if the tunnel core stops while NexusTun is running.

> [!IMPORTANT]
> Protection requires a server endpoint that resolves to IPv4. It applies only to standard TUN mode. The rules belong to the desktop process and are removed when it exits, including after a forced shutdown. They do not persist across reboots.

## Per-App Split Tunneling

Toggle **Split Tunnel** right from the home screen (available in TUN and Gaming modes) to control which apps use VPN:

- **Include mode (Selected apps only):** Only checked apps and games go through the VPN tunnel while the rest of Windows stays on your direct connection.
- **Exclude mode (All except selected):** All system traffic goes through VPN while checked apps bypass it directly.
- **Windows app discovery with native icons:** Automatically lists running and installed apps with real icons, and lets you add any `.exe` file or an entire game folder at once.
- **Home screen icon strip:** Displays icons of your selected apps directly under the Split Tunnel toggle for quick access.

> [!NOTE]
> **Split Tunneling** and **Kill Switch** are mutually exclusive (Kill Switch blocks all direct traffic). Enabling one automatically turns off the other while keeping your saved app list.

## Bilingual Interface (English & Persian)

- On first launch, NexusTun asks you to pick **English** or **Persian (فارسی)**.
- Switch languages anytime with one click in **Settings** — updates take effect immediately without restarting.

## Gaming Mode

![Gaming profile and game routing controls](docs/screenshots/gaming.en.png)

- **Game-only routing** lets you select game executables while downloads, voice chat, and other apps keep their usual route. Add launchers separately if they also need the tunnel.
- **Profile comparison** evaluates core, stack, and MTU combinations on the current network and remembers the preferred profile.
- **Live jitter and latency spikes** help you spot an unstable connection even when average response time looks good.
- **Native UDP** is available for compatible Shadowsocks servers.
- **Optional background limits** reduce competition from Windows BITS and Delivery Optimization downloads during play.

Profile measurements use network probes. Actual in-game latency depends on the game server and route.

## See what the connection is doing

![Live traffic and connection statistics](docs/screenshots/dashboard.en.png)

Track download and upload rates over **30 seconds or 2 minutes**, test speed, and compare server response times with latency measured through the tunnel. Check the exit country and hide the IP address before sharing a screenshot.

The clean dark interface adapts to your window size (available in both **English** and **Persian**). The live chart expands when maximized and folds away in compact windows. Tray controls, optional Windows startup, and a motion toggle keep everyday controls close at hand.

## Servers and subscriptions

- Manage multiple subscriptions and individual configurations in one searchable, grouped server list.
- Hover over a server and click the pin above its ping to keep it at the top.
- In the add dialog, choose **QR from screenshot** or press Ctrl+V in the link box to paste an image. Decoding runs locally. Review the link before adding it.
- When the provider supplies usage and expiry information, warnings appear at 10% remaining, data exhaustion, three days and 24 hours before expiry, and expiration. Usage reflects the latest subscription report.
- Refresh subscriptions on a schedule and filter out informational entries that aren't usable servers.
- Check traffic allowance and expiration when supplied by the provider.
- Get notified when a new NexusTun release is published on GitHub.

**Protocol compatibility** includes VLESS (REALITY, XTLS, XHTTP), VMess, Trojan, Shadowsocks, Hysteria2, TUIC, AnyTLS, Naive, and WireGuard. Available transports and features depend on the selected core and server configuration.

### Recover from an interrupted update

Automatic and manual downloads use the active connection. After a pause or unexpected exit, select the same package again. If the server accepts range requests, downloading resumes from the saved bytes. Later downloads remove inactive temporary files older than seven days.

Reconnection is off by default. When enabled, NexusTun attempts to reconnect only to the same server in the previous mode. The request expires after 30 minutes and can be used once. After a failed installation, reconnection requires a verified rollback or an installation that stopped before replacing files.

Start `NexusTun.exe` in the same folder, with the same account and administrator privileges used for the update. NexusTun checks for an interrupted installation before opening the database.

After rollback, NexusTun keeps the original backup for at least 24 hours after verifying the restored data. On a subsequent launch, it compares the live data with the backup again before cleanup. If validation fails, the backup remains in place.

Automatic reconnection also checks the previous Kill Switch state and Split Tunnel rules. If they cannot be restored, reconnect manually. After the 24-hour hold, **Settings → Backups** lets you remove old program files while keeping the original settings in `.nexustun-archive-<id>/original-config`. Keep that folder private. Move the Portable folder only after installation or recovery finishes. Verified backups moved with the folder are left untouched.

If the main executable cannot start, close all instances of this installation. The updater keeps a copy of the previous version at `.nexustun-update-<id>/NexusTun-Recovery.exe` inside the installation folder. Run only the copy created by that update. If several folders exist and you cannot identify the correct one, avoid running an unknown executable.

If recovery stops, keep the update folders, `guiConfigs` and `guiLogs` in place. After a successful rollback, any settings changed by the failed version are kept in `.nexustun-recovery-<id>/guiConfigs`. Keep these folders private as they may contain credentials and subscription links.

## Build from source

On Windows x64, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). From the repository root, run these commands in PowerShell.

```powershell
.\scripts\fetch-assets.ps1
dotnet build src\NexusTun.sln -c Release
.\publish-portable.ps1
```

The first script downloads the network cores, Wintun, and routing data. The last script checks the required files and creates the portable ZIP.

## Project and credits

NexusTun builds on [v2rayN](https://github.com/2dust/v2rayN)'s `ServiceLib`. The WPF interface lives in [NexusTun.Desktop](src/NexusTun.Desktop), while [NexusTun.Core](src/NexusTun.Core) handles connection checks, gaming profiles, network recovery, and WFP rules. Networking is powered by [Xray-core](https://github.com/XTLS/Xray-core) and [sing-box](https://github.com/SagerNet/sing-box).

[Report a bug](https://github.com/NexusTun/NexusTun/issues) with your Windows version, NexusTun version, connection mode, and steps to reproduce. Remove subscription links, credentials, and personal IP addresses from logs and screenshots.

Licensed under [GPL-3.0](LICENSE).
