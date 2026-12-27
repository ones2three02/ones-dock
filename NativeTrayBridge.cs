using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace LucDockApp
{
    public class RealTrayItem
    {
        public string RawName;
        public string MatchKey;
        public string DisplayName;
        public string ExePath;
        public bool IsOverflow;
        public int Index;
        public string BadgeGlyph;
        public Color BadgeColorA;
        public Color BadgeColorB;

        // Windows 10 classic ToolbarWindow32 metadata (populated only on Win10)
        public IntPtr Win10OwnerHwnd;
        public uint Win10OwnerPid;
        public uint Win10Uid;
        public uint Win10CallbackMsg;
        public uint Win10Version;
        public IntPtr Win10ToolbarHwnd;
        public int Win10ButtonIndex;
    }

    // =========================================================================
    // ZERO-TASKBAR-FLASH WINDOWS 11 NATIVE SYSTEM TRAY BRIDGE (UIA + 0x0 RGN)
    // Enumerates the EXACT real Windows 11 system tray icons and dispatches
    // genuine native Left-Click (Invoke) & Right-Click (real app context menu!)
    // WITHOUT EVER showing Shell_TrayWnd or the ugly Explorer overflow popup!
    // =========================================================================
    internal static class NativeTrayBridge
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int dwProcessId);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref Native.POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool IsWow64Process(IntPtr hProcess, out bool wow64Process);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int X, int Y);


        [DllImport("user32.dll")]
        private static extern bool GetCursorInfo(ref CURSORINFO pci);

        [DllImport("user32.dll")]
        private static extern bool GetClipCursor(out Native.RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool ClipCursor(IntPtr lpRect);

        [DllImport("user32.dll")]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Native.POINT pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [StructLayout(LayoutKind.Sequential)]
        private struct CURSORINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hCursor;
            public Native.POINT ptScreenPos;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public Native.RECT rcMonitor;
            public Native.RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
        private const uint WM_SETCURSOR = 0x0020;
        private const int HTCLIENT = 1;

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out Native.RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);


        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(
            [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
            uint dwFlags,
            IntPtr hToken,
            out IntPtr ppszPath);

        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const byte VK_LWIN = 0x5B;
        private const byte VK_B = 0x42;
        private const byte VK_APPS = 0x5D;

        private const uint PROCESS_VM_OPERATION = 0x0008;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint PROCESS_VM_WRITE = 0x0020;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const int SW_SHOWNOACTIVATE = 4;
        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READWRITE = 0x04;
        private const uint TB_BUTTONCOUNT = 0x0418;
        private const uint TB_GETBUTTON = 0x0417;
        private const uint TB_GETITEMRECT = 0x041D;
        private const byte TBSTATE_HIDDEN = 0x08;
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_RBUTTONDOWN = 0x0204;
        private const uint WM_RBUTTONUP = 0x0205;
        private const uint WM_CONTEXTMENU = 0x007B;
        private const uint NIN_SELECT = 0x0400;

        private static readonly object _bridgeLock = new object();
        private static volatile bool _isBusy;
        private static int _actionGen;
        private static int _cachedSessionId = -1;
        private static List<RealTrayItem> _cachedItems = new List<RealTrayItem>();
        private static DateTime _cacheUpdatedUtc = DateTime.MinValue;

        private static int GetCurrentSessionIdCached()
        {
            int s = _cachedSessionId;
            if (s >= 0) return s;
            try
            {
                using (var cur = Process.GetCurrentProcess())
                {
                    s = cur.SessionId;
                    _cachedSessionId = s;
                    return s;
                }
            }
            catch { return 0; }
        }

        private static void ApplyZeroRegion(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return;
            IntPtr rgn = IntPtr.Zero;
            try
            {
                rgn = CreateRectRgn(0, 0, 0, 0);
                if (rgn != IntPtr.Zero && SetWindowRgn(hWnd, rgn, true) == 0)
                {
                    DeleteObject(rgn);
                }
            }
            catch
            {
                if (rgn != IntPtr.Zero)
                {
                    try { DeleteObject(rgn); } catch { }
                }
            }
        }

        private static IntPtr MakeLParam(int low, int high)
        {
            return new IntPtr((low & 0xFFFF) | ((high & 0xFFFF) << 16));
        }

        private static void ClampToActiveMonitorBounds(int clickX, int clickY, out int safeX, out int safeY, out int monL, out int monT, out int monR, out int monB)
        {
            monL = 0;
            monT = 0;
            monR = GetSystemMetrics(0);
            monB = GetSystemMetrics(1);
            if (monR <= 0) monR = (int)SystemParameters.PrimaryScreenWidth;
            if (monB <= 0) monB = (int)SystemParameters.PrimaryScreenHeight;

            try
            {
                var pt = new Native.POINT { X = clickX, Y = clickY };
                IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
                if (hMon != IntPtr.Zero)
                {
                    var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                    if (GetMonitorInfo(hMon, ref mi) && (mi.rcMonitor.right - mi.rcMonitor.left) > 100 && (mi.rcMonitor.bottom - mi.rcMonitor.top) > 100)
                    {
                        monL = mi.rcMonitor.left;
                        monT = mi.rcMonitor.top;
                        monR = mi.rcMonitor.right;
                        monB = mi.rcMonitor.bottom;
                    }
                }
            }
            catch { }

            safeX = Math.Max(monL + 24, Math.Min(monR - 24, clickX));
            safeY = Math.Max(monT + 24, Math.Min(monB - 40, clickY));
        }

        // Neutralizes Windows "Hide pointer while typing" (SPI_GETMOUSEVANISH) triggered by keybd_event
        // and forces Flutter/WebView2/Qt windows (e.g. FlClash) to restore cursor visibility immediately!
        public static void EnsureCursorVisible()
        {
            try
            {
                // 1. Release any degenerate stuck cursor clip (< 8x8)
                Native.RECT clip;
                if (GetClipCursor(out clip))
                {
                    int cw = clip.right - clip.left;
                    int ch = clip.bottom - clip.top;
                    if (cw > 0 && ch > 0 && (cw <= 8 || ch <= 8))
                        ClipCursor(IntPtr.Zero);
                }

                // 2. Wake vanished mouse cursor via zero-net-displacement relative SendInput(MOUSEEVENTF_MOVE)
                //    (SetCursorPos alone does NOT cancel SPI_GETMOUSEVANISH; relative MOUSEEVENTF_MOVE does!)
                var ci = new CURSORINFO { cbSize = Marshal.SizeOf(typeof(CURSORINFO)) };
                bool needWake = !GetCursorInfo(ref ci) || (ci.flags & 1) == 0 || ci.hCursor == IntPtr.Zero;
                var inputs = new INPUT[2];
                inputs[0].type = INPUT_MOUSE;
                inputs[0].u.mi.dx = 1;
                inputs[0].u.mi.dy = 0;
                inputs[0].u.mi.dwFlags = MOUSEEVENTF_MOVE;
                inputs[1].type = INPUT_MOUSE;
                inputs[1].u.mi.dx = -1;
                inputs[1].u.mi.dy = 0;
                inputs[1].u.mi.dwFlags = MOUSEEVENTF_MOVE;
                SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));

                // 3. Prompt foreground window (especially Flutter/FlClash/Electron) to repaint its cursor
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero && IsWindow(fg))
                    PostMessage(fg, WM_SETCURSOR, fg, MakeLParam(HTCLIENT, (int)WM_MOUSEMOVE));
                if (needWake && fg != IntPtr.Zero && IsWindow(fg))
                {
                    Native.POINT curPt;
                    if (Native.GetCursorPos(out curPt))
                        SetCursorPos(curPt.X, curPt.Y);
                }
            }
            catch { }
        }

        private static void ScheduleCursorRecovery()
        {
            EnsureCursorVisible();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    Thread.Sleep(160);
                    EnsureCursorVisible();
                    Thread.Sleep(280);
                    EnsureCursorVisible();
                }
                catch { }
            });
        }

        private static bool IsWin10ClassicTray()
        {
            return FindWindow("NotifyIconOverflowWindow", null) != IntPtr.Zero;
        }

        public static bool IsBusy { get { return _isBusy; } }

        public static void RestoreAllRegions()
        {
            try
            {
                foreach (var h in FindAllOverflowWindows())
                    SetWindowRgn(h, IntPtr.Zero, true);
                IntPtr win10Ov = FindWindow("NotifyIconOverflowWindow", null);
                if (win10Ov != IntPtr.Zero) SetWindowRgn(win10Ov, IntPtr.Zero, true);
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero) SetWindowRgn(tray, IntPtr.Zero, true);
            }
            catch { }
        }

        public static void WarmupInBackground()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    Thread.Sleep(1600);
                    QueryRealTrayIcons();
                }
                catch { }
            });
        }

        public static List<RealTrayItem> GetCachedIfFresh(double maxAgeSeconds)
        {
            lock (_bridgeLock)
            {
                if (_cachedItems.Count > 0 && (DateTime.UtcNow - _cacheUpdatedUtc).TotalSeconds <= maxAgeSeconds)
                    return new List<RealTrayItem>(_cachedItems);
                return null;
            }
        }

        // Silent zero-flicker tray snapshot for real-time unread message badge detection!
        // Win10: reads ToolbarWindow32 directly in <1ms with zero UI touch;
        // Win11: returns last cached tray list safely without ever toggling overflow UI.
        public static List<RealTrayItem> GetCachedTraySnapshotForBadges()
        {
            if (IsWin10ClassicTray())
            {
                try { return QueryWin10TrayIcons(); } catch { }
            }
            lock (_bridgeLock)
            {
                return _cachedItems.Count > 0 ? new List<RealTrayItem>(_cachedItems) : null;
            }
        }

        public static void RemoveFromCache(RealTrayItem removed)
        {
            if (removed == null) return;
            lock (_bridgeLock)
            {
                _cachedItems.RemoveAll(x =>
                    x != null && (
                        (!string.IsNullOrEmpty(removed.RawName) && string.Equals(x.RawName, removed.RawName, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrEmpty(removed.ExePath) && string.Equals(x.ExePath, removed.ExePath, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(x.DisplayName, removed.DisplayName, StringComparison.OrdinalIgnoreCase))));
            }
        }

        private static bool HasVisiblePopupMenuWindow()
        {
            bool found = false;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    var sb = new StringBuilder(128);
                    GetClassName(h, sb, 128);
                    string cls = sb.ToString();
                    if (cls == "#32768" ||
                        cls.IndexOf("PopupDropShadow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        cls.IndexOf("MenuWindow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        cls.IndexOf("ContextMenu", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Native.RECT rc;
                        if (GetWindowRect(h, out rc) && (rc.right - rc.left) > 20 && (rc.bottom - rc.top) > 20)
                        {
                            found = true;
                            return false;
                        }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        private static void SendWinB()
        {
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(VK_B, 0, 0, UIntPtr.Zero);
            keybd_event(VK_B, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static void SendKey(byte vk)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static List<IntPtr> FindAllOverflowWindows()
        {
            var list = new List<IntPtr>();
            EnumWindows((h, l) =>
            {
                var sb = new StringBuilder(128);
                GetClassName(h, sb, 128);
                if (sb.ToString() == "TopLevelWindowForOverflowXamlIsland")
                    list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        private static void PreClipAllOverflowWindows()
        {
            foreach (var h in FindAllOverflowWindows())
            {
                ApplyZeroRegion(h);
            }
        }

        private static IntPtr FindVisibleOverflowWindow()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (IsWindowVisible(h))
                {
                    var sb = new StringBuilder(128);
                    GetClassName(h, sb, 128);
                    if (sb.ToString() == "TopLevelWindowForOverflowXamlIsland")
                    {
                        found = h;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static readonly System.Windows.Automation.Condition _condButton =
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        private static readonly System.Windows.Automation.Condition _condNotifyIcon =
            new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon");

        private static AutomationElement FindChevronButton(IntPtr trayHwnd)
        {
            try
            {
                var el = AutomationElement.FromHandle(trayHwnd);
                var all = el.FindAll(TreeScope.Descendants, _condButton);
                if (all == null || all.Count == 0)
                    all = el.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
                for (int i = 0; i < all.Count; i++)
                {
                    var b = all[i];
                    try
                    {
                        if (b.Current.ControlType == ControlType.Button)
                        {
                            string nm = b.Current.Name ?? "";
                            if (nm.Contains("显示隐藏的图标") || nm.IndexOf("Show hidden", StringComparison.OrdinalIgnoreCase) >= 0)
                                return b;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        private static T PollUntil<T>(Func<T> probe, Func<T, bool> ready, int timeoutMs, int initialDelayMs = 4, int maxDelayMs = 18)
        {
            var sw = Stopwatch.StartNew();
            T val = probe();
            if (ready(val)) return val;
            int delay = initialDelayMs;
            int spinCount = 0;
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (spinCount < 2 && delay <= 4)
                {
                    Thread.Yield();
                    spinCount++;
                }
                else
                {
                    int remain = timeoutMs - (int)sw.ElapsedMilliseconds;
                    if (remain <= 0) break;
                    Thread.Sleep(Math.Min(delay, remain));
                    if (delay < maxDelayMs) delay = Math.Min(maxDelayMs, delay + 4);
                }
                val = probe();
                if (ready(val)) return val;
            }
            return val;
        }

        private static bool OpenInvisibleOverflow(out IntPtr trayHwnd, out IntPtr ovHwnd, out InvokePattern chevronInvoke)
        {
            trayHwnd = FindWindow("Shell_TrayWnd", null);
            ovHwnd = IntPtr.Zero;
            chevronInvoke = null;
            if (trayHwnd == IntPtr.Zero) return false;

            // Clip Shell_TrayWnd to 0x0 pixels BEFORE showing -> 100% invisible & 100% unclickable!
            ApplyZeroRegion(trayHwnd);
            ShowWindow(trayHwnd, 5); // SW_SHOW
            IntPtr capTray = trayHwnd;

            // Adaptive fast locate for chevron directly via UIA (avoids synthetic Win+B & fixed sleeps)
            AutomationElement chev = PollUntil(() => FindChevronButton(capTray), el => el != null, 55, 8, 16);
            if (chev == null)
            {
                SendWinB();
                EnsureCursorVisible();
                // Deadline-capped adaptive poll (strict <=300ms ceiling regardless of 15.6ms OS timer granularity)
                chev = PollUntil(() => FindChevronButton(capTray), el => el != null, 300, 16, 24);
            }
            if (chev == null) return false;

            try
            {
                chevronInvoke = (InvokePattern)chev.GetCurrentPattern(InvokePattern.Pattern);
            }
            catch { return false; }

            // Pre-clip EVERY existing overflow HWND (including hidden ones!) to 0x0 BEFORE invoking chevron
            // -> Eliminates 100% of Explorer's bottom slide-up animation flash!
            PreClipAllOverflowWindows();

            // If overflow is somehow already visible, use it directly; otherwise invoke chevron to open it
            ovHwnd = FindVisibleOverflowWindow();
            if (ovHwnd == IntPtr.Zero)
            {
                chevronInvoke.Invoke();
                // Deadline-capped adaptive poll (replaces 180x Thread.Sleep(1) which could stall ~2.8s at 15.6ms clock!)
                ovHwnd = PollUntil(() => FindVisibleOverflowWindow(), h => h != IntPtr.Zero, 240, 4, 14);
                if (ovHwnd != IntPtr.Zero) ApplyZeroRegion(ovHwnd);
            }
            if (ovHwnd != IntPtr.Zero)
            {
                ApplyZeroRegion(ovHwnd);
                // Deadline-capped wait for XAML overflow buttons to populate (strict <=100ms ceiling)
                try
                {
                    var ovEl = AutomationElement.FromHandle(ovHwnd);
                    PollUntil(() => ovEl.FindFirst(TreeScope.Descendants, _condNotifyIcon), el => el != null, 100, 6, 14);
                }
                catch { Thread.Sleep(25); }
                return true;
            }
            return false;
        }

        private static bool IsWin10DuplicateSystemIcon(string rawName, string ownerExe)
        {
            string lower = (rawName ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(lower)) return false;
            // Filter built-in taskbar system icons already represented in LucDock Control Center / Top Bar
            if (lower.Contains("扬声器") || lower.Contains("speakers") || lower.Contains("耳机") || lower.Contains("音量") || lower.Contains("volume"))
                return true;
            if (lower.Contains("internet 访问") || lower.Contains("internet access") || lower.Contains("无 internet") ||
                lower.Contains("未连接") || lower.Contains("网络访问") || lower.StartsWith("网络") || lower.StartsWith("network"))
                return true;
            if (lower.Contains("操作中心") || lower.Contains("action center") || lower.Contains("新通知") || lower.Contains("notifications"))
                return true;
            if (lower.Contains("输入指示器") || lower.Contains("触摸键盘") || lower.Contains("touch keyboard") ||
                lower.Contains("microsoft 拼音") || lower.Contains("桌面时钟"))
                return true;
            if (!string.IsNullOrEmpty(ownerExe))
            {
                string stem = (Path.GetFileNameWithoutExtension(ownerExe) ?? "").ToLowerInvariant();
                if (stem == "sndvol" || stem == "pnidui") return true;
            }
            return false;
        }

        private static void CollectWin10ToolbarIcons(
            IntPtr toolbarHwnd,
            bool isOverflow,
            List<RealTrayItem> result,
            List<TrayCandidate> iconIndex,
            HashSet<string> seenKeys)
        {
            if (toolbarHwnd == IntPtr.Zero || !IsWindow(toolbarHwnd)) return;

            uint expPid;
            GetWindowThreadProcessId(toolbarHwnd, out expPid);
            if (expPid == 0) return;

            IntPtr hProc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_QUERY_LIMITED_INFORMATION, false, expPid);
            if (hProc == IntPtr.Zero)
                hProc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ, false, expPid);
            if (hProc == IntPtr.Zero) return;

            IntPtr remoteBuf = IntPtr.Zero;
            try
            {
                bool is64 = Environment.Is64BitOperatingSystem;
                try
                {
                    bool isWow64;
                    if (is64 && IsWow64Process(hProc, out isWow64) && isWow64) is64 = false;
                }
                catch { }

                int count = SendMessage(toolbarHwnd, TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32();
                if (count <= 0) return;
                if (count > 200) count = 200;

                remoteBuf = VirtualAllocEx(hProc, IntPtr.Zero, (UIntPtr)2048, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (remoteBuf == IntPtr.Zero) return;

                int tbSize = is64 ? 32 : 20;
                byte[] tbBuf = new byte[tbSize];
                byte[] tdBuf = new byte[40];
                byte[] strBuf = new byte[512];

                for (int i = 0; i < count; i++)
                {
                    if (SendMessage(toolbarHwnd, TB_GETBUTTON, new IntPtr(i), remoteBuf) == IntPtr.Zero) continue;

                    UIntPtr bytesRead;
                    if (!ReadProcessMemory(hProc, remoteBuf, tbBuf, (UIntPtr)tbSize, out bytesRead)) continue;

                    byte fsState = tbBuf[8];
                    if ((fsState & TBSTATE_HIDDEN) != 0) continue;

                    IntPtr dwData = is64
                        ? new IntPtr(BitConverter.ToInt64(tbBuf, 16))
                        : new IntPtr(BitConverter.ToInt32(tbBuf, 12));
                    IntPtr iString = is64
                        ? new IntPtr(BitConverter.ToInt64(tbBuf, 24))
                        : new IntPtr(BitConverter.ToInt32(tbBuf, 16));
                    if (dwData == IntPtr.Zero) continue;

                    if (!ReadProcessMemory(hProc, dwData, tdBuf, (UIntPtr)32, out bytesRead)) continue;

                    // Win10 TRAYDATA layout: x64 (+0 hWnd, +8 uID, +12 uCb, +20 uVersion), x86 (+0 hWnd, +4 uID, +8 uCb, +16 uVersion)
                    IntPtr ownerHwnd = is64
                        ? new IntPtr(BitConverter.ToInt64(tdBuf, 0))
                        : new IntPtr(BitConverter.ToInt32(tdBuf, 0));
                    if (ownerHwnd == IntPtr.Zero || !IsWindow(ownerHwnd)) continue;

                    uint uID = is64 ? BitConverter.ToUInt32(tdBuf, 8) : BitConverter.ToUInt32(tdBuf, 4);
                    uint uCb = is64 ? BitConverter.ToUInt32(tdBuf, 12) : BitConverter.ToUInt32(tdBuf, 8);
                    uint uVer = is64 ? BitConverter.ToUInt32(tdBuf, 20) : BitConverter.ToUInt32(tdBuf, 16);

                    string dedupKey = ownerHwnd.ToInt64() + ":" + uID;
                    if (!seenKeys.Add(dedupKey)) continue;

                    string rawTip = "";
                    if (iString.ToInt64() > 0xFFFF)
                    {
                        Array.Clear(strBuf, 0, strBuf.Length);
                        if (ReadProcessMemory(hProc, iString, strBuf, (UIntPtr)strBuf.Length, out bytesRead))
                        {
                            int lenChars = 0;
                            int maxChars = strBuf.Length / 2;
                            while (lenChars < maxChars && (strBuf[lenChars * 2] != 0 || strBuf[lenChars * 2 + 1] != 0))
                                lenChars++;
                            if (lenChars > 0)
                                rawTip = Encoding.Unicode.GetString(strBuf, 0, lenChars * 2).Trim();
                        }
                    }

                    uint ownerPid;
                    GetWindowThreadProcessId(ownerHwnd, out ownerPid);
                    string ownerExe = ownerPid > 0 ? Native.GetProcessExePath(ownerPid) : null;

                    if (!isOverflow && IsWin10DuplicateSystemIcon(rawTip, ownerExe)) continue;
                    if (string.IsNullOrWhiteSpace(rawTip))
                    {
                        if (!string.IsNullOrEmpty(ownerExe))
                            rawTip = (Path.GetFileNameWithoutExtension(ownerExe) ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(rawTip)) continue;
                    }

                    var item = BuildItemMetadata(rawTip, isOverflow, result.Count, iconIndex);
                    item.Win10OwnerHwnd = ownerHwnd;
                    item.Win10OwnerPid = ownerPid;
                    item.Win10Uid = uID;
                    item.Win10CallbackMsg = uCb;
                    item.Win10Version = uVer;
                    item.Win10ToolbarHwnd = toolbarHwnd;
                    item.Win10ButtonIndex = i;

                    if (string.IsNullOrEmpty(item.BadgeGlyph) && !string.IsNullOrEmpty(ownerExe) && File.Exists(ownerExe))
                    {
                        string exeStem = (Path.GetFileNameWithoutExtension(ownerExe) ?? "").ToLowerInvariant();
                        if (exeStem != "explorer")
                            item.ExePath = Native.ResolveBestIconExe(ownerExe);
                    }

                    result.Add(item);
                }
            }
            catch { }
            finally
            {
                if (remoteBuf != IntPtr.Zero)
                {
                    try { VirtualFreeEx(hProc, remoteBuf, UIntPtr.Zero, MEM_RELEASE); } catch { }
                }
                CloseHandle(hProc);
            }
        }

        private static List<RealTrayItem> QueryWin10TrayIcons()
        {
            var result = new List<RealTrayItem>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var iconIndex = BuildUniversalTrayIndex();

            // 1. User-promoted notification area: Shell_TrayWnd -> TrayNotifyWnd -> SysPager -> ToolbarWindow32
            IntPtr shellTray = FindWindow("Shell_TrayWnd", null);
            if (shellTray != IntPtr.Zero)
            {
                IntPtr notify = FindWindowEx(shellTray, IntPtr.Zero, "TrayNotifyWnd", null);
                if (notify != IntPtr.Zero)
                {
                    IntPtr pager = FindWindowEx(notify, IntPtr.Zero, "SysPager", null);
                    if (pager != IntPtr.Zero)
                    {
                        IntPtr tbMain = FindWindowEx(pager, IntPtr.Zero, "ToolbarWindow32", null);
                        if (tbMain != IntPtr.Zero)
                            CollectWin10ToolbarIcons(tbMain, false, result, iconIndex, seenKeys);
                    }
                }
            }

            // 2. Overflow tray: NotifyIconOverflowWindow -> ToolbarWindow32 (zero taskbar flash, zero Win+B!)
            IntPtr ovWin = FindWindow("NotifyIconOverflowWindow", null);
            if (ovWin != IntPtr.Zero)
            {
                IntPtr tbOv = FindWindowEx(ovWin, IntPtr.Zero, "ToolbarWindow32", null);
                if (tbOv != IntPtr.Zero)
                    CollectWin10ToolbarIcons(tbOv, true, result, iconIndex, seenKeys);
            }

            return result;
        }

        private static HashSet<IntPtr> SnapshotVisibleWindowsForPid(uint pid)
        {
            var set = new HashSet<IntPtr>();
            if (pid == 0) return set;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    uint wp;
                    GetWindowThreadProcessId(h, out wp);
                    if (wp == pid) set.Add(h);
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return set;
        }

        private static bool HasNewVisiblePopupForPid(uint pid, HashSet<IntPtr> baseline)
        {
            if (pid == 0) return false;
            bool found = false;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    if (baseline != null && baseline.Contains(h)) return true;
                    uint wp;
                    GetWindowThreadProcessId(h, out wp);
                    if (wp == pid)
                    {
                        Native.RECT rc;
                        if (GetWindowRect(h, out rc) && (rc.right - rc.left) > 20 && (rc.bottom - rc.top) > 20)
                        {
                            found = true;
                            return false;
                        }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        private static bool TryGetWin10ButtonCenterScreen(IntPtr tbHwnd, int btnIndex, out int cx, out int cy)
        {
            cx = 0;
            cy = 0;
            if (tbHwnd == IntPtr.Zero || btnIndex < 0) return false;
            uint tbPid;
            GetWindowThreadProcessId(tbHwnd, out tbPid);
            if (tbPid == 0) return false;
            IntPtr hProc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, tbPid);
            if (hProc == IntPtr.Zero)
                hProc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ, false, tbPid);
            if (hProc == IntPtr.Zero) return false;
            IntPtr remote = VirtualAllocEx(hProc, IntPtr.Zero, (UIntPtr)64, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (remote == IntPtr.Zero) { CloseHandle(hProc); return false; }
            try
            {
                if (SendMessage(tbHwnd, TB_GETITEMRECT, new IntPtr(btnIndex), remote) == IntPtr.Zero) return false;
                byte[] rcBuf = new byte[16];
                UIntPtr rd;
                if (!ReadProcessMemory(hProc, remote, rcBuf, (UIntPtr)16, out rd)) return false;
                int left = BitConverter.ToInt32(rcBuf, 0);
                int top = BitConverter.ToInt32(rcBuf, 4);
                int right = BitConverter.ToInt32(rcBuf, 8);
                int bottom = BitConverter.ToInt32(rcBuf, 12);
                Native.RECT tbRc;
                if (!GetWindowRect(tbHwnd, out tbRc)) return false;
                cx = tbRc.left + (left + right) / 2;
                cy = tbRc.top + (top + bottom) / 2;
                return true;
            }
            catch { return false; }
            finally
            {
                VirtualFreeEx(hProc, remote, UIntPtr.Zero, MEM_RELEASE);
                CloseHandle(hProc);
            }
        }

        private static bool TryWin10ToolbarFallbackClick(RealTrayItem item, bool isRightClick, int safeX, int safeY, int monL, int monT, int monR, int monB)
        {
            IntPtr tb = item.Win10ToolbarHwnd;
            if (tb == IntPtr.Zero || !IsWindow(tb)) return false;

            IntPtr ovHwnd = IntPtr.Zero;
            IntPtr trayHwnd = IntPtr.Zero;
            bool showedOv = false;
            bool showedTray = false;
            try
            {
                if (item.IsOverflow)
                {
                    ovHwnd = FindWindow("NotifyIconOverflowWindow", null);
                    if (ovHwnd != IntPtr.Zero)
                    {
                        ApplyZeroRegion(ovHwnd);
                        if (!IsWindowVisible(ovHwnd))
                        {
                            ShowWindow(ovHwnd, SW_SHOWNOACTIVATE);
                            showedOv = true;
                        }
                        int bcx, bcy;
                        if (TryGetWin10ButtonCenterScreen(tb, item.Win10ButtonIndex, out bcx, out bcy))
                        {
                            Native.RECT ovRc;
                            if (GetWindowRect(ovHwnd, out ovRc))
                            {
                                int ovW = Math.Max(0, ovRc.right - ovRc.left);
                                int ovH = Math.Max(0, ovRc.bottom - ovRc.top);
                                int newOvX = ovRc.left + (safeX - bcx);
                                int newOvY = ovRc.top + (safeY - bcy);
                                newOvX = Math.Max(monL + 8, Math.Min(Math.Max(monL + 8, monR - ovW - 8), newOvX));
                                newOvY = Math.Max(monT + 8, Math.Min(Math.Max(monT + 8, monB - ovH - 8), newOvY));
                                SetWindowPos(ovHwnd, new IntPtr(-1), newOvX, newOvY, 0, 0, 0x0001 | 0x0010);
                            }
                        }
                        Thread.Sleep(25);
                    }
                }
                else
                {
                    trayHwnd = FindWindow("Shell_TrayWnd", null);
                    if (trayHwnd != IntPtr.Zero && !IsWindowVisible(trayHwnd))
                    {
                        ApplyZeroRegion(trayHwnd);
                        ShowWindow(trayHwnd, SW_SHOWNOACTIVATE);
                        showedTray = true;
                        Thread.Sleep(25);
                    }
                }

                Native.POINT clientPt = new Native.POINT { X = safeX, Y = safeY };
                int bcx2, bcy2;
                if (TryGetWin10ButtonCenterScreen(tb, item.Win10ButtonIndex, out bcx2, out bcy2))
                {
                    clientPt.X = bcx2;
                    clientPt.Y = bcy2;
                }
                ScreenToClient(tb, ref clientPt);
                IntPtr lPos = MakeLParam(clientPt.X, clientPt.Y);

                if (isRightClick) SetCursorPos(safeX, safeY);
                PostMessage(tb, WM_MOUSEMOVE, IntPtr.Zero, lPos);
                if (isRightClick)
                {
                    PostMessage(tb, WM_RBUTTONDOWN, new IntPtr(2), lPos);
                    Thread.Sleep(20);
                    PostMessage(tb, WM_RBUTTONUP, IntPtr.Zero, lPos);
                    Thread.Sleep(120);
                }
                else
                {
                    PostMessage(tb, WM_LBUTTONDOWN, new IntPtr(1), lPos);
                    Thread.Sleep(20);
                    PostMessage(tb, WM_LBUTTONUP, IntPtr.Zero, lPos);
                    Thread.Sleep(140);
                }
                return true;
            }
            catch { return false; }
            finally
            {
                if (showedTray && trayHwnd != IntPtr.Zero)
                {
                    try
                    {
                        ShowWindow(trayHwnd, 0);
                        SetWindowRgn(trayHwnd, IntPtr.Zero, true);
                    }
                    catch { }
                }
                if (showedOv && ovHwnd != IntPtr.Zero)
                {
                    IntPtr ovCap = ovHwnd;
                    ThreadPool.QueueUserWorkItem(__ =>
                    {
                        Thread.Sleep(350);
                        try { ShowWindow(ovCap, 0); } catch { }
                    });
                }
            }
        }

        private static HashSet<uint> ResolveTargetProcessIds(RealTrayItem item)
        {
            var pids = new HashSet<uint>();
            if (item == null) return pids;
            if (item.Win10OwnerPid != 0) pids.Add(item.Win10OwnerPid);

            string stem = "";
            if (!string.IsNullOrEmpty(item.ExePath))
            {
                try { stem = (Path.GetFileNameWithoutExtension(item.ExePath) ?? "").Trim().ToLowerInvariant(); } catch { }
            }
            string rawLower = ((item.RawName ?? "") + " " + (item.DisplayName ?? "")).ToLowerInvariant();

            var procNames = new List<string>();
            if (!string.IsNullOrEmpty(stem) && stem != "explorer" && stem != "shellexperiencehost" && stem != "applicationframehost")
                procNames.Add(stem);

            if (rawLower.Contains("企业微信") || rawLower.Contains("wxwork") || rawLower.Contains("wecom"))
            {
                procNames.Add("WXWork");
            }
            else if (rawLower.Contains("微信") || rawLower.Contains("wechat") || rawLower.Contains("weixin") || stem == "wechat" || stem == "weixin")
            {
                procNames.Add("Weixin");
                procNames.Add("WeChat");
            }
            else if (rawLower.Contains("flclash") || stem == "flclash")
            {
                procNames.Add("FlClash");
            }
            else if (stem == "qq" || rawLower.StartsWith("qq"))
            {
                procNames.Add("QQ");
            }

            foreach (var pn in procNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Process[] arr = null;
                try
                {
                    arr = Process.GetProcessesByName(pn);
                    for (int i = 0; i < arr.Length; i++)
                        pids.Add((uint)arr[i].Id);
                }
                catch { }
                finally { Native.DisposeProcesses(arr); }
            }
            return pids;
        }

        private static bool IsSingleInstanceWakeApp(RealTrayItem item, out string wakeExePath)
        {
            wakeExePath = null;
            if (item == null) return false;
            string stem = "";
            if (!string.IsNullOrEmpty(item.ExePath) && File.Exists(item.ExePath))
            {
                stem = (Path.GetFileNameWithoutExtension(item.ExePath) ?? "").ToLowerInvariant();
                wakeExePath = item.ExePath;
            }
            string rawLower = ((item.RawName ?? "") + " " + (item.DisplayName ?? "")).ToLowerInvariant();
            bool isWeChat = stem == "wechat" || stem == "weixin" ||
                            ((rawLower.Contains("微信") || rawLower.Contains("wechat") || rawLower.Contains("weixin")) &&
                             !rawLower.Contains("企业微信") && !rawLower.Contains("wxwork") && !rawLower.Contains("wecom"));
            bool isWeCom = stem == "wxwork" || rawLower.Contains("企业微信") || rawLower.Contains("wxwork");
            bool isQQ = stem == "qq" || stem == "tim";

            if (isWeChat || isWeCom || isQQ)
            {
                if (string.IsNullOrEmpty(wakeExePath))
                {
                    string[] probe = isWeCom ? new[] { "WXWork" } : (isWeChat ? new[] { "Weixin", "WeChat" } : new[] { "QQ", "TIM" });
                    foreach (var pn in probe)
                    {
                        Process[] arr = null;
                        try
                        {
                            arr = Process.GetProcessesByName(pn);
                            for (int i = 0; i < arr.Length; i++)
                            {
                                string p = Native.GetProcessExePath((uint)arr[i].Id);
                                if (!string.IsNullOrEmpty(p) && File.Exists(p)) { wakeExePath = p; break; }
                            }
                        }
                        catch { }
                        finally { Native.DisposeProcesses(arr); }
                        if (!string.IsNullOrEmpty(wakeExePath)) break;
                    }
                }
                return true;
            }
            return false;
        }

        private static bool IsForegroundInPids(HashSet<uint> pids)
        {
            if (pids == null || pids.Count == 0) return false;
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || !IsWindow(fg)) return false;
            uint fpid;
            GetWindowThreadProcessId(fg, out fpid);
            return pids.Contains(fpid);
        }

        private static IntPtr FindBestMainWindowForPids(HashSet<uint> pids, bool includeHidden)
        {
            if (pids == null || pids.Count == 0) return IntPtr.Zero;
            IntPtr best = IntPtr.Zero;
            int bestScore = int.MinValue;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (!IsWindow(h)) return true;
                    uint wp;
                    GetWindowThreadProcessId(h, out wp);
                    if (!pids.Contains(wp)) return true;

                    bool vis = IsWindowVisible(h);
                    if (!vis && !includeHidden) return true;

                    var clsSb = new StringBuilder(128);
                    GetClassName(h, clsSb, 128);
                    string cls = clsSb.ToString();
                    if (string.IsNullOrEmpty(cls)) return true;
                    string clsLow = cls.ToLowerInvariant();
                    if (clsLow == "ime" || clsLow.Contains("msctfime") || clsLow.Contains("tray") ||
                        clsLow.Contains("hotkey") || clsLow.Contains("proxy") || clsLow.Contains("tooltip") ||
                        clsLow.Contains("shadow") || clsLow == "static" || clsLow == "button")
                        return true;

                    var titSb = new StringBuilder(256);
                    GetWindowText(h, titSb, 256);
                    string title = titSb.ToString().Trim();

                    Native.RECT rc;
                    int w = 0, ht = 0;
                    if (GetWindowRect(h, out rc))
                    {
                        w = rc.right - rc.left;
                        ht = rc.bottom - rc.top;
                    }
                    bool iconic = IsIconic(h);

                    // Skip zero-sized hidden helper message windows unless they are iconic main windows
                    if (!iconic && (w < 180 || ht < 120)) return true;

                    int score = 0;
                    if (vis) score += 60;
                    if (iconic) score += 20;
                    if (!string.IsNullOrEmpty(title)) score += 80;
                    if (cls == "WeChatMainWndForPC" || cls == "WeChatLoginWndForPC" || cls == "FLUTTER_RUNNER_WIN32_WINDOW") score += 200;
                    else if (clsLow.StartsWith("qt") && !string.IsNullOrEmpty(title)) score += 140;
                    score += Math.Min(100, (w * ht) / 10000);

                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = h;
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return best;
        }

        private static void VerifyAndRescueTrayLeftClick(RealTrayItem item, HashSet<uint> targetPids, IntPtr fgBefore)
        {
            if (item == null || targetPids == null || targetPids.Count == 0) return;
            try
            {
                // Deadline-capped adaptive wait (~210ms ceiling) for native tray click response
                if (PollUntil(() => IsForegroundInPids(targetPids) || HasVisiblePopupMenuWindow(), ok => ok, 210, 12, 24))
                    return;

                IntPtr fgNow = GetForegroundWindow();
                if (fgNow != IntPtr.Zero && fgNow != fgBefore)
                {
                    uint fpid;
                    GetWindowThreadProcessId(fgNow, out fpid);
                    if (targetPids.Contains(fpid)) return;
                }

                // Step 1: App already has a visible or minimized window (blocked by Windows foreground lock or behind another window)
                IntPtr visMain = FindBestMainWindowForPids(targetPids, false);
                if (visMain != IntPtr.Zero)
                {
                    AllowSetForegroundWindow(-1);
                    Native.ForceForeground(visMain);
                    Thread.Sleep(80);
                    if (IsForegroundInPids(targetPids)) return;
                }

                // Step 2: Single-instance chat/tray apps (WeChat/Weixin/WeCom/QQ) or hidden Flutter window -> restore cleanly!
                string wakeExe;
                bool isSingleInst = IsSingleInstanceWakeApp(item, out wakeExe);
                IntPtr hiddenMain = FindBestMainWindowForPids(targetPids, true);
                if (hiddenMain != IntPtr.Zero && (isSingleInst || ((item.DisplayName ?? "").IndexOf("flclash", StringComparison.OrdinalIgnoreCase) >= 0)))
                {
                    AllowSetForegroundWindow(-1);
                    ShowWindow(hiddenMain, IsIconic(hiddenMain) ? 9 : 5); // SW_RESTORE / SW_SHOW
                    Native.ForceForeground(hiddenMain);
                    Thread.Sleep(110);
                    if (IsWindowVisible(hiddenMain) && IsForegroundInPids(targetPids)) return;
                }

                // Step 3: Guaranteed single-instance IPC wake for WeChat / Weixin / WeCom / QQ (never spawns a duplicate instance!)
                if (isSingleInst && !string.IsNullOrEmpty(wakeExe) && File.Exists(wakeExe))
                {
                    AllowSetForegroundWindow(-1);
                    Process.Start(new ProcessStartInfo(wakeExe) { UseShellExecute = true });
                }
            }
            catch { }
        }

        private static void TriggerWin10IconAction(RealTrayItem item, bool isRightClick, int clickScreenX, int clickScreenY, Action onMenuDismissed)
        {
            int myGen = Interlocked.Increment(ref _actionGen);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    int safeX, safeY, monL, monT, monR, monB;
                    ClampToActiveMonitorBounds(clickScreenX, clickScreenY, out safeX, out safeY, out monL, out monT, out monR, out monB);

                    if (isRightClick) SetCursorPos(safeX, safeY);
                    AllowSetForegroundWindow(-1);

                    IntPtr fgBefore = GetForegroundWindow();
                    HashSet<uint> targetPids = isRightClick ? null : ResolveTargetProcessIds(item);
                    HashSet<IntPtr> baselinePopups = isRightClick ? SnapshotVisibleWindowsForPid(item.Win10OwnerPid) : null;

                    IntPtr owner = item.Win10OwnerHwnd;
                    bool postedOk = false;
                    if (owner != IntPtr.Zero && IsWindow(owner) && item.Win10CallbackMsg != 0)
                    {
                        if (item.Win10Version >= 4)
                        {
                            // NOTIFYICON_VERSION_4 (WeChat Qt5, Wallpaper Engine, Bluetooth, Safely Remove, Security)
                            IntPtr wPos = MakeLParam(safeX, safeY);
                            int uidLow = (int)(item.Win10Uid & 0xFFFF);
                            if (isRightClick)
                            {
                                PostMessage(owner, item.Win10CallbackMsg, wPos, MakeLParam((int)WM_MOUSEMOVE, uidLow));
                                postedOk = PostMessage(owner, item.Win10CallbackMsg, wPos, MakeLParam((int)WM_RBUTTONDOWN, uidLow));
                                Thread.Sleep(18);
                                PostMessage(owner, item.Win10CallbackMsg, wPos, MakeLParam((int)WM_RBUTTONUP, uidLow));
                                PostMessage(owner, item.Win10CallbackMsg, wPos, MakeLParam((int)WM_CONTEXTMENU, uidLow));
                            }
                            else
                            {
                                // Send WM_LBUTTONDOWN + WM_LBUTTONUP first; only send NIN_SELECT if app did NOT react yet!
                                // Prevents double-toggle in Qt5/Qt6 apps (e.g. WeChat 4.x Weixin.exe opening & immediately re-hiding!).
                                PostMessage(owner, item.Win10CallbackMsg, wPos, MakeLParam((int)WM_MOUSEMOVE, uidLow));
                                postedOk = PostMessage(owner, item.Win10CallbackMsg, wPos, MakeLParam((int)WM_LBUTTONDOWN, uidLow));
                                Thread.Sleep(18);
                                PostMessage(owner, item.Win10CallbackMsg, wPos, MakeLParam((int)WM_LBUTTONUP, uidLow));
                                if (postedOk)
                                {
                                    Thread.Sleep(110);
                                    if (!IsForegroundInPids(targetPids) && !HasVisiblePopupMenuWindow())
                                        PostMessage(owner, item.Win10CallbackMsg, wPos, MakeLParam((int)NIN_SELECT, uidLow));
                                }
                            }
                        }
                        else
                        {
                            // Classic v0 / v3 protocol (FlClash, Steam, Twinkle Tray, Realtek)
                            IntPtr wUid = new IntPtr(unchecked((int)item.Win10Uid));
                            if (isRightClick)
                            {
                                PostMessage(owner, item.Win10CallbackMsg, wUid, new IntPtr((int)WM_MOUSEMOVE));
                                postedOk = PostMessage(owner, item.Win10CallbackMsg, wUid, new IntPtr((int)WM_RBUTTONDOWN));
                                Thread.Sleep(18);
                                PostMessage(owner, item.Win10CallbackMsg, wUid, new IntPtr((int)WM_RBUTTONUP));
                                if (item.Win10Version == 3)
                                    PostMessage(owner, item.Win10CallbackMsg, wUid, new IntPtr((int)WM_CONTEXTMENU));
                            }
                            else
                            {
                                PostMessage(owner, item.Win10CallbackMsg, wUid, new IntPtr((int)WM_MOUSEMOVE));
                                postedOk = PostMessage(owner, item.Win10CallbackMsg, wUid, new IntPtr((int)WM_LBUTTONDOWN));
                                Thread.Sleep(18);
                                PostMessage(owner, item.Win10CallbackMsg, wUid, new IntPtr((int)WM_LBUTTONUP));
                                if (item.Win10Version == 3)
                                    PostMessage(owner, item.Win10CallbackMsg, wUid, new IntPtr((int)NIN_SELECT));
                            }
                        }
                    }

                    // UIPI fallback for elevated apps (e.g. Everything running as Administrator): route through Explorer's ToolbarWindow32
                    if (!postedOk)
                        TryWin10ToolbarFallbackClick(item, isRightClick, safeX, safeY, monL, monT, monR, monB);

                    if (!isRightClick)
                        VerifyAndRescueTrayLeftClick(item, targetPids, fgBefore);

                    ScheduleCursorRecovery();

                    if (isRightClick && onMenuDismissed != null)
                    {
                        // Phase 1: Wait up to ~750ms for a real menu (#32768 or target-PID custom popup window) to appear
                        bool menuSeen = false;
                        for (int w = 0; w < 25; w++)
                        {
                            if (Volatile.Read(ref _actionGen) != myGen) return;
                            Thread.Sleep(30);
                            if (HasVisiblePopupMenuWindow() || HasNewVisiblePopupForPid(item.Win10OwnerPid, baselinePopups))
                            {
                                menuSeen = true;
                                break;
                            }
                        }

                        // Phase 2: If delayed menu hasn't appeared yet, wait for late menu OR user click/foreground change (never premature!)
                        if (!menuSeen)
                        {
                            bool wasDown = (((ushort)Native.GetAsyncKeyState(0x01) | (ushort)Native.GetAsyncKeyState(0x02)) & 0x8000) != 0;
                            IntPtr initialFg = GetForegroundWindow();
                            for (int k = 0; k < 200; k++)
                            {
                                if (Volatile.Read(ref _actionGen) != myGen) return;
                                Thread.Sleep(50);
                                if (HasVisiblePopupMenuWindow() || HasNewVisiblePopupForPid(item.Win10OwnerPid, baselinePopups))
                                {
                                    menuSeen = true;
                                    break;
                                }
                                bool down = (((ushort)Native.GetAsyncKeyState(0x01) | (ushort)Native.GetAsyncKeyState(0x02)) & 0x8000) != 0;
                                if (down && !wasDown) { Thread.Sleep(110); break; }
                                wasDown = down;
                                IntPtr fg = GetForegroundWindow();
                                if (item.Win10OwnerPid != 0 && k > 8 && fg != IntPtr.Zero && fg != initialFg)
                                {
                                    uint fgPid;
                                    GetWindowThreadProcessId(fg, out fgPid);
                                    if (fgPid != item.Win10OwnerPid) break;
                                }
                            }
                        }

                        if (menuSeen)
                        {
                            Native.GetAsyncKeyState(0x01); Native.GetAsyncKeyState(0x0D); Native.GetAsyncKeyState(0x1B);
                            bool sawLmbDown = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
                            bool userCommitted = false;
                            int postCommitTicks = 0;

                            for (int k = 0; k < 500; k++)
                            {
                                if (Volatile.Read(ref _actionGen) != myGen) return;
                                Thread.Sleep(30);

                                bool stillOpen = HasVisiblePopupMenuWindow() || HasNewVisiblePopupForPid(item.Win10OwnerPid, baselinePopups);
                                if (!stillOpen) break;

                                bool lmbDown = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
                                bool escOrEnter = ((Native.GetAsyncKeyState(0x1B) & 0x0001) != 0) || ((Native.GetAsyncKeyState(0x0D) & 0x0001) != 0);
                                if ((sawLmbDown && !lmbDown) || escOrEnter)
                                {
                                    userCommitted = true;
                                    postCommitTicks = 0;
                                }
                                sawLmbDown = lmbDown;

                                if (userCommitted)
                                {
                                    postCommitTicks++;
                                    if (postCommitTicks >= 4 && !HasVisiblePopupMenuWindow() && !HasNewVisiblePopupForPid(item.Win10OwnerPid, baselinePopups))
                                        break;
                                    if (postCommitTicks >= 8 && stillOpen)
                                    {
                                        userCommitted = false;
                                        postCommitTicks = 0;
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    if (onMenuDismissed != null && Volatile.Read(ref _actionGen) == myGen)
                    {
                        try { onMenuDismissed(); } catch { }
                    }
                }
            });
        }

        public static List<RealTrayItem> QueryRealTrayIcons()
        {
            lock (_bridgeLock)
            {
                _isBusy = true;
                // Windows 10 Classic Tray Branch (zero taskbar flash, direct ToolbarWindow32 memory read!)
                if (IsWin10ClassicTray())
                {
                    try
                    {
                        var win10Items = QueryWin10TrayIcons();
                        if (win10Items.Count > 0)
                        {
                            _cachedItems = new List<RealTrayItem>(win10Items);
                            _cacheUpdatedUtc = DateTime.UtcNow;
                        }
                        else if (_cachedItems.Count > 0)
                        {
                            return new List<RealTrayItem>(_cachedItems);
                        }
                        return win10Items;
                    }
                    catch (Exception ex)
                    {
                        DiagLog.Error("NativeTrayBridge.Win10", ex);
                        return new List<RealTrayItem>(_cachedItems);
                    }
                    finally { _isBusy = false; }
                }

                IntPtr trayHwnd = IntPtr.Zero;
                IntPtr ovHwnd = IntPtr.Zero;
                InvokePattern chevInv = null;
                var result = new List<RealTrayItem>();
                try
                {
                    var iconIndex = BuildUniversalTrayIndex();
                    bool opened = OpenInvisibleOverflow(out trayHwnd, out ovHwnd, out chevInv);

                    // 1. Collect all real user-promoted NotifyItemIcon buttons directly on Shell_TrayWnd (if any)
                    if (trayHwnd != IntPtr.Zero)
                    {
                        CollectNotifyButtons(trayHwnd, false, result, iconIndex);
                    }

                    // 2. Collect all real NotifyItemIcon buttons inside TopLevelWindowForOverflowXamlIsland
                    if (opened && ovHwnd != IntPtr.Zero)
                    {
                        CollectNotifyButtons(ovHwnd, true, result, iconIndex);
                    }

                    // Cleanly close overflow via chevron toggle so Explorer's XAML state stays synchronized
                    if (chevInv != null && ovHwnd != IntPtr.Zero && IsWindowVisible(ovHwnd))
                    {
                        try { chevInv.Invoke(); } catch { }
                        Thread.Sleep(20);
                    }

                    if (result.Count > 0)
                    {
                        _cachedItems = new List<RealTrayItem>(result);
                        _cacheUpdatedUtc = DateTime.UtcNow;
                    }
                    else if (_cachedItems.Count > 0)
                    {
                        return new List<RealTrayItem>(_cachedItems);
                    }
                    return result;
                }
                catch (Exception ex)
                {
                    DiagLog.Error("NativeTrayBridge.Win11", ex);
                    return new List<RealTrayItem>(_cachedItems);
                }
                finally
                {
                    // Keep TopLevelWindowForOverflowXamlIsland clipped 0x0 while LucDock runs so Explorer's native popup NEVER flashes on future clicks!
                    // (Restored cleanly via RestoreAllRegions() when LucDock exits or restores.)
                    if (trayHwnd != IntPtr.Zero)
                    {
                        try
                        {
                            ShowWindow(trayHwnd, 0); // SW_HIDE
                            SetWindowRgn(trayHwnd, IntPtr.Zero, true);
                        }
                        catch { }
                    }
                    _isBusy = false;
                }
            }
        }

        public static void TriggerIconAction(RealTrayItem item, bool isRightClick, int clickScreenX, int clickScreenY, Action onMenuDismissed = null)
        {
            if (item == null) { if (onMenuDismissed != null) onMenuDismissed(); return; }
            if (IsWin10ClassicTray() && (item.Win10OwnerHwnd != IntPtr.Zero || item.Win10ToolbarHwnd != IntPtr.Zero))
            {
                TriggerWin10IconAction(item, isRightClick, clickScreenX, clickScreenY, onMenuDismissed);
                return;
            }

            int myGen = Interlocked.Increment(ref _actionGen);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                lock (_bridgeLock)
                {
                    _isBusy = true;
                    IntPtr trayHwnd = IntPtr.Zero;
                    IntPtr ovHwnd = IntPtr.Zero;
                    InvokePattern chevInv = null;
                    bool keepOvClippedUntilDismissed = false;
                    IntPtr fgBefore = GetForegroundWindow();
                    HashSet<uint> targetPids = isRightClick ? null : ResolveTargetProcessIds(item);
                    try
                    {
                        bool opened = OpenInvisibleOverflow(out trayHwnd, out ovHwnd, out chevInv);
                        AutomationElement target = null;

                        if (item.IsOverflow && opened && ovHwnd != IntPtr.Zero)
                            target = FindMatchingNotifyButton(ovHwnd, item);
                        if (target == null && trayHwnd != IntPtr.Zero)
                            target = FindMatchingNotifyButton(trayHwnd, item);
                        if (target == null && opened && ovHwnd != IntPtr.Zero)
                            target = FindMatchingNotifyButton(ovHwnd, item);

                        if (target != null)
                        {
                            // Clamp to the ACTIVE monitor's physical bounds (works across multi-monitor & 125%-200% High-DPI!)
                            int safeX, safeY, monL, monT, monR, monB;
                            ClampToActiveMonitorBounds(clickScreenX, clickScreenY, out safeX, out safeY, out monL, out monT, out monR, out monB);

                            if (ovHwnd != IntPtr.Zero)
                            {
                                try
                                {
                                    Native.RECT ovRc = new Native.RECT();
                                    Rect br = Rect.Empty;
                                    for (int wait = 0; wait < 8; wait++)
                                    {
                                        if (GetWindowRect(ovHwnd, out ovRc))
                                        {
                                            br = target.Current.BoundingRectangle;
                                            if (!br.IsEmpty && br.Width >= 12 && br.Height >= 12 &&
                                                br.X >= ovRc.left - 20 && br.X <= ovRc.right + 20 &&
                                                br.Y >= ovRc.top - 20 && br.Y <= ovRc.bottom + 20)
                                                break;
                                        }
                                        Thread.Sleep(20);
                                    }
                                    int ovW = ovRc.right - ovRc.left;
                                    int ovH = ovRc.bottom - ovRc.top;
                                    if (!br.IsEmpty && br.Width >= 12 && ovW > 20 && ovH > 20)
                                    {
                                        int btnCx = (int)Math.Round(br.X + br.Width * 0.5);
                                        int btnCy = (int)Math.Round(br.Y + br.Height * 0.5);
                                        int newOvX = ovRc.left + (safeX - btnCx);
                                        int newOvY = ovRc.top + (safeY - btnCy);
                                        newOvX = Math.Max(monL + 8, Math.Min(Math.Max(monL + 8, monR - ovW - 8), newOvX));
                                        newOvY = Math.Max(monT + 8, Math.Min(Math.Max(monT + 8, monB - ovH - 8), newOvY));
                                        SetWindowPos(ovHwnd, new IntPtr(-1), newOvX, newOvY, 0, 0, 0x0001 | 0x0010);
                                        Thread.Sleep(45);
                                    }
                                }
                                catch { }
                            }

                            if (isRightClick)
                            {
                                SetCursorPos(safeX, safeY);
                                AllowSetForegroundWindow(-1);
                                try { target.SetFocus(); } catch { }
                                Thread.Sleep(45);
                                SetCursorPos(safeX, safeY);
                                SendKey(VK_APPS); // Triggers the app's 100% REAL native right-click menu cleanly at the tile!
                                ScheduleCursorRecovery();
                                Thread.Sleep(180);
                                keepOvClippedUntilDismissed = (ovHwnd != IntPtr.Zero);
                            }
                            else
                            {
                                // Position cursor cleanly & invoke native left-click WITHOUT calling chevInv.Invoke() afterwards!
                                // Calling chevInv.Invoke() would steal focus back to Explorer and immediately blur-close flyouts like Twinkle Tray!
                                AllowSetForegroundWindow(-1);
                                try
                                {
                                    var inv = (InvokePattern)target.GetCurrentPattern(InvokePattern.Pattern);
                                    inv.Invoke();
                                }
                                catch { }
                                ScheduleCursorRecovery();
                                Thread.Sleep(160);
                                // Cleanly dismiss invisible overflow after left-click unless a native popup menu actually opened
                                if (ovHwnd != IntPtr.Zero && !HasVisiblePopupMenuWindow())
                                {
                                    try { ShowWindow(ovHwnd, 0); } catch { }
                                    keepOvClippedUntilDismissed = false;
                                }
                                else
                                {
                                    keepOvClippedUntilDismissed = (ovHwnd != IntPtr.Zero);
                                }
                                VerifyAndRescueTrayLeftClick(item, targetPids, fgBefore);
                                ScheduleCursorRecovery();
                            }
                        }
                        else
                        {
                            if (chevInv != null && ovHwnd != IntPtr.Zero && IsWindowVisible(ovHwnd))
                            {
                                try { chevInv.Invoke(); } catch { }
                            }
                            if (!isRightClick)
                            {
                                VerifyAndRescueTrayLeftClick(item, targetPids, fgBefore);
                                ScheduleCursorRecovery();
                            }
                        }
                    }
                    catch { }
                    finally
                    {
                        // ALWAYS hide Shell_TrayWnd immediately so the bottom taskbar NEVER appears!
                        if (trayHwnd != IntPtr.Zero)
                        {
                            try
                            {
                                ShowWindow(trayHwnd, 0); // SW_HIDE
                                SetWindowRgn(trayHwnd, IntPtr.Zero, true);
                            }
                            catch { }
                        }

                        if (keepOvClippedUntilDismissed && ovHwnd != IntPtr.Zero)
                        {
                            IntPtr ovCaptured = ovHwnd;
                            Action cb = onMenuDismissed;
                            bool watchRightClickMenu = isRightClick;
                            int capGen = myGen;
                            ThreadPool.QueueUserWorkItem(__ =>
                            {
                                // Drain stale click/key bits right after the native menu opens
                                Native.GetAsyncKeyState(0x01); Native.GetAsyncKeyState(0x0D); Native.GetAsyncKeyState(0x1B);
                                bool sawLmbDown = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
                                bool userCommitted = false;
                                int postCommitTicks = 0;

                                // Fast 30ms polling: detect BOTH overflow hiding AND immediate user click/Enter/Esc menu commit!
                                // Eliminates the 6-18s lag when apps like WeChat keep TopLevelWindowForOverflowXamlIsland visible after "退出"!
                                for (int k = 0; k < 500; k++)
                                {
                                    if (Volatile.Read(ref _actionGen) != capGen) return;
                                    Thread.Sleep(30);
                                    if (!IsWindowVisible(ovCaptured)) break;

                                    if (watchRightClickMenu && k >= 5)
                                    {
                                        bool lmbDown = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
                                        bool escOrEnter = ((Native.GetAsyncKeyState(0x1B) & 0x0001) != 0) || ((Native.GetAsyncKeyState(0x0D) & 0x0001) != 0);
                                        if ((sawLmbDown && !lmbDown) || escOrEnter)
                                        {
                                            userCommitted = true;
                                            postCommitTicks = 0;
                                        }
                                        sawLmbDown = lmbDown;

                                        if (userCommitted)
                                        {
                                            postCommitTicks++;
                                            // Wait ~120ms after click release: if no native context menu (#32768 / QtPopup) remains visible, dismiss immediately!
                                            if (postCommitTicks >= 4 && !HasVisiblePopupMenuWindow())
                                            {
                                                try { ShowWindow(ovCaptured, 0); } catch { }
                                                break;
                                            }
                                            // If user clicked a submenu and menu is STILL open, reset commit and wait for next click!
                                            if (postCommitTicks >= 8 && HasVisiblePopupMenuWindow())
                                            {
                                                userCommitted = false;
                                                postCommitTicks = 0;
                                            }
                                        }
                                    }
                                }
                                // Keep ovCaptured clipped 0x0 so it never flashes on next open!
                                if (cb != null && Volatile.Read(ref _actionGen) == capGen) { try { cb(); } catch { } }
                            });
                        }
                        else
                        {
                            if (onMenuDismissed != null && Volatile.Read(ref _actionGen) == myGen) { try { onMenuDismissed(); } catch { } }
                        }

                        _isBusy = false;
                    }
                }
            });
        }

        private static void CollectNotifyButtons(IntPtr containerHwnd, bool isOverflow, List<RealTrayItem> list, List<TrayCandidate> iconIndex)
        {
            try
            {
                var root = AutomationElement.FromHandle(containerHwnd);
                var all = root.FindAll(TreeScope.Descendants, _condNotifyIcon);
                if (all == null || all.Count == 0)
                    all = root.FindAll(TreeScope.Descendants, _condButton);
                for (int i = 0; i < all.Count; i++)
                {
                    var c = all[i];
                    try
                    {
                        if (c.Current.ControlType != ControlType.Button) continue;
                        string aid = c.Current.AutomationId ?? "";
                        if (!string.Equals(aid, "NotifyItemIcon", StringComparison.OrdinalIgnoreCase)) continue;
                        string raw = (c.Current.Name ?? "").Trim();
                        if (string.IsNullOrEmpty(raw)) continue;

                        var item = BuildItemMetadata(raw, isOverflow, list.Count, iconIndex);
                        list.Add(item);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static AutomationElement FindMatchingNotifyButton(IntPtr containerHwnd, RealTrayItem wanted)
        {
            try
            {
                var root = AutomationElement.FromHandle(containerHwnd);
                var all = root.FindAll(TreeScope.Descendants, _condNotifyIcon);
                if (all == null || all.Count == 0)
                    all = root.FindAll(TreeScope.Descendants, _condButton);
                AutomationElement exact = null;
                AutomationElement fuzzy = null;

                for (int i = 0; i < all.Count; i++)
                {
                    var c = all[i];
                    try
                    {
                        if (c.Current.ControlType != ControlType.Button) continue;
                        string aid = c.Current.AutomationId ?? "";
                        if (!string.Equals(aid, "NotifyItemIcon", StringComparison.OrdinalIgnoreCase)) continue;
                        string raw = (c.Current.Name ?? "").Trim();
                        if (string.Equals(raw, wanted.RawName, StringComparison.OrdinalIgnoreCase))
                        {
                            exact = c;
                            break;
                        }
                        if (fuzzy == null && !string.IsNullOrEmpty(wanted.MatchKey) &&
                            raw.IndexOf(wanted.MatchKey, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            fuzzy = c;
                        }
                    }
                    catch { }
                }
                return exact ?? fuzzy;
            }
            catch { return null; }
        }

        // =========================================================================
        // UNIVERSAL 6-LAYER TRAY ICON RESOLUTION ENGINE (MACHINE-INDEPENDENT)
        // 1. Expands Windows {KNOWNFOLDERID} GUID paths in HKCU\NotifyIconSettings
        // 2. Harvests running processes (ProcessName, MainWindowTitle, FileVersionInfo)
        // 3. Indexes installed Start Menu & Desktop shortcuts (.lnk -> target .exe)
        // 4. Seeds elevated/system tools (e.g. System32\Taskmgr.exe) dynamically
        // 5. Scores candidates by Exactness + Boundary-Aware Specificity (never lets
        //    short substrings like "微信" hijack "企业微信" or "QQ" hijack "QQ音乐"!)
        // 6. Upgrades iconless helper EXEs (e.g. *_tray.exe) to main parent EXE
        // =========================================================================
        private class TrayCandidate
        {
            public string ExePath;
            public string PreferredDisplayName;
            public bool IsRunning;
            public bool FromNotifyReg;
            public List<string> ExactTooltips = new List<string>();
            public List<string> Aliases = new List<string>();
        }

        private const int MaxKnownFolderCacheEntries = 256;
        private static readonly Dictionary<string, string> _knownFolderCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Tuple<string, string>> _verInfoCache = new Dictionary<string, Tuple<string, string>>(StringComparer.OrdinalIgnoreCase);
        private static List<Tuple<string, string>> _shortcutCache;
        private static DateTime _shortcutCacheUtc = DateTime.MinValue;

        private static string ExpandKnownFolderPath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return null;
            string p = rawPath.Trim().Trim('"');
            if (p.Length > 38 && p[0] == '{')
            {
                int close = p.IndexOf('}');
                if (close == 37)
                {
                    string guidStr = p.Substring(0, 38);
                    string rest = p.Substring(38).TrimStart('\\', '/');
                    string folderPath;
                    lock (_knownFolderCache)
                    {
                        if (!_knownFolderCache.TryGetValue(guidStr, out folderPath))
                        {
                            folderPath = null;
                            try
                            {
                                Guid g = new Guid(guidStr);
                                IntPtr ptr;
                                if (SHGetKnownFolderPath(g, 0, IntPtr.Zero, out ptr) == 0 && ptr != IntPtr.Zero)
                                {
                                    try { folderPath = Marshal.PtrToStringUni(ptr); }
                                    finally { Marshal.FreeCoTaskMem(ptr); }
                                }
                            }
                            catch { }
                            if (_knownFolderCache.Count >= MaxKnownFolderCacheEntries) _knownFolderCache.Clear();
                            _knownFolderCache[guidStr] = folderPath;
                        }
                    }
                    if (!string.IsNullOrEmpty(folderPath))
                        return string.IsNullOrEmpty(rest) ? folderPath : Path.Combine(folderPath, rest);
                }
            }
            return p;
        }

        private static Tuple<string, string> GetExeVersionStrings(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return Tuple.Create("", "");
            lock (_verInfoCache)
            {
                Tuple<string, string> hit;
                if (_verInfoCache.TryGetValue(exePath, out hit)) return hit;
            }
            string prod = "", desc = "";
            try
            {
                if (File.Exists(exePath))
                {
                    var vi = FileVersionInfo.GetVersionInfo(exePath);
                    prod = (vi.ProductName ?? "").Trim();
                    desc = (vi.FileDescription ?? "").Trim();
                }
            }
            catch { }
            var val = Tuple.Create(prod, desc);
            lock (_verInfoCache)
            {
                if (_verInfoCache.Count > 1024) _verInfoCache.Clear();
                _verInfoCache[exePath] = val;
            }
            return val;
        }

        private static List<Tuple<string, string>> GetInstalledShortcuts()
        {
            if (_shortcutCache != null && (DateTime.UtcNow - _shortcutCacheUtc).TotalMinutes < 10)
                return _shortcutCache;

            var list = new List<Tuple<string, string>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] roots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs")
            };

            object shell = null;
            Type shellType = null;
            try
            {
                try
                {
                    shellType = Type.GetTypeFromProgID("WScript.Shell");
                    if (shellType != null) shell = Activator.CreateInstance(shellType);
                }
                catch { }

                foreach (var r in roots)
                {
                    if (string.IsNullOrEmpty(r) || !Directory.Exists(r)) continue;
                    try
                    {
                        foreach (var lnk in Directory.EnumerateFiles(r, "*.lnk", SearchOption.AllDirectories))
                        {
                            string name = (Path.GetFileNameWithoutExtension(lnk) ?? "").Trim();
                            if (string.IsNullOrEmpty(name)) continue;
                            if (name.IndexOf("uninstall", StringComparison.OrdinalIgnoreCase) >= 0 || name.Contains("卸载")) continue;
                            if (!seen.Add(name)) continue;

                            string target = lnk;
                            if (shell != null && shellType != null)
                            {
                                object sc = null;
                                try
                                {
                                    sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                                    if (sc != null)
                                    {
                                        string tp = (sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null) as string ?? "").Trim();
                                        if (!string.IsNullOrEmpty(tp) && File.Exists(tp) &&
                                            tp.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                        {
                                            // Keep .lnk if TargetPath is a browser/PWA launcher (so the .lnk's custom icon is preserved!)
                                            string tpName = (Path.GetFileNameWithoutExtension(tp) ?? "").ToLowerInvariant();
                                            if (tpName != "chrome" && tpName != "msedge" && tpName != "chrome_proxy" && tpName != "msedge_proxy")
                                                target = tp;
                                        }
                                    }
                                }
                                catch { }
                                finally
                                {
                                    if (sc != null && Marshal.IsComObject(sc))
                                    {
                                        try { Marshal.FinalReleaseComObject(sc); } catch { }
                                    }
                                }
                            }
                            list.Add(Tuple.Create(name, target));
                        }
                    }
                    catch { }
                }
            }
            finally
            {
                if (shell != null && Marshal.IsComObject(shell))
                {
                    try { Marshal.FinalReleaseComObject(shell); } catch { }
                }
            }

            _shortcutCache = list;
            _shortcutCacheUtc = DateTime.UtcNow;
            return list;
        }

        private static void AddUniqueAlias(List<string> aliases, string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return;
            string t = val.Trim();
            if (t.Length < 2) return;
            if (t.Equals("Microsoft® Windows® Operating System", StringComparison.OrdinalIgnoreCase)) return;
            if (t.Equals("Application", StringComparison.OrdinalIgnoreCase)) return;
            for (int i = 0; i < aliases.Count; i++)
                if (aliases[i].Equals(t, StringComparison.OrdinalIgnoreCase)) return;
            aliases.Add(t);
        }

        private static void SeedUniversalAliasesForExe(TrayCandidate cand)
        {
            string stem = (Path.GetFileNameWithoutExtension(cand.ExePath ?? "") ?? "").ToLowerInvariant();
            if (string.IsNullOrEmpty(stem)) return;

            // Bilingual / brand-name synonyms for widely used Windows apps whose EXE name differs from localized tooltip
            if (stem == "wxwork") { AddUniqueAlias(cand.Aliases, "企业微信"); AddUniqueAlias(cand.Aliases, "WeCom"); cand.PreferredDisplayName = "企业微信"; }
            else if (stem == "weixin" || stem == "wechat") { AddUniqueAlias(cand.Aliases, "微信"); AddUniqueAlias(cand.Aliases, "WeChat"); cand.PreferredDisplayName = "微信"; }
            else if (stem == "taskmgr") { AddUniqueAlias(cand.Aliases, "任务管理器"); AddUniqueAlias(cand.Aliases, "Task Manager"); cand.PreferredDisplayName = "任务管理器"; }
            else if (stem == "lghub_system_tray" || stem == "lghub" || stem == "lghub_agent") { AddUniqueAlias(cand.Aliases, "G HUB"); AddUniqueAlias(cand.Aliases, "Logitech G HUB"); AddUniqueAlias(cand.Aliases, "罗技"); cand.PreferredDisplayName = "Logitech G HUB"; }
            else if (stem == "logioptionsplus_agent" || stem == "logioptionsplus") { AddUniqueAlias(cand.Aliases, "Logi Options+"); AddUniqueAlias(cand.Aliases, "Logitech"); cand.PreferredDisplayName = "Logi Options+"; }
            else if (stem == "qqmusic") { AddUniqueAlias(cand.Aliases, "QQ音乐"); cand.PreferredDisplayName = "QQ音乐"; }
            else if (stem == "cloudmusic") { AddUniqueAlias(cand.Aliases, "网易云音乐"); cand.PreferredDisplayName = "网易云音乐"; }
            else if (stem == "gameviewer") { AddUniqueAlias(cand.Aliases, "UU远程"); AddUniqueAlias(cand.Aliases, "网易UU远程"); cand.PreferredDisplayName = "UU 远程"; }
            else if (stem == "douyin" || stem == "douyin_tray") { AddUniqueAlias(cand.Aliases, "抖音"); cand.PreferredDisplayName = "抖音"; }
            else if (stem == "wallpaper64" || stem == "wallpaper32") { AddUniqueAlias(cand.Aliases, "Wallpaper Engine"); cand.PreferredDisplayName = "Wallpaper"; }
            else if (stem == "baidunetdisk") { AddUniqueAlias(cand.Aliases, "百度网盘"); cand.PreferredDisplayName = "百度网盘"; }
            else if (stem == "dingtalk" || stem == "dingtalklauncher") { AddUniqueAlias(cand.Aliases, "钉钉"); cand.PreferredDisplayName = "钉钉"; }
            else if (stem == "feishu" || stem == "lark") { AddUniqueAlias(cand.Aliases, "飞书"); cand.PreferredDisplayName = "飞书"; }
            else if (stem == "wemeetapp") { AddUniqueAlias(cand.Aliases, "腾讯会议"); cand.PreferredDisplayName = "腾讯会议"; }
            else if (stem == "thunder") { AddUniqueAlias(cand.Aliases, "迅雷"); cand.PreferredDisplayName = "迅雷"; }
            else if (stem == "quark") { AddUniqueAlias(cand.Aliases, "夸克"); cand.PreferredDisplayName = "夸克"; }
            else if (stem == "msiafterburner") { AddUniqueAlias(cand.Aliases, "MSI Afterburner"); AddUniqueAlias(cand.Aliases, "Afterburner"); cand.PreferredDisplayName = "Afterburner"; }
            else if (stem == "nvcontainer" || stem == "nvdisplay.container" || stem == "nvidia overlay") { AddUniqueAlias(cand.Aliases, "NVIDIA"); AddUniqueAlias(cand.Aliases, "NVIDIA 设置"); AddUniqueAlias(cand.Aliases, "NVIDIA Settings"); cand.PreferredDisplayName = "NVIDIA"; }
            else if (stem == "geminiapplauncher" || stem == "gemini") { AddUniqueAlias(cand.Aliases, "Gemini"); cand.PreferredDisplayName = "Gemini"; }
        }

        private static TrayCandidate GetOrAddCandidate(Dictionary<string, TrayCandidate> byPath, string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return null;
            string key = exePath.Trim().ToLowerInvariant();
            TrayCandidate cand;
            if (!byPath.TryGetValue(key, out cand))
            {
                cand = new TrayCandidate { ExePath = exePath.Trim() };
                byPath[key] = cand;
                string stem = Path.GetFileNameWithoutExtension(cand.ExePath) ?? "";
                AddUniqueAlias(cand.Aliases, stem);
                // Strip common helper suffixes like _tray, _agent, _system_tray to expose base brand token
                string cleanStem = stem
                    .Replace("_system_tray", "").Replace("_tray", "")
                    .Replace("system_tray", "").Replace("Tray", "")
                    .Replace("_agent", "").Trim('_', '-', ' ');
                if (cleanStem.Length >= 3) AddUniqueAlias(cand.Aliases, cleanStem);

                var ver = GetExeVersionStrings(cand.ExePath);
                AddUniqueAlias(cand.Aliases, ver.Item1);
                AddUniqueAlias(cand.Aliases, ver.Item2);
                SeedUniversalAliasesForExe(cand);
            }
            return cand;
        }

        private static List<TrayCandidate> BuildUniversalTrayIndex()
        {
            var byPath = new Dictionary<string, TrayCandidate>(StringComparer.OrdinalIgnoreCase);
            var runningStemToPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int curSession = GetCurrentSessionIdCached();

            // Source 1: Built-in System32 tray tools (immune to ACCESS_DENIED on elevated processes like Taskmgr.exe!)
            string sys32 = Environment.SystemDirectory;
            string taskmgrExe = Path.Combine(sys32, "Taskmgr.exe");
            if (File.Exists(taskmgrExe))
            {
                var tm = GetOrAddCandidate(byPath, taskmgrExe);
                tm.FromNotifyReg = true;
            }

            // Source 2: Currently running user-session processes (ProcessName + MainWindowTitle + FileVersionInfo)
            Process[] runningProcs = null;
            try
            {
                runningProcs = Process.GetProcesses();
                foreach (var p in runningProcs)
                {
                    try
                    {
                        if (p.SessionId != curSession) continue;
                        string path = Native.GetProcessExePath((uint)p.Id);
                        if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                        string pName = p.ProcessName;
                        if (!runningStemToPath.ContainsKey(pName)) runningStemToPath[pName] = path;
                        var cand = GetOrAddCandidate(byPath, path);
                        cand.IsRunning = true;
                        AddUniqueAlias(cand.Aliases, pName);
                        try
                        {
                            string title = (p.MainWindowTitle ?? "").Trim();
                            if (!string.IsNullOrEmpty(title) && title.Length <= 40)
                            {
                                AddUniqueAlias(cand.Aliases, title);
                                string head = ExtractHeadToken(title);
                                if (head.Length >= 2) AddUniqueAlias(cand.Aliases, head);
                            }
                        }
                        catch { }
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                if (runningProcs != null)
                {
                    for (int i = 0; i < runningProcs.Length; i++)
                    {
                        if (runningProcs[i] != null)
                        {
                            try { runningProcs[i].Dispose(); } catch { }
                        }
                    }
                }
            }

            // Source 3: Windows 11 Official Registry HKCU\Control Panel\NotifyIconSettings with {GUID} expansion!
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", false))
                {
                    if (root != null)
                    {
                        foreach (var subName in root.GetSubKeyNames())
                        {
                            try
                            {
                                using (var sub = root.OpenSubKey(subName, false))
                                {
                                    if (sub == null) continue;
                                    string rawEp = sub.GetValue("ExecutablePath") as string;
                                    string tip = (sub.GetValue("InitialTooltip") as string ?? "").Trim();
                                    if (string.IsNullOrEmpty(rawEp)) continue;

                                    string expanded = ExpandKnownFolderPath(rawEp);
                                    string leaf = Path.GetFileNameWithoutExtension(expanded ?? rawEp) ?? "";
                                    string resolved = (!string.IsNullOrEmpty(expanded) && File.Exists(expanded))
                                        ? expanded
                                        : (runningStemToPath.ContainsKey(leaf) ? runningStemToPath[leaf] : null);
                                    if (string.IsNullOrEmpty(resolved)) continue;

                                    var cand = GetOrAddCandidate(byPath, resolved);
                                    cand.FromNotifyReg = true;
                                    if (runningStemToPath.ContainsKey(leaf)) cand.IsRunning = true;
                                    if (!string.IsNullOrEmpty(tip))
                                    {
                                        string tipFirst = tip.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? tip;
                                        tipFirst = tipFirst.Trim();
                                        if (!string.IsNullOrEmpty(tipFirst))
                                        {
                                            AddUniqueAlias(cand.ExactTooltips, tip);
                                            AddUniqueAlias(cand.ExactTooltips, tipFirst);
                                            string tipHead = ExtractHeadToken(tipFirst);
                                            if (tipHead.Length >= 2) AddUniqueAlias(cand.Aliases, tipHead);
                                        }
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            // Source 4: Local Start Menu & Desktop Shortcuts (.lnk) -> bridges localized names on ANY PC!
            foreach (var sc in GetInstalledShortcuts())
            {
                if (string.IsNullOrEmpty(sc.Item1) || string.IsNullOrEmpty(sc.Item2)) continue;
                var cand = GetOrAddCandidate(byPath, sc.Item2);
                AddUniqueAlias(cand.Aliases, sc.Item1);
                if (string.IsNullOrEmpty(cand.PreferredDisplayName) && sc.Item1.Length <= 18)
                    cand.PreferredDisplayName = sc.Item1;
            }

            return byPath.Values.ToList();
        }

        private static string ExtractHeadToken(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return "";
            string s = line.Trim();
            string[] seps = { "：", ":", " - ", " — ", " | ", " (", "（", "\t" };
            int best = s.Length;
            foreach (var sep in seps)
            {
                int idx = s.IndexOf(sep, StringComparison.Ordinal);
                if (idx > 0 && idx < best) best = idx;
            }
            return s.Substring(0, best).Trim();
        }

        private static bool IsAsciiAlphaNum(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
        }

        private static bool IsCjkChar(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF);
        }

        private static bool HasCleanBoundary(string haystack, int index, int length)
        {
            if (index < 0 || index + length > haystack.Length) return false;
            char first = haystack[index];
            char last = haystack[index + length - 1];

            bool leftOk = (index == 0);
            if (!leftOk)
            {
                char prev = haystack[index - 1];
                if (IsCjkChar(first)) leftOk = !IsCjkChar(prev);
                else if (IsAsciiAlphaNum(first)) leftOk = !IsAsciiAlphaNum(prev);
                else leftOk = true;
            }

            bool rightOk = (index + length == haystack.Length);
            if (!rightOk)
            {
                char next = haystack[index + length];
                if (IsCjkChar(last)) rightOk = !IsCjkChar(next);
                else if (IsAsciiAlphaNum(last)) rightOk = !IsAsciiAlphaNum(next);
                else rightOk = true;
            }

            return leftOk && rightOk;
        }

        private static int ScoreAliasMatch(string query, string alias, bool isExactTooltipSource)
        {
            if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(alias)) return 0;
            string q = query.Trim().ToLowerInvariant();
            string a = alias.Trim().ToLowerInvariant();
            if (a.Length < 2) return 0;

            // 1. Perfect Exact Match (highest authority!)
            if (q == a)
                return (isExactTooltipSource ? 1200 : 1050) + Math.Min(a.Length * 10, 120);

            // 2. Query contains Alias (e.g. query="企业微信: 梁宇恒", alias="企业微信" OR query="Steam - 正在同步", alias="Steam")
            int idx = q.IndexOf(a, StringComparison.Ordinal);
            if (idx >= 0)
            {
                bool cleanBounds = HasCleanBoundary(q, idx, a.Length);
                // Short aliases (<= 2 chars like "微信" or "QQ") MUST respect word/CJK boundaries!
                // Prevents "微信" hijacking "企业微信"/"微信输入法" and "QQ" hijacking "QQ音乐"/"QQ浏览器"!
                if (a.Length <= 2 && !cleanBounds) return 0;

                if (idx == 0 && cleanBounds)
                    return (isExactTooltipSource ? 980 : 900) + a.Length * 18;
                if (cleanBounds)
                    return (isExactTooltipSource ? 820 : 760) + a.Length * 16;
                // Partial non-boundary match only allowed for >= 4 char distinctive tokens (e.g. "translucenttb", "wallpaper")
                if (a.Length >= 4)
                    return 420 + a.Length * 12;
                return 0;
            }

            // 3. Alias contains Query (e.g. query="G HUB", alias="Logitech G HUB" OR query="Wallpaper", alias="Wallpaper Engine")
            if (q.Length >= 3)
            {
                int rIdx = a.IndexOf(q, StringComparison.Ordinal);
                if (rIdx >= 0)
                {
                    bool cleanBounds = HasCleanBoundary(a, rIdx, q.Length);
                    if (cleanBounds)
                    {
                        double coverage = (double)q.Length / Math.Max(1, a.Length);
                        return (int)(740 + coverage * 180 + q.Length * 10);
                    }
                }
            }

            return 0;
        }

        private static RealTrayItem BuildItemMetadata(string rawName, bool isOverflow, int index, List<TrayCandidate> candidates)
        {
            string firstLine = rawName.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? rawName;
            firstLine = firstLine.Trim();
            string headToken = ExtractHeadToken(firstLine);
            if (string.IsNullOrEmpty(headToken)) headToken = firstLine;
            string lower = rawName.ToLowerInvariant();

            var item = new RealTrayItem
            {
                RawName = rawName,
                MatchKey = headToken.Length > 14 ? headToken.Substring(0, 14) : headToken,
                DisplayName = headToken.Length > 14 ? headToken.Substring(0, 14) : headToken,
                IsOverflow = isOverflow,
                Index = index
            };

            // Layer 1: Native Windows OS system tray icons & intentional Fluent monochrome glyphs
            if (lower.Contains("twinkle tray"))
            {
                item.DisplayName = "Twinkle Tray";
                item.MatchKey = "Twinkle Tray";
                item.BadgeGlyph = "\uE706";
                item.BadgeColorA = Color.FromRgb(234, 152, 16);
                item.BadgeColorB = Color.FromRgb(217, 119, 6);
                return item;
            }
            if (lower.Contains("蓝牙") || lower.Contains("bluetooth"))
            {
                item.DisplayName = L10n.T("cc_bt");
                item.MatchKey = "蓝牙";
                item.BadgeGlyph = "\uE702";
                item.BadgeColorA = Color.FromRgb(0, 103, 192);
                item.BadgeColorB = Color.FromRgb(0, 120, 212);
                return item;
            }
            if (lower.Contains("手机连接") || lower.Contains("phone link"))
            {
                item.DisplayName = L10n.T("tray_phonelink");
                item.MatchKey = "手机连接";
                item.BadgeGlyph = "\uE8EA";
                item.BadgeColorA = Color.FromRgb(79, 98, 128);
                item.BadgeColorB = Color.FromRgb(51, 65, 85);
                return item;
            }
            if (lower.Contains("安全删除硬件") || lower.Contains("safely remove") || lower.Contains("eject"))
            {
                item.DisplayName = L10n.T("tray_eject");
                item.MatchKey = "安全删除";
                item.BadgeGlyph = "\uE88E";
                item.BadgeColorA = Color.FromRgb(20, 184, 166);
                item.BadgeColorB = Color.FromRgb(15, 118, 110);
                return item;
            }
            if (lower.Contains("windows 安全") || lower.Contains("windows security"))
            {
                item.DisplayName = L10n.T("tray_security");
                item.MatchKey = "安全";
                item.BadgeGlyph = "\uEA18";
                item.BadgeColorA = Color.FromRgb(16, 185, 129);
                item.BadgeColorB = Color.FromRgb(5, 150, 105);
                return item;
            }

            // Special compound-tooltip disambiguation: Chrome running Gemini PWA notification icon
            if (lower.Contains("chrome") && lower.Contains("gemini"))
            {
                foreach (var c in candidates)
                {
                    if (Path.GetFileNameWithoutExtension(c.ExePath ?? "").Equals("chrome", StringComparison.OrdinalIgnoreCase))
                    {
                        item.DisplayName = "Chrome";
                        item.MatchKey = "Chrome";
                        item.ExePath = c.ExePath;
                        return item;
                    }
                }
            }

            // Layer 2: Universal Multi-Signal Specificity Scoring across ALL local PC candidates!
            TrayCandidate bestCand = null;
            int bestScore = 0;

            foreach (var cand in candidates)
            {
                int candBest = 0;

                foreach (var tt in cand.ExactTooltips)
                {
                    int s1 = ScoreAliasMatch(rawName, tt, true);
                    int s2 = ScoreAliasMatch(firstLine, tt, true);
                    int s3 = ScoreAliasMatch(headToken, tt, true);
                    int s = Math.Max(s1, Math.Max(s2, s3));
                    if (s > candBest) candBest = s;
                }

                foreach (var al in cand.Aliases)
                {
                    int s1 = ScoreAliasMatch(headToken, al, false);
                    int s2 = ScoreAliasMatch(firstLine, al, false);
                    int s3 = (firstLine != rawName) ? ScoreAliasMatch(rawName, al, false) : 0;
                    // Prefer headToken/firstLine matches over deep multi-line body text
                    int s = Math.Max(s1, Math.Max(s2, s3 > 0 ? s3 - 60 : 0));
                    if (s > candBest) candBest = s;
                }

                if (candBest <= 0) continue;

                // Contextual tie-breakers: running process + official NotifyIconSettings entry + direct .exe over .lnk
                if (cand.IsRunning) candBest += 120;
                if (cand.FromNotifyReg) candBest += 80;
                if ((cand.ExePath ?? "").EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) candBest += 25;

                if (candBest > bestScore)
                {
                    bestScore = candBest;
                    bestCand = cand;
                }
            }

            if (bestCand != null && bestScore >= 420)
            {
                item.ExePath = Native.ResolveBestIconExe(bestCand.ExePath);
                if (!string.IsNullOrEmpty(bestCand.PreferredDisplayName))
                    item.DisplayName = bestCand.PreferredDisplayName;
                if (!string.IsNullOrEmpty(headToken))
                    item.MatchKey = headToken.Length > 14 ? headToken.Substring(0, 14) : headToken;
                return item;
            }

            // Layer 3: Graceful fallback glyphs for known driver/vendor tray tools if no EXE matched
            if (lower.Contains("nvidia"))
            {
                item.DisplayName = "NVIDIA";
                item.BadgeGlyph = "\uE7F4";
                item.BadgeColorA = Color.FromRgb(118, 185, 0);
                item.BadgeColorB = Color.FromRgb(77, 124, 15);
            }
            else if (lower.Contains("英特尔") || lower.Contains("intel"))
            {
                item.DisplayName = L10n.T("tray_intel");
                item.BadgeGlyph = "\uE950";
                item.BadgeColorA = Color.FromRgb(0, 104, 181);
                item.BadgeColorB = Color.FromRgb(0, 104, 181);
            }

            return item;
        }
    }
}
