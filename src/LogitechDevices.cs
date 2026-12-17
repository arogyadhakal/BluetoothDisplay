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
        // A mouse dozes seconds after it stops moving. The receiver holds the question and the answer
        // arrives once the mouse moves again, so leave plenty of time. Waiting costs no CPU.
        const int WakeUpMs = 40000;
        // Keep the last level of a mouse that stays silent, for example overnight.
        static readonly TimeSpan KeepSilentDevice = TimeSpan.FromHours(12);

        /// <summary>What has been learned about one pairing slot. Kept so each poll needs few questions.</summary>
        sealed class Slot
        {
            public byte InfoFeature, BatteryFeature;
            public int BatteryKind;
            public string Address, Name;
            public int? Battery;
            public DateTime Seen;
        }

        static readonly Dictionary<string, Slot> slots = new Dictionary<string, Slot>();
        // A receiver is busy for over a second per question to an empty slot, so ask those only once.
        static readonly HashSet<string> empty = new HashSet<string>();
        static volatile List<BtDevice> cached = new List<BtDevice>();
        static DateTime lastPoll = DateTime.MinValue;
        static string lastReceivers = "";
        static bool waitingForNewDevice;

        /// <summary>The latest known levels. Safe to read from any thread and never waits.</summary>
        public static List<BtDevice> Cached { get { return cached; } }

        /// <summary>
        /// Asks the devices when it is time to. Can block for over a minute if one is dozing, so run
        /// it in the background and never twice at once.
        /// </summary>
        public static void Poll()
        {
            Dictionary<string, List<string>> receivers = FindReceivers();
            string receiverList = string.Join("|", receivers.Keys.OrderBy(k => k));
            DateTime now = DateTime.UtcNow;
            foreach (string key in slots.Keys.ToList())
                if (!receivers.ContainsKey(key.Substring(0, key.LastIndexOf('/')))) slots.Remove(key);

            if (receiverList != lastReceivers || waitingForNewDevice || now - lastPoll >= PollInterval)
            {
                if (receiverList != lastReceivers) empty.Clear();
                lastReceivers = receiverList;
                lastPoll = now;
                waitingForNewDevice = false;
                foreach (KeyValuePair<string, List<string>> receiver in receivers)
                    Query(receiver.Key, receiver.Value);
            }
            cached = slots.Values
                .Where(s => s.Battery.HasValue && DateTime.UtcNow - s.Seen < KeepSilentDevice)
                .GroupBy(s => s.Address).Select(g => g.OrderByDescending(s => s.Seen).First())
                .Select(s => new BtDevice { Address = s.Address, Name = s.Name, Battery = s.Battery, Connected = true })
                .ToList();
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

        static void Query(string receiver, List<string> paths)
        {
            using (var channel = new HidppChannel(paths))
            {
                if (!channel.IsOpen) return;
                // Every HID++ 2.0 device has the device information feature. Ask all addresses at once so
                // one dozing device does not hold up the rest. 0xFF is a device on its own cable; 1 to 6
                // are the pairing slots of a receiver, where empty ones refuse.
                var waiting = new HashSet<byte>(new byte[] { 0xFF, 1, 2, 3, 4, 5, 6 }
                    .Where(i => !empty.Contains(receiver + "/" + i)));
                foreach (byte index in waiting) if (!channel.AskFeature(index, 0x0003)) return;

                Stopwatch clock = Stopwatch.StartNew();
                byte answered, feature;
                while (waiting.Count > 0
                    && channel.NextAnswer(WakeUpMs - (int)clock.ElapsedMilliseconds, out answered, out feature))
                {
                    if (!waiting.Remove(answered)) continue;
                    string key = receiver + "/" + answered;
                    if (feature == 0)
                    {
                        slots.Remove(key);
                        empty.Add(key);
                        continue;
                    }

                    Slot slot;
                    if (!slots.TryGetValue(key, out slot) || slot.InfoFeature != feature)
                        slots[key] = slot = new Slot { InfoFeature = feature };
                    try { Update(channel, answered, slot); }
                    catch (TimeoutException) { if (!slot.Battery.HasValue) waitingForNewDevice = true; }
                    if (answered == 0xFF) return;
                }
                foreach (byte index in waiting)
                {
                    Slot slot;
                    if (index != 0xFF && (!slots.TryGetValue(receiver + "/" + index, out slot) || !slot.Battery.HasValue))
                        waitingForNewDevice = true;
                }
            }
        }

        /// <summary>Fills in what is still unknown, so an interrupted attempt continues where it stopped.</summary>
        static void Update(HidppChannel channel, byte index, Slot slot)
        {
            byte[] info = channel.Request(index, slot.InfoFeature, 0);
            string unit = info == null ? "" : BitConverter.ToString(info, 1, 4).Replace("-", "");
            string address = "LOGI-" + (unit.Trim('0').Length > 0 ? unit : "SLOT" + index);
            if (slot.Address != address)    // first contact, or another device was paired to this slot
            {
                slot.Address = address;
                slot.Name = null;
                slot.Battery = null;
                slot.BatteryKind = 0;
            }
            if (slot.BatteryKind == 0)
            {
                foreach (int kind in new[] { 0x1004, 0x1000, 0x1001 })
                {
                    slot.BatteryFeature = channel.FeatureIndex(index, kind);
                    if (slot.BatteryFeature == 0) continue;
                    slot.BatteryKind = kind;
                    break;
                }
                if (slot.BatteryKind == 0) return;      // no battery, for example a wired keyboard
            }
            if (slot.Name == null) slot.Name = ReadName(channel, index) ?? "Logitech device";
            int? battery = ReadBattery(channel, index, slot);
            if (!battery.HasValue) return;
            slot.Battery = battery;
            slot.Seen = DateTime.UtcNow;
        }

        static int? ReadBattery(HidppChannel channel, byte index, Slot slot)
        {
            byte[] r = channel.Request(index, slot.BatteryFeature, (byte)(slot.BatteryKind == 0x1004 ? 1 : 0));
            if (r == null) return null;
            switch (slot.BatteryKind)
            {
                case 0x1004:    // unified battery: a percentage, or only a rough level
                    if (r[0] > 0) return Math.Min((int)r[0], 100);
                    return (r[1] & 8) != 0 ? 90 : (r[1] & 4) != 0 ? 50 : (r[1] & 2) != 0 ? 20 : 5;
                case 0x1000:    // battery level
                    return r[0] == 0 || r[0] > 100 ? (int?)null : r[0];
                default:        // battery voltage
                    return PercentFromMillivolts(r[0] << 8 | r[1]);
            }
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
        const int TimeoutMs = 30000;     // it may doze off between questions, or queue behind empty slots
        const byte AskId = 7;       // marks AskFeature questions; Request uses 8 to 15

        readonly List<FileStream> streams = new List<FileStream>();
        readonly BlockingCollection<byte[]> replies = new BlockingCollection<byte[]>();
        readonly Queue<byte[]> setAside = new Queue<byte[]>();   // AskFeature answers seen by Request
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

        /// <summary>Asks where a feature lives without waiting. NextAnswer picks up the replies.</summary>
        public bool AskFeature(byte device, int feature)
        {
            return Send(device, 0, AskId, (byte)(feature >> 8), (byte)feature);
        }

        /// <summary>Waits for the next AskFeature reply from any device. Feature 0 means nothing is there.</summary>
        public bool NextAnswer(int waitMs, out byte device, out byte feature)
        {
            Stopwatch clock = Stopwatch.StartNew();
            device = feature = 0;
            while (true)
            {
                byte[] reply;
                if (setAside.Count > 0) reply = setAside.Dequeue();
                else if (!replies.TryTake(out reply, Math.Max(0, waitMs - (int)clock.ElapsedMilliseconds))) return false;
                device = reply[1];
                if (reply[0] == LongReport && reply[2] == 0 && reply[3] == AskId) { feature = reply[4]; return true; }
                // 1 and 8: not a HID++ 2.0 device, or an empty slot. Other errors mean it is out of reach for now.
                if (reply[2] == 0x8F && reply[3] == 0 && reply[4] == AskId && (reply[5] == 1 || reply[5] == 8)) return true;
            }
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
            if (!Send(device, feature, call, parameters)) throw new TimeoutException();

            Stopwatch clock = Stopwatch.StartNew();
            byte[] reply;
            while (clock.ElapsedMilliseconds < TimeoutMs
                && replies.TryTake(out reply, Math.Max(0, TimeoutMs - (int)clock.ElapsedMilliseconds)))
            {
                bool ask = reply[2] == 0 ? reply[3] == AskId : reply[2] == 0x8F && reply[3] == 0 && reply[4] == AskId;
                if (ask) setAside.Enqueue(reply);
                if (ask || reply[1] != device) continue;
                if ((reply[2] == 0x8F || reply[2] == 0xFF) && reply[3] == feature && reply[4] == call) return null;
                if (reply[0] == LongReport && reply[2] == feature && reply[3] == call)
                    return reply.Skip(4).ToArray();
            }
            throw new TimeoutException();
        }

        bool Send(byte device, byte feature, byte call, params byte[] parameters)
        {
            var message = new byte[LongLength];
            message[0] = LongReport;
            message[1] = device;
            message[2] = feature;
            message[3] = call;
            parameters.CopyTo(message, 4);
            try { return writer.WriteAsync(message, 0, message.Length).Wait(TimeoutMs); }
            catch (Exception) { return false; }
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
