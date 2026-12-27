using System;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Reband
{
    /// <summary>The two Native Wifi calls Reband needs: disconnect and connect with a saved profile.</summary>
    static class Wlan
    {
        [DllImport("wlanapi.dll")]
        static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);

        [DllImport("wlanapi.dll")]
        static extern uint WlanDisconnect(IntPtr handle, ref Guid interfaceGuid, IntPtr reserved);

        [DllImport("wlanapi.dll")]
        static extern uint WlanConnect(IntPtr handle, ref Guid interfaceGuid, ref ConnectionParameters parameters, IntPtr reserved);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ConnectionParameters
        {
            public int ConnectionMode;                       // 0 = wlan_connection_mode_profile
            [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
            public IntPtr Ssid;
            public IntPtr DesiredBssidList;
            public int BssType;                              // 1 = infrastructure
            public uint Flags;
        }

        static readonly object gate = new object();
        static IntPtr handle = IntPtr.Zero;

        // One client handle for the life of the process: every WlanOpenHandle counts against a per-process limit.
        static IntPtr Handle()
        {
            lock (gate)
            {
                if (handle == IntPtr.Zero)
                {
                    uint negotiated;
                    WlanOpenHandle(2, IntPtr.Zero, out negotiated, out handle);
                }
                return handle;
            }
        }

        public static uint Disconnect(Guid adapter)
        {
            return WlanDisconnect(Handle(), ref adapter, IntPtr.Zero);
        }

        public static uint Connect(Guid adapter, string profile)
        {
            ConnectionParameters p = new ConnectionParameters();
            p.ConnectionMode = 0;
            p.Profile = profile;
            p.BssType = 1;
            return WlanConnect(Handle(), ref adapter, ref p, IntPtr.Zero);
        }

        /// <summary>The physical Wi-Fi adapter, preferring the one with the given description.</summary>
        public static NetworkInterface FindAdapter(string description)
        {
            NetworkInterface fallback = null;
            try
            {
                foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;
                    if (n.Description.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (description != null && string.Equals(n.Description, description, StringComparison.OrdinalIgnoreCase)) return n;
                    if (fallback == null || IsSupported(n)) fallback = n;
                }
            }
            catch { }
            return fallback;
        }

        /// <summary>A card of the MediaTek MT79xx family. OEM drivers name it "MediaTek ... MT7922 ..." or "AMD RZ616 ...".</summary>
        public static bool IsSupported(NetworkInterface n)
        {
            return n != null && Regex.IsMatch(n.Description, @"MediaTek|MT79\d\d|RZ6\d\d", RegexOptions.IgnoreCase);
        }

        /// <summary>What Windows knows about the Wi-Fi card: its name and its PCI vendor and device id.</summary>
        public static CardInfo Card()
        {
            CardInfo c = new CardInfo();
            NetworkInterface n = FindAdapter(null);
            if (n == null) return c;
            c.Found = true;
            c.Description = n.Description;
            try
            {
                using (ManagementObjectSearcher search = new ManagementObjectSearcher("SELECT GUID, PNPDeviceID FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE"))
                    foreach (ManagementObject o in search.Get())
                    {
                        string guid = o["GUID"] as string;
                        if (guid != null && string.Equals(guid, n.Id, StringComparison.OrdinalIgnoreCase)) c.PnpId = o["PNPDeviceID"] as string ?? "";
                    }
            }
            catch { }
            Match m = Regex.Match(c.PnpId, @"VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                c.Vendor = m.Groups[1].Value.ToUpperInvariant();
                c.Device = m.Groups[2].Value.ToUpperInvariant();
            }
            c.MediaTek = c.Vendor == "14C3" || IsSupported(n);
            if (c.Vendor == "14C3")
            {
                switch (c.Device)
                {
                    case "0616": case "7922": c.Chip = "MT7922"; break;
                    case "7961": c.Chip = "MT7921"; break;
                    case "0608": c.Chip = "MT7921K"; break;
                    case "7920": c.Chip = "MT7920"; break;
                    case "7902": c.Chip = "MT7902"; break;
                    case "7925": c.Chip = "MT7925"; break;
                }
            }
            c.Tested = c.Vendor == "14C3" && c.Device == "0616";      // the id of the MT7922 (MT7922A12L, AMD RZ616) Reband was written on
            return c;
        }

        /// <summary>The adapter's current link speed in Mbit/s (0 when there is no link). Needs no special permission.</summary>
        public static double SpeedMbps(NetworkInterface n)
        {
            try
            {
                if (n == null || n.OperationalStatus != OperationalStatus.Up) return 0;
                long bits = n.Speed;
                return bits > 0 ? bits / 1000000.0 : 0;
            }
            catch { return 0; }
        }

        public static Guid GuidOf(NetworkInterface n)
        {
            Guid g;
            return n != null && Guid.TryParse(n.Id, out g) ? g : Guid.Empty;
        }
    }

    class CardInfo
    {
        public bool Found, MediaTek, Tested;
        public string Description = "", PnpId = "", Vendor = "", Device = "", Chip = "";

        /// <summary>For example "MT7922, PCI ID 14C3:0616".</summary>
        public string ChipLine
        {
            get
            {
                string id = Vendor.Length > 0 ? "PCI ID " + Vendor + ":" + Device : "";
                if (Chip.Length > 0) return Chip + (id.Length > 0 ? ", " + id : "");
                return id;
            }
        }
    }
}
