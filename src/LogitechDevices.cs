using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace BluetoothBatteryTray
{
    /// <summary>
    /// Reads batteries of Logitech devices behind a USB receiver (Lightspeed, Unifying, Bolt) or on a
    /// USB cable. Windows does not know these levels, so the device is asked directly with Logitech's
    /// HID++ 2.0 protocol. Feature numbers and the voltage curve follow the open source Solaar project.
    /// </summary>
    public static class LogitechDevices
    {
        // Asking uses the mouse's radio, so do it far less often than the Windows lookup.
        static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);
        // A sleeping mouse does not answer. Keep its last level for a while instead of dropping it.
        static readonly TimeSpan KeepSilentDevice = TimeSpan.FromMinutes(30);

        sealed class Known { public BtDevice Device; public string Receiver; public DateTime Seen; }

        static readonly Dictionary<string, Known> known = new Dictionary<string, Known>();
        static DateTime lastPoll = DateTime.MinValue;
        static string lastReceivers = "";

        /// <summary>What is already known, without asking any device.</summary>
        public static List<BtDevice> Cached { get { return known.Values.Select(k => k.Device).ToList(); } }

        /// <summary>
        /// Asks the devices when it is time to. Can take several seconds if one is asleep.
        /// Not thread safe; the app only runs one refresh at a time.
        /// </summary>
        public static List<BtDevice> Read()
        {
            Dictionary<string, List<string>> receivers = FindReceivers();
            string receiverList = string.Join("|", receivers.Keys.OrderBy(k => k));
            DateTime now = DateTime.UtcNow;

            bool allAnswered = known.Count > 0 && known.Values.All(k => k.Seen == lastPoll);
            if (receiverList != lastReceivers || !allAnswered || now - lastPoll >= PollInterval)
            {
                lastReceivers = receiverList;
                lastPoll = now;
                foreach (KeyValuePair<string, List<string>> receiver in receivers)
                    foreach (BtDevice device in Query(receiver.Value))
                        known[device.Address] = new Known { Device = device, Receiver = receiver.Key, Seen = now };
            }
            foreach (string key in known.Keys.ToList())
                if (!receivers.ContainsKey(known[key].Receiver) || now - known[key].Seen > KeepSilentDevice)
                    known.Remove(key);
            return Cached;
        }

        /// <summary>Logitech USB interfaces, with the HID collections of one interface grouped together.</summary>
        static Dictionary<string, List<string>> FindReceivers()
        {
            var groups = new Dictionary<string, List<string>>();
            Guid hid = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
            uint length;
            if (CM_Get_Device_Interface_List_SizeW(out length, ref hid, null, 0) != 0 || length < 2) return groups;
            var buffer = new char[length];
            if (CM_Get_Device_Interface_ListW(ref hid, null, buffer, length, 0) != 0) return groups;

            foreach (string path in new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                Match m = Regex.Match(path, @"#(vid_046d&pid_[^#]*)&col\d+#([^#]+)&[0-9a-f]{4}#", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string key = (m.Groups[1].Value + "#" + m.Groups[2].Value).ToLowerInvariant();
                if (!groups.ContainsKey(key)) groups[key] = new List<string>();
                groups[key].Add(path);
            }
            return groups;
        }

        static List<BtDevice> Query(List<string> paths)
        {
            var found = new List<BtDevice>();
            using (var channel = new HidppChannel(paths))
            {
                if (!channel.IsOpen) return found;
                // 0xFF is a device on its own cable; 1 to 6 are the pairing slots of a receiver.
                BtDevice direct = ReadDevice(channel, 0xFF);
                if (direct != null) { found.Add(direct); return found; }
                for (byte slot = 1; slot <= 6; slot++)
                {
                    BtDevice device = ReadDevice(channel, slot);
                    if (device != null) found.Add(device);
                }
            }
            return found;
        }

        static BtDevice ReadDevice(HidppChannel channel, byte index)
        {
            // The first question often only wakes a dozing mouse, so ask a second time.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try { return AskDevice(channel, index); }
                catch (TimeoutException) { }
            }
            return null;    // asleep, out of range or unplugged
        }

        static BtDevice AskDevice(HidppChannel channel, byte index)
        {
            // Every HID++ 2.0 device has the device information feature; a refusal means nobody is there.
            byte infoFeature = channel.FeatureIndex(index, 0x0003);
            if (infoFeature == 0) return null;
            int? battery = ReadBattery(channel, index);
            if (!battery.HasValue) return null;

            byte[] info = channel.Request(index, infoFeature, 0);
            string unit = info == null ? "" : BitConverter.ToString(info, 1, 4).Replace("-", "");
            return new BtDevice
            {
                Address = "LOGI-" + (unit.Trim('0').Length > 0 ? unit : "SLOT" + index),
                Name = ReadName(channel, index) ?? "Logitech device",
                Battery = battery,
                Connected = true
            };
        }

        static int? ReadBattery(HidppChannel channel, byte index)
        {
            byte feature = channel.FeatureIndex(index, 0x1004);     // unified battery
            if (feature != 0)
            {
                byte[] r = channel.Request(index, feature, 1);
                if (r == null) return null;
                if (r[0] > 0) return Math.Min((int)r[0], 100);
                return (r[1] & 8) != 0 ? 90 : (r[1] & 4) != 0 ? 50 : (r[1] & 2) != 0 ? 20 : 5;
            }
            feature = channel.FeatureIndex(index, 0x1000);          // battery level
            if (feature != 0)
            {
                byte[] r = channel.Request(index, feature, 0);
                return r == null || r[0] == 0 || r[0] > 100 ? (int?)null : r[0];
            }
            feature = channel.FeatureIndex(index, 0x1001);          // battery voltage
            if (feature != 0)
            {
                byte[] r = channel.Request(index, feature, 0);
                return r == null ? (int?)null : PercentFromMillivolts(r[0] << 8 | r[1]);
            }
            return null;
        }

        static string ReadName(HidppChannel channel, byte index)
        {
            byte feature = channel.FeatureIndex(index, 0x0005);
            byte[] r = feature == 0 ? null : channel.Request(index, feature, 0);
            if (r == null) return null;
            int length = r[0];
            var name = new StringBuilder();
            while (name.Length < length)
            {
                r = channel.Request(index, feature, 1, (byte)name.Length);
                if (r == null) return null;
                name.Append(Encoding.ASCII.GetString(r, 0, Math.Min(r.Length, length - name.Length)));
            }
            string text = name.ToString().Trim('\0', ' ');
            return text.Length == 0 ? null : text;
        }

        static readonly int[,] VoltageCurve =
        {
            { 4186, 100 }, { 4067, 90 }, { 3989, 80 }, { 3922, 70 }, { 3859, 60 }, { 3811, 50 }, { 3778, 40 },
            { 3751, 30 }, { 3717, 20 }, { 3671, 10 }, { 3646, 5 }, { 3579, 2 }, { 3500, 0 }
        };

        public static int PercentFromMillivolts(int mv)
        {
            if (mv >= VoltageCurve[0, 0]) return 100;
            for (int i = 1; i < VoltageCurve.GetLength(0); i++)
            {
                int low = VoltageCurve[i, 0], high = VoltageCurve[i - 1, 0];
                if (mv < low) continue;
                int from = VoltageCurve[i, 1], to = VoltageCurve[i - 1, 1];
                return (int)Math.Round(from + (to - from) * (mv - low) / (double)(high - low));
            }
            return 0;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern uint CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid guid, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern uint CM_Get_Device_Interface_ListW(ref Guid guid, string id, [Out] char[] buffer, uint length, uint flags);
    }

    /// <summary>Request and reply over the vendor HID collections of one Logitech interface.</summary>
    sealed class HidppChannel : IDisposable
    {
        const byte LongReport = 0x11;
        const int LongLength = 20;
        const int TimeoutMs = 1500;     // a dozing mouse can take most of a second to wake up and answer

        readonly List<FileStream> streams = new List<FileStream>();
        readonly BlockingCollection<byte[]> replies = new BlockingCollection<byte[]>();
        FileStream writer;
        int softwareId;

        public bool IsOpen { get { return writer != null; } }

        public HidppChannel(IEnumerable<string> paths)
        {
            foreach (string path in paths)
            {
                SafeFileHandle handle = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
                if (handle.IsInvalid) { handle.Dispose(); continue; }
                HidCaps caps;
                // Short (7 byte) and long (20 byte) HID++ collections. Errors may come back on the short one.
                if (!TryGetCaps(handle, out caps) || caps.UsagePage != 0xFF00
                    || (caps.InputLength != 7 && caps.InputLength != LongLength))
                {
                    handle.Dispose();
                    continue;
                }
                var stream = new FileStream(handle, FileAccess.ReadWrite, caps.InputLength, true);
                streams.Add(stream);
                if (caps.OutputLength == LongLength) writer = stream;
                Listen(stream, caps.InputLength);
            }
        }

        async void Listen(FileStream stream, int length)
        {
            try
            {
                while (true)
                {
                    var buffer = new byte[length];
                    if (await stream.ReadAsync(buffer, 0, length).ConfigureAwait(false) < 7) return;
                    replies.Add(buffer);
                }
            }
            catch (Exception) { /* closed or unplugged */ }
        }

        public byte FeatureIndex(byte device, int feature)
        {
            byte[] reply = Request(device, 0, 0, (byte)(feature >> 8), (byte)feature);
            return reply == null ? (byte)0 : reply[0];
        }

        /// <summary>Returns the reply's parameters, or null when refused. Throws TimeoutException on silence.</summary>
        public byte[] Request(byte device, byte feature, byte function, params byte[] parameters)
        {
            // The low four bits are echoed back. A new value per request keeps a late reply to an earlier
            // question, or a reply meant for other Logitech software, from being taken for this one's.
            softwareId = softwareId >= 15 ? 8 : Math.Max(8, softwareId + 1);
            byte call = (byte)(function << 4 | softwareId);
            var message = new byte[LongLength];
            message[0] = LongReport;
            message[1] = device;
            message[2] = feature;
            message[3] = call;
            parameters.CopyTo(message, 4);
            bool sent;
            try { sent = writer.WriteAsync(message, 0, message.Length).Wait(TimeoutMs); }
            catch (Exception) { sent = false; }
            if (!sent) throw new TimeoutException();

            Stopwatch clock = Stopwatch.StartNew();
            byte[] reply;
            while (clock.ElapsedMilliseconds < TimeoutMs
                && replies.TryTake(out reply, Math.Max(0, TimeoutMs - (int)clock.ElapsedMilliseconds)))
            {
                if (reply[1] != device) continue;
                if ((reply[2] == 0x8F || reply[2] == 0xFF) && reply[3] == feature && reply[4] == call) return null;
                if (reply[0] == LongReport && reply[2] == feature && reply[3] == call)
                    return reply.Skip(4).ToArray();
            }
            throw new TimeoutException();
        }

        public void Dispose() { foreach (FileStream s in streams) s.Dispose(); }

        static bool TryGetCaps(SafeFileHandle handle, out HidCaps caps)
        {
            caps = new HidCaps();
            IntPtr data;
            if (!HidD_GetPreparsedData(handle, out data)) return false;
            bool ok = HidP_GetCaps(data, out caps) == 0x00110000;
            HidD_FreePreparsedData(data);
            return ok;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HidCaps
        {
            public ushort Usage, UsagePage, InputLength, OutputLength, FeatureLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);
        [DllImport("hid.dll")]
        static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr data);
        [DllImport("hid.dll")]
        static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")]
        static extern int HidP_GetCaps(IntPtr data, out HidCaps caps);
    }
}
