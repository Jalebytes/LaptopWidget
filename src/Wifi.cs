// Wi-Fi connection: network name, link speed, signal, and live download / upload speed.
// Read-only and local: nothing is sent or downloaded to measure it.
//   - live download / upload: the Wi-Fi adapter's byte counters (what the laptop is actually using, every second)
//   - link speed: the rate the connection was negotiated at (the most it allows right now)
//   - name, signal, receive / send link rates, Wi-Fi generation, channel: Windows' WLAN service. Since Windows 11 24H2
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
                }
                finally { WlanFreeMemory(data); }
                if (WlanQueryInterface(h, ref guid, OpChannelNumber, IntPtr.Zero, out size, out data, out vt) == 0 && data != IntPtr.Zero)
                {
                    try { w.Channel = Marshal.ReadInt32(data); } finally { WlanFreeMemory(data); }
                }
                return w;
            }
            catch { return null; }
            finally { if (h != IntPtr.Zero) WlanCloseHandle(h, IntPtr.Zero); }
        }
    }
}
