using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Microsoft.Win32;

namespace MicLock
{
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

        public AppSettings()
        {
            DeviceId = string.Empty; // Empty = Default Recording Device
            TargetVolumePercent = 100;
            HasTargetBoostDb = false;
            TargetBoostDb = 0f;
            LockVolumeEnabled = true;
            LockBoostEnabled = true;
            StartWithWindows = true;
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
