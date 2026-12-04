# MicLock v1.1 — Universal Software Boost (APO) & Live Post-Boost Meter Design

**Author:** President_AR  
**Date:** 2026-12-04  
**License:** MIT (100% Clean-Room implementation from official Microsoft Windows SDK / Learn documentation; zero GPL/LGPL/third-party APO source code studied or derived).

---

## 1. Intent & Problem Statement

Many modern Windows laptops (such as **HP ZBook** using Realtek UAD + Intel Smart Sound Technology + Bang & Olufsen), all **Bluetooth** headsets (Hands-Free Profile), and most **USB** microphones do **not** expose a hardware `Microphone Boost` subunit (`IAudioVolumeLevel` > 0 dB) in Windows `Recording → Levels`. As a result, users with quiet microphones cannot amplify their voice for games, Discord, or voice calls.

MicLock v1.1 solves this natively inside MicLock with:
1. **Universal Software Boost (Windows APO):** Works on *every* Windows capture endpoint (3.5mm, Realtek UAD / Intel SST, Bluetooth, USB) at near-zero latency and ~0% CPU, using the official Windows Audio Processing Object (APO) pipeline inside `audiodg.exe`.
2. **Expanded Windows Hardware Controls:** Keeps existing hardware `Microphone Boost` when available, plus exposes **Hardware AGC** toggle (if exposed by topology) and **Windows Audio Enhancements** toggle (`PKEY_AudioEndpoint_Disable_SysFx`).
3. **Live Post-Boost Audio Level Meter ("Mic Test"):** Lets users empirically see the exact final audio level (horizontal VU bar + numeric dBFS + peak hold + clip indicator) that games/apps actually receive *after* Windows volume, Hardware Boost, Software Boost APO, and Audio Enhancements.

---

## 2. Goals, Non-Goals & Anti-Goals

### Goals
- **Zero-latency, zero-GC real-time boost** (`0.0 dB` to `+30.0 dB`, `0.5 dB` or `1.0 dB` precision) active across all Windows applications (games, Discord, browsers, Antigravity, OBS).
- **Optional Soft Limiter** (default ON) inside the APO DSP loop so high boost values (`+18 dB`..`+30 dB`) prevent harsh digital clipping/crackling when shouting.
- **Safe, Reversible Installation:** Backing up original `FxProperties` registry values per endpoint before attaching `MicLockApo.dll`, chaining cleanly with OEM APOs on Windows 10 1803+ / Windows 11 via `PKEY_CompositeFX_ModeEffectClsid`, and restoring 100% of original registry state on Disable or Uninstall.
- **Zero-UAC Everyday Usage:** UAC Admin elevation is requested **only** during one-time Enable / Disable of the APO on a device (or Uninstall). Adjusting Software Boost dB, toggling Soft Limiter, locking volume, and running Mic Test require **zero UAC** and **zero audio restart**.
- **Zero Idle Mic-In-Use Indicator:** The Live Meter opens a WASAPI capture stream *only* while the user explicitly turns **Live Mic Test** ON (and automatically closes the stream whenever the window is closed/minimized to tray or test is toggled OFF).
- **Clean-Room MIT:** Built purely from Microsoft Learn documentation and standard Windows COM interfaces; zero third-party runtime dependencies.

### Non-Goals
- Multi-band parametric EQ, noise suppression AI models, or virtual microphone kernel drivers (out of scope for v1.1).
- Supporting Windows 7 / 8 or 32-bit x86 Windows (MicLock targets 64-bit Windows 10 1803+ and Windows 11).
- Bypassing enterprise WDAC / HVCI policies that explicitly block unsigned user-mode APO DLLs.

### Anti-Goals (Failure Conditions)
- **Never break a user's microphone permanently:** Any failure during `FxProperties` registration must roll back cleanly to the backup and restart `Audiosrv`.
- **Never introduce audio crackles/dropouts:** Zero allocations, zero locks, zero file/registry I/O inside `APOProcess`.
- **Never leave MicLock holding an active mic stream in the background** when minimized to the System Tray.

---

