using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LucDockApp
{
    public static class DiagLog
    {
        private const int RingCapacity = 128;
        private const long MaxLogFileBytes = 131072; // 128 KB hard cap
        private static readonly object _sync = new object();
        private static readonly string[] _ring = new string[RingCapacity];
        private static readonly Dictionary<string, long> _throttleTicks = new Dictionary<string, long>(StringComparer.Ordinal);
        private static int _writeIdx;
        private static int _count;
        private static bool _diskEnabled = true;

        public static bool DiskLoggingEnabled
        {
            get { return _diskEnabled; }
            set { _diskEnabled = value; }
        }

        public static void ClearMemory()
        {
            lock (_sync)
            {
                Array.Clear(_ring, 0, _ring.Length);
                _throttleTicks.Clear();
                _writeIdx = 0;
                _count = 0;
            }
        }

        public static string[] GetRecentEntries()
        {
            lock (_sync)
            {
                string[] res = new string[_count];
                int start = (_writeIdx - _count + RingCapacity) % RingCapacity;
                for (int i = 0; i < _count; i++)
                {
                    res[i] = _ring[(start + i) % RingCapacity];
                }
                return res;
            }
        }

        public static void Warn(string tag, string message)
        {
            Record("WARN", tag, message, false);
        }

        public static void Error(string tag, string message)
        {
            Record("ERR", tag, message ?? "", true);
        }

        public static void Error(string tag, Exception ex)
        {
            if (ex == null) return;
            string msg = ex.GetType().Name + ": " + (ex.Message ?? "");
            Record("ERR", tag, msg, true);
        }

        public static void Error(string tag, string message, Exception ex)
        {
            string suffix = ex != null ? (" (" + ex.GetType().Name + ": " + (ex.Message ?? "") + ")") : "";
            Record("ERR", tag, (message ?? "") + suffix, true);
        }

        private static void Record(string level, string tag, string message, bool persistToDisk)
        {
            try
            {
                string cleanTag = string.IsNullOrEmpty(tag) ? "Core" : tag;
                string cleanMsg = (message ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (cleanMsg.Length > 260) cleanMsg = cleanMsg.Substring(0, 260) + "...";

                string dedupKey = level + "|" + cleanTag + "|" + cleanMsg;
                long nowTicks = Stopwatch.GetTimestamp();
                long minGap = Stopwatch.Frequency * 15; // 15s dedup window for disk writes
                bool allowDisk = persistToDisk && _diskEnabled;
                string line;

                lock (_sync)
                {
                    line = string.Format("{0} [{1}] [{2}] {3}",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"), level, cleanTag, cleanMsg);
                    _ring[_writeIdx] = line;
                    _writeIdx = (_writeIdx + 1) % RingCapacity;
                    if (_count < RingCapacity) _count++;

                    if (allowDisk)
                    {
                        long lastTicks;
                        if (_throttleTicks.TryGetValue(dedupKey, out lastTicks) && (nowTicks - lastTicks) < minGap)
                        {
                            allowDisk = false;
                        }
                        else
                        {
                            if (_throttleTicks.Count > 256) _throttleTicks.Clear();
                            _throttleTicks[dedupKey] = nowTicks;
                        }
                    }

                    if (allowDisk)
                    {
                        try
                        {
                            string logPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lucdock_diag.log");
                            FileInfo fi = new FileInfo(logPath);
                            if (fi.Exists && fi.Length >= MaxLogFileBytes)
                            {
                                string oldPath = logPath + ".old";
                                if (File.Exists(oldPath)) File.Delete(oldPath);
                                File.Move(logPath, oldPath);
                            }
                            File.AppendAllText(logPath, line + "\r\n", Encoding.UTF8);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }
    }

    public static class FrozenBrushCache
    {
        private const int MaxEntries = 1024;
        private static readonly object _sync = new object();
        private static readonly Dictionary<uint, SolidColorBrush> _cache = new Dictionary<uint, SolidColorBrush>(256);

        public static int Count
        {
            get { lock (_sync) { return _cache.Count; } }
        }

        public static SolidColorBrush Get(Color c)
        {
            uint key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            lock (_sync)
            {
                SolidColorBrush hit;
                if (_cache.TryGetValue(key, out hit)) return hit;
            }
            var br = new SolidColorBrush(c);
            br.Freeze();
            lock (_sync)
            {
                SolidColorBrush existing;
                if (_cache.TryGetValue(key, out existing)) return existing;
                if (_cache.Count >= MaxEntries) _cache.Clear();
                _cache[key] = br;
            }
            return br;
        }
    }

    public class AppEntry
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string Category { get; set; }
        public string Icon { get; set; }
    }

    public class AppsConfig
    {
        public List<AppEntry> Dock { get; set; }
        public List<AppEntry> Apps { get; set; }
        public List<string> HiddenApps { get; set; }

        public static string GetAppHideKey(AppEntry app)
        {
            if (app == null) return "";
            if (!string.IsNullOrWhiteSpace(app.Path)) return app.Path.Trim();
            return (app.Name ?? "").Trim();
        }

        public bool IsAppHidden(AppEntry app)
        {
            if (app == null || HiddenApps == null || HiddenApps.Count == 0) return false;
            string pKey = (app.Path ?? "").Trim();
            string nKey = (app.Name ?? "").Trim();
            for (int i = 0; i < HiddenApps.Count; i++)
            {
                string h = HiddenApps[i];
                if (string.IsNullOrEmpty(h)) continue;
                if (!string.IsNullOrEmpty(pKey) && string.Equals(h, pKey, StringComparison.OrdinalIgnoreCase)) return true;
                if (!string.IsNullOrEmpty(nKey) && string.Equals(h, nKey, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public bool HideApp(AppEntry app)
        {
            string key = GetAppHideKey(app);
            if (string.IsNullOrEmpty(key)) return false;
            if (HiddenApps == null) HiddenApps = new List<string>();
            if (IsAppHidden(app)) return false;
            HiddenApps.Add(key);
            return true;
        }

        public bool UnhideApp(AppEntry app)
        {
            if (app == null || HiddenApps == null || HiddenApps.Count == 0) return false;
            string pKey = (app.Path ?? "").Trim();
            string nKey = (app.Name ?? "").Trim();
            int removed = HiddenApps.RemoveAll(h =>
                !string.IsNullOrEmpty(h) && (
                    (!string.IsNullOrEmpty(pKey) && string.Equals(h, pKey, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(nKey) && string.Equals(h, nKey, StringComparison.OrdinalIgnoreCase))));
            return removed > 0;
        }

        public bool UnhideAllApps()
        {
            if (HiddenApps == null || HiddenApps.Count == 0) return false;
            HiddenApps.Clear();
            return true;
        }

        public static AppsConfig CreatePortableDefault()
        {
            var dock = new List<AppEntry>
            {
                new AppEntry { Name = "此电脑",     Path = "shell:MyComputerFolder", Category = "系统应用", Icon = @"icons\thispc.png" },
                new AppEntry { Name = "Edge",       Path = "msedge.exe",             Category = "浏览器",   Icon = null },
                new AppEntry { Name = "系统设置",   Path = "ms-settings:",           Category = "系统应用", Icon = @"icons\settings.png" },
                new AppEntry { Name = "终端",       Path = "wt.exe",                 Category = "系统应用", Icon = @"icons\terminal.png" },
                new AppEntry { Name = "任务管理器", Path = "taskmgr.exe",            Category = "系统应用", Icon = @"icons\taskmgr.png" },
                new AppEntry { Name = "计算器",     Path = "calc.exe",               Category = "系统应用", Icon = @"icons\calculator.png" },
                new AppEntry { Name = "记事本",     Path = "notepad.exe",            Category = "系统应用", Icon = @"icons\notepad.png" },
                new AppEntry { Name = "控制面板",   Path = "control.exe",            Category = "系统应用", Icon = @"icons\controlpanel.png" },
                new AppEntry { Name = "自定义中心", Path = "lucdock:settings",       Category = "系统应用", Icon = @"icons\customizer.png" },
                new AppEntry { Name = "回收站",     Path = "shell:RecycleBinFolder", Category = "系统应用", Icon = @"icons\recyclebin.png" }
            };
            var apps = new List<AppEntry>(dock.Count);
            for (int i = 0; i < dock.Count; i++)
            {
                var src = dock[i];
                apps.Add(new AppEntry { Name = src.Name, Path = src.Path, Category = src.Category, Icon = src.Icon });
            }
            return new AppsConfig { Dock = dock, Apps = apps, HiddenApps = new List<string>() };
        }

        private static string TryRemapMissingPath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return null;
            string p = rawPath.Trim();
            // Protocol URIs, virtual shell targets, and bare PATH commands remain valid across all PCs
            if (p.IndexOf(':') > 1 || (!p.Contains("\\") && !p.Contains("/")))
                return p;
            if (File.Exists(p) || Directory.Exists(p))
                return p;

            // Rooted local path missing on this PC (e.g. C:\Users\<OldUser>\Desktop\Foo.lnk): attempt local user remap
            try
            {
                string fileName = System.IO.Path.GetFileName(p);
                if (!string.IsNullOrEmpty(fileName))
                {
                    string[] probeRoots =
                    {
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs")
                    };
                    for (int i = 0; i < probeRoots.Length; i++)
                    {
                        string root = probeRoots[i];
                        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                        string direct = System.IO.Path.Combine(root, fileName);
                        if (File.Exists(direct)) return direct;
                        try
                        {
                            string[] hits = Directory.GetFiles(root, fileName, SearchOption.AllDirectories);
                            if (hits != null && hits.Length > 0) return hits[0];
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return null;
        }

        private static bool IsBuiltinSystemApp(AppEntry it)
        {
            if (it == null) return false;
            string p = (it.Path ?? "").Trim().ToLowerInvariant();
            string n = (it.Name ?? "").Trim();
            if (p == "shell:mycomputerfolder" || p == "shell:recyclebinfolder" ||
                p.StartsWith("ms-settings:") || p == "lucdock:settings" || p == "macdock:settings" ||
                p == "control.exe" || p.EndsWith("\\control.exe") ||
                p == "taskmgr.exe" || p.EndsWith("\\taskmgr.exe") ||
                p == "wt.exe" || p.EndsWith("\\wt.exe") ||
                p == "calc.exe" || p.EndsWith("\\calc.exe") ||
                p == "notepad.exe" || p.EndsWith("\\notepad.exe"))
                return true;
            return n == "此电脑" || n == "系统设置" || n == "控制面板" || n == "任务管理器" ||
                   n == "终端" || n == "计算器" || n == "记事本" || n == "自定义中心" || n == "回收站";
        }

        private static bool IsRedundantExplorerShortcut(AppEntry it)
        {
            if (it == null) return false;
            string p = (it.Path ?? "").Trim();
            if (p.Equals("shell:MyComputerFolder", StringComparison.OrdinalIgnoreCase)) return false;
            string pLow = p.ToLowerInvariant();
            string nLow = (it.Name ?? "").Trim().ToLowerInvariant();
            if (nLow == "file explorer" || nLow == "文件资源管理器" || nLow == "windows explorer")
                return true;
            if (pLow.EndsWith(@"\file explorer.lnk") || pLow.EndsWith(@"\文件资源管理器.lnk") ||
                pLow.EndsWith(@"\system tools\computer.lnk") || pLow.EndsWith(@"\explorer.exe"))
                return true;
            return false;
        }

        private static List<AppEntry> SanitizeList(List<AppEntry> list, out bool changed)
        {
            changed = false;
            var clean = new List<AppEntry>();
            if (list == null) { changed = true; return clean; }

            bool hasThisPc = false;
            for (int i = 0; i < list.Count; i++)
            {
                var x = list[i];
                if (x != null && !string.IsNullOrEmpty(x.Path) &&
                    x.Path.Trim().Equals("shell:MyComputerFolder", StringComparison.OrdinalIgnoreCase))
                {
                    hasThisPc = true;
                    break;
                }
            }

            for (int i = 0; i < list.Count; i++)
            {
                var it = list[i];
                if (it == null || string.IsNullOrWhiteSpace(it.Path)) { changed = true; continue; }
                if (hasThisPc && IsRedundantExplorerShortcut(it))
                {
                    changed = true;
                    continue;
                }
                string healed = TryRemapMissingPath(it.Path);
                if (!string.IsNullOrEmpty(healed) && !string.Equals(healed, it.Path, StringComparison.Ordinal))
                {
                    it.Path = healed;
                    changed = true;
                }
                if (IsBuiltinSystemApp(it) && !string.Equals(it.Category, "系统应用", StringComparison.Ordinal))
                {
                    it.Category = "系统应用";
                    changed = true;
                }
                clean.Add(it);
            }
            return clean;
        }

        public static AppsConfig LoadOrHeal(string jsonPath)
        {
            AppsConfig cfg = null;
            bool needSave = false;
            if (!string.IsNullOrEmpty(jsonPath) && File.Exists(jsonPath))
            {
                try
                {
                    var ser = new JavaScriptSerializer();
                    cfg = ser.Deserialize<AppsConfig>(File.ReadAllText(jsonPath, Encoding.UTF8));
                }
                catch (Exception ex)
                {
                    DiagLog.Error("AppsConfig.Load", jsonPath, ex);
                    try
                    {
                        string bak = jsonPath + ".corrupt." + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".bak";
                        File.Copy(jsonPath, bak, true);
                    }
                    catch { }
                    cfg = null;
                }
            }

            if (cfg == null)
            {
                cfg = CreatePortableDefault();
                needSave = true;
            }
            else
            {
                bool dChanged, aChanged;
                cfg.Dock = SanitizeList(cfg.Dock, out dChanged);
                cfg.Apps = SanitizeList(cfg.Apps, out aChanged);
                if (dChanged || aChanged) needSave = true;
                if (cfg.Dock.Count == 0)
                {
                    cfg.Dock = CreatePortableDefault().Dock;
                    needSave = true;
                }
                if (cfg.Apps.Count == 0)
                {
                    cfg.Apps = CreatePortableDefault().Apps;
                    needSave = true;
                }
                if (cfg.HiddenApps == null)
                    cfg.HiddenApps = new List<string>();
            }

            if (needSave && !string.IsNullOrEmpty(jsonPath))
            {
                try
                {
                    string dir = System.IO.Path.GetDirectoryName(jsonPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    var ser = new JavaScriptSerializer();
                    string tmp = jsonPath + "." + Process.GetCurrentProcess().Id + ".tmp";
                    File.WriteAllText(tmp, ser.Serialize(cfg), Encoding.UTF8);
                    File.Copy(tmp, jsonPath, true);
                    try { File.Delete(tmp); } catch { }
                }
                catch (Exception ex) { DiagLog.Error("AppsConfig.SaveHealed", jsonPath, ex); }
            }
            return cfg;
        }
    }

    public class WindowInfo
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string ProcessName;
        public string ExePath;
        public string PackageFamilyName;
        public string Title;
        public string ClassName;
        public bool IsMinimized;
        public bool IsControlPanel;
    }

    public class DynamicAppGroup
    {
        public string Key;
        public string Name;
        public string ExePath;
        public List<IntPtr> Hwnds = new List<IntPtr>();
        public IntPtr IconHwnd;
    }

    internal static class Native
    {
        public const int SW_HIDE = 0;
        public const int SW_SHOWMAXIMIZED = 3;
        public const int SW_SHOWNOACTIVATE = 4;
        public const int SW_SHOW = 5;
        public const int SW_MINIMIZE = 6;
        public const int SW_SHOWMINNOACTIVE = 7;
        public const int SW_RESTORE = 9;

        public const int GWL_EXSTYLE = -20;
        public const int GWL_STYLE = -16;
        public const long WS_EX_TRANSPARENT = 0x00000020L;
        public const long WS_EX_TOOLWINDOW = 0x00000080L;
        public const long WS_EX_APPWINDOW = 0x00040000L;
        public const long WS_EX_LAYERED = 0x00080000L;
        public const long WS_EX_NOACTIVATE = 0x08000000L;
        public const uint LWA_ALPHA = 0x00000002;

        public const uint WM_CLOSE = 0x0010;
        public const uint WM_GETICON = 0x007F;
        public const int ICON_BIG = 1;
        public const int ICON_SMALL2 = 2;
        public const int GCLP_HICON = -14;

        public const uint GA_ROOTOWNER = 3;
        public const uint GW_OWNER = 4;
        public const uint MONITOR_DEFAULTTOPRIMARY = 1;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const int DWMWA_CLOAKED = 14;

        public const uint ABM_NEW = 0x00000000;
        public const uint ABM_REMOVE = 0x00000001;
        public const uint ABM_QUERYPOS = 0x00000002;
        public const uint ABM_SETPOS = 0x00000003;
        public const uint ABM_GETSTATE = 0x00000004;
        public const uint ABM_SETSTATE = 0x0000000A;
        public const uint ABE_TOP = 1;
        public const int ABS_AUTOHIDE = 0x1;
        public const int ABS_ALWAYSONTOP = 0x2;

        public const byte VK_LWIN = 0x5B;
        public const byte VK_SPACE = 0x20;
        public const byte VK_A = 0x41;
        public const byte VK_N = 0x4E;
        public const byte VK_S = 0x53;
        public const uint KEYEVENTF_KEYUP = 0x0002;

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        public static uint GetIdleInputMs()
        {
            try
            {
                var info = new LASTINPUTINFO();
                info.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
                if (!GetLastInputInfo(ref info)) return uint.MaxValue;
                return unchecked((uint)Environment.TickCount - info.dwTime);
            }
            catch { return uint.MaxValue; }
        }

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetLastActivePopup(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll")]
        public static extern ulong GetTickCount64();

        [DllImport("user32.dll")]
        public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int dwProcessId);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr BeginDeferWindowPos(int nNumWindows);

        [DllImport("user32.dll")]
        public static extern IntPtr DeferWindowPos(IntPtr hWinPosInfo, IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool EndDeferWindowPos(IntPtr hWinPosInfo);

        public static void ApplyExactZOrder(List<IntPtr> orderedTopToBottom)
        {
            if (orderedTopToBottom == null || orderedTopToBottom.Count < 2) return;
            var valid = new List<IntPtr>();
            for (int i = 0; i < orderedTopToBottom.Count; i++)
            {
                IntPtr h = orderedTopToBottom[i];
                if (h != IntPtr.Zero && IsWindow(h) && IsWindowVisible(h) && !IsIconic(h))
                    valid.Add(h);
            }
            if (valid.Count < 2) return;

            // SWP_NOSIZE (0x0001) | SWP_NOMOVE (0x0002) | SWP_NOACTIVATE (0x0010) | SWP_ASYNCWINDOWPOS (0x4000)
            // Pure non-blocking cross-process Z-order placement -> returns in <0.1ms with ZERO UI thread hitch!
            const uint asyncFlags = 0x0001 | 0x0002 | 0x0010 | 0x4000;
            IntPtr after = IntPtr.Zero; // HWND_TOP for valid[0]
            for (int i = 0; i < valid.Count; i++)
            {
                try { SetWindowPos(valid[i], after, 0, 0, 0, 0, asyncFlags); } catch { }
                after = valid[i];
            }
        }

        [DllImport("user32.dll")]
        public static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll")]
        public static extern int GetKeyboardLayoutList(int nBuff, [Out] IntPtr[] lpList);

        [DllImport("imm32.dll")]
        public static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll")]
        public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        [DllImport("user32.dll")]
        public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        public static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        public static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "GetClassLongPtr")]
        public static extern IntPtr GetClassLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetProp(IntPtr hWnd, string lpString);

        [DllImport("user32.dll")]
        public static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint crKey, out byte bAlpha, out uint dwFlags);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

        public static void SetDwmTransitionsDisabled(IntPtr hwnd, bool disabled)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
            try
            {
                int val = disabled ? 1 : 0;
                DwmSetWindowAttribute(hwnd, 3, ref val, Marshal.SizeOf(typeof(int))); // DWMWA_TRANSITIONS_FORCEDISABLED = 3
            }
            catch { }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetPackageFamilyName(IntPtr hProcess, ref uint packageFamilyNameLength, StringBuilder packageFamilyName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetPackagesByPackageFamily(string packageFamilyName, ref uint count, [Out] IntPtr[] packageFullNames, ref uint bufferLength, [Out] char[] buffer);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetPackagePathByFullName(string packageFullName, ref uint pathLength, StringBuilder path);

        public static string ExtractPackageFamilyNameFromPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            if (!path.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)) return "";
            string aumid = path.Substring(@"shell:AppsFolder\".Length).Trim();
            int bang = aumid.IndexOf('!');
            return bang > 0 ? aumid.Substring(0, bang).Trim() : "";
        }

        public static string GetProcessPackageFamilyName(uint pid)
        {
            if (pid == 0) return "";
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return "";
            try
            {
                uint len = 256;
                var sb = new StringBuilder(256);
                if (GetPackageFamilyName(hProc, ref len, sb) == 0 && sb.Length > 0)
                    return sb.ToString().Trim();
            }
            catch { }
            finally { CloseHandle(hProc); }
            return "";
        }

        private static readonly Dictionary<string, BitmapSource> _pfnIconCache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        private static int ScorePackageIconVariant(string filePath, string requiredStem, int sourceBonus)
        {
            string fn = (System.IO.Path.GetFileName(filePath) ?? "").ToLowerInvariant();
            string dirLow = (System.IO.Path.GetDirectoryName(filePath) ?? "").ToLowerInvariant();
            if (fn.Contains("contrast") || dirLow.Contains("contrast-") || fn.Contains("splash") || fn.Contains("wide310") || fn.Contains("badge"))
                return -1;

            if (!string.IsNullOrEmpty(requiredStem))
            {
                string reqLow = requiredStem.ToLowerInvariant();
                string noExt = (System.IO.Path.GetFileNameWithoutExtension(filePath) ?? "").ToLowerInvariant();
                bool matchesStem = noExt == reqLow || noExt.StartsWith(reqLow + ".") || noExt.StartsWith(reqLow + "_");
                if (!matchesStem) return -1;
            }
            else
            {
                bool looksLikeIcon = fn.Contains("targetsize") || fn.Contains("applist") || fn.Contains("44x44") ||
                                     fn.Contains("150x150") || fn.Contains("storelogo") || fn.Contains("logo") ||
                                     fn.Contains("appicon") || fn.Contains("icon");
                if (!looksLikeIcon) return -1;
            }

            int sc = sourceBonus;
            if (fn.Contains("targetsize-256")) sc += 1000;
            else if (fn.Contains("targetsize-96") || fn.Contains("targetsize-80") || fn.Contains("targetsize-72")) sc += 910;
            else if (fn.Contains("targetsize-64") || fn.Contains("targetsize-60") || fn.Contains("targetsize-56") || fn.Contains("targetsize-48")) sc += 860;
            else if (fn.Contains("scale-400") || dirLow.Contains("scale-400")) sc += 830;
            else if (fn.Contains("scale-200") || dirLow.Contains("scale-200")) sc += 780;
            else if (fn.Contains("scale-150") || dirLow.Contains("scale-150")) sc += 740;
            else if (fn.Contains("targetsize-")) sc += 620;
            else sc += 700; // exact un-qualified high-res logo file

            // On Windows 11 frosted glass, altform-lightunplated / altform-unplated gives the crispest transparent icon!
            if (fn.Contains("lightunplated")) sc += 90;
            else if (fn.Contains("unplated")) sc += 65;
            else if (fn.Contains("theme-light")) sc += 30;
            return sc;
        }

        private static string TryResolveManifestDeclaredLogo(string pkgRoot, out string firstAppId)
        {
            firstAppId = null;
            string manifestPath = System.IO.Path.Combine(pkgRoot, "AppxManifest.xml");
            if (!File.Exists(manifestPath)) return null;

            var declared = new List<Tuple<string, int>>();
            try
            {
                var doc = new System.Xml.XmlDocument();
                doc.Load(manifestPath);

                // Extract first Application Id (used for Stage C Shell PRI fallback shell:AppsFolder\<PFN>!<AppId>)
                var appNodes = doc.GetElementsByTagName("Application");
                if (appNodes != null && appNodes.Count > 0 && appNodes[0].Attributes != null && appNodes[0].Attributes["Id"] != null)
                    firstAppId = (appNodes[0].Attributes["Id"].Value ?? "").Trim();

                // Authoritative Taskbar icon: VisualElements/@Square44x44Logo (+300), Square150x150Logo (+180), Properties/Logo (+100)
                foreach (System.Xml.XmlNode node in doc.SelectNodes("//*"))
                {
                    if (node == null) continue;
                    string ln = (node.LocalName ?? "").ToLowerInvariant();
                    if (ln == "visualelements" && node.Attributes != null)
                    {
                        var a44 = node.Attributes["Square44x44Logo"];
                        if (a44 != null && !string.IsNullOrWhiteSpace(a44.Value)) declared.Add(Tuple.Create(a44.Value.Trim(), 300));
                        var a150 = node.Attributes["Square150x150Logo"];
                        if (a150 != null && !string.IsNullOrWhiteSpace(a150.Value)) declared.Add(Tuple.Create(a150.Value.Trim(), 180));
                    }
                    else if (ln == "logo" && !string.IsNullOrWhiteSpace(node.InnerText))
                    {
                        declared.Add(Tuple.Create(node.InnerText.Trim(), 100));
                    }
                }
            }
            catch { }

            string bestPng = null;
            int bestScore = -1;

            foreach (var dec in declared)
            {
                string rel = (dec.Item1 ?? "").Replace('/', '\\').TrimStart('\\');
                if (string.IsNullOrEmpty(rel) || rel.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) continue;
                string fullDeclared = System.IO.Path.Combine(pkgRoot, rel);
                string folder = System.IO.Path.GetDirectoryName(fullDeclared);
                string stem = System.IO.Path.GetFileNameWithoutExtension(fullDeclared);
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder) || string.IsNullOrEmpty(stem)) continue;

                try
                {
                    // Search both the exact declared subfolder (e.g. Assets\Retail\) and any scale/theme subfolders inside it!
                    var files = Directory.GetFiles(folder, "*.png", SearchOption.AllDirectories);
                    foreach (var f in files)
                    {
                        int sc = ScorePackageIconVariant(f, stem, dec.Item2);
                        if (sc > bestScore) { bestScore = sc; bestPng = f; }
                    }
                }
                catch { }
            }
            return bestPng;
        }

        private static BitmapSource TryExtractShellPriIcon(string pfn, string appId)
        {
            if (string.IsNullOrEmpty(pfn) || string.IsNullOrEmpty(appId)) return null;
            try
            {
                string aumidPath = @"shell:AppsFolder\" + pfn + "!" + appId;
                Guid iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
                IShellItemImageFactory factory;
                int hr = SHCreateItemFromParsingName(aumidPath, IntPtr.Zero, ref iid, out factory);
                if (hr == 0 && factory != null)
                {
                    try
                    {
                        IntPtr hBitmap;
                        hr = factory.GetImage(new SIZE(256, 256), SIIGBF.RESIZETOFIT | SIIGBF.BIGGERSIZEOK, out hBitmap);
                        if (hr == 0 && hBitmap != IntPtr.Zero)
                        {
                            try
                            {
                                var src = Imaging.CreateBitmapSourceFromHBitmap(
                                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                                src.Freeze();
                                return src;
                            }
                            finally { DeleteObject(hBitmap); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(factory); }
                }
            }
            catch { }
            return null;
        }

        public static BitmapSource TryLoadUwpPackageHighResIconFromDir(string pkgRoot, string knownPfn = null)
        {
            if (string.IsNullOrWhiteSpace(pkgRoot) || !Directory.Exists(pkgRoot)) return null;
            string cacheKey = "dir:" + pkgRoot.Trim().ToLowerInvariant();
            lock (_pfnIconCache)
            {
                BitmapSource cached;
                if (_pfnIconCache.TryGetValue(cacheKey, out cached)) return cached;
            }
            BitmapSource result = null;
            try
            {
                // Stage A: Authoritative AppxManifest.xml Square44x44Logo / Square150x150Logo / Logo resolution (handles nested Assets\Retail\ etc.!)
                string appId;
                string manifestBest = TryResolveManifestDeclaredLogo(pkgRoot, out appId);
                if (!string.IsNullOrEmpty(manifestBest))
                    result = LoadPngFrozen(manifestBest);

                // Stage B: Deep recursive package Assets/Images scan fallback (catches apps using ms-resource or nested folders!)
                if (result == null)
                {
                    string[] candidateDirs = { System.IO.Path.Combine(pkgRoot, "Assets"), System.IO.Path.Combine(pkgRoot, "Images"), pkgRoot };
                    string bestPng = null;
                    int bestScore = -1;
                    foreach (var dir in candidateDirs)
                    {
                        if (!Directory.Exists(dir)) continue;
                        string[] pngs = null;
                        try
                        {
                            var opt = string.Equals(dir, pkgRoot, StringComparison.OrdinalIgnoreCase)
                                ? SearchOption.TopDirectoryOnly
                                : SearchOption.AllDirectories;
                            pngs = Directory.GetFiles(dir, "*.png", opt);
                        }
                        catch { continue; }
                        foreach (var f in pngs)
                        {
                            int sc = ScorePackageIconVariant(f, null, 0);
                            if (sc > bestScore) { bestScore = sc; bestPng = f; }
                        }
                        if (bestPng != null && bestScore >= 800) break;
                    }
                    if (!string.IsNullOrEmpty(bestPng))
                        result = LoadPngFrozen(bestPng);
                }

                // Stage C: Native Windows Shell PRI extraction via shell:AppsFolder\<PFN>!<AppId> (for binary resources.pri-only apps!)
                if (result == null && !string.IsNullOrEmpty(knownPfn))
                    result = TryExtractShellPriIcon(knownPfn, !string.IsNullOrEmpty(appId) ? appId : "App");
            }
            catch { }
            lock (_pfnIconCache)
            {
                if (_pfnIconCache.Count > 512) _pfnIconCache.Clear();
                _pfnIconCache[cacheKey] = result;
            }
            return result;
        }

        public static BitmapSource TryLoadUwpPackageHighResIconFromExePath(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return null;
            int idx = exePath.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            int pkgStart = idx + @"\WindowsApps\".Length;
            int nextSlash = exePath.IndexOf('\\', pkgStart);
            if (nextSlash <= pkgStart) return null;
            string pkgRoot = exePath.Substring(0, nextSlash);
            // Derive PFN guess from WindowsApps folder name (Name_Version_Arch_Res_PublisherId -> Name_PublisherId)
            string folderName = System.IO.Path.GetFileName(pkgRoot) ?? "";
            string[] parts = folderName.Split('_');
            string pfnGuess = parts.Length >= 2 ? (parts[0] + "_" + parts[parts.Length - 1]) : null;
            return TryLoadUwpPackageHighResIconFromDir(pkgRoot, pfnGuess);
        }

        public static BitmapSource TryLoadUwpPackageHighResIcon(string appsFolderPath)
        {
            string pfn = ExtractPackageFamilyNameFromPath(appsFolderPath);
            return string.IsNullOrEmpty(pfn) ? null : TryLoadUwpPackageHighResIconByPfn(pfn);
        }

        public static BitmapSource TryLoadUwpPackageHighResIconByPfn(string pfn)
        {
            if (string.IsNullOrWhiteSpace(pfn)) return null;
            lock (_pfnIconCache)
            {
                BitmapSource cached;
                if (_pfnIconCache.TryGetValue(pfn, out cached)) return cached;
            }
            BitmapSource result = null;
            try
            {
                uint count = 0, bufLen = 0;
                int rc = GetPackagesByPackageFamily(pfn, ref count, null, ref bufLen, null);
                if (rc == 122 && count > 0 && bufLen > 0)
                {
                    var ptrs = new IntPtr[count];
                    var buf = new char[bufLen];
                    if (GetPackagesByPackageFamily(pfn, ref count, ptrs, ref bufLen, buf) == 0 && count > 0 && ptrs[0] != IntPtr.Zero)
                    {
                        string fullName = Marshal.PtrToStringUni(ptrs[0]);
                        uint pathLen = 0;
                        if (!string.IsNullOrEmpty(fullName) && GetPackagePathByFullName(fullName, ref pathLen, null) == 122 && pathLen > 0)
                        {
                            var sbPath = new StringBuilder((int)pathLen + 2);
                            if (GetPackagePathByFullName(fullName, ref pathLen, sbPath) == 0)
                                result = TryLoadUwpPackageHighResIconFromDir(sbPath.ToString().Trim(), pfn);
                        }
                    }
                }
            }
            catch { }
            lock (_pfnIconCache)
            {
                if (_pfnIconCache.Count > 512) _pfnIconCache.Clear();
                _pfnIconCache[pfn] = result;
            }
            return result;
        }

        public static bool HasEmbeddedExeIcon(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return false;
            if (!exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return true;
            IntPtr[] h = new IntPtr[1];
            try
            {
                uint[] id = new uint[1];
                uint count = PrivateExtractIcons(exePath, 0, 128, 128, h, id, 1, 0);
                if (count != uint.MaxValue && count > 0 && h[0] != IntPtr.Zero)
                {
                    return true;
                }
            }
            catch { }
            finally
            {
                if (h[0] != IntPtr.Zero)
                {
                    try { DestroyIcon(h[0]); } catch { }
                }
            }
            return false;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        public static void DisposeProcesses(Process[] procs)
        {
            if (procs == null) return;
            for (int i = 0; i < procs.Length; i++)
            {
                if (procs[i] != null)
                {
                    try { procs[i].Dispose(); } catch { }
                }
            }
        }

        public static bool AnyProcessByName(string stem)
        {
            if (string.IsNullOrEmpty(stem)) return false;
            Process[] arr = null;
            try
            {
                arr = Process.GetProcessesByName(stem);
                return arr != null && arr.Length > 0;
            }
            catch { return false; }
            finally { DisposeProcesses(arr); }
        }

        public static bool IsProcessAliveFast(int pid)
        {
            if (pid <= 0) return false;
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
                if (hProc == IntPtr.Zero) return false;
                uint exitCode;
                if (GetExitCodeProcess(hProc, out exitCode))
                    return exitCode == 259u; // STILL_ACTIVE
                return false;
            }
            catch { return false; }
            finally
            {
                if (hProc != IntPtr.Zero) CloseHandle(hProc);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern uint SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        [StructLayout(LayoutKind.Sequential)]
        public struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        public const uint FO_DELETE = 0x0003;
        public const ushort FOF_ALLOWUNDO = 0x0040;
        public const ushort FOF_NOCONFIRMATION = 0x0010;

        public static bool IsRecycleBinPath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.Equals("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase);
        }

        public static long QueryRecycleBinCount()
        {
            try
            {
                var info = new SHQUERYRBINFO();
                info.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
                if (SHQueryRecycleBin(null, ref info) == 0)
                    return info.i64NumItems;
            }
            catch { }
            return 0;
        }

        public static void EmptyRecycleBinAsync(Action onDone)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { SHEmptyRecycleBin(IntPtr.Zero, null, 0); } catch { }
                if (onDone != null) onDone();
            });
        }

        public static void SendFilesToRecycleBinAsync(string[] files, Action onDone)
        {
            SendFilesToRecycleBinAsync(files, (ok, err) => { if (onDone != null) onDone(); });
        }

        public static void SendFilesToRecycleBinAsync(string[] files, Action<bool, string> onCompleted)
        {
            if (files == null || files.Length == 0)
            {
                if (onCompleted != null) onCompleted(true, null);
                return;
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok = false;
                string errMsg = null;
                try
                {
                    var op = new SHFILEOPSTRUCT();
                    op.hwnd = IntPtr.Zero;
                    op.wFunc = FO_DELETE;
                    op.pFrom = string.Join("\0", files) + "\0\0";
                    op.pTo = null;
                    op.fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION;
                    int res = SHFileOperation(ref op);
                    if (res == 0 && !op.fAnyOperationsAborted)
                    {
                        ok = true;
                    }
                    else
                    {
                        errMsg = op.fAnyOperationsAborted
                            ? "Recycle Bin operation was aborted."
                            : ("SHFileOperation failed with code 0x" + res.ToString("X"));
                        DiagLog.Error("SendFilesToRecycleBin", errMsg);
                    }
                }
                catch (Exception ex)
                {
                    errMsg = ex.Message;
                    DiagLog.Error("SendFilesToRecycleBin", ex);
                }
                if (onCompleted != null) onCompleted(ok, errMsg);
            });
        }

        private static BitmapSource _binEmptyBmp;
        private static BitmapSource _binFullBmp;

        public static BitmapSource GetRecycleBinIcon(bool isFull)
        {
            string iconDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons");
            if (isFull)
            {
                if (_binFullBmp == null)
                {
                    string p = System.IO.Path.Combine(iconDir, "recyclebin_full.png");
                    if (File.Exists(p)) _binFullBmp = LoadPngFrozen(p);
                }
                if (_binFullBmp != null) return _binFullBmp;
            }
            if (_binEmptyBmp == null)
            {
                string p = System.IO.Path.Combine(iconDir, "recyclebin.png");
                if (File.Exists(p)) _binEmptyBmp = LoadPngFrozen(p);
            }
            return _binEmptyBmp;
        }

        private static BitmapSource LoadPngFrozen(string path)
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.UriSource = new Uri(path, UriKind.Absolute);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        [DllImport("shell32.dll")]
        public static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
        public const uint SPI_SETWORKAREA = 0x002F;
        public const uint SPIF_SENDCHANGE = 0x02;

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);
        public const int SM_CXSCREEN = 0;
        public const int SM_CYSCREEN = 1;

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint PrivateExtractIcons(string szFileName, int nIconIndex, int cxIcon, int cyIcon, IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("kernel32.dll")]
        public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll")]
        public static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

        [StructLayout(LayoutKind.Sequential)]
        public struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public int lParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE
        {
            public int cx;
            public int cy;
            public SIZE(int x, int y) { cx = x; cy = y; }
        }

        [Flags]
        public enum SIIGBF
        {
            RESIZETOFIT = 0x00,
            BIGGERSIZEOK = 0x01,
            MEMORYONLY = 0x02,
            ICONONLY = 0x04,
            THUMBNAILONLY = 0x08,
            INCACHEONLY = 0x10
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        public interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        public static extern int SHCreateItemFromParsingName(
            string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        public static void ApplyDockWindowStyles(IntPtr hwnd, bool clickThrough)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                long style = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
                style |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                if (clickThrough) style |= WS_EX_TRANSPARENT;
                else style &= ~WS_EX_TRANSPARENT;
                SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(style));
            }
            catch { }
        }

        public static void SendWinKey()
        {
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        public static void SendWinCombo(byte vk)
        {
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        public static void ForceForeground(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;

            if (!IsWindowVisible(hwnd))
                ShowWindowAsync(hwnd, SW_SHOW);

            if (IsIconic(hwnd))
            {
                ShowWindowAsync(hwnd, SW_RESTORE);
                ShowWindow(hwnd, SW_RESTORE);
                if (IsIconic(hwnd))
                    PostMessage(hwnd, 0x0112, new IntPtr(0xF120), IntPtr.Zero); // WM_SYSCOMMAND -> SC_RESTORE
            }

            IntPtr fg = GetForegroundWindow();
            uint curTid = GetCurrentThreadId();
            uint fgPid, targetPid;
            uint fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out fgPid) : 0;
            uint targetTid = GetWindowThreadProcessId(hwnd, out targetPid);

            bool attachedFg = false, attachedTarget = false;
            try
            {
                AllowSetForegroundWindow(-1);
                if (fgTid != 0 && fgTid != curTid)
                    attachedFg = AttachThreadInput(curTid, fgTid, true);
                if (targetTid != 0 && targetTid != curTid && targetTid != fgTid)
                    attachedTarget = AttachThreadInput(curTid, targetTid, true);

                // Ensure window rises cleanly in Z-order without blocking UI thread on cross-process repaints
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040 | 0x4000); // SWP_NOSIZE | SWP_NOMOVE | SWP_SHOWWINDOW | SWP_ASYNCWINDOWPOS
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attachedTarget) AttachThreadInput(curTid, targetTid, false);
                if (attachedFg) AttachThreadInput(curTid, fgTid, false);
            }
        }

        public static string GetProcessExePath(uint pid)
        {
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(512);
                uint size = (uint)sb.Capacity;
                if (QueryFullProcessImageName(hProc, 0, sb, ref size))
                    return sb.ToString();
            }
            catch { }
            finally { CloseHandle(hProc); }
            return "";
        }

        public static bool IsFullscreenOverlayExStyle(long exStyle, bool isZeroAlpha)
        {
            if (isZeroAlpha) return true;
            if ((exStyle & WS_EX_TRANSPARENT) != 0) return true;
            if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0) return true;
            return false;
        }

        public static bool IsNeverExclusiveFullscreenProcess(string procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return false;
            string p = procName.Trim().ToLowerInvariant();
            return p == "weixin" || p == "wechat" || p == "wechatappex" ||
                   p == "qq" || p == "wxwork" || p == "explorer" ||
                   p == "screenclippinghost" || p == "snippingtool" ||
                   p == "snipaste" || p == "pixpin" || p == "fscapture" ||
                   p == "sharex" || p == "flameshot";
        }

        public static bool IsWindowCloaked(IntPtr hwnd)
        {
            int cloaked = 0;
            int hr = DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, Marshal.SizeOf(typeof(int)));
            return hr == 0 && cloaked != 0;
        }

        public static bool IsAltTabWindow(IntPtr hwnd)
        {
            if (!IsWindowVisible(hwnd)) return false;
            if (IsWindowCloaked(hwnd)) return false;

            // Official Windows Shell taskbar exclusion property set by ITaskbarList::DeleteTab()
            // (used by Douyin, Electron/tray preload shells, Twinkle Tray, etc. when closed to tray)
            if (GetProp(hwnd, "ITaskList_Deleted") != IntPtr.Zero) return false;

            long ex = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOOLWINDOW) != 0) return false;

            // Reject completely transparent layered ghost windows (bAlpha == 0)
            if ((ex & WS_EX_LAYERED) != 0)
            {
                uint crKey, lwaFlags;
                byte alpha;
                if (GetLayeredWindowAttributes(hwnd, out crKey, out alpha, out lwaFlags) &&
                    (lwaFlags & LWA_ALPHA) != 0 && alpha == 0)
                    return false;
            }

            // Owner check: allow unowned windows or explicit WS_EX_APPWINDOW
            IntPtr owner = GetWindow(hwnd, GW_OWNER);
            if (owner != IntPtr.Zero && (ex & WS_EX_APPWINDOW) == 0) return false;

            if (GetWindowTextLength(hwnd) <= 0) return false;
            return true;
        }

        public static void SmartCloseWindowAsync(IntPtr hwnd, Action onDone)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            {
                if (onDone != null) onDone();
                return;
            }
            PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(350);
                try
                {
                    // If the app intercepted WM_CLOSE and stayed minimized as a tray ghost without hiding or calling DeleteTab, hide it cleanly.
                    // Never hides an active/unminimized window (e.g. one showing a "Save changes?" modal prompt).
                    if (IsWindow(hwnd) && IsWindowVisible(hwnd) &&
                        GetProp(hwnd, "ITaskList_Deleted") == IntPtr.Zero && IsIconic(hwnd))
                    {
                        ShowWindowAsync(hwnd, SW_HIDE);
                    }
                }
                catch { }
                if (onDone != null) onDone();
            });
        }

        [DllImport("user32.dll")]
        public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        // Universal helper-EXE icon upgrader: if a tray helper EXE (e.g. foo_tray.exe / foo_agent.exe)
        // has NO embedded icon resource, automatically look for the main app EXE in the same or parent folder!
        public static string ResolveBestIconExe(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return exePath;
            if (!exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return exePath;
            if (HasEmbeddedExeIcon(exePath))
                return exePath;

            try
            {
                // No embedded icon in helper EXE -> search sibling & parent folder for the main brand EXE
                string stem = (System.IO.Path.GetFileNameWithoutExtension(exePath) ?? "").ToLowerInvariant();
                string baseStem = stem
                    .Replace("_system_tray", "").Replace("_tray", "").Replace("tray", "")
                    .Replace("_agent", "").Replace("agent", "").Replace("_helper", "").Replace("helper", "")
                    .Trim('_', '-', ' ');

                string dir = System.IO.Path.GetDirectoryName(exePath);
                string parent = !string.IsNullOrEmpty(dir) ? System.IO.Path.GetDirectoryName(dir) : null;
                string[] searchDirs = { dir, parent };
                foreach (var sd in searchDirs)
                {
                    if (string.IsNullOrEmpty(sd) || !Directory.Exists(sd)) continue;
                    string fallbackWithIcon = null;
                    foreach (var cand in Directory.GetFiles(sd, "*.exe"))
                    {
                        if (cand.Equals(exePath, StringComparison.OrdinalIgnoreCase)) continue;
                        string cs = (System.IO.Path.GetFileNameWithoutExtension(cand) ?? "").ToLowerInvariant();
                        if (cs.Contains("unins") || cs.Contains("crash") || cs.Contains("update") || cs.Contains("setup")) continue;
                        if (HasEmbeddedExeIcon(cand))
                        {
                            if (!string.IsNullOrEmpty(baseStem) && baseStem.Length >= 2 &&
                                (cs == baseStem || cs.StartsWith(baseStem)))
                                return cand;
                            if (fallbackWithIcon == null) fallbackWithIcon = cand;
                        }
                    }
                    if (fallbackWithIcon != null) return fallbackWithIcon;
                }
            }
            catch { }
            return exePath;
        }

        private static readonly string[] ControlPanelMarkers = new[]
        {
            "控制面板", "控制台", "Control Panel", "コントロール パネル", "コントロールパネル",
            "제어판", "Panel de control", "Panneau de configuration", "Systemsteuerung",
            "Панель управления", "Painel de Controle"
        };

        private static bool ContainsControlPanelMarker(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < ControlPanelMarkers.Length; i++)
            {
                if (text.IndexOf(ControlPanelMarkers[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        public static bool IsControlPanelCabinetWindow(IntPtr hwnd, string title)
        {
            if (ContainsControlPanelMarker(title)) return true;
            if (hwnd == IntPtr.Zero) return false;
            bool found = false;
            try
            {
                var sbCls = new StringBuilder(64);
                var sbTxt = new StringBuilder(256);
                EnumChildWindows(hwnd, (ch, lp) =>
                {
                    sbCls.Clear();
                    if (GetClassName(ch, sbCls, sbCls.Capacity) > 0 &&
                        sbCls.ToString().Equals("ToolbarWindow32", StringComparison.Ordinal))
                    {
                        sbTxt.Clear();
                        if (GetWindowText(ch, sbTxt, sbTxt.Capacity) > 0 &&
                            ContainsControlPanelMarker(sbTxt.ToString()))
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

        public static BitmapSource GetIconFromWindowOrExe(IntPtr hwnd, string exePath, int size = 128, string appName = null)
        {
            // 0. Instant match for built-in Windows 11 UWP & system apps using our crisp 256x256 local icons!
            string n = (appName ?? "").Trim();
            string epLow = (exePath ?? "").Trim().ToLowerInvariant();
            string iconDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons");
            string mappedIcon = null;
            if (epLow == "control.exe" || epLow.EndsWith("\\control.exe") || ContainsControlPanelMarker(n))
                mappedIcon = "controlpanel.png";
            else if (n == "设置" || n.Equals("Settings", StringComparison.OrdinalIgnoreCase) || n.IndexOf("蓝牙", StringComparison.OrdinalIgnoreCase) >= 0)
                mappedIcon = "settings.png";
            else if (n == "计算器" || n.Equals("Calculator", StringComparison.OrdinalIgnoreCase))
                mappedIcon = "calculator.png";
            else if (n == "记事本" || n.Equals("Notepad", StringComparison.OrdinalIgnoreCase))
                mappedIcon = "notepad.png";
            else if (n == "终端" || n.IndexOf("Terminal", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("PowerShell", StringComparison.OrdinalIgnoreCase) >= 0)
                mappedIcon = "terminal.png";
            else if (n == "任务管理器" || n.IndexOf("Task Manager", StringComparison.OrdinalIgnoreCase) >= 0)
                mappedIcon = "taskmgr.png";
            else if (n == "文件资源管理器" || n == "此电脑")
                mappedIcon = "thispc.png";

            if (mappedIcon == null && hwnd != IntPtr.Zero &&
                (epLow.EndsWith("explorer.exe") || epLow.Length == 0))
            {
                try
                {
                    var wsb = new StringBuilder(128);
                    GetWindowText(hwnd, wsb, wsb.Capacity);
                    if (IsControlPanelCabinetWindow(hwnd, wsb.ToString()))
                        mappedIcon = "controlpanel.png";
                }
                catch { }
            }

            if (mappedIcon != null)
            {
                string p = System.IO.Path.Combine(iconDir, mappedIcon);
                if (File.Exists(p))
                {
                    var local = LoadPngFrozen(p);
                    if (local != null) return local;
                }
            }

            // 0b. For ANY packaged MSIX / WinUI 3 / Microsoft Store app (via live HWND PFN OR WindowsApps exePath — fixes System Tray too!),
            // extract its crisp 256x256 unplated manifest Assets icon FIRST so it NEVER falls back to a blank white EXE icon!
            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    uint wpid;
                    GetWindowThreadProcessId(hwnd, out wpid);
                    string pfn = GetProcessPackageFamilyName(wpid);
                    if (!string.IsNullOrEmpty(pfn))
                    {
                        var msixBmp = TryLoadUwpPackageHighResIconByPfn(pfn);
                        if (msixBmp != null) return msixBmp;
                    }
                }
                catch { }
            }
            if (!string.IsNullOrEmpty(exePath) && exePath.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var pkgBmp = TryLoadUwpPackageHighResIconFromExePath(exePath);
                if (pkgBmp != null) return pkgBmp;
            }

            // 1. Prefer high-res shell icon from exePath ONLY when it actually has an embedded icon (or is a .lnk/doc)
            // -> Prevents iconless EXEs (helpers, Electron/Java/WinUI3 stubs) from returning Windows' generic blank white window placeholder!
            bool isUwpWrapper = !string.IsNullOrEmpty(exePath) && exePath.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath) && !isUwpWrapper)
            {
                string bestExe = ResolveBestIconExe(exePath);
                if (HasEmbeddedExeIcon(bestExe))
                {
                    var bmp = GetHighResIcon(bestExe, size);
                    if (bmp != null) return bmp;
                }
            }

            // 1b. For UWP ApplicationFrameHost windows, inspect child CoreWindow to locate the real UWP PFN / Manifest logo!
            if (isUwpWrapper && hwnd != IntPtr.Zero)
            {
                try
                {
                    uint hostPid;
                    GetWindowThreadProcessId(hwnd, out hostPid);
                    uint childPid = 0;
                    string childExe = null;
                    EnumChildWindows(hwnd, (ch, lp) =>
                    {
                        uint cpid;
                        GetWindowThreadProcessId(ch, out cpid);
                        if (cpid != 0 && cpid != hostPid)
                        {
                            string p = GetProcessExePath(cpid);
                            if (!string.IsNullOrEmpty(p) && !p.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                            {
                                childPid = cpid;
                                childExe = p;
                                return false;
                            }
                        }
                        return true;
                    }, IntPtr.Zero);

                    if (childPid != 0)
                    {
                        string childPfn = GetProcessPackageFamilyName(childPid);
                        if (!string.IsNullOrEmpty(childPfn))
                        {
                            var uwpBmp = TryLoadUwpPackageHighResIconByPfn(childPfn);
                            if (uwpBmp != null) return uwpBmp;
                        }
                    }

                    if (!string.IsNullOrEmpty(childExe) && File.Exists(childExe))
                    {
                        if (childExe.IndexOf("SystemSettings.exe", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string sp = System.IO.Path.Combine(iconDir, "settings.png");
                            if (File.Exists(sp)) { var sb = LoadPngFrozen(sp); if (sb != null) return sb; }
                        }
                        string pkgDir = System.IO.Path.GetDirectoryName(childExe);
                        if (!string.IsNullOrEmpty(pkgDir))
                        {
                            var dirBmp = TryLoadUwpPackageHighResIconFromDir(pkgDir);
                            if (dirBmp != null) return dirBmp;
                        }
                        if (HasEmbeddedExeIcon(childExe))
                        {
                            var cbmp = GetHighResIcon(childExe, size);
                            if (cbmp != null) return cbmp;
                        }
                    }
                }
                catch { }
            }

            // 2. Fallback: WM_GETICON / GCLP_HICON from live HWND
            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    IntPtr hIcon = IntPtr.Zero;
                    SendMessageTimeout(hwnd, WM_GETICON, new IntPtr(ICON_BIG), IntPtr.Zero, 2, 120, out hIcon);
                    if (hIcon == IntPtr.Zero)
                        SendMessageTimeout(hwnd, WM_GETICON, new IntPtr(ICON_SMALL2), IntPtr.Zero, 2, 120, out hIcon);
                    if (hIcon == IntPtr.Zero)
                        hIcon = GetClassLongPtr64(hwnd, GCLP_HICON);

                    if (hIcon != IntPtr.Zero)
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(
                            hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    }
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(exePath) && !isUwpWrapper)
            {
                var fb = GetHighResIcon(exePath, size);
                if (fb != null) return fb;
            }

            // 3. Ultimate aesthetic fallback: crisp rounded monogram badge so NO dynamic icon is EVER invisible!
            return CreateFallbackBadgeIcon(string.IsNullOrEmpty(n) ? "A" : n.Substring(0, 1));
        }

        private static BitmapSource CreateFallbackBadgeIcon(string glyph)
        {
            try
            {
                using (var bmp = new System.Drawing.Bitmap(128, 128, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(System.Drawing.Color.Transparent);
                    using (var gp = new System.Drawing.Drawing2D.GraphicsPath())
                    {
                        float r = 28f;
                        gp.AddArc(10, 10, r * 2, r * 2, 180, 90);
                        gp.AddArc(118 - r * 2, 10, r * 2, r * 2, 270, 90);
                        gp.AddArc(118 - r * 2, 118 - r * 2, r * 2, r * 2, 0, 90);
                        gp.AddArc(10, 118 - r * 2, r * 2, r * 2, 90, 90);
                        gp.CloseFigure();
                        using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(
                            new System.Drawing.PointF(10, 10), new System.Drawing.PointF(118, 118),
                            System.Drawing.Color.FromArgb(255, 71, 85, 105), System.Drawing.Color.FromArgb(255, 30, 41, 59)))
                            g.FillPath(br, gp);
                    }
                    using (var font = new System.Drawing.Font("Microsoft YaHei UI", 46f, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel))
                    using (var sf = new System.Drawing.StringFormat { Alignment = System.Drawing.StringAlignment.Center, LineAlignment = System.Drawing.StringAlignment.Center })
                        g.DrawString(glyph.ToUpperInvariant(), font, System.Drawing.Brushes.White, new System.Drawing.RectangleF(10, 12, 108, 108), sf);

                    IntPtr hBmp = bmp.GetHbitmap();
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHBitmap(hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    }
                    finally { DeleteObject(hBmp); }
                }
            }
            catch { return null; }
        }

        private static string _iconCacheDir;

        private static string GetIconCachePath(string key, int size)
        {
            if (_iconCacheDir == null)
            {
                _iconCacheDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache");
                try { Directory.CreateDirectory(_iconCacheDir); } catch { }
            }
            // Fast deterministic FNV-1a 64-bit hash for instant disk cache lookup
            ulong h = 14695981039346656037UL;
            string s = (key ?? "").ToLowerInvariant();
            for (int i = 0; i < s.Length; i++)
            {
                h ^= s[i];
                h *= 1099511628211UL;
            }
            return System.IO.Path.Combine(_iconCacheDir, string.Format("ico_{0:x16}_{1}.png", h, size));
        }

        private static void SavePngCacheAsync(BitmapSource src, string cachePath)
        {
            if (src == null || string.IsNullOrEmpty(cachePath)) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(src));
                    string tmp = cachePath + ".tmp";
                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                        enc.Save(fs);
                    if (File.Exists(cachePath)) File.Delete(cachePath);
                    File.Move(tmp, cachePath);
                }
                catch { }
            });
        }

        public static string ResolveIconPath(string iconPath)
        {
            if (string.IsNullOrEmpty(iconPath)) return null;
            if (File.Exists(iconPath)) return iconPath;
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string rel = System.IO.Path.Combine(baseDir, iconPath);
            if (File.Exists(rel)) return rel;
            string leaf = System.IO.Path.Combine(baseDir, "icons", System.IO.Path.GetFileName(iconPath));
            if (File.Exists(leaf)) return leaf;
            return null;
        }

        private const int MaxPortableCacheEntries = 512;
        private static readonly Dictionary<string, string> _portableCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string DesktopStashDir
        {
            get
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string stash = System.IO.Path.Combine(desktop, "桌面收纳");
                return Directory.Exists(stash) ? stash : desktop;
            }
        }

        public static string FindInstalledApp(string cacheKey, string exeFallback, params string[] keywords)
        {
            lock (_portableCache)
            {
                string hit;
                if (_portableCache.TryGetValue(cacheKey, out hit)) return hit;
            }

            string found = null;
            string[] roots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs")
            };

            // 1. Fast Desktop & Start Menu .lnk lookup
            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                try
                {
                    foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                    {
                        string name = System.IO.Path.GetFileNameWithoutExtension(lnk) ?? "";
                        foreach (var kw in keywords)
                        {
                            if (name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                found = lnk;
                                break;
                            }
                        }
                        if (found != null) break;
                    }
                }
                catch { }
                if (found != null) break;
            }

            // 2. Fallback: HKLM/HKCU App Paths registry lookup
            if (found == null && !string.IsNullOrEmpty(exeFallback))
            {
                string sub = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeFallback;
                try
                {
                    using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(sub, false))
                    {
                        if (k != null)
                        {
                            string v = k.GetValue("") as string;
                            if (!string.IsNullOrEmpty(v) && File.Exists(v.Trim('"'))) found = v.Trim('"');
                        }
                    }
                }
                catch { }
                if (found == null)
                {
                    try
                    {
                        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(sub, false))
                        {
                            if (k != null)
                            {
                                string v = k.GetValue("") as string;
                                if (!string.IsNullOrEmpty(v) && File.Exists(v.Trim('"'))) found = v.Trim('"');
                            }
                        }
                    }
                    catch { }
                }
            }

            // 3. Fallback: common Program Files paths for Everything / Chrome / Edge / etc.
            if (found == null && !string.IsNullOrEmpty(exeFallback))
            {
                string[] pfRoots =
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
                };
                foreach (var pf in pfRoots)
                {
                    if (string.IsNullOrEmpty(pf)) continue;
                    string[] candidates =
                    {
                        System.IO.Path.Combine(pf, System.IO.Path.GetFileNameWithoutExtension(exeFallback), exeFallback),
                        System.IO.Path.Combine(pf, "Google", "Chrome", "Application", exeFallback),
                        System.IO.Path.Combine(pf, "Microsoft", "Edge", "Application", exeFallback)
                    };
                    foreach (var c in candidates)
                    {
                        if (File.Exists(c)) { found = c; break; }
                    }
                    if (found != null) break;
                }
            }

            lock (_portableCache)
            {
                if (_portableCache.Count >= MaxPortableCacheEntries) _portableCache.Clear();
                _portableCache[cacheKey] = found;
            }
            return found;
        }

        public static string ResolveMediaAppPath(string appIdOrName)
        {
            string id = (appIdOrName ?? "").ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(id)) return null;
            if (id.Contains("qqmusic") || id.Contains("qq音乐")) return FindInstalledApp("qqmusic", "QQMusic.exe", "QQ音乐", "QQMusic");
            if (id.Contains("spotify")) return FindInstalledApp("spotify", "Spotify.exe", "Spotify");
            if (id.Contains("cloudmusic") || id.Contains("网易云")) return FindInstalledApp("cloudmusic", "cloudmusic.exe", "网易云音乐", "CloudMusic");
            if (id.Contains("gemini"))
            {
                string gLnk = FindInstalledApp("gemini", "Gemini.exe", "Gemini");
                if (!string.IsNullOrEmpty(gLnk)) return gLnk;
                try
                {
                    foreach (var pn in new[] { "Gemini", "GeminiAppLauncher" })
                    {
                        Process[] arr = null;
                        try
                        {
                            arr = Process.GetProcessesByName(pn);
                            for (int i = 0; i < arr.Length; i++)
                            {
                                string fn = Native.GetProcessExePath((uint)arr[i].Id);
                                if (!string.IsNullOrEmpty(fn) && File.Exists(fn)) return fn;
                            }
                        }
                        finally { Native.DisposeProcesses(arr); }
                    }
                }
                catch { }
                return null;
            }
            if (id.Contains("potplayer"))
            {
                try
                {
                    foreach (var pn in new[] { "PotPlayerMini64", "PotPlayerMini", "PotPlayer64", "PotPlayer" })
                    {
                        Process[] arr = null;
                        try
                        {
                            arr = Process.GetProcessesByName(pn);
                            for (int i = 0; i < arr.Length; i++)
                            {
                                string fn = Native.GetProcessExePath((uint)arr[i].Id);
                                if (!string.IsNullOrEmpty(fn) && File.Exists(fn)) return fn;
                            }
                        }
                        finally { Native.DisposeProcesses(arr); }
                    }
                }
                catch { }
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                string[] commonPot = {
                    System.IO.Path.Combine(pf, @"DAUM\PotPlayer\PotPlayerMini64.exe"),
                    System.IO.Path.Combine(pf86, @"DAUM\PotPlayer\PotPlayerMini.exe")
                };
                foreach (var cp in commonPot) { if (!string.IsNullOrEmpty(cp) && File.Exists(cp)) return cp; }
                return FindInstalledApp("potplayer", "PotPlayerMini64.exe", "PotPlayer");
            }
            if (id.Contains("chrome")) return FindInstalledApp("chrome", "chrome.exe", "Google Chrome", "Chrome");
            if (id.Contains("edge") || id.Contains("msedge")) return FindInstalledApp("msedge", "msedge.exe", "Microsoft Edge", "Edge");
            if (id.Contains("firefox")) return FindInstalledApp("firefox", "firefox.exe", "Firefox");
            if (id.Contains("bilibili") || id.Contains("哔哩")) return FindInstalledApp("bilibili", "bilibili.exe", "哔哩哔哩", "bilibili");
            if (id.Contains("douyin") || id.Contains("抖音")) return FindInstalledApp("douyin", "douyin.exe", "抖音", "Douyin");
            if (id.Contains("kugou") || id.Contains("酷狗")) return FindInstalledApp("kugou", "KuGou.exe", "酷狗音乐", "KuGou");
            if (id.Contains("kuwo") || id.Contains("酷我")) return FindInstalledApp("kuwo", "kwmusic.exe", "酷我音乐", "Kuwo");
            if (id.Contains("foobar")) return FindInstalledApp("foobar", "foobar2000.exe", "foobar2000");
            if (id.Contains("vlc")) return FindInstalledApp("vlc", "vlc.exe", "VLC");
            if (id.Contains("weixin") || id.Contains("wechat")) return FindInstalledApp("weixin", "Weixin.exe", "微信", "WeChat");
            if (id.Contains("everything")) return FindInstalledApp("everything", "Everything.exe", "Everything");

            // Generic running-process lookup by meaningful AUMID token (e.g. "com.vendor.myapp.windows" -> "myapp")
            try
            {
                string[] skip = { "com", "org", "net", "app", "windows", "win32", "win64", "desktop", "client", "exe", "google", "microsoft", "inc", "ltd" };
                var tokens = id.Split(new[] { '.', '!', '_', '-', '/', '\\', ':' }, StringSplitOptions.RemoveEmptyEntries)
                    .Where(t => t.Length >= 3 && !skip.Contains(t))
                    .Reverse()
                    .ToList();
                if (tokens.Count > 0)
                {
                    Process[] procs = null;
                    try
                    {
                        procs = Process.GetProcesses();
                        foreach (var tok in tokens)
                        {
                            for (int i = 0; i < procs.Length; i++)
                            {
                                var p = procs[i];
                                if (p == null) continue;
                                bool match = false;
                                try { match = p.ProcessName.Equals(tok, StringComparison.OrdinalIgnoreCase); }
                                catch { }
                                if (match)
                                {
                                    string fn = Native.GetProcessExePath((uint)p.Id);
                                    if (!string.IsNullOrEmpty(fn) && File.Exists(fn)) return fn;
                                }
                            }
                        }
                    }
                    finally { Native.DisposeProcesses(procs); }
                }
            }
            catch { }
            return null;
        }

        public static string GetBuiltinSystemIconFile(string appName, string appPath)
        {
            string n = (appName ?? "").Trim().ToLowerInvariant();
            string p = (appPath ?? "").Trim().ToLowerInvariant();
            if (p.Contains("recyclebin") || n.Contains("回收站")) return "recyclebin.png";
            if (p.Contains("mycomputerfolder") || n == "此电脑" || n == "文件资源管理器") return "thispc.png";
            if (p == "control.exe" || p.EndsWith("\\control.exe") || p.Contains("controlpanelfolder") || n.Contains("控制面板") || n == "control panel") return "controlpanel.png";
            if (p == "taskmgr.exe" || p.EndsWith("\\taskmgr.exe") || n.Contains("任务管理器") || n == "task manager") return "taskmgr.png";
            if (p.StartsWith("ms-settings:") || n == "系统设置" || n == "设置" || n == "settings") return "settings.png";
            if (p == "notepad.exe" || p.EndsWith("\\notepad.exe") || n.Contains("记事本") || n == "notepad") return "notepad.png";
            if (p == "wt.exe" || p.EndsWith("\\wt.exe") || p == "cmd.exe" || p.Contains("windowsterminal") || n == "终端" || n.Contains("terminal")) return "terminal.png";
            if (p == "calc.exe" || p.EndsWith("\\calc.exe") || n.Contains("计算器") || n == "calculator") return "calculator.png";
            if (p == "lucdock:settings" || p == "macdock:settings" || n == "自定义中心") return "customizer.png";
            if (n == "chatgpt" || p.Contains("chatgpt")) return "chatgpt.png";
            if (n == "minecraft" || p.Contains("minecraft")) return "minecraft.png";
            if (n.Contains("afterburner") || p.Contains("afterburner")) return "afterburner.png";
            if (n.Contains("图吧") || p.Contains("图吧") || p.Contains("tbtools")) return "tbtools.png";
            if (n.Contains("enchcracker") || p.Contains("enchcracker")) return "enchcracker.png";
            return null;
        }

        public static string ExpandExecutablePath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return rawPath;
            string p = rawPath.Trim().Trim('"');
            if (p.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("lucdock:", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("macdock:", StringComparison.OrdinalIgnoreCase))
                return p;
            if (File.Exists(p)) return p;

            // Bare executable names like "notepad.exe", "calc.exe", "control.exe", "wt.exe" -> resolve full path!
            if (p.IndexOf('\\') < 0 && p.IndexOf('/') < 0)
            {
                string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
                string winApps = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps");
                string[] searchDirs = { sys32, winDir, winApps };
                foreach (var d in searchDirs)
                {
                    if (string.IsNullOrEmpty(d)) continue;
                    string cand = System.IO.Path.Combine(d, p);
                    if (File.Exists(cand)) return cand;
                }
                string envPath = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var dir in envPath.Split(';'))
                {
                    try
                    {
                        string t = (dir ?? "").Trim().Trim('"');
                        if (string.IsNullOrEmpty(t)) continue;
                        string cand = System.IO.Path.Combine(t, p);
                        if (File.Exists(cand)) return cand;
                    }
                    catch { }
                }
                foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
                {
                    try
                    {
                        using (var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + p, false))
                        {
                            if (k != null)
                            {
                                string v = (k.GetValue("") as string ?? "").Trim().Trim('"');
                                if (!string.IsNullOrEmpty(v) && File.Exists(v)) return v;
                            }
                        }
                    }
                    catch { }
                }
            }
            return p;
        }

        public static BitmapSource GenerateFluentFallbackIcon(string name)
        {
            try
            {
                string label = string.IsNullOrWhiteSpace(name) ? "?" : name.Trim().Substring(0, 1).ToUpperInvariant();
                int h = Math.Abs((name ?? "").GetHashCode());
                Color[,] palettes =
                {
                    { Color.FromRgb(0, 120, 212), Color.FromRgb(0, 90, 158) },
                    { Color.FromRgb(14, 165, 233), Color.FromRgb(2, 132, 199) },
                    { Color.FromRgb(20, 184, 166), Color.FromRgb(13, 148, 136) },
                    { Color.FromRgb(99, 102, 241), Color.FromRgb(79, 70, 229) },
                    { Color.FromRgb(249, 115, 22), Color.FromRgb(234, 88, 12) },
                    { Color.FromRgb(139, 92, 246), Color.FromRgb(109, 40, 217) }
                };
                int idx = h % 6;
                const int sz = 128;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    var bg = new LinearGradientBrush(palettes[idx, 0], palettes[idx, 1], new Point(0, 0), new Point(1, 1));
                    dc.DrawRoundedRectangle(bg, new Pen(FrozenBrushCache.Get(Color.FromArgb(65, 255, 255, 255)), 2), new Rect(8, 8, sz - 16, sz - 16), 26, 26);
                    var ft = new FormattedText(
                        label,
                        System.Globalization.CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Segoe UI Variable Display, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                        54,
                        Brushes.White,
                        1.0);
                    dc.DrawText(ft, new Point((sz - ft.Width) * 0.5, (sz - ft.Height) * 0.5 - 1));
                }
                var rtb = new RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                return rtb;
            }
            catch { return null; }
        }

        public static string ImportCustomIconFile(string srcFile, string appName)
        {
            if (string.IsNullOrWhiteSpace(srcFile) || !File.Exists(srcFile)) return null;
            try
            {
                string iconsDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons");
                Directory.CreateDirectory(iconsDir);
                ulong hash = 14695981039346656037UL;
                string seed = (appName ?? "") + "|" + DateTime.UtcNow.Ticks;
                for (int i = 0; i < seed.Length; i++) { hash ^= seed[i]; hash *= 1099511628211UL; }
                string fileName = string.Format("custom_{0:x10}.png", hash);
                string dstPath = System.IO.Path.Combine(iconsDir, fileName);

                string ext = (System.IO.Path.GetExtension(srcFile) ?? "").ToLowerInvariant();
                BitmapSource bmp = null;
                if (ext == ".ico")
                {
                    bmp = LoadDirectIconFile(srcFile);
                }
                else if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".gif" || ext == ".tif" || ext == ".tiff" || ext == ".webp")
                {
                    try
                    {
                        byte[] raw = File.ReadAllBytes(srcFile);
                        using (var ms = new MemoryStream(raw))
                        {
                            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                            if (dec != null && dec.Frames != null && dec.Frames.Count > 0)
                            {
                                BitmapSource frame = dec.Frames[0];
                                if (frame.PixelWidth > 256 || frame.PixelHeight > 256)
                                {
                                    double sc = 256.0 / Math.Max(frame.PixelWidth, frame.PixelHeight);
                                    var tb = new TransformedBitmap(frame, new ScaleTransform(sc, sc));
                                    tb.Freeze();
                                    bmp = tb;
                                }
                                else
                                {
                                    var fb = BitmapFrame.Create(frame);
                                    fb.Freeze();
                                    bmp = fb;
                                }
                            }
                        }
                    }
                    catch { bmp = null; }

                    if (bmp == null)
                    {
                        try
                        {
                            using (var img = System.Drawing.Image.FromFile(srcFile))
                            using (var gBmp = new System.Drawing.Bitmap(256, 256, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                            using (var g = System.Drawing.Graphics.FromImage(gBmp))
                            {
                                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                                g.Clear(System.Drawing.Color.Transparent);
                                double sc = Math.Min(256.0 / Math.Max(1, img.Width), 256.0 / Math.Max(1, img.Height));
                                int dw = Math.Max(1, (int)Math.Round(img.Width * sc));
                                int dh = Math.Max(1, (int)Math.Round(img.Height * sc));
                                g.DrawImage(img, (256 - dw) / 2, (256 - dh) / 2, dw, dh);
                                gBmp.Save(dstPath, System.Drawing.Imaging.ImageFormat.Png);
                                return @"icons\" + fileName;
                            }
                        }
                        catch { bmp = null; }
                    }
                }
                else
                {
                    bmp = GetHighResIcon(srcFile, 256);
                }

                if (bmp == null) return null;
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var fs = File.Create(dstPath)) enc.Save(fs);
                return @"icons\" + fileName;
            }
            catch (Exception ex)
            {
                DiagLog.Error("Native.ImportCustomIconFile", ex);
                return null;
            }
        }

        public static void SmartRepairAllIcons(AppsConfig cfg, Dictionary<string, BitmapSource> iconCache, out int repairedIcons, out int repairedPaths)
        {
            repairedIcons = 0;
            repairedPaths = 0;
            if (cfg == null) return;

            // 1. Clear stale disk icon cache so every icon re-extracts freshly for this machine!
            try
            {
                string cdir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache");
                if (Directory.Exists(cdir))
                    foreach (var f in Directory.GetFiles(cdir, "*.png")) { try { File.Delete(f); } catch { } }
            }
            catch { }

            // 2. Build universal 5-source local app index (Start Menu + Desktop + Uninstall Registry x3 + App Paths + shell:AppsFolder)
            // Works seamlessly even on computers with ZERO desktop shortcuts!
            var appIndex = new List<KeyValuePair<string, string>>();
            var seenIndex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string, string> addIdx = (nm, path) =>
            {
                if (string.IsNullOrWhiteSpace(nm) || string.IsNullOrWhiteSpace(path)) return;
                string cleanNm = nm.Trim();
                if (cleanNm.IndexOf("uninstall", StringComparison.OrdinalIgnoreCase) >= 0 || cleanNm.Contains("卸载") ||
                    cleanNm.IndexOf("redistributable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    cleanNm.IndexOf("update", StringComparison.OrdinalIgnoreCase) >= 0) return;
                string key = cleanNm.ToLowerInvariant() + "|" + path.ToLowerInvariant();
                if (seenIndex.Add(key)) appIndex.Add(new KeyValuePair<string, string>(cleanNm, path));
            };

            // Source 2a: Desktop + Start Menu shortcuts
            string[] roots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs")
            };
            foreach (var r in roots)
            {
                if (string.IsNullOrEmpty(r) || !Directory.Exists(r)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(r, "*.lnk", SearchOption.AllDirectories))
                        addIdx(System.IO.Path.GetFileNameWithoutExtension(f), f);
                }
                catch { }
            }

            // Source 2b: ALL Windows App Paths (HKLM + HKCU)
            foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
            {
                try
                {
                    using (var apRoot = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", false))
                    {
                        if (apRoot == null) continue;
                        foreach (var sub in apRoot.GetSubKeyNames())
                        {
                            try
                            {
                                using (var sk = apRoot.OpenSubKey(sub, false))
                                {
                                    if (sk == null) continue;
                                    string exe = (sk.GetValue("") as string ?? "").Trim().Trim('"');
                                    if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                                        addIdx(System.IO.Path.GetFileNameWithoutExtension(sub), exe);
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }

            // Source 2c: Windows Uninstall Registry (HKLM, WOW6432Node, HKCU)
            var uninstRoots = new[]
            {
                Tuple.Create(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                Tuple.Create(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                Tuple.Create(Microsoft.Win32.Registry.CurrentUser,  @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
            };
            foreach (var ur in uninstRoots)
            {
                try
                {
                    using (var rk = ur.Item1.OpenSubKey(ur.Item2, false))
                    {
                        if (rk == null) continue;
                        foreach (var sub in rk.GetSubKeyNames())
                        {
                            try
                            {
                                using (var sk = rk.OpenSubKey(sub, false))
                                {
                                    if (sk == null) continue;
                                    string dn = (sk.GetValue("DisplayName") as string ?? "").Trim();
                                    if (string.IsNullOrEmpty(dn)) continue;
                                    string di = (sk.GetValue("DisplayIcon") as string ?? "").Trim();
                                    string exe = null;
                                    if (!string.IsNullOrEmpty(di))
                                    {
                                        int comma = di.IndexOf(',');
                                        string cand = (comma > 0 ? di.Substring(0, comma) : di).Trim().Trim('"');
                                        if (cand.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(cand) &&
                                            cand.IndexOf("unins", StringComparison.OrdinalIgnoreCase) < 0)
                                            exe = cand;
                                    }
                                    if (exe == null)
                                    {
                                        string loc = (sk.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                                        if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc))
                                        {
                                            foreach (var f in Directory.GetFiles(loc, "*.exe"))
                                            {
                                                string fn = (System.IO.Path.GetFileNameWithoutExtension(f) ?? "").ToLowerInvariant();
                                                if (fn.Contains("unins") || fn.Contains("setup") || fn.Contains("update") || fn.Contains("crash")) continue;
                                                exe = f;
                                                break;
                                            }
                                        }
                                    }
                                    if (!string.IsNullOrEmpty(exe)) addIdx(dn, exe);
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }

            // Source 2d: Windows shell:AppsFolder (discovers 100% of UWP / Store / MSIX / zero-shortcut apps!)
            try
            {
                var shType = Type.GetTypeFromProgID("Shell.Application");
                if (shType != null)
                {
                    object sh = Activator.CreateInstance(shType);
                    object ns = shType.InvokeMember("NameSpace", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { "shell:AppsFolder" });
                    if (ns != null)
                    {
                        object itemsObj = ns.GetType().InvokeMember("Items", System.Reflection.BindingFlags.InvokeMethod, null, ns, null);
                        var enumerable = itemsObj as System.Collections.IEnumerable;
                        if (enumerable != null)
                        {
                            foreach (var it in enumerable)
                            {
                                try
                                {
                                    string nm = (it.GetType().InvokeMember("Name", System.Reflection.BindingFlags.GetProperty, null, it, null) as string ?? "").Trim();
                                    string pt = (it.GetType().InvokeMember("Path", System.Reflection.BindingFlags.GetProperty, null, it, null) as string ?? "").Trim();
                                    if (!string.IsNullOrEmpty(nm) && !string.IsNullOrEmpty(pt))
                                    {
                                        string target = (pt.Contains(@":\") && File.Exists(pt)) ? pt : (@"shell:AppsFolder\" + pt);
                                        addIdx(nm, target);
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                }
            }
            catch { }

            var allItems = new List<AppEntry>();
            if (cfg.Dock != null) allItems.AddRange(cfg.Dock);
            if (cfg.Apps != null) allItems.AddRange(cfg.Apps);

            if (iconCache != null) iconCache.Clear();

            foreach (var app in allItems)
            {
                if (app == null) continue;
                string p = (app.Path ?? "").Trim();

                // A. Re-bind bundled system/known icons to relative path icons\xxx.png
                string builtin = GetBuiltinSystemIconFile(app.Name, p);
                if (!string.IsNullOrEmpty(builtin))
                {
                    string fullBuiltin = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons", builtin);
                    if (File.Exists(fullBuiltin))
                    {
                        string rel = @"icons\" + builtin;
                        if (!string.Equals(app.Icon, rel, StringComparison.OrdinalIgnoreCase))
                        {
                            app.Icon = rel;
                            repairedIcons++;
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(app.Icon))
                {
                    // Normalize absolute stale icon path from another computer -> relative icons\xxx.png
                    string resolved = ResolveIconPath(app.Icon);
                    if (!string.IsNullOrEmpty(resolved))
                    {
                        string rel = @"icons\" + System.IO.Path.GetFileName(resolved);
                        if (!string.Equals(app.Icon, rel, StringComparison.OrdinalIgnoreCase))
                        {
                            app.Icon = rel;
                            repairedIcons++;
                        }
                    }
                    else
                    {
                        app.Icon = null;
                    }
                }

                // B. Repair broken file paths on another computer across ALL 5 local sources (Desktop shortcuts NOT required!)
                bool isSpecial = p.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
                                 p.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) ||
                                 p.StartsWith("lucdock:", StringComparison.OrdinalIgnoreCase) ||
                                 p.StartsWith("macdock:", StringComparison.OrdinalIgnoreCase);
                if (!isSpecial && !File.Exists(ExpandExecutablePath(p)))
                {
                    string nm = (app.Name ?? "").Trim();
                    string found = null;
                    int bestScore = 0;
                    if (!string.IsNullOrEmpty(nm))
                    {
                        foreach (var kv in appIndex)
                        {
                            string cand = kv.Key;
                            int sc = 0;
                            if (cand.Equals(nm, StringComparison.OrdinalIgnoreCase)) sc = 1000;
                            else
                            {
                                int pos = cand.IndexOf(nm, StringComparison.OrdinalIgnoreCase);
                                if (pos >= 0)
                                {
                                    if (nm.Length <= 2 && pos > 0) continue; // prevents "微信" -> "企业微信"
                                    sc = 750 - Math.Min(300, Math.Abs(cand.Length - nm.Length) * 12);
                                }
                                else if (nm.Length >= 3 && nm.IndexOf(cand, StringComparison.OrdinalIgnoreCase) >= 0 && cand.Length >= 3)
                                {
                                    sc = 620 - Math.Min(250, Math.Abs(cand.Length - nm.Length) * 10);
                                }
                            }
                            if (sc <= 0) continue;
                            // Prefer real .exe/.lnk over shell:AppsFolder when tied
                            if (!kv.Value.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) sc += 30;
                            if (sc > bestScore) { bestScore = sc; found = kv.Value; }
                        }
                    }
                    if (!string.IsNullOrEmpty(found))
                    {
                        app.Path = found;
                        repairedPaths++;
                    }
                }

                // C. Pre-load fresh icon into cache!
                var bmp = LoadIconForApp(app, 256);
                if (bmp != null && iconCache != null && !string.IsNullOrEmpty(app.Path))
                {
                    iconCache[app.Path] = bmp;
                    repairedIcons++;
                }
            }
        }

        private static readonly System.Text.RegularExpressions.Regex _rxUnreadExplicit = new System.Text.RegularExpressions.Regex(
            @"(?:(\d+)\s*(?:条(?:新|未读)?消息|条未读|封未读|unread|new\s+messages?)|(?:未读消息|unread)\s*[:：]?\s*(\d+))",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex _rxUnreadLead = new System.Text.RegularExpressions.Regex(
            @"^\s*[\(\[（【]\s*(\d+)\+?\s*[\)\]）】]",
            System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex _rxUnreadTrail = new System.Text.RegularExpressions.Regex(
            @"[\(\[（【]\s*(\d+)\+?\s*[\)\]）】]\s*$",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        public static bool IsMessagingOrBadgeApp(string nameOrProc)
        {
            if (string.IsNullOrWhiteSpace(nameOrProc)) return false;
            string s = nameOrProc.ToLowerInvariant();
            string[] keys =
            {
                "douyin", "抖音", "weixin", "wechat", "微信", "wxwork", "wework", "企业微信",
                "qq", "tim", "discord", "telegram", "slack", "dingtalk", "钉钉", "feishu", "lark", "飞书",
                "teams", "outlook", "whatsapp", "bilibili", "哔哩哔哩", "foxmail", "thunderbird",
                "line", "kakaotalk", "kuaishou", "快手", "xiaohongshu", "小红书", "mail", "邮件"
            };
            for (int i = 0; i < keys.Length; i++)
            {
                if (keys[i] == "qq")
                {
                    if (s == "qq" || s == "qq.exe" || s.StartsWith("qq ") || s.EndsWith(" qq") || s.StartsWith("qq(") || s.StartsWith("qq（"))
                        return true;
                }
                else if (keys[i] == "tim")
                {
                    if (s == "tim" || s == "tim.exe" || s.StartsWith("tim ")) return true;
                }
                else if (keys[i] == "line")
                {
                    if (s == "line" || s == "line.exe") return true;
                }
                else if (s.Contains(keys[i]))
                {
                    return true;
                }
            }
            return false;
        }

        public static string NormalizeBadgeAppKey(string nameOrProcOrPath)
        {
            if (string.IsNullOrWhiteSpace(nameOrProcOrPath)) return "";
            string raw = nameOrProcOrPath.Trim();
            try
            {
                if (raw.IndexOf('\\') >= 0 || raw.IndexOf('/') >= 0)
                    raw = System.IO.Path.GetFileNameWithoutExtension(raw);
                else if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || raw.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    raw = System.IO.Path.GetFileNameWithoutExtension(raw);
            }
            catch { }
            string s = raw.Trim().ToLowerInvariant();
            if (s.Contains("douyin") || s.Contains("抖音")) return "douyin";
            if (s.Contains("wxwork") || s.Contains("wework") || s.Contains("企业微信")) return "wecom";
            if (s.Contains("weixin") || s.Contains("wechat") || s.Contains("微信")) return "wechat";
            if (s == "qq" || s.StartsWith("qq ") || s == "tencent qq") return "qq";
            if (s == "tim") return "tim";
            if (s.Contains("discord")) return "discord";
            if (s.Contains("telegram")) return "telegram";
            if (s.Contains("slack")) return "slack";
            if (s.Contains("dingtalk") || s.Contains("钉钉")) return "dingtalk";
            if (s.Contains("feishu") || s.Contains("lark") || s.Contains("飞书")) return "feishu";
            if (s.Contains("teams")) return "teams";
            if (s.Contains("outlook") || s.Contains("foxmail") || s.Contains("thunderbird")) return "mail";
            if (s.Contains("whatsapp")) return "whatsapp";
            if (s.Contains("bilibili") || s.Contains("哔哩哔哩")) return "bilibili";
            return s;
        }

        public static string ExtractUnreadBadgeFromText(string text, bool isMessagingApp)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string s = text.Trim();
            var m = _rxUnreadExplicit.Match(s);
            if (m.Success)
            {
                string numStr = !string.IsNullOrEmpty(m.Groups[1].Value) ? m.Groups[1].Value : m.Groups[2].Value;
                int n;
                if (int.TryParse(numStr, out n) && n > 0 && n < 10000)
                    return n > 99 ? "99+" : n.ToString();
            }
            if (!isMessagingApp) return "";
            var ml = _rxUnreadLead.Match(s);
            if (ml.Success)
            {
                int n;
                if (int.TryParse(ml.Groups[1].Value, out n) && n > 0 && n < 1900)
                    return n > 99 ? "99+" : n.ToString();
            }
            var mt = _rxUnreadTrail.Match(s);
            if (mt.Success)
            {
                int n;
                if (int.TryParse(mt.Groups[1].Value, out n) && n > 0 && n < 1900)
                    return n > 99 ? "99+" : n.ToString();
            }
            return "";
        }

        public static bool TryReadShortcutIconLocation(string lnkPath, out string iconFile, out int iconIndex)
        {
            iconFile = "";
            iconIndex = 0;
            if (string.IsNullOrEmpty(lnkPath) || !lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(lnkPath))
                return false;
            object shell = null;
            object sc = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return false;
                shell = Activator.CreateInstance(shellType);
                sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                if (sc == null) return false;
                string raw = (sc.GetType().InvokeMember("IconLocation", System.Reflection.BindingFlags.GetProperty, null, sc, null) as string) ?? "";
                if (string.IsNullOrWhiteSpace(raw)) return false;
                int comma = raw.LastIndexOf(',');
                string fp = comma >= 0 ? raw.Substring(0, comma).Trim().Trim('"') : raw.Trim().Trim('"');
                if (comma >= 0) int.TryParse(raw.Substring(comma + 1).Trim(), out iconIndex);
                if (!string.IsNullOrEmpty(fp))
                {
                    fp = Environment.ExpandEnvironmentVariables(fp);
                    if (File.Exists(fp)) { iconFile = fp; return true; }
                }
            }
            catch { }
            finally
            {
                if (sc != null && Marshal.IsComObject(sc)) { try { Marshal.FinalReleaseComObject(sc); } catch { } }
                if (shell != null && Marshal.IsComObject(shell)) { try { Marshal.FinalReleaseComObject(shell); } catch { } }
            }
            return false;
        }

        public static bool IsDynamicBadgeIconFile(string iconFilePath)
        {
            if (string.IsNullOrEmpty(iconFilePath)) return false;
            string lo = iconFilePath.ToLowerInvariant();
            return lo.Contains("redpoint") || lo.Contains("desktop_icon_num") || lo.Contains("unread") || lo.Contains("badge_num") || lo.Contains("msg_num");
        }

        public static string GetShortcutFreshnessStamp(string path, out string directIcoFile, out bool hasBakedBadge)
        {
            directIcoFile = "";
            hasBakedBadge = false;
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                return "";
            try
            {
                long lnkTicks = File.GetLastWriteTimeUtc(path).Ticks;
                string icoPath;
                int icoIdx;
                if (TryReadShortcutIconLocation(path, out icoPath, out icoIdx) && !string.IsNullOrEmpty(icoPath))
                {
                    if (icoPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) || icoPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        directIcoFile = icoPath;
                        hasBakedBadge = IsDynamicBadgeIconFile(icoPath);
                        var fi = new FileInfo(icoPath);
                        return lnkTicks + "|" + icoPath.ToLowerInvariant() + "|" + fi.LastWriteTimeUtc.Ticks + "|" + fi.Length;
                    }
                    return lnkTicks + "|" + icoPath.ToLowerInvariant() + "|" + icoIdx;
                }
                return lnkTicks.ToString();
            }
            catch { return ""; }
        }

        public static BitmapSource LoadDirectIconFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
            try
            {
                if (filePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    return LoadPngFrozen(filePath);
                byte[] bytes = File.ReadAllBytes(filePath);
                if (bytes == null || bytes.Length < 16) return null;
                using (var ms = new MemoryStream(bytes))
                {
                    var dec = new IconBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    if (dec.Frames != null && dec.Frames.Count > 0)
                    {
                        BitmapFrame best = dec.Frames[0];
                        for (int i = 1; i < dec.Frames.Count; i++)
                        {
                            var f = dec.Frames[i];
                            if (f.PixelWidth > best.PixelWidth ||
                                (f.PixelWidth == best.PixelWidth && f.Format.BitsPerPixel > best.Format.BitsPerPixel))
                                best = f;
                        }
                        var frozen = BitmapFrame.Create(best);
                        frozen.Freeze();
                        return frozen;
                    }
                }
            }
            catch { }
            return null;
        }

        public static BitmapSource LoadIconForApp(AppEntry app, int size = 128, bool bypassDiskCache = false)
        {
            // Explicit user-imported custom icon ALWAYS wins (even for Recycle Bin & system apps!)
            if (app != null && !string.IsNullOrEmpty(app.Icon))
            {
                bool isUserCustom = app.Icon.IndexOf("custom_", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isUserCustom || !IsRecycleBinPath(app.Path))
                {
                    string resolvedIcon = ResolveIconPath(app.Icon);
                    if (!string.IsNullOrEmpty(resolvedIcon))
                    {
                        var direct = LoadPngFrozen(resolvedIcon);
                        if (direct != null) return direct;
                    }
                }
            }
            if (app != null && IsRecycleBinPath(app.Path))
            {
                var binBmp = GetRecycleBinIcon(QueryRecycleBinCount() > 0);
                if (binBmp != null) return binBmp;
            }

            // Stage 1: Automatic bundled icons\ match for all Windows system & known apps (fixes blank 记事本/终端/计算器/控制面板 on ANY PC!)
            if (app != null)
            {
                string builtin = GetBuiltinSystemIconFile(app.Name, app.Path);
                if (!string.IsNullOrEmpty(builtin))
                {
                    string fullBuiltin = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons", builtin);
                    if (File.Exists(fullBuiltin))
                    {
                        var bi = LoadPngFrozen(fullBuiltin);
                        if (bi != null) return bi;
                    }
                }
            }

            string rawPath = app != null ? app.Path : "";
            if (string.IsNullOrEmpty(rawPath)) return app != null ? GenerateFluentFallbackIcon(app.Name) : null;

            // Stage 2: Expand bare executable names ("notepad.exe", "wt.exe", "calc.exe", "control.exe") to full system path!
            string targetPath = ExpandExecutablePath(rawPath);

            // Live freshness validation for .lnk shortcuts (instant real-time sync for Douyin redpoint / dynamic badge .ico!)
            bool isLnk = targetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(targetPath);
            string directIcoFile = "";
            bool lnkCacheStale = bypassDiskCache;
            string cachePath = GetIconCachePath(targetPath, size);

            if (isLnk)
            {
                try
                {
                    DateTime lnkTime = File.GetLastWriteTimeUtc(targetPath);
                    string icoPath;
                    int icoIdx;
                    if (TryReadShortcutIconLocation(targetPath, out icoPath, out icoIdx) &&
                        !string.IsNullOrEmpty(icoPath) &&
                        (icoPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) || icoPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
                    {
                        directIcoFile = icoPath;
                        DateTime icoTime = File.GetLastWriteTimeUtc(icoPath);
                        if (icoTime > lnkTime) lnkTime = icoTime;
                    }
                    if (!lnkCacheStale && File.Exists(cachePath))
                    {
                        if (lnkTime > File.GetLastWriteTimeUtc(cachePath) || IsDynamicBadgeIconFile(directIcoFile))
                            lnkCacheStale = true;
                    }
                }
                catch { }
            }

            if (!lnkCacheStale && File.Exists(cachePath))
            {
                var cached = LoadPngFrozen(cachePath);
                if (cached != null) return cached;
            }

            // Stage 2a: If .lnk points directly to a live .ico/.png file (e.g. Douyin dynamic unread icon!), read directly from disk with 0ms shell cache lag!
            BitmapSource extracted = !string.IsNullOrEmpty(directIcoFile) ? LoadDirectIconFile(directIcoFile) : null;

            // Stage 2b: For Microsoft Store / MSIX shell:AppsFolder\<PFN>!<AppId>, extract crisp 256x256 unplated PNG from package Assets!
            if (extracted == null)
                extracted = TryLoadUwpPackageHighResIcon(targetPath);
            if (extracted == null)
                extracted = GetHighResIcon(targetPath, size);

            // Stage 3: If .lnk extraction failed, try extracting directly from its shortcut TargetPath!
            if (extracted == null && targetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(targetPath))
            {
                object shell = null;
                object sc = null;
                try
                {
                    var shellType = Type.GetTypeFromProgID("WScript.Shell");
                    if (shellType != null)
                    {
                        shell = Activator.CreateInstance(shellType);
                        sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { targetPath });
                        if (sc != null)
                        {
                            string tp = (sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null) as string) ?? "";
                            if (!string.IsNullOrEmpty(tp) && File.Exists(tp))
                                extracted = GetHighResIcon(tp, size);
                        }
                    }
                }
                catch { }
                finally
                {
                    if (sc != null && Marshal.IsComObject(sc)) { try { Marshal.FinalReleaseComObject(sc); } catch { } }
                    if (shell != null && Marshal.IsComObject(shell)) { try { Marshal.FinalReleaseComObject(shell); } catch { } }
                }
            }

            if (extracted != null)
            {
                SavePngCacheAsync(extracted, cachePath);
                return extracted;
            }

            // Stage 4: ZERO blank voids ever — crisp Windows 11 Fluent monogram fallback!
            return app != null ? GenerateFluentFallbackIcon(app.Name) : null;
        }

        public static BitmapSource GetHighResIcon(string path, int size = 128)
        {
            // Universal single-funnel MSIX / UWP / WindowsApps 256px Retina icon guard
            // Guarantees Dock, Launchpad, System Tray, Overview, Spotlight, Settings & Widgets NEVER show a blank EXE icon!
            if (!string.IsNullOrEmpty(path))
            {
                if (path.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
                {
                    var uwpBmp = TryLoadUwpPackageHighResIcon(path);
                    if (uwpBmp != null) return uwpBmp;
                }
                else if (path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var pkgBmp = TryLoadUwpPackageHighResIconFromExePath(path);
                    if (pkgBmp != null) return pkgBmp;
                }
            }

            try
            {
                Guid iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
                IShellItemImageFactory factory;
                int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
                if (hr == 0 && factory != null)
                {
                    try
                    {
                        IntPtr hBitmap;
                        hr = factory.GetImage(new SIZE(size, size), SIIGBF.ICONONLY | SIIGBF.BIGGERSIZEOK, out hBitmap);
                        // UWP / shell:AppsFolder AUMIDs require RESIZETOFIT (0) instead of ICONONLY!
                        if (hr != 0 || hBitmap == IntPtr.Zero)
                            hr = factory.GetImage(new SIZE(size, size), SIIGBF.RESIZETOFIT, out hBitmap);
                        if (hr == 0 && hBitmap != IntPtr.Zero)
                        {
                            try
                            {
                                var src = Imaging.CreateBitmapSourceFromHBitmap(
                                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                                src.Freeze();
                                return src;
                            }
                            finally { DeleteObject(hBitmap); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(factory); }
                }
            }
            catch { }

            try
            {
                using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(path))
                {
                    if (ico != null)
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(
                            ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    }
                }
            }
            catch { }
            return null;
        }

        private static readonly object _atomicWriteLock = new object();
        private static bool _initialTaskbarCaptured;
        private static bool _initialTaskbarAutoHide;

        public static void CaptureInitialTaskbarState()
        {
            if (_initialTaskbarCaptured) return;
            _initialTaskbarCaptured = true;
            try
            {
                string backupPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "backup_local.json");
                if (File.Exists(backupPath))
                {
                    var ser = new JavaScriptSerializer();
                    var map = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(backupPath, Encoding.UTF8));
                    if (map != null && map.ContainsKey("TaskbarAutoHide") && map["TaskbarAutoHide"] is bool)
                    {
                        _initialTaskbarAutoHide = (bool)map["TaskbarAutoHide"];
                        return;
                    }
                }
            }
            catch { }
            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero)
                {
                    APPBARDATA abd = new APPBARDATA();
                    abd.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
                    abd.hWnd = tray;
                    IntPtr state = SHAppBarMessage(ABM_GETSTATE, ref abd);
                    _initialTaskbarAutoHide = ((state.ToInt64() & ABS_AUTOHIDE) != 0);
                }
            }
            catch { }
        }

        public static void RestoreOriginalTaskbarMode()
        {
            CaptureInitialTaskbarState();
            SetTaskbarMode(_initialTaskbarAutoHide ? "autohide" : "normal");
        }

        public static void SetTaskbarMode(string mode)
        {
            CaptureInitialTaskbarState();
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            IntPtr sec = FindWindow("Shell_SecondaryTrayWnd", null);
            if (tray == IntPtr.Zero) return;

            APPBARDATA abd = new APPBARDATA();
            abd.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
            abd.hWnd = tray;

            if (mode == "hidden")
            {
                // First release the 48px reserved taskbar work-area so maximized browsers reach pixel 1080!
                abd.lParam = ABS_AUTOHIDE | ABS_ALWAYSONTOP;
                SHAppBarMessage(ABM_SETSTATE, ref abd);
                ShowWindow(tray, SW_HIDE);
                if (sec != IntPtr.Zero) ShowWindow(sec, SW_HIDE);

                try
                {
                    int w = GetSystemMetrics(SM_CXSCREEN);
                    int h = GetSystemMetrics(SM_CYSCREEN);
                    if (w > 0 && h > 0)
                    {
                        RECT wr = new RECT { left = 0, top = 0, right = w, bottom = h };
                        SystemParametersInfo(SPI_SETWORKAREA, 0, ref wr, SPIF_SENDCHANGE);
                    }
                }
                catch { }
            }
            else if (mode == "autohide")
            {
                ShowWindow(tray, SW_SHOW);
                if (sec != IntPtr.Zero) ShowWindow(sec, SW_SHOW);
                abd.lParam = ABS_AUTOHIDE | ABS_ALWAYSONTOP;
                SHAppBarMessage(ABM_SETSTATE, ref abd);
            }
            else
            {
                ShowWindow(tray, SW_SHOW);
                if (sec != IntPtr.Zero) ShowWindow(sec, SW_SHOW);
                abd.lParam = ABS_ALWAYSONTOP;
                SHAppBarMessage(ABM_SETSTATE, ref abd);
            }
        }

        public static void WriteAllTextAtomic(string path, string content, Encoding encoding = null)
        {
            if (string.IsNullOrEmpty(path)) return;
            Encoding enc = encoding ?? Encoding.UTF8;
            lock (_atomicWriteLock)
            {
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                string tmp = path + "." + Process.GetCurrentProcess().Id + "." + Thread.CurrentThread.ManagedThreadId + ".tmp";
                File.WriteAllText(tmp, content ?? "", enc);
                try
                {
                    if (File.Exists(path))
                    {
                        try
                        {
                            File.Replace(tmp, path, null, true);
                            return;
                        }
                        catch
                        {
                            File.Copy(tmp, path, true);
                        }
                    }
                    else
                    {
                        File.Move(tmp, path);
                        return;
                    }
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }
    }

    public class TopBarWindow : Window
    {
        public const int BarHeight = 30;
        private const int ReserveHeight = 30;
        private IntPtr _hwnd = IntPtr.Zero;
        private bool _appBarRegistered;
        private string _currentTheme = "light";
        private readonly Border _barSurface;
        private readonly TextBlock _activeAppText;
        private readonly TextBlock _cpuText;
        private readonly TextBlock _memText;
        private readonly TextBlock _imeText;
        private readonly Border _imeBadge;
        private readonly TextBlock _timeText;
        private readonly TextBlock _dateText;
        private readonly UIElement _statChip;
        private readonly UIElement _statSep;
        private readonly List<TextBlock> _mainTexts = new List<TextBlock>();
        private readonly List<TextBlock> _subTexts = new List<TextBlock>();
        private readonly List<Border> _seps = new List<Border>();
        private readonly List<Border> _glyphFills = new List<Border>();
        private readonly List<Ellipse> _ccDots = new List<Ellipse>();
        private readonly List<Border> _ccTracks = new List<Border>();
        private readonly DispatcherTimer _timer;
        private ulong _prevIdle, _prevKernel, _prevUser;
        private bool _hasCpuSample;
        private bool _hiddenForFullscreen;
        private Brush _hoverChipBrush = FrozenBrushCache.Get(Color.FromArgb(20, 15, 23, 42));

        public TopBarWindow(DockPrefs prefs, Action onOpenSettings, Action onOpenControlCenter = null, Action onOpenCalendar = null)
        {
            DwmGlass.ConfigureChrome(this);
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            AllowDrop = true;
            Height = BarHeight;
            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            FontFamily = L10n.UiFont;

            var canvas = new Grid
            {
                Background = Brushes.Transparent,
                Margin = new Thickness(12, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Stretch
            };

            // ================= LEFT MACOS SEQUOIA MENU STRIP =================
            var leftRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            var startBtn = BuildHoverChip(BuildStartGlyph(), () => Native.SendWinKey());
            leftRow.Children.Add(startBtn);
            leftRow.Children.Add(BuildMiniSep());

            _activeAppText = new TextBlock
            {
                Text = L10n.T("dock_desktop"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(18, 24, 36)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0),
                MaxWidth = 220,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _mainTexts.Add(_activeAppText);
            leftRow.Children.Add(_activeAppText);
            leftRow.Children.Add(BuildMiniSep());

            leftRow.Children.Add(BuildTextChip(L10n.T("dock_stash"), () =>
            {
                try { Process.Start("explorer.exe", Native.DesktopStashDir); } catch { }
            }));
            leftRow.Children.Add(BuildTextChip(L10n.T("cat_custom"), () =>
            {
                if (onOpenSettings != null) onOpenSettings();
            }));

            // ================= RIGHT MACOS SEQUOIA STATUS STRIP =================
            var rightRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            // Color-coded minimal telemetry pill (coral dot CPU + sky dot MEM)
            var statRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            statRow.Children.Add(new Ellipse { Width = 5.5, Height = 5.5, Fill = FrozenBrushCache.Get(Color.FromRgb(249, 115, 22)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            _cpuText = ThemePalette.Tabular(new TextBlock { Text = "--%", FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = FrozenBrushCache.Get(Color.FromRgb(51, 65, 85)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) });
            _subTexts.Add(_cpuText);
            statRow.Children.Add(_cpuText);
            statRow.Children.Add(new Ellipse { Width = 5.5, Height = 5.5, Fill = FrozenBrushCache.Get(Color.FromRgb(14, 165, 233)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            _memText = ThemePalette.Tabular(new TextBlock { Text = "--%", FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = FrozenBrushCache.Get(Color.FromRgb(51, 65, 85)), VerticalAlignment = VerticalAlignment.Center });
            _subTexts.Add(_memText);
            statRow.Children.Add(_memText);

            _statChip = BuildHoverChip(statRow, () =>
            {
                try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { }
            });
            _statSep = BuildMiniSep();
            rightRow.Children.Add(_statChip);
            rightRow.Children.Add(_statSep);

            // Crisp IME badge pill
            _imeText = new TextBlock
            {
                Text = "中",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(18, 24, 36)),
                VerticalAlignment = VerticalAlignment.Center
            };
            _mainTexts.Add(_imeText);
            _imeBadge = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5.5, 1.5, 5.5, 1.5),
                Background = FrozenBrushCache.Get(Color.FromArgb(20, 15, 23, 42)),
                Child = _imeText
            };
            var imeChip = BuildHoverChip(_imeBadge, () => Native.SendWinCombo(Native.VK_SPACE));
            imeChip.Padding = new Thickness(3, 2, 3, 2);
            rightRow.Children.Add(imeChip);

            // Control Center toggle glyph
            var ccChip = BuildHoverChip(BuildControlCenterGlyph(), () => { if (onOpenControlCenter != null) onOpenControlCenter(); else Native.SendWinCombo(Native.VK_A); });
            rightRow.Children.Add(ccChip);
            rightRow.Children.Add(BuildMiniSep());

            // Crisp Date + Bold Time
            var clockRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _dateText = new TextBlock
            {
                FontSize = 11.5,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(71, 85, 105)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            };
            _subTexts.Add(_dateText);
            _timeText = new TextBlock
            {
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(18, 24, 36)),
                VerticalAlignment = VerticalAlignment.Center
            };
            _mainTexts.Add(_timeText);
            clockRow.Children.Add(_dateText);
            clockRow.Children.Add(_timeText);
            rightRow.Children.Add(BuildHoverChip(clockRow, () => { if (onOpenCalendar != null) onOpenCalendar(); else Native.SendWinCombo(Native.VK_N); }));

            canvas.Children.Add(leftRow);
            canvas.Children.Add(rightRow);

            // Full-width macOS Sequoia translucent menu bar tint + crisp 1px bottom hairline over native DWM Acrylic
            _barSurface = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = canvas
            };
            Content = _barSurface;

            ApplyPrefs(prefs);

            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.ApplyDockWindowStyles(_hwnd, false);
                DwmGlass.ApplyNativeBackdrop(_hwnd, _currentTheme, false, true);
                RegisterAppBar();
            };
            Closed += (s, e) =>
            {
                if (_timer != null) _timer.Stop();
                UnregisterAppBar();
            };

            UpdateClockAndStats();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => UpdateClockAndStats();
            _timer.Start();
        }

        public void ApplyPrefs(DockPrefs prefs)
        {
            if (prefs == null) return;
            _currentTheme = (prefs.Theme ?? "light").ToLowerInvariant();
            bool isDark = (_currentTheme == "dark");
            _statChip.Visibility = prefs.ShowTopBarStats ? Visibility.Visible : Visibility.Collapsed;
            _statSep.Visibility = prefs.ShowTopBarStats ? Visibility.Visible : Visibility.Collapsed;

            Color fTop, fBot, sTop, sBot, oLine, tMain, tSub, dotN;
            ThemePalette.GetGlassColors(prefs.Theme, Math.Min(0.86, prefs.GlassOpacity), out fTop, out fBot, out sTop, out sBot, out oLine, out tMain, out tSub, out dotN);

            // Lighter tint on the top menu bar so live wallpaper colors breathe smoothly through DWM Acrylic
            Color barTop = Color.FromArgb((byte)Math.Round(fTop.A * 0.72), fTop.R, fTop.G, fTop.B);
            Color barBot = Color.FromArgb((byte)Math.Round(fBot.A * 0.72), fBot.R, fBot.G, fBot.B);
            _barSurface.Background = new LinearGradientBrush(barTop, barBot, new Point(0, 0), new Point(0, 1));
            _barSurface.BorderBrush = FrozenBrushCache.Get(isDark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(28, 15, 23, 42));

            var mainBrush = FrozenBrushCache.Get(tMain);
            var subBrush = FrozenBrushCache.Get(tSub);
            var sepBrush = FrozenBrushCache.Get(isDark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(32, 15, 23, 42));
            var trackBrush = FrozenBrushCache.Get(isDark ? Color.FromArgb(88, 255, 255, 255) : Color.FromArgb(62, 15, 23, 42));
            _hoverChipBrush = FrozenBrushCache.Get(isDark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(20, 15, 23, 42));
            _imeBadge.Background = FrozenBrushCache.Get(isDark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(20, 15, 23, 42));

            foreach (var t in _mainTexts) { t.Foreground = mainBrush; }
            foreach (var t in _subTexts) { t.Foreground = subBrush; }
            foreach (var sp in _seps) { sp.Background = sepBrush; }
            foreach (var gf in _glyphFills) { gf.Background = mainBrush; }
            foreach (var dt in _ccDots) { dt.Fill = mainBrush; }
            foreach (var tr in _ccTracks) { tr.Background = trackBrush; }

            if (_hwnd != IntPtr.Zero)
                DwmGlass.ApplyNativeBackdrop(_hwnd, _currentTheme, false, true);
        }

        private UIElement BuildMiniSep()
        {
            var b = new Border
            {
                Width = 1,
                Height = 12,
                Margin = new Thickness(5, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = FrozenBrushCache.Get(Color.FromArgb(32, 15, 23, 42))
            };
            _seps.Add(b);
            return b;
        }

        private UIElement BuildStartGlyph()
        {
            var g = new UniformGrid { Rows = 2, Columns = 2, Width = 11.5, Height = 11.5, VerticalAlignment = VerticalAlignment.Center };
            var br = FrozenBrushCache.Get(Color.FromRgb(18, 24, 36));
            for (int i = 0; i < 4; i++)
            {
                var tile = new Border { Background = br, CornerRadius = new CornerRadius(1.3), Margin = new Thickness(0.7) };
                _glyphFills.Add(tile);
                g.Children.Add(tile);
            }
            return g;
        }

        private UIElement BuildControlCenterGlyph()
        {
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var r1 = new Grid { Width = 14.5, Height = 5.5, Margin = new Thickness(0, 0, 0, 1.8) };
            var tr1 = new Border { CornerRadius = new CornerRadius(2.75), Background = FrozenBrushCache.Get(Color.FromArgb(62, 15, 23, 42)) };
            var d1 = new Ellipse { Width = 4.6, Height = 4.6, Fill = FrozenBrushCache.Get(Color.FromRgb(18, 24, 36)), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0.6, 0) };
            _ccTracks.Add(tr1); _ccDots.Add(d1);
            r1.Children.Add(tr1);
            r1.Children.Add(d1);

            var r2 = new Grid { Width = 14.5, Height = 5.5 };
            var tr2 = new Border { CornerRadius = new CornerRadius(2.75), Background = FrozenBrushCache.Get(Color.FromArgb(62, 15, 23, 42)) };
            var d2 = new Ellipse { Width = 4.6, Height = 4.6, Fill = FrozenBrushCache.Get(Color.FromRgb(18, 24, 36)), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0.6, 0, 0, 0) };
            _ccTracks.Add(tr2); _ccDots.Add(d2);
            r2.Children.Add(tr2);
            r2.Children.Add(d2);

            sp.Children.Add(r1);
            sp.Children.Add(r2);
            return sp;
        }

        private Border BuildTextChip(string label, Action onClick)
        {
            var tb = new TextBlock
            {
                Text = label,
                FontSize = 11.8,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(58, 70, 88)),
                VerticalAlignment = VerticalAlignment.Center
            };
            _subTexts.Add(tb);
            return BuildHoverChip(tb, onClick);
        }

        private Border BuildHoverChip(UIElement child, Action onClick)
        {
            var bd = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 3, 7, 3),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = child
            };
            bd.MouseEnter += (s, e) => bd.Background = _hoverChipBrush;
            bd.MouseLeave += (s, e) => bd.Background = Brushes.Transparent;
            bd.MouseLeftButtonUp += (s, e) => { if (onClick != null) onClick(); };
            return bd;
        }

        public void SetActiveAppName(string name, string imeLabel)
        {
            if (!string.IsNullOrEmpty(name) && _activeAppText.Text != name)
                _activeAppText.Text = name;
            if (!string.IsNullOrEmpty(imeLabel) && _imeText.Text != imeLabel)
                _imeText.Text = imeLabel;
        }

        public void SetFullscreenHidden(bool hidden)
        {
            if (_hiddenForFullscreen == hidden) return;
            _hiddenForFullscreen = hidden;
            if (hidden) { UnregisterAppBar(); Hide(); }
            else { Show(); RegisterAppBar(); }
        }

        public void RefreshForDisplayChange()
        {
            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            if (_appBarRegistered) { UnregisterAppBar(); RegisterAppBar(); }
        }

        private void RegisterAppBar()
        {
            if (_hwnd == IntPtr.Zero || _appBarRegistered) return;
            try
            {
                var source = PresentationSource.FromVisual(this);
                double scaleX = (source != null && source.CompositionTarget != null) ? source.CompositionTarget.TransformToDevice.M11 : 1.0;
                double scaleY = (source != null && source.CompositionTarget != null) ? source.CompositionTarget.TransformToDevice.M22 : 1.0;

                var abd = new Native.APPBARDATA();
                abd.cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA));
                abd.hWnd = _hwnd;
                abd.uEdge = Native.ABE_TOP;
                Native.SHAppBarMessage(Native.ABM_NEW, ref abd);

                abd.rc.left = 0;
                abd.rc.top = 0;
                abd.rc.right = (int)Math.Round(SystemParameters.PrimaryScreenWidth * scaleX);
                abd.rc.bottom = (int)Math.Round(ReserveHeight * scaleY);
                Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
                abd.rc.bottom = abd.rc.top + (int)Math.Round(ReserveHeight * scaleY);
                Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
                _appBarRegistered = true;
            }
            catch { }
        }

        public void UnregisterAppBar()
        {
            if (_hwnd == IntPtr.Zero || !_appBarRegistered) return;
            try
            {
                var abd = new Native.APPBARDATA();
                abd.cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA));
                abd.hWnd = _hwnd;
                Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
                _appBarRegistered = false;
            }
            catch { }
        }

        private static ulong ToUInt64(Native.FILETIME ft)
        {
            return ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;
        }

        private void UpdateClockAndStats()
        {
            DateTime now = DateTime.Now;
            _dateText.Text = string.Format("{0} {1}", L10n.FormatDockShortDate(now), L10n.GetWeekdayShort(now.DayOfWeek));
            _timeText.Text = now.ToString("HH:mm");

            try
            {
                Native.FILETIME idleFt, kernFt, userFt;
                int cpuPct = 0;
                if (Native.GetSystemTimes(out idleFt, out kernFt, out userFt))
                {
                    ulong idle = ToUInt64(idleFt), kern = ToUInt64(kernFt), user = ToUInt64(userFt);
                    if (_hasCpuSample)
                    {
                        ulong dIdle = idle - _prevIdle;
                        ulong dTot = (kern - _prevKernel) + (user - _prevUser);
                        if (dTot > 0) cpuPct = (int)Math.Round(Math.Max(0.0, Math.Min(100.0, (1.0 - (double)dIdle / dTot) * 100.0)));
                    }
                    _prevIdle = idle; _prevKernel = kern; _prevUser = user;
                    _hasCpuSample = true;
                }

                var mem = new Native.MEMORYSTATUSEX();
                mem.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
                Native.GlobalMemoryStatusEx(ref mem);
                _cpuText.Text = cpuPct + "%";
                _memText.Text = mem.dwMemoryLoad + "%";
            }
            catch { }
        }
    }

    internal static class UnreadBadgeVisuals
    {
        public static Border CreateBadge(out TextBlock txt, out ScaleTransform scaleTf, bool largeTile)
        {
            double h = largeTile ? 19.0 : 17.5;
            double minW = h;
            scaleTf = new ScaleTransform(0.0, 0.0);
            txt = ThemePalette.Tabular(new TextBlock
            {
                Text = "",
                FontSize = largeTile ? 10.5 : 9.8,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -0.5, 0, 0)
            });

            var bd = new Border
            {
                MinWidth = minW,
                Height = h,
                CornerRadius = new CornerRadius(h * 0.5),
                Padding = new Thickness(4.5, 0, 4.5, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = largeTile ? new Thickness(0, -3, -4, 0) : new Thickness(0, -3, -3, 0),
                Background = new LinearGradientBrush(Color.FromRgb(255, 69, 58), Color.FromRgb(230, 38, 30), new Point(0, 0), new Point(0, 1)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(240, 255, 255, 255)),
                BorderThickness = new Thickness(1.4),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = scaleTf,
                Opacity = 0.0,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Child = txt
            };
            return bd;
        }

        public static void ApplyState(Border badge, TextBlock txt, ScaleTransform sc, ref string currentVal, string nextVal, bool animate, TranslateTransform iconBounce = null)
        {
            string cur = currentVal ?? "";
            string nxt = nextVal ?? "";
            if (string.Equals(cur, nxt, StringComparison.Ordinal)) return;
            currentVal = nxt;
            if (badge == null || txt == null || sc == null) return;

            if (string.IsNullOrEmpty(nxt))
            {
                if (!animate)
                {
                    badge.BeginAnimation(UIElement.OpacityProperty, null);
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    sc.ScaleX = 0.0; sc.ScaleY = 0.0;
                    badge.Opacity = 0.0;
                    badge.Visibility = Visibility.Collapsed;
                    return;
                }
                var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
                var sOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(165)) { EasingFunction = easeIn };
                var oOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = easeIn };
                oOut.Completed += (s, e) =>
                {
                    if (string.IsNullOrEmpty(txt.Text)) badge.Visibility = Visibility.Collapsed;
                };
                txt.Text = "";
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, sOut);
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, sOut);
                badge.BeginAnimation(UIElement.OpacityProperty, oOut);
                return;
            }

            txt.Text = nxt;
            badge.Visibility = Visibility.Visible;

            if (!animate)
            {
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                badge.BeginAnimation(UIElement.OpacityProperty, null);
                sc.ScaleX = 1.0; sc.ScaleY = 1.0;
                badge.Opacity = 1.0;
                return;
            }

            if (string.IsNullOrEmpty(cur))
            {
                // Elastic iOS Spring Pop-In (0 -> 1.0 with joyful overshoot!)
                var spring = new BackEase { Amplitude = 0.56, EasingMode = EasingMode.EaseOut };
                var sIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(280)) { EasingFunction = spring };
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, sIn);
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, sIn);
                badge.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(145)));
            }
            else
            {
                // Crisp Heartbeat Count-Up Pulse (1.34 -> 1.0)
                var pulse = new BackEase { Amplitude = 0.42, EasingMode = EasingMode.EaseOut };
                var sPulse = new DoubleAnimation(1.34, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = pulse };
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, sPulse);
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, sPulse);
                badge.Opacity = 1.0;
            }

            if (iconBounce != null)
            {
                var hop = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(260) };
                hop.KeyFrames.Add(new SplineDoubleKeyFrame(-4.5, KeyTime.FromPercent(0.38), new KeySpline(0.2, 0.9, 0.3, 1.0)));
                hop.KeyFrames.Add(new SplineDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0), new KeySpline(0.3, 0.0, 0.2, 1.0)));
                iconBounce.BeginAnimation(TranslateTransform.YProperty, hop);
            }
        }

        public static void AnimateIconRefresh(Image img, ScaleTransform popScale, BitmapSource newBmp)
        {
            if (img == null || newBmp == null) return;
            img.Source = newBmp;
            img.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.66, 1.0, TimeSpan.FromMilliseconds(185)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            if (popScale != null)
            {
                var pop = new DoubleAnimation(1.15, 1.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut } };
                popScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                popScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
        }
    }

    public class LaunchpadWindow : Window
    {
        private readonly AppsConfig _cfg;
        private readonly List<AppEntry> _allApps;
        private readonly Dictionary<string, BitmapSource> _icons;
        private readonly WrapPanel _grid;
        private readonly ScrollViewer _scroll;
        private readonly TextBox _searchBox;
        private readonly TextBlock _placeholder;
        private readonly TextBlock _countText;
        private readonly Border _manageBtn;
        private readonly TextBlock _manageBtnText;
        private readonly Border _manageBar;
        private readonly TextBlock _manageHintText;
        private readonly Border _restoreAllBtn;
        private List<AppEntry> _lastFiltered = new List<AppEntry>();
        private readonly List<Border> _tiles = new List<Border>();
        private readonly List<Button> _catButtons = new List<Button>();
        private readonly string[] _cats = { "全部", "系统应用", "浏览器", "社交", "AI与开发", "创作与办公", "游戏与娱乐", "系统与工具" };
        private int _activeCatIndex = 0;
        private int _selectedIndex = -1;
        private bool _manageMode = false;
        private readonly Grid _panelHost;
        private readonly ScaleTransform _panelScale;
        private readonly bool _showLabels;
        private readonly Action _onOpenSettings;
        private readonly Action _onHiddenChanged;
        private sealed class LaunchpadTileLiveRef
        {
            public AppEntry App;
            public string BadgeKey;
            public Image IconImage;
            public ScaleTransform IconPopScale;
            public Border BadgeBorder;
            public TextBlock BadgeText;
            public ScaleTransform BadgeScale;
            public string CurrentBadge = "";
        }

        private readonly Dictionary<string, List<IntPtr>> _runningByApp;
        private readonly Dictionary<string, string> _unreadBadges;
        private readonly HashSet<string> _bakedBadgePaths;
        private readonly List<LaunchpadTileLiveRef> _liveTiles = new List<LaunchpadTileLiveRef>();
        private readonly IntPtr _activeFgHwnd;
        private readonly string _theme;
        private readonly bool _isDark;
        private readonly Brush _mainBr;
        private readonly Brush _subBr;
        private readonly Brush _subtleBg;
        private readonly Brush _selBg;
        private readonly Brush _selBorder;
        private readonly Color _accentCol;
        private const int GridCols = 9;

        public LaunchpadWindow(
            AppsConfig cfg,
            Dictionary<string, BitmapSource> icons,
            bool showLabels,
            Action onOpenSettings,
            Action onHiddenChanged = null,
            Dictionary<string, List<IntPtr>> runningByApp = null,
            IntPtr activeFgHwnd = default(IntPtr),
            string theme = "light",
            Dictionary<string, string> unreadBadges = null,
            HashSet<string> bakedBadgePaths = null)
        {
            _cfg = cfg ?? AppsConfig.CreatePortableDefault();
            _allApps = _cfg.Apps ?? new List<AppEntry>();
            _icons = icons;
            _showLabels = showLabels;
            _onOpenSettings = onOpenSettings;
            _onHiddenChanged = onHiddenChanged;
            _runningByApp = runningByApp ?? new Dictionary<string, List<IntPtr>>(StringComparer.OrdinalIgnoreCase);
            _unreadBadges = unreadBadges != null
                ? new Dictionary<string, string>(unreadBadges, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _bakedBadgePaths = bakedBadgePaths != null
                ? new HashSet<string>(bakedBadgePaths, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _activeFgHwnd = activeFgHwnd;
            _theme = string.IsNullOrEmpty(theme) ? "light" : theme;
            _isDark = string.Equals(_theme, "dark", StringComparison.OrdinalIgnoreCase);
            _accentCol = ThemePalette.GetAccentColor(_theme);
            _mainBr = FrozenBrushCache.Get(_isDark ? Color.FromRgb(243, 246, 250) : Color.FromRgb(15, 23, 42));
            _subBr = FrozenBrushCache.Get(_isDark ? Color.FromRgb(166, 176, 192) : Color.FromRgb(100, 116, 139));
            _subtleBg = FrozenBrushCache.Get(_isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(22, 15, 23, 42));
            _selBg = FrozenBrushCache.Get(_isDark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(195, 255, 255, 255));
            _selBorder = FrozenBrushCache.Get(_isDark ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(55, 15, 23, 42));

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = FrozenBrushCache.Get(_isDark ? Color.FromArgb(156, 8, 12, 20) : Color.FromArgb(140, 240, 244, 250));
            Topmost = true;
            ShowInTaskbar = false;
            WindowState = WindowState.Maximized;
            FontFamily = L10n.UiFont;

            var root = new Grid { Background = Brushes.Transparent };
            root.MouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource == root)
                    CloseSmooth();
            };

            _panelScale = new ScaleTransform(0.95, 0.95);
            _panelHost = new Grid
            {
                Width = 1044,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransform = _panelScale,
                RenderTransformOrigin = new Point(0.5, 0.5),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };

            Color fTop, fBot, sTop, sBot, oLine, tM, tS, dotN;
            ThemePalette.GetGlassColors(_theme, 0.94, out fTop, out fBot, out sTop, out sBot, out oLine, out tM, out tS, out dotN);

            _panelHost.Children.Add(new Rectangle { RadiusX = 35, RadiusY = 35, Margin = new Thickness(-10, -5, -10, -14), Fill = FrozenBrushCache.Get(Color.FromArgb(6, 15, 23, 42)), IsHitTestVisible = false });
            _panelHost.Children.Add(new Rectangle { RadiusX = 33, RadiusY = 33, Margin = new Thickness(-7, -3, -7, -10), Fill = FrozenBrushCache.Get(Color.FromArgb(9, 15, 23, 42)), IsHitTestVisible = false });
            _panelHost.Children.Add(new Rectangle { RadiusX = 31, RadiusY = 31, Margin = new Thickness(-4.5, -1.5, -4.5, -6.5), Fill = FrozenBrushCache.Get(Color.FromArgb(12, 15, 23, 42)), IsHitTestVisible = false });
            _panelHost.Children.Add(new Rectangle { RadiusX = 29.5, RadiusY = 29.5, Margin = new Thickness(-2, -0.5, -2, -3.5), Fill = FrozenBrushCache.Get(Color.FromArgb(16, 15, 23, 42)), IsHitTestVisible = false });
            _panelHost.Children.Add(new Rectangle { RadiusX = 28.5, RadiusY = 28.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(oLine), StrokeThickness = 1.0, IsHitTestVisible = false });
            _panelHost.Children.Add(new Rectangle
            {
                RadiusX = 28, RadiusY = 28,
                Fill = new LinearGradientBrush(fTop, fBot, new Point(0, 0), new Point(0, 1)),
                Stroke = new LinearGradientBrush(sTop, sBot, new Point(0, 0), new Point(0, 1)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            });

            var contentBox = new Border { Padding = new Thickness(38, 28, 38, 30), MaxHeight = 760, Background = Brushes.Transparent };
            var stack = new StackPanel();

            var header = new DockPanel { Margin = new Thickness(6, 0, 6, 16) };
            var title = new TextBlock { Text = L10n.T("lp_title"), FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = _mainBr, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(title, Dock.Left);

            _countText = new TextBlock { FontSize = 12, Foreground = _subBr, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 2, 0, 0) };
            DockPanel.SetDock(_countText, Dock.Left);

            var closeBtn = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14),
                Background = _subtleBg,
                Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right,
                Child = new TextBlock { Text = "✕", FontSize = 11.5, Foreground = _mainBr, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            closeBtn.MouseLeftButtonUp += (s, e) => CloseSmooth();
            closeBtn.MouseEnter += (s, e) => closeBtn.Opacity = 0.78;
            closeBtn.MouseLeave += (s, e) => closeBtn.Opacity = 1.0;
            DockPanel.SetDock(closeBtn, Dock.Right);

            var customBtn = new Border
            {
                Height = 28, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0),
                Background = _subtleBg,
                Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right,
                Child = new TextBlock { Text = L10n.T("lp_custom_btn"), FontSize = 11.5, Foreground = _mainBr, VerticalAlignment = VerticalAlignment.Center }
            };
            customBtn.MouseEnter += (s, e) => customBtn.Opacity = 0.78;
            customBtn.MouseLeave += (s, e) => customBtn.Opacity = 1.0;
            customBtn.MouseLeftButtonUp += (s, e) => { CloseSmooth(); if (onOpenSettings != null) onOpenSettings(); };
            DockPanel.SetDock(customBtn, Dock.Right);

            _manageBtnText = new TextBlock { Text = L10n.T("lp_manage_btn"), FontSize = 11.5, Foreground = _mainBr, VerticalAlignment = VerticalAlignment.Center };
            _manageBtn = new Border
            {
                Height = 28, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0),
                Background = _subtleBg,
                Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right,
                Child = _manageBtnText
            };
            _manageBtn.MouseEnter += (s, e) => _manageBtn.Opacity = 0.80;
            _manageBtn.MouseLeave += (s, e) => _manageBtn.Opacity = 1.0;
            _manageBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                _manageMode = !_manageMode;
                _selectedIndex = -1;
                SyncManageChrome();
                RenderGrid();
            };
            DockPanel.SetDock(_manageBtn, Dock.Right);

            header.Children.Add(title);
            header.Children.Add(_countText);
            header.Children.Add(closeBtn);
            header.Children.Add(customBtn);
            header.Children.Add(_manageBtn);
            stack.Children.Add(header);

            // Manage-visibility helper strip (only visible while user toggles "管理隐藏")
            var manageDp = new DockPanel();
            _restoreAllBtn = new Border
            {
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(10, 4, 10, 4),
                Background = FrozenBrushCache.Get(Color.FromArgb(30, _accentCol.R, _accentCol.G, _accentCol.B)),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = L10n.T("lp_restore_all"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(_accentCol) }
            };
            _restoreAllBtn.MouseEnter += (s, e) => _restoreAllBtn.Opacity = 0.80;
            _restoreAllBtn.MouseLeave += (s, e) => _restoreAllBtn.Opacity = 1.0;
            _restoreAllBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_cfg.UnhideAllApps())
                {
                    if (_onHiddenChanged != null) _onHiddenChanged();
                    SyncManageChrome();
                    RenderGrid();
                }
            };
            DockPanel.SetDock(_restoreAllBtn, Dock.Right);
            _manageHintText = new TextBlock { FontSize = 12, Foreground = _mainBr, VerticalAlignment = VerticalAlignment.Center };
            manageDp.Children.Add(_restoreAllBtn);
            manageDp.Children.Add(_manageHintText);
            _manageBar = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 7, 10, 7),
                Margin = new Thickness(4, 0, 4, 12),
                Background = FrozenBrushCache.Get(Color.FromArgb((byte)(_isDark ? 36 : 20), _accentCol.R, _accentCol.G, _accentCol.B)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb((byte)(_isDark ? 72 : 45), _accentCol.R, _accentCol.G, _accentCol.B)),
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed,
                Child = manageDp
            };
            stack.Children.Add(_manageBar);

            var searchBorder = new Border
            {
                CornerRadius = new CornerRadius(15),
                Background = FrozenBrushCache.Get(_isDark ? Color.FromArgb(140, 15, 20, 30) : Color.FromArgb(195, 241, 245, 249)),
                BorderBrush = FrozenBrushCache.Get(_isDark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(55, 148, 163, 184)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(15, 9, 15, 9),
                Margin = new Thickness(4, 0, 4, 15)
            };
            var searchRow = new DockPanel();
            var searchGlyph = new TextBlock { Text = "\uE721", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Foreground = _subBr, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
            DockPanel.SetDock(searchGlyph, Dock.Left);

            var textHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
            _placeholder = new TextBlock { Text = L10n.T("lp_ph"), FontSize = 13.5, Foreground = _subBr, Opacity = 0.75, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
            _searchBox = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 13.5, Foreground = _mainBr, VerticalAlignment = VerticalAlignment.Center, CaretBrush = FrozenBrushCache.Get(_accentCol) };
            _searchBox.TextChanged += (s, e) =>
            {
                _placeholder.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
                _selectedIndex = string.IsNullOrEmpty(_searchBox.Text) ? -1 : 0;
                RenderGrid();
            };
            textHost.Children.Add(_placeholder);
            textHost.Children.Add(_searchBox);
            searchRow.Children.Add(searchGlyph);
            searchRow.Children.Add(textHost);
            searchBorder.Child = searchRow;
            stack.Children.Add(searchBorder);

            var catBar = new WrapPanel { Margin = new Thickness(4, 0, 4, 16) };
            for (int i = 0; i < _cats.Length; i++)
            {
                int idx = i;
                var btn = new Button
                {
                    Content = L10n.LocalizeCategory(_cats[i]), Margin = new Thickness(0, 0, 8, 4), Padding = new Thickness(14, 6, 14, 6),
                    FontSize = 12.5, Cursor = Cursors.Hand, BorderThickness = new Thickness(0), Focusable = false,
                    Template = BuildPillButtonTemplate()
                };
                btn.Click += (s, e) => SelectCategory(idx);
                _catButtons.Add(btn);
                catBar.Children.Add(btn);
            }
            stack.Children.Add(catBar);

            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 520, Padding = new Thickness(2, 0, 4, 0), Focusable = false };
            _scroll.Resources.Add(typeof(ScrollBar), BuildSlimScrollBarStyle());
            _grid = new WrapPanel { ItemWidth = _showLabels ? 112 : 104, ItemHeight = _showLabels ? 112 : 94, HorizontalAlignment = HorizontalAlignment.Center };
            _scroll.Content = _grid;
            stack.Children.Add(_scroll);

            contentBox.Child = stack;
            _panelHost.Children.Add(contentBox);
            root.Children.Add(_panelHost);
            Content = root;

            PreviewKeyDown += OnLaunchpadKeyDown;
            Loaded += (s, e) =>
            {
                Opacity = 0;
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                var scale = new DoubleAnimation(0.955, 1.0, TimeSpan.FromMilliseconds(210)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                BeginAnimation(OpacityProperty, fade);
                _panelScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
                _panelScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
                _searchBox.Focus();
            };

            SyncManageChrome();
            UpdateCatStyles();
            RenderGrid();
        }

        private int CountHiddenPresentApps()
        {
            int c = 0;
            for (int i = 0; i < _allApps.Count; i++)
                if (_cfg.IsAppHidden(_allApps[i])) c++;
            return c;
        }

        private void SyncManageChrome()
        {
            int hiddenCnt = CountHiddenPresentApps();
            if (_manageMode)
            {
                _manageBtn.Background = FrozenBrushCache.Get(_accentCol);
                _manageBtnText.Foreground = _isDark ? FrozenBrushCache.Get(Color.FromRgb(15, 23, 42)) : Brushes.White;
                _manageBtnText.FontWeight = FontWeights.SemiBold;
                _manageBtnText.Text = L10n.T("lp_manage_done");
                _manageHintText.Text = L10n.F("lp_manage_hint", hiddenCnt);
                _restoreAllBtn.Visibility = hiddenCnt > 0 ? Visibility.Visible : Visibility.Collapsed;
                _manageBar.Visibility = Visibility.Visible;
            }
            else
            {
                _manageBtn.Background = _subtleBg;
                _manageBtnText.Foreground = _mainBr;
                _manageBtnText.FontWeight = FontWeights.Normal;
                _manageBtnText.Text = hiddenCnt > 0 ? L10n.F("lp_manage_btn_n", hiddenCnt) : L10n.T("lp_manage_btn");
                _manageBar.Visibility = Visibility.Collapsed;
            }
        }

        private void ToggleHideApp(AppEntry app)
        {
            if (app == null) return;
            bool changed = _cfg.IsAppHidden(app) ? _cfg.UnhideApp(app) : _cfg.HideApp(app);
            if (changed)
            {
                if (_onHiddenChanged != null) _onHiddenChanged();
                SyncManageChrome();
                RenderGrid();
            }
        }

        private void SelectCategory(int idx)
        {
            _activeCatIndex = (idx + _cats.Length) % _cats.Length;
            _selectedIndex = -1;
            UpdateCatStyles();
            RenderGrid();
            _searchBox.Focus();
        }

        private void OnLaunchpadKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (_manageMode)
                {
                    _manageMode = false;
                    SyncManageChrome();
                    RenderGrid();
                }
                else CloseSmooth();
                return;
            }
            if (e.Key == Key.Tab) { e.Handled = true; SelectCategory(_activeCatIndex + ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1)); return; }
            if (_lastFiltered.Count == 0) return;

            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var picked = _lastFiltered[_selectedIndex >= 0 && _selectedIndex < _lastFiltered.Count ? _selectedIndex : 0];
                if (_manageMode) ToggleHideApp(picked);
                else LaunchApp(picked);
                return;
            }
            if (e.Key == Key.Right || e.Key == Key.Left || e.Key == Key.Down || e.Key == Key.Up)
            {
                if (_selectedIndex < 0 && (e.Key == Key.Left || e.Key == Key.Right) && !string.IsNullOrEmpty(_searchBox.Text)) return;
                e.Handled = true;
                if (_selectedIndex < 0) _selectedIndex = 0;
                else if (e.Key == Key.Right) _selectedIndex = Math.Min(_lastFiltered.Count - 1, _selectedIndex + 1);
                else if (e.Key == Key.Left) _selectedIndex = Math.Max(0, _selectedIndex - 1);
                else if (e.Key == Key.Down) _selectedIndex = Math.Min(_lastFiltered.Count - 1, _selectedIndex + GridCols);
                else if (e.Key == Key.Up) _selectedIndex = Math.Max(0, _selectedIndex - GridCols);
                UpdateTileSelectionVisuals();
            }
        }

        private void LaunchApp(AppEntry app)
        {
            try
            {
                if (app.Path != null && (app.Path.Equals("lucdock:settings", StringComparison.OrdinalIgnoreCase) || app.Path.Equals("macdock:settings", StringComparison.OrdinalIgnoreCase)))
                {
                    CloseSmooth();
                    if (_onOpenSettings != null) _onOpenSettings();
                    return;
                }

                // If app is already open (has running dot) and Shift is NOT held -> focus existing window cleanly!
                bool forceNew = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                List<IntPtr> openHwnds;
                if (!forceNew && _runningByApp != null && _runningByApp.TryGetValue(app.Name ?? "", out openHwnds) && openHwnds != null)
                {
                    var alive = openHwnds.FirstOrDefault(h => Native.IsWindow(h));
                    if (alive != IntPtr.Zero)
                    {
                        CloseSmooth();
                        Native.ForceForeground(alive);
                        return;
                    }
                }

                if (app.Path != null && app.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    Process.Start("explorer.exe", app.Path);
                else
                    Process.Start(new ProcessStartInfo(app.Path) { UseShellExecute = true });
            }
            catch { }
            CloseSmooth();
        }

        private Style BuildSlimScrollBarStyle()
        {
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                "<Setter Property='Width' Value='6'/><Setter Property='MinWidth' Value='6'/><Setter Property='Background' Value='Transparent'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>" +
                "<Track Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb><Thumb.Template>" +
                "<ControlTemplate TargetType='Thumb'><Border CornerRadius='3' Background='#5564748B'/></ControlTemplate>" +
                "</Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter></Style>";
            return (Style)XamlReader.Parse(xaml);
        }

        private ControlTemplate BuildPillButtonTemplate()
        {
            var template = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            template.VisualTree = bd;
            return template;
        }

        private void UpdateCatStyles()
        {
            var activeBg = FrozenBrushCache.Get(_isDark ? Color.FromRgb(76, 194, 255) : Color.FromRgb(15, 23, 42));
            var activeFg = _isDark ? FrozenBrushCache.Get(Color.FromRgb(15, 23, 42)) : Brushes.White;
            for (int i = 0; i < _catButtons.Count; i++)
            {
                bool active = (i == _activeCatIndex);
                _catButtons[i].Background = active ? activeBg : _subtleBg;
                _catButtons[i].Foreground = active ? activeFg : _mainBr;
                _catButtons[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private void RenderGrid()
        {
            _grid.Children.Clear();
            _tiles.Clear();
            _liveTiles.Clear();
            string q = (_searchBox.Text ?? "").Trim().ToLowerInvariant();
            string cat = _cats[_activeCatIndex];

            var filtered = _allApps.Where(a =>
                (_manageMode || !_cfg.IsAppHidden(a)) &&
                (cat == "全部" || a.Category == cat) &&
                (q.Length == 0 || a.Name.ToLowerInvariant().Contains(q) || L10n.LocalizeAppName(a.Name).ToLowerInvariant().Contains(q) || a.Category.ToLowerInvariant().Contains(q) || L10n.LocalizeCategory(a.Category).ToLowerInvariant().Contains(q))).ToList();
            _lastFiltered = filtered;

            _countText.Text = L10n.F("lp_count", filtered.Count);
            if (_selectedIndex >= filtered.Count) _selectedIndex = filtered.Count > 0 ? 0 : -1;

            for (int i = 0; i < filtered.Count; i++)
            {
                var app = filtered[i];
                int tileIdx = i;
                bool isHidden = _cfg.IsAppHidden(app);
                var tileScale = new ScaleTransform(1.0, 1.0);
                var tile = new Border
                {
                    Width = _showLabels ? 100 : 88, Height = _showLabels ? 100 : 82, Margin = new Thickness(6), CornerRadius = new CornerRadius(20),
                    Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1.2),
                    Cursor = Cursors.Hand, RenderTransform = tileScale, RenderTransformOrigin = new Point(0.5, 0.5)
                };

                BitmapSource bmp;
                if (!_icons.TryGetValue(app.Path, out bmp) || bmp == null)
                {
                    bmp = Native.LoadIconForApp(app, 128);
                    if (bmp != null) _icons[app.Path] = bmp;
                }
                double icoSz = _showLabels ? 52 : 56;
                var iconPopScale = new ScaleTransform(1.0, 1.0);
                var img = new Image
                {
                    Source = bmp, Width = icoSz, Height = icoSz, Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Opacity = isHidden ? 0.34 : 1.0,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = iconPopScale
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

                var iconHost = new Grid { Width = icoSz, Height = icoSz, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                iconHost.Children.Add(img);

                TextBlock lpBadgeTxt;
                ScaleTransform lpBadgeSc;
                var lpBadge = UnreadBadgeVisuals.CreateBadge(out lpBadgeTxt, out lpBadgeSc, true);
                if (!_manageMode && !isHidden) iconHost.Children.Add(lpBadge);

                string badgeKey = Native.NormalizeBadgeAppKey(!string.IsNullOrEmpty(app.Name) ? app.Name : app.Path);
                var liveRef = new LaunchpadTileLiveRef
                {
                    App = app,
                    BadgeKey = badgeKey,
                    IconImage = img,
                    IconPopScale = iconPopScale,
                    BadgeBorder = lpBadge,
                    BadgeText = lpBadgeTxt,
                    BadgeScale = lpBadgeSc
                };
                if (!_manageMode && !isHidden && !string.IsNullOrEmpty(badgeKey) && !_bakedBadgePaths.Contains(app.Path ?? ""))
                {
                    string initBadge;
                    if (_unreadBadges.TryGetValue(badgeKey, out initBadge) && !string.IsNullOrEmpty(initBadge))
                        UnreadBadgeVisuals.ApplyState(lpBadge, lpBadgeTxt, lpBadgeSc, ref liveRef.CurrentBadge, initBadge, false);
                }
                _liveTiles.Add(liveRef);

                List<IntPtr> appHwnds = null;
                bool isRunning = !isHidden && _runningByApp != null && _runningByApp.TryGetValue(app.Name ?? "", out appHwnds) && appHwnds != null && appHwnds.Any(h => Native.IsWindow(h));
                bool isActive = isRunning && _activeFgHwnd != IntPtr.Zero && appHwnds.Contains(_activeFgHwnd);

                var indicatorDot = new Border
                {
                    Width = isActive ? 14 : 4.5,
                    Height = isActive ? 3 : 4.5,
                    CornerRadius = new CornerRadius(isActive ? 1.5 : 2.25),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 5, 0, 0),
                    Background = isActive
                        ? FrozenBrushCache.Get(_accentCol)
                        : FrozenBrushCache.Get(_isDark ? Color.FromArgb(205, 241, 245, 249) : Color.FromArgb(190, 30, 41, 59)),
                    Opacity = isRunning ? 1.0 : 0.0
                };

                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                sp.Children.Add(iconHost);
                if (_showLabels || _manageMode)
                {
                    sp.Children.Add(new TextBlock
                    {
                        Text = L10n.LocalizeAppName(app.Name), FontSize = 10.5, Foreground = _mainBr, Opacity = isHidden ? 0.45 : 1.0,
                        TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 84, Margin = new Thickness(0, 3, 0, 0)
                    });
                }
                if (!_manageMode) sp.Children.Add(indicatorDot);

                if (_manageMode)
                {
                    var cellGrid = new Grid();
                    cellGrid.Children.Add(sp);
                    var badge = new Border
                    {
                        Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 4, 6, 0),
                        Background = FrozenBrushCache.Get(isHidden ? Color.FromRgb(16, 185, 129) : Color.FromRgb(239, 68, 68)),
                        Child = new TextBlock
                        {
                            Text = isHidden ? "+" : "−",
                            FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, -1, 0, 0)
                        }
                    };
                    cellGrid.Children.Add(badge);
                    tile.Child = cellGrid;
                }
                else
                {
                    tile.Child = sp;
                }

                tile.MouseEnter += (s, e) =>
                {
                    _selectedIndex = tileIdx;
                    UpdateTileSelectionVisuals();
                    var anim = new DoubleAnimation(1.08, TimeSpan.FromMilliseconds(130)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                    tileScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                    tileScale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
                };
                tile.MouseLeave += (s, e) =>
                {
                    var anim = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                    tileScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                    tileScale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
                    if (_selectedIndex == tileIdx) { _selectedIndex = -1; UpdateTileSelectionVisuals(); }
                };
                var captured = app;
                tile.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (_manageMode) ToggleHideApp(captured);
                    else LaunchApp(captured);
                };
                tile.MouseRightButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    var cm = new ContextMenu { Resources = FluentFlyoutTheme.BuildContextMenuResources(_theme) };
                    if (Native.IsRecycleBinPath(captured.Path))
                    {
                        long cnt = Native.QueryRecycleBinCount();
                        var mOpen = new MenuItem { Header = L10n.T("m_open_bin") };
                        mOpen.Click += (s2, e2) => LaunchApp(captured);
                        cm.Items.Add(mOpen);
                        var mEmpty = new MenuItem
                        {
                            Header = cnt > 0 ? L10n.F("m_empty_bin_n", cnt) : L10n.T("m_empty_bin_0"),
                            IsEnabled = cnt > 0
                        };
                        mEmpty.Click += (s2, e2) =>
                        {
                            CloseSmooth();
                            Native.EmptyRecycleBinAsync(null);
                        };
                        cm.Items.Add(mEmpty);
                    }
                    else
                    {
                        var mOpen = new MenuItem { Header = L10n.T("lp_open_app") };
                        mOpen.Click += (s2, e2) => LaunchApp(captured);
                        cm.Items.Add(mOpen);
                    }
                    cm.Items.Add(new Separator());
                    bool curHidden = _cfg.IsAppHidden(captured);
                    var mToggleHide = new MenuItem { Header = curHidden ? L10n.T("lp_unhide_app") : L10n.T("lp_hide_app") };
                    mToggleHide.Click += (s2, e2) => ToggleHideApp(captured);
                    cm.Items.Add(mToggleHide);
                    cm.PlacementTarget = tile;
                    cm.Placement = PlacementMode.MousePoint;
                    cm.IsOpen = true;
                };
                _tiles.Add(tile);
                _grid.Children.Add(tile);
            }
            UpdateTileSelectionVisuals();
        }

        private void UpdateTileSelectionVisuals()
        {
            for (int i = 0; i < _tiles.Count; i++)
            {
                bool sel = (i == _selectedIndex);
                _tiles[i].Background = sel ? _selBg : Brushes.Transparent;
                _tiles[i].BorderBrush = sel ? _selBorder : Brushes.Transparent;
            }
        }

        private bool _closing;
        public void UpdateLiveIcon(string appPath, BitmapSource newBmp, bool hasBakedBadge)
        {
            if (string.IsNullOrEmpty(appPath) || newBmp == null) return;
            if (hasBakedBadge) _bakedBadgePaths.Add(appPath);
            else _bakedBadgePaths.Remove(appPath);
            for (int i = 0; i < _liveTiles.Count; i++)
            {
                var t = _liveTiles[i];
                if (t.App != null && string.Equals(t.App.Path, appPath, StringComparison.OrdinalIgnoreCase))
                {
                    UnreadBadgeVisuals.AnimateIconRefresh(t.IconImage, t.IconPopScale, newBmp);
                    if (hasBakedBadge)
                        UnreadBadgeVisuals.ApplyState(t.BadgeBorder, t.BadgeText, t.BadgeScale, ref t.CurrentBadge, "", true);
                }
            }
        }

        public void UpdateLiveBadges(Dictionary<string, string> badges)
        {
            _unreadBadges.Clear();
            if (badges != null)
            {
                foreach (var kv in badges) _unreadBadges[kv.Key] = kv.Value;
            }
            if (_manageMode) return;
            for (int i = 0; i < _liveTiles.Count; i++)
            {
                var t = _liveTiles[i];
                if (t.App == null || _cfg.IsAppHidden(t.App)) continue;
                string next = "";
                if (!string.IsNullOrEmpty(t.BadgeKey) && !_bakedBadgePaths.Contains(t.App.Path ?? ""))
                    _unreadBadges.TryGetValue(t.BadgeKey, out next);
                UnreadBadgeVisuals.ApplyState(t.BadgeBorder, t.BadgeText, t.BadgeScale, ref t.CurrentBadge, next ?? "", true);
            }
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            var scale = new DoubleAnimation(_panelScale.ScaleX, 0.96, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            fade.Completed += (s, e) => Close();
            BeginAnimation(OpacityProperty, fade);
            _panelScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
            _panelScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        }
    }

    public class DockSlot
    {
        public string Key;
        public string Name;
        public string LaunchPath;
        public bool IsPinned;
        public bool IsLaunchpad;
        public bool IsStart;
        public bool IsSettingsApp;
        public AppEntry AppEntry;
        public FrameworkElement Container;
        public FrameworkElement IconElement;
        public Image IconImage;
        public ScaleTransform IconPopScale;
        public Border BadgeBorder;
        public TextBlock BadgeText;
        public ScaleTransform BadgeScaleTf;
        public string CurrentBadge = "";
        public Border IndicatorDot;
        public ScaleTransform ScaleTf;
        public TranslateTransform ShiftTf;
        public TranslateTransform BounceTf;
        public TranslateTransform DotShiftTf;
        public double CurScale = 1.0;
        public double TargetScale = 1.0;
        public double RestCenterX;
        public double RestSlotWidth;
        public bool IsExiting;
        public double ExitProgress;
        public double ExitStartScale = 1.0;
        public bool IsEntering;
        public double EnterProgress;
        public List<IntPtr> Hwnds = new List<IntPtr>();
    }

    public class DockWindow : Window
    {
        private readonly string _jsonPath;
        private readonly AppsConfig _cfg;
        private readonly Dictionary<string, BitmapSource> _icons = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, BitmapSource> _dynIcons = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _liveUnreadBadges = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _shortcutIconStamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _bakedBadgeIconPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _iconWatchLock = new object();
        private readonly HashSet<string> _pendingChangedIconPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private DispatcherTimer _iconChangeDebounceTimer;
        private double _lastDynamicIconPollSec = -10.0;
        private double _lastTrayBadgePollSec = -10.0;
        private Dictionary<string, string> _cachedTrayBadges = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private readonly List<DockSlot> _slots = new List<DockSlot>();
        private readonly List<TranslateTransform> _dividers = new List<TranslateTransform>();
        private readonly List<Border> _dividerBorders = new List<Border>();
        private readonly List<int> _dividerAfterSlot = new List<int>();
        private readonly HashSet<string> _pendingEnterKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _pendingDynamicRebuild;
        private bool _fadeZone2Divider;
        private bool _hasCompletedFirstPoll;
        private TranslateTransform _sysModuleShift = new TranslateTransform(0, 0);
        private TextBlock _dockClockTime;
        private TextBlock _dockClockDate;
        private TextBlock _dockImeMain;
        private TextBlock _dockImeSub;
        private ImePickerWindow _imePickerWin;
        private IntPtr _lastExternalFgHwnd = IntPtr.Zero;
        private int _lastImeLangId = 0x0804;
        private bool _lastImeNativeMode = true;
        private IntPtr _kbHook = IntPtr.Zero;
        private Native.LowLevelKeyboardProc _kbHookProc;
        private volatile bool _winSpaceChordActive;
        private volatile bool _winStartMenuMasked;
        private volatile bool _winKeyDown;
        private volatile bool _winComboUsed;
        private readonly List<Tuple<IntPtr, bool>> _desktopClearedWindows = new List<Tuple<IntPtr, bool>>();
        private readonly Dictionary<string, IntPtr> _lastFocusedHwndBySlot = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        private DispatcherTimer _imePollTimer;
        private DispatcherTimer _bootSilentTimer;
        private DateTime _bootSilentEndUtc = DateTime.MinValue;
        private readonly List<FileSystemWatcher> _appWatchers = new List<FileSystemWatcher>();
        private DispatcherTimer _appAutoSyncTimer;
        private DispatcherTimer _appWatchDebounceTimer;
        private int _appSyncInFlight;
        private DateTime _bootUserBypassUntilUtc = DateTime.MinValue;
        private readonly HashSet<IntPtr> _bootMinimizedHwnds = new HashSet<IntPtr>();

        private readonly StackPanel _dockPanel;
        private readonly string _prefsPath;
        private readonly string _readyEventName;
        private bool _readyEventSignaled;
        private GlassBackdropWindow _dockBackdrop;
        private DockPrefs _prefs;
        private SettingsWindow _settingsWin;
        private bool _settingsHiddenByShowDesktop;
        private PowerOverlayWindow _powerWin;
        private StartHubWindow _startHubWin;
        private ControlCenterWindow _controlCenterWin;
        private CalendarPanelWindow _calendarWin;
        private TrayPanelWindow _trayPanelWin;
        private TaskOverviewWindow _taskOverviewWin;
        private DateTime _trayLastClosedUtc = DateTime.MinValue;
        private bool _trayOpeningAsync;
        private readonly List<OverflowAppItem> _overflowItems = new List<OverflowAppItem>();
        private List<WindowInfo> _lastOpenWindows = new List<WindowInfo>();
        private double _effectiveIconSize = 46.0;
        private double _effectiveSlotMargin = 5.0;
        private SpotlightWindow _spotlightWin;
        private DesktopWidgetsWindow _widgetsWin;
        private DesktopShelfWindow _shelfWin;
        private VisualizerWindow _visualizerWin;
        private WindowSwitcherWindow _switcherWin;
        private DispatcherTimer _switcherHoverTimer;
        private DockSlot _pendingHoverSlot;
        private BitmapSource _winStartBmp;
        private BitmapSource _winSearchBmp;
        private BitmapSource _customizerBmp;
        private readonly Grid _pillHost;
        private readonly Rectangle _pillOutline;
        private readonly List<Rectangle> _shadowRings = new List<Rectangle>();
        private readonly Grid _shelfLayer;
        private readonly Rectangle _pill;
        private readonly Grid _dockStage;
        private readonly TranslateTransform _stageTf;
        private double _restPillWidth = 760;

        private string _taskbarMode;
        private string _shellMode; // "topbar", "dockbar", "minimal"
        private TopBarWindow _topBar;
        private LaunchpadWindow _launchpad;

        private double BaseSize { get { return _prefs != null ? _prefs.IconSize : 46.0; } }
        private double MaxScale { get { return _prefs != null ? _prefs.MaxScale : 1.50; } }
        private const double WindowHeight = 232;
        private double BaseBottomMargin { get { return _prefs != null ? _prefs.BottomMargin : 14.0; } }

        private readonly DispatcherTimer _windowPollTimer;
        private readonly DispatcherTimer _idleWatchTimer;
        private readonly DispatcherTimer _dockClockTimer;
        private bool _vsyncActive;
        private double _settledSinceSec;
        private bool _hoverActive;
        private double _mouseX;
        private double _currentShiftY;
        private double _scaleY = 1.0;
        private double _scaleX = 1.0;
        private IntPtr _trayHwnd = IntPtr.Zero;
        private IntPtr _selfHwnd = IntPtr.Zero;
        private IntPtr _primaryMonitor = IntPtr.Zero;
        private bool _isClickThrough;
        private readonly Stopwatch _frameClock = Stopwatch.StartNew();
        private double _lastFrameSec;
        private bool _hasAnimatedSizes;
        private int _pollInFlight;

        private bool _smartAutoHide = true;
        private bool _isFullscreen;
        private bool _isMaximized;
        private bool _revealPeek;
        private double _bottomEdgeDwellStartSec = -1.0;
        private bool _menuOpen;
        private IntPtr _activeFgHwnd = IntPtr.Zero;
        private readonly uint _selfPid = (uint)Process.GetCurrentProcess().Id;
        private readonly StringBuilder _classBuf = new StringBuilder(128);

        // Live tracking state
        private long _recycleBinCount = -1;
        private double _lastBinCheckSec = -10;
        private readonly Dictionary<string, List<IntPtr>> _pinnedHwnds = new Dictionary<string, List<IntPtr>>(StringComparer.OrdinalIgnoreCase);
        private List<DynamicAppGroup> _dynamicGroups = new List<DynamicAppGroup>();
        private string _lastDynamicSignature = "";
        private readonly List<string> _dynamicOrder = new List<string>();
        private ResourceDictionary _menuResources;
        private string _menuResSig = "";
        private double[] _slotExtrasBuf = new double[64];
        private static readonly Brush _dotRunLight = CreateFrozenBrush(Color.FromArgb(185, 30, 41, 59));
        private static readonly Brush _dotRunDark = CreateFrozenBrush(Color.FromArgb(205, 241, 245, 249));

        private static Brush CreateFrozenBrush(Color c)
        {
            var b = FrozenBrushCache.Get(c);
            b.Freeze();
            return b;
        }

        private sealed class PidMetaCacheEntry
        {
            public string ExePath;
            public string ProcName;
            public string Pfn;
            public long CachedTicks;
        }
        private static readonly object _metaCacheLock = new object();
        private static readonly Dictionary<uint, PidMetaCacheEntry> _pidMetaCache = new Dictionary<uint, PidMetaCacheEntry>();
        private static readonly Dictionary<string, string> _exeDescCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _ignoredWindowClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
            "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
            "Shell_InputSwitchTopLevelWindow", "NotifyIconOverflowWindow",
            "TopLevelWindowForOverflowXamlIsland"
        };
        private static readonly HashSet<string> _ignoredProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Rainmeter", "TranslucentTB", "TextInputHost", "SearchHost",
            "StartMenuExperienceHost", "ShellExperienceHost",
            "douyin_tray", "douyin_guard"
        };
        private int _fullscreenPollSkip;

        public DockWindow(AppsConfig cfg, string jsonPath, string prefsPath, DockPrefs prefs, string readyEventName = null)
        {
            _cfg = cfg;
            _jsonPath = jsonPath;
            _prefsPath = prefsPath;
            _prefs = prefs;
            _readyEventName = readyEventName;
            _taskbarMode = _prefs.TaskbarMode;
            _shellMode = _prefs.ShellMode;
            _smartAutoHide = _prefs.SmartAutoHide;
            EnsureMenuResources();

            // FAST BOOT: Only load pinned Dock icons synchronously (cached on disk -> <15ms!)
            foreach (var a in _cfg.Dock)
                if (!_icons.ContainsKey(a.Path)) _icons[a.Path] = Native.LoadIconForApp(a, 256);

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            AllowDrop = true;
            ResizeMode = ResizeMode.NoResize;
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI Variable Text");

            _stageTf = new TranslateTransform(0, 0);
            _dockStage = new Grid
            {
                Height = WindowHeight,
                RenderTransform = _stageTf,
                Background = Brushes.Transparent
            };

            _pillHost = new Grid
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, BaseBottomMargin),
                ClipToBounds = false
            };

            _shelfLayer = new Grid
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                Height = BaseSize + 30,
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };

            var s1 = new Rectangle { RadiusX = 30, RadiusY = 30, Margin = new Thickness(-8, -2, -8, -11), Fill = FrozenBrushCache.Get(Color.FromArgb(5, 10, 15, 28)), IsHitTestVisible = false };
            var s2 = new Rectangle { RadiusX = 28, RadiusY = 28, Margin = new Thickness(-5, -1, -5, -7), Fill = FrozenBrushCache.Get(Color.FromArgb(8, 10, 15, 28)), IsHitTestVisible = false };
            var s3 = new Rectangle { RadiusX = 26, RadiusY = 26, Margin = new Thickness(-2.5, 0, -2.5, -4), Fill = FrozenBrushCache.Get(Color.FromArgb(10, 10, 15, 28)), IsHitTestVisible = false };
            var s4 = new Rectangle { RadiusX = 24.5, RadiusY = 24.5, Margin = new Thickness(-1, 0, -1, -2), Fill = FrozenBrushCache.Get(Color.FromArgb(12, 10, 15, 28)), IsHitTestVisible = false };
            _shadowRings.Add(s1); _shadowRings.Add(s2); _shadowRings.Add(s3); _shadowRings.Add(s4);
            _shelfLayer.Children.Add(s1); _shelfLayer.Children.Add(s2); _shelfLayer.Children.Add(s3); _shelfLayer.Children.Add(s4);

            _pillOutline = new Rectangle { RadiusX = 24.5, RadiusY = 24.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(Color.FromArgb(38, 15, 23, 42)), StrokeThickness = 1.0, IsHitTestVisible = false };
            _shelfLayer.Children.Add(_pillOutline);

            _pill = new Rectangle
            {
                RadiusX = 24, RadiusY = 24, Height = BaseSize + 30,
                Fill = new LinearGradientBrush(Color.FromArgb(228, 255, 255, 255), Color.FromArgb(200, 244, 247, 252), new Point(0, 0), new Point(0, 1)),
                Stroke = new LinearGradientBrush(Color.FromArgb(248, 255, 255, 255), Color.FromArgb(150, 255, 255, 255), new Point(0, 0), new Point(0, 1)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            };
            _shelfLayer.Children.Add(_pill);

            _dockPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(16, 0, 16, 6),
                Background = Brushes.Transparent,
                ClipToBounds = false
            };

            _pillHost.Children.Add(_shelfLayer);
            _pillHost.Children.Add(_dockPanel);
            _dockStage.Children.Add(_pillHost);
            Content = _dockStage;

            ApplyScreenLayout();
            ApplyVisualPrefs();
            RebuildDockVisuals();

            _dockPanel.MouseMove += OnDockMouseMove;
            _dockPanel.MouseLeave += OnDockMouseLeave;
            _dockPanel.MouseRightButtonUp += (s, e) =>
            {
                if (e.Handled) return;
                OpenContextMenu(BuildDockSettingsMenu(), _dockPanel);
                e.Handled = true;
            };

            SourceInitialized += (s, e) =>
            {
                _selfHwnd = new WindowInteropHelper(this).Handle;
                Native.ApplyDockWindowStyles(_selfHwnd, false);
                RefreshDisplayMetrics();
            };
            Loaded += (s, e) =>
            {
                CacheRestCenters();
                ApplyShellMode(_shellMode);

                string todosPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "todos.json");
                Action onExternalPrefsChanged = () =>
                {
                    _prefs.Save(_prefsPath);
                    if (_settingsWin != null && _settingsWin.IsVisible)
                        _settingsWin.RefreshFromPrefs();
                };
                _widgetsWin = new DesktopWidgetsWindow(_prefs, todosPath, onExternalPrefsChanged, () => OpenSettings(2));
                _widgetsWin.Show();

                _shelfWin = new DesktopShelfWindow(_prefs, onExternalPrefsChanged, () => OpenSettings(3));

                _visualizerWin = new VisualizerWindow(_prefs);
                _visualizerWin.Show();

                // Warm Launchpad icons & Spotlight Start-Menu app index asynchronously so cold boot stays instant!
                SpotlightIndex.WarmUpAsync();
                var appsCopy = _cfg.Apps.ToList();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    foreach (var a in appsCopy)
                    {
                        if (string.IsNullOrEmpty(a.Path)) continue;
                        bool exists = false;
                        Dispatcher.Invoke(new Action(() => exists = _icons.ContainsKey(a.Path)));
                        if (exists) continue;
                        var bmp = Native.LoadIconForApp(a, 128);
                        if (bmp != null)
                        {
                            var capturedPath = a.Path;
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (!_icons.ContainsKey(capturedPath)) _icons[capturedPath] = bmp;
                            }));
                        }
                    }
                });

                WakeVSync();
            };
            ContentRendered += (s, e) =>
            {
                try
                {
                    File.WriteAllText(
                        System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "last_boot_ms.txt"),
                        Program.BootTimer.ElapsedMilliseconds.ToString());
                }
                catch { }

                if (!_readyEventSignaled && !string.IsNullOrEmpty(_readyEventName))
                {
                    _readyEventSignaled = true;
                    Program.SignalReadyEvent(_readyEventName);
                }
            };
            Closed += (s, e) =>
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
                StopVSync();
                if (_idleWatchTimer != null) _idleWatchTimer.Stop();
                if (_windowPollTimer != null) _windowPollTimer.Stop();
                if (_dockClockTimer != null) _dockClockTimer.Stop();
                if (_imePollTimer != null) _imePollTimer.Stop();
                if (_bootSilentTimer != null) _bootSilentTimer.Stop();
                if (_switcherHoverTimer != null) _switcherHoverTimer.Stop();
                UninstallKeyboardHook();
                StopLiveAppAutoSync();
                if (_topBar != null) { _topBar.Close(); _topBar = null; }
                if (_widgetsWin != null) { _widgetsWin.Close(); _widgetsWin = null; }
                if (_shelfWin != null) { _shelfWin.Close(); _shelfWin = null; }
                if (_visualizerWin != null) { _visualizerWin.Close(); _visualizerWin = null; }
                if (_dockBackdrop != null) { _dockBackdrop.Close(); _dockBackdrop = null; }
            };
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            Native.SetTaskbarMode(_taskbarMode);

            _idleWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
            _idleWatchTimer.Tick += OnIdleWatchTick;
            _idleWatchTimer.Start();

            // Background window tracker (~420ms, cached PID/PE metadata -> ultra-low CPU & instant on user clicks)
            _windowPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
            _windowPollTimer.Tick += (s, e) => PollWindowsAsync();
            _windowPollTimer.Start();
            PollWindowsAsync();

            _dockClockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _dockClockTimer.Tick += (s, e) =>
            {
                UpdateDockClockText();
                // Watchdog 1: if Win+Shift+S screenshot or Explorer wakes up the native taskbar while in "hidden" mode, silently re-hide it!
                // (Paused cleanly during NativeTrayBridge's invisible 0x0 UIA query/menu dispatch!)
                if (_taskbarMode == "hidden" && !NativeTrayBridge.IsBusy)
                {
                    IntPtr tray = Native.FindWindow("Shell_TrayWnd", null);
                    if (tray != IntPtr.Zero && Native.IsWindowVisible(tray))
                    {
                        Native.ShowWindow(tray, Native.SW_HIDE);
                        IntPtr sec = Native.FindWindow("Shell_SecondaryTrayWnd", null);
                        if (sec != IntPtr.Zero && Native.IsWindowVisible(sec))
                            Native.ShowWindow(sec, Native.SW_HIDE);
                    }
                }
                // Watchdog 2: self-heal if Dock should be visible but stalled hidden/click-through or buried in Z-order after a screenshot!
                if (!_vsyncActive)
                {
                    UpdateForegroundState();
                    double dShift, dHard;
                    bool dHide;
                    ComputeDockTarget(out dShift, out dHard, out dHide);
                    if (!dHide && (Opacity < 0.98 || _isClickThrough || Math.Abs(_stageTf.Y - dShift) > 1.0))
                    {
                        EnsureDockTopmost();
                        WakeVSync();
                    }
                }
            };
            _dockClockTimer.Start();

            // Fast 250ms lightweight IME polling so Dock shows real-time 中/英/ENG/あ immediately on Shift or Win+Space!
            _imePollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _imePollTimer.Tick += (s, e) => UpdateDockImeVisual();
            _imePollTimer.Start();

            // Seamless Win+Space global hook -> syncs directly to our minimalist Windows 11 ImePickerWindow (no focus steal!)
            InstallKeyboardHook();

            // Boot Silent Minimizer Guardian: automatically minimizes ALL startup app popups during the first 50s after Windows logon!
            MaybeStartBootSilentGuardian();

            // Real-Time Smart App Auto-Discovery Engine: automatically detects newly installed desktop & Microsoft Store apps!
            StartLiveAppAutoSync();

            StartIpcListener();
            if (_taskbarMode == "hidden") NativeTrayBridge.WarmupInBackground();
        }

        private void ApplyVisualPrefs()
        {
            double r = _prefs.CornerRadius;
            double shelfH = BaseSize + 30.0;
            _pillHost.Margin = new Thickness(0, 0, 0, BaseBottomMargin);
            _shelfLayer.Height = shelfH;
            _pill.Height = shelfH;
            _pill.RadiusX = r;
            _pill.RadiusY = r;
            _pillOutline.RadiusX = r + 0.5;
            _pillOutline.RadiusY = r + 0.5;
            double[] offsets = { 6.0, 4.5, 3.0, 1.5 };
            for (int i = 0; i < _shadowRings.Count && i < offsets.Length; i++)
            {
                _shadowRings[i].RadiusX = r + offsets[i];
                _shadowRings[i].RadiusY = r + offsets[i];
            }

            Color fTop, fBot, sTop, sBot, oLine, tMain, tSub, dotN;
            ThemePalette.GetGlassColors(_prefs.Theme, _prefs.GlassOpacity, out fTop, out fBot, out sTop, out sBot, out oLine, out tMain, out tSub, out dotN);
            _pill.Fill = new LinearGradientBrush(fTop, fBot, new Point(0, 0), new Point(0, 1));
            _pill.Stroke = new LinearGradientBrush(sTop, sBot, new Point(0, 0), new Point(0, 1));
            _pill.StrokeThickness = 1.0;
            _pillOutline.Stroke = FrozenBrushCache.Get(oLine);

            if (_topBar != null) _topBar.ApplyPrefs(_prefs);
            SyncDockGlassBackdrop();
        }

        private void SyncDockGlassBackdrop()
        {
            if (_selfHwnd == IntPtr.Zero || _shelfLayer == null || _prefs == null) return;
            double pillW = (!double.IsNaN(_shelfLayer.Width) && _shelfLayer.Width > 20.0) ? _shelfLayer.Width : _restPillWidth;
            double pillH = _shelfLayer.Height;
            if (pillW <= 20.0 || pillH <= 16.0) return;

            double dpiX = (_scaleX > 0.01) ? (1.0 / _scaleX) : 1.0;
            double dpiY = (_scaleY > 0.01) ? (1.0 / _scaleY) : 1.0;

            double dipX = Left + (Width - pillW) * 0.5;
            double dipY = Top + (WindowHeight - BaseBottomMargin - pillH) + _stageTf.Y;
            bool visible = IsVisible && !_isClickThrough && Opacity > 0.25 && dipY < (SystemParameters.PrimaryScreenHeight - 2.0);

            if (_dockBackdrop == null)
            {
                if (!visible) return;
                _dockBackdrop = new GlassBackdropWindow(true, true);
            }

            int pxX = (int)Math.Round(dipX * dpiX);
            int pxY = (int)Math.Round(dipY * dpiY);
            int pxW = (int)Math.Round(pillW * dpiX);
            int pxH = (int)Math.Round(pillH * dpiY);
            int pxR = (int)Math.Round(_prefs.CornerRadius * Math.Min(dpiX, dpiY));
            _dockBackdrop.SyncPhysicalRect(_selfHwnd, pxX, pxY, pxW, pxH, pxR, _prefs.Theme, visible);
        }

        private void OnPrefsUpdatedFromUI()
        {
            OnPrefsScopedChanged(PrefsChangeScope.All, true);
        }

        private void OnPrefsScopedChanged(PrefsChangeScope scope, bool saveNow)
        {
            if (scope == PrefsChangeScope.All)
            {
                string prevLang = L10n.CurrentCode;
                L10n.SetLanguage(_prefs.Language);
                bool langChanged = (prevLang != L10n.CurrentCode);

                _smartAutoHide = _prefs.SmartAutoHide;
                if (_taskbarMode != _prefs.TaskbarMode)
                    SwitchTaskbarMode(_prefs.TaskbarMode);

                bool shellChanged = (_shellMode != _prefs.ShellMode);
                _shellMode = _prefs.ShellMode;
                if (shellChanged)
                {
                    if (_shellMode == "topbar")
                    {
                        if (_topBar == null) { _topBar = new TopBarWindow(_prefs, () => OpenSettings(), () => ToggleControlCenter(true), () => ToggleCalendarPanel(true)); _topBar.Show(); }
                    }
                    else
                    {
                        if (_topBar != null) { _topBar.Close(); _topBar = null; }
                    }
                }
                else if (langChanged && _topBar != null)
                {
                    _topBar.Close();
                    _topBar = new TopBarWindow(_prefs, () => OpenSettings(), () => ToggleControlCenter(true), () => ToggleCalendarPanel(true));
                    _topBar.Show();
                }

                ApplyVisualPrefs();
                RebuildDockVisuals();
                UpdateDockClockText();
                if (_widgetsWin != null) _widgetsWin.RebuildWidgets();
                if (_shelfWin != null) _shelfWin.ApplyPrefs();
                if (_visualizerWin != null) _visualizerWin.ApplyPrefs();
            }
            else if (scope == PrefsChangeScope.DockVisual)
            {
                _smartAutoHide = _prefs.SmartAutoHide;
                ApplyVisualPrefs();
                RebuildDockVisuals();
                UpdateDockClockText();
                if (_visualizerWin != null) _visualizerWin.RepositionAboveDock();
            }
            else if (scope == PrefsChangeScope.Widgets)
            {
                if (_widgetsWin != null) _widgetsWin.RebuildWidgets();
            }
            else if (scope == PrefsChangeScope.Shelf)
            {
                if (_shelfWin != null) _shelfWin.ApplyPrefs();
            }
            else if (scope == PrefsChangeScope.Visualizer)
            {
                if (_visualizerWin != null) _visualizerWin.ApplyPrefs();
            }

            if (saveNow) _prefs.Save(_prefsPath);
            WakeVSync();
        }

        private void ApplyShellMode(string shellMode)
        {
            _shellMode = shellMode;
            _prefs.ShellMode = shellMode;
            if (_shellMode == "topbar")
            {
                if (_topBar == null)
                {
                    _topBar = new TopBarWindow(_prefs, () => OpenSettings(), () => ToggleControlCenter(true), () => ToggleCalendarPanel(true));
                    _topBar.Show();
                }
                else
                {
                    _topBar.ApplyPrefs(_prefs);
                }
            }
            else
            {
                if (_topBar != null)
                {
                    _topBar.Close();
                    _topBar = null;
                }
            }
            _prefs.Save(_prefsPath);
            RebuildDockVisuals();
            UpdateDockClockText();
            WakeVSync();
        }

        private void UpdateDockClockText()
        {
            if (_dockClockTime == null || _dockClockDate == null) return;
            DateTime now = DateTime.Now;
            _dockClockTime.Text = now.ToString("HH:mm");
            _dockClockDate.Text = L10n.FormatDockShortDate(now);
        }

        private void RebuildDockVisuals()
        {
            _dockPanel.Children.Clear();
            _slots.Clear();
            _dividers.Clear();
            _dividerBorders.Clear();
            _dividerAfterSlot.Clear();
            _overflowItems.Clear();
            _pendingDynamicRebuild = false;
            _fadeZone2Divider = false;
            _dockClockTime = null;
            _dockClockDate = null;
            _dockImeMain = null;
            _dockImeSub = null;

            // Prepare candidate Pinned & Dynamic items so we can compute exact Elastic Auto-Fit + Overflow!
            bool settingsAlreadyPinned = _cfg.Dock.Any(a => !string.IsNullOrEmpty(a.Path) && (a.Path.Equals("lucdock:settings", StringComparison.OrdinalIgnoreCase) || a.Path.Equals("macdock:settings", StringComparison.OrdinalIgnoreCase)));
            bool showDynSettings = !settingsAlreadyPinned && _settingsWin != null;
            bool hasDynApps = _prefs.ShowDynamicApps && _dynamicGroups.Count > 0;
            int dynSlotCount = (showDynSettings ? 1 : 0) + (hasDynApps ? _dynamicGroups.Count : 0);

            // Compute exact horizontal budget (NEVER clip off-screen on 1080p, 1366p, 1440p, or 4K!)
            double screenW = SystemParameters.PrimaryScreenWidth;
            double maxPillW = Math.Max(640.0, screenW - 32.0);
            double sysClusterW = (_shellMode == "dockbar") ? 258.0 : 122.0;
            double dividersW = (dynSlotCount > 0 ? 4 : 3) * 19.0;
            double availForSlots = Math.Max(260.0, maxPillW - sysClusterW - dividersW - 34.0);

            int fixedSlots = 3; // Start + Search + Launchpad
            int desiredSlots = fixedSlots + _cfg.Dock.Count + dynSlotCount;
            double idealPitch = BaseSize + 10.0;
            double minIcon = Math.Min(BaseSize, 36.0);
            double minPitch = minIcon + 6.0; // 3px margin each side

            int maxAppCapacity = _cfg.Dock.Count + dynSlotCount;
            if (desiredSlots * idealPitch <= availForSlots)
            {
                _effectiveIconSize = BaseSize;
                _effectiveSlotMargin = 5.0;
            }
            else
            {
                double pitch = availForSlots / Math.Max(1, desiredSlots);
                if (pitch >= minPitch)
                {
                    _effectiveSlotMargin = Math.Max(3.0, Math.Min(5.0, (pitch - BaseSize) * 0.5));
                    _effectiveIconSize = Math.Max(minIcon, Math.Min(BaseSize, pitch - _effectiveSlotMargin * 2.0));
                }
                else
                {
                    _effectiveIconSize = minIcon;
                    _effectiveSlotMargin = 3.0;
                    int maxTotalSlots = Math.Max(fixedSlots + 2, (int)Math.Floor(availForSlots / minPitch));
                    maxAppCapacity = Math.Max(2, maxTotalSlots - fixedSlots);
                }
            }

            // Decide which Pinned & Dynamic apps sit directly on Dock vs roll cleanly into Windows 11 Overflow!
            // Priority rule: actively running apps stay visible on the Dock first!
            var visiblePinned = new List<AppEntry>();
            var visibleDyn = new List<DynamicAppGroup>();
            bool visibleDynSettings = showDynSettings;

            if (_cfg.Dock.Count + dynSlotCount <= maxAppCapacity)
            {
                visiblePinned.AddRange(_cfg.Dock);
                if (hasDynApps) visibleDyn.AddRange(_dynamicGroups);
            }
            else
            {
                int budget = maxAppCapacity;
                int dynBudget = Math.Min(dynSlotCount, Math.Max(3, budget / 3));
                int pinBudget = Math.Max(1, budget - dynBudget);
                if (_cfg.Dock.Count < pinBudget) { pinBudget = _cfg.Dock.Count; dynBudget = Math.Min(dynSlotCount, budget - pinBudget); }

                var pinnedIndicesToShow = new HashSet<int>();
                for (int i = 0; i < _cfg.Dock.Count && pinnedIndicesToShow.Count < pinBudget; i++)
                {
                    List<IntPtr> hw;
                    if (_pinnedHwnds.TryGetValue(_cfg.Dock[i].Name, out hw) && hw != null && hw.Count > 0)
                        pinnedIndicesToShow.Add(i);
                }
                for (int i = 0; i < _cfg.Dock.Count && pinnedIndicesToShow.Count < pinBudget; i++)
                    pinnedIndicesToShow.Add(i);

                for (int i = 0; i < _cfg.Dock.Count; i++)
                {
                    var app = _cfg.Dock[i];
                    if (pinnedIndicesToShow.Contains(i))
                    {
                        visiblePinned.Add(app);
                    }
                    else
                    {
                        BitmapSource ovBmp = (!string.IsNullOrEmpty(app.Path) && (app.Path.Equals("lucdock:settings", StringComparison.OrdinalIgnoreCase) || app.Path.Equals("macdock:settings", StringComparison.OrdinalIgnoreCase)))
                            ? GetCustomizerBmp()
                            : (_icons.ContainsKey(app.Path) ? _icons[app.Path] : Native.LoadIconForApp(app, 128));
                        List<IntPtr> hw;
                        _pinnedHwnds.TryGetValue(app.Name, out hw);
                        _overflowItems.Add(new OverflowAppItem
                        {
                            Key = "pin:" + app.Name, Name = app.Name, LaunchPath = app.Path, IsPinned = true,
                            Icon = ovBmp, Hwnds = hw != null ? new List<IntPtr>(hw) : new List<IntPtr>()
                        });
                    }
                }

                int usedDyn = visibleDynSettings ? 1 : 0;
                if (hasDynApps)
                {
                    for (int i = 0; i < _dynamicGroups.Count; i++)
                    {
                        var g = _dynamicGroups[i];
                        if (usedDyn < dynBudget)
                        {
                            visibleDyn.Add(g);
                            usedDyn++;
                        }
                        else
                        {
                            BitmapSource bmp;
                            if (!_dynIcons.TryGetValue(g.Key, out bmp) || bmp == null)
                            {
                                bmp = Native.GetIconFromWindowOrExe(g.IconHwnd, g.ExePath, 128, g.Name);
                                if (bmp != null) _dynIcons[g.Key] = bmp;
                            }
                            _overflowItems.Add(new OverflowAppItem
                            {
                                Key = g.Key, Name = g.Name, LaunchPath = g.ExePath, IsPinned = false,
                                Icon = bmp, Hwnds = new List<IntPtr>(g.Hwnds)
                            });
                        }
                    }
                }
            }

            // Zone 0: Persistent Windows Start + Native Windows Search button (available in ALL shell modes!)
            var startSlot = CreateStartSlot();
            AddSlotToPanel(startSlot);
            var searchSlot = CreateSearchSlot();
            AddSlotToPanel(searchSlot);
            AddDivider(_slots.Count - 1);

            // Zone 1: Visible Pinned Favorites
            foreach (var app in visiblePinned)
            {
                bool isSetApp = !string.IsNullOrEmpty(app.Path) && (app.Path.Equals("lucdock:settings", StringComparison.OrdinalIgnoreCase) || app.Path.Equals("macdock:settings", StringComparison.OrdinalIgnoreCase));

                BitmapSource bmp;
                if (isSetApp)
                {
                    bmp = GetCustomizerBmp();
                }
                else if (!_icons.TryGetValue(app.Path, out bmp))
                {
                    bmp = Native.LoadIconForApp(app, 256);
                    _icons[app.Path] = bmp;
                }
                var slot = CreateAppSlot("pin:" + app.Name, app.Name, app.Path, true, app, bmp);
                slot.IsSettingsApp = isSetApp;
                List<IntPtr> hwnds;
                if (_pinnedHwnds.TryGetValue(app.Name, out hwnds))
                    slot.Hwnds = new List<IntPtr>(hwnds);
                AddSlotToPanel(slot);
            }

            // Zone 2: Visible Dynamic Running Unpinned Apps (+ live Customizer icon when open/minimized!)
            if (visibleDynSettings || visibleDyn.Count > 0)
            {
                AddDivider(_slots.Count - 1);
                if (visibleDynSettings)
                {
                    var setSlot = CreateAppSlot("dyn:settings", "自定义中心", "lucdock:settings", false, null, GetCustomizerBmp());
                    setSlot.IsSettingsApp = true;
                    AddSlotToPanel(setSlot);
                }
                foreach (var g in visibleDyn)
                {
                    BitmapSource bmp;
                    if (!_dynIcons.TryGetValue(g.Key, out bmp) || bmp == null)
                    {
                        bmp = Native.GetIconFromWindowOrExe(g.IconHwnd, g.ExePath, 128, g.Name);
                        if (bmp != null) _dynIcons[g.Key] = bmp;
                    }
                    var slot = CreateAppSlot(g.Key, g.Name, g.ExePath, false, null, bmp);
                    slot.Hwnds = new List<IntPtr>(g.Hwnds);
                    AddSlotToPanel(slot);
                }
            }

            // Zone 3: Launchpad (+ System Module when in dockbar mode)
            AddDivider(_slots.Count - 1);
            var lpSlot = CreateLaunchpadSlot();
            AddSlotToPanel(lpSlot);

            if (_shellMode == "dockbar")
            {
                AddDivider(_slots.Count - 1);
                _sysModuleShift = new TranslateTransform(0, 0);
                var sysMod = BuildDockSystemModule();
                sysMod.RenderTransform = _sysModuleShift;
                _dockPanel.Children.Add(sysMod);
            }
            else
            {
                AddDivider(_slots.Count - 1);
                _sysModuleShift = new TranslateTransform(0, 0);
                var miniSys = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2, 0, 2, 10) };
                miniSys.Children.Add(BuildOverviewButton(new Thickness(0, 0, 6, 0)));
                miniSys.Children.Add(BuildImeButton(new Thickness(0, 0, 6, 0)));
                miniSys.Children.Add(BuildShowDesktopButton(new Thickness(0)));
                miniSys.RenderTransform = _sysModuleShift;
                _dockPanel.Children.Add(miniSys);
                UpdateDockImeVisual();
            }

            UpdateLayout();
            CacheRestCenters();
            UpdateSlotIndicators();
            if (_slots.Any(s => s.IsEntering))
            {
                _hasAnimatedSizes = true;
                WakeVSync();
            }
        }

        private void AddDivider(int afterSlotIdx)
        {
            var tf = new TranslateTransform(0, 0);
            var bd = new Border
            {
                Width = 1,
                Height = 36,
                Margin = new Thickness(9, 0, 9, 11),
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = FrozenBrushCache.Get(Color.FromArgb(46, 15, 23, 42)),
                RenderTransform = tf
            };
            _dividers.Add(tf);
            _dividerBorders.Add(bd);
            _dividerAfterSlot.Add(afterSlotIdx);
            _dockPanel.Children.Add(bd);
        }

        private void AddSlotToPanel(DockSlot slot)
        {
            var col = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                ClipToBounds = false
            };
            col.Children.Add(slot.IconElement);
            col.Children.Add(slot.IndicatorDot);
            slot.Container = col;
            slot.RestSlotWidth = _effectiveIconSize + _effectiveSlotMargin * 2.0;
            if (!slot.IsPinned && !slot.IsLaunchpad && !slot.IsStart && _pendingEnterKeys.Remove(slot.Key))
            {
                slot.IsEntering = true;
                slot.EnterProgress = 0.0;
                col.Opacity = 0.0;
                slot.ScaleTf.ScaleX = 0.25;
                slot.ScaleTf.ScaleY = 0.25;
                slot.ShiftTf.Y = 12.0;
            }
            _dockPanel.Children.Add(col);
            _slots.Add(slot);
        }

        private void TriggerDynamicSlotsExit(List<DockSlot> exitingSlots)
        {
            if (exitingSlots == null || exitingSlots.Count == 0) return;
            foreach (var sl in exitingSlots)
            {
                if (sl == null || sl.IsExiting) continue;
                sl.IsExiting = true;
                sl.IsEntering = false;
                sl.ExitProgress = 0.0;
                sl.ExitStartScale = Math.Max(0.45, sl.CurScale);
                sl.Hwnds.Clear();
                if (sl.Container != null) sl.Container.IsHitTestVisible = false;
                if (sl.BounceTf != null)
                {
                    sl.BounceTf.BeginAnimation(TranslateTransform.YProperty, null);
                    sl.BounceTf.Y = 0;
                }
                if (sl.IndicatorDot != null)
                {
                    sl.IndicatorDot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(110)));
                    sl.IndicatorDot.BeginAnimation(WidthProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(110)));
                }
            }

            // Check whether EVERY visible Zone 2 dynamic slot is exiting -> smoothly fade & collapse the Zone 2 divider too!
            var dynSlots = _slots.Where(s => !s.IsPinned && !s.IsLaunchpad && !s.IsStart).ToList();
            if (dynSlots.Count > 0 && dynSlots.All(s => s.IsExiting))
                _fadeZone2Divider = true;

            _pendingDynamicRebuild = true;
            _hasAnimatedSizes = true;
            WakeVSync();
        }

        private FrameworkElement BuildDockSystemModule()
        {
            bool isDark = (_prefs != null && _prefs.Theme == "dark");
            Color fTop, fBot, sTop, sBot, oLine, tMain, tSub, dotN;
            ThemePalette.GetGlassColors(_prefs != null ? _prefs.Theme : "light", _prefs != null ? _prefs.GlassOpacity : 0.88, out fTop, out fBot, out sTop, out sBot, out oLine, out tMain, out tSub, out dotN);
            var inkMain = FrozenBrushCache.Get(tMain);
            var inkSub = FrozenBrushCache.Get(tSub);
            var chipIdle = FrozenBrushCache.Get(isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 15, 23, 42));
            var chipHover = FrozenBrushCache.Get(isDark ? Color.FromArgb(50, 255, 255, 255) : Color.FromArgb(42, 15, 23, 42));
            var ccTrack = FrozenBrushCache.Get(isDark ? Color.FromArgb(85, 255, 255, 255) : Color.FromArgb(60, 15, 23, 42));

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(2, 0, 2, 10)
            };

            // Windows 11 All-Open-Windows & Overflow Overview Button (shows ••• + count badge when overflowing!)
            row.Children.Add(BuildOverviewButton(new Thickness(0, 0, 6, 0)));

            // Tray Chevron button (^) -> Retina Frosted Background App Tray!
            var trayGlyph = new TextBlock
            {
                Text = "\uE70E",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 11.5,
                Foreground = inkMain,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var trayBtn = new Border
            {
                Width = 30, Height = 44, CornerRadius = new CornerRadius(11),
                Background = chipIdle,
                Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 6, 0),
                Child = trayGlyph
            };
            trayBtn.MouseEnter += (s, e) => trayBtn.Background = chipHover;
            trayBtn.MouseLeave += (s, e) => trayBtn.Background = chipIdle;
            trayBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; ToggleTrayPanel(false); };
            trayBtn.MouseRightButtonUp += (s, e) => { e.Handled = true; ToggleTrayPanel(false); };
            row.Children.Add(trayBtn);

            // Control Center button (Win+A)
            var ccIcon = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var r1 = new Grid { Width = 18, Height = 7, Margin = new Thickness(0, 0, 0, 3) };
            r1.Children.Add(new Border { CornerRadius = new CornerRadius(3.5), Background = ccTrack });
            r1.Children.Add(new Ellipse { Width = 5.5, Height = 5.5, Fill = inkMain, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0.8, 0) });
            var r2 = new Grid { Width = 18, Height = 7 };
            r2.Children.Add(new Border { CornerRadius = new CornerRadius(3.5), Background = ccTrack });
            r2.Children.Add(new Ellipse { Width = 5.5, Height = 5.5, Fill = inkMain, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0.8, 0, 0, 0) });
            ccIcon.Children.Add(r1);
            ccIcon.Children.Add(r2);

            var ccBtn = new Border
            {
                Width = 38, Height = 44, CornerRadius = new CornerRadius(12),
                Background = chipIdle,
                Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 6, 0),
                Child = ccIcon
            };
            ccBtn.MouseEnter += (s, e) => ccBtn.Background = chipHover;
            ccBtn.MouseLeave += (s, e) => ccBtn.Background = chipIdle;
            ccBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; ToggleControlCenter(false); };
            row.Children.Add(ccBtn);

            // Live Input Method (IME) Indicator & Switcher (中/拼, 英/拼, ENG/US, あ/日)
            row.Children.Add(BuildImeButton(new Thickness(0, 0, 6, 0)));

            // Compact Time + Date stack (Left-click Retina Frosted Calendar, Middle-click native Win+N)
            var timeStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            _dockClockTime = ThemePalette.Tabular(new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = inkMain, HorizontalAlignment = HorizontalAlignment.Center });
            _dockClockDate = ThemePalette.Tabular(new TextBlock { FontSize = 10, Foreground = inkSub, HorizontalAlignment = HorizontalAlignment.Center });
            timeStack.Children.Add(_dockClockTime);
            timeStack.Children.Add(_dockClockDate);

            var timeBtn = new Border
            {
                Width = 52, Height = 44, CornerRadius = new CornerRadius(12),
                Background = chipIdle,
                Cursor = Cursors.Hand, Child = timeStack
            };
            timeBtn.MouseEnter += (s, e) => timeBtn.Background = chipHover;
            timeBtn.MouseLeave += (s, e) => timeBtn.Background = chipIdle;
            timeBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; ToggleCalendarPanel(false); };
            timeBtn.MouseDown += (s, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; Native.SendWinCombo(Native.VK_N); } };
            row.Children.Add(timeBtn);

            // Far-right 1-Click Show Desktop ("一键清屏") button, bookending the system cluster
            row.Children.Add(BuildShowDesktopButton(new Thickness(6, 0, 0, 0)));

            UpdateDockClockText();
            UpdateDockImeVisual();
            return row;
        }

        private Border BuildImeButton(Thickness margin)
        {
            bool isDark = (_prefs != null && _prefs.Theme == "dark");
            Color fTop, fBot, sTop, sBot, oLine, tMain, tSub, dotN;
            ThemePalette.GetGlassColors(_prefs != null ? _prefs.Theme : "light", _prefs != null ? _prefs.GlassOpacity : 0.88, out fTop, out fBot, out sTop, out sBot, out oLine, out tMain, out tSub, out dotN);
            var chipIdle = FrozenBrushCache.Get(isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 15, 23, 42));
            var chipHover = FrozenBrushCache.Get(isDark ? Color.FromArgb(50, 255, 255, 255) : Color.FromArgb(42, 15, 23, 42));

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            _dockImeMain = new TextBlock
            {
                Text = "中",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrushCache.Get(tMain),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _dockImeSub = new TextBlock
            {
                Text = "拼",
                FontSize = 9.5,
                Foreground = FrozenBrushCache.Get(tSub),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0)
            };
            stack.Children.Add(_dockImeMain);
            stack.Children.Add(_dockImeSub);

            var imeBtn = new Border
            {
                Width = 36, Height = 44, CornerRadius = new CornerRadius(11),
                Background = chipIdle,
                Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = margin, Child = stack
            };
            imeBtn.MouseEnter += (s, e) => imeBtn.Background = chipHover;
            imeBtn.MouseLeave += (s, e) => imeBtn.Background = chipIdle;
            imeBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; ToggleImePicker(false); };
            imeBtn.MouseRightButtonUp += (s, e) => { e.Handled = true; ToggleImeNativeModeDirect(); };
            return imeBtn;
        }

        private void QueryCurrentImeState(out IntPtr targetHwnd, out IntPtr activeHkl, out int langId, out bool isNativeMode)
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != _selfHwnd)
            {
                uint fpid;
                Native.GetWindowThreadProcessId(fg, out fpid);
                if (fpid != _selfPid && fpid != 0) _lastExternalFgHwnd = fg;
            }
            targetHwnd = (_lastExternalFgHwnd != IntPtr.Zero && Native.IsWindow(_lastExternalFgHwnd))
                ? _lastExternalFgHwnd
                : fg;

            uint pid;
            uint tid = targetHwnd != IntPtr.Zero ? Native.GetWindowThreadProcessId(targetHwnd, out pid) : 0;
            activeHkl = tid != 0 ? Native.GetKeyboardLayout(tid) : Native.GetKeyboardLayout(0);
            langId = activeHkl.ToInt32() & 0xFFFF;
            isNativeMode = false;

            if (targetHwnd != IntPtr.Zero && (langId == 0x0804 || langId == 0x0404 || langId == 0x0411 || langId == 0x0412))
            {
                try
                {
                    IntPtr imeWnd = Native.ImmGetDefaultIMEWnd(targetHwnd);
                    if (imeWnd != IntPtr.Zero)
                    {
                        IntPtr openSt, convMode;
                        Native.SendMessageTimeout(imeWnd, 0x0283, (IntPtr)0x0005, IntPtr.Zero, 2, 60, out openSt);
                        Native.SendMessageTimeout(imeWnd, 0x0283, (IntPtr)0x0001, IntPtr.Zero, 2, 60, out convMode);
                        isNativeMode = (openSt.ToInt64() != 0) && ((convMode.ToInt64() & 0x0001) != 0);
                    }
                }
                catch { }
            }
        }

        private bool _lastImeDark;

        private void UpdateDockImeVisual()
        {
            if (_dockImeMain == null || _dockImeSub == null) return;
            // Zero-interference fullscreen gaming/video sleep: skip cross-process IME SendMessageTimeout while Dock is hidden in fullscreen
            if (_isFullscreen && _smartAutoHide && Opacity < 0.02 && (_imePickerWin == null || !_imePickerWin.IsVisible))
                return;

            IntPtr targetHwnd, activeHkl;
            int langId;
            bool isNative;
            QueryCurrentImeState(out targetHwnd, out activeHkl, out langId, out isNative);
            bool isDark = (_prefs != null && _prefs.Theme == "dark");
            if (langId == _lastImeLangId && isNative == _lastImeNativeMode && isDark == _lastImeDark && !string.IsNullOrEmpty(_dockImeMain.Text))
                return;
            _lastImeLangId = langId;
            _lastImeNativeMode = isNative;
            _lastImeDark = isDark;

            string mainTxt, subTxt;
            if (langId == 0x0804) { mainTxt = isNative ? "中" : "英"; subTxt = "拼"; }
            else if (langId == 0x0404) { mainTxt = isNative ? "繁" : "英"; subTxt = "注"; }
            else if (langId == 0x0411) { mainTxt = isNative ? "あ" : "A"; subTxt = "日"; }
            else if (langId == 0x0412) { mainTxt = isNative ? "한" : "A"; subTxt = "韩"; }
            else if (langId == 0x0409 || langId == 0x0809) { mainTxt = "ENG"; subTxt = "US"; }
            else
            {
                try
                {
                    var ci = System.Globalization.CultureInfo.GetCultureInfo(langId);
                    mainTxt = ci.TwoLetterISOLanguageName.ToUpperInvariant();
                    subTxt = "IME";
                }
                catch { mainTxt = "EN"; subTxt = "KB"; }
            }

            if (_dockImeMain.Text != mainTxt) _dockImeMain.Text = mainTxt;
            if (_dockImeSub.Text != subTxt) _dockImeSub.Text = subTxt;
            double wantFontSize = mainTxt.Length >= 3 ? 10.5 : 12.5;
            if (Math.Abs(_dockImeMain.FontSize - wantFontSize) > 0.01) _dockImeMain.FontSize = wantFontSize;
            Color dockAccent = ThemePalette.GetAccentColor(_prefs != null ? _prefs.Theme : "light");
            _dockImeMain.Foreground = FrozenBrushCache.Get(isNative
                ? (isDark ? Color.FromRgb(241, 245, 249) : Color.FromRgb(15, 23, 42))
                : dockAccent);
        }

        private void ToggleImeNativeModeDirect()
        {
            IntPtr targetHwnd, activeHkl;
            int langId;
            bool isNative;
            QueryCurrentImeState(out targetHwnd, out activeHkl, out langId, out isNative);

            if (targetHwnd != IntPtr.Zero && (langId == 0x0804 || langId == 0x0404 || langId == 0x0411))
            {
                try
                {
                    IntPtr imeWnd = Native.ImmGetDefaultIMEWnd(targetHwnd);
                    if (imeWnd != IntPtr.Zero)
                    {
                        IntPtr r;
                        bool next = !isNative;
                        Native.SendMessageTimeout(imeWnd, 0x0283, (IntPtr)0x0006, (IntPtr)(next ? 1 : 0), 2, 80, out r); // IMC_SETOPENSTATUS
                        Native.SendMessageTimeout(imeWnd, 0x0283, (IntPtr)0x0002, (IntPtr)(next ? 1025 : 0), 2, 80, out r); // IMC_SETCONVERSIONMODE
                    }
                    Native.ForceForeground(targetHwnd);
                }
                catch { }
            }
            else
            {
                // On pure English layout, cycle to next installed layout via Win+Space!
                if (targetHwnd != IntPtr.Zero) Native.ForceForeground(targetHwnd);
                Native.SendWinCombo(Native.VK_SPACE);
            }
            UpdateDockImeVisual();
        }

        private void InstallKeyboardHook()
        {
            if (_kbHook != IntPtr.Zero) return;
            try
            {
                _kbHookProc = KeyboardHookCallback;
                using (var curProc = Process.GetCurrentProcess())
                using (var curMod = curProc.MainModule)
                {
                    IntPtr hMod = Native.GetModuleHandle(curMod != null ? curMod.ModuleName : null);
                    _kbHook = Native.SetWindowsHookEx(13, _kbHookProc, hMod, 0); // WH_KEYBOARD_LL = 13
                }
            }
            catch { }
        }

        private void UninstallKeyboardHook()
        {
            if (_kbHook != IntPtr.Zero)
            {
                try { Native.UnhookWindowsHookEx(_kbHook); } catch { }
                _kbHook = IntPtr.Zero;
            }
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                var ks = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                bool isInjected = (ks.flags & 0x10) != 0; // LLKHF_INJECTED

                if (!isInjected)
                {
                    bool isKeyDown = (msg == 0x0100 || msg == 0x0104); // WM_KEYDOWN / WM_SYSKEYDOWN
                    bool isKeyUp = (msg == 0x0101 || msg == 0x0105);   // WM_KEYUP / WM_SYSKEYUP

                    if (ks.vkCode == 0x5B || ks.vkCode == 0x5C) // VK_LWIN / VK_RWIN
                    {
                        if (isKeyDown)
                        {
                            if (!_winKeyDown)
                            {
                                _winKeyDown = true;
                                _winComboUsed = false;
                            }
                        }
                        else if (isKeyUp)
                        {
                            bool wasSpaceChord = _winSpaceChordActive;
                            bool shouldOpenStartHub = _winKeyDown && !_winComboUsed && !_winStartMenuMasked && !wasSpaceChord && !_isFullscreen;
                            _winSpaceChordActive = false;
                            _winStartMenuMasked = false;
                            _winKeyDown = false;
                            _winComboUsed = false;

                            if (wasSpaceChord)
                            {
                                Dispatcher.BeginInvoke(new Action(OnWinSpaceReleased));
                            }
                            else if (shouldOpenStartHub)
                            {
                                // Inject harmless unassigned VK 0xE8 before releasing Win so Windows Shell does NOT open legacy Start Menu
                                // AND Win modifier releases cleanly with zero stuck-key risk on both Windows 10 & Windows 11!
                                Native.keybd_event(0xE8, 0, 0, UIntPtr.Zero);
                                Native.keybd_event(0xE8, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                                Dispatcher.BeginInvoke(new Action(ToggleStartHub));
                            }
                        }
                    }
                    else if (ks.vkCode == 0x20) // VK_SPACE
                    {
                        bool winHeld = _winKeyDown || ((Native.GetAsyncKeyState(0x5B) & 0x8000) != 0) || ((Native.GetAsyncKeyState(0x5C) & 0x8000) != 0);
                        if (isKeyDown && winHeld)
                        {
                            _winComboUsed = true;
                            bool shiftHeld = (Native.GetAsyncKeyState(0x10) & 0x8000) != 0;
                            if (!_winStartMenuMasked)
                            {
                                _winStartMenuMasked = true;
                                Native.keybd_event(0xE8, 0, 0, UIntPtr.Zero);
                                Native.keybd_event(0xE8, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                            }
                            _winSpaceChordActive = true;
                            Dispatcher.BeginInvoke(new Action(() => OnWinSpacePressed(shiftHeld)));
                            return new IntPtr(1); // Swallow Space so Windows's legacy switcher never overlaps ours!
                        }
                        if (isKeyUp && _winSpaceChordActive)
                        {
                            return new IntPtr(1);
                        }
                    }
                    else if (ks.vkCode == 0x1B && isKeyDown && _winSpaceChordActive) // VK_ESCAPE cancels Win+Space switch
                    {
                        _winSpaceChordActive = false;
                        Dispatcher.BeginInvoke(new Action(OnWinSpaceCancelled));
                        return new IntPtr(1);
                    }
                    else if (isKeyDown && _winKeyDown)
                    {
                        // Any real Win+Key combo (Win+D, Win+E, Win+R, Win+L, Win+V, Win+Shift+S, etc.) passes through untouched!
                        _winComboUsed = true;
                    }
                }
            }
            return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        private List<ImeLayoutItem> BuildInstalledImeLayouts(IntPtr activeHkl, int activeLangId)
        {
            var layouts = new List<ImeLayoutItem>();
            int cnt = Native.GetKeyboardLayoutList(0, null);
            if (cnt > 0)
            {
                var arr = new IntPtr[cnt];
                int got = Native.GetKeyboardLayoutList(cnt, arr);
                var seen = new HashSet<long>();
                for (int i = 0; i < got; i++)
                {
                    IntPtr hkl = arr[i];
                    if (!seen.Add(hkl.ToInt64())) continue;
                    int lid = hkl.ToInt32() & 0xFFFF;
                    string badge, title, sub;
                    if (lid == 0x0804) { badge = "拼"; title = "中文 (简体)"; sub = "Microsoft Pinyin"; }
                    else if (lid == 0x0404) { badge = "繁"; title = "中文 (繁體)"; sub = "Microsoft Bopomofo"; }
                    else if (lid == 0x0409 || lid == 0x0809) { badge = "ENG"; title = lid == 0x0809 ? "English (UK)" : "English (US)"; sub = "QWERTY"; }
                    else if (lid == 0x0411) { badge = "日"; title = "日本語"; sub = "Microsoft IME"; }
                    else if (lid == 0x0412) { badge = "한"; title = "한국어"; sub = "Microsoft IME"; }
                    else
                    {
                        try
                        {
                            var ci = System.Globalization.CultureInfo.GetCultureInfo(lid);
                            badge = ci.TwoLetterISOLanguageName.ToUpperInvariant();
                            title = !string.IsNullOrEmpty(ci.NativeName) ? ci.NativeName : ci.DisplayName;
                            sub = ci.Name;
                        }
                        catch { badge = "KB"; title = L10n.T("ime_kb_layout"); sub = ""; }
                    }
                    layouts.Add(new ImeLayoutItem
                    {
                        Hkl = hkl, LangId = lid, Badge = badge, Title = title, Subtitle = sub,
                        IsActive = (hkl == activeHkl) || (lid == activeLangId && layouts.All(x => !x.IsActive))
                    });
                }
            }
            return layouts;
        }

        private void OnWinSpacePressed(bool reverse)
        {
            if (_controlCenterWin != null && _controlCenterWin.IsVisible) { _controlCenterWin.CloseSmooth(); _controlCenterWin = null; }
            if (_calendarWin != null && _calendarWin.IsVisible) { _calendarWin.CloseSmooth(); _calendarWin = null; }
            if (_trayPanelWin != null && _trayPanelWin.IsVisible) { _trayPanelWin.CloseSmooth(); _trayPanelWin = null; }
            if (_taskOverviewWin != null && _taskOverviewWin.IsVisible) { _taskOverviewWin.CloseSmooth(); _taskOverviewWin = null; }
            if (_startHubWin != null && _startHubWin.IsVisible) { _startHubWin.CloseSmooth(); _startHubWin = null; }
            if (_spotlightWin != null && _spotlightWin.IsVisible) { _spotlightWin.CloseSmooth(); _spotlightWin = null; }
            CloseWindowSwitcher();

            IntPtr targetHwnd, activeHkl;
            int activeLangId;
            bool isNative;
            QueryCurrentImeState(out targetHwnd, out activeHkl, out activeLangId, out isNative);

            int delta = reverse ? -1 : 1;

            if (_imePickerWin != null && _imePickerWin.IsVisible)
            {
                IntPtr nextHkl = _imePickerWin.CycleSelection(delta, isNative);
                if (nextHkl != IntPtr.Zero)
                    SwitchInputLayout(nextHkl, false);
                return;
            }

            var layouts = BuildInstalledImeLayouts(activeHkl, activeLangId);
            if (layouts.Count == 0) return;

            int curIdx = layouts.FindIndex(x => x.IsActive);
            if (curIdx < 0) curIdx = 0;
            int nextIdx = ((curIdx + delta) % layouts.Count + layouts.Count) % layouts.Count;
            for (int i = 0; i < layouts.Count; i++) layouts[i].IsActive = (i == nextIdx);
            IntPtr selectedHkl = layouts[nextIdx].Hkl;

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            bool dockVisible = (Opacity > 0.5 && _currentShiftY < 30.0);
            double shelfW = _shelfLayer.ActualWidth > 10 ? _shelfLayer.ActualWidth : _restPillWidth;
            double anchorRight = dockVisible ? ((sw + shelfW) * 0.5) : (sw - 18.0);
            double anchorY = dockVisible ? (sh - BaseBottomMargin - _shelfLayer.Height) : (sh - 18.0);

            _imePickerWin = new ImePickerWindow(
                _prefs, anchorRight, anchorY, false, layouts, isNative, layouts[nextIdx].LangId,
                hkl => SwitchInputLayout(hkl, true),
                ToggleImeNativeModeDirect,
                true, activeHkl);
            _imePickerWin.Closed += (s, e) => { _imePickerWin = null; WakeVSync(); };
            _imePickerWin.Show();

            SwitchInputLayout(selectedHkl, false);
            WakeVSync();
        }

        private void OnWinSpaceReleased()
        {
            if (_imePickerWin != null && _imePickerWin.IsVisible && _imePickerWin.IsOsdMode)
                _imePickerWin.ArmAutoClose(560);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(70);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    UpdateDockImeVisual();
                    if (_imePickerWin != null && _imePickerWin.IsVisible)
                        _imePickerWin.SyncNativeMode(_lastImeNativeMode);
                }));
            });
        }

        private void OnWinSpaceCancelled()
        {
            if (_imePickerWin != null)
            {
                IntPtr orig = _imePickerWin.OriginalHkl;
                _imePickerWin.CloseSmooth();
                if (orig != IntPtr.Zero) SwitchInputLayout(orig, false);
            }
        }

        private void SwitchInputLayout(IntPtr targetHkl, bool restoreFocus = true)
        {
            IntPtr fg = Native.GetForegroundWindow();
            IntPtr target = (fg != IntPtr.Zero && fg != _selfHwnd && Native.IsWindow(fg))
                ? fg
                : ((_lastExternalFgHwnd != IntPtr.Zero && Native.IsWindow(_lastExternalFgHwnd)) ? _lastExternalFgHwnd : fg);
            if (target != IntPtr.Zero)
            {
                if (restoreFocus) Native.ForceForeground(target);
                uint pid;
                uint tid = Native.GetWindowThreadProcessId(target, out pid);
                IntPtr focusHwnd = target;
                if (tid != 0)
                {
                    var gti = new Native.GUITHREADINFO();
                    gti.cbSize = Marshal.SizeOf(typeof(Native.GUITHREADINFO));
                    if (Native.GetGUIThreadInfo(tid, ref gti) && gti.hwndFocus != IntPtr.Zero)
                        focusHwnd = gti.hwndFocus;
                }
                Native.PostMessage(focusHwnd, 0x0050, IntPtr.Zero, targetHkl); // WM_INPUTLANGCHANGEREQUEST
                if (focusHwnd != target)
                    Native.PostMessage(target, 0x0050, IntPtr.Zero, targetHkl);
            }
            UpdateDockImeVisual();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(65);
                Dispatcher.BeginInvoke(new Action(UpdateDockImeVisual));
            });
        }

        public void ToggleImePicker(bool fromTopBar)
        {
            if (_controlCenterWin != null && _controlCenterWin.IsVisible) { _controlCenterWin.CloseSmooth(); _controlCenterWin = null; }
            if (_calendarWin != null && _calendarWin.IsVisible) { _calendarWin.CloseSmooth(); _calendarWin = null; }
            if (_trayPanelWin != null && _trayPanelWin.IsVisible) { _trayPanelWin.CloseSmooth(); _trayPanelWin = null; }
            if (_taskOverviewWin != null && _taskOverviewWin.IsVisible) { _taskOverviewWin.CloseSmooth(); _taskOverviewWin = null; }
            if (_startHubWin != null && _startHubWin.IsVisible) { _startHubWin.CloseSmooth(); _startHubWin = null; }
            if (_spotlightWin != null && _spotlightWin.IsVisible) { _spotlightWin.CloseSmooth(); _spotlightWin = null; }
            CloseWindowSwitcher();

            if (_imePickerWin != null && _imePickerWin.IsVisible)
            {
                _imePickerWin.CloseSmooth();
                _imePickerWin = null;
                WakeVSync();
                return;
            }

            IntPtr targetHwnd, activeHkl;
            int activeLangId;
            bool isNative;
            QueryCurrentImeState(out targetHwnd, out activeHkl, out activeLangId, out isNative);

            var layouts = BuildInstalledImeLayouts(activeHkl, activeLangId);

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double shelfW = _shelfLayer.ActualWidth > 10 ? _shelfLayer.ActualWidth : _restPillWidth;
            double anchorRight = fromTopBar ? (sw - 16.0) : ((sw + shelfW) * 0.5);
            double anchorY = fromTopBar ? TopBarWindow.BarHeight : (sh - BaseBottomMargin - _shelfLayer.Height);

            _imePickerWin = new ImePickerWindow(
                _prefs, anchorRight, anchorY, fromTopBar, layouts, isNative, activeLangId,
                hkl => SwitchInputLayout(hkl, true), ToggleImeNativeModeDirect);
            _imePickerWin.Closed += (s, e) => { _imePickerWin = null; WakeVSync(); };
            _imePickerWin.Show();
            WakeVSync();
        }

        private Border BuildOverviewButton(Thickness margin)
        {
            bool hasOv = _overflowItems.Count > 0;
            string th = (_prefs != null && !string.IsNullOrEmpty(_prefs.Theme)) ? _prefs.Theme : "light";
            bool isDark = (th == "dark");
            Color acc = ThemePalette.GetAccentColor(th);
            var idleInk = FrozenBrushCache.Get(isDark ? Color.FromRgb(241, 245, 249) : Color.FromRgb(15, 23, 42));
            var hoverInk = FrozenBrushCache.Get(acc);
            var idleBg = FrozenBrushCache.Get(hasOv
                ? Color.FromArgb(isDark ? (byte)42 : (byte)30, acc.R, acc.G, acc.B)
                : (isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 15, 23, 42)));
            var hoverBg = FrozenBrushCache.Get(Color.FromArgb(isDark ? (byte)55 : (byte)38, acc.R, acc.G, acc.B));

            var glyph = new TextBlock
            {
                Text = hasOv ? "\uE712" : "\uE7C4",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = hasOv ? 13 : 13.5,
                Foreground = hasOv ? hoverInk : idleInk,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var host = new Grid();
            host.Children.Add(glyph);

            if (hasOv)
            {
                host.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(3.5, 0.5, 3.5, 0.5),
                    Background = FrozenBrushCache.Get(acc),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 3, 2, 0),
                    Child = new TextBlock
                    {
                        Text = _overflowItems.Count.ToString(),
                        FontSize = 8.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = Brushes.White
                    }
                });
            }

            var btn = new Border
            {
                Width = 30, Height = 44, CornerRadius = new CornerRadius(11),
                Background = idleBg, Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = margin,
                Child = host
            };
            btn.MouseEnter += (s, e) => { btn.Background = hoverBg; glyph.Foreground = hoverInk; };
            btn.MouseLeave += (s, e) => { btn.Background = idleBg; glyph.Foreground = hasOv ? hoverInk : idleInk; };
            btn.MouseLeftButtonUp += (s, e) => { e.Handled = true; ToggleTaskOverview(false); };
            return btn;
        }

        public void ToggleTaskOverview(bool fromTopBar)
        {
            if (_controlCenterWin != null && _controlCenterWin.IsVisible) { _controlCenterWin.CloseSmooth(); _controlCenterWin = null; }
            if (_calendarWin != null && _calendarWin.IsVisible) { _calendarWin.CloseSmooth(); _calendarWin = null; }
            if (_trayPanelWin != null && _trayPanelWin.IsVisible) { _trayPanelWin.CloseSmooth(); _trayPanelWin = null; }
            if (_imePickerWin != null && _imePickerWin.IsVisible) { _imePickerWin.CloseSmooth(); _imePickerWin = null; }
            if (_startHubWin != null && _startHubWin.IsVisible) { _startHubWin.CloseSmooth(); _startHubWin = null; }
            if (_spotlightWin != null && _spotlightWin.IsVisible) { _spotlightWin.CloseSmooth(); _spotlightWin = null; }
            CloseWindowSwitcher();

            if (_taskOverviewWin != null && _taskOverviewWin.IsVisible)
            {
                _taskOverviewWin.CloseSmooth();
                _taskOverviewWin = null;
                WakeVSync();
                return;
            }

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double shelfW = _shelfLayer.ActualWidth > 10 ? _shelfLayer.ActualWidth : _restPillWidth;
            double anchorRight = fromTopBar ? (sw - 16.0) : ((sw + shelfW) * 0.5);
            double anchorY = fromTopBar ? TopBarWindow.BarHeight : (sh - BaseBottomMargin - _shelfLayer.Height);

            IntPtr fg = Native.GetForegroundWindow();
            var entries = new List<OpenWindowEntry>();

            if (_settingsWin != null && _settingsWin.IsVisible)
            {
                IntPtr shwnd = new WindowInteropHelper(_settingsWin).Handle;
                entries.Add(new OpenWindowEntry
                {
                    Hwnd = shwnd, AppName = L10n.T("app_customizer"), Title = L10n.T("set_win_title"),
                    IsActive = (shwnd == fg), IsMinimized = (_settingsWin.WindowState == WindowState.Minimized),
                    IsSettingsWindow = true, Icon = GetCustomizerBmp()
                });
            }

            var winSnap = _lastOpenWindows != null ? new List<WindowInfo>(_lastOpenWindows) : new List<WindowInfo>();
            foreach (var w in winSnap)
            {
                if (!Native.IsWindow(w.Hwnd)) continue;
                string niceName = w.IsControlPanel ? L10n.T("app_controlpanel") : PrettyAppName(w.ProcessName, w.ExePath, w.Title);
                BitmapSource ico = null;
                if (w.IsControlPanel)
                {
                    ico = Native.GetIconFromWindowOrExe(w.Hwnd, "control.exe", 64, niceName);
                }
                else
                {
                    var matchedApp = _cfg.Dock.FirstOrDefault(a =>
                        !IsControlPanelAppEntry(a) &&
                        GetProcessNamesForPinned(a.Name).Any(k => k.Equals(w.ProcessName, StringComparison.OrdinalIgnoreCase)));
                    if (matchedApp != null && _icons.ContainsKey(matchedApp.Path)) ico = _icons[matchedApp.Path];
                    if (ico == null) ico = Native.GetIconFromWindowOrExe(w.Hwnd, w.ExePath, 64, niceName);
                }

                entries.Add(new OpenWindowEntry
                {
                    Hwnd = w.Hwnd,
                    AppName = niceName,
                    Title = w.Title,
                    ExePath = w.IsControlPanel ? "control.exe" : w.ExePath,
                    IsActive = (w.Hwnd == fg),
                    IsMinimized = Native.IsIconic(w.Hwnd),
                    Icon = ico
                });
            }

            entries.Sort((a, b) =>
            {
                if (a.IsActive != b.IsActive) return a.IsActive ? -1 : 1;
                if (a.IsMinimized != b.IsMinimized) return a.IsMinimized ? 1 : -1;
                return 0;
            });

            var ovCopy = new List<OverflowAppItem>(_overflowItems);
            _taskOverviewWin = new TaskOverviewWindow(
                _prefs, anchorRight, anchorY, fromTopBar, ovCopy, entries,
                ov =>
                {
                    var alive = ov.Hwnds != null ? ov.Hwnds.Where(h => Native.IsWindow(h)).ToList() : new List<IntPtr>();
                    if (alive.Count > 0) Native.ForceForeground(alive[0]);
                    else LaunchPathSafe(ov.LaunchPath);
                },
                () => BringSettingsToFront(),
                () => PollWindowsAsync());
            _taskOverviewWin.Closed += (s, e) => { _taskOverviewWin = null; WakeVSync(); };
            _taskOverviewWin.Show();
            WakeVSync();
        }

        private Border BuildShowDesktopButton(Thickness margin)
        {
            string th = (_prefs != null && !string.IsNullOrEmpty(_prefs.Theme)) ? _prefs.Theme : "light";
            bool isDark = (th == "dark");
            Color acc = ThemePalette.GetAccentColor(th);
            var idleInk = FrozenBrushCache.Get(isDark ? Color.FromRgb(241, 245, 249) : Color.FromRgb(15, 23, 42));
            var hoverInk = FrozenBrushCache.Get(acc);
            var idleBg = FrozenBrushCache.Get(isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 15, 23, 42));
            var hoverBg = FrozenBrushCache.Get(Color.FromArgb(isDark ? (byte)52 : (byte)32, acc.R, acc.G, acc.B));
            var idleScreenFill = new LinearGradientBrush(
                isDark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(28, 15, 23, 42),
                isDark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(8, 15, 23, 42),
                new Point(0, 0), new Point(1, 1));
            var hoverScreenFill = new LinearGradientBrush(
                Color.FromArgb(48, acc.R, acc.G, acc.B),
                Color.FromArgb(18, 76, 194, 255),
                new Point(0, 0), new Point(1, 1));

            var miniDock = new Border
            {
                Width = 9,
                Height = 2.0,
                CornerRadius = new CornerRadius(1.0),
                Background = idleInk,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1.5),
                SnapsToDevicePixels = true
            };

            var screenFrame = new Border
            {
                Width = 18,
                Height = 12.5,
                CornerRadius = new CornerRadius(3.0),
                BorderThickness = new Thickness(1.5),
                BorderBrush = idleInk,
                Background = idleScreenFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
                Child = miniDock
            };

            var standBar = new Border
            {
                Width = 8,
                Height = 1.6,
                CornerRadius = new CornerRadius(0.8),
                Background = idleInk,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 1.8, 0, 0),
                SnapsToDevicePixels = true
            };

            var glyphScale = new ScaleTransform(1.0, 1.0);
            var glyphStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = glyphScale,
                UseLayoutRounding = true
            };
            glyphStack.Children.Add(screenFrame);
            glyphStack.Children.Add(standBar);

            var desktopBtn = new Border
            {
                Width = 30,
                Height = 44,
                CornerRadius = new CornerRadius(11),
                Background = idleBg,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = margin,
                Child = glyphStack
            };

            desktopBtn.MouseEnter += (s, e) =>
            {
                desktopBtn.Background = hoverBg;
                screenFrame.BorderBrush = hoverInk;
                screenFrame.Background = hoverScreenFill;
                miniDock.Background = hoverInk;
                standBar.Background = hoverInk;
            };
            desktopBtn.MouseLeave += (s, e) =>
            {
                desktopBtn.Background = idleBg;
                screenFrame.BorderBrush = idleInk;
                screenFrame.Background = idleScreenFill;
                miniDock.Background = idleInk;
                standBar.Background = idleInk;
                glyphScale.ScaleX = 1.0;
                glyphScale.ScaleY = 1.0;
            };
            desktopBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                glyphScale.ScaleX = 0.90;
                glyphScale.ScaleY = 0.90;
            };
            desktopBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                glyphScale.ScaleX = 1.0;
                glyphScale.ScaleY = 1.0;
                ToggleShowDesktop();
            };
            return desktopBtn;
        }

        public void ToggleShowDesktop()
        {
            if (_controlCenterWin != null && _controlCenterWin.IsVisible) { _controlCenterWin.CloseSmooth(); _controlCenterWin = null; }
            if (_calendarWin != null && _calendarWin.IsVisible) { _calendarWin.CloseSmooth(); _calendarWin = null; }
            if (_trayPanelWin != null && _trayPanelWin.IsVisible) { _trayPanelWin.CloseSmooth(); _trayPanelWin = null; }
            if (_imePickerWin != null && _imePickerWin.IsVisible) { _imePickerWin.CloseSmooth(); _imePickerWin = null; }
            if (_startHubWin != null && _startHubWin.IsVisible) { _startHubWin.CloseSmooth(); _startHubWin = null; }
            if (_spotlightWin != null && _spotlightWin.IsVisible) { _spotlightWin.CloseSmooth(); _spotlightWin = null; }
            if (_taskOverviewWin != null && _taskOverviewWin.IsVisible) { _taskOverviewWin.CloseSmooth(); _taskOverviewWin = null; }
            if (_launchpad != null && _launchpad.IsVisible) { _launchpad.CloseSmooth(); _launchpad = null; }
            CloseWindowSwitcher();

            // Enumerate ALL currently visible, non-minimized user windows in exact top-to-bottom Z-order
            var openNow = new List<Tuple<IntPtr, bool>>();
            var sbCls = new StringBuilder(128);
            Native.EnumWindows((h, lp) =>
            {
                if (!Native.IsAltTabWindow(h) || Native.IsIconic(h)) return true;
                uint wpid;
                Native.GetWindowThreadProcessId(h, out wpid);
                if (wpid == _selfPid || wpid == 0) return true;
                sbCls.Clear();
                Native.GetClassName(h, sbCls, sbCls.Capacity);
                string cls = sbCls.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" ||
                    cls == "Windows.UI.Core.CoreWindow" || cls == "XamlExplorerHostIslandWindow" ||
                    cls == "NotifyIconOverflowWindow" || cls == "TopLevelWindowForOverflowXamlIsland" ||
                    cls == "Shell_InputSwitchTopLevelWindow" || cls == "EdgeUiInputTopWndClass")
                    return true;
                Native.RECT rc;
                if (Native.GetWindowRect(h, out rc) && (rc.right - rc.left) > 30 && (rc.bottom - rc.top) > 30)
                    openNow.Add(Tuple.Create(h, Native.IsZoomed(h)));
                return true;
            }, IntPtr.Zero);

            bool settingsVisible = (_settingsWin != null && _settingsWin.IsVisible && _settingsWin.WindowState != WindowState.Minimized);

            if (openNow.Count > 0 || settingsVisible)
            {
                // PHASE 1: ULTRA-FAST ZERO-STUTTER CLEAR (Native Win+D crispness, 0ms UI block!)
                _desktopClearedWindows.Clear();
                _desktopClearedWindows.AddRange(openNow);

                if (settingsVisible)
                {
                    _settingsWin.Hide();
                    _settingsHiddenByShowDesktop = true;
                }

                // When clearing 2+ windows at once, temporarily disable DWM's sluggish 280ms per-window zoom
                // so all windows sweep away in ONE instant, cohesive frame (single window keeps native animation).
                bool batchMode = (openNow.Count >= 2);
                var mutedDwm = new List<IntPtr>();
                var snap = new List<Tuple<IntPtr, bool>>(openNow);

                ThreadPool.QueueUserWorkItem(_ =>
                {
                    for (int i = snap.Count - 1; i >= 0; i--)
                    {
                        IntPtr h = snap[i].Item1;
                        if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h)) continue;
                        if (batchMode || i > 0)
                        {
                            Native.SetDwmTransitionsDisabled(h, true);
                            mutedDwm.Add(h);
                        }
                        Native.ShowWindowAsync(h, i == 0 ? Native.SW_MINIMIZE : Native.SW_SHOWMINNOACTIVE);
                    }

                    IntPtr desktop = Native.FindWindow("Progman", null);
                    if (desktop != IntPtr.Zero) Native.SetForegroundWindow(desktop);

                    // Lightweight fallback only for stubborn windows + restore normal DWM transitions
                    Thread.Sleep(75);
                    foreach (var item in snap)
                    {
                        try
                        {
                            if (Native.IsWindow(item.Item1) && Native.IsWindowVisible(item.Item1) && !Native.IsIconic(item.Item1))
                                Native.PostMessage(item.Item1, 0x0112, (IntPtr)0xF020, IntPtr.Zero);
                        }
                        catch { }
                    }
                    Thread.Sleep(55);
                    foreach (var h in mutedDwm)
                        Native.SetDwmTransitionsDisabled(h, false);
                    Dispatcher.BeginInvoke(new Action(PollWindowsAsync));
                });

                _isFullscreen = false;
                _isMaximized = false;
                _revealPeek = false;
            }
            else if (_desktopClearedWindows.Count > 0 || _settingsHiddenByShowDesktop)
            {
                // PHASE 2: ULTRA-FAST (~30ms) ZERO-STUTTER, ATOMIC Z-ORDER RESTORE!
                // Eliminates slow 300ms choppy multi-app DWM zoom + blocking cross-process SetWindowPos stalls!
                var toRestore = new List<Tuple<IntPtr, bool>>(_desktopClearedWindows);
                _desktopClearedWindows.Clear();

                bool restoreSettings = _settingsHiddenByShowDesktop && _settingsWin != null;
                if (restoreSettings)
                {
                    _settingsHiddenByShowDesktop = false;
                    BringSettingsToFront();
                }

                if (toRestore.Count > 0)
                {
                    bool batchMode = (toRestore.Count >= 2);
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        var aliveOrdered = new List<IntPtr>();
                        var mutedDwm = new List<IntPtr>();

                        for (int i = 0; i < toRestore.Count; i++)
                        {
                            IntPtr h = toRestore[i].Item1;
                            if (!Native.IsWindow(h)) continue;
                            aliveOrdered.Add(h);
                            if (batchMode || i > 0)
                            {
                                Native.SetDwmTransitionsDisabled(h, true);
                                mutedDwm.Add(h);
                            }
                        }

                        if (aliveOrdered.Count == 0) return;

                        // 1. Restore background windows FIRST (N-1 -> 1) quietly without DWM zoom stutter
                        for (int i = toRestore.Count - 1; i >= 1; i--)
                        {
                            IntPtr h = toRestore[i].Item1;
                            if (!Native.IsWindow(h)) continue;
                            if (Native.IsIconic(h) || !Native.IsWindowVisible(h))
                                Native.ShowWindowAsync(h, toRestore[i].Item2 ? Native.SW_SHOWMAXIMIZED : Native.SW_SHOWNOACTIVATE);
                        }

                        // 2. Restore the single frontmost window (0) AFTER background windows so it ALWAYS rises on top!
                        IntPtr topHwnd = toRestore[0].Item1;
                        if (Native.IsWindow(topHwnd) && (Native.IsIconic(topHwnd) || !Native.IsWindowVisible(topHwnd)))
                            Native.ShowWindowAsync(topHwnd, toRestore[0].Item2 ? Native.SW_SHOWMAXIMIZED : Native.SW_RESTORE);

                        // 3. Immediate pure non-blocking Z-order lock (<0.1ms) + focus top window
                        Native.ApplyExactZOrder(aliveOrdered);
                        if (!restoreSettings && Native.IsWindow(topHwnd))
                        {
                            Native.AllowSetForegroundWindow(-1);
                            Native.SetForegroundWindow(topHwnd);
                        }

                        // 4. Two lightweight non-blocking Z-order locks (70ms & 145ms) so heavy apps (Excel/Edge/Electron)
                        // that wake late NEVER leapfrog over the top window!
                        Thread.Sleep(70);
                        Native.ApplyExactZOrder(aliveOrdered);
                        if (!restoreSettings && Native.IsWindow(topHwnd) && Native.GetForegroundWindow() != topHwnd)
                        {
                            Native.AllowSetForegroundWindow(-1);
                            Native.SetForegroundWindow(topHwnd);
                        }

                        Thread.Sleep(75);
                        Native.ApplyExactZOrder(aliveOrdered);
                        if (!restoreSettings && Native.IsWindow(topHwnd) && Native.GetForegroundWindow() != topHwnd)
                        {
                            Native.AllowSetForegroundWindow(-1);
                            Native.SetForegroundWindow(topHwnd);
                        }

                        // 5. Re-enable normal per-window DWM transitions cleanly
                        foreach (var h in mutedDwm)
                            Native.SetDwmTransitionsDisabled(h, false);
                        Dispatcher.BeginInvoke(new Action(PollWindowsAsync));
                    });
                }
            }

            UpdateSlotIndicators();
            _hoverActive = false;
            WakeVSync();
        }

        private DockSlot CreateAppSlot(string key, string name, string path, bool isPinned, AppEntry entry, BitmapSource bmp)
        {
            var slot = new DockSlot
            {
                Key = key, Name = name, LaunchPath = path, IsPinned = isPinned, AppEntry = entry,
                ScaleTf = new ScaleTransform(1.0, 1.0),
                ShiftTf = new TranslateTransform(0, 0),
                BounceTf = new TranslateTransform(0, 0),
                DotShiftTf = new TranslateTransform(0, 0)
            };

            var tg = new TransformGroup();
            tg.Children.Add(slot.ScaleTf);
            tg.Children.Add(slot.ShiftTf);
            tg.Children.Add(slot.BounceTf);

            var iconPopScale = new ScaleTransform(1.0, 1.0);
            var img = new Image
            {
                Source = bmp,
                Width = _effectiveIconSize,
                Height = _effectiveIconSize,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = iconPopScale
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            TextBlock badgeTxt;
            ScaleTransform badgeSc;
            var badgeBd = UnreadBadgeVisuals.CreateBadge(out badgeTxt, out badgeSc, false);

            var iconHost = new Grid
            {
                Width = _effectiveIconSize,
                Height = _effectiveIconSize,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(_effectiveSlotMargin, 0, _effectiveSlotMargin, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                RenderTransformOrigin = new Point(0.5, 1.0),
                RenderTransform = tg
            };
            iconHost.Children.Add(img);
            iconHost.Children.Add(badgeBd);

            // Enable native drag-and-drop onto Recycle Bin icon!
            if (Native.IsRecycleBinPath(path))
            {
                iconHost.AllowDrop = true;
                iconHost.DragEnter += (s, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        e.Effects = DragDropEffects.Move;
                        _mouseX = slot.RestCenterX;
                        _hoverActive = true;
                        WakeVSync();
                    }
                    else
                    {
                        e.Effects = DragDropEffects.None;
                    }
                    e.Handled = true;
                };
                iconHost.DragOver += (s, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        e.Effects = DragDropEffects.Move;
                        _mouseX = slot.RestCenterX;
                        _hoverActive = true;
                        WakeVSync();
                    }
                    else
                    {
                        e.Effects = DragDropEffects.None;
                    }
                    e.Handled = true;
                };
                iconHost.DragLeave += (s, e) =>
                {
                    _hoverActive = false;
                    WakeVSync();
                };
                iconHost.Drop += (s, e) =>
                {
                    _hoverActive = false;
                    WakeVSync();
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                        if (files != null && files.Length > 0)
                        {
                            AnimateSlotBounce(slot);
                            Native.SendFilesToRecycleBinAsync(files, () =>
                            {
                                _lastBinCheckSec = -10;
                                Dispatcher.BeginInvoke(new Action(PollWindowsAsync));
                            });
                        }
                    }
                    e.Handled = true;
                };
            }

            iconHost.MouseEnter += (s, e) => ScheduleMultiWindowPreview(slot);
            iconHost.MouseLeave += (s, e) => CancelPendingMultiWindowPreview(slot);
            iconHost.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CancelPendingMultiWindowPreview(null);
                bool forceNew = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                HandleSlotClick(slot, forceNew);
            };
            iconHost.MouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle)
                {
                    e.Handled = true;
                    HandleSlotClick(slot, true);
                }
            };
            iconHost.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                OpenContextMenu(BuildPerAppMenu(slot), iconHost);
            };

            var dot = new Border
            {
                Width = 4.5,
                Height = 4.5,
                CornerRadius = new CornerRadius(2.25),
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = FrozenBrushCache.Get(Color.FromArgb(190, 30, 41, 59)),
                Opacity = 0,
                RenderTransform = slot.DotShiftTf
            };

            slot.IconElement = iconHost;
            slot.IconImage = img;
            slot.IconPopScale = iconPopScale;
            slot.BadgeBorder = badgeBd;
            slot.BadgeText = badgeTxt;
            slot.BadgeScaleTf = badgeSc;
            slot.IndicatorDot = dot;

            // Apply any already-known live unread badge immediately on rebuild (without re-bouncing)
            string bKey = Native.NormalizeBadgeAppKey(!string.IsNullOrEmpty(name) ? name : path);
            if (!string.IsNullOrEmpty(bKey) && !_bakedBadgeIconPaths.Contains(path ?? ""))
            {
                string curB;
                if (_liveUnreadBadges.TryGetValue(bKey, out curB) && !string.IsNullOrEmpty(curB))
                    UnreadBadgeVisuals.ApplyState(badgeBd, badgeTxt, badgeSc, ref slot.CurrentBadge, curB, false);
            }
            return slot;
        }

        private BitmapSource GetWinStartBmp()
        {
            if (_winStartBmp == null)
            {
                string p = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"icons\winstart.png");
                if (File.Exists(p))
                {
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(p, UriKind.Absolute); bi.EndInit(); bi.Freeze();
                    _winStartBmp = bi;
                }
            }
            return _winStartBmp;
        }

        private BitmapSource GetCustomizerBmp()
        {
            if (_customizerBmp == null)
            {
                string p = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"icons\customizer.png");
                if (File.Exists(p))
                {
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(p, UriKind.Absolute); bi.EndInit(); bi.Freeze();
                    _customizerBmp = bi;
                }
            }
            return _customizerBmp;
        }

        private BitmapSource GetWinSearchBmp()
        {
            if (_winSearchBmp == null)
            {
                string p = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"icons\winsearch.png");
                if (File.Exists(p))
                {
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(p, UriKind.Absolute); bi.EndInit(); bi.Freeze();
                    _winSearchBmp = bi;
                }
            }
            return _winSearchBmp;
        }

        private DockSlot CreateSearchSlot()
        {
            var slot = new DockSlot
            {
                Key = "winsearch", Name = "Windows 搜索", IsStart = true,
                ScaleTf = new ScaleTransform(1.0, 1.0),
                ShiftTf = new TranslateTransform(0, 0),
                BounceTf = new TranslateTransform(0, 0),
                DotShiftTf = new TranslateTransform(0, 0)
            };

            var tg = new TransformGroup();
            tg.Children.Add(slot.ScaleTf);
            tg.Children.Add(slot.ShiftTf);
            tg.Children.Add(slot.BounceTf);

            var img = new Image
            {
                Source = GetWinSearchBmp(),
                Width = _effectiveIconSize,
                Height = _effectiveIconSize,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(_effectiveSlotMargin, 0, _effectiveSlotMargin, 0),
                Cursor = Cursors.Hand,
                RenderTransformOrigin = new Point(0.5, 1.0),
                RenderTransform = tg
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            img.MouseLeftButtonUp += (s, e) => { e.Handled = true; AnimateSlotBounce(slot); ToggleSpotlight(); };
            img.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                var cm = new ContextMenu();
                var mSpot = new MenuItem { Header = L10n.T("m_spot_open") };
                mSpot.Click += (s2, e2) => ToggleSpotlight();
                cm.Items.Add(mSpot);
                var mWinS = new MenuItem { Header = L10n.T("m_spot_wins") };
                mWinS.Click += (s2, e2) => Native.SendWinCombo(Native.VK_S);
                cm.Items.Add(mWinS);
                var mEv = new MenuItem { Header = L10n.T("m_spot_ev") };
                mEv.Click += (s2, e2) =>
                {
                    string ev = Native.ResolveMediaAppPath("everything");
                    if (!string.IsNullOrEmpty(ev)) LaunchPathSafe(ev);
                };
                cm.Items.Add(mEv);
                cm.Items.Add(new Separator());
                AppendDockSettingsItems(cm);
                OpenContextMenu(cm, img);
            };

            slot.IconElement = img;
            slot.IndicatorDot = new Border { Width = 4.5, Height = 4.5, Margin = new Thickness(0, 4, 0, 0), Opacity = 0, RenderTransform = slot.DotShiftTf };
            return slot;
        }

        private DockSlot CreateStartSlot()
        {
            var slot = new DockSlot
            {
                Key = "winstart", Name = "开始与电源", IsStart = true,
                ScaleTf = new ScaleTransform(1.0, 1.0),
                ShiftTf = new TranslateTransform(0, 0),
                BounceTf = new TranslateTransform(0, 0),
                DotShiftTf = new TranslateTransform(0, 0)
            };

            var tg = new TransformGroup();
            tg.Children.Add(slot.ScaleTf);
            tg.Children.Add(slot.ShiftTf);
            tg.Children.Add(slot.BounceTf);

            var img = new Image
            {
                Source = GetWinStartBmp(),
                Width = _effectiveIconSize,
                Height = _effectiveIconSize,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(_effectiveSlotMargin, 0, _effectiveSlotMargin, 0),
                Cursor = Cursors.Hand,
                RenderTransformOrigin = new Point(0.5, 1.0),
                RenderTransform = tg
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            img.MouseLeftButtonUp += (s, e) => { e.Handled = true; AnimateSlotBounce(slot); ToggleStartHub(); };
            img.MouseDown += (s, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; ShowPowerOverlay(); } };
            img.MouseRightButtonUp += (s, e) => { e.Handled = true; OpenContextMenu(BuildStartPowerMenu(), img); };

            slot.IconElement = img;
            slot.IndicatorDot = new Border { Width = 4.5, Height = 4.5, Margin = new Thickness(0, 4, 0, 0), Opacity = 0, RenderTransform = slot.DotShiftTf };
            return slot;
        }

        private ContextMenu BuildStartPowerMenu()
        {
            var cm = new ContextMenu();
            var mHub = new MenuItem { Header = L10n.T("m_hub_open") };
            mHub.Click += (s, e) => ToggleStartHub();
            cm.Items.Add(mHub);

            var mStart = new MenuItem { Header = L10n.T("m_hub_win") };
            mStart.Click += (s, e) => Native.SendWinKey();
            cm.Items.Add(mStart);

            var mPower = new MenuItem { Header = L10n.T("m_hub_pwr") };
            mPower.Click += (s, e) => ShowPowerOverlay();
            cm.Items.Add(mPower);

            cm.Items.Add(new Separator());

            var mLock = new MenuItem { Header = L10n.T("m_pwr_lock") };
            mLock.Click += (s, e) => DesktopHelpers.LockWorkStation();
            cm.Items.Add(mLock);

            var mSleep = new MenuItem { Header = L10n.T("m_pwr_sleep") };
            mSleep.Click += (s, e) => DesktopHelpers.SetSuspendState(false, false, false);
            cm.Items.Add(mSleep);

            var mRestart = new MenuItem { Header = L10n.T("m_pwr_restart") };
            mRestart.Click += (s, e) => ShowPowerOverlay();
            cm.Items.Add(mRestart);

            var mShutdown = new MenuItem { Header = L10n.T("m_pwr_shutdown") };
            mShutdown.Click += (s, e) => ShowPowerOverlay();
            cm.Items.Add(mShutdown);

            cm.Items.Add(new Separator());
            AppendDockSettingsItems(cm);
            return cm;
        }

        public void ToggleTrayPanel(bool fromTopBar)
        {
            if (_controlCenterWin != null && _controlCenterWin.IsVisible) { _controlCenterWin.CloseSmooth(); _controlCenterWin = null; }
            if (_calendarWin != null && _calendarWin.IsVisible) { _calendarWin.CloseSmooth(); _calendarWin = null; }
            if (_imePickerWin != null && _imePickerWin.IsVisible) { _imePickerWin.CloseSmooth(); _imePickerWin = null; }
            if (_startHubWin != null && _startHubWin.IsVisible) { _startHubWin.CloseSmooth(); _startHubWin = null; }
            if (_taskOverviewWin != null && _taskOverviewWin.IsVisible) { _taskOverviewWin.CloseSmooth(); _taskOverviewWin = null; }
            CloseWindowSwitcher();

            if (_trayPanelWin != null && _trayPanelWin.IsVisible)
            {
                _trayLastClosedUtc = DateTime.UtcNow;
                _trayPanelWin.CloseSmooth();
                _trayPanelWin = null;
                WakeVSync();
                return;
            }

            // Debounce so clicking '^' right as the outside-click monitor closed the panel never re-opens it!
            if ((DateTime.UtcNow - _trayLastClosedUtc).TotalMilliseconds < 280) return;
            if (_trayOpeningAsync) return;

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double shelfW = _shelfLayer.ActualWidth > 10 ? _shelfLayer.ActualWidth : _restPillWidth;
            double anchorRight = fromTopBar ? (sw - 16.0) : ((sw + shelfW) * 0.5);
            double anchorY = fromTopBar ? TopBarWindow.BarHeight : (sh - BaseBottomMargin - _shelfLayer.Height);

            Action<List<RealTrayItem>> openWithItems = items =>
            {
                if (_trayPanelWin != null && _trayPanelWin.IsVisible) return;
                _trayPanelWin = new TrayPanelWindow(_prefs, anchorRight, anchorY, fromTopBar, items);
                _trayPanelWin.Closed += (s, e) => { _trayLastClosedUtc = DateTime.UtcNow; _trayPanelWin = null; WakeVSync(); };
                _trayPanelWin.Show();
                WakeVSync();
            };

            var fresh = NativeTrayBridge.GetCachedIfFresh(6.0);
            if (fresh != null && fresh.Count > 0)
            {
                openWithItems(fresh);
                return;
            }

            // Query 100% real Windows 11 system tray icons invisibly (0x0 clipped, ZERO taskbar flash!) BEFORE showing!
            _trayOpeningAsync = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<RealTrayItem> items = null;
                try { items = NativeTrayBridge.QueryRealTrayIcons(); }
                catch { }
                finally { _trayOpeningAsync = false; }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (items != null) openWithItems(items);
                }));
            });
        }

        public void ToggleSpotlight()
        {
            if (_controlCenterWin != null && _controlCenterWin.IsVisible) { _controlCenterWin.CloseSmooth(); _controlCenterWin = null; }
            if (_calendarWin != null && _calendarWin.IsVisible) { _calendarWin.CloseSmooth(); _calendarWin = null; }
            if (_trayPanelWin != null && _trayPanelWin.IsVisible) { _trayPanelWin.CloseSmooth(); _trayPanelWin = null; }
            if (_imePickerWin != null && _imePickerWin.IsVisible) { _imePickerWin.CloseSmooth(); _imePickerWin = null; }
            if (_startHubWin != null && _startHubWin.IsVisible) { _startHubWin.CloseSmooth(); _startHubWin = null; }

            if (_spotlightWin != null && _spotlightWin.IsVisible)
            {
                _spotlightWin.CloseSmooth();
                _spotlightWin = null;
                WakeVSync();
                return;
            }
            _spotlightWin = new SpotlightWindow(_cfg, _prefs, _icons, () => OpenSettings(), ShowPowerOverlay, () => _prefs.Save(_prefsPath));
            _spotlightWin.Closed += (s, e) => { _spotlightWin = null; WakeVSync(); };
            _spotlightWin.Show();
            WakeVSync();
        }

        public void ToggleControlCenter(bool fromTopBar)
        {
            if (_calendarWin != null && _calendarWin.IsVisible) { _calendarWin.CloseSmooth(); _calendarWin = null; }
            if (_trayPanelWin != null && _trayPanelWin.IsVisible) { _trayPanelWin.CloseSmooth(); _trayPanelWin = null; }
            if (_startHubWin != null && _startHubWin.IsVisible) { _startHubWin.CloseSmooth(); _startHubWin = null; }
            if (_taskOverviewWin != null && _taskOverviewWin.IsVisible) { _taskOverviewWin.CloseSmooth(); _taskOverviewWin = null; }

            if (_controlCenterWin != null && _controlCenterWin.IsVisible)
            {
                _controlCenterWin.CloseSmooth();
                _controlCenterWin = null;
                WakeVSync();
                return;
            }

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double shelfW = _shelfLayer.ActualWidth > 10 ? _shelfLayer.ActualWidth : _restPillWidth;
            double anchorRight = fromTopBar ? (sw - 16.0) : ((sw + shelfW) * 0.5);
            double anchorY = fromTopBar ? TopBarWindow.BarHeight : (sh - BaseBottomMargin - _shelfLayer.Height);

            _controlCenterWin = new ControlCenterWindow(_prefs, anchorRight, anchorY, fromTopBar, () => OpenSettings(), ShowPowerOverlay);
            _controlCenterWin.Closed += (s, e) => { _controlCenterWin = null; WakeVSync(); };
            _controlCenterWin.Show();
            WakeVSync();
        }

        public void ToggleCalendarPanel(bool fromTopBar)
        {
            if (_controlCenterWin != null && _controlCenterWin.IsVisible) { _controlCenterWin.CloseSmooth(); _controlCenterWin = null; }
            if (_trayPanelWin != null && _trayPanelWin.IsVisible) { _trayPanelWin.CloseSmooth(); _trayPanelWin = null; }
            if (_startHubWin != null && _startHubWin.IsVisible) { _startHubWin.CloseSmooth(); _startHubWin = null; }
            if (_taskOverviewWin != null && _taskOverviewWin.IsVisible) { _taskOverviewWin.CloseSmooth(); _taskOverviewWin = null; }

            if (_calendarWin != null && _calendarWin.IsVisible)
            {
                _calendarWin.CloseSmooth();
                _calendarWin = null;
                WakeVSync();
                return;
            }

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double shelfW = _shelfLayer.ActualWidth > 10 ? _shelfLayer.ActualWidth : _restPillWidth;
            double anchorRight = fromTopBar ? (sw - 16.0) : ((sw + shelfW) * 0.5);
            double anchorY = fromTopBar ? TopBarWindow.BarHeight : (sh - BaseBottomMargin - _shelfLayer.Height);

            _calendarWin = new CalendarPanelWindow(_prefs, anchorRight, anchorY, fromTopBar);
            _calendarWin.Closed += (s, e) => { _calendarWin = null; WakeVSync(); };
            _calendarWin.Show();
            WakeVSync();
        }

        public void ToggleStartHub()
        {
            if (_controlCenterWin != null && _controlCenterWin.IsVisible) { _controlCenterWin.CloseSmooth(); _controlCenterWin = null; }
            if (_calendarWin != null && _calendarWin.IsVisible) { _calendarWin.CloseSmooth(); _calendarWin = null; }
            if (_startHubWin != null && _startHubWin.IsVisible)
            {
                _startHubWin.CloseSmooth();
                _startHubWin = null;
                WakeVSync();
                return;
            }
            // Compute exact visual left edge & top edge of the Dock shelf so StartHub floats 14px cleanly ABOVE it!
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double shelfW = _shelfLayer.ActualWidth > 10 ? _shelfLayer.ActualWidth : _restPillWidth;
            double dockLeft = (sw - shelfW) * 0.5;
            double dockTopY = sh - BaseBottomMargin - _shelfLayer.Height;

            _startHubWin = new StartHubWindow(_prefs, dockLeft, dockTopY, () => OpenSettings(), ToggleLaunchpad, ToggleSpotlight);
            _startHubWin.Closed += (s, e) => { _startHubWin = null; WakeVSync(); };
            _startHubWin.Show();
            WakeVSync();
        }

        public void ShowPowerOverlay()
        {
            if (_powerWin != null && _powerWin.IsVisible)
            {
                _powerWin.CloseSmooth();
                _powerWin = null;
                return;
            }
            _powerWin = new PowerOverlayWindow();
            _powerWin.Closed += (s, e) => _powerWin = null;
            _powerWin.Show();
            _powerWin.Activate();
        }

        private DockSlot CreateLaunchpadSlot()
        {
            var slot = new DockSlot
            {
                Key = "launchpad", Name = "全部应用", IsLaunchpad = true,
                ScaleTf = new ScaleTransform(1.0, 1.0),
                ShiftTf = new TranslateTransform(0, 0),
                BounceTf = new TranslateTransform(0, 0),
                DotShiftTf = new TranslateTransform(0, 0)
            };

            var tg = new TransformGroup();
            tg.Children.Add(slot.ScaleTf);
            tg.Children.Add(slot.ShiftTf);
            tg.Children.Add(slot.BounceTf);

            var bg = new Border
            {
                Width = _effectiveIconSize, Height = _effectiveIconSize, CornerRadius = new CornerRadius(Math.Max(9, Math.Round(_effectiveIconSize * 0.25))),
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(_effectiveSlotMargin, 0, _effectiveSlotMargin, 0),
                Cursor = Cursors.Hand, RenderTransformOrigin = new Point(0.5, 1.0), RenderTransform = tg,
                Background = new LinearGradientBrush(Color.FromRgb(255, 255, 255), Color.FromRgb(236, 241, 248), new Point(0, 0), new Point(1, 1)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(160, 203, 213, 225)), BorderThickness = new Thickness(1)
            };

            var grid = new UniformGrid { Rows = 3, Columns = 3, Margin = new Thickness(8) };
            Color[] colors =
            {
                Color.FromRgb(244, 114, 182), Color.FromRgb(251, 146, 60), Color.FromRgb(250, 204, 21),
                Color.FromRgb(52, 211, 153),  Color.FromRgb(56, 189, 248), Color.FromRgb(129, 140, 248),
                Color.FromRgb(167, 139, 250), Color.FromRgb(248, 113, 113), Color.FromRgb(148, 163, 184)
            };
            foreach (var c in colors)
                grid.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Margin = new Thickness(1.6), Background = FrozenBrushCache.Get(c) });

            bg.Child = grid;
            bg.MouseLeftButtonUp += (s, e) => { e.Handled = true; AnimateSlotBounce(slot); ToggleLaunchpad(); };
            bg.MouseRightButtonUp += (s, e) => { e.Handled = true; OpenContextMenu(BuildDockSettingsMenu(), bg); };

            slot.IconElement = bg;
            slot.IndicatorDot = new Border { Width = 4.5, Height = 4.5, Margin = new Thickness(0, 4, 0, 0), Opacity = 0, RenderTransform = slot.DotShiftTf };
            return slot;
        }

        // ============================================================
        // SMART WINDOW SWITCHING LOGIC (True Daily-Driver OS Dock!)
        // ============================================================
        private void BringSettingsToFront()
        {
            if (_settingsWin == null) return;
            _settingsHiddenByShowDesktop = false;
            if (!_settingsWin.IsVisible) _settingsWin.Show();
            if (_settingsWin.WindowState == WindowState.Minimized)
                _settingsWin.WindowState = WindowState.Normal;
            IntPtr h = new WindowInteropHelper(_settingsWin).Handle;
            if (h != IntPtr.Zero) Native.ForceForeground(h);
            _settingsWin.Activate();
        }

        private void ScheduleMultiWindowPreview(DockSlot slot)
        {
            if (slot == null || slot.IsStart || slot.IsLaunchpad || slot.IsSettingsApp) return;
            var alive = slot.Hwnds.Where(h => Native.IsWindow(h)).ToList();
            if (alive.Count < 2) return;

            if (_switcherWin != null && !_switcherWin.IsClosing && _switcherWin.IsVisible &&
                string.Equals(_switcherWin.SlotKey, slot.Key, StringComparison.OrdinalIgnoreCase))
                return;

            _pendingHoverSlot = slot;
            if (_switcherHoverTimer == null)
            {
                _switcherHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(290) };
                _switcherHoverTimer.Tick += (s, e) =>
                {
                    _switcherHoverTimer.Stop();
                    var target = _pendingHoverSlot;
                    _pendingHoverSlot = null;
                    if (target != null && target.Hwnds.Count(h => Native.IsWindow(h)) >= 2)
                        ShowWindowSwitcher(target);
                };
            }
            _switcherHoverTimer.Stop();
            _switcherHoverTimer.Start();
        }

        private void CancelPendingMultiWindowPreview(DockSlot slot)
        {
            if (slot == null || _pendingHoverSlot == slot)
            {
                _pendingHoverSlot = null;
                if (_switcherHoverTimer != null) _switcherHoverTimer.Stop();
            }
        }

        private void ShowWindowSwitcher(DockSlot slot)
        {
            if (slot == null) return;
            if (_controlCenterWin != null && _controlCenterWin.IsVisible) { _controlCenterWin.CloseSmooth(); _controlCenterWin = null; }
            if (_calendarWin != null && _calendarWin.IsVisible) { _calendarWin.CloseSmooth(); _calendarWin = null; }
            if (_trayPanelWin != null && _trayPanelWin.IsVisible) { _trayPanelWin.CloseSmooth(); _trayPanelWin = null; }
            if (_imePickerWin != null && _imePickerWin.IsVisible) { _imePickerWin.CloseSmooth(); _imePickerWin = null; }
            if (_startHubWin != null && _startHubWin.IsVisible) { _startHubWin.CloseSmooth(); _startHubWin = null; }
            CloseWindowSwitcher();

            BitmapSource iconBmp = null;
            var img = slot.IconImage ?? (slot.IconElement as Image);
            if (img != null) iconBmp = img.Source as BitmapSource;

            double sh = SystemParameters.PrimaryScreenHeight;
            double dockTopY = sh - BaseBottomMargin - _shelfLayer.Height;
            double centerX = slot.RestCenterX + slot.ShiftTf.X;

            _switcherWin = new WindowSwitcherWindow(
                _prefs,
                slot,
                iconBmp,
                centerX,
                dockTopY,
                () => { AnimateSlotBounce(slot); LaunchPathSafe(slot.LaunchPath); },
                () => { UpdateSlotIndicators(); PollWindowsAsync(); });
            _switcherWin.Closed += (s, e) =>
            {
                if (_switcherWin == s) _switcherWin = null;
                WakeVSync();
            };
            _switcherWin.Show();
            WakeVSync();
        }

        private void CloseWindowSwitcher()
        {
            CancelPendingMultiWindowPreview(null);
            if (_switcherWin != null)
            {
                if (_switcherWin.IsVisible && !_switcherWin.IsClosing) _switcherWin.CloseSmooth();
                _switcherWin = null;
            }
        }

        private void HandleSlotClick(DockSlot slot, bool forceNewInstance)
        {
            if (slot.IsSettingsApp)
            {
                if (_settingsWin == null)
                {
                    AnimateSlotBounce(slot);
                    OpenSettings();
                }
                else
                {
                    IntPtr h = new WindowInteropHelper(_settingsWin).Handle;
                    bool isFg = _settingsWin.IsVisible &&
                                _settingsWin.WindowState != WindowState.Minimized &&
                                (h != IntPtr.Zero && Native.GetForegroundWindow() == h);
                    if (isFg)
                    {
                        _settingsWin.Hide();
                    }
                    else
                    {
                        AnimateSlotBounce(slot);
                        BringSettingsToFront();
                    }
                }
                UpdateSlotIndicators();
                return;
            }

            var alive = slot.Hwnds.Where(h => Native.IsWindow(h)).ToList();

            if (forceNewInstance || alive.Count == 0)
            {
                _bootUserBypassUntilUtc = DateTime.UtcNow.AddSeconds(7);
                CloseWindowSwitcher();
                AnimateSlotBounce(slot);
                LaunchPathSafe(slot.LaunchPath);
                return;
            }

            // Multiple open windows/pages -> Smart Primary-Page Priority Algorithm!
            // Hovering still opens the live preview switcher; clicking immediately brings the app's Main Page to front!
            if (alive.Count >= 2)
            {
                CloseWindowSwitcher();
                _bootUserBypassUntilUtc = DateTime.UtcNow.AddSeconds(5);

                var ranked = RankSlotWindowsByMainPriority(slot, alive);
                IntPtr curFg = Native.GetForegroundWindow();
                int fgRank = ranked.IndexOf(curFg);
                IntPtr targetHwnd;
                if (fgRank >= 0 && !Native.IsIconic(curFg) && Native.IsWindowVisible(curFg))
                {
                    // Already focused on one page -> cycle cleanly to the next page!
                    targetHwnd = ranked[(fgRank + 1) % ranked.Count];
                }
                else
                {
                    // Switching to this app -> ALWAYS prioritize its true Main Page!
                    targetHwnd = ranked[0];
                }

                _lastFocusedHwndBySlot[slot.Key] = targetHwnd;
                AnimateSlotBounce(slot);
                Native.ForceForeground(targetHwnd);
                return;
            }

            CloseWindowSwitcher();
            IntPtr fg = Native.GetForegroundWindow();
            int fgIdx = alive.IndexOf(fg);
            bool targetIsMinimized = Native.IsIconic(alive[0]);
            bool targetIsVisible = Native.IsWindowVisible(alive[0]);

            // Only minimize if the window is genuinely foreground AND visible AND NOT already minimized!
            if (fgIdx >= 0 && !targetIsMinimized && targetIsVisible)
            {
                Native.ShowWindowAsync(alive[0], Native.SW_MINIMIZE);
                IntPtr desktop = Native.FindWindow("Progman", null);
                if (desktop != IntPtr.Zero) Native.SetForegroundWindow(desktop);
            }
            else
            {
                // Minimized, hidden, or behind other windows -> crisp bounce + guaranteed restore & focus!
                _bootUserBypassUntilUtc = DateTime.UtcNow.AddSeconds(5);
                _lastFocusedHwndBySlot[slot.Key] = alive[0];
                AnimateSlotBounce(slot);
                Native.ForceForeground(alive[0]);
            }
        }

        private List<IntPtr> RankSlotWindowsByMainPriority(DockSlot slot, List<IntPtr> alive)
        {
            IntPtr lastUsed = IntPtr.Zero;
            if (slot != null && !string.IsNullOrEmpty(slot.Key))
                _lastFocusedHwndBySlot.TryGetValue(slot.Key, out lastUsed);

            string appNm = (slot != null ? (slot.Name ?? "") : "").Trim();
            string[] auxKeywords =
            {
                "发现新版本", "更新", "update", "设置", "settings", "偏好", "选项",
                "登录", "login", "sign in", "小窗", "画中画", "picture in picture",
                "悬浮", "图片查看", "查看图片", "聊天记录", "devtools", "developer tools",
                "关于", "about", "提示", "通知", "属性", "properties"
            };

            var sb = new StringBuilder(256);
            var scored = new List<Tuple<IntPtr, int, int>>();
            for (int i = 0; i < alive.Count; i++)
            {
                IntPtr h = alive[i];
                int score = 0;
                sb.Clear();
                Native.GetWindowText(h, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                string lowerTitle = title.ToLowerInvariant();

                bool isMin = Native.IsIconic(h);
                bool isZoom = Native.IsZoomed(h);

                // Check window size (prefer real main workspace over tiny popup/dialog/mini-player!)
                int w = 0, ht = 0;
                Native.RECT rc;
                if (!isMin && Native.GetWindowRect(h, out rc))
                {
                    w = Math.Max(0, rc.right - rc.left);
                    ht = Math.Max(0, rc.bottom - rc.top);
                }

                bool isAux = false;
                for (int k = 0; k < auxKeywords.Length; k++)
                {
                    if (lowerTitle.IndexOf(auxKeywords[k], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        isAux = true;
                        break;
                    }
                }
                if (!isMin && w > 0 && ht > 0 && (w < 460 || ht < 320))
                    isAux = true;

                if (isAux) score -= 500;
                else score += 300;

                if (isZoom) score += 140;
                if (!isMin && w > 0 && ht > 0)
                {
                    double areaRatio = Math.Min(1.0, ((double)w * ht) / (1920.0 * 1080.0));
                    score += (int)Math.Round(areaRatio * 180.0);
                }

                // Primary title matching app name (e.g. "微信", "更好的原神", "Excel", "Word")
                if (!string.IsNullOrEmpty(appNm) && !string.IsNullOrEmpty(title))
                {
                    if (title.Equals(appNm, StringComparison.OrdinalIgnoreCase)) score += 180;
                    else if (title.IndexOf(appNm, StringComparison.OrdinalIgnoreCase) >= 0) score += 90;
                }

                // Prefer the most recently used main page of this app (unless it was an auxiliary popup!)
                if (!isAux && lastUsed != IntPtr.Zero && h == lastUsed)
                    score += 240;

                if (!isMin) score += 50;

                scored.Add(Tuple.Create(h, score, i));
            }

            scored.Sort((a, b) =>
            {
                int cmp = b.Item2.CompareTo(a.Item2);
                return cmp != 0 ? cmp : a.Item3.CompareTo(b.Item3);
            });
            return scored.Select(x => x.Item1).ToList();
        }

        // ============================================================
        // REAL-TIME SMART APP AUTO-DISCOVERY & LIVE WATCHER ENGINE
        // Automatically detects newly installed desktop (.lnk) AND
        // Microsoft Store / MSIX (shell:AppsFolder) apps with ZERO
        // manual work, auto-categorizes them, extracts crisp 256px icons,
        // and auto-prunes uninstalled dead shortcuts!
        // ============================================================
        private void StartLiveAppAutoSync()
        {
            _appWatchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
            _appWatchDebounceTimer.Tick += (s, e) =>
            {
                _appWatchDebounceTimer.Stop();
                ScanAndSyncNewAppsAsync();
            };

            // Fast 220ms live dynamic shortcut icon watcher (instant updates for Douyin redpoint / dynamic .lnk icons!)
            _iconChangeDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _iconChangeDebounceTimer.Tick += (s, e) =>
            {
                _iconChangeDebounceTimer.Stop();
                List<string> paths;
                lock (_iconWatchLock)
                {
                    paths = new List<string>(_pendingChangedIconPaths);
                    _pendingChangedIconPaths.Clear();
                }
                if (paths.Count > 0)
                    RefreshChangedShortcutIconsAsync(paths);
            };

            Action<string, bool> watchDir = (dir, subdirs) =>
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                try
                {
                    var w = new FileSystemWatcher(dir, "*.lnk")
                    {
                        IncludeSubdirectories = subdirs,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                        EnableRaisingEvents = true
                    };
                    FileSystemEventHandler onEvt = (s, e) =>
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_appWatchDebounceTimer != null)
                            {
                                _appWatchDebounceTimer.Stop();
                                _appWatchDebounceTimer.Start();
                            }
                        }));
                    };
                    FileSystemEventHandler onChanged = (s, e) =>
                    {
                        if (e == null || string.IsNullOrEmpty(e.FullPath)) return;
                        lock (_iconWatchLock) { _pendingChangedIconPaths.Add(e.FullPath); }
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_iconChangeDebounceTimer != null)
                            {
                                _iconChangeDebounceTimer.Stop();
                                _iconChangeDebounceTimer.Start();
                            }
                        }));
                    };
                    RenamedEventHandler onRen = (s, e) => onEvt(s, null);
                    w.Created += onEvt;
                    w.Deleted += onEvt;
                    w.Renamed += onRen;
                    w.Changed += onChanged;
                    _appWatchers.Add(w);
                }
                catch { }
            };

            // Watch Desktop top-level (ignores 桌面收纳 subfolder) + Start Menu trees
            watchDir(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), false);
            watchDir(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), false);
            watchDir(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"), true);
            watchDir(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs"), true);

            // Periodic lightweight delta check (catches silent Microsoft Store / MSIX installs that create no .lnk!)
            _appAutoSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(120) };
            _appAutoSyncTimer.Tick += (s, e) => ScanAndSyncNewAppsAsync();
            _appAutoSyncTimer.Start();

            // Run first check 3.5 seconds after boot (zero impact on startup latency!)
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(3500);
                Dispatcher.BeginInvoke(new Action(ScanAndSyncNewAppsAsync));
            });
        }

        private void StopLiveAppAutoSync()
        {
            if (_appAutoSyncTimer != null) { _appAutoSyncTimer.Stop(); _appAutoSyncTimer = null; }
            if (_appWatchDebounceTimer != null) { _appWatchDebounceTimer.Stop(); _appWatchDebounceTimer = null; }
            if (_iconChangeDebounceTimer != null) { _iconChangeDebounceTimer.Stop(); _iconChangeDebounceTimer = null; }
            foreach (var w in _appWatchers)
            {
                try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
            }
            _appWatchers.Clear();
        }

        private void RefreshChangedShortcutIconsAsync(List<string> changedPaths)
        {
            var allTracked = new List<AppEntry>();
            if (_cfg.Dock != null) allTracked.AddRange(_cfg.Dock);
            if (_cfg.Apps != null) allTracked.AddRange(_cfg.Apps);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                var updated = new List<Tuple<string, BitmapSource, bool>>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in changedPaths)
                {
                    if (string.IsNullOrEmpty(p) || !seen.Add(p)) continue;
                    AppEntry match = allTracked.FirstOrDefault(a => a != null && string.Equals(a.Path, p, StringComparison.OrdinalIgnoreCase));
                    if (match == null) continue;
                    string directIco;
                    bool baked;
                    string stamp = Native.GetShortcutFreshnessStamp(p, out directIco, out baked);
                    lock (_shortcutIconStamps) { _shortcutIconStamps[p] = stamp; }
                    var freshBmp = Native.LoadIconForApp(match, 128, true);
                    if (freshBmp != null)
                        updated.Add(Tuple.Create(p, freshBmp, baked));
                }

                if (updated.Count > 0)
                {
                    Dispatcher.BeginInvoke(new Action(() => ApplyRefreshedDynamicIcons(updated)));
                }
            });
        }

        private void ApplyRefreshedDynamicIcons(List<Tuple<string, BitmapSource, bool>> updated)
        {
            if (updated == null || updated.Count == 0) return;
            foreach (var item in updated)
            {
                string path = item.Item1;
                BitmapSource bmp = item.Item2;
                bool hasBaked = item.Item3;
                if (string.IsNullOrEmpty(path) || bmp == null) continue;

                _icons[path] = bmp;
                if (hasBaked) _bakedBadgeIconPaths.Add(path);
                else _bakedBadgeIconPaths.Remove(path);

                foreach (var slot in _slots)
                {
                    if (string.Equals(slot.LaunchPath, path, StringComparison.OrdinalIgnoreCase))
                    {
                        var img = slot.IconImage ?? (slot.IconElement as Image);
                        UnreadBadgeVisuals.AnimateIconRefresh(img, slot.IconPopScale, bmp);
                        if (hasBaked)
                            UnreadBadgeVisuals.ApplyState(slot.BadgeBorder, slot.BadgeText, slot.BadgeScaleTf, ref slot.CurrentBadge, "", true);
                    }
                }
                if (_launchpad != null && _launchpad.IsVisible)
                    _launchpad.UpdateLiveIcon(path, bmp, hasBaked);
            }
        }

        private void ApplyLiveUnreadBadges(Dictionary<string, string> nextBadges)
        {
            _liveUnreadBadges.Clear();
            if (nextBadges != null)
            {
                foreach (var kv in nextBadges) _liveUnreadBadges[kv.Key] = kv.Value;
            }

            foreach (var slot in _slots)
            {
                if (slot.IsLaunchpad || slot.IsStart || slot.IsSettingsApp || slot.IsExiting) continue;
                string bKey = Native.NormalizeBadgeAppKey(!string.IsNullOrEmpty(slot.Name) ? slot.Name : slot.LaunchPath);
                string next = "";
                if (!string.IsNullOrEmpty(bKey) && !_bakedBadgeIconPaths.Contains(slot.LaunchPath ?? ""))
                    _liveUnreadBadges.TryGetValue(bKey, out next);
                UnreadBadgeVisuals.ApplyState(slot.BadgeBorder, slot.BadgeText, slot.BadgeScaleTf, ref slot.CurrentBadge, next ?? "", _hasCompletedFirstPoll, slot.BounceTf);
            }

            if (_launchpad != null && _launchpad.IsVisible)
                _launchpad.UpdateLiveBadges(_liveUnreadBadges);
        }

        private static bool IsJunkAutoAppName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            string t = name.Trim();
            if (t.Length < 2 || t.Length > 34) return true;
            string low = t.ToLowerInvariant();
            string[] bad =
            {
                "卸载", "uninstall", "helper", "updater", "upgrade", "crash", "setup", "install",
                "redistributable", "runtime", "sdk", "driver", "hotfix", "language pack", "framework",
                "help", "帮助", "manual", "readme", "documentation", "release notes", "license",
                "website", "网页", "命令行", "command prompt", "developer powershell", "diagnostic",
                "诊断", "修复", "repair", "向导", "bug report", "feedback", "反馈中心", "快速助手",
                "获取帮助", "入门", "提示", "讲述人", "放大镜", "屏幕键盘", "步骤记录器", "字符映射表",
                "注册表", "事件查看器", "磁盘清理", "碎片整理", "数据源", "odbc", "写字板", "internet explorer"
            };
            for (int i = 0; i < bad.Length; i++)
                if (low.IndexOf(bad[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static string AutoGuessCategory(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("chrome") || n.Contains("edge") || n.Contains("firefox") || n.Contains("brave") || n.Contains("浏览器")) return "浏览器";
            if (n.Contains("微信") || n.Contains("wechat") || n == "qq" || n.Contains("钉钉") || n.Contains("飞书") || n.Contains("腾讯会议") || n.Contains("discord") || n.Contains("telegram") || n.Contains("kook")) return "社交";
            if (n.Contains("code") || n.Contains("studio") || n.Contains("cursor") || n.Contains("antigravity") || n.Contains("idea") || n.Contains("pycharm") || n.Contains("git") || n.Contains("python") || n.Contains("docker") || n.Contains("chatgpt") || n.Contains("deepseek") || n.Contains("gemini") || n.Contains("claude") || n.Contains("muse")) return "AI与开发";
            if (n.Contains("word") || n.Contains("excel") || n.Contains("powerpoint") || n.Contains("wps") || n.Contains("office") || n.Contains("photoshop") || n.Contains("premiere") || n.Contains("blender") || n.Contains("figma") || n.Contains("剪映") || n.Contains("obs") || n.Contains("notion") || n.Contains("obsidian") || n.Contains("acrobat") || n.Contains("pdf")) return "创作与办公";
            if (n.Contains("steam") || n.Contains("epic") || n.Contains("wegame") || n.Contains("minecraft") || n.Contains("pcl") || n.Contains("hmcl") || n.Contains("lunar") || n.Contains("原神") || n.Contains("米哈游") || n.Contains("spotify") || n.Contains("音乐") || n.Contains("potplayer") || n.Contains("vlc") || n.Contains("哔哩哔哩") || n.Contains("bili") || n.Contains("抖音") || n.Contains("game") || n.Contains("xbox")) return "游戏与娱乐";
            return "系统与工具";
        }

        private void ScanAndSyncNewAppsAsync()
        {
            if (Interlocked.CompareExchange(ref _appSyncInFlight, 1, 0) != 0) return;

            var existingSnap = new List<Tuple<string, string>>();
            foreach (var a in _cfg.Dock) existingSnap.Add(Tuple.Create(a.Name ?? "", a.Path ?? ""));
            foreach (var a in _cfg.Apps) existingSnap.Add(Tuple.Create(a.Name ?? "", a.Path ?? ""));

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string baselineFile = System.IO.Path.Combine(baseDir, "known_apps.json");

            // Use a dedicated STA background thread because COM Shell.Application NameSpace("shell:AppsFolder") requires STA!
            var worker = new Thread(() =>
            {
                try
                {
                    var js = new JavaScriptSerializer();
                    bool firstInit = !File.Exists(baselineFile);
                    var knownKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (!firstInit)
                    {
                        try
                        {
                            var loaded = js.Deserialize<List<string>>(File.ReadAllText(baselineFile, Encoding.UTF8));
                            if (loaded != null) foreach (var k in loaded) if (!string.IsNullOrEmpty(k)) knownKeys.Add(k);
                        }
                        catch { firstInit = true; }
                    }

                    // Build sets of already-configured names, paths, and resolved exe stems
                    var cfgNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var cfgPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var cfgExeStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ex in existingSnap)
                    {
                        if (!string.IsNullOrWhiteSpace(ex.Item1)) cfgNames.Add(ex.Item1.Trim().ToLowerInvariant());
                        if (!string.IsNullOrWhiteSpace(ex.Item2))
                        {
                            cfgPaths.Add(ex.Item2.Trim().ToLowerInvariant());
                            if (ex.Item2.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                            {
                                string tp = ResolveShortcutTarget(ex.Item2);
                                if (!string.IsNullOrEmpty(tp) && tp.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                {
                                    string st = (System.IO.Path.GetFileNameWithoutExtension(tp) ?? "").ToLowerInvariant();
                                    if (st != "chrome" && st != "msedge" && st != "chrome_proxy" && st != "msedge_proxy" && st != "explorer")
                                        cfgExeStems.Add(st);
                                }
                            }
                            else if (ex.Item2.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                cfgExeStems.Add((System.IO.Path.GetFileNameWithoutExtension(ex.Item2) ?? "").ToLowerInvariant());
                            }
                        }
                    }

                    // Collect live installed entries from Desktop + Start Menu .lnk AND shell:AppsFolder
                    var discovered = new List<Tuple<string, string, string, bool>>(); // key, name, launchPath, isThirdPartyStore
                    var liveAumids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    // A. Desktop (top-level) + Start Menu .lnk
                    var lnkDirs = new[]
                    {
                        Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), SearchOption.TopDirectoryOnly),
                        Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), SearchOption.TopDirectoryOnly),
                        Tuple.Create(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"), SearchOption.AllDirectories),
                        Tuple.Create(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs"), SearchOption.AllDirectories)
                    };
                    foreach (var ld in lnkDirs)
                    {
                        if (string.IsNullOrEmpty(ld.Item1) || !Directory.Exists(ld.Item1)) continue;
                        try
                        {
                            foreach (var lnk in Directory.EnumerateFiles(ld.Item1, "*.lnk", ld.Item2))
                            {
                                if (lnk.IndexOf(@"\Startup\", StringComparison.OrdinalIgnoreCase) >= 0 || lnk.IndexOf(@"\启动\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                string nm = (System.IO.Path.GetFileNameWithoutExtension(lnk) ?? "").Trim();
                                if (IsJunkAutoAppName(nm)) continue;
                                discovered.Add(Tuple.Create("lnk:" + lnk.ToLowerInvariant(), nm, lnk, false));
                            }
                        }
                        catch { }
                    }

                    // B. Windows shell:AppsFolder (discovers ALL Microsoft Store / MSIX / zero-shortcut apps like desktop Muse!)
                    // Track PackageFamilyNames that already have a primary "!App" (or configured name) so secondary
                    // internal helper entrypoints like OpenAI.Codex_...!Skydive never appear as duplicate ChatGPT icons!
                    var appsFolderRaw = new List<Tuple<string, string, bool>>(); // name, pt, isThirdPartyStore
                    var pfnsWithPrimaryOrCfg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        var shType = Type.GetTypeFromProgID("Shell.Application");
                        if (shType != null)
                        {
                            object sh = Activator.CreateInstance(shType);
                            object ns = shType.InvokeMember("NameSpace", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { "shell:AppsFolder" });
                            if (ns != null)
                            {
                                var items = ns.GetType().InvokeMember("Items", System.Reflection.BindingFlags.InvokeMethod, null, ns, null) as System.Collections.IEnumerable;
                                if (items != null)
                                {
                                    foreach (var it in items)
                                    {
                                        try
                                        {
                                            string nm = (it.GetType().InvokeMember("Name", System.Reflection.BindingFlags.GetProperty, null, it, null) as string ?? "").Trim();
                                            string pt = (it.GetType().InvokeMember("Path", System.Reflection.BindingFlags.GetProperty, null, it, null) as string ?? "").Trim();
                                            if (string.IsNullOrEmpty(nm) || string.IsNullOrEmpty(pt)) continue;
                                            string fullShell = @"shell:AppsFolder\" + pt;
                                            liveAumids.Add(fullShell);
                                            if (IsJunkAutoAppName(nm)) continue;

                                            bool isStoreMsix = pt.Contains("!");
                                            bool isMsBuiltIn = pt.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
                                                               pt.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase) ||
                                                               pt.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase) ||
                                                               pt.StartsWith("MicrosoftCorporation", StringComparison.OrdinalIgnoreCase) ||
                                                               pt.StartsWith("AppUp.", StringComparison.OrdinalIgnoreCase) ||
                                                               pt.StartsWith("NVIDIACorp.", StringComparison.OrdinalIgnoreCase) ||
                                                               pt.StartsWith("RealtekSemiconductorCorp.", StringComparison.OrdinalIgnoreCase) ||
                                                               pt.StartsWith("28017CharlesMilette.TranslucentTB", StringComparison.OrdinalIgnoreCase) ||
                                                               pt.StartsWith("38002AlexanderFrangos.TwinkleTray", StringComparison.OrdinalIgnoreCase) ||
                                                               pt.StartsWith("InputApp", StringComparison.OrdinalIgnoreCase);

                                            if (isStoreMsix)
                                            {
                                                int bang = pt.IndexOf('!');
                                                string pfn = bang > 0 ? pt.Substring(0, bang) : "";
                                                string appId = bang > 0 ? pt.Substring(bang + 1) : "";
                                                if (!string.IsNullOrEmpty(pfn) &&
                                                    (appId.Equals("App", StringComparison.OrdinalIgnoreCase) ||
                                                     cfgNames.Contains(nm.ToLowerInvariant()) ||
                                                     cfgPaths.Contains(fullShell.ToLowerInvariant())))
                                                {
                                                    pfnsWithPrimaryOrCfg.Add(pfn);
                                                }
                                            }
                                            appsFolderRaw.Add(Tuple.Create(nm, pt, isStoreMsix && !isMsBuiltIn));
                                        }
                                        catch { }
                                    }
                                }
                            }
                        }
                    }
                    catch { }

                    foreach (var af in appsFolderRaw)
                    {
                        string nm = af.Item1;
                        string pt = af.Item2;
                        bool isThirdParty = af.Item3;
                        bool isStoreMsix = pt.Contains("!");
                        if (isStoreMsix)
                        {
                            int bang = pt.IndexOf('!');
                            string pfn = bang > 0 ? pt.Substring(0, bang) : "";
                            string appId = bang > 0 ? pt.Substring(bang + 1) : "";
                            // Skip secondary sub-entrypoints (e.g. OpenAI.Codex_...!Skydive) when the package already has a primary !App or configured entry
                            if (!string.IsNullOrEmpty(pfn) && pfnsWithPrimaryOrCfg.Contains(pfn) &&
                                !appId.Equals("App", StringComparison.OrdinalIgnoreCase))
                                continue;
                        }
                        string fullShell = @"shell:AppsFolder\" + pt;
                        string launchPath = (pt.Contains(@":\") && File.Exists(pt)) ? pt : fullShell;
                        discovered.Add(Tuple.Create("af:" + pt.ToLowerInvariant(), nm, launchPath, isThirdParty));
                    }

                    var toAdd = new List<AppEntry>();
                    bool baselineChanged = firstInit;
                    var addedNamesThisPass = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var d in discovered)
                    {
                        string key = d.Item1;
                        string nm = d.Item2;
                        string path = d.Item3;
                        bool isThirdPartyStore = d.Item4;

                        bool wasKnown = knownKeys.Contains(key);
                        if (!wasKnown)
                        {
                            knownKeys.Add(key);
                            baselineChanged = true;
                        }

                        // Skip already-present apps (by path, name, or target EXE stem)
                        if (cfgPaths.Contains(path.ToLowerInvariant()) || cfgNames.Contains(nm.ToLowerInvariant()) || addedNamesThisPass.Contains(nm))
                            continue;

                        string resolvedStem = "";
                        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                        {
                            string tp = ResolveShortcutTarget(path);
                            if (!string.IsNullOrEmpty(tp) && tp.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                resolvedStem = (System.IO.Path.GetFileNameWithoutExtension(tp) ?? "").ToLowerInvariant();
                        }
                        else if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            resolvedStem = (System.IO.Path.GetFileNameWithoutExtension(path) ?? "").ToLowerInvariant();
                        }
                        if (!string.IsNullOrEmpty(resolvedStem) &&
                            resolvedStem != "chrome" && resolvedStem != "msedge" && resolvedStem != "chrome_proxy" && resolvedStem != "msedge_proxy" &&
                            cfgExeStems.Contains(resolvedStem))
                            continue;

                        // On initial baseline build: ONLY auto-import genuine 3rd-party Store/MSIX apps (like newly installed Facebook.Muse!)
                        // AND any .lnk created in the last 24 hours — avoids spamming Launchpad with old system shortcuts!
                        // On subsequent live runs: ANY newly appearing app not in known_apps.json is auto-added immediately!
                        bool shouldAutoAdd = false;
                        if (firstInit)
                        {
                            if (isThirdPartyStore) shouldAutoAdd = true;
                            else if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                            {
                                try
                                {
                                    if ((DateTime.Now - File.GetCreationTime(path)).TotalHours <= 24.0)
                                        shouldAutoAdd = true;
                                }
                                catch { }
                            }
                        }
                        else if (!wasKnown)
                        {
                            // Live real-time install detected! Skip Microsoft built-in background component churn
                            if (key.StartsWith("af:") && !isThirdPartyStore && path.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
                                shouldAutoAdd = false;
                            else
                                shouldAutoAdd = true;
                        }

                        if (shouldAutoAdd)
                        {
                            var entry = new AppEntry
                            {
                                Name = nm,
                                Path = path,
                                Category = AutoGuessCategory(nm),
                                Icon = null
                            };
                            // Pre-warm crisp 256x256 icon on background thread!
                            Native.LoadIconForApp(entry, 256);
                            toAdd.Add(entry);
                            addedNamesThisPass.Add(nm);
                        }
                    }

                    // Persist updated baseline
                    if (baselineChanged)
                    {
                        try { File.WriteAllText(baselineFile, js.Serialize(knownKeys.ToList()), new UTF8Encoding(false)); } catch { }
                    }

                    // Detect any uninstalled AppsFolder / dead .lnk entries in Launchpad
                    bool canPruneAppsFolder = liveAumids.Count > 10;

                    if (toAdd.Count > 0 || canPruneAppsFolder)
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            bool mutated = false;
                            if (canPruneAppsFolder)
                            {
                                int removed = _cfg.Apps.RemoveAll(a =>
                                {
                                    if (a == null || string.IsNullOrEmpty(a.Path)) return false;
                                    if (a.Path.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
                                        return !liveAumids.Contains(a.Path);
                                    return false;
                                });
                                if (removed > 0) mutated = true;
                            }

                            foreach (var na in toAdd)
                            {
                                if (!_cfg.IsAppHidden(na) &&
                                    !_cfg.Apps.Any(x => string.Equals(x.Name, na.Name, StringComparison.OrdinalIgnoreCase) ||
                                                        string.Equals(x.Path, na.Path, StringComparison.OrdinalIgnoreCase)))
                                {
                                    _cfg.Apps.Add(na);
                                    _icons[na.Path] = Native.LoadIconForApp(na, 256);
                                    mutated = true;
                                }
                            }

                            if (mutated)
                            {
                                SaveAppsConfig();
                                SpotlightIndex.RefreshAsync();
                            }
                        }));
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _appSyncInFlight, 0); }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        private void MaybeStartBootSilentGuardian()
        {
            if (_prefs == null || !_prefs.MinimizeStartupWindows) return;

            // Only engage on an actual fresh OS boot (< 2.5 min uptime); avoid triggering after mid-session explorer.exe restarts
            bool isFreshBoot = false;
            try
            {
                if (Native.GetTickCount64() < 150000UL) isFreshBoot = true;
            }
            catch { }

            if (!isFreshBoot) return;

            _bootSilentEndUtc = DateTime.UtcNow.AddSeconds(50);
            _bootSilentTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _bootSilentTimer.Tick += (s, e) =>
            {
                if (DateTime.UtcNow > _bootSilentEndUtc || _prefs == null || !_prefs.MinimizeStartupWindows)
                {
                    _bootSilentTimer.Stop();
                    _bootSilentTimer = null;
                    return;
                }

                // Honor user intent: if user explicitly clicked an app on the Dock just now, skip for a few seconds!
                if (DateTime.UtcNow < _bootUserBypassUntilUtc) return;

                IntPtr fgHwnd = Native.GetForegroundWindow();
                bool userActiveRecently = Native.GetIdleInputMs() < 4000U;

                var sbCls = new StringBuilder(128);
                Native.EnumWindows((h, lp) =>
                {
                    if (_bootMinimizedHwnds.Contains(h)) return true;
                    if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsWindowCloaked(h)) return true;

                    // Never minimize a foreground window the user is actively interacting with or just launched
                    if (userActiveRecently && h == fgHwnd)
                    {
                        _bootMinimizedHwnds.Add(h);
                        return true;
                    }

                    uint wpid;
                    Native.GetWindowThreadProcessId(h, out wpid);
                    if (wpid == _selfPid || wpid == 0) return true;

                    sbCls.Clear();
                    Native.GetClassName(h, sbCls, sbCls.Capacity);
                    string cls = sbCls.ToString();
                    if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" ||
                        cls == "Windows.UI.Core.CoreWindow" || cls == "XamlExplorerHostIslandWindow" ||
                        cls == "NotifyIconOverflowWindow" || cls == "TopLevelWindowForOverflowXamlIsland" ||
                        cls == "Shell_InputSwitchTopLevelWindow" || cls == "EdgeUiInputTopWndClass")
                        return true;

                    long ex = Native.GetWindowLongPtr64(h, Native.GWL_EXSTYLE).ToInt64();
                    if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return true;
                    IntPtr owner = Native.GetWindow(h, Native.GW_OWNER);
                    if (owner != IntPtr.Zero && (ex & Native.WS_EX_APPWINDOW) == 0) return true;
                    if (Native.GetWindowTextLength(h) <= 0) return true;

                    Native.RECT rc;
                    if (!Native.GetWindowRect(h, out rc) || (rc.right - rc.left) < 120 || (rc.bottom - rc.top) < 80)
                        return true;

                    // Newly popped startup window -> silently minimize once to Dock!
                    _bootMinimizedHwnds.Add(h);
                    Native.ShowWindowAsync(h, Native.SW_MINIMIZE);
                    Native.PostMessage(h, 0x0112, (IntPtr)0xF020, IntPtr.Zero);
                    return true;
                }, IntPtr.Zero);
            };
            _bootSilentTimer.Start();
        }

        private void LaunchPathSafe(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    Process.Start("explorer.exe", path);
                else
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch { }
        }

        private void AnimateSlotBounce(DockSlot slot)
        {
            var kf = new DoubleAnimationUsingKeyFrames();
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(-16, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(105)), new CubicEase { EasingMode = EasingMode.EaseOut }));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(225)), new CubicEase { EasingMode = EasingMode.EaseIn }));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(-5, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(295)), new CubicEase { EasingMode = EasingMode.EaseOut }));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(365)), new CubicEase { EasingMode = EasingMode.EaseIn }));
            slot.BounceTf.BeginAnimation(TranslateTransform.YProperty, kf);
        }

        private void AnimateSlotCloseSettle(DockSlot slot)
        {
            if (slot == null || slot.BounceTf == null || slot.IsExiting) return;
            var kf = new DoubleAnimationUsingKeyFrames();
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(4.5, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(95)), new CubicEase { EasingMode = EasingMode.EaseOut }));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230)), new CubicEase { EasingMode = EasingMode.EaseOut }));
            slot.BounceTf.BeginAnimation(TranslateTransform.YProperty, kf);
        }

        // ============================================================
        // BACKGROUND WINDOW TRACKER (Zero UI-thread blocking)
        // ============================================================
        private static readonly Dictionary<string, string> _lnkTargetCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static string ResolveShortcutTarget(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
            lock (_lnkTargetCache)
            {
                string cached;
                if (_lnkTargetCache.TryGetValue(path, out cached)) return cached;
            }
            string target = "";
            object shell = null;
            object sc = null;
            try
            {
                if (File.Exists(path))
                {
                    var shellType = Type.GetTypeFromProgID("WScript.Shell");
                    if (shellType != null)
                    {
                        shell = Activator.CreateInstance(shellType);
                        sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
                        if (sc != null)
                        {
                            object tp = sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null);
                            target = (tp as string) ?? "";
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (sc != null && Marshal.IsComObject(sc)) { try { Marshal.FinalReleaseComObject(sc); } catch { } }
                if (shell != null && Marshal.IsComObject(shell)) { try { Marshal.FinalReleaseComObject(shell); } catch { } }
            }
            lock (_lnkTargetCache)
            {
                if (_lnkTargetCache.Count > 512) _lnkTargetCache.Clear();
                _lnkTargetCache[path] = target;
            }
            return target;
        }

        private static bool IsControlPanelAppEntry(AppEntry app)
        {
            return app != null && IsControlPanelIdentity(app.Name, app.Path);
        }

        private static bool IsControlPanelIdentity(string name, string path)
        {
            string p = (path ?? "").Trim().ToLowerInvariant();
            if (p == "control.exe" || p.EndsWith("\\control.exe") || p.Contains("controlpanelfolder"))
                return true;
            string n = (name ?? "").Trim();
            return n == "控制面板" || n == "控制台" || n.Equals("Control Panel", StringComparison.OrdinalIgnoreCase);
        }

        private static string[] GetProcessNamesForPinned(string name)
        {
            switch (name)
            {
                case "此电脑":
                case "文件资源管理器":
                case "File Explorer":
                    return new[] { "explorer" };
                case "Chrome": return new[] { "chrome" };
                case "Edge": return new[] { "msedge" };
                case "Firefox": return new[] { "firefox" };
                case "Brave": return new[] { "brave" };
                case "微信": return new[] { "Weixin", "WeChat" };
                case "企业微信": return new[] { "WXWork" };
                case "QQ": return new[] { "QQ" };
                case "钉钉": return new[] { "DingTalk" };
                case "飞书": return new[] { "Feishu", "Lark" };
                case "腾讯会议": return new[] { "wemeetapp" };
                case "Discord": return new[] { "Discord" };
                case "Telegram": return new[] { "Telegram" };
                case "KOOK": return new[] { "KOOK" };
                case "Antigravity": return new[] { "Antigravity" };
                case "VS Code":
                case "Visual Studio Code": return new[] { "Code" };
                case "Cursor": return new[] { "Cursor" };
                case "Visual Studio": return new[] { "devenv" };
                case "Word": return new[] { "WINWORD" };
                case "Excel": return new[] { "EXCEL" };
                case "PowerPoint": return new[] { "POWERPNT" };
                case "WPS Office":
                case "WPS": return new[] { "wps", "et", "wpp", "wpsoffice" };
                case "Photoshop": return new[] { "Photoshop" };
                case "Premiere Pro": return new[] { "Adobe Premiere Pro" };
                case "剪映专业版": return new[] { "JianyingPro" };
                case "OBS Studio": return new[] { "obs64", "obs32" };
                case "Spotify": return new[] { "Spotify" };
                case "QQ音乐": return new[] { "QQMusic" };
                case "网易云音乐": return new[] { "cloudmusic" };
                case "酷狗音乐": return new[] { "KuGou" };
                case "PotPlayer": return new[] { "PotPlayerMini64", "PotPlayerMini", "PotPlayer64" };
                case "Steam": return new[] { "steam", "steamwebhelper" };
                case "Epic Games": return new[] { "EpicGamesLauncher" };
                case "WeGame": return new[] { "tgp_daemon", "wegame" };
                case "哔哩哔哩": return new[] { "bilibili" };
                case "UU远程":
                case "网易UU远程": return new[] { "GameViewer" };
                case "PCL 启动器": return new[] { "Plain Craft Launcher 2", "Plain Craft Launcher" };
                case "Gemini": return new[] { "Gemini", "GeminiAppLauncher" };
                case "Everything": return new[] { "Everything" };
                case "FlClash": return new[] { "FlClash" };
                case "Clash Verge": return new[] { "clash-verge" };
                case "v2rayN": return new[] { "v2rayN" };
                case "百度网盘": return new[] { "BaiduNetdisk" };
                case "夸克": return new[] { "quark" };
                case "迅雷": return new[] { "Thunder" };
                case "Lunar Client": return new[] { "Lunar Client" };
                case "任务管理器": return new[] { "Taskmgr" };
                case "抖音": return new[] { "douyin" };
                case "Notion": return new[] { "Notion" };
                case "Obsidian": return new[] { "Obsidian" };
                default: return new string[0];
            }
        }

        private static string PrettyAppName(string procName, string exePath, string title)
        {
            string p = (procName ?? "").ToLowerInvariant();
            if (p == "explorer") return L10n.T("app_explorer");
            if (p == "applicationframehost") return string.IsNullOrEmpty(title) ? L10n.T("sp_tag_app") : title;
            if (p == "notepad") return L10n.T("app_notepad");
            if (p == "windowsterminal") return L10n.T("app_terminal");
            if (p == "taskmgr") return L10n.T("app_taskmgr");
            if (p == "photoshop") return "Photoshop";
            if (p == "adobe premiere pro") return "Premiere Pro";
            if (p == "jianyingpro") return L10n.CurrentCode.StartsWith("zh") ? "剪映专业版" : "CapCut";
            if (p == "obs64") return "OBS Studio";
            if (p == "potplayermini64") return "PotPlayer";
            if (p == "everything") return "Everything";
            if (p == "flclash") return "FlClash";
            if (p == "wxwork") return L10n.CurrentCode.StartsWith("zh") ? "企业微信" : "WeCom";
            if (p == "discord") return "Discord";
            if (p == "kook") return "KOOK";
            if (p == "javaw") return "Minecraft";
            if (!string.IsNullOrEmpty(exePath))
            {
                string cachedDesc;
                lock (_metaCacheLock)
                {
                    if (_exeDescCache.TryGetValue(exePath, out cachedDesc))
                        return !string.IsNullOrEmpty(cachedDesc) ? cachedDesc : (string.IsNullOrEmpty(procName) ? title : procName);
                }
                string desc = "";
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(exePath);
                    if (!string.IsNullOrWhiteSpace(vi.FileDescription) && vi.FileDescription.Length <= 24)
                        desc = vi.FileDescription.Trim();
                }
                catch { }
                lock (_metaCacheLock)
                {
                    if (_exeDescCache.Count > 256) _exeDescCache.Clear();
                    _exeDescCache[exePath] = desc;
                }
                if (!string.IsNullOrEmpty(desc)) return desc;
            }
            return string.IsNullOrEmpty(procName) ? title : procName;
        }

        private static PidMetaCacheEntry ResolvePidMetaCached(uint pid)
        {
            long now = Stopwatch.GetTimestamp();
            long ttl = Stopwatch.Frequency * 20;
            lock (_metaCacheLock)
            {
                PidMetaCacheEntry hit;
                if (_pidMetaCache.TryGetValue(pid, out hit) && (now - hit.CachedTicks) < ttl)
                    return hit;
            }

            string exePath = Native.GetProcessExePath(pid);
            string procName = !string.IsNullOrEmpty(exePath) ? System.IO.Path.GetFileNameWithoutExtension(exePath) : "";
            if (string.IsNullOrEmpty(procName))
            {
                try
                {
                    using (var p = Process.GetProcessById((int)pid))
                        procName = p.ProcessName;
                }
                catch { procName = ""; }
            }
            string pfn = Native.GetProcessPackageFamilyName(pid);

            var entry = new PidMetaCacheEntry
            {
                ExePath = exePath ?? "",
                ProcName = procName ?? "",
                Pfn = pfn ?? "",
                CachedTicks = now
            };
            lock (_metaCacheLock)
            {
                if (_pidMetaCache.Count > 256) _pidMetaCache.Clear();
                _pidMetaCache[pid] = entry;
            }
            return entry;
        }

        private void PollWindowsAsync()
        {
            // Throttle background EnumWindows 4x (~1.7s) while Dock is completely hidden during fullscreen gaming/video
            if (_isFullscreen && _smartAutoHide && Opacity < 0.02 && (++_fullscreenPollSkip % 4 != 0))
                return;
            if (Interlocked.CompareExchange(ref _pollInFlight, 1, 0) != 0) return;
            var pinnedSnapshot = _cfg.Dock.Select(a => new { a.Name, a.Path }).ToList();
            uint selfPid = _selfPid;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var windows = new List<WindowInfo>();
                    var sbTitle = new StringBuilder(256);
                    var sbClass = new StringBuilder(128);

                    Native.EnumWindows((hwnd, lParam) =>
                    {
                        if (!Native.IsAltTabWindow(hwnd)) return true;

                        uint pid;
                        Native.GetWindowThreadProcessId(hwnd, out pid);
                        if (pid == selfPid || pid == 0) return true;

                        sbClass.Clear();
                        Native.GetClassName(hwnd, sbClass, sbClass.Capacity);
                        string cls = sbClass.ToString();
                        if (_ignoredWindowClasses.Contains(cls))
                            return true;

                        var meta = ResolvePidMetaCached(pid);
                        string exePath = meta.ExePath;
                        string procName = meta.ProcName;

                        // Ignore Rainmeter / TranslucentTB / system shells / tray preload helpers
                        if (_ignoredProcessNames.Contains(procName))
                            return true;

                        if (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase) && cls != "CabinetWClass")
                            return true;

                        sbTitle.Clear();
                        Native.GetWindowText(hwnd, sbTitle, sbTitle.Capacity);
                        string title = sbTitle.ToString().Trim();
                        if (string.IsNullOrEmpty(title)) return true;

                        bool isMinimized = Native.IsIconic(hwnd);
                        // Defensive fallback for Douyin's minimized layered preload shell during close transitions
                        if (procName.Equals("douyin", StringComparison.OrdinalIgnoreCase) && isMinimized &&
                            title.Equals("douyin", StringComparison.OrdinalIgnoreCase))
                            return true;

                        string pfn = meta.Pfn;
                        // For UWP ApplicationFrameHost wrappers, resolve real child CoreWindow's PackageFamilyName!
                        if (string.IsNullOrEmpty(pfn) && procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                        {
                            string childPfn = "";
                            Native.EnumChildWindows(hwnd, (ch, clp) =>
                            {
                                uint cpid;
                                Native.GetWindowThreadProcessId(ch, out cpid);
                                if (cpid != 0 && cpid != pid)
                                {
                                    string cp = ResolvePidMetaCached(cpid).Pfn;
                                    if (!string.IsNullOrEmpty(cp)) { childPfn = cp; return false; }
                                }
                                return true;
                            }, IntPtr.Zero);
                            pfn = childPfn;
                        }

                        bool isCp = (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
                                     cls == "CabinetWClass" &&
                                     Native.IsControlPanelCabinetWindow(hwnd, title));

                        windows.Add(new WindowInfo
                        {
                            Hwnd = hwnd, Pid = pid, ProcessName = procName,
                            ExePath = exePath, PackageFamilyName = pfn, Title = title, ClassName = cls,
                            IsMinimized = isMinimized, IsControlPanel = isCp
                        });
                        return true;
                    }, IntPtr.Zero);

                    // Match windows to Pinned apps using 2 STRICT PRIORITY PASSES:
                    // Pass 1: Exact process / exe / shortcut-target match across ALL pinned apps FIRST!
                    //         (Prevents shared-folder suites like Office16\Word vs Office16\Excel from EVER colliding!)
                    // Pass 2: Safe same-folder / title fallback ONLY if Pass 1 matched NOTHING!
                    var pinMap = new Dictionary<string, List<IntPtr>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in pinnedSnapshot) pinMap[p.Name] = new List<IntPtr>();

                    var dynMap = new Dictionary<string, DynamicAppGroup>(StringComparer.OrdinalIgnoreCase);
                    string[] sharedSuiteDirs = { "microsoft office", "\\office1", "\\adobe", "\\wps", "\\windows", "\\system32", "\\common files", "\\steamapps" };

                    foreach (var w in windows)
                    {
                        string matchedPin = null;

                        // Control Panel runs inside explorer.exe (CabinetWClass) on Win10/11!
                        // NEVER let File Explorer swallow it: match pinned Control Panel if present, else spawn dedicated Control Panel Dock icon!
                        if (w.IsControlPanel)
                        {
                            foreach (var p in pinnedSnapshot)
                            {
                                if (IsControlPanelIdentity(p.Name, p.Path)) { matchedPin = p.Name; break; }
                            }
                            if (matchedPin != null)
                            {
                                pinMap[matchedPin].Add(w.Hwnd);
                            }
                            else
                            {
                                const string cpKey = "sys:controlpanel";
                                DynamicAppGroup cpGrp;
                                if (!dynMap.TryGetValue(cpKey, out cpGrp))
                                {
                                    cpGrp = new DynamicAppGroup
                                    {
                                        Key = cpKey,
                                        Name = L10n.T("app_controlpanel"),
                                        ExePath = "control.exe",
                                        IconHwnd = w.Hwnd
                                    };
                                    dynMap[cpKey] = cpGrp;
                                }
                                cpGrp.Hwnds.Add(w.Hwnd);
                            }
                            continue;
                        }

                        // PASS 1: Strict exact identity match across EVERY pinned app (PackageFamilyName + ProcessName + EXE)
                        foreach (var p in pinnedSnapshot)
                        {
                            if (IsControlPanelIdentity(p.Name, p.Path)) continue;

                            // 1a. Exact Microsoft Store / MSIX / UWP PackageFamilyName match (100% deterministic for Muse, Teams, ChatGPT, etc.!)
                            string pinPfn = Native.ExtractPackageFamilyNameFromPath(p.Path ?? "");
                            if (!string.IsNullOrEmpty(pinPfn) && !string.IsNullOrEmpty(w.PackageFamilyName) &&
                                pinPfn.Equals(w.PackageFamilyName, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedPin = p.Name;
                                break;
                            }

                            var keys = GetProcessNamesForPinned(p.Name);
                            if (keys.Any(k => k.Equals(w.ProcessName, StringComparison.OrdinalIgnoreCase)))
                            {
                                matchedPin = p.Name;
                                break;
                            }
                            string pinFile = System.IO.Path.GetFileNameWithoutExtension(p.Path ?? "");
                            if (!string.IsNullOrEmpty(pinFile) && pinFile.Equals(w.ProcessName, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedPin = p.Name;
                                break;
                            }
                            string targetExe = ResolveShortcutTarget(p.Path ?? "");
                            if (!string.IsNullOrEmpty(targetExe) && !targetExe.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                            {
                                string targetProc = System.IO.Path.GetFileNameWithoutExtension(targetExe);
                                if (!string.IsNullOrEmpty(targetProc) && targetProc.Equals(w.ProcessName, StringComparison.OrdinalIgnoreCase))
                                {
                                    matchedPin = p.Name;
                                    break;
                                }
                            }
                        }

                        // PASS 2: Safe folder / title fallback ONLY when Pass 1 matched nothing
                        if (matchedPin == null)
                        {
                            foreach (var p in pinnedSnapshot)
                            {
                                var keys = GetProcessNamesForPinned(p.Name);
                                if (keys.Length > 0) continue; // Apps with explicit process maps NEVER steal sibling EXEs!

                                string targetExe = ResolveShortcutTarget(p.Path ?? "");
                                if (!string.IsNullOrEmpty(targetExe))
                                {
                                    string targetDir = System.IO.Path.GetDirectoryName(targetExe);
                                    if (!string.IsNullOrEmpty(targetDir) && targetDir.Length > 6 && !string.IsNullOrEmpty(w.ExePath))
                                    {
                                        string tdLow = targetDir.ToLowerInvariant();
                                        bool isSharedSuite = sharedSuiteDirs.Any(sd => tdLow.Contains(sd));
                                        if (!isSharedSuite && w.ExePath.StartsWith(targetDir + @"\", StringComparison.OrdinalIgnoreCase))
                                        {
                                            matchedPin = p.Name;
                                            break;
                                        }
                                    }
                                }
                                else
                                {
                                    bool isBrowserOrDistinct =
                                        w.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
                                        w.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase) ||
                                        w.ProcessName.Equals("firefox", StringComparison.OrdinalIgnoreCase) ||
                                        w.ProcessName.Equals("WXWork", StringComparison.OrdinalIgnoreCase) ||
                                        w.ProcessName.Equals("QQMusic", StringComparison.OrdinalIgnoreCase);
                                    if (!isBrowserOrDistinct &&
                                        !string.IsNullOrEmpty(p.Name) && p.Name.Length >= 2 &&
                                        !string.Equals(p.Name, "此电脑", StringComparison.OrdinalIgnoreCase) &&
                                        !string.IsNullOrEmpty(w.Title) &&
                                        w.Title.IndexOf(p.Name, StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        matchedPin = p.Name;
                                        break;
                                    }
                                }
                            }
                        }

                        if (matchedPin != null)
                        {
                            pinMap[matchedPin].Add(w.Hwnd);
                        }
                        else
                        {
                            bool isUwpHost = w.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
                            string key = isUwpHost
                                ? ("uwp:" + w.Title)
                                : ("exe:" + (!string.IsNullOrEmpty(w.ExePath) ? w.ExePath.ToLowerInvariant() : w.ProcessName.ToLowerInvariant()));

                            DynamicAppGroup grp;
                            if (!dynMap.TryGetValue(key, out grp))
                            {
                                grp = new DynamicAppGroup
                                {
                                    Key = key,
                                    Name = PrettyAppName(w.ProcessName, w.ExePath, w.Title),
                                    ExePath = isUwpHost ? "" : w.ExePath,
                                    IconHwnd = w.Hwnd
                                };
                                dynMap[key] = grp;
                            }
                            grp.Hwnds.Add(w.Hwnd);
                        }
                    }

                    // Active foreground app info & IME for TopBar
                    IntPtr fg = Native.GetForegroundWindow();
                    string activeName = L10n.T("dock_desktop");
                    string imeLabel = "EN";
                    if (fg != IntPtr.Zero)
                    {
                        uint fgPid;
                        uint fgTid = Native.GetWindowThreadProcessId(fg, out fgPid);
                        IntPtr hkl = Native.GetKeyboardLayout(fgTid);
                        int langId = hkl.ToInt32() & 0xFFFF;
                        if (langId == 0x0804) imeLabel = "中";
                        else if (langId == 0x0404) imeLabel = "繁";
                        else if (langId == 0x0411) imeLabel = "あ";
                        else if (langId == 0x0412) imeLabel = "한";
                        else
                        {
                            try { imeLabel = System.Globalization.CultureInfo.GetCultureInfo(langId).TwoLetterISOLanguageName.ToUpperInvariant(); }
                            catch { imeLabel = "EN"; }
                        }

                        var matchWin = windows.FirstOrDefault(x => x.Hwnd == fg);
                        if (matchWin != null)
                        {
                            string pinName = pinnedSnapshot.Select(x => x.Name).FirstOrDefault(n => pinMap[n].Contains(fg));
                            activeName = pinName != null
                                ? L10n.LocalizeAppName(pinName)
                                : (matchWin.IsControlPanel ? L10n.T("app_controlpanel") : PrettyAppName(matchWin.ProcessName, matchWin.ExePath, matchWin.Title));
                        }
                    }

                    // Periodically check Recycle Bin state (~3.5s) in background with zero UI cost
                    long binCount = _recycleBinCount;
                    double elapsed = _frameClock.Elapsed.TotalSeconds;
                    bool checkedBin = false;
                    if (elapsed - _lastBinCheckSec >= 3.5)
                    {
                        _lastBinCheckSec = elapsed;
                        binCount = Native.QueryRecycleBinCount();
                        checkedBin = true;
                    }

                    // Live Unread Message Badge Extraction (Window Titles + Cached System Tray Tooltips!)
                    var liveBadges = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int wi = 0; wi < windows.Count; wi++)
                    {
                        var ww = windows[wi];
                        bool isMsg = Native.IsMessagingOrBadgeApp(ww.ProcessName) || Native.IsMessagingOrBadgeApp(ww.Title);
                        string cntStr = Native.ExtractUnreadBadgeFromText(ww.Title, isMsg);
                        if (!string.IsNullOrEmpty(cntStr))
                        {
                            string bk = Native.NormalizeBadgeAppKey(!string.IsNullOrEmpty(ww.ProcessName) ? ww.ProcessName : ww.ExePath);
                            if (!string.IsNullOrEmpty(bk)) liveBadges[bk] = cntStr;
                        }
                    }

                    // Periodic lightweight tray tooltip unread scan (~3.2s) for minimized-to-tray apps (WeChat/QQ/Douyin/WeCom/Telegram!)
                    if (elapsed - _lastTrayBadgePollSec >= 3.2)
                    {
                        _lastTrayBadgePollSec = elapsed;
                        var nextTrayBadges = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        try
                        {
                            var trayItems = NativeTrayBridge.GetCachedTraySnapshotForBadges();
                            if (trayItems != null)
                            {
                                for (int ti = 0; ti < trayItems.Count; ti++)
                                {
                                    var it = trayItems[ti];
                                    string tip = it.RawName ?? it.DisplayName ?? "";
                                    bool isMsg = Native.IsMessagingOrBadgeApp(tip) || Native.IsMessagingOrBadgeApp(it.ExePath ?? "");
                                    string cntStr = Native.ExtractUnreadBadgeFromText(tip, isMsg);
                                    if (!string.IsNullOrEmpty(cntStr))
                                    {
                                        string bk = Native.NormalizeBadgeAppKey(!string.IsNullOrEmpty(it.ExePath) ? it.ExePath : tip);
                                        if (!string.IsNullOrEmpty(bk)) nextTrayBadges[bk] = cntStr;
                                    }
                                }
                            }
                        }
                        catch { }
                        _cachedTrayBadges = nextTrayBadges;
                    }
                    foreach (var tb in _cachedTrayBadges)
                    {
                        if (!liveBadges.ContainsKey(tb.Key)) liveBadges[tb.Key] = tb.Value;
                    }

                    // Periodic dynamic .lnk/.ico icon change check (~2.8s) for apps like Douyin that swap redpoint .ico in-place!
                    List<Tuple<string, BitmapSource, bool>> refreshedDynamicIcons = null;
                    if (elapsed - _lastDynamicIconPollSec >= 2.8)
                    {
                        _lastDynamicIconPollSec = elapsed;
                        var candidates = new List<AppEntry>();
                        if (_cfg.Dock != null) candidates.AddRange(_cfg.Dock);
                        if (_cfg.Apps != null) candidates.AddRange(_cfg.Apps);
                        var seenLnk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        for (int ci = 0; ci < candidates.Count; ci++)
                        {
                            var app = candidates[ci];
                            if (app == null || string.IsNullOrEmpty(app.Path) || !app.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                            if (!seenLnk.Add(app.Path)) continue;
                            if (!Native.IsMessagingOrBadgeApp(app.Name) && !Native.IsMessagingOrBadgeApp(app.Path)) continue;
                            string directIco;
                            bool hasBaked;
                            string stamp = Native.GetShortcutFreshnessStamp(app.Path, out directIco, out hasBaked);
                            if (string.IsNullOrEmpty(stamp)) continue;
                            string prevStamp;
                            bool hadPrev;
                            lock (_shortcutIconStamps)
                            {
                                hadPrev = _shortcutIconStamps.TryGetValue(app.Path, out prevStamp);
                                _shortcutIconStamps[app.Path] = stamp;
                            }
                            if ((hadPrev && !string.Equals(prevStamp, stamp, StringComparison.Ordinal)) || (!hadPrev && hasBaked))
                            {
                                var freshBmp = Native.LoadIconForApp(app, 128, true);
                                if (freshBmp != null)
                                {
                                    if (refreshedDynamicIcons == null) refreshedDynamicIcons = new List<Tuple<string, BitmapSource, bool>>();
                                    refreshedDynamicIcons.Add(Tuple.Create(app.Path, freshBmp, hasBaked));
                                }
                            }
                        }
                    }

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (checkedBin)
                        {
                            bool prevFull = _recycleBinCount > 0;
                            bool nowFull = binCount > 0;
                            bool firstCheck = _recycleBinCount < 0;
                            _recycleBinCount = binCount;
                            if (firstCheck || prevFull != nowFull)
                                UpdateRecycleBinIconVisual(nowFull);
                        }

                        _lastOpenWindows = windows;
                        _activeFgHwnd = fg;
                        if (fg != IntPtr.Zero)
                        {
                            foreach (var sl in _slots)
                            {
                                if (sl.Hwnds != null && sl.Hwnds.Contains(fg))
                                {
                                    _lastFocusedHwndBySlot[sl.Key] = fg;
                                    break;
                                }
                            }
                        }
                        _pinnedHwnds.Clear();
                        foreach (var kv in pinMap) _pinnedHwnds[kv.Key] = kv.Value;

                        // Track pinned apps whose last window just closed -> gentle tactile close settle!
                        foreach (var slot in _slots)
                        {
                            if (slot.IsPinned && !slot.IsLaunchpad && !slot.IsStart && !slot.IsSettingsApp)
                            {
                                bool wasRunning = slot.Hwnds != null && slot.Hwnds.Count > 0;
                                List<IntPtr> nextList;
                                bool nowRunning = _pinnedHwnds.TryGetValue(slot.Name, out nextList) && nextList != null && nextList.Count > 0;
                                slot.Hwnds = nowRunning ? nextList : new List<IntPtr>();
                                if (_hasCompletedFirstPoll && wasRunning && !nowRunning)
                                    AnimateSlotCloseSettle(slot);
                            }
                        }

                        // Keep stable insertion order for dynamic apps
                        _dynamicOrder.RemoveAll(k => !dynMap.ContainsKey(k));
                        foreach (var k in dynMap.Keys)
                            if (!_dynamicOrder.Contains(k)) _dynamicOrder.Add(k);

                        _dynamicGroups = _dynamicOrder.Select(k => dynMap[k]).ToList();
                        string sig = string.Join("|", _dynamicOrder.ToArray());

                        if (sig != _lastDynamicSignature)
                        {
                            // Detect any currently-visible dynamic slots that just closed -> run silky 144Hz GPU vanish animation!
                            var newlyClosedSlots = new List<DockSlot>();
                            if (_hasCompletedFirstPoll)
                            {
                                var currentVisibleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                foreach (var sl in _slots)
                                {
                                    if (!sl.IsPinned && !sl.IsLaunchpad && !sl.IsStart && !sl.IsSettingsApp)
                                    {
                                        currentVisibleKeys.Add(sl.Key);
                                        if (!sl.IsExiting && !dynMap.ContainsKey(sl.Key))
                                            newlyClosedSlots.Add(sl);
                                    }
                                }
                                foreach (var k in _dynamicOrder)
                                    if (!currentVisibleKeys.Contains(k)) _pendingEnterKeys.Add(k);
                            }

                            _lastDynamicSignature = sig;

                            if (newlyClosedSlots.Count > 0)
                            {
                                TriggerDynamicSlotsExit(newlyClosedSlots);
                            }
                            else if (!_pendingDynamicRebuild)
                            {
                                RebuildDockVisuals();
                            }
                        }
                        else
                        {
                            // Update live Hwnds and indicator pills without rebuilding UI!
                            foreach (var slot in _slots)
                            {
                                if (slot.IsExiting) continue;
                                if (!slot.IsPinned && !slot.IsLaunchpad && !slot.IsStart && !slot.IsSettingsApp)
                                {
                                    DynamicAppGroup g;
                                    slot.Hwnds = dynMap.TryGetValue(slot.Key, out g) ? g.Hwnds : new List<IntPtr>();
                                }
                            }
                            UpdateSlotIndicators();
                        }
                        _hasCompletedFirstPoll = true;

                        if (refreshedDynamicIcons != null && refreshedDynamicIcons.Count > 0)
                            ApplyRefreshedDynamicIcons(refreshedDynamicIcons);
                        ApplyLiveUnreadBadges(liveBadges);

                        if (_topBar != null)
                            _topBar.SetActiveAppName(activeName, imeLabel);
                    }));
                }
                catch { }
                finally { Interlocked.Exchange(ref _pollInFlight, 0); }
            });
        }

        private void UpdateRecycleBinIconVisual(bool isFull)
        {
            var bmp = Native.GetRecycleBinIcon(isFull);
            if (bmp == null) return;
            _icons["shell:RecycleBinFolder"] = bmp;
            foreach (var slot in _slots)
            {
                if (Native.IsRecycleBinPath(slot.LaunchPath))
                {
                    var img = slot.IconImage ?? (slot.IconElement as Image);
                    if (img != null) img.Source = bmp;
                }
            }
        }

        private void UpdateSlotIndicators()
        {
            string th = (_prefs != null && !string.IsNullOrEmpty(_prefs.Theme)) ? _prefs.Theme : "light";
            bool isDark = (th == "dark");
            Brush activeBrush = FrozenBrushCache.Get(ThemePalette.GetAccentColor(th));
            Brush runningBrush = isDark ? _dotRunDark : _dotRunLight;

            foreach (var slot in _slots)
            {
                if (slot.IsLaunchpad || slot.IsStart) continue;
                bool running;
                bool active;
                if (slot.IsSettingsApp)
                {
                    running = (_settingsWin != null);
                    IntPtr sh = running ? new WindowInteropHelper(_settingsWin).Handle : IntPtr.Zero;
                    active = running && _settingsWin.IsVisible && _settingsWin.WindowState != WindowState.Minimized &&
                             ((sh != IntPtr.Zero && _activeFgHwnd == sh) || _settingsWin.IsActive);
                }
                else
                {
                    running = slot.Hwnds.Count > 0;
                    active = running && slot.Hwnds.Contains(_activeFgHwnd);
                }

                double targetOp = running ? 1.0 : 0.0;
                double targetW = active ? 13.0 : 4.5;
                slot.IndicatorDot.Background = active ? activeBrush : runningBrush;

                if (Math.Abs(slot.IndicatorDot.Opacity - targetOp) > 0.05)
                    slot.IndicatorDot.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOp, TimeSpan.FromMilliseconds(160)));
                if (Math.Abs(slot.IndicatorDot.Width - targetW) > 0.2)
                    slot.IndicatorDot.BeginAnimation(WidthProperty, new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
        }

        // ============================================================
        // SCREEN LAYOUT, VSYNC 144Hz ENGINE & SMART AUTO-HIDE
        // ============================================================
        private void ApplyScreenLayout()
        {
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            Width = sw;
            Height = WindowHeight;
            Left = 0;
            Top = sh - WindowHeight;
            _dockStage.Width = sw;
        }

        private void RefreshDisplayMetrics()
        {
            var source = PresentationSource.FromVisual(this);
            if (source != null && source.CompositionTarget != null)
            {
                _scaleX = source.CompositionTarget.TransformFromDevice.M11;
                _scaleY = source.CompositionTarget.TransformFromDevice.M22;
            }
            _primaryMonitor = Native.MonitorFromPoint(new Native.POINT { X = 0, Y = 0 }, Native.MONITOR_DEFAULTTOPRIMARY);
            _trayHwnd = IntPtr.Zero;
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshDisplayMetrics();
                ApplyScreenLayout();
                if (_topBar != null) _topBar.RefreshForDisplayChange();
                if (_widgetsWin != null) _widgetsWin.ClampToScreen();
                if (_shelfWin != null) _shelfWin.ClampToScreen();
                UpdateLayout();
                CacheRestCenters();
                WakeVSync();
            }));
        }

        private void CacheRestCenters()
        {
            double maxW = Math.Max(400, SystemParameters.PrimaryScreenWidth - 16.0);
            _restPillWidth = Math.Min(maxW, Math.Max(100, _dockPanel.ActualWidth + 32));
            _shelfLayer.Width = _restPillWidth;
            for (int i = 0; i < _slots.Count; i++)
            {
                Point p = _slots[i].IconElement.TranslatePoint(new Point(_effectiveIconSize * 0.5, _effectiveIconSize * 0.5), _dockStage);
                _slots[i].RestCenterX = p.X;
            }
            SyncDockGlassBackdrop();
        }

        private void WakeVSync()
        {
            _settledSinceSec = _frameClock.Elapsed.TotalSeconds;
            if (!_vsyncActive)
            {
                _vsyncActive = true;
                _lastFrameSec = _frameClock.Elapsed.TotalSeconds;
                CompositionTarget.Rendering += OnVSyncFrame;
            }
        }

        private void StopVSync()
        {
            if (_vsyncActive)
            {
                _vsyncActive = false;
                CompositionTarget.Rendering -= OnVSyncFrame;
            }
        }

        private void EnsureDockTopmost()
        {
            if (_selfHwnd == IntPtr.Zero) return;
            try
            {
                // HWND_TOPMOST = -1, SWP_NOMOVE (0x0002) | SWP_NOSIZE (0x0001) | SWP_NOACTIVATE (0x0010)
                Native.SetWindowPos(_selfHwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            }
            catch { }
        }

        private void OnIdleWatchTick(object sender, EventArgs e)
        {
            if (_vsyncActive) return;

            bool prevFull = _isFullscreen;
            bool prevMax = _isMaximized;
            UpdateForegroundState();
            if (prevFull != _isFullscreen || prevMax != _isMaximized)
            {
                if (!_isFullscreen) EnsureDockTopmost();
                WakeVSync();
                return;
            }

            double screenH = SystemParameters.PrimaryScreenHeight;
            double screenW = SystemParameters.PrimaryScreenWidth;
            Native.POINT cur;
            if (Native.GetCursorPos(out cur))
            {
                double curX = cur.X * _scaleX;
                double curY = cur.Y * _scaleY;
                bool onPrimary = (curX >= -2.0 && curX <= screenW + 2.0);
                if (onPrimary && (curY >= screenH - 5.0 || (_revealPeek && curY < screenH - 140.0)))
                {
                    WakeVSync();
                    return;
                }
            }

            double desiredShift, hardMax;
            bool wantHidden;
            ComputeDockTarget(out desiredShift, out hardMax, out wantHidden);
            if (Math.Abs(desiredShift - _currentShiftY) > 0.3 || Math.Abs((wantHidden ? 0.0 : 1.0) - Opacity) > 0.02)
            {
                if (!wantHidden) EnsureDockTopmost();
                WakeVSync();
            }
        }

        private void ClearFullscreenAndMaximizedState()
        {
            _isFullscreen = false;
            _isMaximized = false;
            if (_topBar != null) _topBar.SetFullscreenHidden(false);
            if (_visualizerWin != null) _visualizerWin.SetSceneHidden(false);
        }

        private void UpdateForegroundState()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == _selfHwnd)
            {
                if (_isFullscreen) ClearFullscreenAndMaximizedState();
                return;
            }

            // If foreground is empty, hidden, minimized, or cloaked (e.g. WeChat silencing/hiding to tray!),
            // IMMEDIATELY release fullscreen/maximized hide so the Dock never vanishes!
            if (fg == IntPtr.Zero || !Native.IsWindowVisible(fg) || Native.IsIconic(fg) || Native.IsWindowCloaked(fg))
            {
                ClearFullscreenAndMaximizedState();
                return;
            }

            uint pid;
            Native.GetWindowThreadProcessId(fg, out pid);
            if (pid == _selfPid)
            {
                // Returning from WeChat/system screenshot to SettingsWindow / Widgets / Shelf (our own PID)
                // must IMMEDIATELY clear stale fullscreen/maximized hide so the Dock never stays vanished!
                if (_isFullscreen || (_settingsWin != null && _settingsWin.IsVisible) ||
                    (_shelfWin != null && _shelfWin.IsActive) || (_widgetsWin != null && _widgetsWin.IsAnyWidgetActive))
                {
                    ClearFullscreenAndMaximizedState();
                }
                return;
            }
            _lastExternalFgHwnd = fg;

            // Reject invisible layered (alpha==0), click-through (WS_EX_TRANSPARENT), and floating tool overlays
            // (e.g. WeChat/QQ/Snipaste ghost screenshot overlays left alive after capture finishes!)
            long fgEx = Native.GetWindowLongPtr64(fg, Native.GWL_EXSTYLE).ToInt64();
            bool isZeroAlpha = false;
            if ((fgEx & Native.WS_EX_LAYERED) != 0)
            {
                uint crKey, lwaFlags;
                byte alpha;
                if (Native.GetLayeredWindowAttributes(fg, out crKey, out alpha, out lwaFlags) &&
                    (lwaFlags & Native.LWA_ALPHA) != 0 && alpha == 0)
                {
                    isZeroAlpha = true;
                }
            }
            if (Native.IsFullscreenOverlayExStyle(fgEx, isZeroAlpha))
            {
                ClearFullscreenAndMaximizedState();
                return;
            }

            if (_primaryMonitor != IntPtr.Zero && Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTOPRIMARY) != _primaryMonitor)
            {
                _isFullscreen = false;
                _isMaximized = false;
                if (_topBar != null) _topBar.SetFullscreenHidden(false);
                return;
            }

            _classBuf.Clear();
            Native.GetClassName(fg, _classBuf, _classBuf.Capacity);
            string cls = _classBuf.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                cls == "Shell_SecondaryTrayWnd" || cls == "Windows.UI.Core.CoreWindow" ||
                cls == "XamlExplorerHostIslandWindow" || cls == "TopLevelWindowForOverflowXamlIsland" ||
                cls.IndexOf("Snapshot", StringComparison.OrdinalIgnoreCase) >= 0 ||
                cls.IndexOf("ScreenCapture", StringComparison.OrdinalIgnoreCase) >= 0 ||
                cls.IndexOf("ScreenClip", StringComparison.OrdinalIgnoreCase) >= 0 ||
                cls.IndexOf("WeChatScreenshot", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ClearFullscreenAndMaximizedState();
                return;
            }

            Native.RECT rc;
            if (!Native.GetWindowRect(fg, out rc) || (rc.right - rc.left) <= 10 || (rc.bottom - rc.top) <= 10)
            {
                ClearFullscreenAndMaximizedState();
                return;
            }

            int physW = (int)Math.Round(SystemParameters.PrimaryScreenWidth / _scaleX);
            int physH = (int)Math.Round(SystemParameters.PrimaryScreenHeight / _scaleY);

            bool isZoomed = Native.IsZoomed(fg);
            bool coversScreen = (rc.left <= 2 && rc.top <= 2 && rc.right >= physW - 2 && rc.bottom >= physH - 2);

            // Chat & screenshot tools (WeChat/Weixin, QQ, SnippingTool, Snipaste...) must NEVER lock un-peekable fullscreen!
            string fgProcName = ResolvePidMetaCached(pid).ProcName;
            bool neverLockFullscreen = Native.IsNeverExclusiveFullscreenProcess(fgProcName);

            // Any zoomed (maximized) window OR chat/screenshot overlay covering screen is treated as peekable Maximized, NEVER un-peekable fullscreen!
            bool max = isZoomed || (coversScreen && neverLockFullscreen);
            bool full = !isZoomed && coversScreen && !neverLockFullscreen;

            _isFullscreen = full;
            _isMaximized = max;
            if (_topBar != null) _topBar.SetFullscreenHidden(full);
            if (_visualizerWin != null) _visualizerWin.SetSceneHidden(_smartAutoHide && (full || max));
        }

        private void ComputeDockTarget(out double targetShiftY, out double hardMaxShiftY, out bool wantHidden)
        {
            double screenH = SystemParameters.PrimaryScreenHeight;
            double screenW = SystemParameters.PrimaryScreenWidth;
            targetShiftY = 0;
            hardMaxShiftY = 140.0;
            wantHidden = false;

            Native.POINT cur;
            bool hasCursor = Native.GetCursorPos(out cur);
            double curX = hasCursor ? cur.X * _scaleX : 0;
            double curY = hasCursor ? cur.Y * _scaleY : 0;
            bool onPrimaryX = hasCursor && curX >= -2.0 && curX <= screenW + 2.0;

            if (_smartAutoHide && !_menuOpen && (_launchpad == null || !_launchpad.IsVisible) && (_startHubWin == null || !_startHubWin.IsVisible) && (_controlCenterWin == null || !_controlCenterWin.IsVisible) && (_calendarWin == null || !_calendarWin.IsVisible) && (_trayPanelWin == null || !_trayPanelWin.IsVisible) && !DisplayBrightnessWindow.IsAnyOpen && (_taskOverviewWin == null || !_taskOverviewWin.IsVisible) && (_imePickerWin == null || !_imePickerWin.IsVisible || _imePickerWin.IsOsdMode) && (_switcherWin == null || !_switcherWin.IsVisible))
            {
                if (_isFullscreen)
                {
                    // Emergency bottom-edge dwell rescue (420ms at bottom 2px with no mouse button held) so user can NEVER be locked out of Dock!
                    bool atVeryBottom = onPrimaryX && curY >= screenH - 2.5;
                    bool anyMouseBtn = (((ushort)Native.GetAsyncKeyState(0x01) | (ushort)Native.GetAsyncKeyState(0x02)) & 0x8000) != 0;
                    if (atVeryBottom && !anyMouseBtn)
                    {
                        double nowSec = _frameClock.Elapsed.TotalSeconds;
                        if (_bottomEdgeDwellStartSec < 0) _bottomEdgeDwellStartSec = nowSec;
                        else if (nowSec - _bottomEdgeDwellStartSec >= 0.42) _revealPeek = true;
                    }
                    else if (!_hoverActive && curY < screenH - 140.0)
                    {
                        _bottomEdgeDwellStartSec = -1.0;
                        _revealPeek = false;
                    }
                    else if (!atVeryBottom)
                    {
                        _bottomEdgeDwellStartSec = -1.0;
                    }
                    if (!_revealPeek) wantHidden = true;
                }
                else if (_isMaximized)
                {
                    _bottomEdgeDwellStartSec = -1.0;
                    if (onPrimaryX && curY >= screenH - 4.0) _revealPeek = true;
                    else if (!_hoverActive && curY < screenH - 140.0) _revealPeek = false;
                    if (!_revealPeek) wantHidden = true;
                }
                else
                {
                    _bottomEdgeDwellStartSec = -1.0;
                    _revealPeek = false;
                }
            }
            else
            {
                _bottomEdgeDwellStartSec = -1.0;
                _revealPeek = false;
            }

            if (wantHidden)
            {
                targetShiftY = 116.0;
                _hoverActive = false;
                return;
            }

            hardMaxShiftY = 0;
            if (_taskbarMode == "autohide" || _taskbarMode == "normal")
            {
                if (_trayHwnd == IntPtr.Zero || !Native.IsWindowVisible(_trayHwnd))
                    _trayHwnd = Native.FindWindow("Shell_TrayWnd", null);

                double trayTop = screenH;
                bool isBottomTaskbar = false;
                if (_trayHwnd != IntPtr.Zero && Native.IsWindowVisible(_trayHwnd))
                {
                    Native.RECT rc;
                    if (Native.GetWindowRect(_trayHwnd, out rc))
                    {
                        double tTop = rc.top * _scaleY;
                        double tHeight = (rc.bottom - rc.top) * _scaleY;
                        double tWidth = (rc.right - rc.left) * _scaleX;
                        if (tWidth > screenW * 0.5 && tHeight > 0 && tHeight < screenH * 0.35 && tTop > screenH * 0.5)
                        {
                            isBottomTaskbar = true;
                            trayTop = tTop;
                        }
                    }
                }

                if (isBottomTaskbar && trayTop < screenH - 1.5)
                {
                    double requiredUp = (screenH - trayTop) - (BaseBottomMargin - 10.0);
                    if (requiredUp < 0) requiredUp = 0;
                    targetShiftY = -requiredUp;
                    hardMaxShiftY = -requiredUp;
                }
                else if (_taskbarMode == "autohide" && hasCursor && curY >= screenH - 4.0)
                {
                    targetShiftY = -44.0;
                }
            }
        }

        private void OnVSyncFrame(object sender, EventArgs e)
        {
            double now = _frameClock.Elapsed.TotalSeconds;
            double dt = now - _lastFrameSec;
            _lastFrameSec = now;
            if (dt <= 0 || dt > 0.08) dt = 0.016;

            UpdateForegroundState();

            double targetShiftY, hardMaxShiftY;
            bool wantHidden;
            ComputeDockTarget(out targetShiftY, out hardMaxShiftY, out wantHidden);

            bool anyActive = _hoverActive;

            double slideRate = wantHidden ? 18.0 : ((targetShiftY < _currentShiftY) ? 26.0 : 18.0);
            double slideAlpha = 1.0 - Math.Exp(-slideRate * dt);
            _currentShiftY += (targetShiftY - _currentShiftY) * slideAlpha;

            if (!wantHidden && hardMaxShiftY < 0 && _currentShiftY > hardMaxShiftY)
                _currentShiftY = hardMaxShiftY;

            if (Math.Abs(targetShiftY - _currentShiftY) > 0.08) { _stageTf.Y = _currentShiftY; anyActive = true; }
            else if (Math.Abs(_stageTf.Y - targetShiftY) > 0.01) { _currentShiftY = targetShiftY; _stageTf.Y = targetShiftY; }

            double targetOpacity = wantHidden ? 0.0 : 1.0;
            double opAlpha = 1.0 - Math.Exp(-(wantHidden ? 18.0 : 22.0) * dt);
            if (Math.Abs(Opacity - targetOpacity) > 0.008) { Opacity += (targetOpacity - Opacity) * opAlpha; anyActive = true; }
            else if (Opacity != targetOpacity) Opacity = targetOpacity;

            bool shouldBeClickThrough = wantHidden && Opacity < 0.05;
            if (shouldBeClickThrough != _isClickThrough)
            {
                _isClickThrough = shouldBeClickThrough;
                Native.ApplyDockWindowStyles(_selfHwnd, _isClickThrough);
                IsHitTestVisible = !_isClickThrough;
                if (!_isClickThrough) EnsureDockTopmost();
            }

            // Pure-GPU hover magnification + 144Hz/240Hz icon vanish & spring-enter animations
            int count = _slots.Count;
            if (_hoverActive)
            {
                const double radius = 120.0;
                for (int i = 0; i < count; i++)
                {
                    if (_slots[i].IsExiting) { _slots[i].TargetScale = 1.0; continue; }
                    double dist = Math.Abs(_mouseX - _slots[i].RestCenterX);
                    double factor = Math.Max(0.0, 1.0 - dist / radius);
                    double eased = 0.5 - 0.5 * Math.Cos(factor * Math.PI);
                    _slots[i].TargetScale = 1.0 + (MaxScale - 1.0) * eased;
                }
            }
            else
            {
                for (int i = 0; i < count; i++) _slots[i].TargetScale = 1.0;
            }

            double springRate = _hoverActive ? 26.0 : 20.0;
            double sizeAlpha = 1.0 - Math.Exp(-springRate * dt);
            bool anyMoving = false;
            bool anyStillExiting = false;
            int lastExitingIdx = -1;
            int firstDynIdx = -1;

            for (int i = 0; i < count; i++)
            {
                var sl = _slots[i];
                if (!sl.IsPinned && !sl.IsLaunchpad && !sl.IsStart && firstDynIdx < 0) firstDynIdx = i;

                if (sl.IsExiting)
                {
                    sl.ExitProgress = Math.Min(1.0, sl.ExitProgress + dt / 0.28);
                    lastExitingIdx = i;
                    anyMoving = true;
                    if (sl.ExitProgress < 1.0) anyStillExiting = true;
                }
                else if (sl.IsEntering)
                {
                    sl.EnterProgress = Math.Min(1.0, sl.EnterProgress + dt / 0.26);
                    anyMoving = true;
                    if (sl.EnterProgress >= 1.0)
                    {
                        sl.IsEntering = false;
                        if (sl.Container != null) sl.Container.Opacity = 1.0;
                    }
                    double diff = sl.TargetScale - sl.CurScale;
                    if (Math.Abs(diff) > 0.001) sl.CurScale += diff * sizeAlpha;
                }
                else
                {
                    double diff = sl.TargetScale - sl.CurScale;
                    if (Math.Abs(diff) > 0.001) { sl.CurScale += diff * sizeAlpha; anyMoving = true; }
                    else if (_hasAnimatedSizes) sl.CurScale = sl.TargetScale;
                }
            }

            if (anyMoving || _hasAnimatedSizes || _pendingDynamicRebuild)
            {
                double totalExtra = 0;
                double effBase = _effectiveIconSize > 10 ? _effectiveIconSize : BaseSize;
                if (_slotExtrasBuf.Length < count) _slotExtrasBuf = new double[count + 16];
                double[] slotExtras = _slotExtrasBuf;

                for (int i = 0; i < count; i++)
                {
                    var sl = _slots[i];
                    if (sl.IsExiting)
                    {
                        double pCol = Math.Max(0.0, Math.Min(1.0, (sl.ExitProgress - 0.16) / 0.84));
                        double easeCol = 1.0 - Math.Pow(1.0 - pCol, 3.0);
                        double collapseW = sl.RestSlotWidth > 1 ? sl.RestSlotWidth : (effBase + 10.0);
                        if (_fadeZone2Divider && i == lastExitingIdx) collapseW += 19.0;
                        slotExtras[i] = -collapseW * easeCol;
                    }
                    else
                    {
                        slotExtras[i] = (sl.CurScale - 1.0) * (effBase + 6.0);
                    }
                    totalExtra += slotExtras[i];
                }

                double maxExtra = Math.Max(0.0, (SystemParameters.PrimaryScreenWidth - 16.0) - _restPillWidth);
                double scaleExtra = (totalExtra > maxExtra && totalExtra > 1.0) ? (maxExtra / totalExtra) : 1.0;
                if (scaleExtra < 1.0)
                {
                    totalExtra = 0;
                    for (int i = 0; i < count; i++)
                    {
                        if (!_slots[i].IsExiting) slotExtras[i] *= scaleExtra;
                        totalExtra += slotExtras[i];
                    }
                }

                double running = 0;
                for (int i = 0; i < count; i++)
                {
                    var sl = _slots[i];
                    double extra = slotExtras[i];
                    double shiftX = (running + extra * 0.5) - totalExtra * 0.5;
                    running += extra;

                    if (sl.IsExiting)
                    {
                        double pVis = Math.Min(1.0, sl.ExitProgress / 0.66);
                        double easeVis = pVis * pVis * (3.0 - 2.0 * pVis);
                        double visScale = sl.ExitStartScale * (1.0 - 0.90 * easeVis);
                        sl.ScaleTf.ScaleX = visScale;
                        sl.ScaleTf.ScaleY = visScale;
                        sl.ShiftTf.X = shiftX;
                        // Subtle 3.5px puff-up lift then graceful 11px dissolve sink into the glass shelf
                        sl.ShiftTf.Y = 11.0 * easeVis - 3.5 * Math.Sin(pVis * Math.PI);
                        sl.DotShiftTf.X = shiftX;
                        if (sl.Container != null) sl.Container.Opacity = Math.Max(0.0, 1.0 - easeVis);
                    }
                    else if (sl.IsEntering)
                    {
                        double t = sl.EnterProgress;
                        // Crisp EaseOutBack spring curve (0.25 -> 1.05 -> 1.0)
                        double inv = 1.0 - t;
                        double overshoot = 1.0 + 2.2 * Math.Pow(t - 1.0, 3.0) + 1.2 * Math.Pow(t - 1.0, 2.0);
                        double enterScale = (0.25 + 0.75 * overshoot) * sl.CurScale;
                        double easeOp = 1.0 - inv * inv;
                        sl.ScaleTf.ScaleX = enterScale;
                        sl.ScaleTf.ScaleY = enterScale;
                        sl.ShiftTf.X = shiftX;
                        sl.ShiftTf.Y = 12.0 * inv * inv - (sl.CurScale - 1.0) * 14.0;
                        sl.DotShiftTf.X = shiftX;
                        if (sl.Container != null) sl.Container.Opacity = Math.Min(1.0, easeOp);
                    }
                    else
                    {
                        double s = sl.CurScale;
                        double sy = -(s - 1.0) * 14.0;
                        if (Math.Abs(sl.ScaleTf.ScaleX - s) > 0.0004)
                        {
                            sl.ScaleTf.ScaleX = s;
                            sl.ScaleTf.ScaleY = s;
                        }
                        if (Math.Abs(sl.ShiftTf.X - shiftX) > 0.015) sl.ShiftTf.X = shiftX;
                        if (Math.Abs(sl.ShiftTf.Y - sy) > 0.015) sl.ShiftTf.Y = sy;
                        if (Math.Abs(sl.DotShiftTf.X - shiftX) > 0.015) sl.DotShiftTf.X = shiftX;
                    }

                    for (int d = 0; d < _dividerAfterSlot.Count; d++)
                    {
                        if (_dividerAfterSlot[d] == i)
                        {
                            double divX = running - totalExtra * 0.5;
                            if (Math.Abs(_dividers[d].X - divX) > 0.015) _dividers[d].X = divX;
                            if (_fadeZone2Divider && firstDynIdx > 0 && i == firstDynIdx - 1 && d < _dividerBorders.Count && lastExitingIdx >= 0)
                            {
                                double pDiv = Math.Min(1.0, _slots[lastExitingIdx].ExitProgress / 0.60);
                                _dividerBorders[d].Opacity = Math.Max(0.0, 1.0 - pDiv);
                            }
                        }
                    }
                }
                double sysShiftX = totalExtra * 0.5;
                if (Math.Abs(_sysModuleShift.X - sysShiftX) > 0.015) _sysModuleShift.X = sysShiftX;
                double targetShelfW = Math.Max(140.0, Math.Min(SystemParameters.PrimaryScreenWidth - 12.0, _restPillWidth + totalExtra + 4.0));
                if (Math.Abs(_shelfLayer.Width - targetShelfW) > 0.02) _shelfLayer.Width = targetShelfW;
                anyActive = true;
            }
            _hasAnimatedSizes = anyMoving;

            // Once all exiting icons have seamlessly vanished & collapsed to 0px, finalize DOM cleanly with ZERO visual jump!
            if (_pendingDynamicRebuild && !anyStillExiting)
            {
                _pendingDynamicRebuild = false;
                RebuildDockVisuals();
                return;
            }

            SyncDockGlassBackdrop();

            Native.POINT cur;
            if (Native.GetCursorPos(out cur) && (cur.Y * _scaleY) >= SystemParameters.PrimaryScreenHeight - 56.0)
                anyActive = true;

            if (anyActive) _settledSinceSec = now;
            else if (now - _settledSinceSec > 0.35) StopVSync();
        }

        // ============================================================
        // PER-APP & DOCK CONTEXT MENUS (Fluent 2 Theme & Language Adaptive)
        // ============================================================
        private void EnsureMenuResources()
        {
            string th = (_prefs != null && !string.IsNullOrEmpty(_prefs.Theme)) ? _prefs.Theme : "light";
            string sig = th + "|" + L10n.CurrentCode;
            if (_menuResources != null && _menuResSig == sig) return;
            _menuResSig = sig;
            _menuResources = FluentFlyoutTheme.BuildContextMenuResources(th);
        }

        private void OpenContextMenu(ContextMenu cm, UIElement target)
        {
            EnsureMenuResources();
            cm.Resources = _menuResources;
            cm.PlacementTarget = target;
            cm.Placement = PlacementMode.MousePoint;
            cm.Opened += (s, e) => { _menuOpen = true; WakeVSync(); };
            cm.Closed += (s, e) => { _menuOpen = false; WakeVSync(); };
            cm.IsOpen = true;
        }

        private ContextMenu BuildPerAppMenu(DockSlot slot)
        {
            var cm = new ContextMenu();
            var alive = slot.Hwnds.Where(h => Native.IsWindow(h)).ToList();

            // Special Customizer context menu
            if (slot.IsSettingsApp)
            {
                bool visible = _settingsWin != null && _settingsWin.IsVisible && _settingsWin.WindowState != WindowState.Minimized;
                var mToggle = new MenuItem { Header = visible ? L10n.T("m_hide_dock") : L10n.T("m_open_custom") };
                mToggle.Click += (s, e) => HandleSlotClick(slot, false);
                cm.Items.Add(mToggle);
                if (_settingsWin != null)
                {
                    var mCloseSet = new MenuItem { Header = L10n.T("m_close_custom") };
                    mCloseSet.Click += (s, e) => { if (_settingsWin != null) _settingsWin.Close(); };
                    cm.Items.Add(mCloseSet);
                }
                return cm;
            }

            // Special Recycle Bin context menu: Open + Empty Recycle Bin!
            if (Native.IsRecycleBinPath(slot.LaunchPath))
            {
                long binCnt = _recycleBinCount >= 0 ? _recycleBinCount : Native.QueryRecycleBinCount();
                var mOpenBin = new MenuItem { Header = L10n.T("m_open_bin") };
                mOpenBin.Click += (s, e) => LaunchPathSafe(slot.LaunchPath);
                cm.Items.Add(mOpenBin);

                var mEmptyBin = new MenuItem
                {
                    Header = binCnt > 0 ? L10n.F("m_empty_bin_n", binCnt) : L10n.T("m_empty_bin_0"),
                    IsEnabled = binCnt > 0
                };
                mEmptyBin.Click += (s, e) =>
                {
                    Native.EmptyRecycleBinAsync(() =>
                    {
                        _lastBinCheckSec = -10;
                        Dispatcher.BeginInvoke(new Action(PollWindowsAsync));
                    });
                };
                cm.Items.Add(mEmptyBin);

                if (slot.IsPinned && _cfg.Dock.Count > 1)
                {
                    var mUnpinBin = new MenuItem { Header = L10n.T("m_unpin") };
                    mUnpinBin.Click += (s, e) => UnpinSlot(slot);
                    cm.Items.Add(mUnpinBin);
                }
                return cm;
            }

            string locSlotName = L10n.LocalizeAppName(slot.Name);
            if (alive.Count > 0)
            {
                bool isFg = alive.Contains(_activeFgHwnd);
                var mFocus = new MenuItem { Header = isFg ? L10n.F("m_min_app", locSlotName) : L10n.F("m_focus_app", locSlotName) };
                mFocus.Click += (s, e) => HandleSlotClick(slot, false);
                cm.Items.Add(mFocus);
            }

            if (!string.IsNullOrEmpty(slot.LaunchPath))
            {
                var mNew = new MenuItem { Header = alive.Count > 0 ? L10n.T("m_new_win") : L10n.F("m_open_app", locSlotName) };
                mNew.Click += (s, e) => HandleSlotClick(slot, true);
                cm.Items.Add(mNew);
            }

            // Unified This PC / File Explorer quick-jump menu (replaces duplicate File Explorer icon!)
            if (string.Equals(slot.LaunchPath, "shell:MyComputerFolder", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(slot.Name, "此电脑", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(slot.Name, "文件资源管理器", StringComparison.OrdinalIgnoreCase))
            {
                cm.Items.Add(new Separator());
                var mHome = new MenuItem { Header = L10n.T("m_exp_home") };
                mHome.Click += (s, e) => LaunchPathSafe("shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}");
                cm.Items.Add(mHome);

                var mDl = new MenuItem { Header = L10n.T("m_exp_downloads") };
                mDl.Click += (s, e) => LaunchPathSafe("shell:Downloads");
                cm.Items.Add(mDl);

                var mDesk = new MenuItem { Header = L10n.T("m_exp_desktop") };
                mDesk.Click += (s, e) => LaunchPathSafe("shell:Desktop");
                cm.Items.Add(mDesk);

                var mDocs = new MenuItem { Header = L10n.T("m_exp_docs") };
                mDocs.Click += (s, e) => LaunchPathSafe("shell:Personal");
                cm.Items.Add(mDocs);
                cm.Items.Add(new Separator());
            }

            if (!slot.IsPinned && !string.IsNullOrEmpty(slot.LaunchPath) && File.Exists(slot.LaunchPath))
            {
                var mPin = new MenuItem { Header = L10n.T("m_pin") };
                mPin.Click += (s, e) => PinDynamicSlot(slot);
                cm.Items.Add(mPin);
            }
            else if (slot.IsPinned && _cfg.Dock.Count > 1)
            {
                var mUnpin = new MenuItem { Header = L10n.T("m_unpin") };
                mUnpin.Click += (s, e) => UnpinSlot(slot);
                cm.Items.Add(mUnpin);
            }

            if (alive.Count > 0)
            {
                var mClose = new MenuItem { Header = L10n.T("m_close_win") };
                mClose.Click += (s, e) =>
                {
                    foreach (var h in alive)
                    {
                        Native.SmartCloseWindowAsync(h, () => Dispatcher.BeginInvoke(new Action(PollWindowsAsync)));
                    }
                };
                cm.Items.Add(mClose);

                var killPids = new HashSet<uint>();
                bool isExplorerSlot = false;
                foreach (var h in alive)
                {
                    uint wPid;
                    Native.GetWindowThreadProcessId(h, out wPid);
                    if (wPid != 0 && wPid != _selfPid)
                    {
                        try
                        {
                            string exeP = Native.GetProcessExePath(wPid);
                            string pName = !string.IsNullOrEmpty(exeP) ? System.IO.Path.GetFileNameWithoutExtension(exeP) : "";
                            if (string.IsNullOrEmpty(pName))
                            {
                                using (var p = Process.GetProcessById((int)wPid))
                                    pName = p.ProcessName;
                            }
                            if (pName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) isExplorerSlot = true;
                            else killPids.Add(wPid);
                        }
                        catch { }
                    }
                }
                if (!isExplorerSlot && killPids.Count > 0)
                {
                    var mQuit = new MenuItem { Header = L10n.T("m_quit_app") };
                    var snapAlive = new List<IntPtr>(alive);
                    var snapPids = new List<uint>(killPids);
                    mQuit.Click += (s, e) =>
                    {
                        // 1. 先尝试正常请求所有窗口关闭，避免丢失未保存文档
                        foreach (var h in snapAlive)
                            Native.SmartCloseWindowAsync(h, null);

                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            Thread.Sleep(1500);
                            var stubborn = new List<uint>();
                            foreach (var pid in snapPids)
                            {
                                try
                                {
                                    using (var p = Process.GetProcessById((int)pid))
                                    {
                                        if (!p.HasExited) stubborn.Add(pid);
                                    }
                                }
                                catch { }
                            }
                            if (stubborn.Count == 0)
                            {
                                Dispatcher.BeginInvoke(new Action(PollWindowsAsync));
                                return;
                            }
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                var res = MessageBox.Show(
                                    L10n.T("dlg_quit_stubborn"),
                                    L10n.T("m_quit_app"),
                                    MessageBoxButton.YesNo,
                                    MessageBoxImage.Warning);
                                if (res == MessageBoxResult.Yes)
                                {
                                    ThreadPool.QueueUserWorkItem(__ =>
                                    {
                                        foreach (var pid in stubborn)
                                        {
                                            try
                                            {
                                                using (var p = Process.GetProcessById((int)pid))
                                                {
                                                    if (!p.HasExited) p.Kill();
                                                }
                                            }
                                            catch (Exception ex) { DiagLog.Error("ForceQuitApp", ex); }
                                        }
                                        Thread.Sleep(220);
                                        Dispatcher.BeginInvoke(new Action(PollWindowsAsync));
                                    });
                                }
                                else
                                {
                                    PollWindowsAsync();
                                }
                            }));
                        });
                    };
                    cm.Items.Add(mQuit);
                }
            }

            return cm;
        }

        private ContextMenu BuildDockSettingsMenu()
        {
            var cm = new ContextMenu();
            AppendDockSettingsItems(cm);
            return cm;
        }

        private void AppendDockSettingsItems(ContextMenu cm)
        {
            var mSettings = new MenuItem { Header = L10n.T("m_dock_settings") };
            mSettings.Click += (s, e) => OpenSettings();
            cm.Items.Add(mSettings);

            var mShelf = new MenuItem { Header = L10n.T("m_dock_shelf") };
            mShelf.Click += (s, e) => OpenSettings(3);
            cm.Items.Add(mShelf);

            var mLp = new MenuItem { Header = L10n.T("m_dock_lp") };
            mLp.Click += (s, e) => ToggleLaunchpad();
            cm.Items.Add(mLp);

            cm.Items.Add(new Separator());

            var mTop = new MenuItem { Header = L10n.T("m_layout_top"), IsCheckable = true, IsChecked = (_shellMode == "topbar") };
            mTop.Click += (s, e) => ApplyShellMode("topbar");
            cm.Items.Add(mTop);

            var mDockBar = new MenuItem { Header = L10n.T("m_layout_dock"), IsCheckable = true, IsChecked = (_shellMode == "dockbar") };
            mDockBar.Click += (s, e) => ApplyShellMode("dockbar");
            cm.Items.Add(mDockBar);

            var mSmart = new MenuItem { Header = L10n.T("m_smart_hide"), IsCheckable = true, IsChecked = _smartAutoHide };
            mSmart.Click += (s, e) => { _smartAutoHide = mSmart.IsChecked; _prefs.SmartAutoHide = _smartAutoHide; _prefs.Save(_prefsPath); _revealPeek = false; WakeVSync(); };
            cm.Items.Add(mSmart);

            cm.Items.Add(new Separator());

            var mHide = new MenuItem { Header = L10n.T("m_tb_hide"), IsCheckable = true, IsChecked = (_taskbarMode == "hidden") };
            mHide.Click += (s, e) => SwitchTaskbarMode("hidden");
            cm.Items.Add(mHide);

            var mAuto = new MenuItem { Header = L10n.T("m_tb_auto"), IsCheckable = true, IsChecked = (_taskbarMode == "autohide") };
            mAuto.Click += (s, e) => SwitchTaskbarMode("autohide");
            cm.Items.Add(mAuto);

            var mNorm = new MenuItem { Header = L10n.T("m_tb_norm"), IsCheckable = true, IsChecked = (_taskbarMode == "normal") };
            mNorm.Click += (s, e) => SwitchTaskbarMode("normal");
            cm.Items.Add(mNorm);

            cm.Items.Add(new Separator());

            var mExit = new MenuItem { Header = L10n.T("t4_exit_title") };
            mExit.Click += (s, e) => ExitCleanly();
            cm.Items.Add(mExit);
        }

        public void OpenSettings(int initialTab = -1)
        {
            if (_settingsWin != null)
            {
                if (initialTab >= 0) _settingsWin.SelectTab(initialTab);
                BringSettingsToFront();
                UpdateSlotIndicators();
                return;
            }
            _settingsWin = new SettingsWindow(
                _cfg,
                _prefs,
                _icons,
                () =>
                {
                    SaveAppsConfig();
                    _dynIcons.Clear();
                    _lastDynamicSignature = "";
                    RebuildDockVisuals();
                    PollWindowsAsync();
                },
                OnPrefsUpdatedFromUI,
                () =>
                {
                    var def = DockPrefs.CreateDefault();
                    _prefs.Language = def.Language;
                    L10n.SetLanguage(_prefs.Language);
                    _prefs.TaskbarMode = def.TaskbarMode;
                    _prefs.ShellMode = def.ShellMode;
                    _prefs.Theme = def.Theme;
                    _prefs.IconSize = def.IconSize;
                    _prefs.MaxScale = def.MaxScale;
                    _prefs.GlassOpacity = def.GlassOpacity;
                    _prefs.CornerRadius = def.CornerRadius;
                    _prefs.BottomMargin = def.BottomMargin;
                    _prefs.SmartAutoHide = def.SmartAutoHide;
                    _prefs.ShowDynamicApps = def.ShowDynamicApps;
                    _prefs.ShowLaunchpadLabels = def.ShowLaunchpadLabels;
                    _prefs.ShowTopBarStats = def.ShowTopBarStats;
                    _prefs.ActiveWidget = def.ActiveWidget;
                    _prefs.WidgetX = def.WidgetX;
                    _prefs.WidgetY = def.WidgetY;
                    _prefs.WidgetFont = def.WidgetFont;
                    _prefs.WidgetStyle = def.WidgetStyle;
                    _prefs.WidgetScale = def.WidgetScale;
                    _prefs.WidgetClockStyle = def.WidgetClockStyle;
                    _prefs.WidgetShowClock = def.WidgetShowClock;
                    _prefs.WidgetShowWeather = def.WidgetShowWeather;
                    _prefs.WidgetWeatherAutoDetect = def.WidgetWeatherAutoDetect;
                    _prefs.WidgetWeatherCity = def.WidgetWeatherCity;
                    _prefs.WidgetShowGreeting = def.WidgetShowGreeting;
                    _prefs.WidgetShowDate = def.WidgetShowDate;
                    _prefs.WidgetShowSeconds = def.WidgetShowSeconds;
                    _prefs.WidgetShowPomodoro = def.WidgetShowPomodoro;
                    _prefs.WidgetShowTodo = def.WidgetShowTodo;
                    _prefs.WidgetShowMusic = def.WidgetShowMusic;
                    _prefs.WidgetShowCountdown = def.WidgetShowCountdown;
                    _prefs.WidgetShowStats = def.WidgetShowStats;
                    _prefs.CountdownTitle = def.CountdownTitle;
                    _prefs.CountdownDate = def.CountdownDate;
                    _prefs.WidgetMusicVisual = def.WidgetMusicVisual;
                    _prefs.WidgetMusicInfoMode = def.WidgetMusicInfoMode;
                    _prefs.WidgetMusicShowProgress = def.WidgetMusicShowProgress;
                    _prefs.WidgetMusicAutoHideIdle = def.WidgetMusicAutoHideIdle;
                    _prefs.WidgetShowLyrics = def.WidgetShowLyrics;
                    _prefs.WidgetLyricsShowTrans = def.WidgetLyricsShowTrans;
                    _prefs.WidgetLyricsShowRoma = def.WidgetLyricsShowRoma;
                    _prefs.WidgetLyricsStyle = def.WidgetLyricsStyle;
                    _prefs.WidgetLyricsLines = def.WidgetLyricsLines;
                    _prefs.WidgetLyricsFont = def.WidgetLyricsFont;
                    _prefs.WidgetLyricsFontSize = def.WidgetLyricsFontSize;
                    _prefs.WidgetClockTimeSize = def.WidgetClockTimeSize;
                    _prefs.WidgetClockSubSize = def.WidgetClockSubSize;
                    _prefs.SearchEngine = def.SearchEngine;
                    _prefs.WidgetShowVisualizer = def.WidgetShowVisualizer;
                    _prefs.WidgetVisualizerStyle = def.WidgetVisualizerStyle;
                    _prefs.WidgetVisualizerGain = def.WidgetVisualizerGain;
                    _prefs.WidgetVisualizerWidth = def.WidgetVisualizerWidth;
                    _prefs.WidgetVisualizerHeight = def.WidgetVisualizerHeight;
                    _prefs.MinimizeStartupWindows = def.MinimizeStartupWindows;
                    _prefs.ShelfEnabled = def.ShelfEnabled;
                    _prefs.ShelfX = def.ShelfX;
                    _prefs.ShelfY = def.ShelfY;
                    _prefs.ShelfStyle = def.ShelfStyle;
                    _prefs.ShelfColumns = def.ShelfColumns;
                    _prefs.ShelfTileSize = def.ShelfTileSize;
                    _prefs.ShelfMaxHeight = def.ShelfMaxHeight;
                    _prefs.ShelfSortBy = def.ShelfSortBy;
                    _prefs.ShelfHideImageLabels = def.ShelfHideImageLabels;
                    _prefs.ShelfHideExtensions = def.ShelfHideExtensions;
                    _prefs.ShelfHideShortcuts = def.ShelfHideShortcuts;
                    _prefs.ShelfHideStashFolder = def.ShelfHideStashFolder;
                    _prefs.ShelfCollapsed = def.ShelfCollapsed;
                    _prefs.ShelfShowCategoryBar = def.ShelfShowCategoryBar;
                    _prefs.ShelfSingleClickOpen = def.ShelfSingleClickOpen;
                    _prefs.ShelfCustomPath = def.ShelfCustomPath;
                    _prefs.WidgetDateFormat = def.WidgetDateFormat;
                    _prefs.WidgetShowLunar = def.WidgetShowLunar;
                    _prefs.WidgetShowFestivals = def.WidgetShowFestivals;
                    _prefs.WidgetShowNextFestival = def.WidgetShowNextFestival;
                    _prefs.CalendarShowLunar = def.CalendarShowLunar;
                    _prefs.CalendarShowFestivals = def.CalendarShowFestivals;
                    OnPrefsUpdatedFromUI();
                },
                ExitCleanly,
                OnPrefsScopedChanged);
            if (initialTab >= 0) _settingsWin.SelectTab(initialTab);
            _settingsWin.StateChanged += (s, e) => UpdateSlotIndicators();
            _settingsWin.IsVisibleChanged += (s, e) => UpdateSlotIndicators();
            _settingsWin.Activated += (s, e) => UpdateSlotIndicators();
            _settingsWin.Deactivated += (s, e) => UpdateSlotIndicators();
            _settingsWin.Closed += (s, e) =>
            {
                _settingsWin = null;
                var setSlot = _slots.FirstOrDefault(sl => sl.Key == "dyn:settings" && !sl.IsExiting);
                if (setSlot != null) TriggerDynamicSlotsExit(new List<DockSlot> { setSlot });
                else RebuildDockVisuals();
            };
            _settingsWin.Show();
            BringSettingsToFront();
            if (!_slots.Any(sl => sl.Key == "dyn:settings")) _pendingEnterKeys.Add("dyn:settings");
            RebuildDockVisuals();
        }

        private void PinDynamicSlot(DockSlot slot)
        {
            if (_cfg.Dock.Any(a => a.Name.Equals(slot.Name, StringComparison.OrdinalIgnoreCase))) return;
            _cfg.Dock.Add(new AppEntry { Name = slot.Name, Path = slot.LaunchPath, Category = "常用" });
            SaveAppsConfig();
            _lastDynamicSignature = "";
            PollWindowsAsync();
        }

        private void UnpinSlot(DockSlot slot)
        {
            _cfg.Dock.RemoveAll(a => a.Name.Equals(slot.Name, StringComparison.OrdinalIgnoreCase));
            SaveAppsConfig();
            _lastDynamicSignature = "";
            RebuildDockVisuals();
            PollWindowsAsync();
        }

        private void SaveAppsConfig()
        {
            try
            {
                var ser = new JavaScriptSerializer();
                string json = ser.Serialize(_cfg);
                string tmp = _jsonPath + "." + Process.GetCurrentProcess().Id + ".tmp";
                File.WriteAllText(tmp, json, Encoding.UTF8);
                File.Copy(tmp, _jsonPath, true);
                try { File.Delete(tmp); } catch { }
                DockPrefs.SyncLiveSnapshot();
            }
            catch (Exception ex) { DiagLog.Error("SaveAppsConfig", _jsonPath, ex); }
        }

        private void SwitchTaskbarMode(string mode)
        {
            _taskbarMode = mode;
            _prefs.TaskbarMode = mode;
            _prefs.Save(_prefsPath);
            Native.SetTaskbarMode(_taskbarMode);
            _trayHwnd = IntPtr.Zero;
            WakeVSync();
        }

        private void ExitCleanly()
        {
            StopVSync();
            if (_settingsWin != null) { try { _settingsWin.Close(); } catch { } _settingsWin = null; }
            if (_topBar != null) { _topBar.UnregisterAppBar(); _topBar.Close(); _topBar = null; }
            if (_widgetsWin != null) { _widgetsWin.Close(); _widgetsWin = null; }
            if (_shelfWin != null) { _shelfWin.Close(); _shelfWin = null; }
            if (_visualizerWin != null) { _visualizerWin.Close(); _visualizerWin = null; }
            NativeTrayBridge.RestoreAllRegions();
            Native.RestoreOriginalTaskbarMode();
            Application.Current.Shutdown();
        }

        public void ToggleLaunchpad()
        {
            if (_launchpad != null && _launchpad.IsVisible)
            {
                _launchpad.CloseSmooth();
                _launchpad = null;
                WakeVSync();
                return;
            }

            // Build live running-window map across ALL Launchpad apps so every open app displays its running dot!
            var runMap = new Dictionary<string, List<IntPtr>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _pinnedHwnds)
                if (kv.Value != null && kv.Value.Count > 0) runMap[kv.Key] = new List<IntPtr>(kv.Value);

            var openWins = _lastOpenWindows != null ? new List<WindowInfo>(_lastOpenWindows) : new List<WindowInfo>();
            foreach (var app in _cfg.Apps)
            {
                if (app == null || string.IsNullOrEmpty(app.Name)) continue;
                if (runMap.ContainsKey(app.Name)) continue;

                if (!string.IsNullOrEmpty(app.Path) && (app.Path.Equals("lucdock:settings", StringComparison.OrdinalIgnoreCase) || app.Path.Equals("macdock:settings", StringComparison.OrdinalIgnoreCase)))
                {
                    if (_settingsWin != null)
                    {
                        IntPtr sh = new WindowInteropHelper(_settingsWin).Handle;
                        if (sh != IntPtr.Zero) runMap[app.Name] = new List<IntPtr> { sh };
                    }
                    continue;
                }

                var keys = GetProcessNamesForPinned(app.Name);
                string appPfn = Native.ExtractPackageFamilyNameFromPath(app.Path ?? "");
                string pinFile = System.IO.Path.GetFileNameWithoutExtension(app.Path ?? "");
                string targetExe = ResolveShortcutTarget(app.Path ?? "");
                string targetProc = (!string.IsNullOrEmpty(targetExe) && !targetExe.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    ? System.IO.Path.GetFileNameWithoutExtension(targetExe) : "";
                string targetDir = (!string.IsNullOrEmpty(targetExe) && !targetExe.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    ? System.IO.Path.GetDirectoryName(targetExe) : "";

                // Browser web-app/PWA shortcuts point to msedge.exe/chrome.exe -> only match by window title, never all browser windows!
                bool isWebShortcut =
                    !app.Name.Equals("Edge", StringComparison.OrdinalIgnoreCase) &&
                    !app.Name.Equals("Chrome", StringComparison.OrdinalIgnoreCase) &&
                    (targetProc.Equals("msedge", StringComparison.OrdinalIgnoreCase) ||
                     targetProc.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
                     targetProc.Equals("msedge_proxy", StringComparison.OrdinalIgnoreCase) ||
                     targetProc.Equals("chrome_proxy", StringComparison.OrdinalIgnoreCase));

                bool isCpApp = IsControlPanelAppEntry(app);
                var hits = new List<IntPtr>();
                foreach (var w in openWins)
                {
                    if (!Native.IsWindow(w.Hwnd)) continue;
                    bool match;
                    if (isCpApp)
                    {
                        match = w.IsControlPanel;
                    }
                    else if (w.IsControlPanel)
                    {
                        match = false;
                    }
                    else if (isWebShortcut)
                    {
                        match = !string.IsNullOrEmpty(w.Title) && w.Title.IndexOf(app.Name, StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                    else
                    {
                        match =
                            (!string.IsNullOrEmpty(appPfn) && !string.IsNullOrEmpty(w.PackageFamilyName) && appPfn.Equals(w.PackageFamilyName, StringComparison.OrdinalIgnoreCase)) ||
                            (keys.Length > 0 && keys.Any(k => k.Equals(w.ProcessName, StringComparison.OrdinalIgnoreCase))) ||
                            (!string.IsNullOrEmpty(pinFile) && pinFile.Equals(w.ProcessName, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(targetProc) && targetProc.Equals(w.ProcessName, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(targetDir) && targetDir.Length > 6 && !targetDir.StartsWith(@"C:\Windows", StringComparison.OrdinalIgnoreCase) &&
                             !string.IsNullOrEmpty(w.ExePath) && w.ExePath.StartsWith(targetDir + @"\", StringComparison.OrdinalIgnoreCase));
                    }
                    if (match) hits.Add(w.Hwnd);
                }
                if (hits.Count > 0) runMap[app.Name] = hits;
            }

            _launchpad = new LaunchpadWindow(_cfg, _icons, _prefs.ShowLaunchpadLabels, () => OpenSettings(), () => SaveAppsConfig(), runMap, _activeFgHwnd, _prefs.Theme, _liveUnreadBadges, _bakedBadgeIconPaths);
            _launchpad.Closed += (s, e) => { _launchpad = null; WakeVSync(); };
            _launchpad.Show();
            WakeVSync();
        }

        private void OnDockMouseMove(object sender, MouseEventArgs e)
        {
            _mouseX = e.GetPosition(_dockStage).X;
            _hoverActive = true;
            WakeVSync();
        }

        private void OnDockMouseLeave(object sender, MouseEventArgs e)
        {
            _hoverActive = false;
            WakeVSync();
        }

        private void StartIpcListener()
        {
            var thread = new Thread(() =>
            {
                bool created;
                using (var evShow = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShowLaunchpad", out created))
                using (var evSettings = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShowSettings", out created))
                using (var evWidgetsSettings = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShowWidgetsSettings", out created))
                using (var evPower = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShowPower", out created))
                using (var evHub = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShowStartHub", out created))
                using (var evCC = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShowControlCenter", out created))
                using (var evCal = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShowCalendar", out created))
                using (var evTray = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShowTray", out created))
                using (var evSpot = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShowSpotlight", out created))
                using (var evTop = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShellTopBar", out created))
                using (var evDockBar = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_ShellDockBar", out created))
                using (var evExit = new EventWaitHandle(false, EventResetMode.AutoReset, "LucDock_Exit", out created))
                {
                    WaitHandle[] handles = { evShow, evSettings, evWidgetsSettings, evPower, evHub, evCC, evCal, evTray, evSpot, evTop, evDockBar, evExit };
                    while (true)
                    {
                        int idx = WaitHandle.WaitAny(handles);
                        if (idx == 0) Dispatcher.BeginInvoke(new Action(ToggleLaunchpad));
                        else if (idx == 1) Dispatcher.BeginInvoke(new Action(() => OpenSettings()));
                        else if (idx == 2) Dispatcher.BeginInvoke(new Action(() => OpenSettings(2)));
                        else if (idx == 3) Dispatcher.BeginInvoke(new Action(ShowPowerOverlay));
                        else if (idx == 4) Dispatcher.BeginInvoke(new Action(ToggleStartHub));
                        else if (idx == 5) Dispatcher.BeginInvoke(new Action(() => ToggleControlCenter(_shellMode == "topbar")));
                        else if (idx == 6) Dispatcher.BeginInvoke(new Action(() => ToggleCalendarPanel(_shellMode == "topbar")));
                        else if (idx == 7) Dispatcher.BeginInvoke(new Action(() => ToggleTrayPanel(_shellMode == "topbar")));
                        else if (idx == 8) Dispatcher.BeginInvoke(new Action(ToggleSpotlight));
                        else if (idx == 9) Dispatcher.BeginInvoke(new Action(() => ApplyShellMode("topbar")));
                        else if (idx == 10) Dispatcher.BeginInvoke(new Action(() => ApplyShellMode("dockbar")));
                        else if (idx == 11) { Dispatcher.BeginInvoke(new Action(ExitCleanly)); break; }
                    }
                }
            }) { IsBackground = true };
            thread.Start();
        }
    }

    public static class Program
    {
        public const string AppVersion = "4.0.0";
        public static readonly Stopwatch BootTimer = Stopwatch.StartNew();

        [STAThread]
        public static void Main(string[] args)
        {
            string overrideMode = null;
            string overrideShell = null;
            string readyEventName = null;
            foreach (var arg in args)
            {
                if (arg.StartsWith("--mode=")) overrideMode = arg.Substring(7).ToLowerInvariant();
                else if (arg.StartsWith("--shell=")) overrideShell = arg.Substring(8).ToLowerInvariant();
                else if (arg.StartsWith("--ready-event=", StringComparison.OrdinalIgnoreCase))
                {
                    string cand = arg.Substring(14).Trim();
                    if (IsSafeEventName(cand)) readyEventName = cand;
                    else DiagLog.Warn("ReadyEvent", "Ignored invalid --ready-event name");
                }
                else if (arg.StartsWith("--apply-patch=", StringComparison.OrdinalIgnoreCase))
                {
                    string patchZip = arg.Substring(14).Trim('"');
                    string ps1 = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ApplyPatch.ps1");
                    if (File.Exists(ps1) && IsSafeFileArg(patchZip) && File.Exists(patchZip) &&
                        patchZip.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo("powershell.exe",
                                "-NoProfile -ExecutionPolicy Bypass -File \"" + ps1 + "\" -PatchZip \"" + patchZip + "\"")
                            { UseShellExecute = true });
                        }
                        catch (Exception ex) { DiagLog.Error("PatchLaunch", ex); }
                    }
                    else
                    {
                        DiagLog.Warn("PatchLaunch", "Skipped invalid patch path or missing ApplyPatch.ps1");
                    }
                    return;
                }
                else if (arg == "--show-launchpad") { Signal("LucDock_ShowLaunchpad"); return; }
                else if (arg == "--show-settings") { Signal("LucDock_ShowSettings"); return; }
                else if (arg == "--show-widgets-settings") { Signal("LucDock_ShowWidgetsSettings"); return; }
                else if (arg == "--show-power") { Signal("LucDock_ShowPower"); return; }
                else if (arg == "--show-starthub") { Signal("LucDock_ShowStartHub"); return; }
                else if (arg == "--show-cc") { Signal("LucDock_ShowControlCenter"); return; }
                else if (arg == "--show-calendar") { Signal("LucDock_ShowCalendar"); return; }
                else if (arg == "--show-tray") { Signal("LucDock_ShowTray"); return; }
                else if (arg == "--show-spotlight") { Signal("LucDock_ShowSpotlight"); return; }
                else if (arg == "--shell-topbar") { Signal("LucDock_ShellTopBar"); return; }
                else if (arg == "--shell-dockbar") { Signal("LucDock_ShellDockBar"); return; }
                else if (arg == "--exit") { Signal("LucDock_Exit"); return; }
                else if (arg == "--restore") { SafeRestoreDesktopShell(); return; }
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string jsonPath = System.IO.Path.Combine(baseDir, "apps.json");
            string prefsPath = System.IO.Path.Combine(baseDir, "prefs.json");
            var prefs = DockPrefs.Load(prefsPath);
            L10n.SetLanguage(prefs.Language);
            var cfg = AppsConfig.LoadOrHeal(jsonPath);
            if (!string.IsNullOrEmpty(overrideMode)) prefs.TaskbarMode = overrideMode;
            if (!string.IsNullOrEmpty(overrideShell)) prefs.ShellMode = overrideShell;

            bool createdNew;
            using (var mutex = new Mutex(true, "LucDock_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew) return;
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    var ex = e.ExceptionObject as Exception;
                    if (ex != null) DiagLog.Error("UnhandledException", ex);
                    SafeRestoreDesktopShell();
                };
                var app = new Application();
                app.DispatcherUnhandledException += (s, e) =>
                {
                    DiagLog.Error("DispatcherUnhandledException", e.Exception);
                    SafeRestoreDesktopShell();
                };
                app.Exit += (s, e) => SafeRestoreDesktopShell();
                var dock = new DockWindow(cfg, jsonPath, prefsPath, prefs, readyEventName);
                app.Run(dock);
            }
        }

        private static bool IsSafeEventName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 64) return false;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }

        internal static void SignalReadyEvent(string name)
        {
            if (!IsSafeEventName(name)) return;
            try
            {
                EventWaitHandle ev;
                if (EventWaitHandle.TryOpenExisting(name, out ev) && ev != null)
                {
                    using (ev) ev.Set();
                }
            }
            catch (Exception ex) { DiagLog.Error("ReadyEvent", ex); }
        }

        private static bool IsSafeFileArg(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            for (int i = 0; i < path.Length; i++)
            {
                char c = path[i];
                if (c == '"' || c == '\r' || c == '\n' || c == '\0') return false;
            }
            return true;
        }

        private static void SafeRestoreDesktopShell()
        {
            try { NativeTrayBridge.RestoreAllRegions(); } catch (Exception ex) { DiagLog.Error("RestoreRegions", ex); }
            try { Native.RestoreOriginalTaskbarMode(); } catch (Exception ex) { DiagLog.Error("RestoreTaskbar", ex); }
        }

        private static void Signal(string name)
        {
            EventWaitHandle ev;
            if (EventWaitHandle.TryOpenExisting(name, out ev) && ev != null)
            {
                using (ev) ev.Set();
            }
        }
    }
}
