<p align="center">
  <img src="src/NexusTun.Desktop/Assets/nexustun_logo.png" alt="NexusTun" width="96" />
</p>

<h1 align="center">NexusTun</h1>

<p align="center">
  A modern Windows desktop proxy &amp; TUN client forked from <a href="https://github.com/2dust/v2rayN">v2rayN</a>, powered by Xray-core and sing-box.
</p>

<p align="center">
  <a href="https://github.com/NexusTun/NexusTun/releases">Releases</a> ·
  <a href="https://t.me/NexusTun">Telegram</a> ·
  <a href="#فارسی">نسخه فارسی</a>
</p>

---

## Overview

**NexusTun** is a Windows WPF client built on top of `v2rayN`'s `ServiceLib` core. Upstream changes to `ServiceLib` are kept minimal; the connection orchestrator, Windows networking features, gaming profiler, and UI live in separate projects (`NexusTun.Core` and `NexusTun.Desktop`).

## Features & Optimizations Added in This Fork

### Windows Networking & Stability
- **WFP-based TUN Kill Switch**: Installs dynamic Windows Filtering Platform (WFP) IPv4/IPv6 packet and ALE rules bound to the desktop process before core startup, allowing only loopback, the resolved server endpoint for `xray.exe`/`sing-box.exe`, and the active TUN interface. Prevents direct traffic leaks if the TUN core exits unexpectedly.
- **Atomic DNS & System Proxy Rollback**: Backs up active NIC DNS settings (DHCP or static) and Windows system proxy state before applying changes, and automatically restores them on disconnect, exit, or unclean shutdown.
- **Smart Anti-Censorship DNS**: Configures remote DoH resolvers with foreign-first and domestic fallback chains for reliable domain resolution.
- **Automatic Local Port Fallback**: Detects port `10808` collisions (for example, when another proxy client is already running) and transparently falls back to a temporary free port for the active session.
- **TUN Auto-Pilot & Proxy Fallback**: Verifies that the core process and Wintun adapter are actually up before reporting a connected state, with optional automatic fallback to System Proxy mode when elevation or driver access is unavailable.

### Gaming Mode & Latency Tuning
- **Auto Core, Stack & MTU Profiling**: Evaluates compatible `sing-box` / `Xray` core, TUN stack (`system` / `gvisor`), and MTU candidates (e.g. `1408`, `1500`) to pick the lowest-cost profile for the current network.
- **Native Shadowsocks UDP Profile**: Optimizes UDP handling for Shadowsocks connections in Gaming mode.
- **Jitter & Spike Scoring**: Continuously tracks latency samples, packet failures, jitter, and latency spikes to score connection stability.
- **Per-Network Quality Cache**: Stores the best-performing profile per network/server fingerprint so subsequent connections start with optimal settings immediately.
- **Game-Only Split Tunneling**: Routes selected game executables (`.exe`) through the tunnel while keeping other system traffic untouched.
- **Optional Background Bandwidth Limiter**: Temporarily restricts Windows background downloads (BITS / Delivery Optimization) during gaming sessions and restores original policies on disconnect.

### UI, Telemetry & Quality of Life
- **Redesigned Dark WPF Interface (RTL / Persian)**: Full right-to-left layout with Vazirmatn typography, custom charts (live download/upload wave charts, ping/jitter indicators, session usage), country flags, and tray controls.
- **1-RTT Warm Keep-Alive Ping**: Measures real tunnel latency over a persistent warm connection instead of cold TLS handshakes.
- **Multi-Subscription & Single-Config Management**: Supports multiple subscription links with quota/expiry parsing, server remark parsing, inline server editing, and single-config import.
- **Iran & Global Routing Presets**: Ships with ready-to-use Global (full tunnel) and Iran (direct domestic sites) routing presets out of the box.

---

## Building from Source

### Requirements
- Windows 10/11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/)

### Steps

