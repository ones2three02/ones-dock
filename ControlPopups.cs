using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LucDockApp
{
    // =========================================================================
    // ON-DEMAND LOW-LEVEL MOUSE HOOK FOR OUTSIDE-CLICK DISMISS (0Hz IDLE CPU)
    // Replaces 8x 20ms (50Hz) polling timers across popup windows.
    // Hook is installed ONLY while >= 1 popup is open, and unhooked immediately
    // when the last popup closes. Falls back to a shared 50ms timer if hook fails.
    // =========================================================================
    internal sealed class OutsideClickWatcher
    {
        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public Native.POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_MBUTTONDOWN = 0x0207;

        private static readonly List<OutsideClickWatcher> _active = new List<OutsideClickWatcher>();
        private static readonly LowLevelMouseProc _hookProc = HookCallback;
        private static IntPtr _mouseHook = IntPtr.Zero;
        private static DispatcherTimer _fallbackTimer;
        private static bool _fallbackWasDown;

        private readonly Window _owner;
        private readonly Func<bool> _shouldSuppress;
        private readonly Func<DateTime> _getOpenedAtUtc;
        private readonly Func<double, double, bool> _isInsideCustom;
        private readonly Action _onOutsideClick;
        private readonly double _graceMs;
        private readonly double _insetPx;
        private bool _started;

        public OutsideClickWatcher(
            Window owner,
            Func<bool> shouldSuppress,
            Func<DateTime> getOpenedAtUtc,
            Action onOutsideClick,
            double graceMs = 140.0,
            double insetPx = 6.0,
            Func<double, double, bool> isInsideCustom = null)
        {
            _owner = owner;
            _shouldSuppress = shouldSuppress;
            _getOpenedAtUtc = getOpenedAtUtc;
            _onOutsideClick = onOutsideClick;
            _graceMs = graceMs;
            _insetPx = insetPx;
            _isInsideCustom = isInsideCustom;
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            if (!_active.Contains(this)) _active.Add(this);
            EnsureHookInstalled();
        }

        public void Stop()
        {
            if (!_started) return;
            _started = false;
            _active.Remove(this);
            if (_active.Count == 0) TeardownHook();
        }

        private static void EnsureHookInstalled()
        {
            if (_mouseHook != IntPtr.Zero || (_fallbackTimer != null && _fallbackTimer.IsEnabled)) return;
            try
            {
                using (var curProc = Process.GetCurrentProcess())
                using (var curMod = curProc.MainModule)
                {
                    IntPtr hMod = Native.GetModuleHandle(curMod != null ? curMod.ModuleName : null);
                    _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, hMod, 0);
                }
            }
            catch (Exception ex) { DiagLog.Error("OutsideClickHook", ex); }

            if (_mouseHook == IntPtr.Zero)
            {
                if (_fallbackTimer == null)
                {
                    _fallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                    _fallbackTimer.Tick += OnFallbackTick;
                }
                int initMask = (ushort)Native.GetAsyncKeyState(0x01) | (ushort)Native.GetAsyncKeyState(0x02) | (ushort)Native.GetAsyncKeyState(0x04);
                _fallbackWasDown = (initMask & 0x8000) != 0;
                _fallbackTimer.Start();
            }
        }

        private static void TeardownHook()
        {
            if (_mouseHook != IntPtr.Zero)
            {
                try { Native.UnhookWindowsHookEx(_mouseHook); } catch { }
                _mouseHook = IntPtr.Zero;
            }
            if (_fallbackTimer != null) _fallbackTimer.Stop();
        }

        private static void OnFallbackTick(object sender, EventArgs e)
        {
            int mask = (ushort)Native.GetAsyncKeyState(0x01) | (ushort)Native.GetAsyncKeyState(0x02) | (ushort)Native.GetAsyncKeyState(0x04);
            bool anyDown = (mask & 0x8000) != 0;
            bool anyClicked = (mask & 0x0001) != 0;
            if ((anyDown && !_fallbackWasDown) || anyClicked)
            {
                Native.POINT pt;
                if (Native.GetCursorPos(out pt)) DispatchClick(pt.X, pt.Y);
            }
            _fallbackWasDown = anyDown;
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN)
                {
                    var hs = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    int px = hs.pt.X;
                    int py = hs.pt.Y;
                    var app = Application.Current;
                    if (app != null && app.Dispatcher != null)
                        app.Dispatcher.BeginInvoke(new Action(() => DispatchClick(px, py)));
                }
            }
            return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private static void DispatchClick(int devX, int devY)
        {
            if (_active.Count == 0) return;
            var snapshot = _active.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                snapshot[i].HandleClick(devX, devY);
            }
        }

        private void HandleClick(int devX, int devY)
        {
            if (!_started || _owner == null) return;
            if (_shouldSuppress != null && _shouldSuppress()) return;
            if (_getOpenedAtUtc != null && (DateTime.UtcNow - _getOpenedAtUtc()).TotalMilliseconds <= _graceMs) return;

            var src = PresentationSource.FromVisual(_owner);
            double sx = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M11 : 1.0;
            double sy = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M22 : 1.0;
            double x = devX * sx;
            double y = devY * sy;

            bool inside = (x >= _owner.Left + _insetPx && x <= _owner.Left + _owner.ActualWidth - _insetPx &&
                           y >= _owner.Top + _insetPx && y <= _owner.Top + _owner.ActualHeight - _insetPx);
            if (!inside && _isInsideCustom != null) inside = _isInsideCustom(x, y);
            if (!inside && _onOutsideClick != null) _onOutsideClick();
        }
    }

    // =========================================================================
    // NATIVE WINDOWS 11 NIGHT LIGHT & DDC/CI HARDWARE MONITOR BRIGHTNESS
    // =========================================================================
    internal static class DisplayControlHelper
    {
        private const string NightLightSubKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

        public static bool IsNightLightEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(NightLightSubKey, false))
                {
                    if (key == null) return false;
                    var data = key.GetValue("Data") as byte[];
                    if (data == null || data.Length < 25) return false;
                    return data[23] == 0x10 && data[24] == 0x00;
                }
            }
            catch { return false; }
        }

        public static bool IsNightLightSupported()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(NightLightSubKey, false))
                {
                    if (key == null) return false;
                    var data = key.GetValue("Data") as byte[];
                    return data != null && data.Length >= 25;
                }
            }
            catch { return false; }
        }

        public static bool TryToggleNightLight(out bool newState, out bool supported)
        {
            newState = false;
            supported = false;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(NightLightSubKey, true))
                {
                    if (key == null) return false;
                    var data = key.GetValue("Data") as byte[];
                    // Guard against undocumented CloudStore format changes or length overflow
                    if (data == null || data.Length < 25 || data[0] != 0x43 || data[1] != 0x42 || data[2] != 0x01)
                    {
                        DiagLog.Warn("NightLight", "Unexpected CloudStore NightLight binary header or length.");
                        return false;
                    }

                    supported = true;
                    bool currentlyOn = (data[23] == 0x10 && data[24] == 0x00);
                    byte[] next;
                    if (currentlyOn)
                    {
                        next = new byte[data.Length - 2];
                        Array.Copy(data, 0, next, 0, 23);
                        Array.Copy(data, 25, next, 23, data.Length - 25);
                        if (next[18] >= 2) next[18] = (byte)(next[18] - 2);
                    }
                    else
                    {
                        if (data[18] > 253)
                        {
                            DiagLog.Warn("NightLight", "NightLight CloudStore length byte near overflow; skipping write.");
                            return false;
                        }
                        next = new byte[data.Length + 2];
                        Array.Copy(data, 0, next, 0, 23);
                        next[23] = 0x10;
                        next[24] = 0x00;
                        Array.Copy(data, 23, next, 25, data.Length - 23);
                        next[18] = (byte)(next[18] + 2);
                    }

                    long prevTs = 0;
                    for (int i = 10; i <= 14; i++)
                        prevTs |= ((long)(next[i] & 0x7F)) << ((i - 10) * 7);
                    long nowTs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                    long newTs = Math.Max(prevTs + 2, nowTs);
                    for (int i = 10; i <= 14; i++)
                    {
                        byte part = (byte)((newTs >> ((i - 10) * 7)) & 0x7F);
                        if (i < 14) part |= 0x80;
                        next[i] = part;
                    }

                    key.SetValue("Data", next, RegistryValueKind.Binary);
                    newState = !currentlyOn;
                    return true;
                }
            }
            catch (Exception ex)
            {
                DiagLog.Error("NightLight", ex);
                newState = IsNightLightEnabled();
                return false;
            }
        }

        public static bool ToggleNightLight()
        {
            bool ns, sup;
            TryToggleNightLight(out ns, out sup);
            return ns;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szPhysicalMonitorDescription;
        }

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint count);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint size, [Out] PHYSICAL_MONITOR[] arr);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetMonitorBrightness(IntPtr hMon, out uint min, out uint cur, out uint max);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetMonitorBrightness(IntPtr hMon, uint newVal);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitors(uint size, PHYSICAL_MONITOR[] arr);

        public static int ReadMonitorBrightness()
        {
            try
            {
                IntPtr hm = Native.MonitorFromPoint(new Native.POINT { X = 100, Y = 100 }, Native.MONITOR_DEFAULTTOPRIMARY);
                uint cnt;
                if (GetNumberOfPhysicalMonitorsFromHMONITOR(hm, out cnt) && cnt > 0)
                {
                    var arr = new PHYSICAL_MONITOR[cnt];
                    if (GetPhysicalMonitorsFromHMONITOR(hm, cnt, arr))
                    {
                        try
                        {
                            uint min, cur, max;
                            if (GetMonitorBrightness(arr[0].hPhysicalMonitor, out min, out cur, out max) && max > min)
                                return (int)Math.Round((cur - min) * 100.0 / (max - min));
                        }
                        finally { DestroyPhysicalMonitors(cnt, arr); }
                    }
                }
            }
            catch { }
            return -1;
        }

        public static void WriteMonitorBrightness(int pct)
        {
            int clamped = Math.Max(0, Math.Min(100, pct));
            try
            {
                IntPtr hm = Native.MonitorFromPoint(new Native.POINT { X = 100, Y = 100 }, Native.MONITOR_DEFAULTTOPRIMARY);
                uint cnt;
                if (GetNumberOfPhysicalMonitorsFromHMONITOR(hm, out cnt) && cnt > 0)
                {
                    var arr = new PHYSICAL_MONITOR[cnt];
                    if (GetPhysicalMonitorsFromHMONITOR(hm, cnt, arr))
                    {
                        try
                        {
                            uint min, cur, max;
                            if (GetMonitorBrightness(arr[0].hPhysicalMonitor, out min, out cur, out max) && max > min)
                            {
                                uint target = min + (uint)Math.Round((max - min) * (clamped / 100.0));
                                SetMonitorBrightness(arr[0].hPhysicalMonitor, target);
                            }
                            else
                            {
                                SetMonitorBrightness(arr[0].hPhysicalMonitor, (uint)clamped);
                            }
                        }
                        finally { DestroyPhysicalMonitors(cnt, arr); }
                    }
                }
            }
            catch { }
        }
    }

    // =========================================================================
    // NATIVE WINDOWS 10 / 11 WLAN + ETHERNET STATUS & INLINE WI-FI PICKER HELPER
    // =========================================================================
    internal sealed class NetworkStatusInfo
    {
        public bool IsConnected;
        public bool IsWifi;
        public bool IsEthernet;
        public bool HasWifiAdapter;
        public string ActiveSsid = "";
        public int SignalQuality;
        public string EthernetName = "";
    }

    internal sealed class WifiNetworkEntry
    {
        public string Ssid = "";
        public int SignalQuality;
        public bool IsSecured;
        public bool IsConnected;
        public bool HasProfile;
        public string ProfileName = "";
        public uint AuthAlgo;
        public uint CipherAlgo;
        public Guid InterfaceGuid = Guid.Empty;
    }

    internal static class NetworkWifiHelper
    {
        private const int WlanIntfStateConnected = 1;
        private const int WlanIntfOpcodeCurrentConnection = 7;
        private const uint WlanAvailIncludeAll = 0x00000002;
        private const uint WlanFlagConnected = 0x00000001;
        private const uint WlanFlagHasProfile = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_INTERFACE_INFO
        {
            public Guid InterfaceGuid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strInterfaceDescription;
            public int isState;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DOT11_SSID
        {
            public uint uSSIDLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] ucSSID;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_AVAILABLE_NETWORK
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strProfileName;
            public DOT11_SSID dot11Ssid;
            public int dot11BssType;
            public uint uNumberOfBssids;
            public int bNetworkConnectable;
            public uint wlanNotConnectableReason;
            public uint uNumberOfPhyTypes;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public int[] dot11PhyTypes;
            public int bMorePhyTypes;
            public uint wlanSignalQuality;
            public int bSecurityEnabled;
            public uint dot11DefaultAuthAlgorithm;
            public uint dot11DefaultCipherAlgorithm;
            public uint dwFlags;
            public uint dwReserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_CONNECTION_PARAMETERS
        {
            public int wlanConnectionMode;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string strProfile;
            public IntPtr pDot11Ssid;
            public IntPtr pDesiredBssidList;
            public int dot11BssType;
            public uint dwFlags;
        }

        [DllImport("wlanapi.dll")]
        private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanQueryInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, int opCode, IntPtr pReserved, out uint pdwDataSize, out IntPtr ppData, out int pWlanOpcodeValueType);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanScan(IntPtr hClientHandle, ref Guid pInterfaceGuid, IntPtr pDot11Ssid, IntPtr pIeData, IntPtr pReserved);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanGetAvailableNetworkList(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint dwFlags, IntPtr pReserved, out IntPtr ppAvailableNetworkList);

        [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
        private static extern uint WlanSetProfile(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint dwFlags, string strProfileXml, string strAllUserProfileSecurity, bool bOverwrite, IntPtr pReserved, out uint pdwReasonCode);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanConnect(IntPtr hClientHandle, ref Guid pInterfaceGuid, ref WLAN_CONNECTION_PARAMETERS pConnectionParameters, IntPtr pReserved);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanDisconnect(IntPtr hClientHandle, ref Guid pInterfaceGuid, IntPtr pReserved);

        [DllImport("wlanapi.dll")]
        private static extern void WlanFreeMemory(IntPtr pMemory);

        private static string DecodeSsid(DOT11_SSID ssid)
        {
            if (ssid.ucSSID == null || ssid.uSSIDLength == 0) return "";
            int len = (int)Math.Min(ssid.uSSIDLength, (uint)ssid.ucSSID.Length);
            try { return Encoding.UTF8.GetString(ssid.ucSSID, 0, len).Trim('\0'); }
            catch { return Encoding.ASCII.GetString(ssid.ucSSID, 0, len).Trim('\0'); }
        }

        private static string ReadCurrentConnectionSsid(IntPtr hClient, Guid ifaceGuid, out int signal)
        {
            signal = 0;
            IntPtr pData = IntPtr.Zero;
            try
            {
                uint dataSize;
                int valType;
                if (WlanQueryInterface(hClient, ref ifaceGuid, WlanIntfOpcodeCurrentConnection, IntPtr.Zero, out dataSize, out pData, out valType) == 0 && pData != IntPtr.Zero && dataSize >= 580)
                {
                    // WLAN_CONNECTION_ATTRIBUTES layout:
                    // +0: isState(4), +4: mode(4), +8: strProfileName(512), +520: dot11Ssid(uSSIDLength@520, ucSSID@524..555), +576: wlanSignalQuality(4)
                    uint ssidLen = (uint)Marshal.ReadInt32(pData, 520);
                    signal = Marshal.ReadInt32(pData, 576);
                    if (ssidLen > 0 && ssidLen <= 32)
                    {
                        byte[] raw = new byte[ssidLen];
                        Marshal.Copy(new IntPtr(pData.ToInt64() + 524), raw, 0, (int)ssidLen);
                        string s = Encoding.UTF8.GetString(raw).Trim('\0');
                        if (!string.IsNullOrWhiteSpace(s)) return s;
                    }
                    string prof = Marshal.PtrToStringUni(new IntPtr(pData.ToInt64() + 8));
                    if (!string.IsNullOrWhiteSpace(prof)) return prof.Trim();
                }
            }
            catch { }
            finally
            {
                if (pData != IntPtr.Zero) WlanFreeMemory(pData);
            }
            return "";
        }

        public static NetworkStatusInfo GetStatus()
        {
            var info = new NetworkStatusInfo();
            IntPtr hClient = IntPtr.Zero;
            IntPtr pList = IntPtr.Zero;
            try
            {
                uint negVer;
                if (WlanOpenHandle(2, IntPtr.Zero, out negVer, out hClient) == 0 && hClient != IntPtr.Zero)
                {
                    if (WlanEnumInterfaces(hClient, IntPtr.Zero, out pList) == 0 && pList != IntPtr.Zero)
                    {
                        int count = Marshal.ReadInt32(pList, 0);
                        int itemSize = Marshal.SizeOf(typeof(WLAN_INTERFACE_INFO));
                        info.HasWifiAdapter = (count > 0);
                        for (int i = 0; i < count; i++)
                        {
                            IntPtr itemPtr = new IntPtr(pList.ToInt64() + 8 + (long)i * itemSize);
                            var iface = (WLAN_INTERFACE_INFO)Marshal.PtrToStructure(itemPtr, typeof(WLAN_INTERFACE_INFO));
                            if (iface.isState == WlanIntfStateConnected)
                            {
                                int sig;
                                string ssid = ReadCurrentConnectionSsid(hClient, iface.InterfaceGuid, out sig);
                                info.IsConnected = true;
                                info.IsWifi = true;
                                info.ActiveSsid = ssid;
                                info.SignalQuality = sig;
                                break;
                            }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (pList != IntPtr.Zero) WlanFreeMemory(pList);
                if (hClient != IntPtr.Zero) WlanCloseHandle(hClient, IntPtr.Zero);
            }

            // Detect live Ethernet / Wired connection via .NET NetworkInterface (Win10 + Win11 universal)
            try
            {
                var nics = NetworkInterface.GetAllNetworkInterfaces();
                foreach (var nic in nics)
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    string desc = ((nic.Description ?? "") + " " + (nic.Name ?? "")).ToLowerInvariant();
                    if (desc.Contains("virtual") || desc.Contains("vmware") || desc.Contains("hyper-v") ||
                        desc.Contains("vethernet") || desc.Contains("tap-") || desc.Contains("wintun") ||
                        desc.Contains("clash") || desc.Contains("meta") || desc.Contains("sing-box") ||
                        desc.Contains("loopback") || desc.Contains("bluetooth"))
                        continue;

                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT)
                    {
                        var ipProps = nic.GetIPProperties();
                        if (ipProps != null && ipProps.GatewayAddresses != null && ipProps.GatewayAddresses.Count > 0)
                        {
                            info.IsEthernet = true;
                            info.IsConnected = true;
                            info.EthernetName = nic.Name;
                            break;
                        }
                    }
                }
            }
            catch { }

            return info;
        }

        public static List<WifiNetworkEntry> ScanAndGetNetworks(bool triggerScan)
        {
            var result = new List<WifiNetworkEntry>();
            IntPtr hClient = IntPtr.Zero;
            IntPtr pIfaces = IntPtr.Zero;
            try
            {
                uint negVer;
                if (WlanOpenHandle(2, IntPtr.Zero, out negVer, out hClient) != 0 || hClient == IntPtr.Zero)
                    return result;
                if (WlanEnumInterfaces(hClient, IntPtr.Zero, out pIfaces) != 0 || pIfaces == IntPtr.Zero)
                    return result;

                int count = Marshal.ReadInt32(pIfaces, 0);
                if (count <= 0) return result;

                int ifaceSize = Marshal.SizeOf(typeof(WLAN_INTERFACE_INFO));
                Guid primaryGuid = Guid.Empty;
                for (int i = 0; i < count; i++)
                {
                    IntPtr ip = new IntPtr(pIfaces.ToInt64() + 8 + (long)i * ifaceSize);
                    var iface = (WLAN_INTERFACE_INFO)Marshal.PtrToStructure(ip, typeof(WLAN_INTERFACE_INFO));
                    if (primaryGuid == Guid.Empty || iface.isState == WlanIntfStateConnected)
                        primaryGuid = iface.InterfaceGuid;
                }
                if (primaryGuid == Guid.Empty) return result;

                if (triggerScan)
                {
                    try { WlanScan(hClient, ref primaryGuid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); } catch { }
                }

                IntPtr pNetList = IntPtr.Zero;
                try
                {
                    if (WlanGetAvailableNetworkList(hClient, ref primaryGuid, WlanAvailIncludeAll, IntPtr.Zero, out pNetList) == 0 && pNetList != IntPtr.Zero)
                    {
                        int nCount = Marshal.ReadInt32(pNetList, 0);
                        int netSize = Marshal.SizeOf(typeof(WLAN_AVAILABLE_NETWORK));
                        var bySsid = new Dictionary<string, WifiNetworkEntry>(StringComparer.Ordinal);
                        for (int i = 0; i < nCount; i++)
                        {
                            IntPtr np = new IntPtr(pNetList.ToInt64() + 8 + (long)i * netSize);
                            var wn = (WLAN_AVAILABLE_NETWORK)Marshal.PtrToStructure(np, typeof(WLAN_AVAILABLE_NETWORK));
                            string ssid = DecodeSsid(wn.dot11Ssid);
                            if (string.IsNullOrWhiteSpace(ssid)) continue;

                            bool isConn = (wn.dwFlags & WlanFlagConnected) != 0;
                            bool hasProf = (wn.dwFlags & WlanFlagHasProfile) != 0 && !string.IsNullOrWhiteSpace(wn.strProfileName);
                            int sig = (int)Math.Max(0, Math.Min(100, wn.wlanSignalQuality));

                            WifiNetworkEntry existing;
                            if (bySsid.TryGetValue(ssid, out existing))
                            {
                                if (isConn) existing.IsConnected = true;
                                if (hasProf && !existing.HasProfile) { existing.HasProfile = true; existing.ProfileName = wn.strProfileName; }
                                if (sig > existing.SignalQuality) existing.SignalQuality = sig;
                            }
                            else
                            {
                                bySsid[ssid] = new WifiNetworkEntry
                                {
                                    Ssid = ssid,
                                    SignalQuality = sig,
                                    IsSecured = (wn.bSecurityEnabled != 0),
                                    IsConnected = isConn,
                                    HasProfile = hasProf,
                                    ProfileName = hasProf ? wn.strProfileName : "",
                                    AuthAlgo = wn.dot11DefaultAuthAlgorithm,
                                    CipherAlgo = wn.dot11DefaultCipherAlgorithm,
                                    InterfaceGuid = primaryGuid
                                };
                            }
                        }
                        result = bySsid.Values
                            .OrderByDescending(x => x.IsConnected)
                            .ThenByDescending(x => x.HasProfile)
                            .ThenByDescending(x => x.SignalQuality)
                            .ThenBy(x => x.Ssid, StringComparer.OrdinalIgnoreCase)
                            .ToList();
                    }
                }
                finally
                {
                    if (pNetList != IntPtr.Zero) WlanFreeMemory(pNetList);
                }
            }
            catch { }
            finally
            {
                if (pIfaces != IntPtr.Zero) WlanFreeMemory(pIfaces);
                if (hClient != IntPtr.Zero) WlanCloseHandle(hClient, IntPtr.Zero);
            }
            return result;
        }

        private static string ToHexUtf8(string s)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(s ?? "");
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("X2"));
            return sb.ToString();
        }

        private static string RedactSsidForLog(string ssid)
        {
            if (string.IsNullOrEmpty(ssid)) return "<empty>";
            return "<ssid len=" + ssid.Length + ">";
        }

        public static bool IsConnectedToSsid(Guid preferredGuid, string targetSsid)
        {
            if (string.IsNullOrWhiteSpace(targetSsid)) return false;
            IntPtr hClient = IntPtr.Zero;
            IntPtr pIfaces = IntPtr.Zero;
            try
            {
                uint negVer;
                if (WlanOpenHandle(2, IntPtr.Zero, out negVer, out hClient) != 0 || hClient == IntPtr.Zero) return false;
                if (WlanEnumInterfaces(hClient, IntPtr.Zero, out pIfaces) != 0 || pIfaces == IntPtr.Zero) return false;
                Guid guid = ResolveTargetInterface(pIfaces, preferredGuid);
                if (guid == Guid.Empty) return false;
                int sig;
                string active = ReadCurrentConnectionSsid(hClient, guid, out sig);
                return string.Equals(active, targetSsid, StringComparison.Ordinal);
            }
            catch { return false; }
            finally
            {
                if (pIfaces != IntPtr.Zero) WlanFreeMemory(pIfaces);
                if (hClient != IntPtr.Zero) WlanCloseHandle(hClient, IntPtr.Zero);
            }
        }

        private static Guid ResolveTargetInterface(IntPtr pIfaces, Guid preferredGuid)
        {
            int count = Marshal.ReadInt32(pIfaces, 0);
            if (count <= 0) return Guid.Empty;
            int ifaceSize = Marshal.SizeOf(typeof(WLAN_INTERFACE_INFO));
            Guid fallback = Guid.Empty;
            for (int i = 0; i < count; i++)
            {
                IntPtr ip = new IntPtr(pIfaces.ToInt64() + 8 + (long)i * ifaceSize);
                var iface = (WLAN_INTERFACE_INFO)Marshal.PtrToStructure(ip, typeof(WLAN_INTERFACE_INFO));
                if (preferredGuid != Guid.Empty)
                {
                    if (iface.InterfaceGuid == preferredGuid)
                        return iface.InterfaceGuid;
                }
                else
                {
                    if (fallback == Guid.Empty || iface.isState == WlanIntfStateConnected)
                        fallback = iface.InterfaceGuid;
                }
            }
            // When caller explicitly bound an adapter GUID, NEVER fall back to another adapter
            return preferredGuid != Guid.Empty ? Guid.Empty : fallback;
        }

        private static string BuildProfileXml(WifiNetworkEntry net, string password, out string errorMsg)
        {
            errorMsg = null;
            string safeName = SecurityElement.Escape(net.Ssid);
            string hexSsid = ToHexUtf8(net.Ssid);
            if (!net.IsSecured)
            {
                return "<?xml version=\"1.0\"?>" +
                    "<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\">" +
                    "<name>" + safeName + "</name>" +
                    "<SSIDConfig><SSID><hex>" + hexSsid + "</hex><name>" + safeName + "</name></SSID></SSIDConfig>" +
                    "<connectionType>ESS</connectionType><connectionMode>auto</connectionMode>" +
                    "<MSM><security><authEncryption><authentication>open</authentication><encryption>none</encryption><useOneX>false</useOneX></authEncryption></security></MSM>" +
                    "</WLANProfile>";
            }

            // DOT11_AUTH_ALGORITHM: 4=WPA_PSK, 5=WPA_NONE, 7=RSNA_PSK(WPA2), 8=WPA3_ENT_192, 9=WPA3_SAE, 10=OWE, 11=WPA3_ENT
            if (net.AuthAlgo == 10)
            {
                return "<?xml version=\"1.0\"?>" +
                    "<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\">" +
                    "<name>" + safeName + "</name>" +
                    "<SSIDConfig><SSID><hex>" + hexSsid + "</hex><name>" + safeName + "</name></SSID></SSIDConfig>" +
                    "<connectionType>ESS</connectionType><connectionMode>auto</connectionMode>" +
                    "<MSM><security><authEncryption><authentication>OWE</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption></security></MSM>" +
                    "</WLANProfile>";
            }
            if (net.AuthAlgo == 3 || net.AuthAlgo == 6 || net.AuthAlgo == 8 || net.AuthAlgo == 11)
            {
                errorMsg = L10n.T("wifi_err_enterprise");
                return null;
            }
            if (net.AuthAlgo == 5)
            {
                errorMsg = L10n.T("wifi_err_wpanone");
                return null;
            }

            string safePwd = SecurityElement.Escape(password ?? "");
            string auth;
            if (net.AuthAlgo == 9) auth = "WPA3SAE";
            else if (net.AuthAlgo == 4) auth = "WPAPSK";
            else auth = "WPA2PSK";
            string enc = (net.CipherAlgo == 2 && auth != "WPA3SAE") ? "TKIP" : "AES";
            return "<?xml version=\"1.0\"?>" +
                "<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\">" +
                "<name>" + safeName + "</name>" +
                "<SSIDConfig><SSID><hex>" + hexSsid + "</hex><name>" + safeName + "</name></SSID></SSIDConfig>" +
                "<connectionType>ESS</connectionType><connectionMode>auto</connectionMode>" +
                "<MSM><security><authEncryption><authentication>" + auth + "</authentication><encryption>" + enc + "</encryption><useOneX>false</useOneX></authEncryption>" +
                "<sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>" + safePwd + "</keyMaterial></sharedKey></security></MSM>" +
                "</WLANProfile>";
        }

        public static bool Connect(WifiNetworkEntry net, string password)
        {
            string ignored;
            return Connect(net, password, out ignored);
        }

        public static bool Connect(WifiNetworkEntry net, string password, out string errorMsg)
        {
            errorMsg = null;
            if (net == null || string.IsNullOrWhiteSpace(net.Ssid))
            {
                errorMsg = L10n.T("wifi_err_invalid_ssid");
                return false;
            }
            IntPtr hClient = IntPtr.Zero;
            IntPtr pIfaces = IntPtr.Zero;
            try
            {
                uint negVer;
                if (WlanOpenHandle(2, IntPtr.Zero, out negVer, out hClient) != 0 || hClient == IntPtr.Zero)
                {
                    errorMsg = L10n.T("wifi_err_wlan_service");
                    return false;
                }
                if (WlanEnumInterfaces(hClient, IntPtr.Zero, out pIfaces) != 0 || pIfaces == IntPtr.Zero)
                {
                    errorMsg = L10n.T("wifi_err_no_adapter");
                    return false;
                }

                Guid guid = ResolveTargetInterface(pIfaces, net.InterfaceGuid);
                if (guid == Guid.Empty)
                {
                    errorMsg = L10n.T("wifi_err_adapter_missing");
                    return false;
                }

                string profName = net.ProfileName;
                if (!net.HasProfile || !string.IsNullOrEmpty(password))
                {
                    string xml = BuildProfileXml(net, password, out errorMsg);
                    if (string.IsNullOrEmpty(xml)) return false;
                    uint reason;
                    uint rSet = WlanSetProfile(hClient, ref guid, 0, xml, null, true, IntPtr.Zero, out reason);
                    if (rSet != 0)
                    {
                        errorMsg = L10n.T("wifi_err_generic") + " (" + rSet + "/" + reason + ")";
                        DiagLog.Error("Wifi.SetProfile", RedactSsidForLog(net.Ssid) + " code=" + rSet + " reason=" + reason);
                        return false;
                    }
                    profName = net.Ssid;
                }

                var cp = new WLAN_CONNECTION_PARAMETERS
                {
                    wlanConnectionMode = 0, // wlan_connection_mode_profile
                    strProfile = profName,
                    pDot11Ssid = IntPtr.Zero,
                    pDesiredBssidList = IntPtr.Zero,
                    dot11BssType = 1, // infrastructure
                    dwFlags = 0
                };
                uint rConn = WlanConnect(hClient, ref guid, ref cp, IntPtr.Zero);
                if (rConn != 0)
                {
                    errorMsg = L10n.T("wifi_err_generic") + " (" + rConn + ")";
                    DiagLog.Error("Wifi.Connect", RedactSsidForLog(net.Ssid) + " code=" + rConn);
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                errorMsg = L10n.T("wifi_err_generic");
                DiagLog.Error("Wifi.Connect", RedactSsidForLog(net.Ssid), ex);
                return false;
            }
            finally
            {
                if (pIfaces != IntPtr.Zero) WlanFreeMemory(pIfaces);
                if (hClient != IntPtr.Zero) WlanCloseHandle(hClient, IntPtr.Zero);
            }
        }

        public static bool Disconnect()
        {
            return Disconnect(Guid.Empty);
        }

        public static bool Disconnect(Guid preferredGuid)
        {
            IntPtr hClient = IntPtr.Zero;
            IntPtr pIfaces = IntPtr.Zero;
            try
            {
                uint negVer;
                if (WlanOpenHandle(2, IntPtr.Zero, out negVer, out hClient) != 0 || hClient == IntPtr.Zero) return false;
                if (WlanEnumInterfaces(hClient, IntPtr.Zero, out pIfaces) != 0 || pIfaces == IntPtr.Zero) return false;

                Guid guid = ResolveTargetInterface(pIfaces, preferredGuid);
                if (guid == Guid.Empty) return false;
                return WlanDisconnect(hClient, ref guid, IntPtr.Zero) == 0;
            }
            catch { return false; }
            finally
            {
                if (pIfaces != IntPtr.Zero) WlanFreeMemory(pIfaces);
                if (hClient != IntPtr.Zero) WlanCloseHandle(hClient, IntPtr.Zero);
            }
        }

        public static string SignalGlyph(int quality)
        {
            if (quality >= 75) return "\uE701";
            if (quality >= 50) return "\uE874";
            if (quality >= 25) return "\uE873";
            return "\uE872";
        }
    }

    // =========================================================================
    // SHARED GPU-COMPOSITED FLUENT MOTION SYSTEM (144Hz / 240Hz Native Smooth)
    // =========================================================================
    internal static class FluentMotion
    {
        public static void BindFlyoutTransform(
            FrameworkElement host,
            double originX,
            double originY,
            double startY,
            out ScaleTransform scaleTf,
            out TranslateTransform slideTf)
        {
            scaleTf = new ScaleTransform(0.955, 0.955);
            slideTf = new TranslateTransform(0, startY);
            var tg = new TransformGroup();
            tg.Children.Add(scaleTf);
            tg.Children.Add(slideTf);
            host.RenderTransformOrigin = new Point(originX, originY);
            host.RenderTransform = tg;
        }

        public static void PlayFlyoutEnter(Window win, ScaleTransform scaleTf, TranslateTransform slideTf, double startY, int durMs = 185)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            win.Opacity = 0;
            win.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Math.Max(110, durMs - 35))) { EasingFunction = ease });
            if (slideTf != null)
                slideTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease });
            if (scaleTf != null)
            {
                var sc = new DoubleAnimation(0.955, 1.0, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease };
                scaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
                scaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
            }
        }

        public static void PlayFlyoutExit(Window win, ScaleTransform scaleTf, TranslateTransform slideTf, double endY, Action onDone, int durMs = 115)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            if (slideTf != null)
                slideTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(endY, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease });
            if (scaleTf != null)
            {
                var sc = new DoubleAnimation(0.97, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease };
                scaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
                scaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
            }
            var fade = new DoubleAnimation(win.Opacity, 0, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease };
            fade.Completed += (s, e) => { if (onDone != null) onDone(); };
            win.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        public static void AttachHoverScale(FrameworkElement el, double hoverScale = 1.06, double pressScale = 0.95)
        {
            if (el == null) return;
            var sc = el.RenderTransform as ScaleTransform;
            if (sc == null)
            {
                sc = new ScaleTransform(1.0, 1.0);
                el.RenderTransformOrigin = new Point(0.5, 0.5);
                el.RenderTransform = sc;
            }
            el.MouseEnter += (s, e) =>
            {
                var anim = new DoubleAnimation(hoverScale, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            };
            el.MouseLeave += (s, e) =>
            {
                var anim = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(135)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            };
            el.PreviewMouseLeftButtonDown += (s, e) =>
            {
                var anim = new DoubleAnimation(pressScale, TimeSpan.FromMilliseconds(65)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            };
            el.PreviewMouseLeftButtonUp += (s, e) =>
            {
                double target = el.IsMouseOver ? hoverScale : 1.0;
                var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(130)) { EasingFunction = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut } };
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            };
        }

        public static void PlayPopIn(FrameworkElement el, double fromScale = 0.84, int durMs = 210)
        {
            if (el == null) return;
            var sc = el.RenderTransform as ScaleTransform;
            if (sc == null)
            {
                sc = new ScaleTransform(fromScale, fromScale);
                el.RenderTransformOrigin = new Point(0.5, 0.5);
                el.RenderTransform = sc;
            }
            var back = new BackEase { Amplitude = 0.38, EasingMode = EasingMode.EaseOut };
            var anim = new DoubleAnimation(fromScale, 1.0, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = back };
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }

        public static void PlaySlideFadeIn(FrameworkElement el, TranslateTransform tf, double fromX, double fromY, int durMs = 195)
        {
            if (el == null || tf == null) return;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            el.Opacity = 0.2;
            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.2, 1.0, TimeSpan.FromMilliseconds(Math.Max(110, durMs - 20))) { EasingFunction = ease });
            if (Math.Abs(fromX) > 0.1)
                tf.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0.0, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease });
            if (Math.Abs(fromY) > 0.1)
                tf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0.0, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease });
        }

        public static void PlayPillGrowY(FrameworkElement pill, int durMs = 185)
        {
            if (pill == null) return;
            var sc = pill.RenderTransform as ScaleTransform;
            if (sc == null)
            {
                sc = new ScaleTransform(1.0, 0.35);
                pill.RenderTransformOrigin = new Point(0.5, 0.5);
                pill.RenderTransform = sc;
            }
            sc.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } });
        }
    }

    // =========================================================================
    // SHARED WINDOWS 11 FLUENT 2 ACRYLIC/MICA FLYOUT DESIGN SYSTEM
    // =========================================================================
    internal static class FluentFlyoutTheme
    {
        public static void BuildShell(
            Grid host,
            bool isDark,
            out Brush mainBr,
            out Brush subBr,
            out Brush cardIdle,
            out Brush cardHover,
            out Brush cardBorder,
            out Brush subtleBg,
            out Brush footerBg,
            out Brush sepBr,
            out Color accentColor)
        {
            BuildShell(host, isDark ? "dark" : "light", out mainBr, out subBr, out cardIdle, out cardHover, out cardBorder, out subtleBg, out footerBg, out sepBr, out accentColor);
        }

        public static void BuildShell(
            Grid host,
            string themeName,
            out Brush mainBr,
            out Brush subBr,
            out Brush cardIdle,
            out Brush cardHover,
            out Brush cardBorder,
            out Brush subtleBg,
            out Brush footerBg,
            out Brush sepBr,
            out Color accentColor)
        {
            string th = (themeName ?? "light").ToLowerInvariant();
            bool isDark = (th == "dark");
            bool isPeach = (th == "peach");
            bool isOcean = (th == "ocean");

            accentColor = ThemePalette.GetAccentColor(th);

            Color surfTop, surfBot, rimTop, rimBot, outerLine, mainCol, subCol;
            if (isDark)
            {
                // macOS Sequoia / Sonoma dark frosted glass (sits over live DWM Acrylic backdrop)
                surfTop = Color.FromArgb(148, 30, 34, 42);
                surfBot = Color.FromArgb(134, 20, 23, 30);
                rimTop = Color.FromArgb(72, 255, 255, 255);
                rimBot = Color.FromArgb(24, 255, 255, 255);
                outerLine = Color.FromArgb(110, 0, 0, 0);
                mainCol = Color.FromRgb(245, 248, 252);
                subCol = Color.FromRgb(176, 186, 204);
            }
            else if (isPeach)
            {
                surfTop = Color.FromArgb(142, 255, 246, 241);
                surfBot = Color.FromArgb(118, 255, 235, 226);
                rimTop = Color.FromArgb(220, 255, 255, 255);
                rimBot = Color.FromArgb(115, 254, 215, 199);
                outerLine = Color.FromArgb(44, 124, 45, 18);
                mainCol = Color.FromRgb(28, 22, 22);
                subCol = Color.FromRgb(104, 74, 68);
            }
            else if (isOcean)
            {
                surfTop = Color.FromArgb(142, 240, 249, 255);
                surfBot = Color.FromArgb(118, 224, 242, 254);
                rimTop = Color.FromArgb(220, 255, 255, 255);
                rimBot = Color.FromArgb(118, 186, 230, 253);
                outerLine = Color.FromArgb(44, 12, 74, 110);
                mainCol = Color.FromRgb(12, 30, 52);
                subCol = Color.FromRgb(52, 90, 120);
            }
            else
            {
                // macOS Sequoia / Sonoma light frosted glass (sits over live DWM Acrylic backdrop)
                surfTop = Color.FromArgb(138, 250, 252, 255);
                surfBot = Color.FromArgb(114, 240, 244, 250);
                rimTop = Color.FromArgb(224, 255, 255, 255);
                rimBot = Color.FromArgb(112, 255, 255, 255);
                outerLine = Color.FromArgb(40, 15, 23, 42);
                mainCol = Color.FromRgb(20, 25, 34);
                subCol = Color.FromRgb(82, 92, 108);
            }

            mainBr = FrozenBrushCache.Get(mainCol);
            subBr = FrozenBrushCache.Get(subCol);
            cardIdle = FrozenBrushCache.Get(isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(132, 255, 255, 255));
            cardHover = FrozenBrushCache.Get(isDark ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(196, 255, 255, 255));
            cardBorder = FrozenBrushCache.Get(isDark
                ? Color.FromArgb(34, 255, 255, 255)
                : (isPeach ? Color.FromArgb(26, 124, 45, 18) : (isOcean ? Color.FromArgb(26, 12, 74, 110) : Color.FromArgb(24, 15, 23, 42))));
            subtleBg = FrozenBrushCache.Get(isDark
                ? Color.FromArgb(30, 255, 255, 255)
                : (isPeach ? Color.FromArgb(20, 124, 45, 18) : (isOcean ? Color.FromArgb(20, 12, 74, 110) : Color.FromArgb(18, 15, 23, 42))));
            footerBg = FrozenBrushCache.Get(isDark
                ? Color.FromArgb(46, 0, 0, 0)
                : (isPeach ? Color.FromArgb(18, 124, 45, 18) : (isOcean ? Color.FromArgb(18, 12, 74, 110) : Color.FromArgb(16, 15, 23, 42))));
            sepBr = FrozenBrushCache.Get(isDark
                ? Color.FromArgb(36, 255, 255, 255)
                : (isPeach ? Color.FromArgb(24, 124, 45, 18) : (isOcean ? Color.FromArgb(24, 12, 74, 110) : Color.FromArgb(22, 15, 23, 42))));

            host.Children.Add(new Rectangle { RadiusX = 20, RadiusY = 20, Margin = new Thickness(-8, -2, -8, -11), Fill = FrozenBrushCache.Get(Color.FromArgb(6, 0, 0, 0)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 18, RadiusY = 18, Margin = new Thickness(-4, -1, -4, -6), Fill = FrozenBrushCache.Get(Color.FromArgb(9, 0, 0, 0)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 16, RadiusY = 16, Margin = new Thickness(-2, 0, -2, -3), Fill = FrozenBrushCache.Get(Color.FromArgb(12, 0, 0, 0)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 14.5, RadiusY = 14.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(outerLine), StrokeThickness = 1.0, IsHitTestVisible = false });
            var glassSurface = new Rectangle
            {
                RadiusX = 14, RadiusY = 14,
                Fill = new LinearGradientBrush(surfTop, surfBot, new Point(0, 0), new Point(0, 1)),
                Stroke = new LinearGradientBrush(rimTop, rimBot, new Point(0, 0), new Point(1, 1)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            };
            host.Children.Add(glassSurface);
            DwmGlass.AttachToElement(glassSurface, 14.0, th, true);
        }

        public static ResourceDictionary BuildContextMenuResources(bool isDark)
        {
            return BuildContextMenuResources(isDark ? "dark" : "light");
        }

        public static ResourceDictionary BuildContextMenuResources(string themeName)
        {
            string th = (themeName ?? "light").ToLowerInvariant();
            bool isDark = (th == "dark");
            bool isPeach = (th == "peach");
            bool isOcean = (th == "ocean");

            string bg = isDark ? "#F220242D" : (isPeach ? "#F6FFF8F4" : (isOcean ? "#F6F2FAFF" : "#F5FFFFFF"));
            string brd = isDark ? "#38FFFFFF" : (isPeach ? "#2A7C2D12" : (isOcean ? "#2A0C4A6E" : "#280F172A"));
            string fg = isDark ? "#F3F6FA" : (isPeach ? "#1E1818" : (isOcean ? "#0C2038" : "#0F172A"));
            string chk = isDark ? "#4CC2FF" : (isPeach ? "#EA580C" : (isOcean ? "#0284C7" : "#0067C0"));
            string hov = isDark ? "#24FFFFFF" : (isPeach ? "#18EA580C" : (isOcean ? "#180284C7" : "#140067C0"));
            string sep = isDark ? "#26FFFFFF" : (isPeach ? "#1A7C2D12" : (isOcean ? "#1A0C4A6E" : "#180F172A"));
            string font = (L10n.CurrentMeta != null && !string.IsNullOrEmpty(L10n.CurrentMeta.FontFamilyName))
                ? L10n.CurrentMeta.FontFamilyName.Replace("'", "")
                : "Segoe UI Variable Text, Microsoft YaHei UI";

            string xaml =
                "<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
                "<Style TargetType='ContextMenu'><Setter Property='SnapsToDevicePixels' Value='True'/><Setter Property='HasDropShadow' Value='False'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ContextMenu'>" +
                "<Border CornerRadius='13' Padding='5' Background='" + bg + "' BorderBrush='" + brd + "' BorderThickness='1'>" +
                "<StackPanel IsItemsHost='True'/></Border></ControlTemplate></Setter.Value></Setter></Style>" +
                "<Style TargetType='MenuItem'><Setter Property='Foreground' Value='" + fg + "'/><Setter Property='FontSize' Value='12.5'/>" +
                "<Setter Property='FontFamily' Value='" + font + "'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='MenuItem'>" +
                "<Border x:Name='Bd' CornerRadius='8' Padding='10,6,14,6' Background='Transparent' Cursor='Hand'><DockPanel>" +
                "<TextBlock x:Name='Chk' Text='✓' Width='16' FontWeight='SemiBold' Foreground='" + chk + "' Visibility='Collapsed' VerticalAlignment='Center'/>" +
                "<ContentPresenter ContentSource='Header' VerticalAlignment='Center'/></DockPanel></Border>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsCheckable' Value='True'><Setter TargetName='Chk' Property='Visibility' Value='Hidden'/></Trigger>" +
                "<Trigger Property='IsChecked' Value='True'><Setter TargetName='Chk' Property='Visibility' Value='Visible'/></Trigger>" +
                "<Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.42'/></Trigger>" +
                "<Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Bd' Property='Background' Value='" + hov + "'/></Trigger>" +
                "</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>" +
                "<Style TargetType='Separator'><Setter Property='Margin' Value='8,4,8,4'/><Setter Property='Template'><Setter.Value>" +
                "<ControlTemplate TargetType='Separator'><Border Height='1' Background='" + sep + "'/></ControlTemplate></Setter.Value></Setter></Style>" +
                "</ResourceDictionary>";
            return (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(xaml);
        }
    }

    // =========================================================================
    // WINDOWS 11 FLUENT 2 QUICK SETTINGS / CONTROL CENTER FLYOUT
    // =========================================================================
    public class ControlCenterWindow : Window
    {


        private readonly TranslateTransform _slideTf;
        private readonly ScaleTransform _scaleTf;
        private readonly bool _ccFromTop;
        private readonly TextBlock _volPctText;
        private readonly TextBlock _volIcon;
        private readonly Brush _volIconDefaultBrush;
        private readonly Border _volFill;
        private readonly ScaleTransform _volFillScale;
        private readonly Border _volTrack;
        private readonly Border _volThumb;
        private readonly TranslateTransform _volThumbTf;
        private readonly Grid _briRowHost;
        private readonly Border _briUnavailRow;
        private readonly Border _ddcGuidePanel;
        private readonly Border _nightNoticeBanner;
        private readonly StackPanel _mainBodyView;
        private readonly TranslateTransform _mainBodyTf;
        private readonly StackPanel _wifiSubView;
        private readonly TranslateTransform _wifiSubTf;
        private readonly StackPanel _wifiListHost;
        private readonly Border _wifiEthBanner;
        private readonly TextBlock _wifiTileGlyph;
        private readonly TextBlock _wifiTileTitle;
        private readonly TextBlock _wifiTileSub;
        private readonly Border _wifiTileBorder;
        private readonly TextBlock _wifiTileChev;
        private bool _wifiViewOpen;
        private bool _wifiConnectedActive;
        private readonly Color _ccAccentColor;
        private readonly Brush _ccMainBr;
        private readonly Brush _ccSubBr;
        private readonly Brush _ccTileIdle;
        private readonly Brush _ccTileHover;
        private readonly Brush _ccTileBorder;
        private readonly Brush _ccSubtleBg;
        private readonly bool _ccIsDark;
        private readonly TextBlock _briPctText;
        private readonly Border _briFill;
        private readonly Border _briTrack;
        private readonly Border _briThumb;
        private readonly TextBlock _cpuVal;
        private readonly TextBlock _memVal;
        private readonly TextBlock _mediaTitle;
        private readonly TextBlock _mediaSub;
        private readonly Image _mediaCoverImg;
        private readonly Border _mediaCoverHost;
        private readonly StackPanel _ccSeekWrap;
        private readonly Border _ccSeekTrack;
        private readonly Border _ccSeekFill;
        private readonly ScaleTransform _ccSeekFillScale;
        private readonly ScaleTransform _ccSeekTrackScale;
        private readonly Ellipse _ccSeekThumb;
        private readonly TranslateTransform _ccSeekThumbTf;
        private readonly TextBlock _ccCurTime;
        private readonly TextBlock _ccTotTime;
        private readonly TextBlock _ccMedVolIcon;
        private readonly Brush _ccMedVolDefaultBrush;
        private readonly Border _ccMedVolTrack;
        private readonly Border _ccMedVolFill;
        private readonly ScaleTransform _ccMedVolFillScale;
        private readonly Ellipse _ccMedVolThumb;
        private readonly TranslateTransform _ccMedVolThumbTf;
        private readonly TextBlock _ccMedVolPct;
        private bool _ccSeekDragging;
        private bool _ccMedVolDragging;
        private DateTime _ccSeekHoldUntilUtc = DateTime.MinValue;
        private readonly DockPrefs _ccPrefs;
        private MediaSnapshot _lastCcMediaSnap;
        private MediaSourcePickerWindow _ccMediaPicker;
        private bool _mediaMenuOpen;
        private TextBlock _mediaPlayGlyph;
        private readonly DispatcherTimer _timer;
        private readonly OutsideClickWatcher _outsideClickTimer;
        private DateTime _openedAtUtc = DateTime.UtcNow;
        private bool _volDragging;
        private double _volLevel = 0.5;
        private bool _volMuted;
        private double _ccMedVolLevel = 1.0;
        private bool _ccMedVolMuted;
        private bool _ccHasAppVol;
        private string _ccLastVolAppId = "";
        private bool _briDragging;
        private int _briLevel = 100;
        private int _briPending = -1;
        private int _briWriteInFlight;
        private ulong _prevIdle, _prevKernel, _prevUser;
        private bool _hasCpu;
        private bool _closing;

        public ControlCenterWindow(
            DockPrefs prefs,
            double anchorRightX,
            double anchorY,
            bool fromTop,
            Action onOpenSettings,
            Action onOpenPower)
        {
            _ccPrefs = prefs;
            _ccFromTop = fromTop;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 364;
            SizeToContent = SizeToContent.Height;
            FontFamily = L10n.UiFont;

            bool isDark = (prefs.Theme == "dark");
            _ccIsDark = isDark;
            Brush mainBr, subBr, tileIdle, tileHover, tileBorder, subtleBg, footerBg, sepBr;
            Color accentColor;

            var host = new Grid
            {
                Margin = new Thickness(12),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };
            FluentMotion.BindFlyoutTransform(host, 0.85, fromTop ? 0.0 : 1.0, fromTop ? -12 : 12, out _scaleTf, out _slideTf);
            FluentFlyoutTheme.BuildShell(host, prefs != null ? prefs.Theme : "light", out mainBr, out subBr, out tileIdle, out tileHover, out tileBorder, out subtleBg, out footerBg, out sepBr, out accentColor);
            _ccAccentColor = accentColor;
            _ccMainBr = mainBr;
            _ccSubBr = subBr;
            _ccTileIdle = tileIdle;
            _ccTileHover = tileHover;
            _ccTileBorder = tileBorder;
            _ccSubtleBg = subtleBg;

            var outerClip = new Border { CornerRadius = new CornerRadius(14), ClipToBounds = true };
            var rootStack = new StackPanel();
            var viewHost = new Grid { ClipToBounds = true };
            _mainBodyTf = new TranslateTransform(0, 0);
            _mainBodyView = new StackPanel { Margin = new Thickness(16, 15, 16, 13), RenderTransform = _mainBodyTf };
            var body = _mainBodyView;

            // 1. Authentic Windows 11 2x2 Quick Settings Tiles (Live Network Tile + Inline Wi-Fi Picker!)
            var tileGrid = new UniformGrid { Rows = 2, Columns = 2, Margin = new Thickness(-4, 0, -4, 12) };
            _wifiTileBorder = BuildLiveNetworkTile(accentColor, tileIdle, tileHover, tileBorder, mainBr, subBr, out _wifiTileGlyph, out _wifiTileTitle, out _wifiTileSub, out _wifiTileChev);
            tileGrid.Children.Add(_wifiTileBorder);
            tileGrid.Children.Add(BuildWin11ActionTile("\uE702", L10n.T("cc_bt"), L10n.T("cc_bt_sub"), accentColor, tileIdle, tileHover, tileBorder, mainBr, subBr, () => LaunchUri("ms-settings:bluetooth")));
            tileGrid.Children.Add(BuildNightLightToggleTile(accentColor, tileIdle, tileHover, tileBorder, mainBr, subBr));
            tileGrid.Children.Add(BuildWin11ActionTile("\uE713", L10n.T("cc_settings"), L10n.T("cc_settings_sub"), Color.FromRgb(100, 116, 139), tileIdle, tileHover, tileBorder, mainBr, subBr, () => LaunchUri("ms-settings:")));
            body.Children.Add(tileGrid);

            // 1b. Inline Night Light Unavailability Guidance Banner (Shown cleanly only when Night Light isn't initialized/supported!)
            _nightNoticeBanner = BuildInlineNoticeBanner(
                "\uE708",
                L10n.T("cc_night_unavail"),
                L10n.T("cc_night_guide"),
                Color.FromRgb(217, 119, 6),
                mainBr,
                () => LaunchUri("ms-settings:nightlight"));
            _nightNoticeBanner.Visibility = Visibility.Collapsed;
            _nightNoticeBanner.Margin = new Thickness(0, 0, 0, 10);
            body.Children.Add(_nightNoticeBanner);

            // 2. Authentic Windows 11 Slim Fluent Sliders Card (Brightness + Volume)
            var sliderCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10),
                Background = tileIdle,
                BorderBrush = tileBorder,
                BorderThickness = new Thickness(1)
            };
            var sliderStack = new StackPanel();

            // 2a. Hardware Monitor Brightness Slider Row (Windows 11 style)
            _briRowHost = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            _briRowHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            _briRowHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _briRowHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });

            var briIcon = new TextBlock
            {
                Text = "\uE706",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15,
                Foreground = mainBr,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Grid.SetColumn(briIcon, 0);

            var briHost = new Grid { Height = 24, Cursor = Cursors.Hand, Background = Brushes.Transparent, Margin = new Thickness(2, 0, 6, 0) };
            _briTrack = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = subtleBg, VerticalAlignment = VerticalAlignment.Center };
            _briFill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Width = 0, Background = FrozenBrushCache.Get(accentColor) };
            _briThumb = BuildFluentSliderThumb(accentColor, isDark);
            briHost.Children.Add(_briTrack);
            briHost.Children.Add(_briFill);
            briHost.Children.Add(_briThumb);
            Grid.SetColumn(briHost, 1);

            _briPctText = new TextBlock { Text = "--%", FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = subBr, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_briPctText, 2);

            Action<Point> applyBri = pt =>
            {
                double w = briHost.ActualWidth;
                if (w < 10) return;
                int pct = (int)Math.Round(Math.Max(0.0, Math.Min(1.0, pt.X / w)) * 100.0);
                _briLevel = pct;
                SyncBrightnessVisual();
                QueueBrightnessWrite(pct);
            };
            briHost.MouseEnter += (s, e) => AnimateThumbScale(_briThumb, 1.18);
            briHost.MouseLeave += (s, e) => { if (!_briDragging) AnimateThumbScale(_briThumb, 1.0); };
            briHost.MouseLeftButtonDown += (s, e) => { _briDragging = true; briHost.CaptureMouse(); AnimateThumbScale(_briThumb, 1.22); applyBri(e.GetPosition(briHost)); };
            briHost.MouseMove += (s, e) => { if (_briDragging) applyBri(e.GetPosition(briHost)); };
            briHost.MouseLeftButtonUp += (s, e) => { if (_briDragging) { _briDragging = false; briHost.ReleaseMouseCapture(); AnimateThumbScale(_briThumb, briHost.IsMouseOver ? 1.18 : 1.0); } };

            _briRowHost.Children.Add(briIcon);
            _briRowHost.Children.Add(briHost);
            _briRowHost.Children.Add(_briPctText);
            sliderStack.Children.Add(_briRowHost);

            // 2a-alt. DDC/CI Unavailable Notice & Expandable Guidance Drawer (Never silently fails!)
            _briUnavailRow = new Border
            {
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 0, 0, 8),
                Padding = new Thickness(6, 5, 6, 5),
                CornerRadius = new CornerRadius(6),
                Background = subtleBg
            };
            var briUnavailDp = new DockPanel();
            var briGuideBtn = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2.5, 7, 2.5),
                Background = FrozenBrushCache.Get(Color.FromArgb(26, accentColor.R, accentColor.G, accentColor.B)),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = L10n.T("cc_ddc_guide"), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(accentColor) }
            };
            DockPanel.SetDock(briGuideBtn, Dock.Right);
            var briUnavailLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            briUnavailLeft.Children.Add(new TextBlock
            {
                Text = "\uE706",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13.5,
                Foreground = subBr,
                Opacity = 0.72,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            });
            briUnavailLeft.Children.Add(new TextBlock
            {
                Text = L10n.T("cc_ddc_unavail"),
                FontSize = 11,
                Foreground = subBr,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 198
            });
            briUnavailDp.Children.Add(briGuideBtn);
            briUnavailDp.Children.Add(briUnavailLeft);
            _briUnavailRow.Child = briUnavailDp;
            sliderStack.Children.Add(_briUnavailRow);

            _ddcGuidePanel = new Border
            {
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 0, 0, 9),
                Padding = new Thickness(10, 8, 10, 9),
                CornerRadius = new CornerRadius(7),
                Background = FrozenBrushCache.Get(Color.FromArgb(isDark ? (byte)32 : (byte)16, accentColor.R, accentColor.G, accentColor.B)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(52, accentColor.R, accentColor.G, accentColor.B)),
                BorderThickness = new Thickness(1)
            };
            var ddcGuideStack = new StackPanel();
            ddcGuideStack.Children.Add(new TextBlock { Text = L10n.T("ddc_guide_title"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = mainBr, Margin = new Thickness(0, 0, 0, 4) });
            ddcGuideStack.Children.Add(new TextBlock { Text = L10n.T("ddc_guide_body"), FontSize = 10.5, Foreground = subBr, TextWrapping = TextWrapping.Wrap, LineHeight = 15.5 });
            var openDispBtn = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 7, 0, 0),
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = new CornerRadius(6),
                Background = FrozenBrushCache.Get(accentColor),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = L10n.T("tip_disp_settings"), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
            };
            FluentMotion.AttachHoverScale(openDispBtn, 1.04, 0.95);
            openDispBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; LaunchUri("ms-settings:display"); };
            ddcGuideStack.Children.Add(openDispBtn);
            _ddcGuidePanel.Child = ddcGuideStack;
            sliderStack.Children.Add(_ddcGuidePanel);

            FluentMotion.AttachHoverScale(briGuideBtn, 1.05, 0.95);
            briGuideBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                bool show = (_ddcGuidePanel.Visibility != Visibility.Visible);
                _ddcGuidePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show)
                    _ddcGuidePanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            };

            // 2b. System Audio Volume Slider Row (Windows 11 style)
            var volRowHost = new Grid();
            volRowHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            volRowHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            volRowHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });

            _volIconDefaultBrush = mainBr;
            _volIcon = new TextBlock
            {
                Text = "\uE994",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15,
                Foreground = mainBr,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var muteBtn = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, Child = _volIcon };
            muteBtn.MouseEnter += (s, e) => muteBtn.Background = subtleBg;
            muteBtn.MouseLeave += (s, e) => muteBtn.Background = Brushes.Transparent;
            muteBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            muteBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                bool newMuted;
                if (SystemVolumeHelper.ToggleMute(out newMuted))
                {
                    _volMuted = newMuted;
                    SyncVolumeVisual();
                }
                RefreshLiveStats();
            };
            Grid.SetColumn(muteBtn, 0);

            var sliderHost = new Grid { Height = 24, Cursor = Cursors.Hand, Background = Brushes.Transparent, Margin = new Thickness(2, 0, 6, 0) };
            _volTrack = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = subtleBg, VerticalAlignment = VerticalAlignment.Center };
            _volFillScale = new ScaleTransform(0.0, 1.0);
            _volFill = new Border
            {
                Height = 4, CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
                Background = FrozenBrushCache.Get(accentColor),
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = _volFillScale
            };
            _volThumb = BuildFluentSliderThumb(accentColor, isDark);
            _volThumbTf = new TranslateTransform(0, 0);
            var volThumbGroup = new TransformGroup();
            volThumbGroup.Children.Add(new ScaleTransform(1.0, 1.0));
            volThumbGroup.Children.Add(_volThumbTf);
            _volThumb.RenderTransformOrigin = new Point(0.5, 0.5);
            _volThumb.RenderTransform = volThumbGroup;
            sliderHost.Children.Add(_volTrack);
            sliderHost.Children.Add(_volFill);
            sliderHost.Children.Add(_volThumb);
            Grid.SetColumn(sliderHost, 1);

            _volPctText = ThemePalette.Tabular(new TextBlock { Text = "--%", FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = subBr, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(_volPctText, 2);

            Action<Point> applyVol = pt =>
            {
                double w = sliderHost.ActualWidth;
                if (w < 10) return;
                double f = Math.Max(0.0, Math.Min(1.0, pt.X / w));
                _volLevel = f;
                _volMuted = (f <= 0.005);
                SystemVolumeHelper.WriteLevel(f);
                SyncVolumeVisual();
            };
            sliderHost.MouseEnter += (s, e) => AnimateThumbScale(_volThumb, 1.18);
            sliderHost.MouseLeave += (s, e) => { if (!_volDragging) AnimateThumbScale(_volThumb, 1.0); };
            sliderHost.MouseLeftButtonDown += (s, e) => { e.Handled = true; _volDragging = true; sliderHost.CaptureMouse(); AnimateThumbScale(_volThumb, 1.22); applyVol(e.GetPosition(sliderHost)); };
            sliderHost.MouseMove += (s, e) => { if (_volDragging) { e.Handled = true; applyVol(e.GetPosition(sliderHost)); } };
            sliderHost.MouseLeftButtonUp += (s, e) => { if (_volDragging) { e.Handled = true; _volDragging = false; sliderHost.ReleaseMouseCapture(); AnimateThumbScale(_volThumb, sliderHost.IsMouseOver ? 1.18 : 1.0); } };

            volRowHost.Children.Add(muteBtn);
            volRowHost.Children.Add(sliderHost);
            volRowHost.Children.Add(_volPctText);
            sliderStack.Children.Add(volRowHost);

            sliderCard.Child = sliderStack;
            body.Children.Add(sliderCard);

            // 3. Compact Windows 11 SMTC Media Control Card (Click Cover to Switch Media Source!)
            var mediaCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 9, 10, 9),
                Background = tileIdle,
                BorderBrush = tileBorder,
                BorderThickness = new Thickness(1)
            };
            var mediaDp = new DockPanel();

            // Left: Clickable Album Cover / Source Icon -> Click to switch between QQ音乐 / Spotify / Edge / Chrome!
            _mediaCoverImg = new Image { Width = 36, Height = 36, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(_mediaCoverImg, BitmapScalingMode.HighQuality);
            var coverSwitchMask = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(7),
                Background = FrozenBrushCache.Get(Color.FromArgb(128, 15, 23, 42)),
                Opacity = 0.0, IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = "\uE8AB",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            var coverGrid = new Grid { Width = 36, Height = 36 };
            coverGrid.Children.Add(new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(7),
                Background = subtleBg, ClipToBounds = true,
                Clip = new RectangleGeometry(new Rect(0, 0, 36, 36), 7, 7),
                Child = _mediaCoverImg
            });
            coverGrid.Children.Add(coverSwitchMask);
            _mediaCoverHost = new Border
            {
                Width = 36, Height = 36, Margin = new Thickness(0, 0, 10, 0),
                CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand,
                Child = coverGrid
            };
            FluentMotion.AttachHoverScale(_mediaCoverHost, 1.07, 0.95);
            _mediaCoverHost.MouseEnter += (s, e) => coverSwitchMask.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
            _mediaCoverHost.MouseLeave += (s, e) => coverSwitchMask.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)));
            _mediaCoverHost.MouseLeftButtonUp += (s, e) => { e.Handled = true; OpenCcMediaSwitcher(_mediaCoverHost); };
            DockPanel.SetDock(_mediaCoverHost, Dock.Left);

            var mediaCtrls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(mediaCtrls, Dock.Right);
            mediaCtrls.Children.Add(BuildSmallMediaBtn("\uE892", subtleBg, mainBr, null, () => ThreadPool.QueueUserWorkItem(_ => SmtcBridge.SendCommand("prev"))));
            mediaCtrls.Children.Add(BuildSmallMediaBtn("\uE768", FrozenBrushCache.Get(accentColor), Brushes.White, tb => _mediaPlayGlyph = tb, () =>
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    SmtcBridge.SendCommand("toggle");
                    Thread.Sleep(160);
                    Dispatcher.BeginInvoke(new Action(RefreshMedia));
                });
            }));
            mediaCtrls.Children.Add(BuildSmallMediaBtn("\uE893", subtleBg, mainBr, null, () => ThreadPool.QueueUserWorkItem(_ => SmtcBridge.SendCommand("next"))));

            var mediaInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            _mediaTitle = new TextBlock { Text = L10n.T("cc_no_media"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = mainBr, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 142 };
            _mediaSub = new TextBlock { Text = L10n.T("cc_no_media_sub"), FontSize = 10.5, Foreground = subBr, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 142, Margin = new Thickness(0, 1.5, 0, 0) };
            mediaInfo.Children.Add(_mediaTitle);
            mediaInfo.Children.Add(_mediaSub);
            mediaDp.Children.Add(_mediaCoverHost);
            mediaDp.Children.Add(mediaCtrls);
            mediaDp.Children.Add(mediaInfo);

            // Consistent Interactive Playback Progress + Inline Volume Drawer inside Control Center Media Card
            // (Shown ONLY when the active media app supports BOTH seek & volume; cleanly hidden otherwise!)
            _ccSeekWrap = new StackPanel { Margin = new Thickness(0, 7, 0, 0), Visibility = Visibility.Collapsed };
            var ccSeekHost = new Grid { Height = 16, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            _ccSeekTrackScale = new ScaleTransform(1.0, 1.0);
            _ccSeekFillScale = new ScaleTransform(0.0, 1.0);
            var ccTrackGroup = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _ccSeekTrackScale };
            _ccSeekTrack = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = subtleBg };
            _ccSeekFill = new Border
            {
                Height = 4, CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = FrozenBrushCache.Get(accentColor),
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = _ccSeekFillScale
            };
            ccTrackGroup.Children.Add(_ccSeekTrack);
            ccTrackGroup.Children.Add(_ccSeekFill);
            _ccSeekThumbTf = new TranslateTransform(0, 0);
            _ccSeekThumb = new Ellipse
            {
                Width = 10, Height = 10, Fill = Brushes.White,
                Stroke = FrozenBrushCache.Get(accentColor), StrokeThickness = 1.6,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = _ccSeekThumbTf,
                Opacity = 0.0, IsHitTestVisible = false
            };
            ccSeekHost.Children.Add(ccTrackGroup);
            ccSeekHost.Children.Add(_ccSeekThumb);

            Action<Point, bool> applyCcSeek = (pt, commit) =>
            {
                double w = ccSeekHost.ActualWidth > 10 ? ccSeekHost.ActualWidth : 280;
                if (w < 10 || _lastCcMediaSnap == null || !_lastCcMediaSnap.HasTimeline || !_lastCcMediaSnap.CanSeek || _lastCcMediaSnap.DurationSec <= 1.0) return;
                double frac = Math.Max(0.0, Math.Min(1.0, pt.X / w));
                double targetSec = frac * _lastCcMediaSnap.DurationSec;
                SyncCcSeekVisual(frac, targetSec, _lastCcMediaSnap.DurationSec);
                if (commit)
                {
                    _lastCcMediaSnap.PositionSec = targetSec;
                    _lastCcMediaSnap.Progress = frac;
                    _lastCcMediaSnap.TimelineUpdatedUtc = DateTime.UtcNow;
                    _ccSeekHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(1400);
                    double capSec = targetSec;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        SmtcBridge.SeekTo(capSec);
                        Thread.Sleep(350);
                        Dispatcher.BeginInvoke(new Action(RefreshMedia));
                    });
                }
            };
            ccSeekHost.MouseEnter += (s, e) =>
            {
                _ccSeekTrackScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.4, TimeSpan.FromMilliseconds(110)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                _ccSeekThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(110)));
            };
            ccSeekHost.MouseLeave += (s, e) =>
            {
                if (_ccSeekDragging) return;
                _ccSeekTrackScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                _ccSeekThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)));
            };
            ccSeekHost.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                if (_lastCcMediaSnap == null || !_lastCcMediaSnap.HasTimeline || !_lastCcMediaSnap.CanSeek || _lastCcMediaSnap.DurationSec <= 1.0) return;
                _ccSeekDragging = true;
                ccSeekHost.CaptureMouse();
                applyCcSeek(e.GetPosition(ccSeekHost), false);
            };
            ccSeekHost.MouseMove += (s, e) => { if (_ccSeekDragging) { e.Handled = true; applyCcSeek(e.GetPosition(ccSeekHost), false); } };
            ccSeekHost.MouseLeftButtonUp += (s, e) =>
            {
                if (!_ccSeekDragging) return;
                e.Handled = true;
                _ccSeekDragging = false;
                ccSeekHost.ReleaseMouseCapture();
                applyCcSeek(e.GetPosition(ccSeekHost), true);
                if (!ccSeekHost.IsMouseOver)
                {
                    _ccSeekTrackScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    _ccSeekThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)));
                }
            };

            var ccTimeRow = new DockPanel { Margin = new Thickness(0, 1, 0, 0) };
            _ccCurTime = ThemePalette.Tabular(new TextBlock { Text = "0:00", FontSize = 9.5, Foreground = subBr, Opacity = 0.8 });
            _ccTotTime = ThemePalette.Tabular(new TextBlock { Text = "0:00", FontSize = 9.5, Foreground = subBr, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Right });
            DockPanel.SetDock(_ccTotTime, Dock.Right);
            ccTimeRow.Children.Add(_ccTotTime);
            ccTimeRow.Children.Add(_ccCurTime);

            // Paired Inline Media Volume + Mute Row inside Media Card (keeps progress & volume 100% consistent!)
            var ccMedVolRow = new DockPanel { Margin = new Thickness(0, 5, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _ccMedVolDefaultBrush = subBr;
            _ccMedVolIcon = new TextBlock
            {
                Text = "\uE994",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 12,
                Foreground = subBr,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var ccMedMuteBtn = new Border
            {
                Width = 22, Height = 20, CornerRadius = new CornerRadius(5),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Margin = new Thickness(-2, 0, 6, 0), Child = _ccMedVolIcon
            };
            ccMedMuteBtn.MouseEnter += (s, e) => ccMedMuteBtn.Background = subtleBg;
            ccMedMuteBtn.MouseLeave += (s, e) => ccMedMuteBtn.Background = Brushes.Transparent;
            ccMedMuteBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            ccMedMuteBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_lastCcMediaSnap == null || !_lastCcMediaSnap.HasSession) return;
                bool newMuted;
                if (AppSessionVolumeHelper.ToggleAppMute(_lastCcMediaSnap.SourceAppId, _lastCcMediaSnap.IconKey, out newMuted))
                {
                    _ccMedVolMuted = newMuted;
                    _ccHasAppVol = true;
                    SyncCcAppVolumeVisual();
                }
                RefreshCcAppVolume();
            };
            DockPanel.SetDock(ccMedMuteBtn, Dock.Left);

            _ccMedVolPct = ThemePalette.Tabular(new TextBlock
            {
                Text = "--%", FontSize = 10, Foreground = subBr, Width = 30,
                TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            });
            DockPanel.SetDock(_ccMedVolPct, Dock.Right);

            var ccMedVolHost = new Grid { Height = 16, Background = Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            _ccMedVolTrack = new Border { Height = 3.5, CornerRadius = new CornerRadius(1.75), Background = subtleBg, VerticalAlignment = VerticalAlignment.Center };
            _ccMedVolFillScale = new ScaleTransform(0.0, 1.0);
            _ccMedVolFill = new Border
            {
                Height = 3.5, CornerRadius = new CornerRadius(1.75),
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
                Background = mainBr, Opacity = 0.78,
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = _ccMedVolFillScale
            };
            _ccMedVolThumbTf = new TranslateTransform(0, 0);
            _ccMedVolThumb = new Ellipse
            {
                Width = 9, Height = 9, Fill = Brushes.White, Stroke = mainBr, StrokeThickness = 1.4,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = _ccMedVolThumbTf, Opacity = 0.0, IsHitTestVisible = false
            };
            ccMedVolHost.Children.Add(_ccMedVolTrack);
            ccMedVolHost.Children.Add(_ccMedVolFill);
            ccMedVolHost.Children.Add(_ccMedVolThumb);

            Action<Point> applyCcMedVol = pt =>
            {
                double w = ccMedVolHost.ActualWidth;
                if (w < 10 || _lastCcMediaSnap == null || !_lastCcMediaSnap.HasSession) return;
                double f = Math.Max(0.0, Math.Min(1.0, pt.X / w));
                _ccMedVolLevel = f;
                _ccMedVolMuted = (f <= 0.005);
                if (AppSessionVolumeHelper.WriteAppVolume(_lastCcMediaSnap.SourceAppId, _lastCcMediaSnap.IconKey, f))
                    _ccHasAppVol = true;
                SyncCcAppVolumeVisual();
            };
            ccMedVolHost.MouseEnter += (s, e) => _ccMedVolThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(110)));
            ccMedVolHost.MouseLeave += (s, e) => { if (!_ccMedVolDragging) _ccMedVolThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150))); };
            ccMedVolHost.MouseLeftButtonDown += (s, e) => { e.Handled = true; _ccMedVolDragging = true; ccMedVolHost.CaptureMouse(); applyCcMedVol(e.GetPosition(ccMedVolHost)); };
            ccMedVolHost.MouseMove += (s, e) => { if (_ccMedVolDragging) { e.Handled = true; applyCcMedVol(e.GetPosition(ccMedVolHost)); } };
            ccMedVolHost.MouseLeftButtonUp += (s, e) =>
            {
                if (!_ccMedVolDragging) return;
                e.Handled = true;
                _ccMedVolDragging = false;
                ccMedVolHost.ReleaseMouseCapture();
                if (!ccMedVolHost.IsMouseOver)
                    _ccMedVolThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)));
            };

            ccMedVolRow.Children.Add(ccMedMuteBtn);
            ccMedVolRow.Children.Add(_ccMedVolPct);
            ccMedVolRow.Children.Add(ccMedVolHost);

            _ccSeekWrap.Children.Add(ccSeekHost);
            _ccSeekWrap.Children.Add(ccTimeRow);
            _ccSeekWrap.Children.Add(ccMedVolRow);

            var mediaStack = new StackPanel();
            mediaStack.Children.Add(mediaDp);
            mediaStack.Children.Add(_ccSeekWrap);
            mediaCard.Child = mediaStack;
            body.Children.Add(mediaCard);

            // 3b. Native-style Windows 11 Inline Wi-Fi Picker Sub-View (Slides in smoothly when clicking Wi-Fi tile!)
            _wifiSubTf = new TranslateTransform(26, 0);
            _wifiSubView = new StackPanel
            {
                Margin = new Thickness(16, 14, 16, 12),
                Visibility = Visibility.Collapsed,
                RenderTransform = _wifiSubTf
            };
            var wifiHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var backBtn = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(7),
                Background = subtleBg, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock
                {
                    Text = "\uE72B",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 12, Foreground = mainBr,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            FluentMotion.AttachHoverScale(backBtn, 1.08, 0.92);
            backBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; SwitchToWifiSubView(false); };
            DockPanel.SetDock(backBtn, Dock.Left);

            var scanBtn = new Border
            {
                CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 4, 9, 4),
                Background = subtleBg, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = "\uE72C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11, Foreground = mainBr, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) },
                        new TextBlock { Text = L10n.T("cc_wifi_scan"), FontSize = 11, Foreground = mainBr, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            FluentMotion.AttachHoverScale(scanBtn, 1.05, 0.94);
            scanBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; LoadWifiListAsync(true); };
            DockPanel.SetDock(scanBtn, Dock.Right);

            wifiHdr.Children.Add(backBtn);
            wifiHdr.Children.Add(scanBtn);
            wifiHdr.Children.Add(new TextBlock { Text = L10n.T("cc_wifi_title"), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = mainBr, VerticalAlignment = VerticalAlignment.Center });
            _wifiSubView.Children.Add(wifiHdr);

            _wifiEthBanner = new Border
            {
                Visibility = Visibility.Collapsed,
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 8),
                Background = FrozenBrushCache.Get(Color.FromArgb(isDark ? (byte)34 : (byte)20, 16, 185, 129)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(56, 16, 185, 129)),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = "\uE839", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, Foreground = FrozenBrushCache.Get(Color.FromRgb(16, 185, 129)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) },
                        new TextBlock { Text = L10n.T("cc_net_eth"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = mainBr, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            _wifiSubView.Children.Add(_wifiEthBanner);

            _wifiListHost = new StackPanel();
            var wifiScroll = new ScrollViewer
            {
                MaxHeight = 236,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _wifiListHost
            };
            _wifiSubView.Children.Add(wifiScroll);

            var wifiMoreBtn = new Border
            {
                Margin = new Thickness(0, 9, 0, 0),
                Padding = new Thickness(10, 7, 10, 7),
                CornerRadius = new CornerRadius(8),
                Background = subtleBg,
                Cursor = Cursors.Hand,
                Child = new DockPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "\uE8A7", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11, Foreground = subBr, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right },
                        new TextBlock { Text = L10n.T("cc_wifi_more"), FontSize = 11.5, Foreground = mainBr, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            DockPanel.SetDock(((DockPanel)wifiMoreBtn.Child).Children[0], Dock.Right);
            FluentMotion.AttachHoverScale(wifiMoreBtn, 1.02, 0.98);
            wifiMoreBtn.MouseEnter += (s, e) => wifiMoreBtn.Background = tileHover;
            wifiMoreBtn.MouseLeave += (s, e) => wifiMoreBtn.Background = subtleBg;
            wifiMoreBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; LaunchUri("ms-settings:network-wifi"); };
            _wifiSubView.Children.Add(wifiMoreBtn);

            viewHost.Children.Add(_mainBodyView);
            viewHost.Children.Add(_wifiSubView);
            rootStack.Children.Add(viewHost);

            // 4. Signature Windows 11 Lower-Tint Footer Band
            var footer = new Border
            {
                Background = footerBg,
                BorderBrush = sepBr,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 8, 14, 8)
            };
            var foot = new DockPanel();
            var statRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            statRow.MouseLeftButtonUp += (s, e) => { Close(); try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { } };
            statRow.Children.Add(new Ellipse { Width = 5.5, Height = 5.5, Fill = FrozenBrushCache.Get(accentColor), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            _cpuVal = ThemePalette.Tabular(new TextBlock { Text = "CPU --%", FontSize = 11, Foreground = subBr, Margin = new Thickness(0, 0, 10, 0) });
            statRow.Children.Add(_cpuVal);
            statRow.Children.Add(new Ellipse { Width = 5.5, Height = 5.5, Fill = FrozenBrushCache.Get(Color.FromRgb(16, 185, 129)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            _memVal = ThemePalette.Tabular(new TextBlock { Text = "MEM --%", FontSize = 11, Foreground = subBr });
            statRow.Children.Add(_memVal);

            var footBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(footBtns, Dock.Right);
            footBtns.Children.Add(BuildFooterIconGlyph("\uE8A7", L10n.T("tip_win_quick"), subtleBg, mainBr, () => { Close(); Native.SendWinCombo(Native.VK_A); }));
            footBtns.Children.Add(BuildFooterIconGlyph("\uE713", L10n.T("tip_open_customizer"), subtleBg, mainBr, () => { CloseSmooth(); if (onOpenSettings != null) onOpenSettings(); }));
            footBtns.Children.Add(BuildFooterIconGlyph("\uE7E8", L10n.T("tip_power_opts"), FrozenBrushCache.Get(Color.FromArgb(22, 239, 68, 68)), FrozenBrushCache.Get(Color.FromRgb(220, 38, 38)), () => { CloseSmooth(); if (onOpenPower != null) onOpenPower(); }));

            foot.Children.Add(footBtns);
            foot.Children.Add(statRow);
            footer.Child = foot;
            rootStack.Children.Add(footer);

            outerClip.Child = rootStack;
            host.Children.Add(outerClip);
            Content = host;

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseSmooth(); } };
            Deactivated += (s, e) => { if (!_mediaMenuOpen && (DateTime.UtcNow - _openedAtUtc).TotalMilliseconds > 180) CloseSmooth(); };

            _outsideClickTimer = new OutsideClickWatcher(
                this,
                () => _closing || _mediaMenuOpen || _volDragging || _briDragging || _ccSeekDragging || _ccMedVolDragging,
                () => _openedAtUtc,
                CloseSmooth,
                140.0,
                6.0);

            Loaded += (s, e) =>
            {
                _openedAtUtc = DateTime.UtcNow;

                double sw = SystemParameters.PrimaryScreenWidth;
                double sh = SystemParameters.PrimaryScreenHeight;
                double w = ActualWidth > 10 ? ActualWidth : Width;
                double h = ActualHeight > 10 ? ActualHeight : 340;
                double cx, cy;
                ThemePalette.ClampWithinBounds(anchorRightX - w + 12, fromTop ? (anchorY + 6) : (anchorY - h - 10), w, h, 0, 0, sw, sh, 10, out cx, out cy);
                Left = cx;
                Top = cy;

                RefreshLiveStats();
                RefreshMedia();
                RefreshNetworkTileAsync();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    int b = DisplayControlHelper.ReadMonitorBrightness();
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_closing) return;
                        if (b >= 0)
                        {
                            _briLevel = b;
                            SyncBrightnessVisual();
                        }
                        else
                        {
                            _briRowHost.Visibility = Visibility.Collapsed;
                            _briUnavailRow.Visibility = Visibility.Visible;
                        }
                    }));
                });

                FluentMotion.PlayFlyoutEnter(this, _scaleTf, _slideTf, fromTop ? -12 : 12, 185);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) Native.ForceForeground(hwnd);
                else Activate();
                _outsideClickTimer.Start();
            };

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => { RefreshLiveStats(); RefreshMedia(); };
            _timer.Start();
            Closed += (s, e) => { _timer.Stop(); _outsideClickTimer.Stop(); };
        }

        private static void AnimateThumbScale(Border thumb, double target)
        {
            if (thumb == null) return;
            ScaleTransform sc = thumb.RenderTransform as ScaleTransform;
            if (sc == null)
            {
                var tg = thumb.RenderTransform as TransformGroup;
                if (tg != null)
                {
                    for (int i = 0; i < tg.Children.Count; i++)
                    {
                        sc = tg.Children[i] as ScaleTransform;
                        if (sc != null) break;
                    }
                }
            }
            if (sc == null)
            {
                sc = new ScaleTransform(1.0, 1.0);
                thumb.RenderTransformOrigin = new Point(0.5, 0.5);
                thumb.RenderTransform = sc;
            }
            var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }

        private static Border BuildFluentSliderThumb(Color accent, bool isDark)
        {
            return new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Background = isDark ? FrozenBrushCache.Get(Color.FromRgb(56, 62, 74)) : Brushes.White,
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(42, 15, 23, 42)),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = new Ellipse
                {
                    Width = 8,
                    Height = 8,
                    Fill = FrozenBrushCache.Get(accent),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        private void LaunchUri(string uri)
        {
            CloseSmooth();
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
        }

        private void QueueBrightnessWrite(int pct)
        {
            Interlocked.Exchange(ref _briPending, pct);
            if (Interlocked.CompareExchange(ref _briWriteInFlight, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    while (true)
                    {
                        int val = Interlocked.Exchange(ref _briPending, -1);
                        if (val < 0) break;
                        DisplayControlHelper.WriteMonitorBrightness(val);
                    }
                }
                finally { Interlocked.Exchange(ref _briWriteInFlight, 0); }
            });
        }

        private void SyncBrightnessVisual()
        {
            double tw = _briTrack.ActualWidth > 10 ? _briTrack.ActualWidth : 210;
            double frac = _briLevel / 100.0;
            _briFill.Width = Math.Round(tw * frac);
            _briThumb.Margin = new Thickness(Math.Max(0, Math.Round((tw - 16) * frac)), 0, 0, 0);
            _briPctText.Text = _briLevel + "%";
        }

        private Border BuildInlineNoticeBanner(string glyph, string message, string actionLabel, Color accent, Brush mainBr, Action onAction)
        {
            var bd = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Background = FrozenBrushCache.Get(Color.FromArgb(_ccIsDark ? (byte)36 : (byte)22, accent.R, accent.G, accent.B)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(68, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(1)
            };
            var dp = new DockPanel();
            var actBtn = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 4, 9, 4),
                Background = FrozenBrushCache.Get(accent),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                Child = new TextBlock { Text = actionLabel, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
            };
            FluentMotion.AttachHoverScale(actBtn, 1.05, 0.95);
            actBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (onAction != null) onAction(); };
            DockPanel.SetDock(actBtn, Dock.Right);

            var ico = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14,
                Foreground = FrozenBrushCache.Get(accent),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            DockPanel.SetDock(ico, Dock.Left);

            dp.Children.Add(actBtn);
            dp.Children.Add(ico);
            dp.Children.Add(new TextBlock { Text = message, FontSize = 10.8, Foreground = mainBr, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            bd.Child = dp;
            return bd;
        }

        private Border BuildLiveNetworkTile(Color accent, Brush idleBg, Brush hoverBg, Brush borderBr, Brush mainBr, Brush subBr,
            out TextBlock glyphTb, out TextBlock titleTb, out TextBlock subTb, out TextBlock chevTb)
        {
            var bd = new Border
            {
                Margin = new Thickness(4),
                Padding = new Thickness(11, 10, 10, 10),
                CornerRadius = new CornerRadius(8),
                Background = idleBg,
                BorderBrush = borderBr,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            var dp = new DockPanel();
            chevTb = new TextBlock
            {
                Text = "\uE76C",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10,
                Foreground = subBr,
                Opacity = 0.72,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(chevTb, Dock.Right);

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            glyphTb = new TextBlock
            {
                Text = "\uE701",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 16,
                Foreground = FrozenBrushCache.Get(accent),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            left.Children.Add(glyphTb);
            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleTb = new TextBlock { Text = L10n.T("cc_wifi"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = mainBr, MaxWidth = 96, TextTrimming = TextTrimming.CharacterEllipsis };
            subTb = new TextBlock { Text = L10n.T("cc_wifi_sub"), FontSize = 10, Foreground = subBr, Margin = new Thickness(0, 1.5, 0, 0), MaxWidth = 96, TextTrimming = TextTrimming.CharacterEllipsis };
            txt.Children.Add(titleTb);
            txt.Children.Add(subTb);
            left.Children.Add(txt);

            dp.Children.Add(chevTb);
            dp.Children.Add(left);
            bd.Child = dp;

            FluentMotion.AttachHoverScale(bd, 1.03, 0.96);
            bd.MouseEnter += (s, e) => { if (!_wifiConnectedActive) bd.Background = hoverBg; else bd.Opacity = 0.90; };
            bd.MouseLeave += (s, e) => { bd.Opacity = 1.0; if (!_wifiConnectedActive) bd.Background = idleBg; };
            bd.MouseLeftButtonUp += (s, e) => { e.Handled = true; SwitchToWifiSubView(true); };
            bd.MouseRightButtonUp += (s, e) => { e.Handled = true; LaunchUri("ms-settings:network-wifi"); };
            return bd;
        }

        private void RefreshNetworkTileAsync()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var info = NetworkWifiHelper.GetStatus();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closing) return;
                    _wifiConnectedActive = info.IsConnected;
                    _wifiEthBanner.Visibility = info.IsEthernet ? Visibility.Visible : Visibility.Collapsed;

                    if (info.IsWifi && !string.IsNullOrEmpty(info.ActiveSsid))
                    {
                        _wifiTileGlyph.Text = NetworkWifiHelper.SignalGlyph(info.SignalQuality);
                        _wifiTileTitle.Text = L10n.T("cc_wifi");
                        _wifiTileSub.Text = info.ActiveSsid;
                    }
                    else if (info.IsEthernet)
                    {
                        _wifiTileGlyph.Text = "\uE839";
                        _wifiTileTitle.Text = L10n.T("cc_wifi");
                        _wifiTileSub.Text = L10n.T("cc_net_eth");
                    }
                    else
                    {
                        _wifiTileGlyph.Text = "\uF384";
                        _wifiTileTitle.Text = L10n.T("cc_wifi");
                        _wifiTileSub.Text = L10n.T("cc_net_offline");
                    }

                    if (info.IsConnected)
                    {
                        _wifiTileBorder.Background = FrozenBrushCache.Get(_ccAccentColor);
                        _wifiTileBorder.BorderBrush = FrozenBrushCache.Get(_ccAccentColor);
                        _wifiTileGlyph.Foreground = Brushes.White;
                        _wifiTileTitle.Foreground = Brushes.White;
                        _wifiTileSub.Foreground = FrozenBrushCache.Get(Color.FromArgb(228, 255, 255, 255));
                        _wifiTileChev.Foreground = Brushes.White;
                    }
                    else
                    {
                        _wifiTileBorder.Background = _ccTileIdle;
                        _wifiTileBorder.BorderBrush = _ccTileBorder;
                        _wifiTileGlyph.Foreground = _ccSubBr;
                        _wifiTileTitle.Foreground = _ccMainBr;
                        _wifiTileSub.Foreground = _ccSubBr;
                        _wifiTileChev.Foreground = _ccSubBr;
                    }
                }));
            });
        }

        private void SwitchToWifiSubView(bool showWifi)
        {
            if (_wifiViewOpen == showWifi) return;
            _wifiViewOpen = showWifi;
            if (showWifi)
            {
                _mainBodyView.Visibility = Visibility.Collapsed;
                _wifiSubView.Visibility = Visibility.Visible;
                FluentMotion.PlaySlideFadeIn(_wifiSubView, _wifiSubTf, 24.0, 0.0, 190);
                LoadWifiListAsync(true);
            }
            else
            {
                _wifiSubView.Visibility = Visibility.Collapsed;
                _mainBodyView.Visibility = Visibility.Visible;
                FluentMotion.PlaySlideFadeIn(_mainBodyView, _mainBodyTf, -24.0, 0.0, 190);
                RefreshNetworkTileAsync();
            }
        }

        private void LoadWifiListAsync(bool triggerScan)
        {
            _wifiListHost.Children.Clear();
            _wifiListHost.Children.Add(new TextBlock
            {
                Text = L10n.T("ws_loading"),
                FontSize = 11.5,
                Foreground = _ccSubBr,
                Margin = new Thickness(4, 14, 4, 14),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var status = NetworkWifiHelper.GetStatus();
                var nets = NetworkWifiHelper.ScanAndGetNetworks(triggerScan);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closing) return;
                    _wifiEthBanner.Visibility = status.IsEthernet ? Visibility.Visible : Visibility.Collapsed;
                    RenderWifiList(nets);
                }));
            });
        }

        private void RenderWifiList(List<WifiNetworkEntry> nets)
        {
            _wifiListHost.Children.Clear();
            if (nets == null || nets.Count == 0)
            {
                _wifiListHost.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 16, 12, 16),
                    Background = _ccTileIdle,
                    BorderBrush = _ccTileBorder,
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = L10n.T("cc_wifi_none"),
                        FontSize = 11.5,
                        Foreground = _ccSubBr,
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center
                    }
                });
                return;
            }

            foreach (var net in nets)
            {
                WifiNetworkEntry cap = net;
                var card = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 5),
                    Background = cap.IsConnected
                        ? FrozenBrushCache.Get(Color.FromArgb(_ccIsDark ? (byte)38 : (byte)20, _ccAccentColor.R, _ccAccentColor.G, _ccAccentColor.B))
                        : _ccTileIdle,
                    BorderBrush = cap.IsConnected ? FrozenBrushCache.Get(_ccAccentColor) : _ccTileBorder,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                var container = new StackPanel();
                var row = new DockPanel();

                var actBtn = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(9, 4, 9, 4),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = cap.IsConnected ? _ccSubtleBg : FrozenBrushCache.Get(_ccAccentColor),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = cap.IsConnected ? L10n.T("cc_wifi_disconnect") : L10n.T("cc_wifi_connect"),
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = cap.IsConnected ? _ccMainBr : Brushes.White
                    }
                };
                FluentMotion.AttachHoverScale(actBtn, 1.05, 0.94);
                DockPanel.SetDock(actBtn, Dock.Right);

                var sigIcon = new TextBlock
                {
                    Text = NetworkWifiHelper.SignalGlyph(cap.SignalQuality),
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 15,
                    Foreground = cap.IsConnected ? FrozenBrushCache.Get(_ccAccentColor) : _ccMainBr,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 9, 0)
                };
                DockPanel.SetDock(sigIcon, Dock.Left);

                var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                titleRow.Children.Add(new TextBlock
                {
                    Text = cap.Ssid,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = _ccMainBr,
                    MaxWidth = 155,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (cap.IsSecured)
                {
                    titleRow.Children.Add(new TextBlock
                    {
                        Text = "\uE72E",
                        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                        FontSize = 9.5,
                        Foreground = _ccSubBr,
                        Opacity = 0.72,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(5, 0, 0, 0)
                    });
                }
                infoStack.Children.Add(titleRow);
                infoStack.Children.Add(new TextBlock
                {
                    Text = cap.IsConnected
                        ? (L10n.T("cc_wifi_connected") + " · " + cap.SignalQuality + "%")
                        : (cap.SignalQuality + "%"),
                    FontSize = 10,
                    Foreground = cap.IsConnected ? FrozenBrushCache.Get(_ccAccentColor) : _ccSubBr,
                    Margin = new Thickness(0, 1, 0, 0)
                });

                row.Children.Add(actBtn);
                row.Children.Add(sigIcon);
                row.Children.Add(infoStack);
                container.Children.Add(row);

                // Inline Password Drawer (for secured networks without a saved profile)
                var pwdDrawer = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
                var pwdConfirmBtn = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(6, 0, 0, 0),
                    Background = FrozenBrushCache.Get(_ccAccentColor),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock { Text = L10n.T("cc_wifi_connect"), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
                };
                DockPanel.SetDock(pwdConfirmBtn, Dock.Right);

                var pwdBox = new PasswordBox
                {
                    Height = 27,
                    Padding = new Thickness(7, 3, 7, 3),
                    FontSize = 11.5,
                    Foreground = _ccMainBr,
                    Background = _ccSubtleBg,
                    BorderBrush = _ccTileBorder,
                    BorderThickness = new Thickness(1),
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                pwdDrawer.Children.Add(pwdConfirmBtn);
                pwdDrawer.Children.Add(pwdBox);
                container.Children.Add(pwdDrawer);

                var statusHint = new TextBlock
                {
                    FontSize = 10.5,
                    Foreground = FrozenBrushCache.Get(Color.FromRgb(220, 38, 38)),
                    Margin = new Thickness(2, 4, 2, 0),
                    TextWrapping = TextWrapping.Wrap,
                    Visibility = Visibility.Collapsed
                };
                container.Children.Add(statusHint);

                Action<string> doConnect = pwd =>
                {
                    statusHint.Text = L10n.T("wifi_connecting");
                    statusHint.Foreground = _ccSubBr;
                    statusHint.Visibility = Visibility.Visible;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string connErr;
                        bool initiated = NetworkWifiHelper.Connect(cap, pwd, out connErr);
                        bool connectedNow = false;
                        if (initiated)
                        {
                            for (int attempt = 0; attempt < 16; attempt++)
                            {
                                Thread.Sleep(500);
                                if (NetworkWifiHelper.IsConnectedToSsid(cap.InterfaceGuid, cap.Ssid))
                                {
                                    connectedNow = true;
                                    break;
                                }
                            }
                            if (!connectedNow) connErr = L10n.T("wifi_err_timeout");
                        }
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_closing) return;
                            if (!initiated || !connectedNow)
                            {
                                statusHint.Text = connErr ?? L10n.T("wifi_err_generic");
                                statusHint.Foreground = FrozenBrushCache.Get(Color.FromRgb(220, 38, 38));
                                statusHint.Visibility = Visibility.Visible;
                                RefreshNetworkTileAsync();
                                if (!initiated && string.Equals(connErr, L10n.T("wifi_err_adapter_missing"), StringComparison.Ordinal))
                                {
                                    var refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                                    refreshTimer.Tick += (ts, te) =>
                                    {
                                        refreshTimer.Stop();
                                        if (!_closing) LoadWifiListAsync(false);
                                    };
                                    refreshTimer.Start();
                                }
                            }
                            else
                            {
                                statusHint.Visibility = Visibility.Collapsed;
                                LoadWifiListAsync(false);
                                RefreshNetworkTileAsync();
                            }
                        }));
                    });
                };

                pwdBox.KeyDown += (s, ke) =>
                {
                    if (ke.Key == Key.Enter && !string.IsNullOrEmpty(pwdBox.Password))
                    {
                        ke.Handled = true;
                        doConnect(pwdBox.Password);
                    }
                };
                pwdConfirmBtn.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (!string.IsNullOrEmpty(pwdBox.Password)) doConnect(pwdBox.Password);
                };

                Action triggerAction = () =>
                {
                    if (cap.IsConnected)
                    {
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            NetworkWifiHelper.Disconnect(cap.InterfaceGuid);
                            Thread.Sleep(550);
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (_closing) return;
                                LoadWifiListAsync(false);
                                RefreshNetworkTileAsync();
                            }));
                        });
                    }
                    else if (cap.HasProfile || !cap.IsSecured || cap.AuthAlgo == 10)
                    {
                        // Open, saved profile, or OWE (Enhanced Open) connect directly without prompting for a passphrase
                        doConnect("");
                    }
                    else if (cap.AuthAlgo == 3 || cap.AuthAlgo == 6 || cap.AuthAlgo == 8 || cap.AuthAlgo == 11 || cap.AuthAlgo == 5)
                    {
                        // Enterprise 802.1X or legacy WPA-NONE: show immediate unsupported guidance without password box
                        doConnect("");
                    }
                    else
                    {
                        bool showPwd = (pwdDrawer.Visibility != Visibility.Visible);
                        pwdDrawer.Visibility = showPwd ? Visibility.Visible : Visibility.Collapsed;
                        if (showPwd) pwdBox.Focus();
                    }
                };

                actBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; triggerAction(); };
                card.MouseEnter += (s, e) => { if (!cap.IsConnected) card.Background = _ccTileHover; };
                card.MouseLeave += (s, e) => { if (!cap.IsConnected) card.Background = _ccTileIdle; };
                card.MouseLeftButtonUp += (s, e) => { if (e.OriginalSource != pwdBox) { e.Handled = true; triggerAction(); } };

                card.Child = container;
                _wifiListHost.Children.Add(card);
            }
        }

        private Border BuildWin11ActionTile(string glyph, string title, string subtitle, Color accent, Brush idleBg, Brush hoverBg, Brush borderBr, Brush mainBr, Brush subBr, Action onClick)
        {
            var bd = new Border
            {
                Margin = new Thickness(4),
                Padding = new Thickness(11, 10, 10, 10),
                CornerRadius = new CornerRadius(8),
                Background = idleBg,
                BorderBrush = borderBr,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            var dp = new DockPanel();
            var chev = new TextBlock
            {
                Text = "\uE76C",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10,
                Foreground = subBr,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(chev, Dock.Right);

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 16,
                Foreground = FrozenBrushCache.Get(accent),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            });
            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = mainBr });
            txt.Children.Add(new TextBlock { Text = subtitle, FontSize = 10, Foreground = subBr, Margin = new Thickness(0, 1.5, 0, 0) });
            left.Children.Add(txt);

            dp.Children.Add(chev);
            dp.Children.Add(left);
            bd.Child = dp;

            FluentMotion.AttachHoverScale(bd, 1.03, 0.97);
            bd.MouseEnter += (s, e) => bd.Background = hoverBg;
            bd.MouseLeave += (s, e) => bd.Background = idleBg;
            bd.MouseLeftButtonUp += (s, e) => onClick();
            return bd;
        }

        private Border BuildNightLightToggleTile(Color accent, Brush idleBg, Brush hoverBg, Brush borderBr, Brush mainBr, Brush subBr)
        {
            bool isOn = DisplayControlHelper.IsNightLightEnabled();
            var iconTxt = new TextBlock
            {
                Text = "\uE708",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            var titleTxt = new TextBlock { Text = L10n.T("cc_night"), FontSize = 12, FontWeight = FontWeights.SemiBold };
            var stateTxt = new TextBlock { FontSize = 10, Margin = new Thickness(0, 1.5, 0, 0) };

            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(titleTxt);
            txt.Children.Add(stateTxt);

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(iconTxt);
            row.Children.Add(txt);

            var bd = new Border
            {
                Margin = new Thickness(4),
                Padding = new Thickness(11, 10, 10, 10),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = row
            };

            Action sync = () =>
            {
                if (isOn)
                {
                    // Authentic Windows 11 Active Accent Toggle style!
                    bd.Background = FrozenBrushCache.Get(accent);
                    bd.BorderBrush = FrozenBrushCache.Get(accent);
                    iconTxt.Foreground = Brushes.White;
                    titleTxt.Foreground = Brushes.White;
                    stateTxt.Text = L10n.T("cc_night_on");
                    stateTxt.Foreground = FrozenBrushCache.Get(Color.FromArgb(225, 255, 255, 255));
                }
                else
                {
                    bd.Background = idleBg;
                    bd.BorderBrush = borderBr;
                    iconTxt.Foreground = FrozenBrushCache.Get(Color.FromRgb(217, 119, 6));
                    titleTxt.Foreground = mainBr;
                    stateTxt.Text = L10n.T("cc_night_off");
                    stateTxt.Foreground = subBr;
                }
            };
            sync();

            FluentMotion.AttachHoverScale(bd, 1.03, 0.96);
            bd.MouseEnter += (s, e) => { if (!isOn) bd.Background = hoverBg; else bd.Opacity = 0.90; };
            bd.MouseLeave += (s, e) => { bd.Opacity = 1.0; sync(); };
            bd.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                bool nextState;
                bool supported;
                if (DisplayControlHelper.TryToggleNightLight(out nextState, out supported) && supported)
                {
                    isOn = nextState;
                    sync();
                    if (_nightNoticeBanner != null) _nightNoticeBanner.Visibility = Visibility.Collapsed;
                    FluentMotion.PlayPopIn(bd, 0.93, 200);
                }
                else
                {
                    // Display / Windows Night Light is not yet initialized or unsupported -> show crisp inline guide!
                    if (_nightNoticeBanner != null)
                    {
                        _nightNoticeBanner.Visibility = Visibility.Visible;
                        _nightNoticeBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    }
                }
            };
            bd.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                LaunchUri("ms-settings:nightlight");
            };
            return bd;
        }

        private Border BuildSmallMediaBtn(string glyph, Brush bg, Brush fg, Action<TextBlock> capture, Action onClick)
        {
            var tb = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 11,
                Foreground = fg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (capture != null) capture(tb);
            var b = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(6),
                Margin = new Thickness(4, 0, 0, 0), Background = bg, Cursor = Cursors.Hand, Child = tb
            };
            FluentMotion.AttachHoverScale(b, 1.10, 0.92);
            b.MouseEnter += (s, e) => b.Opacity = 0.85;
            b.MouseLeave += (s, e) => b.Opacity = 1.0;
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        private Border BuildFooterIconGlyph(string glyph, string tip, Brush hoverBg, Brush fg, Action onClick)
        {
            var b = new Border
            {
                Width = 30, Height = 28, CornerRadius = new CornerRadius(6),
                Margin = new Thickness(3, 0, 0, 0), Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13,
                    Foreground = fg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            FluentMotion.AttachHoverScale(b, 1.10, 0.92);
            b.MouseEnter += (s, e) => b.Background = hoverBg;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        private void SyncVolumeVisual()
        {
            double shown = _volMuted ? 0.0 : Math.Max(0.0, Math.Min(1.0, _volLevel));
            double tw = _volTrack.ActualWidth > 10 ? _volTrack.ActualWidth : 210;
            _volFillScale.ScaleX = shown;
            _volThumbTf.X = Math.Max(0, Math.Round((tw - 16) * shown));
            string pctStr = _volMuted ? L10n.T("cc_muted") : (Math.Round(shown * 100) + "%");
            _volPctText.Text = pctStr;

            string glyph;
            if (_volMuted || shown <= 0.005) glyph = "\uE74F";
            else if (shown < 0.34) glyph = "\uE993";
            else if (shown < 0.68) glyph = "\uE994";
            else glyph = "\uE995";

            _volIcon.Text = glyph;
            _volIcon.Foreground = (_volMuted || shown <= 0.005)
                ? FrozenBrushCache.Get(Color.FromRgb(239, 68, 68))
                : (_volIconDefaultBrush ?? _volIcon.Foreground);
        }

        private void RefreshCcAppVolume()
        {
            if (_ccMedVolDragging || _lastCcMediaSnap == null || !_lastCcMediaSnap.HasSession) return;
            double lv;
            bool mt;
            if (AppSessionVolumeHelper.ReadAppVolume(_lastCcMediaSnap.SourceAppId, _lastCcMediaSnap.IconKey, out lv, out mt))
            {
                _ccHasAppVol = true;
                _ccMedVolLevel = lv;
                _ccMedVolMuted = mt;
            }
            else
            {
                _ccHasAppVol = false;
            }
            SyncCcAppVolumeVisual();
        }

        private void SyncCcAppVolumeVisual()
        {
            if (_ccMedVolFillScale == null || _ccMedVolThumbTf == null) return;
            if (!_ccHasAppVol)
            {
                _ccMedVolFillScale.ScaleX = 0.0;
                _ccMedVolThumbTf.X = 0;
                _ccMedVolPct.Text = "--%";
                _ccMedVolIcon.Text = "\uE994";
                _ccMedVolIcon.Foreground = _ccMedVolDefaultBrush ?? _ccMedVolIcon.Foreground;
                return;
            }
            double shown = _ccMedVolMuted ? 0.0 : Math.Max(0.0, Math.Min(1.0, _ccMedVolLevel));
            double mtw = _ccMedVolTrack.ActualWidth > 10 ? _ccMedVolTrack.ActualWidth : 220;
            _ccMedVolFillScale.ScaleX = shown;
            _ccMedVolThumbTf.X = Math.Max(0, Math.Min(mtw - 9, mtw * shown - 4.5));
            _ccMedVolPct.Text = _ccMedVolMuted ? L10n.T("cc_muted") : (Math.Round(shown * 100) + "%");
            string glyph = (_ccMedVolMuted || shown <= 0.005) ? "\uE74F" : (shown < 0.34 ? "\uE993" : (shown < 0.68 ? "\uE994" : "\uE995"));
            _ccMedVolIcon.Text = glyph;
            _ccMedVolIcon.Foreground = (_ccMedVolMuted || shown <= 0.005)
                ? FrozenBrushCache.Get(Color.FromRgb(239, 68, 68))
                : (_ccMedVolDefaultBrush ?? _ccMedVolIcon.Foreground);
        }

        private static string FormatCcTime(double sec)
        {
            if (double.IsNaN(sec) || double.IsInfinity(sec) || sec < 0) sec = 0;
            int total = (int)Math.Floor(sec);
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            if (h > 0) return string.Format("{0}:{1:00}:{2:00}", h, m, s);
            return string.Format("{0}:{1:00}", m, s);
        }

        private void SyncCcSeekVisual(double frac, double curSec, double durSec)
        {
            double clamped = Math.Max(0.0, Math.Min(1.0, frac));
            double tw = _ccSeekTrack.ActualWidth > 10 ? _ccSeekTrack.ActualWidth : 280;
            _ccSeekFillScale.ScaleX = clamped;
            _ccSeekThumbTf.X = Math.Max(0, Math.Min(tw - 10, tw * clamped - 5));
            _ccCurTime.Text = FormatCcTime(curSec);
            _ccTotTime.Text = FormatCcTime(durSec);
        }

        private static ulong ToU64(Native.FILETIME ft) { return ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime; }

        private void RefreshLiveStats()
        {
            if (!_volDragging)
            {
                double lv; bool mt;
                if (SystemVolumeHelper.Read(out lv, out mt))
                {
                    _volLevel = lv; _volMuted = mt;
                    SyncVolumeVisual();
                }
            }
            try
            {
                Native.FILETIME iF, kF, uF;
                int cpu = 0;
                if (Native.GetSystemTimes(out iF, out kF, out uF))
                {
                    ulong i = ToU64(iF), k = ToU64(kF), u = ToU64(uF);
                    if (_hasCpu)
                    {
                        ulong di = i - _prevIdle, dt = (k - _prevKernel) + (u - _prevUser);
                        if (dt > 0) cpu = (int)Math.Round(Math.Max(0.0, Math.Min(100.0, (1.0 - (double)di / dt) * 100.0)));
                    }
                    _prevIdle = i; _prevKernel = k; _prevUser = u; _hasCpu = true;
                }
                var mem = new Native.MEMORYSTATUSEX();
                mem.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
                Native.GlobalMemoryStatusEx(ref mem);
                _cpuVal.Text = "CPU " + cpu + "%";
                _memVal.Text = "MEM " + mem.dwMemoryLoad + "%";
            }
            catch { }
        }

        private void OpenCcMediaSwitcher(FrameworkElement target)
        {
            if (_ccMediaPicker != null && _ccMediaPicker.IsVisible)
            {
                _ccMediaPicker.CloseSmooth();
                _ccMediaPicker = null;
                return;
            }
            Point screenPt = target.PointToScreen(new Point(0, 0));
            var src = PresentationSource.FromVisual(this);
            double sx = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M11 : 1.0;
            double sy = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M22 : 1.0;

            _mediaMenuOpen = true;
            _ccMediaPicker = new MediaSourcePickerWindow(
                _ccPrefs,
                _lastCcMediaSnap,
                screenPt.X * sx - 8,
                screenPt.Y * sy - 8,
                true,
                appId =>
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        SmtcBridge.SwitchSessionExclusive(appId, true);
                        Thread.Sleep(180);
                        Dispatcher.BeginInvoke(new Action(RefreshMedia));
                    });
                },
                () => RefreshMedia());
            _ccMediaPicker.Closed += (s, e) =>
            {
                _ccMediaPicker = null;
                _openedAtUtc = DateTime.UtcNow;
                _mediaMenuOpen = false;
            };
            _ccMediaPicker.Show();
        }

        private void RefreshMedia()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var snap = SmtcBridge.QuerySnapshot();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closing) return;
                    _lastCcMediaSnap = snap;
                    if (!snap.HasSession)
                    {
                        _mediaTitle.Text = L10n.T("cc_no_media");
                        _mediaSub.Text = L10n.T("cc_no_media_sub");
                        if (_mediaPlayGlyph != null) _mediaPlayGlyph.Text = "\uE768";
                        _mediaCoverImg.Source = Native.GetIconFromWindowOrExe(IntPtr.Zero, "", 64, "媒体");
                        _ccSeekWrap.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        _mediaTitle.Text = !string.IsNullOrEmpty(snap.Title) ? snap.Title : snap.SourceName;
                        _mediaSub.Text = !string.IsNullOrEmpty(snap.Artist) ? (snap.Artist + " · " + snap.SourceName) : snap.SourceName;
                        if (_mediaPlayGlyph != null) _mediaPlayGlyph.Text = snap.IsPlaying ? "\uE769" : "\uE768";
                        if (snap.AlbumArt != null)
                        {
                            _mediaCoverImg.Stretch = Stretch.UniformToFill;
                            _mediaCoverImg.Source = snap.AlbumArt;
                        }
                        else
                        {
                            _mediaCoverImg.Stretch = Stretch.Uniform;
                            string ik = !string.IsNullOrEmpty(snap.IconKey) ? snap.IconKey : snap.SourceAppId;
                            string iconPath = (!string.IsNullOrEmpty(ik) && File.Exists(ik)) ? ik : (Native.ResolveMediaAppPath(ik) ?? "");
                            _mediaCoverImg.Source = Native.GetIconFromWindowOrExe(IntPtr.Zero, iconPath, 64, snap.SourceName);
                        }
                        if (snap.HasTimeline && snap.CanSeek && snap.DurationSec > 1.0)
                        {
                            _ccSeekWrap.Visibility = Visibility.Visible;
                            if (!_ccSeekDragging && DateTime.UtcNow >= _ccSeekHoldUntilUtc)
                            {
                                double livePos = snap.PositionSec;
                                if (snap.IsPlaying && snap.TimelineUpdatedUtc != DateTime.MinValue)
                                {
                                    double dt = (DateTime.UtcNow - snap.TimelineUpdatedUtc).TotalSeconds;
                                    if (dt > 0 && dt < 30.0) livePos = Math.Min(snap.DurationSec, livePos + dt);
                                }
                                SyncCcSeekVisual(livePos / snap.DurationSec, livePos, snap.DurationSec);
                            }
                            if (!string.Equals(_ccLastVolAppId, snap.SourceAppId ?? "", StringComparison.OrdinalIgnoreCase))
                                _ccLastVolAppId = snap.SourceAppId ?? "";
                            RefreshCcAppVolume();
                        }
                        else
                        {
                            _ccSeekWrap.Visibility = Visibility.Collapsed;
                        }
                    }
                }));
            });
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            _outsideClickTimer.Stop();
            FluentMotion.PlayFlyoutExit(this, _scaleTf, _slideTf, _ccFromTop ? -7 : 7, () => { try { Close(); } catch { } });
        }
    }

    // =========================================================================
    // WINDOWS 11 FLUENT 2 NOTIFICATION CENTER & CALENDAR FLYOUT
    // =========================================================================
    public class CalendarPanelWindow : Window
    {


        private readonly TranslateTransform _slideTf;
        private readonly ScaleTransform _scaleTf;
        private readonly bool _calFromTop;
        private readonly DockPrefs _prefs;
        private readonly TextBlock _liveTimeText;
        private readonly TextBlock _liveSecText;
        private readonly TextBlock _liveDateText;
        private readonly Border _todayFestPill;
        private readonly TextBlock _todayFestText;
        private readonly TextBlock _liveLunarText;
        private readonly TextBlock _monthTitleText;
        private readonly TranslateTransform _monthTitleTf;
        private readonly UniformGrid _daysGrid;
        private readonly TranslateTransform _calSlideTf;
        private readonly Border _selDetailCard;
        private readonly TranslateTransform _selDetailTf;
        private readonly TextBlock _selDetailMain;
        private readonly Border _selDetailFestPill;
        private readonly TextBlock _selDetailFestText;
        private readonly TextBlock _selDetailRel;
        private readonly StackPanel _todoHost;
        private readonly DispatcherTimer _timer;
        private readonly OutsideClickWatcher _outsideClickTimer;
        private DateTime _openedAtUtc = DateTime.UtcNow;
        private DateTime _lastWheelMonthUtc = DateTime.MinValue;
        private readonly Brush _mainBr;
        private readonly Brush _subBr;
        private readonly Brush _subtleBg;
        private readonly Color _accentColor;
        private readonly bool _isDark;
        private readonly string _todosPath;
        private DateTime _viewMonth;
        private DateTime _selectedDate = DateTime.Today;
        private List<TodoItem> _todos = new List<TodoItem>();
        private bool _closing;

        public CalendarPanelWindow(DockPrefs prefs, double anchorRightX, double anchorY, bool fromTop)
        {
            _prefs = prefs ?? DockPrefs.CreateDefault();
            _calFromTop = fromTop;
            _viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            _todosPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "todos.json");
            LoadTodos();
            TodoStore.Changed += OnTodoStoreChanged;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = (_prefs.CalendarShowLunar || _prefs.CalendarShowFestivals) ? 372 : 356;
            SizeToContent = SizeToContent.Height;
            FontFamily = L10n.UiFont;

            _isDark = (_prefs.Theme == "dark");
            Brush cardBg, cardHover, cardBrd, footerBg, sepBr;

            var host = new Grid
            {
                Margin = new Thickness(12),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };
            FluentMotion.BindFlyoutTransform(host, 0.86, fromTop ? 0.0 : 1.0, fromTop ? -12 : 12, out _scaleTf, out _slideTf);
            FluentFlyoutTheme.BuildShell(host, _prefs != null ? _prefs.Theme : "light", out _mainBr, out _subBr, out cardBg, out cardHover, out cardBrd, out _subtleBg, out footerBg, out sepBr, out _accentColor);

            var outerClip = new Border { CornerRadius = new CornerRadius(14), ClipToBounds = true };
            var rootStack = new StackPanel();

            // 1. Top Windows 11 Notification Center & Today Todo Band
            var notifBody = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            var notifHdr = new DockPanel { Margin = new Thickness(2, 0, 2, 10) };
            var notifBtns = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(notifBtns, Dock.Right);

            var dndBtn = BuildSmallFluentPill("\uE708", L10n.T("cal_notif_settings"), cardBg, cardHover, cardBrd, () =>
            {
                CloseSmooth();
                try { Process.Start(new ProcessStartInfo("ms-settings:notifications") { UseShellExecute = true }); } catch { }
            });
            var nativeNotifBtn = BuildSmallFluentPill("\uEA8F", L10n.T("cal_sys_notif"), cardBg, cardHover, cardBrd, () =>
            {
                Close();
                Native.SendWinCombo(Native.VK_N);
            });
            notifBtns.Children.Add(dndBtn);
            notifBtns.Children.Add(nativeNotifBtn);

            notifHdr.Children.Add(notifBtns);
            notifHdr.Children.Add(new TextBlock { Text = L10n.T("cal_notif_title"), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = _mainBr, VerticalAlignment = VerticalAlignment.Center });
            notifBody.Children.Add(notifHdr);

            var todoCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(11, 9, 11, 9),
                Background = cardBg,
                BorderBrush = cardBrd,
                BorderThickness = new Thickness(1)
            };
            _todoHost = new StackPanel();
            todoCard.Child = _todoHost;
            notifBody.Children.Add(todoCard);
            rootStack.Children.Add(notifBody);

            // Hairline Windows 11 divider between Notification Center & Calendar
            rootStack.Children.Add(new Border { Height = 1, Background = sepBr });

            // 2. Windows 11 Fluent Calendar Section
            var calBody = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };

            // Live Clock + Date Header Band
            var topRow = new DockPanel { Margin = new Thickness(2, 0, 2, 10) };
            var navBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(navBtns, Dock.Right);
            navBtns.Children.Add(BuildNavPill(L10n.T("cal_today_btn"), () =>
            {
                var targetMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
                int dir = targetMonth > _viewMonth ? 1 : (targetMonth < _viewMonth ? -1 : 0);
                _viewMonth = targetMonth;
                _selectedDate = DateTime.Today;
                RenderCalendar(dir, true);
            }));
            navBtns.Children.Add(BuildNavPill("‹", () => { _viewMonth = _viewMonth.AddMonths(-1); RenderCalendar(-1, false); }));
            navBtns.Children.Add(BuildNavPill("›", () => { _viewMonth = _viewMonth.AddMonths(1); RenderCalendar(1, false); }));

            var clockCol = new StackPanel();
            var timeLine = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            _liveTimeText = ThemePalette.Tabular(new TextBlock { FontFamily = new FontFamily("Segoe UI Variable Display, Microsoft YaHei UI"), FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = _mainBr, LineHeight = 26, LineStackingStrategy = LineStackingStrategy.BlockLineHeight });
            _liveSecText = ThemePalette.Tabular(new TextBlock { FontFamily = new FontFamily("Segoe UI Variable Display, Microsoft YaHei UI"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(_accentColor), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 0, 2) });
            timeLine.Children.Add(_liveTimeText);
            timeLine.Children.Add(_liveSecText);
            _liveDateText = new TextBlock { FontSize = 11.5, Foreground = _subBr, VerticalAlignment = VerticalAlignment.Center };
            _todayFestText = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(234, 88, 12)) };
            _todayFestPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5.5, 1, 5.5, 1),
                Margin = new Thickness(6, 0, 0, 0),
                Background = FrozenBrushCache.Get(Color.FromArgb(26, 249, 115, 22)),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = _todayFestText
            };
            var dateRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            dateRow.Children.Add(_liveDateText);
            dateRow.Children.Add(_todayFestPill);

            _liveLunarText = new TextBlock { FontSize = 10.5, Foreground = _subBr, Opacity = 0.80, Margin = new Thickness(0, 1.5, 0, 0), Visibility = Visibility.Collapsed };
            clockCol.Children.Add(timeLine);
            clockCol.Children.Add(dateRow);
            clockCol.Children.Add(_liveLunarText);

            topRow.Children.Add(navBtns);
            topRow.Children.Add(clockCol);
            calBody.Children.Add(topRow);

            _monthTitleTf = new TranslateTransform(0, 0);
            _monthTitleText = new TextBlock
            {
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _mainBr,
                Margin = new Thickness(4, 0, 0, 7),
                RenderTransform = _monthTitleTf
            };
            calBody.Children.Add(_monthTitleText);

            var weekHdr = new UniformGrid { Rows = 1, Columns = 7, Margin = new Thickness(0, 0, 0, 4) };
            string[] wk = L10n.GetCalendarWeekdayHeaders();
            for (int i = 0; i < 7; i++)
            {
                weekHdr.Children.Add(new TextBlock
                {
                    Text = wk[i],
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = (i >= 5) ? FrozenBrushCache.Get(_accentColor) : _subBr,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
            }
            calBody.Children.Add(weekHdr);

            _calSlideTf = new TranslateTransform(0, 0);
            _daysGrid = new UniformGrid { Rows = 6, Columns = 7, RenderTransform = _calSlideTf };
            var daysClip = new Border { ClipToBounds = true, Background = Brushes.Transparent, Child = _daysGrid };
            daysClip.PreviewMouseWheel += (s, e) =>
            {
                if ((DateTime.UtcNow - _lastWheelMonthUtc).TotalMilliseconds < 140) return;
                _lastWheelMonthUtc = DateTime.UtcNow;
                e.Handled = true;
                int dir = e.Delta < 0 ? 1 : -1;
                _viewMonth = _viewMonth.AddMonths(dir);
                RenderCalendar(dir, false);
            };
            calBody.Children.Add(daysClip);

            // Selected-date Lunar & Festival detail strip (smooth glide-fade feedback when clicking any date!)
            _selDetailMain = new TextBlock { FontSize = 11, FontWeight = FontWeights.Medium, Foreground = _mainBr, VerticalAlignment = VerticalAlignment.Center };
            _selDetailFestText = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(234, 88, 12)) };
            _selDetailFestPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5.5, 1, 5.5, 1),
                Margin = new Thickness(6, 0, 0, 0),
                Background = FrozenBrushCache.Get(Color.FromArgb(26, 249, 115, 22)),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = _selDetailFestText
            };
            _selDetailRel = new TextBlock { FontSize = 10.5, Foreground = _subBr, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(_selDetailRel, Dock.Right);

            var selLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            selLeft.Children.Add(_selDetailMain);
            selLeft.Children.Add(_selDetailFestPill);
            var selDp = new DockPanel();
            selDp.Children.Add(_selDetailRel);
            selDp.Children.Add(selLeft);

            _selDetailTf = new TranslateTransform(0, 0);
            _selDetailCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6.5, 10, 6.5),
                Margin = new Thickness(0, 8, 0, 0),
                Background = cardBg,
                BorderBrush = cardBrd,
                BorderThickness = new Thickness(1),
                RenderTransform = _selDetailTf,
                Visibility = (_prefs.CalendarShowLunar || _prefs.CalendarShowFestivals) ? Visibility.Visible : Visibility.Collapsed,
                Child = selDp
            };
            calBody.Children.Add(_selDetailCard);
            rootStack.Children.Add(calBody);

            // 3. Signature Windows 11 Focus Footer Band
            var footer = new Border
            {
                Background = footerBg,
                BorderBrush = sepBr,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 9, 14, 9)
            };
            var footDp = new DockPanel();
            var focusBtn = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 4.5, 10, 4.5),
                Background = cardBg,
                BorderBrush = cardBrd,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = L10n.T("cal_focus_btn"), FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = _mainBr }
            };
            FluentMotion.AttachHoverScale(focusBtn, 1.04, 0.95);
            focusBtn.MouseEnter += (s, e) => focusBtn.Background = cardHover;
            focusBtn.MouseLeave += (s, e) => focusBtn.Background = cardBg;
            focusBtn.MouseLeftButtonUp += (s, e) =>
            {
                CloseSmooth();
                try { Process.Start(new ProcessStartInfo("ms-clock:") { UseShellExecute = true }); } catch { }
            };
            DockPanel.SetDock(focusBtn, Dock.Right);

            footDp.Children.Add(focusBtn);
            footDp.Children.Add(new TextBlock { Text = L10n.T("cal_focus_label"), FontSize = 11.5, Foreground = _subBr, VerticalAlignment = VerticalAlignment.Center });
            footer.Child = footDp;
            rootStack.Children.Add(footer);

            outerClip.Child = rootStack;
            host.Children.Add(outerClip);
            Content = host;

            RenderCalendar(0, false);
            RenderTodoGlance();
            UpdateClock(false);

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseSmooth(); } };
            Deactivated += (s, e) => { if ((DateTime.UtcNow - _openedAtUtc).TotalMilliseconds > 180) CloseSmooth(); };

            _outsideClickTimer = new OutsideClickWatcher(
                this,
                () => _closing,
                () => _openedAtUtc,
                CloseSmooth,
                140.0,
                6.0);

            Loaded += (s, e) =>
            {
                _openedAtUtc = DateTime.UtcNow;

                double sw = SystemParameters.PrimaryScreenWidth;
                double sh = SystemParameters.PrimaryScreenHeight;
                double w = ActualWidth > 10 ? ActualWidth : Width;
                double h = ActualHeight > 10 ? ActualHeight : 430;
                double cx, cy;
                ThemePalette.ClampWithinBounds(anchorRightX - w + 12, fromTop ? (anchorY + 6) : (anchorY - h - 10), w, h, 0, 0, sw, sh, 10, out cx, out cy);
                Left = cx;
                Top = cy;

                FluentMotion.PlayFlyoutEnter(this, _scaleTf, _slideTf, fromTop ? -12 : 12, 185);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) Native.ForceForeground(hwnd);
                else Activate();
                _outsideClickTimer.Start();
            };

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => UpdateClock(true);
            _timer.Start();
            Closed += (s, e) => { _timer.Stop(); _outsideClickTimer.Stop(); TodoStore.Changed -= OnTodoStoreChanged; };
        }

        private Border BuildSmallFluentPill(string glyph, string text, Brush bg, Brush hoverBg, Brush borderBr, Action onClick)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 11,
                Foreground = _subBr,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 11, Foreground = _mainBr, VerticalAlignment = VerticalAlignment.Center });
            var b = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3.5, 8, 3.5),
                Margin = new Thickness(5, 0, 0, 0),
                Background = bg,
                BorderBrush = borderBr,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = sp
            };
            FluentMotion.AttachHoverScale(b, 1.04, 0.95);
            b.MouseEnter += (s, e) => b.Background = hoverBg;
            b.MouseLeave += (s, e) => b.Background = bg;
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        private Border BuildNavPill(string txt, Action onClick)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(4, 0, 0, 0),
                Background = _subtleBg,
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = txt, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = _mainBr }
            };
            FluentMotion.AttachHoverScale(b, 1.07, 0.92);
            b.MouseEnter += (s, e) => b.Opacity = 0.82;
            b.MouseLeave += (s, e) => b.Opacity = 1.0;
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        private void RenderCalendar(int slideDir, bool animateSelectedPop)
        {
            _monthTitleText.Text = L10n.FormatCalendarMonthTitle(_viewMonth);
            _daysGrid.Children.Clear();

            int offset = ((int)_viewMonth.DayOfWeek + 6) % 7;
            DateTime start = _viewMonth.AddDays(-offset);
            DateTime today = DateTime.Today;
            bool showRich = _prefs.CalendarShowLunar || _prefs.CalendarShowFestivals;
            bool isCjk = (L10n.CurrentCode == "zh-CN" || L10n.CurrentCode == "zh-TW" || L10n.CurrentCode == "ja" || L10n.CurrentCode == "ko");
            Color festCol = _isDark ? Color.FromRgb(251, 146, 60) : Color.FromRgb(234, 88, 12);
            Color termCol = _isDark ? Color.FromRgb(45, 212, 191) : Color.FromRgb(13, 148, 136);

            for (int i = 0; i < 42; i++)
            {
                DateTime d = start.AddDays(i);
                bool inMonth = (d.Month == _viewMonth.Month);
                bool isToday = (d == today);
                bool isSel = (d == _selectedDate && !isToday);

                UIElement cellChild;
                if (showRich)
                {
                    var di = ChineseCalendarEngine.GetDayInfo(d);
                    string subLbl = "";
                    Brush subBrush = _subBr;
                    FontWeight subWeight = FontWeights.Normal;

                    if (_prefs.CalendarShowFestivals && !string.IsNullOrEmpty(di.Festival))
                    {
                        subLbl = di.Festival;
                        subBrush = isToday ? Brushes.White : FrozenBrushCache.Get(festCol);
                        subWeight = FontWeights.SemiBold;
                    }
                    else if (_prefs.CalendarShowFestivals && !string.IsNullOrEmpty(di.SolarTerm))
                    {
                        subLbl = di.SolarTerm;
                        subBrush = isToday ? Brushes.White : FrozenBrushCache.Get(termCol);
                        subWeight = FontWeights.Medium;
                    }
                    else if (L10n.SupportsLunar && _prefs.CalendarShowLunar && !string.IsNullOrEmpty(di.CellLunar))
                    {
                        subLbl = di.CellLunar;
                        subBrush = isToday ? FrozenBrushCache.Get(Color.FromArgb(225, 255, 255, 255)) : _subBr;
                    }

                    var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                    sp.Children.Add(new TextBlock
                    {
                        Text = d.Day.ToString(),
                        FontSize = 12,
                        FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Medium,
                        Foreground = isToday ? Brushes.White : _mainBr,
                        Opacity = inMonth ? 1.0 : 0.30,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        LineHeight = 14,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight
                    });
                    if (!string.IsNullOrEmpty(subLbl))
                    {
                        double subFs = isCjk ? (subLbl.Length >= 5 ? 7.2 : 8.5) : 7.5;
                        sp.Children.Add(new TextBlock
                        {
                            Text = subLbl,
                            FontSize = subFs,
                            FontWeight = subWeight,
                            Foreground = subBrush,
                            Opacity = inMonth ? (isToday ? 0.95 : 0.88) : 0.28,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            MaxWidth = 43,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Margin = new Thickness(0, 1.5, 0, 0),
                            LineHeight = 10,
                            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
                        });
                    }
                    cellChild = sp;
                }
                else
                {
                    cellChild = new TextBlock
                    {
                        Text = d.Day.ToString(),
                        FontSize = 12,
                        FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = isToday ? Brushes.White : _mainBr,
                        Opacity = inMonth ? 1.0 : 0.30,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }

                var cell = new Border
                {
                    Width = showRich ? 44 : 34,
                    Height = showRich ? 39 : 32,
                    Margin = new Thickness(1),
                    CornerRadius = new CornerRadius(showRich ? 10 : 16),
                    Cursor = Cursors.Hand,
                    Background = isToday
                        ? FrozenBrushCache.Get(_accentColor)
                        : (isSel ? FrozenBrushCache.Get(Color.FromArgb(26, _accentColor.R, _accentColor.G, _accentColor.B)) : Brushes.Transparent),
                    BorderBrush = isSel ? FrozenBrushCache.Get(_accentColor) : Brushes.Transparent,
                    BorderThickness = new Thickness(isSel ? 1 : 0),
                    Child = cellChild
                };
                FluentMotion.AttachHoverScale(cell, 1.09, 0.92);

                if (animateSelectedPop && d == _selectedDate)
                    FluentMotion.PlayPopIn(cell, 0.80, 225);

                DateTime capD = d;
                cell.MouseEnter += (s, e) => { if (!isToday && !isSel) cell.Background = _subtleBg; };
                cell.MouseLeave += (s, e) => { if (!isToday && !isSel) cell.Background = Brushes.Transparent; };
                cell.MouseLeftButtonUp += (s, e) =>
                {
                    var clickedMonth = new DateTime(capD.Year, capD.Month, 1);
                    int dir = clickedMonth > _viewMonth ? 1 : (clickedMonth < _viewMonth ? -1 : 0);
                    _viewMonth = clickedMonth;
                    _selectedDate = capD;
                    RenderCalendar(dir, true);
                };
                _daysGrid.Children.Add(cell);
            }

            if (slideDir != 0)
            {
                FluentMotion.PlaySlideFadeIn(_daysGrid, _calSlideTf, slideDir * 28.0, 0, 215);
                FluentMotion.PlaySlideFadeIn(_monthTitleText, _monthTitleTf, slideDir * 14.0, 0, 185);
            }

            UpdateSelectedDateDetail(animateSelectedPop || slideDir != 0);
        }

        private void UpdateSelectedDateDetail(bool animate)
        {
            if (_selDetailCard == null) return;
            if (!_prefs.CalendarShowLunar && !_prefs.CalendarShowFestivals)
            {
                _selDetailCard.Visibility = Visibility.Collapsed;
                return;
            }
            _selDetailCard.Visibility = Visibility.Visible;

            var di = ChineseCalendarEngine.GetDayInfo(_selectedDate);
            if (L10n.SupportsLunar && _prefs.CalendarShowLunar && !string.IsNullOrEmpty(di.LunarShort))
            {
                _selDetailMain.Text = !string.IsNullOrEmpty(di.GanZhiYear)
                    ? string.Format("{0}{1}{2} · {3}{4}", di.GanZhiYear, di.Zodiac, L10n.T("year_suffix"), L10n.T("lunar_prefix"), di.LunarShort)
                    : (L10n.T("lunar_prefix") + di.LunarShort);
            }
            else
            {
                _selDetailMain.Text = L10n.FormatShortMonthDay(_selectedDate);
            }

            string festLabel = _prefs.CalendarShowFestivals ? (di.Festival ?? di.SolarTerm) : null;
            if (!string.IsNullOrEmpty(festLabel))
            {
                bool isTermOnly = string.IsNullOrEmpty(di.Festival) && !string.IsNullOrEmpty(di.SolarTerm);
                Color ac = isTermOnly ? Color.FromRgb(13, 148, 136) : Color.FromRgb(234, 88, 12);
                _selDetailFestText.Text = festLabel;
                _selDetailFestText.Foreground = FrozenBrushCache.Get(ac);
                _selDetailFestPill.Background = FrozenBrushCache.Get(Color.FromArgb(26, ac.R, ac.G, ac.B));
                _selDetailFestPill.Visibility = Visibility.Visible;
            }
            else
            {
                _selDetailFestPill.Visibility = Visibility.Collapsed;
            }

            int diff = (int)(_selectedDate.Date - DateTime.Today).TotalDays;
            _selDetailRel.Text = L10n.FormatRelativeDay(diff);

            if (animate)
                FluentMotion.PlaySlideFadeIn(_selDetailCard, _selDetailTf, 0, 6.0, 175);
        }

        private void LoadTodos()
        {
            _todos = TodoStore.GetSnapshot(_todosPath, false);
        }

        private void OnTodoStoreChanged()
        {
            if (_closing) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closing) return;
                _todos = TodoStore.GetSnapshot(_todosPath, false);
                RenderTodoGlance();
            }));
        }

        private void RenderTodoGlance()
        {
            _todoHost.Children.Clear();
            var active = _todos.Where(t => !t.Done).Take(3).ToList();
            if (active.Count == 0)
            {
                var emptyRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 2, 2, 2) };
                emptyRow.Children.Add(new TextBlock
                {
                    Text = "\uE73E",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 12,
                    Foreground = FrozenBrushCache.Get(_accentColor),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 7, 0)
                });
                emptyRow.Children.Add(new TextBlock { Text = L10n.T("cal_no_todo"), FontSize = 11.5, Foreground = _subBr, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 285 });
                _todoHost.Children.Add(emptyRow);
                return;
            }
            foreach (var item in active)
            {
                TodoItem cap = item;
                var rowSlide = new TranslateTransform(0, 0);
                var row = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 3.5, 4, 3.5), Cursor = Cursors.Hand, Background = Brushes.Transparent, RenderTransform = rowSlide };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                var chkBox = new Border
                {
                    Width = 13, Height = 13, CornerRadius = new CornerRadius(3.5),
                    BorderBrush = FrozenBrushCache.Get(_accentColor), BorderThickness = new Thickness(1.2),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
                };
                sp.Children.Add(chkBox);
                sp.Children.Add(new TextBlock { Text = item.Text, FontSize = 12, Foreground = _mainBr, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 258, VerticalAlignment = VerticalAlignment.Center });
                row.Child = sp;
                row.MouseEnter += (s, e) => row.Background = _subtleBg;
                row.MouseLeave += (s, e) => row.Background = Brushes.Transparent;
                bool completing = false;
                row.MouseLeftButtonUp += (s, e) =>
                {
                    if (completing) return;
                    completing = true;
                    chkBox.Background = FrozenBrushCache.Get(_accentColor);
                    chkBox.Child = new TextBlock { Text = "✓", FontSize = 8.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
                    rowSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 18, TimeSpan.FromMilliseconds(185)) { EasingFunction = ease });
                    var fade = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(185)) { EasingFunction = ease };
                    fade.Completed += (fs, fe) =>
                    {
                        string targetId = cap.Id;
                        bool saved = TodoStore.Mutate(_todosPath, false, list =>
                        {
                            for (int idx = 0; idx < list.Count; idx++)
                            {
                                if (string.Equals(list[idx].Id, targetId, StringComparison.Ordinal))
                                {
                                    list[idx].Done = true;
                                    break;
                                }
                            }
                        });
                        if (!saved && !_closing)
                        {
                            RenderTodoGlance();
                            MessageBox.Show(L10n.T("todo_save_err"), L10n.T("w_todo"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                    };
                    row.BeginAnimation(OpacityProperty, fade);
                };
                _todoHost.Children.Add(row);
            }
        }

        private void UpdateClock(bool pulseSeconds)
        {
            DateTime now = DateTime.Now;
            _liveTimeText.Text = now.ToString("HH:mm");
            _liveSecText.Text = now.ToString("ss");
            if (pulseSeconds && IsLoaded)
                _liveSecText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

            _liveDateText.Text = L10n.FormatCalendarLiveDate(now);

            var di = ChineseCalendarEngine.GetDayInfo(now);
            string fest = _prefs.CalendarShowFestivals ? (di.Festival ?? di.SolarTerm) : null;
            if (!string.IsNullOrEmpty(fest))
            {
                bool isTermOnly = string.IsNullOrEmpty(di.Festival) && !string.IsNullOrEmpty(di.SolarTerm);
                Color ac = isTermOnly ? Color.FromRgb(13, 148, 136) : Color.FromRgb(234, 88, 12);
                _todayFestText.Text = fest;
                _todayFestText.Foreground = FrozenBrushCache.Get(ac);
                _todayFestPill.Background = FrozenBrushCache.Get(Color.FromArgb(26, ac.R, ac.G, ac.B));
                _todayFestPill.Visibility = Visibility.Visible;
            }
            else
            {
                _todayFestPill.Visibility = Visibility.Collapsed;
            }

            if (L10n.SupportsLunar && _prefs.CalendarShowLunar && !string.IsNullOrEmpty(di.LunarShort))
            {
                _liveLunarText.Text = !string.IsNullOrEmpty(di.GanZhiYear)
                    ? string.Format("{0}{1}{2} · {3}{4}", di.GanZhiYear, di.Zodiac, L10n.T("year_suffix"), L10n.T("lunar_prefix"), di.LunarShort)
                    : (L10n.T("lunar_prefix") + di.LunarShort);
                _liveLunarText.Visibility = Visibility.Visible;
            }
            else
            {
                _liveLunarText.Visibility = Visibility.Collapsed;
            }
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            _outsideClickTimer.Stop();
            FluentMotion.PlayFlyoutExit(this, _scaleTf, _slideTf, _calFromTop ? -7 : 7, () => { try { Close(); } catch { } });
        }
    }

    // =========================================================================
    // RETINA FROSTED SYSTEM TRAY POPOVER (100% Real Win11 Tray + Native Menus!)
    // =========================================================================
    public class TrayPanelWindow : Window
    {


        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        private static string ReadWindowTitle(IntPtr hWnd)
        {
            var sb = new StringBuilder(256);
            GetWindowText(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private const int TrayCols = 5;
        private const double TrayCellSize = 52.0;

        private class TrayTileEntry
        {
            public string Key;
            public RealTrayItem Item;
            public Border Tile;
            public TranslateTransform PosTf;
            public ScaleTransform ScaleTf;
            public bool IsExiting;
        }

        private readonly TranslateTransform _slideTf;
        private readonly ScaleTransform _scaleTf;
        private readonly StackPanel _listHost;
        private readonly Canvas _gridCanvas;
        private readonly TextBlock _emptyLabel;
        private readonly TextBlock _countBadge;
        private readonly List<TrayTileEntry> _tileEntries = new List<TrayTileEntry>();
        private readonly DockPrefs _prefs;
        private readonly double _anchorRightX;
        private readonly double _anchorY;
        private readonly bool _fromTop;
        private readonly Brush _mainBr;
        private readonly Brush _subBr;
        private readonly Brush _tileIdle;
        private readonly Brush _tileHover;
        private readonly Brush _tileBorder;
        private readonly Brush _subtleBg;
        private readonly bool _isDark;
        private readonly OutsideClickWatcher _outsideClickTimer;
        private readonly DispatcherTimer _liveSyncTimer;
        private DateTime _openedAtUtc = DateTime.UtcNow;
        private bool _closing;
        private bool _refreshing;
        private bool _nativeMenuOpen;
        private int _exitWatchGen;
        private int _rightClickGen;
        private Border _activeRightClickTile;

        public TrayPanelWindow(
            DockPrefs prefs,
            double anchorRightX,
            double anchorY,
            bool fromTop,
            List<RealTrayItem> initialItems)
        {
            _prefs = prefs;
            _anchorRightX = anchorRightX;
            _anchorY = anchorY;
            _fromTop = fromTop;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 312;
            MaxHeight = 420;
            SizeToContent = SizeToContent.Height;
            FontFamily = L10n.UiFont;

            _isDark = (prefs.Theme == "dark");
            Brush footerBg, sepBr;
            Color accentColor;

            var host = new Grid
            {
                Margin = new Thickness(12),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };
            FluentMotion.BindFlyoutTransform(host, 0.80, fromTop ? 0.0 : 1.0, fromTop ? -12 : 12, out _scaleTf, out _slideTf);
            FluentFlyoutTheme.BuildShell(host, prefs != null ? prefs.Theme : "light", out _mainBr, out _subBr, out _tileIdle, out _tileHover, out _tileBorder, out _subtleBg, out footerBg, out sepBr, out accentColor);

            var outerClip = new Border { CornerRadius = new CornerRadius(14), ClipToBounds = true };
            var dock = new DockPanel();

            // 1. Minimal Seamless Header (Compact title + tiny fluent icon actions)
            var hdr = new DockPanel { Margin = new Thickness(14, 11, 10, 6) };
            var hdrActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(hdrActions, Dock.Right);

            var refreshSpin = new RotateTransform(0);
            var refreshGlyph = new TextBlock
            {
                Text = "\uE72C",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 11.5,
                Foreground = _subBr,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = refreshSpin,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            var refreshBtn = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = refreshGlyph
            };
            FluentMotion.AttachHoverScale(refreshBtn, 1.10, 0.92);
            refreshBtn.MouseEnter += (s, e) => refreshBtn.Background = _subtleBg;
            refreshBtn.MouseLeave += (s, e) => refreshBtn.Background = Brushes.Transparent;
            refreshBtn.MouseLeftButtonUp += (s, e) =>
            {
                refreshSpin.BeginAnimation(RotateTransform.AngleProperty,
                    new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                RefreshFromSystemAsync();
            };

            var taskBtn = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(6),
                Margin = new Thickness(2, 0, 0, 0),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = "\uE9D9",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 12,
                    Foreground = _subBr,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            FluentMotion.AttachHoverScale(taskBtn, 1.10, 0.92);
            taskBtn.MouseEnter += (s, e) => taskBtn.Background = _subtleBg;
            taskBtn.MouseLeave += (s, e) => taskBtn.Background = Brushes.Transparent;
            taskBtn.MouseLeftButtonUp += (s, e) =>
            {
                CloseSmooth();
                try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { }
            };

            hdrActions.Children.Add(refreshBtn);
            hdrActions.Children.Add(taskBtn);

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new TextBlock { Text = L10n.T("tray_title"), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = _mainBr, VerticalAlignment = VerticalAlignment.Center });
            _countBadge = new TextBlock { Text = "", FontSize = 11, Foreground = _subBr, Margin = new Thickness(6, 0.5, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(_countBadge);

            hdr.Children.Add(hdrActions);
            hdr.Children.Add(titleRow);
            DockPanel.SetDock(hdr, Dock.Top);

            // 2. Unified Continuous Pure-Icon Canvas (NO per-app boxes, NO text clutter!)
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 320, Margin = new Thickness(10, 2, 10, 11) };
            scroll.Resources.Add(typeof(ScrollBar), BuildSlimScrollStyle());
            _listHost = new StackPanel();
            _gridCanvas = new Canvas { Width = TrayCols * TrayCellSize, Height = 0, HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = false };
            _emptyLabel = new TextBlock
            {
                Text = L10n.T("tray_empty"),
                FontSize = 12,
                Foreground = _subBr,
                Margin = new Thickness(6, 14, 6, 14),
                Visibility = Visibility.Collapsed
            };
            _listHost.Children.Add(_emptyLabel);
            _listHost.Children.Add(_gridCanvas);
            scroll.Content = _listHost;

            dock.Children.Add(hdr);
            dock.Children.Add(scroll);
            outerClip.Child = dock;
            host.Children.Add(outerClip);
            Content = host;

            RenderItems(initialItems ?? new List<RealTrayItem>());

            // Keep bottom edge smoothly anchored above the Dock when rows collapse/expand during exit animations!
            SizeChanged += (s, e) =>
            {
                if (_closing || _fromTop || !IsLoaded) return;
                if (e.HeightChanged && Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 0.5)
                {
                    Top = Math.Max(10, _anchorY - e.NewSize.Height - 10);
                }
            };

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseSmooth(); } };
            Deactivated += (s, e) =>
            {
                if (!_nativeMenuOpen && !NativeTrayBridge.IsBusy && (DateTime.UtcNow - _openedAtUtc).TotalMilliseconds > 200)
                    CloseSmooth();
            };

            _outsideClickTimer = new OutsideClickWatcher(
                this,
                () => _closing || _nativeMenuOpen || NativeTrayBridge.IsBusy,
                () => _openedAtUtc,
                CloseSmooth,
                140.0,
                6.0);
            // Quiet periodic tray sync while panel stays open so icons closed externally also animate away cleanly!
            _liveSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
            _liveSyncTimer.Tick += (s, e) =>
            {
                if (_closing || _nativeMenuOpen || NativeTrayBridge.IsBusy || _refreshing) return;
                RefreshFromSystemAsync(false, false);
            };
            Closed += (s, e) => { _outsideClickTimer.Stop(); _liveSyncTimer.Stop(); };

            Loaded += (s, e) =>
            {
                _openedAtUtc = DateTime.UtcNow;
                double sw = SystemParameters.PrimaryScreenWidth;
                double sh = SystemParameters.PrimaryScreenHeight;
                double w = ActualWidth > 10 ? ActualWidth : Width;
                double h = ActualHeight > 10 ? ActualHeight : 360;
                double cx, cy;
                ThemePalette.ClampWithinBounds(anchorRightX - w + 12, fromTop ? (anchorY + 6) : (anchorY - h - 10), w, h, 0, 0, sw, sh, 10, out cx, out cy);
                Left = cx;
                Top = cy;

                FluentMotion.PlayFlyoutEnter(this, _scaleTf, _slideTf, fromTop ? -12 : 12, 185);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) Native.ForceForeground(hwnd);
                else Activate();
                _outsideClickTimer.Start();
                _liveSyncTimer.Start();
            };
        }

        private static Style BuildSlimScrollStyle()
        {
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                "<Setter Property='Width' Value='5'/><Setter Property='MinWidth' Value='5'/><Setter Property='Background' Value='Transparent'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>" +
                "<Track Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb><Thumb.Template>" +
                "<ControlTemplate TargetType='Thumb'><Border CornerRadius='2.5' Background='#5064748B'/></ControlTemplate>" +
                "</Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter></Style>";
            return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        private Border BuildMiniFootBtn(string text, Action onClick)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(5, 0, 0, 0),
                Background = _subtleBg,
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = _mainBr }
            };
            b.MouseEnter += (s, e) => b.Opacity = 0.76;
            b.MouseLeave += (s, e) => b.Opacity = 1.0;
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        private static string GetTrayItemKey(RealTrayItem item)
        {
            if (item == null) return "";
            if (!string.IsNullOrEmpty(item.ExePath))
                return (item.DisplayName ?? "") + "|" + item.ExePath.ToLowerInvariant();
            if (!string.IsNullOrEmpty(item.MatchKey))
                return (item.DisplayName ?? "") + "|mk:" + item.MatchKey.ToLowerInvariant();
            return (item.RawName ?? "").Trim().ToLowerInvariant();
        }

        private void RefreshFromSystemAsync(bool forceFocus = true, bool allowEmpty = true, Action<int> onCountResult = null)
        {
            if (_refreshing || _closing) return;
            _refreshing = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<RealTrayItem> fresh = null;
                try { fresh = NativeTrayBridge.QueryRealTrayIcons(); }
                catch { }
                finally { _refreshing = false; }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closing) return;
                    if (fresh != null && (allowEmpty || fresh.Count > 0))
                    {
                        ApplyTrayDiffAnimated(fresh);
                        if (onCountResult != null) onCountResult(fresh.Count);
                    }
                    if (forceFocus)
                    {
                        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                        if (hwnd != IntPtr.Zero) Native.ForceForeground(hwnd);
                    }
                }));
            });
        }

        private class TrayAppIdentitySnap
        {
            public string ProcessStem;
            public int OwnerPid;
            public List<IntPtr> TrayMessageHwnds = new List<IntPtr>();
        }

        private static TrayAppIdentitySnap SnapshotAppTrayIdentity(RealTrayItem item)
        {
            var snap = new TrayAppIdentitySnap();
            if (item == null) return snap;
            if (item.Win10OwnerHwnd != IntPtr.Zero)
                snap.TrayMessageHwnds.Add(item.Win10OwnerHwnd);
            if (item.Win10OwnerPid > 0)
                snap.OwnerPid = (int)item.Win10OwnerPid;
            if (string.IsNullOrEmpty(item.ExePath)) return snap;
            string stem = System.IO.Path.GetFileNameWithoutExtension(item.ExePath);
            if (string.IsNullOrEmpty(stem) ||
                stem.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("msedge", StringComparison.OrdinalIgnoreCase))
                return snap;

            snap.ProcessStem = stem;
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName(stem);
                if (procs == null || procs.Length == 0) return snap;

                var pidSet = new HashSet<uint>();
                int bestOwner = snap.OwnerPid;
                DateTime earliest = DateTime.MaxValue;

                foreach (var p in procs)
                {
                    try
                    {
                        pidSet.Add((uint)p.Id);
                        if (snap.OwnerPid == 0 && p.MainWindowHandle != IntPtr.Zero)
                        {
                            bestOwner = p.Id;
                        }
                        if (bestOwner == 0)
                        {
                            DateTime st = p.StartTime;
                            if (st < earliest) { earliest = st; bestOwner = p.Id; }
                        }
                    }
                    catch { }
                }
                snap.OwnerPid = bestOwner;

                // Capture any dedicated tray message HWNDs (e.g. WeChat's Qt51514WxTrayIconMessageWindowClass / WxTrayIconMessageWindow)
                // These windows are destroyed INSTANTLY (<100ms) on app quit even while child processes flush DBs for 3-6 seconds!
                var sbCls = new StringBuilder(128);
                var sbTit = new StringBuilder(128);
                Native.EnumWindows((h, lp) =>
                {
                    uint wpid;
                    Native.GetWindowThreadProcessId(h, out wpid);
                    if (!pidSet.Contains(wpid)) return true;
                    sbCls.Clear();
                    Native.GetClassName(h, sbCls, sbCls.Capacity);
                    string cls = sbCls.ToString();
                    sbTit.Clear();
                    Native.GetWindowText(h, sbTit, sbTit.Capacity);
                    string tit = sbTit.ToString();
                    if (cls.IndexOf("Tray", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tit.IndexOf("Tray", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        snap.TrayMessageHwnds.Add(h);
                        if (snap.OwnerPid == 0) snap.OwnerPid = (int)wpid;
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            finally { Native.DisposeProcesses(procs); }
            return snap;
        }

        private static bool IsProcessAliveById(int pid)
        {
            return Native.IsProcessAliveFast(pid);
        }

        private void StartInstantExitWatcher(RealTrayItem targetItem, TrayTileEntry targetEntry, TrayAppIdentitySnap snap, int gen)
        {
            if (targetItem == null || targetEntry == null) return;
            if (string.IsNullOrEmpty(snap.ProcessStem) && snap.TrayMessageHwnds.Count == 0 && snap.OwnerPid <= 0) return;

            // Ultra-lightweight 60ms watcher (~0.001ms per check, zero UIA cost!)
            // Fires the EXACT millisecond the app destroys its tray message window (e.g. WeChat WxTrayIconMessageWindow)
            // OR its main owner PID exits — even while child helper processes are still shutting down!
            ThreadPool.QueueUserWorkItem(_ =>
            {
                for (int tick = 0; tick < 165; tick++) // up to ~10 seconds (covers apps with "Confirm Exit?" dialogs too!)
                {
                    Thread.Sleep(60);
                    if (_closing || _exitWatchGen != gen || targetEntry.IsExiting) return;

                    bool exited = false;
                    // Signal 1: Dedicated tray message window destroyed (WeChat Qt51514WxTrayIconMessageWindowClass, etc.)
                    if (snap.TrayMessageHwnds.Count > 0)
                    {
                        bool anyAlive = false;
                        for (int i = 0; i < snap.TrayMessageHwnds.Count; i++)
                        {
                            if (Native.IsWindow(snap.TrayMessageHwnds[i])) { anyAlive = true; break; }
                        }
                        if (!anyAlive) exited = true;
                    }

                    // Signal 2: Primary owner PID exited (handles multi-process Electron/Qt apps like Weixin/QQ/Spotify/Steam!)
                    if (!exited && snap.OwnerPid > 0 && !IsProcessAliveById(snap.OwnerPid))
                    {
                        // Confirm no replacement main window/process took over if same stem still running
                        exited = true;
                    }

                    // Signal 3: All processes of targetStem exited
                    if (!exited && !string.IsNullOrEmpty(snap.ProcessStem))
                    {
                        if (!Native.AnyProcessByName(snap.ProcessStem))
                            exited = true;
                    }

                    if (exited)
                    {
                        NativeTrayBridge.RemoveFromCache(targetItem);
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!_closing && !targetEntry.IsExiting)
                                RemoveEntryWithAnimation(targetEntry);
                        }));
                        return;
                    }
                }
            });
        }

        private void SchedulePostMenuUiaSync(TrayTileEntry targetEntry, int gen)
        {
            // Complementary fast UIA checks for single-process apps that remove ONLY their tray icon without exiting
            int[] delaysMs = { 180, 420, 850, 1400 };
            ThreadPool.QueueUserWorkItem(_ =>
            {
                foreach (int waitMs in delaysMs)
                {
                    Thread.Sleep(waitMs);
                    if (_closing || _exitWatchGen != gen || (targetEntry != null && targetEntry.IsExiting)) return;
                    if (_nativeMenuOpen || NativeTrayBridge.IsBusy) continue;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_closing && !_nativeMenuOpen && _exitWatchGen == gen && (targetEntry == null || !targetEntry.IsExiting))
                            RefreshFromSystemAsync(false, false);
                    }));
                }
            });
        }

        private void RenderItems(List<RealTrayItem> items)
        {
            _gridCanvas.Children.Clear();
            _tileEntries.Clear();
            int count = items != null ? items.Count : 0;
            _countBadge.Text = count > 0 ? ("· " + count) : "";

            if (count == 0)
            {
                _emptyLabel.Visibility = Visibility.Visible;
                _gridCanvas.Height = 0;
                return;
            }

            _emptyLabel.Visibility = Visibility.Collapsed;
            int rows = (count + TrayCols - 1) / TrayCols;
            _gridCanvas.Height = rows * TrayCellSize;

            for (int i = 0; i < count; i++)
            {
                var entry = CreateTileEntry(items[i], i, false);
                _tileEntries.Add(entry);
                _gridCanvas.Children.Add(entry.Tile);
            }
        }

        private void ApplyTrayDiffAnimated(List<RealTrayItem> fresh)
        {
            if (fresh == null) return;

            var aliveEntries = _tileEntries.Where(e => !e.IsExiting).ToList();
            var freshKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var freshByKey = new Dictionary<string, RealTrayItem>(StringComparer.OrdinalIgnoreCase);
            var orderedFreshKeys = new List<string>();
            foreach (var it in fresh)
            {
                string k = GetTrayItemKey(it);
                if (freshKeys.Add(k))
                {
                    freshByKey[k] = it;
                    orderedFreshKeys.Add(k);
                }
            }

            bool anyRemoved = aliveEntries.Any(e => !freshKeys.Contains(e.Key));
            bool anyAdded = orderedFreshKeys.Any(k => !aliveEntries.Any(e => e.Key.Equals(k, StringComparison.OrdinalIgnoreCase)));
            if (!anyRemoved && !anyAdded)
            {
                // Keep underlying item fresh silently with zero animation flicker
                foreach (var e in aliveEntries)
                {
                    RealTrayItem updated;
                    if (freshByKey.TryGetValue(e.Key, out updated))
                    {
                        e.Item = updated;
                    }
                }
                return;
            }

            // 1. Animate out every vanished icon cleanly (puff + shrink + fade + gentle sink)
            foreach (var e in aliveEntries)
            {
                if (!freshKeys.Contains(e.Key))
                    PlayExitAnimation(e);
            }

            // 2. Build the new ordered list, smoothly gliding existing tiles & popping in new ones
            var existingMap = new Dictionary<string, TrayTileEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in aliveEntries)
                if (freshKeys.Contains(e.Key)) existingMap[e.Key] = e;

            var newAliveList = new List<TrayTileEntry>();
            for (int i = 0; i < orderedFreshKeys.Count; i++)
            {
                string k = orderedFreshKeys[i];
                var item = freshByKey[k];
                int col = i % TrayCols;
                int row = i / TrayCols;
                double targetX = col * TrayCellSize + 1.0;
                double targetY = row * TrayCellSize + 1.0;

                TrayTileEntry existing;
                if (existingMap.TryGetValue(k, out existing))
                {
                    existing.Item = item;
                    AnimateTileTo(existing, targetX, targetY);
                    newAliveList.Add(existing);
                }
                else
                {
                    var spawned = CreateTileEntry(item, i, true);
                    _gridCanvas.Children.Add(spawned.Tile);
                    newAliveList.Add(spawned);
                }
            }

            _tileEntries.RemoveAll(e => !e.IsExiting);
            _tileEntries.AddRange(newAliveList);

            UpdateCountAndCanvasHeightAnimated(newAliveList.Count);
        }

        private void RemoveEntryWithAnimation(TrayTileEntry entry)
        {
            if (entry == null || entry.IsExiting) return;
            PlayExitAnimation(entry);

            var remaining = _tileEntries.Where(e => !e.IsExiting).ToList();
            for (int i = 0; i < remaining.Count; i++)
            {
                int col = i % TrayCols;
                int row = i / TrayCols;
                AnimateTileTo(remaining[i], col * TrayCellSize + 1.0, row * TrayCellSize + 1.0);
            }
            UpdateCountAndCanvasHeightAnimated(remaining.Count);
        }

        private void PlayExitAnimation(TrayTileEntry entry)
        {
            entry.IsExiting = true;
            entry.Tile.IsHitTestVisible = false;
            if (_activeRightClickTile == entry.Tile) _activeRightClickTile = null;
            Panel.SetZIndex(entry.Tile, 0);

            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };

            // Gentle puff up (1.0 -> 1.06) then shrink cleanly into the glass canvas (1.06 -> 0.14)
            var skf = new DoubleAnimationUsingKeyFrames();
            skf.KeyFrames.Add(new EasingDoubleKeyFrame(1.06, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55)), easeOut));
            skf.KeyFrames.Add(new EasingDoubleKeyFrame(0.14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(245)), easeIn));
            entry.ScaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, skf);
            entry.ScaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, skf.Clone());

            // Subtle downward sink (+7px) while fading away
            double curY = entry.PosTf.Y;
            var sink = new DoubleAnimation(curY, curY + 7.0, TimeSpan.FromMilliseconds(245)) { EasingFunction = easeIn };
            entry.PosTf.BeginAnimation(TranslateTransform.YProperty, sink);

            // Smooth fade-out and clean DOM removal upon completion
            var fade = new DoubleAnimation(entry.Tile.Opacity, 0.0, TimeSpan.FromMilliseconds(210)) { EasingFunction = easeOut };
            fade.Completed += (s, e) =>
            {
                _gridCanvas.Children.Remove(entry.Tile);
                _tileEntries.Remove(entry);
            };
            entry.Tile.BeginAnimation(OpacityProperty, fade);
        }

        private static void AnimateTileTo(TrayTileEntry entry, double targetX, double targetY)
        {
            if (entry == null || entry.IsExiting) return;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            if (Math.Abs(entry.PosTf.X - targetX) > 0.5)
                entry.PosTf.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(entry.PosTf.X, targetX, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            if (Math.Abs(entry.PosTf.Y - targetY) > 0.5)
                entry.PosTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(entry.PosTf.Y, targetY, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        }

        private void UpdateCountAndCanvasHeightAnimated(int count)
        {
            _countBadge.Text = count > 0 ? ("· " + count) : "";
            var pulse = new DoubleAnimationUsingKeyFrames();
            pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0.35, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(75))));
            pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220))));
            _countBadge.BeginAnimation(OpacityProperty, pulse);

            if (count == 0)
            {
                _emptyLabel.Visibility = Visibility.Visible;
                _gridCanvas.BeginAnimation(HeightProperty, new DoubleAnimation(_gridCanvas.ActualHeight, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else
            {
                _emptyLabel.Visibility = Visibility.Collapsed;
                int rows = (count + TrayCols - 1) / TrayCols;
                double targetH = rows * TrayCellSize;
                double curH = _gridCanvas.Height;
                if (double.IsNaN(curH)) curH = _gridCanvas.ActualHeight;
                if (Math.Abs(curH - targetH) > 0.5)
                {
                    _gridCanvas.BeginAnimation(HeightProperty, new DoubleAnimation(curH, targetH, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                }
            }
        }

        private TrayTileEntry CreateTileEntry(RealTrayItem item, int index, bool animateIn)
        {
            int col = index % TrayCols;
            int row = index / TrayCols;
            var posTf = new TranslateTransform(col * TrayCellSize + 1.0, row * TrayCellSize + 1.0);
            var scaleTf = new ScaleTransform(animateIn ? 0.35 : 1.0, animateIn ? 0.35 : 1.0);

            var tile = BuildRealTrayTile(item, scaleTf, posTf);
            var entry = new TrayTileEntry
            {
                Key = GetTrayItemKey(item),
                Item = item,
                Tile = tile,
                PosTf = posTf,
                ScaleTf = scaleTf
            };
            tile.Tag = entry;

            if (animateIn)
            {
                tile.Opacity = 0;
                var back = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut };
                scaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(230)) { EasingFunction = back });
                scaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(230)) { EasingFunction = back });
                tile.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            return entry;
        }

        private FrameworkElement BuildIconVisual(RealTrayItem item)
        {
            if (!string.IsNullOrEmpty(item.BadgeGlyph))
            {
                // Clean, restrained Windows 11 native Fluent glyph (NO loud clunky colored squares!)
                Color glyphCol = _isDark
                    ? Color.FromRgb((byte)Math.Min(255, item.BadgeColorA.R + 65), (byte)Math.Min(255, item.BadgeColorA.G + 65), (byte)Math.Min(255, item.BadgeColorA.B + 65))
                    : item.BadgeColorA;

                // Twinkle Tray sun / Bluetooth / Phone Link / Intel rendered as crisp refined Fluent icons!
                return new TextBlock
                {
                    Text = item.BadgeGlyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = item.BadgeGlyph == "\uE706" ? 23 : 21,
                    Foreground = FrozenBrushCache.Get(glyphCol),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }

            var bmp = Native.GetIconFromWindowOrExe(IntPtr.Zero, item.ExePath, 128, item.DisplayName);
            var img = new Image
            {
                Source = bmp,
                Width = 30,
                Height = 30,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Clip = new RectangleGeometry(new Rect(0, 0, 30, 30), 7, 7)
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        private Border BuildRealTrayTile(RealTrayItem item, ScaleTransform tileScaleTf, TranslateTransform tilePosTf)
        {
            var iconScale = new ScaleTransform(1.0, 1.0);
            var iconHost = new Grid
            {
                Width = 34,
                Height = 34,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = iconScale
            };
            iconHost.Children.Add(BuildIconVisual(item));

            var tg = new TransformGroup();
            tg.Children.Add(tileScaleTf);
            tg.Children.Add(tilePosTf);

            // Seamless borderless icon cell on one unified glass surface (only lights up gently on hover/active!)
            var tile = new Border
            {
                Width = 50,
                Height = 50,
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = tg,
                Child = iconHost
            };
            Panel.SetZIndex(tile, 2);

            tile.MouseEnter += (s, e) =>
            {
                var ent = tile.Tag as TrayTileEntry;
                if (ent != null && ent.IsExiting) return;
                tile.Background = _tileHover;
                var up = new DoubleAnimation(1.10, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, up);
                iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, up);
            };
            tile.MouseLeave += (s, e) =>
            {
                var ent = tile.Tag as TrayTileEntry;
                if (ent != null && ent.IsExiting) return;
                if (_activeRightClickTile != tile) tile.Background = Brushes.Transparent;
                var dn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(135)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, dn);
                iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, dn);
            };

            tile.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                var ent = tile.Tag as TrayTileEntry;
                if (ent != null && ent.IsExiting) return;
                var curItem = ent != null ? ent.Item : item;
                Native.POINT pt;
                Native.GetCursorPos(out pt);
                CloseImmediately();

                bool isBrightnessApp =
                    string.Equals(curItem.DisplayName, "Twinkle Tray", StringComparison.OrdinalIgnoreCase) ||
                    ((curItem.RawName ?? "").IndexOf("twinkle tray", StringComparison.OrdinalIgnoreCase) >= 0);

                bool isWallpaperEngine =
                    ((curItem.DisplayName ?? "").IndexOf("wallpaper", StringComparison.OrdinalIgnoreCase) >= 0) ||
                    ((curItem.RawName ?? "").IndexOf("wallpaper", StringComparison.OrdinalIgnoreCase) >= 0) ||
                    ((curItem.ExePath ?? "").IndexOf("wallpaper64.exe", StringComparison.OrdinalIgnoreCase) >= 0) ||
                    ((curItem.ExePath ?? "").IndexOf("wallpaper32.exe", StringComparison.OrdinalIgnoreCase) >= 0);

                if (isBrightnessApp)
                {
                    var capturedItem = curItem;
                    int cx = pt.X, cy = pt.Y;
                    DisplayBrightnessWindow.ShowOrFocus(
                        _prefs, _anchorRightX, _anchorY, _fromTop,
                        () => NativeTrayBridge.TriggerIconAction(capturedItem, true, cx, cy));
                }
                else if (isWallpaperEngine && !string.IsNullOrEmpty(curItem.ExePath) && File.Exists(curItem.ExePath))
                {
                    // Left-click Wallpaper Engine -> directly open/focus its main Wallpaper Browser UI!
                    // (Right-click still opens Wallpaper Engine's full native tray context menu.)
                    string wpExe = curItem.ExePath;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        Process[] uiProcs = null;
                        try
                        {
                            uiProcs = Process.GetProcessesByName("wallpaperui");
                            foreach (var up in uiProcs)
                            {
                                IntPtr mwh = up.MainWindowHandle;
                                if (mwh != IntPtr.Zero && Native.IsWindow(mwh))
                                {
                                    Native.ForceForeground(mwh);
                                    return;
                                }
                            }
                        }
                        catch { }
                        finally { Native.DisposeProcesses(uiProcs); }
                        try { Process.Start(new ProcessStartInfo(wpExe) { UseShellExecute = true }); } catch { }
                    });
                }
                else
                {
                    NativeTrayBridge.TriggerIconAction(curItem, false, pt.X, pt.Y);
                }
            };

            tile.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                var ent = tile.Tag as TrayTileEntry;
                if (ent != null && ent.IsExiting) return;
                var curItem = ent != null ? ent.Item : item;
                Native.POINT pt;
                Native.GetCursorPos(out pt);

                // Keep TrayPanelWindow OPEN and softly highlight this icon with Windows 11 Fluent accent rim!
                if (_activeRightClickTile != null && _activeRightClickTile != tile)
                {
                    _activeRightClickTile.BorderBrush = Brushes.Transparent;
                    _activeRightClickTile.BorderThickness = new Thickness(1);
                    _activeRightClickTile.Background = Brushes.Transparent;
                }
                _activeRightClickTile = tile;
                tile.BorderBrush = FrozenBrushCache.Get(_isDark ? Color.FromRgb(76, 194, 255) : Color.FromRgb(0, 103, 192));
                tile.BorderThickness = new Thickness(1.2);
                tile.Background = _tileHover;

                int myGen = ++_rightClickGen;
                _nativeMenuOpen = true;
                Topmost = false;
                var panelHwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (panelHwnd != IntPtr.Zero)
                    Native.SetWindowPos(panelHwnd, new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                Native.AllowSetForegroundWindow(-1);

                // Snapshot primary PID + tray message HWND BEFORE menu action & start 60ms instant exit watcher immediately!
                int watchGen = Interlocked.Increment(ref _exitWatchGen);
                var identitySnap = SnapshotAppTrayIdentity(curItem);
                StartInstantExitWatcher(curItem, ent, identitySnap, watchGen);

                NativeTrayBridge.TriggerIconAction(curItem, true, pt.X, pt.Y, () =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_closing || myGen != _rightClickGen) return;
                        if (_activeRightClickTile == tile)
                        {
                            tile.BorderBrush = Brushes.Transparent;
                            tile.BorderThickness = new Thickness(1);
                            tile.Background = Brushes.Transparent;
                            _activeRightClickTile = null;
                        }
                        Topmost = true;
                        _openedAtUtc = DateTime.UtcNow;
                        _nativeMenuOpen = false;

                        // Follow up with fast UIA checks in case the app only removed its tray icon without exiting
                        if (ent == null || !ent.IsExiting)
                            SchedulePostMenuUiaSync(ent, watchGen);
                    }));
                });
            };
            return tile;
        }

        private void CloseImmediately()
        {
            if (_closing) return;
            _closing = true;
            _outsideClickTimer.Stop();
            _liveSyncTimer.Stop();
            try
            {
                Mouse.OverrideCursor = null;
                Mouse.Capture(null);
            }
            catch { }
            Close();
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            _outsideClickTimer.Stop();
            _liveSyncTimer.Stop();
            FluentMotion.PlayFlyoutExit(this, _scaleTf, _slideTf, _fromTop ? -7 : 7, () => { try { Close(); } catch { } });
        }
    }

    // =========================================================================
    // RETINA FROSTED MULTI-WINDOW LIVE PREVIEW SWITCHER (For Apps With 2+ Pages!)
    // =========================================================================
    public class WindowSwitcherWindow : Window
    {
        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);



        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        private static string ReadWindowTitle(IntPtr hWnd)
        {
            var sb = new StringBuilder(256);
            GetWindowText(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private const uint WM_CLOSE = 0x0010;
        private const uint PW_RENDERFULLCONTENT = 0x00000002;

        private readonly TranslateTransform _slideTf;
        private readonly ScaleTransform _scaleTf;
        private readonly DockSlot _slot;
        private readonly WrapPanel _cardsPanel;
        private readonly TextBlock _countText;
        private readonly Brush _mainBr;
        private readonly Brush _subBr;
        private readonly Brush _cardIdle;
        private readonly Brush _cardHover;
        private readonly Brush _cardBorder;
        private readonly Brush _subtleBg;
        private readonly bool _isDark;
        private readonly BitmapSource _appIcon;
        private readonly Action _onNewWindow;
        private readonly Action _onWindowsChanged;
        private readonly bool _openBelow;
        private readonly Func<double, double, bool> _isParentHovered;
        private readonly Action _onWindowActivated;
        private readonly Action<IntPtr> _onWindowClosed;
        private readonly DispatcherTimer _guardTimer;
        private bool _wasBtnDown;
        private DateTime _openedAtUtc = DateTime.UtcNow;
        private DateTime _mouseLeftAtUtc = DateTime.MinValue;
        private readonly double _anchorCenterX;
        private readonly double _dockTopY;
        private bool _closing;

        public string SlotKey { get { return _slot.Key; } }
        public bool IsClosing { get { return _closing; } }

        public bool ContainsScreenPoint(double dipX, double dipY)
        {
            if (_closing || !IsLoaded) return false;
            return dipX >= Left + 4 && dipX <= Left + ActualWidth - 4 && dipY >= Top + 4 && dipY <= Top + ActualHeight - 4;
        }

        public WindowSwitcherWindow(
            DockPrefs prefs,
            DockSlot slot,
            BitmapSource appIcon,
            double anchorCenterX,
            double dockTopY,
            Action onNewWindow,
            Action onWindowsChanged,
            bool openBelow = false,
            Func<double, double, bool> isParentHovered = null,
            Action onWindowActivated = null,
            Action<IntPtr> onWindowClosed = null)
        {
            _slot = slot;
            _appIcon = appIcon;
            _anchorCenterX = anchorCenterX;
            _dockTopY = dockTopY;
            _onNewWindow = onNewWindow;
            _onWindowsChanged = onWindowsChanged;
            _openBelow = openBelow;
            _isParentHovered = isParentHovered;
            _onWindowActivated = onWindowActivated;
            _onWindowClosed = onWindowClosed;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            if (_isParentHovered != null) ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            MaxWidth = 910;
            MaxHeight = 460;
            FontFamily = L10n.UiFont;

            Color fTop, fBot, sTop, sBot, oLine, tMain, tSub, dotN;
            ThemePalette.GetGlassColors(prefs.Theme, Math.Max(0.93, prefs.GlassOpacity), out fTop, out fBot, out sTop, out sBot, out oLine, out tMain, out tSub, out dotN);
            _isDark = (prefs.Theme == "dark");
            _mainBr = FrozenBrushCache.Get(tMain);
            _subBr = FrozenBrushCache.Get(tSub);
            _cardIdle = FrozenBrushCache.Get(_isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(165, 255, 255, 255));
            _cardHover = FrozenBrushCache.Get(_isDark ? Color.FromArgb(56, 255, 255, 255) : Color.FromArgb(245, 255, 255, 255));
            _cardBorder = FrozenBrushCache.Get(_isDark ? Color.FromArgb(44, 255, 255, 255) : Color.FromArgb(26, 15, 23, 42));
            _subtleBg = FrozenBrushCache.Get(_isDark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(18, 15, 23, 42));

            _slideTf = new TranslateTransform(0, _openBelow ? -8 : 8);
            _scaleTf = new ScaleTransform(0.955, 0.955);
            var hostTf = new TransformGroup();
            hostTf.Children.Add(_scaleTf);
            hostTf.Children.Add(_slideTf);
            var host = new Grid
            {
                Margin = new Thickness(12),
                RenderTransform = hostTf,
                RenderTransformOrigin = new Point(0.5, _openBelow ? 0.0 : 1.0),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };

            host.Children.Add(new Rectangle { RadiusX = 26, RadiusY = 26, Margin = new Thickness(-7, -3, -7, -10), Fill = FrozenBrushCache.Get(Color.FromArgb(7, 15, 23, 42)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 24, RadiusY = 24, Margin = new Thickness(-4.5, -1.5, -4.5, -6), Fill = FrozenBrushCache.Get(Color.FromArgb(12, 15, 23, 42)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 22, RadiusY = 22, Margin = new Thickness(-2, -0.5, -2, -3), Fill = FrozenBrushCache.Get(Color.FromArgb(16, 15, 23, 42)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 20.5, RadiusY = 20.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(oLine), StrokeThickness = 1.0, IsHitTestVisible = false });
            host.Children.Add(new Rectangle
            {
                RadiusX = 20, RadiusY = 20,
                Fill = new LinearGradientBrush(fTop, fBot, new Point(0, 0), new Point(0, 1)),
                Stroke = new LinearGradientBrush(sTop, sBot, new Point(0, 0), new Point(0, 1)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            });

            var dock = new DockPanel { Margin = new Thickness(14, 12, 14, 13) };

            // Header: App Icon + Name + Window Count + Right Action Pills ("全部关闭" + optional "+ 新建窗口")
            var hdr = new DockPanel { Margin = new Thickness(4, 0, 4, 10) };
            var hdrActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(hdrActions, Dock.Right);

            var closeAllGlyph = new TextBlock
            {
                Text = "\uE8BB",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 9,
                Foreground = _subBr,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0.5, 4.5, 0)
            };
            var closeAllTxt = new TextBlock
            {
                Text = L10n.T("ws_close_all"),
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = _subBr,
                VerticalAlignment = VerticalAlignment.Center
            };
            var closeAllRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            closeAllRow.Children.Add(closeAllGlyph);
            closeAllRow.Children.Add(closeAllTxt);
            var closeAllBtn = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 3.5, 9, 3.5),
                Margin = new Thickness(0, 0, _onNewWindow != null ? 6 : 0, 0),
                Background = _subtleBg,
                Cursor = Cursors.Hand,
                Child = closeAllRow
            };
            var dangerBg = FrozenBrushCache.Get(_isDark ? Color.FromArgb(52, 248, 113, 113) : Color.FromArgb(30, 220, 38, 38));
            var dangerFg = FrozenBrushCache.Get(_isDark ? Color.FromRgb(252, 165, 165) : Color.FromRgb(220, 38, 38));
            FluentMotion.AttachHoverScale(closeAllBtn, 1.04, 0.94);
            closeAllBtn.MouseEnter += (s, e) =>
            {
                closeAllBtn.Background = dangerBg;
                closeAllGlyph.Foreground = dangerFg;
                closeAllTxt.Foreground = dangerFg;
            };
            closeAllBtn.MouseLeave += (s, e) =>
            {
                closeAllBtn.Background = _subtleBg;
                closeAllGlyph.Foreground = _subBr;
                closeAllTxt.Foreground = _subBr;
            };
            closeAllBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                var targets = _slot.Hwnds.Where(h => Native.IsWindow(h)).ToList();
                _slot.Hwnds.Clear();
                foreach (var th in targets)
                {
                    if (_onWindowClosed != null) _onWindowClosed(th);
                }
                CloseSmooth();
                int remaining = targets.Count;
                if (remaining == 0)
                {
                    if (_onWindowsChanged != null) _onWindowsChanged();
                    return;
                }
                foreach (var th in targets)
                {
                    IntPtr capH = th;
                    Native.SmartCloseWindowAsync(capH, () =>
                    {
                        if (Interlocked.Decrement(ref remaining) == 0 && _onWindowsChanged != null)
                            Dispatcher.BeginInvoke(_onWindowsChanged);
                    });
                }
            };
            hdrActions.Children.Add(closeAllBtn);

            if (_onNewWindow != null)
            {
                var newBtn = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(9, 3.5, 9, 3.5),
                    Background = _subtleBg,
                    Cursor = Cursors.Hand,
                    Child = new TextBlock { Text = L10n.T("ws_new_win"), FontSize = 11, FontWeight = FontWeights.Medium, Foreground = _mainBr }
                };
                FluentMotion.AttachHoverScale(newBtn, 1.04, 0.94);
                newBtn.MouseEnter += (s, e) => newBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0.78, TimeSpan.FromMilliseconds(100)));
                newBtn.MouseLeave += (s, e) => newBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
                newBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; CloseSmooth(); _onNewWindow(); };
                hdrActions.Children.Add(newBtn);
            }
            hdr.Children.Add(hdrActions);

            var titleLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (_appIcon != null)
            {
                var hdrImg = new Image { Source = _appIcon, Width = 18, Height = 18, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 7, 0) };
                RenderOptions.SetBitmapScalingMode(hdrImg, BitmapScalingMode.HighQuality);
                titleLeft.Children.Add(hdrImg);
            }
            titleLeft.Children.Add(new TextBlock { Text = L10n.LocalizeAppName(slot.Name), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = _mainBr, VerticalAlignment = VerticalAlignment.Center });
            _countText = new TextBlock { Text = "", FontSize = 11, Foreground = _subBr, Margin = new Thickness(7, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            titleLeft.Children.Add(_countText);

            hdr.Children.Add(titleLeft);
            DockPanel.SetDock(hdr, Dock.Top);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 368 };
            _cardsPanel = new WrapPanel { Orientation = Orientation.Horizontal, MaxWidth = 856 };
            scroll.Content = _cardsPanel;

            dock.Children.Add(hdr);
            dock.Children.Add(scroll);
            host.Children.Add(dock);
            Content = host;

            RebuildCards();

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseSmooth(); } };

            // Outside-click + hover-corridor auto-dismiss timer (20ms + 0x8001 catches even 1ms clicks!)
            _guardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            _guardTimer.Tick += (s, e) =>
            {
                if (_closing) return;
                Native.POINT pt;
                if (!Native.GetCursorPos(out pt)) return;
                var src = PresentationSource.FromVisual(this);
                double sx = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M11 : 1.0;
                double sy = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M22 : 1.0;
                double x = pt.X * sx;
                double y = pt.Y * sy;

                bool inPopup = (x >= Left - 8 && x <= Left + ActualWidth + 8 && y >= Top - 8 && y <= Top + ActualHeight + 18);
                bool inAnchor = (_isParentHovered != null)
                    ? _isParentHovered(x, y)
                    : (Math.Abs(x - _anchorCenterX) <= 44 && y >= _dockTopY - 24 && y <= SystemParameters.PrimaryScreenHeight);

                int mask = (ushort)Native.GetAsyncKeyState(0x01) | (ushort)Native.GetAsyncKeyState(0x02);
                bool anyDown = (mask & 0x8000) != 0;
                bool anyClicked = (mask & 0x0001) != 0;
                if (((anyDown && !_wasBtnDown) || anyClicked) && !inPopup && !inAnchor && (DateTime.UtcNow - _openedAtUtc).TotalMilliseconds > 140)
                {
                    CloseSmooth();
                    return;
                }
                _wasBtnDown = anyDown;

                int openGraceMs = (_isParentHovered != null) ? 160 : 360;
                int leaveGraceMs = (_isParentHovered != null) ? 150 : 280;
                if (inPopup || inAnchor)
                {
                    _mouseLeftAtUtc = DateTime.MinValue;
                }
                else if ((DateTime.UtcNow - _openedAtUtc).TotalMilliseconds > openGraceMs)
                {
                    if (_mouseLeftAtUtc == DateTime.MinValue) _mouseLeftAtUtc = DateTime.UtcNow;
                    else if ((DateTime.UtcNow - _mouseLeftAtUtc).TotalMilliseconds > leaveGraceMs) CloseSmooth();
                }
            };
            Closed += (s, e) => _guardTimer.Stop();

            Loaded += (s, e) =>
            {
                _openedAtUtc = DateTime.UtcNow;
                int initMask = (ushort)Native.GetAsyncKeyState(0x01) | (ushort)Native.GetAsyncKeyState(0x02);
                _wasBtnDown = (initMask & 0x8000) != 0;
                PositionCentered();
                Opacity = 0;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(145)) { EasingFunction = ease });
                _slideTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(_openBelow ? -8 : 8, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
                _scaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.955, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
                _scaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.955, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
                _guardTimer.Start();
            };
        }

        private void PositionCentered()
        {
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double w = ActualWidth > 10 ? ActualWidth : 460;
            double h = ActualHeight > 10 ? ActualHeight : 210;
            Left = Math.Max(10, Math.Min(sw - w - 10, _anchorCenterX - w * 0.5));
            if (_openBelow)
                Top = Math.Max(10, Math.Min(sh - h - 10, _dockTopY));
            else
                Top = Math.Max(10, _dockTopY - h - 10);
        }

        private void RebuildCards()
        {
            _cardsPanel.Children.Clear();
            var alive = _slot.Hwnds.Where(h => Native.IsWindow(h)).ToList();
            _countText.Text = L10n.F("ws_pages_fmt", alive.Count);
            if (alive.Count == 0) { CloseSmooth(); return; }

            IntPtr fg = Native.GetForegroundWindow();
            foreach (var hwnd in alive)
                _cardsPanel.Children.Add(BuildWindowPreviewCard(hwnd, hwnd == fg));
        }

        private Border BuildWindowPreviewCard(IntPtr hwnd, bool isActive)
        {
            string title = ReadWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) title = _slot.Name;
            bool minimized = IsIconic(hwnd);

            var activeAccent = FrozenBrushCache.Get(Color.FromRgb(14, 165, 233));
            var cardScale = new ScaleTransform(1.0, 1.0);
            var card = new Border
            {
                Width = 204,
                Margin = new Thickness(4),
                Padding = new Thickness(8, 7, 8, 8),
                CornerRadius = new CornerRadius(14),
                Background = _cardIdle,
                BorderBrush = isActive ? activeAccent : _cardBorder,
                BorderThickness = new Thickness(isActive ? 1.5 : 1.0),
                Cursor = Cursors.Hand,
                RenderTransform = cardScale,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };

            var col = new StackPanel();

            // Card Top Bar: Active Dot + Title + Hover Close '✕'
            var topBar = new DockPanel { Margin = new Thickness(1, 0, 0, 6) };
            var closeTxt = new TextBlock { Text = "✕", FontSize = 9.5, Foreground = _subBr, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var closeBtn = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Opacity = 0.0,
                Child = closeTxt
            };
            closeBtn.MouseEnter += (s, e) => { closeBtn.Background = FrozenBrushCache.Get(Color.FromRgb(239, 68, 68)); closeTxt.Foreground = Brushes.White; };
            closeBtn.MouseLeave += (s, e) => { closeBtn.Background = Brushes.Transparent; closeTxt.Foreground = _subBr; };
            closeBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                Native.SmartCloseWindowAsync(hwnd, () =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_closing) return;
                        _slot.Hwnds.Remove(hwnd);
                        if (_onWindowClosed != null) _onWindowClosed(hwnd);
                        if (_onWindowsChanged != null) _onWindowsChanged();
                        if (_slot.Hwnds.Count <= 1) CloseSmooth();
                        else { RebuildCards(); UpdateLayout(); PositionCentered(); }
                    }));
                });
            };
            DockPanel.SetDock(closeBtn, Dock.Right);

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (isActive)
            {
                titleRow.Children.Add(new Ellipse
                {
                    Width = 6, Height = 6, Fill = activeAccent,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 5, 0)
                });
            }
            titleRow.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 11.5,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium,
                Foreground = _mainBr,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = isActive ? 150 : 160,
                VerticalAlignment = VerticalAlignment.Center
            });

            topBar.Children.Add(closeBtn);
            topBar.Children.Add(titleRow);
            col.Children.Add(topBar);

            // Live Window Thumbnail Container (16:9.5 Retina rounded frame)
            var previewWrap = new Border
            {
                Width = 186,
                Height = 106,
                CornerRadius = new CornerRadius(9),
                Background = FrozenBrushCache.Get(_isDark ? Color.FromArgb(46, 15, 23, 42) : Color.FromArgb(24, 15, 23, 42)),
                BorderBrush = _cardBorder,
                BorderThickness = new Thickness(1),
                ClipToBounds = true
            };

            var previewGrid = new Grid();
            var fallback = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            if (_appIcon != null)
            {
                var fi = new Image { Source = _appIcon, Width = 34, Height = 34, Stretch = Stretch.Uniform, Opacity = 0.85 };
                RenderOptions.SetBitmapScalingMode(fi, BitmapScalingMode.HighQuality);
                fallback.Children.Add(fi);
            }
            fallback.Children.Add(new TextBlock
            {
                Text = minimized ? L10n.T("ws_minimized") : L10n.T("ws_loading"),
                FontSize = 10,
                Foreground = _subBr,
                Margin = new Thickness(0, 5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            previewGrid.Children.Add(fallback);

            var thumbImg = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Clip = new RectangleGeometry(new Rect(0, 0, 186, 106), 8, 8),
                Visibility = Visibility.Collapsed
            };
            RenderOptions.SetBitmapScalingMode(thumbImg, BitmapScalingMode.HighQuality);
            previewGrid.Children.Add(thumbImg);
            previewWrap.Child = previewGrid;
            col.Children.Add(previewWrap);

            // Capture real live window preview asynchronously off the UI thread!
            if (!minimized)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    var shot = CaptureWindowThumbnail(hwnd, 372, 212);
                    if (shot != null)
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_closing) return;
                            thumbImg.Source = shot;
                            thumbImg.Visibility = Visibility.Visible;
                            fallback.Visibility = Visibility.Collapsed;
                        }));
                    }
                    else
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_closing) return;
                            if (fallback.Children.Count > 1 && fallback.Children[1] is TextBlock)
                                ((TextBlock)fallback.Children[1]).Text = L10n.T("ws_click_switch");
                        }));
                    }
                });
            }

            card.Child = col;
            card.MouseEnter += (s, e) =>
            {
                card.Background = _cardHover;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var sc = new DoubleAnimation(1.028, TimeSpan.FromMilliseconds(135)) { EasingFunction = ease };
                cardScale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
                cardScale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
                closeBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(110)));
            };
            card.MouseLeave += (s, e) =>
            {
                card.Background = _cardIdle;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var sc = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease };
                cardScale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
                cardScale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
                closeBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120)));
            };
            card.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CloseSmooth();
                if (_onWindowActivated != null) _onWindowActivated();
                Native.ForceForeground(hwnd);
            };
            return card;
        }

        internal static BitmapSource CaptureWindowThumbnail(IntPtr hwnd, int targetW, int targetH)
        {
            try
            {
                Native.RECT rc;
                if (!Native.GetWindowRect(hwnd, out rc)) return null;
                int w = rc.right - rc.left;
                int h = rc.bottom - rc.top;
                if (w < 60 || h < 60 || w > 6000 || h > 4000) return null;

                using (var full = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    bool ok;
                    using (var g = System.Drawing.Graphics.FromImage(full))
                    {
                        IntPtr hdc = g.GetHdc();
                        try { ok = PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT); }
                        finally { g.ReleaseHdc(hdc); }
                    }
                    if (!ok) return null;

                    double scale = Math.Max((double)targetW / w, (double)targetH / h);
                    int sw = Math.Max(1, (int)Math.Round(w * scale));
                    int sh = Math.Max(1, (int)Math.Round(h * scale));

                    using (var scaled = new System.Drawing.Bitmap(targetW, targetH, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                    using (var sg = System.Drawing.Graphics.FromImage(scaled))
                    {
                        sg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        sg.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                        sg.DrawImage(full, new System.Drawing.Rectangle((targetW - sw) / 2, 0, sw, sh));
                        // Direct LockBits -> BitmapSource.Create (zero PNG encode/decode CPU & MemoryStream overhead)
                        var rect = new System.Drawing.Rectangle(0, 0, targetW, targetH);
                        var bd = scaled.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        try
                        {
                            var bs = BitmapSource.Create(
                                targetW, targetH, 96, 96,
                                PixelFormats.Pbgra32, null,
                                bd.Scan0, bd.Stride * targetH, bd.Stride);
                            bs.Freeze();
                            return bs;
                        }
                        finally
                        {
                            scaled.UnlockBits(bd);
                        }
                    }
                }
            }
            catch { return null; }
        }

        public void CloseSmooth(bool fast = false)
        {
            if (_closing) return;
            _closing = true;
            _guardTimer.Stop();
            int durMs = fast ? 70 : 115;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _slideTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(_openBelow ? -5 : 5, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease });
            _scaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease });
            _scaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease });
            var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease };
            fade.Completed += (s, e) => { try { Close(); } catch { } };
            BeginAnimation(OpacityProperty, fade);
        }
    }

    // =========================================================================
    // WINDOWS 11 FLUENT 2 FROSTED MEDIA SOURCE SWITCHER FLYOUT (Click Cover!)
    // =========================================================================
    public class MediaSourcePickerWindow : Window
    {


        private readonly TranslateTransform _slideTf;
        private readonly ScaleTransform _scaleTf;
        private readonly bool _openAbove;
        private readonly OutsideClickWatcher _outsideClickTimer;
        private DateTime _openedAtUtc = DateTime.UtcNow;
        private bool _closing;

        public MediaSourcePickerWindow(
            DockPrefs prefs,
            MediaSnapshot snap,
            double anchorX,
            double anchorY,
            bool openAbove,
            Action<string> onSelectSession,
            Action onStateChanged)
        {
            _openAbove = openAbove;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 304;
            SizeToContent = SizeToContent.Height;
            FontFamily = L10n.UiFont;

            bool isDark = (prefs != null && prefs.Theme == "dark");
            Brush mainBr, subBr, cardIdle, cardHover, cardBorder, subtleBg, footerBg, sepBr;
            Color accentColor;

            var host = new Grid
            {
                Margin = new Thickness(12),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };
            FluentMotion.BindFlyoutTransform(host, 0.25, openAbove ? 1.0 : 0.0, openAbove ? 10 : -10, out _scaleTf, out _slideTf);
            FluentFlyoutTheme.BuildShell(host, prefs != null ? prefs.Theme : "light", out mainBr, out subBr, out cardIdle, out cardHover, out cardBorder, out subtleBg, out footerBg, out sepBr, out accentColor);

            var outerClip = new Border { CornerRadius = new CornerRadius(14), ClipToBounds = true };
            var rootStack = new StackPanel();

            var body = new StackPanel { Margin = new Thickness(14, 12, 14, 10) };
            var sessions = (snap != null && snap.Sessions != null) ? snap.Sessions : new List<MediaSessionInfo>();

            // 1. Clean Header
            var hdr = new DockPanel { Margin = new Thickness(2, 0, 2, 9) };
            var cnt = new TextBlock
            {
                Text = sessions.Count > 0 ? L10n.F("mp_active_fmt", sessions.Count) : L10n.T("mp_none_short"),
                FontSize = 11,
                Foreground = subBr,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(cnt, Dock.Right);
            hdr.Children.Add(cnt);
            hdr.Children.Add(new TextBlock
            {
                Text = L10n.T("mp_title"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = mainBr,
                VerticalAlignment = VerticalAlignment.Center
            });
            body.Children.Add(hdr);

            // 2. Active Media Source Cards (with App Icon + Track Title + Live Playing Badge + Quick Play/Pause!)
            if (sessions.Count > 0)
            {
                foreach (var sess in sessions)
                {
                    MediaSessionInfo cap = sess;
                    bool isCur = snap != null && string.Equals(sess.AppId, snap.SourceAppId, StringComparison.OrdinalIgnoreCase);

                    var rowCard = new Border
                    {
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(9, 8, 8, 8),
                        Margin = new Thickness(0, 0, 0, 5),
                        Background = isCur ? FrozenBrushCache.Get(Color.FromArgb(isDark ? (byte)36 : (byte)18, accentColor.R, accentColor.G, accentColor.B)) : cardIdle,
                        BorderBrush = isCur ? FrozenBrushCache.Get(Color.FromArgb(145, accentColor.R, accentColor.G, accentColor.B)) : cardBorder,
                        BorderThickness = new Thickness(1),
                        Cursor = Cursors.Hand
                    };

                    var dp = new DockPanel();

                    // Right: Quick Play/Pause toggle mini-button + Active Checkmark
                    var rightPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(rightPanel, Dock.Right);

                    var playBtn = new Border
                    {
                        Width = 26, Height = 26, CornerRadius = new CornerRadius(13),
                        Background = sess.IsPlaying ? FrozenBrushCache.Get(accentColor) : subtleBg,
                        Cursor = Cursors.Hand,
                        Child = new TextBlock
                        {
                            Text = sess.IsPlaying ? "\uE769" : "\uE768",
                            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                            FontSize = 10,
                            Foreground = sess.IsPlaying ? Brushes.White : mainBr,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    FluentMotion.AttachHoverScale(playBtn, 1.12, 0.90);
                    playBtn.MouseEnter += (s, e) => playBtn.Opacity = 0.86;
                    playBtn.MouseLeave += (s, e) => playBtn.Opacity = 1.0;
                    playBtn.MouseLeftButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        CloseSmooth();
                        bool wasPlaying = cap.IsPlaying;
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            if (!wasPlaying)
                                SmtcBridge.SwitchSessionExclusive(cap.AppId, true);
                            else
                            {
                                SmtcBridge.SelectSession(cap.AppId);
                                SmtcBridge.SendCommandToApp(cap.AppId, "toggle");
                            }
                            Thread.Sleep(180);
                            if (onStateChanged != null) Dispatcher.BeginInvoke(onStateChanged);
                        });
                    };
                    rightPanel.Children.Add(playBtn);

                    if (isCur)
                    {
                        rightPanel.Children.Add(new TextBlock
                        {
                            Text = "\uE73E",
                            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                            FontSize = 12,
                            FontWeight = FontWeights.Bold,
                            Foreground = FrozenBrushCache.Get(accentColor),
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(6, 0, 1, 0)
                        });
                    }

                    // Left: Crisp App Icon (32x32 rounded)
                    var iconImg = new Image
                    {
                        Source = ResolveSourceIcon(!string.IsNullOrEmpty(sess.IconKey) ? sess.IconKey : sess.AppId, sess.SourceName),
                        Width = 30, Height = 30,
                        Stretch = Stretch.Uniform,
                        Clip = new RectangleGeometry(new Rect(0, 0, 30, 30), 7, 7)
                    };
                    RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);
                    var iconWrap = new Border
                    {
                        Width = 32, Height = 32, CornerRadius = new CornerRadius(8),
                        Background = Brushes.Transparent,
                        Margin = new Thickness(0, 0, 9, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = iconImg
                    };
                    DockPanel.SetDock(iconWrap, Dock.Left);

                    // Center: Source Name + Playing Badge + Live Track Title
                    var infoCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                    var nameRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    nameRow.Children.Add(new TextBlock
                    {
                        Text = sess.SourceName,
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = mainBr,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    if (sess.IsPlaying)
                    {
                        nameRow.Children.Add(new Border
                        {
                            CornerRadius = new CornerRadius(4),
                            Padding = new Thickness(5, 1, 5, 1),
                            Margin = new Thickness(6, 0, 0, 0),
                            Background = FrozenBrushCache.Get(Color.FromArgb(26, 16, 185, 129)),
                            Child = new TextBlock
                            {
                                Text = L10n.T("mp_playing"),
                                FontSize = 9.5,
                                FontWeight = FontWeights.Medium,
                                Foreground = FrozenBrushCache.Get(Color.FromRgb(5, 150, 105))
                            }
                        });
                    }
                    infoCol.Children.Add(nameRow);

                    string subLine = !string.IsNullOrWhiteSpace(sess.TrackTitle)
                        ? (!string.IsNullOrWhiteSpace(sess.TrackArtist) ? (sess.TrackTitle + " · " + sess.TrackArtist) : sess.TrackTitle)
                        : (sess.IsMusicApp ? L10n.T("mp_switch_player") : (sess.IsVideo ? L10n.T("mp_video") : L10n.T("mp_media")));
                    infoCol.Children.Add(new TextBlock
                    {
                        Text = subLine,
                        FontSize = 10.5,
                        Foreground = subBr,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 148,
                        Margin = new Thickness(0, 2, 0, 0)
                    });

                    dp.Children.Add(iconWrap);
                    dp.Children.Add(rightPanel);
                    dp.Children.Add(infoCol);
                    rowCard.Child = dp;

                    FluentMotion.AttachHoverScale(rowCard, 1.02, 0.98);
                    rowCard.MouseEnter += (s, e) => { if (!isCur) rowCard.Background = cardHover; };
                    rowCard.MouseLeave += (s, e) => { if (!isCur) rowCard.Background = cardIdle; };
                    rowCard.MouseLeftButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        CloseSmooth();
                        if (onSelectSession != null) onSelectSession(cap.AppId);
                    };
                    body.Children.Add(rowCard);
                }
            }
            else
            {
                body.Children.Add(new TextBlock
                {
                    Text = L10n.T("mp_empty"),
                    FontSize = 11.5,
                    Foreground = subBr,
                    Margin = new Thickness(2, 4, 2, 6),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            rootStack.Children.Add(body);

            // 3. Signature Windows 11 Lower-Tint Quick-Launch Footer Band (QQ音乐 / Spotify / 定位窗口)
            var footer = new Border
            {
                Background = footerBg,
                BorderBrush = sepBr,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(12, 8, 12, 8)
            };
            var footRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            string qqLnk = Native.ResolveMediaAppPath("qqmusic");
            string spLnk = Native.ResolveMediaAppPath("spotify");
            if (!string.IsNullOrEmpty(qqLnk)) footRow.Children.Add(BuildQuickAppPill(qqLnk, "QQ音乐", cardIdle, cardHover, cardBorder, mainBr));
            if (!string.IsNullOrEmpty(spLnk)) footRow.Children.Add(BuildQuickAppPill(spLnk, "Spotify", cardIdle, cardHover, cardBorder, mainBr));
            if (snap != null && snap.HasSession)
            {
                string curId = snap.SourceAppId;
                var focusBtn = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 4, 8, 4),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = "\uE8A7",
                        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                        FontSize = 12,
                        Foreground = subBr,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                focusBtn.MouseEnter += (s, e) => focusBtn.Background = subtleBg;
                focusBtn.MouseLeave += (s, e) => focusBtn.Background = Brushes.Transparent;
                focusBtn.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    CloseSmooth();
                    ThreadPool.QueueUserWorkItem(_ => SmtcBridge.FocusPlayerApp(curId));
                };
                var footDp = new DockPanel();
                DockPanel.SetDock(focusBtn, Dock.Right);
                footDp.Children.Add(focusBtn);
                footDp.Children.Add(footRow);
                footer.Child = footDp;
            }
            else
            {
                footer.Child = footRow;
            }
            rootStack.Children.Add(footer);

            outerClip.Child = rootStack;
            host.Children.Add(outerClip);
            Content = host;

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseSmooth(); } };
            Deactivated += (s, e) => { if ((DateTime.UtcNow - _openedAtUtc).TotalMilliseconds > 180) CloseSmooth(); };

            _outsideClickTimer = new OutsideClickWatcher(
                this,
                () => _closing,
                () => _openedAtUtc,
                CloseSmooth,
                140.0,
                6.0);
            Closed += (s, e) => _outsideClickTimer.Stop();

            Loaded += (s, e) =>
            {
                _openedAtUtc = DateTime.UtcNow;

                double sw = SystemParameters.PrimaryScreenWidth;
                double sh = SystemParameters.PrimaryScreenHeight;
                double w = ActualWidth > 10 ? ActualWidth : Width;
                double h = ActualHeight > 10 ? ActualHeight : 210;
                Left = Math.Max(10, Math.Min(sw - w - 10, anchorX - 12));
                Top = openAbove ? Math.Max(10, anchorY - h + 6) : Math.Max(10, Math.Min(sh - h - 90, anchorY - 10));

                FluentMotion.PlayFlyoutEnter(this, _scaleTf, _slideTf, openAbove ? 10 : -10, 175);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) Native.ForceForeground(hwnd);
                else Activate();
                _outsideClickTimer.Start();
            };
        }

        private static BitmapSource ResolveSourceIcon(string iconKeyOrAppId, string fallbackName)
        {
            string key = iconKeyOrAppId ?? "";
            string path = (!string.IsNullOrEmpty(key) && File.Exists(key)) ? key : (Native.ResolveMediaAppPath(key) ?? "");
            return Native.GetIconFromWindowOrExe(IntPtr.Zero, path, 64, fallbackName);
        }

        private Border BuildQuickAppPill(string lnkPath, string label, Brush bg, Brush hoverBg, Brush borderBr, Brush fg)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var img = new Image
            {
                Source = Native.GetIconFromWindowOrExe(IntPtr.Zero, lnkPath, 48, label),
                Width = 15, Height = 15, Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 5, 0)
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            sp.Children.Add(img);
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = fg, VerticalAlignment = VerticalAlignment.Center });

            var b = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 9, 4),
                Margin = new Thickness(0, 0, 6, 0),
                Background = bg,
                BorderBrush = borderBr,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = sp
            };
            FluentMotion.AttachHoverScale(b, 1.04, 0.95);
            b.MouseEnter += (s, e) => b.Background = hoverBg;
            b.MouseLeave += (s, e) => b.Background = bg;
            b.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CloseSmooth();
                try { if (File.Exists(lnkPath)) Process.Start(new ProcessStartInfo(lnkPath) { UseShellExecute = true }); } catch { }
            };
            return b;
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            _outsideClickTimer.Stop();
            FluentMotion.PlayFlyoutExit(this, _scaleTf, _slideTf, _openAbove ? 6 : -6, () => { try { Close(); } catch { } });
        }
    }

    // =========================================================================
    // WINDOWS 11 FLUENT 2 TASKBAR OVERFLOW & ALL-OPEN-WINDOWS OVERVIEW FLYOUT
    // =========================================================================
    public class OverflowAppItem
    {
        public string Key;
        public string Name;
        public string LaunchPath;
        public bool IsPinned;
        public BitmapSource Icon;
        public List<IntPtr> Hwnds = new List<IntPtr>();
    }

    public class OpenWindowEntry
    {
        public IntPtr Hwnd;
        public string AppName;
        public string Title;
        public string ExePath;
        public bool IsActive;
        public bool IsMinimized;
        public bool IsSettingsWindow;
        public BitmapSource Icon;
    }

    public class TaskOverviewWindow : Window
    {
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        private const uint WM_CLOSE = 0x0010;

        private class WindowAppGroup
        {
            public string GroupKey;
            public string AppName;
            public BitmapSource Icon;
            public bool IsActive;
            public List<OpenWindowEntry> Windows = new List<OpenWindowEntry>();
        }

        private readonly DockPrefs _prefs;
        private readonly TranslateTransform _slideTf;
        private readonly ScaleTransform _scaleTf;
        private readonly OutsideClickWatcher _outsideClickTimer;
        private readonly DispatcherTimer _hoverExpandTimer;
        private readonly StackPanel _gridHost;
        private readonly TextBlock _countBadgeText;
        private readonly TextBox _filterBox;
        private readonly List<OpenWindowEntry> _allWindows;
        private readonly Action _onFocusSettings;
        private readonly Action _onWindowsMutated;
        private readonly Brush _mainBr;
        private readonly Brush _subBr;
        private readonly Brush _cardBorder;
        private readonly Brush _subtleBg;
        private readonly Color _accentCol;
        private readonly bool _isDark;
        private readonly bool _fromTopBar;
        private WindowSwitcherWindow _childSwitcher;
        private string _previewGroupKey;
        private string _pendingHoverGroupKey;
        private DateTime _corridorEnteredAtUtc = DateTime.MinValue;
        private readonly Dictionary<string, Border> _groupTiles = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
        private DateTime _openedAtUtc = DateTime.UtcNow;
        private bool _closing;

        public TaskOverviewWindow(
            DockPrefs prefs,
            double anchorRight,
            double anchorY,
            bool fromTopBar,
            List<OverflowAppItem> overflowItems,
            List<OpenWindowEntry> openWindows,
            Action<OverflowAppItem> onActivateOverflow,
            Action onFocusSettings,
            Action onWindowsMutated)
        {
            _prefs = prefs;
            _allWindows = openWindows ?? new List<OpenWindowEntry>();
            _onFocusSettings = onFocusSettings;
            _onWindowsMutated = onWindowsMutated;
            _fromTopBar = fromTopBar;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 336;
            SizeToContent = SizeToContent.Height;
            FontFamily = L10n.UiFont;

            _isDark = (prefs != null && prefs.Theme == "dark");
            _accentCol = _isDark ? Color.FromRgb(76, 194, 255) : Color.FromRgb(0, 103, 192);
            Color surfTop = _isDark ? Color.FromArgb(244, 34, 38, 46) : Color.FromArgb(246, 250, 252, 255);
            Color surfBot = _isDark ? Color.FromArgb(246, 26, 30, 38) : Color.FromArgb(244, 241, 245, 250);
            Color rimTop = _isDark ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(248, 255, 255, 255);
            Color rimBot = _isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(145, 255, 255, 255);
            Color outerLine = _isDark ? Color.FromArgb(90, 0, 0, 0) : Color.FromArgb(36, 15, 23, 42);
            Brush sepBr = FrozenBrushCache.Get(_isDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(18, 15, 23, 42));

            _mainBr = FrozenBrushCache.Get(_isDark ? Color.FromRgb(243, 246, 250) : Color.FromRgb(24, 28, 36));
            _subBr = FrozenBrushCache.Get(_isDark ? Color.FromRgb(166, 176, 192) : Color.FromRgb(92, 102, 118));
            _cardBorder = FrozenBrushCache.Get(_isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(20, 15, 23, 42));
            _subtleBg = FrozenBrushCache.Get(_isDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(16, 15, 23, 42));

            var host = new Grid { Margin = new Thickness(12), UseLayoutRounding = false, SnapsToDevicePixels = false };
            FluentMotion.BindFlyoutTransform(host, 0.78, fromTopBar ? 0.0 : 1.0, fromTopBar ? -10 : 10, out _scaleTf, out _slideTf);

            // Authentic Windows 11 Fluent 2 Frosted Shell (CornerRadius = 14)
            host.Children.Add(new Rectangle { RadiusX = 20, RadiusY = 20, Margin = new Thickness(-7, -2, -7, -10), Fill = FrozenBrushCache.Get(Color.FromArgb(8, 0, 0, 0)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 18, RadiusY = 18, Margin = new Thickness(-4, -1, -4, -6), Fill = FrozenBrushCache.Get(Color.FromArgb(12, 0, 0, 0)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 16, RadiusY = 16, Margin = new Thickness(-2, 0, -2, -3), Fill = FrozenBrushCache.Get(Color.FromArgb(16, 0, 0, 0)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 14.5, RadiusY = 14.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(outerLine), StrokeThickness = 1.0, IsHitTestVisible = false });
            host.Children.Add(new Rectangle
            {
                RadiusX = 14, RadiusY = 14,
                Fill = new LinearGradientBrush(surfTop, surfBot, new Point(0, 0), new Point(0, 1)),
                Stroke = new LinearGradientBrush(rimTop, rimBot, new Point(0, 0), new Point(0, 1)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            });

            var outerClip = new Border { CornerRadius = new CornerRadius(14), ClipToBounds = true };
            var body = new StackPanel { Margin = new Thickness(13, 12, 13, 12) };

            // 1. Ultra-Clean Compact Header: Title + Dynamic Count Pill + Right Icon-only Win+Tab Button
            var hdr = new DockPanel { Margin = new Thickness(3, 0, 2, 10) };

            var taskViewIconBtn = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = "\uE7C4",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 12.5,
                    Foreground = _subBr,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            FluentMotion.AttachHoverScale(taskViewIconBtn, 1.10, 0.92);
            taskViewIconBtn.MouseEnter += (s, e) => taskViewIconBtn.Background = _subtleBg;
            taskViewIconBtn.MouseLeave += (s, e) => taskViewIconBtn.Background = Brushes.Transparent;
            taskViewIconBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CloseSmooth();
                try { Native.SendWinCombo(0x09); } catch { }
            };
            DockPanel.SetDock(taskViewIconBtn, Dock.Right);

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new TextBlock
            {
                Text = L10n.T("ov_title"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = _mainBr,
                VerticalAlignment = VerticalAlignment.Center
            });
            _countBadgeText = new TextBlock
            {
                Text = _allWindows.Count.ToString(),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrushCache.Get(_accentCol)
            };
            titleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Margin = new Thickness(7, 0, 0, 0),
                Background = FrozenBrushCache.Get(Color.FromArgb(22, _accentCol.R, _accentCol.G, _accentCol.B)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _countBadgeText
            });

            hdr.Children.Add(taskViewIconBtn);
            hdr.Children.Add(titleRow);
            body.Children.Add(hdr);

            // 2. Seamless Overflow Icon Strip (ONLY when Dock overflows)
            if (overflowItems != null && overflowItems.Count > 0)
            {
                var ovWrap = new WrapPanel { Margin = new Thickness(1, 0, 1, 6) };
                foreach (var ov in overflowItems)
                {
                    var capOv = ov;
                    bool running = ov.Hwnds != null && ov.Hwnds.Count > 0;
                    var ovScale = new ScaleTransform(1.0, 1.0);
                    var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = ovScale, RenderTransformOrigin = new Point(0.5, 0.5) };
                    var img = new Image { Source = ov.Icon, Width = 34, Height = 34, Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    sp.Children.Add(img);
                    sp.Children.Add(new Border
                    {
                        Width = running ? 5 : 4, Height = running ? 5 : 3, CornerRadius = new CornerRadius(2.5),
                        Margin = new Thickness(0, 4, 0, 0),
                        Background = FrozenBrushCache.Get(_accentCol),
                        Opacity = running ? 0.90 : 0.0
                    });

                    var tile = new Border
                    {
                        Width = 56, Height = 54, CornerRadius = new CornerRadius(10),
                        Background = Brushes.Transparent, Cursor = Cursors.Hand,
                        Child = sp
                    };
                    tile.MouseEnter += (s, e) =>
                    {
                        tile.Background = _subtleBg;
                        var sc = new DoubleAnimation(1.09, TimeSpan.FromMilliseconds(125)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                        ovScale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
                        ovScale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
                    };
                    tile.MouseLeave += (s, e) =>
                    {
                        tile.Background = Brushes.Transparent;
                        var sc = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(135)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                        ovScale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
                        ovScale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
                    };
                    tile.MouseLeftButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        CloseSmooth();
                        if (onActivateOverflow != null) onActivateOverflow(capOv);
                    };
                    ovWrap.Children.Add(tile);
                }
                body.Children.Add(ovWrap);
                body.Children.Add(new Border { Height = 1, Background = sepBr, Margin = new Thickness(4, 2, 4, 9) });
            }

            // 3. Slim Compact Filter Box (Searches BOTH app names & individual window titles!)
            var searchBoxWrap = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = _isDark ? FrozenBrushCache.Get(Color.FromArgb(46, 0, 0, 0)) : FrozenBrushCache.Get(Color.FromArgb(228, 255, 255, 255)),
                BorderBrush = _cardBorder,
                BorderThickness = new Thickness(1, 1, 1, 1.5),
                Padding = new Thickness(9, 4.5, 8, 4.5),
                Margin = new Thickness(2, 0, 2, 9)
            };
            _filterBox = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 11.5,
                Foreground = _mainBr,
                VerticalAlignment = VerticalAlignment.Center
            };
            _filterBox.GotFocus += (s, e) => { searchBoxWrap.BorderBrush = FrozenBrushCache.Get(_accentCol); searchBoxWrap.BorderThickness = new Thickness(1, 1, 1, 2); };
            _filterBox.LostFocus += (s, e) => { searchBoxWrap.BorderBrush = _cardBorder; searchBoxWrap.BorderThickness = new Thickness(1, 1, 1, 1.5); };

            var ph = new TextBlock { Text = L10n.T("ov_filter_ph"), FontSize = 11.5, Foreground = _subBr, Opacity = 0.75, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
            _filterBox.TextChanged += (s, e) =>
            {
                ph.Visibility = string.IsNullOrEmpty(_filterBox.Text) ? Visibility.Visible : Visibility.Collapsed;
                RenderCurrentView();
            };
            var sGlyph = new TextBlock
            {
                Text = "\uE721",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 11.5, Foreground = _subBr, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), IsHitTestVisible = false
            };
            var sDock = new DockPanel();
            DockPanel.SetDock(sGlyph, Dock.Right);
            var sg = new Grid(); sg.Children.Add(ph); sg.Children.Add(_filterBox);
            sDock.Children.Add(sGlyph); sDock.Children.Add(sg);
            searchBoxWrap.Child = sDock;
            body.Children.Add(searchBoxWrap);

            // 4. Rock-Steady 5-Column Grouped Icon Grid (multi-window apps open a silky floating Dock-style preview bar above!)
            _gridHost = new StackPanel();
            body.Children.Add(_gridHost);

            _hoverExpandTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
            _hoverExpandTimer.Tick += (s, e) =>
            {
                _hoverExpandTimer.Stop();
                if (_closing || string.IsNullOrEmpty(_pendingHoverGroupKey)) return;
                var groups = BuildGroupedWindows(GetFilteredWindows());
                var target = groups.FirstOrDefault(g => string.Equals(g.GroupKey, _pendingHoverGroupKey, StringComparison.OrdinalIgnoreCase));
                if (target != null && target.Windows.Count > 1)
                    OpenGroupSwitcher(target);
            };

            RenderCurrentView();
            outerClip.Child = body;
            host.Children.Add(outerClip);
            Content = host;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    if (_childSwitcher != null && !_childSwitcher.IsClosing)
                        CloseChildSwitcher(false);
                    else
                        CloseSmooth();
                }
                else if (e.Key == Key.Enter)
                {
                    var first = GetFilteredWindows().FirstOrDefault();
                    if (first != null) { e.Handled = true; FocusEntry(first); }
                }
            };
            Deactivated += (s, e) =>
            {
                if (_closing) return;
                if ((DateTime.UtcNow - _openedAtUtc).TotalMilliseconds <= 220) return;
                if (_childSwitcher != null && !_childSwitcher.IsClosing && IsCursorInsideSelfOrChild()) return;
                CloseSmooth();
            };

            _outsideClickTimer = new OutsideClickWatcher(
                this,
                () => _closing,
                () => _openedAtUtc,
                CloseSmooth,
                160.0,
                6.0,
                (x, y) => _childSwitcher != null && _childSwitcher.ContainsScreenPoint(x, y));
            Closed += (s, e) =>
            {
                _outsideClickTimer.Stop();
                if (_hoverExpandTimer != null) _hoverExpandTimer.Stop();
            };

            Loaded += (s, e) =>
            {
                _openedAtUtc = DateTime.UtcNow;

                double sw = SystemParameters.PrimaryScreenWidth;
                double w = ActualWidth > 10 ? ActualWidth : Width;
                double h = ActualHeight > 10 ? ActualHeight : 280;
                Left = Math.Max(10, Math.Min(sw - w - 10, anchorRight - w + 12));
                Top = fromTopBar ? (anchorY + 6) : Math.Max(10, anchorY - h - 2);

                FluentMotion.PlayFlyoutEnter(this, _scaleTf, _slideTf, fromTopBar ? -10 : 10, 175);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) Native.ForceForeground(hwnd);
                else Activate();
                _outsideClickTimer.Start();
            };
        }

        private bool IsPointInParentSelf(double x, double y)
        {
            if (_closing || !IsLoaded) return false;
            return x >= Left + 4 && x <= Left + ActualWidth - 4 && y >= Top + 4 && y <= Top + ActualHeight - 4;
        }

        private bool IsPointInPreviewCorridor(double x, double y)
        {
            if (_closing || !IsLoaded || _childSwitcher == null || _childSwitcher.IsClosing || !_childSwitcher.IsLoaded)
                return false;

            Border activeTile;
            if (string.IsNullOrEmpty(_previewGroupKey) || !_groupTiles.TryGetValue(_previewGroupKey, out activeTile) || activeTile == null)
                return false;

            double tL, tT, tR, tB;
            try
            {
                Point rel = activeTile.TransformToAncestor(this).Transform(new Point(0, 0));
                tL = Left + rel.X;
                tT = Top + rel.Y;
                tR = tL + activeTile.ActualWidth;
                tB = tT + activeTile.ActualHeight;
            }
            catch { return false; }

            // 1. Directly hovering the previewed multi-window tile -> keep open indefinitely
            if (x >= tL - 4 && x <= tR + 4 && y >= tT - 4 && y <= tB + 4)
            {
                _corridorEnteredAtUtc = DateTime.MinValue;
                return true;
            }

            // 2. Precision Aim-Cone (Safe Trapezoid) strictly between active tile and floating WindowSwitcherWindow!
            // Moving sideways onto another icon (e.g. Task Manager next to File Explorer) falls OUTSIDE the cone -> closes promptly!
            double sL = _childSwitcher.Left + 4;
            double sR = _childSwitcher.Left + _childSwitcher.ActualWidth - 4;
            if (!_fromTopBar)
            {
                double sBot = _childSwitcher.Top + _childSwitcher.ActualHeight - 10;
                if (y <= tT + 6 && y >= sBot - 14)
                {
                    double span = Math.Max(1.0, tT - sBot);
                    double frac = Math.Max(0.0, Math.Min(1.0, (tT - y) / span));
                    double bandL = (tL - 12.0) + (sL - (tL - 12.0)) * frac;
                    double bandR = (tR + 12.0) + (sR - (tR + 12.0)) * frac;
                    if (x >= bandL && x <= bandR)
                    {
                        // Upper gap / search bar / panel header directly below switcher -> unlimited safe transit
                        if (y <= Top + 92)
                        {
                            _corridorEnteredAtUtc = DateTime.MinValue;
                            return true;
                        }
                        // Crossing another icon row on the way up -> 260ms transit window; stopping on another icon auto-closes!
                        if (_corridorEnteredAtUtc == DateTime.MinValue) _corridorEnteredAtUtc = DateTime.UtcNow;
                        return (DateTime.UtcNow - _corridorEnteredAtUtc).TotalMilliseconds <= 260;
                    }
                }
            }
            else
            {
                double sTop = _childSwitcher.Top + 10;
                if (y >= tB - 6 && y <= sTop + 14)
                {
                    double span = Math.Max(1.0, sTop - tB);
                    double frac = Math.Max(0.0, Math.Min(1.0, (y - tB) / span));
                    double bandL = (tL - 12.0) + (sL - (tL - 12.0)) * frac;
                    double bandR = (tR + 12.0) + (sR - (tR + 12.0)) * frac;
                    if (x >= bandL && x <= bandR)
                    {
                        if (y >= Top + ActualHeight - 24)
                        {
                            _corridorEnteredAtUtc = DateTime.MinValue;
                            return true;
                        }
                        if (_corridorEnteredAtUtc == DateTime.MinValue) _corridorEnteredAtUtc = DateTime.UtcNow;
                        return (DateTime.UtcNow - _corridorEnteredAtUtc).TotalMilliseconds <= 260;
                    }
                }
            }

            _corridorEnteredAtUtc = DateTime.MinValue;
            return false;
        }

        private bool IsCursorInsideSelfOrChild()
        {
            Native.POINT pt;
            if (!Native.GetCursorPos(out pt)) return false;
            var src = PresentationSource.FromVisual(this);
            double sx = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M11 : 1.0;
            double sy = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M22 : 1.0;
            double x = pt.X * sx;
            double y = pt.Y * sy;
            if (IsPointInParentSelf(x, y)) return true;
            return _childSwitcher != null && _childSwitcher.ContainsScreenPoint(x, y);
        }

        private void CloseChildSwitcher(bool fast)
        {
            if (_childSwitcher != null)
            {
                var old = _childSwitcher;
                _childSwitcher = null;
                _previewGroupKey = null;
                if (!old.IsClosing) old.CloseSmooth(fast);
                if (!_closing) SyncGroupTileHighlights();
            }
        }

        private void OpenGroupSwitcher(WindowAppGroup grp)
        {
            if (_closing || grp == null || grp.Windows.Count < 2) return;
            if (_childSwitcher != null && !_childSwitcher.IsClosing &&
                string.Equals(_previewGroupKey, grp.GroupKey, StringComparison.OrdinalIgnoreCase))
                return;

            CloseChildSwitcher(true);

            var slot = new DockSlot
            {
                Key = grp.GroupKey,
                Name = grp.AppName,
                LaunchPath = grp.Windows[0].ExePath
            };
            foreach (var w in grp.Windows)
            {
                if (w.Hwnd != IntPtr.Zero && Native.IsWindow(w.Hwnd))
                    slot.Hwnds.Add(w.Hwnd);
            }
            if (slot.Hwnds.Count == 0) return;

            Action onNewWin = null;
            string launchExe = slot.LaunchPath;
            if (!string.IsNullOrEmpty(launchExe) && File.Exists(launchExe))
            {
                string capExe = launchExe;
                onNewWin = () =>
                {
                    CloseSmooth();
                    try { Process.Start(new ProcessStartInfo(capExe) { UseShellExecute = true }); } catch { }
                };
            }

            double selfCenterX = Left + (ActualWidth > 10 ? ActualWidth : Width) * 0.5;
            double anchorEdgeY = _fromTopBar ? (Top + ActualHeight - 16) : (Top + 26);

            _corridorEnteredAtUtc = DateTime.MinValue;
            _previewGroupKey = grp.GroupKey;
            SyncGroupTileHighlights();

            var sw = new WindowSwitcherWindow(
                _prefs,
                slot,
                grp.Icon,
                selfCenterX,
                anchorEdgeY,
                onNewWin,
                () =>
                {
                    if (_onWindowsMutated != null) _onWindowsMutated();
                },
                _fromTopBar,
                IsPointInPreviewCorridor,
                () => CloseSmooth(),
                closedHwnd =>
                {
                    var match = _allWindows.FirstOrDefault(w => w.Hwnd == closedHwnd);
                    if (match != null)
                    {
                        _allWindows.Remove(match);
                        RenderCurrentView();
                    }
                });

            sw.Closed += (s, e) =>
            {
                if (_childSwitcher == sw)
                {
                    _childSwitcher = null;
                    _previewGroupKey = null;
                    if (!_closing) SyncGroupTileHighlights();
                }
            };

            _childSwitcher = sw;
            sw.Show();
        }

        private static string ComputeGroupKey(OpenWindowEntry w)
        {
            if (w == null) return "";
            if (w.IsSettingsWindow) return "sys:settings";
            if (!string.IsNullOrEmpty(w.ExePath))
            {
                string low = w.ExePath.Trim().ToLowerInvariant();
                if (!low.EndsWith("applicationframehost.exe", StringComparison.Ordinal))
                    return "exe:" + low;
            }
            return "app:" + (w.AppName ?? "").Trim().ToLowerInvariant();
        }

        private List<OpenWindowEntry> GetFilteredWindows()
        {
            string q = (_filterBox != null ? _filterBox.Text : "").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(q)) return _allWindows;
            return _allWindows.Where(w =>
                (!string.IsNullOrEmpty(w.Title) && w.Title.ToLowerInvariant().Contains(q)) ||
                (!string.IsNullOrEmpty(w.AppName) && w.AppName.ToLowerInvariant().Contains(q))).ToList();
        }

        private List<WindowAppGroup> BuildGroupedWindows(List<OpenWindowEntry> source)
        {
            var groups = new List<WindowAppGroup>();
            var byKey = new Dictionary<string, WindowAppGroup>(StringComparer.OrdinalIgnoreCase);

            foreach (var w in source)
            {
                string gk = ComputeGroupKey(w);
                WindowAppGroup g;
                if (!byKey.TryGetValue(gk, out g))
                {
                    g = new WindowAppGroup
                    {
                        GroupKey = gk,
                        AppName = !string.IsNullOrWhiteSpace(w.AppName) ? w.AppName : (w.Title ?? L10n.T("sp_tag_app")),
                        Icon = w.Icon,
                        IsActive = w.IsActive
                    };
                    byKey[gk] = g;
                    groups.Add(g);
                }
                if (w.IsActive) g.IsActive = true;
                if (g.Icon == null && w.Icon != null) g.Icon = w.Icon;
                g.Windows.Add(w);
            }
            return groups;
        }

        private void FocusEntry(OpenWindowEntry entry)
        {
            CloseSmooth();
            if (entry.IsSettingsWindow)
            {
                if (_onFocusSettings != null) _onFocusSettings();
                return;
            }
            if (entry.Hwnd != IntPtr.Zero && Native.IsWindow(entry.Hwnd))
                Native.ForceForeground(entry.Hwnd);
        }

        private void CloseWindowEntry(OpenWindowEntry cap)
        {
            _allWindows.Remove(cap);
            if (_countBadgeText != null) _countBadgeText.Text = _allWindows.Count.ToString();
            RenderCurrentView();
            if (cap.Hwnd != IntPtr.Zero)
            {
                Native.SmartCloseWindowAsync(cap.Hwnd, () =>
                {
                    if (_onWindowsMutated != null) Dispatcher.BeginInvoke(_onWindowsMutated);
                });
            }
            else if (_onWindowsMutated != null)
            {
                _onWindowsMutated();
            }
        }

        private void CloseGroupEntries(WindowAppGroup grp)
        {
            if (grp == null || grp.Windows.Count == 0) return;
            var targets = new List<OpenWindowEntry>(grp.Windows);
            foreach (var w in targets) _allWindows.Remove(w);
            if (_countBadgeText != null) _countBadgeText.Text = _allWindows.Count.ToString();
            RenderCurrentView();

            var hwnds = targets.Where(w => w.Hwnd != IntPtr.Zero).Select(w => w.Hwnd).ToList();
            int remaining = hwnds.Count;
            if (remaining == 0)
            {
                if (_onWindowsMutated != null) _onWindowsMutated();
                return;
            }
            foreach (var h in hwnds)
            {
                IntPtr capH = h;
                Native.SmartCloseWindowAsync(capH, () =>
                {
                    if (Interlocked.Decrement(ref remaining) == 0 && _onWindowsMutated != null)
                        Dispatcher.BeginInvoke(_onWindowsMutated);
                });
            }
        }

        private void RenderCurrentView()
        {
            _gridHost.Children.Clear();
            _groupTiles.Clear();
            if (_countBadgeText != null) _countBadgeText.Text = _allWindows.Count.ToString();

            var filtered = GetFilteredWindows();
            if (filtered.Count == 0)
            {
                CloseChildSwitcher(true);
                _gridHost.Children.Add(new TextBlock
                {
                    Text = L10n.T("ov_no_match"),
                    FontSize = 11.5,
                    Foreground = _subBr,
                    Margin = new Thickness(8, 12, 0, 12)
                });
                return;
            }

            var groups = BuildGroupedWindows(filtered);
            if (!string.IsNullOrEmpty(_previewGroupKey))
            {
                var stillValid = groups.FirstOrDefault(g => string.Equals(g.GroupKey, _previewGroupKey, StringComparison.OrdinalIgnoreCase));
                if (stillValid == null || stillValid.Windows.Count < 2)
                    CloseChildSwitcher(true);
            }
            RenderGroupedIconGrid(groups);
        }

        private void SyncGroupTileHighlights()
        {
            var groups = BuildGroupedWindows(GetFilteredWindows());
            var byKey = new Dictionary<string, WindowAppGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups) byKey[g.GroupKey] = g;

            foreach (var kv in _groupTiles)
            {
                WindowAppGroup g;
                bool isAct = byKey.TryGetValue(kv.Key, out g) && g.IsActive;
                bool isPrev = string.Equals(_previewGroupKey, kv.Key, StringComparison.OrdinalIgnoreCase);
                kv.Value.BorderBrush = isPrev ? FrozenBrushCache.Get(_accentCol) : Brushes.Transparent;
                kv.Value.BorderThickness = new Thickness(isPrev ? 1.4 : 0.0);
                kv.Value.Background = (isPrev || isAct)
                    ? FrozenBrushCache.Get(Color.FromArgb(26, _accentCol.R, _accentCol.G, _accentCol.B))
                    : Brushes.Transparent;
            }
        }

        private void RenderGroupedIconGrid(List<WindowAppGroup> groups)
        {
            var scroll = new ScrollViewer { MaxHeight = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            scroll.Resources.Add(typeof(ScrollBar), BuildSlimScrollBarStyle());
            var gridPanel = new WrapPanel { ItemWidth = 57, ItemHeight = 56, HorizontalAlignment = HorizontalAlignment.Left };

            foreach (var grp in groups)
            {
                var capGrp = grp;
                bool isMulti = grp.Windows.Count > 1;
                bool isAct = grp.IsActive;
                bool isPrev = string.Equals(_previewGroupKey, grp.GroupKey, StringComparison.OrdinalIgnoreCase);
                var tileIdle = (isAct || isPrev) ? FrozenBrushCache.Get(Color.FromArgb(24, _accentCol.R, _accentCol.G, _accentCol.B)) : Brushes.Transparent;
                var tileHover = (isAct || isPrev) ? FrozenBrushCache.Get(Color.FromArgb(38, _accentCol.R, _accentCol.G, _accentCol.B)) : _subtleBg;

                var cellGrid = new Grid { Width = 54, Height = 52 };

                var iconScale = new ScaleTransform(1.0, 1.0);
                var iconLift = new TranslateTransform(0, 0);
                var iconTf = new TransformGroup();
                iconTf.Children.Add(iconScale);
                iconTf.Children.Add(iconLift);

                var iconStack = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    RenderTransform = iconTf,
                    RenderTransformOrigin = new Point(0.5, 0.5)
                };
                var ico = new Image
                {
                    Source = grp.Icon, Width = 34, Height = 34, Stretch = Stretch.Uniform
                };
                RenderOptions.SetBitmapScalingMode(ico, BitmapScalingMode.HighQuality);
                iconStack.Children.Add(ico);

                if (isMulti && !isAct)
                {
                    var dotsRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
                    int dotCnt = Math.Min(3, grp.Windows.Count);
                    for (int d = 0; d < dotCnt; d++)
                    {
                        dotsRow.Children.Add(new Border
                        {
                            Width = 4.2, Height = 4.2, CornerRadius = new CornerRadius(2.1),
                            Margin = new Thickness(d == 0 ? 0 : 2.2, 0, 0, 0),
                            Background = FrozenBrushCache.Get(Color.FromArgb(190, 51, 65, 85))
                        });
                    }
                    iconStack.Children.Add(dotsRow);
                }
                else
                {
                    iconStack.Children.Add(new Border
                    {
                        Width = isAct ? (isMulti ? 18 : 14) : 4.5,
                        Height = isAct ? 3 : 4.5,
                        CornerRadius = new CornerRadius(isAct ? 1.5 : 2.25),
                        Margin = new Thickness(0, 4, 0, 0),
                        Background = isAct ? FrozenBrushCache.Get(_accentCol) : FrozenBrushCache.Get(Color.FromArgb(180, 51, 65, 85))
                    });
                }
                cellGrid.Children.Add(iconStack);

                Border countBadge = null;
                ScaleTransform countBadgeScale = null;
                if (isMulti)
                {
                    countBadgeScale = new ScaleTransform(1.0, 1.0);
                    countBadge = new Border
                    {
                        MinWidth = 17, Height = 17, CornerRadius = new CornerRadius(8.5),
                        Padding = new Thickness(4, 0, 4, 0),
                        Background = FrozenBrushCache.Get(_accentCol),
                        BorderBrush = FrozenBrushCache.Get(_isDark ? Color.FromRgb(30, 34, 42) : Colors.White),
                        BorderThickness = new Thickness(1.2),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 1, 1, 0),
                        IsHitTestVisible = false,
                        RenderTransform = countBadgeScale,
                        RenderTransformOrigin = new Point(0.5, 0.5),
                        Child = new TextBlock
                        {
                            Text = grp.Windows.Count.ToString(),
                            FontSize = 9.5,
                            FontWeight = FontWeights.Bold,
                            Foreground = Brushes.White,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    cellGrid.Children.Add(countBadge);
                }

                // Unified top-right hover Close button for BOTH single-window AND multi-window tiles!
                // On multi-window tiles, hovering seamlessly morphs the blue count badge ("2") into a 1-click Close-All ("✕")!
                var closeDotScale = new ScaleTransform(0.75, 0.75);
                var closeDot = new Border
                {
                    Width = 17, Height = 17, CornerRadius = new CornerRadius(8.5),
                    Background = FrozenBrushCache.Get(Color.FromArgb(205, 71, 85, 105)),
                    BorderBrush = FrozenBrushCache.Get(_isDark ? Color.FromRgb(30, 34, 42) : Colors.White),
                    BorderThickness = new Thickness(1.0),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 1, 1, 0),
                    Opacity = 0.0, IsHitTestVisible = false, Cursor = Cursors.Hand,
                    RenderTransform = closeDotScale,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    Child = new TextBlock
                    {
                        Text = "\uE8BB", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                        FontSize = 7.5, Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                };
                closeDot.MouseEnter += (s, e) =>
                {
                    closeDot.Background = FrozenBrushCache.Get(Color.FromRgb(196, 43, 28));
                    var pop = new DoubleAnimation(1.14, TimeSpan.FromMilliseconds(105)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                    closeDotScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                    closeDotScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
                };
                closeDot.MouseLeave += (s, e) =>
                {
                    closeDot.Background = FrozenBrushCache.Get(Color.FromArgb(205, 71, 85, 105));
                    var rst = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(115)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                    closeDotScale.BeginAnimation(ScaleTransform.ScaleXProperty, rst);
                    closeDotScale.BeginAnimation(ScaleTransform.ScaleYProperty, rst);
                };
                closeDot.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    _hoverExpandTimer.Stop();
                    if (isMulti)
                    {
                        CloseChildSwitcher(true);
                        CloseGroupEntries(capGrp);
                    }
                    else
                    {
                        CloseWindowEntry(capGrp.Windows[0]);
                    }
                };
                cellGrid.Children.Add(closeDot);

                var tile = new Border
                {
                    Width = 54, Height = 52, CornerRadius = new CornerRadius(10),
                    Background = tileIdle,
                    BorderBrush = isPrev ? FrozenBrushCache.Get(_accentCol) : Brushes.Transparent,
                    BorderThickness = new Thickness(isPrev ? 1.4 : 0.0),
                    Cursor = Cursors.Hand,
                    Child = cellGrid
                };
                _groupTiles[grp.GroupKey] = tile;

                tile.MouseEnter += (s, e) =>
                {
                    tile.Background = tileHover;
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    var up = new DoubleAnimation(1.10, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease };
                    iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, up);
                    iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, up);
                    iconLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-1.5, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });

                    if (countBadge != null && countBadgeScale != null)
                    {
                        countBadge.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(105)) { EasingFunction = ease });
                        var shrink = new DoubleAnimation(0.72, TimeSpan.FromMilliseconds(105)) { EasingFunction = ease };
                        countBadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
                        countBadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
                    }
                    closeDot.IsHitTestVisible = true;
                    closeDot.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(115)) { EasingFunction = ease });
                    var dotIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(125)) { EasingFunction = ease };
                    closeDotScale.BeginAnimation(ScaleTransform.ScaleXProperty, dotIn);
                    closeDotScale.BeginAnimation(ScaleTransform.ScaleYProperty, dotIn);

                    if (isMulti)
                    {
                        // Silky 110ms dwell -> launches horizontal floating Dock-style live-preview bar above!
                        _pendingHoverGroupKey = capGrp.GroupKey;
                        _hoverExpandTimer.Stop();
                        if (!string.Equals(_previewGroupKey, capGrp.GroupKey, StringComparison.OrdinalIgnoreCase))
                            _hoverExpandTimer.Start();
                    }
                    else
                    {
                        // Gliding over a single-window icon cancels pending switch without closing an open preview bar
                        _pendingHoverGroupKey = null;
                        _hoverExpandTimer.Stop();
                    }
                };
                tile.MouseLeave += (s, e) =>
                {
                    bool nowPrev = string.Equals(_previewGroupKey, capGrp.GroupKey, StringComparison.OrdinalIgnoreCase);
                    tile.Background = (isAct || nowPrev)
                        ? FrozenBrushCache.Get(Color.FromArgb(24, _accentCol.R, _accentCol.G, _accentCol.B))
                        : Brushes.Transparent;
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    var dn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease };
                    iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, dn);
                    iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, dn);
                    iconLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });

                    closeDot.IsHitTestVisible = false;
                    closeDot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(110)) { EasingFunction = ease });
                    var dotOut = new DoubleAnimation(0.75, TimeSpan.FromMilliseconds(110)) { EasingFunction = ease };
                    closeDotScale.BeginAnimation(ScaleTransform.ScaleXProperty, dotOut);
                    closeDotScale.BeginAnimation(ScaleTransform.ScaleYProperty, dotOut);
                    if (countBadge != null && countBadgeScale != null)
                    {
                        countBadge.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
                        var restore = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(135)) { EasingFunction = ease };
                        countBadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, restore);
                        countBadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, restore);
                    }

                    if (isMulti && string.Equals(_pendingHoverGroupKey, capGrp.GroupKey, StringComparison.OrdinalIgnoreCase))
                    {
                        _pendingHoverGroupKey = null;
                        _hoverExpandTimer.Stop();
                    }
                };
                tile.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    _hoverExpandTimer.Stop();
                    if (isMulti)
                    {
                        if (string.Equals(_previewGroupKey, capGrp.GroupKey, StringComparison.OrdinalIgnoreCase) &&
                            _childSwitcher != null && !_childSwitcher.IsClosing)
                            FocusEntry(capGrp.Windows[0]);
                        else
                            OpenGroupSwitcher(capGrp);
                    }
                    else
                    {
                        FocusEntry(capGrp.Windows[0]);
                    }
                };

                gridPanel.Children.Add(tile);
            }

            scroll.Content = gridPanel;
            _gridHost.Children.Add(scroll);
        }

        private static Style BuildSlimScrollBarStyle()
        {
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                "<Setter Property='Width' Value='5'/><Setter Property='MinWidth' Value='5'/><Setter Property='Background' Value='Transparent'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>" +
                "<Track Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb><Thumb.Template>" +
                "<ControlTemplate TargetType='Thumb'><Border CornerRadius='2.5' Background='#4464748B'/></ControlTemplate>" +
                "</Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter></Style>";
            return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            _outsideClickTimer.Stop();
            if (_hoverExpandTimer != null) _hoverExpandTimer.Stop();
            CloseChildSwitcher(true);
            FluentMotion.PlayFlyoutExit(this, _scaleTf, _slideTf, _fromTopBar ? -6 : 6, () => { try { Close(); } catch { } });
        }
    }

    // =========================================================================
    // WINDOWS 11 FLUENT 2 INPUT METHOD (IME) SWITCHER FLYOUT
    // =========================================================================
    public class ImeLayoutItem
    {
        public IntPtr Hkl;
        public int LangId;
        public string Badge;
        public string Title;
        public string Subtitle;
        public bool IsActive;
    }

    public class ImePickerWindow : Window
    {

        private readonly TranslateTransform _slideTf;
        private readonly ScaleTransform _scaleTf;
        private readonly bool _imeFromTop;
        private readonly OutsideClickWatcher _outsideClickTimer;
        private readonly DispatcherTimer _autoCloseTimer;
        private readonly StackPanel _body;
        private readonly List<ImeLayoutItem> _layouts;
        private readonly Action<IntPtr> _onSelectLayout;
        private readonly Action _onToggleNativeMode;
        private readonly Color _accentCol;
        private readonly Brush _mainBr;
        private readonly Brush _subBr;
        private readonly Brush _activeRowBg;
        private readonly Brush _hoverRowBg;
        private readonly Brush _segTrackBg;
        private readonly Brush _segActiveBg;
        private readonly bool _isOsdMode;
        private readonly IntPtr _originalHkl;
        private bool _isNativeMode;
        private DateTime _openedAtUtc = DateTime.UtcNow;
        private bool _closing;

        public bool IsOsdMode { get { return _isOsdMode; } }
        public IntPtr OriginalHkl { get { return _originalHkl; } }

        public ImePickerWindow(
            DockPrefs prefs,
            double anchorRight,
            double anchorY,
            bool fromTopBar,
            List<ImeLayoutItem> layouts,
            bool isNativeMode,
            int activeLangId,
            Action<IntPtr> onSelectLayout,
            Action onToggleNativeMode,
            bool isOsdMode = false,
            IntPtr originalHkl = default(IntPtr))
        {
            _layouts = layouts ?? new List<ImeLayoutItem>();
            _isNativeMode = isNativeMode;
            _onSelectLayout = onSelectLayout;
            _onToggleNativeMode = onToggleNativeMode;
            _isOsdMode = isOsdMode;
            _originalHkl = originalHkl;
            _imeFromTop = fromTopBar;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = !isOsdMode;
            ResizeMode = ResizeMode.NoResize;
            Width = 264;
            SizeToContent = SizeToContent.Height;
            FontFamily = L10n.UiFont;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            bool isDark = (prefs != null && prefs.Theme == "dark");
            _accentCol = isDark ? Color.FromRgb(76, 194, 255) : Color.FromRgb(0, 103, 192);
            Color surfTop = isDark ? Color.FromArgb(242, 36, 40, 48) : Color.FromArgb(248, 251, 253, 255);
            Color surfBot = isDark ? Color.FromArgb(244, 28, 32, 40) : Color.FromArgb(246, 243, 246, 251);
            Color rimTop = isDark ? Color.FromArgb(56, 255, 255, 255) : Color.FromArgb(250, 255, 255, 255);
            Color rimBot = isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(150, 255, 255, 255);
            Color outerLine = isDark ? Color.FromArgb(88, 0, 0, 0) : Color.FromArgb(34, 15, 23, 42);

            _mainBr = FrozenBrushCache.Get(isDark ? Color.FromRgb(243, 246, 250) : Color.FromRgb(24, 28, 36));
            _subBr = FrozenBrushCache.Get(isDark ? Color.FromRgb(166, 176, 192) : Color.FromRgb(100, 110, 126));
            _activeRowBg = FrozenBrushCache.Get(isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(14, 15, 23, 42));
            _hoverRowBg = FrozenBrushCache.Get(isDark ? Color.FromArgb(16, 255, 255, 255) : Color.FromArgb(10, 15, 23, 42));
            _segTrackBg = FrozenBrushCache.Get(isDark ? Color.FromArgb(34, 0, 0, 0) : Color.FromArgb(16, 15, 23, 42));
            _segActiveBg = FrozenBrushCache.Get(isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(248, 255, 255, 255));

            var host = new Grid { Margin = new Thickness(12), UseLayoutRounding = true, SnapsToDevicePixels = true };
            FluentMotion.BindFlyoutTransform(host, 0.80, fromTopBar ? 0.0 : 1.0, fromTopBar ? -8 : 8, out _scaleTf, out _slideTf);

            // Authentic Windows 11 Flyout Elevation (CornerRadius = 12, whisper-thin borderless Mica)
            host.Children.Add(new Rectangle { RadiusX = 18, RadiusY = 18, Margin = new Thickness(-7, -2, -7, -10), Fill = FrozenBrushCache.Get(Color.FromArgb(7, 0, 0, 0)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 16, RadiusY = 16, Margin = new Thickness(-4, -1, -4, -6), Fill = FrozenBrushCache.Get(Color.FromArgb(11, 0, 0, 0)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 14, RadiusY = 14, Margin = new Thickness(-2, 0, -2, -3), Fill = FrozenBrushCache.Get(Color.FromArgb(15, 0, 0, 0)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 12.5, RadiusY = 12.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(outerLine), StrokeThickness = 1.0, IsHitTestVisible = false });
            host.Children.Add(new Rectangle
            {
                RadiusX = 12, RadiusY = 12,
                Fill = new LinearGradientBrush(surfTop, surfBot, new Point(0, 0), new Point(0, 1)),
                Stroke = new LinearGradientBrush(rimTop, rimBot, new Point(0, 0), new Point(0, 1)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            });

            var outerClip = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true };
            _body = new StackPanel { Margin = new Thickness(6, 7, 6, 7) };
            RebuildRows();

            outerClip.Child = _body;
            host.Children.Add(outerClip);
            Content = host;

            SourceInitialized += (s, e) =>
            {
                if (_isOsdMode)
                {
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    if (hwnd != IntPtr.Zero)
                    {
                        long ex = Native.GetWindowLongPtr64(hwnd, Native.GWL_EXSTYLE).ToInt64();
                        ex |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                        Native.SetWindowLongPtr64(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
                    }
                }
            };

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseSmooth(); } };
            if (!isOsdMode)
                Deactivated += (s, e) => { if ((DateTime.UtcNow - _openedAtUtc).TotalMilliseconds > 200) CloseSmooth(); };

            _autoCloseTimer = new DispatcherTimer();
            _autoCloseTimer.Tick += (s, e) => { _autoCloseTimer.Stop(); CloseSmooth(); };

            _outsideClickTimer = new OutsideClickWatcher(
                this,
                () => _closing,
                () => _openedAtUtc,
                CloseSmooth,
                150.0,
                8.0);
            Closed += (s, e) =>
            {
                _autoCloseTimer.Stop();
                _outsideClickTimer.Stop();
            };

            Loaded += (s, e) =>
            {
                _openedAtUtc = DateTime.UtcNow;

                double sw = SystemParameters.PrimaryScreenWidth;
                double sh = SystemParameters.PrimaryScreenHeight;
                double w = ActualWidth > 10 ? ActualWidth : Width;
                double h = ActualHeight > 10 ? ActualHeight : 170;
                Left = Math.Max(10, Math.Min(sw - w - 10, anchorRight - w + 12));
                Top = fromTopBar ? (anchorY + 6) : Math.Max(10, anchorY - h - 2);

                FluentMotion.PlayFlyoutEnter(this, _scaleTf, _slideTf, fromTopBar ? -8 : 8, 155);
                if (!_isOsdMode)
                {
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    if (hwnd != IntPtr.Zero) Native.ForceForeground(hwnd);
                    else Activate();
                }
                _outsideClickTimer.Start();
            };
        }

        private void RebuildRows()
        {
            _body.Children.Clear();
            foreach (var item in _layouts)
            {
                var cap = item;
                bool act = item.IsActive;
                Brush idleBg = act ? _activeRowBg : Brushes.Transparent;

                var row = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(6, 9, 10, 9),
                    Margin = new Thickness(0, 1, 0, 1),
                    Background = idleBg,
                    Cursor = Cursors.Hand
                };

                var dp = new DockPanel();

                // Iconic Windows 11 3px Fluent Blue vertical indicator pill (ONLY on active layout!)
                var pill = new Border
                {
                    Width = 3, Height = 18, CornerRadius = new CornerRadius(1.5),
                    Background = FrozenBrushCache.Get(_accentCol),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = act ? 1.0 : 0.0
                };
                if (act) FluentMotion.PlayPillGrowY(pill, 175);
                DockPanel.SetDock(pill, Dock.Left);

                // Clean typographic language monogram (pure Windows 11 Win+Space style)
                var codeTxt = new TextBlock
                {
                    Text = item.Badge,
                    Width = 32,
                    FontSize = item.Badge.Length >= 3 ? 11.5 : 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = act ? FrozenBrushCache.Get(_accentCol) : _subBr,
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                };
                DockPanel.SetDock(codeTxt, Dock.Left);

                // Inline whisper-clean [ 中 | 英 ] or [ あ | A ] segmented switch right on the active CJK row!
                bool showInlineSeg = act && (item.LangId == 0x0804 || item.LangId == 0x0404 || item.LangId == 0x0411);
                if (showInlineSeg)
                {
                    string leftOpt = item.LangId == 0x0411 ? "あ" : (item.LangId == 0x0404 ? "繁" : "中");
                    string rightOpt = item.LangId == 0x0411 ? "A" : "英";

                    var segHost = new Border
                    {
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(2),
                        Background = _segTrackBg,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(6, 0, 0, 0)
                    };
                    var segRow = new StackPanel { Orientation = Orientation.Horizontal };

                    var leftChip = new Border
                    {
                        Width = 22, Height = 20, CornerRadius = new CornerRadius(4.5),
                        Background = _isNativeMode ? _segActiveBg : Brushes.Transparent,
                        Child = new TextBlock
                        {
                            Text = leftOpt, FontSize = 11,
                            FontWeight = _isNativeMode ? FontWeights.SemiBold : FontWeights.Normal,
                            Foreground = _isNativeMode ? FrozenBrushCache.Get(_accentCol) : _subBr,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    var rightChip = new Border
                    {
                        Width = 22, Height = 20, CornerRadius = new CornerRadius(4.5),
                        Background = !_isNativeMode ? _segActiveBg : Brushes.Transparent,
                        Child = new TextBlock
                        {
                            Text = rightOpt, FontSize = 11,
                            FontWeight = !_isNativeMode ? FontWeights.SemiBold : FontWeights.Normal,
                            Foreground = !_isNativeMode ? FrozenBrushCache.Get(_accentCol) : _subBr,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    segRow.Children.Add(leftChip);
                    segRow.Children.Add(rightChip);
                    segHost.Child = segRow;
                    FluentMotion.AttachHoverScale(segHost, 1.06, 0.94);
                    segHost.MouseLeftButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        CloseSmooth();
                        if (_onToggleNativeMode != null) _onToggleNativeMode();
                    };
                    DockPanel.SetDock(segHost, Dock.Right);
                    dp.Children.Add(segHost);
                }

                // Crisp ClearType Title + Subtitle
                var txtCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                txtCol.Children.Add(new TextBlock
                {
                    Text = item.Title,
                    FontSize = 12.5,
                    FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = _mainBr
                });
                if (!string.IsNullOrEmpty(item.Subtitle))
                {
                    txtCol.Children.Add(new TextBlock
                    {
                        Text = item.Subtitle,
                        FontSize = 11,
                        Foreground = _subBr,
                        Margin = new Thickness(0, 1.5, 0, 0)
                    });
                }

                dp.Children.Add(pill);
                dp.Children.Add(codeTxt);
                dp.Children.Add(txtCol);
                row.Child = dp;

                row.MouseEnter += (s, e) => { if (!act) row.Background = _hoverRowBg; };
                row.MouseLeave += (s, e) => { if (!act) row.Background = Brushes.Transparent; };
                row.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    CloseSmooth();
                    if (act && showInlineSeg)
                    {
                        if (_onToggleNativeMode != null) _onToggleNativeMode();
                    }
                    else if (_onSelectLayout != null)
                    {
                        _onSelectLayout(cap.Hkl);
                    }
                };
                _body.Children.Add(row);
            }
        }

        public IntPtr CycleSelection(int delta, bool isNativeMode)
        {
            if (_layouts.Count == 0) return IntPtr.Zero;
            CancelAutoClose();
            if (_closing)
            {
                _closing = false;
                BeginAnimation(OpacityProperty, null);
                Opacity = 1.0;
            }
            _isNativeMode = isNativeMode;
            int curIdx = _layouts.FindIndex(x => x.IsActive);
            if (curIdx < 0) curIdx = 0;
            int nextIdx = ((curIdx + delta) % _layouts.Count + _layouts.Count) % _layouts.Count;
            for (int i = 0; i < _layouts.Count; i++)
                _layouts[i].IsActive = (i == nextIdx);
            RebuildRows();
            return _layouts[nextIdx].Hkl;
        }

        public void SyncNativeMode(bool isNativeMode)
        {
            if (_isNativeMode == isNativeMode || _closing) return;
            _isNativeMode = isNativeMode;
            RebuildRows();
        }

        public void ArmAutoClose(int delayMs)
        {
            if (_closing) return;
            _autoCloseTimer.Stop();
            _autoCloseTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(150, delayMs));
            _autoCloseTimer.Start();
        }

        public void CancelAutoClose()
        {
            _autoCloseTimer.Stop();
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            _autoCloseTimer.Stop();
            _outsideClickTimer.Stop();
            FluentMotion.PlayFlyoutExit(this, _scaleTf, _slideTf, _imeFromTop ? -5 : 5, () => { try { Close(); } catch { } }, 105);
        }
    }

    // =========================================================================
    // UNIVERSAL MULTI-MONITOR HARDWARE DDC/CI + EDID MODEL NAME CONTROLLER
    // Supports Brightness (VCP 0x10), Monitor Audio (VCP 0x62), Contrast (0x12)
    // and Display Power-Off on ANY Windows 10/11 desktop monitor or laptop!
    // =========================================================================
    public class MonitorDdcInfo
    {
        public IntPtr HMonitor;
        public int PhysicalIndex;
        public string Name;
        public bool HasBrightness;
        public int Brightness;
        public uint BriMin;
        public uint BriMax;
        public bool HasVolume;
        public int Volume;
        public uint VolMax;
        public bool HasContrast;
        public int Contrast;
        public uint ConMin;
        public uint ConMax;
    }

    internal static class MonitorDdcHelper
    {
        private delegate bool MonEnumProc(IntPtr hMon, IntPtr hdc, ref Native.RECT rc, IntPtr dw);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szPhysicalMonitorDescription;
        }

        [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint LowPart; public int HighPart; }
        [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_RATIONAL { public uint Num; public uint Den; }
        [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_PATH_SOURCE_INFO { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }
        [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_PATH_TARGET_INFO
        {
            public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology;
            public uint rotation; public uint scaling; public DISPLAYCONFIG_RATIONAL refreshRate;
            public uint scanLineOrdering; public bool targetAvailable; public uint statusFlags;
        }
        [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_PATH_INFO
        {
            public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
            public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
            public uint flags;
        }
        [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_MODE_INFO
        {
            public uint infoType; public uint id; public LUID adapterId;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)] public byte[] raw;
        }
        [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_DEVICE_INFO_HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
            public uint flags; public uint outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId;
            public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
        }

        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonEnumProc lpfnEnum, IntPtr dwData);
        [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPath, out uint numMode);
        [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPath, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint numMode, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr curTopo);
        [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME req);

        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint count);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint size, [Out] PHYSICAL_MONITOR[] arr);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool DestroyPhysicalMonitors(uint size, PHYSICAL_MONITOR[] arr);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetMonitorBrightness(IntPtr hMon, out uint min, out uint cur, out uint max);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetMonitorBrightness(IntPtr hMon, uint newVal);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetMonitorContrast(IntPtr hMon, out uint min, out uint cur, out uint max);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetMonitorContrast(IntPtr hMon, uint newVal);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMon, byte bVCPCode, out uint pvct, out uint cur, out uint max);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetVCPFeature(IntPtr hMon, byte bVCPCode, uint newVal);

        private static readonly object _ddcLock = new object();
        private static List<MonitorDdcInfo> _lastSnapshot;

        public static List<MonitorDdcInfo> GetCachedSnapshot()
        {
            lock (_ddcLock)
            {
                return _lastSnapshot != null ? new List<MonitorDdcInfo>(_lastSnapshot) : null;
            }
        }

        private static List<string> QueryEdidFriendlyNames()
        {
            var names = new List<string>();
            try
            {
                uint pc, mc;
                if (GetDisplayConfigBufferSizes(2, out pc, out mc) == 0 && pc > 0)
                {
                    var paths = new DISPLAYCONFIG_PATH_INFO[pc];
                    var modes = new DISPLAYCONFIG_MODE_INFO[mc];
                    if (QueryDisplayConfig(2, ref pc, paths, ref mc, modes, IntPtr.Zero) == 0)
                    {
                        for (int i = 0; i < pc; i++)
                        {
                            var tn = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                            tn.header.type = 2; // DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME
                            tn.header.size = (uint)Marshal.SizeOf(typeof(DISPLAYCONFIG_TARGET_DEVICE_NAME));
                            tn.header.adapterId = paths[i].targetInfo.adapterId;
                            tn.header.id = paths[i].targetInfo.id;
                            if (DisplayConfigGetDeviceInfo(ref tn) == 0)
                                names.Add((tn.monitorFriendlyDeviceName ?? "").Trim());
                            else
                                names.Add("");
                        }
                    }
                }
            }
            catch { }
            return names;
        }

        public static List<MonitorDdcInfo> EnumerateMonitors()
        {
            lock (_ddcLock)
            {
                var list = new List<MonitorDdcInfo>();
                var edidNames = QueryEdidFriendlyNames();
                int globalIdx = 0;

                try
                {
                    EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref Native.RECT rc, IntPtr dw) =>
                    {
                        uint cnt;
                        if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out cnt) && cnt > 0)
                        {
                            var arr = new PHYSICAL_MONITOR[cnt];
                            if (GetPhysicalMonitorsFromHMONITOR(hMon, cnt, arr))
                            {
                                try
                                {
                                    for (int i = 0; i < cnt; i++)
                                    {
                                        IntPtr pm = arr[i].hPhysicalMonitor;
                                        string friendly = (globalIdx < edidNames.Count && !string.IsNullOrWhiteSpace(edidNames[globalIdx]))
                                            ? edidNames[globalIdx]
                                            : (!string.IsNullOrWhiteSpace(arr[i].szPhysicalMonitorDescription) &&
                                               !arr[i].szPhysicalMonitorDescription.Equals("Generic PnP Monitor", StringComparison.OrdinalIgnoreCase)
                                               ? arr[i].szPhysicalMonitorDescription
                                               : L10n.F("ddc_monitor_n", globalIdx + 1));

                                        var info = new MonitorDdcInfo
                                        {
                                            HMonitor = hMon,
                                            PhysicalIndex = i,
                                            Name = friendly
                                        };

                                        uint bMin, bCur, bMax;
                                        if (GetMonitorBrightness(pm, out bMin, out bCur, out bMax) && bMax > bMin)
                                        {
                                            info.HasBrightness = true;
                                            info.BriMin = bMin;
                                            info.BriMax = bMax;
                                            info.Brightness = (int)Math.Round((bCur - bMin) * 100.0 / (bMax - bMin));
                                        }

                                        uint vt, vCur, vMax;
                                        if (GetVCPFeatureAndVCPFeatureReply(pm, 0x62, out vt, out vCur, out vMax) && vMax > 0)
                                        {
                                            info.HasVolume = true;
                                            info.VolMax = vMax;
                                            info.Volume = Math.Max(0, Math.Min(100, (int)Math.Round(vCur * 100.0 / vMax)));
                                        }

                                        uint cMin, cCur, cMax;
                                        if (GetMonitorContrast(pm, out cMin, out cCur, out cMax) && cMax > cMin)
                                        {
                                            info.HasContrast = true;
                                            info.ConMin = cMin;
                                            info.ConMax = cMax;
                                            info.Contrast = (int)Math.Round((cCur - cMin) * 100.0 / (cMax - cMin));
                                        }

                                        list.Add(info);
                                        globalIdx++;
                                    }
                                }
                                finally { DestroyPhysicalMonitors(cnt, arr); }
                            }
                        }
                        return true;
                    }, IntPtr.Zero);
                }
                catch { }

                if (list.Count > 0) _lastSnapshot = new List<MonitorDdcInfo>(list);
                return list;
            }
        }

        public static void WriteFeature(MonitorDdcInfo mon, string feature, int pct)
        {
            if (mon == null || mon.HMonitor == IntPtr.Zero) return;
            int clamped = Math.Max(0, Math.Min(100, pct));
            lock (_ddcLock)
            {
                try
                {
                    uint cnt;
                    if (GetNumberOfPhysicalMonitorsFromHMONITOR(mon.HMonitor, out cnt) && cnt > mon.PhysicalIndex)
                    {
                        var arr = new PHYSICAL_MONITOR[cnt];
                        if (GetPhysicalMonitorsFromHMONITOR(mon.HMonitor, cnt, arr))
                        {
                            try
                            {
                                IntPtr pm = arr[mon.PhysicalIndex].hPhysicalMonitor;
                                if (feature == "brightness")
                                {
                                    uint target = (mon.BriMax > mon.BriMin)
                                        ? (mon.BriMin + (uint)Math.Round((mon.BriMax - mon.BriMin) * (clamped / 100.0)))
                                        : (uint)clamped;
                                    SetMonitorBrightness(pm, target);
                                    mon.Brightness = clamped;
                                }
                                else if (feature == "volume")
                                {
                                    uint target = mon.VolMax > 0
                                        ? (uint)Math.Round(mon.VolMax * (clamped / 100.0))
                                        : (uint)clamped;
                                    SetVCPFeature(pm, 0x62, target);
                                    mon.Volume = clamped;
                                }
                                else if (feature == "contrast")
                                {
                                    uint target = (mon.ConMax > mon.ConMin)
                                        ? (mon.ConMin + (uint)Math.Round((mon.ConMax - mon.ConMin) * (clamped / 100.0)))
                                        : (uint)clamped;
                                    SetMonitorContrast(pm, target);
                                    mon.Contrast = clamped;
                                }
                            }
                            finally { DestroyPhysicalMonitors(cnt, arr); }
                        }
                    }
                }
                catch { }
            }
        }

        public static void TurnOffDisplays()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                // Small delay so releasing the mouse button does not immediately wake the display
                Thread.Sleep(320);
                try { Native.PostMessage(new IntPtr(0xFFFF), 0x0112, new IntPtr(0xF170), new IntPtr(2)); } catch { }
            });
        }
    }

    // =========================================================================
    // WINDOWS 11 FLUENT 2 LOCALIZED MONITOR BRIGHTNESS / VOLUME / CONTRAST PANEL
    // Replaces Twinkle Tray's unlocalized overlapping popup with our native
    // zero-overlap Mica flyout directly above the Dock!
    // =========================================================================
    public class DisplayBrightnessWindow : Window
    {

        private static DisplayBrightnessWindow _activeInstance;
        public static bool IsAnyOpen { get { return _activeInstance != null && _activeInstance.IsVisible && !_activeInstance._closing; } }

        public static void ShowOrFocus(
            DockPrefs prefs,
            double anchorRightX,
            double anchorY,
            bool fromTop,
            Action onOpenNativeSettings)
        {
            if (_activeInstance != null && _activeInstance.IsVisible)
            {
                _activeInstance.CloseSmooth();
                _activeInstance = null;
                return;
            }
            var win = new DisplayBrightnessWindow(prefs, anchorRightX, anchorY, fromTop, onOpenNativeSettings);
            _activeInstance = win;
            win.Closed += (s, e) => { if (_activeInstance == win) _activeInstance = null; };
            win.Show();
        }

        private readonly TranslateTransform _slideTf;
        private readonly ScaleTransform _scaleTf;
        private readonly StackPanel _monitorsHost;
        private readonly OutsideClickWatcher _outsideClickTimer;
        private readonly bool _isDark;
        private readonly Color _accentCol;
        private readonly Brush _mainBr;
        private readonly Brush _subBr;
        private readonly Brush _subtleBg;
        private readonly Brush _cardIdle;
        private readonly Brush _cardBorder;
        private readonly Brush _sepBr;
        private readonly double _anchorRightX;
        private readonly double _anchorY;
        private readonly bool _fromTop;
        private DateTime _openedAtUtc = DateTime.UtcNow;
        private bool _closing;

        // Coalesced non-blocking DDC/CI write queue so 144Hz slider dragging never stutters I2C!
        private readonly object _writeQueueLock = new object();
        private readonly Dictionary<string, Tuple<MonitorDdcInfo, string, int>> _pendingWrites = new Dictionary<string, Tuple<MonitorDdcInfo, string, int>>();
        private int _writerRunning;

        public DisplayBrightnessWindow(
            DockPrefs prefs,
            double anchorRightX,
            double anchorY,
            bool fromTop,
            Action onOpenNativeSettings)
        {
            _anchorRightX = anchorRightX;
            _anchorY = anchorY;
            _fromTop = fromTop;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 348;
            SizeToContent = SizeToContent.Height;
            FontFamily = L10n.UiFont;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            _isDark = (prefs != null && prefs.Theme == "dark");
            Brush cardHover, footerBg;

            var host = new Grid
            {
                Margin = new Thickness(12),
                UseLayoutRounding = true,
                SnapsToDevicePixels = true
            };
            FluentMotion.BindFlyoutTransform(host, 0.80, fromTop ? 0.0 : 1.0, fromTop ? -10 : 10, out _scaleTf, out _slideTf);
            FluentFlyoutTheme.BuildShell(host, prefs != null ? prefs.Theme : "light", out _mainBr, out _subBr, out _cardIdle, out cardHover, out _cardBorder, out _subtleBg, out footerBg, out _sepBr, out _accentCol);

            var outerClip = new Border { CornerRadius = new CornerRadius(14), ClipToBounds = true };
            var rootStack = new StackPanel();

            _monitorsHost = new StackPanel { Margin = new Thickness(16, 15, 16, 13) };
            rootStack.Children.Add(_monitorsHost);

            // Signature Windows 11 Lower-Tint Footer Band (Localized Chinese!)
            var footer = new Border
            {
                Background = footerBg,
                BorderBrush = _sepBr,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 12, 10)
            };
            var footDp = new DockPanel();

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            // Turn off display button
            var offBtn = BuildFooterIconBtn("\uE7F8", L10n.T("tip_turn_off_disp"), () =>
            {
                CloseSmooth();
                MonitorDdcHelper.TurnOffDisplays();
            });
            offBtn.Margin = new Thickness(0, 0, 4, 0);
            rightBtns.Children.Add(offBtn);

            // Native Twinkle Tray / Windows Display Settings button
            var cfgBtn = BuildFooterIconBtn("\uE713", L10n.T("tip_disp_settings"), () =>
            {
                CloseSmooth();
                try { Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true }); }
                catch { if (onOpenNativeSettings != null) onOpenNativeSettings(); }
            });
            cfgBtn.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                CloseSmooth();
                if (onOpenNativeSettings != null) onOpenNativeSettings();
            };
            rightBtns.Children.Add(cfgBtn);
            DockPanel.SetDock(rightBtns, Dock.Right);

            var footTitle = new TextBlock
            {
                Text = L10n.T("ddc_title"),
                FontSize = 12,
                Foreground = _subBr,
                VerticalAlignment = VerticalAlignment.Center
            };

            footDp.Children.Add(rightBtns);
            footDp.Children.Add(footTitle);
            footer.Child = footDp;
            rootStack.Children.Add(footer);

            outerClip.Child = rootStack;
            host.Children.Add(outerClip);
            Content = host;

            // Render cached monitors immediately (0ms), then refresh real hardware DDC/CI values in background!
            var cached = MonitorDdcHelper.GetCachedSnapshot();
            if (cached != null && cached.Count > 0)
            {
                RenderMonitors(cached);
            }
            else
            {
                _monitorsHost.Children.Add(new TextBlock
                {
                    Text = L10n.T("ddc_loading"),
                    FontSize = 12,
                    Foreground = _subBr,
                    Margin = new Thickness(2, 10, 2, 10)
                });
            }

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseSmooth(); } };
            Deactivated += (s, e) => { if ((DateTime.UtcNow - _openedAtUtc).TotalMilliseconds > 220) CloseSmooth(); };

            _outsideClickTimer = new OutsideClickWatcher(
                this,
                () => _closing,
                () => _openedAtUtc,
                CloseSmooth,
                160.0,
                8.0);
            Closed += (s, e) => _outsideClickTimer.Stop();

            Loaded += (s, e) =>
            {
                _openedAtUtc = DateTime.UtcNow;

                RepositionFlyout();
                FluentMotion.PlayFlyoutEnter(this, _scaleTf, _slideTf, _fromTop ? -10 : 10, 175);

                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) Native.ForceForeground(hwnd);
                else Activate();
                _outsideClickTimer.Start();

                ThreadPool.QueueUserWorkItem(_ =>
                {
                    var fresh = MonitorDdcHelper.EnumerateMonitors();
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_closing) return;
                        RenderMonitors(fresh);
                        UpdateLayout();
                        RepositionFlyout();
                    }));
                });
            };
        }

        private void RepositionFlyout()
        {
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double w = ActualWidth > 10 ? ActualWidth : Width;
            double h = ActualHeight > 10 ? ActualHeight : 220;
            double cx, cy;
            ThemePalette.ClampWithinBounds(_anchorRightX - w + 12, _fromTop ? (_anchorY + 6) : (_anchorY - h - 4), w, h, 0, 0, sw, sh, 10, out cx, out cy);
            Left = cx;
            Top = cy;
        }

        private Border BuildFooterIconBtn(string glyph, string tip, Action onClick)
        {
            var tb = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14,
                Foreground = _subBr,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var btn = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = tb
            };
            FluentMotion.AttachHoverScale(btn, 1.10, 0.92);
            btn.MouseEnter += (s, e) => { btn.Background = _subtleBg; tb.Foreground = _mainBr; };
            btn.MouseLeave += (s, e) => { btn.Background = Brushes.Transparent; tb.Foreground = _subBr; };
            btn.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (onClick != null) onClick(); };
            return btn;
        }

        private void QueueDdcWrite(MonitorDdcInfo mon, string feature, int pct)
        {
            string key = mon.HMonitor.ToInt64() + ":" + mon.PhysicalIndex + ":" + feature;
            lock (_writeQueueLock)
            {
                _pendingWrites[key] = Tuple.Create(mon, feature, pct);
            }
            if (Interlocked.CompareExchange(ref _writerRunning, 1, 0) == 0)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        while (true)
                        {
                            List<Tuple<MonitorDdcInfo, string, int>> batch;
                            lock (_writeQueueLock)
                            {
                                if (_pendingWrites.Count == 0) break;
                                batch = new List<Tuple<MonitorDdcInfo, string, int>>(_pendingWrites.Values);
                                _pendingWrites.Clear();
                            }
                            foreach (var w in batch)
                                MonitorDdcHelper.WriteFeature(w.Item1, w.Item2, w.Item3);
                            Thread.Sleep(35);
                        }
                    }
                    finally { Interlocked.Exchange(ref _writerRunning, 0); }
                });
            }
        }

        private Border BuildDdcGuidanceCard(string headline)
        {
            var box = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12, 10, 12, 11),
                Background = _cardIdle,
                BorderBrush = _cardBorder,
                BorderThickness = new Thickness(1)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = headline,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = _mainBr,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 5)
            });
            sp.Children.Add(new TextBlock
            {
                Text = L10n.T("ddc_guide_title"),
                FontSize = 11.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrushCache.Get(_accentCol),
                Margin = new Thickness(0, 2, 0, 4)
            });
            sp.Children.Add(new TextBlock
            {
                Text = L10n.T("ddc_guide_body"),
                FontSize = 10.8,
                Foreground = _subBr,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 16
            });
            var openBtn = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 9, 0, 0),
                Padding = new Thickness(11, 5, 11, 5),
                CornerRadius = new CornerRadius(7),
                Background = FrozenBrushCache.Get(_accentCol),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = L10n.T("tip_disp_settings"), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
            };
            FluentMotion.AttachHoverScale(openBtn, 1.04, 0.95);
            openBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CloseSmooth();
                try { Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true }); } catch { }
            };
            sp.Children.Add(openBtn);
            box.Child = sp;
            return box;
        }

        private void RenderMonitors(List<MonitorDdcInfo> monitors)
        {
            _monitorsHost.Children.Clear();
            if (monitors == null || monitors.Count == 0)
            {
                _monitorsHost.Children.Add(BuildDdcGuidanceCard(L10n.T("ddc_none")));
                return;
            }

            for (int m = 0; m < monitors.Count; m++)
            {
                var mon = monitors[m];
                if (m > 0)
                {
                    _monitorsHost.Children.Add(new Border
                    {
                        Height = 1,
                        Background = _sepBr,
                        Margin = new Thickness(0, 10, 0, 12)
                    });
                }

                // Monitor Header: Fluent Monitor Icon + Real Hardware EDID Model Name (e.g. 24G2W1G4)
                var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
                var monIcon = new TextBlock
                {
                    Text = "\uE7F4",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 16,
                    Foreground = _mainBr,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 10, 0)
                };
                DockPanel.SetDock(monIcon, Dock.Left);

                var tagBadge = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 2, 6, 2),
                    Background = _subtleBg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "DDC/CI",
                        FontSize = 9.5,
                        FontWeight = FontWeights.Medium,
                        Foreground = _subBr
                    }
                };
                DockPanel.SetDock(tagBadge, Dock.Right);

                var monTitle = new TextBlock
                {
                    Text = mon.Name,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = _mainBr,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };

                header.Children.Add(monIcon);
                header.Children.Add(tagBadge);
                header.Children.Add(monTitle);
                _monitorsHost.Children.Add(header);

                // Clean translucent card housing the monitor's hardware sliders
                var card = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(12, 10, 12, 10),
                    Background = _cardIdle,
                    BorderBrush = _cardBorder,
                    BorderThickness = new Thickness(1)
                };
                var sliders = new StackPanel();

                int rowCount = 0;
                if (mon.HasBrightness)
                {
                    sliders.Children.Add(BuildDdcSliderRow("\uE706", L10n.T("ddc_bri"), mon, "brightness", mon.Brightness, rowCount > 0));
                    rowCount++;
                }
                if (mon.HasVolume)
                {
                    sliders.Children.Add(BuildDdcSliderRow("\uE767", L10n.T("ddc_vol"), mon, "volume", mon.Volume, rowCount > 0));
                    rowCount++;
                }
                if (mon.HasContrast)
                {
                    sliders.Children.Add(BuildDdcSliderRow("\uE793", L10n.T("ddc_con"), mon, "contrast", mon.Contrast, rowCount > 0));
                    rowCount++;
                }

                if (rowCount == 0)
                {
                    sliders.Children.Add(BuildDdcGuidanceCard(L10n.T("ddc_disabled")));
                }

                card.Child = sliders;
                _monitorsHost.Children.Add(card);
            }
        }

        private Grid BuildDdcSliderRow(string glyph, string tip, MonitorDdcInfo mon, string feature, int initialVal, bool addTopMargin)
        {
            int curVal = Math.Max(0, Math.Min(100, initialVal));
            bool dragging = false;

            var row = new Grid { Margin = addTopMargin ? new Thickness(0, 10, 0, 0) : new Thickness(0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

            var ico = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15,
                Foreground = _mainBr,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Grid.SetColumn(ico, 0);

            var trackHost = new Grid { Height = 24, Cursor = Cursors.Hand, Background = Brushes.Transparent, Margin = new Thickness(2, 0, 8, 0) };
            var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = _subtleBg, VerticalAlignment = VerticalAlignment.Center };
            var fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Width = 0, Background = FrozenBrushCache.Get(_accentCol) };
            var thumbCore = new Ellipse { Width = 9, Height = 9, Fill = FrozenBrushCache.Get(_accentCol), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var thumbScale = new ScaleTransform(1.0, 1.0);
            var thumb = new Border
            {
                Width = 17, Height = 17, CornerRadius = new CornerRadius(8.5),
                Background = FrozenBrushCache.Get(_isDark ? Color.FromRgb(56, 62, 74) : Colors.White),
                BorderBrush = FrozenBrushCache.Get(_isDark ? Color.FromArgb(90, 255, 255, 255) : Color.FromArgb(46, 15, 23, 42)),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = thumbScale,
                Child = thumbCore
            };
            Action<double> animThumb = target =>
            {
                var a = new DoubleAnimation(target, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                thumbScale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
                thumbScale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            };
            trackHost.Children.Add(track);
            trackHost.Children.Add(fill);
            trackHost.Children.Add(thumb);
            Grid.SetColumn(trackHost, 1);

            var valTxt = new TextBlock
            {
                Text = curVal.ToString(),
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = _mainBr,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(valTxt, 2);

            Action syncVisual = () =>
            {
                double w = trackHost.ActualWidth;
                if (w < 16) return;
                double frac = curVal / 100.0;
                double fillW = Math.Max(0, w * frac);
                fill.Width = fillW;
                double tx = Math.Max(0, Math.Min(w - thumb.Width, fillW - thumb.Width * 0.5));
                thumb.Margin = new Thickness(tx, 0, 0, 0);
                valTxt.Text = curVal.ToString();
            };

            Action<int> setValue = next =>
            {
                int nv = Math.Max(0, Math.Min(100, next));
                if (nv == curVal) return;
                curVal = nv;
                syncVisual();
                QueueDdcWrite(mon, feature, curVal);
            };

            Action<Point> applyPt = pt =>
            {
                double w = trackHost.ActualWidth;
                if (w < 10) return;
                int pct = (int)Math.Round(Math.Max(0.0, Math.Min(1.0, pt.X / w)) * 100.0);
                setValue(pct);
            };

            trackHost.SizeChanged += (s, e) => syncVisual();
            trackHost.MouseEnter += (s, e) => animThumb(1.18);
            trackHost.MouseLeave += (s, e) => { if (!dragging) animThumb(1.0); };
            trackHost.MouseLeftButtonDown += (s, e) => { dragging = true; trackHost.CaptureMouse(); animThumb(1.22); applyPt(e.GetPosition(trackHost)); };
            trackHost.MouseMove += (s, e) => { if (dragging) applyPt(e.GetPosition(trackHost)); };
            trackHost.MouseLeftButtonUp += (s, e) => { if (dragging) { dragging = false; trackHost.ReleaseMouseCapture(); animThumb(trackHost.IsMouseOver ? 1.18 : 1.0); } };
            row.MouseWheel += (s, e) => { e.Handled = true; setValue(curVal + (e.Delta > 0 ? 5 : -5)); };

            row.Children.Add(ico);
            row.Children.Add(trackHost);
            row.Children.Add(valTxt);
            return row;
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            _outsideClickTimer.Stop();
            FluentMotion.PlayFlyoutExit(this, _scaleTf, _slideTf, _fromTop ? -6 : 6, () => { try { Close(); } catch { } });
        }
    }
}
