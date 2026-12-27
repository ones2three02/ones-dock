using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LucDockApp
{
    internal class SpotlightItem
    {
        public string Title;
        public string Subtitle;
        public string Tag;
        public string LaunchPath;
        public string IconPath;
        public string Glyph;
        public Color GlyphAccent;
        public int Priority;
        public bool IsFile;
        public Action CustomAction;
    }

    internal static class SpotlightIndex
    {
        private static readonly object _lock = new object();
        private static List<SpotlightItem> _startMenuApps;
        private static bool _indexing;

        public static void RefreshAsync()
        {
            lock (_lock) { _startMenuApps = null; }
            WarmUpAsync();
        }

        public static void WarmUpAsync()
        {
            lock (_lock)
            {
                if (_startMenuApps != null || _indexing) return;
                _indexing = true;
            }
            var worker = new Thread(() =>
            {
                var found = new List<SpotlightItem>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string[] dirs =
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                    Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
                };
                foreach (var dir in dirs)
                {
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                    try
                    {
                        foreach (var lnk in Directory.GetFiles(dir, "*.lnk", SearchOption.AllDirectories))
                        {
                            string name = System.IO.Path.GetFileNameWithoutExtension(lnk);
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            if (name.IndexOf("卸载", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                name.IndexOf("Uninstall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                name.IndexOf("帮助", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                name.IndexOf("Readme", StringComparison.OrdinalIgnoreCase) >= 0)
                                continue;
                            if (seen.Add(name))
                            {
                                found.Add(new SpotlightItem
                                {
                                    Title = name,
                                    Subtitle = "sp_start_app",
                                    Tag = "sp_tag_app",
                                    LaunchPath = lnk,
                                    Priority = 70
                                });
                            }
                        }
                    }
                    catch { }
                }

                // Also index Windows shell:AppsFolder so Microsoft Store / MSIX desktop apps (e.g. Muse) are instantly searchable!
                object sh = null;
                object ns = null;
                object itemsObj = null;
                try
                {
                    var shType = Type.GetTypeFromProgID("Shell.Application");
                    if (shType != null)
                    {
                        sh = Activator.CreateInstance(shType);
                        ns = shType.InvokeMember("NameSpace", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { "shell:AppsFolder" });
                        if (ns != null)
                        {
                            itemsObj = ns.GetType().InvokeMember("Items", System.Reflection.BindingFlags.InvokeMethod, null, ns, null);
                            var items = itemsObj as System.Collections.IEnumerable;
                            if (items != null)
                            {
                                foreach (var it in items)
                                {
                                    try
                                    {
                                        string name = (it.GetType().InvokeMember("Name", System.Reflection.BindingFlags.GetProperty, null, it, null) as string ?? "").Trim();
                                        string pt = (it.GetType().InvokeMember("Path", System.Reflection.BindingFlags.GetProperty, null, it, null) as string ?? "").Trim();
                                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(pt)) continue;
                                        if (seen.Add(name))
                                        {
                                            string target = (pt.Contains(@":\") && File.Exists(pt)) ? pt : (@"shell:AppsFolder\" + pt);
                                            found.Add(new SpotlightItem
                                            {
                                                Title = name,
                                                Subtitle = "sp_inst_app",
                                                Tag = "sp_tag_app",
                                                LaunchPath = target,
                                                Priority = 68
                                            });
                                        }
                                    }
                                    catch { }
                                    finally
                                    {
                                        if (it != null && System.Runtime.InteropServices.Marshal.IsComObject(it))
                                            try { System.Runtime.InteropServices.Marshal.ReleaseComObject(it); } catch { }
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    if (itemsObj != null && System.Runtime.InteropServices.Marshal.IsComObject(itemsObj))
                        try { System.Runtime.InteropServices.Marshal.ReleaseComObject(itemsObj); } catch { }
                    if (ns != null && System.Runtime.InteropServices.Marshal.IsComObject(ns))
                        try { System.Runtime.InteropServices.Marshal.ReleaseComObject(ns); } catch { }
                    if (sh != null && System.Runtime.InteropServices.Marshal.IsComObject(sh))
                        try { System.Runtime.InteropServices.Marshal.ReleaseComObject(sh); } catch { }
                }

                lock (_lock)
                {
                    _startMenuApps = found;
                    _indexing = false;
                }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        public static List<SpotlightItem> GetStartMenuApps()
        {
            lock (_lock)
            {
                return _startMenuApps != null ? _startMenuApps : new List<SpotlightItem>();
            }
        }
    }

    public class SpotlightWindow : Window
    {
        private static readonly Regex _mathRx = new Regex(@"^[\d\s\+\-\*/\(\)\.]+$", RegexOptions.Compiled);
        private static readonly object _calcLock = new object();
        private static readonly DataTable _calcTable = new DataTable();

        private readonly AppsConfig _cfg;
        private readonly DockPrefs _prefs;
        private readonly Dictionary<string, BitmapSource> _icons;
        private readonly Action _onOpenSettings;
        private readonly Action _onOpenPower;
        private readonly Action _onPrefsSaved;

        private readonly TextBox _inputBox;
        private readonly TextBlock _placeholder;
        private readonly Border _resultsSep;
        private readonly StackPanel _resultsHost;
        private readonly Dictionary<string, Border> _enginePills = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
        private readonly TranslateTransform _slideTf;
        private readonly ScaleTransform _scaleTf;
        private readonly Brush _mainBr;
        private readonly Brush _subBr;
        private readonly Brush _subtleBg;
        private readonly Brush _selBg;
        private readonly Brush _selBorder;

        private readonly List<SpotlightItem> _sysCommands = new List<SpotlightItem>();
        private List<SpotlightItem> _currentItems = new List<SpotlightItem>();
        private readonly List<Border> _rowBorders = new List<Border>();
        private int _selectedIdx = 0;
        private int _fileSearchGen = 0;
        private readonly DispatcherTimer _fileDebounce;
        private bool _closing;

        public SpotlightWindow(
            AppsConfig cfg,
            DockPrefs prefs,
            Dictionary<string, BitmapSource> icons,
            Action onOpenSettings,
            Action onOpenPower,
            Action onPrefsSaved = null)
        {
            _cfg = cfg;
            _prefs = prefs;
            _icons = icons;
            _onOpenSettings = onOpenSettings;
            _onOpenPower = onOpenPower;
            _onPrefsSaved = onPrefsSaved;

            SpotlightIndex.WarmUpAsync();
            BuildSystemCommands();

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 644;
            SizeToContent = SizeToContent.Height;
            FontFamily = L10n.UiFont;

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            Left = Math.Round((sw - Width) * 0.5);
            Top = Math.Round(sh * 0.21);

            Color fTop, fBot, sTop, sBot, oLine, tMain, tSub, dotN;
            ThemePalette.GetGlassColors(prefs.Theme, Math.Max(0.94, prefs.GlassOpacity), out fTop, out fBot, out sTop, out sBot, out oLine, out tMain, out tSub, out dotN);
            bool isDark = (prefs.Theme == "dark");
            string spTheme = prefs.Theme ?? "light";
            Color spAccent = ThemePalette.GetAccentColor(spTheme);
            _mainBr = FrozenBrushCache.Get(tMain);
            _subBr = FrozenBrushCache.Get(tSub);
            _subtleBg = FrozenBrushCache.Get(isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(18, 15, 23, 42));
            _selBg = FrozenBrushCache.Get(Color.FromArgb((byte)(isDark ? 48 : 26), spAccent.R, spAccent.G, spAccent.B));
            _selBorder = FrozenBrushCache.Get(Color.FromArgb((byte)(isDark ? 88 : 56), spAccent.R, spAccent.G, spAccent.B));

            var host = new Grid
            {
                Margin = new Thickness(14),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };
            FluentMotion.BindFlyoutTransform(host, 0.5, 0.0, -10, out _scaleTf, out _slideTf);

            // Pure-GPU feathered shadow + real DWM Acrylic backdrop + Sequoia dual-stroke glass card
            host.Children.Add(new Rectangle { RadiusX = 28, RadiusY = 28, Margin = new Thickness(-8, -4, -8, -12), Fill = FrozenBrushCache.Get(Color.FromArgb(6, 15, 23, 42)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 25.5, RadiusY = 25.5, Margin = new Thickness(-5, -2, -5, -7), Fill = FrozenBrushCache.Get(Color.FromArgb(9, 15, 23, 42)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 23.5, RadiusY = 23.5, Margin = new Thickness(-2.2, -0.5, -2.2, -3.5), Fill = FrozenBrushCache.Get(Color.FromArgb(13, 15, 23, 42)), IsHitTestVisible = false });
            host.Children.Add(new Rectangle { RadiusX = 21.5, RadiusY = 21.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(oLine), StrokeThickness = 1.0, IsHitTestVisible = false });
            var spGlassBody = new Rectangle
            {
                RadiusX = 21, RadiusY = 21,
                Fill = new LinearGradientBrush(fTop, fBot, new Point(0, 0), new Point(0, 1)),
                Stroke = new LinearGradientBrush(sTop, sBot, new Point(0, 0), new Point(1, 1)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            };
            host.Children.Add(spGlassBody);
            DwmGlass.AttachToElement(spGlassBody, 21.0, spTheme, true);

            var stack = new StackPanel();

            // 1. Sleek Spotlight Search Input Row with integrated Google / Bing / Baidu icon switcher!
            var inputRow = new DockPanel { Margin = new Thickness(18, 11, 14, 11) };

            var searchGlyph = new TextBlock
            {
                Text = "\uE721",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 18,
                Foreground = FrozenBrushCache.Get(spAccent),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1, 13, 0)
            };
            DockPanel.SetDock(searchGlyph, Dock.Left);

            var rightStrip = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            DockPanel.SetDock(rightStrip, Dock.Right);

            // Integrated sleek pill holding [Google] [Bing] [Baidu] crisp icons right inside the search capsule!
            var engineDock = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(3, 3, 3, 3),
                Background = _subtleBg,
                VerticalAlignment = VerticalAlignment.Center
            };
            var engineRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            engineRow.Children.Add(BuildEngineIconPill("google", L10n.T("sp_eng_google"), "engine_google.png"));
            engineRow.Children.Add(BuildEngineIconPill("bing", L10n.T("sp_eng_bing"), "engine_bing.png"));
            engineRow.Children.Add(BuildEngineIconPill("baidu", L10n.T("sp_eng_baidu"), "engine_baidu.png"));
            engineDock.Child = engineRow;
            SyncEnginePills();

            var sepLine = new Border
            {
                Width = 1, Height = 18,
                Margin = new Thickness(8, 0, 8, 0),
                Background = FrozenBrushCache.Get(isDark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(26, 15, 23, 42)),
                VerticalAlignment = VerticalAlignment.Center
            };

            var escBadge = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(7, 3.5, 7, 3.5),
                Background = _subtleBg,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = "Esc", FontSize = 11, FontWeight = FontWeights.Medium, Foreground = _subBr }
            };
            FluentMotion.AttachHoverScale(escBadge, 1.06, 0.93);
            escBadge.MouseLeftButtonUp += (s, e) => CloseSmooth();

            rightStrip.Children.Add(engineDock);
            rightStrip.Children.Add(sepLine);
            rightStrip.Children.Add(escBadge);

            var inputGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
            _placeholder = new TextBlock
            {
                Text = L10n.T("sp_ph"),
                FontSize = 16,
                Foreground = _subBr,
                Opacity = 0.56,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _inputBox = new TextBox
            {
                FontSize = 16,
                Foreground = _mainBr,
                CaretBrush = FrozenBrushCache.Get(spAccent),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _inputBox.TextChanged += OnQueryChanged;
            inputGrid.Children.Add(_placeholder);
            inputGrid.Children.Add(_inputBox);

            inputRow.Children.Add(searchGlyph);
            inputRow.Children.Add(rightStrip);
            inputRow.Children.Add(inputGrid);
            stack.Children.Add(inputRow);

            // 2. Collapsible Divider + High-Density Results List (hidden when input is empty -> ultra-clean!)
            _resultsSep = new Border
            {
                Height = 1,
                Margin = new Thickness(16, 0, 16, 6),
                Background = FrozenBrushCache.Get(isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(20, 15, 23, 42)),
                Visibility = Visibility.Collapsed
            };
            stack.Children.Add(_resultsSep);

            _resultsHost = new StackPanel
            {
                Margin = new Thickness(10, 0, 10, 10),
                Visibility = Visibility.Collapsed
            };
            stack.Children.Add(_resultsHost);

            host.Children.Add(stack);
            Content = host;

            _fileDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(95) };
            _fileDebounce.Tick += (s, e) => { _fileDebounce.Stop(); RunAsyncFileSearch(_inputBox.Text); };
            Closed += (s, e) => _fileDebounce.Stop();

            PreviewKeyDown += OnSpotlightKeyDown;
            Deactivated += (s, e) => CloseSmooth();

            Loaded += (s, e) =>
            {
                FluentMotion.PlayFlyoutEnter(this, _scaleTf, _slideTf, -10, 180);
                Activate();
                _inputBox.Focus();
                Keyboard.Focus(_inputBox);
            };
        }

        private void BuildSystemCommands()
        {
            string iconDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons");
            Action<string, string, string, string, Color, Action> add = (title, sub, glyph, iconFile, col, act) =>
            {
                _sysCommands.Add(new SpotlightItem
                {
                    Title = title,
                    Subtitle = sub,
                    Tag = L10n.T("sp_tag_sys"),
                    Glyph = glyph,
                    IconPath = iconFile != null ? System.IO.Path.Combine(iconDir, iconFile) : null,
                    GlyphAccent = col,
                    Priority = 85,
                    CustomAction = act
                });
            };

            add(L10n.T("sp_cmd_bt"), L10n.T("sp_cmd_bt_sub"), "\uE702", null, Color.FromRgb(59, 130, 246), () => LaunchSafe("ms-settings:bluetooth"));
            add(L10n.T("sp_cmd_wifi"), L10n.T("sp_cmd_wifi_sub"), "\uE701", null, Color.FromRgb(14, 165, 233), () => LaunchSafe("ms-settings:network-wifi"));
            add(L10n.T("sp_cmd_disp"), L10n.T("sp_cmd_disp_sub"), "\uE7F4", null, Color.FromRgb(99, 102, 241), () => LaunchSafe("ms-settings:display"));
            add(L10n.T("sp_cmd_snd"), L10n.T("sp_cmd_snd_sub"), "\uE994", null, Color.FromRgb(20, 184, 166), () => LaunchSafe("ms-settings:sound"));
            add(L10n.T("sp_cmd_night"), L10n.T("sp_cmd_night_sub"), "\uE708", null, Color.FromRgb(245, 158, 11), () => LaunchSafe("ms-settings:nightlight"));
            add(L10n.T("sp_cmd_upd"), L10n.T("sp_cmd_upd_sub"), "\uE72C", null, Color.FromRgb(16, 185, 129), () => LaunchSafe("ms-settings:windowsupdate"));
            add(L10n.T("sp_cmd_pers"), L10n.T("sp_cmd_pers_sub"), "\uE771", null, Color.FromRgb(236, 72, 153), () => LaunchSafe("ms-settings:personalization"));
            add(L10n.T("sp_cmd_apps"), L10n.T("sp_cmd_apps_sub"), "\uE71D", null, Color.FromRgb(100, 116, 139), () => LaunchSafe("ms-settings:appsfeatures"));
            add(L10n.T("app_settings") + " (Settings)", L10n.T("sp_cmd_set_sub"), "\uE713", "settings.png", Color.FromRgb(100, 116, 139), () => LaunchSafe("ms-settings:"));
            add(L10n.T("app_controlpanel") + " (Control Panel)", L10n.T("sp_cmd_cp_sub"), "\uE713", "controlpanel.png", Color.FromRgb(14, 165, 233), () => LaunchSafe("control.exe"));
            add(L10n.T("app_taskmgr") + " (Task Manager)", L10n.T("sp_cmd_tm_sub"), "\uE9D9", "taskmgr.png", Color.FromRgb(16, 185, 129), () => LaunchSafe("taskmgr.exe"));
            add(L10n.T("app_customizer") + " (LucDock)", L10n.T("sp_cmd_mac_sub"), "\uE713", "customizer.png", Color.FromRgb(37, 99, 235), () => { if (_onOpenSettings != null) _onOpenSettings(); });
            add(L10n.T("dock_stash"), L10n.T("sp_cmd_stash_sub"), "\uE8B7", null, Color.FromRgb(245, 158, 11), () => LaunchSafe(Native.DesktopStashDir));
            add(L10n.T("sp_cmd_snip"), L10n.T("sp_cmd_snip_sub"), "\uE722", null, Color.FromRgb(20, 184, 166), () =>
            {
                Native.keybd_event(Native.VK_LWIN, 0, 0, UIntPtr.Zero);
                Native.keybd_event(0x10, 0, 0, UIntPtr.Zero);
                Native.keybd_event(0x53, 0, 0, UIntPtr.Zero);
                Native.keybd_event(0x53, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                Native.keybd_event(0x10, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                Native.keybd_event(Native.VK_LWIN, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
            });
            add(L10n.T("pwr_lock") + " (Lock)", L10n.T("sp_cmd_lock_sub"), "\uE72E", null, Color.FromRgb(71, 85, 105), () => DesktopHelpers.LockWorkStation());
            add(L10n.T("sp_cmd_pwr"), L10n.T("sp_cmd_pwr_sub"), "\uE7E8", null, Color.FromRgb(239, 68, 68), () => { if (_onOpenPower != null) _onOpenPower(); });
        }

        private void OnQueryChanged(object sender, TextChangedEventArgs e)
        {
            string q = (_inputBox.Text ?? "").Trim();
            _placeholder.Visibility = string.IsNullOrEmpty(_inputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            _fileDebounce.Stop();
            _fileSearchGen++;

            if (string.IsNullOrEmpty(q))
            {
                _currentItems.Clear();
                _resultsSep.Visibility = Visibility.Collapsed;
                _resultsHost.Visibility = Visibility.Collapsed;
                return;
            }

            var instant = ComputeInstantResults(q);
            RenderResults(instant);
            if (q.Length >= 2) _fileDebounce.Start();
        }

        private List<SpotlightItem> ComputeInstantResults(string rawQ)
        {
            string q = rawQ.Replace("'", "").Trim();
            if (string.IsNullOrEmpty(q)) q = rawQ;
            string ql = q.ToLowerInvariant();
            var list = new List<SpotlightItem>();

            // 1. Live Math Calculator (e.g. 128*45, (100+25)/5)
            if (q.Length >= 3 && _mathRx.IsMatch(q) && (q.Contains("+") || q.Contains("-") || q.Contains("*") || q.Contains("/")))
            {
                try
                {
                    object val;
                    lock (_calcLock) { val = _calcTable.Compute(q, ""); }
                    if (val != null)
                    {
                        string ans = Convert.ToDouble(val).ToString("0.######");
                        list.Add(new SpotlightItem
                        {
                            Title = "= " + ans,
                            Subtitle = L10n.F("sp_calc_sub", q),
                            Tag = L10n.T("sp_tag_calc"),
                            Glyph = "\uE8EF",
                            GlyphAccent = Color.FromRgb(16, 185, 129),
                            Priority = 200,
                            CustomAction = () => { try { Clipboard.SetText(ans); } catch { } }
                        });
                    }
                }
                catch { }
            }

            // 2. Direct URL detection
            if ((ql.StartsWith("http://") || ql.StartsWith("https://") || (ql.Contains(".") && !ql.Contains(" ") && ql.Length >= 4)) &&
                (ql.EndsWith(".com") || ql.EndsWith(".cn") || ql.EndsWith(".org") || ql.EndsWith(".net") || ql.EndsWith(".io") || ql.StartsWith("http")))
            {
                string url = ql.StartsWith("http") ? q : ("https://" + q);
                list.Add(new SpotlightItem
                {
                    Title = L10n.F("sp_open_url", url),
                    Subtitle = L10n.T("sp_open_browser"),
                    Tag = L10n.T("sp_tag_web"),
                    Glyph = "\uE774",
                    GlyphAccent = Color.FromRgb(14, 165, 233),
                    Priority = 150,
                    CustomAction = () => LaunchSafe(url)
                });
            }

            // 3. Dock & Launchpad Apps (Instant!)
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in _cfg.Dock.Concat(_cfg.Apps))
            {
                if (app == null || string.IsNullOrEmpty(app.Name) || !seenNames.Add(app.Name)) continue;
                string locName = L10n.LocalizeAppName(app.Name);
                string locCat = string.IsNullOrEmpty(app.Category) ? L10n.T("cat_common") : L10n.LocalizeCategory(app.Category);
                int score = Math.Max(MatchScore(app.Name, app.Category, ql), MatchScore(locName, locCat, ql));
                if (score > 0)
                {
                    var cap = app;
                    list.Add(new SpotlightItem
                    {
                        Title = locName,
                        Subtitle = locCat,
                        Tag = L10n.T("sp_tag_app"),
                        LaunchPath = app.Path,
                        IconPath = app.Icon,
                        Priority = 110 + score,
                        CustomAction = (app.Path != null && (app.Path.Equals("lucdock:settings", StringComparison.OrdinalIgnoreCase) || app.Path.Equals("macdock:settings", StringComparison.OrdinalIgnoreCase)))
                            ? (Action)(() => { if (_onOpenSettings != null) _onOpenSettings(); })
                            : null
                    });
                }
            }

            // 4. System Commands & Settings
            foreach (var cmd in _sysCommands)
            {
                int score = MatchScore(cmd.Title, cmd.Subtitle, ql);
                if (score > 0)
                {
                    list.Add(new SpotlightItem
                    {
                        Title = cmd.Title,
                        Subtitle = cmd.Subtitle,
                        Tag = cmd.Tag,
                        Glyph = cmd.Glyph,
                        IconPath = cmd.IconPath,
                        GlyphAccent = cmd.GlyphAccent,
                        Priority = 95 + score,
                        CustomAction = cmd.CustomAction
                    });
                }
            }

            // 5. Full Windows Start Menu Apps
            foreach (var sm in SpotlightIndex.GetStartMenuApps())
            {
                if (!seenNames.Add(sm.Title)) continue;
                int score = MatchScore(sm.Title, "", ql);
                if (score > 0)
                {
                    list.Add(new SpotlightItem
                    {
                        Title = sm.Title,
                        Subtitle = L10n.T(sm.Subtitle),
                        Tag = L10n.T(sm.Tag),
                        LaunchPath = sm.LaunchPath,
                        Priority = 80 + score
                    });
                }
            }

            var top = list.OrderByDescending(x => x.Priority).ThenBy(x => x.Title.Length).Take(6).ToList();

            // 6. Always append crisp Everything full-disk deep search + Web search fallbacks
            string evExe = Native.ResolveMediaAppPath("everything");
            if (!string.IsNullOrEmpty(evExe) && File.Exists(evExe))
            {
                string capQ = q;
                top.Add(new SpotlightItem
                {
                    Title = L10n.F("sp_ev_title", q),
                    Subtitle = L10n.T("sp_ev_sub"),
                    Tag = L10n.T("sp_tag_all"),
                    LaunchPath = evExe,
                    Glyph = "\uE721",
                    GlyphAccent = Color.FromRgb(249, 115, 22),
                    Priority = 10,
                    CustomAction = () =>
                    {
                        try { Process.Start(new ProcessStartInfo(evExe, "-s \"" + capQ.Replace("\"", "") + "\"") { UseShellExecute = true }); } catch { }
                    }
                });
            }

            string capWeb = q;
            string activeEng = (_prefs.SearchEngine ?? "google").ToLowerInvariant();
            string webQuery = capWeb;
            // Support quick inline prefix: "g xxx" -> Google, "b xxx" -> Bing, "bd xxx" -> Baidu
            if (ql.StartsWith("g ") && capWeb.Length > 2) { activeEng = "google"; webQuery = capWeb.Substring(2).Trim(); }
            else if (ql.StartsWith("bd ") && capWeb.Length > 3) { activeEng = "baidu"; webQuery = capWeb.Substring(3).Trim(); }
            else if (ql.StartsWith("b ") && capWeb.Length > 2) { activeEng = "bing"; webQuery = capWeb.Substring(2).Trim(); }

            string engName = GetEngineDisplayName(activeEng);
            string searchUrl = BuildSearchUrl(activeEng, webQuery);
            string engIconFile = activeEng == "bing" ? "engine_bing.png" : (activeEng == "baidu" ? "engine_baidu.png" : "engine_google.png");
            string engIconPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons", engIconFile);
            Color engCol = activeEng == "google" ? Color.FromRgb(66, 133, 244) : (activeEng == "baidu" ? Color.FromRgb(41, 50, 225) : Color.FromRgb(14, 165, 233));

            top.Add(new SpotlightItem
            {
                Title = L10n.F("sp_web_fmt", engName, webQuery),
                Subtitle = L10n.T("sp_open_browser"),
                Tag = engName,
                IconPath = engIconPath,
                Glyph = "\uE774",
                GlyphAccent = engCol,
                Priority = (ql.StartsWith("g ") || ql.StartsWith("bd ") || ql.StartsWith("b ")) ? 190 : 5,
                CustomAction = () => LaunchSafe(searchUrl)
            });

            if (ql.StartsWith("g ") || ql.StartsWith("bd ") || ql.StartsWith("b "))
                top = top.OrderByDescending(x => x.Priority).ToList();

            return top;
        }

        private static string GetEngineDisplayName(string key)
        {
            if (key == "bing") return L10n.T("eng_bing");
            if (key == "baidu") return L10n.T("eng_baidu");
            return "Google";
        }

        private static string BuildSearchUrl(string key, string query)
        {
            string enc = Uri.EscapeDataString(query ?? "");
            if (key == "bing") return "https://www.bing.com/search?q=" + enc;
            if (key == "baidu") return "https://www.baidu.com/s?wd=" + enc;
            return "https://www.google.com/search?q=" + enc;
        }

        private Border BuildEngineIconPill(string key, string tooltipText, string iconFile)
        {
            string p = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons", iconFile);
            UIElement child = null;
            if (File.Exists(p))
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(p, UriKind.Absolute); bi.EndInit(); bi.Freeze();
                    var img = new Image { Source = bi, Width = 17, Height = 17, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    child = img;
                }
                catch { }
            }
            if (child == null)
                child = new TextBlock { Text = key.Substring(0, 1).ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.Bold, Foreground = _mainBr, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            var b = new Border
            {
                Width = 28, Height = 26,
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(1, 0, 1, 0),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = child
            };
            FluentMotion.AttachHoverScale(b, 1.10, 0.92);
            b.MouseEnter += (s, e) =>
            {
                if (!key.Equals(_prefs.SearchEngine ?? "google", StringComparison.OrdinalIgnoreCase))
                    b.Opacity = 0.85;
            };
            b.MouseLeave += (s, e) => SyncEnginePills();
            b.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                string cur = (_prefs.SearchEngine ?? "google").ToLowerInvariant();
                string q = (_inputBox.Text ?? "").Replace("'", "").Trim();
                if (cur == key && !string.IsNullOrEmpty(q))
                {
                    // Already selected + query present -> launch web search immediately!
                    CloseSmooth();
                    LaunchSafe(BuildSearchUrl(key, q));
                    return;
                }
                _prefs.SearchEngine = key;
                if (_onPrefsSaved != null) _onPrefsSaved();
                SyncEnginePills();
                if (!string.IsNullOrEmpty(q))
                    RenderResults(ComputeInstantResults(q));
                _inputBox.Focus();
            };
            _enginePills[key] = b;
            return b;
        }

        private void SyncEnginePills()
        {
            string cur = (_prefs.SearchEngine ?? "google").ToLowerInvariant();
            bool isDark = (_prefs.Theme == "dark");
            foreach (var kv in _enginePills)
            {
                bool active = (kv.Key == cur);
                kv.Value.Background = active
                    ? FrozenBrushCache.Get(isDark ? Color.FromArgb(65, 255, 255, 255) : Color.FromArgb(245, 255, 255, 255))
                    : Brushes.Transparent;
                kv.Value.BorderBrush = active
                    ? FrozenBrushCache.Get(isDark ? Color.FromArgb(85, 255, 255, 255) : Color.FromArgb(32, 15, 23, 42))
                    : Brushes.Transparent;
                kv.Value.Opacity = active ? 1.0 : 0.44;
            }
        }

        private void RunAsyncFileSearch(string rawQuery)
        {
            string q = (rawQuery ?? "").Replace("'", "").Trim();
            if (q.Length < 2) return;
            string ql = q.ToLowerInvariant();
            int gen = _fileSearchGen;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                var fileMatches = new List<SpotlightItem>();
                string[] roots =
                {
                    Native.DesktopStashDir,
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
                };

                foreach (var root in roots)
                {
                    if (gen != _fileSearchGen) return;
                    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                    SearchDirShallow(root, ql, 2, fileMatches, () => gen != _fileSearchGen);
                    if (fileMatches.Count >= 4) break;
                }

                if (gen != _fileSearchGen || fileMatches.Count == 0) return;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (gen != _fileSearchGen) return;
                    var merged = new List<SpotlightItem>();
                    // Keep top instant apps/system items first, insert local files right before Everything/Web fallbacks!
                    var primaries = _currentItems.Where(x => x.Priority > 20).Take(4).ToList();
                    var fallbacks = _currentItems.Where(x => x.Priority <= 20).ToList();
                    merged.AddRange(primaries);
                    foreach (var fm in fileMatches.Take(2))
                    {
                        if (!merged.Any(x => string.Equals(x.LaunchPath, fm.LaunchPath, StringComparison.OrdinalIgnoreCase)))
                            merged.Add(fm);
                    }
                    merged.AddRange(fallbacks);
                    RenderResults(merged.Take(8).ToList());
                }));
            });
        }

        private static void SearchDirShallow(string dir, string ql, int depth, List<SpotlightItem> results, Func<bool> cancelled)
        {
            if (depth < 0 || results.Count >= 4 || cancelled()) return;
            try
            {
                foreach (var f in Directory.GetFiles(dir))
                {
                    if (cancelled() || results.Count >= 4) return;
                    string name = System.IO.Path.GetFileName(f);
                    if (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.ToLowerInvariant().Contains(ql))
                    {
                        results.Add(new SpotlightItem
                        {
                            Title = name,
                            Subtitle = dir,
                            Tag = L10n.T("sp_tag_file"),
                            LaunchPath = f,
                            IsFile = true,
                            Priority = 55
                        });
                    }
                }
                if (depth > 0)
                {
                    foreach (var sub in Directory.GetDirectories(dir))
                    {
                        if (cancelled() || results.Count >= 4) return;
                        string dName = System.IO.Path.GetFileName(sub);
                        if (dName.StartsWith(".") || dName.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue;
                        if (dName.ToLowerInvariant().Contains(ql))
                        {
                            results.Add(new SpotlightItem
                            {
                                Title = dName,
                                Subtitle = sub,
                                Tag = L10n.T("sp_tag_folder"),
                                LaunchPath = sub,
                                Glyph = "\uE8B7",
                                GlyphAccent = Color.FromRgb(245, 158, 11),
                                IsFile = true,
                                Priority = 58
                            });
                        }
                        SearchDirShallow(sub, ql, depth - 1, results, cancelled);
                    }
                }
            }
            catch { }
        }

        private static int MatchScore(string title, string sub, string ql)
        {
            string tl = (title ?? "").ToLowerInvariant();
            string sl = (sub ?? "").ToLowerInvariant();
            if (tl == ql) return 50;
            if (tl.StartsWith(ql)) return 35;
            if (tl.Contains(ql)) return 22;
            if (sl.Contains(ql)) return 10;
            return 0;
        }

        private void RenderResults(List<SpotlightItem> items)
        {
            _currentItems = items;
            _resultsHost.Children.Clear();
            _rowBorders.Clear();
            _selectedIdx = items.Count > 0 ? 0 : -1;

            bool hasAny = items.Count > 0;
            _resultsSep.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;
            _resultsHost.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;

            for (int i = 0; i < items.Count; i++)
            {
                int idx = i;
                var item = items[i];
                var row = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(10, 7.5, 10, 7.5),
                    Margin = new Thickness(0, 1, 0, 1),
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };

                var dp = new DockPanel();

                // Right tag badge
                var tagPill = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2.5, 7, 2.5),
                    Background = _subtleBg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = item.Tag, FontSize = 10.5, Foreground = _subBr }
                };
                DockPanel.SetDock(tagPill, Dock.Right);
                dp.Children.Add(tagPill);

                // Left icon (28x28)
                UIElement iconEl = BuildItemIcon(item);
                DockPanel.SetDock(iconEl, Dock.Left);
                dp.Children.Add(iconEl);

                // Center title + subtitle
                var txtCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 10, 0) };
                txtCol.Children.Add(new TextBlock
                {
                    Text = item.Title,
                    FontSize = 13.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = _mainBr,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (!string.IsNullOrEmpty(item.Subtitle))
                {
                    txtCol.Children.Add(new TextBlock
                    {
                        Text = item.Subtitle,
                        FontSize = 11,
                        Foreground = _subBr,
                        Opacity = 0.78,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 1.5, 0, 0)
                    });
                }
                dp.Children.Add(txtCol);

                row.Child = dp;
                row.MouseEnter += (s, e) => { _selectedIdx = idx; UpdateSelectionVisuals(); };
                row.MouseLeftButtonUp += (s, e) => { _selectedIdx = idx; ExecuteSelected(false); };

                _rowBorders.Add(row);
                _resultsHost.Children.Add(row);
            }

            UpdateSelectionVisuals();
        }

        private UIElement BuildItemIcon(SpotlightItem item)
        {
            BitmapSource bmp = null;
            if (!string.IsNullOrEmpty(item.LaunchPath) && _icons.TryGetValue(item.LaunchPath, out bmp) && bmp != null)
            {
                // Cached instant app icon
            }
            else if (!string.IsNullOrEmpty(item.IconPath) && File.Exists(item.IconPath))
            {
                bmp = Native.LoadIconForApp(new AppEntry { Name = item.Title, Path = item.LaunchPath ?? item.IconPath, Icon = item.IconPath }, 64);
            }
            else
            {
                string builtin = Native.GetBuiltinSystemIconFile(item.Title, item.LaunchPath);
                if (!string.IsNullOrEmpty(builtin))
                {
                    string fullB = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons", builtin);
                    if (File.Exists(fullB))
                        bmp = Native.LoadIconForApp(new AppEntry { Name = item.Title, Path = item.LaunchPath ?? fullB, Icon = fullB }, 64);
                }
                if (bmp == null && !string.IsNullOrEmpty(item.LaunchPath) && (File.Exists(item.LaunchPath) || item.LaunchPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) && string.IsNullOrEmpty(item.Glyph))
                    bmp = Native.LoadIconForApp(new AppEntry { Name = item.Title, Path = item.LaunchPath }, 64);
            }

            if (bmp != null)
            {
                var img = new Image { Source = bmp, Width = 28, Height = 28, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                return img;
            }

            Color c = item.GlyphAccent.A > 0 ? item.GlyphAccent : Color.FromRgb(37, 99, 235);
            return new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(8),
                Background = FrozenBrushCache.Get(Color.FromArgb(26, c.R, c.G, c.B)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = string.IsNullOrEmpty(item.Glyph) ? "\uE7C3" : item.Glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13.5,
                    Foreground = FrozenBrushCache.Get(c),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        private void UpdateSelectionVisuals()
        {
            for (int i = 0; i < _rowBorders.Count; i++)
            {
                bool sel = (i == _selectedIdx);
                _rowBorders[i].Background = sel ? _selBg : Brushes.Transparent;
                _rowBorders[i].BorderBrush = sel ? _selBorder : Brushes.Transparent;
            }
        }

        private void OnSpotlightKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseSmooth();
            }
            else if ((e.Key == Key.Down || (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)) && _currentItems.Count > 0)
            {
                e.Handled = true;
                _selectedIdx = (_selectedIdx + 1) % _currentItems.Count;
                UpdateSelectionVisuals();
            }
            else if ((e.Key == Key.Up || (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)) && _currentItems.Count > 0)
            {
                e.Handled = true;
                _selectedIdx = (_selectedIdx - 1 + _currentItems.Count) % _currentItems.Count;
                UpdateSelectionVisuals();
            }
            else if (e.Key == Key.Enter && _currentItems.Count > 0)
            {
                e.Handled = true;
                bool openFolder = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                ExecuteSelected(openFolder);
            }
        }

        private void ExecuteSelected(bool openFolder)
        {
            if (_selectedIdx < 0 || _selectedIdx >= _currentItems.Count) return;
            var item = _currentItems[_selectedIdx];
            CloseSmooth();

            if (openFolder && item.IsFile && !string.IsNullOrEmpty(item.LaunchPath))
            {
                try { Process.Start("explorer.exe", "/select,\"" + item.LaunchPath + "\""); } catch { }
                return;
            }

            if (item.CustomAction != null)
            {
                item.CustomAction();
                return;
            }

            if (!string.IsNullOrEmpty(item.LaunchPath))
                LaunchSafe(item.LaunchPath);
        }

        private static void LaunchSafe(string target)
        {
            try
            {
                if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    Process.Start("explorer.exe", target);
                else
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch { }
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            _fileDebounce.Stop();
            FluentMotion.PlayFlyoutExit(this, _scaleTf, _slideTf, -6, () => { try { Close(); } catch { } });
        }
    }
}
