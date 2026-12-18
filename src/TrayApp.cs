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
        public static bool demo;   // made-up devices; leaves the real startup settings alone

        [STAThread]
        static int Main(string[] args)
        {
            demo = args.Contains("--demo");
            // "source" answers at once; "poll" may wait a while for a dozing mouse to wake up.
            Func<List<BtDevice>> source = demo ? (Func<List<BtDevice>>)DemoDevices : RealDevices;
            Action poll = demo ? (Action)delegate { } : LogitechDevices.Poll;

            // Prints what the app sees and exits. Pipe or redirect the output to read it.
            if (args.Contains("--list"))
            {
                poll();
                foreach (BtDevice d in source())
                    Console.WriteLine("{0}\t{1}", d.Address, TrayApp.Describe(d));
                return 0;
            }

            // Turns on starting with Windows and the keep-alive check without opening the app.
            if (args.Contains("--enable-startup")) { Startup.Enabled = true; return 0; }

            // The keep-alive check leaves the app closed if the user chose Exit; any other start clears that.
            bool keepAlive = args.Contains(Startup.KeepAliveArgument);
            if (keepAlive && Startup.ExitedByUser) return 0;
            if (!keepAlive && !demo) Startup.ExitedByUser = false;

            int configIndex = Array.IndexOf(args, "--config");
            string configPath = configIndex >= 0 && configIndex + 1 < args.Length
                ? args[configIndex + 1] : Settings.DefaultPath;

            bool first;
            using (new Mutex(true, "BluetoothBatteryTray" + (demo ? ".Demo" : ""), out first))
            {
                if (!first) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var app = new TrayApp(Settings.Load(configPath), source, poll);
                if (args.Contains("--settings")) app.OpenSettingsWhenReady();
                Application.Run(app);
            }
            return 0;
        }

        static List<BtDevice> RealDevices()
        {
            return BluetoothDevices.Read().Concat(LogitechDevices.Cached)
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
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
        readonly Action poll;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        // Reused, never replaced: Windows forgets that an icon was pinned to the taskbar if it is recreated.
        readonly List<NotifyIcon> icons = new List<NotifyIcon>();
        readonly HashSet<string> alerted = new HashSet<string>();
        List<BtDevice> connected = new List<BtDevice>();
        readonly HoverPanel hover = new HoverPanel();
        readonly SynchronizationContext ui;
        MiniBar miniBar;
        SettingsForm settingsForm;
        bool polling, exiting;

        public TrayApp(Settings settings, Func<List<BtDevice>> source, Action poll)
        {
            this.settings = settings;
            this.source = source;
            this.poll = poll;
            ui = SynchronizationContext.Current;    // installed by the controls created above
            menu.Opening += delegate { hover.HidePanel(); BuildMenu(); };
            // Icons are left alone while the menu is open: removing the icon that owns the menu closes it.
            menu.Closed += delegate { UpdateDisplays(); };
            // Windows Forms lets a tray menu slide behind the taskbar, so move it fully above.
            menu.Opened += delegate
            {
                menu.Location = BatteryPanel.Clamp(menu.Location, menu.Size, Screen.FromPoint(Cursor.Position).WorkingArea);
            };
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
            ThreadPool.QueueUserWorkItem(delegate { Publish(); });
            if (polling) return;
            polling = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { poll(); }
                catch (Exception) { /* try again next time */ }
                Publish();
                ui.Post(delegate { polling = false; }, null);
            });
        }

        /// <summary>Reads what is known now and hands it to the user interface. Runs in the background.</summary>
        void Publish()
        {
            try
            {
                List<BtDevice> found = source().Where(d => d.Connected).ToList();
                ui.Post(delegate { ShowDevices(found); }, null);
            }
            catch (Exception) { /* keep showing the last reading */ }
        }

        void ShowDevices(List<BtDevice> devices)
        {
            if (exiting) return;
            connected = devices;
            if (settingsForm != null) settingsForm.AddDevices(connected);
            if (menu.Visible) return;
            UpdateDisplays();
            NotifyLowBatteries();
        }

        void UpdateDisplays()
        {
            if (exiting) return;
            UpdateIcons();
            List<BtDevice> shown = connected.Where(d => settings.IsVisible(d.Address)).ToList();
            bool light = IconPainter.IsTaskbarLight();
            hover.SetDevices(shown, settings.LowThreshold, light);
            if (settings.ShowMiniBar)
            {
                if (miniBar == null) miniBar = new MiniBar(settings, menu);
                miniBar.SetDevices(shown, settings.LowThreshold, light);
                miniBar.Place();
            }
            else if (miniBar != null)
            {
                miniBar.Dispose();
                miniBar = null;
            }
        }

        void UpdateIcons()
        {
            List<BtDevice> shown = connected.Where(d => settings.IsVisible(d.Address)).ToList();
            var wanted = new List<Tuple<int?, string>>();

            if (settings.OneIconPerDevice)
            {
                foreach (BtDevice d in shown.Where(d => d.Battery.HasValue))
                    wanted.Add(Tuple.Create(d.Battery, Describe(d)));
            }
            else if (shown.Any(d => d.Battery.HasValue))
            {
                wanted.Add(Tuple.Create(shown.Min(d => d.Battery),
                    string.Join("\n", shown.OrderBy(d => d.Battery ?? 101).Select(Describe))));
            }
            // Always keep one icon so the menu stays reachable.
            if (wanted.Count == 0)
            {
                string reason = connected.Count == 0 ? "No devices found"
                    : shown.Count == 0 ? "All devices are hidden. Right-click to show them."
                    : string.Join("\n", shown.Select(Describe));
                wanted.Add(Tuple.Create((int?)null, reason));
            }

            for (int i = wanted.Count; i < icons.Count; i++)
            {
                icons[i].Visible = false;
                icons[i].Tag = null;
            }
            bool lightTaskbar = IconPainter.IsTaskbarLight();
            for (int i = 0; i < wanted.Count; i++)
            {
                // Batteries change rarely, so most refreshes have nothing to redraw.
                string look = wanted[i] + "|" + settings.LowThreshold + "|" + lightTaskbar + "|" + settings.OneIconPerDevice;
                if (i == icons.Count)
                {
                    var added = new NotifyIcon { ContextMenuStrip = menu };
                    added.MouseClick += OpenMenuOnLeftClick;
                    added.MouseMove += delegate { if (!settings.OneIconPerDevice && !menu.Visible) hover.PointerOnIcon(); };
                    icons.Add(added);
                }
                NotifyIcon icon = icons[i];
                if (look.Equals(icon.Tag)) continue;
                Icon previous = icon.Icon;
                icon.Icon = IconPainter.Draw(wanted[i].Item1, settings.LowThreshold, lightTaskbar);
                IconPainter.Destroy(previous);
                string text = wanted[i].Item2;
                // With a single icon the hover list replaces the standard tooltip, which is slow and short.
                icon.Text = !settings.OneIconPerDevice ? "" : text.Length <= 63 ? text : text.Substring(0, 60) + "...";
                icon.Visible = true;
                icon.Tag = look;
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
                    icons[0].ShowBalloonTip(5000, "Low battery", d.Name + " is at " + d.Battery + "%", ToolTipIcon.Warning);
                }
            }
        }

        void BuildMenu()
        {
            while (menu.Items.Count > 0) menu.Items[0].Dispose();
            if (connected.Count == 0)
                menu.Items.Add(new ToolStripMenuItem("No devices found") { Enabled = false });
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
            // Posted so the menu finishes handling the click before the window starts taking input.
            menu.Items.Add("Settings...", null, delegate { ui.Post(delegate { OpenSettings(); }, null); });
            menu.Items.Add("Exit", null, delegate
            {
                if (!Program.demo) Startup.ExitedByUser = true;
                ExitThread();
            });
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
            UpdateDisplays();
            RefreshDevices();
        }

        protected override void ExitThreadCore()
        {
            exiting = true;
            timer.Stop();
            hover.Dispose();
            if (miniBar != null) miniBar.Dispose();
            foreach (NotifyIcon icon in icons) { icon.Visible = false; icon.Dispose(); }
            icons.Clear();
            base.ExitThreadCore();
        }
    }

    static class IconPainter
    {
        public static Color LowColor(bool light)
        {
            return light ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 120, 110);
        }

        public static Icon Draw(int? battery, int lowThreshold, bool lightTaskbar)
        {
            int size = SystemInformation.SmallIconSize.Width;
            Color color = !battery.HasValue ? Color.Gray
                : battery <= lowThreshold ? LowColor(lightTaskbar)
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

        public static bool IsTaskbarLight()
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
