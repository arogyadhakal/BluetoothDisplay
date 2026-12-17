using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace BluetoothBatteryTray
{
    public sealed class BtDevice
    {
        public string Address;      // 12 hex digits, stable across reconnects
        public string Name;
        public int? Battery;        // null when the device does not report one
        public bool Connected;
    }

    /// <summary>
    /// Reads the battery level Windows itself tracks for Bluetooth devices (the number shown in
    /// Windows Settings). One physical device appears as several device nodes, and the battery may
    /// sit on a different node than the name, so nodes are merged by Bluetooth address.
    /// </summary>
    public static class BluetoothDevices
    {
        static readonly string[] Enumerators = { "BTHENUM", "BTHLE", "BTHLEDEVICE", "BTHHFENUM" };

        static PropertyKey BatteryKey = new PropertyKey("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        static PropertyKey ConnectedKey = new PropertyKey("83DA6326-97A6-4088-9453-A1923F573B29", 15);
        static PropertyKey FriendlyNameKey = new PropertyKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);

        const uint DevPropTypeByte = 0x03, DevPropTypeBoolean = 0x11, DevPropTypeString = 0x12;
        const uint FilterEnumerator = 0x1, FilterPresent = 0x100;

        public static List<BtDevice> Read()
        {
            var devices = new Dictionary<string, BtDevice>();
            foreach (string enumerator in Enumerators)
            {
                foreach (string id in InstanceIds(enumerator))
                {
                    string address = ParseAddress(id);
                    uint node;
                    if (address == null || CM_Locate_DevNodeW(out node, id, 0) != 0) continue;

                    BtDevice device;
                    if (!devices.TryGetValue(address, out device))
                        devices[address] = device = new BtDevice { Address = address };

                    byte[] battery = GetProperty(node, ref BatteryKey, DevPropTypeByte);
                    if (battery != null && battery[0] <= 100) device.Battery = battery[0];

                    // Only the DEV_ node represents the device itself; the rest are its services.
                    if (id.IndexOf("\\DEV_", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        byte[] name = GetProperty(node, ref FriendlyNameKey, DevPropTypeString);
                        if (name != null) device.Name = Encoding.Unicode.GetString(name).TrimEnd('\0');
                        byte[] connected = GetProperty(node, ref ConnectedKey, DevPropTypeBoolean);
                        if (connected != null && connected[0] != 0) device.Connected = true;
                    }
                }
            }
            return devices.Values
                .Where(d => !string.IsNullOrEmpty(d.Name))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(d => d.Address)
                .ToList();
        }

        /// <summary>Extracts the Bluetooth address from a device instance id, or null.</summary>
        public static string ParseAddress(string instanceId)
        {
            Match m = Regex.Match(instanceId, @"\\DEV_([0-9A-F]{12})(?![0-9A-F])", RegexOptions.IgnoreCase);
            if (!m.Success)
                m = Regex.Match(instanceId, @"[_&]([0-9A-F]{12})(?:\\|_C[0-9A-F]{8}$)", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            string address = m.Groups[1].Value.ToUpperInvariant();
            return address == "000000000000" ? null : address;
        }

        static IEnumerable<string> InstanceIds(string enumerator)
        {
            uint length;
            uint flags = FilterEnumerator | FilterPresent;
            if (CM_Get_Device_ID_List_SizeW(out length, enumerator, flags) != 0 || length < 2)
                return new string[0];
            var buffer = new char[length];
            if (CM_Get_Device_ID_ListW(enumerator, buffer, length, flags) != 0)
                return new string[0];
            return new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        }

        static byte[] GetProperty(uint node, ref PropertyKey key, uint expectedType)
        {
            uint type, size = 0;
            CM_Get_DevNode_PropertyW(node, ref key, out type, null, ref size, 0);
            if (size == 0) return null;
            var data = new byte[size];
            if (CM_Get_DevNode_PropertyW(node, ref key, out type, data, ref size, 0) != 0) return null;
            return type == expectedType ? data : null;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey
        {
            public Guid Category;
            public uint Id;
            public PropertyKey(string category, uint id) { Category = new Guid(category); Id = id; }
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type,
            [Out] byte[] buffer, ref uint size, uint flags);
    }
}
