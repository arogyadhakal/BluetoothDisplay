using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Bluetooth Battery Tray")]
[assembly: AssemblyProduct("Bluetooth Battery Tray")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace BluetoothBatteryTray
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool demo = args.Contains("--demo");
            Func<List<BtDevice>> source = demo ? (Func<List<BtDevice>>)DemoDevices : BluetoothDevices.Read;

            // Prints what the app sees and exits. Pipe or redirect the output to read it.
            if (args.Contains("--list"))
            {
                foreach (BtDevice d in source())
                    Console.WriteLine("{0}\t{1}", d.Address, TrayApp.Describe(d));
                return 0;
            }

            int configIndex = Array.IndexOf(args, "--config");
            string configPath = configIndex >= 0 && configIndex + 1 < args.Length
                ? args[configIndex + 1] : Settings.DefaultPath;

            bool first;
            using (new Mutex(true, "BluetoothBatteryTray" + (demo ? ".Demo" : ""), out first))
            {
                if (!first) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var app = new TrayApp(Settings.Load(configPath), source);
                if (args.Contains("--settings")) app.OpenSettingsWhenReady();
                Application.Run(app);
            }
            return 0;
        }

        static List<BtDevice> DemoDevices()
        {
            return new List<BtDevice>
            {
                new BtDevice { Address = "000000000001", Name = "Demo headphones", Battery = 80, Connected = true },
                new BtDevice { Address = "000000000002", Name = "Demo keyboard", Battery = 100, Connected = true },
                new BtDevice { Address = "000000000003", Name = "Demo mouse", Battery = 15, Connected = true },
                new BtDevice { Address = "000000000004", Name = "Demo speaker", Connected = true },
                new BtDevice { Address = "000000000005", Name = "Demo disconnected", Battery = 50 }
            };
        }
    }

    public sealed class TrayApp : ApplicationContext
    {
        readonly Settings settings;
        readonly Func<List<BtDevice>> source;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Dictionary<string, NotifyIcon> icons = new Dictionary<string, NotifyIcon>();
        readonly HashSet<string> alerted = new HashSet<string>();
        List<BtDevice> connected = new List<BtDevice>();
        SettingsForm settingsForm;

        public TrayApp(Settings settings, Func<List<BtDevice>> source)
        {
            this.settings = settings;
            this.source = source;
            menu.Opening += delegate { connected = ReadConnected(); BuildMenu(); };
            // Icons are left alone while the menu is open: removing the icon that owns the menu closes it.
            menu.Closed += delegate { UpdateIcons(); };
            // Keep the menu open while device check marks are being clicked.
            menu.Closing += delegate(object sender, ToolStripDropDownClosingEventArgs e)
            {
                if (e.CloseReason != ToolStripDropDownCloseReason.ItemClicked) return;
                ToolStripItem hit = menu.GetItemAt(menu.PointToClient(Cursor.Position));
                e.Cancel = hit != null && hit.Tag is string;
            };
            timer.Tick += delegate { RefreshDevices(); };
            BuildMenu();
            RefreshDevices();
        }

        public static string Describe(BtDevice d)
        {
            return d.Name + ": " + (d.Battery.HasValue ? d.Battery + "%" : "battery not reported")
                + (d.Connected ? "" : " (not connected)");
        }

        void RefreshDevices()
        {
            timer.Interval = settings.RefreshSeconds * 1000;
            timer.Start();
            if (menu.Visible) return;
            connected = ReadConnected();
            UpdateIcons();
            NotifyLowBatteries();
        }

        List<BtDevice> ReadConnected() { return source().Where(d => d.Connected).ToList(); }

        void UpdateIcons()
        {
            List<BtDevice> shown = connected.Where(d => settings.IsVisible(d.Address)).ToList();
            var wanted = new Dictionary<string, Tuple<int?, string>>();

            if (settings.OneIconPerDevice)
            {
                foreach (BtDevice d in shown.Where(d => d.Battery.HasValue))
                    wanted[d.Address] = Tuple.Create(d.Battery, Describe(d));
            }
            else if (shown.Any(d => d.Battery.HasValue))
            {
                wanted["all"] = Tuple.Create(shown.Min(d => d.Battery),
                    string.Join("\n", shown.OrderBy(d => d.Battery ?? 101).Select(Describe)));
            }
            // Always keep one icon so the menu stays reachable.
            if (wanted.Count == 0)
            {
                string reason = connected.Count == 0 ? "No Bluetooth devices connected"
                    : shown.Count == 0 ? "All devices are hidden. Right-click to show them."
                    : string.Join("\n", shown.Select(Describe));
                wanted["none"] = Tuple.Create((int?)null, reason);
            }

            foreach (string key in icons.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
            {
                NotifyIcon old = icons[key];
                icons.Remove(key);
                old.Visible = false;
                IconPainter.Destroy(old.Icon);
                old.Dispose();
            }
            foreach (KeyValuePair<string, Tuple<int?, string>> entry in wanted)
            {
                NotifyIcon icon;
                if (!icons.TryGetValue(entry.Key, out icon))
                {
                    icons[entry.Key] = icon = new NotifyIcon { ContextMenuStrip = menu };
                    icon.MouseClick += OpenMenuOnLeftClick;
                }
                Icon previous = icon.Icon;
                icon.Icon = IconPainter.Draw(entry.Value.Item1, settings.LowThreshold);
                IconPainter.Destroy(previous);
                string text = entry.Value.Item2;
                icon.Text = text.Length <= 63 ? text : text.Substring(0, 60) + "...";
                icon.Visible = true;
            }
        }

        /// <summary>
        /// Windows opens the menu on right-click; this makes left-click do the same. NotifyIcon has no
        /// public way to open its menu so that it also closes when the user clicks elsewhere.
        /// </summary>
        static void OpenMenuOnLeftClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            MethodInfo show = typeof(NotifyIcon).GetMethod("ShowContextMenu",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (show != null) show.Invoke(sender, null);
        }

        void NotifyLowBatteries()
        {
            foreach (BtDevice d in connected.Where(d => d.Battery.HasValue))
            {
                if (d.Battery > settings.LowThreshold) alerted.Remove(d.Address);
                else if (settings.NotifyWhenLow && settings.IsVisible(d.Address) && alerted.Add(d.Address))
                {
                    NotifyIcon icon;
                    if (!icons.TryGetValue(d.Address, out icon)) icon = icons.Values.First();
                    icon.ShowBalloonTip(5000, "Low battery", d.Name + " is at " + d.Battery + "%", ToolTipIcon.Warning);
                }
            }
        }

        void BuildMenu()
        {
            while (menu.Items.Count > 0) menu.Items[0].Dispose();
            if (connected.Count == 0)
                menu.Items.Add(new ToolStripMenuItem("No Bluetooth devices connected") { Enabled = false });
            foreach (BtDevice d in connected)
            {
                string address = d.Address;
                // "&&" because a single ampersand marks a keyboard shortcut in menu text.
                var item = new ToolStripMenuItem(Describe(d).Replace("&", "&&"))
                {
                    Tag = address,
                    CheckOnClick = true,
                    Checked = settings.IsVisible(address)
                };
                item.CheckedChanged += delegate
                {
                    settings.SetVisible(address, item.Checked);
                    settings.Save();
                };
                menu.Items.Add(item);
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Settings...", null, delegate { OpenSettings(); });
            menu.Items.Add("Exit", null, delegate { ExitThread(); });
        }

        public void OpenSettingsWhenReady()
        {
            EventHandler open = null;
            open = delegate { Application.Idle -= open; OpenSettings(); };
            Application.Idle += open;
        }

        void OpenSettings()
        {
            if (settingsForm != null) { settingsForm.Activate(); return; }
            RefreshDevices();
            using (settingsForm = new SettingsForm(settings, connected))
            {
                settingsForm.ShowDialog();
            }
            settingsForm = null;
            RefreshDevices();
        }

        protected override void ExitThreadCore()
        {
            timer.Stop();
            foreach (NotifyIcon icon in icons.Values) { icon.Visible = false; icon.Dispose(); }
            icons.Clear();
            base.ExitThreadCore();
        }
    }

    static class IconPainter
    {
        public static Icon Draw(int? battery, int lowThreshold)
        {
            int size = SystemInformation.SmallIconSize.Width;
            bool lightTaskbar = IsTaskbarLight();
            Color color = !battery.HasValue ? Color.Gray
                : battery <= lowThreshold ? (lightTaskbar ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 120, 110))
                : lightTaskbar ? Color.Black : Color.White;
            string text = battery.HasValue ? battery.ToString() : "--";

            using (var bitmap = new Bitmap(size, size))
            using (Graphics g = Graphics.FromImage(bitmap))
            using (var path = new GraphicsPath())
            using (var family = new FontFamily("Segoe UI"))
            using (var brush = new SolidBrush(color))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                // Draw the digits as a shape, then scale it to fill the icon so it stays legible at 16px.
                path.AddString(text, family, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
                RectangleF box = path.GetBounds();
                float width = size, height = Math.Min(size * 0.8f, size * box.Height / box.Width * 1.25f);
                if (!battery.HasValue) height = size * 0.15f;
                using (var fit = new Matrix())
                {
                    fit.Translate(0, (size - height) / 2);
                    fit.Scale(width / box.Width, height / box.Height);
                    fit.Translate(-box.X, -box.Y);
                    path.Transform(fit);
                }
                g.FillPath(brush, path);
                return Icon.FromHandle(bitmap.GetHicon());
            }
        }

        /// <summary>Icons made from a handle do not free it themselves.</summary>
        public static void Destroy(Icon icon)
        {
            if (icon == null) return;
            DestroyIcon(icon.Handle);
            icon.Dispose();
        }

        static bool IsTaskbarLight()
        {
            object value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0);
            return value is int && (int)value == 1;
        }

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);
    }
}
