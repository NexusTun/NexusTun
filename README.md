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

---

## Why NexusTun?

`v2rayN` is powerful, but getting **TUN mode**, DNS, routing, and gaming working reliably on Windows often requires digging through dozens of technical settings, fixing broken defaults, and recovering Windows proxy/DNS manually after crashes.

**NexusTun** keeps `v2rayN`'s battle-tested `ServiceLib` core underneath while replacing the desktop experience and connection layer with `NexusTun.Core` and `NexusTun.Desktop`:

### Key Features & Improvements

- **Effortless 1-Click TUN Mode (`TunAutoPilot`)**: Automatically selects and verifies the best TUN profile (`sing-box` mixed/gvisor or native `Xray` TUN, stack, and MTU), remembers the working profile for instant future connects, confirms the Wintun adapter and core process are actually up, and gracefully falls back to System Proxy if Admin privileges or Wintun are unavailable.
- **Ready Out of the Box (No Manual Tweaking)**: Replaces legacy defaults (`MTU 9000`, Chinese DNS/whitelist) with clean Global & Iran routing presets, automatic core selection per protocol (`Xray` for VLESS/xhttp/VMess/Trojan/SS, `sing-box` for Hysteria2/TUIC), and foreign-first DNS with domestic fallback.
- **WFP TUN Kill Switch**: Uses Windows Filtering Platform (dynamic session bound to the desktop process) to block direct IPv4/IPv6 leaks if the TUN core stops unexpectedly, allowing only loopback, the active TUN interface, and the resolved server endpoint for `xray.exe` / `sing-box.exe`.
- **Safe Network Recovery & Port Guard**: Backs up Windows NIC DNS and system proxy state before connecting and automatically restores them on disconnect or crash. If port `10808` is occupied by another client, temporarily shifts to a free local port without breaking your saved settings.
- **Gaming Mode**: Automatically profiles core, stack, and MTU per network and caches the lowest-jitter profile, optimizes native Shadowsocks UDP, tracks live jitter/spikes, supports game-only `.exe` split tunneling, and optionally throttles Windows background downloads (BITS / Delivery Optimization) during gameplay.
- **Clean Subscription & Telemetry Experience**: Multi-subscription + single-config management with automatic quota/expiry display, dummy info-node filtering, real end-to-end tunnel ping (plus warm 1-RTT live ping), live speed/usage charts, IP/country display with IP masking, built-in speed test, and automatic GitHub Release update checks.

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
هدف اصلی NexusTun این بوده که دردسرهای همیشگی <code>v2rayN</code> روی ویندوز — مخصوصاً راه‌اندازی <strong>حالت TUN</strong>، تنظیمات پیچیده هسته و DNS، و خراب شدن اینترنت بعد از کرش — را یک‌بار برای همیشه حل کند تا کاربر فقط با یک کلیک وصل شود.
</p>

<h3 dir="rtl">برتری‌ها و امکانات اصلی</h3>

<ul dir="rtl">
  <li dir="rtl"><strong>اتصال راحت و تک‌کلیک در حالت TUN (بدون درگیری با تنظیمات):</strong> دیگر نیازی نیست در تنظیمات شلوغ دنبال Stack، MTU، درایور Wintun یا تیک‌های مختلف بگردید. برنامه به‌صورت خودکار بهترین پروفایل TUN را روی اینترنت شما تست و انتخاب می‌کند، برای اتصال‌های بعدی ذخیره می‌کند، بالا آمدن واقعی کارت شبکه TUN را چک می‌کند و اگر دسترسی Admin نداشته باشید، می‌تواند خودکار به حالت Proxy برگردد.</li>
  <li dir="rtl"><strong>آماده برای اینترنت ایران از لحظه اول:</strong> تمام پیش‌فرض‌های نامناسب (مثل تنظیمات و DNS چینی و MTU 9000) حذف شده‌اند. دو حالت آماده مسیریابی (عبور همه ترافیک از VPN یا باز کردن مستقیم سایت‌های ایرانی)، انتخاب خودکار هسته مناسب هر پروتکل (<code>Xray</code> و <code>sing-box</code>) و DNS خارجی با پشتیبان داخلی از ابتدا تنظیم هستند.</li>
  <li dir="rtl"><strong>Kill Switch واقعی روی TUN:</strong> با استفاده از فایروال داخلی ویندوز (WFP)، اگر هسته VPN وسط کار ناگهانی متوقف شود، ترافیک مستقیم IPv4 و IPv6 مسدود می‌ماند تا آی‌پی واقعی شما لو نرود.</li>
  <li dir="rtl"><strong>جلوگیری از قفل شدن اینترنت و تداخل پورت:</strong> قبل از اتصال از تنظیمات DNS و پروکسی ویندوز بکاپ می‌گیرد و پس از قطع اتصال یا کرش ناگهانی، اینترنت سیستم را دقیقاً به حالت قبلی برمی‌گرداند. اگر پورت <code>10808</code> توسط برنامه دیگری (مثل v2rayN) اشغال باشد، به‌صورت موقت روی یک پورت آزاد دیگر وصل می‌شود.</li>
  <li dir="rtl"><strong>حالت گیمینگ (Gaming Mode):</strong> بهترین ترکیب هسته، Stack و MTU را برای شبکه شما اندازه‌گیری و ذخیره می‌کند، از UDP بومی برای Shadowsocks پشتیبانی می‌کند، نوسان پینگ (Jitter) و جهش‌ها را زنده نشان می‌دهد، امکان تونل اختصاصی فقط برای فایل اجرایی بازی (<code>.exe</code>) را دارد و در صورت تمایل دانلودهای پس‌زمینه ویندوز را حین بازی محدود می‌کند.</li>
  <li dir="rtl"><strong>مدیریت کامل اشتراک‌ها، پینگ واقعی و داشبورد زنده:</strong> پشتیبانی از چند لینک اشتراک و تک‌کانفیگ با نمایش حجم و روزهای باقی‌مانده، فیلتر خودکار نودهای نمایشی/اطلاع‌رسانی، گرفتن پینگ واقعی از داخل تونل (نه صرفاً پینگ آی‌پی ورودی)، نمودارهای زنده سرعت و مصرف، نمایش آی‌پی و کشور با دکمه مخفی‌سازی آی‌پی، تست سرعت داخلی و اطلاع‌رسانی خودکار نسخه‌های جدید از گیت‌هاب.</li>
</ul>

</div>

---

## Credits & License

NexusTun is built on [2dust/v2rayN](https://github.com/2dust/v2rayN)'s `ServiceLib` and uses [Xray-core](https://github.com/XTLS/Xray-core) and [sing-box](https://github.com/SagerNet/sing-box).

Licensed under the **GNU General Public License v3.0** — see [LICENSE](LICENSE) for details.
