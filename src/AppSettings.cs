using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Microsoft.Win32;

namespace MicLock
{
    [DataContract]
    public sealed class EndpointBoostEntry
    {
        [DataMember] public string EndpointGuid { get; set; }
        [DataMember] public float SoftwareBoostDb { get; set; }
        [DataMember] public bool SoftLimiterEnabled { get; set; }
    }

    [DataContract]
    public sealed class AppSettings
    {
        private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "MicLock";
        private static readonly DataContractJsonSerializer Serializer = new DataContractJsonSerializer(typeof(AppSettings));

        [DataMember] public string DeviceId { get; set; }
        [DataMember] public int TargetVolumePercent { get; set; }
        [DataMember] public bool HasTargetBoostDb { get; set; }
        [DataMember] public float TargetBoostDb { get; set; }
        [DataMember] public bool LockVolumeEnabled { get; set; }
        [DataMember] public bool LockBoostEnabled { get; set; }
        [DataMember] public bool StartWithWindows { get; set; }
        [DataMember] public float SoftwareBoostDb { get; set; }
        [DataMember] public bool SoftLimiterEnabled { get; set; }
        [DataMember] public bool LockHardwareAgc { get; set; }
        [DataMember] public bool TargetHardwareAgcEnabled { get; set; }
        [DataMember] public List<EndpointBoostEntry> EndpointBoosts { get; set; }

        public AppSettings()
        {
            ApplyDefaults();
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            ApplyDefaults();
        }

        private void ApplyDefaults()
        {
            DeviceId = string.Empty; // Empty = Default Recording Device
            TargetVolumePercent = 100;
            HasTargetBoostDb = false;
            TargetBoostDb = 0f;
            LockVolumeEnabled = true;
            LockBoostEnabled = true;
            StartWithWindows = true;
            SoftwareBoostDb = 0f;
            SoftLimiterEnabled = true;
            LockHardwareAgc = false;
            TargetHardwareAgcEnabled = false;
            EndpointBoosts = new List<EndpointBoostEntry>();
        }

        public void GetSoftwareBoost(string deviceId, out float boostDb, out bool softLimiter)
        {
            string guid = ExtractEndpointGuid(deviceId);
            if (EndpointBoosts != null)
            {
                for (int i = 0; i < EndpointBoosts.Count; i++)
                {
                    var e = EndpointBoosts[i];
                    if (e != null && string.Equals(e.EndpointGuid, guid, StringComparison.OrdinalIgnoreCase))
                    {
                        boostDb = Math.Max(0f, Math.Min(30f, e.SoftwareBoostDb));
                        softLimiter = e.SoftLimiterEnabled;
                        return;
                    }
                }
            }
            boostDb = 0f;
            softLimiter = true;
        }

        public void SetSoftwareBoost(string deviceId, float boostDb, bool softLimiter)
        {
            string guid = ExtractEndpointGuid(deviceId);
            float clamped = Math.Max(0f, Math.Min(30f, boostDb));
            if (EndpointBoosts == null)
                EndpointBoosts = new List<EndpointBoostEntry>();

            for (int i = 0; i < EndpointBoosts.Count; i++)
            {
                var e = EndpointBoosts[i];
                if (e != null && string.Equals(e.EndpointGuid, guid, StringComparison.OrdinalIgnoreCase))
                {
                    e.SoftwareBoostDb = clamped;
                    e.SoftLimiterEnabled = softLimiter;
                    return;
                }
            }

            EndpointBoosts.Add(new EndpointBoostEntry
            {
                EndpointGuid = guid,
                SoftwareBoostDb = clamped,
                SoftLimiterEnabled = softLimiter
            });
        }

        public static string ExtractEndpointGuid(string deviceId)
        {
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                int sep = deviceId.IndexOf("}.{", StringComparison.Ordinal);
                int start = sep >= 0 ? sep + 2 : deviceId.IndexOf('{');
                if (start >= 0)
                {
                    int end = deviceId.IndexOf('}', start);
                    if (end > start)
                        return deviceId.Substring(start, end - start + 1).ToLowerInvariant();
                }
            }
            return "default";
        }

        public static string SettingsDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "MicLock");
            }
        }

        public static string SettingsFilePath
        {
            get { return Path.Combine(SettingsDirectory, "settings.json"); }
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    using (var fs = File.OpenRead(SettingsFilePath))
                    {
                        var loaded = Serializer.ReadObject(fs) as AppSettings;
                        if (loaded != null)
                        {
                            loaded.TargetVolumePercent = Math.Max(0, Math.Min(100, loaded.TargetVolumePercent));
                            loaded.SoftwareBoostDb = Math.Max(0f, Math.Min(30f, loaded.SoftwareBoostDb));
                            if (loaded.EndpointBoosts == null)
                                loaded.EndpointBoosts = new List<EndpointBoostEntry>();
                            return loaded;
                        }
                    }
                }
            }
            catch { }
            return new AppSettings();
        }

        public void Save()
        {
            Directory.CreateDirectory(SettingsDirectory);
            string tempPath = SettingsFilePath + ".tmp";
            using (var fs = File.Create(tempPath))
                Serializer.WriteObject(fs, this);

            if (File.Exists(SettingsFilePath))
                File.Replace(tempPath, SettingsFilePath, null);
            else
                File.Move(tempPath, SettingsFilePath);
        }

        public static void SetStartupEnabled(bool enabled, string exePath)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, true))
                {
                    if (key == null) return;
                    if (enabled)
                    {
                        string desired = "\"" + exePath + "\" --minimized";
                        if (!string.Equals(key.GetValue(RunValueName) as string, desired, StringComparison.Ordinal))
                            key.SetValue(RunValueName, desired);
                    }
                    else if (key.GetValue(RunValueName) != null)
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch { }
        }
    }
}