## 3. Technical Constraints & Language Choice

- **Why the APO DLL (`MicLockApo.dll`) MUST be Native C++ (not C#):**
  Microsoft's Windows APO architecture loads APO DLLs directly inside `audiodg.exe` (Session 0 real-time audio engine). Loading the .NET CLR / Garbage Collector inside `audiodg.exe` is officially unsupported and causes audio glitches, dropouts, or watchdog kills due to GC pauses. A pure native x64 C++ DLL (zero STL allocations, compiled with `g++`/`clang++ -O3` or MSVC) runs `APOProcess` in ~1–2 microseconds per 10ms audio buffer with zero allocations and ~0% CPU.
- **Everything else stays C#:** UI (`MainForm.cs`), Core Audio controller (`CoreAudio.cs`), WASAPI Live Level Meter (`LiveMicMeter.cs`), APO registry/elevation helper (`ApoManager.cs`), Settings (`AppSettings.cs`), and Installer (`Setup.cs`) all remain in C# (.NET Framework 4.x).
- **Privileges:** Writing `HKLM\SOFTWARE\Classes\CLSID`, `HKLM\SOFTWARE\Classes\AudioEngine\AudioProcessingObjects`, `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{id}\FxProperties` (often owned by `TrustedInstaller`), and restarting `Audiosrv` requires Administrator elevation (invoked on-demand via `MicLock.exe --apo-enable ...` / `--apo-disable ...` / `--apo-cleanup` using `runas` verb).

---

## 4. Approaches Considered

| Approach | Summary | Trade-offs | Decision |
| :--- | :--- | :--- | :--- |
| **1. Built-in Clean-Room C++ APO (`MicLockApo.dll`) + Live WASAPI Meter** | Native x64 C++ COM APO chained via `PKEY_CompositeFX_ModeEffectClsid` + writable state registry key for zero-UAC live dB updates + WASAPI shared-mode live dBFS meter. | (+) 100% self-contained, works on ZBook/Bluetooth/USB/all games, ~0ms latency, MIT clean-room. (-) One-time UAC prompt to enable APO; adds ~35 KB C++ DLL to build. | **Selected** |
| **2. Pure C# + Equalizer APO Bridge** | No C++ DLL; writes `config.txt` if user installs Equalizer APO separately. | (+) Zero UAC / zero `audiodg.exe` integration. (-) Not self-contained; friend still has to install third-party software. | Rejected |
| **3. Virtual Microphone Loopback (WASAPI + Virtual Cable)** | Captures audio in C# and outputs to a virtual mic driver. | (-) Requires WHQL-signed kernel driver, adds 10–30ms latency, forces mic switch in every game. | Rejected |

---

## 5. Detailed Component Architecture

### 5.1 Native C++ APO (`apo/MicLockApo.cpp` → `MicLockApo.dll`)
- **COM Identity:**
  - Unique static CLSID for `MicLockBoostApo` (e.g., `{B6E3A41F-9D2C-4E8B-8C71-5A3F19D2E401}`).
  - Standard `DllGetClassObject`, `DllCanUnloadNow`, `IClassFactory`, Free-threaded (`ThreadingModel = Both`).
- **COM Interfaces Implemented** (defined cleanly from official Microsoft Learn SDK specs, no WDK header dependency):
  - `IAudioProcessingObject` (`Reset`, `GetLatency` → `0`, `GetRegistrationProperties`, `Initialize`, `IsInputFormatSupported` → `IEEE_FLOAT` 32-bit, `IsOutputFormatSupported`, `GetInputChannelCount`)
  - `IAudioProcessingObjectConfiguration` (`LockForProcess`, `UnlockForProcess`)
  - `IAudioProcessingObjectRT` (`APOProcess`, `CalcInputFrames`, `CalcOutputFrames`)
  - `IAudioSystemEffects` & `IAudioSystemEffects2` (`GetEffectsList` returning empty/custom effect GUID)
  - Registration properties: `APO_FLAG_INPLACE | APO_FLAG_SAMPLESPERFRAME_MUST_MATCH | APO_FLAG_FRAMESPERSECOND_MUST_MATCH | APO_FLAG_BITSPERSAMPLE_MUST_MATCH`, `u32MinInputConnections = 1`, `u32MaxInputConnections = 1`, `u32MinOutputConnections = 1`, `u32MaxOutputConnections = 1`.
- **Real-Time DSP (`APOProcess`) — Zero Allocation, Lock-Free:**
  - Only processes valid input buffers (`BUFFER_VALID`); copies/passes through `BUFFER_SILENT` unchanged.
  - Reads atomic `float gainLinear` and `int softLimiterEnabled` (loaded once per buffer via atomic load).
  - If `gainLinear == 1.0f` (0 dB), fast-path no-op (in-place) or `memcpy` (out-of-place).
  - Otherwise for each float32 sample `x`:
    - `y = x * gainLinear`
    - If soft limiter enabled: smooth soft-knee saturation above `0.85` (`sign(y) * (0.85 + 0.14 * tanh((|y| - 0.85) / 0.14))`) so normal speech stays 100% linear while loud peaks smoothly stay strictly within `[-0.99, +0.99]` (~0.1 dB true headroom) without harsh digital clipping.
    - Else hard clamp `[-1.0f, +1.0f]`.
- **Live Gain Updates Without UAC or Audio Restart:**
  - On `Initialize(cbData, pbyData)`, `MicLockApo` extracts the target endpoint ID from `APOInitSystemEffects2::pDeviceCollection` (or falls back to a `"default"` state entry if unavailable) and opens `HKLM\SOFTWARE\MicLock\State\{EndpointKey}` (read-only — `NT AUTHORITY\LOCAL SERVICE` has read access).
  - Stores values `GainDb` (`DWORD`, scaled ×10, e.g. `150` = `+15.0 dB`, range `0..300`) and `SoftLimiter` (`DWORD`, `0` or `1`).
  - A lightweight background thread (shared process-wide singleton inside `MicLockApo.dll`, sleeping with 0% CPU on `RegNotifyChangeKeyValue`) wakes up *only* when `MicLock.exe` updates `HKLM\SOFTWARE\MicLock\State`, recalculates `gainLinear = powf(10.0f, gainDb / 20.0f)`, and updates the atomic target for active APO instances within < 1ms.
  - During one-time elevated APO setup, `MicLock` grants `BUILTIN\Users` `KEY_SET_VALUE | KEY_CREATE_SUB_KEY` on `HKLM\SOFTWARE\MicLock\State` ONLY (not on COM registration or `FxProperties`), so dragging the Software Boost slider in `MicLock.exe` works immediately with zero UAC.

### 5.2 Elevated APO Registry & Service Manager (`src/ApoManager.cs`)
- **Paths & Registration:**
  - Stable installed DLL path: `%ProgramFiles%\MicLock\MicLockApo.dll` (with hardened protected ACLs: `SYSTEM`/`Administrators` Full Control, `LOCAL SERVICE`/`Users` Read & Execute only, readable by `audiodg.exe` even when MicLock runs from `%LOCALAPPDATA%` or portable mode!).
  - Registers COM server under `HKLM\SOFTWARE\Classes\CLSID\{MicLockApoClsid}` (`InprocServer32` → `%ProgramFiles%\MicLock\MicLockApo.dll`, `ThreadingModel = Both`) and `HKLM\SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\{MicLockApoClsid}` (standard Microsoft APO registration keys: `FriendlyName`, `Copyright`, `MajorVersion`, `MinorVersion`, `Flags`, `MinInputConnections`, `MaxInputConnections`, `MinOutputConnections`, `MaxOutputConnections`, `MaxInstances = 0xFFFFFFFF`, `NumAPOInterfaces`, `APOInterface0..4`).
  - **Never modifies `DisableProtectedAudioDG`:** Preserves global Windows DRM playback (PlayReady/Netflix). If a host enforces a policy blocking unsigned APO DLLs, the post-enable heartbeat probe detects it, rolls back automatically, and displays a clear explanation.
- **Safe Per-Endpoint Attachment (`EnableForEndpoint(endpointId, bypassOemEffects)`):**
  1. Enables `SeTakeOwnershipPrivilege` and `SeRestorePrivilege` in the elevated helper process to take ownership of `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{guid}` and its `FxProperties` subkey (normally owned by `TrustedInstaller`), granting `Administrators` Full Control while preserving `SYSTEM` and `LOCAL SERVICE` read permissions.
  2. Records a **structured change log** (not just a raw snapshot) under `HKLM\SOFTWARE\MicLock\Backups\{guid}` capturing exact values created, modified, or migrated (`OriginalMfxClsid`, `OriginalCompositeMfx`, `OriginalEfxClsid`, `OriginalCompositeEfx`, `OriginalModes`, `HadFxKey`, `BypassOemMode`, `OriginalDisableSysFx`).
  3. Attaches `MicLockApo` with full **RAW + DEFAULT + COMMUNICATIONS + SPEECH + MEDIA** mode coverage:
     - **Default (Safe Chain Mode, `bypassOemEffects = false`):**
       - If the endpoint has no OEM MFX (e.g., Microsoft HD Audio, Bluetooth, USB): attaches `MicLockApo` via `PKEY_CompositeFX_ModeEffectClsid` (`...,14`) + `PKEY_MFX_ProcessingModes_Supported_For_Streaming` (`{D3993A3F-99C2-4402-B5EC-A92A0367664B},6`) covering `DEFAULT`, `COMMUNICATIONS`, `SPEECH`, `MEDIA`, and `RAW` (`{9E90EA20-B493-4FD1-A1A8-7E1361A956CF}`).
       - If the endpoint has an existing OEM MFX (`...,6` or `...,14`): appends `MicLockApo` into `PKEY_CompositeFX_ModeEffectClsid` (`...,14`) and preserves existing OEM modes (adding missing `DEFAULT`/`COMMUNICATIONS` if needed), AND also attaches at EFX (`...,15`) ONLY if `RAW` isn't covered by MFX? Wait — simpler and cleaner: attach cleanly at **MFX Composite** (with `DEFAULT`, `COMMUNICATIONS`, `SPEECH`, `MEDIA`, `RAW` listed in `PKEY_MFX_ProcessingModes_Supported_For_Streaming` when chaining safely, or if legacy `LFX`/`GFX` `...,1`/`...,2` is present, attach cleanly at Composite MFX/SFX and warn/fallback to Bypass mode if post-enable verification fails).
     - **Bypass OEM Effects Mode (`bypassOemEffects = true` — ideal for HP ZBook aggressive Noise Cancellation):**
       - Replaces OEM SFX/MFX/EFX CLSIDs in `FxProperties` (all backed up in the change record) with ONLY `MicLockApo` in `PKEY_CompositeFX_ModeEffectClsid` covering `DEFAULT`, `COMMUNICATIONS`, `SPEECH`, `MEDIA`, and `RAW`, while keeping `PKEY_AudioEndpoint_Disable_SysFx = 0` so MicLock Software Boost remains active while OEM processing is completely bypassed!
  4. Restarts `Audiosrv` cleanly so `audiodg.exe` loads `MicLockApo.dll`.
  5. **Post-Enable Heartbeat Verification & Auto-Rollback:**
     - Opens a brief 300ms shared-mode WASAPI capture probe on the endpoint and checks `HKLM\SOFTWARE\MicLock\State\{EndpointKey}\LastHeartbeat` (written by `MicLockApo::Initialize` / `LockForProcess` — `LOCAL SERVICE` is granted write access on `HKLM\SOFTWARE\MicLock\State`).
     - If `MicLockApo.dll` fails to load or the capture stream fails to open, **automatically rolls back** `FxProperties` cleanly and restarts `Audiosrv`, returning a clear error message.
- **Drift-Safe Surgical Detachment & Uninstall (`DisableForEndpoint(endpointId)` / `CleanupAll()`):**
  - Reads the structured change record in `HKLM\SOFTWARE\MicLock\Backups\{guid}`:
    - If `HadFxKey == false`, removes only the keys MicLock added (and deletes `FxProperties` if empty).
    - If `BypassOemMode == false` (chained), **surgically removes only `{MicLockApoClsid}`** from `PKEY_CompositeFX_ModeEffectClsid` (preserving any OEM CLSIDs updated by Windows Update in the meantime!).
    - If `BypassOemMode == true`, restores the backed-up OEM CLSIDs (unless a newer driver already overwrote `FxProperties` without `MicLockApoClsid`).
  - Restarts `Audiosrv` and removes the backup entry.
  - On full uninstall (`Uninstall.exe`), if any APO artifacts remain (`HKLM\SOFTWARE\MicLock`, CLSID, or installed DLL), invokes elevated `--apo-cleanup` to detach all endpoints cleanly, unregister the COM CLSID, and remove `%ProgramFiles%\MicLock\MicLockApo.dll` (plus any legacy `%ProgramData%\MicLock\MicLockApo.dll`).

### 5.2.1 Persistence, Save & Lock Semantics, and Hardware AGC (Finalized Decisions)
- **Software Boost Persistence:** Follows the exact same **Save & Lock** contract as Volume and Hardware Boost: dragging the Software Boost slider updates `HKLM\SOFTWARE\MicLock\State\{EndpointKey}` immediately for instant live preview; clicking **Save & Lock** persists `GainDb` and `SoftLimiter` both in `AppSettings` (per-endpoint) and in `HKLM\SOFTWARE\MicLock\State\{EndpointKey}` so Software Boost remains active across reboots and even if `MicLock.exe` is exited; closing the window without Save restores the last saved `GainDb` and `SoftLimiter`.
- **Windows Audio Enhancements UI:** Displays a read-only status indicator (`On` / `Off` from `PKEY_AudioEndpoint_Disable_SysFx`) with a warning badge if turned off while Software Boost is enabled, plus a quick link to Windows Sound Settings — paired with the optional **`Bypass OEM Effects`** checkbox when enabling Software Boost.
- **Hardware AGC (`IAudioAutoGainControl`):** When exposed in `IDeviceTopology`, displayed as a lockable toggle in `MainForm`, persisted in `AppSettings`, and protected against external app changes via `IControlChangeNotify` + the MTA watchdog (matching Volume and Hardware Boost).

### 5.3 Live Post-Boost Audio Level Meter (`src/LiveMicMeter.cs`)
- Uses pure C# COM interop over **WASAPI** (`IMMDevice::Activate(IID_IAudioClient)` + `IAudioCaptureClient`) in **shared mode** (`AUDCLNT_SHAREMODE_SHARED`, `AUDCLNT_STREAMFLAGS_EVENTCALLBACK` or 20ms timer loop) using the system mix format (`GetMixFormat` → 32-bit IEEE float).
- **Important:** Opening a shared-mode WASAPI capture stream on the default/selected device receives the **exact post-processing signal** (after Windows Volume, Hardware Boost, OEM APO, and `MicLockApo` Software Boost) — identical to what Discord, Fortnite, OBS, and Chrome receive!
- Computes every ~33ms (30 FPS smooth UI):
  - Instantaneous RMS & Peak amplitude across channels → converted to **dBFS** (`20 * log10(peak)`, floor `-60.0 dB` to `0.0 dB`).
  - Smooth visual decay bar + 1.5-second **Peak Hold** marker + red **CLIP** badge when peak reaches `>= -0.5 dBFS`.
- **Strict Resource Discipline:**
  - Starts **ONLY** when user clicks the **"Live Mic Test"** button in the UI.
  - Stops and releases `IAudioClient` immediately when toggled OFF, when device changes, when window closes/hides to System Tray, or before `Audiosrv` restart (and automatically resumes if test was active).

### 5.4 UI Updates (`src/MainForm.cs`)
Maintains the clean dark-mode, High-DPI `TableLayoutPanel` aesthetic (version `1.1.0 • by President_AR`):
1. **Recording Levels Card:**
   - **Microphone (0–100%)** slider + numeric box + Mute (unchanged).
   - **Hardware Boost (dB)** slider (shown when supported by hardware; compact subtle status line when driver does not expose it).
2. **Software Boost (Universal APO) Card:**
   - Status pill: `● Active (+12.0 dB)` (green) or `○ Not enabled on this mic` (muted).
   - Toggle button: **`Enable Software Boost`** (shows shield hint `Admin` on first enable) / **`Disable`**.
   - **Software Boost** slider (`0` to `+30 dB` in `1 dB` steps, live instant update!) + bold `+0.0 dB` readout.
   - Checkbox: **`Soft Limiter (prevents loud clipping)`** (default ON).
   - Quick helper toggle: **`Hardware AGC`** (shown only if driver exposes `IAudioAutoGainControl`) and quick link/status for **`Windows Audio Enhancements`**.
3. **Live Mic Test (Post-Boost Meter) Card:**
   - Custom-painted smooth horizontal VU bar (`-60 dB` → `0 dB`, green `-60..-12 dB`, amber `-12..-3 dB`, red `-3..0 dB`) with peak-hold tick line.
   - Live readout: e.g., `Level: -18.4 dB  |  Peak: -9.2 dB` (and `CLIP` indicator if hitting `0 dB`).
   - Toggle button: **`Start Mic Test`** / **`Stop Test`**.

### 5.5 Build, Installer & GitHub Actions (`build.ps1`, `installer/Setup.cs`, `.github/workflows/release.yml`)
- `build.ps1` compiles:
  1. `apo/MicLockApo.cpp` → `build/MicLockApo.dll` (auto-detects `g++`/`clang++` MinGW-w64 with `-shared -O3 -static-libgcc -static-libstdc++ -Wl,--kill-at` OR MSVC `cl.exe` on GitHub Actions `windows-latest`, using an explicit `.def` export file so `DllGetClassObject` and `DllCanUnloadNow` export cleanly with exact unmangled names!).
  2. `src/*.cs` → `build/MicLock.exe` (embeds `MicLockApo.dll` as a managed resource so even portable `MicLock.exe` is still a **single self-contained executable**!).
  3. `installer/Setup.cs` → `dist/MicLock-Setup-1.1.0-win-x64.exe` (embeds `MicLock.exe` which carries `MicLockApo.dll`; `Uninstall.exe` cleanly runs `--apo-cleanup` if APO was enabled).
  4. `dist/MicLock-1.1.0-win-x64-portable.zip` + `dist/SHA256SUMS.txt`.

---

## 6. Verification Plan
1. **Clean Build:** Compile `MicLockApo.dll`, `MicLock.exe`, and `MicLock-Setup-1.1.0-win-x64.exe` with zero errors/warnings. Verify `DllGetClassObject` and `DllCanUnloadNow` exports on `MicLockApo.dll`.
2. **Unit/DSP Verification (`--apo-unit-test` or test binary):** Run a standalone test feeding synthetic float32 sine/impulse buffers through `MicLockApo::APOProcess` verifying:
   - `0 dB` = bit-exact passthrough
   - `+12 dB` = exact `~3.981x` linear amplitude gain
   - `+30 dB` with Soft Limiter ON = output strictly bounded in `[-1.0, +1.0]` with smooth compression
   - Buffer processing latency measured in microseconds.
3. **Live Windows Engine Verification (on this PC):**
   - Enable Software Boost APO on the active capture endpoint (`Microphone (High Definition Audio Device)`), verify `audiodg.exe` actually loads `MicLockApo.dll` (verify via process loaded modules / APO heartbeat timestamp!).
   - Verify with Live WASAPI Capture test (`LiveMicMeter`) that changing Software Boost from `0 dB` → `+18 dB` produces an observable ~`+18 dB` rise in captured signal floor/voice dBFS in real time with zero UAC!
   - Disable Software Boost APO and verify `FxProperties` is restored 100% identically to its pre-test state (`HasFx=False`).
4. **UI Visual Verification:** Capture screenshots of updated `MicLock.exe` at system DPI showing the Hardware Boost, Software Boost APO, and Live Mic Test VU meter cleanly laid out with zero clipping/overlap.
