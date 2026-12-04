using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;

namespace MicLock
{
    public static class ApoManager
    {
        public sealed class EndpointApoStatus
        {
            public bool IsEnabled { get; set; }
            public bool IsBypassOemMode { get; set; }
            public bool EnhancementsDisabled { get; set; }
            public float LiveGainDb { get; set; }
            public bool SoftLimiterEnabled { get; set; }
        }

        public const string MicLockApoClsid = "{B6E3A41F-9D2C-4E8B-8C71-5A3F19D2E401}";
        public const string EmbeddedApoResourceName = "MicLockApo.dll";
        public const string RawProcessingModeGuid = "{9E90EA20-B493-4FD1-A1A8-7E1361A956CF}";

        private const string CaptureEndpointsBase = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture";
        private const string StateRootPath = @"SOFTWARE\MicLock\State";
        private const string BackupRootPath = @"SOFTWARE\MicLock\Backups";
        private const string ClsidRegPath = @"SOFTWARE\Classes\CLSID\" + MicLockApoClsid;
        private const string ApoEngineRegPath = @"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\" + MicLockApoClsid;

        private const string PkeyFxAssociation = "{D04E05A6-594B-4FB6-A80D-01AF5EED7D1D},0";
        private const string PkeyFxPreMixClsid = "{D04E05A6-594B-4FB6-A80D-01AF5EED7D1D},1";
        private const string PkeyFxPostMixClsid = "{D04E05A6-594B-4FB6-A80D-01AF5EED7D1D},2";
        private const string PkeyFxStreamClsid = "{D04E05A6-594B-4FB6-A80D-01AF5EED7D1D},5";
        private const string PkeyFxModeClsid = "{D04E05A6-594B-4FB6-A80D-01AF5EED7D1D},6";
        private const string PkeyFxEndpointClsid = "{D04E05A6-594B-4FB6-A80D-01AF5EED7D1D},7";
        private const string PkeyCompositeSfx = "{D04E05A6-594B-4FB6-A80D-01AF5EED7D1D},13";
        private const string PkeyCompositeMfx = "{D04E05A6-594B-4FB6-A80D-01AF5EED7D1D},14";
        private const string PkeyCompositeEfx = "{D04E05A6-594B-4FB6-A80D-01AF5EED7D1D},15";
        private const string PkeyMfxModes = "{D3993A3F-99C2-4402-B5EC-A92A0367664B},6";
        private const string PkeyDisableSysFx = "{1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E},5";

        private static readonly string[] AllCaptureModes = new[]
        {
            "{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}", // DEFAULT
            RawProcessingModeGuid,                    // RAW
            "{98951333-B9CD-48B1-A0A3-FF40682D73F7}", // COMMUNICATIONS
            "{FC1CFC9B-B9D6-4CFA-B5E0-4BB2166878B2}", // SPEECH
            "{4780004E-7133-41D8-8C74-660DADD2C0EE}"  // MEDIA
        };

