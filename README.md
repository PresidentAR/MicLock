<p align="center">
  <img src="assets/MicLock_256.png" width="96" height="96" alt="MicLock icon">
</p>

<h1 align="center">MicLock</h1>

<p align="center">
  Lightweight Windows utility that gives direct access to <b>Recording → Levels</b> (Microphone % & Microphone Boost dB) and locks your microphone volume in the background against apps that auto-lower it.
</p>

<p align="center">
  <b>Created by President_AR</b> • Windows 10 / 11 (x64) • Zero external dependencies
</p>

---

## Why MicLock?

Apps built on Chromium/WebRTC (Chrome, Edge, Electron apps, Discord, Meet, games, etc.) often enable **Automatic Gain Control (AGC)** and directly drag down your Windows OS microphone level slider while you speak.

**MicLock** listens to Windows Core Audio events (`IAudioEndpointVolumeCallback`) and hardware topology (`IDeviceTopology`) with near-zero CPU usage and ~10 MB idle RAM, instantly restoring your saved microphone level whenever any external app tries to lower it.

## Features

- **Direct Recording Levels Control:** Adjust both **Microphone volume (0–100%)** with Mute toggle and hardware **Microphone Boost (dB)** steps (e.g., `0 / +10 / +20 / +30 dB`) from one clean dark-mode window.
- **Instant Background Lock:** Automatically restores your saved volume and boost level in milliseconds whenever any app changes them.
- **Persistent Custom Targets:** Change the level anytime (e.g., `100%` or `90%`), click **Save & Lock**, and it stays locked across restarts.
- **System Tray & Auto-Start:** Runs quietly in the Windows System Tray with quick-lock presets (`100%`, `90%`, `80%`) and optional automatic startup with Windows.
- **Zero Mic-In-Use Indicator:** Uses Windows Core Audio control interfaces only—never opens an audio capture stream.
- **Per-User Installer (No Admin Required):** Installs cleanly into `%LOCALAPPDATA%\Programs\MicLock` with Start Menu/Desktop shortcuts and standard Windows **Installed Apps** uninstallation.

## Installation

Download the latest release from the [Releases page](https://github.com/PresidentAR/MicLock/releases/latest):

1. **Installer (Recommended):** Run `MicLock-Setup-1.0.0-win-x64.exe` and click **Install MicLock**.
   - To uninstall later, use **Windows Settings → Apps → Installed apps → MicLock → Uninstall** or run `Uninstall.exe`.
2. **Portable:** Extract `MicLock-1.0.0-win-x64-portable.zip` and run `MicLock.exe` directly.

## Requirements

- Windows 10 or Windows 11 (64-bit)
- .NET Framework 4.x (pre-installed on Windows 10/11)

## Build from Source

No Visual Studio or extra SDKs required—only the built-in Windows .NET Framework C# compiler:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This generates:
- `build\MicLock.exe`
- `dist\MicLock-Setup-1.0.0-win-x64.exe`
- `dist\MicLock-1.0.0-win-x64-portable.zip`
- `dist\SHA256SUMS.txt`

## License

MIT License — Copyright (c) 2026 **President_AR**. See [LICENSE](LICENSE) for details.
