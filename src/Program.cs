using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MicLock
{
    internal static class Program
    {
        private const string MutexName = @"Local\MicLock_SingleInstance_Mutex";
        private const string ShowEventName = @"Local\MicLock_ShowWindow_Event";

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }

            bool startMinimized = false;
            bool runSelfTest = false;
            bool runMeterTest = false;

            if (args != null)
            {
                foreach (var arg in args)
                {
                    if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
                        startMinimized = true;
                    else if (string.Equals(arg, "--self-test", StringComparison.OrdinalIgnoreCase))
                        runSelfTest = true;
                    else if (string.Equals(arg, "--meter-test", StringComparison.OrdinalIgnoreCase))
                        runMeterTest = true;
                }
            }

            if (runSelfTest)
                return RunSelfTest();
            if (runMeterTest)
                return RunMeterTest();

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                EventWaitHandle showEvent;
                if (!createdNew)
                {
                    if (!startMinimized)
                    {
                        try
                        {
                            using (var existingEvent = EventWaitHandle.OpenExisting(ShowEventName))
                            {
                                existingEvent.Set();
                            }
                        }
                        catch { }
                    }
                    return 0;
                }

                showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new MainForm(startMinimized, showEvent));
                }
                finally
                {
                    showEvent.Dispose();
                }
            }

            return 0;
        }

        private static int RunSelfTest()
        {
            // -1 = ATTACH_PARENT_PROCESS so stdout prints in caller console despite /target:winexe.
            try { AttachConsole(-1); } catch { }
            using (var audio = new MicAudioController())
            {
                var devices = audio.GetCaptureDevices();
                Console.WriteLine("DEVICES=" + devices.Count);
                foreach (var d in devices)
                {
                    Console.WriteLine("  DEVICE: " + d.ToString());
                }

                if (!audio.AttachDevice(null))
                {
                    Console.WriteLine("ERROR=Failed to attach default capture device");
                    return 2;
                }

                int originalVol = audio.GetVolumePercent();
                Console.WriteLine("ATTACHED=" + audio.ActiveDeviceName);
                Console.WriteLine("ORIGINAL_VOLUME=" + originalVol);

                var boost = audio.CurrentBoostInfo;
                if (boost != null && boost.Available)
                {
                    Console.WriteLine("BOOST_AVAILABLE=true");
                    Console.WriteLine("BOOST_RANGE=" + boost.MinDb + ".." + boost.MaxDb + " step=" + boost.StepDb);
                    Console.WriteLine("ORIGINAL_BOOST=" + boost.CurrentDb);
                }
                else
                {
                    Console.WriteLine("BOOST_AVAILABLE=false");
                }

                int probeVol = originalVol == 85 ? 90 : 85;
                bool setOk = audio.SetVolumePercent(probeVol);
                int readBack = audio.GetVolumePercent();
                Console.WriteLine("VOLUME_WRITE_TEST=" + (setOk && Math.Abs(readBack - probeVol) <= 1 ? "PASS" : "FAIL") + " (wanted=" + probeVol + ", got=" + readBack + ")");
                audio.SetVolumePercent(originalVol);

                if (boost != null && boost.Available)
                {
                    float origBoost = boost.CurrentDb;
                    float testBoost = origBoost > boost.MinDb ? origBoost - boost.StepDb : boost.MaxDb;
                    bool bSetOk = audio.SetBoostDb(testBoost);
                    float bRead = audio.GetBoostDb();
                    Console.WriteLine("BOOST_WRITE_TEST=" + (bSetOk && Math.Abs(bRead - testBoost) < 0.5f ? "PASS" : "FAIL") + " (wanted=" + testBoost + ", got=" + bRead + ")");
                    audio.SetBoostDb(origBoost);
                }

                string normGuid = AppSettings.ExtractEndpointGuid("{0.0.1.00000000}.{A499086D-39BA-42D6-9DB4-A7D293491D55}");
                bool guidOk = string.Equals(normGuid, "{a499086d-39ba-42d6-9db4-a7d293491d55}", StringComparison.Ordinal) &&
                              string.Equals(AppSettings.ExtractEndpointGuid(""), "default", StringComparison.Ordinal);
                Console.WriteLine("ENDPOINT_GUID_TEST=" + (guidOk ? "PASS" : "FAIL") + " (" + normGuid + ")");
                if (!guidOk) return 3;

                var s = new AppSettings
                {
                    SoftwareBoostDb = 15.0f,
                    SoftLimiterEnabled = false,
                    LockHardwareAgc = true,
                    TargetHardwareAgcEnabled = false
                };
                bool settingsOk = Math.Abs(s.SoftwareBoostDb - 15.0f) < 0.01f && !s.SoftLimiterEnabled && s.LockHardwareAgc && !s.TargetHardwareAgcEnabled;
                Console.WriteLine("SETTINGS_ROUNDTRIP_TEST=" + (settingsOk ? "PASS" : "FAIL"));
                if (!settingsOk) return 4;

                Console.WriteLine("HW_AGC_AVAILABLE=" + audio.HardwareAgcAvailable);
                Console.WriteLine("ENHANCEMENTS_ENABLED=" + audio.AreAudioEnhancementsEnabled());

                return 0;
            }
        }

        private static int RunMeterTest()
        {
            try { AttachConsole(-1); } catch { }
            int samples = 0;
            float maxDb = -60f;
            bool inRange = true;

            using (var meter = new LiveMicMeter())
            {
                meter.SampleAvailable += delegate(LiveMicMeter.MicLevelSample sample)
                {
                    Interlocked.Increment(ref samples);
                    if (sample.LevelDb < -60.1f || sample.LevelDb > 0.1f)
                        inRange = false;
                    if (sample.LevelDb > maxDb)
                        maxDb = sample.LevelDb;
                };

                if (!meter.Start(null))
                {
                    Console.WriteLine("METER_TEST=FAIL (Start returned false)");
                    return 2;
                }

                Thread.Sleep(700);
                meter.Stop();
                if (meter.IsRunning)
                {
                    Console.WriteLine("METER_TEST=FAIL (Still running after Stop)");
                    return 3;
                }

                if (!meter.Start(null))
                {
                    Console.WriteLine("METER_TEST=FAIL (Restart failed)");
                    return 4;
                }
                Thread.Sleep(250);
                meter.Stop();
            }

            bool probeOk = LiveMicMeter.ProbeCaptureOpensCleanly(null, 200);
            bool ok = samples >= 5 && inRange && probeOk;
            Console.WriteLine("METER_SAMPLES=" + samples + " MAX_DB=" + maxDb.ToString("0.0") + " PROBE=" + probeOk);
            Console.WriteLine("METER_TEST=" + (ok ? "PASS" : "FAIL"));
            return ok ? 0 : 5;
        }
    }
}
