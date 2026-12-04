using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace MicLock
{
    public sealed class LiveMicMeter : IDisposable
    {
        public sealed class MicLevelSample
        {
            public float LevelDb { get; set; }
            public float PeakHoldDb { get; set; }
            public bool IsClipping { get; set; }
        }

        private const int ECapture = 1;
        private const int ERoleConsole = 0;
        private const int ClsCtxAll = 23;
        private const int AudClntShareModeShared = 0;
        private const uint AudClntBufferFlagsSilent = 0x2;
        private const ushort WaveFormatPcm = 1;
        private const ushort WaveFormatIeeeFloat = 3;
        private const ushort WaveFormatExtensible = 0xFFFE;
        private const float FloorDb = -60.0f;

        private static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
        private static readonly Guid SubtypePcm = new Guid("00000001-0000-0010-8000-00AA00389B71");
        private static readonly Guid SubtypeIeeeFloat = new Guid("00000003-0000-0010-8000-00AA00389B71");

        private readonly object _stateLock = new object();
        private Thread _workerThread;
        private ManualResetEventSlim _stopEvent;
        private volatile bool _running;
        private bool _disposed;

        public bool IsRunning { get { return _running; } }
        public string LastError { get; private set; }
        public event Action<MicLevelSample> SampleAvailable;
        public event Action CaptureStopped;

        public bool Start(string deviceIdOrNullForDefault)
        {
            lock (_stateLock)
            {
                if (_disposed) return false;
                StopInternal();
                LastError = null;

                var ready = new ManualResetEventSlim(false);
                bool startedOk = false;
                _stopEvent = new ManualResetEventSlim(false);
                var stopSignal = _stopEvent;

                _workerThread = new Thread(delegate()
                {
                    CaptureLoop(deviceIdOrNullForDefault, stopSignal, ready, out startedOk);
                })
                {
                    IsBackground = true,
                    Name = "MicLockLiveMeter"
                };
                _workerThread.SetApartmentState(ApartmentState.MTA);
                _workerThread.Start();

                ready.Wait(3000);
                ready.Dispose();

                if (!startedOk)
                {
                    StopInternal();
                    return false;
                }

                _running = true;
                return true;
            }
        }

        public void Stop()
        {
            lock (_stateLock)
            {
                StopInternal();
            }
        }

        public static bool ProbeCaptureOpensCleanly(string deviceIdOrNullForDefault, int durationMs)
        {
            string ignored;
            return ProbeCaptureOpensCleanly(deviceIdOrNullForDefault, durationMs, out ignored);
        }

        public static bool ProbeCaptureOpensCleanly(string deviceIdOrNullForDefault, int durationMs, out string error)
        {
            error = null;
            using (var meter = new LiveMicMeter())
            {
                if (!meter.Start(deviceIdOrNullForDefault))
                {
                    error = meter.LastError;
                    return false;
                }
                Thread.Sleep(Math.Max(50, durationMs));
                bool stillRunning = meter.IsRunning;
                if (!stillRunning)
                    error = meter.LastError ?? "Capture stream stopped unexpectedly.";
                meter.Stop();
                return stillRunning;
            }
        }

        private void StopInternal()
        {
            _running = false;
            if (_stopEvent != null)
            {
                try { _stopEvent.Set(); } catch { }
            }
            if (_workerThread != null)
            {
                try { _workerThread.Join(2000); } catch { }
                _workerThread = null;
            }
            if (_stopEvent != null)
            {
                _stopEvent.Dispose();
                _stopEvent = null;
            }
        }

        private void CaptureLoop(string deviceId, ManualResetEventSlim stopEvent, ManualResetEventSlim readyEvent, out bool startedOk)
        {
            startedOk = false;
            MicAudioController.IMMDeviceEnumerator enumerator = null;
            MicAudioController.IMMDevice device = null;
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr mixFormatPtr = IntPtr.Zero;
            bool signaledReady = false;
            bool disconnectedUnexpectedly = false;

            try
            {
                enumerator = (MicAudioController.IMMDeviceEnumerator)new MicAudioController.MMDeviceEnumerator();
                int hr = string.IsNullOrWhiteSpace(deviceId)
                    ? enumerator.GetDefaultAudioEndpoint(ECapture, ERoleConsole, out device)
                    : enumerator.GetDevice(deviceId, out device);
                if (hr != 0 || device == null)
                {
                    LastError = "Open microphone failed (0x" + hr.ToString("X8") + ").";
                    return;
                }

                object clientObj;
                Guid iidClient = IID_IAudioClient;
                hr = device.Activate(ref iidClient, ClsCtxAll, IntPtr.Zero, out clientObj);
                if (hr != 0 || clientObj == null)
                {
                    LastError = "Activate WASAPI client failed (0x" + hr.ToString("X8") + ").";
                    return;
                }
                client = (IAudioClient)clientObj;

                hr = client.GetMixFormat(out mixFormatPtr);
                if (hr != 0 || mixFormatPtr == IntPtr.Zero)
                {
                    LastError = "GetMixFormat failed (0x" + hr.ToString("X8") + ").";
                    return;
                }

                ushort formatTag = (ushort)Marshal.ReadInt16(mixFormatPtr, 0);
                ushort channels = (ushort)Marshal.ReadInt16(mixFormatPtr, 2);
                ushort bitsPerSample = (ushort)Marshal.ReadInt16(mixFormatPtr, 14);
                ushort cbSize = (ushort)Marshal.ReadInt16(mixFormatPtr, 16);

                bool isFloat = (formatTag == WaveFormatIeeeFloat && bitsPerSample == 32);
                bool isPcm = (formatTag == WaveFormatPcm && (bitsPerSample == 16 || bitsPerSample == 24 || bitsPerSample == 32));
                if (formatTag == WaveFormatExtensible && cbSize >= 22)
                {
                    byte[] guidBytes = new byte[16];
                    Marshal.Copy(IntPtr.Add(mixFormatPtr, 24), guidBytes, 0, 16);
                    var subFormat = new Guid(guidBytes);
                    isFloat = (subFormat == SubtypeIeeeFloat && bitsPerSample == 32);
                    isPcm = (subFormat == SubtypePcm && (bitsPerSample == 16 || bitsPerSample == 24 || bitsPerSample == 32));
                }
                if (channels == 0 || (!isFloat && !isPcm))
                {
                    LastError = "Unsupported microphone mix format (tag=" + formatTag + ", bits=" + bitsPerSample + ").";
                    return;
                }

                // 100ms shared-mode capture buffer in 100-nanosecond units
                const long bufferDuration100Ns = 1000000;
                hr = client.Initialize(AudClntShareModeShared, 0, bufferDuration100Ns, 0, mixFormatPtr, IntPtr.Zero);
                if (hr != 0)
                {
                    LastError = "WASAPI Initialize failed (0x" + hr.ToString("X8") + ").";
                    return;
                }

                object capObj;
                Guid iidCapture = IID_IAudioCaptureClient;
                hr = client.GetService(ref iidCapture, out capObj);
                if (hr != 0 || capObj == null)
                {
                    LastError = "GetService(IAudioCaptureClient) failed (0x" + hr.ToString("X8") + ").";
                    return;
                }
                capture = (IAudioCaptureClient)capObj;

                hr = client.Start();
                if (hr != 0)
                {
                    LastError = "WASAPI Start failed (0x" + hr.ToString("X8") + ").";
                    return;
                }

                _running = true;
                startedOk = true;
                readyEvent.Set();
                signaledReady = true;

                float[] floatScratch = new float[2048];
                short[] pcm16Scratch = new short[2048];
                int[] pcm32Scratch = new int[2048];
                byte[] pcm24Scratch = new byte[6144];
                float smoothedDb = FloorDb;
                float peakHoldDb = FloorDb;
                long peakHoldTicks = 0;
                long clipHoldTicks = 0;

                while (!stopEvent.Wait(25))
                {
                    float blockPeak = 0f;
                    uint nextPacketFrames;
                    int pktHr = capture.GetNextPacketSize(out nextPacketFrames);
                    if (pktHr < 0)
                    {
                        disconnectedUnexpectedly = true;
                        break;
                    }

                    while (pktHr == 0 && nextPacketFrames > 0)
                    {
                        IntPtr dataPtr;
                        uint framesRead;
                        uint flags;
                        ulong devPos, qpcPos;
                        int bufHr = capture.GetBuffer(out dataPtr, out framesRead, out flags, out devPos, out qpcPos);
                        if (bufHr < 0)
                        {
                            disconnectedUnexpectedly = true;
                            break;
                        }

                        try
                        {
                            if (framesRead > 0 && (flags & AudClntBufferFlagsSilent) == 0 && dataPtr != IntPtr.Zero)
                            {
                                int totalSamples = (int)(framesRead * channels);
                                if (isFloat)
                                {
                                    if (floatScratch.Length < totalSamples)
                                        floatScratch = new float[totalSamples];
                                    Marshal.Copy(dataPtr, floatScratch, 0, totalSamples);
                                    for (int i = 0; i < totalSamples; i++)
                                    {
                                        float a = Math.Abs(floatScratch[i]);
                                        if (a > blockPeak) blockPeak = a;
                                    }
                                }
                                else if (bitsPerSample == 16)
                                {
                                    if (pcm16Scratch.Length < totalSamples)
                                        pcm16Scratch = new short[totalSamples];
                                    Marshal.Copy(dataPtr, pcm16Scratch, 0, totalSamples);
                                    for (int i = 0; i < totalSamples; i++)
                                    {
                                        float a = Math.Abs(pcm16Scratch[i] / 32768f);
                                        if (a > blockPeak) blockPeak = a;
                                    }
                                }
                                else if (bitsPerSample == 24)
                                {
                                    int byteCount = totalSamples * 3;
                                    if (pcm24Scratch.Length < byteCount)
                                        pcm24Scratch = new byte[byteCount];
                                    Marshal.Copy(dataPtr, pcm24Scratch, 0, byteCount);
                                    for (int i = 0; i < byteCount; i += 3)
                                    {
                                        int v = (pcm24Scratch[i] | (pcm24Scratch[i + 1] << 8) | ((sbyte)pcm24Scratch[i + 2] << 16));
                                        float a = Math.Abs(v / 8388608f);
                                        if (a > blockPeak) blockPeak = a;
                                    }
                                }
                                else if (bitsPerSample == 32)
                                {
                                    if (pcm32Scratch.Length < totalSamples)
                                        pcm32Scratch = new int[totalSamples];
                                    Marshal.Copy(dataPtr, pcm32Scratch, 0, totalSamples);
                                    for (int i = 0; i < totalSamples; i++)
                                    {
                                        float a = Math.Abs((float)(pcm32Scratch[i] / 2147483648.0));
                                        if (a > blockPeak) blockPeak = a;
                                    }
                                }
                            }
                        }
                        finally
                        {
                            capture.ReleaseBuffer(framesRead);
                        }

                        pktHr = capture.GetNextPacketSize(out nextPacketFrames);
                        if (pktHr < 0)
                        {
                            disconnectedUnexpectedly = true;
                            break;
                        }
                    }

                    if (disconnectedUnexpectedly)
                        break;

                    float rawDb = blockPeak > 0.001f ? (float)(20.0 * Math.Log10(blockPeak)) : FloorDb;
                    if (rawDb < FloorDb) rawDb = FloorDb;
                    if (rawDb > 0f) rawDb = 0f;

                    smoothedDb = rawDb >= smoothedDb ? rawDb : Math.Max(FloorDb, smoothedDb - 2.2f);

                    long nowTicks = DateTime.UtcNow.Ticks;
                    if (rawDb >= peakHoldDb || (nowTicks - peakHoldTicks) > TimeSpan.TicksPerMillisecond * 1500)
                    {
                        peakHoldDb = rawDb;
                        peakHoldTicks = nowTicks;
                    }

                    if (rawDb >= -0.5f)
                        clipHoldTicks = nowTicks;
                    bool isClipping = (nowTicks - clipHoldTicks) < TimeSpan.TicksPerMillisecond * 1200;

                    var handler = SampleAvailable;
                    if (handler != null)
                    {
                        handler(new MicLevelSample
                        {
                            LevelDb = smoothedDb,
                            PeakHoldDb = peakHoldDb,
                            IsClipping = isClipping
                        });
                    }
                }

                try { client.Stop(); } catch { }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                disconnectedUnexpectedly = true;
            }
            finally
            {
                _running = false;
                if (!signaledReady)
                {
                    try { readyEvent.Set(); } catch { }
                }
                if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
                // Release only per-stream WASAPI objects; enumerator/device RCWs may be shared with MicAudioController.
                ReleaseCom(ref capture);
                ReleaseCom(ref client);
                device = null;
                enumerator = null;

                if (disconnectedUnexpectedly)
                {
                    var stopped = CaptureStopped;
                    if (stopped != null) stopped();
                }
            }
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
            lock (_stateLock)
            {
                if (_disposed) return;
                _disposed = true;
                StopInternal();
            }
        }

        [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
            [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
            [PreserveSig] int GetStreamLatency(out long phnsLatency);
            [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
            [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }

        [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
            [PreserveSig] int ReleaseBuffer(uint numFramesRead);
            [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }
    }
}
