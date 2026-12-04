<p align="center">
  <img src="assets/MicLock_256.png" width="96" height="96" alt="MicLock icon">
</p>

<h1 align="center">MicLock</h1>

<p align="center">
  Lightweight Windows utility that gives direct access to <b>Recording → Levels</b> (Microphone % & Hardware Boost dB), adds a native C++ <b>Universal Software Boost (APO)</b> for any microphone (HP ZBook / Intel SST, Bluetooth, USB), includes a <b>Live Post-Boost Mic Test Meter</b>, and locks your microphone volume in the background against auto-drop.
</p>

<p align="center">
  <b>Created by President_AR</b> • Windows 10 (1803+) / Windows 11 (x64) • MIT License
</p>

<p align="center">
  <b>English</b> • <a href="README.fa.md">فارسی</a>
</p>

---

## Why MicLock?

1. **Apps auto-lowering your mic:** Apps built on Chromium/WebRTC (Chrome, Edge, Discord, Electron apps, games) often enable Automatic Gain Control (AGC) and directly drag down your Windows microphone level slider while you speak.
2. **Missing Hardware Boost on modern laptops & Bluetooth/USB mics:** Modern laptops (such as HP ZBook with Realtek UAD / Intel SST / Bang & Olufsen), Bluetooth headsets, and USB mics don't expose Windows's legacy Hardware Microphone Boost slider.

**MicLock** solves both:
- Listens to Windows Core Audio events (`IAudioEndpointVolumeCallback`) with ~0% CPU and ~11 MB idle RAM to instantly restore your saved microphone level.
- Bundles a clean-room native C++ **Windows Audio Processing Object (`MicLockApo.dll`)** running directly inside `audiodg.exe` (~6 µs per audio buffer, zero GC, zero audible latency) to add `+0` to `+30 dB` Software Boost with a **Soft Limiter** and optional **Bypass OEM Effects** on *any* Windows microphone.

## Features

- **Hardware Recording Levels:** Control Microphone Volume (`0–100%`), Mute, Hardware Boost (`dB` steps), and lockable Hardware AGC (when exposed by driver).
- **Universal Software Boost (Native C++ APO):** Works on every capture endpoint (Bluetooth, USB, HP ZBook / Realtek UAD / Intel SST) across `DEFAULT`, `RAW`, `COMMUNICATIONS`, `SPEECH`, and `MEDIA` modes (Discord, OBS, games, browsers). Includes **Soft Limiter** (prevents harsh clipping) and optional **Bypass OEM Effects**.
- **Safe Reversible APO Setup:** Backs up original `FxProperties`, verifies live load via heartbeat with automatic rollback on failure, and performs drift-safe surgical detachment on Disable or Uninstall. Never touches global Windows DRM settings.
- **Live Mic Test (Post-Boost VU Meter):** On-demand shared-mode WASAPI capture meter showing real-time `dBFS`, Peak Hold, and `CLIP` indicator of the exact post-boost audio games and voice apps receive—and closes the capture stream immediately when stopped or hidden to tray.
- **System Tray & Auto-Start:** Runs quietly in the System Tray with quick-lock presets (`100%`, `90%`, `80%`) and optional startup with Windows.

## Installation

Download the latest release from the [Releases page](https://github.com/PresidentAR/MicLock/releases/latest):

1. **Installer (Recommended):** Run `MicLock-Setup-2.0.2-win-x64.exe` and click **Install MicLock** (no admin rights required for installation; one-time UAC prompt only if you choose to enable Universal Software Boost APO).
   - Uninstall cleanly via **Windows Settings → Apps → Installed apps → MicLock → Uninstall** (automatically cleans up any enabled APO registrations).
2. **Portable:** Extract `MicLock-2.0.2-win-x64-portable.zip` and run `MicLock.exe` directly.

## Requirements

- Windows 10 (version 1803+) or Windows 11 (64-bit)
- .NET Framework 4.x (pre-installed on Windows 10/11)

## Build from Source

Requires the built-in Windows .NET Framework `csc.exe` plus either MinGW-w64 `g++` or MSVC `cl.exe`:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This generates:
- `build\MicLockApo.dll` (native x64 C++ APO)
- `build\MicLock.exe` (embeds `MicLockApo.dll`)
- `dist\MicLock-Setup-2.0.2-win-x64.exe`
- `dist\MicLock-2.0.2-win-x64-portable.zip`
- `dist\SHA256SUMS.txt`

## License

MIT License — Copyright (c) 2026 **President_AR**. See [LICENSE](LICENSE) for details.
