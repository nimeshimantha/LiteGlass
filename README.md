<div align="center">

<h1>🪟 LiteGlass: Ultra-Lightweight Native Glass Widget Engine for Windows</h1>

<p><strong>Zero-bloat, Native AOT desktop widget suite with DWM Acrylic/Mica glass rendering, Rainmeter-inspired clocks, opt-in Widget Gallery, real-time hardware telemetry, SMTC media controls, WASAPI audio spectrum, and one-click GitHub updates.</strong></p>

<p>
  <img src="https://img.shields.io/badge/C%23-512BD4?style=for-the-badge&logo=csharp&logoColor=white" alt="C#" />
  <img src="https://img.shields.io/badge/.NET_10_NATIVE_AOT-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10 Native AOT" />
  <img src="https://img.shields.io/badge/WIN32_API-0078D6?style=for-the-badge&logo=windows&logoColor=white" alt="Win32 API" />
  <img src="https://img.shields.io/badge/DIRECT2D-00599C?style=for-the-badge&logoColor=white" alt="Direct2D" />
  <img src="https://img.shields.io/badge/DWM_ACRYLIC_%26_MICA-0EA5E9?style=for-the-badge&logoColor=white" alt="DWM Acrylic &amp; Mica" />
  <img src="https://img.shields.io/badge/WASAPI_%26_SMTC-10B981?style=for-the-badge&logoColor=white" alt="WASAPI &amp; SMTC" />
</p>

<p>
  <a href="LICENSE"><img src="https://img.shields.io/badge/LICENSE-MIT-EAB308?style=for-the-badge" alt="License: MIT" /></a>
</p>

<p>
  <a href="#overview">Overview</a> •
  <a href="#tech-stack--architecture">Tech Stack &amp; Architecture</a> •
  <a href="#built-in-widgets">Built-in Widgets</a> •
  <a href="#widget-gallery--auto-updater">Gallery &amp; Updater</a> •
  <a href="#configuration-schema">Configuration Schema</a> •
  <a href="#quick-start">Quick Start</a>
</p>

</div>

---

## 🌟 Overview

**LiteGlass** is a self-contained, single-binary desktop widget engine for **Windows 10 and Windows 11** engineered for **< 25 MB RAM** and **< 0.5% idle CPU**, delivering cohesive frosted-glass desktop widgets out of the box with zero `.rmskin` packages or third-party skin dependencies.

- **Native DWM Glass Compositing:** Leverages `DwmSetWindowAttribute` with `DWMWA_SYSTEMBACKDROP_TYPE` (`DWMSBT_TRANSIENTWINDOW` for Acrylic and `DWMSBT_MAINWINDOW` for Mica) paired with `DwmExtendFrameIntoClientArea` and a Windows 10 `SetWindowCompositionAttribute` fallback for hardware-accelerated translucent surfaces—plus per-widget **Glass Background (On/Off)** for borderless desktop typography.
- **Persistent Desktop Pinning & Ghost Mode:** Hooks widget windows into the Windows `WorkerW` desktop layer behind `SHELLDLL_DefView` so `Win + D` keeps widgets visible on the desktop, alongside per-widget `WS_EX_TRANSPARENT` click-through ("Ghost Mode") and `Scale (80% – 150%)`.
- **Zero-Bloat Native AOT Execution:** Compiles natively with `<PublishAot>true</PublishAot>`, `[LibraryImport]` P/Invoke declarations, raw COM vtables for WASAPI, and `System.Text.Json` source generation (`[JsonSerializable]`)—with zero `System.Windows.Forms`, WPF, WinUI 3, WebView2, or SkiaSharp dependencies.
- **Event-Driven Dirty Rendering & Fullscreen Auto-Pause:** Eliminates 60 FPS spin loops by invalidating Direct2D render targets only when telemetry ticks, SMTC media events fire, or WASAPI detects active audio (~30 FPS during playback), while polling `SHQueryUserNotificationState` (`shell32.dll`) to automatically pause polling and rendering during fullscreen DirectX/Vulkan games or presentations.

---

## 🛠️ Tech Stack & Architecture

