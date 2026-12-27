using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace LucDockApp
{
    // =========================================================================
    // AUTHENTIC WINDOWS 10 / 11 DWM HARDWARE GAUSSIAN ACRYLIC GLASS ENGINE
    // Tuned for macOS Sequoia / Sonoma aesthetic (translucent, soft, crisp rim)
    // =========================================================================
    internal static class DwmGlass
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        private const int DWMWCP_DONOTROUND = 1;
        private const int DWMWCP_ROUND = 2;

        private const int DWMSBT_NONE = 1;
        private const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic hardware backdrop

        private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

        private const int WCA_ACCENT_POLICY = 19;
        private const int ACCENT_DISABLED = 0;
        private const int ACCENT_ENABLE_BLURBEHIND = 3;
        private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint SWP_HIDEWINDOW = 0x0080;

        [StructLayout(LayoutKind.Sequential)]
        private struct OSVERSIONINFOEXW
        {
            public int dwOSVersionInfoSize;
            public int dwMajorVersion;
            public int dwMinorVersion;
            public int dwBuildNumber;
            public int dwPlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szCSDVersion;
            public ushort wServicePackMajor;
            public ushort wServicePackMinor;
            public ushort wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int Left;
            public int Right;
            public int Top;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public uint GradientColor; // 0xAABBGGRR
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("ntdll.dll", SetLastError = false)]
        private static extern int RtlGetVersion(ref OSVERSIONINFOEXW versionInfo);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref uint pvAttribute, int cbAttribute);

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static int _cachedBuild = -1;

        public static int WindowsBuild
        {
            get
            {
                if (_cachedBuild >= 0) return _cachedBuild;
                try
                {
                    var vi = new OSVERSIONINFOEXW();
                    vi.dwOSVersionInfoSize = Marshal.SizeOf(typeof(OSVERSIONINFOEXW));
                    if (RtlGetVersion(ref vi) == 0 && vi.dwBuildNumber > 0)
                    {
                        _cachedBuild = vi.dwBuildNumber;
                        return _cachedBuild;
                    }
                }
                catch { }
                _cachedBuild = Environment.OSVersion.Version.Build;
                return _cachedBuild;
            }
        }

        public static bool IsWin11_22H2OrLater { get { return WindowsBuild >= 22621; } }
        public static bool IsWin11OrLater { get { return WindowsBuild >= 22000; } }

        // Pack RGBA into Windows AccentPolicy ABGR uint (0xAABBGGRR); alpha >= 1 required by DWM Acrylic
        public static uint PackAbgr(byte a, byte r, byte g, byte b)
        {
            if (a == 0) a = 1;
            return ((uint)a << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
        }

        public static uint GetSequoiaTintAbgr(string theme, bool subtle)
        {
            string th = (theme ?? "light").ToLowerInvariant();
            if (th == "dark")
                return subtle ? PackAbgr(0x4A, 22, 24, 30) : PackAbgr(0x64, 24, 26, 32);
            if (th == "peach")
                return subtle ? PackAbgr(0x38, 255, 240, 234) : PackAbgr(0x4E, 255, 242, 236);
            if (th == "ocean")
                return subtle ? PackAbgr(0x38, 234, 246, 255) : PackAbgr(0x4E, 236, 247, 255);
            // Classic macOS Sequoia / Sonoma light frosted glass: translucent neutral cool white
            return subtle ? PackAbgr(0x38, 246, 248, 252) : PackAbgr(0x4E, 248, 250, 253);
        }

        public static void ConfigureChrome(Window win)
        {
            if (win == null) return;
            win.WindowStyle = WindowStyle.None;
            win.AllowsTransparency = false;
            win.ResizeMode = ResizeMode.NoResize;
            win.Background = Brushes.Transparent;
            var chrome = new WindowChrome
            {
                GlassFrameThickness = new Thickness(-1),
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(win, chrome);
        }

        private static void EnsureTransparentComposition(IntPtr hwnd)
        {
            try
            {
                var src = HwndSource.FromHwnd(hwnd);
                if (src != null && src.CompositionTarget != null)
                    src.CompositionTarget.BackgroundColor = Colors.Transparent;
            }
            catch { }
            try
            {
                var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref m);
            }
            catch { }
        }

        private static bool SetAccent(IntPtr hwnd, int accentState, uint gradientAbgr, int accentFlags)
        {
            IntPtr ptr = IntPtr.Zero;
            try
            {
                var policy = new AccentPolicy
                {
                    AccentState = accentState,
                    AccentFlags = accentFlags,
                    GradientColor = gradientAbgr,
                    AnimationId = 0
                };
                int size = Marshal.SizeOf(typeof(AccentPolicy));
                ptr = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = WCA_ACCENT_POLICY,
                    Data = ptr,
                    SizeOfData = size
                };
                return SetWindowCompositionAttribute(hwnd, ref data) != 0;
            }
            catch { return false; }
            finally
            {
                if (ptr != IntPtr.Zero) Marshal.FreeHGlobal(ptr);
            }
        }

        public static void ApplyNativeBackdrop(IntPtr hwnd, string theme, bool roundCorners, bool subtleTint = false)
        {
            if (hwnd == IntPtr.Zero) return;
            bool isDark = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase);
            EnsureTransparentComposition(hwnd);

            if (IsWin11OrLater)
            {
                try
                {
                    int darkVal = isDark ? 1 : 0;
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));
                    int cornerVal = roundCorners ? DWMWCP_ROUND : DWMWCP_DONOTROUND;
                    DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerVal, sizeof(int));
                    uint noBorder = DWMWA_COLOR_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(uint));
                }
                catch { }
            }

            if (IsWin11_22H2OrLater)
            {
                try
                {
                    int backdrop = DWMSBT_TRANSIENTWINDOW;
                    int hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
                    if (hr == 0) return;
                }
                catch { }
            }

            uint tint = GetSequoiaTintAbgr(theme, subtleTint);
            SetAccent(hwnd, ACCENT_ENABLE_ACRYLICBLURBEHIND, tint, 2);
        }

        public static void ApplyClippedAcrylic(IntPtr hwnd, string theme, int pxWidth, int pxHeight, int pxRadius, bool preferFastBlurOnWin10)
        {
            if (hwnd == IntPtr.Zero || pxWidth <= 2 || pxHeight <= 2) return;
            bool isDark = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase);
            EnsureTransparentComposition(hwnd);

            if (IsWin11OrLater)
            {
                try
                {
                    int darkVal = isDark ? 1 : 0;
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));
                    uint noBorder = DWMWA_COLOR_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(uint));
                    int noBackdrop = DWMSBT_NONE;
                    if (IsWin11_22H2OrLater)
                        DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref noBackdrop, sizeof(int));
                }
                catch { }
            }

            uint tint = GetSequoiaTintAbgr(theme, true);
            int state = (preferFastBlurOnWin10 && !IsWin11OrLater) ? ACCENT_ENABLE_BLURBEHIND : ACCENT_ENABLE_ACRYLICBLURBEHIND;
            SetAccent(hwnd, state, tint, 2);

            int maxR = Math.Min(pxWidth, pxHeight) / 2;
            int r = Math.Max(0, Math.Min(pxRadius, maxR));
            int diam = r * 2;
            IntPtr hRgn = CreateRoundRectRgn(0, 0, pxWidth + 1, pxHeight + 1, diam, diam);
            if (hRgn != IntPtr.Zero)
            {
                if (SetWindowRgn(hwnd, hRgn, true) == 0)
                    DeleteObject(hRgn);
            }
        }

        public static void ClearBackdrop(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            SetAccent(hwnd, ACCENT_DISABLED, 0, 0);
            try { SetWindowRgn(hwnd, IntPtr.Zero, true); } catch { }
        }

        // Attach a click-through hardware DWM Acrylic backdrop strictly aligned to any WPF surface element.
        // Automatically tracks DPI, position, dynamic SizeToContent resizing, visibility, and cleans up on Unloaded/Closed.
        public static void AttachToElement(FrameworkElement surface, double cornerRadiusDip, string theme, bool topmost)
        {
            if (surface == null) return;
            GlassBackdropWindow backdrop = null;
            Window hostWin = null;
            bool disposed = false;

            Action cleanup = null;
            Action sync = null;
            EventHandler onLayout = null;
            EventHandler onLoc = null;
            DependencyPropertyChangedEventHandler onVis = null;
            EventHandler onClosed = null;

            cleanup = () =>
            {
                if (disposed) return;
                disposed = true;
                if (surface != null)
                {
                    if (onLayout != null) surface.LayoutUpdated -= onLayout;
                    if (onVis != null) surface.IsVisibleChanged -= onVis;
                }
                if (hostWin != null)
                {
                    if (onLoc != null) hostWin.LocationChanged -= onLoc;
                    if (onVis != null) hostWin.IsVisibleChanged -= onVis;
                    if (onClosed != null) hostWin.Closed -= onClosed;
                }
                if (backdrop != null)
                {
                    try { backdrop.Close(); } catch { }
                    backdrop = null;
                }
            };

            sync = () =>
            {
                if (disposed || surface == null) return;
                if (hostWin == null) hostWin = Window.GetWindow(surface);
                if (hostWin == null) return;

                IntPtr ownerHwnd = new WindowInteropHelper(hostWin).Handle;
                if (ownerHwnd == IntPtr.Zero) return;

                bool visible = hostWin.IsVisible && surface.IsVisible &&
                               hostWin.Opacity > 0.20 && surface.Opacity > 0.20 &&
                               surface.ActualWidth > 6.0 && surface.ActualHeight > 6.0;
                if (!visible)
                {
                    if (backdrop != null)
                        backdrop.SyncPhysicalRect(ownerHwnd, 0, 0, 0, 0, 0, theme, false);
                    return;
                }

                try
                {
                    Point tl = surface.PointToScreen(new Point(0, 0));
                    Point br = surface.PointToScreen(new Point(surface.ActualWidth, surface.ActualHeight));
                    int pxX = (int)Math.Round(tl.X);
                    int pxY = (int)Math.Round(tl.Y);
                    int pxW = (int)Math.Round(br.X - tl.X);
                    int pxH = (int)Math.Round(br.Y - tl.Y);
                    if (pxW <= 6 || pxH <= 6) return;

                    double dpiScale = (surface.ActualWidth > 1.0) ? ((br.X - tl.X) / surface.ActualWidth) : 1.0;
                    if (dpiScale < 0.5 || dpiScale > 5.0) dpiScale = 1.0;
                    int pxR = (int)Math.Round(cornerRadiusDip * dpiScale);

                    if (backdrop == null)
                        backdrop = new GlassBackdropWindow(topmost, false);

                    backdrop.SyncPhysicalRect(ownerHwnd, pxX, pxY, pxW, pxH, pxR, theme, true);
                }
                catch { }
            };

            onLayout = (s, e) => sync();
            onLoc = (s, e) => sync();
            onVis = (s, e) => sync();
            onClosed = (s, e) => cleanup();

            surface.Loaded += (s, e) =>
            {
                if (disposed) return;
                hostWin = Window.GetWindow(surface);
                if (hostWin != null)
                {
                    hostWin.LocationChanged += onLoc;
                    hostWin.IsVisibleChanged += onVis;
                    hostWin.Closed += onClosed;
                }
                surface.LayoutUpdated += onLayout;
                surface.IsVisibleChanged += onVis;
                sync();
            };
            surface.Unloaded += (s, e) => cleanup();
        }
    }

    // =========================================================================
    // CLICK-THROUGH HARDWARE DWM ACRYLIC BACKDROP COMPANION WINDOW
    // Keeps rounded Gaussian blur strictly behind Dock / Shelf / Widgets without
    // clipping magnified icons or breaking borderless/frameless transparent modes
    // =========================================================================
    internal sealed class GlassBackdropWindow : Window
    {
        private IntPtr _hwnd = IntPtr.Zero;
        private readonly bool _preferFastResize;
        private string _lastTheme = "";
        private int _lastX = int.MinValue, _lastY = int.MinValue, _lastW = -1, _lastH = -1, _lastR = -1;
        private bool _isShown;

        public IntPtr Handle { get { return _hwnd; } }

        public GlassBackdropWindow(bool topmost, bool preferFastResize)
        {
            _preferFastResize = preferFastResize;
            DwmGlass.ConfigureChrome(this);
            Topmost = topmost;
            ShowInTaskbar = false;
            ShowActivated = false;
            IsHitTestVisible = false;
            Focusable = false;
            Width = 10;
            Height = 10;
            Left = -32000;
            Top = -32000;

            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.ApplyDockWindowStyles(_hwnd, true); // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
            };
        }

        public void SyncPhysicalRect(IntPtr insertAfterHwnd, int pxX, int pxY, int pxW, int pxH, int pxRadius, string theme, bool visible)
        {
            if (!visible || pxW <= 4 || pxH <= 4)
            {
                if (_isShown && _hwnd != IntPtr.Zero)
                {
                    DwmGlass.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0080); // NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|HIDEWINDOW
                    _isShown = false;
                }
                return;
            }

            if (_hwnd == IntPtr.Zero)
            {
                Show();
                _hwnd = new WindowInteropHelper(this).Handle;
                if (_hwnd == IntPtr.Zero) return;
                Native.ApplyDockWindowStyles(_hwnd, true);
            }

            string normTheme = (theme ?? "light").ToLowerInvariant();
            bool posChanged = (Math.Abs(pxX - _lastX) >= 1 || Math.Abs(pxY - _lastY) >= 1);
            bool sizeChanged = (Math.Abs(pxW - _lastW) >= 1 || Math.Abs(pxH - _lastH) >= 1);
            bool styleChanged = (normTheme != _lastTheme || Math.Abs(pxRadius - _lastR) >= 1);

            if (!_isShown || posChanged || sizeChanged)
            {
                uint flags = 0x0010; // SWP_NOACTIVATE
                if (!_isShown) flags |= 0x0040; // SWP_SHOWWINDOW
                if (insertAfterHwnd == IntPtr.Zero) flags |= 0x0004; // SWP_NOZORDER
                DwmGlass.SetWindowPos(_hwnd, insertAfterHwnd, pxX, pxY, pxW, pxH, flags);
                _lastX = pxX;
                _lastY = pxY;
                _lastW = pxW;
                _lastH = pxH;
                _isShown = true;
            }

            if (sizeChanged || styleChanged)
            {
                DwmGlass.ApplyClippedAcrylic(_hwnd, normTheme, pxW, pxH, pxRadius, _preferFastResize);
                _lastTheme = normTheme;
                _lastR = pxRadius;
            }
        }
    }
}
