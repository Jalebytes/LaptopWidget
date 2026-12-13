// Wi-Fi connection: network name, link speed, signal, and live download / upload speed.
// Read-only and local: nothing is sent or downloaded to measure it.
//   - live download / upload: the Wi-Fi adapter's byte counters (what the laptop is actually using, every second)
//   - link speed: the rate the connection was negotiated at (the most it allows right now)
//   - name, signal, receive / send link rates, Wi-Fi generation, channel, security: Windows' WLAN service
//   - band, signal in dBm and what the router says about itself (supported Wi-Fi generation, antenna streams, channel
//     width, and its maker / model if it includes them): the router's own beacon, which Windows has already received. Since Windows 11 24H2
//     Windows only gives these to apps when Location is allowed for desktop apps; without it the name falls back to
//     Windows' own name for the network (normally the same as the Wi-Fi name) and the rest is left out.
using System;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace LaptopWidget
{
    public class WifiInfo
    {
        public bool HasAdapter, Connected;
        public string Name;              // Wi-Fi name (SSID), or Windows' name for the network when the SSID is withheld
        public bool NameFromWindows;     // true: Name is the Windows network name, not the SSID read from the WLAN service
        public bool DetailsBlocked;      // Windows withheld the Wi-Fi details (Location off for desktop apps)
        public string Adapter;
        public double? LinkMbps;         // negotiated speed (receive direction, from the adapter)
        public double? LinkRxMbps, LinkTxMbps;   // receive / send link rates (WLAN service)
        public int? Signal;              // 0-100 %
        public string Generation;        // "Wi-Fi 6" etc.
        public int? Channel;
        public string Band;              // "2.4 GHz" / "5 GHz" / "6 GHz"
        public int? Rssi;                // dBm
        public string Security;          // "WPA2-Personal" etc.
        public Calc.RouterInfo Router;   // from the router's beacon
        public double? DownMbps, UpMbps; // live use, this second
    }

    public sealed class WifiReader
    {
        DateTime _detailAt = DateTime.MinValue, _nameAt = DateTime.MinValue, _prevAt;
        long _prevRx = -1, _prevTx = -1;
        string _prevId;
        WifiInfo _detail = new WifiInfo();
        string _profileName;

        public WifiInfo Read(DateTime now)
        {
            var w = new WifiInfo();
            NetworkInterface ni = null;
            try
            {
                var all = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211).ToList();
                w.HasAdapter = all.Count > 0;
                ni = all.FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up) ?? all.FirstOrDefault();
            }
            catch { }
            if (ni == null) return w;
            w.Adapter = ni.Description;
            w.Connected = ni.OperationalStatus == OperationalStatus.Up;
            if (!w.Connected) { _prevRx = -1; return w; }

            // live download / upload from the byte counters
            try
            {
                w.LinkMbps = ni.Speed > 0 ? ni.Speed / 1e6 : (double?)null;
                var st = ni.GetIPStatistics();
                long rx = st.BytesReceived, tx = st.BytesSent;
                if (_prevRx >= 0 && _prevId == ni.Id)
                {
                    double secs = (now - _prevAt).TotalSeconds;
                    w.DownMbps = Calc.BytesToMbps(rx - _prevRx, secs);
                    w.UpMbps = Calc.BytesToMbps(tx - _prevTx, secs);
                }
                _prevRx = rx; _prevTx = tx; _prevAt = now; _prevId = ni.Id;
            }
            catch { }

            // details from the WLAN service, every 5 s
            if ((now - _detailAt).TotalSeconds >= 5)
            {
                _detailAt = now;
                _detail = QueryWlan(ni.Id) ?? new WifiInfo { DetailsBlocked = true };
            }
            w.LinkRxMbps = _detail.LinkRxMbps; w.LinkTxMbps = _detail.LinkTxMbps; w.Signal = _detail.Signal;
            w.Generation = _detail.Generation; w.Channel = _detail.Channel; w.DetailsBlocked = _detail.DetailsBlocked;
            w.Band = _detail.Band; w.Rssi = _detail.Rssi; w.Security = _detail.Security; w.Router = _detail.Router;
            w.Name = _detail.Name;
            if (string.IsNullOrEmpty(w.Name))
            {
                // Windows' own name for the network (Settings > Network): available without Location
                if ((now - _nameAt).TotalSeconds >= 30 || _profileName == null)
                {
                    _nameAt = now;
                    _profileName = ProfileName(ni.Name) ?? "";
                }
                w.Name = _profileName == "" ? null : _profileName;
                w.NameFromWindows = w.Name != null;
            }
            return w;
        }

        static string ProfileName(string alias)
        {
            try
            {
                using (var q = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT Name, InterfaceAlias FROM MSFT_NetConnectionProfile"))
                using (var r = q.Get())
                    foreach (ManagementObject o in r)
                        if (string.Equals(Convert.ToString(o["InterfaceAlias"]), alias, StringComparison.OrdinalIgnoreCase)) return Convert.ToString(o["Name"]);
            }
            catch { }
            return null;
        }

        // ---- WLAN service (wlanapi.dll), read-only queries ----
        [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr handle, ref Guid iface, int opCode, IntPtr reserved, out int size, out IntPtr data, out int valueType);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);
        [DllImport("wlanapi.dll")] static extern uint WlanGetNetworkBssList(IntPtr handle, ref Guid iface, IntPtr ssid, int bssType, bool securityEnabled, IntPtr reserved, out IntPtr list);
        const int OpCurrentConnection = 7, OpChannelNumber = 8;

        /// null if the WLAN service isn't available or refuses (then DetailsBlocked is reported by the caller)
        static WifiInfo QueryWlan(string interfaceId)
        {
            Guid guid;
            try { guid = new Guid(interfaceId); } catch { return null; }
            IntPtr h = IntPtr.Zero;
            try
            {
                uint ver;
                if (WlanOpenHandle(2, IntPtr.Zero, out ver, out h) != 0) return null;
                int size, vt; IntPtr data;
                if (WlanQueryInterface(h, ref guid, OpCurrentConnection, IntPtr.Zero, out size, out data, out vt) != 0 || data == IntPtr.Zero) return null;
                var w = new WifiInfo();
                var bssid = new byte[6];
                try
                {
                    // WLAN_CONNECTION_ATTRIBUTES: state(4) mode(4) profile name(512) then WLAN_ASSOCIATION_ATTRIBUTES:
                    // SSID length(4) SSID(32) BSS type(4) BSSID(6+2) PHY type(4) PHY index(4) signal(4) rx kbps(4) tx kbps(4)
                    int ssidLen = Marshal.ReadInt32(data, 520);
                    if (ssidLen > 0 && ssidLen <= 32)
                    {
                        var b = new byte[ssidLen]; Marshal.Copy(data + 524, b, 0, ssidLen);
                        w.Name = new System.Text.UTF8Encoding(false, false).GetString(b);
                    }
                    w.Generation = Calc.WifiGeneration(Marshal.ReadInt32(data, 568));
                    w.Signal = Marshal.ReadInt32(data, 576);
                    int rx = Marshal.ReadInt32(data, 580), tx = Marshal.ReadInt32(data, 584);
                    if (rx > 0) w.LinkRxMbps = rx / 1000.0;
                    if (tx > 0) w.LinkTxMbps = tx / 1000.0;
                    // WLAN_SECURITY_ATTRIBUTES: security enabled(4) 802.1X(4) auth algorithm(4) cipher(4)
                    w.Security = Calc.SecurityName(Marshal.ReadInt32(data, 596), Marshal.ReadInt32(data, 588) != 0);
                    Marshal.Copy(data + 560, bssid, 0, 6);   // the router's radio address: used only to find its beacon below
                }
                finally { WlanFreeMemory(data); }
                ReadBeacon(h, guid, bssid, w);
                if (WlanQueryInterface(h, ref guid, OpChannelNumber, IntPtr.Zero, out size, out data, out vt) == 0 && data != IntPtr.Zero)
                {
                    try { w.Channel = Marshal.ReadInt32(data); } finally { WlanFreeMemory(data); }
                }
                return w;
            }
            catch { return null; }
            finally { if (h != IntPtr.Zero) WlanCloseHandle(h, IntPtr.Zero); }
        }

        /// the connected router's entry in Windows' list of nearby networks: band, signal (dBm) and its beacon
        static void ReadBeacon(IntPtr h, Guid guid, byte[] bssid, WifiInfo w)
        {
            IntPtr list;
            if (WlanGetNetworkBssList(h, ref guid, IntPtr.Zero, 3 /* any */, false, IntPtr.Zero, out list) != 0 || list == IntPtr.Zero) return;
            try
            {
                // WLAN_BSS_LIST: total size(4), count(4), then WLAN_BSS_ENTRY (360 bytes each): SSID(36) PHY id(4)
                // BSSID(6+2) BSS type(4) PHY type(4) RSSI(4) link quality(4) in-domain(1+1) beacon period(2) timestamps(8+8)
                // capability(2+2) centre frequency kHz(4) rate set(4+252) IE offset(4) IE size(4)
                int total = Marshal.ReadInt32(list, 0), count = Marshal.ReadInt32(list, 4);
                for (int i = 0; i < count && i < 512; i++)
                {
                    int e = 8 + i * 360;
                    if (e + 360 > total) break;
                    var b = new byte[6]; Marshal.Copy(list + e + 40, b, 0, 6);
                    bool same = true; for (int k = 0; k < 6; k++) if (b[k] != bssid[k]) same = false;
                    if (!same) continue;
                    w.Rssi = Marshal.ReadInt32(list, e + 56);
                    w.Band = Calc.Band((uint)Marshal.ReadInt32(list, e + 92));
                    int ieOffset = Marshal.ReadInt32(list, e + 352), ieSize = Marshal.ReadInt32(list, e + 356);
                    if (ieSize > 0 && ieSize < 8192 && e + ieOffset + ieSize <= total)
                    {
                        var ie = new byte[ieSize]; Marshal.Copy(list + e + ieOffset, ie, 0, ieSize);
                        w.Router = Calc.ParseBeacon(ie);
                    }
                    break;
                }
            }
            catch { }
            finally { WlanFreeMemory(list); }
        }
    }
}
