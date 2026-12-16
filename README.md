<div align="center">

<h1>🪟 LiteGlass: Ultra-Lightweight Native Glass Widget Engine for Windows</h1>

<p><strong>Zero-bloat, Native AOT desktop widget suite with DWM Acrylic/Mica glass rendering, real-time hardware telemetry, SMTC media controls, and WASAPI audio spectrum—all built-in with zero third-party skins required.</strong></p>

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
  <a href="#configuration-schema">Configuration Schema</a> •
  <a href="#quick-start">Quick Start</a>
</p>

</div>

---

## 🌟 Overview

**LiteGlass** is a self-contained, single-binary desktop widget engine for **Windows 10 and Windows 11** engineered for **< 25 MB RAM** and **< 0.5% idle CPU**, delivering cohesive frosted-glass desktop widgets out of the box with zero `.rmskin` packages or third-party skin dependencies.

- **Native DWM Glass Compositing:** Leverages `DwmSetWindowAttribute` with `DWMWA_SYSTEMBACKDROP_TYPE` (`DWMSBT_TRANSIENTWINDOW` for Acrylic and `DWMSBT_MAINWINDOW` for Mica) paired with `DwmExtendFrameIntoClientArea` and a Windows 10 `SetWindowCompositionAttribute` fallback for hardware-accelerated translucent surfaces.
- **Persistent Desktop Pinning & Ghost Mode:** Hooks widget windows into the Windows `WorkerW` desktop layer behind `SHELLDLL_DefView` so `Win + D` keeps widgets visible on the desktop, alongside optional `WS_EX_TRANSPARENT` click-through ("Ghost Mode") behavior when locked.
- **Zero-Bloat Native AOT Execution:** Compiles natively with `<PublishAot>true</PublishAot>`, `[LibraryImport]` P/Invoke declarations, raw COM vtables for WASAPI, and `System.Text.Json` source generation (`[JsonSerializable]`)—with zero `System.Windows.Forms`, WPF, WinUI 3, WebView2, or SkiaSharp dependencies.
- **Event-Driven Dirty Rendering & Fullscreen Auto-Pause:** Eliminates 60 FPS spin loops by invalidating Direct2D render targets only when telemetry ticks, SMTC media events fire, or WASAPI detects active audio (~30 FPS during playback), while polling `SHQueryUserNotificationState` (`shell32.dll`) to automatically pause polling and rendering during fullscreen DirectX/Vulkan games or presentations.

---

## 🛠️ Tech Stack & Architecture

```text
LiteGlass/
├── src/
│   ├── Core/
│   │   ├── DesktopHost.cs        # Hooks into Windows WorkerW layer & polls fullscreen state
│   │   ├── GlassWindow.cs        # Raw Win32 composited window + DWM Acrylic/Mica blur
│   │   ├── RenderEngine.cs       # Shared Vortice Direct2D & DirectWrite factory & helpers
│   │   └── ConfigStore.cs        # System.Text.Json source-generated AOT config persistence
│   ├── Providers/
│   │   ├── HardwareTelemetry.cs  # PDH / GlobalMemoryStatusEx / GetIfTable2 polling
│   │   ├── MediaController.cs    # Windows SMTC (GlobalSystemMediaTransportControls) listener
│   │   └── AudioSpectrum.cs      # WASAPI loopback audio capture + radix-2 FFT
│   ├── Widgets/
│   │   ├── IWidget.cs            # Base widget contract (Id, Bounds, Update, Render, input)
│   │   ├── ClockWidget.cs        # Oversized variable-weight typography clock & date
│   │   ├── SystemWidget.cs       # Glass telemetry pills & circular CPU/RAM/Net rings
│   │   ├── MediaWidget.cs        # Now-playing bar, scrubber & live 24-band spectrum
│   │   └── DockWidget.cs         # Drive capacity meters & quick app launcher
│   └── Program.cs                # Win32 message loop, Shell_NotifyIconW tray & timers
├── LiteGlass.csproj
├── README.md
└── LICENSE
```

- **Core Layer (`src/Core/`):**
  - `DesktopHost` resolves `Progman` / `WorkerW` behind `SHELLDLL_DefView` via `SendMessageTimeoutW` and `EnumWindows`, manages `HWND_BOTTOM` desktop Z-order pinning, and detects fullscreen exclusive/presentation states via `SHQueryUserNotificationState`.
  - `GlassWindow` registers and hosts raw `WS_POPUP` / `WS_EX_TOOLWINDOW` HWNDs with Per-Monitor DPI scaling, DWM backdrop blur, rounded corners, and pointer drag/click handling.
  - `RenderEngine` manages the shared `ID2D1Factory1`, `IDWriteFactory`, cached `IDWriteTextFormat` presets, glass card borders, and `ArcSegment` progress ring vector helpers.
  - `ConfigStore` handles AOT-safe JSON serialization and atomic persistence using `LiteGlassJsonContext` (`JsonSerializerContext`).
