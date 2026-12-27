using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace LucDockApp
{
    public class WidgetModuleState
    {
        public string Id { get; set; }      // "clock", "pomodoro", "todo", "music", "lyrics", "countdown", "stats"
        public string GroupId { get; set; } // "main" or "solo_<id>" / custom cluster id
        public int Order { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Scale { get; set; }   // 0 = inherit global WidgetScale; else 0.78..1.40
    }

    public class DockPrefs
    {
        public int PrefsVersion { get; set; }
        public string TaskbarMode { get; set; }
        public string ShellMode { get; set; }
        public string Theme { get; set; }
        public double IconSize { get; set; }
        public double MaxScale { get; set; }
        public double GlassOpacity { get; set; }
        public double CornerRadius { get; set; }
        public double BottomMargin { get; set; }
        public bool SmartAutoHide { get; set; }
        public bool ShowDynamicApps { get; set; }
        public bool ShowLaunchpadLabels { get; set; }
        public bool ShowTopBarStats { get; set; }
        public string ActiveWidget { get; set; }

        // Native Interactive Desktop Widgets preferences (v2+)
        public double WidgetX { get; set; }
        public double WidgetY { get; set; }
        public string WidgetFont { get; set; }
        public string WidgetStyle { get; set; }
        public double WidgetScale { get; set; }
        public string WidgetClockStyle { get; set; }
        public bool WidgetShowClock { get; set; }
        public bool WidgetShowGreeting { get; set; }
        public bool WidgetShowDate { get; set; }
        public bool WidgetShowSeconds { get; set; }
        public bool WidgetShowPomodoro { get; set; }
        public bool WidgetShowTodo { get; set; }
        public bool WidgetShowMusic { get; set; }
        public bool WidgetShowCountdown { get; set; }
        public bool WidgetShowStats { get; set; }
        public bool WidgetShowWeather { get; set; }
        public bool WidgetWeatherAutoDetect { get; set; }
        public string WidgetWeatherCity { get; set; }
        public string CountdownTitle { get; set; }
        public string CountdownDate { get; set; }

        // Music & Live Synced Lyrics customization (v4+)
        public string WidgetMusicVisual { get; set; }   // "album_art", "vinyl", "app_icon", "minimal"
        public string WidgetMusicInfoMode { get; set; } // "artist_source", "artist_album", "title_only"
        public bool WidgetMusicShowProgress { get; set; }
        public bool WidgetMusicAutoHideIdle { get; set; }

        public bool WidgetShowLyrics { get; set; }
        public bool WidgetLyricsShowTrans { get; set; }
        public bool WidgetLyricsShowRoma { get; set; }
        public string WidgetLyricsStyle { get; set; }   // "card", "floating"
        public int WidgetLyricsLines { get; set; }      // 3 or 1
        public string WidgetLyricsFont { get; set; }
        public double WidgetLyricsFontSize { get; set; }

        // Independent Clock Typography Sizes (v5+) & Spotlight Search Engine
        public double WidgetClockTimeSize { get; set; } // 40..96 px
        public double WidgetClockSubSize { get; set; }  // 10..22 px
        public string SearchEngine { get; set; }        // "google", "bing", "baidu"
        public bool WidgetShowVisualizer { get; set; }
        public string WidgetVisualizerStyle { get; set; } // "mirror", "bars", "wave"
        public double WidgetVisualizerGain { get; set; }  // 0.5..1.8
        public double WidgetVisualizerWidth { get; set; } // 180..960 px
        public double WidgetVisualizerHeight { get; set; } // 36..140 px
        public bool MinimizeStartupWindows { get; set; }  // v7+: auto-minimize all boot startup windows for 50s after logon!

        // Desktop File Zone ("桌面文件专区", v8+)
        public bool ShelfEnabled { get; set; }
        public double ShelfX { get; set; }            // -1 = auto right-top
        public double ShelfY { get; set; }            // default 44
        public string ShelfStyle { get; set; }        // "glass", "ambient", "frameless"
        public int ShelfColumns { get; set; }         // 2..6
        public double ShelfTileSize { get; set; }     // 68..124 px
        public double ShelfMaxHeight { get; set; }    // 220..760 px
        public string ShelfSortBy { get; set; }       // "recent", "type", "name", "size"
        public bool ShelfHideImageLabels { get; set; }
        public bool ShelfHideExtensions { get; set; }
        public bool ShelfHideShortcuts { get; set; }
        public bool ShelfHideStashFolder { get; set; }
        public bool ShelfCollapsed { get; set; }
        public bool ShelfShowCategoryBar { get; set; }
        public bool ShelfSingleClickOpen { get; set; }
        public string ShelfCustomPath { get; set; }

        // Date, Chinese Lunar & Festivals customization (v9+)
        public string WidgetDateFormat { get; set; }     // "standard", "slash", "dot", "english"
        public bool WidgetShowLunar { get; set; }
        public bool WidgetShowFestivals { get; set; }
        public bool WidgetShowNextFestival { get; set; }
        public bool CalendarShowLunar { get; set; }
        public bool CalendarShowFestivals { get; set; }
        public string Language { get; set; }

        // Modular Desktop Widgets (v10+: independent detach, phone-style magnetic fusion & per-widget sizes)
        public List<WidgetModuleState> WidgetModules { get; set; }

        public static readonly string[] AllWidgetModuleIds = new[]
        {
            "clock", "weather", "pomodoro", "todo", "music", "lyrics", "countdown", "stats"
        };

        public WidgetModuleState GetOrCreateModuleState(string id)
        {
            if (WidgetModules == null) WidgetModules = new List<WidgetModuleState>();
            for (int i = 0; i < WidgetModules.Count; i++)
            {
                var m = WidgetModules[i];
                if (m != null && string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(m.GroupId)) m.GroupId = "main";
                    return m;
                }
            }
            int idx = Array.IndexOf(AllWidgetModuleIds, id);
            var created = new WidgetModuleState
            {
                Id = id,
                GroupId = "main",
                Order = idx >= 0 ? idx : WidgetModules.Count,
                X = WidgetX > 0 ? WidgetX : 48,
                Y = WidgetY > 0 ? WidgetY : 44,
                Scale = 0.0
            };
            WidgetModules.Add(created);
            return created;
        }

        public double ResolveModuleScale(string id)
        {
            var st = GetOrCreateModuleState(id);
            double raw = (st != null && st.Scale >= 0.70 && st.Scale <= 1.45) ? st.Scale : WidgetScale;
            return Math.Max(0.75, Math.Min(1.42, raw));
        }

        public static DockPrefs CreateDefault()
        {
            return new DockPrefs
            {
                PrefsVersion = 11,
                Language = "auto",
                TaskbarMode = "hidden",
                ShellMode = "dockbar",
                Theme = "light",
                IconSize = 46,
                MaxScale = 1.50,
                GlassOpacity = 0.88,
                CornerRadius = 24,
                BottomMargin = 14,
                SmartAutoHide = true,
                ShowDynamicApps = true,
                ShowLaunchpadLabels = false,
                ShowTopBarStats = true,
                ActiveWidget = "off",

                WidgetX = 48,
                WidgetY = 44,
                WidgetFont = "Century Gothic",
                WidgetStyle = "borderless_white",
                WidgetScale = 1.0,
                WidgetClockStyle = "digital",
                WidgetShowClock = true,
                WidgetShowGreeting = true,
                WidgetShowDate = true,
                WidgetShowSeconds = false,
                WidgetShowPomodoro = false,
                WidgetShowTodo = true,
                WidgetShowMusic = true,
                WidgetShowCountdown = false,
                WidgetShowStats = false,
                WidgetShowWeather = false,
                WidgetWeatherAutoDetect = true,
                WidgetWeatherCity = "",
                CountdownTitle = L10n.T("w_cd_default_title"),
                CountdownDate = "2027-01-01",

                WidgetMusicVisual = "album_art",
                WidgetMusicInfoMode = "artist_source",
                WidgetMusicShowProgress = true,
                WidgetMusicAutoHideIdle = false,

                WidgetShowLyrics = true,
                WidgetLyricsShowTrans = true,
                WidgetLyricsShowRoma = false,
                WidgetLyricsStyle = "card",
                WidgetLyricsLines = 3,
                WidgetLyricsFont = "DengXian",
                WidgetLyricsFontSize = 14.5,

                WidgetClockTimeSize = 64.0,
                WidgetClockSubSize = 13.5,
                SearchEngine = "google",
                WidgetShowVisualizer = true,
                WidgetVisualizerStyle = "mirror",
                WidgetVisualizerGain = 1.0,
                WidgetVisualizerWidth = 360.0,
                WidgetVisualizerHeight = 64.0,
                MinimizeStartupWindows = false,

                ShelfEnabled = true,
                ShelfX = -1,
                ShelfY = 44,
                ShelfStyle = "glass",
                ShelfColumns = 4,
                ShelfTileSize = 90.0,
                ShelfMaxHeight = 460.0,
                ShelfSortBy = "recent",
                ShelfHideImageLabels = true,
                ShelfHideExtensions = true,
                ShelfHideShortcuts = true,
                ShelfHideStashFolder = false,
                ShelfCollapsed = false,
                ShelfShowCategoryBar = true,
                ShelfSingleClickOpen = true,
                ShelfCustomPath = "",

                WidgetDateFormat = "standard",
                WidgetShowLunar = true,
                WidgetShowFestivals = true,
                WidgetShowNextFestival = true,
                CalendarShowLunar = true,
                CalendarShowFestivals = true,
                WidgetModules = new List<WidgetModuleState>()
            };
        }

        private static bool IsBadDouble(double v, double min, double max)
        {
            return double.IsNaN(v) || double.IsInfinity(v) || v < min || v > max;
        }

        public static DockPrefs Load(string path)
        {
            var d = CreateDefault();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return d;
            try
            {
                var ser = new JavaScriptSerializer();
                var loaded = ser.Deserialize<DockPrefs>(File.ReadAllText(path, Encoding.UTF8));
                if (loaded == null) return d;
                if (string.IsNullOrEmpty(loaded.TaskbarMode)) loaded.TaskbarMode = d.TaskbarMode;
                if (string.IsNullOrEmpty(loaded.Language)) loaded.Language = d.Language;
                if (string.IsNullOrEmpty(loaded.ShellMode)) loaded.ShellMode = d.ShellMode;
                if (string.IsNullOrEmpty(loaded.Theme)) loaded.Theme = d.Theme;
                if (IsBadDouble(loaded.IconSize, 34, 64)) loaded.IconSize = d.IconSize;
                if (IsBadDouble(loaded.MaxScale, 1.0, 1.8)) loaded.MaxScale = d.MaxScale;
                if (IsBadDouble(loaded.GlassOpacity, 0.35, 1.0)) loaded.GlassOpacity = d.GlassOpacity;
                if (IsBadDouble(loaded.CornerRadius, 8, 30)) loaded.CornerRadius = d.CornerRadius;
                if (IsBadDouble(loaded.BottomMargin, 4, 36)) loaded.BottomMargin = d.BottomMargin;
                if (string.IsNullOrEmpty(loaded.ActiveWidget)) loaded.ActiveWidget = d.ActiveWidget;

                // Sequential non-skipping migration chain (v0/v1 -> v9)
                if (loaded.PrefsVersion < 2)
                {
                    loaded.WidgetX = d.WidgetX;
                    loaded.WidgetY = d.WidgetY;
                    loaded.WidgetFont = d.WidgetFont;
                    loaded.WidgetStyle = d.WidgetStyle;
                    loaded.WidgetScale = d.WidgetScale;
                    loaded.WidgetClockStyle = d.WidgetClockStyle;
                    loaded.WidgetShowClock = d.WidgetShowClock;
                    loaded.WidgetShowGreeting = d.WidgetShowGreeting;
                    loaded.WidgetShowDate = d.WidgetShowDate;
                    loaded.WidgetShowSeconds = d.WidgetShowSeconds;
                    loaded.WidgetShowPomodoro = d.WidgetShowPomodoro;
                    loaded.WidgetShowTodo = d.WidgetShowTodo;
                    loaded.WidgetShowMusic = d.WidgetShowMusic;
                    loaded.WidgetShowCountdown = d.WidgetShowCountdown;
                    loaded.WidgetShowStats = d.WidgetShowStats;
                    loaded.CountdownTitle = d.CountdownTitle;
                    loaded.CountdownDate = d.CountdownDate;
                    loaded.ActiveWidget = "off";
                    loaded.PrefsVersion = 2;
                }
                else
                {
                    if (string.IsNullOrEmpty(loaded.WidgetFont)) loaded.WidgetFont = d.WidgetFont;
                    if (string.IsNullOrEmpty(loaded.WidgetStyle)) loaded.WidgetStyle = d.WidgetStyle;
                    if (string.IsNullOrEmpty(loaded.WidgetClockStyle)) loaded.WidgetClockStyle = d.WidgetClockStyle;
                    if (IsBadDouble(loaded.WidgetScale, 0.70, 1.40)) loaded.WidgetScale = d.WidgetScale;
                    if (string.IsNullOrEmpty(loaded.CountdownTitle)) loaded.CountdownTitle = d.CountdownTitle;
                    if (string.IsNullOrEmpty(loaded.CountdownDate)) loaded.CountdownDate = d.CountdownDate;
                    if (double.IsNaN(loaded.WidgetX) || double.IsInfinity(loaded.WidgetX)) loaded.WidgetX = d.WidgetX;
                    if (double.IsNaN(loaded.WidgetY) || double.IsInfinity(loaded.WidgetY)) loaded.WidgetY = d.WidgetY;
                }

                if (loaded.PrefsVersion < 3)
                {
                    loaded.WidgetMusicVisual = d.WidgetMusicVisual;
                    loaded.WidgetMusicInfoMode = d.WidgetMusicInfoMode;
                    loaded.WidgetMusicShowProgress = d.WidgetMusicShowProgress;
                    loaded.WidgetMusicAutoHideIdle = d.WidgetMusicAutoHideIdle;
                    loaded.PrefsVersion = 3;
                }
                else
                {
                    if (string.IsNullOrEmpty(loaded.WidgetMusicVisual)) loaded.WidgetMusicVisual = d.WidgetMusicVisual;
                    if (string.IsNullOrEmpty(loaded.WidgetMusicInfoMode)) loaded.WidgetMusicInfoMode = d.WidgetMusicInfoMode;
                }

                if (loaded.PrefsVersion < 4)
                {
                    loaded.WidgetShowLyrics = d.WidgetShowLyrics;
                    loaded.WidgetLyricsShowTrans = d.WidgetLyricsShowTrans;
                    loaded.WidgetLyricsShowRoma = d.WidgetLyricsShowRoma;
                    loaded.WidgetLyricsStyle = d.WidgetLyricsStyle;
                    loaded.WidgetLyricsLines = d.WidgetLyricsLines;
                    loaded.WidgetLyricsFont = d.WidgetLyricsFont;
                    loaded.WidgetLyricsFontSize = d.WidgetLyricsFontSize;
                    loaded.PrefsVersion = 4;
                }
                else
                {
                    if (string.IsNullOrEmpty(loaded.WidgetLyricsStyle)) loaded.WidgetLyricsStyle = d.WidgetLyricsStyle;
                    if (loaded.WidgetLyricsLines != 1 && loaded.WidgetLyricsLines != 3) loaded.WidgetLyricsLines = d.WidgetLyricsLines;
                    if (string.IsNullOrEmpty(loaded.WidgetLyricsFont)) loaded.WidgetLyricsFont = d.WidgetLyricsFont;
                    if (IsBadDouble(loaded.WidgetLyricsFontSize, 11, 22)) loaded.WidgetLyricsFontSize = d.WidgetLyricsFontSize;
                }

                if (loaded.PrefsVersion < 5)
                {
                    loaded.WidgetClockTimeSize = d.WidgetClockTimeSize;
                    loaded.WidgetClockSubSize = d.WidgetClockSubSize;
                    loaded.PrefsVersion = 5;
                }
                else
                {
                    if (IsBadDouble(loaded.WidgetClockTimeSize, 38, 100)) loaded.WidgetClockTimeSize = d.WidgetClockTimeSize;
                    if (IsBadDouble(loaded.WidgetClockSubSize, 9, 24)) loaded.WidgetClockSubSize = d.WidgetClockSubSize;
                }

                if (string.IsNullOrEmpty(loaded.SearchEngine)) loaded.SearchEngine = d.SearchEngine;

                if (loaded.PrefsVersion < 6)
                {
                    loaded.WidgetShowVisualizer = d.WidgetShowVisualizer;
                    loaded.WidgetVisualizerStyle = d.WidgetVisualizerStyle;
                    loaded.WidgetVisualizerGain = d.WidgetVisualizerGain;
                    loaded.WidgetVisualizerWidth = d.WidgetVisualizerWidth;
                    loaded.WidgetVisualizerHeight = d.WidgetVisualizerHeight;
                    loaded.PrefsVersion = 6;
                }
                else
                {
                    if (string.IsNullOrEmpty(loaded.WidgetVisualizerStyle)) loaded.WidgetVisualizerStyle = d.WidgetVisualizerStyle;
                    if (IsBadDouble(loaded.WidgetVisualizerGain, 0.4, 2.0)) loaded.WidgetVisualizerGain = d.WidgetVisualizerGain;
                    if (IsBadDouble(loaded.WidgetVisualizerWidth, 160, 1000)) loaded.WidgetVisualizerWidth = d.WidgetVisualizerWidth;
                    if (IsBadDouble(loaded.WidgetVisualizerHeight, 32, 160)) loaded.WidgetVisualizerHeight = d.WidgetVisualizerHeight;
                }

                if (loaded.PrefsVersion < 7)
                {
                    loaded.MinimizeStartupWindows = true;
                    loaded.PrefsVersion = 7;
                }

                if (loaded.PrefsVersion < 8)
                {
                    loaded.ShelfEnabled = d.ShelfEnabled;
                    loaded.ShelfX = d.ShelfX;
                    loaded.ShelfY = d.ShelfY;
                    loaded.ShelfStyle = d.ShelfStyle;
                    loaded.ShelfColumns = d.ShelfColumns;
                    loaded.ShelfTileSize = d.ShelfTileSize;
                    loaded.ShelfMaxHeight = d.ShelfMaxHeight;
                    loaded.ShelfSortBy = d.ShelfSortBy;
                    loaded.ShelfHideImageLabels = d.ShelfHideImageLabels;
                    loaded.ShelfHideExtensions = d.ShelfHideExtensions;
                    loaded.ShelfHideShortcuts = d.ShelfHideShortcuts;
                    loaded.ShelfHideStashFolder = d.ShelfHideStashFolder;
                    loaded.ShelfCollapsed = d.ShelfCollapsed;
                    loaded.ShelfShowCategoryBar = d.ShelfShowCategoryBar;
                    loaded.ShelfCustomPath = d.ShelfCustomPath;
                    loaded.PrefsVersion = 8;
                }
                else
                {
                    if (string.IsNullOrEmpty(loaded.ShelfStyle)) loaded.ShelfStyle = d.ShelfStyle;
                    if (loaded.ShelfColumns < 2 || loaded.ShelfColumns > 6) loaded.ShelfColumns = d.ShelfColumns;
                    if (IsBadDouble(loaded.ShelfTileSize, 68, 124)) loaded.ShelfTileSize = d.ShelfTileSize;
                    if (IsBadDouble(loaded.ShelfMaxHeight, 200, 760)) loaded.ShelfMaxHeight = d.ShelfMaxHeight;
                    if (double.IsNaN(loaded.ShelfX) || double.IsInfinity(loaded.ShelfX)) loaded.ShelfX = d.ShelfX;
                    if (double.IsNaN(loaded.ShelfY) || double.IsInfinity(loaded.ShelfY)) loaded.ShelfY = d.ShelfY;
                    if (string.IsNullOrEmpty(loaded.ShelfSortBy)) loaded.ShelfSortBy = d.ShelfSortBy;
                    if (loaded.ShelfCustomPath == null) loaded.ShelfCustomPath = "";
                }

                if (loaded.PrefsVersion < 9)
                {
                    loaded.ShelfSingleClickOpen = true;
                    loaded.WidgetDateFormat = d.WidgetDateFormat;
                    loaded.WidgetShowLunar = d.WidgetShowLunar;
                    loaded.WidgetShowFestivals = d.WidgetShowFestivals;
                    loaded.WidgetShowNextFestival = d.WidgetShowNextFestival;
                    loaded.CalendarShowLunar = d.CalendarShowLunar;
                    loaded.CalendarShowFestivals = d.CalendarShowFestivals;
                    loaded.PrefsVersion = 9;
                }
                else
                {
                    if (string.IsNullOrEmpty(loaded.WidgetDateFormat)) loaded.WidgetDateFormat = d.WidgetDateFormat;
                }
                if (loaded.PrefsVersion < 10)
                {
                    if (loaded.WidgetModules == null) loaded.WidgetModules = new List<WidgetModuleState>();
                    loaded.PrefsVersion = 10;
                }
                else
                {
                    if (loaded.WidgetModules == null) loaded.WidgetModules = new List<WidgetModuleState>();
                    foreach (var m in loaded.WidgetModules)
                    {
                        if (m == null) continue;
                        if (string.IsNullOrWhiteSpace(m.GroupId)) m.GroupId = "main";
                        if (double.IsNaN(m.X) || double.IsInfinity(m.X)) m.X = loaded.WidgetX;
                        if (double.IsNaN(m.Y) || double.IsInfinity(m.Y)) m.Y = loaded.WidgetY;
                        if (double.IsNaN(m.Scale) || double.IsInfinity(m.Scale) || (m.Scale != 0.0 && (m.Scale < 0.70 || m.Scale > 1.45))) m.Scale = 0.0;
                    }
                }
                if (loaded.PrefsVersion < 11)
                {
                    loaded.WidgetWeatherAutoDetect = true;
                    if (loaded.WidgetWeatherCity == null) loaded.WidgetWeatherCity = "";
                    loaded.ShelfHideShortcuts = true;
                    loaded.WidgetMusicShowProgress = true;
                    loaded.PrefsVersion = 11;
                }
                if (string.Equals(loaded.Theme, "liquid_glass", StringComparison.OrdinalIgnoreCase))
                    loaded.Theme = "light";
                if (string.Equals(loaded.WidgetStyle, "card_liquid", StringComparison.OrdinalIgnoreCase))
                    loaded.WidgetStyle = "card_light";
                return loaded;
            }
            catch (Exception ex)
            {
                DiagLog.Error("DockPrefs.Load", path, ex);
                return d;
            }
        }

        public void Save(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var ser = new JavaScriptSerializer();
                string json = ser.Serialize(this);
                Native.WriteAllTextAtomic(path, json, Encoding.UTF8);
                SyncLiveSnapshot();
            }
            catch (Exception ex)
            {
                DiagLog.Error("DockPrefs.Save", path, ex);
            }
        }

        public static void SyncLiveSnapshot()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string snapDir = System.IO.Path.Combine(baseDir, "live_snapshot");
                Directory.CreateDirectory(snapDir);

                string[] files = { "prefs.json", "apps.json", "todos.json" };
                foreach (var fn in files)
                {
                    string src = System.IO.Path.Combine(baseDir, fn);
                    if (File.Exists(src))
                        File.Copy(src, System.IO.Path.Combine(snapDir, fn), true);
                }

                string exePath = System.IO.Path.Combine(baseDir, "LucDock.exe");
                string exeTime = File.Exists(exePath) ? File.GetLastWriteTime(exePath).ToString("yyyy-MM-dd HH:mm:ss") : "";
                string manifest = string.Format(
                    "{{\"UpdatedAt\":\"{0}\",\"ExeBuildTime\":\"{1}\",\"BaseDir\":\"{2}\"}}",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    exeTime,
                    baseDir.Replace("\\", "\\\\"));
                File.WriteAllText(System.IO.Path.Combine(snapDir, "state_manifest.json"), manifest, Encoding.UTF8);
            }
            catch { }
        }
    }

    public static class ThemePalette
    {
        public static Color GetAccentColor(string theme)
        {
            if (theme == "peach") return Color.FromRgb(234, 88, 12);         // Warm Coral #EA580C
            if (theme == "ocean") return Color.FromRgb(2, 132, 199);         // Ocean Wave #0284C7
            if (theme == "dark")  return Color.FromRgb(76, 194, 255);        // Fluent Dark Sky #4CC2FF
            return Color.FromRgb(0, 103, 192);                               // Fluent Light Blue #0067C0
        }

        public static TextBlock Tabular(TextBlock tb)
        {
            if (tb != null)
            {
                System.Windows.Documents.Typography.SetNumeralAlignment(
                    tb, System.Windows.FontNumeralAlignment.Tabular);
            }
            return tb;
        }

        public static void ClampToVirtualScreen(double desiredX, double desiredY, double elemW, double elemH, double pad, out double clampedX, out double clampedY)
        {
            double vx = SystemParameters.VirtualScreenLeft;
            double vy = SystemParameters.VirtualScreenTop;
            double vw = SystemParameters.VirtualScreenWidth;
            double vh = SystemParameters.VirtualScreenHeight;
            if (vw <= 100) { vx = 0; vw = Math.Max(640, SystemParameters.PrimaryScreenWidth); }
            if (vh <= 100) { vy = 0; vh = Math.Max(480, SystemParameters.PrimaryScreenHeight); }
            ClampWithinBounds(desiredX, desiredY, elemW, elemH, vx, vy, vw, vh, pad, out clampedX, out clampedY);
        }

        public static void ClampWithinBounds(double desiredX, double desiredY, double elemW, double elemH, double boundX, double boundY, double boundW, double boundH, double pad, out double clampedX, out double clampedY)
        {
            double minX = boundX + pad;
            double maxX = Math.Max(minX, boundX + boundW - Math.Max(40, elemW) - pad);
            double minY = boundY + pad;
            double maxY = Math.Max(minY, boundY + boundH - Math.Max(40, elemH) - pad);
            clampedX = Math.Max(minX, Math.Min(maxX, desiredX));
            clampedY = Math.Max(minY, Math.Min(maxY, desiredY));
        }

        public static void GetGlassColors(string theme, double opacity, out Color fillTop, out Color fillBot, out Color strokeTop, out Color strokeBot, out Color outerLine, out Color textMain, out Color textSub, out Color dotNormal)
        {
            // macOS Sequoia / Sonoma translucent frosted glass tuning (designed to sit over live DWM Gaussian Acrylic)
            double t = Math.Max(0.0, Math.Min(1.0, (opacity - 0.35) / 0.65));
            byte aLightTop = (byte)Math.Round(72.0 + t * 64.0);   // ~28%..53% (default 0.88 -> ~48%)
            byte aLightBot = (byte)Math.Round(52.0 + t * 52.0);   // ~20%..41% (default 0.88 -> ~37%)
            byte aDarkTop  = (byte)Math.Round(86.0 + t * 64.0);   // ~34%..59% (default 0.88 -> ~54%)
            byte aDarkBot  = (byte)Math.Round(72.0 + t * 56.0);   // ~28%..50% (default 0.88 -> ~46%)

            if (theme == "peach")
            {
                fillTop = Color.FromArgb(aLightTop, 255, 245, 240);
                fillBot = Color.FromArgb(aLightBot, 255, 232, 224);
                strokeTop = Color.FromArgb(220, 255, 255, 255);
                strokeBot = Color.FromArgb(110, 255, 228, 218);
                outerLine = Color.FromArgb(44, 124, 45, 18);
                textMain = Color.FromRgb(30, 24, 30);
                textSub = Color.FromRgb(104, 76, 72);
                dotNormal = Color.FromArgb(195, 124, 45, 18);
            }
            else if (theme == "ocean")
            {
                fillTop = Color.FromArgb(aLightTop, 238, 248, 255);
                fillBot = Color.FromArgb(aLightBot, 220, 240, 254);
                strokeTop = Color.FromArgb(220, 255, 255, 255);
                strokeBot = Color.FromArgb(115, 186, 230, 253);
                outerLine = Color.FromArgb(46, 12, 74, 110);
                textMain = Color.FromRgb(12, 32, 54);
                textSub = Color.FromRgb(52, 92, 122);
                dotNormal = Color.FromArgb(195, 12, 74, 110);
            }
            else if (theme == "dark")
            {
                fillTop = Color.FromArgb(aDarkTop, 32, 36, 44);
                fillBot = Color.FromArgb(aDarkBot, 20, 23, 30);
                strokeTop = Color.FromArgb(78, 255, 255, 255);
                strokeBot = Color.FromArgb(24, 255, 255, 255);
                outerLine = Color.FromArgb(120, 0, 0, 0);
                textMain = Color.FromRgb(244, 247, 252);
                textSub = Color.FromRgb(166, 178, 196);
                dotNormal = Color.FromArgb(225, 236, 242, 248);
            }
            else // light (Sequoia / Sonoma neutral frosted glass)
            {
                fillTop = Color.FromArgb(aLightTop, 252, 253, 255);
                fillBot = Color.FromArgb(aLightBot, 240, 244, 250);
                strokeTop = Color.FromArgb(220, 255, 255, 255);
                strokeBot = Color.FromArgb(108, 255, 255, 255);
                outerLine = Color.FromArgb(44, 15, 23, 42);
                textMain = Color.FromRgb(18, 24, 36);
                textSub = Color.FromRgb(74, 86, 104);
                dotNormal = Color.FromArgb(195, 30, 41, 59);
            }
        }
    }

    public static class DesktopHelpers
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string cls, string title);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool LockWorkStation();

        [DllImport("powrprof.dll", SetLastError = true)]
        public static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

        public static void ToggleDesktopIcons()
        {
            try
            {
                IntPtr progman = FindWindow("Progman", null);
                IntPtr defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView == IntPtr.Zero)
                {
                    IntPtr worker = IntPtr.Zero;
                    while (true)
                    {
                        worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null);
                        if (worker == IntPtr.Zero) break;
                        defView = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
                        if (defView != IntPtr.Zero) break;
                    }
                }
                if (defView != IntPtr.Zero)
                    SendMessage(defView, 0x0111, new IntPtr(0x7402), IntPtr.Zero); // Instant toggle, zero Explorer restart!
            }
            catch { }
        }

        public static bool AreDesktopIconsHidden()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("HideIcons");
                        if (v != null) return Convert.ToInt32(v) == 1;
                    }
                }
            }
            catch { }
            return false;
        }
    }

    public class FridgeMagnetNote
    {
        public string Text { get; set; }
        public int ColorIdx { get; set; }
        public double Tilt { get; set; }
    }

    public class StartHubWindow : Window
    {


        private readonly Grid _cardHost;
        private readonly TranslateTransform _slideTf;
        private readonly ScaleTransform _scaleTf;
        private readonly Brush _mainBr;
        private readonly Brush _subBr;
        private readonly Brush _tileIdle;
        private readonly Brush _tileHover;
        private readonly Brush _tileBorder;
        private readonly Brush _subtleBg;
        private readonly Color _accentColor;
        private readonly bool _isDark;
        private readonly string _fridgePath;
        private List<FridgeMagnetNote> _magnets = new List<FridgeMagnetNote>();
        private readonly UniformGrid _magnetGrid;
        private readonly Border _magnetInputWrap;
        private readonly TextBox _magnetInputBox;
        private readonly OutsideClickWatcher _outsideClickTimer;
        private DateTime _openedAtUtc = DateTime.UtcNow;
        private bool _closing;

        public StartHubWindow(
            DockPrefs prefs,
            double anchorLeft,
            double dockTopY,
            Action onOpenSettings,
            Action onOpenLaunchpad,
            Action onOpenSpotlight)
        {
            _fridgePath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fridge_notes.json");
            LoadFridgeMagnets();

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 438;
            SizeToContent = SizeToContent.Height;
            FontFamily = L10n.UiFont;

            string th = (prefs != null && !string.IsNullOrEmpty(prefs.Theme)) ? prefs.Theme : "light";
            _isDark = string.Equals(th, "dark", StringComparison.OrdinalIgnoreCase);

            _cardHost = new Grid
            {
                Margin = new Thickness(12),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };
            FluentMotion.BindFlyoutTransform(_cardHost, 0.16, 1.0, 12, out _scaleTf, out _slideTf);

            Brush footerBgBr, sepBr;
            FluentFlyoutTheme.BuildShell(_cardHost, th, out _mainBr, out _subBr, out _tileIdle, out _tileHover, out _tileBorder, out _subtleBg, out footerBgBr, out sepBr, out _accentColor);

            var outerClip = new Border { CornerRadius = new CornerRadius(14), ClipToBounds = true };
            var mainStack = new StackPanel();
            var body = new StackPanel { Margin = new Thickness(20, 18, 20, 14) };

            // 1. Authentic Windows 11 Top Search Pill (opens our Spotlight Search!)
            var searchPill = new Border
            {
                Height = 36,
                CornerRadius = new CornerRadius(18),
                Background = _isDark ? FrozenBrushCache.Get(Color.FromArgb(46, 0, 0, 0)) : FrozenBrushCache.Get(Color.FromArgb(228, 255, 255, 255)),
                BorderBrush = _tileBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(13, 0, 13, 0),
                Margin = new Thickness(0, 0, 0, 15),
                Cursor = Cursors.Hand
            };
            var searchRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            searchRow.Children.Add(new TextBlock
            {
                Text = "\uE721",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13.5,
                Foreground = FrozenBrushCache.Get(_accentColor),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            });
            searchRow.Children.Add(new TextBlock
            {
                Text = L10n.T("start_search_ph"),
                FontSize = 12.5,
                Foreground = _subBr,
                VerticalAlignment = VerticalAlignment.Center
            });
            searchPill.Child = searchRow;
            FluentMotion.AttachHoverScale(searchPill, 1.015, 0.985);
            searchPill.MouseEnter += (s, e) => searchPill.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(140, _accentColor.R, _accentColor.G, _accentColor.B));
            searchPill.MouseLeave += (s, e) => searchPill.BorderBrush = _tileBorder;
            searchPill.MouseLeftButtonUp += (s, e) => { e.Handled = true; Close(); if (onOpenSpotlight != null) onOpenSpotlight(); };
            body.Children.Add(searchPill);

            // 2. Pinned Section Header + All Apps Fluent Pill
            var pinHdr = new DockPanel { Margin = new Thickness(4, 0, 2, 10) };
            var allAppsBtn = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 4, 9, 4),
                Background = _tileIdle,
                BorderBrush = _tileBorder,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = L10n.T("start_all_apps"), FontSize = 11.5, Foreground = _mainBr }
            };
            FluentMotion.AttachHoverScale(allAppsBtn, 1.04, 0.95);
            allAppsBtn.MouseEnter += (s, e) => allAppsBtn.Background = _tileHover;
            allAppsBtn.MouseLeave += (s, e) => allAppsBtn.Background = _tileIdle;
            allAppsBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; CloseSmooth(); if (onOpenLaunchpad != null) onOpenLaunchpad(); };
            DockPanel.SetDock(allAppsBtn, Dock.Right);

            pinHdr.Children.Add(allAppsBtn);
            pinHdr.Children.Add(new TextBlock
            {
                Text = L10n.T("start_pinned"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = _mainBr,
                VerticalAlignment = VerticalAlignment.Center
            });
            body.Children.Add(pinHdr);

            // 3. 2x3 Windows 11 Core System Apps Grid
            var grid = new UniformGrid { Rows = 2, Columns = 3, Margin = new Thickness(-3, 0, -3, 14) };
            string iconDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons");
            grid.Children.Add(BuildSysTile(L10n.T("app_settings"), System.IO.Path.Combine(iconDir, "settings.png"), () => LaunchClean("ms-settings:")));
            grid.Children.Add(BuildSysTile(L10n.T("app_controlpanel"), System.IO.Path.Combine(iconDir, "controlpanel.png"), () => LaunchClean("control.exe")));
            grid.Children.Add(BuildSysTile(L10n.T("app_thispc"), System.IO.Path.Combine(iconDir, "thispc.png"), () => LaunchClean("shell:MyComputerFolder")));
            grid.Children.Add(BuildSysTile(L10n.T("app_taskmgr"), System.IO.Path.Combine(iconDir, "taskmgr.png"), () => LaunchClean("taskmgr.exe")));
            grid.Children.Add(BuildSysTile(L10n.T("app_terminal"), System.IO.Path.Combine(iconDir, "terminal.png"), () => LaunchClean("wt.exe")));
            grid.Children.Add(BuildSysTile(L10n.T("app_customizer"), System.IO.Path.Combine(iconDir, "customizer.png"), () => { CloseSmooth(); if (onOpenSettings != null) onOpenSettings(); }));
            body.Children.Add(grid);

            // 4. Interactive Magnetic Fridge Board ("磁吸冰箱贴") — replaces old Utilities!
            var fridgeHdr = new DockPanel { Margin = new Thickness(4, 0, 2, 8) };
            var addMagnetBtn = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 3.5, 9, 3.5),
                Background = FrozenBrushCache.Get(Color.FromArgb(24, _accentColor.R, _accentColor.G, _accentColor.B)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(62, _accentColor.R, _accentColor.G, _accentColor.B)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = L10n.T("start_fridge_add"), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(_accentColor) }
            };
            FluentMotion.AttachHoverScale(addMagnetBtn, 1.05, 0.94);
            DockPanel.SetDock(addMagnetBtn, Dock.Right);
            fridgeHdr.Children.Add(addMagnetBtn);

            var fridgeTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            fridgeTitleRow.Children.Add(new TextBlock { Text = "🧲", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            fridgeTitleRow.Children.Add(new TextBlock
            {
                Text = L10n.T("start_fridge"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = _mainBr,
                VerticalAlignment = VerticalAlignment.Center
            });
            fridgeHdr.Children.Add(fridgeTitleRow);
            body.Children.Add(fridgeHdr);

            // Collapsible sleek magnet composer bar
            _magnetInputBox = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 12,
                Foreground = _mainBr,
                CaretBrush = _mainBr,
                VerticalAlignment = VerticalAlignment.Center
            };
            var magnetPh = new TextBlock
            {
                Text = L10n.T("start_fridge_ph"),
                FontSize = 11.5,
                Foreground = _subBr,
                Opacity = 0.72,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _magnetInputBox.TextChanged += (s, e) => magnetPh.Visibility = string.IsNullOrEmpty(_magnetInputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            var magnetInpGrid = new Grid();
            magnetInpGrid.Children.Add(magnetPh);
            magnetInpGrid.Children.Add(_magnetInputBox);
            _magnetInputWrap = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(2, 0, 2, 8),
                Background = _tileIdle,
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(95, _accentColor.R, _accentColor.G, _accentColor.B)),
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed,
                Child = magnetInpGrid
            };
            _magnetInputBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(_magnetInputBox.Text))
                {
                    e.Handled = true;
                    string txt = _magnetInputBox.Text.Trim();
                    _magnetInputBox.Text = "";
                    _magnetInputWrap.Visibility = Visibility.Collapsed;
                    double[] tilts = { -1.9, 1.5, -1.2, 2.0, -1.5, 1.3 };
                    int idx = _magnets.Count;
                    _magnets.Insert(0, new FridgeMagnetNote { Text = txt, ColorIdx = idx % 5, Tilt = tilts[idx % tilts.Length] });
                    if (_magnets.Count > 6) _magnets.RemoveAt(_magnets.Count - 1);
                    SaveFridgeMagnets();
                    RenderFridgeMagnets(true);
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    _magnetInputWrap.Visibility = Visibility.Collapsed;
                }
            };
            addMagnetBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                _magnetInputWrap.Visibility = (_magnetInputWrap.Visibility == Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
                if (_magnetInputWrap.Visibility == Visibility.Visible)
                {
                    _magnetInputBox.Focus();
                    Keyboard.Focus(_magnetInputBox);
                }
            };
            body.Children.Add(_magnetInputWrap);

            // Frosted magnetic board container holding tilted pastel magnets!
            var boardWrap = new Border
            {
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(6, 7, 6, 7),
                Background = _subtleBg,
                BorderBrush = _tileBorder,
                BorderThickness = new Thickness(1)
            };
            _magnetGrid = new UniformGrid { Columns = 2 };
            boardWrap.Child = _magnetGrid;
            body.Children.Add(boardWrap);
            RenderFridgeMagnets(false);

            mainStack.Children.Add(body);

            // 5. Signature Windows 11 Lower-Tint Footer Band (Real User Avatar + Direct 1-Click Power Actions!)
            var footer = new Border
            {
                Background = footerBgBr,
                BorderBrush = sepBr,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(18, 10, 14, 10)
            };
            var footDp = new DockPanel();

            var powerBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(powerBtns, Dock.Right);
            powerBtns.Children.Add(BuildFluentPowerBtn("\uE72E", L10n.T("pwr_lock"), Color.FromRgb(71, 85, 105), () => { Close(); DesktopHelpers.LockWorkStation(); }));
            powerBtns.Children.Add(BuildFluentPowerBtn("\uE708", L10n.T("pwr_sleep"), _accentColor, () => { Close(); DesktopHelpers.SetSuspendState(false, false, false); }));
            powerBtns.Children.Add(BuildFluentPowerBtn("\uE777", L10n.T("pwr_restart"), Color.FromRgb(217, 119, 6), () =>
            {
                Close();
                try { Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
            }));
            powerBtns.Children.Add(BuildFluentPowerBtn("\uE7E8", L10n.T("pwr_shutdown"), Color.FromRgb(220, 38, 38), () =>
            {
                Close();
                try { Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
            }));

            var userRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            userRow.MouseLeftButtonUp += (s, e) => LaunchClean("ms-settings:yourinfo");
            userRow.Children.Add(BuildUserAvatar());
            userRow.Children.Add(new TextBlock
            {
                Text = Environment.UserName,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = _mainBr,
                VerticalAlignment = VerticalAlignment.Center
            });

            footDp.Children.Add(powerBtns);
            footDp.Children.Add(userRow);
            footer.Child = footDp;
            mainStack.Children.Add(footer);

            outerClip.Child = mainStack;
            _cardHost.Children.Add(outerClip);
            Content = _cardHost;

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
                double w = ActualWidth > 10 ? ActualWidth : Width;
                double h = ActualHeight > 10 ? ActualHeight : 410;
                Left = Math.Max(12.0, Math.Min(sw - w - 12.0, anchorLeft - 10.0));
                Top = Math.Max(12.0, dockTopY - h - 10.0);

                FluentMotion.PlayFlyoutEnter(this, _scaleTf, _slideTf, 12, 185);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) Native.ForceForeground(hwnd);
                else Activate();
                _outsideClickTimer.Start();
            };
        }

        private void LoadFridgeMagnets()
        {
            try
            {
                if (File.Exists(_fridgePath))
                {
                    var ser = new JavaScriptSerializer();
                    var list = ser.Deserialize<List<FridgeMagnetNote>>(File.ReadAllText(_fridgePath, Encoding.UTF8));
                    if (list != null && list.Count > 0) { _magnets = list; return; }
                }
            }
            catch { }
            _magnets = new List<FridgeMagnetNote>
            {
                new FridgeMagnetNote { Text = L10n.T("start_fridge_def1"), ColorIdx = 0, Tilt = -1.7 },
                new FridgeMagnetNote { Text = L10n.T("start_fridge_def2"), ColorIdx = 3, Tilt = 1.5 }
            };
        }

        private void SaveFridgeMagnets()
        {
            try
            {
                var ser = new JavaScriptSerializer();
                Native.WriteAllTextAtomic(_fridgePath, ser.Serialize(_magnets), Encoding.UTF8);
            }
            catch (Exception ex) { DiagLog.Error("StartHub.SaveFridge", ex); }
        }

        private void RenderFridgeMagnets(bool animateFirst)
        {
            if (_magnetGrid == null) return;
            _magnetGrid.Children.Clear();

            Color[] bgCols =
            {
                _isDark ? Color.FromArgb(215, 78, 60, 24) : Color.FromArgb(245, 254, 243, 199),
                _isDark ? Color.FromArgb(215, 22, 72, 58) : Color.FromArgb(245, 209, 250, 229),
                _isDark ? Color.FromArgb(215, 82, 34, 62) : Color.FromArgb(245, 252, 231, 243),
                _isDark ? Color.FromArgb(215, 24, 62, 86) : Color.FromArgb(245, 224, 242, 254),
                _isDark ? Color.FromArgb(215, 58, 42, 92) : Color.FromArgb(245, 237, 233, 254)
            };
            Color[] pinCols =
            {
                Color.FromRgb(245, 158, 11),
                Color.FromRgb(16, 185, 129),
                Color.FromRgb(236, 72, 153),
                Color.FromRgb(14, 165, 233),
                Color.FromRgb(139, 92, 246)
            };
            Brush noteInk = FrozenBrushCache.Get(_isDark ? Color.FromRgb(244, 247, 252) : Color.FromRgb(30, 41, 59));

            for (int i = 0; i < _magnets.Count && i < 6; i++)
            {
                var m = _magnets[i];
                int ci = Math.Abs(m.ColorIdx) % bgCols.Length;
                var rotTf = new RotateTransform(m.Tilt);
                var scTf = new ScaleTransform(1.0, 1.0);
                var tg = new TransformGroup();
                tg.Children.Add(scTf);
                tg.Children.Add(rotTf);

                var pinDot = new Ellipse
                {
                    Width = 8, Height = 8,
                    Fill = FrozenBrushCache.Get(pinCols[ci]),
                    Stroke = FrozenBrushCache.Get(Color.FromArgb(200, 255, 255, 255)),
                    StrokeThickness = 1.2,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -4, 0, 0)
                };

                var cardBody = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 11, 10, 9),
                    Background = FrozenBrushCache.Get(bgCols[ci]),
                    BorderBrush = FrozenBrushCache.Get(_isDark ? Color.FromArgb(55, 255, 255, 255) : Color.FromArgb(40, 15, 23, 42)),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = m.Text ?? "",
                        FontSize = 11.5,
                        FontWeight = FontWeights.Medium,
                        Foreground = noteInk,
                        TextWrapping = TextWrapping.Wrap,
                        MaxHeight = 46,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        LineHeight = 15.5
                    }
                };

                var host = new Grid
                {
                    Margin = new Thickness(5, 6, 5, 5),
                    Cursor = Cursors.Hand,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = tg
                };
                host.Children.Add(cardBody);
                host.Children.Add(pinDot);

                double restTilt = m.Tilt;
                host.MouseEnter += (s, e) =>
                {
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    rotTf.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                    scTf.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.045, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                    scTf.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.045, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                };
                host.MouseLeave += (s, e) =>
                {
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    rotTf.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(restTilt, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
                    scTf.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
                    scTf.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
                };
                var cap = m;
                host.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    cap.ColorIdx = (cap.ColorIdx + 1) % bgCols.Length;
                    SaveFridgeMagnets();
                    RenderFridgeMagnets(false);
                };
                host.MouseRightButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    _magnets.Remove(cap);
                    SaveFridgeMagnets();
                    RenderFridgeMagnets(false);
                };

                if (animateFirst && i == 0)
                {
                    var back = new BackEase { Amplitude = 0.52, EasingMode = EasingMode.EaseOut };
                    scTf.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = back });
                    scTf.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = back });
                }

                _magnetGrid.Children.Add(host);
            }
        }

        private void LaunchClean(string target)
        {
            CloseSmooth();
            try
            {
                if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    Process.Start("explorer.exe", target);
                else
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch { }
        }

        private Border BuildSysTile(string label, string iconPath, Action onClick)
        {
            var bd = new Border
            {
                Margin = new Thickness(3),
                Padding = new Thickness(6, 10, 6, 9),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };

            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            if (File.Exists(iconPath))
            {
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(iconPath, UriKind.Absolute); bi.EndInit(); bi.Freeze();
                var img = new Image { Source = bi, Width = 32, Height = 32, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 6) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                sp.Children.Add(img);
            }
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = _mainBr, HorizontalAlignment = HorizontalAlignment.Center });
            bd.Child = sp;

            FluentMotion.AttachHoverScale(bd, 1.06, 0.94);
            bd.MouseEnter += (s, e) => { bd.Background = _tileHover; bd.BorderBrush = _tileBorder; };
            bd.MouseLeave += (s, e) => { bd.Background = Brushes.Transparent; bd.BorderBrush = Brushes.Transparent; };
            bd.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return bd;
        }

        private Border BuildQuickRow(string glyph, string title, string sub, Action onClick)
        {
            var bd = new Border
            {
                Margin = new Thickness(3),
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(7),
                Background = FrozenBrushCache.Get(Color.FromArgb(20, _accentColor.R, _accentColor.G, _accentColor.B)),
                Margin = new Thickness(0, 0, 9, 0),
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 14,
                    Foreground = FrozenBrushCache.Get(_accentColor),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = _mainBr });
            txt.Children.Add(new TextBlock { Text = sub, FontSize = 10, Foreground = _subBr, Margin = new Thickness(0, 1, 0, 0) });
            row.Children.Add(txt);
            bd.Child = row;

            FluentMotion.AttachHoverScale(bd, 1.025, 0.97);
            bd.MouseEnter += (s, e) => { bd.Background = _tileHover; bd.BorderBrush = _tileBorder; };
            bd.MouseLeave += (s, e) => { bd.Background = Brushes.Transparent; bd.BorderBrush = Brushes.Transparent; };
            bd.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return bd;
        }

        private FrameworkElement BuildUserAvatar()
        {
            string imgPath = null;
            try
            {
                string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\" + sid, false))
                {
                    if (key != null)
                    {
                        string[] pref = { "Image192", "Image96", "Image208", "Image240", "Image448", "Image64", "Image48" };
                        foreach (var k in pref)
                        {
                            string p = key.GetValue(k) as string;
                            if (!string.IsNullOrEmpty(p) && File.Exists(p)) { imgPath = p; break; }
                        }
                    }
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(imgPath))
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelWidth = 96;
                    bi.UriSource = new Uri(imgPath, UriKind.Absolute);
                    bi.EndInit();
                    bi.Freeze();

                    var circle = new Ellipse
                    {
                        Width = 28,
                        Height = 28,
                        Fill = new ImageBrush(bi) { Stretch = Stretch.UniformToFill }
                    };
                    RenderOptions.SetBitmapScalingMode(circle, BitmapScalingMode.HighQuality);
                    return new Border
                    {
                        Width = 30,
                        Height = 30,
                        CornerRadius = new CornerRadius(15),
                        BorderBrush = _tileBorder,
                        BorderThickness = new Thickness(1),
                        Margin = new Thickness(0, 0, 9, 0),
                        Child = circle
                    };
                }
                catch { }
            }

            return new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15),
                Background = new LinearGradientBrush(_accentColor, Color.FromRgb(37, 99, 235), new Point(0, 0), new Point(1, 1)),
                Margin = new Thickness(0, 0, 9, 0),
                Child = new TextBlock
                {
                    Text = "\uE77B",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13.5,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        private Border BuildFluentPowerBtn(string glyph, string label, Color accent, Action action)
        {
            var icon = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15,
                Foreground = _mainBr,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var bd = new Border
            {
                Width = 34,
                Height = 32,
                Margin = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = icon
            };
            FluentMotion.AttachHoverScale(bd, 1.12, 0.90);
            bd.MouseEnter += (s, e) =>
            {
                bd.Background = FrozenBrushCache.Get(Color.FromArgb(24, accent.R, accent.G, accent.B));
                icon.Foreground = FrozenBrushCache.Get(accent);
            };
            bd.MouseLeave += (s, e) =>
            {
                bd.Background = Brushes.Transparent;
                icon.Foreground = _mainBr;
            };
            bd.MouseLeftButtonUp += (s, e) => { e.Handled = true; action(); };
            return bd;
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            _outsideClickTimer.Stop();
            FluentMotion.PlayFlyoutExit(this, _scaleTf, _slideTf, 7, () => { try { Close(); } catch { } });
        }
    }

    public class PowerOverlayWindow : Window
    {
        private readonly Grid _cardHost;
        private readonly ScaleTransform _cardScale;
        private readonly TextBlock _hintText;
        private string _pendingConfirm;
        private bool _closing;

        public PowerOverlayWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = FrozenBrushCache.Get(Color.FromArgb(128, 15, 23, 42));
            Topmost = true;
            ShowInTaskbar = false;
            WindowState = WindowState.Maximized;
            FontFamily = L10n.UiFont;

            var root = new Grid { Background = Brushes.Transparent };
            root.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == root) CloseSmooth(); };

            _cardScale = new ScaleTransform(0.94, 0.94);
            _cardHost = new Grid
            {
                Width = 468,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransform = _cardScale,
                RenderTransformOrigin = new Point(0.5, 0.5),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };

            // Pure-GPU feathered shadow + crisp Retina glass card
            _cardHost.Children.Add(new Rectangle { RadiusX = 34, RadiusY = 34, Margin = new Thickness(-8, -4, -8, -12), Fill = FrozenBrushCache.Get(Color.FromArgb(12, 15, 23, 42)), IsHitTestVisible = false });
            _cardHost.Children.Add(new Rectangle { RadiusX = 31, RadiusY = 31, Margin = new Thickness(-4, -1.5, -4, -6), Fill = FrozenBrushCache.Get(Color.FromArgb(18, 15, 23, 42)), IsHitTestVisible = false });
            _cardHost.Children.Add(new Rectangle { RadiusX = 28.5, RadiusY = 28.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(Color.FromArgb(42, 15, 23, 42)), StrokeThickness = 1.0, IsHitTestVisible = false });
            _cardHost.Children.Add(new Rectangle
            {
                RadiusX = 28, RadiusY = 28,
                Fill = new LinearGradientBrush(Color.FromArgb(244, 255, 255, 255), Color.FromArgb(232, 245, 248, 253), new Point(0, 0), new Point(0, 1)),
                Stroke = new LinearGradientBrush(Color.FromArgb(252, 255, 255, 255), Color.FromArgb(170, 255, 255, 255), new Point(0, 0), new Point(0, 1)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            });

            var box = new Border { Padding = new Thickness(28, 24, 28, 24), Background = Brushes.Transparent };
            var stack = new StackPanel();

            var hdr = new DockPanel { Margin = new Thickness(4, 0, 4, 18) };
            hdr.Children.Add(new TextBlock { Text = L10n.T("pwr_title"), FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(15, 23, 42)), VerticalAlignment = VerticalAlignment.Center });
            var escTxt = new TextBlock { Text = L10n.T("pwr_esc"), FontSize = 11.5, Foreground = FrozenBrushCache.Get(Color.FromRgb(148, 163, 184)), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(escTxt, Dock.Right);
            hdr.Children.Insert(0, escTxt);
            stack.Children.Add(hdr);

            var row = new UniformGrid { Rows = 1, Columns = 4 };
            row.Children.Add(BuildPowerTile("🔒", L10n.T("pwr_lock"), Color.FromRgb(71, 85, 105), false, "lock", () =>
            {
                Close();
                DesktopHelpers.LockWorkStation();
            }));
            row.Children.Add(BuildPowerTile("🌙", L10n.T("pwr_sleep"), Color.FromRgb(14, 165, 233), false, "sleep", () =>
            {
                Close();
                DesktopHelpers.SetSuspendState(false, false, false);
            }));
            row.Children.Add(BuildPowerTile("↻", L10n.T("pwr_restart"), Color.FromRgb(245, 158, 11), true, "restart", () =>
            {
                Close();
                try { Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
            }));
            row.Children.Add(BuildPowerTile("⏻", L10n.T("pwr_shutdown"), Color.FromRgb(239, 68, 68), true, "shutdown", () =>
            {
                Close();
                try { Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
            }));
            stack.Children.Add(row);

            _hintText = new TextBlock
            {
                Text = L10n.T("pwr_hint"),
                FontSize = 11.5,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(100, 116, 139)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 16, 0, 0)
            };
            stack.Children.Add(_hintText);

            box.Child = stack;
            _cardHost.Children.Add(box);
            root.Children.Add(_cardHost);
            Content = root;

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseSmooth(); } };
            Loaded += (s, e) =>
            {
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
                var sc = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(190)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                _cardScale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
                _cardScale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
            };
        }

        private Border BuildPowerTile(string glyph, string label, Color accent, bool needsConfirm, string key, Action action)
        {
            var scale = new ScaleTransform(1.0, 1.0);
            var tile = new Border
            {
                Margin = new Thickness(5),
                Padding = new Thickness(8, 16, 8, 14),
                CornerRadius = new CornerRadius(18),
                Background = FrozenBrushCache.Get(Color.FromArgb(14, accent.R, accent.G, accent.B)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(35, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                RenderTransform = scale,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };

            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var circle = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(22),
                Background = FrozenBrushCache.Get(Color.FromArgb(225, accent.R, accent.G, accent.B)),
                Margin = new Thickness(0, 0, 0, 10),
                Child = new TextBlock { Text = glyph, FontSize = 19, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            var lbl = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(15, 23, 42)), HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(circle);
            sp.Children.Add(lbl);
            tile.Child = sp;

            tile.MouseEnter += (s, e) =>
            {
                tile.Background = FrozenBrushCache.Get(Color.FromArgb(32, accent.R, accent.G, accent.B));
                var anim = new DoubleAnimation(1.05, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            };
            tile.MouseLeave += (s, e) =>
            {
                tile.Background = FrozenBrushCache.Get(Color.FromArgb(14, accent.R, accent.G, accent.B));
                var anim = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            };
            tile.MouseLeftButtonUp += (s, e) =>
            {
                if (needsConfirm && _pendingConfirm != key)
                {
                    _pendingConfirm = key;
                    lbl.Text = L10n.F("pwr_confirm", label);
                    _hintText.Text = L10n.F("pwr_confirm_hint", label);
                    _hintText.Foreground = FrozenBrushCache.Get(accent);
                    return;
                }
                action();
            };
            return tile;
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(120));
            fade.Completed += (s, e) => Close();
            BeginAnimation(OpacityProperty, fade);
        }
    }

    public enum PrefsChangeScope
    {
        All,
        DockVisual,
        Widgets,
        Shelf,
        Visualizer,
        SaveOnly
    }

    public class SettingsWindow : Window
    {
        private readonly AppsConfig _cfg;
        private readonly DockPrefs _prefs;
        private readonly Dictionary<string, BitmapSource> _icons;
        private readonly Action _onAppsChanged;
        private readonly Action _onPrefsChanged;
        private readonly Action _onResetDefaults;
        private readonly Action _onExitKeepSettings;
        private readonly Action<PrefsChangeScope, bool> _onScopedPrefsChanged;
        private readonly DispatcherTimer _previewDebounceTimer;
        private readonly DispatcherTimer _saveDebounceTimer;
        private PrefsChangeScope _pendingPreviewScope = PrefsChangeScope.All;
        private bool _hasPendingPreview;
        private bool _hasPendingSave;

        private readonly List<Border> _navItems = new List<Border>();
        private readonly List<Border> _navPills = new List<Border>();
        private readonly List<TextBlock> _navIcons = new List<TextBlock>();
        private readonly List<TextBlock> _navLabels = new List<TextBlock>();
        private readonly TextBlock _pageTitleText;
        private readonly TextBlock _logoTitleText;
        private readonly Button _resetBtn;
        private readonly Button _exitKeepBtn;
        private readonly TextBlock _saveCaptionText;
        private readonly ContentControl _pageHost;
        private readonly TranslateTransform _pageSlideTf = new TranslateTransform(0, 0);
        private int _activeTab = 0;

        private static readonly Color W11Accent = Color.FromRgb(0, 103, 192);
        private static readonly Color W11AccentHover = Color.FromRgb(25, 117, 197);
        private static readonly Color W11TextMain = Color.FromRgb(24, 28, 36);
        private static readonly Color W11TextSub = Color.FromRgb(92, 102, 118);

        // Tab 1 state
        private StackPanel _appsListPanel;
        private TextBox _appFilterBox;

        public SettingsWindow(
            AppsConfig cfg,
            DockPrefs prefs,
            Dictionary<string, BitmapSource> icons,
            Action onAppsChanged,
            Action onPrefsChanged,
            Action onResetDefaults,
            Action onExitKeepSettings = null,
            Action<PrefsChangeScope, bool> onScopedPrefsChanged = null)
        {
            _cfg = cfg;
            _prefs = prefs;
            _icons = icons;
            _onAppsChanged = onAppsChanged;
            _onPrefsChanged = onPrefsChanged;
            _onResetDefaults = onResetDefaults;
            _onExitKeepSettings = onExitKeepSettings;
            _onScopedPrefsChanged = onScopedPrefsChanged;

            _previewDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
            _previewDebounceTimer.Tick += (s, e) =>
            {
                _previewDebounceTimer.Stop();
                if (!_hasPendingPreview) return;
                PrefsChangeScope sc = _pendingPreviewScope;
                _hasPendingPreview = false;
                if (_onScopedPrefsChanged != null) _onScopedPrefsChanged(sc, false);
                else if (_onPrefsChanged != null) _onPrefsChanged();
            };

            _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _saveDebounceTimer.Tick += (s, e) =>
            {
                _saveDebounceTimer.Stop();
                FlushPendingPrefsSave();
            };

            Closed += (s, e) =>
            {
                _previewDebounceTimer.Stop();
                _saveDebounceTimer.Stop();
                FlushPendingPrefsSave();
            };

            Title = L10n.T("set_win_title");
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = false;
            ShowInTaskbar = false;
            Width = 916;
            Height = 668;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = L10n.UiFont;

            string customIconPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"icons\customizer.png");
            BitmapImage customIconBmp = null;
            if (File.Exists(customIconPath))
            {
                try
                {
                    customIconBmp = new BitmapImage();
                    customIconBmp.BeginInit();
                    customIconBmp.CacheOption = BitmapCacheOption.OnLoad;
                    customIconBmp.UriSource = new Uri(customIconPath, UriKind.Absolute);
                    customIconBmp.EndInit();
                    customIconBmp.Freeze();
                    Icon = customIconBmp;
                }
                catch { }
            }

            var outerScale = new ScaleTransform(0.965, 0.965);
            var outer = new Grid
            {
                Margin = new Thickness(14),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = outerScale,
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };

            // Authentic Windows 11 Fluent 2 Elevation Shell (CornerRadius = 12)
            outer.Children.Add(new Rectangle { RadiusX = 18, RadiusY = 18, Margin = new Thickness(-7, -2, -7, -10), Fill = FrozenBrushCache.Get(Color.FromArgb(8, 0, 0, 0)), IsHitTestVisible = false });
            outer.Children.Add(new Rectangle { RadiusX = 16, RadiusY = 16, Margin = new Thickness(-4, -1, -4, -6), Fill = FrozenBrushCache.Get(Color.FromArgb(12, 0, 0, 0)), IsHitTestVisible = false });
            outer.Children.Add(new Rectangle { RadiusX = 14, RadiusY = 14, Margin = new Thickness(-2, 0, -2, -3), Fill = FrozenBrushCache.Get(Color.FromArgb(16, 0, 0, 0)), IsHitTestVisible = false });
            outer.Children.Add(new Rectangle { RadiusX = 12.5, RadiusY = 12.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(Color.FromArgb(42, 15, 23, 42)), StrokeThickness = 1.0, IsHitTestVisible = false });
            outer.Children.Add(new Rectangle
            {
                RadiusX = 12, RadiusY = 12,
                Fill = new LinearGradientBrush(Color.FromArgb(248, 250, 252, 255), Color.FromArgb(245, 243, 246, 251), new Point(0, 0), new Point(0, 1)),
                Stroke = new LinearGradientBrush(Color.FromArgb(250, 255, 255, 255), Color.FromArgb(165, 255, 255, 255), new Point(0, 0), new Point(0, 1)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            });

            var windowClip = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true };
            var mainGrid = new Grid();
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(226) });
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // ================= LEFT WINDOWS 11 MICA NAVIGATION PANE =================
            var sideBg = new Border
            {
                Background = new LinearGradientBrush(Color.FromArgb(236, 242, 245, 250), Color.FromArgb(236, 235, 240, 247), new Point(0, 0), new Point(0, 1)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(18, 15, 23, 42)),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(12, 16, 12, 14)
            };
            sideBg.MouseLeftButtonDown += (s, e) => { if (e.ChangedButton == MouseButton.Left && e.OriginalSource == sideBg) try { DragMove(); } catch { } };

            var sideDock = new DockPanel { LastChildFill = true };

            var logoRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 4, 4, 22), Background = Brushes.Transparent };
            logoRow.MouseLeftButtonDown += (s, e) => { if (e.ChangedButton == MouseButton.Left) try { DragMove(); } catch { } };
            if (customIconBmp != null)
            {
                var logoImg = new Image { Source = customIconBmp, Width = 28, Height = 28, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(logoImg, BitmapScalingMode.HighQuality);
                logoRow.Children.Add(logoImg);
            }
            var logoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _logoTitleText = new TextBlock { Text = L10n.T("set_logo"), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(W11TextMain) };
            logoStack.Children.Add(_logoTitleText);
            var verRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
            verRow.Children.Add(new TextBlock { Text = "LucDock", FontSize = 11, Foreground = FrozenBrushCache.Get(W11TextSub), VerticalAlignment = VerticalAlignment.Center });
            verRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(6, 0, 0, 0),
                Background = FrozenBrushCache.Get(Color.FromArgb(24, 0, 103, 192)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(48, 0, 103, 192)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "v" + Program.AppVersion,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = FrozenBrushCache.Get(W11Accent)
                }
            });
            logoStack.Children.Add(verRow);
            logoRow.Children.Add(logoStack);
            DockPanel.SetDock(logoRow, Dock.Top);

            var sideFooter = new StackPanel { Margin = new Thickness(4, 8, 4, 0) };
            _exitKeepBtn = BuildSubtleButton(L10n.T("set_exit_btn"), () =>
            {
                if (_onExitKeepSettings != null) _onExitKeepSettings();
            });
            _exitKeepBtn.Margin = new Thickness(0, 0, 0, 6);
            _resetBtn = BuildSubtleButton(L10n.T("set_reset"), () =>
            {
                if (_onResetDefaults != null) _onResetDefaults();
                RefreshLocalizedChrome();
                ShowTab(_activeTab);
            });
            if (_onExitKeepSettings != null) sideFooter.Children.Add(_exitKeepBtn);
            sideFooter.Children.Add(_resetBtn);
            DockPanel.SetDock(sideFooter, Dock.Bottom);

            var navStack = new StackPanel();
            string[] navGlyphs = { "\uE718", "\uE790", "\uE734", "\uE8B7", "\uE713" };
            string[] tabTitles = { L10n.T("tab_0"), L10n.T("tab_1"), L10n.T("tab_2"), L10n.T("tab_3"), L10n.T("tab_4") };
            for (int i = 0; i < tabTitles.Length; i++)
            {
                int idx = i;
                var pill = new Border
                {
                    Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5),
                    Background = FrozenBrushCache.Get(W11Accent),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 9, 0),
                    Opacity = 0
                };
                var ico = new TextBlock
                {
                    Text = navGlyphs[i],
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 14.5,
                    Foreground = FrozenBrushCache.Get(W11TextSub),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 11, 0)
                };
                var lbl = new TextBlock
                {
                    Text = tabTitles[i],
                    FontSize = 13,
                    Foreground = FrozenBrushCache.Get(W11TextMain),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var rowSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                rowSp.Children.Add(pill);
                rowSp.Children.Add(ico);
                rowSp.Children.Add(lbl);

                var item = new Border
                {
                    Height = 38,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(4, 0, 10, 0),
                    Margin = new Thickness(0, 0, 0, 3),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Child = rowSp
                };
                item.MouseEnter += (s, e) => { if (idx != _activeTab) item.Background = FrozenBrushCache.Get(Color.FromArgb(11, 15, 23, 42)); };
                item.MouseLeave += (s, e) => { if (idx != _activeTab) item.Background = Brushes.Transparent; };
                item.MouseLeftButtonUp += (s, e) => { e.Handled = true; ShowTab(idx); };

                _navItems.Add(item);
                _navPills.Add(pill);
                _navIcons.Add(ico);
                _navLabels.Add(lbl);
                navStack.Children.Add(item);
            }

            sideDock.Children.Add(logoRow);
            sideDock.Children.Add(sideFooter);
            sideDock.Children.Add(navStack);
            sideBg.Child = sideDock;
            Grid.SetColumn(sideBg, 0);
            mainGrid.Children.Add(sideBg);

            // ================= RIGHT WINDOWS 11 CONTENT CANVAS =================
            var rightHost = new DockPanel();

            // Flush Windows 11 Top Caption Bar (draggable + authentic side-by-side 46x34 Min/Close buttons)
            var captionBar = new Grid { Height = 34, Background = Brushes.Transparent };
            captionBar.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Left && e.OriginalSource == captionBar)
                    try { DragMove(); } catch { }
            };

            var minGlyph = new TextBlock
            {
                Text = "\uE921",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10.5,
                Foreground = FrozenBrushCache.Get(W11TextMain),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var minBtn = new Border
            {
                Width = 46, Height = 34,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = minGlyph
            };
            minBtn.MouseEnter += (s, e) => minBtn.Background = FrozenBrushCache.Get(Color.FromArgb(14, 15, 23, 42));
            minBtn.MouseLeave += (s, e) => minBtn.Background = Brushes.Transparent;
            minBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; Hide(); };

            var closeGlyph = new TextBlock
            {
                Text = "\uE8BB",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10.5,
                Foreground = FrozenBrushCache.Get(W11TextMain),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var closeBtn = new Border
            {
                Width = 46, Height = 34,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = closeGlyph
            };
            closeBtn.MouseEnter += (s, e) => { closeBtn.Background = FrozenBrushCache.Get(Color.FromRgb(196, 43, 28)); closeGlyph.Foreground = Brushes.White; };
            closeBtn.MouseLeave += (s, e) => { closeBtn.Background = Brushes.Transparent; closeGlyph.Foreground = FrozenBrushCache.Get(W11TextMain); };
            closeBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; Close(); };

            var capBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            capBtns.Children.Add(minBtn);
            capBtns.Children.Add(closeBtn);
            captionBar.Children.Add(capBtns);
            DockPanel.SetDock(captionBar, Dock.Top);

            var rightBody = new DockPanel { Margin = new Thickness(28, 2, 24, 18) };

            // Signature Windows 11 Settings Page Header (22px SemiBold Title + live auto-save caption)
            var pageHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 14), Background = Brushes.Transparent };
            pageHdr.MouseLeftButtonDown += (s, e) => { if (e.ChangedButton == MouseButton.Left) try { DragMove(); } catch { } };
            _pageTitleText = new TextBlock
            {
                Text = tabTitles[0],
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrushCache.Get(W11TextMain),
                VerticalAlignment = VerticalAlignment.Center
            };
            _saveCaptionText = new TextBlock
            {
                Text = L10n.T("set_autosave"),
                FontSize = 11.5,
                Foreground = FrozenBrushCache.Get(W11TextSub),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 2, 3)
            };
            DockPanel.SetDock(_saveCaptionText, Dock.Right);
            pageHdr.Children.Add(_saveCaptionText);
            pageHdr.Children.Add(_pageTitleText);
            DockPanel.SetDock(pageHdr, Dock.Top);

            _pageHost = new ContentControl { RenderTransform = _pageSlideTf };
            rightBody.Children.Add(pageHdr);
            rightBody.Children.Add(_pageHost);

            rightHost.Children.Add(captionBar);
            rightHost.Children.Add(rightBody);
            Grid.SetColumn(rightHost, 1);
            mainGrid.Children.Add(rightHost);

            windowClip.Child = mainGrid;
            outer.Children.Add(windowClip);
            Content = outer;

            Loaded += (s, e) =>
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(155)) { EasingFunction = ease });
                var sc = new DoubleAnimation(0.965, 1.0, TimeSpan.FromMilliseconds(185)) { EasingFunction = ease };
                outerScale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
                outerScale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
            };

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
            ShowTab(0);
        }

        public void SelectTab(int idx)
        {
            if (idx >= 0 && idx < _navItems.Count)
                ShowTab(idx);
        }

        public void RefreshFromPrefs()
        {
            if (!IsVisible) return;
            double prevScroll = 0.0;
            var curSv = _pageHost != null ? _pageHost.Content as ScrollViewer : null;
            if (curSv != null) prevScroll = curSv.VerticalOffset;

            int idx = _activeTab;
            if (idx == 0) _pageHost.Content = BuildPinnedAppsTab();
            else if (idx == 1) _pageHost.Content = BuildAppearanceTab();
            else if (idx == 2) _pageHost.Content = BuildWidgetsStudioTab();
            else if (idx == 3) _pageHost.Content = BuildDesktopShelfTab();
            else _pageHost.Content = BuildBehaviorWidgetsTab();

            var newSv = _pageHost.Content as ScrollViewer;
            if (newSv != null && prevScroll > 1.0)
            {
                double restoreY = prevScroll;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { newSv.ScrollToVerticalOffset(restoreY); } catch { }
                }), DispatcherPriority.Loaded);
            }
        }

        public void RefreshLocalizedChrome()
        {
            Title = L10n.T("set_win_title");
            FontFamily = L10n.UiFont;
            if (_logoTitleText != null) _logoTitleText.Text = L10n.T("set_logo");
            if (_resetBtn != null) _resetBtn.Content = L10n.T("set_reset");
            if (_exitKeepBtn != null) _exitKeepBtn.Content = L10n.T("set_exit_btn");
            if (_saveCaptionText != null) _saveCaptionText.Text = L10n.T("set_autosave");
            for (int i = 0; i < _navLabels.Count; i++)
                _navLabels[i].Text = L10n.T("tab_" + i);
            if (_pageTitleText != null && _activeTab >= 0 && _activeTab < _navLabels.Count)
                _pageTitleText.Text = L10n.T("tab_" + _activeTab);
        }

        private void ShowTab(int idx)
        {
            bool changed = (_activeTab != idx);
            _activeTab = idx;
            string[] pageTitles = { L10n.T("tab_0"), L10n.T("tab_1"), L10n.T("tab_2"), L10n.T("tab_3"), L10n.T("tab_4") };
            if (_pageTitleText != null && idx >= 0 && idx < pageTitles.Length)
                _pageTitleText.Text = pageTitles[idx];

            for (int i = 0; i < _navItems.Count; i++)
            {
                bool active = (i == idx);
                _navItems[i].Background = active ? FrozenBrushCache.Get(Color.FromArgb(14, 15, 23, 42)) : Brushes.Transparent;
                _navPills[i].Opacity = active ? 1.0 : 0.0;
                if (active) FluentMotion.PlayPillGrowY(_navPills[i], 185);
                _navIcons[i].Foreground = FrozenBrushCache.Get(active ? W11Accent : W11TextSub);
                _navLabels[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                _navLabels[i].Foreground = FrozenBrushCache.Get(W11TextMain);
            }

            if (idx == 0) _pageHost.Content = BuildPinnedAppsTab();
            else if (idx == 1) _pageHost.Content = BuildAppearanceTab();
            else if (idx == 2) _pageHost.Content = BuildWidgetsStudioTab();
            else if (idx == 3) _pageHost.Content = BuildDesktopShelfTab();
            else _pageHost.Content = BuildBehaviorWidgetsTab();

            if (changed || IsLoaded)
                FluentMotion.PlaySlideFadeIn(_pageHost, _pageSlideTf, 0, 11.0, 195);
        }

        // ============================================================
        // TAB 1: PIN / UNPIN & REORDER DOCK APPS + ADD CUSTOM APP
        // ============================================================
        private UIElement BuildPinnedAppsTab()
        {
            var dock = new DockPanel();

            var topControls = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var addBtn = BuildPrimaryButton(L10n.T("t0_add"), AddLocalAppDialog);
            DockPanel.SetDock(addBtn, Dock.Right);

            var repairBtn = BuildSubtleButton(L10n.T("t0_repair"), () =>
            {
                int fixedIcons, fixedPaths;
                Native.SmartRepairAllIcons(_cfg, _icons, out fixedIcons, out fixedPaths);
                if (_onAppsChanged != null) _onAppsChanged();
                RefreshAppsList();
                MessageBox.Show(
                    L10n.F("dlg_repair_done", fixedIcons, fixedPaths),
                    L10n.T("t0_repair"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            });
            repairBtn.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(repairBtn, Dock.Right);

            var searchBoxWrap = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = FrozenBrushCache.Get(Color.FromArgb(245, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(32, 15, 23, 42)),
                BorderThickness = new Thickness(1, 1, 1, 1.5),
                Padding = new Thickness(11, 6, 10, 6),
                Margin = new Thickness(0, 0, 10, 0)
            };
            _appFilterBox = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 13,
                Foreground = FrozenBrushCache.Get(W11TextMain),
                VerticalAlignment = VerticalAlignment.Center
            };
            _appFilterBox.GotFocus += (s, e) =>
            {
                searchBoxWrap.BorderBrush = FrozenBrushCache.Get(W11Accent);
                searchBoxWrap.BorderThickness = new Thickness(1, 1, 1, 2);
            };
            _appFilterBox.LostFocus += (s, e) =>
            {
                searchBoxWrap.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(32, 15, 23, 42));
                searchBoxWrap.BorderThickness = new Thickness(1, 1, 1, 1.5);
            };
            var ph = new TextBlock { Text = L10n.T("t0_search_ph"), FontSize = 12.5, Foreground = FrozenBrushCache.Get(W11TextSub), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
            _appFilterBox.TextChanged += (s, e) =>
            {
                ph.Visibility = string.IsNullOrEmpty(_appFilterBox.Text) ? Visibility.Visible : Visibility.Collapsed;
                RefreshAppsList();
            };
            var searchGlyph = new TextBlock
            {
                Text = "\uE721",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = FrozenBrushCache.Get(W11TextSub),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                IsHitTestVisible = false
            };
            var searchDock = new DockPanel();
            DockPanel.SetDock(searchGlyph, Dock.Right);
            var sg = new Grid();
            sg.Children.Add(ph);
            sg.Children.Add(_appFilterBox);
            searchDock.Children.Add(searchGlyph);
            searchDock.Children.Add(sg);
            searchBoxWrap.Child = searchDock;

            topControls.Children.Add(addBtn);
            topControls.Children.Add(repairBtn);
            topControls.Children.Add(searchBoxWrap);
            DockPanel.SetDock(topControls, Dock.Top);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
            scroll.Resources.Add(typeof(ScrollBar), BuildSlimScrollBarStyle());
            _appsListPanel = new StackPanel();
            scroll.Content = _appsListPanel;

            dock.Children.Add(topControls);
            dock.Children.Add(scroll);

            RefreshAppsList();
            return dock;
        }

        private void AddLocalAppDialog()
        {
            var dlg = new OpenFileDialog
            {
                Title = L10n.T("dlg_add_app_title"),
                Filter = L10n.T("dlg_add_app_filter")
            };
            if (dlg.ShowDialog(this) == true && File.Exists(dlg.FileName))
            {
                string name = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
                var entry = new AppEntry { Name = name, Path = dlg.FileName, Category = "自定义" };
                if (!_cfg.Dock.Any(a => a.Path.Equals(entry.Path, StringComparison.OrdinalIgnoreCase)))
                {
                    _cfg.Dock.Add(entry);
                    _icons[entry.Path] = Native.LoadIconForApp(entry, 256);
                    if (_onAppsChanged != null) _onAppsChanged();
                    RefreshAppsList();
                }
            }
        }

        private void RefreshAppsList()
        {
            if (_appsListPanel == null) return;
            _appsListPanel.Children.Clear();
            string q = (_appFilterBox != null ? _appFilterBox.Text : "").Trim().ToLowerInvariant();

            // Section 1: Currently Pinned to Dock (with Up/Down reorder + Unpin!)
            _appsListPanel.Children.Add(BuildSectionHeader(L10n.F("t0_pinned_hdr", _cfg.Dock.Count)));

            for (int i = 0; i < _cfg.Dock.Count; i++)
            {
                var app = _cfg.Dock[i];
                if (q.Length > 0 && !app.Name.ToLowerInvariant().Contains(q)) continue;
                int idx = i;
                _appsListPanel.Children.Add(BuildAppRow(app, true, idx, _cfg.Dock.Count));
            }

            // Section 2: Available from Launchpad (1-click Pin to Dock!)
            var unpinned = _cfg.Apps.Where(a =>
                !_cfg.Dock.Any(d => d.Path.Equals(a.Path, StringComparison.OrdinalIgnoreCase) || d.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase)) &&
                (q.Length == 0 || a.Name.ToLowerInvariant().Contains(q) || (a.Category ?? "").ToLowerInvariant().Contains(q))).ToList();

            _appsListPanel.Children.Add(BuildSectionHeader(L10n.F("t0_all_hdr", unpinned.Count), 14));
            foreach (var app in unpinned)
                _appsListPanel.Children.Add(BuildAppRow(app, false, -1, 0));
        }

        private Border BuildAppRow(AppEntry app, bool isPinned, int pinnedIdx, int pinnedCount)
        {
            var idleBg = FrozenBrushCache.Get(isPinned ? Color.FromArgb(245, 255, 255, 255) : Color.FromArgb(165, 250, 252, 255));
            var hoverBg = FrozenBrushCache.Get(Color.FromArgb(255, 255, 255, 255));
            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 5),
                Background = idleBg,
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(20, 15, 23, 42)),
                BorderThickness = new Thickness(1)
            };
            row.MouseEnter += (s, e) => { row.Background = hoverBg; row.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(34, 15, 23, 42)); };
            row.MouseLeave += (s, e) => { row.Background = idleBg; row.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(20, 15, 23, 42)); };

            var dp = new DockPanel();

            // Right actions
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);

            Action pickCustomIcon = () =>
            {
                var dlg = new OpenFileDialog
                {
                    Title = L10n.F("dlg_pick_icon_title", L10n.LocalizeAppName(app.Name)),
                    Filter = L10n.T("dlg_pick_icon_filter")
                };
                if (dlg.ShowDialog(this) == true && File.Exists(dlg.FileName))
                {
                    string rel = Native.ImportCustomIconFile(dlg.FileName, app.Name);
                    if (!string.IsNullOrEmpty(rel))
                    {
                        ApplyCustomIconToMatchingApps(app, rel);
                        if (_onAppsChanged != null) _onAppsChanged();
                        RefreshAppsList();
                    }
                }
            };

            Action resetAppIcon = () =>
            {
                ApplyCustomIconToMatchingApps(app, null);
                if (_onAppsChanged != null) _onAppsChanged();
                RefreshAppsList();
            };

            var changeIconBtn = BuildMiniActionBtn("\uE70F", pickCustomIcon);
            changeIconBtn.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            changeIconBtn.FontSize = 11;
            actions.Children.Add(changeIconBtn);

            if (!string.IsNullOrEmpty(app.Icon))
            {
                var resetIconBtn = BuildMiniActionBtn("\uE777", resetAppIcon);
                resetIconBtn.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                resetIconBtn.FontSize = 11;
                actions.Children.Add(resetIconBtn);
            }

            if (isPinned)
            {
                if (pinnedIdx > 0)
                {
                    var up = BuildMiniActionBtn("↑", () =>
                    {
                        var item = _cfg.Dock[pinnedIdx];
                        _cfg.Dock.RemoveAt(pinnedIdx);
                        _cfg.Dock.Insert(pinnedIdx - 1, item);
                        if (_onAppsChanged != null) _onAppsChanged();
                        RefreshAppsList();
                    });
                    actions.Children.Add(up);
                }
                if (pinnedIdx < pinnedCount - 1)
                {
                    var dn = BuildMiniActionBtn("↓", () =>
                    {
                        var item = _cfg.Dock[pinnedIdx];
                        _cfg.Dock.RemoveAt(pinnedIdx);
                        _cfg.Dock.Insert(pinnedIdx + 1, item);
                        if (_onAppsChanged != null) _onAppsChanged();
                        RefreshAppsList();
                    });
                    actions.Children.Add(dn);
                }
                var remove = BuildPillTagBtn(L10n.T("t0_unpin_btn"), false, () =>
                {
                    if (_cfg.Dock.Count <= 1) return;
                    _cfg.Dock.Remove(app);
                    if (!_cfg.Apps.Any(a => a.Path.Equals(app.Path, StringComparison.OrdinalIgnoreCase)))
                        _cfg.Apps.Add(app);
                    if (_onAppsChanged != null) _onAppsChanged();
                    RefreshAppsList();
                });
                actions.Children.Add(remove);
            }
            else
            {
                var pin = BuildPillTagBtn(L10n.T("t0_pin_btn"), true, () =>
                {
                    _cfg.Dock.Add(app);
                    _icons[app.Path] = Native.LoadIconForApp(app, 256);
                    if (_onAppsChanged != null) _onAppsChanged();
                    RefreshAppsList();
                });
                actions.Children.Add(pin);
            }

            // Left icon + name (click icon directly to replace, right-click to restore default!)
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            BitmapSource bmp;
            if (!_icons.TryGetValue(app.Path, out bmp) || bmp == null)
            {
                bmp = Native.LoadIconForApp(app, 64);
                if (bmp != null) _icons[app.Path] = bmp;
            }
            var img = new Image { Source = bmp, Width = 28, Height = 28, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var icoWrap = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 0, 8, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = img
            };
            icoWrap.MouseEnter += (s, e) => icoWrap.Background = FrozenBrushCache.Get(Color.FromArgb(16, 0, 103, 192));
            icoWrap.MouseLeave += (s, e) => icoWrap.Background = Brushes.Transparent;
            icoWrap.MouseLeftButtonUp += (s, e) => { e.Handled = true; pickCustomIcon(); };
            icoWrap.MouseRightButtonUp += (s, e) => { e.Handled = true; resetAppIcon(); };

            left.Children.Add(icoWrap);
            left.Children.Add(new TextBlock { Text = L10n.LocalizeAppName(app.Name), FontSize = 13, FontWeight = isPinned ? FontWeights.Medium : FontWeights.Normal, Foreground = FrozenBrushCache.Get(W11TextMain), VerticalAlignment = VerticalAlignment.Center });
            if (!string.IsNullOrEmpty(app.Category))
                left.Children.Add(new TextBlock { Text = "  · " + L10n.LocalizeCategory(app.Category), FontSize = 11, Foreground = FrozenBrushCache.Get(W11TextSub), VerticalAlignment = VerticalAlignment.Center });

            dp.Children.Add(actions);
            dp.Children.Add(left);
            row.Child = dp;
            return row;
        }

        private void ApplyCustomIconToMatchingApps(AppEntry target, string relIconPath)
        {
            var all = new List<AppEntry>();
            if (_cfg.Dock != null) all.AddRange(_cfg.Dock);
            if (_cfg.Apps != null) all.AddRange(_cfg.Apps);
            foreach (var a in all)
            {
                if (a == null) continue;
                bool same = string.Equals(a.Path, target.Path, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(a.Name, target.Name, StringComparison.OrdinalIgnoreCase);
                if (same)
                {
                    a.Icon = relIconPath;
                    if (!string.IsNullOrEmpty(a.Path))
                        _icons[a.Path] = Native.LoadIconForApp(a, 256);
                }
            }
        }

        // ============================================================
        // TAB 2: APPEARANCE, THEMES & LIVE SLIDERS
        // ============================================================
        private UIElement BuildAppearanceTab()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
            scroll.Resources.Add(typeof(ScrollBar), BuildSlimScrollBarStyle());
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 28) };

            // 10-Language & Cultural Localization Switcher (Instant live reload!)
            stack.Children.Add(BuildSectionHeader(L10n.T("lang_section")));
            var langOpts = new List<KeyValuePair<string, string>>();
            langOpts.Add(new KeyValuePair<string, string>("auto", L10n.T("lang_auto")));
            foreach (var lm in L10n.SupportedLanguages)
                langOpts.Add(new KeyValuePair<string, string>(lm.Code, lm.NativeName));
            stack.Children.Add(BuildChoiceGroup(
                langOpts.ToArray(),
                string.IsNullOrWhiteSpace(_prefs.Language) ? "auto" : _prefs.Language,
                v =>
                {
                    _prefs.Language = v;
                    L10n.SetLanguage(v);
                    FirePrefsChanged();
                    RefreshLocalizedChrome();
                    ShowTab(1);
                }));

            // 1-Click Curated Presets Row
            stack.Children.Add(BuildSectionHeader(L10n.T("t1_presets"), 10));
            var presetRow = new UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(-3, 0, -3, 12) };
            presetRow.Children.Add(BuildPresetCard(L10n.T("t1_p1"), L10n.T("t1_p1_sub"), () =>
            {
                _prefs.ShellMode = "dockbar"; _prefs.Theme = "light"; _prefs.GlassOpacity = 0.88;
                _prefs.WidgetStyle = "borderless_white"; _prefs.WidgetFont = "Century Gothic";
                FirePrefsChanged(); ShowTab(1);
            }));
            presetRow.Children.Add(BuildPresetCard(L10n.T("t1_p2"), L10n.T("t1_p2_sub"), () =>
            {
                _prefs.ShellMode = "dockbar"; _prefs.Theme = "peach"; _prefs.GlassOpacity = 0.90;
                _prefs.WidgetStyle = "card_peach"; _prefs.WidgetFont = "Sitka Display";
                FirePrefsChanged(); ShowTab(1);
            }));
            presetRow.Children.Add(BuildPresetCard(L10n.T("t1_p3"), L10n.T("t1_p3_sub"), () =>
            {
                _prefs.ShellMode = "topbar"; _prefs.Theme = "dark"; _prefs.GlassOpacity = 0.86;
                _prefs.WidgetStyle = "card_dark"; _prefs.WidgetFont = "Cascadia Mono";
                FirePrefsChanged(); ShowTab(1);
            }));
            stack.Children.Add(presetRow);

            stack.Children.Add(BuildSectionHeader(L10n.T("t1_layout")));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("dockbar", L10n.T("t1_l_dock")),
                    new KeyValuePair<string, string>("minimal", L10n.T("t1_l_min")),
                    new KeyValuePair<string, string>("topbar", L10n.T("t1_l_top"))
                },
                _prefs.ShellMode,
                v => { _prefs.ShellMode = v; FirePrefsChanged(); }));

            stack.Children.Add(BuildSectionHeader(L10n.T("t1_theme"), 10));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("light", L10n.T("t1_th_light")),
                    new KeyValuePair<string, string>("peach", L10n.T("t1_th_peach")),
                    new KeyValuePair<string, string>("ocean", L10n.T("t1_th_ocean")),
                    new KeyValuePair<string, string>("dark", L10n.T("t1_th_dark"))
                },
                _prefs.Theme,
                v => { _prefs.Theme = v; FirePrefsChanged(); }));

            stack.Children.Add(BuildSectionHeader(L10n.T("t1_tb"), 10));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("hidden", L10n.T("t1_tb_hide")),
                    new KeyValuePair<string, string>("autohide", L10n.T("t1_tb_auto")),
                    new KeyValuePair<string, string>("normal", L10n.T("t1_tb_norm"))
                },
                _prefs.TaskbarMode,
                v => { _prefs.TaskbarMode = v; FirePrefsChanged(); }));

            stack.Children.Add(BuildSectionHeader(L10n.T("t1_tuning"), 10));
            stack.Children.Add(BuildSliderRow(L10n.T("t1_sl_icon"), 38, 58, _prefs.IconSize, v => Math.Round(v) + " px", v => { _prefs.IconSize = Math.Round(v); FirePrefsChangedScoped(PrefsChangeScope.DockVisual); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t1_sl_scale"), 1.0, 1.65, _prefs.MaxScale, v => v <= 1.02 ? L10n.T("t1_sl_scale_off") : string.Format("{0:0.00}×", v), v => { _prefs.MaxScale = Math.Round(v, 2); FirePrefsChangedScoped(PrefsChangeScope.DockVisual); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t1_sl_glass"), 0.45, 0.96, _prefs.GlassOpacity, v => Math.Round(v * 100) + "%", v => { _prefs.GlassOpacity = Math.Round(v, 2); FirePrefsChangedScoped(PrefsChangeScope.DockVisual); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t1_sl_rad"), 12, 28, _prefs.CornerRadius, v => Math.Round(v) + " px", v => { _prefs.CornerRadius = Math.Round(v); FirePrefsChangedScoped(PrefsChangeScope.DockVisual); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t1_sl_bot"), 6, 28, _prefs.BottomMargin, v => Math.Round(v) + " px", v => { _prefs.BottomMargin = Math.Round(v); FirePrefsChangedScoped(PrefsChangeScope.DockVisual); }));

            scroll.Content = stack;
            return scroll;
        }

        private Border BuildPresetCard(string title, string desc, Action onClick)
        {
            var bd = new Border
            {
                Margin = new Thickness(3),
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(13),
                Background = FrozenBrushCache.Get(Color.FromArgb(165, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(26, 15, 23, 42)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(15, 23, 42)) });
            sp.Children.Add(new TextBlock { Text = desc, FontSize = 10.5, Foreground = FrozenBrushCache.Get(Color.FromRgb(100, 116, 139)), Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            bd.Child = sp;
            bd.MouseEnter += (s, e) => { bd.Background = FrozenBrushCache.Get(Color.FromArgb(235, 255, 255, 255)); bd.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(65, 37, 99, 235)); };
            bd.MouseLeave += (s, e) => { bd.Background = FrozenBrushCache.Get(Color.FromArgb(165, 255, 255, 255)); bd.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(26, 15, 23, 42)); };
            bd.MouseLeftButtonUp += (s, e) => onClick();
            return bd;
        }

        // ============================================================
        // TAB 3: NATIVE INTERACTIVE DESKTOP WIDGETS STUDIO (Clean Grouped Architecture)
        // ============================================================
        private UIElement BuildWidgetsStudioTab()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
            scroll.Resources.Add(typeof(ScrollBar), BuildSlimScrollBarStyle());
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 28) };

            // Group 1: Compact 2-column Module Matrix (assemble your desktop in 2 seconds!)
            stack.Children.Add(BuildSectionHeader(L10n.T("t2_s1")));
            var modRowsHost = new StackPanel();
            Action refreshModRows = () =>
            {
                modRowsHost.Children.Clear();
                foreach (var mid in DockPrefs.AllWidgetModuleIds)
                {
                    if (!IsWidgetModuleEnabled(mid)) continue;
                    modRowsHost.Children.Add(BuildWidgetModuleLayoutRow(mid));
                }
            };

            Action<string> ensureVisibleOnEnable = modId =>
            {
                var st = _prefs.GetOrCreateModuleState(modId);
                if (string.IsNullOrWhiteSpace(st.GroupId)) st.GroupId = "main";
                double sw = SystemParameters.PrimaryScreenWidth;
                double sh = SystemParameters.PrimaryScreenHeight;
                if (double.IsNaN(st.X) || st.X < 0 || st.X > sw - 120) st.X = Math.Max(36, Math.Min(sw - 340, _prefs.WidgetX));
                if (double.IsNaN(st.Y) || st.Y < 0 || st.Y > sh - 120) st.Y = Math.Max(40, Math.Min(sh - 220, _prefs.WidgetY));
            };

            var modGrid = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 8) };
            Action<bool> setMusicTileVisual = null;
            modGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_m_clock"), _prefs.WidgetShowClock, v => { _prefs.WidgetShowClock = v; if (v) ensureVisibleOnEnable("clock"); FirePrefsChanged(); refreshModRows(); }));
            modGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_m_weather"), _prefs.WidgetShowWeather, v => { _prefs.WidgetShowWeather = v; if (v) ensureVisibleOnEnable("weather"); FirePrefsChanged(); refreshModRows(); }));
            modGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_m_todo"), _prefs.WidgetShowTodo, v => { _prefs.WidgetShowTodo = v; if (v) ensureVisibleOnEnable("todo"); FirePrefsChanged(); refreshModRows(); }));
            modGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_m_music"), _prefs.WidgetShowMusic, v =>
            {
                _prefs.WidgetShowMusic = v;
                if (v)
                {
                    _prefs.WidgetMusicAutoHideIdle = false;
                    ensureVisibleOnEnable("music");
                }
                FirePrefsChanged();
                refreshModRows();
            }, out setMusicTileVisual));
            modGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_m_lyrics"), _prefs.WidgetShowLyrics, v =>
            {
                _prefs.WidgetShowLyrics = v;
                if (v)
                {
                    if (!_prefs.WidgetShowMusic)
                    {
                        _prefs.WidgetShowMusic = true;
                        _prefs.WidgetMusicAutoHideIdle = false;
                        ensureVisibleOnEnable("music");
                        if (setMusicTileVisual != null) setMusicTileVisual(true);
                    }
                    ensureVisibleOnEnable("lyrics");
                }
                FirePrefsChanged();
                refreshModRows();
            }));
            modGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_m_vis"), _prefs.WidgetShowVisualizer, v => { _prefs.WidgetShowVisualizer = v; FirePrefsChanged(); }));
            modGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_m_pomo"), _prefs.WidgetShowPomodoro, v => { _prefs.WidgetShowPomodoro = v; if (v) ensureVisibleOnEnable("pomodoro"); FirePrefsChanged(); refreshModRows(); }));
            modGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_m_cd"), _prefs.WidgetShowCountdown, v => { _prefs.WidgetShowCountdown = v; if (v) ensureVisibleOnEnable("countdown"); FirePrefsChanged(); refreshModRows(); }));
            modGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_m_stats"), _prefs.WidgetShowStats, v => { _prefs.WidgetShowStats = v; if (v) ensureVisibleOnEnable("stats"); FirePrefsChanged(); refreshModRows(); }));
            stack.Children.Add(modGrid);

            // Group 1b: Modular Layout — Individual Detach, Magnetic Fusion & Per-Widget Custom Sizes!
            stack.Children.Add(BuildSectionHeader(L10n.T("t2_mod_hdr"), 6));
            var modActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            var btnSplitAll = BuildSubtleButton(L10n.T("t2_mod_split_all"), () =>
            {
                double sw = SystemParameters.PrimaryScreenWidth;
                double baseX = Math.Max(36, _prefs.WidgetX);
                double baseY = Math.Max(40, _prefs.WidgetY);
                int colIdx = 0;
                foreach (var mid in DockPrefs.AllWidgetModuleIds)
                {
                    if (!IsWidgetModuleEnabled(mid)) continue;
                    var st = _prefs.GetOrCreateModuleState(mid);
                    st.GroupId = "solo_" + mid;
                    st.Order = 0;
                    st.X = Math.Min(sw - 340, baseX + (colIdx % 2) * 340);
                    st.Y = baseY + (colIdx / 2) * 195;
                    colIdx++;
                }
                FirePrefsChanged();
                ShowTab(2);
            });
            btnSplitAll.Margin = new Thickness(0, 0, 8, 6);
            var btnMergeAll = BuildPrimaryButton(L10n.T("t2_mod_merge_all"), () =>
            {
                int ord = 0;
                foreach (var mid in DockPrefs.AllWidgetModuleIds)
                {
                    var st = _prefs.GetOrCreateModuleState(mid);
                    st.GroupId = "main";
                    st.Order = ord++;
                }
                FirePrefsChanged();
                ShowTab(2);
            });
            btnMergeAll.Margin = new Thickness(0, 0, 8, 6);
            modActions.Children.Add(btnSplitAll);
            modActions.Children.Add(btnMergeAll);
            stack.Children.Add(modActions);

            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 8),
                Background = FrozenBrushCache.Get(Color.FromArgb(14, 0, 103, 192)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(36, 0, 103, 192)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = L10n.T("t2_mod_tip"),
                    FontSize = 11,
                    Foreground = FrozenBrushCache.Get(Color.FromRgb(30, 58, 138)),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 16
                }
            });

            refreshModRows();
            stack.Children.Add(modRowsHost);

            // Group 1c: Live Weather Location Settings (Auto IP Locate or Manual City)
            stack.Children.Add(BuildSectionHeader(L10n.T("t2_weather_hdr"), 8));
            var weatherCard = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 10),
                Background = FrozenBrushCache.Get(Color.FromArgb(145, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(22, 15, 23, 42)),
                BorderThickness = new Thickness(1)
            };
            var weatherSp = new StackPanel();
            weatherSp.Children.Add(BuildToggleRow(L10n.T("t2_weather_auto"), _prefs.WidgetWeatherAutoDetect, v => { _prefs.WidgetWeatherAutoDetect = v; FirePrefsChanged(); }));
            weatherSp.Children.Add(BuildInlineInput(L10n.T("t2_weather_city"), _prefs.WidgetWeatherCity ?? "", v =>
            {
                _prefs.WidgetWeatherCity = (v ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(_prefs.WidgetWeatherCity))
                    _prefs.WidgetWeatherAutoDetect = false;
                FirePrefsChanged();
            }));
            weatherCard.Child = weatherSp;
            stack.Children.Add(weatherCard);

            // Group 2: Clock Typography & Independent Font Sizes
            stack.Children.Add(BuildSectionHeader(L10n.T("t2_s2"), 8));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("digital", L10n.T("t2_clk_dig")),
                    new KeyValuePair<string, string>("flip", L10n.T("t2_clk_flip")),
                    new KeyValuePair<string, string>("analog", L10n.T("t2_clk_ana"))
                },
                _prefs.WidgetClockStyle,
                v => { _prefs.WidgetClockStyle = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("Century Gothic", "Century Gothic"),
                    new KeyValuePair<string, string>("Sitka Display", "Sitka Display"),
                    new KeyValuePair<string, string>("Georgia", "Georgia"),
                    new KeyValuePair<string, string>("Bahnschrift", "Bahnschrift"),
                    new KeyValuePair<string, string>("Cascadia Mono", "Cascadia Mono"),
                    new KeyValuePair<string, string>("Segoe UI Variable Display", "Segoe UI")
                },
                _prefs.WidgetFont,
                v => { _prefs.WidgetFont = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("borderless_white", L10n.T("t2_st_bw")),
                    new KeyValuePair<string, string>("borderless_dark", L10n.T("t2_st_bd")),
                    new KeyValuePair<string, string>("card_light", L10n.T("t2_st_cl")),
                    new KeyValuePair<string, string>("card_peach", L10n.T("t2_st_cp")),
                    new KeyValuePair<string, string>("card_dark", L10n.T("t2_st_cd"))
                },
                _prefs.WidgetStyle,
                v => { _prefs.WidgetStyle = v; FirePrefsChanged(); }));

            stack.Children.Add(BuildSliderRow(L10n.T("t2_sl_tfs"), 40, 96, _prefs.WidgetClockTimeSize, v => Math.Round(v) + " px", v => { _prefs.WidgetClockTimeSize = Math.Round(v); FirePrefsChangedScoped(PrefsChangeScope.Widgets); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t2_sl_sfs"), 10, 22, _prefs.WidgetClockSubSize, v => string.Format("{0:0.0} px", v), v => { _prefs.WidgetClockSubSize = Math.Round(v, 1); FirePrefsChangedScoped(PrefsChangeScope.Widgets); }));

            var clockDetailRow = new UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(-3, 0, -3, 8) };
            clockDetailRow.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_greet"), _prefs.WidgetShowGreeting, v => { _prefs.WidgetShowGreeting = v; FirePrefsChanged(); }));
            clockDetailRow.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_date"), _prefs.WidgetShowDate, v => { _prefs.WidgetShowDate = v; FirePrefsChanged(); }));
            clockDetailRow.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_sec"), _prefs.WidgetShowSeconds, v => { _prefs.WidgetShowSeconds = v; FirePrefsChanged(); }));
            stack.Children.Add(clockDetailRow);

            // Group 2b: Date Format, Regional Holidays & Lunar Customization
            DateTime sampleDt = DateTime.Today;
            stack.Children.Add(BuildSectionHeader(L10n.T("t2_date_hdr"), 6));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("standard", L10n.FormatSolarDate(sampleDt, "standard")),
                    new KeyValuePair<string, string>("slash", L10n.FormatSolarDate(sampleDt, "slash")),
                    new KeyValuePair<string, string>("dot", L10n.FormatSolarDate(sampleDt, "dot")),
                    new KeyValuePair<string, string>("english", L10n.FormatSolarDate(sampleDt, "en"))
                },
                _prefs.WidgetDateFormat,
                v => { _prefs.WidgetDateFormat = v; FirePrefsChanged(); }));

            var dateOptGrid = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 8) };
            dateOptGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_wlunar"), _prefs.WidgetShowLunar, v => { _prefs.WidgetShowLunar = v; FirePrefsChanged(); }));
            dateOptGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_wfest"), _prefs.WidgetShowFestivals, v => { _prefs.WidgetShowFestivals = v; FirePrefsChanged(); }));
            dateOptGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_wnext"), _prefs.WidgetShowNextFestival, v => { _prefs.WidgetShowNextFestival = v; FirePrefsChanged(); }));
            dateOptGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_clunar"), _prefs.CalendarShowLunar, v => { _prefs.CalendarShowLunar = v; FirePrefsChanged(); }));
            dateOptGrid.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_cfest"), _prefs.CalendarShowFestivals, v => { _prefs.CalendarShowFestivals = v; FirePrefsChanged(); }));
            stack.Children.Add(dateOptGrid);

            // Group 3: Music & Live Synced Lyrics Customization
            stack.Children.Add(BuildSectionHeader(L10n.T("t2_s3"), 8));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("album_art", L10n.T("t2_mv_art")),
                    new KeyValuePair<string, string>("vinyl", L10n.T("t2_mv_vin")),
                    new KeyValuePair<string, string>("app_icon", L10n.T("t2_mv_app")),
                    new KeyValuePair<string, string>("minimal", L10n.T("t2_mv_min"))
                },
                _prefs.WidgetMusicVisual,
                v => { _prefs.WidgetMusicVisual = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("artist_source", L10n.T("t2_mi_src")),
                    new KeyValuePair<string, string>("artist_album", L10n.T("t2_mi_alb")),
                    new KeyValuePair<string, string>("title_only", L10n.T("t2_mi_tit"))
                },
                _prefs.WidgetMusicInfoMode,
                v => { _prefs.WidgetMusicInfoMode = v; FirePrefsChanged(); }));

            var musicSubRow = new UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(-3, 0, -3, 6) };
            musicSubRow.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_prog"), _prefs.WidgetMusicShowProgress, v => { _prefs.WidgetMusicShowProgress = v; FirePrefsChanged(); }));
            musicSubRow.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_autohide"), _prefs.WidgetMusicAutoHideIdle, v => { _prefs.WidgetMusicAutoHideIdle = v; FirePrefsChanged(); }));
            musicSubRow.Children.Add(BuildCompactToggleTile(L10n.T("t2_tg_trans"), _prefs.WidgetLyricsShowTrans, v => { _prefs.WidgetLyricsShowTrans = v; FirePrefsChanged(); }));
            stack.Children.Add(musicSubRow);
            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 8),
                Background = FrozenBrushCache.Get(Color.FromArgb(12, 15, 23, 42)),
                Child = new TextBlock
                {
                    Text = L10n.T("t2_tg_prog_note"),
                    FontSize = 10.5,
                    Foreground = FrozenBrushCache.Get(W11TextSub),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 15
                }
            });

            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("card", L10n.T("t2_ly_card")),
                    new KeyValuePair<string, string>("floating", L10n.T("t2_ly_float"))
                },
                _prefs.WidgetLyricsStyle,
                v => { _prefs.WidgetLyricsStyle = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("3", L10n.T("t2_ly_3")),
                    new KeyValuePair<string, string>("1", L10n.T("t2_ly_1"))
                },
                _prefs.WidgetLyricsLines.ToString(),
                v => { _prefs.WidgetLyricsLines = (v == "1" ? 1 : 3); FirePrefsChanged(); }));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("DengXian", "DengXian"),
                    new KeyValuePair<string, string>("Microsoft YaHei UI", "YaHei UI"),
                    new KeyValuePair<string, string>("KaiTi", "KaiTi"),
                    new KeyValuePair<string, string>("FangSong", "FangSong"),
                    new KeyValuePair<string, string>("Sitka Display", "Sitka Display"),
                    new KeyValuePair<string, string>("Century Gothic", "Century Gothic")
                },
                _prefs.WidgetLyricsFont,
                v => { _prefs.WidgetLyricsFont = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t2_sl_lyfs"), 12, 20, _prefs.WidgetLyricsFontSize, v => string.Format("{0:0.0} px", v), v => { _prefs.WidgetLyricsFontSize = Math.Round(v, 1); FirePrefsChangedScoped(PrefsChangeScope.Widgets); }));

            stack.Children.Add(BuildSectionHeader(L10n.T("t2_vis_hdr"), 6));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("mirror", L10n.T("t2_vis_mir")),
                    new KeyValuePair<string, string>("bars", L10n.T("t2_vis_bar")),
                    new KeyValuePair<string, string>("wave", L10n.T("t2_vis_wav"))
                },
                _prefs.WidgetVisualizerStyle,
                v => { _prefs.WidgetVisualizerStyle = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t2_sl_vgain"), 0.5, 1.8, _prefs.WidgetVisualizerGain, v => string.Format("{0:0.0}×", v), v => { _prefs.WidgetVisualizerGain = Math.Round(v, 1); FirePrefsChangedScoped(PrefsChangeScope.Visualizer); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t2_sl_vw"), 180, 960, _prefs.WidgetVisualizerWidth, v => Math.Round(v) + " px", v => { _prefs.WidgetVisualizerWidth = Math.Round(v); FirePrefsChangedScoped(PrefsChangeScope.Visualizer); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t2_sl_vh"), 36, 140, _prefs.WidgetVisualizerHeight, v => Math.Round(v) + " px", v => { _prefs.WidgetVisualizerHeight = Math.Round(v); FirePrefsChangedScoped(PrefsChangeScope.Visualizer); }));

            // Group 4: Global Scale, Countdown & Position
            stack.Children.Add(BuildSectionHeader(L10n.T("t2_s4"), 8));
            stack.Children.Add(BuildSliderRow(L10n.T("t2_sl_wscale"), 0.75, 1.35, _prefs.WidgetScale, v => string.Format("{0:0.00}×", v), v => { _prefs.WidgetScale = Math.Round(v, 2); FirePrefsChangedScoped(PrefsChangeScope.Widgets); }));

            var cdCard = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 10),
                Background = FrozenBrushCache.Get(Color.FromArgb(145, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(22, 15, 23, 42)),
                BorderThickness = new Thickness(1)
            };
            var cdGrid = new UniformGrid { Rows = 1, Columns = 2 };
            cdGrid.Children.Add(BuildInlineInput(L10n.T("t2_cd_title"), _prefs.CountdownTitle, v => { _prefs.CountdownTitle = v; FirePrefsChanged(); }));
            cdGrid.Children.Add(BuildInlineInput(L10n.T("t2_cd_date"), _prefs.CountdownDate, v => { _prefs.CountdownDate = v; FirePrefsChanged(); }));
            cdCard.Child = cdGrid;
            stack.Children.Add(cdCard);

            var posRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 12) };
            var resetPosBtn = BuildSubtleButton(L10n.T("t2_reset_pos"), () =>
            {
                _prefs.WidgetX = 48;
                _prefs.WidgetY = 44;
                int ord = 0;
                foreach (var mid in DockPrefs.AllWidgetModuleIds)
                {
                    var st = _prefs.GetOrCreateModuleState(mid);
                    st.GroupId = "main";
                    st.Order = ord++;
                    st.X = 48;
                    st.Y = 44;
                    st.Scale = 0.0;
                }
                FirePrefsChanged();
                ShowTab(2);
            });
            posRow.Children.Add(resetPosBtn);
            stack.Children.Add(posRow);

            scroll.Content = stack;
            return scroll;
        }

        private bool IsWidgetModuleEnabled(string id)
        {
            if (id == "clock") return _prefs.WidgetShowClock;
            if (id == "weather") return _prefs.WidgetShowWeather;
            if (id == "pomodoro") return _prefs.WidgetShowPomodoro;
            if (id == "todo") return _prefs.WidgetShowTodo;
            if (id == "music") return _prefs.WidgetShowMusic;
            if (id == "lyrics") return _prefs.WidgetShowMusic && _prefs.WidgetShowLyrics;
            if (id == "countdown") return _prefs.WidgetShowCountdown;
            if (id == "stats") return _prefs.WidgetShowStats;
            return false;
        }

        private static string GetWidgetModuleDisplayName(string id)
        {
            if (id == "clock") return L10n.T("t2_m_clock");
            if (id == "weather") return L10n.T("t2_m_weather");
            if (id == "pomodoro") return L10n.T("t2_m_pomo");
            if (id == "todo") return L10n.T("t2_m_todo");
            if (id == "music") return L10n.T("t2_m_music");
            if (id == "lyrics") return L10n.T("t2_m_lyrics");
            if (id == "countdown") return L10n.T("t2_m_cd");
            if (id == "stats") return L10n.T("t2_m_stats");
            return id;
        }

        private Border BuildWidgetModuleLayoutRow(string modId)
        {
            var st = _prefs.GetOrCreateModuleState(modId);
            bool isMain = string.Equals(st.GroupId, "main", StringComparison.OrdinalIgnoreCase);
            double curSc = _prefs.ResolveModuleScale(modId);

            var row = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Background = FrozenBrushCache.Get(Color.FromArgb(225, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(22, 15, 23, 42)),
                BorderThickness = new Thickness(1)
            };
            var dp = new DockPanel();

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(right, Dock.Right);

            // Size presets: S (0.84x) / M (1.00x) / L (1.22x)
            var presets = new[]
            {
                new KeyValuePair<string, double>("S", 0.84),
                new KeyValuePair<string, double>("M", 1.00),
                new KeyValuePair<string, double>("L", 1.22)
            };
            foreach (var pr in presets)
            {
                double val = pr.Value;
                bool active = Math.Abs(curSc - val) < 0.07;
                var b = new Button
                {
                    Content = pr.Key,
                    Width = 28, Height = 24,
                    Margin = new Thickness(0, 0, 4, 0),
                    FontSize = 11,
                    FontWeight = active ? FontWeights.Bold : FontWeights.Medium,
                    Cursor = Cursors.Hand,
                    BorderThickness = new Thickness(1),
                    Background = active ? FrozenBrushCache.Get(W11Accent) : FrozenBrushCache.Get(Color.FromArgb(16, 15, 23, 42)),
                    Foreground = active ? Brushes.White : FrozenBrushCache.Get(W11TextMain),
                    BorderBrush = active ? FrozenBrushCache.Get(W11Accent) : FrozenBrushCache.Get(Color.FromArgb(28, 15, 23, 42)),
                    Template = BuildBorderedBtnTemplate(6)
                };
                b.Click += (s, e) =>
                {
                    var cur = _prefs.GetOrCreateModuleState(modId);
                    cur.Scale = val;
                    FirePrefsChanged();
                    ShowTab(2);
                };
                right.Children.Add(b);
            }

            // Detach / Merge toggle pill
            var modeBtn = BuildPillTagBtn(isMain ? L10n.T("t2_mod_detach") : L10n.T("t2_mod_merge"), isMain, () =>
            {
                var cur = _prefs.GetOrCreateModuleState(modId);
                if (string.Equals(cur.GroupId, "main", StringComparison.OrdinalIgnoreCase))
                {
                    cur.GroupId = "solo_" + modId;
                    cur.Order = 0;
                    cur.X = Math.Min(SystemParameters.PrimaryScreenWidth - 340, _prefs.WidgetX + 340);
                    cur.Y = Math.Max(44, _prefs.WidgetY + 24);
                }
                else
                {
                    cur.GroupId = "main";
                    cur.Order = 99;
                }
                FirePrefsChanged();
                ShowTab(2);
            });
            modeBtn.Margin = new Thickness(6, 0, 0, 0);
            right.Children.Add(modeBtn);

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock
            {
                Text = GetWidgetModuleDisplayName(modId),
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = FrozenBrushCache.Get(W11TextMain),
                VerticalAlignment = VerticalAlignment.Center
            });
            left.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Margin = new Thickness(8, 0, 0, 0),
                Background = isMain
                    ? FrozenBrushCache.Get(Color.FromArgb(18, 0, 103, 192))
                    : FrozenBrushCache.Get(Color.FromArgb(24, 16, 185, 129)),
                Child = new TextBlock
                {
                    Text = (isMain ? L10n.T("t2_mod_state_grp") : L10n.T("t2_mod_state_solo")) + " · " + string.Format("{0:0.00}×", curSc),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isMain ? FrozenBrushCache.Get(W11Accent) : FrozenBrushCache.Get(Color.FromRgb(4, 120, 87))
                }
            });

            dp.Children.Add(right);
            dp.Children.Add(left);
            row.Child = dp;
            return row;
        }

        private Border BuildCompactToggleTile(string label, bool initial, Action<bool> onChanged)
        {
            Action<bool> dummy;
            return BuildCompactToggleTile(label, initial, onChanged, out dummy);
        }

        private Border BuildCompactToggleTile(string label, bool initial, Action<bool> onChanged, out Action<bool> syncExternal)
        {
            bool state = initial;
            var card = new Border
            {
                Margin = new Thickness(3),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 9, 10, 9),
                Background = FrozenBrushCache.Get(Color.FromArgb(155, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(22, 15, 23, 42)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };

            var dp = new DockPanel();
            var knob = new Ellipse { Width = 14, Height = 14, Fill = Brushes.White, Margin = new Thickness(2) };
            var track = new Border { Width = 32, Height = 18, CornerRadius = new CornerRadius(9), Child = knob };
            DockPanel.SetDock(track, Dock.Right);

            Action syncVisual = () =>
            {
                track.Background = state ? FrozenBrushCache.Get(Color.FromRgb(37, 99, 235)) : FrozenBrushCache.Get(Color.FromArgb(50, 15, 23, 42));
                knob.HorizontalAlignment = state ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            };
            syncVisual();
            syncExternal = next => { state = next; syncVisual(); };

            var txt = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = FrozenBrushCache.Get(Color.FromRgb(15, 23, 42)), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            dp.Children.Add(track);
            dp.Children.Add(txt);
            card.Child = dp;

            card.MouseEnter += (s, e) => { card.Background = FrozenBrushCache.Get(Color.FromArgb(215, 255, 255, 255)); card.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(46, 15, 23, 42)); };
            card.MouseLeave += (s, e) => { card.Background = FrozenBrushCache.Get(Color.FromArgb(155, 255, 255, 255)); card.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(22, 15, 23, 42)); };
            card.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            card.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                state = !state;
                syncVisual();
                onChanged(state);
            };
            return card;
        }

        private StackPanel BuildInlineInput(string label, string initial, Action<string> onChanged)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = FrozenBrushCache.Get(Color.FromRgb(100, 116, 139)), Margin = new Thickness(2, 0, 0, 4) });
            var wrap = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = FrozenBrushCache.Get(Color.FromArgb(180, 241, 245, 249)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(40, 148, 163, 184)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5)
            };
            var tb = new TextBox
            {
                Text = initial ?? "",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 12.5,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(15, 23, 42))
            };
            tb.TextChanged += (s, e) => onChanged(tb.Text);
            wrap.Child = tb;
            sp.Children.Add(wrap);
            return sp;
        }

        // ============================================================
        // TAB 4: DESKTOP FILE ZONE ("桌面文件专区") CUSTOMIZATION
        // ============================================================
        private UIElement BuildDesktopShelfTab()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
            scroll.Resources.Add(typeof(ScrollBar), BuildSlimScrollBarStyle());
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 28) };

            stack.Children.Add(BuildSectionHeader(L10n.T("t3_s1")));
            stack.Children.Add(BuildToggleRow(L10n.T("t3_enable"), _prefs.ShelfEnabled, v => { _prefs.ShelfEnabled = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("glass", L10n.T("t3_st_glass")),
                    new KeyValuePair<string, string>("ambient", L10n.T("t3_st_amb")),
                    new KeyValuePair<string, string>("frameless", L10n.T("t3_st_free"))
                },
                _prefs.ShelfStyle,
                v => { _prefs.ShelfStyle = v; FirePrefsChanged(); }));

            stack.Children.Add(BuildSectionHeader(L10n.T("t3_s2"), 10));
            var optGrid = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 8) };
            optGrid.Children.Add(BuildCompactToggleTile(L10n.T("t3_o_pure"), _prefs.ShelfHideImageLabels, v => { _prefs.ShelfHideImageLabels = v; FirePrefsChanged(); }));
            optGrid.Children.Add(BuildCompactToggleTile(L10n.T("t3_o_ext"), _prefs.ShelfHideExtensions, v => { _prefs.ShelfHideExtensions = v; FirePrefsChanged(); }));
            optGrid.Children.Add(BuildCompactToggleTile(L10n.T("t3_o_lnk"), _prefs.ShelfHideShortcuts, v => { _prefs.ShelfHideShortcuts = v; FirePrefsChanged(); }));
            optGrid.Children.Add(BuildCompactToggleTile(L10n.T("t3_o_single"), _prefs.ShelfSingleClickOpen, v => { _prefs.ShelfSingleClickOpen = v; FirePrefsChanged(); }));
            optGrid.Children.Add(BuildCompactToggleTile(L10n.T("t3_o_cat"), _prefs.ShelfShowCategoryBar, v => { _prefs.ShelfShowCategoryBar = v; FirePrefsChanged(); }));
            optGrid.Children.Add(BuildCompactToggleTile(L10n.T("t3_o_col"), _prefs.ShelfCollapsed, v => { _prefs.ShelfCollapsed = v; FirePrefsChanged(); }));
            stack.Children.Add(optGrid);

            stack.Children.Add(BuildSectionHeader(L10n.T("t3_s3"), 8));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("recent", L10n.T("sort_recent")),
                    new KeyValuePair<string, string>("type", L10n.T("sort_type")),
                    new KeyValuePair<string, string>("name", L10n.T("sort_name")),
                    new KeyValuePair<string, string>("size", L10n.T("sort_size"))
                },
                _prefs.ShelfSortBy,
                v => { _prefs.ShelfSortBy = v; FirePrefsChanged(); }));

            stack.Children.Add(BuildSliderRow(L10n.T("t3_sl_card"), 68, 124, _prefs.ShelfTileSize, v => Math.Round(v) + " px", v => { _prefs.ShelfTileSize = Math.Round(v); FirePrefsChangedScoped(PrefsChangeScope.Shelf); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t3_sl_cols"), 2, 6, _prefs.ShelfColumns, v => L10n.F("t3_col_unit", Math.Round(v)), v => { _prefs.ShelfColumns = (int)Math.Round(v); FirePrefsChangedScoped(PrefsChangeScope.Shelf); }));
            stack.Children.Add(BuildSliderRow(L10n.T("t3_sl_maxh"), 220, 760, _prefs.ShelfMaxHeight, v => Math.Round(v) + " px", v => { _prefs.ShelfMaxHeight = Math.Round(v); FirePrefsChangedScoped(PrefsChangeScope.Shelf); }));

            stack.Children.Add(BuildSectionHeader(L10n.T("t3_s4"), 10));
            string curFolder = string.IsNullOrWhiteSpace(_prefs.ShelfCustomPath)
                ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                : _prefs.ShelfCustomPath;
            var pathCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 8),
                Background = FrozenBrushCache.Get(Color.FromArgb(245, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(20, 15, 23, 42)),
                BorderThickness = new Thickness(1)
            };
            var pathSp = new StackPanel();
            pathSp.Children.Add(new TextBlock { Text = L10n.T("t3_dir_sub"), FontSize = 11.5, Foreground = FrozenBrushCache.Get(W11TextSub) });
            pathSp.Children.Add(new TextBlock { Text = curFolder, FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = FrozenBrushCache.Get(W11TextMain), Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            pathCard.Child = pathSp;
            stack.Children.Add(pathCard);

            var btnRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 12) };
            var pickFolderBtn = BuildPrimaryButton(L10n.T("t3_pick_dir"), () =>
            {
                var dlg = new OpenFileDialog
                {
                    Title = L10n.T("t3_pick_dir"),
                    ValidateNames = false,
                    CheckFileExists = false,
                    CheckPathExists = true,
                    FileName = "Folder"
                };
                if (dlg.ShowDialog(this) == true)
                {
                    string picked = System.IO.Path.GetDirectoryName(dlg.FileName);
                    if (!string.IsNullOrEmpty(picked) && Directory.Exists(picked))
                    {
                        _prefs.ShelfCustomPath = picked;
                        FirePrefsChanged();
                        ShowTab(3);
                    }
                }
            });
            pickFolderBtn.Margin = new Thickness(0, 0, 8, 8);
            btnRow.Children.Add(pickFolderBtn);

            if (!string.IsNullOrWhiteSpace(_prefs.ShelfCustomPath))
            {
                var resetDeskBtn = BuildSubtleButton(L10n.T("t3_reset_desk"), () =>
                {
                    _prefs.ShelfCustomPath = "";
                    FirePrefsChanged();
                    ShowTab(3);
                });
                resetDeskBtn.Margin = new Thickness(0, 0, 8, 8);
                btnRow.Children.Add(resetDeskBtn);
            }

            var resetPosBtn = BuildSubtleButton(L10n.T("t3_reset_pos"), () =>
            {
                _prefs.ShelfX = -1;
                _prefs.ShelfY = 44;
                FirePrefsChanged();
            });
            resetPosBtn.Margin = new Thickness(0, 0, 8, 8);
            btnRow.Children.Add(resetPosBtn);

            var toggleNativeIcons = BuildSubtleButton(L10n.T("t3_toggle_icons"), () => DesktopHelpers.ToggleDesktopIcons());
            toggleNativeIcons.Margin = new Thickness(0, 0, 8, 8);
            btnRow.Children.Add(toggleNativeIcons);
            stack.Children.Add(btnRow);

            var tipsCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 12),
                Background = FrozenBrushCache.Get(Color.FromArgb(14, 0, 103, 192)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(38, 0, 103, 192)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = L10n.T("t3_tip_banner"),
                    FontSize = 11.5,
                    Foreground = FrozenBrushCache.Get(Color.FromRgb(30, 58, 138)),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 18
                }
            };
            stack.Children.Add(tipsCard);

            scroll.Content = stack;
            return scroll;
        }

        // ============================================================
        // TAB 5: INTERACTION & SYSTEM QUICK ACTIONS
        // ============================================================
        private UIElement BuildBehaviorWidgetsTab()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
            scroll.Resources.Add(typeof(ScrollBar), BuildSlimScrollBarStyle());
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 28) };

            stack.Children.Add(BuildSectionHeader(L10n.T("t4_behavior")));
            stack.Children.Add(BuildToggleRow(L10n.T("t4_min_startup"), _prefs.MinimizeStartupWindows, v => { _prefs.MinimizeStartupWindows = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildToggleRow(L10n.T("t4_smart_hide"), _prefs.SmartAutoHide, v => { _prefs.SmartAutoHide = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildToggleRow(L10n.T("t4_dyn_apps"), _prefs.ShowDynamicApps, v => { _prefs.ShowDynamicApps = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildToggleRow(L10n.T("t4_lp_labels"), _prefs.ShowLaunchpadLabels, v => { _prefs.ShowLaunchpadLabels = v; FirePrefsChanged(); }));
            stack.Children.Add(BuildToggleRow(L10n.T("t4_top_stats"), _prefs.ShowTopBarStats, v => { _prefs.ShowTopBarStats = v; FirePrefsChanged(); }));

            stack.Children.Add(BuildSectionHeader(L10n.T("t4_search_eng"), 12));
            stack.Children.Add(BuildChoiceGroup(
                new[] {
                    new KeyValuePair<string, string>("google", "Google"),
                    new KeyValuePair<string, string>("bing", "Bing"),
                    new KeyValuePair<string, string>("baidu", "Baidu")
                },
                _prefs.SearchEngine,
                v => { _prefs.SearchEngine = v; FirePrefsChanged(); }));

            stack.Children.Add(BuildSectionHeader(L10n.T("t4_quick_ops"), 14));
            var quickRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
            var btnDeskIcons = BuildSubtleButton(L10n.T("t4_btn_deskicons"), () => DesktopHelpers.ToggleDesktopIcons());
            btnDeskIcons.Margin = new Thickness(0, 0, 10, 8);
            var btnCache = BuildSubtleButton(L10n.T("t4_btn_cache"), () =>
            {
                try
                {
                    string cacheDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache");
                    if (Directory.Exists(cacheDir))
                    {
                        foreach (var f in Directory.GetFiles(cacheDir, "*.png"))
                            try { File.Delete(f); } catch { }
                    }
                }
                catch { }
            });
            btnCache.Margin = new Thickness(0, 0, 10, 8);
            quickRow.Children.Add(btnDeskIcons);
            quickRow.Children.Add(btnCache);
            stack.Children.Add(quickRow);

            stack.Children.Add(BuildSectionHeader(L10n.T("t4_patch_hdr"), 14));

            // Card 0: Version & Lossless Incremental Patch Update (Windows 11 Fluent 2 InfoCard)
            var patchCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 8),
                Background = FrozenBrushCache.Get(Color.FromArgb(18, 16, 185, 129)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(52, 16, 185, 129)),
                BorderThickness = new Thickness(1)
            };
            var patchDp = new DockPanel();
            var patchBtn = new Button
            {
                Content = L10n.T("t4_btn_patch"),
                Padding = new Thickness(14, 7, 14, 7),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Background = FrozenBrushCache.Get(Color.FromRgb(5, 150, 105)),
                Foreground = Brushes.White,
                Cursor = Cursors.Hand,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Template = BuildFlatBtnTemplate(6)
            };
            patchBtn.MouseEnter += (s, e) => patchBtn.Background = FrozenBrushCache.Get(Color.FromRgb(4, 120, 87));
            patchBtn.MouseLeave += (s, e) => patchBtn.Background = FrozenBrushCache.Get(Color.FromRgb(5, 150, 105));
            patchBtn.Click += (s, e) =>
            {
                var dlg = new OpenFileDialog
                {
                    Title = L10n.T("dlg_patch_title"),
                    Filter = L10n.T("dlg_patch_filter")
                };
                if (dlg.ShowDialog(this) == true && File.Exists(dlg.FileName))
                {
                    string ps1 = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ApplyPatch.ps1");
                    if (!File.Exists(ps1))
                    {
                        MessageBox.Show(this, L10n.T("dlg_patch_missing"), L10n.T("t4_patch_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    if (dlg.FileName.IndexOf('"') >= 0 || dlg.FileName.IndexOf('\r') >= 0 || dlg.FileName.IndexOf('\n') >= 0)
                    {
                        MessageBox.Show(this, "Invalid patch file path.", L10n.T("t4_patch_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    bool hasSidecarSha = File.Exists(dlg.FileName + ".sha256");
                    string shaNotice = hasSidecarSha ? L10n.T("dlg_patch_sha_ok") : L10n.T("dlg_patch_sha_none");
                    if (MessageBox.Show(this,
                        L10n.F("dlg_patch_confirm", System.IO.Path.GetFileName(dlg.FileName), shaNotice),
                        L10n.T("t4_patch_title"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    {
                        return;
                    }
                    try
                    {
                        Process.Start(new ProcessStartInfo("powershell.exe",
                            "-NoProfile -ExecutionPolicy Bypass -File \"" + ps1 + "\" -PatchZip \"" + dlg.FileName + "\"")
                        {
                            UseShellExecute = true
                        });
                    }
                    catch (Exception ex) { DiagLog.Error("SettingsPatch", ex); }
                }
            };
            DockPanel.SetDock(patchBtn, Dock.Right);

            var patchInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var patchTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            patchTitleRow.Children.Add(new TextBlock { Text = L10n.T("t4_patch_title"), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(6, 95, 70)), VerticalAlignment = VerticalAlignment.Center });
            patchTitleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6.5, 1.5, 6.5, 1.5),
                Margin = new Thickness(8, 0, 0, 0),
                Background = FrozenBrushCache.Get(Color.FromArgb(30, 5, 150, 105)),
                Child = new TextBlock { Text = "v" + Program.AppVersion, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = FrozenBrushCache.Get(Color.FromRgb(4, 120, 87)) }
            });
            patchInfo.Children.Add(patchTitleRow);
            patchInfo.Children.Add(new TextBlock
            {
                Text = L10n.T("t4_patch_sub"),
                FontSize = 11,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(6, 78, 59)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });

            patchDp.Children.Add(patchBtn);
            patchDp.Children.Add(patchInfo);
            patchCard.Child = patchDp;
            stack.Children.Add(patchCard);

            stack.Children.Add(BuildSectionHeader(L10n.T("t4_switch_hdr"), 12));

            // Card 0b: Freely Exit LucDock while preserving 100% of settings!
            if (_onExitKeepSettings != null)
            {
                var exitCard = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 12, 14, 12),
                    Margin = new Thickness(0, 0, 0, 8),
                    Background = FrozenBrushCache.Get(Color.FromArgb(20, 245, 158, 11)),
                    BorderBrush = FrozenBrushCache.Get(Color.FromArgb(56, 217, 119, 6)),
                    BorderThickness = new Thickness(1)
                };
                var exitDp = new DockPanel();
                var exitBtn = new Button
                {
                    Content = L10n.T("t4_btn_exit"),
                    Padding = new Thickness(14, 7, 14, 7),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Background = FrozenBrushCache.Get(Color.FromRgb(217, 119, 6)),
                    Foreground = Brushes.White,
                    Cursor = Cursors.Hand,
                    BorderThickness = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Template = BuildFlatBtnTemplate(6)
                };
                exitBtn.MouseEnter += (s, e) => exitBtn.Background = FrozenBrushCache.Get(Color.FromRgb(180, 83, 9));
                exitBtn.MouseLeave += (s, e) => exitBtn.Background = FrozenBrushCache.Get(Color.FromRgb(217, 119, 6));
                exitBtn.Click += (s, e) => { _onExitKeepSettings(); };
                DockPanel.SetDock(exitBtn, Dock.Right);

                var exitInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                exitInfo.Children.Add(new TextBlock { Text = L10n.T("t4_exit_title"), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(146, 64, 14)) });
                exitInfo.Children.Add(new TextBlock { Text = L10n.T("t4_exit_sub"), FontSize = 11, Foreground = FrozenBrushCache.Get(Color.FromRgb(120, 53, 15)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });

                exitDp.Children.Add(exitBtn);
                exitDp.Children.Add(exitInfo);
                exitCard.Child = exitDp;
                stack.Children.Add(exitCard);
            }

            // Card 1: One-click Re-Apply Full Beautification (Windows 11 Fluent 2 InfoCard)
            var applyCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 8),
                Background = FrozenBrushCache.Get(Color.FromArgb(18, 0, 103, 192)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(46, 0, 103, 192)),
                BorderThickness = new Thickness(1)
            };
            var applyDp = new DockPanel();
            var applyBtn = new Button
            {
                Content = L10n.T("t4_btn_apply"),
                Padding = new Thickness(14, 7, 14, 7),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Background = FrozenBrushCache.Get(W11Accent),
                Foreground = Brushes.White,
                Cursor = Cursors.Hand,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Template = BuildFlatBtnTemplate(6)
            };
            applyBtn.MouseEnter += (s, e) => applyBtn.Background = FrozenBrushCache.Get(W11AccentHover);
            applyBtn.MouseLeave += (s, e) => applyBtn.Background = FrozenBrushCache.Get(W11Accent);
            applyBtn.Click += (s, e) =>
            {
                try
                {
                    if (MessageBox.Show(this,
                        L10n.T("dlg_apply_confirm"),
                        L10n.T("t4_apply_title"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    {
                        return;
                    }
                    FlushPendingPrefsSave();
                    string dir = AppDomain.CurrentDomain.BaseDirectory;
                    string ps1 = System.IO.Path.Combine(dir, "PortableSetup.ps1");
                    if (!File.Exists(ps1)) ps1 = System.IO.Path.Combine(dir, "ApplyBeautify.ps1");
                    if (File.Exists(ps1))
                    {
                        string args = ps1.EndsWith("PortableSetup.ps1", StringComparison.OrdinalIgnoreCase)
                            ? ("-NoProfile -ExecutionPolicy Bypass -File \"" + ps1 + "\" -NoPrompt -ReapplyOnly")
                            : ("-NoProfile -ExecutionPolicy Bypass -File \"" + ps1 + "\"");
                        Process.Start(new ProcessStartInfo("powershell.exe", args)
                        {
                            UseShellExecute = true
                        });
                    }
                    else
                    {
                        MessageBox.Show(this, "PortableSetup.ps1 not found in: " + dir, L10n.T("t4_apply_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                catch (Exception ex) { DiagLog.Error("SettingsApply", ex); }
            };
            DockPanel.SetDock(applyBtn, Dock.Right);

            var applyInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var applyTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            applyTitleRow.Children.Add(new TextBlock { Text = L10n.T("t4_apply_title"), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(30, 64, 175)), VerticalAlignment = VerticalAlignment.Center });
            applyTitleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Margin = new Thickness(8, 0, 0, 0),
                Background = FrozenBrushCache.Get(Color.FromArgb(28, 16, 185, 129)),
                Child = new TextBlock { Text = L10n.T("t4_live_badge"), FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(4, 120, 87)) }
            });
            applyInfo.Children.Add(applyTitleRow);

            string baseDirNow = AppDomain.CurrentDomain.BaseDirectory;
            string exeNow = System.IO.Path.Combine(baseDirNow, "LucDock.exe");
            string prefsNow = System.IO.Path.Combine(baseDirNow, "prefs.json");
            string verTxt = File.Exists(exeNow) ? File.GetLastWriteTime(exeNow).ToString("MM/dd HH:mm") : "Live";
            string cfgTxt = File.Exists(prefsNow) ? File.GetLastWriteTime(prefsNow).ToString("MM/dd HH:mm") : "Live";
            applyInfo.Children.Add(new TextBlock
            {
                Text = string.Format("Build: {0}  ·  Config: {1}", verTxt, cfgTxt),
                FontSize = 11,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(30, 58, 138)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });

            applyDp.Children.Add(applyBtn);
            applyDp.Children.Add(applyInfo);
            applyCard.Child = applyDp;
            stack.Children.Add(applyCard);

            // Card 2: One-click Restore Pre-Beautification Stock Windows (Windows 11 Fluent 2 Warning Card)
            var restoreCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 12),
                Background = FrozenBrushCache.Get(Color.FromArgb(14, 196, 43, 28)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(42, 196, 43, 28)),
                BorderThickness = new Thickness(1)
            };
            var restoreDp = new DockPanel();
            var restoreBtn = new Button
            {
                Content = L10n.T("t4_btn_restore"),
                Padding = new Thickness(14, 7, 14, 7),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Background = FrozenBrushCache.Get(Color.FromRgb(196, 43, 28)),
                Foreground = Brushes.White,
                Cursor = Cursors.Hand,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Template = BuildFlatBtnTemplate(6)
            };
            restoreBtn.MouseEnter += (s, e) => restoreBtn.Opacity = 0.90;
            restoreBtn.MouseLeave += (s, e) => restoreBtn.Opacity = 1.0;
            restoreBtn.Click += (s, e) =>
            {
                try
                {
                    if (MessageBox.Show(this,
                        L10n.T("dlg_restore_confirm"),
                        L10n.T("t4_restore_title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    {
                        return;
                    }
                    string dir = AppDomain.CurrentDomain.BaseDirectory;
                    string ps1 = System.IO.Path.Combine(dir, "PortableRestore.ps1");
                    if (!File.Exists(ps1)) ps1 = System.IO.Path.Combine(dir, "RestoreAll.ps1");
                    if (File.Exists(ps1))
                    {
                        string args = ps1.EndsWith("PortableRestore.ps1", StringComparison.OrdinalIgnoreCase)
                            ? ("-NoProfile -ExecutionPolicy Bypass -File \"" + ps1 + "\" -NoConfirm")
                            : ("-NoProfile -ExecutionPolicy Bypass -File \"" + ps1 + "\"");
                        Process.Start(new ProcessStartInfo("powershell.exe", args)
                        {
                            UseShellExecute = true
                        });
                    }
                    else
                    {
                        MessageBox.Show(this, "PortableRestore.ps1 not found in: " + dir, L10n.T("t4_restore_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                catch (Exception ex) { DiagLog.Error("SettingsRestore", ex); }
            };
            DockPanel.SetDock(restoreBtn, Dock.Right);

            var restoreInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            restoreInfo.Children.Add(new TextBlock { Text = L10n.T("t4_restore_title"), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(153, 27, 27)) });
            restoreInfo.Children.Add(new TextBlock { Text = L10n.T("t4_restore_sub"), FontSize = 11, Foreground = FrozenBrushCache.Get(Color.FromRgb(127, 29, 29)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });

            restoreDp.Children.Add(restoreBtn);
            restoreDp.Children.Add(restoreInfo);
            restoreCard.Child = restoreDp;
            stack.Children.Add(restoreCard);

            scroll.Content = stack;
            return scroll;
        }

        private void FirePrefsChanged()
        {
            _previewDebounceTimer.Stop();
            _saveDebounceTimer.Stop();
            _hasPendingPreview = false;
            _hasPendingSave = false;
            if (_onPrefsChanged != null) _onPrefsChanged();
        }

        private void FirePrefsChangedScoped(PrefsChangeScope scope)
        {
            if (_onScopedPrefsChanged == null)
            {
                FirePrefsChanged();
                return;
            }
            if (_hasPendingPreview && _pendingPreviewScope != scope)
                _pendingPreviewScope = PrefsChangeScope.All;
            else
                _pendingPreviewScope = scope;
            _hasPendingPreview = true;
            _hasPendingSave = true;

            _previewDebounceTimer.Stop();
            _previewDebounceTimer.Start();
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }

        private void FlushPendingPrefsSave()
        {
            if (!_hasPendingSave) return;
            _hasPendingSave = false;
            PrefsChangeScope sc = _hasPendingPreview ? _pendingPreviewScope : PrefsChangeScope.SaveOnly;
            _hasPendingPreview = false;
            if (_onScopedPrefsChanged != null)
                _onScopedPrefsChanged(sc, true);
            else if (_onPrefsChanged != null)
                _onPrefsChanged();
        }

        // ================= WINDOWS 11 FLUENT 2 COMPONENT BUILDERS =================
        private TextBlock BuildSectionHeader(string text, double topMargin = 0)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrushCache.Get(W11TextMain),
                Margin = new Thickness(2, topMargin, 0, 8)
            };
        }

        private WrapPanel BuildChoiceGroup(KeyValuePair<string, string>[] options, string current, Action<string> onSelect)
        {
            var wp = new WrapPanel();
            var btns = new List<Button>();
            foreach (var opt in options)
            {
                string val = opt.Key;
                var b = new Button
                {
                    Content = opt.Value,
                    Margin = new Thickness(0, 0, 7, 7),
                    Padding = new Thickness(13, 6.5, 13, 6.5),
                    FontSize = 12.5,
                    Cursor = Cursors.Hand,
                    BorderThickness = new Thickness(1),
                    Template = BuildBorderedBtnTemplate(6)
                };
                btns.Add(b);
                b.Tag = (val == current);
                b.MouseEnter += (s, e) =>
                {
                    if ((bool)b.Tag) b.Background = FrozenBrushCache.Get(W11AccentHover);
                    else b.Background = FrozenBrushCache.Get(Color.FromArgb(255, 245, 248, 252));
                };
                b.MouseLeave += (s, e) => StyleChoiceBtn(b, (bool)b.Tag);
                b.Click += (s, e) =>
                {
                    for (int i = 0; i < btns.Count; i++)
                    {
                        bool isAct = (options[i].Key == val);
                        btns[i].Tag = isAct;
                        StyleChoiceBtn(btns[i], isAct);
                    }
                    onSelect(val);
                };
                StyleChoiceBtn(b, val == current);
                wp.Children.Add(b);
            }
            return wp;
        }

        private void StyleChoiceBtn(Button b, bool active)
        {
            b.Background = active ? FrozenBrushCache.Get(W11Accent) : FrozenBrushCache.Get(Color.FromArgb(238, 255, 255, 255));
            b.BorderBrush = active ? FrozenBrushCache.Get(W11Accent) : FrozenBrushCache.Get(Color.FromArgb(26, 15, 23, 42));
            b.Foreground = active ? Brushes.White : FrozenBrushCache.Get(W11TextMain);
            b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        private Style BuildFluentSliderStyle()
        {
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Slider'>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Slider'>" +
                "<Grid VerticalAlignment='Center' Height='22'>" +
                "<Border Height='4' CornerRadius='2' Background='#220F172A' VerticalAlignment='Center'/>" +
                "<Track x:Name='PART_Track'>" +
                "<Track.DecreaseRepeatButton><RepeatButton Command='Slider.DecreaseLarge' Focusable='False'>" +
                "<RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Height='4' CornerRadius='2' Background='#0067C0' VerticalAlignment='Center'/></ControlTemplate></RepeatButton.Template>" +
                "</RepeatButton></Track.DecreaseRepeatButton>" +
                "<Track.IncreaseRepeatButton><RepeatButton Command='Slider.IncreaseLarge' Focusable='False'>" +
                "<RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Height='4' Background='Transparent'/></ControlTemplate></RepeatButton.Template>" +
                "</RepeatButton></Track.IncreaseRepeatButton>" +
                "<Track.Thumb><Thumb Cursor='Hand'><Thumb.Template><ControlTemplate TargetType='Thumb'>" +
                "<Grid Width='18' Height='18'>" +
                "<Ellipse Fill='#FFFFFF' Stroke='#300F172A' StrokeThickness='1'/>" +
                "<Ellipse Width='10' Height='10' Fill='#0067C0'/>" +
                "</Grid></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>" +
                "</Track></Grid></ControlTemplate></Setter.Value></Setter></Style>";
            return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        private Border BuildSliderRow(string label, double min, double max, double val, Func<double, string> fmt, Action<double> onChanged)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(15, 10, 15, 10),
                Margin = new Thickness(0, 0, 0, 6),
                Background = FrozenBrushCache.Get(Color.FromArgb(245, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(20, 15, 23, 42)),
                BorderThickness = new Thickness(1)
            };
            var sp = new StackPanel();
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var lbl = new TextBlock { Text = label, FontSize = 13, Foreground = FrozenBrushCache.Get(W11TextMain) };
            var valTxt = new TextBlock { Text = fmt(val), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(W11Accent), HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(valTxt, Dock.Right);
            hdr.Children.Add(valTxt);
            hdr.Children.Add(lbl);

            var sl = new Slider { Minimum = min, Maximum = max, Value = val, IsMoveToPointEnabled = true, Style = BuildFluentSliderStyle() };
            sl.ValueChanged += (s, e) =>
            {
                valTxt.Text = fmt(sl.Value);
                onChanged(sl.Value);
            };

            sp.Children.Add(hdr);
            sp.Children.Add(sl);
            card.Child = sp;
            return card;
        }

        private Border BuildToggleRow(string label, bool initial, Action<bool> onChanged)
        {
            bool state = initial;
            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(15, 11, 15, 11),
                Margin = new Thickness(0, 0, 0, 6),
                Background = FrozenBrushCache.Get(Color.FromArgb(245, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(20, 15, 23, 42)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };

            var dp = new DockPanel();
            var rightWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rightWrap, Dock.Right);

            var stateLbl = new TextBlock
            {
                FontSize = 12,
                Foreground = FrozenBrushCache.Get(W11TextSub),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            var knobTf = new TranslateTransform(state ? 20.0 : 0.0, 0.0);
            var knob = new Ellipse
            {
                Width = 12, Height = 12,
                Margin = new Thickness(3, 0, 3, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = knobTf
            };
            var track = new Border
            {
                Width = 40, Height = 20, CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Child = knob
            };
            rightWrap.Children.Add(stateLbl);
            rightWrap.Children.Add(track);

            Action<bool> syncVisual = animate =>
            {
                stateLbl.Text = state ? L10n.T("tog_on") : L10n.T("tog_off");
                track.Background = state ? FrozenBrushCache.Get(W11Accent) : FrozenBrushCache.Get(Color.FromArgb(8, 15, 23, 42));
                track.BorderBrush = state ? FrozenBrushCache.Get(W11Accent) : FrozenBrushCache.Get(Color.FromArgb(115, 15, 23, 42));
                knob.Fill = state ? Brushes.White : FrozenBrushCache.Get(Color.FromRgb(92, 102, 118));
                double targetX = state ? 20.0 : 0.0;
                if (animate)
                    knobTf.BeginAnimation(TranslateTransform.XProperty,
                        new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(155)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                else
                    knobTf.X = targetX;
            };
            syncVisual(false);

            var txt = new TextBlock { Text = label, FontSize = 13, Foreground = FrozenBrushCache.Get(W11TextMain), VerticalAlignment = VerticalAlignment.Center };
            dp.Children.Add(rightWrap);
            dp.Children.Add(txt);
            card.Child = dp;

            card.MouseEnter += (s, e) => { card.Background = Brushes.White; card.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(36, 15, 23, 42)); };
            card.MouseLeave += (s, e) => { card.Background = FrozenBrushCache.Get(Color.FromArgb(245, 255, 255, 255)); card.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(20, 15, 23, 42)); };
            card.MouseLeftButtonUp += (s, e) =>
            {
                state = !state;
                syncVisual(true);
                onChanged(state);
            };
            return card;
        }

        private Button BuildPrimaryButton(string text, Action onClick)
        {
            var b = new Button
            {
                Content = text, Padding = new Thickness(14, 7, 14, 7), FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                Background = FrozenBrushCache.Get(W11Accent), Foreground = Brushes.White,
                Cursor = Cursors.Hand, BorderThickness = new Thickness(0), Template = BuildFlatBtnTemplate(6)
            };
            b.MouseEnter += (s, e) => b.Background = FrozenBrushCache.Get(W11AccentHover);
            b.MouseLeave += (s, e) => b.Background = FrozenBrushCache.Get(W11Accent);
            b.Click += (s, e) => onClick();
            return b;
        }

        private Button BuildSubtleButton(string text, Action onClick)
        {
            var b = new Button
            {
                Content = text, Padding = new Thickness(12, 7, 12, 7), FontSize = 12,
                Background = FrozenBrushCache.Get(Color.FromArgb(228, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(26, 15, 23, 42)),
                Foreground = FrozenBrushCache.Get(W11TextMain),
                Cursor = Cursors.Hand, BorderThickness = new Thickness(1), Template = BuildBorderedBtnTemplate(6)
            };
            b.MouseEnter += (s, e) => b.Background = FrozenBrushCache.Get(Color.FromArgb(255, 245, 248, 252));
            b.MouseLeave += (s, e) => b.Background = FrozenBrushCache.Get(Color.FromArgb(228, 255, 255, 255));
            b.Click += (s, e) => onClick();
            return b;
        }

        private Button BuildMiniActionBtn(string glyph, Action onClick)
        {
            var b = new Button
            {
                Content = glyph, Width = 28, Height = 26, Margin = new Thickness(0, 0, 5, 0), FontSize = 12,
                Background = FrozenBrushCache.Get(Color.FromArgb(230, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(24, 15, 23, 42)),
                Foreground = FrozenBrushCache.Get(W11TextMain),
                Cursor = Cursors.Hand, BorderThickness = new Thickness(1), Template = BuildBorderedBtnTemplate(5)
            };
            b.MouseEnter += (s, e) => b.Background = FrozenBrushCache.Get(Color.FromArgb(18, 15, 23, 42));
            b.MouseLeave += (s, e) => b.Background = FrozenBrushCache.Get(Color.FromArgb(230, 255, 255, 255));
            b.Click += (s, e) => onClick();
            return b;
        }

        private Button BuildPillTagBtn(string text, bool isPrimary, Action onClick)
        {
            var idleBg = isPrimary ? FrozenBrushCache.Get(Color.FromArgb(20, 0, 103, 192)) : FrozenBrushCache.Get(Color.FromArgb(16, 196, 43, 28));
            var hovBg = isPrimary ? FrozenBrushCache.Get(Color.FromArgb(34, 0, 103, 192)) : FrozenBrushCache.Get(Color.FromArgb(30, 196, 43, 28));
            var b = new Button
            {
                Content = text, Padding = new Thickness(10, 4.5, 10, 4.5), FontSize = 11.5,
                Background = idleBg,
                BorderBrush = isPrimary ? FrozenBrushCache.Get(Color.FromArgb(46, 0, 103, 192)) : FrozenBrushCache.Get(Color.FromArgb(38, 196, 43, 28)),
                Foreground = isPrimary ? FrozenBrushCache.Get(W11Accent) : FrozenBrushCache.Get(Color.FromRgb(180, 35, 24)),
                FontWeight = FontWeights.Medium, Cursor = Cursors.Hand, BorderThickness = new Thickness(1), Template = BuildBorderedBtnTemplate(5)
            };
            b.MouseEnter += (s, e) => b.Background = hovBg;
            b.MouseLeave += (s, e) => b.Background = idleBg;
            b.Click += (s, e) => onClick();
            return b;
        }

        private ControlTemplate BuildBorderedBtnTemplate(double radius)
        {
            var template = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetBinding(ContentPresenter.HorizontalAlignmentProperty, new System.Windows.Data.Binding("HorizontalContentAlignment") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            template.VisualTree = bd;
            return template;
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
            return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        private ControlTemplate BuildFlatBtnTemplate(double radius)
        {
            var template = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetBinding(ContentPresenter.HorizontalAlignmentProperty, new System.Windows.Data.Binding("HorizontalContentAlignment") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            template.VisualTree = bd;
            return template;
        }
    }
}