```powershell
# 1. Fetch core binaries and geo assets (xray, sing-box, wintun, geoip/geosite, srs)
.\scripts\fetch-assets.ps1

# 2. Build the solution
dotnet build src\NexusTun.sln -c Release

# 3. Package a portable Windows x64 build
.\publish-portable.ps1
```

---

<div dir="rtl" align="right">

<h2 id="فارسی" dir="rtl">فارسی</h2>

<p dir="rtl">
<strong>NexusTun</strong> یک کلاینت دسکتاپ ویندوز مبتنی بر هسته <code>ServiceLib</code> از پروژه متن‌باز <a href="https://github.com/2dust/v2rayN">v2rayN</a> است که از هسته‌های <strong>Xray-core</strong> و <strong>sing-box</strong> پشتیبانی می‌کند. منطق اصلی شبکه، مدیریت اتصال، حالت گیمینگ و رابط کاربری به‌صورت جداگانه در پروژه‌های <code>NexusTun.Core</code> و <code>NexusTun.Desktop</code> پیاده‌سازی شده‌اند.
</p>

<h3 dir="rtl">قابلیت‌ها و بهینه‌سازی‌های این پروژه</h3>

<ul dir="rtl">
  <li dir="rtl"><strong>Kill Switch اختصاصی TUN با Windows Filtering Platform (WFP):</strong> ایجاد نشست پویا و فیلترهای IPv4/IPv6 پیش از اجرای هسته، با محدودسازی ترافیک مستقیم به سرور مقصد فقط برای <code>xray.exe</code> و <code>sing-box.exe</code> و جلوگیری از نشت ترافیک هنگام توقف ناگهانی هسته.</li>
  <li dir="rtl"><strong>بازیابی اتمیک DNS و پروکسی ویندوز:</strong> پشتیبان‌گیری خودکار از تنظیمات DNS کارت شبکه و پروکسی سیستم پیش از اتصال و بازگردانی کامل آن‌ها هنگام قطع اتصال یا خروج غیرمنتظره.</li>
  <li dir="rtl"><strong>حالت Gaming پیشرفته:</strong> انتخاب خودکار هسته، stack و MTU مناسب، پروفایل UDP بومی برای Shadowsocks، پایش Jitter و جهش پینگ، حافظه کیفیت شبکه برای هر ترکیب شبکه و سرور، تونل اختصاصی برای فایل‌های اجرایی بازی (<code>.exe</code>) و محدودسازی اختیاری دانلودهای پس‌زمینه ویندوز.</li>
  <li dir="rtl"><strong>مدیریت هوشمند DNS و پورت:</strong> پیکربندی DNS ضدسانسور با تقدم سرویس‌های خارجی و fallback داخلی، و جابه‌جایی خودکار پورت محلی هنگام تداخل با پورت <code>10808</code>.</li>
  <li dir="rtl"><strong>بررسی واقعی اتصال و Fallback خودکار:</strong> تأیید بالا آمدن واقعی پردازش هسته و کارت شبکه Wintun و امکان بازگشت خودکار به حالت Proxy در صورت نبود دسترسی Admin.</li>
  <li dir="rtl"><strong>رابط کاربری مدرن و تمام‌راست‌چین (RTL):</strong> طراحی تیره با فونت Vazirmatn، نمودارهای زنده مصرف، سرعت و پینگ واقعی 1-RTT با اتصال Keep-Alive، مدیریت چند اشتراک با نمایش حجم و تاریخ انقضا، بررسی خودکار آپدیت از گیت‌هاب و پیش‌فرض‌های مسیریابی ایران (Global و دور زدن سایت‌های داخلی).</li>
</ul>

</div>

---

## Credits & License

NexusTun is a fork of [2dust/v2rayN](https://github.com/2dust/v2rayN) and uses [Xray-core](https://github.com/XTLS/Xray-core) and [sing-box](https://github.com/SagerNet/sing-box).

Licensed under the **GNU General Public License v3.0** — see [LICENSE](LICENSE) for details.