```text
LiteGlass/
├── src/
│   ├── Core/
│   │   ├── DesktopHost.cs            # Hooks into Windows WorkerW layer & polls fullscreen state
│   │   ├── GlassWindow.cs            # Raw Win32 composited window, scaling, click-through & blur
│   │   ├── RenderEngine.cs           # Shared Vortice Direct2D & DirectWrite factory & helpers
│   │   ├── ConfigStore.cs            # Source-generated AOT config & widget registry persistence
│   │   ├── WidgetGalleryWindow.cs    # Native DWM Acrylic modal Widget Gallery & filters
│   │   └── UpdateManager.cs          # AOT-safe GitHub Releases checker, toast UI & self-updater
│   ├── Providers/
│   │   ├── HardwareTelemetry.cs      # PDH / GlobalMemoryStatusEx / GetIfTable2 polling
│   │   ├── MediaController.cs        # Windows SMTC (GlobalSystemMediaTransportControls) listener
│   │   └── AudioSpectrum.cs          # WASAPI loopback audio capture + radix-2 FFT
│   ├── Widgets/
│   │   ├── IWidget.cs                # Base widget contract (Id, Bounds, Placement, Update, Render)
│   │   ├── MondClockWidget.cs        # Wide-spaced weekday, date & minimal time (default on)
│   │   ├── EleganceSplitClockWidget.cs # 1px divider splitting HH from mm & stacked date
│   │   ├── RadialArcClockWidget.cs   # Concentric Direct2D seconds, minutes & hours arcs
│   │   ├── WordClockWidget.cs        # Natural-language typographic clock inside a glass pill
│   │   ├── ClockWidget.cs            # Classic dual-weight digital clock widget
│   │   ├── SystemWidget.cs           # Glass telemetry pills & circular CPU/RAM/Net rings
│   │   ├── MediaWidget.cs            # Now-playing bar, scrubber & live 24-band spectrum
│   │   └── DockWidget.cs             # Drive capacity meters & quick app launcher
│   └── Program.cs                    # Win32 message loop, Shell_NotifyIconW tray & timers
├── LiteGlass.csproj
├── README.md
└── LICENSE
```

- **Core Layer (`src/Core/`):**
  - `DesktopHost` resolves `Progman` / `WorkerW` behind `SHELLDLL_DefView` via `SendMessageTimeoutW` and `EnumWindows`, manages `HWND_BOTTOM` desktop Z-order pinning, and detects fullscreen exclusive/presentation states via `SHQueryUserNotificationState`.
  - `GlassWindow` hosts raw `WS_POPUP` / `WS_EX_TOOLWINDOW` HWNDs with Per-Monitor DPI scaling, Direct2D `Matrix3x2` widget scaling (`80%–150%`), DWM backdrop blur, `WS_EX_TRANSPARENT` click-through, and Edit Mode gear handles.
  - `RenderEngine` manages the shared `ID2D1Factory1`, `IDWriteFactory`, cached `IDWriteTextFormat` presets, glass card borders, optional text shadows for borderless mode, and `ArcSegment` progress ring vector helpers.
  - `ConfigStore` handles AOT-safe JSON serialization (`LiteGlassJsonContext`), registry metadata, and atomic persistence in `%LocalAppData%\LiteGlass\liteglass.config.json`.
- **Telemetry & Media Providers (`src/Providers/`):**
  - `HardwareTelemetry` collects CPU utilization (`pdh.dll` with `GetSystemTimes` fallback), physical memory usage (`GlobalMemoryStatusEx`), and active interface RX/TX byte rates (`GetIfTable2`).
  - `MediaController` subscribes to `GlobalSystemMediaTransportControlsSessionManager` events for zero-polling metadata and transport control.
  - `AudioSpectrum` captures system loopback audio over raw WASAPI COM vtables and runs an allocation-free 512-point Hann-windowed radix-2 FFT binned into 24 logarithmic frequency bands with automatic silence backoff.

---

## 🧩 Built-in Widgets

### Rainmeter-Inspired Clock Collection
- **`MondClockWidget` *(Enabled by default on fresh installs)*:** Iconic wide-letterspaced uppercase weekday (`W E D N E S D A Y`) rendered via DirectWrite `IDWriteTextLayout1.SetCharacterSpacing`, clean date (`16 December, 2026`), and minimal `HH:mm` readout inside either a frosted glass card or borderless floating text.
- **`EleganceSplitClockWidget` *(NEW)*:** Crisp 1px vertical glass divider separating oversized `HH` on the left from `mm` and stacked `ddd / dd MMM` on the right.
- **`RadialArcClockWidget` *(NEW)*:** Three concentric translucent Direct2D progress arcs for seconds, minutes, and hours surrounding a centered digital readout.
- **`WordClockWidget` *(NEW)*:** Natural-language typographic clock (e.g., `"IT IS TEN TO TEN"`) inside a compact glass pill.

