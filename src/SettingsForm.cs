using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace BluetoothBatteryTray
{
    public sealed class SettingsForm : Form
    {
        sealed class DeviceItem
        {
            public string Address, Text;
            public override string ToString() { return Text; }
        }

        readonly Settings settings;
        readonly CheckedListBox deviceList = new CheckedListBox();
        readonly RadioButton perDevice = new RadioButton();
        readonly RadioButton single = new RadioButton();
        readonly CheckBox miniBar = new CheckBox();
        readonly NumericUpDown refresh = new NumericUpDown();
        readonly CheckBox notify = new CheckBox();
        readonly NumericUpDown threshold = new NumericUpDown();
        readonly CheckBox startup = new CheckBox();

        public SettingsForm(Settings settings, IList<BtDevice> devices)
        {
            this.settings = settings;
            Text = "Bluetooth Battery Tray settings";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Icon = SystemIcons.Application;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(14);

            var layout = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill
            };
            Controls.Add(layout);

            layout.Controls.Add(Heading("Devices to show"));
            deviceList.CheckOnClick = true;
            deviceList.IntegralHeight = false;
            deviceList.Size = new Size(Font.Height * 24, Font.Height * 7);
            AddDevices(devices);
            layout.Controls.Add(deviceList);

            layout.Controls.Add(Heading("Tray icons"));
            perDevice.Text = "One icon per device";
            single.Text = "One icon with the lowest battery; point at it to list all shown devices";
            perDevice.AutoSize = single.AutoSize = true;
            perDevice.Checked = settings.OneIconPerDevice;
            single.Checked = !settings.OneIconPerDevice;
            layout.Controls.Add(perDevice);
            layout.Controls.Add(single);
            var taskbarLink = new LinkLabel
            {
                Text = "Keep icons visible on the taskbar (opens Windows settings)",
                AutoSize = true,
                Margin = new Padding(3, 4, 3, 3)
            };
            taskbarLink.LinkClicked += delegate
            {
                Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true });
            };
            layout.Controls.Add(taskbarLink);

            layout.Controls.Add(Heading("Mini bar"));
            miniBar.Text = "Show a floating mini bar near the taskbar (drag to move)";
            miniBar.AutoSize = true;
            miniBar.Checked = settings.ShowMiniBar;
            layout.Controls.Add(miniBar);

            layout.Controls.Add(Heading("Updates and alerts"));
            refresh.Minimum = 10; refresh.Maximum = 3600; refresh.Increment = 10;
            refresh.Value = settings.RefreshSeconds;
            refresh.AccessibleName = "Refresh interval in seconds";
            layout.Controls.Add(Row(Caption("Refresh every"), refresh, Caption("seconds")));

            notify.Text = "Notify me when a device drops to";
            notify.AutoSize = true;
            notify.Checked = settings.NotifyWhenLow;
            threshold.Minimum = 1; threshold.Maximum = 99;
            threshold.Value = settings.LowThreshold;
            threshold.AccessibleName = "Low battery percentage";
            layout.Controls.Add(Row(notify, threshold, Caption("%")));

            startup.Text = "Start when I sign in to Windows";
            startup.AutoSize = true;
            startup.Checked = Startup.Enabled;
            layout.Controls.Add(startup);

            var save = new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            save.Click += delegate { Apply(); };
            FlowLayoutPanel buttons = Row(save, cancel);
            buttons.Margin = new Padding(0, 14, 0, 0);
            buttons.Anchor = AnchorStyles.Right;
            layout.Controls.Add(buttons);
            AcceptButton = save;
            CancelButton = cancel;
        }

        /// <summary>Adds devices that turned up while the window is open, keeping unsaved check marks.</summary>
        public void AddDevices(IList<BtDevice> devices)
        {
            foreach (BtDevice d in devices)
            {
                string text = TrayApp.Describe(d);
                int i = 0;
                while (i < deviceList.Items.Count && ((DeviceItem)deviceList.Items[i]).Address != d.Address) i++;
                if (i < deviceList.Items.Count)
                {
                    var item = (DeviceItem)deviceList.Items[i];
                    if (item.Text == text) continue;
                    item.Text = text;
                    deviceList.Items[i] = item;
                }
                else
                    deviceList.Items.Add(new DeviceItem { Address = d.Address, Text = text },
                        settings.IsVisible(d.Address));
            }
        }

        void Apply()
        {
            for (int i = 0; i < deviceList.Items.Count; i++)
                settings.SetVisible(((DeviceItem)deviceList.Items[i]).Address, deviceList.GetItemChecked(i));
            settings.OneIconPerDevice = perDevice.Checked;
            settings.ShowMiniBar = miniBar.Checked;
            settings.RefreshSeconds = (int)refresh.Value;
            settings.NotifyWhenLow = notify.Checked;
            settings.LowThreshold = (int)threshold.Value;
            settings.Save();
            try
            {
                if (startup.Checked != Startup.Enabled) Startup.Enabled = startup.Checked;
            }
            catch (Exception e)
            {
                MessageBox.Show(this, "Could not change the startup setting: " + e.Message, Text);
            }
        }

        Label Heading(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Font = new Font(Font, FontStyle.Bold),
                Margin = new Padding(0, 12, 0, 4)
            };
        }

        static Label Caption(string text)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
        }

        static FlowLayoutPanel Row(params Control[] controls)
        {
            var row = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Margin = new Padding(0)
            };
            foreach (Control c in controls)
            {
                if (c is NumericUpDown) c.Width = 60;
                c.Anchor = AnchorStyles.Left;
                row.Controls.Add(c);
            }
            return row;
        }
    }
}