        public static string InstalledDllPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "MicLock",
                    "MicLockApo.dll");
            }
        }

        public static EndpointApoStatus GetStatus(string deviceId)
        {
            var status = new EndpointApoStatus { SoftLimiterEnabled = true };
            string guid = AppSettings.ExtractEndpointGuid(deviceId);
            if (string.Equals(guid, "default", StringComparison.Ordinal))
                return status;

            try
            {
                string fxPath = CaptureEndpointsBase + "\\" + guid + "\\FxProperties";
                using (var fxKey = Registry.LocalMachine.OpenSubKey(fxPath, false))
                {
                    if (fxKey != null)
                    {
                        string[] compMfx = fxKey.GetValue(PkeyCompositeMfx) as string[];
                        if (ContainsClsid(compMfx, MicLockApoClsid))
                            status.IsEnabled = true;

                        string singleMfx = fxKey.GetValue(PkeyFxModeClsid) as string;
                        if (string.Equals(singleMfx, MicLockApoClsid, StringComparison.OrdinalIgnoreCase))
                            status.IsEnabled = true;

                        object dis = fxKey.GetValue(PkeyDisableSysFx);
                        if (dis is int && ((int)dis) != 0)
                            status.EnhancementsDisabled = true;
                    }
                }

                using (var bKey = Registry.LocalMachine.OpenSubKey(BackupRootPath + "\\" + guid, false))
                {
                    if (bKey != null)
                    {
                        object bypass = bKey.GetValue("BypassOemMode");
                        if (bypass is int && ((int)bypass) != 0)
                            status.IsBypassOemMode = true;
                    }
                }

                using (var sKey = Registry.LocalMachine.OpenSubKey(StateRootPath + "\\" + guid, false))
                {
                    if (sKey != null)
                    {
                        object gain = sKey.GetValue("GainDbTenths");
                        if (gain is int)
                            status.LiveGainDb = Math.Max(0f, Math.Min(30f, ((int)gain) / 10f));
                        object lim = sKey.GetValue("SoftLimiter");
                        if (lim is int)
                            status.SoftLimiterEnabled = ((int)lim) != 0;
                    }
                }
            }
            catch { }

            return status;
        }

        public static bool WriteLiveState(string deviceId, float gainDb, bool softLimiter)
        {
            string guid = AppSettings.ExtractEndpointGuid(deviceId);
            int tenths = Math.Max(0, Math.Min(300, (int)Math.Round(gainDb * 10f)));
            int limVal = softLimiter ? 1 : 0;

            try
            {
                using (var key = Registry.LocalMachine.CreateSubKey(StateRootPath + "\\" + guid))
                {
                    if (key == null) return false;
                    key.SetValue("GainDbTenths", tenths, RegistryValueKind.DWord);
                    key.SetValue("SoftLimiter", limVal, RegistryValueKind.DWord);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static int RunElevatedAction(string arguments, out string errorMessage)
        {
            errorMessage = null;
            string errFile = Path.Combine(Path.GetTempPath(), "miclock_apo_err_" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = System.Windows.Forms.Application.ExecutablePath,
                    Arguments = arguments + " --error-file \"" + errFile + "\"",
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        errorMessage = "Could not launch elevated helper process.";
                        return -1;
                    }
                    proc.WaitForExit();
                    if (File.Exists(errFile))
                        errorMessage = File.ReadAllText(errFile).Trim();
                    return proc.ExitCode;
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)
                    errorMessage = "Administrator approval was canceled.";
                else
                    errorMessage = ex.Message;
                return -2;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return -3;
            }
            finally
            {
                try { if (File.Exists(errFile)) File.Delete(errFile); } catch { }
            }
        }

        public static string[] ComputeDetachedCompositeList(
            string[] currentClsids,
            string micLockClsid,
            string[] backedUpOemClsids,
            bool wasBypassMode)
        {
            var remaining = new List<string>();
            bool hadMicLock = false;
            if (currentClsids != null)
            {
                foreach (string c in currentClsids)
                {
                    if (string.IsNullOrWhiteSpace(c)) continue;
                    if (string.Equals(c, micLockClsid, StringComparison.OrdinalIgnoreCase))
                    {
                        hadMicLock = true;
                        continue;
                    }
                    remaining.Add(c);
                }
            }

            if (wasBypassMode && hadMicLock && remaining.Count == 0 && backedUpOemClsids != null)
            {
                foreach (string orig in backedUpOemClsids)
                {
                    if (!string.IsNullOrWhiteSpace(orig) &&
                        !string.Equals(orig, micLockClsid, StringComparison.OrdinalIgnoreCase))
                        remaining.Add(orig);
                }
            }

            return remaining.ToArray();
        }

        public static string EnableForEndpointElevated(string deviceId, bool bypassOemEffects)
        {
            string guid = AppSettings.ExtractEndpointGuid(deviceId);
            if (string.Equals(guid, "default", StringComparison.Ordinal))
                return "Invalid microphone endpoint ID.";

            try
            {
                EnablePrivilege("SeTakeOwnershipPrivilege");
                EnablePrivilege("SeRestorePrivilege");

                EnsureStateRootAcl();
                InstallAndRegisterApoDll();

                string endpointPath = CaptureEndpointsBase + "\\" + guid;
                string fxPath = endpointPath + "\\FxProperties";

                GrantAdminsFullControl(endpointPath);

                bool hadFxKey;
                using (var existingFx = Registry.LocalMachine.OpenSubKey(fxPath, false))
                    hadFxKey = (existingFx != null);

                if (hadFxKey)
                    GrantAdminsFullControl(fxPath);

                // Preserve true original OEM state across re-enables on the same endpoint
                bool hasBackup;
                using (var bCheck = Registry.LocalMachine.OpenSubKey(BackupRootPath + "\\" + guid, false))
                    hasBackup = (bCheck != null);

                if (!hasBackup)
                    SaveStructuredBackup(guid, fxPath, hadFxKey, bypassOemEffects);
                else
                {
                    using (var bUpdate = Registry.LocalMachine.OpenSubKey(BackupRootPath + "\\" + guid, true))
                    {
                        if (bUpdate != null)
                            bUpdate.SetValue("BypassOemMode", bypassOemEffects ? 1 : 0, RegistryValueKind.DWord);
                    }
                }

                using (var fxKey = Registry.LocalMachine.CreateSubKey(fxPath))
                {
                    if (fxKey == null)
                        return "Failed to open FxProperties registry key.";

                    if (fxKey.GetValue(PkeyFxAssociation) == null)
                        fxKey.SetValue(PkeyFxAssociation, "{00000000-0000-0000-0000-000000000000}", RegistryValueKind.String);

                    if (bypassOemEffects)
                    {
                        DeleteValueQuietly(fxKey, PkeyFxPreMixClsid);
                        DeleteValueQuietly(fxKey, PkeyFxPostMixClsid);
                        DeleteValueQuietly(fxKey, PkeyFxStreamClsid);
                        DeleteValueQuietly(fxKey, PkeyFxModeClsid);
                        DeleteValueQuietly(fxKey, PkeyFxEndpointClsid);
                        DeleteValueQuietly(fxKey, PkeyCompositeSfx);
                        DeleteValueQuietly(fxKey, PkeyCompositeEfx);
                        fxKey.SetValue(PkeyCompositeMfx, new[] { MicLockApoClsid }, RegistryValueKind.MultiString);
                        fxKey.SetValue(PkeyMfxModes, AllCaptureModes, RegistryValueKind.MultiString);
                    }
                    else
                    {
                        var mfxList = new List<string>();
                        string[] existingComp = fxKey.GetValue(PkeyCompositeMfx) as string[];
                        if (existingComp != null)
                        {
                            foreach (string c in existingComp)
                                if (!string.IsNullOrWhiteSpace(c)) mfxList.Add(c);
                        }
                        string existingSingle = fxKey.GetValue(PkeyFxModeClsid) as string;
                        if (!string.IsNullOrWhiteSpace(existingSingle) && !ContainsClsid(mfxList.ToArray(), existingSingle))
                            mfxList.Add(existingSingle);

                        if (!ContainsClsid(mfxList.ToArray(), MicLockApoClsid))
                            mfxList.Add(MicLockApoClsid);

                        DeleteValueQuietly(fxKey, PkeyFxModeClsid);
                        fxKey.SetValue(PkeyCompositeMfx, mfxList.ToArray(), RegistryValueKind.MultiString);

                        var modes = new List<string>();
                        string[] existingModes = fxKey.GetValue(PkeyMfxModes) as string[];
                        if (existingModes != null)
                        {
                            foreach (string m in existingModes)
                                if (!string.IsNullOrWhiteSpace(m)) modes.Add(m);
                        }
                        foreach (string reqMode in AllCaptureModes)
                        {
                            if (!ContainsClsid(modes.ToArray(), reqMode))
                                modes.Add(reqMode);
                        }
                        fxKey.SetValue(PkeyMfxModes, modes.ToArray(), RegistryValueKind.MultiString);
                    }

                    // Audio Enhancements must be enabled (0) for Windows to load APOs on this endpoint.
                    fxKey.SetValue(PkeyDisableSysFx, 0, RegistryValueKind.DWord);
                }

                using (var sKey = Registry.LocalMachine.CreateSubKey(StateRootPath + "\\" + guid))
                {
                    if (sKey != null)
                    {
                        if (sKey.GetValue("GainDbTenths") == null)
                            sKey.SetValue("GainDbTenths", 0, RegistryValueKind.DWord);
                        if (sKey.GetValue("SoftLimiter") == null)
                            sKey.SetValue("SoftLimiter", 1, RegistryValueKind.DWord);
                    }
                }

                ulong preProbeTicks = GetTickCount64();
                RestartAudioService();

                // Retry so endpoints finish re-enumerating after Audiosrv restart.
                bool captureOk = false;
                string probeErr = null;
                ulong heartbeat = 0;
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    Thread.Sleep(400);
                    captureOk = LiveMicMeter.ProbeCaptureOpensCleanly(deviceId, 350, out probeErr);
                    heartbeat = ReadHeartbeat(guid);
                    if (captureOk && heartbeat >= preProbeTicks)
                        break;
                }

                if (!captureOk || heartbeat < preProbeTicks)
                {
                    string diagStage = ReadDiagStage(preProbeTicks);
                    DisableForEndpointElevated(deviceId);
                    if (!captureOk)
                    {
                        string detail = string.IsNullOrWhiteSpace(probeErr) ? "" : " [" + probeErr + "]";
                        string stageInfo = string.IsNullOrWhiteSpace(diagStage) ? " [APO not loaded]" : " [APO stage: " + diagStage + "]";
                        return "Capture probe failed after attaching Software Boost APO" + detail + stageInfo + ". Original microphone settings were safely restored.";
                    }
                    string hbStage = string.IsNullOrWhiteSpace(diagStage) ? "not instantiated" : "reached " + diagStage;
                    return "Windows Audio Engine did not activate MicLockApo.dll (" + hbStage + "). Original settings were safely restored.";
                }

                return null;
            }
            catch (Exception ex)
            {
                try { DisableForEndpointElevated(deviceId); } catch { }
                return "Failed to enable Software Boost APO: " + ex.Message;
            }
        }

        public static string DisableForEndpointElevated(string deviceId)
        {
            string guid = AppSettings.ExtractEndpointGuid(deviceId);
            if (string.Equals(guid, "default", StringComparison.Ordinal))
                return "Invalid microphone endpoint ID.";

            try
            {
                EnablePrivilege("SeTakeOwnershipPrivilege");
                EnablePrivilege("SeRestorePrivilege");

                DetachEndpointRegistry(guid);
                RestartAudioService();
                return null;
            }
            catch (Exception ex)
            {
                return "Failed to disable Software Boost APO: " + ex.Message;
            }
        }

        public static string CleanupAllElevated()
        {
            try
            {
                EnablePrivilege("SeTakeOwnershipPrivilege");
                EnablePrivilege("SeRestorePrivilege");

                string[] guids = new string[0];
                using (var bRoot = Registry.LocalMachine.OpenSubKey(BackupRootPath, false))
                {
                    if (bRoot != null)
                        guids = bRoot.GetSubKeyNames();
                }

                foreach (string g in guids)
                {
                    try { DetachEndpointRegistry(g); } catch { }
                }

                try { Registry.LocalMachine.DeleteSubKeyTree(ClsidRegPath, false); } catch { }
                try { Registry.LocalMachine.DeleteSubKeyTree(ApoEngineRegPath, false); } catch { }
                try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\MicLock", false); } catch { }

                // Stop Audiosrv before deleting MicLockApo.dll so audiodg.exe releases its file handle.
                RestartAudioServiceWithAction(delegate
                {
                    DeleteDllAndEmptyDir(InstalledDllPath);
                    DeleteDllAndEmptyDir(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                        "MicLock",
                        "MicLockApo.dll"));
                });

                return null;
            }
            catch (Exception ex)
            {
                return "APO cleanup failed: " + ex.Message;
            }
        }

        private static void DeleteDllAndEmptyDir(string dllPath)
        {
            try
            {
                if (File.Exists(dllPath)) File.Delete(dllPath);
                string dir = Path.GetDirectoryName(dllPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0)
                    Directory.Delete(dir, false);
            }
            catch { }
        }

        private static void DetachEndpointRegistry(string guid)
        {
            string endpointPath = CaptureEndpointsBase + "\\" + guid;
            string fxPath = endpointPath + "\\FxProperties";

            bool hadFxKey = true;
            bool wasBypass = false;
            bool hadFxAssociation = true;
            bool hadMfxModes = true;
            bool hadDisableSysFx = true;
            string origPreMix = null;
            string origPostMix = null;
            string[] origCompMfx = null;
            string origSingleMfx = null;
            string[] origCompSfx = null;
            string origSingleSfx = null;
            string[] origCompEfx = null;
            string origSingleEfx = null;
            string[] origModes = null;
            int? origDisableSysFx = null;

            using (var bKey = Registry.LocalMachine.OpenSubKey(BackupRootPath + "\\" + guid, false))
            {
                if (bKey != null)
                {
                    hadFxKey = ReadInt(bKey, "HadFxKey", 1) != 0;
                    wasBypass = ReadInt(bKey, "BypassOemMode", 0) != 0;
                    hadFxAssociation = ReadInt(bKey, "HadFxAssociation", hadFxKey ? 1 : 0) != 0;
                    hadMfxModes = ReadInt(bKey, "HadMfxModes", hadFxKey ? 1 : 0) != 0;
                    hadDisableSysFx = ReadInt(bKey, "HadDisableSysFx", hadFxKey ? 1 : 0) != 0;
                    origPreMix = bKey.GetValue("OrigPreMixClsid") as string;
                    origPostMix = bKey.GetValue("OrigPostMixClsid") as string;
                    origCompMfx = bKey.GetValue("OrigCompositeMfx") as string[];
                    origSingleMfx = bKey.GetValue("OrigMfxClsid") as string;
                    origCompSfx = bKey.GetValue("OrigCompositeSfx") as string[];
                    origSingleSfx = bKey.GetValue("OrigSfxClsid") as string;
                    origCompEfx = bKey.GetValue("OrigCompositeEfx") as string[];
                    origSingleEfx = bKey.GetValue("OrigEfxClsid") as string;
                    origModes = bKey.GetValue("OrigMfxModes") as string[];
                    object dis = bKey.GetValue("OrigDisableSysFx");
                    if (dis is int) origDisableSysFx = (int)dis;
                }
            }

            GrantAdminsFullControl(endpointPath);
            using (var fxCheck = Registry.LocalMachine.OpenSubKey(fxPath, false))
            {
                if (fxCheck != null)
                {
                    GrantAdminsFullControl(fxPath);
                    using (var fxKey = Registry.LocalMachine.OpenSubKey(fxPath, true))
                    {
                        if (fxKey != null)
                        {
                            string[] currentComp = fxKey.GetValue(PkeyCompositeMfx) as string[];
                            string currentSingle = fxKey.GetValue(PkeyFxModeClsid) as string;
                            bool micLockPresent = ContainsClsid(currentComp, MicLockApoClsid) ||
                                string.Equals(currentSingle, MicLockApoClsid, StringComparison.OrdinalIgnoreCase);

                            // If a newer driver update already replaced FxProperties without MicLock, do not clobber it.
                            if (micLockPresent)
                            {
                                var backupOemList = new List<string>();
                                if (origCompMfx != null) backupOemList.AddRange(origCompMfx);
                                if (!string.IsNullOrWhiteSpace(origSingleMfx) && !ContainsClsid(backupOemList.ToArray(), origSingleMfx))
                                    backupOemList.Add(origSingleMfx);

                                string[] nextComp = ComputeDetachedCompositeList(currentComp, MicLockApoClsid, backupOemList.ToArray(), wasBypass);

                                if (nextComp.Length > 0)
                                {
                                    if (origCompMfx == null && !string.IsNullOrWhiteSpace(origSingleMfx) &&
                                        nextComp.Length == 1 && string.Equals(nextComp[0], origSingleMfx, StringComparison.OrdinalIgnoreCase))
                                    {
                                        DeleteValueQuietly(fxKey, PkeyCompositeMfx);
                                        fxKey.SetValue(PkeyFxModeClsid, origSingleMfx, RegistryValueKind.String);
                                    }
                                    else
                                    {
                                        fxKey.SetValue(PkeyCompositeMfx, nextComp, RegistryValueKind.MultiString);
                                    }
                                }
                                else
                                {
                                    DeleteValueQuietly(fxKey, PkeyCompositeMfx);
                                    if (string.Equals(currentSingle, MicLockApoClsid, StringComparison.OrdinalIgnoreCase))
                                        DeleteValueQuietly(fxKey, PkeyFxModeClsid);
                                }

                                if (wasBypass)
                                {
                                    if (!string.IsNullOrWhiteSpace(origPreMix)) fxKey.SetValue(PkeyFxPreMixClsid, origPreMix, RegistryValueKind.String);
                                    if (!string.IsNullOrWhiteSpace(origPostMix)) fxKey.SetValue(PkeyFxPostMixClsid, origPostMix, RegistryValueKind.String);
                                    if (origCompSfx != null) fxKey.SetValue(PkeyCompositeSfx, origCompSfx, RegistryValueKind.MultiString);
                                    else if (!string.IsNullOrWhiteSpace(origSingleSfx)) fxKey.SetValue(PkeyFxStreamClsid, origSingleSfx, RegistryValueKind.String);
                                    if (origCompEfx != null) fxKey.SetValue(PkeyCompositeEfx, origCompEfx, RegistryValueKind.MultiString);
                                    else if (!string.IsNullOrWhiteSpace(origSingleEfx)) fxKey.SetValue(PkeyFxEndpointClsid, origSingleEfx, RegistryValueKind.String);
                                }

                                if (hadMfxModes && origModes != null && origModes.Length > 0)
                                    fxKey.SetValue(PkeyMfxModes, origModes, RegistryValueKind.MultiString);
                                else if (!hadMfxModes)
                                    DeleteValueQuietly(fxKey, PkeyMfxModes);

                                if (hadDisableSysFx && origDisableSysFx.HasValue)
                                    fxKey.SetValue(PkeyDisableSysFx, origDisableSysFx.Value, RegistryValueKind.DWord);
                                else if (!hadDisableSysFx)
                                    DeleteValueQuietly(fxKey, PkeyDisableSysFx);

                                if (!hadFxAssociation)
                                    DeleteValueQuietly(fxKey, PkeyFxAssociation);
                            }
                        }
                    }

                    if (!hadFxKey)
                    {
                        using (var epKey = Registry.LocalMachine.OpenSubKey(endpointPath, true))
                        using (var fxAfter = Registry.LocalMachine.OpenSubKey(fxPath, false))
                        {
                            if (epKey != null && fxAfter != null && fxAfter.ValueCount == 0 && fxAfter.SubKeyCount == 0)
                                epKey.DeleteSubKey("FxProperties", false);
                        }
                    }
                }
            }

            try { Registry.LocalMachine.DeleteSubKeyTree(BackupRootPath + "\\" + guid, false); } catch { }
        }

        private static void SaveStructuredBackup(string guid, string fxPath, bool hadFxKey, bool bypassOem)
        {
            using (var bKey = Registry.LocalMachine.CreateSubKey(BackupRootPath + "\\" + guid))
            {
                if (bKey == null) return;
                bKey.SetValue("HadFxKey", hadFxKey ? 1 : 0, RegistryValueKind.DWord);
                bKey.SetValue("BypassOemMode", bypassOem ? 1 : 0, RegistryValueKind.DWord);

                if (!hadFxKey)
                {
                    bKey.SetValue("HadFxAssociation", 0, RegistryValueKind.DWord);
                    bKey.SetValue("HadMfxModes", 0, RegistryValueKind.DWord);
                    bKey.SetValue("HadDisableSysFx", 0, RegistryValueKind.DWord);
                    return;
                }

                using (var fxKey = Registry.LocalMachine.OpenSubKey(fxPath, false))
                {
                    if (fxKey == null) return;
                    bKey.SetValue("HadFxAssociation", fxKey.GetValue(PkeyFxAssociation) != null ? 1 : 0, RegistryValueKind.DWord);
                    bKey.SetValue("HadMfxModes", fxKey.GetValue(PkeyMfxModes) != null ? 1 : 0, RegistryValueKind.DWord);
                    bKey.SetValue("HadDisableSysFx", fxKey.GetValue(PkeyDisableSysFx) != null ? 1 : 0, RegistryValueKind.DWord);

                    CopyRegValue(fxKey, PkeyFxPreMixClsid, bKey, "OrigPreMixClsid");
                    CopyRegValue(fxKey, PkeyFxPostMixClsid, bKey, "OrigPostMixClsid");
                    CopyRegValue(fxKey, PkeyFxModeClsid, bKey, "OrigMfxClsid");
                    CopyRegValue(fxKey, PkeyCompositeMfx, bKey, "OrigCompositeMfx");
                    CopyRegValue(fxKey, PkeyFxStreamClsid, bKey, "OrigSfxClsid");
                    CopyRegValue(fxKey, PkeyCompositeSfx, bKey, "OrigCompositeSfx");
                    CopyRegValue(fxKey, PkeyFxEndpointClsid, bKey, "OrigEfxClsid");
                    CopyRegValue(fxKey, PkeyCompositeEfx, bKey, "OrigCompositeEfx");
                    CopyRegValue(fxKey, PkeyMfxModes, bKey, "OrigMfxModes");
                    CopyRegValue(fxKey, PkeyDisableSysFx, bKey, "OrigDisableSysFx");
                }
            }
        }

        private static int ReadInt(RegistryKey key, string name, int fallback)
        {
            object val = key.GetValue(name);
            return val is int ? (int)val : fallback;
        }

        private static void CopyRegValue(RegistryKey src, string srcName, RegistryKey dst, string dstName)
        {
            object val = src.GetValue(srcName);
            if (val == null) return;
            dst.SetValue(dstName, val, src.GetValueKind(srcName));
        }

        private static void InstallAndRegisterApoDll()
        {
            string dllPath = InstalledDllPath;
            string dllDir = Path.GetDirectoryName(dllPath);
            Directory.CreateDirectory(dllDir);
            HardenDirectoryAcl(dllDir);

            byte[] payload;
            using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedApoResourceName))
            {
                if (res != null)
                {
                    using (var ms = new MemoryStream())
                    {
                        res.CopyTo(ms);
                        payload = ms.ToArray();
                    }
                }
                else
                {
                    string beside = Path.Combine(Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath), "MicLockApo.dll");
                    if (!File.Exists(beside))
                        throw new FileNotFoundException("MicLockApo.dll payload not found.");
                    payload = File.ReadAllBytes(beside);
                }
            }

            bool needsWrite = !File.Exists(dllPath) || !BytesEqual(File.ReadAllBytes(dllPath), payload);
            if (needsWrite)
            {
                try
                {
                    File.WriteAllBytes(dllPath, payload);
                }
                catch (IOException)
                {
                    // DLL is locked by audiodg.exe; replace while Audiosrv is briefly stopped.
                    RestartAudioServiceWithAction(delegate { File.WriteAllBytes(dllPath, payload); });
                }
            }
            HardenFileAcl(dllPath);

            using (var clsidKey = Registry.LocalMachine.CreateSubKey(ClsidRegPath))
            {
                clsidKey.SetValue(null, "MicLock Software Boost APO", RegistryValueKind.String);
                using (var inproc = clsidKey.CreateSubKey("InprocServer32"))
                {
                    inproc.SetValue(null, dllPath, RegistryValueKind.String);
                    inproc.SetValue("ThreadingModel", "Both", RegistryValueKind.String);
                }
            }

            using (var apoKey = Registry.LocalMachine.CreateSubKey(ApoEngineRegPath))
            {
                apoKey.SetValue("FriendlyName", "MicLock Software Boost APO", RegistryValueKind.String);
                apoKey.SetValue("Copyright", "Copyright (c) 2026 President_AR", RegistryValueKind.String);
                apoKey.SetValue("MajorVersion", 2, RegistryValueKind.DWord);
                apoKey.SetValue("MinorVersion", 0, RegistryValueKind.DWord);
                apoKey.SetValue("Flags", 0x0000000F, RegistryValueKind.DWord);
                apoKey.SetValue("MinInputConnections", 1, RegistryValueKind.DWord);
                apoKey.SetValue("MaxInputConnections", 1, RegistryValueKind.DWord);
                apoKey.SetValue("MinOutputConnections", 1, RegistryValueKind.DWord);
                apoKey.SetValue("MaxOutputConnections", 1, RegistryValueKind.DWord);
                apoKey.SetValue("MaxInstances", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
                apoKey.SetValue("NumAPOInterfaces", 5, RegistryValueKind.DWord);
                apoKey.SetValue("APOInterface0", "{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}", RegistryValueKind.String);
                apoKey.SetValue("APOInterface1", "{0E5ED805-ABA6-49C3-8F9A-2B8C889C4FA8}", RegistryValueKind.String);
                apoKey.SetValue("APOInterface2", "{9E1D6A6D-DDBC-4E95-A4C7-AD64BA37846C}", RegistryValueKind.String);
                apoKey.SetValue("APOInterface3", "{5FA00F27-ADD6-499A-8A9D-6B98521FA75B}", RegistryValueKind.String);
                apoKey.SetValue("APOInterface4", "{BAFE99D2-7436-44CE-9E0E-4D89AFBFFF56}", RegistryValueKind.String);
            }
        }

        // Prevents non-admin users from replacing MicLockApo.dll loaded by audiodg.exe (LOCAL SERVICE / AppContainer).
        private static void HardenDirectoryAcl(string dirPath)
        {
            var sec = new DirectorySecurity();
            sec.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
            sec.SetAccessRuleProtection(true, false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            AddAppPackageReadRule(sec, inherit);
            Directory.SetAccessControl(dirPath, sec);
        }

        private static void HardenFileAcl(string filePath)
        {
            var sec = new FileSecurity();
            sec.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            AddAppPackageReadRule(sec, InheritanceFlags.None);
            File.SetAccessControl(filePath, sec);
        }

        private static void AddAppPackageReadRule(FileSystemSecurity sec, InheritanceFlags inherit)
        {
            foreach (string sddl in new[] { "S-1-15-2-1", "S-1-15-2-2" })
            {
                try
                {
                    var sid = new SecurityIdentifier(sddl);
                    sec.AddAccessRule(inherit == InheritanceFlags.None
                        ? new FileSystemAccessRule(sid, FileSystemRights.ReadAndExecute, AccessControlType.Allow)
                        : new FileSystemAccessRule(sid, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
                }
                catch { }
            }
        }

        private static void EnsureStateRootAcl()
        {
            using (var key = Registry.LocalMachine.CreateSubKey(StateRootPath))
            {
                if (key == null) return;
                var sec = key.GetAccessControl();
                var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
                var localServiceSid = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
                var rights = RegistryRights.ReadKey | RegistryRights.SetValue | RegistryRights.CreateSubKey | RegistryRights.Notify;
                sec.AddAccessRule(new RegistryAccessRule(usersSid, rights, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                sec.AddAccessRule(new RegistryAccessRule(localServiceSid, rights, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                key.SetAccessControl(sec);
            }
        }

        private static ulong ReadHeartbeat(string guid)
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(StateRootPath + "\\" + guid, false))
                {
                    if (key == null) return 0;
                    object val = key.GetValue("LastHeartbeat");
                    if (val is long) return unchecked((ulong)(long)val);
                }
            }
            catch { }
            return 0;
        }

        private static string ReadDiagStage(ulong sinceTicks)
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(StateRootPath, false))
                {
                    if (key == null) return null;
                    object tickObj = key.GetValue("LastStageTick");
                    ulong tick = tickObj is long ? unchecked((ulong)(long)tickObj) : 0;
                    if (tick < sinceTicks) return null;
                    return key.GetValue("LastStage") as string;
                }
            }
            catch { }
            return null;
        }

        private static void RestartAudioService()
        {
            RestartAudioServiceWithAction(null);
        }

        private static void RestartAudioServiceWithAction(Action whileStopped)
        {
            using (var sc = new ServiceController("Audiosrv"))
            {
                if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
                    sc.Stop();
                if (sc.Status != ServiceControllerStatus.Stopped)
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));

                if (whileStopped != null)
                {
                    Thread.Sleep(250);
                    whileStopped();
                }

                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            }
        }

        private static void GrantAdminsFullControl(string hklmSubPath)
        {
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            using (var takeKey = Registry.LocalMachine.OpenSubKey(hklmSubPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.TakeOwnership))
            {
                if (takeKey == null) return;
                var ownerSec = new RegistrySecurity();
                ownerSec.SetOwner(adminsSid);
                takeKey.SetAccessControl(ownerSec);
            }

            using (var aclKey = Registry.LocalMachine.OpenSubKey(hklmSubPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadPermissions | RegistryRights.ChangePermissions))
            {
                if (aclKey == null) return;
                var sec = aclKey.GetAccessControl();
                sec.AddAccessRule(new RegistryAccessRule(
                    adminsSid,
                    RegistryRights.FullControl,
                    InheritanceFlags.ContainerInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                aclKey.SetAccessControl(sec);
            }
        }

        private static bool ContainsClsid(string[] list, string target)
        {
            if (list == null) return false;
            foreach (string s in list)
                if (string.Equals(s, target, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void DeleteValueQuietly(RegistryKey key, string name)
        {
            try { if (key.GetValue(name) != null) key.DeleteValue(name, false); } catch { }
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static void EnablePrivilege(string privilegeName)
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out token))
                return;
            try
            {
                LUID luid;
                if (!LookupPrivilegeValue(null, privilegeName, out luid))
                    return;
                var tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Luid = luid,
                    Attributes = SePrivilegeEnabled
                };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                CloseHandle(token);
            }
        }

        private const uint TokenAdjustPrivileges = 0x0020;
        private const uint TokenQuery = 0x0008;
        private const uint SePrivilegeEnabled = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID Luid;
            public uint Attributes;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string lpSystemName, string lpName, out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(
            IntPtr tokenHandle, bool disableAllPrivileges, ref TOKEN_PRIVILEGES newState,
            uint bufferLength, IntPtr previousState, IntPtr returnLength);
    }
}
