using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security;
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

    /// <summary>
    /// "Start with Windows and keep running": a Run entry starts the app at sign-in, and a scheduled task
    /// starts it again every 5 minutes if it has stopped for any reason other than the user choosing Exit.
    /// A start while it is already running ends at once, so the check costs almost nothing.
    /// </summary>
    public static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "BluetoothBatteryTray";
        public const string KeepAliveArgument = "--keep-alive";

        static string Command { get { return "\"" + Application.ExecutablePath + "\""; } }

        static string ExitedFlag
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Name, "exited-by-user");
            }
        }

        /// <summary>Remembers that the user chose Exit, so the keep-alive check leaves the app closed.</summary>
        public static bool ExitedByUser
        {
            get { return File.Exists(ExitedFlag); }
            set
            {
                try
                {
                    if (!value) { File.Delete(ExitedFlag); return; }
                    Directory.CreateDirectory(Path.GetDirectoryName(ExitedFlag));
                    File.WriteAllText(ExitedFlag, DateTime.Now.ToString("o"));
                }
                catch (Exception) { }
            }
        }

        public static bool Enabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                    if (key == null || !string.Equals(key.GetValue(Name) as string, Command,
                        StringComparison.OrdinalIgnoreCase)) return false;
                return Schtasks("/Query /TN \"" + Name + "\"") == 0;
            }
            set
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue(Name, Command);
                    else key.DeleteValue(Name, false);
                }
                if (!value)
                {
                    Schtasks("/Delete /F /TN \"" + Name + "\"");
                    return;
                }
                string xml = Path.Combine(Path.GetTempPath(), Name + "-task.xml");
                File.WriteAllText(xml, TaskXml(), System.Text.Encoding.Unicode);
                try
                {
                    if (Schtasks("/Create /F /TN \"" + Name + "\" /XML \"" + xml + "\"") != 0)
                        throw new InvalidOperationException("Windows Task Scheduler refused the keep-alive task.");
                }
                finally { File.Delete(xml); }
            }
        }

        static string TaskXml()
        {
            string start = DateTime.Now.AddMinutes(1).ToString("yyyy-MM-dd'T'HH:mm:ss");
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n" +
                "  <RegistrationInfo><Description>Restarts Bluetooth Battery Tray if it stopped.</Description></RegistrationInfo>\n" +
                "  <Triggers><TimeTrigger><StartBoundary>" + start + "</StartBoundary>" +
                "<Repetition><Interval>PT5M</Interval></Repetition><Enabled>true</Enabled></TimeTrigger></Triggers>\n" +
                "  <Principals><Principal id=\"Author\"><LogonType>InteractiveToken</LogonType>" +
                "<RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\n" +
                "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable>" +
                "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>7</Priority></Settings>\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(Application.ExecutablePath) +
                "</Command><Arguments>" + KeepAliveArgument + "</Arguments></Exec></Actions>\n" +
                "</Task>\n";
        }

        static int Schtasks(string arguments)
        {
            var info = new ProcessStartInfo("schtasks.exe", arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (Process p = Process.Start(info))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode;
            }
        }
    }
}