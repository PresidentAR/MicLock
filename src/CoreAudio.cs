using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace MicLock
{
    public sealed class MicDeviceInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsDefault { get; set; }

        public override string ToString()
        {
            return IsDefault ? Name + " (Default)" : Name;
        }
    }

    public sealed class BoostInfo
    {
        public bool Available { get; set; }
        public string Name { get; set; }
        public float MinDb { get; set; }
        public float MaxDb { get; set; }
        public float StepDb { get; set; }
        public float CurrentDb { get; set; }
    }

    public sealed class MicAudioController : IDisposable
    {
        private const int ECapture = 1;
        private const int ERoleConsole = 0;
        private const int DeviceStateActive = 0x00000001;
        private const int ClsCtxAll = 23;

        private static readonly Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        private static readonly Guid IID_IDeviceTopology = new Guid("2A07407E-6497-4A18-9787-32F79BD0D98F");
        private static readonly Guid IID_IPart = new Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9");
        private static readonly Guid IID_IAudioVolumeLevel = new Guid("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC");
        private static readonly Guid IID_IAudioAutoGainControl = new Guid("85401FD4-6DE4-4B9D-9869-2D6753A82F3C");

        private static readonly PropertyKey PKEY_Device_FriendlyName = new PropertyKey(
            new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

        // Unique GUID to recognize changes initiated by MicLock itself
        private readonly Guid _appEventContext = new Guid("D8A4E913-6B1C-4B21-9A2E-7F0B2C849A11");

        private IMMDeviceEnumerator _enumerator;
        private IMMDevice _currentDevice;
        private IAudioEndpointVolume _endpointVolume;
        private IAudioVolumeLevel _boostVolume;
        private IPart _boostPart;
        private IAudioAutoGainControl _agcControl;
        private IPart _agcPart;
        private EndpointVolumeCallback _volumeCallback;
        private ControlChangeCallback _boostCallback;
        private ControlChangeCallback _agcCallback;
        private DeviceNotificationClient _deviceNotificationClient;

        private readonly object _comLock = new object();
        private string _attachedDeviceId;
        private volatile bool _disposed;

        public string ActiveDeviceId { get { return _attachedDeviceId; } }
        public string ActiveDeviceName { get; private set; }
        public BoostInfo CurrentBoostInfo { get; private set; }
        public bool HardwareAgcAvailable { get { return _agcControl != null; } }

        public event Action<int, bool, bool> ExternalVolumeChanged;
        public event Action<float, bool> ExternalBoostChanged;
        public event Action<bool, bool> ExternalAgcChanged;
        public event Action DefaultDeviceChanged;

        // COM callbacks registered from an STA thread deadlock during UnregisterControlChange*
        // if an OnNotify RPC is in flight; keep all Core Audio COM objects and calls in MTA.
        private static T RunInMta<T>(Func<T> func)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
                return func();

            T result = default(T);
            Exception error = null;
            using (var done = new ManualResetEventSlim(false))
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { result = func(); }
                    catch (Exception ex) { error = ex; }
                    finally { done.Set(); }
                });
                done.Wait();
            }
            if (error != null) throw error;
            return result;
        }

        private static void RunInMta(Action action)
        {
            RunInMta(delegate { action(); return 0; });
        }

        public MicAudioController()
        {
            RunInMta(delegate
            {
                _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                _deviceNotificationClient = new DeviceNotificationClient(OnDefaultDeviceChangedInternal);
                _enumerator.RegisterEndpointNotificationCallback(_deviceNotificationClient);
            });
        }

        private void OnDefaultDeviceChangedInternal()
        {
            var handler = DefaultDeviceChanged;
            if (handler != null) handler();
        }

        public List<MicDeviceInfo> GetCaptureDevices()
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    var result = new List<MicDeviceInfo>();
                    if (_disposed || _enumerator == null) return result;
                    string defaultId = GetDefaultCaptureDeviceIdInternal();

                    IMMDeviceCollection collection;
                    if (_enumerator.EnumAudioEndpoints(ECapture, DeviceStateActive, out collection) != 0 || collection == null)
                        return result;

                    try
                    {
                        uint count;
                        if (collection.GetCount(out count) != 0)
                            return result;

                        for (uint i = 0; i < count; i++)
                        {
                            IMMDevice dev;
                            if (collection.Item(i, out dev) != 0 || dev == null)
                                continue;

                            try
                            {
                                string id;
                                dev.GetId(out id);
                                string name = GetDeviceFriendlyName(dev);
                                result.Add(new MicDeviceInfo
                                {
                                    Id = id ?? string.Empty,
                                    Name = string.IsNullOrWhiteSpace(name) ? "Microphone" : name,
                                    IsDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)
                                });
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(dev);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(collection);
                    }

                    return result;
                }
            });
        }

        private string GetDefaultCaptureDeviceIdInternal()
        {
            if (_disposed || _enumerator == null) return null;
            IMMDevice dev;
            if (_enumerator.GetDefaultAudioEndpoint(ECapture, ERoleConsole, out dev) != 0 || dev == null)
                return null;
            try
            {
                string id;
                dev.GetId(out id);
                return id;
            }
            finally
            {
                Marshal.ReleaseComObject(dev);
            }
        }

        public bool AttachDevice(string deviceIdOrNullForDefault)
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    DetachCurrentDeviceInternal();
                    if (_disposed || _enumerator == null) return false;

                    IMMDevice device = null;
                    int hr;
                    if (!string.IsNullOrWhiteSpace(deviceIdOrNullForDefault))
                    {
                        hr = _enumerator.GetDevice(deviceIdOrNullForDefault, out device);
                        if (hr != 0 || device == null)
                            hr = _enumerator.GetDefaultAudioEndpoint(ECapture, ERoleConsole, out device);
                    }
                    else
                    {
                        hr = _enumerator.GetDefaultAudioEndpoint(ECapture, ERoleConsole, out device);
                    }

                    if (hr != 0 || device == null)
                        return false;

                    _currentDevice = device;
                    string actualId;
                    _currentDevice.GetId(out actualId);
                    _attachedDeviceId = actualId;
                    ActiveDeviceName = GetDeviceFriendlyName(_currentDevice);

                    object volObj;
                    Guid iidVol = IID_IAudioEndpointVolume;
                    if (_currentDevice.Activate(ref iidVol, ClsCtxAll, IntPtr.Zero, out volObj) == 0 && volObj != null)
                    {
                        _endpointVolume = (IAudioEndpointVolume)volObj;
                        _volumeCallback = new EndpointVolumeCallback(OnVolumeNotification);
                        _endpointVolume.RegisterControlChangeNotify(_volumeCallback);
                    }

                    DiscoverBoostControl(_currentDevice);
                    return _endpointVolume != null;
                }
            });
        }

        private void OnVolumeNotification(int percent, bool muted, Guid eventContext)
        {
            if (_disposed) return;
            bool isFromSelf = (eventContext == _appEventContext);
            var handler = ExternalVolumeChanged;
            if (handler != null)
                handler(percent, muted, isFromSelf);
        }

        private void OnBoostNotification(Guid eventContext)
        {
            if (_disposed) return;
            bool isFromSelf = (eventContext == _appEventContext);
            // Core Audio forbids synchronous COM calls inside OnNotify (driver/COM deadlock risk).
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (_disposed) return;
                float db = GetBoostDb();
                if (CurrentBoostInfo != null)
                    CurrentBoostInfo.CurrentDb = db;
                var handler = ExternalBoostChanged;
                if (handler != null)
                    handler(db, isFromSelf);
            });
        }

        private void OnAgcNotification(Guid eventContext)
        {
            if (_disposed) return;
            bool isFromSelf = (eventContext == _appEventContext);
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (_disposed) return;
                bool enabled = GetHardwareAgcEnabled();
                var handler = ExternalAgcChanged;
                if (handler != null)
                    handler(enabled, isFromSelf);
            });
        }

        public int GetVolumePercent()
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    return GetVolumePercentInternal();
                }
            });
        }

        private int GetVolumePercentInternal()
        {
            if (_disposed || _endpointVolume == null) return 0;
            float scalar;
            if (_endpointVolume.GetMasterVolumeLevelScalar(out scalar) != 0)
                return 0;
            return ClampPercent((int)Math.Round(scalar * 100f));
        }

        public bool SetVolumePercent(int percent)
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    return SetVolumePercentInternal(percent);
                }
            });
        }

        private bool SetVolumePercentInternal(int percent)
        {
            if (_disposed || _endpointVolume == null) return false;
            int clamped = ClampPercent(percent);
            Guid ctx = _appEventContext;
            return _endpointVolume.SetMasterVolumeLevelScalar(clamped / 100f, ref ctx) == 0;
        }

        public bool GetMute()
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    if (_disposed || _endpointVolume == null) return false;
                    bool muted;
                    return _endpointVolume.GetMute(out muted) == 0 && muted;
                }
            });
        }

        public bool SetMute(bool muted)
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    if (_disposed || _endpointVolume == null) return false;
                    Guid ctx = _appEventContext;
                    return _endpointVolume.SetMute(muted, ref ctx) == 0;
                }
            });
        }

        public float GetBoostDb()
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    return GetBoostDbInternal();
                }
            });
        }

        private float GetBoostDbInternal()
        {
            if (_disposed || _boostVolume == null) return 0f;
            float db;
            return _boostVolume.GetLevel(0, out db) == 0 ? db : 0f;
        }

        public bool SetBoostDb(float targetDb)
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    return SetBoostDbInternal(targetDb);
                }
            });
        }

        private bool SetBoostDbInternal(float targetDb)
        {
            if (_disposed || _boostVolume == null || CurrentBoostInfo == null || !CurrentBoostInfo.Available)
                return false;

            float snapped = SnapBoostDb(targetDb, CurrentBoostInfo);
            Guid ctx = _appEventContext;
            int hr = _boostVolume.SetLevelUniform(snapped, ref ctx);
            if (hr != 0)
            {
                uint channels;
                if (_boostVolume.GetChannelCount(out channels) == 0 && channels > 0)
                {
                    for (uint ch = 0; ch < channels; ch++)
                        hr = _boostVolume.SetLevel(ch, snapped, ref ctx);
                }
            }
            if (hr == 0)
                CurrentBoostInfo.CurrentDb = snapped;
            return hr == 0;
        }

        public bool GetHardwareAgcEnabled()
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    return GetHardwareAgcEnabledInternal();
                }
            });
        }

        private bool GetHardwareAgcEnabledInternal()
        {
            if (_disposed || _agcControl == null) return false;
            bool enabled;
            return _agcControl.GetEnabled(out enabled) == 0 && enabled;
        }

        public bool SetHardwareAgcEnabled(bool enabled)
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    return SetHardwareAgcEnabledInternal(enabled);
                }
            });
        }

        private bool SetHardwareAgcEnabledInternal(bool enabled)
        {
            if (_disposed || _agcControl == null) return false;
            Guid ctx = _appEventContext;
            return _agcControl.SetEnabled(enabled, ref ctx) == 0;
        }

        public bool AreAudioEnhancementsEnabled()
        {
            string endpointGuid = AppSettings.ExtractEndpointGuid(_attachedDeviceId);
            if (string.Equals(endpointGuid, "default", StringComparison.Ordinal))
                return true;

            try
            {
                string fxPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\" + endpointGuid + @"\FxProperties";
                using (var key = Registry.LocalMachine.OpenSubKey(fxPath, false))
                {
                    if (key == null) return true;
                    object val = key.GetValue("{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5");
                    if (val is int)
                        return ((int)val) == 0;
                }
            }
            catch { }
            return true;
        }

        public bool EnforceTargets(bool lockVolume, int targetVolumePercent, bool lockBoost, bool hasTargetBoost, float targetBoostDb)
        {
            return EnforceTargets(lockVolume, targetVolumePercent, lockBoost, hasTargetBoost, targetBoostDb, false, false);
        }

        public bool EnforceTargets(
            bool lockVolume, int targetVolumePercent,
            bool lockBoost, bool hasTargetBoost, float targetBoostDb,
            bool lockAgc, bool targetAgcEnabled)
        {
            return RunInMta(delegate
            {
                lock (_comLock)
                {
                    if (_disposed) return false;
                    bool corrected = false;

                    if (lockVolume && _endpointVolume != null)
                    {
                        int cur = GetVolumePercentInternal();
                        if (Math.Abs(cur - targetVolumePercent) >= 1)
                        {
                            SetVolumePercentInternal(targetVolumePercent);
                            corrected = true;
                        }
                    }

                    if (lockBoost && hasTargetBoost && _boostVolume != null && CurrentBoostInfo != null && CurrentBoostInfo.Available)
                    {
                        float curBoost = GetBoostDbInternal();
                        if (Math.Abs(curBoost - targetBoostDb) >= 0.5f)
                        {
                            SetBoostDbInternal(targetBoostDb);
                            corrected = true;
                        }
                    }

                    if (lockAgc && _agcControl != null)
                    {
                        bool curAgc = GetHardwareAgcEnabledInternal();
                        if (curAgc != targetAgcEnabled)
                        {
                            SetHardwareAgcEnabledInternal(targetAgcEnabled);
                            corrected = true;
                        }
                    }

                    return corrected;
                }
            });
        }

        public static float SnapBoostDb(float value, BoostInfo info)
        {
            if (info == null || !info.Available) return value;
            float clamped = Math.Max(info.MinDb, Math.Min(info.MaxDb, value));
            if (info.StepDb > 0.001f)
            {
                float steps = (float)Math.Round((clamped - info.MinDb) / info.StepDb);
                clamped = info.MinDb + steps * info.StepDb;
                clamped = Math.Max(info.MinDb, Math.Min(info.MaxDb, clamped));
            }
            return (float)Math.Round(clamped, 2);
        }

        private void DiscoverBoostControl(IMMDevice device)
        {
            CurrentBoostInfo = new BoostInfo { Available = false };
            if (device == null) return;

            object topoObj;
            Guid iidTopo = IID_IDeviceTopology;
            if (device.Activate(ref iidTopo, ClsCtxAll, IntPtr.Zero, out topoObj) != 0 || topoObj == null)
                return;

            var topo = (IDeviceTopology)topoObj;
            try
            {
                IConnector conn;
                if (topo.GetConnector(0, out conn) != 0 || conn == null)
                    return;

                try
                {
                    IConnector peer;
                    if (conn.GetConnectedTo(out peer) != 0 || peer == null)
                        return;

                    try
                    {
                        IntPtr pPeer = Marshal.GetIUnknownForObject(peer);
                        try
                        {
                            Guid iidPart = IID_IPart;
                            IntPtr pPartPtr;
                            if (Marshal.QueryInterface(pPeer, ref iidPart, out pPartPtr) != 0)
                                return;

                            var rootPart = (IPart)Marshal.GetObjectForIUnknown(pPartPtr);
                            Marshal.Release(pPartPtr);

                            var visited = new HashSet<uint>();
                            var volumeParts = new List<VolumeNodeCandidate>();
                            WalkOutgoing(rootPart, 0, visited, volumeParts);

                            VolumeNodeCandidate chosen = null;
                            foreach (var cand in volumeParts)
                            {
                                if (cand.Name != null && cand.Name.IndexOf("Boost", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    chosen = cand;
                                    break;
                                }
                            }

                            // Fallback when driver omits "Boost" from the part name: Mic Boost nodes
                            // expose a non-negative dB floor with coarse stepping (>= 3 dB).
                            if (chosen == null && volumeParts.Count >= 2)
                            {
                                foreach (var cand in volumeParts)
                                {
                                    if (cand.MinDb >= -0.01f && cand.MaxDb > 0f && cand.StepDb >= 3f)
                                    {
                                        chosen = cand;
                                        break;
                                    }
                                }
                            }

                            if (chosen != null)
                            {
                                _boostPart = chosen.Part;
                                _boostVolume = chosen.Volume;
                                CurrentBoostInfo = new BoostInfo
                                {
                                    Available = true,
                                    Name = string.IsNullOrWhiteSpace(chosen.Name) ? "Microphone Boost" : chosen.Name,
                                    MinDb = chosen.MinDb,
                                    MaxDb = chosen.MaxDb,
                                    StepDb = chosen.StepDb > 0f ? chosen.StepDb : 10f,
                                    CurrentDb = chosen.CurrentDb
                                };

                                try
                                {
                                    _boostCallback = new ControlChangeCallback(OnBoostNotification);
                                    Guid iidVolLevel = IID_IAudioVolumeLevel;
                                    _boostPart.RegisterControlChangeCallback(ref iidVolLevel, _boostCallback);
                                }
                                catch
                                {
                                    // Some drivers do not support RegisterControlChangeCallback on boost subunits;
                                    // watchdog polling still protects boost if callback registration is unsupported.
                                }
                            }

                            foreach (var cand in volumeParts)
                            {
                                if (cand != chosen)
                                {
                                    if (cand.Volume != null) Marshal.ReleaseComObject(cand.Volume);
                                    if (cand.Part != null && !ReferenceEquals(cand.Part, _agcPart))
                                        Marshal.ReleaseComObject(cand.Part);
                                }
                            }
                        }
                        finally
                        {
                            Marshal.Release(pPeer);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(peer);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(conn);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(topo);
            }
        }

        private void WalkOutgoing(IPart part, int depth, HashSet<uint> visited, List<VolumeNodeCandidate> results)
        {
            if (part == null || depth > 16) return;

            bool keptInResults = false;
            try
            {
                uint localId;
                if (part.GetLocalId(out localId) == 0 && !visited.Add(localId))
                    return;

                string name = string.Empty;
                part.GetName(out name);

                object volObj;
                Guid iidVol = IID_IAudioVolumeLevel;
                if (part.Activate(ClsCtxAll, ref iidVol, out volObj) == 0 && volObj != null)
                {
                    var vl = (IAudioVolumeLevel)volObj;
                    float min, max, step, cur;
                    if (vl.GetLevelRange(0, out min, out max, out step) == 0 && vl.GetLevel(0, out cur) == 0)
                    {
                        keptInResults = true;
                        results.Add(new VolumeNodeCandidate
                        {
                            Name = name,
                            Part = part,
                            Volume = vl,
                            MinDb = min,
                            MaxDb = max,
                            StepDb = step,
                            CurrentDb = cur
                        });
                    }
                    else
                    {
                        Marshal.ReleaseComObject(vl);
                    }
                }

                if (_agcControl == null)
                {
                    object agcObj;
                    Guid iidAgc = IID_IAudioAutoGainControl;
                    if (part.Activate(ClsCtxAll, ref iidAgc, out agcObj) == 0 && agcObj != null)
                    {
                        _agcControl = (IAudioAutoGainControl)agcObj;
                        _agcPart = part;
                        keptInResults = true;
                        try
                        {
                            _agcCallback = new ControlChangeCallback(OnAgcNotification);
                            _agcPart.RegisterControlChangeCallback(ref iidAgc, _agcCallback);
                        }
                        catch { }
                    }
                }

                IPartsList list;
                if (part.EnumPartsOutgoing(out list) == 0 && list != null)
                {
                    try
                    {
                        uint cnt;
                        if (list.GetCount(out cnt) == 0)
                        {
                            for (uint i = 0; i < cnt; i++)
                            {
                                IPart child;
                                if (list.GetPart(i, out child) == 0 && child != null)
                                    WalkOutgoing(child, depth + 1, visited, results);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(list);
                    }
                }
            }
            finally
            {
                if (!keptInResults)
                {
                    try { Marshal.ReleaseComObject(part); } catch { }
                }
            }
        }

        private static string GetDeviceFriendlyName(IMMDevice device)
        {
            if (device == null) return string.Empty;
            IPropertyStore store;
            if (device.OpenPropertyStore(0, out store) != 0 || store == null)
                return string.Empty;

            try
            {
                PropVariant pv;
                PropertyKey key = PKEY_Device_FriendlyName;
                if (store.GetValue(ref key, out pv) == 0)
                {
                    try
                    {
                        return pv.GetStringValue() ?? string.Empty;
                    }
                    finally
                    {
                        PropVariantClear(ref pv);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
            return string.Empty;
        }

        private static int ClampPercent(int p)
        {
            if (p < 0) return 0;
            if (p > 100) return 100;
            return p;
        }

        private void DetachCurrentDeviceInternal()
        {
            if (_endpointVolume != null && _volumeCallback != null)
            {
                try { _endpointVolume.UnregisterControlChangeNotify(_volumeCallback); } catch { }
            }
            _volumeCallback = null;

            if (_boostPart != null && _boostCallback != null)
            {
                try { _boostPart.UnregisterControlChangeCallback(_boostCallback); } catch { }
            }
            _boostCallback = null;

            if (_agcPart != null && _agcCallback != null)
            {
                try { _agcPart.UnregisterControlChangeCallback(_agcCallback); } catch { }
            }
            _agcCallback = null;

            ReleaseCom(ref _boostVolume);
            bool samePart = ReferenceEquals(_boostPart, _agcPart);
            ReleaseCom(ref _boostPart);
            ReleaseCom(ref _agcControl);
            if (samePart) _agcPart = null;
            else ReleaseCom(ref _agcPart);
            ReleaseCom(ref _endpointVolume);
            ReleaseCom(ref _currentDevice);

            _attachedDeviceId = null;
            ActiveDeviceName = string.Empty;
            CurrentBoostInfo = new BoostInfo { Available = false };
        }

        private static void ReleaseCom<T>(ref T comObj) where T : class
        {
            if (comObj != null)
            {
                try { Marshal.ReleaseComObject(comObj); } catch { }
                comObj = null;
            }
        }

        public void Dispose()
        {
            RunInMta(delegate
            {
                lock (_comLock)
                {
                    if (_disposed) return;
                    _disposed = true;
                    DetachCurrentDeviceInternal();

                    if (_enumerator != null && _deviceNotificationClient != null)
                    {
                        try { _enumerator.UnregisterEndpointNotificationCallback(_deviceNotificationClient); } catch { }
                    }
                    _deviceNotificationClient = null;
                    ReleaseCom(ref _enumerator);
                }
            });
        }

        private sealed class VolumeNodeCandidate
        {
            public string Name;
            public IPart Part;
            public IAudioVolumeLevel Volume;
            public float MinDb;
            public float MaxDb;
            public float StepDb;
            public float CurrentDb;
        }

        #region COM Interop Definitions

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant pvar);

        // Shared with LiveMicMeter so both bind to the same CLR COM RCW types for CLSID_MMDeviceEnumerator/IMMDevice.
        [StructLayout(LayoutKind.Sequential)]
        internal struct PropertyKey
        {
            public Guid fmtid;
            public uint pid;
            public PropertyKey(Guid g, uint p) { fmtid = g; pid = p; }
        }

        // x64 PROPVARIANT layout (24 bytes); requires /platform:x64 in build.ps1.
        [StructLayout(LayoutKind.Explicit)]
        internal struct PropVariant
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr pointerValue;
            [FieldOffset(16)] public ulong padding;

            public string GetStringValue()
            {
                if (vt == 31 && pointerValue != IntPtr.Zero) // VT_LPWSTR
                    return Marshal.PtrToStringUni(pointerValue);
                return null;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AudioVolumeNotificationData
        {
            public Guid guidEventContext;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bMuted;
            public float fMasterVolume;
            public uint nChannels;
            public float afChannelVolumes;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        internal class MMDeviceEnumerator { }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
            [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
        }

        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint pcDevices);
            [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            [PreserveSig] int GetState(out int pdwState);
        }

        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint cProps);
            [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant propvar);
            [PreserveSig] int Commit();
        }

        [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMNotificationClient
        {
            [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);
            [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
            [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
            [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string defaultDeviceId);
            [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PropertyKey key);
        }

        [Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolumeCallback
        {
            [PreserveSig] int OnNotify(IntPtr pNotifyData);
        }

        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
            [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
            [PreserveSig] int GetChannelCount(out uint pnChannelCount);
            [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        [Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceTopology
        {
            [PreserveSig] int GetConnectorCount(out uint pCount);
            [PreserveSig] int GetConnector(uint nIndex, out IConnector ppConnector);
            [PreserveSig] int GetSubunitCount(out uint pCount);
            [PreserveSig] int GetSubunit(uint nIndex, out IntPtr ppSubunit);
            [PreserveSig] int GetPartById(uint nId, out IPart ppPart);
            [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrDeviceId);
            [PreserveSig] int GetSignalPath(IPart pIPartFrom, IPart pIPartTo, bool bRejectMixedPaths, out IPartsList ppParts);
        }

        [Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IConnector
        {
            [PreserveSig] int GetType(out int pType);
            [PreserveSig] int GetDataFlow(out int pFlow);
            [PreserveSig] int ConnectTo(IConnector pConnectTo);
            [PreserveSig] int Disconnect();
            [PreserveSig] int IsConnected(out bool pbConnected);
            [PreserveSig] int GetConnectedTo(out IConnector ppConTo);
            [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrConnectorId);
            [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrDeviceId);
        }

        [Guid("A09513ED-C709-4D21-BD7B-5F34C47F3947"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IControlChangeNotify
        {
            [PreserveSig] int OnNotify(uint dwSenderProcessId, IntPtr pguidEventContext);
        }

        [Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPart
        {
            [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrName);
            [PreserveSig] int GetLocalId(out uint pnId);
            [PreserveSig] int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrGlobalId);
            [PreserveSig] int GetPartType(out int pPartType);
            [PreserveSig] int GetSubType(out Guid pSubType);
            [PreserveSig] int GetControlInterfaceCount(out uint pCount);
            [PreserveSig] int GetControlInterface(uint nIndex, out IntPtr ppInterfaceDesc);
            [PreserveSig] int EnumPartsIncoming(out IPartsList ppParts);
            [PreserveSig] int EnumPartsOutgoing(out IPartsList ppParts);
            [PreserveSig] int GetTopologyObject(out IDeviceTopology ppTopology);
            [PreserveSig] int Activate(int dwClsCtx, ref Guid refiid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
            [PreserveSig] int RegisterControlChangeCallback(ref Guid riid, IControlChangeNotify pNotify);
            [PreserveSig] int UnregisterControlChangeCallback(IControlChangeNotify pNotify);
        }

        [Guid("6DAA848C-5EB0-45CC-AEA5-998A2CDA1FFB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPartsList
        {
            [PreserveSig] int GetCount(out uint pCount);
            [PreserveSig] int GetPart(uint nIndex, out IPart ppPart);
        }

        [Guid("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioVolumeLevel
        {
            [PreserveSig] int GetChannelCount(out uint pcChannels);
            [PreserveSig] int GetLevelRange(uint nChannel, out float pfMinLevelDB, out float pfMaxLevelDB, out float pfStepping);
            [PreserveSig] int GetLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int SetLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetLevelUniform(float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetLevelAllChannels(float[] aLevelsDB, uint cChannels, ref Guid pguidEventContext);
        }

        [Guid("85401FD4-6DE4-4B9D-9869-2D6753A82F3C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioAutoGainControl
        {
            [PreserveSig] int GetEnabled([MarshalAs(UnmanagedType.Bool)] out bool pbEnabled);
            [PreserveSig] int SetEnabled([MarshalAs(UnmanagedType.Bool)] bool bEnable, ref Guid pguidEventContext);
        }

        private sealed class EndpointVolumeCallback : IAudioEndpointVolumeCallback
        {
            private readonly Action<int, bool, Guid> _onNotify;
            public EndpointVolumeCallback(Action<int, bool, Guid> onNotify) { _onNotify = onNotify; }

            public int OnNotify(IntPtr pNotifyData)
            {
                if (pNotifyData != IntPtr.Zero && _onNotify != null)
                {
                    var data = (AudioVolumeNotificationData)Marshal.PtrToStructure(pNotifyData, typeof(AudioVolumeNotificationData));
                    int pct = ClampPercent((int)Math.Round(data.fMasterVolume * 100f));
                    _onNotify(pct, data.bMuted, data.guidEventContext);
                }
                return 0;
            }
        }

        private sealed class ControlChangeCallback : IControlChangeNotify
        {
            private readonly Action<Guid> _onNotify;
            public ControlChangeCallback(Action<Guid> onNotify) { _onNotify = onNotify; }

            public int OnNotify(uint dwSenderProcessId, IntPtr pguidEventContext)
            {
                Guid ctx = Guid.Empty;
                if (pguidEventContext != IntPtr.Zero)
                    ctx = (Guid)Marshal.PtrToStructure(pguidEventContext, typeof(Guid));
                if (_onNotify != null)
                    _onNotify(ctx);
                return 0;
            }
        }

        private sealed class DeviceNotificationClient : IMMNotificationClient
        {
            private readonly Action _onDefaultChanged;
            public DeviceNotificationClient(Action onDefaultChanged) { _onDefaultChanged = onDefaultChanged; }

            public int OnDeviceStateChanged(string deviceId, uint newState) { return 0; }
            public int OnDeviceAdded(string pwstrDeviceId) { return 0; }
            public int OnDeviceRemoved(string deviceId) { return 0; }
            public int OnDefaultDeviceChanged(int flow, int role, string defaultDeviceId)
            {
                if (flow == ECapture && role == ERoleConsole && _onDefaultChanged != null)
                    _onDefaultChanged();
                return 0;
            }
            public int OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { return 0; }
        }

        #endregion
    }
}
