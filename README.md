<p align="center">
  <img src="src/NexusTun.Desktop/Assets/nexustun_logo.png" alt="NexusTun" width="96" />
</p>

<h1 align="center">NexusTun</h1>

<p align="center">
  A modern Windows desktop client for <strong>Xray</strong> and <strong>sing-box</strong> built on <a href="https://github.com/2dust/v2rayN">v2rayN</a>'s <code>ServiceLib</code> — designed to make TUN mode, gaming, and daily use effortless out of the box.
</p>

<p align="center">
  <a href="https://github.com/NexusTun/NexusTun/releases">Releases</a> ·
  <a href="https://t.me/NexusTun">Telegram</a> ·
  <a href="#فارسی">نسخه فارسی</a>
</p>

<p align="center">
  <img src="docs/screenshots/home.png" alt="NexusTun Home" width="880" />
</p>

<details>
  <summary><strong>More Screenshots (Live Dashboard &amp; Gaming Mode)</strong></summary>
  <br />
  <p align="center">
    <img src="docs/screenshots/dashboard.png" alt="NexusTun Live Dashboard" width="880" />
  </p>
  <p align="center">
    <img src="docs/screenshots/gaming.png" alt="NexusTun Gaming Mode" width="880" />
  </p>
</details>

---

## Why NexusTun?

`v2rayN` is powerful, but getting **TUN mode**, DNS, routing, and gaming working reliably on Windows often requires digging through dozens of technical settings, fixing broken defaults, and recovering Windows proxy/DNS manually after crashes.

**NexusTun** keeps `v2rayN`'s battle-tested `ServiceLib` core underneath while replacing the desktop experience and connection layer with `NexusTun.Core` and `NexusTun.Desktop`:

### Key Features & Improvements

- **Effortless 1-Click TUN Mode (`TunAutoPilot`)**: Automatically selects and verifies the best TUN profile (`sing-box` mixed/gvisor or native `Xray` TUN, stack, and MTU), remembers the working profile for instant future connects, confirms the Wintun adapter and core process are actually up, and gracefully falls back to System Proxy if Admin privileges or Wintun are unavailable.
- **Full Protocol Support**: Supports **VLESS (XTLS / Reality / xhttp)**, **VMess**, **Trojan**, **Shadowsocks**, **Hysteria2**, **TUIC**, **AnyTLS**, **Naive**, and **WireGuard** with automatic core selection (`Xray` and `sing-box`).
- **DNS & IP Leak Protection + WFP Kill Switch**: Uses remote DoH resolvers, automatic Windows DNS cache flushing, IPv6 leak blocking, and a native **Windows Filtering Platform (WFP)** TUN Kill Switch (dynamic session bound to the desktop process) that blocks direct IPv4/IPv6 traffic if the core stops unexpectedly.
- **Ready Out of the Box**: Replaces legacy defaults (`MTU 9000`, Chinese DNS/whitelist) with clean Global & Iran routing presets and foreign-first DNS with domestic fallback.
- **Safe Network Recovery & Port Guard**: Backs up Windows NIC DNS and system proxy state before connecting and automatically restores them on disconnect or crash. If port `10808` is occupied by another client, temporarily shifts to a free local port without breaking your saved settings.
- **Gaming Mode**: Automatically profiles core, stack, and MTU per network and caches the lowest-jitter profile, optimizes native Shadowsocks UDP, tracks live jitter/spikes, supports game-only `.exe` split tunneling, and optionally throttles Windows background downloads (BITS / Delivery Optimization) during gameplay.
- **Modern Dark UI/UX & Live Dashboard**: Redesigned dark-violet WPF interface with custom vector charts, smooth animations (with a motion toggle), system tray controls, real end-to-end tunnel ping (plus warm 1-RTT live ping), IP/country display with one-click IP masking, and a built-in speed test.
- **Smart Subscriptions & Auto-Updates**: Multi-subscription and single-config management with **automatic scheduled subscription updates**, automatic quota/expiry display, automatic filtering of dummy info configs, and automatic GitHub Release update notifications.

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
<strong>NexusTun</strong> یک کلاینت ویندوزی مدرن برای هسته‌های <strong>Xray</strong> و <strong>sing-box</strong> است که روی موتور <code>ServiceLib</code> از پروژه <a href="https://github.com/2dust/v2rayN">v2rayN</a> ساخته شده است.
</p>

<p dir="rtl">
هدف اصلی NexusTun این بوده که دردسرهای همیشگی <code>v2rayN</code> روی ویندوز — مخصوصاً راه‌اندازی <strong>حالت TUN</strong>، تنظیمات پیچیده هسته و DNS، و خراب شدن اینترنت بعد از کرش — را یک‌بار برای همیشه حل کند تا کاربر در یک محیط گرافیکی مدرن و روان، فقط با یک کلیک وصل شود.
</p>

<h3 dir="rtl">برتری‌ها و امکانات اصلی</h3>