- **Telemetry & Media Providers (`src/Providers/`):**
  - `HardwareTelemetry` collects CPU utilization (`pdh.dll` with `GetSystemTimes` fallback), physical memory usage (`GlobalMemoryStatusEx`), and active interface RX/TX byte rates (`GetIfTable2`).
  - `MediaController` subscribes to `GlobalSystemMediaTransportControlsSessionManager` events (`CurrentSessionChanged`, `MediaPropertiesChanged`, `PlaybackInfoChanged`, `TimelinePropertiesChanged`) for zero-polling metadata and transport control.
  - `AudioSpectrum` captures system loopback audio over raw WASAPI COM vtables and runs an allocation-free 512-point Hann-windowed radix-2 FFT binned into 24 logarithmic frequency bands with automatic silence backoff.

---

## 🧩 Built-in Widgets

- **`ClockWidget`:** Minimalist oversized variable-weight typography (`Segoe UI Variable Display`) displaying hours, minutes, a seconds/mode badge (click to toggle 12-hour and 24-hour formats), and an uppercase date strip.
- **`SystemWidget`:** Real-time hardware glass card with vector circular progress rings for CPU and RAM usage (with used/total GB readout) alongside a live Network `↓ RX` / `↑ TX` throughput pill.
- **`MediaWidget`:** Event-driven now-playing card showing the active media source app, track title, artist, interactive click-to-seek progress scrubber, transport controls (`|<`, `>`/`||`, `>|`), and a 24-band live WASAPI audio spectrum visualizer.
- **`DockWidget`:** Compact bottom glass dock displaying fixed drive capacity meters (`C:\`, etc. with color-coded usage bars) and configurable quick-launch app pills.
- **Native Win32 System Tray & Edit Layout Mode:** Controlled via `Shell_NotifyIconW` and a native `CreatePopupMenu` context menu (also accessible by right-clicking any widget) to toggle individual widgets, switch blur modes (`Acrylic`, `Mica`, `Clear Glass`), lock/unlock interactive drag positioning (**Edit Layout**), toggle fullscreen auto-pause, reset default positions, or exit.

---

## ⚙️ Configuration Schema

LiteGlass persists layout coordinates, glass styling, and launcher shortcuts as AOT-serialized JSON (`liteglass.config.json` schema / runtime config stored in `%LocalAppData%\LiteGlass\config.json`):

```json
{
  "GlassStyle": "Acrylic",
  "TintHex": "#0E141C",
  "Opacity": 0.34,
  "ClickThrough": false,
  "PinToDesktop": true,
  "AutoPauseFullscreen": true,
  "PinnedApps": [
    { "Label": "Terminal", "Path": "wt.exe", "Glyph": ">_" },
    { "Label": "Files", "Path": "explorer.exe", "Glyph": "DIR" },
    { "Label": "Tasks", "Path": "taskmgr.exe", "Glyph": "CPU" },
    { "Label": "Settings", "Path": "ms-settings:", "Glyph": "CFG" }
  ]
}
```

- **`GlassStyle`:** Selects the DWM backdrop mode—`"Acrylic"` (`DWMSBT_TRANSIENTWINDOW`), `"Mica"` (`DWMSBT_MAINWINDOW`), or `"None"` (`DWMSBT_NONE` clear glass).
- **`TintHex`:** Hex color value used to tint the glass card overlay and accent highlights.
- **`Opacity`:** Alpha intensity (`0.08`–`0.85`) for the translucent Direct2D glass fill drawn over the DWM blur surface.
- **`ClickThrough`:** Locks widget coordinates and enables click-through / non-interactive desktop overlay behavior when pinned.
- **`PinToDesktop`:** Anchors widget windows to the Windows `WorkerW` desktop layer so `Win + D` keeps widgets visible while keeping normal application windows above them.
- **`PinnedApps`:** Ordered list of quick-launch shortcuts rendered in `DockWidget`, each with display label, executable/URI target, optional arguments, and badge glyph.

---

## 🚀 Quick Start

### Prerequisites
- **.NET 10 SDK** (targeting `net10.0-windows10.0.19041.0`)
- **Visual Studio 2022 / Build Tools** with the **Desktop development with C++** workload (for Native AOT `ilc` linking)
- **Windows 10 (19041+)** or **Windows 11**

### Build & Publish Native AOT Binary

```powershell
# Clone the repository
git clone https://github.com/your-username/LiteGlass.git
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
