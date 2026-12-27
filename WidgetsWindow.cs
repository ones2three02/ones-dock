using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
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
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace LucDockApp
{
    public class TodoItem
    {
        public string Id { get; set; }
        public string Text { get; set; }
        public bool Done { get; set; }
    }

    public static class TodoStore
    {
        private static readonly object _lock = new object();
        private static string _loadedPath;
        private static List<TodoItem> _items;
        public static event Action Changed;

        private static string EnsureId(string id)
        {
            return string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id;
        }

        private static List<TodoItem> CloneList(List<TodoItem> src)
        {
            var copy = new List<TodoItem>();
            if (src == null) return copy;
            for (int i = 0; i < src.Count; i++)
            {
                var it = src[i];
                if (it != null)
                {
                    copy.Add(new TodoItem
                    {
                        Id = EnsureId(it.Id),
                        Text = it.Text ?? "",
                        Done = it.Done
                    });
                }
            }
            return copy;
        }

        private static void EnsureLoadedLocked(string path, bool createDefaultsIfMissing)
        {
            if (_items != null && string.Equals(_loadedPath, path, StringComparison.OrdinalIgnoreCase))
                return;
            _loadedPath = path;
            bool fileExisted = !string.IsNullOrEmpty(path) && File.Exists(path);
            try
            {
                if (fileExisted)
                {
                    var ser = new JavaScriptSerializer();
                    var list = ser.Deserialize<List<TodoItem>>(File.ReadAllText(path, Encoding.UTF8));
                    if (list != null)
                    {
                        _items = CloneList(list);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Error("TodoStore.Load", path, ex);
            }

            // Preserve corrupt/unreadable todos.json before falling back so subsequent saves never wipe recoverable data
            if (fileExisted)
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 0)
                    {
                        string bak = path + ".corrupt." + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + ".bak";
                        File.Copy(path, bak, true);
                        DiagLog.Warn("TodoStore.BackupCorrupt", "Backed up unreadable todos file to " + bak);
                    }
                }
                catch (Exception ex) { DiagLog.Error("TodoStore.BackupCorrupt", path, ex); }
            }

            if (createDefaultsIfMissing)
            {
                _items = new List<TodoItem>
                {
                    new TodoItem { Id = Guid.NewGuid().ToString("N"), Text = L10n.T("w_todo_def1"), Done = false },
                    new TodoItem { Id = Guid.NewGuid().ToString("N"), Text = L10n.T("w_todo_def2"), Done = false }
                };
            }
            else
            {
                _items = new List<TodoItem>();
            }
        }

        public static List<TodoItem> GetSnapshot(string path, bool createDefaultsIfMissing)
        {
            lock (_lock)
            {
                EnsureLoadedLocked(path, createDefaultsIfMissing);
                return CloneList(_items);
            }
        }

        public static bool Mutate(string path, bool createDefaultsIfMissing, Action<List<TodoItem>> mutator)
        {
            if (mutator == null) return false;
            lock (_lock)
            {
                EnsureLoadedLocked(path, createDefaultsIfMissing);
                var candidate = CloneList(_items);
                mutator(candidate);
                for (int i = 0; i < candidate.Count; i++)
                {
                    if (candidate[i] != null)
                        candidate[i].Id = EnsureId(candidate[i].Id);
                }
                try
                {
                    if (!string.IsNullOrEmpty(path))
                    {
                        var ser = new JavaScriptSerializer();
                        Native.WriteAllTextAtomic(path, ser.Serialize(candidate), Encoding.UTF8);
                        DockPrefs.SyncLiveSnapshot();
                    }
                    _items = candidate;
                }
                catch (Exception ex)
                {
                    DiagLog.Error("TodoStore.Save", path, ex);
                    return false;
                }
            }
            var handler = Changed;
            if (handler != null) handler();
            return true;
        }
    }

    public class MediaSessionInfo
    {
        public string AppId;
        public string IconKey;
        public string SourceName;
        public string TrackTitle;
        public string TrackArtist;
        public bool IsPlaying;
        public bool IsMusicApp;
        public bool IsVideo;
    }

    public class MediaSnapshot
    {
        public bool HasSession;
        public bool IsPlaying;
        public bool IsMusicApp;
        public bool IsVideo;
        public string SourceAppId;
        public string IconKey;
        public string SourceName;
        public string Title;
        public string Artist;
        public string Album;
        public string LocalFilePath;
        public double Progress; // 0..1
        public double PositionSec;
        public double DurationSec;
        public DateTime TimelineUpdatedUtc;
        public bool HasTimeline;
        public bool CanSeek;
        public string ArtKey;
        public BitmapSource AlbumArt;
        public List<MediaSessionInfo> Sessions = new List<MediaSessionInfo>();
    }

    internal struct ResolvedMediaIdentity
    {
        public string SourceName;
        public string IconKey;
        public string CleanTitle;
        public string CleanArtist;
        public bool IsMusic;
        public bool IsVideo;
    }

    // 5-Layer Intelligent Media Recognition Engine:
    // 1. AUMID / Reverse-DNS / Package Family Name semantic parser
    // 2. Title + Artist web-platform & AI-app classifier (Gemini / YouTube / Bilibili / Web Music)
    // 3. Live Window + Process cross-correlation (for WebView2 / Electron / Chromium / unknown apps)
    // 4. Media-kind classifier (Music vs LocalAudio vs Video vs Short Clip)
    // 5. Aesthetic title/subtitle normalization (strips browser/OS noise like "- Google Gemini" / "windows")
    internal static class MediaIdentityResolver
    {
        private static readonly string[] _junkArtists =
        {
            "windows", "microsoft windows", "google chrome", "microsoft edge", "mozilla firefox",
            "chrome", "edge", "msedge", "webview2", "msedgewebview2", "unknown", "unknown artist", "未知歌手"
        };

        private static readonly string[] _titleSuffixes =
        {
            " - Google Gemini", " - Gemini",
            " - YouTube - Google Chrome", " - YouTube - Microsoft\u200B Edge", " - YouTube - Microsoft Edge", " - YouTube",
            " - Google Chrome", " - Microsoft\u200B Edge", " - Microsoft Edge", " - Mozilla Firefox",
            "_哔哩哔哩_bilibili", "_哔哩哔哩bilibili", " - 哔哩哔哩", " - bilibili",
            " - 抖音", " - PotPlayer"
        };

        public static string CleanDisplayTitle(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            for (int pass = 0; pass < 2; pass++)
            {
                bool changed = false;
                for (int i = 0; i < _titleSuffixes.Length; i++)
                {
                    if (s.EndsWith(_titleSuffixes[i], StringComparison.OrdinalIgnoreCase) && s.Length > _titleSuffixes[i].Length + 1)
                    {
                        s = s.Substring(0, s.Length - _titleSuffixes[i].Length).Trim();
                        changed = true;
                    }
                }
                if (!changed) break;
            }
            return s;
        }

        public static string CleanDisplayArtist(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            string lo = s.ToLowerInvariant();
            for (int i = 0; i < _junkArtists.Length; i++)
            {
                if (lo == _junkArtists[i]) return "";
            }
            return s;
        }

        public static ResolvedMediaIdentity Resolve(string appId, string rawTitle, string rawArtist, double durationSec, bool potIsVideo)
        {
            string id = (appId ?? "").Trim();
            string idLo = id.ToLowerInvariant();
            string t = (rawTitle ?? "").Trim();
            string tLo = t.ToLowerInvariant();
            string a = (rawArtist ?? "").Trim();
            string aLo = a.ToLowerInvariant();

            var res = new ResolvedMediaIdentity
            {
                SourceName = SmtcBridge.FriendlySourceName(id),
                IconKey = id,
                CleanTitle = CleanDisplayTitle(t),
                CleanArtist = CleanDisplayArtist(a),
                IsMusic = false,
                IsVideo = false
            };

            // Layer 1 & 2A: Explicit AI / Video / Web platform recognition (NEVER misidentify as QQMusic!)
            if (idLo.Contains("gemini") || tLo.Contains("google gemini") || tLo.EndsWith("- gemini") || aLo.Contains("gemini"))
            {
                res.SourceName = "Gemini";
                res.IconKey = "gemini";
                res.IsMusic = false;
                res.IsVideo = true;
                return res;
            }

            if (idLo.Contains("potplayer"))
            {
                res.SourceName = "PotPlayer";
                res.IconKey = "potplayer";
                res.IsVideo = potIsVideo;
                res.IsMusic = !potIsVideo;
                return res;
            }

            // Dedicated music players (100% music)
            bool isDedicatedMusic =
                idLo.Contains("qqmusic") || idLo.Contains("spotify") || idLo.Contains("cloudmusic") ||
                idLo.Contains("applemusic") || idLo.Contains("kugou") || idLo.Contains("kuwo") ||
                idLo.Contains("foobar") || idLo.Contains("musicbee") || idLo.Contains("aimp") ||
                idLo.Contains("yesplaymusic") || idLo.Contains("lx-music") || idLo.Contains("cider") ||
                idLo.Contains("tidal") || idLo.Contains("deezer") || idLo.Contains("dopamine") ||
                idLo.Contains("winamp") || idLo.Contains("tunebrowser");

            if (isDedicatedMusic)
            {
                res.IsMusic = true;
                res.IsVideo = false;
                return res;
            }

            // Browsers & WebView2: inspect title/artist to identify exact web platform (YouTube / Bilibili / Web Music / Gemini)
            bool isBrowser = idLo.Contains("chrome") || idLo.Contains("edge") || idLo.Contains("msedge") || idLo.Contains("firefox");
            if (isBrowser)
            {
                if (tLo.Contains("youtube music") || aLo.Contains("youtube music"))
                {
                    res.SourceName = "YouTube Music";
                    res.IsMusic = true;
                    res.IsVideo = false;
                    return res;
                }
                if (tLo.Contains("spotify") || aLo.Contains("spotify"))
                {
                    res.SourceName = "Spotify Web";
                    res.IconKey = "spotify";
                    res.IsMusic = true;
                    res.IsVideo = false;
                    return res;
                }
                if (tLo.Contains("网易云音乐") || aLo.Contains("网易云音乐"))
                {
                    res.SourceName = L10n.CurrentCode.StartsWith("zh") ? "网易云网页" : "NetEase Web";
                    res.IconKey = "cloudmusic";
                    res.IsMusic = true;
                    res.IsVideo = false;
                    return res;
                }
                if (tLo.Contains("youtube") || aLo.Contains("youtube"))
                {
                    res.SourceName = "YouTube";
                    res.IsMusic = false;
                    res.IsVideo = true;
                    return res;
                }
                if (tLo.Contains("哔哩哔哩") || tLo.Contains("bilibili") || aLo.Contains("bilibili"))
                {
                    res.SourceName = L10n.CurrentCode.StartsWith("zh") ? "哔哩哔哩" : "Bilibili";
                    res.IsMusic = false;
                    res.IsVideo = true;
                    return res;
                }
                if (tLo.Contains("抖音") || aLo.Contains("douyin"))
                {
                    res.SourceName = L10n.CurrentCode.StartsWith("zh") ? "抖音" : "Douyin";
                    res.IsMusic = false;
                    res.IsVideo = true;
                    return res;
                }
                res.IsMusic = false;
                res.IsVideo = true;
                return res;
            }

            // Native video/social apps
            if (idLo.Contains("bilibili") || idLo.Contains("douyin") || idLo.Contains("weixin") || idLo.Contains("wechat"))
            {
                res.IsMusic = false;
                res.IsVideo = true;
                return res;
            }

            // Hybrid local media players (VLC / Windows Media Player)
            if (idLo.Contains("vlc") || idLo.Contains("wmplayer") || idLo.Contains("mediaplayer") || idLo.Contains("zunemusic"))
            {
                bool isVid = LocalPlayerBridge.IsVideoExt(t);
                res.IsVideo = isVid;
                res.IsMusic = !isVid && (durationSec <= 0 || durationSec > 25.0);
                return res;
            }

            // Layer 3: Cross-correlate unknown/WebView2 AUMID against live top-level windows!
            if (string.IsNullOrEmpty(Native.ResolveMediaAppPath(res.IconKey)) || idLo.Contains("webview") || idLo.EndsWith(".windows"))
            {
                string winExe, winName;
                if (TryCorrelateActiveWindow(t, out winExe, out winName))
                {
                    if (!string.IsNullOrEmpty(winExe)) res.IconKey = winExe;
                    if (!string.IsNullOrEmpty(winName)) res.SourceName = winName;
                }
            }

            // Layer 4: Short clips (<=25s) from non-music apps are always video/clips, never songs!
            if (durationSec > 0 && durationSec <= 25.0)
            {
                res.IsMusic = false;
                res.IsVideo = true;
            }
            else
            {
                res.IsMusic = false;
                res.IsVideo = true;
            }
            return res;
        }

        private static bool TryCorrelateActiveWindow(string mediaTitle, out string exePath, out string appName)
        {
            exePath = null;
            appName = null;
            if (string.IsNullOrWhiteSpace(mediaTitle) || mediaTitle.Length < 4) return false;

            string needle = CleanDisplayTitle(mediaTitle);
            if (needle.Length > 18) needle = needle.Substring(0, 18);
            string foundExe = null;
            string foundName = null;

            try
            {
                var sb = new StringBuilder(256);
                Native.EnumWindows((hwnd, lParam) =>
                {
                    if (!Native.IsWindowVisible(hwnd)) return true;
                    sb.Clear();
                    if (Native.GetWindowText(hwnd, sb, sb.Capacity) <= 0) return true;
                    string wt = sb.ToString();
                    if (wt.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        uint pid;
                        Native.GetWindowThreadProcessId(hwnd, out pid);
                        if (pid != 0)
                        {
                            string p = Native.GetProcessExePath(pid);
                            if (!string.IsNullOrEmpty(p) && File.Exists(p))
                            {
                                foundExe = p;
                                foundName = System.IO.Path.GetFileNameWithoutExtension(p);
                                try
                                {
                                    var vi = FileVersionInfo.GetVersionInfo(p);
                                    if (!string.IsNullOrWhiteSpace(vi.FileDescription) && vi.FileDescription.Length <= 20)
                                        foundName = vi.FileDescription;
                                }
                                catch { }
                                return false;
                            }
                        }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            exePath = foundExe;
            appName = foundName;
            return !string.IsNullOrEmpty(foundExe);
        }
    }

    internal class PotPlayerProbeInfo
    {
        public IntPtr Hwnd;
        public string WindowTitle;
        public string FilePath;
        public string TagTitle;
        public string TagArtist;
        public string TagAlbum;
        public BitmapSource EmbeddedArt;
        public bool IsPlaying;
        public bool IsAudio;
        public bool IsVideo;
        public double PositionSec;
        public double DurationSec;
    }

    internal static class LocalPlayerBridge
    {
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        private const uint WM_USER = 0x0400;
        private const uint WM_COMMAND = 0x0111;

        private static readonly HashSet<string> _audioExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".flac", ".mp3", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".ape", ".alac",
            ".wma", ".dsf", ".dff", ".wv", ".tak", ".tta", ".aiff", ".aif", ".mpc", ".mka"
        };
        private static readonly HashSet<string> _videoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".ts", ".m2ts",
            ".rmvb", ".mpg", ".mpeg", ".3gp", ".vob", ".m4v", ".iso"
        };

        private static string _cachedTagPath = "";
        private static string _cachedTagTitle = "";
        private static string _cachedTagArtist = "";
        private static string _cachedTagAlbum = "";
        private static BitmapSource _cachedTagArt;

        public static bool IsAudioExt(string pathOrName)
        {
            string ext = ExtractExtensionFromTitle(pathOrName);
            return !string.IsNullOrEmpty(ext) && _audioExts.Contains(ext);
        }

        public static bool IsVideoExt(string pathOrName)
        {
            string ext = ExtractExtensionFromTitle(pathOrName);
            return !string.IsNullOrEmpty(ext) && _videoExts.Contains(ext);
        }

        private static string ExtractExtensionFromTitle(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            string clean = s.Trim();
            int dash = clean.LastIndexOf(" - PotPlayer", StringComparison.OrdinalIgnoreCase);
            if (dash > 0) clean = clean.Substring(0, dash).Trim();
            int dot = clean.LastIndexOf('.');
            if (dot >= 0 && dot < clean.Length - 1)
            {
                string ext = clean.Substring(dot);
                if (ext.Length <= 6 && !ext.Contains(" ")) return ext;
            }
            return "";
        }

        public static bool IsPotPlayerPlayingVideo()
        {
            var info = ProbePotPlayer(false);
            return info != null && info.IsVideo;
        }

        public static bool SendPotPlayerCommand(string cmd)
        {
            var info = ProbePotPlayer(false);
            if (info == null || info.Hwnd == IntPtr.Zero) return false;
            int wCmd = 0;
            if (cmd == "toggle") wCmd = 20001; // Play/Pause
            else if (cmd == "prev") wCmd = 10123; // Previous file
            else if (cmd == "next") wCmd = 10124; // Next file
            if (wCmd == 0) return false;
            PostMessage(info.Hwnd, WM_COMMAND, (IntPtr)wCmd, IntPtr.Zero);
            return true;
        }

        public static bool PausePotPlayer()
        {
            var info = ProbePotPlayer(false);
            if (info == null || info.Hwnd == IntPtr.Zero || !info.IsPlaying) return false;
            PostMessage(info.Hwnd, WM_COMMAND, (IntPtr)20001, IntPtr.Zero);
            return true;
        }

        public static bool PlayPotPlayer()
        {
            var info = ProbePotPlayer(false);
            if (info == null || info.Hwnd == IntPtr.Zero || info.IsPlaying) return false;
            PostMessage(info.Hwnd, WM_COMMAND, (IntPtr)20001, IntPtr.Zero);
            return true;
        }

        public static bool SeekPotPlayer(double targetSec)
        {
            var info = ProbePotPlayer(false);
            if (info == null || info.Hwnd == IntPtr.Zero) return false;
            double clamped = Math.Max(0.0, targetSec);
            if (info.DurationSec > 1.0) clamped = Math.Min(info.DurationSec, clamped);
            long ms = (long)Math.Round(clamped * 1000.0);
            SendMessage(info.Hwnd, WM_USER, (IntPtr)0x5005, new IntPtr(ms));
            return true;
        }

        public static PotPlayerProbeInfo ProbePotPlayer(bool loadTagsAndArt)
        {
            try
            {
                // O(1) instant Win32 class lookup (<0.005ms) — zero Process.GetProcessesByName kernel table scans!
                IntPtr hwnd = Native.FindWindow("PotPlayer64", null);
                if (hwnd == IntPtr.Zero) hwnd = Native.FindWindow("PotPlayer", null);
                if (hwnd == IntPtr.Zero) return null;

                var sb = new StringBuilder(512);
                Native.GetWindowText(hwnd, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (string.IsNullOrEmpty(title) || title.Equals("PotPlayer", StringComparison.OrdinalIgnoreCase))
                    return null;

                var info = new PotPlayerProbeInfo { Hwnd = hwnd, WindowTitle = title };

                long totMs = SendMessage(hwnd, WM_USER, (IntPtr)0x5002, IntPtr.Zero).ToInt64();
                long curMs = SendMessage(hwnd, WM_USER, (IntPtr)0x5004, IntPtr.Zero).ToInt64();
                long st = SendMessage(hwnd, WM_USER, (IntPtr)0x5006, IntPtr.Zero).ToInt64();

                if (totMs > 1000 && totMs < 36000000L) info.DurationSec = totMs / 1000.0;
                if (curMs >= 0 && curMs <= totMs + 5000) info.PositionSec = curMs / 1000.0;
                info.IsPlaying = (st == 2);

                info.IsAudio = IsAudioExt(title);
                info.IsVideo = IsVideoExt(title);

                // Resolve exact full file path from PotPlayer's live playlist (.dpl)
                string exeDir = "";
                try
                {
                    uint ppid;
                    Native.GetWindowThreadProcessId(hwnd, out ppid);
                    string pExe = ppid != 0 ? Native.GetProcessExePath(ppid) : "";
                    if (!string.IsNullOrEmpty(pExe)) exeDir = System.IO.Path.GetDirectoryName(pExe) ?? "";
                }
                catch { }
                info.FilePath = FindCurrentPathFromDpl(exeDir, title);

                if (!string.IsNullOrEmpty(info.FilePath))
                {
                    if (!info.IsAudio && IsAudioExt(info.FilePath)) info.IsAudio = true;
                    if (!info.IsVideo && IsVideoExt(info.FilePath)) info.IsVideo = true;
                }

                if (loadTagsAndArt && !string.IsNullOrEmpty(info.FilePath) && File.Exists(info.FilePath) && info.IsAudio)
                {
                    ReadAudioTagsCached(info.FilePath, out info.TagTitle, out info.TagArtist, out info.TagAlbum, out info.EmbeddedArt);
                }

                return info;
            }
            catch { return null; }
        }

        private static string FindCurrentPathFromDpl(string exeDir, string winTitle)
        {
            string bareName = winTitle ?? "";
            int dash = bareName.LastIndexOf(" - PotPlayer", StringComparison.OrdinalIgnoreCase);
            if (dash > 0) bareName = bareName.Substring(0, dash).Trim();

            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(exeDir))
            {
                candidates.Add(System.IO.Path.Combine(exeDir, @"Playlist\PotPlayerMini64.dpl"));
                candidates.Add(System.IO.Path.Combine(exeDir, @"Playlist\PotPlayerMini.dpl"));
            }
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            candidates.Add(System.IO.Path.Combine(appData, @"PotPlayerMini64\Playlist\PotPlayerMini64.dpl"));
            candidates.Add(System.IO.Path.Combine(appData, @"PotPlayerMini\Playlist\PotPlayerMini.dpl"));

            string bestPlayname = "";
            foreach (var dpl in candidates)
            {
                if (!File.Exists(dpl)) continue;
                try
                {
                    var lines = File.ReadAllLines(dpl, Encoding.UTF8);
                    foreach (var ln in lines)
                    {
                        if (ln.StartsWith("playname=", StringComparison.OrdinalIgnoreCase))
                        {
                            string p = ln.Substring(9).Trim();
                            if (File.Exists(p))
                            {
                                string fn = System.IO.Path.GetFileName(p) ?? "";
                                if (!string.IsNullOrEmpty(bareName) &&
                                    (fn.Equals(bareName, StringComparison.OrdinalIgnoreCase) ||
                                     bareName.IndexOf(System.IO.Path.GetFileNameWithoutExtension(p) ?? "", StringComparison.OrdinalIgnoreCase) >= 0))
                                    return p;
                                if (string.IsNullOrEmpty(bestPlayname)) bestPlayname = p;
                            }
                        }
                        else if (ln.Contains("*file*"))
                        {
                            int idx = ln.IndexOf("*file*", StringComparison.OrdinalIgnoreCase);
                            string p = ln.Substring(idx + 6).Trim();
                            if (!string.IsNullOrEmpty(bareName) && File.Exists(p))
                            {
                                string fn = System.IO.Path.GetFileName(p) ?? "";
                                if (fn.Equals(bareName, StringComparison.OrdinalIgnoreCase))
                                    return p;
                            }
                        }
                    }
                }
                catch { }
            }
            return bestPlayname;
        }

        private static void ReadAudioTagsCached(string path, out string title, out string artist, out string album, out BitmapSource art)
        {
            if (string.Equals(path, _cachedTagPath, StringComparison.OrdinalIgnoreCase))
            {
                title = _cachedTagTitle;
                artist = _cachedTagArtist;
                album = _cachedTagAlbum;
                art = _cachedTagArt;
                return;
            }
            title = ""; artist = ""; album = ""; art = null;
            try
            {
                string ext = System.IO.Path.GetExtension(path) ?? "";
                if (ext.Equals(".flac", StringComparison.OrdinalIgnoreCase))
                    ReadFlacMetadata(path, out title, out artist, out album, out art);
            }
            catch { }

            _cachedTagPath = path;
            _cachedTagTitle = title;
            _cachedTagArtist = artist;
            _cachedTagAlbum = album;
            _cachedTagArt = art;
        }

        private static int ReadBE32(BinaryReader br)
        {
            byte[] b = br.ReadBytes(4);
            if (b.Length < 4) return 0;
            return (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
        }

        private static void ReadFlacMetadata(string path, out string title, out string artist, out string album, out BitmapSource art)
        {
            title = ""; artist = ""; album = ""; art = null;
            using (var fs = File.OpenRead(path))
            using (var br = new BinaryReader(fs))
            {
                if (fs.Length < 12) return;
                byte[] magic = br.ReadBytes(4);
                if (magic[0] != 'f' || magic[1] != 'L' || magic[2] != 'a' || magic[3] != 'C') return;

                bool isLast = false;
                while (!isLast && fs.Position + 4 < fs.Length)
                {
                    byte hdr = br.ReadByte();
                    isLast = (hdr & 0x80) != 0;
                    int btype = hdr & 0x7F;
                    byte[] lb = br.ReadBytes(3);
                    int blen = (lb[0] << 16) | (lb[1] << 8) | lb[2];
                    if (blen < 0 || fs.Position + blen > fs.Length) break;
                    long blockEnd = fs.Position + blen;

                    if (btype == 4 && blen >= 8) // VORBIS_COMMENT
                    {
                        uint vlen = br.ReadUInt32();
                        if (fs.Position + vlen + 4 <= blockEnd)
                        {
                            fs.Seek(vlen, SeekOrigin.Current);
                            uint cnt = br.ReadUInt32();
                            for (uint i = 0; i < cnt && fs.Position + 4 <= blockEnd; i++)
                            {
                                uint tlen = br.ReadUInt32();
                                if (tlen == 0 || fs.Position + tlen > blockEnd) break;
                                string tag = Encoding.UTF8.GetString(br.ReadBytes((int)tlen));
                                int eq = tag.IndexOf('=');
                                if (eq > 0)
                                {
                                    string k = tag.Substring(0, eq).Trim().ToUpperInvariant();
                                    string v = tag.Substring(eq + 1).Trim();
                                    if (k == "TITLE" && string.IsNullOrEmpty(title)) title = v;
                                    else if (k == "ARTIST" && string.IsNullOrEmpty(artist)) artist = v;
                                    else if (k == "ALBUM" && string.IsNullOrEmpty(album)) album = v;
                                }
                            }
                        }
                    }
                    else if (btype == 6 && art == null && blen > 32 && blen < 10 * 1024 * 1024) // PICTURE
                    {
                        try
                        {
                            ReadBE32(br); // picture type
                            int mimeLen = ReadBE32(br);
                            if (mimeLen >= 0 && fs.Position + mimeLen <= blockEnd) fs.Seek(mimeLen, SeekOrigin.Current);
                            int descLen = ReadBE32(br);
                            if (descLen >= 0 && fs.Position + descLen <= blockEnd) fs.Seek(descLen, SeekOrigin.Current);
                            if (fs.Position + 20 <= blockEnd)
                            {
                                fs.Seek(16, SeekOrigin.Current); // width, height, depth, colors
                                int dataLen = ReadBE32(br);
                                if (dataLen > 64 && fs.Position + dataLen <= blockEnd)
                                {
                                    byte[] imgBytes = br.ReadBytes(dataLen);
                                    using (var ms = new MemoryStream(imgBytes))
                                    {
                                        var bi = new BitmapImage();
                                        bi.BeginInit();
                                        bi.CacheOption = BitmapCacheOption.OnLoad;
                                        bi.DecodePixelWidth = 128;
                                        bi.StreamSource = ms;
                                        bi.EndInit();
                                        bi.Freeze();
                                        art = bi;
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                    fs.Position = blockEnd;
                }
            }
        }
    }

    internal static class SmtcBridge
    {
        private sealed class SessionTrackState
        {
            public bool WasPlaying;
            public string LastTrackKey;
        }

        private static GlobalSystemMediaTransportControlsSessionManager _mgr;
        private static readonly object _lock = new object();
        private static string _lastArtKey = "";
        private static BitmapSource _lastArtBmp;
        private static readonly object _webArtLock = new object();
        private const int MaxWebArtCacheEntries = 128;
        private static readonly Dictionary<string, BitmapSource> _webArtCache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _webArtInFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static BitmapSource TryGetOrFetchWebAlbumArt(string title, string artist, string album, double durationSec)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            string key = (title.Trim() + "|" + (artist ?? "").Trim() + "|" + (album ?? "").Trim()).ToLowerInvariant();
            lock (_webArtLock)
            {
                BitmapSource hit;
                if (_webArtCache.TryGetValue(key, out hit)) return hit;
                if (!_webArtInFlight.Add(key)) return null;
            }

            string capT = title, capA = artist, capAlb = album;
            double capD = durationSec;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                BitmapSource bmp = null;
                try
                {
                    byte[] bytes = LyricsEngine.FetchAlbumCoverBytes(capT, capA, capAlb, capD);
                    if (bytes != null && bytes.Length > 256)
                    {
                        using (var ms = new MemoryStream(bytes))
                        {
                            var bi = new BitmapImage();
                            bi.BeginInit();
                            bi.CacheOption = BitmapCacheOption.OnLoad;
                            bi.DecodePixelWidth = 160;
                            bi.StreamSource = ms;
                            bi.EndInit();
                            bi.Freeze();
                            bmp = bi;
                        }
                    }
                }
                catch { }
                lock (_webArtLock)
                {
                    if (_webArtCache.Count >= MaxWebArtCacheEntries) _webArtCache.Clear();
                    _webArtCache[key] = bmp; // caches null too so missing tracks don't re-fetch every second
                    _webArtInFlight.Remove(key);
                }
            });
            return null;
        }
        private static string _selectedAppId = "";
        private static readonly Dictionary<string, SessionTrackState> _sessionStates = new Dictionary<string, SessionTrackState>(StringComparer.OrdinalIgnoreCase);
        private static bool _hasStateBaseline;
        private static readonly object _snapCacheLock = new object();
        private static MediaSnapshot _cachedSnap;
        private static long _cachedSnapTicks;

        public static void InvalidateCache()
        {
            lock (_snapCacheLock) { _cachedSnapTicks = 0; }
        }

        public static MediaSnapshot QuerySnapshotCached(int maxAgeMs = 850)
        {
            long now = Stopwatch.GetTimestamp();
            long maxTicks = (long)(maxAgeMs * (Stopwatch.Frequency / 1000.0));
            lock (_snapCacheLock)
            {
                if (_cachedSnap != null && (now - _cachedSnapTicks) < maxTicks)
                    return _cachedSnap;
            }
            var fresh = QuerySnapshot();
            lock (_snapCacheLock)
            {
                _cachedSnap = fresh;
                _cachedSnapTicks = Stopwatch.GetTimestamp();
            }
            return fresh;
        }

        public static void SelectSession(string appId)
        {
            lock (_lock)
            {
                _selectedAppId = appId ?? "";
                _lastArtKey = "";
                _lastArtBmp = null;
            }
            InvalidateCache();
        }

        // Exclusive media switcher: pauses ALL other playing media sources (SMTC + PotPlayer)
        // before selecting & optionally starting the chosen target source!
        public static void SwitchSessionExclusive(string targetAppId, bool autoPlayTarget)
        {
            if (string.IsNullOrEmpty(targetAppId)) return;
            bool targetIsPot = targetAppId.IndexOf("potplayer", StringComparison.OrdinalIgnoreCase) >= 0;

            try
            {
                var mgr = EnsureManager();
                GlobalSystemMediaTransportControlsSession targetSession = null;
                if (mgr != null)
                {
                    var sessions = mgr.GetSessions();
                    if (sessions != null)
                    {
                        foreach (var s in sessions)
                        {
                            try
                            {
                                string sid = s.SourceAppUserModelId ?? "";
                                if (string.Equals(sid, targetAppId, StringComparison.OrdinalIgnoreCase))
                                {
                                    targetSession = s;
                                    continue;
                                }
                                var pb = s.GetPlaybackInfo();
                                if (pb != null && pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                                {
                                    bool paused = AwaitOp(s.TryPauseAsync());
                                    if (!paused) AwaitOp(s.TryTogglePlayPauseAsync());
                                }
                            }
                            catch { }
                        }
                    }
                }

                if (!targetIsPot)
                    LocalPlayerBridge.PausePotPlayer();

                SelectSession(targetAppId);

                if (autoPlayTarget)
                {
                    if (targetIsPot)
                    {
                        bool started = LocalPlayerBridge.PlayPotPlayer();
                        if (!started && targetSession != null)
                        {
                            var pb = targetSession.GetPlaybackInfo();
                            if (pb == null || pb.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                            {
                                bool ok = AwaitOp(targetSession.TryPlayAsync());
                                if (!ok) AwaitOp(targetSession.TryTogglePlayPauseAsync());
                            }
                        }
                    }
                    else if (targetSession != null)
                    {
                        var pb = targetSession.GetPlaybackInfo();
                        if (pb == null || pb.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        {
                            bool ok = AwaitOp(targetSession.TryPlayAsync());
                            if (!ok) AwaitOp(targetSession.TryTogglePlayPauseAsync());
                        }
                    }
                }
            }
            catch { }
            InvalidateCache();
        }

        private static string ResolveActiveAppId(List<MediaSessionInfo> sessions, string winCurrentAppId)
        {
            lock (_lock)
            {
                if (sessions == null || sessions.Count == 0)
                {
                    _sessionStates.Clear();
                    _hasStateBaseline = false;
                    _selectedAppId = "";
                    return "";
                }

                string newlyStartedMusic = null;
                string newlyStartedAny = null;
                var nextStates = new Dictionary<string, SessionTrackState>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < sessions.Count; i++)
                {
                    var s = sessions[i];
                    if (string.IsNullOrEmpty(s.AppId)) continue;
                    string trackKey = (s.TrackTitle ?? "") + "|" + (s.TrackArtist ?? "");
                    nextStates[s.AppId] = new SessionTrackState { WasPlaying = s.IsPlaying, LastTrackKey = trackKey };

                    if (_hasStateBaseline)
                    {
                        SessionTrackState prev;
                        bool existed = _sessionStates.TryGetValue(s.AppId, out prev);
                        bool becamePlaying = s.IsPlaying && (!existed || !prev.WasPlaying);
                        bool changedTrackWhilePlaying = s.IsPlaying && existed && prev.WasPlaying &&
                            !string.IsNullOrEmpty(trackKey) &&
                            !string.Equals(trackKey, prev.LastTrackKey, StringComparison.OrdinalIgnoreCase);

                        if (becamePlaying || changedTrackWhilePlaying)
                        {
                            if (s.IsMusicApp && newlyStartedMusic == null) newlyStartedMusic = s.AppId;
                            if (newlyStartedAny == null) newlyStartedAny = s.AppId;
                        }
                    }
                }

                _sessionStates.Clear();
                foreach (var kv in nextStates) _sessionStates[kv.Key] = kv.Value;
                _hasStateBaseline = true;

                // 1. Auto-follow whichever player JUST started playing or switched tracks!
                string newlyActivated = !string.IsNullOrEmpty(newlyStartedMusic) ? newlyStartedMusic : newlyStartedAny;
                if (!string.IsNullOrEmpty(newlyActivated))
                {
                    if (!string.Equals(_selectedAppId, newlyActivated, StringComparison.OrdinalIgnoreCase))
                    {
                        _selectedAppId = newlyActivated;
                        _lastArtKey = "";
                        _lastArtBmp = null;
                    }
                    return _selectedAppId;
                }

                // 2. Keep current active session if it still exists and is playing (or if nothing else is playing)
                MediaSessionInfo cur = null;
                if (!string.IsNullOrEmpty(_selectedAppId))
                    cur = sessions.FirstOrDefault(x => string.Equals(x.AppId, _selectedAppId, StringComparison.OrdinalIgnoreCase));

                if (cur != null)
                {
                    if (cur.IsPlaying) return _selectedAppId;

                    // Current source paused/stopped -> auto-failover if another player is actively playing!
                    MediaSessionInfo fallbackPlaying = null;
                    if (!string.IsNullOrEmpty(winCurrentAppId))
                        fallbackPlaying = sessions.FirstOrDefault(x => x.IsPlaying && string.Equals(x.AppId, winCurrentAppId, StringComparison.OrdinalIgnoreCase));
                    if (fallbackPlaying == null)
                        fallbackPlaying = sessions.FirstOrDefault(x => x.IsPlaying && x.IsMusicApp);
                    if (fallbackPlaying == null)
                        fallbackPlaying = sessions.FirstOrDefault(x => x.IsPlaying);

                    if (fallbackPlaying != null)
                    {
                        _selectedAppId = fallbackPlaying.AppId;
                        _lastArtKey = "";
                        _lastArtBmp = null;
                    }
                    return _selectedAppId;
                }

                // 3. Initial selection (or previous player closed): prefer Windows active playing > playing music > playing any > music > first
                MediaSessionInfo best = null;
                if (!string.IsNullOrEmpty(winCurrentAppId))
                    best = sessions.FirstOrDefault(x => x.IsPlaying && string.Equals(x.AppId, winCurrentAppId, StringComparison.OrdinalIgnoreCase));
                if (best == null) best = sessions.FirstOrDefault(x => x.IsPlaying && x.IsMusicApp);
                if (best == null) best = sessions.FirstOrDefault(x => x.IsPlaying);
                if (best == null && !string.IsNullOrEmpty(winCurrentAppId))
                    best = sessions.FirstOrDefault(x => string.Equals(x.AppId, winCurrentAppId, StringComparison.OrdinalIgnoreCase));
                if (best == null) best = sessions.FirstOrDefault(x => x.IsMusicApp);
                if (best == null) best = sessions[0];

                _selectedAppId = best != null ? best.AppId : "";
                _lastArtKey = "";
                _lastArtBmp = null;
                return _selectedAppId;
            }
        }

        public static bool IsMusicPlayerApp(string appId)
        {
            string id = (appId ?? "").ToLowerInvariant();
            if (string.IsNullOrEmpty(id)) return false;
            if (id.Contains("potplayer")) return !LocalPlayerBridge.IsPotPlayerPlayingVideo();
            return id.Contains("qqmusic") ||
                   id.Contains("spotify") ||
                   id.Contains("cloudmusic") ||
                   id.Contains("applemusic") ||
                   id.Contains("kugou") ||
                   id.Contains("kuwo") ||
                   id.Contains("foobar") ||
                   id.Contains("musicbee") ||
                   id.Contains("aimp") ||
                   id.Contains("yesplaymusic") ||
                   id.Contains("lx-music") ||
                   id.Contains("cider") ||
                   id.Contains("tidal") ||
                   id.Contains("deezer") ||
                   id.Contains("vlc") ||
                   id.Contains("wmplayer") ||
                   id.Contains("zunemusic") ||
                   id.Contains("mediaplayer") ||
                   id.Contains("dopamine") ||
                   id.Contains("winamp") ||
                   id.Contains("tunebrowser");
        }

        private static T AwaitOp<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            if (op == null) return default(T);
            using (var mre = new ManualResetEventSlim(false))
            {
                op.Completed = (info, status) => mre.Set();
                if (op.Status == Windows.Foundation.AsyncStatus.Started) mre.Wait(3000);
                if (op.Status == Windows.Foundation.AsyncStatus.Completed) return op.GetResults();
                return default(T);
            }
        }

        private static GlobalSystemMediaTransportControlsSessionManager EnsureManager()
        {
            if (_mgr != null) return _mgr;
            lock (_lock)
            {
                if (_mgr != null) return _mgr;
                try
                {
                    _mgr = AwaitOp(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                }
                catch { _mgr = null; }
                return _mgr;
            }
        }

        private static GlobalSystemMediaTransportControlsSession PickBestSession()
        {
            var mgr = EnsureManager();
            if (mgr == null) return null;
            try
            {
                var sessions = mgr.GetSessions();
                if (sessions != null && sessions.Count > 0)
                {
                    // 1. Honor user's explicitly selected media source first!
                    string chosen;
                    lock (_lock) { chosen = _selectedAppId; }
                    if (!string.IsNullOrEmpty(chosen))
                    {
                        foreach (var s in sessions)
                        {
                            if (string.Equals(s.SourceAppUserModelId ?? "", chosen, StringComparison.OrdinalIgnoreCase))
                                return s;
                        }
                    }

                    // 2. Prefer an actively playing session next
                    foreach (var s in sessions)
                    {
                        try
                        {
                            var pb = s.GetPlaybackInfo();
                            if (pb != null && pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                                return s;
                        }
                        catch { }
                    }
                    // 3. Next prefer known music apps (QQMusic / Spotify / NetEase)
                    foreach (var s in sessions)
                    {
                        if (IsMusicPlayerApp(s.SourceAppUserModelId))
                            return s;
                    }
                    return sessions[0];
                }
                return mgr.GetCurrentSession();
            }
            catch { return null; }
        }

        public static string FriendlySourceName(string appId)
        {
            string id = (appId ?? "").ToLowerInvariant();
            if (id.Contains("qqmusic")) return "QQ音乐";
            if (id.Contains("spotify")) return "Spotify";
            if (id.Contains("cloudmusic")) return "网易云音乐";
            if (id.Contains("applemusic")) return "Apple Music";
            if (id.Contains("gemini")) return "Gemini";
            if (id.Contains("antigravity")) return "Antigravity";
            if (id.Contains("potplayer")) return "PotPlayer";
            if (id.Contains("foobar")) return "foobar2000";
            if (id.Contains("musicbee")) return "MusicBee";
            if (id.Contains("aimp")) return "AIMP";
            if (id.Contains("vlc")) return "VLC";
            if (id.Contains("chrome")) return "Chrome";
            if (id.Contains("edge") || id.Contains("msedge")) return "Edge";
            if (id.Contains("firefox")) return "Firefox";
            if (id.Contains("bilibili")) return "哔哩哔哩";
            if (id.Contains("douyin")) return "抖音";
            if (id.Contains("kuwo")) return "酷我音乐";
            if (id.Contains("kugou")) return "酷狗音乐";
            if (id.Contains("weixin") || id.Contains("wechat")) return "微信";
            if (id.Contains("discord")) return "Discord";
            if (id.Contains("telegram")) return "Telegram";
            if (id.Contains("wmplayer") || id.Contains("mediaplayer") || id.Contains("zunemusic")) return L10n.T("w_media_player");
            if (string.IsNullOrEmpty(appId)) return L10n.T("mp_media");

            // Strip reverse-DNS generic suffixes like ".windows", ".desktop", ".client", ".exe"
            string[] genericTail = { "windows", "win32", "win64", "desktop", "client", "app", "exe", "com", "org", "net" };
            var segs = appId.Split(new[] { '.', '!', '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = segs.Length - 1; i >= 0; i--)
            {
                string seg = segs[i].Trim();
                if (seg.Length >= 2 && !genericTail.Contains(seg.ToLowerInvariant()))
                    return seg.Length > 14 ? seg.Substring(0, 14) : seg;
            }
            return L10n.T("mp_media");
        }

        public static MediaSnapshot QuerySnapshot()
        {
            var snap = new MediaSnapshot();
            var smtcById = new Dictionary<string, GlobalSystemMediaTransportControlsSession>(StringComparer.OrdinalIgnoreCase);
            string winCurrentAppId = "";
            PotPlayerProbeInfo potProbe = null;

            try
            {
                var mgr = EnsureManager();
                if (mgr != null)
                {
                    try
                    {
                        var curS = mgr.GetCurrentSession();
                        if (curS != null) winCurrentAppId = curS.SourceAppUserModelId ?? "";
                    }
                    catch { }

                    var all = mgr.GetSessions();
                    if (all != null)
                    {
                        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var s in all)
                        {
                            try
                            {
                                string aid = s.SourceAppUserModelId ?? "";
                                if (string.IsNullOrEmpty(aid) || !seen.Add(aid)) continue;
                                smtcById[aid] = s;

                                bool playing = false;
                                try
                                {
                                    var pbi = s.GetPlaybackInfo();
                                    playing = (pbi != null && pbi.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
                                }
                                catch { }

                                string tTitle = "";
                                string tArtist = "";
                                try
                                {
                                    var mp = AwaitOp(s.TryGetMediaPropertiesAsync());
                                    if (mp != null)
                                    {
                                        tTitle = (mp.Title ?? "").Trim();
                                        tArtist = (mp.Artist ?? "").Trim();
                                    }
                                }
                                catch { }

                                // Cross-check PotPlayer's live WM_USER status so transitions are instant with zero SMTC lag
                                bool potVid = false;
                                if (aid.IndexOf("potplayer", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    if (potProbe == null) potProbe = LocalPlayerBridge.ProbePotPlayer(false);
                                    if (potProbe != null)
                                    {
                                        potVid = potProbe.IsVideo;
                                        if (potProbe.IsPlaying) playing = true;
                                        if (string.IsNullOrEmpty(tTitle) && !string.IsNullOrEmpty(potProbe.WindowTitle))
                                            tTitle = LyricsEngine.CleanTitle(potProbe.WindowTitle.Replace(" - PotPlayer", ""));
                                    }
                                }

                                var ident = MediaIdentityResolver.Resolve(aid, tTitle, tArtist, 0, potVid);
                                snap.Sessions.Add(new MediaSessionInfo
                                {
                                    AppId = aid,
                                    IconKey = ident.IconKey,
                                    SourceName = ident.SourceName,
                                    TrackTitle = ident.CleanTitle,
                                    TrackArtist = ident.CleanArtist,
                                    IsPlaying = playing,
                                    IsMusicApp = ident.IsMusic,
                                    IsVideo = ident.IsVideo
                                });
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            // Also include PotPlayer as a virtual local audio session when its SMTC toggle is off!
            bool hasPotInSmtc = snap.Sessions.Any(x => (x.AppId ?? "").IndexOf("potplayer", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!hasPotInSmtc)
            {
                try
                {
                    potProbe = LocalPlayerBridge.ProbePotPlayer(true);
                    if (potProbe != null && potProbe.IsAudio)
                    {
                        string pTitle = !string.IsNullOrWhiteSpace(potProbe.TagTitle)
                            ? potProbe.TagTitle
                            : LyricsEngine.CleanTitle((potProbe.WindowTitle ?? "").Replace(" - PotPlayer", ""));
                        snap.Sessions.Add(new MediaSessionInfo
                        {
                            AppId = "potplayer:local",
                            IconKey = "potplayer",
                            SourceName = "PotPlayer",
                            TrackTitle = pTitle,
                            TrackArtist = potProbe.TagArtist ?? "",
                            IsPlaying = potProbe.IsPlaying,
                            IsMusicApp = true,
                            IsVideo = false
                        });
                    }
                }
                catch { }
            }

            // Unified smart auto-follow resolution across ALL sessions (SMTC + Local PotPlayer)
            string activeId = ResolveActiveAppId(snap.Sessions, winCurrentAppId);
            if (string.IsNullOrEmpty(activeId)) return snap;

            // Case A: Active session is virtual local PotPlayer
            if (string.Equals(activeId, "potplayer:local", StringComparison.OrdinalIgnoreCase) && potProbe != null)
            {
                string pTitle = !string.IsNullOrWhiteSpace(potProbe.TagTitle)
                    ? potProbe.TagTitle
                    : LyricsEngine.CleanTitle((potProbe.WindowTitle ?? "").Replace(" - PotPlayer", ""));
                snap.HasSession = true;
                snap.SourceAppId = "potplayer:local";
                snap.IconKey = "potplayer";
                snap.SourceName = "PotPlayer";
                snap.IsMusicApp = true;
                snap.IsVideo = false;
                snap.IsPlaying = potProbe.IsPlaying;
                snap.Title = pTitle;
                snap.Artist = potProbe.TagArtist ?? "";
                snap.Album = potProbe.TagAlbum ?? "";
                snap.LocalFilePath = potProbe.FilePath;
                snap.AlbumArt = potProbe.EmbeddedArt;
                if (potProbe.DurationSec > 1.0)
                {
                    snap.HasTimeline = true;
                    snap.CanSeek = true;
                    snap.PositionSec = potProbe.PositionSec;
                    snap.DurationSec = potProbe.DurationSec;
                    snap.TimelineUpdatedUtc = DateTime.UtcNow;
                    snap.Progress = Math.Max(0.0, Math.Min(1.0, potProbe.PositionSec / potProbe.DurationSec));
                }
                return snap;
            }

            // Case B: Active session is a real Windows SMTC session
            GlobalSystemMediaTransportControlsSession session;
            if (!smtcById.TryGetValue(activeId, out session) || session == null) return snap;

            try
            {
                snap.HasSession = true;
                snap.SourceAppId = session.SourceAppUserModelId ?? "";
                snap.SourceName = FriendlySourceName(snap.SourceAppId);
                snap.IsMusicApp = IsMusicPlayerApp(snap.SourceAppId);

                var pb = session.GetPlaybackInfo();
                if (pb != null)
                {
                    snap.IsPlaying = (pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
                    snap.CanSeek = (pb.Controls != null && pb.Controls.IsPlaybackPositionEnabled);
                }

                var tl = session.GetTimelineProperties();
                if (tl != null && tl.EndTime.TotalSeconds > 1.0)
                {
                    snap.HasTimeline = true;
                    snap.PositionSec = tl.Position.TotalSeconds;
                    snap.DurationSec = tl.EndTime.TotalSeconds;
                    snap.TimelineUpdatedUtc = tl.LastUpdatedTime.UtcDateTime;
                    if (snap.TimelineUpdatedUtc.Year < 2000) snap.TimelineUpdatedUtc = DateTime.UtcNow;
                    double livePos = snap.PositionSec + (snap.IsPlaying ? Math.Max(0.0, (DateTime.UtcNow - snap.TimelineUpdatedUtc).TotalSeconds) : 0.0);
                    double p = livePos / snap.DurationSec;
                    snap.Progress = Math.Max(0.0, Math.Min(1.0, p));
                }

                var props = AwaitOp(session.TryGetMediaPropertiesAsync());
                if (props != null)
                {
                    snap.Title = (props.Title ?? "").Trim();
                    snap.Artist = (props.Artist ?? "").Trim();
                    snap.Album = (props.AlbumTitle ?? "").Trim();

                    string artKey = snap.SourceAppId + "|" + snap.Title + "|" + snap.Artist + "|" + snap.Album;
                    snap.ArtKey = artKey;

                    if (artKey == _lastArtKey && _lastArtBmp != null)
                    {
                        snap.AlbumArt = _lastArtBmp;
                    }
                    else if (props.Thumbnail != null)
                    {
                        try
                        {
                            using (var ras = AwaitOp(props.Thumbnail.OpenReadAsync()))
                            {
                                if (ras != null && ras.Size > 0 && ras.Size < 10 * 1024 * 1024)
                                {
                                    uint len = (uint)ras.Size;
                                    byte[] bytes = new byte[len];
                                    using (var reader = new DataReader(ras.GetInputStreamAt(0)))
                                    {
                                        AwaitOp(reader.LoadAsync(len));
                                        reader.ReadBytes(bytes);
                                    }
                                    using (var ms = new MemoryStream(bytes))
                                    {
                                        var bi = new BitmapImage();
                                        bi.BeginInit();
                                        bi.CacheOption = BitmapCacheOption.OnLoad;
                                        bi.DecodePixelWidth = 128;
                                        bi.StreamSource = ms;
                                        bi.EndInit();
                                        bi.Freeze();
                                        _lastArtKey = artKey;
                                        _lastArtBmp = bi;
                                        snap.AlbumArt = bi;
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                    else
                    {
                        _lastArtKey = artKey;
                        _lastArtBmp = null;
                    }
                }

                // Enhance PotPlayer SMTC session with exact millisecond WM_USER timeline + local file path for offline .lrc/FLAC lyrics!
                bool potIsVideo = false;
                if (!string.IsNullOrEmpty(snap.SourceAppId) && snap.SourceAppId.IndexOf("potplayer", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var pot = LocalPlayerBridge.ProbePotPlayer(string.IsNullOrWhiteSpace(snap.Artist) || snap.AlbumArt == null);
                    if (pot != null)
                    {
                        potIsVideo = pot.IsVideo;
                        snap.LocalFilePath = pot.FilePath;
                        if (pot.IsPlaying) snap.IsPlaying = true;
                        if (pot.DurationSec > 1.0)
                        {
                            snap.HasTimeline = true;
                            snap.CanSeek = true;
                            snap.PositionSec = pot.PositionSec;
                            snap.DurationSec = pot.DurationSec;
                            snap.TimelineUpdatedUtc = DateTime.UtcNow;
                            snap.Progress = Math.Max(0.0, Math.Min(1.0, pot.PositionSec / pot.DurationSec));
                        }
                        if (!string.IsNullOrWhiteSpace(pot.TagTitle)) snap.Title = pot.TagTitle;
                        if (string.IsNullOrWhiteSpace(snap.Artist) && !string.IsNullOrWhiteSpace(pot.TagArtist)) snap.Artist = pot.TagArtist;
                        if (string.IsNullOrWhiteSpace(snap.Album) && !string.IsNullOrWhiteSpace(pot.TagAlbum)) snap.Album = pot.TagAlbum;
                        if (snap.AlbumArt == null && pot.EmbeddedArt != null) snap.AlbumArt = pot.EmbeddedArt;
                    }
                }

                // Final 5-layer intelligent identity pass (accurate SourceName, real IconKey, clean Title/Artist, strict Music vs Video!)
                var finalIdent = MediaIdentityResolver.Resolve(snap.SourceAppId, snap.Title, snap.Artist, snap.DurationSec, potIsVideo);
                snap.SourceName = finalIdent.SourceName;
                snap.IconKey = finalIdent.IconKey;
                snap.IsMusicApp = finalIdent.IsMusic;
                snap.IsVideo = finalIdent.IsVideo;
                if (!string.IsNullOrEmpty(finalIdent.CleanTitle)) snap.Title = finalIdent.CleanTitle;
                snap.Artist = finalIdent.CleanArtist;

                // Non-blocking online Album Cover fallback when SMTC Thumbnail is absent (e.g. Win10 QQ Music!)
                if (snap.IsMusicApp && snap.AlbumArt == null && !string.IsNullOrWhiteSpace(snap.Title))
                {
                    var webArt = TryGetOrFetchWebAlbumArt(snap.Title, snap.Artist, snap.Album, snap.DurationSec);
                    if (webArt != null)
                    {
                        snap.AlbumArt = webArt;
                        _lastArtKey = snap.ArtKey ?? "";
                        _lastArtBmp = webArt;
                    }
                }
            }
            catch { }
            return snap;
        }

        public static bool SendCommandToApp(string targetAppId, string cmd)
        {
            InvalidateCache();
            if (string.IsNullOrEmpty(targetAppId)) return SendCommand(cmd);
            if (string.Equals(targetAppId, "potplayer:local", StringComparison.OrdinalIgnoreCase))
                return LocalPlayerBridge.SendPotPlayerCommand(cmd);
            try
            {
                var mgr = EnsureManager();
                if (mgr == null) return false;
                var sessions = mgr.GetSessions();
                if (sessions != null)
                {
                    foreach (var s in sessions)
                    {
                        if (string.Equals(s.SourceAppUserModelId ?? "", targetAppId, StringComparison.OrdinalIgnoreCase))
                        {
                            if (cmd == "toggle")
                            {
                                var pb = s.GetPlaybackInfo();
                                bool playing = pb != null && pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                                bool ok = AwaitOp(s.TryTogglePlayPauseAsync());
                                if (!ok) ok = playing ? AwaitOp(s.TryPauseAsync()) : AwaitOp(s.TryPlayAsync());
                                return ok;
                            }
                            if (cmd == "next") return AwaitOp(s.TrySkipNextAsync());
                            if (cmd == "prev") return AwaitOp(s.TrySkipPreviousAsync());
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool SendCommand(string cmd)
        {
            InvalidateCache();
            string chosen;
            lock (_lock) { chosen = _selectedAppId; }
            if (string.Equals(chosen, "potplayer:local", StringComparison.OrdinalIgnoreCase))
                return LocalPlayerBridge.SendPotPlayerCommand(cmd);
            try
            {
                var session = PickBestSession();
                if (session == null) return false;

                if (cmd == "toggle")
                {
                    var pb = session.GetPlaybackInfo();
                    bool playing = pb != null && pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    bool ok = AwaitOp(session.TryTogglePlayPauseAsync());
                    if (!ok)
                        ok = playing
                            ? AwaitOp(session.TryPauseAsync())
                            : AwaitOp(session.TryPlayAsync());
                    return ok;
                }
                if (cmd == "next")
                    return AwaitOp(session.TrySkipNextAsync());
                if (cmd == "prev")
                    return AwaitOp(session.TrySkipPreviousAsync());
            }
            catch { }
            return false;
        }

        public static bool SeekTo(double targetSec)
        {
            InvalidateCache();
            if (double.IsNaN(targetSec) || double.IsInfinity(targetSec)) return false;
            double clampedSec = Math.Max(0.0, targetSec);

            string chosen;
            lock (_lock) { chosen = _selectedAppId; }
            if (string.Equals(chosen, "potplayer:local", StringComparison.OrdinalIgnoreCase))
                return LocalPlayerBridge.SeekPotPlayer(clampedSec);

            try
            {
                var session = PickBestSession();
                if (session == null)
                {
                    if (LocalPlayerBridge.ProbePotPlayer(false) != null)
                        return LocalPlayerBridge.SeekPotPlayer(clampedSec);
                    return false;
                }

                string sid = session.SourceAppUserModelId ?? "";
                if (sid.IndexOf("potplayer", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (LocalPlayerBridge.SeekPotPlayer(clampedSec)) return true;
                }

                var tl = session.GetTimelineProperties();
                long startTicks = 0;
                long endTicks = 0;
                if (tl != null)
                {
                    startTicks = tl.StartTime.Ticks;
                    endTicks = tl.EndTime.Ticks;
                }
                long reqTicks = startTicks + (long)Math.Round(clampedSec * TimeSpan.TicksPerSecond);
                if (endTicks > startTicks)
                    reqTicks = Math.Max(startTicks, Math.Min(endTicks, reqTicks));
                else
                    reqTicks = Math.Max(0L, reqTicks);

                return AwaitOp(session.TryChangePlaybackPositionAsync(reqTicks));
            }
            catch { }
            return false;
        }

        public static void FocusPlayerApp(string appId)
        {
            string id = (appId ?? "").ToLowerInvariant();
            string[] procNames;
            if (id.Contains("qqmusic")) procNames = new[] { "QQMusic" };
            else if (id.Contains("spotify")) procNames = new[] { "Spotify" };
            else if (id.Contains("cloudmusic")) procNames = new[] { "cloudmusic" };
            else if (id.Contains("gemini")) procNames = new[] { "Gemini", "GeminiAppLauncher" };
            else if (id.Contains("potplayer")) procNames = new[] { "PotPlayerMini64", "PotPlayerMini" };
            else if (id.Contains("chrome")) procNames = new[] { "chrome" };
            else if (id.Contains("edge")) procNames = new[] { "msedge" };
            else procNames = new[] { "QQMusic", "Spotify", "cloudmusic" };

            foreach (var pn in procNames)
            {
                Process[] arr = null;
                try
                {
                    arr = Process.GetProcessesByName(pn);
                    for (int i = 0; i < arr.Length; i++)
                    {
                        IntPtr mwh = arr[i].MainWindowHandle;
                        if (mwh != IntPtr.Zero)
                        {
                            Native.ForceForeground(mwh);
                            return;
                        }
                    }
                }
                catch { }
                finally { Native.DisposeProcesses(arr); }
            }
        }
    }

    // =========================================================================
    // SHARED PROCESS-WIDE CORE AUDIO COM SINGLETON
    // Prevents .NET RCW InvalidCastException when VisualizerWindow & SystemVolumeHelper
    // both access MMDevApi.dll's process-wide CLSID_MMDeviceEnumerator singleton!
    // =========================================================================
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class CoreAudioDeviceEnumeratorCom { }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ICoreAudioDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out ICoreAudioDevice ppDevice);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ICoreAudioDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out ICoreAudioDeviceCollection ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out ICoreAudioDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ICoreAudioDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IntPtr ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ICoreAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float pfPeak);
    }

    internal static class CoreAudioShared
    {
        private static readonly object _enumLock = new object();
        private static ICoreAudioDeviceEnumerator _sharedEnumerator;

        public static ICoreAudioDeviceEnumerator GetEnumerator()
        {
            var cur = _sharedEnumerator;
            if (cur != null) return cur;
            lock (_enumLock)
            {
                if (_sharedEnumerator == null)
                    _sharedEnumerator = (ICoreAudioDeviceEnumerator)new CoreAudioDeviceEnumeratorCom();
                return _sharedEnumerator;
            }
        }

        public static bool TryGetDefaultRenderDevice(out ICoreAudioDevice device)
        {
            device = null;
            try
            {
                var en = GetEnumerator();
                if (en == null) return false;
                // Prefer eMultimedia (1), fallback to eConsole (0) for broader driver/headset compatibility
                if (en.GetDefaultAudioEndpoint(0, 1, out device) == 0 && device != null) return true;
                if (en.GetDefaultAudioEndpoint(0, 0, out device) == 0 && device != null) return true;
            }
            catch
            {
                lock (_enumLock) { _sharedEnumerator = null; }
            }
            return false;
        }

        // Picks the active render endpoint actually outputting audio right now (fixes Win10/11 multi-output
        // setups like Realtek + HDMI + USB headset + Bluetooth where audio plays on a non-default endpoint!)
        // When forMtaThread is true, creates a native MTA RCW using the shared ICoreAudioDeviceEnumerator interface
        // so Windows 10 NEVER hits STA->MTA COM apartment marshaling issues while keeping 0 interface-type clash!
        public static bool TryGetBestActiveRenderDevice(out ICoreAudioDevice device, out string deviceId, bool forMtaThread = false)
        {
            device = null;
            deviceId = "";
            ICoreAudioDeviceCollection col = null;
            try
            {
                ICoreAudioDeviceEnumerator en = forMtaThread
                    ? (ICoreAudioDeviceEnumerator)new CoreAudioDeviceEnumeratorCom()
                    : GetEnumerator();
                if (en == null) return false;

                // 1. Scan all DEVICE_STATE_ACTIVE render endpoints for the loudest live audio meter!
                if (en.EnumAudioEndpoints(0, 1, out col) == 0 && col != null)
                {
                    uint cnt;
                    if (col.GetCount(out cnt) == 0 && cnt > 0)
                    {
                        Guid iidMeter = typeof(ICoreAudioMeterInformation).GUID;
                        ICoreAudioDevice bestLoud = null;
                        string bestLoudId = "";
                        float bestPeak = 0.0004f;

                        for (uint i = 0; i < cnt && i < 16; i++)
                        {
                            ICoreAudioDevice d = null;
                            object mObj = null;
                            try
                            {
                                if (col.Item(i, out d) != 0 || d == null) continue;
                                float peak = 0f;
                                if (d.Activate(ref iidMeter, 23, IntPtr.Zero, out mObj) == 0 && mObj != null)
                                {
                                    var meter = mObj as ICoreAudioMeterInformation;
                                    if (meter != null) meter.GetPeakValue(out peak);
                                }
                                if (peak > bestPeak)
                                {
                                    if (bestLoud != null && Marshal.IsComObject(bestLoud))
                                    {
                                        try { Marshal.ReleaseComObject(bestLoud); } catch { }
                                    }
                                    bestLoud = d;
                                    bestPeak = peak;
                                    string idStr = null;
                                    try { d.GetId(out idStr); } catch { }
                                    bestLoudId = idStr ?? "";
                                    d = null; // transfer ownership
                                }
                            }
                            catch { }
                            finally
                            {
                                if (mObj != null && Marshal.IsComObject(mObj)) { try { Marshal.ReleaseComObject(mObj); } catch { } }
                                if (d != null && Marshal.IsComObject(d)) { try { Marshal.ReleaseComObject(d); } catch { } }
                            }
                        }

                        if (bestLoud != null)
                        {
                            device = bestLoud;
                            deviceId = bestLoudId;
                            return true;
                        }
                    }
                }

                // 2. Fallback to default render endpoint on the SAME apartment enumerator (eMultimedia -> eConsole)
                if ((en.GetDefaultAudioEndpoint(0, 1, out device) == 0 && device != null) ||
                    (en.GetDefaultAudioEndpoint(0, 0, out device) == 0 && device != null))
                {
                    string idStr = null;
                    try { device.GetId(out idStr); } catch { }
                    deviceId = idStr ?? "";
                    return true;
                }
            }
            catch
            {
                if (!forMtaThread) lock (_enumLock) { _sharedEnumerator = null; }
            }
            finally
            {
                if (col != null && Marshal.IsComObject(col)) { try { Marshal.ReleaseComObject(col); } catch { } }
                // Note: do NOT ReleaseComObject(localEnum) because MMDevApi returns a process-wide COM singleton;
                // letting GC / RCW refcount manage it avoids prematurely invalidating _sharedEnumerator!
            }
            return false;
        }
    }

    internal static class SystemVolumeHelper
    {
        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int GetChannelCount(out uint pnChannelCount);
            [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, [In] ref Guid pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, [In] ref Guid pguidEventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, [In] ref Guid pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, [In] ref Guid pguidEventContext);
            [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, [In] ref Guid pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float pfPeak);
        }

        private static void ReleaseComSafe(object comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.ReleaseComObject(comObj); } catch { }
            }
        }

        private static IAudioEndpointVolume ActivateFromDevice(ICoreAudioDevice dev)
        {
            if (dev == null) return null;
            Guid volId = typeof(IAudioEndpointVolume).GUID;
            object raw;
            if (dev.Activate(ref volId, 23, IntPtr.Zero, out raw) != 0) return null;
            var ep = raw as IAudioEndpointVolume;
            if (ep == null) ReleaseComSafe(raw);
            return ep;
        }

        private static IAudioEndpointVolume ActivateEndpoint(out ICoreAudioDevice dev)
        {
            dev = null;
            if (!CoreAudioShared.TryGetDefaultRenderDevice(out dev) || dev == null) return null;
            var ep = ActivateFromDevice(dev);
            if (ep == null)
            {
                ReleaseComSafe(dev);
                dev = null;
            }
            return ep;
        }

        // Apply volume/mute across ALL DEVICE_STATE_ACTIVE render endpoints (speakers + HDMI monitor + USB DAC + optical)!
        // Fixes per-app routed audio (e.g. Edge/QQMusic routed to HDMI monitor without hardware peak meter) never staying unmuted!
        private static void ApplyToAllActiveRenderEndpoints(float? level, bool? muted)
        {
            ICoreAudioDeviceCollection col = null;
            try
            {
                var en = CoreAudioShared.GetEnumerator();
                if (en == null || en.EnumAudioEndpoints(0, 1, out col) != 0 || col == null) return;
                uint cnt;
                if (col.GetCount(out cnt) != 0 || cnt == 0) return;
                Guid ctx = Guid.Empty;
                for (uint i = 0; i < cnt && i < 16; i++)
                {
                    ICoreAudioDevice d = null;
                    IAudioEndpointVolume ep = null;
                    try
                    {
                        if (col.Item(i, out d) != 0 || d == null) continue;
                        ep = ActivateFromDevice(d);
                        if (ep != null)
                        {
                            if (level.HasValue) ep.SetMasterVolumeLevelScalar(level.Value, ref ctx);
                            if (muted.HasValue)
                            {
                                ep.SetMute(muted.Value, ref ctx);
                                if (!muted.Value)
                                {
                                    float lv;
                                    if (ep.GetMasterVolumeLevelScalar(out lv) == 0 && lv <= 0.01f)
                                        ep.SetMasterVolumeLevelScalar(0.10f, ref ctx);
                                }
                            }
                        }
                    }
                    catch { }
                    finally
                    {
                        ReleaseComSafe(ep);
                        ReleaseComSafe(d);
                    }
                }
            }
            catch { }
            finally { ReleaseComSafe(col); }
        }

        public static bool Read(out double level, out bool muted)
        {
            level = 0.5;
            muted = false;
            ICoreAudioDevice dev = null;
            IAudioEndpointVolume ep = null;
            try
            {
                ep = ActivateEndpoint(out dev);
                if (ep == null) return false;
                float lv;
                bool mt;
                if (ep.GetMasterVolumeLevelScalar(out lv) == 0 && ep.GetMute(out mt) == 0)
                {
                    level = Math.Max(0.0, Math.Min(1.0, lv));
                    muted = mt;
                    return true;
                }
            }
            catch (Exception ex) { DiagLog.Error("SystemVolumeHelper.Read", ex); }
            finally
            {
                ReleaseComSafe(ep);
                ReleaseComSafe(dev);
            }
            return false;
        }

        public static bool WriteLevel(double level)
        {
            ICoreAudioDevice dev = null;
            IAudioEndpointVolume ep = null;
            try
            {
                ep = ActivateEndpoint(out dev);
                if (ep == null) return false;
                float clamped = (float)Math.Max(0.0, Math.Min(1.0, level));
                Guid ctx = Guid.Empty;
                int hr = ep.SetMasterVolumeLevelScalar(clamped, ref ctx);
                bool shouldMute = (clamped <= 0.005f);
                ep.SetMute(shouldMute, ref ctx);
                ApplyToAllActiveRenderEndpoints(clamped, shouldMute);
                return hr == 0;
            }
            catch (Exception ex) { DiagLog.Error("SystemVolumeHelper.WriteLevel", ex); }
            finally
            {
                ReleaseComSafe(ep);
                ReleaseComSafe(dev);
            }
            return false;
        }

        public static bool ToggleMute(out bool newMuted)
        {
            newMuted = false;
            ICoreAudioDevice dev = null;
            IAudioEndpointVolume ep = null;
            try
            {
                ep = ActivateEndpoint(out dev);
                if (ep == null) return false;
                bool mt;
                if (ep.GetMute(out mt) == 0)
                {
                    newMuted = !mt;
                    Guid ctx = Guid.Empty;
                    int hr = ep.SetMute(newMuted, ref ctx);
                    if (!newMuted)
                    {
                        float lv;
                        if (ep.GetMasterVolumeLevelScalar(out lv) == 0 && lv <= 0.01f)
                            ep.SetMasterVolumeLevelScalar(0.10f, ref ctx);
                    }
                    bool verifyMt;
                    if (hr != 0 || (ep.GetMute(out verifyMt) == 0 && verifyMt != newMuted))
                    {
                        // Hardware fallback via VK_VOLUME_MUTE (0xAD) if driver resisted SetMute
                        Native.keybd_event(0xAD, 0, 0, UIntPtr.Zero);
                        Native.keybd_event(0xAD, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                    }
                    ApplyToAllActiveRenderEndpoints(null, newMuted);
                    return true;
                }
            }
            catch (Exception ex) { DiagLog.Error("SystemVolumeHelper.ToggleMute", ex); }
            finally
            {
                ReleaseComSafe(ep);
                ReleaseComSafe(dev);
            }
            return false;
        }

        public static void ToggleMute()
        {
            bool dummy;
            ToggleMute(out dummy);
        }
    }

    // =========================================================================
    // XBOX GAME BAR-STYLE PER-APP AUDIO SESSION VOLUME CONTROLLER
    // Controls ISimpleAudioVolume per media app across ALL active render endpoints,
    // 100% decoupled from Windows System Master Volume (IAudioEndpointVolume)!
    // =========================================================================
    internal static class AppSessionVolumeHelper
    {
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int SessionCount);
            [PreserveSig] int GetSession(int SessionIndex, [MarshalAs(UnmanagedType.IUnknown)] out object Session);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int pRetVal);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, [In] ref Guid EventContext);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, [In] ref Guid EventContext);
            [PreserveSig] int GetGroupingParam(out Guid pRetVal);
            [PreserveSig] int SetGroupingParam([In] ref Guid Override, [In] ref Guid EventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr pClient);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr pClient);
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int GetProcessId(out uint pRetVal);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float fLevel, [In] ref Guid EventContext);
            [PreserveSig] int GetMasterVolume(out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, [In] ref Guid EventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        private static void ReleaseComSafe(object comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.ReleaseComObject(comObj); } catch { }
            }
        }

        private static List<string> BuildCandidateProcessNames(string sourceAppId, string iconKey)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string id = (sourceAppId ?? "").Trim();
            string idLo = id.ToLowerInvariant();
            string ik = (iconKey ?? "").Trim();
            string ikLo = ik.ToLowerInvariant();

            Action<string> add = n => { if (!string.IsNullOrWhiteSpace(n)) names.Add(n.Trim()); };

            if (idLo.Contains("potplayer") || ikLo.Contains("potplayer")) { add("PotPlayerMini64"); add("PotPlayerMini"); add("PotPlayer"); }
            if (idLo.Contains("qqmusic") || ikLo.Contains("qqmusic")) { add("QQMusic"); }
            if (idLo.Contains("cloudmusic") || ikLo.Contains("cloudmusic")) { add("cloudmusic"); add("NetEaseMusic"); }
            if (idLo.Contains("spotify") || ikLo.Contains("spotify")) { add("Spotify"); }
            if (idLo.Contains("applemusic") || ikLo.Contains("applemusic")) { add("AppleMusic"); }
            if (idLo.Contains("kugou") || ikLo.Contains("kugou")) { add("KuGou"); }
            if (idLo.Contains("kuwo") || ikLo.Contains("kuwo")) { add("KwMusic"); }
            if (idLo.Contains("foobar") || ikLo.Contains("foobar")) { add("foobar2000"); }
            if (idLo.Contains("musicbee") || ikLo.Contains("musicbee")) { add("MusicBee"); }
            if (idLo.Contains("aimp") || ikLo.Contains("aimp")) { add("AIMP"); }
            if (idLo.Contains("vlc") || ikLo.Contains("vlc")) { add("vlc"); }
            if (idLo.Contains("msedge") || idLo.Contains("edge")) { add("msedge"); }
            if (idLo.Contains("chrome")) { add("chrome"); }
            if (idLo.Contains("firefox")) { add("firefox"); }
            if (idLo.Contains("bilibili")) { add("哔哩哔哩"); add("bilibili"); }
            if (idLo.Contains("douyin")) { add("douyin"); add("Douyin"); }
            if (idLo.Contains("weixin") || idLo.Contains("wechat")) { add("Weixin"); add("WeChat"); add("WeChatAppEx"); }
            if (idLo.Contains("wmplayer") || idLo.Contains("mediaplayer") || idLo.Contains("zunemusic"))
            {
                add("Microsoft.Media.Player"); add("Music.UI"); add("wmplayer");
            }
            if (idLo.Contains("yesplaymusic")) { add("YesPlayMusic"); }
            if (idLo.Contains("lx-music")) { add("lx-music-desktop"); }

            // Direct executable path from IconKey (e.g. correlated window exe!)
            if (!string.IsNullOrEmpty(ik) && (ik.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || File.Exists(ik)))
            {
                try { add(System.IO.Path.GetFileNameWithoutExtension(ik)); } catch { }
            }
            // Extract .exe stem or meaningful token from raw AUMID for unknown players
            if (!string.IsNullOrEmpty(id))
            {
                int exeIdx = id.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exeIdx > 0)
                {
                    string prefix = id.Substring(0, exeIdx);
                    int slash = Math.Max(prefix.LastIndexOf('\\'), prefix.LastIndexOf('/'));
                    add(slash >= 0 ? prefix.Substring(slash + 1) : prefix);
                }
                else
                {
                    string[] parts = id.Split(new[] { '!', '.', '_', '\\', '/', ':' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string seg = parts[i].Trim();
                        if (seg.Length >= 3 && !seg.Equals("windows", StringComparison.OrdinalIgnoreCase) && !seg.Equals("local", StringComparison.OrdinalIgnoreCase))
                            add(seg);
                    }
                }
            }

            return new List<string>(names);
        }

        private static bool MatchesSession(uint pid, string sessIdent, List<string> candidates)
        {
            if (pid == 0 || candidates == null || candidates.Count == 0) return false;
            string pname = null;
            try
            {
                using (var p = Process.GetProcessById((int)pid))
                    pname = p.ProcessName;
            }
            catch { }

            if (!string.IsNullOrEmpty(pname))
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (string.Equals(pname, candidates[i], StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            if (!string.IsNullOrEmpty(sessIdent))
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    string needle = "\\" + candidates[i] + ".exe";
                    if (sessIdent.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            return false;
        }

        private static bool VisitMatchingSessions(string sourceAppId, string iconKey, Func<ISimpleAudioVolume, int, bool> visitor)
        {
            var candidates = BuildCandidateProcessNames(sourceAppId, iconKey);
            if (candidates.Count == 0) return false;

            bool matchedAny = false;
            ICoreAudioDeviceCollection col = null;
            try
            {
                var en = CoreAudioShared.GetEnumerator();
                if (en == null || en.EnumAudioEndpoints(0, 1, out col) != 0 || col == null) return false;
                uint dcnt;
                if (col.GetCount(out dcnt) != 0 || dcnt == 0) return false;
                Guid iidMgr = typeof(IAudioSessionManager2).GUID;

                for (uint di = 0; di < dcnt && di < 16; di++)
                {
                    ICoreAudioDevice dev = null;
                    object mgrObj = null;
                    IAudioSessionEnumerator se = null;
                    try
                    {
                        if (col.Item(di, out dev) != 0 || dev == null) continue;
                        if (dev.Activate(ref iidMgr, 23, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null) continue;
                        var mgr = mgrObj as IAudioSessionManager2;
                        if (mgr == null || mgr.GetSessionEnumerator(out se) != 0 || se == null) continue;
                        int scnt;
                        if (se.GetCount(out scnt) != 0 || scnt <= 0) continue;

                        for (int si = 0; si < scnt && si < 64; si++)
                        {
                            object sessObj = null;
                            try
                            {
                                if (se.GetSession(si, out sessObj) != 0 || sessObj == null) continue;
                                var ctl = sessObj as IAudioSessionControl2;
                                var vol = sessObj as ISimpleAudioVolume;
                                if (ctl == null || vol == null) continue;
                                if (ctl.IsSystemSoundsSession() == 0) continue;
                                uint pid;
                                if (ctl.GetProcessId(out pid) != 0 || pid == 0) continue;
                                string sident = null;
                                try { ctl.GetSessionIdentifier(out sident); } catch { }
                                if (!MatchesSession(pid, sident, candidates)) continue;

                                int state = 0;
                                try { ctl.GetState(out state); } catch { }
                                matchedAny = true;
                                if (!visitor(vol, state)) return true;
                            }
                            catch { }
                            finally { ReleaseComSafe(sessObj); }
                        }
                    }
                    catch { }
                    finally
                    {
                        ReleaseComSafe(se);
                        ReleaseComSafe(mgrObj);
                        ReleaseComSafe(dev);
                    }
                }
            }
            catch (Exception ex) { DiagLog.Error("AppSessionVolumeHelper", ex); }
            finally { ReleaseComSafe(col); }
            return matchedAny;
        }

        public static bool ReadAppVolume(string sourceAppId, string iconKey, out double level, out bool muted)
        {
            level = 1.0;
            muted = false;
            bool found = false;
            int bestPriority = -1;
            double bestLv = 1.0;
            bool bestMt = false;

            VisitMatchingSessions(sourceAppId, iconKey, (vol, state) =>
            {
                float lv;
                bool mt;
                if (vol.GetMasterVolume(out lv) == 0 && vol.GetMute(out mt) == 0)
                {
                    // Prefer Active (state == 1) over Inactive (state == 0) over Expired (2)
                    int prio = (state == 1) ? 2 : ((state == 0) ? 1 : 0);
                    if (!found || prio > bestPriority)
                    {
                        found = true;
                        bestPriority = prio;
                        bestLv = Math.Max(0.0, Math.Min(1.0, lv));
                        bestMt = mt;
                    }
                }
                return true;
            });

            if (found)
            {
                level = bestLv;
                muted = bestMt;
            }
            return found;
        }

        public static bool WriteAppVolume(string sourceAppId, string iconKey, double level)
        {
            float clamped = (float)Math.Max(0.0, Math.Min(1.0, level));
            bool shouldMute = (clamped <= 0.005f);
            Guid ctx = Guid.Empty;
            bool anyOk = false;

            VisitMatchingSessions(sourceAppId, iconKey, (vol, state) =>
            {
                if (vol.SetMasterVolume(clamped, ref ctx) == 0) anyOk = true;
                vol.SetMute(shouldMute, ref ctx);
                return true; // apply to ALL matching sessions of this app!
            });
            return anyOk;
        }

        public static bool ToggleAppMute(string sourceAppId, string iconKey, out bool newMuted)
        {
            newMuted = false;
            double curLv;
            bool curMt;
            if (!ReadAppVolume(sourceAppId, iconKey, out curLv, out curMt))
                return false;

            newMuted = !curMt;
            bool targetMute = newMuted;
            Guid ctx = Guid.Empty;
            bool anyOk = false;

            VisitMatchingSessions(sourceAppId, iconKey, (vol, state) =>
            {
                if (vol.SetMute(targetMute, ref ctx) == 0) anyOk = true;
                if (!targetMute)
                {
                    float lv;
                    if (vol.GetMasterVolume(out lv) == 0 && lv <= 0.01f)
                        vol.SetMasterVolume(0.15f, ref ctx);
                }
                return true;
            });
            return anyOk;
        }
    }

    public class DayCalendarInfo
    {
        public string GanZhiYear;
        public string Zodiac;
        public string LunarMonth;
        public string LunarDay;
        public string LunarShort;    // e.g. "冬月十六" or "腊月初一"
        public string CellLunar;     // compact cell sub-label: "冬月" on 初一, otherwise "初二".."三十"
        public string Festival;      // e.g. "春节" / "平安夜" / "清明" (null if none)
        public string SolarTerm;     // e.g. "冬至" / "立春" (null if none)
        public bool IsMajorFestival;
    }

    // =========================================================================
    // OFFLINE PRECISION CHINESE LUNAR, FESTIVALS & 24 SOLAR TERMS ENGINE
    // Uses System.Globalization.ChineseLunisolarCalendar (leap-month exact) +
    // astronomical 24 solar-term C-constants (1900-2099) + full CN/Global holidays.
    // =========================================================================
    public static class ChineseCalendarEngine
    {
        private static readonly System.Globalization.ChineseLunisolarCalendar _lunarCal = new System.Globalization.ChineseLunisolarCalendar();
        private static readonly string[] _tiangan = { "甲", "乙", "丙", "丁", "戊", "己", "庚", "辛", "壬", "癸" };
        private static readonly string[] _dizhi = { "子", "丑", "寅", "卯", "辰", "巳", "午", "未", "申", "酉", "戌", "亥" };
        private static readonly string[] _zodiacs = { "鼠", "牛", "虎", "兔", "龙", "蛇", "马", "羊", "猴", "鸡", "狗", "猪" };
        private static readonly string[] _lunarMonths = { "", "正月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "冬月", "腊月" };
        private static readonly string[] _lunarDays =
        {
            "", "初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十",
            "十一", "十二", "十三", "十四", "十五", "十六", "十七", "十八", "十九", "二十",
            "廿一", "廿二", "廿三", "廿四", "廿五", "廿六", "廿七", "廿八", "廿九", "三十"
        };

        // 24 Solar Terms ordered Jan -> Dec (index 0 = 小寒 .. index 23 = 冬至)
        private static readonly string[] _solarTermNames =
        {
            "小寒", "大寒", "立春", "雨水", "惊蛰", "春分",
            "清明", "谷雨", "立夏", "小满", "芒种", "夏至",
            "小暑", "大暑", "立秋", "处暑", "白露", "秋分",
            "寒露", "霜降", "立冬", "小雪", "大雪", "冬至"
        };
        private static readonly double[] _termC21 =
        {
            5.4055, 20.12, 3.87, 18.73, 5.63, 20.646,
            4.81, 20.1, 5.52, 21.04, 5.678, 21.37,
            7.108, 22.83, 7.5, 23.13, 7.646, 23.042,
            8.318, 23.438, 7.438, 22.36, 7.18, 21.94
        };
        private static readonly double[] _termC20 =
        {
            6.11, 20.84, 4.6295, 19.4599, 6.3826, 21.4155,
            5.59, 20.888, 6.318, 21.86, 6.5, 22.2,
            7.928, 23.65, 8.35, 23.95, 8.44, 23.822,
            9.098, 24.218, 8.218, 23.08, 7.9, 22.6
        };

        private static readonly Dictionary<DateTime, DayCalendarInfo> _cache = new Dictionary<DateTime, DayCalendarInfo>();
        private static readonly object _cacheLock = new object();
        private static string _cachedLang = "";

        public static string GetSolarTerm(DateTime d)
        {
            int y = d.Year;
            if (y < 1901 || y > 2099) return null;
            int idx1 = (d.Month - 1) * 2;
            int idx2 = idx1 + 1;
            if (d.Day == ComputeSolarTermDay(y, idx1)) return _solarTermNames[idx1];
            if (d.Day == ComputeSolarTermDay(y, idx2)) return _solarTermNames[idx2];
            return null;
        }

        private static int ComputeSolarTermDay(int year, int termIdx)
        {
            int yy = year % 100;
            double c = (year >= 2000) ? _termC21[termIdx] : _termC20[termIdx];
            int leapAdj = (yy - 1) / 4;
            if (year >= 2000)
                leapAdj = (termIdx <= 1) ? ((yy - 1) / 4) : (yy / 4);
            else
                leapAdj = (termIdx <= 1) ? ((yy - 1) / 4) : (yy / 4);
            int day = (int)(yy * 0.2422 + c) - leapAdj;
            // Well-known 21st-century 1-day astronomical edge adjustments
            if (year == 2026 && termIdx == 1) day -= 1; // 2026 大寒 1/20
            if (year == 2019 && termIdx == 0) day -= 1;
            if (year == 2082 && termIdx == 1) day += 1;
            if (year == 2026 && termIdx == 3) day -= 1; // 2026 雨水 2/18
            if (year == 2084 && termIdx == 5) day += 1;
            if (year == 2008 && termIdx == 10) day += 1;
            if (year == 2016 && termIdx == 12) day += 1;
            if (year == 2002 && termIdx == 14) day += 1;
            if (year == 2027 && termIdx == 16) day += 1;
            if (year == 2042 && termIdx == 17) day += 1;
            if (year == 2089 && termIdx == 19) day += 1;
            if (year == 2089 && termIdx == 20) day += 1;
            if (year == 2021 && termIdx == 23) day -= 1;
            return day;
        }

        public static DayCalendarInfo GetDayInfo(DateTime date)
        {
            DateTime key = date.Date;
            string curLang = L10n.CurrentCode;
            lock (_cacheLock)
            {
                if (_cachedLang != curLang)
                {
                    _cache.Clear();
                    _cachedLang = curLang;
                }
                DayCalendarInfo cached;
                if (_cache.TryGetValue(key, out cached)) return cached;
            }

            var info = new DayCalendarInfo();
            string rawSolarTerm = GetSolarTerm(key);

            // 1. Exact Chinese/East-Asian Lunar date (handles leap months!)
            int lYear = key.Year, lMonth = 1, lDay = 1;
            bool isLeapMonth = false;
            bool isLunarNewYearsEve = false;
            try
            {
                if (key >= _lunarCal.MinSupportedDateTime && key <= _lunarCal.MaxSupportedDateTime)
                {
                    lYear = _lunarCal.GetYear(key);
                    int rawMonth = _lunarCal.GetMonth(key);
                    lDay = _lunarCal.GetDayOfMonth(key);
                    int leapM = _lunarCal.GetLeapMonth(lYear);
                    if (leapM > 0)
                    {
                        if (rawMonth == leapM) { isLeapMonth = true; lMonth = rawMonth - 1; }
                        else if (rawMonth > leapM) { lMonth = rawMonth - 1; }
                        else { lMonth = rawMonth; }
                    }
                    else
                    {
                        lMonth = rawMonth;
                    }

                    DateTime tomorrow = key.AddDays(1);
                    if (!isLeapMonth && tomorrow <= _lunarCal.MaxSupportedDateTime &&
                        _lunarCal.GetMonth(tomorrow) == 1 && _lunarCal.GetDayOfMonth(tomorrow) == 1)
                    {
                        isLunarNewYearsEve = true;
                    }

                    int gzIdx = (lYear - 4) % 60;
                    if (gzIdx < 0) gzIdx += 60;
                    string gz = _tiangan[gzIdx % 10] + _dizhi[gzIdx % 12];
                    string zod = _zodiacs[gzIdx % 12];
                    string mName = (lMonth >= 1 && lMonth <= 12) ? _lunarMonths[lMonth] : (lMonth + "月");
                    if (isLeapMonth) mName = "闰" + mName;
                    string dName = (lDay >= 1 && lDay <= 30) ? _lunarDays[lDay] : (lDay + "日");

                    if (curLang == "zh-CN")
                    {
                        info.GanZhiYear = gz;
                        info.Zodiac = zod;
                        info.LunarMonth = mName;
                        info.LunarDay = dName;
                        info.LunarShort = mName + dName;
                        info.CellLunar = (lDay == 1) ? mName : dName;
                    }
                    else if (curLang == "zh-TW")
                    {
                        info.GanZhiYear = gz;
                        info.Zodiac = L10n.ToTraditionalLunar(zod);
                        info.LunarMonth = L10n.ToTraditionalLunar(mName);
                        info.LunarDay = dName;
                        info.LunarShort = info.LunarMonth + dName;
                        info.CellLunar = (lDay == 1) ? info.LunarMonth : dName;
                    }
                    else if (curLang == "ko")
                    {
                        string leapPre = isLeapMonth ? "윤" : "";
                        info.LunarShort = string.Format("{0}{1}.{2}", leapPre, lMonth, lDay);
                        info.CellLunar = string.Format("{0}.{1}", lMonth, lDay);
                    }
                }
            }
            catch { }

            // 2. Traditional Chinese Lunar & Solar Festivals (base CN dataset)
            string cnFest = null;
            bool cnMajor = false;
            if (!isLeapMonth && lMonth > 0)
            {
                if (isLunarNewYearsEve) { cnFest = "除夕"; cnMajor = true; }
                else if (lMonth == 1 && lDay == 1) { cnFest = "春节"; cnMajor = true; }
                else if (lMonth == 1 && lDay == 15) { cnFest = "元宵节"; cnMajor = true; }
                else if (lMonth == 2 && lDay == 2) { cnFest = "龙抬头"; }
                else if (lMonth == 5 && lDay == 5) { cnFest = "端午节"; cnMajor = true; }
                else if (lMonth == 7 && lDay == 7) { cnFest = "七夕"; cnMajor = true; }
                else if (lMonth == 7 && lDay == 15) { cnFest = "中元节"; }
                else if (lMonth == 8 && lDay == 15) { cnFest = "中秋节"; cnMajor = true; }
                else if (lMonth == 9 && lDay == 9) { cnFest = "重阳节"; }
                else if (lMonth == 12 && lDay == 8) { cnFest = "腊八节"; }
                else if (lMonth == 12 && lDay == 23) { cnFest = "小年"; }
            }

            if (cnFest == null && rawSolarTerm == "清明") { cnFest = "清明节"; cnMajor = true; }

            if (cnFest == null)
            {
                int m = key.Month, day = key.Day;
                if (m == 1 && day == 1) { cnFest = "元旦"; cnMajor = true; }
                else if (m == 2 && day == 14) { cnFest = "情人节"; }
                else if (m == 3 && day == 8) { cnFest = "妇女节"; }
                else if (m == 3 && day == 12) { cnFest = "植树节"; }
                else if (m == 4 && day == 1) { cnFest = "愚人节"; }
                else if (m == 5 && day == 1) { cnFest = "劳动节"; cnMajor = true; }
                else if (m == 5 && day == 4) { cnFest = "青年节"; }
                else if (m == 6 && day == 1) { cnFest = "儿童节"; }
                else if (m == 7 && day == 1) { cnFest = "建党节"; }
                else if (m == 8 && day == 1) { cnFest = "建军节"; }
                else if (m == 9 && day == 10) { cnFest = "教师节"; }
                else if (m == 10 && day == 1) { cnFest = "国庆节"; cnMajor = true; }
                else if (m == 10 && day == 31) { cnFest = "万圣夜"; }
                else if (m == 12 && day == 24) { cnFest = "平安夜"; }
                else if (m == 12 && day == 25) { cnFest = "圣诞节"; cnMajor = true; }
                else if (m == 5 && key.DayOfWeek == DayOfWeek.Sunday && day >= 8 && day <= 14) { cnFest = "母亲节"; }
                else if (m == 6 && key.DayOfWeek == DayOfWeek.Sunday && day >= 15 && day <= 21) { cnFest = "父亲节"; }
                else if (m == 11 && key.DayOfWeek == DayOfWeek.Thursday && day >= 22 && day <= 28) { cnFest = "感恩节"; }
            }

            // 3. Culturally localized 10-region holiday & solar term resolution!
            string locFest, locTerm;
            bool locMajor;
            L10n.ResolveRegionalHoliday(key, lMonth, lDay, isLeapMonth, isLunarNewYearsEve, cnFest, cnMajor, rawSolarTerm, out locFest, out locMajor, out locTerm);
            info.Festival = locFest;
            info.IsMajorFestival = locMajor;
            info.SolarTerm = locTerm;

            lock (_cacheLock)
            {
                if (_cache.Count > 800) _cache.Clear();
                _cache[key] = info;
            }
            return info;
        }

        public static Tuple<string, int> FindNextMajorFestival(DateTime fromDate, int maxDaysAhead = 95)
        {
            DateTime d = fromDate.Date;
            for (int i = 1; i <= maxDaysAhead; i++)
            {
                var inf = GetDayInfo(d.AddDays(i));
                if (inf.IsMajorFestival && !string.IsNullOrEmpty(inf.Festival))
                    return Tuple.Create(inf.Festival, i);
            }
            return null;
        }

        public static string FormatSolarDate(DateTime dt, string style)
        {
            return L10n.FormatSolarDate(dt, style);
        }
    }

    // =========================================================================
    // OFF-UI-THREAD GPU UTILIZATION SAMPLER (WIN 10 1709+ & WIN 11 TASKMGR ENGINE)
    // =========================================================================
    internal static class GpuUsageSampler
    {
        private static readonly object _lock = new object();
        private static List<Tuple<string, PerformanceCounter>> _counters;
        private static DateTime _lastEnumUtc = DateTime.MinValue;
        private static DateTime _lastSampleUtc = DateTime.MinValue;
        private static int _cachedPct = -1;
        private static int _inFlight;
        private static bool _unavailable;

        public static int GetCachedPercent()
        {
            return _cachedPct;
        }

        public static void TriggerSampleAsync(Action<int> onUpdated)
        {
            if (_unavailable) return;
            if ((DateTime.UtcNow - _lastSampleUtc).TotalMilliseconds < 1800) return;
            if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                int pct = -1;
                try
                {
                    lock (_lock)
                    {
                        bool needRebuild = (_counters == null || (DateTime.UtcNow - _lastEnumUtc).TotalSeconds > 16);
                        if (needRebuild)
                        {
                            DisposeCountersLocked();
                            if (!PerformanceCounterCategory.Exists("GPU Engine"))
                            {
                                _unavailable = true;
                                return;
                            }
                            var cat = new PerformanceCounterCategory("GPU Engine");
                            string[] insts = cat.GetInstanceNames();
                            _counters = new List<Tuple<string, PerformanceCounter>>();
                            for (int i = 0; i < insts.Length; i++)
                            {
                                string name = insts[i];
                                int engIdx = name.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
                                if (engIdx < 0) continue;
                                string engType = name.Substring(engIdx + 8);
                                // Track the main GPU engines just like Task Manager
                                if (!engType.Equals("3D", StringComparison.OrdinalIgnoreCase) &&
                                    !engType.Equals("Copy", StringComparison.OrdinalIgnoreCase) &&
                                    !engType.Equals("VideoDecode", StringComparison.OrdinalIgnoreCase) &&
                                    !engType.Equals("VideoEncode", StringComparison.OrdinalIgnoreCase) &&
                                    !engType.Equals("Compute_0", StringComparison.OrdinalIgnoreCase))
                                    continue;
                                try
                                {
                                    var pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true);
                                    pc.NextValue(); // prime baseline
                                    _counters.Add(Tuple.Create(engType, pc));
                                }
                                catch { }
                            }
                            _lastEnumUtc = DateTime.UtcNow;
                            if (_counters.Count > 0) Thread.Sleep(160);
                        }

                        if (_counters != null && _counters.Count > 0)
                        {
                            var sums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                            for (int i = 0; i < _counters.Count; i++)
                            {
                                try
                                {
                                    float v = _counters[i].Item2.NextValue();
                                    if (v > 0 && !float.IsNaN(v) && !float.IsInfinity(v))
                                    {
                                        double cur;
                                        sums.TryGetValue(_counters[i].Item1, out cur);
                                        sums[_counters[i].Item1] = cur + v;
                                    }
                                }
                                catch { }
                            }
                            double maxEng = 0.0;
                            foreach (var v in sums.Values)
                                if (v > maxEng) maxEng = v;
                            pct = (int)Math.Round(Math.Max(0.0, Math.Min(100.0, maxEng)));
                        }
                        _lastSampleUtc = DateTime.UtcNow;
                        if (pct >= 0) _cachedPct = pct;
                    }
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _inFlight, 0);
                }

                if (pct >= 0 && onUpdated != null)
                    onUpdated(pct);
            });
        }

        public static void DisposeAll()
        {
            lock (_lock)
            {
                DisposeCountersLocked();
            }
        }

        private static void DisposeCountersLocked()
        {
            if (_counters == null) return;
            for (int i = 0; i < _counters.Count; i++)
            {
                try { _counters[i].Item2.Dispose(); } catch { }
            }
            _counters = null;
        }
    }

    // =========================================================================
    // LIVE WEATHER WIDGET SERVICE (AUTO IP LOCATION OR MANUAL CITY, 15-MIN CACHE)
    // =========================================================================
    internal sealed class WeatherData
    {
        public string City = "";
        public int TempC;
        public int FeelsLikeC;
        public int HighC;
        public int LowC;
        public int Humidity;
        public int WindKmh;
        public int WmoCode;
        public string Condition = "";
        public string Glyph = "☀";
        public Color AccentColor = Color.FromRgb(245, 158, 11);
        public DateTime FetchedUtc;
        public bool Ok;
    }

    internal static class WeatherService
    {
        private const int MaxWeatherCacheEntries = 32;
        private static readonly object _cacheLock = new object();
        private static readonly Dictionary<string, WeatherData> _cache = new Dictionary<string, WeatherData>(StringComparer.OrdinalIgnoreCase);

        static WeatherService()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
                if (ServicePointManager.DefaultConnectionLimit < 16) ServicePointManager.DefaultConnectionLimit = 16;
                ServicePointManager.Expect100Continue = false;
            }
            catch { }
        }

        public static WeatherData GetCached(bool autoDetect, string manualCity)
        {
            if (!autoDetect && string.IsNullOrWhiteSpace(manualCity)) return null;
            string key = BuildKey(autoDetect, manualCity);
            lock (_cacheLock)
            {
                WeatherData d;
                if (_cache.TryGetValue(key, out d) && d.Ok && (DateTime.UtcNow - d.FetchedUtc).TotalMinutes < 15)
                    return d;
            }
            return null;
        }

        public static void FetchAsync(bool autoDetect, string manualCity, bool forceRefresh, Action<WeatherData> onDone)
        {
            if (!autoDetect && string.IsNullOrWhiteSpace(manualCity))
            {
                if (onDone != null)
                    onDone(new WeatherData { Ok = false, City = L10n.T("w_weather_need_city") });
                return;
            }

            string key = BuildKey(autoDetect, manualCity);
            if (!forceRefresh)
            {
                var cached = GetCached(autoDetect, manualCity);
                if (cached != null)
                {
                    if (onDone != null) onDone(cached);
                    return;
                }
            }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                WeatherData data = FetchSync(autoDetect, manualCity);
                if (data != null && data.Ok)
                {
                    data.FetchedUtc = DateTime.UtcNow;
                    lock (_cacheLock)
                    {
                        if (_cache.Count >= MaxWeatherCacheEntries) _cache.Clear();
                        _cache[key] = data;
                    }
                }
                if (onDone != null) onDone(data);
            });
        }

        internal static string BuildKey(bool autoDetect, string manualCity)
        {
            string c;
            if (autoDetect) c = "__AUTO__";
            else if (string.IsNullOrWhiteSpace(manualCity)) c = "__UNSET__";
            else c = "city:" + manualCity.Trim().ToLowerInvariant();
            return c + "|" + (L10n.CurrentCode ?? "zh-CN");
        }

        private static string HttpGetJson(string url, int timeoutMs = 5500)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.KeepAlive = true;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.UserAgent = "LucDock/4.0 (Windows NT 10.0)";
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var st = resp.GetResponseStream())
            using (var rd = new StreamReader(st, Encoding.UTF8))
            {
                return rd.ReadToEnd();
            }
        }

        private static double AsDouble(object o, double defVal = 0.0)
        {
            if (o == null) return defVal;
            try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return defVal; }
        }

        private static int AsInt(object o, int defVal = 0)
        {
            return (int)Math.Round(AsDouble(o, defVal));
        }

        private static WeatherData FetchSync(bool autoDetect, string manualCity)
        {
            var ser = new JavaScriptSerializer();
            double lat = 0, lon = 0;
            bool hasCoords = false;
            string cityName = (manualCity ?? "").Trim();

            // 1. Resolve coordinates (Manual city via Open-Meteo Geocoding OR Auto IP lookup ONLY when autoDetect is enabled)
            if (!autoDetect && string.IsNullOrWhiteSpace(cityName))
            {
                return new WeatherData { Ok = false, City = L10n.T("w_weather_need_city") };
            }
            if (!autoDetect && !string.IsNullOrWhiteSpace(cityName))
            {
                try
                {
                    string lang = (L10n.CurrentCode ?? "zh-CN").StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh" : (L10n.CurrentCode ?? "en").Split('-')[0];
                    string gUrl = "https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(cityName) + "&count=1&language=" + lang + "&format=json";
                    var gObj = ser.DeserializeObject(HttpGetJson(gUrl)) as Dictionary<string, object>;
                    if (gObj != null && gObj.ContainsKey("results"))
                    {
                        var arr = gObj["results"] as object[];
                        if (arr != null && arr.Length > 0)
                        {
                            var first = arr[0] as Dictionary<string, object>;
                            if (first != null)
                            {
                                lat = AsDouble(first.ContainsKey("latitude") ? first["latitude"] : null);
                                lon = AsDouble(first.ContainsKey("longitude") ? first["longitude"] : null);
                                string rn = first.ContainsKey("name") ? Convert.ToString(first["name"]) : "";
                                if (!string.IsNullOrWhiteSpace(rn)) cityName = rn;
                                hasCoords = true;
                            }
                        }
                    }
                }
                catch { }
            }
            else
            {
                // Auto-detect city via HTTPS IP geolocation only (avoid plaintext HTTP endpoints)
                try
                {
                    var ipObj = ser.DeserializeObject(HttpGetJson("https://ipwho.is/", 4500)) as Dictionary<string, object>;
                    if (ipObj != null && ipObj.ContainsKey("latitude") && ipObj.ContainsKey("longitude"))
                    {
                        lat = AsDouble(ipObj["latitude"]);
                        lon = AsDouble(ipObj["longitude"]);
                        cityName = ipObj.ContainsKey("city") ? Convert.ToString(ipObj["city"]) : "";
                        hasCoords = true;
                    }
                }
                catch (Exception ex) { DiagLog.Error("WeatherGeo", ex); }
            }

            // 2. Fetch live weather from Open-Meteo (accurate, zero API key, global + China friendly)
            if (hasCoords)
            {
                try
                {
                    string fUrl = string.Format(
                        CultureInfo.InvariantCulture,
                        "https://api.open-meteo.com/v1/forecast?latitude={0:0.####}&longitude={1:0.####}&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,wind_speed_10m&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1",
                        lat, lon);
                    var fObj = ser.DeserializeObject(HttpGetJson(fUrl)) as Dictionary<string, object>;
                    if (fObj != null && fObj.ContainsKey("current"))
                    {
                        var cur = fObj["current"] as Dictionary<string, object>;
                        if (cur != null)
                        {
                            int wmo = cur.ContainsKey("weather_code") ? AsInt(cur["weather_code"]) : 0;
                            var wd = new WeatherData
                            {
                                City = string.IsNullOrWhiteSpace(cityName) ? L10n.T("w_weather") : cityName,
                                TempC = AsInt(cur.ContainsKey("temperature_2m") ? cur["temperature_2m"] : 0),
                                FeelsLikeC = AsInt(cur.ContainsKey("apparent_temperature") ? cur["apparent_temperature"] : 0),
                                Humidity = AsInt(cur.ContainsKey("relative_humidity_2m") ? cur["relative_humidity_2m"] : 0),
                                WindKmh = AsInt(cur.ContainsKey("wind_speed_10m") ? cur["wind_speed_10m"] : 0),
                                WmoCode = wmo,
                                Ok = true
                            };
                            wd.HighC = wd.TempC + 2;
                            wd.LowC = wd.TempC - 3;
                            if (fObj.ContainsKey("daily"))
                            {
                                var daily = fObj["daily"] as Dictionary<string, object>;
                                if (daily != null)
                                {
                                    var hiArr = daily.ContainsKey("temperature_2m_max") ? daily["temperature_2m_max"] as object[] : null;
                                    var loArr = daily.ContainsKey("temperature_2m_min") ? daily["temperature_2m_min"] as object[] : null;
                                    if (hiArr != null && hiArr.Length > 0) wd.HighC = AsInt(hiArr[0], wd.HighC);
                                    if (loArr != null && loArr.Length > 0) wd.LowC = AsInt(loArr[0], wd.LowC);
                                }
                            }
                            ApplyWmoPresentation(wd);
                            return wd;
                        }
                    }
                }
                catch { }
            }

            // 3. Fallback: wttr.in JSON API (never trigger IP geolocation when autoDetect is disabled and city is empty)
            if (!autoDetect && string.IsNullOrWhiteSpace(manualCity))
                return new WeatherData { Ok = false, City = L10n.T("w_weather_need_city") };
            try
            {
                string q = autoDetect ? "" : Uri.EscapeDataString(manualCity.Trim());
                string wUrl = "https://wttr.in/" + q + "?format=j1";
                var wObj = ser.DeserializeObject(HttpGetJson(wUrl, 6000)) as Dictionary<string, object>;
                if (wObj != null && wObj.ContainsKey("current_condition"))
                {
                    var ccArr = wObj["current_condition"] as object[];
                    if (ccArr != null && ccArr.Length > 0)
                    {
                        var cc = ccArr[0] as Dictionary<string, object>;
                        if (cc != null)
                        {
                            string areaCity = cityName;
                            if (string.IsNullOrWhiteSpace(areaCity) && wObj.ContainsKey("nearest_area"))
                            {
                                var naArr = wObj["nearest_area"] as object[];
                                if (naArr != null && naArr.Length > 0)
                                {
                                    var na = naArr[0] as Dictionary<string, object>;
                                    var an = (na != null && na.ContainsKey("areaName")) ? na["areaName"] as object[] : null;
                                    if (an != null && an.Length > 0)
                                    {
                                        var d0 = an[0] as Dictionary<string, object>;
                                        if (d0 != null && d0.ContainsKey("value")) areaCity = Convert.ToString(d0["value"]);
                                    }
                                }
                            }
                            int code = MapWttrCodeToWmo(AsInt(cc.ContainsKey("weatherCode") ? cc["weatherCode"] : 113, 113));
                            var wd = new WeatherData
                            {
                                City = string.IsNullOrWhiteSpace(areaCity) ? L10n.T("w_weather") : areaCity,
                                TempC = AsInt(cc.ContainsKey("temp_C") ? cc["temp_C"] : 0),
                                FeelsLikeC = AsInt(cc.ContainsKey("FeelsLikeC") ? cc["FeelsLikeC"] : 0),
                                Humidity = AsInt(cc.ContainsKey("humidity") ? cc["humidity"] : 0),
                                WindKmh = AsInt(cc.ContainsKey("windspeedKmph") ? cc["windspeedKmph"] : 0),
                                WmoCode = code,
                                Ok = true
                            };
                            wd.HighC = wd.TempC + 2;
                            wd.LowC = wd.TempC - 3;
                            if (wObj.ContainsKey("weather"))
                            {
                                var dayArr = wObj["weather"] as object[];
                                if (dayArr != null && dayArr.Length > 0)
                                {
                                    var d0 = dayArr[0] as Dictionary<string, object>;
                                    if (d0 != null)
                                    {
                                        if (d0.ContainsKey("maxtempC")) wd.HighC = AsInt(d0["maxtempC"], wd.HighC);
                                        if (d0.ContainsKey("mintempC")) wd.LowC = AsInt(d0["mintempC"], wd.LowC);
                                    }
                                }
                            }
                            ApplyWmoPresentation(wd);
                            return wd;
                        }
                    }
                }
            }
            catch { }

            return new WeatherData { Ok = false };
        }

        private static int MapWttrCodeToWmo(int c)
        {
            if (c == 113) return 0;
            if (c == 116) return 2;
            if (c == 119 || c == 122) return 3;
            if (c == 143 || c == 248 || c == 260) return 45;
            if (c >= 200 && c < 240) return 95;
            if (c >= 323 && c <= 395) return 73;
            if (c >= 176) return 61;
            return 1;
        }

        private static void ApplyWmoPresentation(WeatherData wd)
        {
            bool isNight = (DateTime.Now.Hour < 6 || DateTime.Now.Hour >= 19);
            int c = wd.WmoCode;
            string lang = L10n.CurrentCode ?? "zh-CN";
            bool zhCn = lang.Equals("zh-CN", StringComparison.OrdinalIgnoreCase);
            bool zhTw = lang.Equals("zh-TW", StringComparison.OrdinalIgnoreCase);
            bool ja = lang.Equals("ja", StringComparison.OrdinalIgnoreCase);
            bool ko = lang.Equals("ko", StringComparison.OrdinalIgnoreCase);

            if (c == 0)
            {
                wd.Glyph = isNight ? "🌙" : "☀";
                wd.AccentColor = isNight ? Color.FromRgb(99, 102, 241) : Color.FromRgb(245, 158, 11);
                wd.Condition = zhCn ? "晴朗" : (zhTw ? "晴朗" : (ja ? "快晴" : (ko ? "맑음" : "Clear")));
            }
            else if (c == 1 || c == 2)
            {
                wd.Glyph = isNight ? "☁" : "⛅";
                wd.AccentColor = Color.FromRgb(56, 189, 248);
                wd.Condition = zhCn ? "多云" : (zhTw ? "多雲" : (ja ? "晴れ時々曇り" : (ko ? "구름 조금" : "Partly Cloudy")));
            }
            else if (c == 3)
            {
                wd.Glyph = "☁";
                wd.AccentColor = Color.FromRgb(100, 116, 139);
                wd.Condition = zhCn ? "阴天" : (zhTw ? "陰天" : (ja ? "曇り" : (ko ? "흐림" : "Overcast")));
            }
            else if (c == 45 || c == 48)
            {
                wd.Glyph = "🌫";
                wd.AccentColor = Color.FromRgb(148, 163, 184);
                wd.Condition = zhCn ? "雾霾" : (zhTw ? "起霧" : (ja ? "霧" : (ko ? "안개" : "Foggy")));
            }
            else if (c >= 51 && c <= 67)
            {
                wd.Glyph = "🌧";
                wd.AccentColor = Color.FromRgb(14, 165, 233);
                wd.Condition = zhCn ? "小雨" : (zhTw ? "有雨" : (ja ? "雨" : (ko ? "비" : "Rain")));
            }
            else if (c >= 71 && c <= 77 || c == 85 || c == 86)
            {
                wd.Glyph = "❄";
                wd.AccentColor = Color.FromRgb(59, 130, 246);
                wd.Condition = zhCn ? "降雪" : (zhTw ? "降雪" : (ja ? "雪" : (ko ? "눈" : "Snow")));
            }
            else if (c >= 80 && c <= 82)
            {
                wd.Glyph = "🌦";
                wd.AccentColor = Color.FromRgb(2, 132, 199);
                wd.Condition = zhCn ? "阵雨" : (zhTw ? "陣雨" : (ja ? "にわか雨" : (ko ? "소나기" : "Showers")));
            }
            else if (c >= 95)
            {
                wd.Glyph = "⛈";
                wd.AccentColor = Color.FromRgb(139, 92, 246);
                wd.Condition = zhCn ? "雷阵雨" : (zhTw ? "雷陣雨" : (ja ? "雷雨" : (ko ? "뇌우" : "Thunderstorm")));
            }
            else
            {
                wd.Glyph = "⛅";
                wd.AccentColor = Color.FromRgb(56, 189, 248);
                wd.Condition = zhCn ? "多云" : (zhTw ? "多雲" : (ja ? "曇り" : (ko ? "흐림" : "Cloudy")));
            }
        }
    }

    public class DesktopWidgetsWindow : Window
    {
        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const int GWL_HWNDPARENT = -8;
        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOZORDER = 0x0004;

        private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
        private const byte VK_MEDIA_PREV_TRACK = 0xB1;
        private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x, y, cx, cy;
            public uint flags;
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string cls, string title);

        private static IntPtr FindDesktopHostHwnd()
        {
            IntPtr progman = Native.FindWindow("Progman", null);
            IntPtr defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero) return progman;
            IntPtr worker = IntPtr.Zero;
            while (true)
            {
                worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null);
                if (worker == IntPtr.Zero) break;
                defView = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero) return worker;
            }
            return progman;
        }

        private readonly DockPrefs _prefs;
        private readonly string _todosPath;
        private readonly Action _onPositionChanged;
        private readonly Action _onOpenWidgetSettings;
        private readonly bool _isPrimary;
        private readonly string _groupId;
        private readonly DesktopWidgetsWindow _coordinator;
        private readonly Dictionary<string, DesktopWidgetsWindow> _peers = new Dictionary<string, DesktopWidgetsWindow>(StringComparer.OrdinalIgnoreCase);
        private readonly Grid _outerHost;
        private readonly Border _magneticHalo;
        private readonly Border _fuseHintTop;
        private readonly Border _fuseHintBottom;
        private readonly StackPanel _columnsHost;
        private readonly StackPanel _rootStack;
        private readonly StackPanel _overflowStack;
        private readonly ScaleTransform _winScaleTf;
        private readonly TranslateTransform _winSlideTf;
        private readonly DispatcherTimer _tickTimer;
        private ResourceDictionary _menuRes;
        private int _liveTickCount;
        private IntPtr _hwnd = IntPtr.Zero;
        private double _innerBarW = 268;
        private int _quoteIdx = -1;
        private bool _closing;

        // Smooth non-blocking drag & phone-style live magnetic fusion preview state
        private bool _smoothDragDown;
        private bool _isSmoothDragging;
        private Point _dragStartScreen;
        private double _dragStartLeft;
        private double _dragStartTop;
        private BitmapSource _dragPreviewBmp;
        private double _dragPreviewW;
        private double _dragPreviewH;
        private DesktopWidgetsWindow _magneticTarget;
        private int _magneticInsertIdx = -1;
        private bool _magneticGlowActive;
        private Border _livePreviewSlot;
        private int _livePreviewIndex = -1;
        private readonly List<Border> _cardHoverPills = new List<Border>();
        private readonly List<int> _rowModStartIndices = new List<int>();
        private string _activeEditModId;
        private Border _activeEditPill;
        private Border _activeEditHalo;
        private DateTime _editModeOpenedUtc = DateTime.MinValue;
        private long _lastMagTickMs;
        private double _lastMagX;
        private double _lastMagY;

        // Weather live UI elements
        private TextBlock _weatherCityText;
        private TextBlock _weatherTempText;
        private TextBlock _weatherCondText;
        private TextBlock _weatherGlyphText;
        private TextBlock _weatherHlText;
        private TextBlock _weatherFeelsText;
        private TextBlock _weatherHumText;
        private TextBlock _weatherWindText;
        private DateTime _lastWeatherRefreshUtc = DateTime.MinValue;
        private int _weatherReqSeq;

        public bool IsAnyWidgetActive
        {
            get
            {
                if (IsActive) return true;
                foreach (var p in _peers.Values)
                    if (p != null && p.IsActive) return true;
                return false;
            }
        }

        // Live updated visual elements
        private TextBlock _greetText;
        private TextBlock _timeText;
        private TextBlock _secText;
        private TextBlock _flipHour;
        private TextBlock _flipMin;
        private TextBlock _dateText;
        private TextBlock _lunarDateText;
        private Border _festivalBadgeWrap;
        private TextBlock _festivalBadgeText;
        private TextBlock _clockDayBarPct;
        private ScaleTransform _clockDayBarScale;
        private RotateTransform _analogHourRot;
        private RotateTransform _analogMinRot;
        private RotateTransform _analogSecRot;

        // Pomodoro state
        private int _pomoTotalSec = 25 * 60;
        private int _pomoRemainSec = 25 * 60;
        private bool _pomoRunning;
        private bool _pomoIsBreak;
        private TextBlock _pomoTimeText;
        private TextBlock _pomoPlayBtnText;
        private Border _pomoProgressFill;

        // Todo state
        private List<TodoItem> _todos = new List<TodoItem>();
        private FontFamily _todoFont;
        private Brush _todoMainBr, _todoSubBr, _todoSubtleBr;
        private StackPanel _todoItemsHost;
        private TextBlock _todoBadgeText;
        private TextBlock _todoProgressText;
        private ScaleTransform _todoProgressScale;
        private int _todoSizeTier = 1;

        // Music SMTC & Live Synced Lyrics state
        private UIElement _musicCardWrapper;
        private TextBlock _musicTitleText;
        private TextBlock _musicSubText;
        private TextBlock _musicInlineLyricText;
        private TextBlock _musicPlayGlyph;
        private Image _musicCoverImg;
        private Image _musicBadgeImg;
        private Border _musicBadgeWrap;
        private Ellipse _musicStatusDot;
        private StackPanel _musicSeekContainer;
        private Grid _musicSeekHost;
        private Border _musicProgressTrack;
        private Border _musicProgressFill;
        private ScaleTransform _musicProgressTrackScaleY;
        private ScaleTransform _musicProgressFillScaleX;
        private Ellipse _musicProgressThumb;
        private TranslateTransform _musicProgressThumbTf;
        private TextBlock _musicCurTimeText;
        private TextBlock _musicTotTimeText;
        private bool _seekDragging;
        private DateTime _seekHoldUntilUtc = DateTime.MinValue;
        private TextBlock _volIconGlyph;
        private Brush _volIconDefaultBrush;
        private TextBlock _volPctText;
        private Border _volTrack;
        private Border _volFill;
        private ScaleTransform _volFillScaleX;
        private Ellipse _volThumb;
        private TranslateTransform _volThumbTf;
        private bool _volDragging;
        private double _volLevel = 1.0;
        private bool _volMuted;
        private bool _hasAppAudioSession;
        private string _lastVolAppId = "";
        private Border _musicSwitchBtn;
        private MediaSnapshot _lastMedia = new MediaSnapshot();
        private int _mediaPollInFlight;
        private readonly Dictionary<string, BitmapSource> _playerIcons = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        // Live Synced Lyrics UI & state
        private UIElement _lyricsCardWrapper;
        private TextBlock _lyricPrevText;
        private TranslateTransform _lyricPrevTf;
        private StackPanel _lyricCurWrap;
        private TranslateTransform _lyricCurTf;
        private ScaleTransform _lyricCurScale;
        private TextBlock _lyricCurText;
        private TextBlock _lyricTransText;
        private TranslateTransform _lyricTransTf;
        private TextBlock _lyricRomaText;
        private TextBlock _lyricNextText;
        private TranslateTransform _lyricNextTf;
        private TextBlock _lyricToastText;
        private StackPanel _lyricToolbar;
        private Border _lyricTransChip;
        private Border _lyricRomaChip;
        private Border _musicSwitchHint;
        private SongLyrics _activeLyrics;
        private string _activeLyricsQueryKey = "";
        private string _lastTrackBaseKey = "";
        private double _lastTrackDurSec;
        private int _staleDurWaitTicks;
        private bool _lyricsFetchDone;
        private int _lastShownLyricIdx = -2;
        private double _lyricsOffsetSec = 0.0;
        private readonly DispatcherTimer _lyricSyncTimer;

        // Countdown & Progress state
        private TextBlock _dayPctText, _monthPctText, _yearPctText, _countdownText, _countdownDetailText, _countdownHeroNum, _countdownHeroUnit;
        private Border _dayFill, _monthFill, _yearFill;

        // Stats state
        private TextBlock _cpuText, _memText, _diskText;
        private ScaleTransform _cpuBarScale, _memBarScale, _diskBarScale;
        private ulong _prevIdle, _prevKernel, _prevUser;
        private bool _hasCpu;

        public DesktopWidgetsWindow(DockPrefs prefs, string todosPath, Action onPositionChanged, Action onOpenWidgetSettings = null)
            : this(prefs, todosPath, onPositionChanged, onOpenWidgetSettings, "main", null)
        {
        }

        private DesktopWidgetsWindow(
            DockPrefs prefs,
            string todosPath,
            Action onPositionChanged,
            Action onOpenWidgetSettings,
            string groupId,
            DesktopWidgetsWindow coordinator)
        {
            _prefs = prefs;
            _todosPath = todosPath;
            _onPositionChanged = onPositionChanged;
            _onOpenWidgetSettings = onOpenWidgetSettings;
            _groupId = string.IsNullOrWhiteSpace(groupId) ? "main" : groupId;
            _isPrimary = (coordinator == null);
            _coordinator = coordinator ?? this;
            _menuRes = FluentFlyoutTheme.BuildContextMenuResources(_prefs.Theme ?? "light");

            LoadTodos();
            TodoStore.Changed += OnTodoStoreChanged;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Left = _prefs.WidgetX;
            Top = _prefs.WidgetY;

            _winScaleTf = new ScaleTransform(1.0, 1.0);
            _winSlideTf = new TranslateTransform(0.0, 0.0);
            var winTg = new TransformGroup();
            winTg.Children.Add(_winScaleTf);
            winTg.Children.Add(_winSlideTf);

            _outerHost = new Grid
            {
                Margin = new Thickness(18, 28, 18, 24),
                Background = Brushes.Transparent,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = winTg
            };

            // Luminous Fluent Accent magnetic fusion halo (generous outer margin prevents any clipping at 1.02x scale!)
            Color accentC = ThemePalette.GetAccentColor(_prefs.Theme ?? "light");
            _magneticHalo = new Border
            {
                CornerRadius = new CornerRadius(24),
                Margin = new Thickness(-6, -6, -6, 6),
                Background = FrozenBrushCache.Get(Color.FromArgb(20, accentC.R, accentC.G, accentC.B)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(205, accentC.R, accentC.G, accentC.B)),
                BorderThickness = new Thickness(2.0),
                Opacity = 0.0,
                IsHitTestVisible = false
            };

            _fuseHintTop = BuildMagneticFuseHintCapsule(accentC, VerticalAlignment.Top, new Thickness(0, -15, 0, 0));
            _fuseHintBottom = BuildMagneticFuseHintCapsule(accentC, VerticalAlignment.Bottom, new Thickness(0, 0, 0, -9));

            _rootStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Background = Brushes.Transparent
            };
            _overflowStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Background = Brushes.Transparent,
                Margin = new Thickness(14, 0, 0, 0),
                Visibility = Visibility.Collapsed
            };
            _columnsHost = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Background = Brushes.Transparent
            };
            _columnsHost.Children.Add(_rootStack);
            _columnsHost.Children.Add(_overflowStack);

            _outerHost.Children.Add(_magneticHalo);
            _outerHost.Children.Add(_columnsHost);
            _outerHost.Children.Add(_fuseHintTop);
            _outerHost.Children.Add(_fuseHintBottom);

            Deactivated += (s, e) => DismissActiveEditMode();

            // Non-blocking butter-smooth WPF CaptureMouse drag (enables real-time 60/144/240Hz magnetic fusion!)
            _outerHost.MouseLeftButtonDown += (s, e) =>
            {
                if (e.Handled) return;
                if (e.ChangedButton == MouseButton.Left && !(e.OriginalSource is TextBox))
                {
                    Native.POINT pt;
                    if (Native.GetCursorPos(out pt))
                    {
                        var src = PresentationSource.FromVisual(this);
                        double sx = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M11 : 1.0;
                        double sy = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M22 : 1.0;
                        _dragStartScreen = new Point(pt.X * sx, pt.Y * sy);
                        _dragStartLeft = Left;
                        _dragStartTop = Top;
                        _smoothDragDown = true;
                        _isSmoothDragging = false;
                        _magneticTarget = null;
                        _outerHost.CaptureMouse();
                    }
                }
            };

            _outerHost.MouseMove += (s, e) =>
            {
                if (!_smoothDragDown) return;
                Native.POINT pt;
                if (!Native.GetCursorPos(out pt)) return;
                var src = PresentationSource.FromVisual(this);
                double sx = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M11 : 1.0;
                double sy = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M22 : 1.0;
                double curX = pt.X * sx;
                double curY = pt.Y * sy;
                double dx = curX - _dragStartScreen.X;
                double dy = curY - _dragStartScreen.Y;

                if (!_isSmoothDragging && (Math.Abs(dx) > 4.0 || Math.Abs(dy) > 4.0))
                {
                    _isSmoothDragging = true;
                    DismissActiveEditMode();
                    CaptureDragPreviewSnapshot();
                    // Lift gently above sibling widgets during drag
                    if (_hwnd != IntPtr.Zero)
                        SetWindowPos(_hwnd, new IntPtr(0) /* HWND_TOP */, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    AnimateWindowScale(1.025, 120);
                    BeginAnimation(OpacityProperty, new DoubleAnimation(0.95, TimeSpan.FromMilliseconds(120)));
                }

                if (_isSmoothDragging)
                {
                    Left = _dragStartLeft + dx;
                    Top = _dragStartTop + dy;
                    _coordinator.UpdateMagneticProximity(this);
                }
            };

            _outerHost.MouseLeftButtonUp += (s, e) =>
            {
                if (!_smoothDragDown) return;
                // CRITICAL: snapshot & clear drag state BEFORE ReleaseMouseCapture(),
                // because ReleaseMouseCapture() synchronously fires LostMouseCapture!
                bool wasDragging = _isSmoothDragging;
                var locked = _magneticTarget;
                int insertIdx = _magneticInsertIdx;
                _smoothDragDown = false;
                _isSmoothDragging = false;
                _magneticTarget = null;
                _magneticInsertIdx = -1;
                if (_outerHost.IsMouseCaptured) _outerHost.ReleaseMouseCapture();

                if (wasDragging)
                {
                    if (locked != null && locked != this && locked.IsVisible)
                    {
                        CommitMagneticFusion(locked, insertIdx);
                    }
                    else
                    {
                        _coordinator.ClearAllMagneticHalos();
                        SetHoverPillsSuppressed(false);
                        _dragPreviewBmp = null;
                        double cx, cy;
                        ThemePalette.ClampToVirtualScreen(Left, Top, Math.Max(120, ActualWidth), Math.Max(90, ActualHeight), 4, out cx, out cy);
                        Left = cx;
                        Top = cy;
                        SaveGroupPosition(Math.Round(cx), Math.Round(cy));
                        PinToDesktopLayer();
                        AnimateWindowScale(1.0, 190, true);
                        BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150)));
                    }
                }
            };

            _outerHost.LostMouseCapture += (s, e) =>
            {
                if (_smoothDragDown || _isSmoothDragging)
                {
                    _smoothDragDown = false;
                    _isSmoothDragging = false;
                    _coordinator.ClearAllMagneticHalos();
                    SetHoverPillsSuppressed(false);
                    _magneticTarget = null;
                    _magneticInsertIdx = -1;
                    _dragPreviewBmp = null;
                    PinToDesktopLayer();
                    AnimateWindowScale(1.0, 160, false);
                    BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)));
                }
            };

            // Fallback right-click menu on background margin
            _outerHost.MouseRightButtonUp += (s, e) =>
            {
                if (e.Handled) return;
                e.Handled = true;
                OpenWidgetContextMenu(null, _outerHost);
            };

            Content = _outerHost;

            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongPtr64(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr64(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_TOOLWINDOW));
                // Attach owner to desktop Progman/WorkerW so Win+D (Show Desktop) NEVER hides our widgets!
                IntPtr deskHost = FindDesktopHostHwnd();
                if (deskHost != IntPtr.Zero)
                    Native.SetWindowLongPtr64(_hwnd, GWL_HWNDPARENT, deskHost);
                var src = HwndSource.FromHwnd(_hwnd);
                if (src != null) src.AddHook(WndProc);
                PinToDesktopLayer();
            };

            if (_isPrimary)
                RebuildWidgets();

            _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _tickTimer.Tick += (s, e) => UpdateLiveTick();
            _tickTimer.Start();

            _lyricSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _lyricSyncTimer.Tick += (s, e) => UpdateLiveLyricFrame();

            Closed += (s, e) =>
            {
                _closing = true;
                TodoStore.Changed -= OnTodoStoreChanged;
                if (_tickTimer != null) _tickTimer.Stop();
                if (_lyricSyncTimer != null) _lyricSyncTimer.Stop();
                if (_isPrimary)
                {
                    GpuUsageSampler.DisposeAll();
                    var peerCopy = new List<DesktopWidgetsWindow>(_peers.Values);
                    _peers.Clear();
                    foreach (var p in peerCopy)
                    {
                        try { if (p != null && !p._closing) p.Close(); } catch { }
                    }
                }
                if (_hwnd != IntPtr.Zero)
                {
                    try
                    {
                        var src = HwndSource.FromHwnd(_hwnd);
                        if (src != null) src.RemoveHook(WndProc);
                    }
                    catch { }
                }
            };

            if (_isPrimary)
                PollMediaAsync();
        }

        private static Border BuildMagneticFuseHintCapsule(Color accentC, VerticalAlignment va, Thickness margin)
        {
            return new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = va,
                Margin = margin,
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(11, 3.5, 11, 3.5),
                Background = FrozenBrushCache.Get(Color.FromArgb(238, accentC.R, accentC.G, accentC.B)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(160, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Opacity = 0.0,
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = L10n.T("w_fuse_hint"),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White
                }
            };
        }

        private void AnimateWindowScale(double target, int durMs, bool bounce = false)
        {
            IEasingFunction ease = bounce
                ? (IEasingFunction)new BackEase { Amplitude = 0.34, EasingMode = EasingMode.EaseOut }
                : new CubicEase { EasingMode = EasingMode.EaseOut };
            var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease };
            _winScaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            _winScaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }

        private void PlayPopInSpring(double fromSlideX)
        {
            BeginAnimation(OpacityProperty, null);
            _winScaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _winScaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _winSlideTf.BeginAnimation(TranslateTransform.XProperty, null);
            _winSlideTf.BeginAnimation(TranslateTransform.YProperty, null);
            _winScaleTf.ScaleX = 0.88;
            _winScaleTf.ScaleY = 0.88;
            _winSlideTf.X = fromSlideX;
            _winSlideTf.Y = 0.0;
            Opacity = 0.25;

            var back = new BackEase { Amplitude = 0.36, EasingMode = EasingMode.EaseOut };
            var sAnim = new DoubleAnimation(0.88, 1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = back };
            _winScaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, sAnim);
            _winScaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, sAnim);
            if (Math.Abs(fromSlideX) > 0.5)
                _winSlideTf.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromSlideX, 0.0, TimeSpan.FromMilliseconds(230)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            var opAnim = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            opAnim.Completed += (s, e) => { BeginAnimation(OpacityProperty, null); Opacity = 1.0; };
            BeginAnimation(OpacityProperty, opAnim);
        }

        private void DismissActiveEditMode()
        {
            if (_activeEditPill != null)
            {
                var p = _activeEditPill;
                var h = _activeEditHalo;
                _activeEditPill = null;
                _activeEditHalo = null;
                _activeEditModId = null;

                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                p.IsHitTestVisible = false;
                var fade = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease };
                fade.Completed += (s, e) => { if (p != _activeEditPill) p.Visibility = Visibility.Collapsed; };
                p.BeginAnimation(OpacityProperty, fade);
                var tg = p.RenderTransform as TransformGroup;
                if (tg != null && tg.Children.Count >= 2)
                {
                    var sc = tg.Children[0] as ScaleTransform;
                    var tf = tg.Children[1] as TranslateTransform;
                    if (sc != null)
                    {
                        sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.82, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
                        sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.82, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
                    }
                    if (tf != null)
                        tf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
                }
                if (h != null)
                    h.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
            }
            else
            {
                _activeEditModId = null;
                _activeEditHalo = null;
            }
        }

        private void ToggleCardEditMode(string modId, Border editPill, Border editHalo)
        {
            if (string.Equals(_activeEditModId, modId, StringComparison.OrdinalIgnoreCase) && _activeEditPill == editPill)
            {
                DismissActiveEditMode();
                return;
            }
            DismissActiveEditMode();
            _activeEditModId = modId;
            _activeEditPill = editPill;
            _activeEditHalo = editHalo;
            _editModeOpenedUtc = DateTime.UtcNow;

            editPill.Visibility = Visibility.Visible;
            editPill.IsHitTestVisible = true;
            var back = new BackEase { Amplitude = 0.42, EasingMode = EasingMode.EaseOut };
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            editPill.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            var tg = editPill.RenderTransform as TransformGroup;
            if (tg != null && tg.Children.Count >= 2)
            {
                var sc = tg.Children[0] as ScaleTransform;
                var tf = tg.Children[1] as TranslateTransform;
                if (sc != null)
                {
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.72, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = back });
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.72, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = back });
                }
                if (tf != null)
                    tf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8.0, 0.0, TimeSpan.FromMilliseconds(210)) { EasingFunction = back });
            }
            if (editHalo != null)
                editHalo.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 0.92, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        }

        private void SetHoverPillsSuppressed(bool suppressed)
        {
            if (suppressed) DismissActiveEditMode();
            for (int i = 0; i < _cardHoverPills.Count; i++)
            {
                var p = _cardHoverPills[i];
                if (p == null) continue;
                p.BeginAnimation(OpacityProperty, null);
                p.Opacity = 0.0;
                p.IsHitTestVisible = false;
                p.Visibility = Visibility.Collapsed;
            }
        }

        private void CaptureDragPreviewSnapshot()
        {
            _dragPreviewBmp = null;
            SetHoverPillsSuppressed(true);
            _columnsHost.UpdateLayout();

            _dragPreviewW = Math.Max(152, _columnsHost.ActualWidth);
            _dragPreviewH = Math.Max(64, _columnsHost.ActualHeight);
            try
            {
                int pw = Math.Max(1, (int)Math.Ceiling(_columnsHost.ActualWidth));
                int ph = Math.Max(1, (int)Math.Ceiling(_columnsHost.ActualHeight));
                if (pw < 10 || ph < 10) return;
                var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(_columnsHost);
                rtb.Freeze();
                _dragPreviewBmp = rtb;
            }
            catch { }
        }

        private int ComputeInsertIndexForY(double draggedCenterY, int prevIdx)
        {
            var realCards = new List<FrameworkElement>();
            for (int i = 0; i < _rootStack.Children.Count; i++)
            {
                var fe = _rootStack.Children[i] as FrameworkElement;
                if (fe != null && fe != _livePreviewSlot && fe.Visibility == Visibility.Visible)
                    realCards.Add(fe);
            }
            if (realCards.Count == 0) return 0;

            var src = PresentationSource.FromVisual(this);
            double sy = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M22 : 1.0;

            for (int i = 0; i < realCards.Count; i++)
            {
                try
                {
                    Point topPt = realCards[i].PointToScreen(new Point(0, 0));
                    double cardMidY = topPt.Y * sy + realCards[i].ActualHeight * 0.5;
                    // 18px midpoint hysteresis eliminates jitter when dragging across card boundaries!
                    double bias = 0.0;
                    if (prevIdx >= 0)
                    {
                        if (prevIdx <= i) bias = 18.0;
                        else bias = -18.0;
                    }
                    if (draggedCenterY < cardMidY + bias)
                        return i;
                }
                catch { }
            }
            return realCards.Count;
        }

        private bool TryGetLivePreviewSlotScreenPos(out double sx, out double sy)
        {
            sx = Left + 18;
            sy = Top + 28;
            if (_livePreviewSlot == null || !_rootStack.Children.Contains(_livePreviewSlot)) return false;
            try
            {
                Point p = _livePreviewSlot.PointToScreen(new Point(0, 0));
                var src = PresentationSource.FromVisual(this);
                double dx = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M11 : 1.0;
                double dy = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M22 : 1.0;
                sx = p.X * dx;
                sy = p.Y * dy;
                return true;
            }
            catch { return false; }
        }

        private void ClearLiveFusionPreview()
        {
            if (_livePreviewSlot != null)
            {
                if (_rootStack.Children.Contains(_livePreviewSlot))
                    _rootStack.Children.Remove(_livePreviewSlot);
                _livePreviewSlot = null;
            }
            _livePreviewIndex = -1;
        }

        private void ShowOrMoveLiveFusionPreview(int insertIdx, BitmapSource ghostBmp, double ghostW, double ghostH)
        {
            // Clamp to real child count
            int realCount = 0;
            for (int i = 0; i < _rootStack.Children.Count; i++)
                if (_rootStack.Children[i] != _livePreviewSlot) realCount++;
            int clamped = Math.Max(0, Math.Min(realCount, insertIdx));

            if (_livePreviewSlot != null && _livePreviewIndex == clamped)
                return;

            ClearLiveFusionPreview();

            Color accentC = ThemePalette.GetAccentColor(_prefs.Theme ?? "light");
            double previewW = Math.Max(152, Math.Min(384, ghostW));
            double previewH = Math.Max(56, Math.Min(260, ghostH));

            var innerGrid = new Grid { Width = previewW, Height = previewH };
            if (ghostBmp != null)
            {
                var ghostImg = new Image
                {
                    Source = ghostBmp,
                    Width = previewW,
                    Height = previewH,
                    Stretch = Stretch.Uniform,
                    Opacity = 0.78,
                    IsHitTestVisible = false,
                    CacheMode = new BitmapCache()
                };
                RenderOptions.SetBitmapScalingMode(ghostImg, BitmapScalingMode.Linear);
                innerGrid.Children.Add(ghostImg);
            }
            // Soft luminous glass rim framing the real-time ghost preview!
            innerGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(20),
                Background = FrozenBrushCache.Get(Color.FromArgb(26, accentC.R, accentC.G, accentC.B)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(190, accentC.R, accentC.G, accentC.B)),
                BorderThickness = new Thickness(1.6),
                IsHitTestVisible = false
            });

            var slotScale = new ScaleTransform(0.92, 0.85);
            _livePreviewSlot = new Border
            {
                Height = 0,
                Margin = new Thickness(0, 0, 0, 10),
                HorizontalAlignment = HorizontalAlignment.Left,
                ClipToBounds = true,
                Opacity = 0.0,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = slotScale,
                IsHitTestVisible = false,
                Child = innerGrid
            };

            _livePreviewIndex = clamped;
            _rootStack.Children.Insert(clamped, _livePreviewSlot);

            // Buttery iOS-style live space-parting expansion animation!
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _livePreviewSlot.BeginAnimation(HeightProperty, new DoubleAnimation(0.0, previewH, TimeSpan.FromMilliseconds(185)) { EasingFunction = ease });
            _livePreviewSlot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
            slotScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            slotScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.85, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        }

        private void SetMagneticTargetVisual(bool active, int insertIdx, DesktopWidgetsWindow dragged)
        {
            if (!active)
            {
                ClearLiveFusionPreview();
                if (!_magneticGlowActive) return;
                _magneticGlowActive = false;
                var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
                _magneticHalo.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = easeOut });
                _fuseHintTop.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = easeOut });
                _fuseHintBottom.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = easeOut });
                AnimateWindowScale(1.0, 170, true);
                return;
            }

            if (dragged != null)
                ShowOrMoveLiveFusionPreview(insertIdx, dragged._dragPreviewBmp, dragged._dragPreviewW, dragged._dragPreviewH);

            bool showTopPill = (insertIdx == 0);
            Color accentC = ThemePalette.GetAccentColor(_prefs.Theme ?? "light");
            _magneticHalo.Background = FrozenBrushCache.Get(Color.FromArgb(20, accentC.R, accentC.G, accentC.B));
            _magneticHalo.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(205, accentC.R, accentC.G, accentC.B));

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            if (!_magneticGlowActive)
            {
                _magneticGlowActive = true;
                _magneticHalo.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(135)) { EasingFunction = ease });
                AnimateWindowScale(1.018, 150, false);
            }
            _fuseHintTop.BeginAnimation(OpacityProperty, new DoubleAnimation(showTopPill ? 1.0 : 0.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
            _fuseHintBottom.BeginAnimation(OpacityProperty, new DoubleAnimation(!showTopPill ? 1.0 : 0.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
        }

        private List<DesktopWidgetsWindow> GetAllActiveWidgetWindows()
        {
            var list = new List<DesktopWidgetsWindow>();
            if (Visibility == Visibility.Visible && !_closing) list.Add(this);
            foreach (var p in _peers.Values)
                if (p != null && p.Visibility == Visibility.Visible && !p._closing) list.Add(p);
            return list;
        }

        private void UpdateMagneticProximity(DesktopWidgetsWindow dragged)
        {
            if (dragged == null) return;
            // Frame-pacing throttle: avoid layout thrashing on high-polling-rate mice (1000Hz)
            long nowMs = Environment.TickCount;
            if (Math.Abs(nowMs - _lastMagTickMs) < 16 &&
                Math.Abs(dragged.Left - _lastMagX) < 3.0 &&
                Math.Abs(dragged.Top - _lastMagY) < 3.0)
                return;
            _lastMagTickMs = nowMs;
            _lastMagX = dragged.Left;
            _lastMagY = dragged.Top;

            var all = GetAllActiveWidgetWindows();
            double dL = dragged.Left + 18, dT = dragged.Top + 28;
            double dW = Math.Max(80, dragged.ActualWidth - 36), dH = Math.Max(60, dragged.ActualHeight - 52);
            double dCx = dL + dW * 0.5, dCy = dT + dH * 0.5;

            DesktopWidgetsWindow best = null;
            double bestDist = double.MaxValue;

            for (int i = 0; i < all.Count; i++)
            {
                var cand = all[i];
                if (cand == dragged) continue;
                double cL = cand.Left + 18, cT = cand.Top + 28;
                double cW = Math.Max(80, cand.ActualWidth - 36), cH = Math.Max(60, cand.ActualHeight - 52);

                double gapX = Math.Max(0.0, Math.Max(cL - (dL + dW), dL - (cL + cW)));
                double gapY = Math.Max(0.0, Math.Max(cT - (dT + dH), dT - (cT + cH)));
                double edgeDist = Math.Sqrt(gapX * gapX + gapY * gapY);
                double threshold = (dragged._magneticTarget == cand) ? 88.0 : 68.0;
                if (edgeDist <= threshold)
                {
                    double cCx = cL + cW * 0.5, cCy = cT + cH * 0.5;
                    double centerDist = Math.Sqrt((dCx - cCx) * (dCx - cCx) + (dCy - cCy) * (dCy - cCy));
                    if (centerDist < bestDist)
                    {
                        bestDist = centerDist;
                        best = cand;
                    }
                }
            }

            if (dragged._magneticTarget != null && dragged._magneticTarget != best)
                dragged._magneticTarget.SetMagneticTargetVisual(false, -1, null);

            bool wasLocked = (dragged._magneticTarget != null);
            dragged._magneticTarget = best;

            if (best != null)
            {
                int idx = best.ComputeInsertIndexForY(dCy, dragged._magneticInsertIdx);
                dragged._magneticInsertIdx = idx;
                best.SetMagneticTargetVisual(true, idx, dragged);
                if (!wasLocked)
                {
                    // Gently dim & soften dragged card so the live fused ghost preview inside the target shines clearly!
                    dragged.AnimateWindowScale(0.94, 130);
                    dragged.BeginAnimation(OpacityProperty, new DoubleAnimation(0.45, TimeSpan.FromMilliseconds(130)));
                }
            }
            else if (wasLocked)
            {
                dragged._magneticInsertIdx = -1;
                dragged.AnimateWindowScale(1.025, 130);
                dragged.BeginAnimation(OpacityProperty, new DoubleAnimation(0.95, TimeSpan.FromMilliseconds(130)));
            }
        }

        private void ClearAllMagneticHalos()
        {
            foreach (var w in GetAllActiveWidgetWindows())
                w.SetMagneticTargetVisual(false, -1, null);
        }

        private void SaveGroupPosition(double x, double y)
        {
            if (string.Equals(_groupId, "main", StringComparison.OrdinalIgnoreCase))
            {
                _prefs.WidgetX = x;
                _prefs.WidgetY = y;
            }
            else
            {
                foreach (var mid in DockPrefs.AllWidgetModuleIds)
                {
                    var st = _prefs.GetOrCreateModuleState(mid);
                    if (string.Equals(st.GroupId, _groupId, StringComparison.OrdinalIgnoreCase))
                    {
                        st.X = x;
                        st.Y = y;
                    }
                }
            }
            if (_onPositionChanged != null) _onPositionChanged();
        }

        private void CommitMagneticFusion(DesktopWidgetsWindow target, int insertIdx)
        {
            string srcGroup = _groupId;
            string dstGroup = target._groupId;
            if (string.Equals(srcGroup, dstGroup, StringComparison.OrdinalIgnoreCase))
            {
                _coordinator.ClearAllMagneticHalos();
                return;
            }

            // Glide pixel-precisely into the exact live preview slot's screen position!
            double slotX, slotY;
            bool hasSlot = target.TryGetLivePreviewSlotScreenPos(out slotX, out slotY);
            double glideDx = hasSlot ? (slotX - (Left + 18)) : ((target.Left - Left) * 0.45);
            double glideDy = hasSlot ? (slotY - (Top + 28)) : ((target.Top - Top) * 0.45);

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _winSlideTf.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(glideDx, TimeSpan.FromMilliseconds(135)) { EasingFunction = ease });
            _winSlideTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(glideDy, TimeSpan.FromMilliseconds(135)) { EasingFunction = ease });
            AnimateWindowScale(1.0, 135);
            BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(130)));

            var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(135) };
            delay.Tick += (s, e) =>
            {
                delay.Stop();
                // CRITICAL: clear ALL HoldEnd animations BEFORE setting local values so WPF NEVER locks Opacity at 0.0!
                BeginAnimation(OpacityProperty, null);
                _winScaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                _winScaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _winSlideTf.BeginAnimation(TranslateTransform.XProperty, null);
                _winSlideTf.BeginAnimation(TranslateTransform.YProperty, null);
                _winScaleTf.ScaleX = 1.0; _winScaleTf.ScaleY = 1.0;
                _winSlideTf.X = 0; _winSlideTf.Y = 0;
                Opacity = 1.0;
                _dragPreviewBmp = null;

                _coordinator.ClearAllMagneticHalos();
                SetHoverPillsSuppressed(false);
                if (_closing || target == null || target._closing) return;

                // Map visual row index (which accounts for paired 2xS rows!) -> exact module insertion index!
                var dstMods = _coordinator.GetEnabledModulesInGroup(dstGroup);
                var srcMods = _coordinator.GetEnabledModulesInGroup(srcGroup);
                int modInsertIdx = dstMods.Count;
                if (insertIdx >= 0 && insertIdx < target._rowModStartIndices.Count)
                    modInsertIdx = target._rowModStartIndices[insertIdx];
                else if (insertIdx == 0)
                    modInsertIdx = 0;

                int clampedIdx = Math.Max(0, Math.Min(dstMods.Count, modInsertIdx));
                var merged = new List<string>(dstMods.Count + srcMods.Count);
                for (int i = 0; i < clampedIdx; i++) merged.Add(dstMods[i]);
                merged.AddRange(srcMods);
                for (int i = clampedIdx; i < dstMods.Count; i++) merged.Add(dstMods[i]);

                for (int i = 0; i < merged.Count; i++)
                {
                    var st = _prefs.GetOrCreateModuleState(merged[i]);
                    st.GroupId = dstGroup;
                    st.Order = i;
                    if (!string.Equals(dstGroup, "main", StringComparison.OrdinalIgnoreCase))
                    {
                        st.X = Math.Round(target.Left);
                        st.Y = Math.Round(target.Top);
                    }
                }
                if (_onPositionChanged != null) _onPositionChanged();
                _coordinator.RebuildWidgetsAndAnimate(dstGroup, 0.0);
            };
            delay.Start();
        }

        private void DetachModule(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;
            var st = _prefs.GetOrCreateModuleState(modId);
            string newGid = "solo_" + modId;
            if (string.Equals(st.GroupId, newGid, StringComparison.OrdinalIgnoreCase)) return;

            double sw = SystemParameters.PrimaryScreenWidth;
            double popX = Left + Math.Max(280, ActualWidth) + 18;
            double slideFrom = -26.0;
            if (popX + 320 > sw)
            {
                popX = Math.Max(20, Left - 336);
                slideFrom = 26.0;
            }
            st.GroupId = newGid;
            st.Order = 0;
            st.X = Math.Round(popX);
            st.Y = Math.Round(Math.Max(36, Top + 14));
            if (_onPositionChanged != null) _onPositionChanged();
            _coordinator.RebuildWidgetsAndAnimate(newGid, slideFrom);
        }

        private void FuseModuleBackToMain(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;
            var st = _prefs.GetOrCreateModuleState(modId);
            var mainMods = _coordinator.GetEnabledModulesInGroup("main");
            st.GroupId = "main";
            st.Order = mainMods.Count;
            if (_onPositionChanged != null) _onPositionChanged();
            _coordinator.RebuildWidgetsAndAnimate("main", 0.0);
        }

        private void CycleModuleSize(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;
            double cur = _prefs.ResolveModuleScale(modId);
            double next = (cur < 0.92) ? 1.00 : ((cur < 1.12) ? 1.22 : 0.84);
            var st = _prefs.GetOrCreateModuleState(modId);
            st.Scale = next;
            if (_onPositionChanged != null) _onPositionChanged();
            _coordinator.RebuildWidgetsAndAnimate(_groupId, 0.0);
        }

        private void SetModuleSize(string modId, double scale)
        {
            if (string.IsNullOrEmpty(modId)) return;
            var st = _prefs.GetOrCreateModuleState(modId);
            st.Scale = scale;
            if (_onPositionChanged != null) _onPositionChanged();
            _coordinator.RebuildWidgetsAndAnimate(_groupId, 0.0);
        }

        private void OpenWidgetContextMenu(string modId, FrameworkElement placementTarget)
        {
            var cm = new ContextMenu { Resources = _menuRes };
            if (!string.IsNullOrEmpty(modId))
            {
                var ownMods = _coordinator.GetEnabledModulesInGroup(_groupId);
                bool canDetach = ownMods.Count > 1;
                bool isMain = string.Equals(_groupId, "main", StringComparison.OrdinalIgnoreCase);

                if (canDetach)
                {
                    var mDetach = new MenuItem { Header = L10n.T("w_menu_detach") };
                    mDetach.Click += (s2, e2) => DetachModule(modId);
                    cm.Items.Add(mDetach);
                }
                if (!isMain)
                {
                    var mFuse = new MenuItem { Header = L10n.T("w_menu_fuse_main") };
                    mFuse.Click += (s2, e2) => FuseModuleBackToMain(modId);
                    cm.Items.Add(mFuse);
                }

                cm.Items.Add(new Separator());
                double curSc = _prefs.ResolveModuleScale(modId);
                var mS = new MenuItem { Header = (curSc < 0.92 ? "✓ " : "    ") + L10n.T("w_menu_size_s") };
                mS.Click += (s2, e2) => SetModuleSize(modId, 0.84);
                var mM = new MenuItem { Header = (curSc >= 0.92 && curSc < 1.12 ? "✓ " : "    ") + L10n.T("w_menu_size_m") };
                mM.Click += (s2, e2) => SetModuleSize(modId, 1.00);
                var mL = new MenuItem { Header = (curSc >= 1.12 ? "✓ " : "    ") + L10n.T("w_menu_size_l") };
                mL.Click += (s2, e2) => SetModuleSize(modId, 1.22);
                cm.Items.Add(mS);
                cm.Items.Add(mM);
                cm.Items.Add(mL);
                cm.Items.Add(new Separator());
            }

            var mSplitAll = new MenuItem { Header = L10n.T("t2_mod_split_all") };
            mSplitAll.Click += (s2, e2) =>
            {
                double sw = SystemParameters.PrimaryScreenWidth;
                double baseX = Math.Max(36, _prefs.WidgetX);
                double baseY = Math.Max(40, _prefs.WidgetY);
                int idx = 0;
                foreach (var id in DockPrefs.AllWidgetModuleIds)
                {
                    if (!_coordinator.IsModuleEnabled(id)) continue;
                    var st = _prefs.GetOrCreateModuleState(id);
                    st.GroupId = "solo_" + id;
                    st.Order = 0;
                    st.X = Math.Min(sw - 340, baseX + (idx % 2) * 340);
                    st.Y = baseY + (idx / 2) * 195;
                    idx++;
                }
                if (_onPositionChanged != null) _onPositionChanged();
                _coordinator.RebuildWidgets();
            };
            cm.Items.Add(mSplitAll);

            var mMergeAll = new MenuItem { Header = L10n.T("t2_mod_merge_all") };
            mMergeAll.Click += (s2, e2) =>
            {
                int ord = 0;
                foreach (var id in DockPrefs.AllWidgetModuleIds)
                {
                    var st = _prefs.GetOrCreateModuleState(id);
                    st.GroupId = "main";
                    st.Order = ord++;
                }
                if (_onPositionChanged != null) _onPositionChanged();
                _coordinator.RebuildWidgetsAndAnimate("main", 0.0);
            };
            cm.Items.Add(mMergeAll);
            cm.Items.Add(new Separator());

            var mCustomize = new MenuItem { Header = L10n.T("w_menu_custom") };
            mCustomize.Click += (s2, e2) => { if (_onOpenWidgetSettings != null) _onOpenWidgetSettings(); };
            cm.Items.Add(mCustomize);

            var mResetPos = new MenuItem { Header = L10n.T("w_menu_reset") };
            mResetPos.Click += (s2, e2) =>
            {
                _prefs.WidgetX = 48;
                _prefs.WidgetY = 44;
                int ord = 0;
                foreach (var id in DockPrefs.AllWidgetModuleIds)
                {
                    var st = _prefs.GetOrCreateModuleState(id);
                    st.GroupId = "main";
                    st.Order = ord++;
                    st.X = 48;
                    st.Y = 44;
                    st.Scale = 0.0;
                }
                if (_onPositionChanged != null) _onPositionChanged();
                _coordinator.RebuildWidgetsAndAnimate("main", 0.0);
            };
            cm.Items.Add(mResetPos);

            cm.PlacementTarget = placementTarget ?? (FrameworkElement)_outerHost;
            cm.Placement = PlacementMode.MousePoint;
            cm.IsOpen = true;
        }

        private void SyncLyricTimerState()
        {
            if (_lyricSyncTimer == null) return;
            bool needTick = _lyricsCardWrapper != null && _prefs.WidgetShowMusic && _prefs.WidgetShowLyrics &&
                            _lastMedia != null && _lastMedia.HasSession && _lastMedia.IsMusicApp && _lastMedia.IsPlaying;
            if (needTick && !_lyricSyncTimer.IsEnabled) _lyricSyncTimer.Start();
            else if (!needTick && _lyricSyncTimer.IsEnabled) _lyricSyncTimer.Stop();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_WINDOWPOSCHANGING && !_isSmoothDragging)
            {
                var wp = (WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(WINDOWPOS));
                if (wp.hwndInsertAfter != HWND_BOTTOM)
                {
                    wp.flags |= SWP_NOZORDER;
                    Marshal.StructureToPtr(wp, lParam, true);
                }
            }
            return IntPtr.Zero;
        }

        public void PinToDesktopLayer()
        {
            if (_hwnd != IntPtr.Zero && !_isSmoothDragging)
                SetWindowPos(_hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        public void ClampToScreen()
        {
            double tx = _prefs.WidgetX, ty = _prefs.WidgetY;
            if (!string.Equals(_groupId, "main", StringComparison.OrdinalIgnoreCase))
            {
                var mods = _coordinator.GetEnabledModulesInGroup(_groupId);
                if (mods.Count > 0)
                {
                    var st = _prefs.GetOrCreateModuleState(mods[0]);
                    tx = st.X; ty = st.Y;
                }
            }
            double cx, cy;
            ThemePalette.ClampToVirtualScreen(tx, ty, 120, 120, 4, out cx, out cy);
            Left = cx;
            Top = cy;
            PinToDesktopLayer();
            if (_isPrimary)
            {
                foreach (var p in _peers.Values)
                    if (p != null && !p._closing) p.ClampToScreen();
            }
        }

        private void LoadTodos()
        {
            _todos = TodoStore.GetSnapshot(_todosPath, true);
        }

        private void OnTodoStoreChanged()
        {
            if (_closing) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closing) return;
                _todos = TodoStore.GetSnapshot(_todosPath, true);
                if (_todoItemsHost != null && _todoFont != null && _todoMainBr != null && _todoSubBr != null && _todoSubtleBr != null)
                    RenderTodoRows(_todoFont, _todoMainBr, _todoSubBr, _todoSubtleBr);
            }));
        }

        private static BitmapSource _genericMediaBmp;
        private static BitmapSource _genericVideoBmp;
        private static BitmapSource GetGenericMediaIcon(bool isVideo = false)
        {
            if (isVideo && _genericVideoBmp != null) return _genericVideoBmp;
            if (!isVideo && _genericMediaBmp != null) return _genericMediaBmp;
            try
            {
                const int sz = 96;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    var bg = isVideo
                        ? new LinearGradientBrush(Color.FromRgb(37, 99, 235), Color.FromRgb(14, 165, 233), new Point(0, 0), new Point(1, 1))
                        : new LinearGradientBrush(Color.FromRgb(51, 65, 85), Color.FromRgb(15, 23, 42), new Point(0, 0), new Point(1, 1));
                    dc.DrawRoundedRectangle(bg, null, new Rect(4, 4, sz - 8, sz - 8), 22, 22);
                    var ft = new FormattedText(
                        isVideo ? "\uE714" : "\uE8D6",
                        System.Globalization.CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                        40,
                        Brushes.White,
                        1.0);
                    dc.DrawText(ft, new Point((sz - ft.Width) * 0.5, (sz - ft.Height) * 0.5));
                }
                var rtb = new RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                if (isVideo) _genericVideoBmp = rtb;
                else _genericMediaBmp = rtb;
            }
            catch { }
            return isVideo ? _genericVideoBmp : _genericMediaBmp;
        }

        private BitmapSource GetPlayerAppIcon(string iconKey)
        {
            string id = (iconKey ?? "").Trim();
            if (string.IsNullOrEmpty(id)) return null;
            string cacheKey = id.ToLowerInvariant();
            BitmapSource cached;
            if (_playerIcons.TryGetValue(cacheKey, out cached)) return cached;

            // Strict lookup: supports direct resolved .exe/.lnk path OR named app lookup. NEVER falls back to QQMusic!
            string targetPath = File.Exists(id) ? id : Native.ResolveMediaAppPath(cacheKey);
            BitmapSource bmp = null;
            if (!string.IsNullOrEmpty(targetPath) && File.Exists(targetPath))
                bmp = Native.LoadIconForApp(new AppEntry { Path = targetPath }, 128);

            _playerIcons[cacheKey] = bmp;
            return bmp;
        }

        private FontFamily GetSelectedDisplayFont()
        {
            string f = _prefs.WidgetFont ?? "Century Gothic";
            return new FontFamily(f + ", " + L10n.CurrentMeta.FontFamilyName);
        }

        private FontFamily GetSelectedBodyFont()
        {
            string f = _prefs.WidgetFont ?? "Century Gothic";
            if (f == "Georgia" || f == "Sitka Display")
                return new FontFamily("Sitka Display, STSong, " + L10n.CurrentMeta.FontFamilyName);
            if (f == "Cascadia Mono")
                return new FontFamily("Cascadia Mono, " + L10n.CurrentMeta.FontFamilyName);
            return L10n.UiFont;
        }

        private void GetWidgetColors(out bool borderless, out Color cardTop, out Color cardBot, out Color cardStroke, out Color textMain, out Color textSub, out Color subtleBg)
        {
            string st = _prefs.WidgetStyle ?? "borderless_white";
            if (st == "borderless_white")
            {
                borderless = true;
                cardTop = Color.FromArgb(0, 255, 255, 255);
                cardBot = Color.FromArgb(0, 255, 255, 255);
                cardStroke = Color.FromArgb(0, 255, 255, 255);
                textMain = Color.FromArgb(250, 255, 255, 255);
                textSub = Color.FromArgb(215, 255, 255, 255);
                subtleBg = Color.FromArgb(42, 255, 255, 255);
            }
            else if (st == "borderless_dark")
            {
                borderless = true;
                cardTop = Color.FromArgb(0, 0, 0, 0);
                cardBot = Color.FromArgb(0, 0, 0, 0);
                cardStroke = Color.FromArgb(0, 0, 0, 0);
                textMain = Color.FromArgb(238, 15, 23, 42);
                textSub = Color.FromArgb(190, 30, 41, 59);
                subtleBg = Color.FromArgb(28, 15, 23, 42);
            }
            else if (st == "card_peach")
            {
                borderless = false;
                cardTop = Color.FromArgb(128, 255, 245, 240);
                cardBot = Color.FromArgb(100, 255, 232, 222);
                cardStroke = Color.FromArgb(215, 255, 255, 255);
                textMain = Color.FromRgb(30, 24, 30);
                textSub = Color.FromRgb(104, 74, 70);
                subtleBg = Color.FromArgb(24, 124, 45, 18);
            }
            else if (st == "card_dark")
            {
                borderless = false;
                cardTop = Color.FromArgb(138, 24, 28, 38);
                cardBot = Color.FromArgb(116, 16, 19, 28);
                cardStroke = Color.FromArgb(72, 255, 255, 255);
                textMain = Color.FromRgb(245, 248, 252);
                textSub = Color.FromRgb(172, 184, 202);
                subtleBg = Color.FromArgb(30, 255, 255, 255);
            }
            else // card_light (Sequoia / Sonoma frosted light glass)
            {
                borderless = false;
                cardTop = Color.FromArgb(126, 252, 253, 255);
                cardBot = Color.FromArgb(98, 240, 244, 250);
                cardStroke = Color.FromArgb(218, 255, 255, 255);
                textMain = Color.FromRgb(18, 24, 36);
                textSub = Color.FromRgb(74, 86, 104);
                subtleBg = Color.FromArgb(20, 15, 23, 42);
            }
        }

        private UIElement WrapCard(UIElement child, bool forceCard, double width, double bottomGap = 12, bool compactPad = false)
        {
            bool borderless;
            Color cTop, cBot, cStroke, tMain, tSub, subBg;
            GetWidgetColors(out borderless, out cTop, out cBot, out cStroke, out tMain, out tSub, out subBg);

            if (borderless && !forceCard)
            {
                // Alpha=1 (0.39%, 100% invisible to eye) forces Windows DWM layered hit-testing across the ENTIRE
                // borderless clock bounding box instead of only over painted digit strokes!
                return new Border
                {
                    Width = width,
                    CornerRadius = new CornerRadius(16),
                    Margin = new Thickness(0, 0, 0, bottomGap),
                    Padding = new Thickness(12, 8, 12, 8),
                    Background = FrozenBrushCache.Get(Color.FromArgb(1, 0, 0, 0)),
                    Child = child
                };
            }

            // macOS Sequoia translucent frosted glass over live DWM Gaussian Acrylic
            Color bgTop = borderless ? Color.FromArgb(124, 252, 253, 255) : cTop;
            Color bgBot = borderless ? Color.FromArgb(96, 240, 244, 250) : cBot;
            Color brd = borderless ? Color.FromArgb(215, 255, 255, 255) : cStroke;
            double rad = compactPad ? 18.0 : 20.0;
            string wst = _prefs.WidgetStyle ?? "borderless_white";
            string cardBackdropTheme = (wst == "card_dark") ? "dark" : ((wst == "card_peach") ? "peach" : "light");

            var host = new Grid
            {
                Width = width,
                Margin = new Thickness(0, 0, 0, bottomGap),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };

            // 2-step soft feathered shadow + crisp outer hairline
            host.Children.Add(new Rectangle
            {
                RadiusX = rad + 4, RadiusY = rad + 4,
                Margin = new Thickness(-3, -1, -3, -5),
                Fill = FrozenBrushCache.Get(Color.FromArgb(6, 10, 15, 28)),
                IsHitTestVisible = false
            });
            host.Children.Add(new Rectangle
            {
                RadiusX = rad + 2, RadiusY = rad + 2,
                Margin = new Thickness(-1.2, 0, -1.2, -2.5),
                Fill = FrozenBrushCache.Get(Color.FromArgb(9, 10, 15, 28)),
                IsHitTestVisible = false
            });

            // Outer crisp hairline + glass body
            host.Children.Add(new Rectangle
            {
                RadiusX = rad + 0.5, RadiusY = rad + 0.5,
                Margin = new Thickness(-0.5),
                Stroke = FrozenBrushCache.Get(cardBackdropTheme == "dark" ? Color.FromArgb(95, 0, 0, 0) : Color.FromArgb(32, 15, 23, 42)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            });
            var glassBody = new Border
            {
                Padding = compactPad ? new Thickness(12, 10, 12, 10) : new Thickness(16, 13, 16, 13),
                CornerRadius = new CornerRadius(rad),
                Background = new LinearGradientBrush(bgTop, bgBot, new Point(0, 0), new Point(0, 1)),
                BorderBrush = FrozenBrushCache.Get(brd),
                BorderThickness = new Thickness(1.0),
                Child = child
            };
            host.Children.Add(glassBody);
            DwmGlass.AttachToElement(glassBody, rad, cardBackdropTheme, false);

            return host;
        }

        private bool IsModuleEnabled(string id)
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

        private List<string> GetEnabledModulesInGroup(string gid)
        {
            var list = new List<KeyValuePair<int, string>>();
            for (int i = 0; i < DockPrefs.AllWidgetModuleIds.Length; i++)
            {
                string id = DockPrefs.AllWidgetModuleIds[i];
                if (!IsModuleEnabled(id)) continue;
                var st = _prefs.GetOrCreateModuleState(id);
                if (string.Equals(st.GroupId, gid, StringComparison.OrdinalIgnoreCase))
                    list.Add(new KeyValuePair<int, string>(st.Order * 100 + i, id));
            }
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            var res = new List<string>(list.Count);
            for (int i = 0; i < list.Count; i++) res.Add(list[i].Value);
            return res;
        }

        private UIElement WrapModularCard(string modId, UIElement cardVisual, int groupCount)
        {
            bool isDarkCard = (_prefs.WidgetStyle == "card_dark");
            Color accentC = ThemePalette.GetAccentColor(_prefs.Theme ?? "light");
            Brush pillBg = FrozenBrushCache.Get(isDarkCard ? Color.FromArgb(228, 28, 34, 48) : Color.FromArgb(242, 255, 255, 255));
            Brush pillBrd = FrozenBrushCache.Get(isDarkCard ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(44, 15, 23, 42));
            Brush pillFg = FrozenBrushCache.Get(isDarkCard ? Color.FromRgb(226, 232, 240) : Color.FromRgb(51, 65, 85));
            Brush chipHover = FrozenBrushCache.Get(isDarkCard ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(22, 15, 23, 42));

            double curSc = _prefs.ResolveModuleScale(modId);
            int curTier = (curSc < 0.92) ? 0 : ((curSc < 1.12) ? 1 : 2);

            // Subtle glowing accent edit border (revealed ONLY when user double-clicks the widget!)
            var editHalo = new Border
            {
                CornerRadius = new CornerRadius(20),
                Margin = new Thickness(-2, -2, -2, 10),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(195, accentC.R, accentC.G, accentC.B)),
                BorderThickness = new Thickness(1.6),
                Opacity = 0.0,
                IsHitTestVisible = false
            };

            // Distraction-free double-click edit pill: hidden during normal hover, springs open on double-click!
            var pillTg = new TransformGroup();
            pillTg.Children.Add(new ScaleTransform(0.72, 0.72));
            pillTg.Children.Add(new TranslateTransform(0.0, 8.0));

            var editPill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -12, 0, 0),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(6, 2.5, 6, 2.5),
                Background = pillBg,
                BorderBrush = pillBrd,
                BorderThickness = new Thickness(1.0),
                Opacity = 0.0,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = pillTg
            };
            var barRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            // Drag grip dots
            barRow.Children.Add(new TextBlock
            {
                Text = "⋮⋮",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = pillFg,
                Opacity = 0.52,
                Cursor = Cursors.SizeAll,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(1, 0, 4, 0)
            });

            // Direct S / M / L size chips (active chip highlighted in accent color!)
            var tiers = new[] { Tuple.Create("S", 0.84, 0), Tuple.Create("M", 1.00, 1), Tuple.Create("L", 1.22, 2) };
            for (int t = 0; t < tiers.Length; t++)
            {
                var info = tiers[t];
                bool isSel = (curTier == info.Item3);
                var sChip = new Border
                {
                    MinWidth = 20, Height = 19, CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(5, 0, 5, 0),
                    Margin = new Thickness(1, 0, 1, 0),
                    Background = isSel ? FrozenBrushCache.Get(accentC) : Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = info.Item1, FontSize = 9.5, FontWeight = FontWeights.Bold,
                        Foreground = isSel ? Brushes.White : pillFg,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                };
                if (!isSel)
                {
                    sChip.MouseEnter += (s, e) => sChip.Background = chipHover;
                    sChip.MouseLeave += (s, e) => sChip.Background = Brushes.Transparent;
                }
                double targetSc = info.Item2;
                bool chipArmed = false;
                sChip.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    if ((DateTime.UtcNow - _editModeOpenedUtc).TotalMilliseconds >= 180)
                        chipArmed = true;
                };
                sChip.MouseLeave += (s, e) => { chipArmed = false; };
                sChip.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (!chipArmed || (DateTime.UtcNow - _editModeOpenedUtc).TotalMilliseconds < 180) return;
                    chipArmed = false;
                    DismissActiveEditMode();
                    SetModuleSize(modId, targetSc);
                };
                barRow.Children.Add(sChip);
            }

            // Detach or Fuse Back chip
            bool showDetach = (groupCount > 1);
            bool showFuse = !string.Equals(_groupId, "main", StringComparison.OrdinalIgnoreCase);
            if (showDetach || showFuse)
            {
                barRow.Children.Add(new Border { Width = 1, Height = 11, Margin = new Thickness(4, 0, 4, 0), Background = pillBrd });
                var actBtn = new Border
                {
                    Width = 22, Height = 19, CornerRadius = new CornerRadius(6),
                    Background = Brushes.Transparent, Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = showDetach ? "\uE8A7" : "\uE80A",
                        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                        FontSize = 10.5, Foreground = pillFg,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                };
                bool actArmed = false;
                actBtn.MouseEnter += (s, e) => actBtn.Background = chipHover;
                actBtn.MouseLeave += (s, e) => { actArmed = false; actBtn.Background = Brushes.Transparent; };
                actBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    if ((DateTime.UtcNow - _editModeOpenedUtc).TotalMilliseconds >= 180)
                        actArmed = true;
                };
                actBtn.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (!actArmed || (DateTime.UtcNow - _editModeOpenedUtc).TotalMilliseconds < 180) return;
                    actArmed = false;
                    DismissActiveEditMode();
                    if (showDetach) DetachModule(modId);
                    else FuseModuleBackToMain(modId);
                };
                barRow.Children.Add(actBtn);
            }

            // Done / dismiss checkmark chip
            barRow.Children.Add(new Border { Width = 1, Height = 11, Margin = new Thickness(4, 0, 3, 0), Background = pillBrd });
            var doneBtn = new Border
            {
                Width = 20, Height = 19, CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = "✓", FontSize = 10.5, FontWeight = FontWeights.Bold,
                    Foreground = FrozenBrushCache.Get(accentC),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            bool doneArmed = false;
            doneBtn.MouseEnter += (s, e) => doneBtn.Background = chipHover;
            doneBtn.MouseLeave += (s, e) => { doneArmed = false; doneBtn.Background = Brushes.Transparent; };
            doneBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                if ((DateTime.UtcNow - _editModeOpenedUtc).TotalMilliseconds >= 180)
                    doneArmed = true;
            };
            doneBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (!doneArmed || (DateTime.UtcNow - _editModeOpenedUtc).TotalMilliseconds < 180) return;
                doneArmed = false;
                DismissActiveEditMode();
            };
            barRow.Children.Add(doneBtn);

            editPill.Child = barRow;
            _cardHoverPills.Add(editPill);

            var wrap = new Grid { Background = Brushes.Transparent };
            wrap.Children.Add(cardVisual);
            wrap.Children.Add(editHalo);
            wrap.Children.Add(editPill);

            // Double-click anywhere on the widget (except text inputs) to spring open / close edit controls!
            wrap.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2 && !(e.OriginalSource is TextBox))
                {
                    e.Handled = true;
                    _smoothDragDown = false;
                    _isSmoothDragging = false;
                    if (_outerHost.IsMouseCaptured) _outerHost.ReleaseMouseCapture();
                    ToggleCardEditMode(modId, editPill, editHalo);
                }
                else if (_activeEditPill != null && _activeEditPill != editPill && e.ClickCount == 1)
                {
                    DismissActiveEditMode();
                }
            };
            wrap.MouseRightButtonUp += (s, e) => { e.Handled = true; OpenWidgetContextMenu(modId, wrap); };
            return wrap;
        }

        public void RebuildWidgets()
        {
            RebuildWidgetsAndAnimate(null, 0.0);
        }

        private void RebuildWidgetsAndAnimate(string animateGroupId, double slideFromX)
        {
            if (!_isPrimary)
            {
                _coordinator.RebuildWidgetsAndAnimate(animateGroupId, slideFromX);
                return;
            }

            // Collect all distinct active groups across enabled modules
            var groupMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var mid in DockPrefs.AllWidgetModuleIds)
            {
                if (!IsModuleEnabled(mid)) continue;
                var st = _prefs.GetOrCreateModuleState(mid);
                string gid = string.IsNullOrWhiteSpace(st.GroupId) ? "main" : st.GroupId;
                if (!groupMap.ContainsKey(gid)) groupMap[gid] = new List<string>();
                groupMap[gid].Add(mid);
            }

            // 1. Rebuild primary ("main") group
            bool mainWasHidden = (Visibility != Visibility.Visible || _rootStack.Children.Count == 0);
            var mainMods = GetEnabledModulesInGroup("main");
            RebuildOwnGroup(mainMods);
            if (mainMods.Count > 0 && (mainWasHidden || (!string.IsNullOrEmpty(animateGroupId) && string.Equals(animateGroupId, "main", StringComparison.OrdinalIgnoreCase))))
                PlayPopInSpring(mainWasHidden ? 0.0 : slideFromX);

            // 2. Remove stale peer windows whose groups no longer exist
            var staleKeys = _peers.Keys.Where(k => !groupMap.ContainsKey(k)).ToList();
            foreach (var k in staleKeys)
            {
                var p = _peers[k];
                _peers.Remove(k);
                try { if (p != null && !p._closing) p.Close(); } catch { }
            }

            // 3. Create or update every detached / clustered peer window
            foreach (var kv in groupMap)
            {
                if (string.Equals(kv.Key, "main", StringComparison.OrdinalIgnoreCase)) continue;
                var mods = GetEnabledModulesInGroup(kv.Key);
                if (mods.Count == 0) continue;

                DesktopWidgetsWindow peer;
                bool newlyCreated = false;
                if (!_peers.TryGetValue(kv.Key, out peer) || peer == null || peer._closing)
                {
                    peer = new DesktopWidgetsWindow(_prefs, _todosPath, _onPositionChanged, _onOpenWidgetSettings, kv.Key, this);
                    _peers[kv.Key] = peer;
                    newlyCreated = true;
                }
                bool peerWasHidden = newlyCreated || (peer.Visibility != Visibility.Visible);
                peer.RebuildOwnGroup(mods);
                if (newlyCreated) peer.Show();
                if (peerWasHidden || (!string.IsNullOrEmpty(animateGroupId) && string.Equals(animateGroupId, kv.Key, StringComparison.OrdinalIgnoreCase)))
                    peer.PlayPopInSpring(newlyCreated ? slideFromX : 0.0);
            }
        }

        private void RebuildOwnGroup(List<string> moduleIds)
        {
            _menuRes = FluentFlyoutTheme.BuildContextMenuResources(_prefs.Theme ?? "light");

            // Refresh localized magnetic fusion hint text & accent color on every language/theme switch!
            Color curAccent = ThemePalette.GetAccentColor(_prefs.Theme ?? "light");
            string fuseLabel = L10n.T("w_fuse_hint");
            if (_fuseHintTop != null)
            {
                _fuseHintTop.Background = FrozenBrushCache.Get(Color.FromArgb(242, curAccent.R, curAccent.G, curAccent.B));
                var tbTop = _fuseHintTop.Child as TextBlock;
                if (tbTop != null) tbTop.Text = fuseLabel;
            }
            if (_fuseHintBottom != null)
            {
                _fuseHintBottom.Background = FrozenBrushCache.Get(Color.FromArgb(242, curAccent.R, curAccent.G, curAccent.B));
                var tbBot = _fuseHintBottom.Child as TextBlock;
                if (tbBot != null) tbBot.Text = fuseLabel;
            }

            // CRITICAL: always reset any lingering HoldEnd opacity/transform animations so no group window can ever stay stuck invisible!
            BeginAnimation(OpacityProperty, null);
            Opacity = 1.0;
            _winScaleTf.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _winScaleTf.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _winSlideTf.BeginAnimation(TranslateTransform.XProperty, null);
            _winSlideTf.BeginAnimation(TranslateTransform.YProperty, null);
            _winScaleTf.ScaleX = 1.0; _winScaleTf.ScaleY = 1.0;
            _winSlideTf.X = 0.0; _winSlideTf.Y = 0.0;

            double targetX = _prefs.WidgetX, targetY = _prefs.WidgetY;
            if (!string.Equals(_groupId, "main", StringComparison.OrdinalIgnoreCase) && moduleIds.Count > 0)
            {
                var st0 = _prefs.GetOrCreateModuleState(moduleIds[0]);
                targetX = st0.X;
                targetY = st0.Y;
            }
            if (double.IsNaN(targetX) || double.IsInfinity(targetX) || targetX < -40) targetX = 48;
            if (double.IsNaN(targetY) || double.IsInfinity(targetY) || targetY < -40) targetY = 44;
            double cx, cy;
            ThemePalette.ClampToVirtualScreen(targetX, targetY, 180, 120, 4, out cx, out cy);
            Left = cx;
            Top = cy;

            _livePreviewSlot = null;
            _livePreviewIndex = -1;
            _activeEditModId = null;
            _activeEditPill = null;
            _activeEditHalo = null;
            _cardHoverPills.Clear();
            _rowModStartIndices.Clear();
            _rootStack.Children.Clear();
            _overflowStack.Children.Clear();
            _overflowStack.Visibility = Visibility.Collapsed;
            _weatherCityText = null; _weatherTempText = null; _weatherCondText = null; _weatherGlyphText = null;
            _weatherHlText = null; _weatherFeelsText = null; _weatherHumText = null; _weatherWindText = null;
            _greetText = null; _timeText = null; _secText = null; _flipHour = null; _flipMin = null; _dateText = null;
            _lunarDateText = null; _festivalBadgeWrap = null; _festivalBadgeText = null;
            _clockDayBarPct = null; _clockDayBarScale = null;
            _analogHourRot = null; _analogMinRot = null; _analogSecRot = null;
            _pomoTimeText = null; _pomoPlayBtnText = null; _pomoProgressFill = null;
            _todoItemsHost = null; _todoBadgeText = null; _todoProgressText = null; _todoProgressScale = null;
            _musicCardWrapper = null; _musicTitleText = null; _musicSubText = null; _musicInlineLyricText = null; _musicPlayGlyph = null;
            _musicCoverImg = null; _musicBadgeImg = null; _musicBadgeWrap = null; _musicStatusDot = null; _musicSwitchBtn = null;
            _musicSeekContainer = null; _musicSeekHost = null; _musicProgressTrack = null; _musicProgressFill = null;
            _musicProgressTrackScaleY = null; _musicProgressFillScaleX = null; _musicProgressThumb = null; _musicProgressThumbTf = null;
            _musicCurTimeText = null; _musicTotTimeText = null; _seekDragging = false;
            _volIconGlyph = null; _volIconDefaultBrush = null; _volPctText = null; _volTrack = null; _volFill = null;
            _volFillScaleX = null; _volThumb = null; _volThumbTf = null;
            _lyricsCardWrapper = null; _lyricPrevText = null; _lyricPrevTf = null;
            _lyricCurWrap = null; _lyricCurTf = null; _lyricCurScale = null;
            _lyricCurText = null; _lyricTransText = null; _lyricTransTf = null;
            _lyricRomaText = null; _lyricNextText = null; _lyricNextTf = null;
            _lyricToastText = null; _lyricToolbar = null;
            _lyricTransChip = null; _lyricRomaChip = null;
            _lastShownLyricIdx = -2;
            _dayPctText = null; _monthPctText = null; _yearPctText = null; _countdownText = null; _countdownDetailText = null;
            _countdownHeroNum = null; _countdownHeroUnit = null;
            _dayFill = null; _monthFill = null; _yearFill = null;
            _cpuText = null; _memText = null; _diskText = null;
            _cpuBarScale = null; _memBarScale = null; _diskBarScale = null;

            bool borderless;
            Color cTop, cBot, cStroke, tMain, tSub, subBg;
            GetWidgetColors(out borderless, out cTop, out cBot, out cStroke, out tMain, out tSub, out subBg);
            var mainBr = FrozenBrushCache.Get(tMain);
            var subBr = FrozenBrushCache.Get(tSub);
            var subtleBr = FrozenBrushCache.Get(subBg);

            var cardMainBr = borderless ? FrozenBrushCache.Get(Color.FromRgb(15, 23, 42)) : mainBr;
            var cardSubBr = borderless ? FrozenBrushCache.Get(Color.FromRgb(71, 85, 105)) : subBr;
            var cardSubtleBr = borderless ? FrozenBrushCache.Get(Color.FromArgb(18, 15, 23, 42)) : subtleBr;

            var dispFont = GetSelectedDisplayFont();
            var bodyFont = GetSelectedBodyFont();

            // Compute flush grid width: if any module in this group is L (384px), 2xS pairs align to 384px (186+12+186);
            // otherwise 2xS pairs align pixel-exact to M (316px = 152+12+152)!
            bool groupHasLarge = false;
            for (int k = 0; k < moduleIds.Count; k++)
            {
                if (_prefs.ResolveModuleScale(moduleIds[k]) >= 1.12) { groupHasLarge = true; break; }
            }
            double groupRowW = groupHasLarge ? 384.0 : 316.0;
            double smallCardW = Math.Round((groupRowW - 12.0) * 0.5);

            int added = 0;
            bool hasMusicOrLyrics = false;

            Func<string, int, double, double, UIElement> buildSingleModule = (mid, tier, cardW, bottomGap) =>
            {
                double modSc = _prefs.ResolveModuleScale(mid);
                _innerBarW = Math.Max(104, cardW - (tier == 0 ? 24 : 34));
                UIElement modEl = null;
                if (mid == "clock")
                {
                    string mode = _prefs.WidgetClockStyle ?? "digital";
                    if (mode == "flip") modEl = BuildFlipClockModule(dispFont, bodyFont, cardMainBr, cardSubBr, cardSubtleBr, modSc, cardW, tier, bottomGap);
                    else if (mode == "analog") modEl = BuildAnalogClockModule(dispFont, bodyFont, cardMainBr, cardSubBr, cardSubtleBr, modSc, cardW, tier, bottomGap);
                    else modEl = BuildDigitalClockModule(dispFont, bodyFont, mainBr, subBr, cardSubtleBr, modSc, cardW, tier, bottomGap);
                }
                else if (mid == "weather")
                {
                    modEl = BuildWeatherModule(dispFont, bodyFont, cardMainBr, cardSubBr, cardSubtleBr, cardW, tier, bottomGap);
                }
                else if (mid == "pomodoro")
                {
                    modEl = BuildPomodoroModule(dispFont, bodyFont, cardMainBr, cardSubBr, cardSubtleBr, cardW, tier, bottomGap);
                }
                else if (mid == "todo")
                {
                    modEl = BuildTodoModule(bodyFont, cardMainBr, cardSubBr, cardSubtleBr, cardW, tier, bottomGap);
                }
                else if (mid == "music")
                {
                    hasMusicOrLyrics = true;
                    _musicCardWrapper = WrapModularCard(mid, BuildMusicModule(bodyFont, cardMainBr, cardSubBr, cardSubtleBr, cardW, tier, bottomGap), moduleIds.Count);
                    return _musicCardWrapper;
                }
                else if (mid == "lyrics")
                {
                    hasMusicOrLyrics = true;
                    _lyricsCardWrapper = WrapModularCard(mid, BuildLyricsModule(mainBr, subBr, cardMainBr, cardSubBr, cardSubtleBr, cardW, tier, bottomGap), moduleIds.Count);
                    return _lyricsCardWrapper;
                }
                else if (mid == "countdown")
                {
                    modEl = BuildCountdownModule(dispFont, bodyFont, cardMainBr, cardSubBr, cardSubtleBr, cardW, tier, bottomGap);
                }
                else if (mid == "stats")
                {
                    modEl = BuildStatsModule(dispFont, bodyFont, cardMainBr, cardSubBr, cardSubtleBr, cardW, tier, bottomGap);
                }
                return modEl != null ? WrapModularCard(mid, modEl, moduleIds.Count) : null;
            };

            for (int i = 0; i < moduleIds.Count; i++)
            {
                string mid = moduleIds[i];
                double modSc = _prefs.ResolveModuleScale(mid);
                int tier = (modSc < 0.92) ? 0 : ((modSc < 1.12) ? 1 : 2);

                // iOS-style 2xS side-by-side row packing: two consecutive S widgets snap into one flush row matching M (316px) or L (384px)!
                if (tier == 0 && i + 1 < moduleIds.Count)
                {
                    string nextMid = moduleIds[i + 1];
                    int nextTier = (_prefs.ResolveModuleScale(nextMid) < 0.92) ? 0 : 1;
                    if (nextTier == 0)
                    {
                        var leftEl = buildSingleModule(mid, 0, smallCardW, 0);
                        var rightEl = buildSingleModule(nextMid, 0, smallCardW, 0);
                        if (leftEl != null && rightEl != null)
                        {
                            var pairRow = new Grid
                            {
                                Width = groupRowW,
                                Margin = new Thickness(0, 0, 0, 12),
                                HorizontalAlignment = HorizontalAlignment.Left
                            };
                            pairRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(smallCardW) });
                            pairRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                            pairRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(smallCardW) });

                            var lFe = leftEl as FrameworkElement;
                            if (lFe != null) lFe.VerticalAlignment = VerticalAlignment.Stretch;
                            var rFe = rightEl as FrameworkElement;
                            if (rFe != null) rFe.VerticalAlignment = VerticalAlignment.Stretch;

                            Grid.SetColumn(leftEl, 0);
                            Grid.SetColumn(rightEl, 2);
                            pairRow.Children.Add(leftEl);
                            pairRow.Children.Add(rightEl);

                            _rowModStartIndices.Add(i);
                            _rootStack.Children.Add(pairRow);
                            added += 2;
                            i++; // consumed pair
                            continue;
                        }
                    }
                }

                double cardW = (tier == 0) ? smallCardW : ((tier == 1) ? 316.0 : 384.0);
                var single = buildSingleModule(mid, tier, cardW, 12);
                if (single != null)
                {
                    var sFe = single as FrameworkElement;
                    if (sFe != null) sFe.HorizontalAlignment = HorizontalAlignment.Left;
                    _rowModStartIndices.Add(i);
                    _rootStack.Children.Add(single);
                    added++;
                }
            }

            Visibility = added > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (added > 0)
            {
                SetHoverPillsSuppressed(false);
                if (hasMusicOrLyrics)
                {
                    ApplyMediaSnapshotToUI(_lastMedia);
                    UpdateLiveLyricFrame();
                    PollMediaAsync();
                }
                if (_weatherTempText != null)
                    RefreshWeatherAsync(false);
                UpdateLiveTick();
                UpdateLayout();

                // Anti-clipping desktop layout protection: if stacked height exceeds WorkArea above Dock,
                // cleanly flow overflow bottom modules into a tidy 2nd side-by-side column so NOTHING is ever cut off!
                double waH = SystemParameters.WorkArea.Height > 300 ? SystemParameters.WorkArea.Height : SystemParameters.PrimaryScreenHeight;
                double maxStackH = Math.Max(420.0, waH - 122.0);
                if (_rootStack.Children.Count >= 2 && _rootStack.ActualHeight > maxStackH)
                {
                    double accH = 0.0;
                    int splitIdx = -1;
                    for (int k = 0; k < _rootStack.Children.Count; k++)
                    {
                        var fe = _rootStack.Children[k] as FrameworkElement;
                        double ch = (fe != null && fe.ActualHeight > 10) ? (fe.ActualHeight + 12) : 130.0;
                        if (k > 0 && accH + ch > maxStackH)
                        {
                            splitIdx = k;
                            break;
                        }
                        accH += ch;
                    }
                    if (splitIdx > 0)
                    {
                        var moveList = new List<UIElement>();
                        for (int k = splitIdx; k < _rootStack.Children.Count; k++)
                            moveList.Add(_rootStack.Children[k]);
                        for (int k = 0; k < moveList.Count; k++)
                        {
                            _rootStack.Children.Remove(moveList[k]);
                            _overflowStack.Children.Add(moveList[k]);
                        }
                        _overflowStack.Visibility = Visibility.Visible;
                        UpdateLayout();
                    }
                }

                double rw = ActualWidth > 40 ? ActualWidth : 220;
                double rh = ActualHeight > 40 ? ActualHeight : 140;
                double sw = SystemParameters.PrimaryScreenWidth;
                double maxSafeBottom = Math.Max(320.0, waH - 74.0);
                double fx, fy;
                ThemePalette.ClampWithinBounds(Left, Top, rw, rh, 0, 0, sw, maxSafeBottom, 8, out fx, out fy);
                Left = fx;
                Top = fy;
                PinToDesktopLayer();
            }
            else
            {
                UpdateLiveTick();
            }
        }

        private StackPanel BuildClockLargeDayBar(FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr)
        {
            var barWrap = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            _clockDayBarPct = ThemePalette.Tabular(new TextBlock { FontFamily = bodyFont, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = mainBr, HorizontalAlignment = HorizontalAlignment.Right });
            DockPanel.SetDock(_clockDayBarPct, Dock.Right);
            hdr.Children.Add(_clockDayBarPct);
            hdr.Children.Add(new TextBlock { Text = L10n.T("w_day_passed"), FontFamily = bodyFont, FontSize = 10, Foreground = subBr });

            _clockDayBarScale = new ScaleTransform(0.0, 1.0);
            var track = new Grid { Height = 4 };
            track.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = subtleBr });
            track.Children.Add(new Border
            {
                Height = 4, CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = new LinearGradientBrush(Color.FromRgb(249, 115, 22), Color.FromRgb(14, 165, 233), new Point(0, 0), new Point(1, 0)),
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = _clockDayBarScale
            });
            barWrap.Children.Add(hdr);
            barWrap.Children.Add(track);
            return barWrap;
        }

        private UIElement BuildDigitalClockModule(FontFamily dispFont, FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr, double sc, double cardW, int tier, double bottomGap)
        {
            double baseTs = _prefs.WidgetClockTimeSize > 10 ? _prefs.WidgetClockTimeSize : 64.0;
            double tSize = (tier == 0) ? Math.Min(36.0, Math.Max(28.0, Math.Round(cardW * 0.24))) : ((tier == 2) ? Math.Min(92, Math.Round(baseTs * 1.16)) : Math.Max(36, Math.Min(96, baseTs * sc)));
            double subSize = (tier == 0) ? 10.5 : Math.Max(9.5, Math.Min(22, (_prefs.WidgetClockSubSize > 5 ? _prefs.WidgetClockSubSize : 13.5) * sc));

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            // S-size: pure Zen time + date (no greeting clutter); M/L: full greeting/quote
            if (tier >= 1 && _prefs.WidgetShowGreeting)
            {
                _greetText = new TextBlock { FontFamily = bodyFont, FontSize = subSize, Foreground = subBr, Margin = new Thickness(2, 0, 0, 3), Cursor = Cursors.Hand };
                _greetText.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                _greetText.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    var qs = L10n.GetDailyQuotes();
                    _quoteIdx = (_quoteIdx + 2) % (qs.Length + 1) - 1;
                    UpdateLiveTick();
                };
                sp.Children.Add(_greetText);
            }

            var timeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            _timeText = new TextBlock
            {
                FontFamily = dispFont,
                FontSize = tSize,
                FontWeight = FontWeights.Light,
                Foreground = mainBr,
                LineHeight = Math.Round(tSize * 1.06),
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };
            timeRow.Children.Add(_timeText);

            // L-size automatically unlocks crisp live seconds badge even when user left global seconds off!
            if ((tier == 2 || _prefs.WidgetShowSeconds) && tier > 0)
            {
                _secText = new TextBlock
                {
                    FontFamily = dispFont,
                    FontSize = Math.Max(13, Math.Round(tSize * 0.30)),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = FrozenBrushCache.Get(Color.FromRgb(249, 115, 22)),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(8, 0, 0, Math.Round(tSize * 0.14))
                };
                timeRow.Children.Add(_secText);
            }
            sp.Children.Add(timeRow);

            if (_prefs.WidgetShowDate)
            {
                double maxDateW = (tier == 0) ? Math.Max(110, cardW - 22) : (Math.Max(cardW, Math.Round(tSize * 3.8)) - 20);
                sp.Children.Add(BuildRichDateBlock(bodyFont, subBr, tier == 0 ? 10.5 : (subSize + 0.5), new Thickness(2, 4, 0, 0), maxDateW, tier > 0));
            }
            if (tier == 2)
                sp.Children.Add(BuildClockLargeDayBar(bodyFont, mainBr, subBr, subtleBr));

            // S-size strictly respects exact flush column width (152px or 186px); M/L keep flexible wide digital clock
            double finalW = (tier == 0) ? cardW : Math.Max(cardW, Math.Round(tSize * 3.9));
            return WrapCard(sp, false, finalW, bottomGap, tier == 0);
        }

        private StackPanel BuildRichDateBlock(FontFamily bodyFont, Brush subBr, double fontSize, Thickness topMargin, double maxTextWidth, bool includeLunarSub = true)
        {
            double maxW = Math.Max(120, maxTextWidth);
            var wrap = new StackPanel { Margin = topMargin, MaxWidth = maxW };
            var mainRow = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, MaxWidth = maxW };
            _dateText = new TextBlock
            {
                FontFamily = bodyFont,
                FontSize = fontSize,
                Foreground = subBr,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            };
            mainRow.Children.Add(_dateText);

            _festivalBadgeText = new TextBlock
            {
                FontFamily = bodyFont,
                FontSize = Math.Max(9.0, fontSize - 2.6),
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(234, 88, 12))
            };
            _festivalBadgeWrap = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(5.5, 1.2, 5.5, 1.2),
                Margin = new Thickness(0, 1, 0, 1),
                Background = FrozenBrushCache.Get(Color.FromArgb(30, 249, 115, 22)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(60, 249, 115, 22)),
                BorderThickness = new Thickness(0.8),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = _festivalBadgeText
            };
            mainRow.Children.Add(_festivalBadgeWrap);
            wrap.Children.Add(mainRow);

            if (includeLunarSub)
            {
                _lunarDateText = new TextBlock
                {
                    FontFamily = bodyFont,
                    FontSize = Math.Max(9.5, fontSize - 2.2),
                    Foreground = subBr,
                    Opacity = 0.78,
                    Margin = new Thickness(0, 2.5, 0, 0),
                    MaxWidth = maxW,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Visibility = Visibility.Collapsed
                };
                wrap.Children.Add(_lunarDateText);
            }
            return wrap;
        }

        private UIElement BuildFlipClockModule(FontFamily dispFont, FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr, double sc, double cardW, int tier, double bottomGap)
        {
            double ratio = (_prefs.WidgetClockTimeSize > 10 ? _prefs.WidgetClockTimeSize : 64.0) / 64.0;
            double fsc = (tier == 0) ? Math.Min(0.68, (cardW - 38.0) / 172.0) : ((tier == 2) ? 1.18 : sc * Math.Max(0.75, Math.Min(1.25, ratio)));
            double subSize = (tier == 0) ? 10.5 : Math.Max(9.5, Math.Min(20, (_prefs.WidgetClockSubSize > 5 ? _prefs.WidgetClockSubSize : 13.5) * sc));

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            if (tier >= 1 && _prefs.WidgetShowGreeting)
            {
                _greetText = new TextBlock { FontFamily = bodyFont, FontSize = subSize, Foreground = subBr, Margin = new Thickness(2, 0, 0, 8), Cursor = Cursors.Hand };
                _greetText.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                _greetText.MouseLeftButtonUp += (s, e) => { e.Handled = true; var qs = L10n.GetDailyQuotes(); _quoteIdx = (_quoteIdx + 2) % (qs.Length + 1) - 1; UpdateLiveTick(); };
                sp.Children.Add(_greetText);
            }

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = tier == 0 ? HorizontalAlignment.Center : HorizontalAlignment.Left };
            _flipHour = new TextBlock { FontFamily = dispFont, FontSize = 42 * fsc, FontWeight = FontWeights.SemiBold, Foreground = mainBr, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _flipMin = new TextBlock { FontFamily = dispFont, FontSize = 42 * fsc, FontWeight = FontWeights.SemiBold, Foreground = mainBr, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            row.Children.Add(BuildFlipTile(_flipHour, subtleBr, fsc));
            row.Children.Add(new TextBlock { Text = ":", FontFamily = dispFont, FontSize = 32 * fsc, Foreground = subBr, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(tier == 0 ? 4 : 7, 0, tier == 0 ? 4 : 7, 3) });
            row.Children.Add(BuildFlipTile(_flipMin, subtleBr, fsc));

            if ((tier == 2 || _prefs.WidgetShowSeconds) && tier > 0)
            {
                _secText = new TextBlock { FontFamily = dispFont, FontSize = 16 * fsc, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(249, 115, 22)), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 6) };
                row.Children.Add(_secText);
            }
            sp.Children.Add(row);

            if (_prefs.WidgetShowDate)
            {
                var db = BuildRichDateBlock(bodyFont, subBr, subSize, new Thickness(tier == 0 ? 0 : 2, tier == 0 ? 6 : 8, 0, 0), cardW - (tier == 0 ? 24 : 32), tier > 0);
                if (tier == 0) db.HorizontalAlignment = HorizontalAlignment.Center;
                sp.Children.Add(db);
            }
            if (tier == 2)
                sp.Children.Add(BuildClockLargeDayBar(bodyFont, mainBr, subBr, subtleBr));
            return WrapCard(sp, true, cardW, bottomGap, tier == 0);
        }

        private Grid BuildFlipTile(TextBlock num, Brush bg, double sc)
        {
            var g = new Grid { Width = 78 * sc, Height = 74 * sc };
            g.Children.Add(new Border { CornerRadius = new CornerRadius(14), Background = bg });
            g.Children.Add(num);
            g.Children.Add(new Border { Height = 1.2, VerticalAlignment = VerticalAlignment.Center, Background = FrozenBrushCache.Get(Color.FromArgb(42, 15, 23, 42)), IsHitTestVisible = false });
            return g;
        }

        private UIElement BuildAnalogClockModule(FontFamily dispFont, FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr, double sc, double cardW, int tier, double bottomGap)
        {
            var outer = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            double d = (tier == 0) ? 64.0 : ((tier == 2) ? 108.0 : 96.0);
            var dial = new Grid
            {
                Width = d, Height = d,
                HorizontalAlignment = tier == 0 ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                Margin = tier == 0 ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 14, 0)
            };
            dial.Children.Add(new Ellipse { Fill = subtleBr, Stroke = FrozenBrushCache.Get(Color.FromArgb(55, 255, 255, 255)), StrokeThickness = 1.2 });

            for (int i = 0; i < 12; i++)
            {
                bool major = (i % 3 == 0);
                var tick = new Border
                {
                    Width = major ? 2.0 : 1.1,
                    Height = major ? (tier == 0 ? 5.5 : 7.0) : (tier == 0 ? 3.2 : 4.0),
                    CornerRadius = new CornerRadius(1),
                    Background = major ? mainBr : subBr,
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, tier == 0 ? 4 : 5, 0, 0),
                    RenderTransformOrigin = new Point(0.5, (d * 0.5 - (tier == 0 ? 4 : 5)) / (major ? (tier == 0 ? 5.5 : 7.0) : (tier == 0 ? 3.2 : 4.0))),
                    RenderTransform = new RotateTransform(i * 30)
                };
                dial.Children.Add(tick);
            }

            _analogHourRot = new RotateTransform(0);
            _analogMinRot = new RotateTransform(0);
            _analogSecRot = new RotateTransform(0);

            dial.Children.Add(BuildHand(tier == 0 ? 2.4 : 3.2, d * 0.27, mainBr, _analogHourRot, d));
            dial.Children.Add(BuildHand(tier == 0 ? 1.8 : 2.2, d * 0.37, mainBr, _analogMinRot, d));
            dial.Children.Add(BuildHand(1.2, d * 0.41, FrozenBrushCache.Get(Color.FromRgb(249, 115, 22)), _analogSecRot, d));
            dial.Children.Add(new Ellipse { Width = tier == 0 ? 5.5 : 7.0, Height = tier == 0 ? 5.5 : 7.0, Fill = FrozenBrushCache.Get(Color.FromRgb(249, 115, 22)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });

            if (tier == 0)
            {
                outer.Children.Add(dial);
                _timeText = ThemePalette.Tabular(new TextBlock { FontFamily = dispFont, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = mainBr, HorizontalAlignment = HorizontalAlignment.Center });
                outer.Children.Add(_timeText);
                if (_prefs.WidgetShowDate)
                {
                    var db = BuildRichDateBlock(bodyFont, subBr, 10.0, new Thickness(0, 2, 0, 0), cardW - 24, false);
                    db.HorizontalAlignment = HorizontalAlignment.Center;
                    outer.Children.Add(db);
                }
                return WrapCard(outer, true, cardW, bottomGap, true);
            }

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            double subSizeA = Math.Max(10.0, Math.Min(18, (_prefs.WidgetClockSubSize > 5 ? _prefs.WidgetClockSubSize : 13.5) * sc));
            if (_prefs.WidgetShowGreeting)
            {
                _greetText = new TextBlock { FontFamily = bodyFont, FontSize = subSizeA, Foreground = subBr, Margin = new Thickness(0, 0, 0, 4), Cursor = Cursors.Hand };
                _greetText.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                _greetText.MouseLeftButtonUp += (s, e) => { e.Handled = true; var qs = L10n.GetDailyQuotes(); _quoteIdx = (_quoteIdx + 2) % (qs.Length + 1) - 1; UpdateLiveTick(); };
                right.Children.Add(_greetText);
            }
            var tRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            _timeText = ThemePalette.Tabular(new TextBlock { FontFamily = dispFont, FontSize = (tier == 2) ? 32 : 26, FontWeight = FontWeights.SemiBold, Foreground = mainBr });
            tRow.Children.Add(_timeText);
            if (tier == 2 || _prefs.WidgetShowSeconds)
            {
                _secText = ThemePalette.Tabular(new TextBlock { FontFamily = dispFont, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(249, 115, 22)), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 4) });
                tRow.Children.Add(_secText);
            }
            right.Children.Add(tRow);
            if (_prefs.WidgetShowDate)
            {
                right.Children.Add(BuildRichDateBlock(bodyFont, subBr, Math.Max(10.2, subSizeA - 1.2), new Thickness(0, 4, 0, 0), Math.Max(118, cardW - d - 44), true));
            }

            row.Children.Add(dial);
            row.Children.Add(right);
            outer.Children.Add(row);
            if (tier == 2)
                outer.Children.Add(BuildClockLargeDayBar(bodyFont, mainBr, subBr, subtleBr));
            return WrapCard(outer, true, cardW, bottomGap, false);
        }

        private UIElement BuildHand(double w, double len, Brush br, RotateTransform rot, double dialSize)
        {
            return new Border
            {
                Width = w, Height = len, CornerRadius = new CornerRadius(w * 0.5), Background = br,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, dialSize * 0.5 - len, 0, 0),
                RenderTransformOrigin = new Point(0.5, 1.0), RenderTransform = rot
            };
        }

        private StackPanel BuildCardLabel(Color dotColor, string title, FontFamily bodyFont, Brush subBr)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new Ellipse { Width = 6.5, Height = 6.5, Fill = FrozenBrushCache.Get(dotColor), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            row.Children.Add(new TextBlock { Text = title, FontFamily = bodyFont, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = subBr, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        private UIElement BuildPomodoroModule(FontFamily dispFont, FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr, double cardW, int tier, double bottomGap)
        {
            if (tier == 0)
            {
                var compact = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var lbl = BuildCardLabel(Color.FromRgb(249, 115, 22), L10n.T("w_pomo"), bodyFont, subBr);
                lbl.Margin = new Thickness(0, 0, 0, 5);
                compact.Children.Add(lbl);

                _pomoTimeText = ThemePalette.Tabular(new TextBlock
                {
                    FontFamily = dispFont, FontSize = 26, FontWeight = FontWeights.SemiBold,
                    Foreground = mainBr, HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 7)
                });
                compact.Children.Add(_pomoTimeText);

                _pomoPlayBtnText = new TextBlock { Text = L10n.T("w_start"), FontFamily = bodyFont, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
                var sPlay = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(8, 5, 8, 5),
                    Background = FrozenBrushCache.Get(Color.FromRgb(249, 115, 22)),
                    Cursor = Cursors.Hand,
                    Child = _pomoPlayBtnText
                };
                sPlay.MouseEnter += (s, e) => sPlay.Opacity = 0.88;
                sPlay.MouseLeave += (s, e) => sPlay.Opacity = 1.0;
                sPlay.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                sPlay.MouseLeftButtonUp += (s, e) => { e.Handled = true; _pomoRunning = !_pomoRunning; SyncPomodoroUI(); };
                compact.Children.Add(sPlay);

                SyncPomodoroUI();
                return WrapCard(compact, true, cardW, bottomGap, true);
            }

            var sp = new StackPanel();
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            hdr.Children.Add(BuildCardLabel(Color.FromRgb(249, 115, 22), L10n.T("w_pomo"), bodyFont, subBr));

            var modeSwitch = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(modeSwitch, Dock.Right);
            if (tier == 2)
                modeSwitch.Children.Add(BuildMiniChip("15m", subtleBr, subBr, () => { _pomoIsBreak = false; _pomoRunning = false; _pomoTotalSec = 15 * 60; _pomoRemainSec = _pomoTotalSec; SyncPomodoroUI(); }));
            modeSwitch.Children.Add(BuildMiniChip("25m", subtleBr, subBr, () => { _pomoIsBreak = false; _pomoRunning = false; _pomoTotalSec = 25 * 60; _pomoRemainSec = _pomoTotalSec; SyncPomodoroUI(); }));
            if (tier == 2)
                modeSwitch.Children.Add(BuildMiniChip("45m", subtleBr, subBr, () => { _pomoIsBreak = false; _pomoRunning = false; _pomoTotalSec = 45 * 60; _pomoRemainSec = _pomoTotalSec; SyncPomodoroUI(); }));
            modeSwitch.Children.Add(BuildMiniChip("5m", subtleBr, subBr, () => { _pomoIsBreak = true; _pomoRunning = false; _pomoTotalSec = 5 * 60; _pomoRemainSec = _pomoTotalSec; SyncPomodoroUI(); }));
            hdr.Children.Insert(0, modeSwitch);
            sp.Children.Add(hdr);

            var mainRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            _pomoTimeText = new TextBlock { FontFamily = dispFont, FontSize = (tier == 2) ? 36 : 30, FontWeight = FontWeights.SemiBold, Foreground = mainBr, VerticalAlignment = VerticalAlignment.Center };

            var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(controls, Dock.Right);

            _pomoPlayBtnText = new TextBlock { Text = L10n.T("w_start"), FontFamily = bodyFont, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            var playBtn = new Border
            {
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(13, 6, 13, 6),
                Margin = new Thickness(0, 0, 6, 0),
                Background = FrozenBrushCache.Get(Color.FromRgb(249, 115, 22)),
                Cursor = Cursors.Hand,
                Child = _pomoPlayBtnText
            };
            playBtn.MouseEnter += (s, e) => playBtn.Opacity = 0.88;
            playBtn.MouseLeave += (s, e) => playBtn.Opacity = 1.0;
            playBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            playBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; _pomoRunning = !_pomoRunning; SyncPomodoroUI(); };
            controls.Children.Add(playBtn);

            var resetBtn = BuildMiniChip("↺", subtleBr, mainBr, () => { _pomoRunning = false; _pomoRemainSec = _pomoTotalSec; SyncPomodoroUI(); });
            resetBtn.Padding = new Thickness(9, 6, 9, 6);
            controls.Children.Add(resetBtn);

            mainRow.Children.Add(controls);
            mainRow.Children.Add(_pomoTimeText);
            sp.Children.Add(mainRow);

            var track = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = subtleBr };
            _pomoProgressFill = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Background = FrozenBrushCache.Get(Color.FromRgb(249, 115, 22)) };
            track.Child = _pomoProgressFill;
            sp.Children.Add(track);

            SyncPomodoroUI();
            return WrapCard(sp, true, cardW, bottomGap, false);
        }

        private void SyncPomodoroUI()
        {
            if (_pomoTimeText == null) return;
            int m = _pomoRemainSec / 60;
            int s = _pomoRemainSec % 60;
            _pomoTimeText.Text = string.Format("{0:00}:{1:00}", m, s);
            if (_pomoPlayBtnText != null) _pomoPlayBtnText.Text = _pomoRunning ? L10n.T("w_pause") : L10n.T("w_start");
            if (_pomoProgressFill != null)
            {
                double frac = _pomoTotalSec > 0 ? (1.0 - (double)_pomoRemainSec / _pomoTotalSec) : 0;
                _pomoProgressFill.Width = Math.Max(0, Math.Min(_innerBarW, _innerBarW * frac));
                _pomoProgressFill.Background = FrozenBrushCache.Get(_pomoIsBreak ? Color.FromRgb(20, 184, 166) : Color.FromRgb(249, 115, 22));
            }
        }

        private UIElement BuildTodoModule(FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr, double cardW, int tier, double bottomGap)
        {
            _todoSizeTier = tier;
            var sp = new StackPanel();
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, tier == 0 ? 6 : 8) };
            var leftHdr = BuildCardLabel(Color.FromRgb(20, 184, 166), L10n.T("w_todo"), bodyFont, subBr);

            if (tier == 0)
            {
                _todoBadgeText = new TextBlock { FontFamily = bodyFont, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = FrozenBrushCache.Get(Color.FromRgb(13, 148, 136)) };
                var badge = new Border
                {
                    CornerRadius = new CornerRadius(7), Padding = new Thickness(5.5, 1.5, 5.5, 1.5),
                    Background = FrozenBrushCache.Get(Color.FromArgb(24, 20, 184, 166)),
                    Child = _todoBadgeText
                };
                DockPanel.SetDock(badge, Dock.Right);
                hdr.Children.Add(badge);
            }
            else
            {
                var clearBtn = BuildMiniChip(L10n.T("w_clear_done"), subtleBr, subBr, () =>
                {
                    if (!TodoStore.Mutate(_todosPath, true, list => list.RemoveAll(t => t.Done)))
                        MessageBox.Show(L10n.T("todo_save_err"), L10n.T("w_todo"), MessageBoxButton.OK, MessageBoxImage.Warning);
                });
                DockPanel.SetDock(clearBtn, Dock.Right);
                hdr.Children.Add(clearBtn);
            }
            hdr.Children.Add(leftHdr);
            sp.Children.Add(hdr);

            if (tier == 2)
            {
                var pWrap = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
                _todoProgressText = new TextBlock { FontFamily = bodyFont, FontSize = 10.5, Foreground = subBr, Margin = new Thickness(0, 0, 0, 3) };
                _todoProgressScale = new ScaleTransform(0.0, 1.0);
                var pTrack = new Grid { Height = 4.5 };
                pTrack.Children.Add(new Border { Height = 4.5, CornerRadius = new CornerRadius(2.25), Background = subtleBr });
                pTrack.Children.Add(new Border
                {
                    Height = 4.5, CornerRadius = new CornerRadius(2.25),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Background = FrozenBrushCache.Get(Color.FromRgb(20, 184, 166)),
                    RenderTransformOrigin = new Point(0, 0.5),
                    RenderTransform = _todoProgressScale
                });
                pWrap.Children.Add(_todoProgressText);
                pWrap.Children.Add(pTrack);
                sp.Children.Add(pWrap);
            }

            _todoFont = bodyFont;
            _todoMainBr = mainBr;
            _todoSubBr = subBr;
            _todoSubtleBr = subtleBr;
            _todoItemsHost = new StackPanel { Margin = new Thickness(0, 0, 0, tier == 0 ? 0 : 8) };
            sp.Children.Add(_todoItemsHost);
            RenderTodoRows(bodyFont, mainBr, subBr, subtleBr);

            if (tier >= 1)
            {
                var inputWrap = new Border { CornerRadius = new CornerRadius(10), Background = subtleBr, Padding = new Thickness(10, 6, 10, 6) };
                var g = new Grid();
                var ph = new TextBlock { Text = L10n.T("w_todo_ph"), FontFamily = bodyFont, FontSize = 11.5, Foreground = subBr, Opacity = 0.72, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
                var tb = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontFamily = bodyFont, FontSize = 12, Foreground = mainBr, CaretBrush = mainBr };
                tb.TextChanged += (s, e) => ph.Visibility = string.IsNullOrEmpty(tb.Text) ? Visibility.Visible : Visibility.Collapsed;
                tb.KeyDown += (s, e) =>
                {
                    if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(tb.Text))
                    {
                        string newText = tb.Text.Trim();
                        if (TodoStore.Mutate(_todosPath, true, list => list.Add(new TodoItem { Id = Guid.NewGuid().ToString("N"), Text = newText, Done = false })))
                            tb.Text = "";
                        else
                            MessageBox.Show(L10n.T("todo_save_err"), L10n.T("w_todo"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                };
                g.Children.Add(ph);
                g.Children.Add(tb);
                inputWrap.Child = g;
                sp.Children.Add(inputWrap);
            }

            return WrapCard(sp, true, cardW, bottomGap, tier == 0);
        }

        private void RenderTodoRows(FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr)
        {
            if (_todoItemsHost == null) return;
            _todoItemsHost.Children.Clear();
            int total = _todos.Count;
            int done = _todos.Count(t => t.Done);
            int remain = Math.Max(0, total - done);
            if (_todoBadgeText != null) _todoBadgeText.Text = remain + " / " + total;
            if (_todoProgressText != null && _todoProgressScale != null)
            {
                double frac = total > 0 ? ((double)done / total) : 0.0;
                _todoProgressScale.ScaleX = frac;
                _todoProgressText.Text = string.Format("{0} / {1}  ·  {2}%", done, total, Math.Round(frac * 100));
            }

            int maxRows = (_todoSizeTier == 0) ? 3 : ((_todoSizeTier == 2) ? 8 : 6);
            foreach (var item in _todos.Take(maxRows))
            {
                var captured = item;
                var rowWrap = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(4, 3, 4, 3),
                    Margin = new Thickness(-4, 0, -4, 3),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand
                };
                var row = new DockPanel();
                var check = new Border
                {
                    Width = _todoSizeTier == 0 ? 13 : 16, Height = _todoSizeTier == 0 ? 13 : 16,
                    CornerRadius = new CornerRadius(_todoSizeTier == 0 ? 4 : 5),
                    Margin = new Thickness(0, 1, _todoSizeTier == 0 ? 6 : 9, 0),
                    Background = captured.Done ? FrozenBrushCache.Get(Color.FromRgb(20, 184, 166)) : Brushes.Transparent,
                    BorderBrush = captured.Done ? Brushes.Transparent : FrozenBrushCache.Get(Color.FromArgb(85, 71, 85, 105)),
                    BorderThickness = new Thickness(1.3),
                    Child = captured.Done ? new TextBlock { Text = "✓", FontSize = _todoSizeTier == 0 ? 8.5 : 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null
                };
                DockPanel.SetDock(check, Dock.Left);

                var txt = new TextBlock
                {
                    Text = captured.Text,
                    FontFamily = bodyFont,
                    FontSize = _todoSizeTier == 0 ? 11.0 : 12.5,
                    Foreground = captured.Done ? subBr : mainBr,
                    Opacity = captured.Done ? 0.55 : 1.0,
                    TextDecorations = captured.Done ? TextDecorations.Strikethrough : null,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                row.Children.Add(check);
                row.Children.Add(txt);
                rowWrap.Child = row;

                rowWrap.MouseEnter += (s, e) => rowWrap.Background = subtleBr;
                rowWrap.MouseLeave += (s, e) => rowWrap.Background = Brushes.Transparent;
                rowWrap.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                rowWrap.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    string targetId = captured.Id;
                    bool saved = TodoStore.Mutate(_todosPath, true, list =>
                    {
                        for (int idx = 0; idx < list.Count; idx++)
                        {
                            if (string.Equals(list[idx].Id, targetId, StringComparison.Ordinal))
                            {
                                list[idx].Done = !list[idx].Done;
                                break;
                            }
                        }
                    });
                    if (!saved)
                        MessageBox.Show(L10n.T("todo_save_err"), L10n.T("w_todo"), MessageBoxButton.OK, MessageBoxImage.Warning);
                };
                _todoItemsHost.Children.Add(rowWrap);
            }
        }

        // ============================================================
        // SMTC INTERACTIVE MUSIC WIDGET (S: 1x1 Square Tile / M: Standard / L: Studio Hero + Inline Lyric!)
        // ============================================================
        private UIElement BuildMusicModule(FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr, double cardW, int tier, double bottomGap)
        {
            string visMode = _prefs.WidgetMusicVisual ?? "album_art";
            bool showArt = (visMode != "minimal");
            bool isVinyl = (visMode == "vinyl");
            double artSz = (tier == 0) ? 34.0 : ((tier == 2) ? 58.0 : 44.0);
            double artRad = isVinyl ? (artSz * 0.5) : ((tier == 2) ? 13.0 : ((tier == 0) ? 9.0 : 11.0));

            var outerStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

            // Quick media-source switcher button (auto-visible whenever 2+ media sources exist!)
            _musicSwitchBtn = BuildMediaBtn("\uE8AB", subtleBr, mainBr, false, null, () => OpenMediaSourceSwitcherMenu(_musicSwitchBtn));
            _musicSwitchBtn.Width = (tier == 0) ? 24 : 26;
            _musicSwitchBtn.Height = (tier == 0) ? 24 : 26;
            _musicSwitchBtn.CornerRadius = new CornerRadius((tier == 0) ? 12 : 13);
            _musicSwitchBtn.Visibility = Visibility.Collapsed;

            var leftDock = new DockPanel { Background = Brushes.Transparent };

            if (showArt)
            {
                var artHost = new Grid
                {
                    Width = artSz, Height = artSz,
                    Margin = new Thickness(0, 0, tier == 0 ? 8 : 11, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand
                };
                DockPanel.SetDock(artHost, Dock.Left);

                _musicCoverImg = new Image { Width = artSz, Height = artSz, Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(_musicCoverImg, BitmapScalingMode.HighQuality);

                var coverClip = new Border
                {
                    Width = artSz, Height = artSz,
                    CornerRadius = new CornerRadius(artRad),
                    Background = subtleBr,
                    ClipToBounds = true,
                    Child = _musicCoverImg
                };
                if (isVinyl)
                    coverClip.Clip = new EllipseGeometry(new Point(artSz * 0.5, artSz * 0.5), artSz * 0.5, artSz * 0.5);
                else
                    coverClip.Clip = new RectangleGeometry(new Rect(0, 0, artSz, artSz), artRad, artRad);

                artHost.Children.Add(coverClip);

                _musicSwitchHint = new Border
                {
                    Width = artSz, Height = artSz,
                    CornerRadius = new CornerRadius(artRad),
                    Background = FrozenBrushCache.Get(Color.FromArgb(128, 15, 23, 42)),
                    Opacity = 0.0,
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = "\uE8AB",
                        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                        FontSize = tier == 2 ? 17 : (tier == 0 ? 13 : 15),
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                artHost.Children.Add(_musicSwitchHint);

                if (isVinyl)
                {
                    artHost.Children.Add(new Ellipse
                    {
                        Width = tier == 0 ? 8 : 10, Height = tier == 0 ? 8 : 10,
                        Fill = FrozenBrushCache.Get(Color.FromArgb(235, 255, 255, 255)),
                        Stroke = FrozenBrushCache.Get(Color.FromArgb(60, 15, 23, 42)),
                        StrokeThickness = 1,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false
                    });
                }
                else if (visMode == "album_art")
                {
                    double bSz = tier == 0 ? 15 : 18;
                    _musicBadgeImg = new Image { Width = tier == 0 ? 11 : 14, Height = tier == 0 ? 11 : 14, Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(_musicBadgeImg, BitmapScalingMode.HighQuality);
                    _musicBadgeWrap = new Border
                    {
                        Width = bSz, Height = bSz, CornerRadius = new CornerRadius(bSz * 0.5),
                        Background = FrozenBrushCache.Get(Color.FromArgb(245, 255, 255, 255)),
                        BorderBrush = FrozenBrushCache.Get(Color.FromArgb(40, 15, 23, 42)),
                        BorderThickness = new Thickness(0.8),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(0, 0, -2, -2),
                        Child = _musicBadgeImg,
                        Visibility = Visibility.Collapsed
                    };
                    artHost.Children.Add(_musicBadgeWrap);
                }

                FluentMotion.AttachHoverScale(artHost, 1.06, 0.95);
                artHost.MouseEnter += (s, e) => _musicSwitchHint.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(130)));
                artHost.MouseLeave += (s, e) => _musicSwitchHint.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160)));
                artHost.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                artHost.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    OpenMediaSourceSwitcherMenu(artHost);
                };

                leftDock.Children.Add(artHost);
            }

            // Center text zone: click title/artist to focus the active media app (or switch if minimal mode without cover)
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent };
            info.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            info.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (!showArt) OpenMediaSourceSwitcherMenu(info);
                else
                {
                    string appId = _lastMedia != null ? _lastMedia.SourceAppId : "";
                    ThreadPool.QueueUserWorkItem(_ => SmtcBridge.FocusPlayerApp(appId));
                }
            };
            double textMaxW = (tier == 0)
                ? (showArt ? Math.Max(78, cardW - 68) : Math.Max(110, cardW - 26))
                : (showArt ? Math.Max(112, cardW - 206) : Math.Max(150, cardW - 156));

            _musicTitleText = new TextBlock
            {
                Text = L10n.T("w_media_remote"),
                FontFamily = bodyFont,
                FontSize = tier == 0 ? 11.5 : 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = mainBr,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = textMaxW
            };
            info.Children.Add(_musicTitleText);

            string infoMode = _prefs.WidgetMusicInfoMode ?? "artist_source";
            if (infoMode != "title_only")
            {
                var subRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, tier == 0 ? 2 : 3, 0, 0) };
                _musicStatusDot = new Ellipse
                {
                    Width = 5.0, Height = 5.0,
                    Fill = FrozenBrushCache.Get(Color.FromRgb(148, 163, 184)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                _musicSubText = new TextBlock
                {
                    Text = L10n.T("w_media_sub_hint"),
                    FontFamily = bodyFont,
                    FontSize = tier == 0 ? 9.5 : 11,
                    Foreground = subBr,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = Math.Max(60, textMaxW - 10)
                };
                subRow.Children.Add(_musicStatusDot);
                subRow.Children.Add(_musicSubText);
                info.Children.Add(subRow);
            }

            leftDock.Children.Add(info);

            if (tier == 0)
            {
                // 1x1 Square Tile Layout: Cover + Title on top, compact centered playback + switch controls below!
                outerStack.Children.Add(leftDock);
                var sCtrls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 9, 0, 0) };
                var bPrev = BuildMediaBtn("\uE892", subtleBr, mainBr, false, null, () => TriggerMediaCommand("prev", VK_MEDIA_PREV_TRACK));
                bPrev.Width = 24; bPrev.Height = 24; bPrev.CornerRadius = new CornerRadius(12); bPrev.Margin = new Thickness(0);
                var bPlay = BuildMediaBtn("\uE768", FrozenBrushCache.Get(Color.FromRgb(15, 23, 42)), Brushes.White, true, tb => _musicPlayGlyph = tb, () => TriggerMediaCommand("toggle", VK_MEDIA_PLAY_PAUSE));
                bPlay.Width = 28; bPlay.Height = 28; bPlay.CornerRadius = new CornerRadius(14); bPlay.Margin = new Thickness(6, 0, 6, 0);
                var bNext = BuildMediaBtn("\uE893", subtleBr, mainBr, false, null, () => TriggerMediaCommand("next", VK_MEDIA_NEXT_TRACK));
                bNext.Width = 24; bNext.Height = 24; bNext.CornerRadius = new CornerRadius(12); bNext.Margin = new Thickness(0);
                _musicSwitchBtn.Margin = new Thickness(5, 0, 0, 0);
                sCtrls.Children.Add(bPrev);
                sCtrls.Children.Add(bPlay);
                sCtrls.Children.Add(bNext);
                sCtrls.Children.Add(_musicSwitchBtn);
                outerStack.Children.Add(sCtrls);
            }
            else
            {
                var dp = new DockPanel();
                var ctrls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
                DockPanel.SetDock(ctrls, Dock.Right);
                _musicSwitchBtn.Margin = new Thickness(0, 0, 2, 0);
                ctrls.Children.Add(_musicSwitchBtn);
                ctrls.Children.Add(BuildMediaBtn("\uE892", subtleBr, mainBr, false, null, () => TriggerMediaCommand("prev", VK_MEDIA_PREV_TRACK)));
                ctrls.Children.Add(BuildMediaBtn("\uE768", FrozenBrushCache.Get(Color.FromRgb(15, 23, 42)), Brushes.White, true, tb => _musicPlayGlyph = tb, () => TriggerMediaCommand("toggle", VK_MEDIA_PLAY_PAUSE)));
                ctrls.Children.Add(BuildMediaBtn("\uE893", subtleBr, mainBr, false, null, () => TriggerMediaCommand("next", VK_MEDIA_NEXT_TRACK)));
                dp.Children.Add(ctrls);
                dp.Children.Add(leftDock);
                outerStack.Children.Add(dp);
            }

            if (tier == 2)
            {
                _musicInlineLyricText = new TextBlock
                {
                    Text = "",
                    FontFamily = bodyFont,
                    FontSize = 11.5,
                    FontStyle = FontStyles.Italic,
                    Foreground = subBr,
                    Opacity = 0.86,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 8, 0, 0),
                    Visibility = Visibility.Collapsed
                };
                outerStack.Children.Add(_musicInlineLyricText);
            }

            if (tier >= 1 && _prefs.WidgetMusicShowProgress)
            {
                _musicSeekContainer = new StackPanel
                {
                    Margin = new Thickness(0, 8, 0, 0),
                    Visibility = Visibility.Collapsed
                };

                _musicSeekHost = new Grid
                {
                    Height = 16,
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Arrow,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _musicProgressTrackScaleY = new ScaleTransform(1.0, 1.0);
                _musicProgressFillScaleX = new ScaleTransform(0.0, 1.0);
                var trackHost = new Grid
                {
                    Height = 4.0,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = _musicProgressTrackScaleY
                };
                _musicProgressTrack = new Border
                {
                    Height = 4.0,
                    CornerRadius = new CornerRadius(2.0),
                    Background = subtleBr
                };
                _musicProgressFill = new Border
                {
                    Height = 4.0,
                    CornerRadius = new CornerRadius(2.0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Background = new LinearGradientBrush(Color.FromRgb(14, 165, 233), Color.FromRgb(20, 184, 166), new Point(0, 0), new Point(1, 0)),
                    RenderTransformOrigin = new Point(0, 0.5),
                    RenderTransform = _musicProgressFillScaleX
                };
                trackHost.Children.Add(_musicProgressTrack);
                trackHost.Children.Add(_musicProgressFill);

                _musicProgressThumbTf = new TranslateTransform(0, 0);
                _musicProgressThumb = new Ellipse
                {
                    Width = 10,
                    Height = 10,
                    Fill = Brushes.White,
                    Stroke = FrozenBrushCache.Get(Color.FromRgb(14, 165, 233)),
                    StrokeThickness = 1.6,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransform = _musicProgressThumbTf,
                    Opacity = 0.0,
                    IsHitTestVisible = false
                };
                _musicSeekHost.Children.Add(trackHost);
                _musicSeekHost.Children.Add(_musicProgressThumb);

                Action<Point, bool> handleSeekPoint = (pt, commitNow) =>
                {
                    double w = _musicSeekHost.ActualWidth > 10 ? _musicSeekHost.ActualWidth : _innerBarW;
                    if (w < 10 || _lastMedia == null || !_lastMedia.HasTimeline || !_lastMedia.CanSeek || _lastMedia.DurationSec <= 1.0) return;
                    double frac = Math.Max(0.0, Math.Min(1.0, pt.X / w));
                    double targetSec = frac * _lastMedia.DurationSec;
                    RenderMusicProgressBar(frac, targetSec, _lastMedia.DurationSec);

                    if (commitNow)
                    {
                        _lastMedia.PositionSec = targetSec;
                        _lastMedia.Progress = frac;
                        _lastMedia.TimelineUpdatedUtc = DateTime.UtcNow;
                        _seekHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(1400);
                        _lastShownLyricIdx = -2;
                        UpdateLiveLyricFrame();

                        double capSec = targetSec;
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            SmtcBridge.SeekTo(capSec);
                            Thread.Sleep(380);
                            var fresh = SmtcBridge.QuerySnapshot();
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (!_seekDragging && fresh != null && fresh.HasSession)
                                {
                                    _lastMedia = fresh;
                                    ApplyMediaSnapshotToUI(fresh);
                                }
                            }));
                        });
                    }
                };

                _musicSeekHost.MouseEnter += (s, e) =>
                {
                    if (_lastMedia == null || !_lastMedia.CanSeek) return;
                    _musicProgressTrackScaleY.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.42, TimeSpan.FromMilliseconds(110)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    _musicProgressThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(110)));
                };
                _musicSeekHost.MouseLeave += (s, e) =>
                {
                    if (_seekDragging) return;
                    _musicProgressTrackScaleY.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    _musicProgressThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)));
                };
                _musicSeekHost.MouseLeftButtonDown += (s, e) =>
                {
                    if (_lastMedia == null || !_lastMedia.HasTimeline || !_lastMedia.CanSeek || _lastMedia.DurationSec <= 1.0) return;
                    e.Handled = true;
                    _seekDragging = true;
                    _musicSeekHost.CaptureMouse();
                    _musicProgressThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(80)));
                    handleSeekPoint(e.GetPosition(_musicSeekHost), false);
                };
                _musicSeekHost.MouseMove += (s, e) =>
                {
                    if (!_seekDragging) return;
                    e.Handled = true;
                    handleSeekPoint(e.GetPosition(_musicSeekHost), false);
                };
                _musicSeekHost.MouseLeftButtonUp += (s, e) =>
                {
                    if (!_seekDragging) return;
                    e.Handled = true;
                    _seekDragging = false;
                    _musicSeekHost.ReleaseMouseCapture();
                    handleSeekPoint(e.GetPosition(_musicSeekHost), true);
                    if (!_musicSeekHost.IsMouseOver)
                    {
                        _musicProgressTrackScaleY.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                        _musicProgressThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)));
                    }
                };

                var timeRow = new DockPanel { Margin = new Thickness(0, 1, 0, 0) };
                _musicCurTimeText = ThemePalette.Tabular(new TextBlock
                {
                    Text = "0:00",
                    FontFamily = bodyFont,
                    FontSize = 9.5,
                    Foreground = subBr,
                    Opacity = 0.82
                });
                _musicTotTimeText = ThemePalette.Tabular(new TextBlock
                {
                    Text = "0:00",
                    FontFamily = bodyFont,
                    FontSize = 9.5,
                    Foreground = subBr,
                    Opacity = 0.82,
                    HorizontalAlignment = HorizontalAlignment.Right
                });
                DockPanel.SetDock(_musicTotTimeText, Dock.Right);
                timeRow.Children.Add(_musicTotTimeText);
                timeRow.Children.Add(_musicCurTimeText);

                _musicSeekContainer.Children.Add(_musicSeekHost);
                _musicSeekContainer.Children.Add(timeRow);
                outerStack.Children.Add(_musicSeekContainer);
            }

            if (tier >= 1)
            {
                // Sleek macOS-style inline Volume Bar (click speaker to mute, drag track or scroll wheel to adjust!)
                var volRow = new DockPanel { Margin = new Thickness(0, 7, 0, 0), VerticalAlignment = VerticalAlignment.Center };

            _volIconDefaultBrush = subBr;
            _volIconGlyph = new TextBlock
            {
                Text = "\uE994",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 12,
                Foreground = subBr,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var muteBtn = new Border
            {
                Width = 22, Height = 20, CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Margin = new Thickness(-2, 0, 6, 0),
                Child = _volIconGlyph
            };
            FluentMotion.AttachHoverScale(muteBtn, 1.12, 0.90);
            muteBtn.MouseEnter += (s, e) => muteBtn.Background = subtleBr;
            muteBtn.MouseLeave += (s, e) => muteBtn.Background = Brushes.Transparent;
            muteBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            muteBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_lastMedia == null || !_lastMedia.HasSession) return;
                bool newMuted;
                if (AppSessionVolumeHelper.ToggleAppMute(_lastMedia.SourceAppId, _lastMedia.IconKey, out newMuted))
                {
                    _volMuted = newMuted;
                    _hasAppAudioSession = true;
                    RenderVolumeVisuals();
                }
                RefreshVolumeUI();
            };
            DockPanel.SetDock(muteBtn, Dock.Left);

            _volPctText = new TextBlock
            {
                Text = "--%",
                FontFamily = bodyFont,
                FontSize = 10.5,
                Foreground = subBr,
                Width = 30,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            DockPanel.SetDock(_volPctText, Dock.Right);

            var sliderHost = new Grid { Height = 18, Background = Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            _volTrack = new Border
            {
                Height = 4.5,
                CornerRadius = new CornerRadius(2.25),
                Background = subtleBr,
                VerticalAlignment = VerticalAlignment.Center
            };
            _volFillScaleX = new ScaleTransform(0.0, 1.0);
            _volFill = new Border
            {
                Height = 4.5,
                CornerRadius = new CornerRadius(2.25),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Background = mainBr,
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = _volFillScaleX
            };
            _volThumbTf = new TranslateTransform(0, 0);
            _volThumb = new Ellipse
            {
                Width = 11, Height = 11,
                Fill = Brushes.White,
                Stroke = mainBr,
                StrokeThickness = 1.4,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = _volThumbTf,
                Opacity = 0.0,
                IsHitTestVisible = false
            };
            sliderHost.Children.Add(_volTrack);
            sliderHost.Children.Add(_volFill);
            sliderHost.Children.Add(_volThumb);

            Action<Point> applyVolAtPoint = pt =>
            {
                double w = sliderHost.ActualWidth;
                if (w < 10 || _lastMedia == null || !_lastMedia.HasSession) return;
                double frac = Math.Max(0.0, Math.Min(1.0, pt.X / w));
                _volLevel = frac;
                _volMuted = (frac <= 0.005);
                if (AppSessionVolumeHelper.WriteAppVolume(_lastMedia.SourceAppId, _lastMedia.IconKey, frac))
                    _hasAppAudioSession = true;
                RenderVolumeVisuals();
            };

            sliderHost.MouseEnter += (s, e) => _volThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
            sliderHost.MouseLeave += (s, e) => { if (!_volDragging) _volThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160))); };
            sliderHost.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                _volDragging = true;
                sliderHost.CaptureMouse();
                applyVolAtPoint(e.GetPosition(sliderHost));
            };
            sliderHost.MouseMove += (s, e) =>
            {
                if (!_volDragging) return;
                e.Handled = true;
                applyVolAtPoint(e.GetPosition(sliderHost));
            };
            sliderHost.MouseLeftButtonUp += (s, e) =>
            {
                if (!_volDragging) return;
                e.Handled = true;
                _volDragging = false;
                sliderHost.ReleaseMouseCapture();
                if (!sliderHost.IsMouseOver)
                    _volThumb.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160)));
            };

                volRow.Children.Add(muteBtn);
                volRow.Children.Add(_volPctText);
                volRow.Children.Add(sliderHost);
                outerStack.Children.Add(volRow);
            }

            var cardEl = WrapCard(outerStack, true, cardW, bottomGap, tier == 0);
            var cardFe = cardEl as FrameworkElement;
            if (cardFe != null)
            {
                cardFe.PreviewMouseWheel += (s, e) =>
                {
                    if (_lastMedia == null || !_lastMedia.HasSession) return;
                    e.Handled = true;
                    double delta = e.Delta > 0 ? 0.04 : -0.04;
                    double next = Math.Max(0.0, Math.Min(1.0, _volLevel + delta));
                    _volLevel = next;
                    _volMuted = (next <= 0.005);
                    if (AppSessionVolumeHelper.WriteAppVolume(_lastMedia.SourceAppId, _lastMedia.IconKey, next))
                        _hasAppAudioSession = true;
                    RenderVolumeVisuals();
                };
            }

            Dispatcher.BeginInvoke(new Action(RefreshVolumeUI), DispatcherPriority.Loaded);
            return cardEl;
        }

        private void RefreshVolumeUI()
        {
            if (_volTrack == null || _volDragging) return;
            if (_lastMedia == null || !_lastMedia.HasSession)
            {
                _hasAppAudioSession = false;
                RenderVolumeVisuals();
                return;
            }
            double lv;
            bool mt;
            if (AppSessionVolumeHelper.ReadAppVolume(_lastMedia.SourceAppId, _lastMedia.IconKey, out lv, out mt))
            {
                _hasAppAudioSession = true;
                _volLevel = lv;
                _volMuted = mt;
            }
            else
            {
                _hasAppAudioSession = false;
            }
            RenderVolumeVisuals();
        }

        private void RenderVolumeVisuals()
        {
            if (_volTrack == null || _volFillScaleX == null || _volPctText == null || _volIconGlyph == null) return;
            if (!_hasAppAudioSession)
            {
                _volFillScaleX.ScaleX = 0.0;
                if (_volThumbTf != null) _volThumbTf.X = 0;
                _volPctText.Text = "--%";
                _volIconGlyph.Text = "\uE994";
                if (_volIconDefaultBrush != null) _volIconGlyph.Foreground = _volIconDefaultBrush;
                return;
            }
            double shown = _volMuted ? 0.0 : Math.Max(0.0, Math.Min(1.0, _volLevel));
            double trackW = _volTrack.ActualWidth > 10 ? _volTrack.ActualWidth : Math.Max(80, _innerBarW - 64);
            _volFillScaleX.ScaleX = shown;
            if (_volThumbTf != null)
                _volThumbTf.X = Math.Max(0, Math.Min(trackW - 11, trackW * shown - 5.5));
            _volPctText.Text = _volMuted ? L10n.T("cc_muted") : (Math.Round(shown * 100) + "%");

            if (_volMuted || shown <= 0.005)
            {
                _volIconGlyph.Text = "\uE74F";
                _volIconGlyph.Foreground = FrozenBrushCache.Get(Color.FromRgb(239, 68, 68));
            }
            else
            {
                if (_volIconDefaultBrush != null) _volIconGlyph.Foreground = _volIconDefaultBrush;
                if (shown < 0.34) _volIconGlyph.Text = "\uE993";
                else if (shown < 0.68) _volIconGlyph.Text = "\uE994";
                else _volIconGlyph.Text = "\uE995";
            }
        }

        private static string FormatMediaTime(double sec)
        {
            if (double.IsNaN(sec) || double.IsInfinity(sec) || sec < 0) sec = 0;
            int total = (int)Math.Floor(sec);
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            if (h > 0) return string.Format("{0}:{1:00}:{2:00}", h, m, s);
            return string.Format("{0}:{1:00}", m, s);
        }

        private void RenderMusicProgressBar(double frac, double curSec, double durSec)
        {
            if (_musicProgressTrack == null || _musicProgressFillScaleX == null) return;
            double clamped = Math.Max(0.0, Math.Min(1.0, frac));
            double tw = _musicProgressTrack.ActualWidth > 10 ? _musicProgressTrack.ActualWidth : _innerBarW;
            _musicProgressFillScaleX.ScaleX = clamped;
            if (_musicProgressThumbTf != null)
                _musicProgressThumbTf.X = Math.Max(0, Math.Min(tw - 10, tw * clamped - 5));
            if (_musicCurTimeText != null) _musicCurTimeText.Text = FormatMediaTime(curSec);
            if (_musicTotTimeText != null) _musicTotTimeText.Text = FormatMediaTime(durSec);
        }

        private Border BuildMediaBtn(string glyph, Brush bg, Brush fg, bool isPrimary, Action<TextBlock> captureGlyph, Action onClick)
        {
            var tb = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = isPrimary ? 12 : 11,
                Foreground = fg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (captureGlyph != null) captureGlyph(tb);

            var b = new Border
            {
                Width = isPrimary ? 32 : 28,
                Height = isPrimary ? 32 : 28,
                CornerRadius = new CornerRadius(isPrimary ? 16 : 14),
                Margin = new Thickness(4, 0, 0, 0),
                Background = bg,
                Cursor = Cursors.Hand,
                Child = tb
            };
            FluentMotion.AttachHoverScale(b, 1.10, 0.91);
            b.MouseEnter += (s, e) => b.Opacity = 0.86;
            b.MouseLeave += (s, e) => b.Opacity = 1.0;
            // CRITICAL: stop MouseLeftButtonDown from bubbling to _rootStack DragMove()!
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return b;
        }

        private MediaSourcePickerWindow _mediaPickerWin;

        private void OpenMediaSourceSwitcherMenu(FrameworkElement target)
        {
            if (_mediaPickerWin != null && _mediaPickerWin.IsVisible)
            {
                _mediaPickerWin.CloseSmooth();
                _mediaPickerWin = null;
                return;
            }
            Point screenPt = target.PointToScreen(new Point(0, target.ActualHeight));
            var src = PresentationSource.FromVisual(this);
            double sx = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M11 : 1.0;
            double sy = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformFromDevice.M22 : 1.0;

            _mediaPickerWin = new MediaSourcePickerWindow(
                _prefs,
                _lastMedia,
                screenPt.X * sx,
                screenPt.Y * sy + 6,
                false,
                appId =>
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        SmtcBridge.SwitchSessionExclusive(appId, true);
                        Thread.Sleep(200);
                        var fresh = SmtcBridge.QuerySnapshot();
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            _lastMedia = fresh;
                            ApplyMediaSnapshotToUI(fresh);
                            RefreshVolumeUI();
                        }));
                    });
                },
                () => PollMediaAsync());
            _mediaPickerWin.Closed += (s, e) => _mediaPickerWin = null;
            _mediaPickerWin.Show();
        }

        private void TriggerMediaCommand(string cmd, byte fallbackVk)
        {
            // Immediate optimistic icon flip for crisp feel
            if (cmd == "toggle" && _musicPlayGlyph != null && _lastMedia != null && _lastMedia.HasSession)
            {
                _lastMedia.IsPlaying = !_lastMedia.IsPlaying;
                _musicPlayGlyph.Text = _lastMedia.IsPlaying ? "\uE769" : "\uE768";
            }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok = SmtcBridge.SendCommand(cmd);
                if (!ok) SendMediaKey(fallbackVk);
                Thread.Sleep(180);
                var fresh = SmtcBridge.QuerySnapshot();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _lastMedia = fresh;
                    ApplyMediaSnapshotToUI(fresh);
                }));
            });
        }

        private void PollMediaAsync()
        {
            if (!_prefs.WidgetShowMusic) return;
            if (Interlocked.CompareExchange(ref _mediaPollInFlight, 1, 0) != 0) return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var snap = SmtcBridge.QuerySnapshotCached(850);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _lastMedia = snap;
                        ApplyMediaSnapshotToUI(snap);
                    }));
                }
                catch { }
                finally { Interlocked.Exchange(ref _mediaPollInFlight, 0); }
            });
        }

        private void ApplyMediaSnapshotToUI(MediaSnapshot snap)
        {
            SyncLyricTimerState();
            if (snap == null) return;
            if (_musicCardWrapper == null && _lyricsCardWrapper == null) return;

            if (_musicCardWrapper != null)
            {
                if (_prefs.WidgetMusicAutoHideIdle && !snap.HasSession)
                {
                    _musicCardWrapper.Visibility = Visibility.Collapsed;
                    if (_lyricsCardWrapper != null) _lyricsCardWrapper.Visibility = Visibility.Collapsed;
                    return;
                }
                _musicCardWrapper.Visibility = Visibility.Visible;
            }

            if (_musicPlayGlyph != null)
                _musicPlayGlyph.Text = snap.IsPlaying ? "\uE769" : "\uE768";

            if (_musicStatusDot != null)
                _musicStatusDot.Fill = FrozenBrushCache.Get(snap.IsPlaying ? Color.FromRgb(16, 185, 129) : Color.FromRgb(148, 163, 184));

            if (_musicSwitchBtn != null)
                _musicSwitchBtn.Visibility = (snap.Sessions != null && snap.Sessions.Count >= 2) ? Visibility.Visible : Visibility.Collapsed;

            string curAppId = snap.HasSession ? (snap.SourceAppId ?? "") : "";
            if (!string.Equals(_lastVolAppId, curAppId, StringComparison.OrdinalIgnoreCase))
            {
                _lastVolAppId = curAppId;
                RefreshVolumeUI();
            }

            if (!snap.HasSession)
            {
                if (_musicTitleText != null) _musicTitleText.Text = L10n.T("w_media_waiting");
                if (_musicSubText != null) _musicSubText.Text = L10n.T("w_media_sub_hint");
                if (_musicCoverImg != null) { _musicCoverImg.Stretch = Stretch.Uniform; _musicCoverImg.Source = GetGenericMediaIcon(); }
                if (_musicBadgeWrap != null) _musicBadgeWrap.Visibility = Visibility.Collapsed;
                if (_musicSeekContainer != null) _musicSeekContainer.Visibility = Visibility.Collapsed;
                return;
            }

            string title = !string.IsNullOrEmpty(snap.Title) ? snap.Title : snap.SourceName;
            if (_musicTitleText != null) _musicTitleText.Text = title;

            if (_musicSubText != null)
            {
                string infoMode = _prefs.WidgetMusicInfoMode ?? "artist_source";
                string kindSuffix = snap.IsVideo ? (snap.SourceName + " · " + L10n.T("w_video_tag")) : snap.SourceName;
                if (infoMode == "artist_album")
                {
                    if (!string.IsNullOrEmpty(snap.Artist) && !string.IsNullOrEmpty(snap.Album))
                        _musicSubText.Text = snap.Artist + " · " + snap.Album;
                    else
                        _musicSubText.Text = !string.IsNullOrEmpty(snap.Artist) ? snap.Artist : kindSuffix;
                }
                else
                {
                    if (!string.IsNullOrEmpty(snap.Artist))
                        _musicSubText.Text = snap.Artist + " · " + snap.SourceName;
                    else
                        _musicSubText.Text = kindSuffix;
                }
            }

            string visMode = _prefs.WidgetMusicVisual ?? "album_art";
            BitmapSource appBmp = GetPlayerAppIcon(!string.IsNullOrEmpty(snap.IconKey) ? snap.IconKey : snap.SourceAppId);

            if (_musicCoverImg != null)
            {
                if (visMode == "app_icon")
                {
                    _musicCoverImg.Stretch = Stretch.Uniform;
                    _musicCoverImg.Source = appBmp ?? GetGenericMediaIcon(snap.IsVideo);
                }
                else if (snap.AlbumArt != null)
                {
                    _musicCoverImg.Stretch = Stretch.UniformToFill;
                    _musicCoverImg.Source = snap.AlbumArt;
                }
                else
                {
                    _musicCoverImg.Stretch = Stretch.Uniform;
                    _musicCoverImg.Source = appBmp ?? GetGenericMediaIcon(snap.IsVideo);
                }
            }

            if (_musicBadgeWrap != null && _musicBadgeImg != null)
            {
                if (visMode == "album_art" && snap.AlbumArt != null && appBmp != null)
                {
                    _musicBadgeImg.Source = appBmp;
                    _musicBadgeWrap.Visibility = Visibility.Visible;
                }
                else
                {
                    _musicBadgeWrap.Visibility = Visibility.Collapsed;
                }
            }

            if (_musicSeekContainer != null && _musicProgressTrack != null && _musicProgressFillScaleX != null)
            {
                if (_prefs.WidgetMusicShowProgress && snap.HasTimeline && snap.DurationSec > 1.0)
                {
                    _musicSeekContainer.Visibility = Visibility.Visible;
                    if (_musicSeekHost != null)
                        _musicSeekHost.Cursor = snap.CanSeek ? Cursors.Hand : Cursors.Arrow;
                    if (!_seekDragging && DateTime.UtcNow >= _seekHoldUntilUtc)
                    {
                        double livePos = snap.PositionSec;
                        if (snap.IsPlaying && snap.TimelineUpdatedUtc != DateTime.MinValue)
                        {
                            double dt = (DateTime.UtcNow - snap.TimelineUpdatedUtc).TotalSeconds;
                            if (dt > 0 && dt < 30.0) livePos = Math.Min(snap.DurationSec, livePos + dt);
                        }
                        RenderMusicProgressBar(livePos / snap.DurationSec, livePos, snap.DurationSec);
                    }
                }
                else
                {
                    _musicSeekContainer.Visibility = Visibility.Collapsed;
                }
            }

            // Trigger background lyrics fetch ONLY for real music players (NEVER for browser/streaming videos like Edge/Chrome!)
            if (_prefs.WidgetShowLyrics)
            {
                if (!snap.HasSession || !snap.IsMusicApp || string.IsNullOrWhiteSpace(snap.Title))
                {
                    _activeLyricsQueryKey = "";
                    _activeLyrics = null;
                    _lyricsFetchDone = false;
                    _lastShownLyricIdx = -2;
                    UpdateLiveLyricFrame();
                }
                else
                {
                    string baseKey = (snap.Title ?? "") + "|" + (snap.Artist ?? "") + "|" + (snap.Album ?? "") + "|" + (snap.LocalFilePath ?? "");
                    // Debounce stale SMTC duration on track transition (QQ Music updates Title before EndTime refreshes!)
                    if (baseKey != _lastTrackBaseKey)
                    {
                        if (_lastTrackDurSec > 15.0 && snap.DurationSec > 15.0 &&
                            Math.Abs(snap.DurationSec - _lastTrackDurSec) < 0.8 && _staleDurWaitTicks < 1)
                        {
                            _staleDurWaitTicks++;
                            return;
                        }
                        _lastTrackBaseKey = baseKey;
                        _staleDurWaitTicks = 0;
                    }
                    if (snap.DurationSec > 15.0) _lastTrackDurSec = snap.DurationSec;

                    int durBucket = snap.DurationSec > 15.0 ? (int)Math.Round(snap.DurationSec / 5.0) : 0;
                    string qKey = baseKey + "|" + durBucket;
                    if (qKey != _activeLyricsQueryKey)
                    {
                        _activeLyricsQueryKey = qKey;
                        _activeLyrics = null;
                        _lyricsFetchDone = false;
                        _lyricsOffsetSec = 0.0;
                        _lastShownLyricIdx = -2;
                        string capTitle = snap.Title;
                        string capArtist = snap.Artist;
                        string capAlbum = snap.Album;
                        double capDur = snap.DurationSec;
                        string capLocalPath = snap.LocalFilePath;
                        UpdateLiveLyricFrame();

                        Func<bool> transEnabledNow = () => _prefs != null && _prefs.WidgetLyricsShowTrans;
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            var fetched = LyricsEngine.FetchLyrics(capTitle, capArtist, capAlbum, capDur, capLocalPath, transEnabledNow);
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (_activeLyricsQueryKey == qKey)
                                {
                                    _activeLyrics = fetched;
                                    _lyricsFetchDone = true;
                                    _lastShownLyricIdx = -2;
                                    UpdateLiveLyricFrame();
                                }
                            }));
                        });
                    }
                }
            }
        }

        // ============================================================
        // AESTHETIC SYNCED BILINGUAL LYRICS CARD (S: 1-line Capsule / M: 3-line / L: Wide Stage + Roma)
        // ============================================================
        private UIElement BuildLyricsModule(Brush floatMainBr, Brush floatSubBr, Brush cardMainBr, Brush cardSubBr, Brush cardSubtleBr, double cardW, int tier, double bottomGap)
        {
            bool isFloating = (_prefs.WidgetLyricsStyle == "floating");
            Brush txtMain = isFloating ? floatMainBr : cardMainBr;
            Brush txtSub = isFloating ? floatSubBr : cardSubBr;
            Brush chipBg = isFloating ? FrozenBrushCache.Get(Color.FromArgb(46, 255, 255, 255)) : cardSubtleBr;

            string lFontName = string.IsNullOrWhiteSpace(_prefs.WidgetLyricsFont) ? "DengXian" : _prefs.WidgetLyricsFont;
            var lFont = new FontFamily(lFontName + ", " + L10n.CurrentMeta.FontFamilyName);
            double fSize = (tier == 0) ? 13.0 : ((tier == 2) ? Math.Min(21.0, _prefs.WidgetLyricsFontSize + 2.0) : Math.Max(12, Math.Min(20, _prefs.WidgetLyricsFontSize)));
            bool showThree = (tier > 0) && (_prefs.WidgetLyricsLines != 1 || tier == 2);

            // Overlay Grid: zero header text at rest! Pure lyrics + floating hover toolbar at top-right!
            var overlay = new Grid { ClipToBounds = true };
            var root = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };

            if (showThree)
            {
                _lyricPrevTf = new TranslateTransform(0, 0);
                _lyricPrevText = new TextBlock
                {
                    FontFamily = lFont,
                    FontSize = Math.Max(11, fSize - 2.5),
                    Foreground = txtSub,
                    Opacity = 0.38,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 0, 6),
                    RenderTransform = _lyricPrevTf
                };
                root.Children.Add(_lyricPrevText);
            }

            // Current Highlighted Line (Apple Music rolling rise + gentle scale + staggered translation!)
            _lyricCurTf = new TranslateTransform(0, 0);
            _lyricCurScale = new ScaleTransform(1.0, 1.0);
            var curTg = new TransformGroup();
            curTg.Children.Add(_lyricCurScale);
            curTg.Children.Add(_lyricCurTf);

            _lyricCurWrap = new StackPanel
            {
                Cursor = Cursors.Hand,
                RenderTransformOrigin = new Point(0.0, 0.5),
                RenderTransform = curTg
            };
            _lyricCurWrap.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            _lyricCurWrap.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CopyCurrentLyricToClipboard();
            };

            _lyricCurText = new TextBlock
            {
                FontFamily = lFont,
                FontSize = fSize,
                FontWeight = FontWeights.SemiBold,
                Foreground = txtMain,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = fSize + 6
            };
            _lyricCurWrap.Children.Add(_lyricCurText);

            _lyricTransTf = new TranslateTransform(0, 0);
            _lyricTransText = new TextBlock
            {
                FontFamily = lFont,
                FontSize = Math.Max(11.5, fSize - 2.0),
                Foreground = txtSub,
                Opacity = 0.86,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0),
                RenderTransform = _lyricTransTf,
                Visibility = Visibility.Collapsed
            };
            _lyricCurWrap.Children.Add(_lyricTransText);

            _lyricRomaText = new TextBlock
            {
                FontFamily = lFont,
                FontSize = Math.Max(10.5, fSize - 3.2),
                Foreground = txtSub,
                Opacity = 0.64,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
                Visibility = Visibility.Collapsed
            };
            _lyricCurWrap.Children.Add(_lyricRomaText);
            root.Children.Add(_lyricCurWrap);

            if (showThree)
            {
                _lyricNextTf = new TranslateTransform(0, 0);
                _lyricNextText = new TextBlock
                {
                    FontFamily = lFont,
                    FontSize = Math.Max(11, fSize - 2.5),
                    Foreground = txtSub,
                    Opacity = 0.38,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 6, 0, 0),
                    RenderTransform = _lyricNextTf
                };
                root.Children.Add(_lyricNextText);
            }

            overlay.Children.Add(root);

            // Transient toast (completely invisible unless user clicks copy / nudges offset)
            _lyricToastText = new TextBlock
            {
                Text = "",
                FontFamily = lFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = txtSub,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Opacity = 0.0,
                IsHitTestVisible = false
            };
            overlay.Children.Add(_lyricToastText);

            // Whisper-thin hover micro-toolbar floating at top-right (zero layout height, invisible at rest!)
            _lyricToolbar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Opacity = 0.0
            };

            _lyricTransChip = BuildLyricToolChip(L10n.T("w_lyric_trans"), _prefs.WidgetLyricsShowTrans, chipBg, txtMain, () =>
            {
                _prefs.WidgetLyricsShowTrans = !_prefs.WidgetLyricsShowTrans;
                StyleLyricToolChip(_lyricTransChip, _prefs.WidgetLyricsShowTrans, chipBg, txtMain);
                if (_onPositionChanged != null) _onPositionChanged();
                _lastShownLyricIdx = -2;
                UpdateLiveLyricFrame();

                // On-demand automatic Chinese translation if foreign song had no human translation yet!
                if (_prefs.WidgetLyricsShowTrans && _activeLyrics != null && !_activeLyrics.HasTrans && LyricsEngine.NeedsChineseTranslation(_activeLyrics))
                {
                    var targetLrc = _activeLyrics;
                    Func<bool> transEnabledNow = () => _prefs != null && _prefs.WidgetLyricsShowTrans;
                    FlashLyricToast(L10n.T("w_lyric_translating"));
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        bool ok = LyricsEngine.EnsureChineseTranslation(targetLrc, transEnabledNow);
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (ok && _activeLyrics == targetLrc && _prefs != null && _prefs.WidgetLyricsShowTrans)
                            {
                                _lastShownLyricIdx = -2;
                                UpdateLiveLyricFrame();
                            }
                        }));
                    });
                }
            });
            _lyricRomaChip = BuildLyricToolChip(L10n.T("w_lyric_roma"), _prefs.WidgetLyricsShowRoma, chipBg, txtMain, () =>
            {
                _prefs.WidgetLyricsShowRoma = !_prefs.WidgetLyricsShowRoma;
                StyleLyricToolChip(_lyricRomaChip, _prefs.WidgetLyricsShowRoma, chipBg, txtMain);
                if (_onPositionChanged != null) _onPositionChanged();
                _lastShownLyricIdx = -2;
                UpdateLiveLyricFrame();
            });
            var minusChip = BuildLyricToolChip("-0.5s", false, chipBg, txtSub, () =>
            {
                _lyricsOffsetSec -= 0.5;
                FlashLyricToast(string.Format("{0:+0.0;-0.0;0.0}s", _lyricsOffsetSec));
                UpdateLiveLyricFrame();
            });
            var plusChip = BuildLyricToolChip("+0.5s", false, chipBg, txtSub, () =>
            {
                _lyricsOffsetSec += 0.5;
                FlashLyricToast(string.Format("{0:+0.0;-0.0;0.0}s", _lyricsOffsetSec));
                UpdateLiveLyricFrame();
            });

            _lyricToolbar.Children.Add(_lyricTransChip);
            _lyricToolbar.Children.Add(minusChip);
            _lyricToolbar.Children.Add(plusChip);
            overlay.Children.Add(_lyricToolbar);

            UIElement wrapped = WrapCard(overlay, !isFloating, cardW, bottomGap, tier == 0);
            var fe = wrapped as FrameworkElement;
            if (fe != null)
            {
                fe.MouseEnter += (s, e) => _lyricToolbar.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)));
                fe.MouseLeave += (s, e) => _lyricToolbar.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(220)));
            }
            return wrapped;
        }

        private Border BuildLyricToolChip(string text, bool active, Brush idleBg, Brush idleFg, Action onClick)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(3, 0, 0, 0),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 10, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }
            };
            StyleLyricToolChip(b, active, idleBg, idleFg);
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return b;
        }

        private void StyleLyricToolChip(Border b, bool active, Brush idleBg, Brush idleFg)
        {
            if (b == null) return;
            b.Background = active ? FrozenBrushCache.Get(Color.FromRgb(15, 23, 42)) : idleBg;
            var tb = b.Child as TextBlock;
            if (tb != null) tb.Foreground = active ? Brushes.White : idleFg;
        }

        private void FlashLyricToast(string msg)
        {
            if (_lyricToastText == null) return;
            _lyricToastText.Text = msg;
            _lyricToastText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 0.85, TimeSpan.FromMilliseconds(140)));
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1250) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (_lyricToastText != null && _lyricToastText.Text == msg)
                    _lyricToastText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(240)));
            };
            t.Start();
        }

        private void CopyCurrentLyricToClipboard()
        {
            if (_lyricCurText == null || string.IsNullOrWhiteSpace(_lyricCurText.Text)) return;
            try
            {
                string copy = _lyricCurText.Text;
                if (_lyricTransText != null && _lyricTransText.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(_lyricTransText.Text))
                    copy += "\r\n" + _lyricTransText.Text;
                Clipboard.SetText(copy);
                FlashLyricToast(L10n.T("w_copied_toast"));
            }
            catch { }
        }

        private void UpdateLiveLyricFrame()
        {
            if (_lyricsCardWrapper == null || !_prefs.WidgetShowMusic || !_prefs.WidgetShowLyrics) return;

            // Hide lyrics card ONLY when actively watching a non-music video (YouTube/Bilibili/Douyin);
            // when idle with no media player open, show a clean subtle waiting line so toggling Lyrics ON always gives instant visual feedback!
            if (_lastMedia != null && _lastMedia.HasSession && !_lastMedia.IsMusicApp && _lastMedia.IsVideo)
            {
                _lyricsCardWrapper.Visibility = Visibility.Collapsed;
                return;
            }
            if (_lastMedia == null || !_lastMedia.HasSession || !_lastMedia.IsMusicApp || string.IsNullOrWhiteSpace(_lastMedia.Title))
            {
                _lyricsCardWrapper.Visibility = Visibility.Visible;
                if (_lastShownLyricIdx != -4)
                {
                    _lastShownLyricIdx = -4;
                    if (_lyricPrevText != null) _lyricPrevText.Text = "";
                    if (_lyricCurText != null) _lyricCurText.Text = "♪ " + L10n.T("w_media_waiting");
                    if (_lyricTransText != null) _lyricTransText.Visibility = Visibility.Collapsed;
                    if (_lyricRomaText != null) _lyricRomaText.Visibility = Visibility.Collapsed;
                    if (_lyricNextText != null) _lyricNextText.Text = "";
                }
                return;
            }

            // Keep real-time 220ms progress bar silky smooth via pure GPU transform (zero tearing!)
            double liveSec = _lastMedia.PositionSec;
            if (_lastMedia.HasTimeline && _lastMedia.IsPlaying)
            {
                liveSec += Math.Max(0.0, (DateTime.UtcNow - _lastMedia.TimelineUpdatedUtc).TotalSeconds);
                if (!_seekDragging && DateTime.UtcNow >= _seekHoldUntilUtc && _musicProgressFillScaleX != null && _lastMedia.DurationSec > 1.0)
                {
                    double p = Math.Max(0.0, Math.Min(1.0, liveSec / _lastMedia.DurationSec));
                    RenderMusicProgressBar(p, liveSec, _lastMedia.DurationSec);
                }
            }

            if (_activeLyrics == null || _activeLyrics.Lines == null || _activeLyrics.Lines.Count == 0)
            {
                _lyricsCardWrapper.Visibility = Visibility.Visible;
                int stateIdx = _lyricsFetchDone ? -3 : -1;
                if (_lastShownLyricIdx != stateIdx)
                {
                    _lastShownLyricIdx = stateIdx;
                    if (_lyricPrevText != null) _lyricPrevText.Text = "";
                    if (_lyricCurText != null) _lyricCurText.Text = _lyricsFetchDone ? L10n.T("w_instrumental") : "♪ …";
                    if (_lyricTransText != null) _lyricTransText.Visibility = Visibility.Collapsed;
                    if (_lyricRomaText != null) _lyricRomaText.Visibility = Visibility.Collapsed;
                    if (_lyricNextText != null) _lyricNextText.Text = "";
                }
                return;
            }

            _lyricsCardWrapper.Visibility = Visibility.Visible;
            var lines = _activeLyrics.Lines;
            double syncTime = liveSec + _lyricsOffsetSec + 0.15;

            int idx = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].TimeSec <= syncTime) idx = i;
                else break;
            }

            if (idx == _lastShownLyricIdx) return;
            bool isForwardStep = (_lastShownLyricIdx >= 0 && idx > _lastShownLyricIdx);
            bool animate = (_lastShownLyricIdx >= 0);
            _lastShownLyricIdx = idx;

            var rollEase = new QuarticEase { EasingMode = EasingMode.EaseOut };
            double dir = isForwardStep ? 1.0 : -1.0;

            if (_lyricPrevText != null)
            {
                _lyricPrevText.Text = idx > 0 ? lines[idx - 1].Text : "";
                if (animate && _lyricPrevTf != null)
                {
                    _lyricPrevTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12.0 * dir, 0.0, TimeSpan.FromMilliseconds(320)) { EasingFunction = rollEase });
                    _lyricPrevText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.75, 0.38, TimeSpan.FromMilliseconds(320)) { EasingFunction = rollEase });
                }
            }

            var cur = lines[idx];
            if (_lyricCurText != null)
                _lyricCurText.Text = cur.Text;
            if (_musicInlineLyricText != null)
            {
                string inline = cur.Text ?? "";
                if (_prefs.WidgetLyricsShowTrans && !string.IsNullOrWhiteSpace(cur.Trans))
                    inline = inline + " · " + cur.Trans;
                _musicInlineLyricText.Text = string.IsNullOrWhiteSpace(inline) ? "" : ("♪ " + inline);
                _musicInlineLyricText.Visibility = string.IsNullOrWhiteSpace(inline) ? Visibility.Collapsed : Visibility.Visible;
            }

            if (animate && _lyricCurWrap != null && _lyricCurTf != null && _lyricCurScale != null)
            {
                var dur = TimeSpan.FromMilliseconds(360);
                _lyricCurTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(15.0 * dir, 0.0, dur) { EasingFunction = rollEase });
                _lyricCurScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.955, 1.0, dur) { EasingFunction = rollEase });
                _lyricCurScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.955, 1.0, dur) { EasingFunction = rollEase });
                _lyricCurWrap.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = rollEase });
            }

            if (_lyricTransText != null)
            {
                if (_prefs.WidgetLyricsShowTrans && !string.IsNullOrWhiteSpace(cur.Trans))
                {
                    _lyricTransText.Text = cur.Trans;
                    _lyricTransText.Visibility = Visibility.Visible;
                    if (animate && _lyricTransTf != null)
                    {
                        var tDur = TimeSpan.FromMilliseconds(360);
                        var delay = TimeSpan.FromMilliseconds(45);
                        _lyricTransTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9.0 * dir, 0.0, tDur) { BeginTime = delay, EasingFunction = rollEase });
                        _lyricTransText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 0.86, tDur) { BeginTime = delay, EasingFunction = rollEase });
                    }
                }
                else
                {
                    _lyricTransText.Visibility = Visibility.Collapsed;
                }
            }

            if (_lyricRomaText != null)
            {
                if (_prefs.WidgetLyricsShowRoma && !string.IsNullOrWhiteSpace(cur.Roma))
                {
                    _lyricRomaText.Text = cur.Roma;
                    _lyricRomaText.Visibility = Visibility.Visible;
                }
                else
                {
                    _lyricRomaText.Visibility = Visibility.Collapsed;
                }
            }

            if (_lyricNextText != null)
            {
                _lyricNextText.Text = (idx + 1 < lines.Count) ? lines[idx + 1].Text : "";
                if (animate && _lyricNextTf != null)
                {
                    _lyricNextTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14.0 * dir, 0.0, TimeSpan.FromMilliseconds(380)) { EasingFunction = rollEase });
                    _lyricNextText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 0.38, TimeSpan.FromMilliseconds(380)) { EasingFunction = rollEase });
                }
            }
        }

        private static void SendMediaKey(byte vk)
        {
            Native.keybd_event(vk, 0, 0, UIntPtr.Zero);
            Native.keybd_event(vk, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private UIElement BuildCountdownModule(FontFamily dispFont, FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr, double cardW, int tier, double bottomGap)
        {
            if (tier == 0)
            {
                var compact = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                _countdownText = new TextBlock
                {
                    FontFamily = bodyFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold,
                    Foreground = subBr, TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 0, 4)
                };
                compact.Children.Add(_countdownText);

                var heroRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 7) };
                _countdownHeroNum = ThemePalette.Tabular(new TextBlock
                {
                    FontFamily = dispFont, FontSize = 26, FontWeight = FontWeights.Bold,
                    Foreground = mainBr, LineHeight = 28, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
                });
                _countdownHeroUnit = new TextBlock
                {
                    FontFamily = bodyFont, FontSize = 11, FontWeight = FontWeights.Medium,
                    Foreground = subBr, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(4, 0, 0, 2)
                };
                heroRow.Children.Add(_countdownHeroNum);
                heroRow.Children.Add(_countdownHeroUnit);
                compact.Children.Add(heroRow);

                var yTrack = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = subtleBr };
                _yearFill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Background = FrozenBrushCache.Get(Color.FromRgb(20, 184, 166)) };
                yTrack.Child = _yearFill;
                compact.Children.Add(yTrack);

                return WrapCard(compact, true, cardW, bottomGap, true);
            }

            var sp = new StackPanel();
            _countdownText = new TextBlock { FontFamily = bodyFont, FontSize = (tier == 2) ? 14 : 12.5, FontWeight = FontWeights.SemiBold, Foreground = mainBr, Margin = new Thickness(0, 0, 0, 10) };
            sp.Children.Add(_countdownText);

            sp.Children.Add(BuildProgressRow(L10n.T("w_day_passed"), Color.FromRgb(249, 115, 22), bodyFont, dispFont, mainBr, subBr, subtleBr, out _dayPctText, out _dayFill));
            sp.Children.Add(BuildProgressRow(L10n.T("w_month_passed"), Color.FromRgb(14, 165, 233), bodyFont, dispFont, mainBr, subBr, subtleBr, out _monthPctText, out _monthFill));
            sp.Children.Add(BuildProgressRow(L10n.T("w_year_passed"), Color.FromRgb(20, 184, 166), bodyFont, dispFont, mainBr, subBr, subtleBr, out _yearPctText, out _yearFill));

            if (tier == 2)
            {
                _countdownDetailText = ThemePalette.Tabular(new TextBlock
                {
                    FontFamily = bodyFont, FontSize = 11, Foreground = subBr,
                    Margin = new Thickness(0, 3, 0, 0)
                });
                sp.Children.Add(_countdownDetailText);
            }

            return WrapCard(sp, true, cardW, bottomGap, false);
        }

        private StackPanel BuildProgressRow(string label, Color barCol, FontFamily bodyFont, FontFamily dispFont, Brush mainBr, Brush subBr, Brush subtleBr, out TextBlock pctTxt, out Border fill)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 7) };
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            pctTxt = new TextBlock { FontFamily = dispFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = mainBr, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(pctTxt, Dock.Right);
            hdr.Children.Add(pctTxt);
            hdr.Children.Add(new TextBlock { Text = label, FontFamily = bodyFont, FontSize = 11, Foreground = subBr });

            var track = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = subtleBr };
            fill = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Background = FrozenBrushCache.Get(barCol) };
            track.Child = fill;

            sp.Children.Add(hdr);
            sp.Children.Add(track);
            return sp;
        }

        private UIElement BuildWeatherModule(FontFamily dispFont, FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr, double cardW, int tier, double bottomGap)
        {
            _weatherGlyphText = new TextBlock
            {
                Text = "⛅",
                FontSize = tier == 0 ? 24 : (tier == 2 ? 36 : 30),
                VerticalAlignment = VerticalAlignment.Center
            };
            _weatherTempText = ThemePalette.Tabular(new TextBlock
            {
                Text = "--°",
                FontFamily = dispFont,
                FontSize = tier == 0 ? 24 : (tier == 2 ? 38 : 30),
                FontWeight = FontWeights.SemiBold,
                Foreground = mainBr,
                VerticalAlignment = VerticalAlignment.Center
            });
            _weatherCityText = new TextBlock
            {
                Text = _prefs.WidgetWeatherAutoDetect || string.IsNullOrWhiteSpace(_prefs.WidgetWeatherCity) ? L10n.T("w_weather") : _prefs.WidgetWeatherCity,
                FontFamily = bodyFont,
                FontSize = tier == 0 ? 11 : 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = mainBr,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _weatherCondText = new TextBlock
            {
                Text = L10n.T("w_weather_loading"),
                FontFamily = bodyFont,
                FontSize = tier == 0 ? 10 : 11,
                Foreground = subBr,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _weatherHlText = ThemePalette.Tabular(new TextBlock
            {
                Text = "--° / --°",
                FontFamily = bodyFont,
                FontSize = tier == 0 ? 10 : 11,
                Foreground = subBr
            });

            if (tier == 0)
            {
                var st = new StackPanel { Cursor = Cursors.Hand };
                var top = new DockPanel();
                DockPanel.SetDock(_weatherGlyphText, Dock.Right);
                top.Children.Add(_weatherGlyphText);
                top.Children.Add(_weatherTempText);
                _weatherCityText.Margin = new Thickness(0, 4, 0, 0);
                var subRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
                DockPanel.SetDock(_weatherHlText, Dock.Right);
                subRow.Children.Add(_weatherHlText);
                subRow.Children.Add(_weatherCondText);
                st.Children.Add(top);
                st.Children.Add(_weatherCityText);
                st.Children.Add(subRow);
                st.MouseLeftButtonUp += (s, e) => { e.Handled = true; RefreshWeatherAsync(true); };
                return WrapCard(st, true, cardW, bottomGap, true);
            }

            if (tier == 1)
            {
                var dp = new DockPanel { Cursor = Cursors.Hand };
                var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 138 };
                _weatherCityText.HorizontalAlignment = HorizontalAlignment.Right;
                _weatherHlText.HorizontalAlignment = HorizontalAlignment.Right;
                _weatherHlText.Margin = new Thickness(0, 3, 0, 0);
                _weatherHumText = new TextBlock { Text = "", FontFamily = bodyFont, FontSize = 10, Foreground = subBr, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) };
                right.Children.Add(_weatherCityText);
                right.Children.Add(_weatherHlText);
                right.Children.Add(_weatherHumText);
                DockPanel.SetDock(right, Dock.Right);

                var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                _weatherGlyphText.Margin = new Thickness(0, 0, 10, 0);
                var tCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                tCol.Children.Add(_weatherTempText);
                tCol.Children.Add(_weatherCondText);
                left.Children.Add(_weatherGlyphText);
                left.Children.Add(tCol);

                dp.Children.Add(right);
                dp.Children.Add(left);
                dp.MouseLeftButtonUp += (s, e) => { e.Handled = true; RefreshWeatherAsync(true); };
                return WrapCard(dp, true, cardW, bottomGap, false);
            }

            // L-tier Studio Weather Card with 3 live telemetry metric pills (Feels Like / Humidity / Wind)
            var root = new StackPanel();
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var refBtn = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(7),
                Background = subtleBr, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "\uE72C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 10.5, Foreground = subBr, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            refBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            refBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; RefreshWeatherAsync(true); };
            DockPanel.SetDock(refBtn, Dock.Right);

            var locRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            locRow.Children.Add(new TextBlock
            {
                Text = "\uE707", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 11.5, Foreground = subBr, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0)
            });
            locRow.Children.Add(_weatherCityText);
            hdr.Children.Add(refBtn);
            hdr.Children.Add(locRow);
            root.Children.Add(hdr);

            var hero = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var rightMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            _weatherCondText.FontSize = 12.5;
            _weatherCondText.FontWeight = FontWeights.SemiBold;
            _weatherCondText.Foreground = mainBr;
            _weatherCondText.HorizontalAlignment = HorizontalAlignment.Right;
            _weatherHlText.HorizontalAlignment = HorizontalAlignment.Right;
            _weatherHlText.Margin = new Thickness(0, 3, 0, 0);
            rightMeta.Children.Add(_weatherCondText);
            rightMeta.Children.Add(_weatherHlText);
            DockPanel.SetDock(rightMeta, Dock.Right);

            var heroLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _weatherGlyphText.Margin = new Thickness(0, 0, 10, 0);
            heroLeft.Children.Add(_weatherGlyphText);
            heroLeft.Children.Add(_weatherTempText);
            hero.Children.Add(rightMeta);
            hero.Children.Add(heroLeft);
            root.Children.Add(hero);

            var pills = new UniformGrid { Rows = 1, Columns = 3 };
            _weatherFeelsText = ThemePalette.Tabular(new TextBlock { Text = "--°", FontFamily = dispFont, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = mainBr, HorizontalAlignment = HorizontalAlignment.Center });
            _weatherHumText = ThemePalette.Tabular(new TextBlock { Text = "--%", FontFamily = dispFont, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = mainBr, HorizontalAlignment = HorizontalAlignment.Center });
            _weatherWindText = ThemePalette.Tabular(new TextBlock { Text = "--", FontFamily = dispFont, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = mainBr, HorizontalAlignment = HorizontalAlignment.Center });

            Func<string, TextBlock, Border> makeMetric = (lbl, val) => new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6, 6, 6, 6),
                Margin = new Thickness(3, 0, 3, 0),
                Background = subtleBr,
                Child = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = lbl, FontFamily = bodyFont, FontSize = 9.8, Foreground = subBr, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) },
                        val
                    }
                }
            };
            pills.Children.Add(makeMetric(L10n.T("w_weather_feels"), _weatherFeelsText));
            pills.Children.Add(makeMetric(L10n.T("w_weather_hum"), _weatherHumText));
            pills.Children.Add(makeMetric(L10n.T("w_weather_wind"), _weatherWindText));
            root.Children.Add(pills);

            return WrapCard(root, true, cardW, bottomGap, false);
        }

        private void RefreshWeatherAsync(bool forceRefresh)
        {
            if (_weatherTempText == null) return;
            _lastWeatherRefreshUtc = DateTime.UtcNow;
            int reqSeq = ++_weatherReqSeq;
            bool auto = _prefs.WidgetWeatherAutoDetect;
            string city = _prefs.WidgetWeatherCity ?? "";
            WeatherService.FetchAsync(auto, city, forceRefresh, data =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closing || _weatherTempText == null || reqSeq != _weatherReqSeq) return;
                    if (data == null || !data.Ok)
                    {
                        bool unsetCity = !auto && string.IsNullOrWhiteSpace(city);
                        if (_weatherCondText != null)
                        {
                            _weatherCondText.Text = unsetCity
                                ? L10n.T("w_weather_need_city")
                                : L10n.T("w_weather_err");
                        }
                        if (unsetCity)
                        {
                            if (_weatherCityText != null) _weatherCityText.Text = L10n.T("w_weather");
                            if (_weatherTempText != null) _weatherTempText.Text = "--°";
                            if (_weatherHlText != null) _weatherHlText.Text = "";
                            if (_weatherFeelsText != null) _weatherFeelsText.Text = "--°";
                            if (_weatherHumText != null) _weatherHumText.Text = (_weatherFeelsText != null) ? "--%" : "";
                            if (_weatherWindText != null) _weatherWindText.Text = "--";
                        }
                        return;
                    }
                    if (_weatherCityText != null) _weatherCityText.Text = data.City;
                    if (_weatherTempText != null) _weatherTempText.Text = data.TempC + "°";
                    if (_weatherGlyphText != null) _weatherGlyphText.Text = data.Glyph;
                    if (_weatherCondText != null) _weatherCondText.Text = data.Condition;
                    if (_weatherHlText != null) _weatherHlText.Text = string.Format("H {0}° · L {1}°", data.HighC, data.LowC);
                    if (_weatherFeelsText != null) _weatherFeelsText.Text = data.FeelsLikeC + "°";
                    if (_weatherHumText != null)
                        _weatherHumText.Text = (_weatherFeelsText != null) ? (data.Humidity + "%") : (L10n.T("w_weather_hum") + " " + data.Humidity + "%");
                    if (_weatherWindText != null) _weatherWindText.Text = data.WindKmh + " km/h";
                }));
            });
        }

        private UIElement BuildStatsModule(FontFamily dispFont, FontFamily bodyFont, Brush mainBr, Brush subBr, Brush subtleBr, double cardW, int tier, double bottomGap)
        {
            if (tier == 0)
            {
                // Stacked 3-row compact telemetry tile (CPU + MEM + GPU) designed for S-tier!
                var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                _cpuText = ThemePalette.Tabular(new TextBlock { FontFamily = dispFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = mainBr });
                _memText = ThemePalette.Tabular(new TextBlock { FontFamily = dispFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = mainBr });
                _diskText = ThemePalette.Tabular(new TextBlock { FontFamily = dispFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = mainBr });

                Func<string, Color, TextBlock, ScaleTransform, StackPanel> buildRow = (lbl, col, valTxt, scTf) =>
                {
                    var wrap = new StackPanel { Margin = new Thickness(0, 0, 0, 5.5) };
                    var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 2.5) };
                    DockPanel.SetDock(valTxt, Dock.Right);
                    hdr.Children.Add(valTxt);
                    var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    left.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = FrozenBrushCache.Get(col), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
                    left.Children.Add(new TextBlock { Text = lbl, FontFamily = bodyFont, FontSize = 10, Foreground = subBr });
                    hdr.Children.Add(left);

                    var tr = new Grid { Height = 3.5 };
                    tr.Children.Add(new Border { Height = 3.5, CornerRadius = new CornerRadius(1.75), Background = subtleBr });
                    tr.Children.Add(new Border
                    {
                        Height = 3.5, CornerRadius = new CornerRadius(1.75),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        Background = FrozenBrushCache.Get(col),
                        RenderTransformOrigin = new Point(0, 0.5),
                        RenderTransform = scTf
                    });
                    wrap.Children.Add(hdr);
                    wrap.Children.Add(tr);
                    return wrap;
                };

                _cpuBarScale = new ScaleTransform(0.0, 1.0);
                _memBarScale = new ScaleTransform(0.0, 1.0);
                _diskBarScale = new ScaleTransform(0.0, 1.0);
                var cpuRow = buildRow("CPU", Color.FromRgb(249, 115, 22), _cpuText, _cpuBarScale);
                cpuRow.Cursor = Cursors.Hand;
                cpuRow.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                cpuRow.MouseLeftButtonUp += (s, e) => { e.Handled = true; try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { } };
                var memRow = buildRow(L10n.T("w_mem"), Color.FromRgb(14, 165, 233), _memText, _memBarScale);
                var gpuRow = buildRow(L10n.T("w_gpu"), Color.FromRgb(139, 92, 246), _diskText, _diskBarScale);
                gpuRow.Margin = new Thickness(0);
                gpuRow.Cursor = Cursors.Hand;
                gpuRow.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                gpuRow.MouseLeftButtonUp += (s, e) => { e.Handled = true; try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { } };

                st.Children.Add(cpuRow);
                st.Children.Add(memRow);
                st.Children.Add(gpuRow);
                return WrapCard(st, true, cardW, bottomGap, true);
            }

            var row = new UniformGrid { Rows = 1, Columns = 3 };
            _cpuText = ThemePalette.Tabular(new TextBlock { FontFamily = dispFont, FontSize = tier == 2 ? 13.5 : 12, FontWeight = FontWeights.SemiBold, Foreground = mainBr });
            _memText = ThemePalette.Tabular(new TextBlock { FontFamily = dispFont, FontSize = tier == 2 ? 13.5 : 12, FontWeight = FontWeights.SemiBold, Foreground = mainBr });
            _diskText = ThemePalette.Tabular(new TextBlock { FontFamily = dispFont, FontSize = tier == 2 ? 13.5 : 12, FontWeight = FontWeights.SemiBold, Foreground = mainBr });

            row.Children.Add(BuildStatChip("CPU", Color.FromRgb(249, 115, 22), _cpuText, bodyFont, subBr, subtleBr, tier == 2, out _cpuBarScale, () => { try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { } }));
            row.Children.Add(BuildStatChip(L10n.T("w_mem"), Color.FromRgb(14, 165, 233), _memText, bodyFont, subBr, subtleBr, tier == 2, out _memBarScale, null));
            row.Children.Add(BuildStatChip(L10n.T("w_gpu"), Color.FromRgb(139, 92, 246), _diskText, bodyFont, subBr, subtleBr, tier == 2, out _diskBarScale, () => { try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { } }));

            return WrapCard(row, true, cardW, bottomGap, false);
        }

        private StackPanel BuildStatChip(string lbl, Color dotCol, TextBlock valTxt, FontFamily bodyFont, Brush subBr, Brush subtleBr, bool showBar, out ScaleTransform barScale, Action onClick)
        {
            barScale = null;
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), Cursor = onClick != null ? Cursors.Hand : Cursors.Arrow };
            var top = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) };
            top.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = FrozenBrushCache.Get(dotCol), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            top.Children.Add(new TextBlock { Text = lbl, FontFamily = bodyFont, FontSize = 10.5, Foreground = subBr });
            valTxt.HorizontalAlignment = HorizontalAlignment.Center;
            sp.Children.Add(top);
            sp.Children.Add(valTxt);
            if (showBar)
            {
                barScale = new ScaleTransform(0.0, 1.0);
                var tr = new Grid { Width = 86, Height = 4, Margin = new Thickness(0, 5, 0, 0) };
                tr.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = subtleBr });
                tr.Children.Add(new Border
                {
                    Height = 4, CornerRadius = new CornerRadius(2),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Background = FrozenBrushCache.Get(dotCol),
                    RenderTransformOrigin = new Point(0, 0.5),
                    RenderTransform = barScale
                });
                sp.Children.Add(tr);
            }
            if (onClick != null)
            {
                sp.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                sp.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            }
            return sp;
        }

        private Border BuildMiniChip(string text, Brush bg, Brush fg, Action onClick)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(4, 0, 0, 0),
                Background = bg, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 10.5, Foreground = fg, VerticalAlignment = VerticalAlignment.Center }
            };
            b.MouseEnter += (s, e) => b.Opacity = 0.78;
            b.MouseLeave += (s, e) => b.Opacity = 1.0;
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return b;
        }

        private static ulong ToUInt64(Native.FILETIME ft) { return ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime; }

        private void UpdateLiveTick()
        {
            DateTime now = DateTime.Now;
            if (_greetText != null)
            {
                var qs = L10n.GetDailyQuotes();
                _greetText.Text = (_quoteIdx >= 0 && _quoteIdx < qs.Length)
                    ? ("✦ " + qs[_quoteIdx])
                    : string.Format("{0} · {1}", L10n.GetGreeting(now.Hour), now.Year);
            }
            if (_timeText != null) _timeText.Text = now.ToString("HH:mm");
            if (_secText != null) _secText.Text = now.ToString("ss");
            if (_flipHour != null) _flipHour.Text = now.ToString("HH");
            if (_flipMin != null) _flipMin.Text = now.ToString("mm");
            if (_dateText != null)
            {
                _dateText.Text = ChineseCalendarEngine.FormatSolarDate(now, _prefs.WidgetDateFormat);
                var dayInfo = ChineseCalendarEngine.GetDayInfo(now);

                if (_festivalBadgeWrap != null && _festivalBadgeText != null)
                {
                    string badgeLabel = _prefs.WidgetShowFestivals ? (dayInfo.Festival ?? dayInfo.SolarTerm) : null;
                    if (!string.IsNullOrEmpty(badgeLabel))
                    {
                        bool isTermOnly = string.IsNullOrEmpty(dayInfo.Festival) && !string.IsNullOrEmpty(dayInfo.SolarTerm);
                        Color accentC = isTermOnly ? Color.FromRgb(13, 148, 136) : Color.FromRgb(234, 88, 12);
                        _festivalBadgeText.Text = badgeLabel;
                        _festivalBadgeText.Foreground = FrozenBrushCache.Get(accentC);
                        _festivalBadgeWrap.Background = FrozenBrushCache.Get(Color.FromArgb(28, accentC.R, accentC.G, accentC.B));
                        _festivalBadgeWrap.BorderBrush = FrozenBrushCache.Get(Color.FromArgb(58, accentC.R, accentC.G, accentC.B));
                        _festivalBadgeWrap.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        _festivalBadgeWrap.Visibility = Visibility.Collapsed;
                    }
                }

                if (_lunarDateText != null)
                {
                    bool compactClock = (_prefs.WidgetClockStyle == "analog");
                    var subParts = new List<string>();
                    if (L10n.SupportsLunar && _prefs.WidgetShowLunar && !string.IsNullOrEmpty(dayInfo.LunarShort))
                    {
                        string lPre = L10n.T("lunar_prefix");
                        if (compactClock && _prefs.WidgetShowNextFestival)
                            subParts.Add(lPre + dayInfo.LunarShort);
                        else
                            subParts.Add(lPre + dayInfo.LunarShort + (string.IsNullOrEmpty(dayInfo.GanZhiYear) ? "" : (" · " + dayInfo.GanZhiYear + dayInfo.Zodiac + L10n.T("year_suffix"))));
                    }
                    if (_prefs.WidgetShowNextFestival)
                    {
                        var nextF = ChineseCalendarEngine.FindNextMajorFestival(now, 95);
                        if (nextF != null)
                            subParts.Add(L10n.FormatNextFestivalCountdown(nextF.Item1, nextF.Item2));
                    }
                    if (subParts.Count > 0)
                    {
                        _lunarDateText.Text = string.Join(" · ", subParts);
                        _lunarDateText.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        _lunarDateText.Visibility = Visibility.Collapsed;
                    }
                }
            }

            if (_analogHourRot != null)
            {
                _analogHourRot.Angle = ((now.Hour % 12) + now.Minute / 60.0) * 30.0;
                _analogMinRot.Angle = (now.Minute + now.Second / 60.0) * 6.0;
                _analogSecRot.Angle = now.Second * 6.0;
            }

            if (_pomoRunning)
            {
                if (_pomoRemainSec > 0) _pomoRemainSec--;
                else { _pomoRunning = false; System.Media.SystemSounds.Asterisk.Play(); }
                SyncPomodoroUI();
            }

            if (_clockDayBarScale != null && _clockDayBarPct != null)
            {
                double dp = Math.Max(0.0, Math.Min(1.0, (now.Hour * 60 + now.Minute) / 1440.0));
                _clockDayBarScale.ScaleX = dp;
                _clockDayBarPct.Text = Math.Round(dp * 100) + "%";
            }

            if (_countdownText != null)
            {
                DateTime targetDate;
                if (!DateTime.TryParse(_prefs.CountdownDate, out targetDate))
                    targetDate = new DateTime(now.Year + 1, 1, 1);
                int daysLeft = (int)Math.Ceiling((targetDate.Date - now.Date).TotalDays);
                string title = string.IsNullOrWhiteSpace(_prefs.CountdownTitle) ? L10n.T("w_cd_default_title") : _prefs.CountdownTitle;
                if (_countdownHeroNum != null && _countdownHeroUnit != null)
                {
                    _countdownText.Text = title;
                    _countdownHeroNum.Text = Math.Abs(daysLeft).ToString();
                    _countdownHeroUnit.Text = daysLeft > 0 ? "d" : (daysLeft == 0 ? "★" : "d+");
                }
                else
                {
                    _countdownText.Text = daysLeft > 0
                        ? L10n.F("w_cd_future", title, daysLeft)
                        : (daysLeft == 0 ? L10n.F("w_cd_today", title) : L10n.F("w_cd_past", title, -daysLeft));
                }

                double dayP = (now.Hour * 60 + now.Minute) / 1440.0;
                double monP = (double)now.Day / DateTime.DaysInMonth(now.Year, now.Month);
                double yrP = (double)now.DayOfYear / (DateTime.IsLeapYear(now.Year) ? 366.0 : 365.0);
                if (_dayPctText != null) { _dayPctText.Text = Math.Round(dayP * 100) + "%"; _dayFill.Width = Math.Round(_innerBarW * dayP); }
                if (_monthPctText != null) { _monthPctText.Text = Math.Round(monP * 100) + "%"; _monthFill.Width = Math.Round(_innerBarW * monP); }
                if (_yearFill != null)
                {
                    if (_yearPctText != null) _yearPctText.Text = Math.Round(yrP * 100) + "%";
                    _yearFill.Width = Math.Round(_innerBarW * yrP);
                }
                if (_countdownDetailText != null)
                {
                    double hrsLeft = Math.Max(0.0, (targetDate.Date - now).TotalHours);
                    _countdownDetailText.Text = string.Format("{0:yyyy-MM-dd}  ·  ≈ {1:N0} h", targetDate, hrsLeft);
                }
            }

            _liveTickCount++;
            if (_musicCardWrapper != null || _lyricsCardWrapper != null)
            {
                bool activeMedia = _lastMedia != null && _lastMedia.HasSession && _lastMedia.IsPlaying;
                if (_musicCardWrapper != null && activeMedia && !_seekDragging && _lastMedia.HasTimeline && _lastMedia.DurationSec > 1.0 && DateTime.UtcNow >= _seekHoldUntilUtc)
                {
                    double dt = _lastMedia.TimelineUpdatedUtc != DateTime.MinValue ? (DateTime.UtcNow - _lastMedia.TimelineUpdatedUtc).TotalSeconds : 0.0;
                    if (dt < 0 || dt > 30.0) dt = 0.0;
                    double livePos = Math.Min(_lastMedia.DurationSec, _lastMedia.PositionSec + dt);
                    RenderMusicProgressBar(livePos / _lastMedia.DurationSec, livePos, _lastMedia.DurationSec);
                }
                if (activeMedia || (_liveTickCount % 2 == 0))
                    PollMediaAsync();
                if (_musicCardWrapper != null && _liveTickCount % 2 == 0)
                    RefreshVolumeUI();
            }

            if (_weatherTempText != null && (DateTime.UtcNow - _lastWeatherRefreshUtc).TotalMinutes >= 15)
                RefreshWeatherAsync(false);

            if (_cpuText != null)
            {
                try
                {
                    Native.FILETIME iF, kF, uF;
                    int cpu = 0;
                    if (Native.GetSystemTimes(out iF, out kF, out uF))
                    {
                        ulong i = ToUInt64(iF), k = ToUInt64(kF), u = ToUInt64(uF);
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
                    double usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / 1073741824.0;

                    _cpuText.Text = cpu + "%";
                    _memText.Text = string.Format("{0:0.0} GB", usedGb);
                    if (_cpuBarScale != null) _cpuBarScale.ScaleX = Math.Max(0.02, Math.Min(1.0, cpu / 100.0));
                    if (_memBarScale != null) _memBarScale.ScaleX = Math.Max(0.02, Math.Min(1.0, mem.dwMemoryLoad / 100.0));

                    int gpuPct = GpuUsageSampler.GetCachedPercent();
                    if (_diskText != null) _diskText.Text = gpuPct >= 0 ? (gpuPct + "%") : "--%";
                    if (_diskBarScale != null) _diskBarScale.ScaleX = gpuPct >= 0 ? Math.Max(0.02, Math.Min(1.0, gpuPct / 100.0)) : 0.02;
                    GpuUsageSampler.TriggerSampleAsync(freshGpu =>
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_closing) return;
                            if (_diskText != null) _diskText.Text = freshGpu + "%";
                            if (_diskBarScale != null) _diskBarScale.ScaleX = Math.Max(0.02, Math.Min(1.0, freshGpu / 100.0));
                        }));
                    });
                }
                catch { }
            }
        }
    }
}
