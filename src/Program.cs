using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Text;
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
            string apoAction = null;
            string apoTargetId = null;
            bool apoBypassOem = false;
            string apoErrorOut = null;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = args[i];
                    if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
                        startMinimized = true;
                    else if (string.Equals(arg, "--self-test", StringComparison.OrdinalIgnoreCase))
                        runSelfTest = true;
                    else if (string.Equals(arg, "--meter-test", StringComparison.OrdinalIgnoreCase))
                        runMeterTest = true;
                    else if (string.Equals(arg, "--apo-enable", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        apoAction = "enable";
                        apoTargetId = args[++i];
                    }
                    else if (string.Equals(arg, "--apo-disable", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        apoAction = "disable";
                        apoTargetId = args[++i];
                    }
                    else if (string.Equals(arg, "--apo-cleanup", StringComparison.OrdinalIgnoreCase))
                        apoAction = "cleanup";
                    else if (string.Equals(arg, "--bypass-oem", StringComparison.OrdinalIgnoreCase))
                        apoBypassOem = true;
                    else if (string.Equals(arg, "--error-file", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        apoErrorOut = args[++i];
                }
            }

            if (apoAction != null)
                return RunApoAction(apoAction, apoTargetId, apoBypassOem, apoErrorOut);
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
                    LockHardwareAgc = true,
                    TargetHardwareAgcEnabled = false
                };
                s.SetSoftwareBoost("{0.0.1.00000000}.{11111111-1111-1111-1111-111111111111}", 15.0f, false);
                s.SetSoftwareBoost("{0.0.1.00000000}.{22222222-2222-2222-2222-222222222222}", 6.0f, true);
                var ser = new DataContractJsonSerializer(typeof(AppSettings));
                AppSettings roundTripped;
                using (var ms = new MemoryStream())
                {
                    ser.WriteObject(ms, s);
                    ms.Position = 0;
                    roundTripped = ser.ReadObject(ms) as AppSettings;
                }
                AppSettings legacyV10;
                using (var msLegacy = new MemoryStream(Encoding.UTF8.GetBytes("{\"DeviceId\":\"\",\"TargetVolumePercent\":90}")))
                {
                    legacyV10 = ser.ReadObject(msLegacy) as AppSettings;
                }
                float db1 = -1f, db2 = -1f; bool lim1 = true, lim2 = false;
                if (roundTripped != null)
                {
                    roundTripped.GetSoftwareBoost("{0.0.1.00000000}.{11111111-1111-1111-1111-111111111111}", out db1, out lim1);
                    roundTripped.GetSoftwareBoost("{0.0.1.00000000}.{22222222-2222-2222-2222-222222222222}", out db2, out lim2);
                }
                bool settingsOk = roundTripped != null &&
                                  Math.Abs(db1 - 15.0f) < 0.01f && !lim1 &&
                                  Math.Abs(db2 - 6.0f) < 0.01f && lim2 &&
                                  roundTripped.LockHardwareAgc && !roundTripped.TargetHardwareAgcEnabled &&
                                  legacyV10 != null && legacyV10.TargetVolumePercent == 90 &&
                                  legacyV10.SoftLimiterEnabled && legacyV10.EndpointBoosts != null;
                Console.WriteLine("SETTINGS_ROUNDTRIP_TEST=" + (settingsOk ? "PASS" : "FAIL"));
                if (!settingsOk) return 4;

                bool rawGuidOk = string.Equals(ApoManager.RawProcessingModeGuid, "{9E90EA20-B493-4FD1-A1A8-7E1361A956CF}", StringComparison.OrdinalIgnoreCase);
                bool dllPathSafe = ApoManager.InstalledDllPath.StartsWith(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase);
                Console.WriteLine("APO_SECURITY_AND_RAW_GUID_TEST=" + (rawGuidOk && dllPathSafe ? "PASS" : "FAIL"));
                if (!rawGuidOk || !dllPathSafe) return 7;

                Console.WriteLine("HW_AGC_AVAILABLE=" + audio.HardwareAgcAvailable);
                Console.WriteLine("ENHANCEMENTS_ENABLED=" + audio.AreAudioEnhancementsEnabled());

                // Drift-safe composite APO surgical removal tests
                string ml = ApoManager.MicLockApoClsid;
                string[] driftChained = ApoManager.ComputeDetachedCompositeList(
                    new[] { "{NEW-OEM-CLSID}", ml }, ml, new[] { "{OLD-OEM-CLSID}" }, false);
                string[] standalone = ApoManager.ComputeDetachedCompositeList(
                    new[] { ml }, ml, new string[0], false);
                string[] bypassRestored = ApoManager.ComputeDetachedCompositeList(
                    new[] { ml }, ml, new[] { "{OLD-OEM-CLSID}" }, true);

                bool surgeryOk =
                    driftChained.Length == 1 && driftChained[0] == "{NEW-OEM-CLSID}" &&
                    standalone.Length == 0 &&
                    bypassRestored.Length == 1 && bypassRestored[0] == "{OLD-OEM-CLSID}";
                Console.WriteLine("APO_DRIFT_SURGERY_TEST=" + (surgeryOk ? "PASS" : "FAIL"));
                if (!surgeryOk) return 6;

                return 0;
            }
        }

        private static int RunApoAction(string action, string targetId, bool bypassOem, string errorFile)
        {
            string err;
            if (action == "enable")
                err = ApoManager.EnableForEndpointElevated(targetId, bypassOem);
            else if (action == "disable")
                err = ApoManager.DisableForEndpointElevated(targetId);
            else
                err = ApoManager.CleanupAllElevated();

            if (!string.IsNullOrEmpty(err) && !string.IsNullOrEmpty(errorFile))
            {
                try { File.WriteAllText(errorFile, err); } catch { }
            }
            return string.IsNullOrEmpty(err) ? 0 : 10;
        }

        private static int RunMeterTest()
        {
            try { AttachConsole(-1); } catch { }
            int samples = 0;
            float maxDb = -60f;
            bool inRange = true;
            bool controllerStillAlive = false;

            // Construct MicAudioController first to guarantee shared MMDeviceEnumerator/IMMDevice RCW coexistence.
            using (var audio = new MicAudioController())
            {
                if (!audio.AttachDevice(null))
                {
                    Console.WriteLine("METER_TEST=FAIL (AttachDevice failed)");
                    return 1;
                }
                string activeId = audio.ActiveDeviceId;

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

                    if (!meter.Start(activeId))
                    {
                        Console.WriteLine("METER_TEST=FAIL (Start with ActiveDeviceId failed: " + meter.LastError + ")");
                        return 2;
                    }

                    Thread.Sleep(700);
                    meter.Stop();
                    if (meter.IsRunning)
                    {
                        Console.WriteLine("METER_TEST=FAIL (Still running after Stop)");
                        return 3;
                    }

                    if (!meter.Start(activeId))
                    {
                        Console.WriteLine("METER_TEST=FAIL (Restart with ActiveDeviceId failed: " + meter.LastError + ")");
                        return 4;
                    }
                    Thread.Sleep(250);
                    meter.Stop();
                }

                int volAfter = audio.GetVolumePercent();
                controllerStillAlive = (volAfter >= 0 && volAfter <= 100 && audio.GetCaptureDevices().Count >= 1);
            }

            bool probeOk = LiveMicMeter.ProbeCaptureOpensCleanly(null, 200);
            bool bogusRejected = !LiveMicMeter.ProbeCaptureOpensCleanly("{0.0.1.00000000}.{00000000-0000-0000-0000-000000000000}", 50);
            bool ok = samples >= 5 && inRange && controllerStillAlive && probeOk && bogusRejected;
            Console.WriteLine("METER_SAMPLES=" + samples + " MAX_DB=" + maxDb.ToString("0.0") + " CTRL_OK=" + controllerStillAlive + " PROBE=" + probeOk + " BOGUS_REJECTED=" + bogusRejected);
            Console.WriteLine("METER_TEST=" + (ok ? "PASS" : "FAIL"));
            return ok ? 0 : 5;
        }
    }
}