<ul dir="rtl">
  <li dir="rtl"><strong>اتصال راحت و تک‌کلیک در حالت TUN (بدون درگیری با تنظیمات):</strong> دیگر نیازی نیست در تنظیمات شلوغ دنبال Stack، MTU، درایور Wintun یا تیک‌های مختلف بگردید. برنامه به‌صورت خودکار بهترین پروفایل TUN را روی اینترنت شما تست و انتخاب می‌کند، برای اتصال‌های بعدی ذخیره می‌کند، بالا آمدن واقعی کارت شبکه TUN را چک می‌کند و اگر دسترسی Admin نداشته باشید، می‌تواند خودکار به حالت Proxy برگردد.</li>
  <li dir="rtl"><strong>پشتیبانی کامل از پروتکل‌های روز:</strong> پشتیبانی کامل از <strong>VLESS (شامل Reality و xhttp)</strong>، <strong>VMess</strong>، <strong>Trojan</strong>، <strong>Shadowsocks</strong>، <strong>Hysteria2</strong>، <strong>TUIC</strong>، <strong>AnyTLS</strong>، <strong>Naive</strong> و <strong>WireGuard</strong> همراه با انتخاب خودکار بهترین هسته (<code>Xray</code> یا <code>sing-box</code>) برای هر پروتکل.</li>
  <li dir="rtl"><strong>جلوگیری حداکثری از نشت DNS و IP + Kill Switch واقعی:</strong> استفاده از DNS رمزنگاری‌شده (DoH)، پاکسازی خودکار کش DNS ویندوز، جلوگیری از نشت IPv6 و وب‌ترافیک در حالت TUN، و <strong>Kill Switch</strong> اختصاصی با فایروال داخلی ویندوز (WFP) که در صورت توقف ناگهانی هسته VPN، تمام ترافیک مستقیم IPv4 و IPv6 را مسدود نگه می‌دارد تا آی‌پی واقعی شما لو نرود.</li>
  <li dir="rtl"><strong>رابط کاربری مدرن و تجربه کاربری روان (UI/UX):</strong> طراحی کاملاً جدید و تیره با تم بنفش اختصاصی، فونت فارسی خوانا، انیمیشن‌های نرم (با دکمه خاموش/روشن کردن انیمیشن برای سیستم‌های ضعیف‌تر)، کنترل سریع از System Tray، نمودارهای زنده سرعت و مصرف، نمایش آی‌پی و کشور با دکمه مخفی‌سازی آی‌پی و تست سرعت داخلی.</li>
  <li dir="rtl"><strong>آماده برای اینترنت ایران از لحظه اول:</strong> تمام پیش‌فرض‌های نامناسب (مثل تنظیمات و DNS چینی و MTU 9000) حذف شده‌اند. دو حالت آماده مسیریابی (عبور همه ترافیک از VPN یا باز کردن مستقیم سایت‌های ایرانی) و DNS خارجی با پشتیبان داخلی از ابتدا تنظیم هستند.</li>
  <li dir="rtl"><strong>جلوگیری از قفل شدن اینترنت و تداخل پورت:</strong> قبل از اتصال از تنظیمات DNS و پروکسی ویندوز بکاپ می‌گیرد و پس از قطع اتصال یا کرش ناگهانی، اینترنت سیستم را دقیقاً به حالت قبلی برمی‌گرداند. اگر پورت <code>10808</code> توسط برنامه دیگری (مثل v2rayN) اشغال باشد، به‌صورت موقت روی یک پورت آزاد دیگر وصل می‌شود.</li>
  <li dir="rtl"><strong>حالت گیمینگ (Gaming Mode):</strong> بهترین ترکیب هسته، Stack و MTU را برای شبکه شما اندازه‌گیری و ذخیره می‌کند، از UDP بومی برای Shadowsocks پشتیبانی می‌کند، نوسان پینگ (Jitter) و جهش‌ها را زنده نشان می‌دهد، امکان تونل اختصاصی فقط برای فایل اجرایی بازی (<code>.exe</code>) را دارد و در صورت تمایل دانلودهای پس‌زمینه ویندوز را حین بازی محدود می‌کند.</li>
  <li dir="rtl"><strong>مدیریت هوشمند اشتراک‌ها و آپدیت خودکار:</strong> پشتیبانی از چند لینک اشتراک و تک‌کانفیگ، <strong>آپدیت خودکار اشتراک‌ها در پس‌زمینه</strong>، نمایش حجم مصرفی و روزهای باقی‌مانده، <strong>فیلتر خودکار کانفیگ‌های نمایشی (اطلاعات اشتراک)</strong>، گرفتن پینگ واقعی از داخل تونل (نه صرفاً پینگ آی‌پی ورودی) و اطلاع‌رسانی خودکار نسخه‌های جدید نرم‌افزار از گیت‌هاب.</li>
</ul>

</div>

---

## Credits & License

NexusTun is built on [2dust/v2rayN](https://github.com/2dust/v2rayN)'s `ServiceLib` and uses [Xray-core](https://github.com/XTLS/Xray-core) and [sing-box](https://github.com/SagerNet/sing-box).

Licensed under the **GNU General Public License v3.0** — see [LICENSE](LICENSE) for details.