### Telemetry, Media & Dock
- **`SystemWidget`:** Real-time hardware glass card with vector circular progress rings for CPU and RAM usage alongside a live Network `↓ RX` / `↑ TX` throughput pill.
- **`MediaWidget`:** Event-driven now-playing card showing the active media source app, track title, artist, interactive click-to-seek progress scrubber, transport controls (`|<`, `>`/`||`, `>|`), and a 24-band live WASAPI audio spectrum visualizer.
- **`DockWidget`:** Compact bottom glass dock displaying fixed drive capacity meters (`C:\`, etc.) and configurable quick-launch app pills.

---

## 🖼️ Widget Gallery & Auto-Updater

- **Clean Opt-In First Run:** Fresh installs enable only `MondClockWidget`, keeping the desktop minimal while leaving `EleganceSplitClock`, `RadialArcClock`, `WordClock`, `SystemWidget`, `MediaWidget`, and `DockWidget` ready to enable on demand.
- **Native Direct2D Widget Gallery (`WidgetGalleryWindow.cs`):** Open **"Add Widgets (Gallery)..."** from the system tray (or double-click the tray icon) to browse widgets with category filter pills (`All`, `Clocks`, `System`, `Media & Tools`), **`NEW`** release badges, one-click **`+ Add to Desktop`** / **`Remove`** toggles, and per-widget **`⚙`** customization (`Glass Background`, `Click-Through`, `Pin to Desktop`, `Scale 80%–150%`).
- **One-Click GitHub Releases Updater (`UpdateManager.cs`):** Silently checks `https://api.github.com/repos/nimeshimantha/LiteGlass/releases/latest` 5 seconds after startup (or manually via **"Check for Updates"** in the tray menu) using `HttpClient` and source-generated `LiteGlassJsonContext` DTOs. When a newer release is available, a compact DWM Acrylic toast displays the new version, changelog summary, **`Update Now`**, and **`Later`**—downloading `LiteGlass.exe.update`, running a clean self-replacing `%TEMP%\update.cmd` after PID exit, and preserving `liteglass.config.json`.

---

## ⚙️ Configuration Schema

LiteGlass persists layout coordinates, glass styling, per-widget preferences, and launcher shortcuts as AOT-serialized JSON (`%LocalAppData%\LiteGlass\liteglass.config.json`):

```json
{
  "GlassStyle": "Acrylic",
  "TintHex": "#0E141C",
  "Opacity": 0.34,
  "ClickThrough": false,
  "PinToDesktop": true,
  "AutoPauseFullscreen": true,
  "Widgets": {
    "mond-clock": {
      "X": 770,
      "Y": 54,
      "Width": 380,
      "Height": 146,
      "Enabled": true,
      "GlassBackground": true,
      "ClickThrough": false,
      "PinToDesktop": true,
      "Scale": 1.0
    }
  },
  "PinnedApps": [
    { "Label": "Terminal", "Path": "wt.exe", "Glyph": ">_" },
    { "Label": "Files", "Path": "explorer.exe", "Glyph": "DIR" },
    { "Label": "Tasks", "Path": "taskmgr.exe", "Glyph": "CPU" },
    { "Label": "Settings", "Path": "ms-settings:", "Glyph": "CFG" }
  ]
}
```

- **`GlassStyle`:** Selects the DWM backdrop mode—`"Acrylic"` (`DWMSBT_TRANSIENTWINDOW`), `"Mica"` (`DWMSBT_MAINWINDOW`), or `"None"` (`DWMSBT_NONE` clear glass).
- **`TintHex` & `Opacity`:** Hex tint color and alpha intensity (`0.08`–`0.85`) for the translucent Direct2D glass fill over the DWM blur surface.
- **`Widgets.<id>`:** Per-widget `Enabled`, `GlassBackground`, `ClickThrough`, `PinToDesktop`, `Scale` (`0.80`–`1.50`), and screen position.
- **`PinnedApps`:** Quick-launch shortcuts rendered in `DockWidget`.

---

## 🚀 Quick Start

### Prerequisites
- **.NET 10 SDK** (targeting `net10.0-windows10.0.19041.0`)
- **Visual Studio 2022 / Build Tools** with the **Desktop development with C++** workload (for Native AOT `ilc` linking)
- **Windows 10 (19041+)** or **Windows 11**

### Build & Publish Native AOT Binary

```powershell
# Clone the repository
git clone https://github.com/nimeshimantha/LiteGlass.git
cd LiteGlass

# Build Release configuration with AOT/trimming analyzers
dotnet build -c Release

# Publish standalone single-file Native AOT executable (win-x64)
dotnet publish -c Release -r win-x64
```

Run the compiled native binary at:

```text
bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\LiteGlass.exe
```
