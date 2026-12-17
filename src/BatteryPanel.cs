using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BluetoothBatteryTray
{
    /// <summary>A small always-on-top list of batteries that never takes focus. Repaints only on change.</summary>
    public class BatteryPanel : Form
    {
        struct Row { public string Name, Value; public bool Low; }

        readonly bool horizontal;
        List<Row> rows = new List<Row>();
        string look;
        bool light;

        public BatteryPanel(bool horizontal)
        {
            this.horizontal = horizontal;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            Font = SystemFonts.MessageBoxFont;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008;  // no activate, tool window, topmost
                return p;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2;
            try { DwmSetWindowAttribute(Handle, 33, ref round, 4); }    // rounded corners, Windows 11 only
            catch (Exception) { }
        }

        int Gap { get { return Font.Height / 2; } }
        int MaxName { get { return Font.Height * (horizontal ? 9 : 18); } }

        /// <summary>Returns true when the content changed.</summary>
        public bool SetDevices(IList<BtDevice> devices, int lowThreshold, bool lightTheme)
        {
            string newLook = lightTheme + "|" + lowThreshold + "|" + string.Join("|", devices.Select(TrayApp.Describe));
            if (newLook == look) return false;
            look = newLook;
            light = lightTheme;
            rows = devices.Select(d => new Row
            {
                Name = d.Name,
                Value = d.Battery.HasValue ? d.Battery + "%" : "--",
                Low = d.Battery <= lowThreshold
            }).ToList();
            if (rows.Count == 0) rows.Add(new Row { Name = "No devices to show", Value = "" });

            int line = Font.Height + Gap;
            if (horizontal)
                ClientSize = new Size(rows.Sum(r => NameWidth(r) + ValueWidth(r) + Gap * 3), line + Gap);
            else
                ClientSize = new Size(rows.Max(r => NameWidth(r)) + rows.Max(r => ValueWidth(r)) + Gap * 4,
                    line * rows.Count + Gap);
            Invalidate();
            return true;
        }

        int NameWidth(Row r) { return Math.Min(MaxName, TextRenderer.MeasureText(r.Name, Font).Width); }
        int ValueWidth(Row r) { return r.Value == "" ? 0 : TextRenderer.MeasureText(r.Value, Font).Width; }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(light ? Color.FromArgb(243, 243, 243) : Color.FromArgb(32, 32, 32));
            Color normal = light ? Color.Black : Color.White;
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            int line = Font.Height + Gap, x = Gap, y = Gap / 2;
            foreach (Row r in rows)
            {
                int nameWidth = NameWidth(r), valueWidth = ValueWidth(r);
                int valueX = horizontal ? x + nameWidth + Gap / 2 : ClientSize.Width - Gap - valueWidth;
                TextRenderer.DrawText(e.Graphics, r.Name, Font, new Rectangle(x, y, nameWidth, line), normal, flags);
                TextRenderer.DrawText(e.Graphics, r.Value, Font, new Rectangle(valueX, y, valueWidth, line),
                    r.Low ? IconPainter.LowColor(light) : normal, flags);
                if (horizontal) x += nameWidth + valueWidth + Gap * 3;
                else y += line;
            }
        }

        public static Point Clamp(Point location, Size size, Rectangle area)
        {
            return new Point(
                Math.Max(area.Left, Math.Min(location.X, area.Right - size.Width)),
                Math.Max(area.Top, Math.Min(location.Y, area.Bottom - size.Height)));
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }

    /// <summary>Shown while the pointer rests on a tray icon.</summary>
    public sealed class HoverPanel : BatteryPanel
    {
        readonly Timer watch = new Timer { Interval = 150 };    // runs only while the panel is visible
        Point lastOnIcon;

        public HoverPanel() : base(false)
        {
            watch.Tick += delegate { if (Cursor.Position != lastOnIcon) HidePanel(); };
        }

        /// <summary>Call on every mouse move over an icon. Windows reports no "mouse left" for tray icons.</summary>
        public void PointerOnIcon()
        {
            lastOnIcon = Cursor.Position;
            if (Visible) return;
            PlaceAboveIcon();
            Show();
            BringToFront();
            watch.Start();
        }

        void PlaceAboveIcon()
        {
            Point wanted = new Point(lastOnIcon.X - Width / 2, lastOnIcon.Y - Height - Font.Height * 3 / 2);
            Location = Clamp(wanted, Size, Screen.FromPoint(lastOnIcon).WorkingArea);
        }

        // A device can turn up while the list is open.
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Visible) PlaceAboveIcon();
        }

        public void HidePanel() { watch.Stop(); Hide(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) watch.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>The optional floating strip near the taskbar. Drag to move, right-click for the menu.</summary>
    public sealed class MiniBar : BatteryPanel
    {
        const int AppBarMessage = 0x8000 + 1, FullScreenNotification = 2;

        readonly Settings settings;
        readonly ContextMenuStrip menu;
        Point? grab;
        Point start;
        bool fullScreen;

        public MiniBar(Settings settings, ContextMenuStrip menu) : base(true)
        {
            this.settings = settings;
            this.menu = menu;
        }

        /// <summary>The bar is anchored by its bottom right corner so it grows to the left.</summary>
        public void Place()
        {
            if (grab.HasValue) return;
            Rectangle home = Screen.PrimaryScreen.WorkingArea;
            int right = settings.BarRight ?? home.Right - Font.Height / 2;
            int bottom = settings.BarBottom ?? home.Bottom - Font.Height / 2;
            Rectangle area = Screen.FromPoint(new Point(right - 1, bottom - 1)).WorkingArea;
            Point target = Clamp(new Point(right - Width, bottom - Height), Size, area);
            if (Location != target) Location = target;
            if (!Visible && !fullScreen) Show();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            grab = e.Location;
            start = Location;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (grab.HasValue)
                Location = new Point(Cursor.Position.X - grab.Value.X, Cursor.Position.Y - grab.Value.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && grab.HasValue)
            {
                grab = null;
                if (Location == start) return;
                settings.BarRight = Right;
                settings.BarBottom = Bottom;
                settings.Save();
                Place();
            }
            else if (e.Button == MouseButtons.Right)
            {
                SetForegroundWindow(Handle);    // without focus the menu would not close on an outside click
                menu.Show(Cursor.Position);
            }
        }

        // Registering as an app bar (without reserving space) makes Windows say when a full screen game
        // or video starts and ends, so the bar can step aside without polling.
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppBarData data = NewData();
            data.Callback = AppBarMessage;
            SHAppBarMessage(0, ref data);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            AppBarData data = NewData();
            SHAppBarMessage(1, ref data);
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == AppBarMessage && m.WParam.ToInt64() == FullScreenNotification)
            {
                fullScreen = m.LParam != IntPtr.Zero;
                Visible = !fullScreen;
            }
            base.WndProc(ref m);
        }

        AppBarData NewData()
        {
            return new AppBarData { Size = Marshal.SizeOf(typeof(AppBarData)), Window = Handle };
        }

        [StructLayout(LayoutKind.Sequential)]
        struct AppBarData
        {
            public int Size;
            public IntPtr Window;
            public int Callback, Edge, Left, Top, Right, Bottom;
            public IntPtr Param;
        }

        [DllImport("shell32.dll")]
        static extern IntPtr SHAppBarMessage(int message, ref AppBarData data);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr window);
    }
}
