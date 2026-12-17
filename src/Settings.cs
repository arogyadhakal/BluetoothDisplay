using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BluetoothBatteryTray
{
    public sealed class Settings
    {
        public List<string> HiddenDevices = new List<string>();
        // One icon per device, or else a single icon with the lowest battery and a list on hover.
        public bool OneIconPerDevice = true;
        public int RefreshSeconds = 60;
        public bool NotifyWhenLow = true;
        public int LowThreshold = 20;
        public bool ShowMiniBar = false;
        public int? BarRight, BarBottom;    // where the mini bar was dragged to; null for the default spot

        string path;

        public static string DefaultPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "BluetoothBatteryTray", "settings.json");
            }
        }

        public static Settings Load(string path)
        {
            Settings settings = null;
            try
            {
                if (File.Exists(path))
                    settings = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path));
            }
            catch (Exception) { /* unreadable or corrupt file: fall back to defaults */ }

            settings = settings ?? new Settings();
            settings.path = path;
            settings.HiddenDevices = settings.HiddenDevices ?? new List<string>();
            settings.RefreshSeconds = Math.Max(10, Math.Min(3600, settings.RefreshSeconds));
            settings.LowThreshold = Math.Max(1, Math.Min(99, settings.LowThreshold));
            return settings;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                File.WriteAllText(path, new JavaScriptSerializer().Serialize(this));
            }
            catch (Exception e)
            {
                MessageBox.Show("Could not save settings: " + e.Message, "Bluetooth Battery Tray",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        public bool IsVisible(string address) { return !HiddenDevices.Contains(address); }

        public void SetVisible(string address, bool visible)
        {
            HiddenDevices.Remove(address);
            if (!visible) HiddenDevices.Add(address);
        }
    }

    /// <summary>"Start with Windows", stored in the current user's Run key.</summary>
    public static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "BluetoothBatteryTray";

        static string Command { get { return "\"" + Application.ExecutablePath + "\""; } }

        public static bool Enabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && string.Equals(key.GetValue(ValueName) as string, Command,
                        StringComparison.OrdinalIgnoreCase);
            }
            set
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue(ValueName, Command);
                    else key.DeleteValue(ValueName, false);
                }
            }
        }
    }
}
