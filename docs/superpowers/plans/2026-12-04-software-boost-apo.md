# MicLock v1.1 — Universal Software Boost (APO) & Live Post-Boost Meter Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a clean-room native C++ Windows Audio Processing Object (`MicLockApo.dll`) for universal `+0..+30 dB` Software Boost (with Soft Limiter and optional OEM Effects bypass), lockable Hardware AGC support, and a shared-mode WASAPI Live Post-Boost Mic Level Meter to MicLock v1.1.

**Architecture:** `MicLockApo.dll` (native x64 C++, zero STL/heap allocations in `APOProcess`) runs inside Windows `audiodg.exe` via `PKEY_CompositeFX_ModeEffectClsid` and reads live gain updates via a `RegNotifyChangeKeyValue` watcher on `HKLM\SOFTWARE\MicLock\State`. `MicLock.exe` (C#, .NET Framework 4.x) embeds `MicLockApo.dll`, elevates via UAC only for one-time per-device APO enable/disable/cleanup with automatic heartbeat verification and rollback, and renders a live post-boost WASAPI dBFS VU meter on demand.

**Tech Stack:** Native x64 C++17 (`g++`/`clang++` LLVM-MinGW locally, MSVC `cl.exe` or MinGW on GitHub Actions `windows-latest`), C# (.NET Framework 4.x `csc.exe`), Windows Core Audio / DeviceTopology / WASAPI / APO COM APIs.

**Spec:** `docs/superpowers/specs/2026-12-04-software-boost-apo-design.md`

## Global Constraints

- **License & Clean-Room:** 100% MIT (`Copyright (c) 2026 President_AR`); zero GPL/LGPL/third-party APO source code read or copied; all COM interfaces and registry keys derived solely from official Microsoft Learn Windows SDK docs.
- **Platform:** 64-bit Windows 10 (1803+) and Windows 11 (`/platform:x64`, `-m64`); zero external NuGet or runtime DLL dependencies (`-static-libgcc -static-libstdc++` or zero-CRT-extras C++).
- **Audio Engine Safety:** Zero allocations, zero locks, zero registry/file I/O inside `APOProcess`; never modify global `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Audio\DisableProtectedAudioDG`.
- **Idle Discipline:** `LiveMicMeter` opens WASAPI `IAudioClient` ONLY while user explicitly enables Live Mic Test and immediately disposes it on Stop, Hide-to-Tray, device switch, or `Audiosrv` restart.
- **Code Comments:** Strictly adhere to `C:\Users\rezav\.gemini\config\rules\code-comments.md` (no decorative separators or redundant `What/How` comments; keep crisp `Why/Threading/Invariant/Workaround` comments).

## Review Focus

- **Silent/Invalid APO buffers:** `APOProcess` receives `BUFFER_SILENT` or `u32ValidFrameCount == 0` → must pass through without amplifying noise or reading uninitialized memory (tested in Task 1).
- **Endpoint ID normalization:** MMDevice IDs look like `{0.0.1.00000000}.{a499086d-...}` while `MMDevices\Audio\Capture` keys use only `{a499086d-...}` → helper must extract and normalize the endpoint GUID consistently across C++ APO and C# `ApoManager` (tested in Task 1 & Task 3).
- **Windows Update / driver drift on Disable:** If OEM driver updates `FxProperties` after MicLock enabled, `DisableForEndpoint` must surgically remove only `{MicLockApoClsid}` without clobbering newer OEM CLSIDs (tested in Task 3).
- **Post-enable load failure rollback:** If `audiodg.exe` fails to load `MicLockApo.dll` (missing `LastHeartbeat` after live probe), `EnableForEndpoint` must automatically roll back `FxProperties` and restart `Audiosrv` cleanly (tested in Task 3).
- **WASAPI mix format edge cases & zero-leak stop:** Shared-mode capture devices may expose 1, 2, or N channels in `WAVEFORMATEXTENSIBLE` float32 or PCM16 → `LiveMicMeter` must compute dBFS accurately for both and release `IAudioClient` cleanly on repeated start/stop cycles (tested in Task 4).

---

## File Structure

- **Create:** `apo/MicLockApo.def` — Clean unmangled DLL exports (`DllGetClassObject`, `DllCanUnloadNow`).
- **Create:** `apo/MicLockApo.cpp` — Native x64 COM APO DLL (interfaces, lock-free DSP + soft limiter, endpoint-key registry watcher + heartbeat).
- **Create:** `apo/test_apo.cpp` — Standalone C++ unit & latency verification suite for `MicLockApo.dll`.
- **Create:** `src/ApoManager.cs` — Elevated/non-elevated APO installer, `TrustedInstaller` ACL helper, structured backup & drift-safe surgical detach, `Audiosrv` restart, live heartbeat verification + rollback.
- **Create:** `src/LiveMicMeter.cs` — On-demand WASAPI shared-mode capture meter (RMS/Peak dBFS, 1.5s peak hold, clip detection).
- **Modify:** `src/CoreAudio.cs` — Add `IAudioAutoGainControl` discovery/control/locking + `AreAudioEnhancementsEnabled()` (`PKEY_AudioEndpoint_Disable_SysFx`).
- **Modify:** `src/AppSettings.cs` — Add per-endpoint persisted `SoftwareBoostDb`, `SoftLimiterEnabled`, `LockHardwareAgc`, `TargetHardwareAgcEnabled`.
- **Modify:** `src/Program.cs` — Add `--apo-enable`, `--apo-disable`, `--apo-cleanup`, and `--meter-test` CLI verbs.
- **Modify:** `src/MainForm.cs` — Add Software Boost (APO) card, Hardware AGC / Enhancements status, and custom-painted Live Mic Test VU meter card.
- **Modify:** `src/AssemblyInfo.cs`, `installer/SetupAssemblyInfo.cs` — Bump version to `1.1.0`.
- **Modify:** `installer/Setup.cs` — Invoke elevated `--apo-cleanup` during uninstall when APO backups exist.
- **Modify:** `build.ps1`, `.github/workflows/release.yml`, `README.md` — Dual C++/C# build, resource embedding of `MicLockApo.dll`, v1.1.0 release packaging.

---

### Task 1: Native C++ DSP Core & Windows APO DLL

**Files:**
- Create: `apo/MicLockApo.def`
- Create: `apo/MicLockApo.cpp`
- Create: `apo/test_apo.cpp`

**Interfaces:**
- Produces: `build/MicLockApo.dll` exporting `DllGetClassObject` and `DllCanUnloadNow` for `CLSID_MicLockBoostApo = {B6E3A41F-9D2C-4E8B-8C71-5A3F19D2E401}`.
- Registry contract consumed by `MicLockApo.dll` and written by `ApoManager.cs`:
  - Key: `HKLM\SOFTWARE\MicLock\State\{EndpointGuid}` (and fallback `HKLM\SOFTWARE\MicLock\State\default`)
  - Values: `GainDbTenths` (`REG_DWORD`, `0..300`, e.g. `150` = `+15.0 dB`), `SoftLimiter` (`REG_DWORD`, `0` or `1`), `LastHeartbeat` (`REG_QWORD`, `GetTickCount64()` written by `MicLockApo` on `Initialize` and `LockForProcess`).
- Helper function contract (shared/tested): `ExtractEndpointGuid(wchar_t const* rawId)` extracts `{xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx}` from `{0.0.1.00000000}.{guid}` or returns `"default"`.

- [ ] **Step 1: Write `apo/MicLockApo.def` and failing C++ unit test `apo/test_apo.cpp`**

`apo/test_apo.cpp` dynamically loads `build/MicLockApo.dll` via `LoadLibraryW`, calls `DllGetClassObject` for `CLSID_MicLockBoostApo`, verifies `QueryInterface` for all 5 COM interfaces (`IAudioProcessingObject`, `IAudioProcessingObjectConfiguration`, `IAudioProcessingObjectRT`, `IAudioSystemEffects`, `IAudioSystemEffects2`), and tests:
1. `0 dB` passthrough is bit-exact (`output[i] == input[i]`).
2. `+12.0 dB` multiplies `0.1f` to `0.398107f` (±`0.001f`).
3. `+30.0 dB` with Soft Limiter ON keeps `0.5f` input bounded strictly inside `[-1.0f, 1.0f]` and smooth (`> 0.85f` and `< 1.0f`).
4. `BUFFER_SILENT` and `u32ValidFrameCount == 0` leave buffer silent/untouched without crashing.
5. `ExtractEndpointGuid` normalizes `{0.0.1.00000000}.{a499086d-39ba-42d6-9db4-a7d293491d55}` → `{a499086d-39ba-42d6-9db4-a7d293491d55}`.
6. 10,000 iterations of 480-frame stereo float32 `APOProcess` average `< 10 µs` per buffer.

- [ ] **Step 2: Run test compilation to verify it fails before `MicLockApo.cpp` exists**

Run: `g++ -O2 -std=c++17 apo/test_apo.cpp -o build/test_apo.exe -lole32; .\build\test_apo.exe`  
Expected: FAIL (`MicLockApo.dll` not found).

- [ ] **Step 3: Implement `apo/MicLockApo.cpp` (Clean-Room from official Microsoft Learn specs)**

Implement COM server (`IClassFactory`, `MicLockBoostApo`), standard Windows APO registration properties (`APO_FLAG_INPLACE | APO_FLAG_SAMPLESPERFRAME_MUST_MATCH | APO_FLAG_FRAMESPERSECOND_MUST_MATCH | APO_FLAG_BITSPERSAMPLE_MUST_MATCH`), `IsInputFormatSupported` / `IsOutputFormatSupported` for IEEE float32 (`KSDATAFORMAT_SUBTYPE_IEEE_FLOAT` / `WAVE_FORMAT_IEEE_FLOAT`), `Initialize` (parsing `APOInitSystemEffects2::pDeviceCollection` to resolve endpoint GUID, writing `LastHeartbeat`), lock-free `APOProcess` (atomic load of `gainLinear` + `softLimiter`, soft-knee `tanh` limiter above `0.85f`), and singleton `RegNotifyChangeKeyValue` watcher thread on `HKLM\SOFTWARE\MicLock\State`.

- [ ] **Step 4: Compile `build/MicLockApo.dll` and run `build/test_apo.exe`**

Run:
```powershell
g++ -shared -O3 -std=c++17 -m64 -static-libgcc -static-libstdc++ -Wl,--kill-at apo/MicLockApo.cpp apo/MicLockApo.def -o build/MicLockApo.dll -lole32 -ladvapi32 -luuid
.\build\test_apo.exe
```
Expected: `ALL APO TESTS PASSED` with `ExitCode=0` and latency `< 10 us/buffer`.

- [ ] **Step 5: Commit Task 1**

```powershell
git add apo/MicLockApo.def apo/MicLockApo.cpp apo/test_apo.cpp
git commit -m "feat(apo): add clean-room native C++ MicLockApo DLL and DSP tests"
```

---

### Task 2: Hardware AGC Locking, Audio Enhancements Status & Extended Settings

**Files:**
- Modify: `src/CoreAudio.cs`
- Modify: `src/AppSettings.cs`
- Modify: `src/Program.cs` (extend `--self-test`)

**Interfaces:**
- Produces on `MicAudioController`:
  - `public bool HardwareAgcAvailable { get; }`
  - `public bool GetHardwareAgcEnabled()`
  - `public bool SetHardwareAgcEnabled(bool enabled)`
  - `public bool AreAudioEnhancementsEnabled()` (reads `PKEY_AudioEndpoint_Disable_SysFx` from `IMMDevice::OpenPropertyStore` or `HKLM\...\FxProperties`; returns `true` unless explicitly `1`)
  - `public event Action<bool, bool> ExternalAgcChanged;` (`enabled`, `isFromSelf`)
  - Updated `public bool EnforceTargets(bool lockVolume, int targetVolumePercent, bool lockBoost, bool hasTargetBoost, float targetBoostDb, bool lockAgc, bool targetAgcEnabled)`
- Produces on `AppSettings`:
  - `public float SoftwareBoostDb { get; set; }` (default `0f`, range `0..30`)
  - `public bool SoftLimiterEnabled { get; set; }` (default `true`)
  - `public bool LockHardwareAgc { get; set; }` (default `false`)
  - `public bool TargetHardwareAgcEnabled { get; set; }` (default `false`)
  - `public static string ExtractEndpointGuid(string deviceId)`

- [ ] **Step 1: Extend `--self-test` in `src/Program.cs` to assert AGC & Audio Enhancements queries and `ExtractEndpointGuid`**

Add assertions checking `AppSettings.ExtractEndpointGuid("{0.0.1.00000000}.{a499086d-39ba-42d6-9db4-a7d293491d55}") == "{a499086d-39ba-42d6-9db4-a7d293491d55}"`, printing `HW_AGC_AVAILABLE=...`, `ENHANCEMENTS_ENABLED=...`, and verifying `AppSettings` round-trip preserves new fields with safe defaults when loading older JSON.

- [ ] **Step 2: Implement `IAudioAutoGainControl` discovery/locking and `AreAudioEnhancementsEnabled()` in `src/CoreAudio.cs`, plus new fields in `src/AppSettings.cs`**

Discover `IID_IAudioAutoGainControl = {85401FD4-6DE4-4B9D-9869-2D6753A82F3C}` during `WalkOutgoing` in `CoreAudio.cs`, register `IControlChangeNotify` on its `IPart`, release properly in `DetachCurrentDeviceInternal()`, and read `PKEY_AudioEndpoint_Disable_SysFx` (`{1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E}, 5`) safely.

- [ ] **Step 3: Build and run `--self-test`**

Run: `.\build.ps1; Start-Process build\MicLock.exe -ArgumentList "--self-test" -Wait`  
Expected: `ExitCode=0`, `ENDPOINT_GUID_TEST=PASS`, `SETTINGS_ROUNDTRIP_TEST=PASS`, `VOLUME_WRITE_TEST=PASS`, `BOOST_WRITE_TEST=PASS`.

- [ ] **Step 4: Commit Task 2**

```powershell
git add src/CoreAudio.cs src/AppSettings.cs src/Program.cs
git commit -m "feat(audio): add Hardware AGC lock, Audio Enhancements status, and v1.1 settings"
```

---

### Task 3: Live Post-Boost WASAPI Audio Level Meter

**Files:**
- Create: `src/LiveMicMeter.cs`
- Modify: `src/Program.cs` (add `--meter-test`)
- Modify: `build.ps1` (auto-include `src\*.cs`)

**Interfaces:**
- Produces on `LiveMicMeter : IDisposable`:
  - `public sealed class MicLevelSample { public float LevelDb; public float PeakHoldDb; public bool IsClipping; }`
  - `public bool IsRunning { get; }`
  - `public event Action<MicLevelSample> SampleAvailable;`
  - `public bool Start(string deviceIdOrNullForDefault)`
  - `public void Stop()`
  - `public static bool ProbeCaptureOpensCleanly(string deviceIdOrNullForDefault, int durationMs)` (used by Task 4 post-enable verification)

- [ ] **Step 1: Add `--meter-test` to `src/Program.cs` and auto-include `src\*.cs` in `build.ps1`**

Opens `LiveMicMeter` on the default capture device for 800ms, verifies at least 5 callbacks fire with valid `LevelDb` in `[-60.0f, 0.0f]`, stops and restarts cleanly (verifying zero leak/hang on repeated Start/Stop), and exits 0.

- [ ] **Step 2: Implement `src/LiveMicMeter.cs`**

Shared-mode WASAPI (`IAudioClient::Initialize(AUDCLNT_SHAREMODE_SHARED, 0, ...)` + `IAudioCaptureClient`) running on a dedicated background thread (MTA) reading packets every 20ms, decoding both 32-bit IEEE float (`WAVE_FORMAT_IEEE_FLOAT` / `KSDATAFORMAT_SUBTYPE_IEEE_FLOAT`) and 16-bit PCM fallback, computing peak/RMS dBFS (`-60..0 dB`), smooth exponential decay, 1.5s peak hold, and clipping detection (`>= -0.5 dBFS`).

- [ ] **Step 3: Build and run `--meter-test`**

Run: `.\build.ps1; Start-Process build\MicLock.exe -ArgumentList "--meter-test" -Wait`  
Expected: `METER_TEST=PASS` with measured dBFS and `ExitCode=0`.

- [ ] **Step 4: Commit Task 3**

```powershell
git add src/LiveMicMeter.cs src/Program.cs build.ps1
git commit -m "feat(meter): add on-demand shared-mode WASAPI live post-boost mic meter"
```

---

### Task 4: Elevated APO Manager, Drift-Safe Surgical Registry Patching & Auto-Rollback

**Files:**
- Create: `src/ApoManager.cs`
- Modify: `src/Program.cs` (wire `--apo-enable`, `--apo-disable`, `--apo-cleanup`)

**Interfaces:**
- Consumes: Embedded `MicLockApo.dll` resource, `AppSettings.ExtractEndpointGuid`, `LiveMicMeter.ProbeCaptureOpensCleanly`.
- Produces on `ApoManager`:
  - `public sealed class EndpointApoStatus { public bool IsEnabled; public bool IsBypassOemMode; public bool EnhancementsDisabled; public float LiveGainDb; public bool SoftLimiterEnabled; }`
  - `public static EndpointApoStatus GetStatus(string deviceId)`
  - `public static bool WriteLiveState(string deviceId, float gainDb, bool softLimiter)` (zero-UAC write to `HKLM\SOFTWARE\MicLock\State\{EndpointGuid}`)
  - `public static bool HasAnyRegisteredEndpoints()`
  - `public static int RunElevatedAction(string arguments, out string errorMessage)` (invokes `MicLock.exe` with `Verb = "runas"`, captures exit code and error log)
  - `public static string EnableForEndpointElevated(string deviceId, bool bypassOemEffects)` (returns `null` on success, error string on failure with automatic rollback)
  - `public static string DisableForEndpointElevated(string deviceId)` (drift-safe surgical removal of `MicLockApoClsid`)
  - `public static string CleanupAllElevated()` (detaches all endpoints, unregisters COM CLSID, deletes `%ProgramData%\MicLock\MicLockApo.dll`)
  - `public static string[] ComputeDetachedCompositeList(string[] currentClsids, string micLockClsid, string[] backedUpOemClsids, bool wasBypassMode)` (pure static method for unit testing drift-safe surgery!)

- [ ] **Step 1: Add pure logic tests for `ComputeDetachedCompositeList` to `--self-test` in `src/Program.cs`**

Assert 3 cases:
1. Chained mode where OEM driver updated its CLSID after enable: `["{NEW-OEM}", "{MICLOCK}"]` → returns `["{NEW-OEM}"]` (does NOT revert to stale `{OLD-OEM}`).
2. Standalone mode (no OEM): `["{MICLOCK}"]` → returns empty array.
3. Bypass mode where driver did not change: `["{MICLOCK}"]` with backup `["{OLD-OEM}"]` → restores `["{OLD-OEM}"]`.

- [ ] **Step 2: Implement `src/ApoManager.cs` and CLI handlers in `src/Program.cs`**

Implement:
- Privilege enablement (`AdjustTokenPrivileges` for `SeTakeOwnershipPrivilege` and `SeRestorePrivilege`) + safe ACL ownership helper for `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{guid}` and `FxProperties`.
- Extraction of embedded `MicLockApo.dll` to `%ProgramData%\MicLock\MicLockApo.dll`, COM registration (`CLSID` + `AudioEngine\AudioProcessingObjects`), writable ACL (`BUILTIN\Users` + `NT AUTHORITY\LOCAL SERVICE`) on `HKLM\SOFTWARE\MicLock\State`.
- Structured change record under `HKLM\SOFTWARE\MicLock\Backups\{guid}`.
- Composite MFX attachment (`PKEY_CompositeFX_ModeEffectClsid = {D04E05A6-594B-4fb6-A80D-01AF5EED7D1D},14`) with `DEFAULT`, `COMMUNICATIONS`, `SPEECH`, `MEDIA`, `RAW` modes in `PKEY_MFX_ProcessingModes_Supported_For_Streaming`, plus optional `bypassOemEffects` mode.
- Clean `Audiosrv` restart via `ServiceController` (waiting for Running state) + 350ms `LiveMicMeter.ProbeCaptureOpensCleanly` verifying `LastHeartbeat` updated by `MicLockApo.dll`, triggering automatic rollback if load fails.
- Never writes `DisableProtectedAudioDG`.

- [ ] **Step 3: Build and run `--self-test` (pure surgery unit tests)**

Expected: `APO_DRIFT_SURGERY_TEST=PASS`, `ExitCode=0`.

- [ ] **Step 4: Commit Task 4**

```powershell
git add src/ApoManager.cs src/Program.cs
git commit -m "feat(apo): add elevated ApoManager with heartbeat rollback and drift-safe detach"
```

---

### Task 5: UI Integration, Dual C++/C# Build Pipeline, Installer & Live End-to-End Verification

**Files:**
- Modify: `src/MainForm.cs`
- Modify: `src/AssemblyInfo.cs`
- Modify: `installer/SetupAssemblyInfo.cs`
- Modify: `installer/Setup.cs`
- Modify: `build.ps1`
- Modify: `.github/workflows/release.yml`
- Modify: `README.md`

**Interfaces:**
- Consumes: `ApoManager`, `LiveMicMeter`, and new `MicAudioController` / `AppSettings` APIs from Tasks 2–4.
- Produces: Complete `MicLock v1.1.0` standalone executable, Windows installer (`dist/MicLock-Setup-1.1.0-win-x64.exe`), portable ZIP (`dist/MicLock-1.1.0-win-x64-portable.zip`), and `dist/SHA256SUMS.txt`.

- [ ] **Step 1: Update `build.ps1`, `src/AssemblyInfo.cs`, `installer/SetupAssemblyInfo.cs`, and `.github/workflows/release.yml` for v1.1.0 dual C++/C# build**

`build.ps1` compiles `apo/MicLockApo.cpp` → `build/MicLockApo.dll` (supporting both MinGW `g++` and MSVC `cl.exe`), embeds `build/MicLockApo.dll` as resource `MicLockApo.dll` inside `build/MicLock.exe`, embeds `build/MicLock.exe` inside `dist/MicLock-Setup-1.1.0-win-x64.exe`, builds `dist/MicLock-1.1.0-win-x64-portable.zip`, and updates `SHA256SUMS.txt`.

- [ ] **Step 2: Integrate Software Boost APO card, Hardware AGC / Enhancements status, and Live Mic Test VU Meter card into `src/MainForm.cs`**

Ensure:
- High-DPI `TableLayoutPanel` layout with zero overlap/clipping.
- Double-buffered custom VU meter panel (`-60 dB..0 dB`, green/amber/red fill, white peak-hold tick, `CLIP` indicator, numeric `Level` & `Peak` readout).
- `Start Mic Test` / `Stop Test` button; automatically stops meter when closing to System Tray, switching device, or before Enable/Disable APO.
- Software Boost slider (`0..+30 dB`), `Soft Limiter` checkbox, `Bypass OEM Effects` checkbox (used on Enable), `Enable Software Boost` / `Disable` button, and Save & Lock / discard-on-close semantics.
- Footer reads `MicLock v1.1.0 • by President_AR`.

- [ ] **Step 3: Update `installer/Setup.cs` and `README.md`**

Update `Program.AppVersion = "1.1.0"`, and in `InstallerEngine.Uninstall` check `ApoManager` registry key (`HKLM\SOFTWARE\MicLock\Backups`); if any endpoints have MicLock APO enabled, invoke elevated `MicLock.exe --apo-cleanup` before deleting `MicLock.exe`. Update `README.md` documenting Universal Software Boost, Soft Limiter, Bypass OEM Effects, and Live Mic Test.

- [ ] **Step 4: Full Build, Unit Tests, Live APO Verification & High-DPI Visual Inspection**

1. Run `.\build.ps1` → verify zero errors/warnings and all artifacts in `dist/`.
2. Run `.\build\test_apo.exe`, `MicLock.exe --self-test`, and `MicLock.exe --meter-test` → all PASS.
3. Capture High-DPI screenshot of `MicLock.exe` window (and inspect with `read_file`) to confirm zero layout glitches.
4. Perform live APO end-to-end verification (enable Software Boost on this PC if elevated or test live meter & rollback, then restore cleanly).

- [ ] **Step 5: Commit Task 5**

```powershell
git add src/MainForm.cs src/AssemblyInfo.cs installer/Setup.cs installer/SetupAssemblyInfo.cs build.ps1 .github/workflows/release.yml README.md
git commit -m "feat: integrate Software Boost APO, Live Mic Test meter, and v1.1.0 release pipeline"
```
