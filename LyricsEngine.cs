using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace LucDockApp
{
    public class LyricLine
    {
        public double TimeSec { get; set; }
        public string Text { get; set; }
        public string Trans { get; set; }
        public string Roma { get; set; }
    }

    public class SongLyrics
    {
        public string Key { get; set; }
        public string Source { get; set; }
        public bool HasTrans { get; set; }
        public bool HasRoma { get; set; }
        public List<LyricLine> Lines { get; set; }
    }

    internal static class LyricsEngine
    {
        private const int MaxMemCacheEntries = 256;
        private static readonly object _cacheLock = new object();
        private static readonly Dictionary<string, SongLyrics> _memCache = new Dictionary<string, SongLyrics>(StringComparer.OrdinalIgnoreCase);

        private static void StoreMemCache(string key, string localKey, SongLyrics val)
        {
            if (val == null || string.IsNullOrEmpty(key)) return;
            lock (_cacheLock)
            {
                if (_memCache.Count >= MaxMemCacheEntries)
                    _memCache.Clear();
                _memCache[key] = val;
                if (!string.IsNullOrEmpty(localKey))
                    _memCache[localKey] = val;
            }
        }
        private static readonly Regex _timeTagRx = new Regex(@"\[(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?\]", RegexOptions.Compiled);
        private static readonly Regex _audioExtRx = new Regex(@"\.(?:flac|mp3|wav|m4a|ogg|opus|aac|ape|wma|dsf|alac)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex _parenRx = new Regex(@"[\(\（\[【](.*?)[\)\）\]】]", RegexOptions.Compiled);
        private static readonly Regex _prefixRx = new Regex(@"^(合唱|纯音乐|伴奏|Live|翻唱|Cover)\s+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex _trackLeadRx = new Regex(@"^\s*\d{1,3}\s*[\-\._\s]+\s*", RegexOptions.Compiled);
        private static readonly Regex _trailIdRx = new Regex(@"[\-_]\d{5,12}$", RegexOptions.Compiled);
        private static readonly Regex _cvPrefixRx = new Regex(@"^(?:cv|c\.v\.|vo|feat|ft)[\s:\.：]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex _punctRx = new Regex(@"[\s\-_·•・\.\,\!\?\'\""\(\)\（\）\[\]【】《》<>/:：;；&＆\+~～]+", RegexOptions.Compiled);
        private static readonly Regex _variantRx = new Regex(
            @"(?:(?<![a-z0-9])dj(?![a-z0-9])|(?<![a-z0-9])remix(?![a-z0-9])|(?<![a-z0-9])live(?![a-z0-9])|现场版?|演唱会|音乐节|伴奏|纯音乐|无人声|(?<![a-z0-9])instrumental(?![a-z0-9])|(?<![a-z0-9])karaoke(?![a-z0-9])|(?<![a-z0-9])off\s*vocal(?![a-z0-9])|加速版?|降调版?|升调版?|变速|(?<![a-z0-9])speed\s*up(?![a-z0-9])|(?<![a-z0-9])slowed(?![a-z0-9])|(?<![a-z0-9])nightcore(?![a-z0-9])|0\.\d+x|1\.\d+x|钢琴版|吉他版|八音盒|翻唱|(?<![a-z0-9])cover(?![a-z0-9])|片段|铃声|串烧|(?<![a-z0-9])mashup(?![a-z0-9])|电音版|唢呐版|戏腔版|女声版|男声版)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex _coverHintRx = new Regex(@"(?:翻唱|(?<![a-z0-9])cover(?![a-z0-9]))", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex _multiSpaceRx = new Regex(@"\s+", RegexOptions.Compiled);
        private static bool _tlsInit;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int LCMapStringEx(string lpLocaleName, uint dwMapFlags, string lpSrcStr, int cchSrc, StringBuilder lpDestStr, int cchDest, IntPtr lpVersionInformation, IntPtr lpReserved, IntPtr sortHandle);

        private const uint LCMAP_SIMPLIFIED_CHINESE = 0x02000000;

        private static string ToSimplifiedCjk(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try
            {
                int len = LCMapStringEx("zh-CN", LCMAP_SIMPLIFIED_CHINESE, s, s.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (len > 0)
                {
                    var sb = new StringBuilder(len + 2);
                    int r = LCMapStringEx("zh-CN", LCMAP_SIMPLIFIED_CHINESE, s, s.Length, sb, sb.Capacity, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    if (r > 0) return sb.ToString(0, r);
                }
            }
            catch { }
            return s;
        }

        private static void EnsureTls()
        {
            if (_tlsInit) return;
            _tlsInit = true;
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
                if (ServicePointManager.DefaultConnectionLimit < 16) ServicePointManager.DefaultConnectionLimit = 16;
                ServicePointManager.Expect100Continue = false;
            }
            catch { }
        }

        private const int MaxDiskCacheFiles = 400;
        private const int TrimDiskCacheTarget = 300;
        private static int _diskWriteCounter;
        private static int _diskPruneInFlight;

        private static void MaybePruneDiskCache()
        {
            int c = Interlocked.Increment(ref _diskWriteCounter);
            if (c != 1 && (c % 25) != 0) return;
            if (Interlocked.CompareExchange(ref _diskPruneInFlight, 1, 0) != 0) return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lyrics_cache");
                    if (!Directory.Exists(dir)) return;
                    var di = new DirectoryInfo(dir);
                    var files = di.GetFiles();
                    if (files.Length <= MaxDiskCacheFiles) return;
                    Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                    for (int i = TrimDiskCacheTarget; i < files.Length; i++)
                    {
                        try { files[i].Delete(); } catch { }
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _diskPruneInFlight, 0); }
            });
        }

        private static string GetCachePath(string key)
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lyrics_cache");
            try { Directory.CreateDirectory(dir); } catch { }
            ulong h = 14695981039346656037UL;
            string s = (key ?? "").ToLowerInvariant();
            for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
            // v4 cache prefix: supports offline local matching + CJK Simplified normalization!
            return Path.Combine(dir, string.Format("lrc4_{0:x16}.json", h));
        }

        public static string CleanTitle(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            // Strip audio file extension via regex (NEVER Path.GetExtension, which throws ArgumentException on quotes/symbols!)
            s = _audioExtRx.Replace(s, "").Trim();
            s = _trailIdRx.Replace(s, "").Trim();
            s = _trackLeadRx.Replace(s, "").Trim();
            s = _parenRx.Replace(s, " ").Trim();
            s = _prefixRx.Replace(s, "").Trim();
            return string.IsNullOrWhiteSpace(s) ? raw.Trim() : _multiSpaceRx.Replace(s, " ");
        }

        private static bool IsRemixOrVariantText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return _variantRx.IsMatch(text);
        }

        private static bool IsPlaceholderLyrics(SongLyrics lrc)
        {
            if (lrc == null || lrc.Lines == null || lrc.Lines.Count == 0) return true;
            if (lrc.Lines.Count > 3) return false;
            string joined = string.Join(" ", lrc.Lines.Select(l => l.Text ?? "").ToArray());
            return joined.IndexOf("纯音乐", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   joined.IndexOf("没有填词", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   joined.IndexOf("暂无歌词", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   joined.IndexOf("请欣赏", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   joined.IndexOf("Instrumental", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string CleanArtist(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = _parenRx.Replace(raw, " ").Trim();
            var parts = s.Split(new[] { '/', ',', '&', '＆', '、', ';', '；', '×' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0) s = parts[0].Trim();
            s = _cvPrefixRx.Replace(s, "").Trim();
            return _multiSpaceRx.Replace(s, " ");
        }

        private static string Norm(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            string simp = ToSimplifiedCjk(s.Trim().ToLowerInvariant());
            return _punctRx.Replace(simp, "");
        }

        // Extract ALL artist alias tokens (both outside & inside parens, stripping CV:/feat. prefixes!)
        private static List<string> ExtractArtistTokens(string rawArtist)
        {
            var tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(rawArtist)) return tokens;

            foreach (Match m in _parenRx.Matches(rawArtist))
            {
                string inner = m.Groups[1].Value;
                AddSplitTokens(tokens, inner);
            }
            string outer = _parenRx.Replace(rawArtist, "/");
            AddSplitTokens(tokens, outer);
            return tokens.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void AddSplitTokens(List<string> dst, string src)
        {
            if (string.IsNullOrWhiteSpace(src)) return;
            var parts = src.Split(new[] { '/', ',', '、', '&', '＆', ';', '；', '×' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in parts)
            {
                string stripped = _cvPrefixRx.Replace(p.Trim(), "").Trim();
                string n = Norm(stripped);
                if (!string.IsNullOrEmpty(n)) dst.Add(n);
            }
        }

        // Strict multi-dimensional song matcher: verifies Title + Artist + Album + Duration!
        // allowDurationOnlyArtistFallback = true ONLY for fallback pass when artist is complex CV credits
        // AND both exact title AND tight duration match (±8s) are satisfied!
        private static int ScoreCandidate(
            string targetRawTitle, string targetCleanTitle, List<string> targetArtistTokens, string targetAlbum, double targetDurSec,
            string candTitle, List<string> candArtists, string candAlbum, double candDurSec,
            bool allowDurationOnlyArtistFallback = false)
        {
            string tRawN = Norm(targetRawTitle);
            string tCleanN = Norm(targetCleanTitle);
            string cRawN = Norm(candTitle);
            string cCleanN = Norm(CleanTitle(candTitle));

            if (string.IsNullOrEmpty(cRawN)) return -1000;

            // 0. HARD REJECT DJ / Remix / Live / Speed-Up / Instrumental / Cover variants when target is an original track!
            bool targetIsVariant = IsRemixOrVariantText(targetRawTitle) || IsRemixOrVariantText(targetAlbum);
            bool candIsVariant = IsRemixOrVariantText(candTitle) || IsRemixOrVariantText(candAlbum);
            if (!targetIsVariant && candIsVariant) return -1000;

            // 1. STRICT TITLE CHECK (Mandatory! Exact raw title gets top bonus over parenthesized edits)
            int titleScore = -1000;
            bool exactRaw = (cRawN == tRawN);
            bool exactTitle = (exactRaw || cCleanN == tCleanN || cRawN == tCleanN || cCleanN == tRawN);
            if (exactRaw)
            {
                titleScore = 135;
            }
            else if (exactTitle)
            {
                titleScore = 100;
            }
            else if (!string.IsNullOrEmpty(tCleanN) && !string.IsNullOrEmpty(cCleanN) &&
                     (cCleanN.Contains(tCleanN) || tCleanN.Contains(cCleanN)))
            {
                double ratio = (double)Math.Min(cCleanN.Length, tCleanN.Length) / Math.Max(cCleanN.Length, tCleanN.Length);
                if (ratio >= 0.48) titleScore = 65;
            }
            if (titleScore < 0) return -1000; // Reject unrelated title immediately!

            // 2. STRICT ARTIST CHECK (Mandatory whenever target artist is known!)
            int artistScore = 0;
            if (targetArtistTokens != null && targetArtistTokens.Count > 0)
            {
                var candTokens = new List<string>();
                if (candArtists != null)
                {
                    foreach (var ca in candArtists)
                    {
                        foreach (var ct in ExtractArtistTokens(ca))
                            candTokens.Add(ct);
                    }
                }

                bool exactArt = false;
                bool partialArt = false;
                foreach (var tt in targetArtistTokens)
                {
                    foreach (var ct in candTokens)
                    {
                        if (tt == ct) { exactArt = true; break; }
                        if (tt.Length >= 2 && ct.Length >= 2 && (ct.Contains(tt) || tt.Contains(ct)))
                            partialArt = true;
                    }
                    if (exactArt) break;
                }

                if (exactArt) artistScore = 120;
                else if (partialArt) artistScore = 80;
                else if (allowDurationOnlyArtistFallback && exactTitle && targetDurSec > 20.0 && candDurSec > 20.0 && Math.Abs(targetDurSec - candDurSec) <= 8.0)
                    artistScore = 15; // Tight duration + exact title fallback for anime CV/unit mismatches
                else
                    return -1000; // HARD REJECT: different artist with same song name!
            }

            // 3. ALBUM MATCH BONUS
            int albumScore = 0;
            string tAlbN = Norm(targetAlbum);
            string cAlbN = Norm(candAlbum);
            if (!string.IsNullOrEmpty(tAlbN) && !string.IsNullOrEmpty(cAlbN))
            {
                if (tAlbN == cAlbN) albumScore = 55;
                else if (tAlbN.Length >= 3 && cAlbN.Length >= 3 && (tAlbN.Contains(cAlbN) || cAlbN.Contains(tAlbN))) albumScore = 35;
            }

            // 4. DURATION MATCH CHECK
            int durScore = 0;
            if (targetDurSec > 15.0 && candDurSec > 15.0)
            {
                double diff = Math.Abs(targetDurSec - candDurSec);
                if (diff <= 4.0) durScore = 50;
                else if (diff <= 10.0) durScore = 25;
                else if (diff <= 20.0) durScore = 0;
                else if (diff <= 35.0) durScore = -40;
                else return -1000; // Way different song length -> reject wrong track!
            }

            return titleScore + artistScore + albumScore + durScore;
        }

        private static string ReadTextAutoEncoding(string path)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0) return "";
                if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                    return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
                if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                    return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
                if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                    return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

                // Try strict UTF-8 first
                try
                {
                    var utf8Strict = new UTF8Encoding(false, true);
                    return utf8Strict.GetString(bytes);
                }
                catch { }

                // Fallback to GB18030 / system ANSI (covers common local Chinese/Japanese LRC files)
                try { return Encoding.GetEncoding(54936).GetString(bytes); } catch { }
                return Encoding.Default.GetString(bytes);
            }
            catch { return ""; }
        }

        private static SongLyrics BuildLocalLrcLyrics(string origRaw, string transRaw, string sourceLabel)
        {
            if (string.IsNullOrWhiteSpace(origRaw)) return null;
            if (!string.IsNullOrWhiteSpace(transRaw))
                return BuildSongLyrics(sourceLabel, origRaw, transRaw, "");

            // Auto-detect bilingual single-file LRC (two consecutive entries sharing identical timestamp!)
            var rawParsed = ParseLrc(origRaw);
            if (rawParsed.Count == 0) return null;

            var merged = new List<LyricLine>();
            bool hasTrans = false;
            for (int i = 0; i < rawParsed.Count; i++)
            {
                var cur = rawParsed[i];
                if (merged.Count > 0 && Math.Abs(merged[merged.Count - 1].TimeSec - cur.TimeSec) <= 0.08 && string.IsNullOrEmpty(merged[merged.Count - 1].Trans))
                {
                    merged[merged.Count - 1].Trans = cur.Text;
                    hasTrans = true;
                }
                else
                {
                    merged.Add(cur);
                }
            }
            return new SongLyrics
            {
                Source = sourceLabel,
                HasTrans = hasTrans,
                HasRoma = false,
                Lines = merged
            };
        }

        // Tier 1: 100% Offline Local Lyrics (sidecar .lrc next to audio file + embedded FLAC/MP3 lyrics!)
        public static SongLyrics TryLoadLocalLyrics(string localFilePath)
        {
            if (string.IsNullOrWhiteSpace(localFilePath) || !File.Exists(localFilePath)) return null;
            try
            {
                string dir = Path.GetDirectoryName(localFilePath) ?? "";
                string stem = Path.GetFileNameWithoutExtension(localFilePath) ?? "";

                // 1A. Sidecar .lrc next to the local audio file
                string mainLrcPath = Path.Combine(dir, stem + ".lrc");
                if (File.Exists(mainLrcPath))
                {
                    string mainRaw = ReadTextAutoEncoding(mainLrcPath);
                    string transRaw = "";
                    string zhLrc = Path.Combine(dir, stem + ".zh.lrc");
                    if (!File.Exists(zhLrc)) zhLrc = Path.Combine(dir, stem + ".trans.lrc");
                    if (File.Exists(zhLrc)) transRaw = ReadTextAutoEncoding(zhLrc);

                    var parsed = BuildLocalLrcLyrics(mainRaw, transRaw, L10n.T("lrc_src_local"));
                    if (parsed != null && parsed.Lines != null && parsed.Lines.Count > 0)
                        return parsed;
                }

                // 1B. Embedded FLAC Vorbis Comments (LYRICS / SYNCEDLYRICS / UNSYNCEDLYRICS)
                string ext = Path.GetExtension(localFilePath) ?? "";
                if (ext.Equals(".flac", StringComparison.OrdinalIgnoreCase))
                {
                    string embedded = ReadFlacEmbeddedLyrics(localFilePath);
                    if (!string.IsNullOrWhiteSpace(embedded))
                    {
                        var parsed = BuildLocalLrcLyrics(embedded, "", L10n.T("lrc_src_embed"));
                        if (parsed != null && parsed.Lines != null && parsed.Lines.Count > 0)
                            return parsed;
                    }
                }
            }
            catch { }
            return null;
        }

        private static string ReadFlacEmbeddedLyrics(string path)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                using (var br = new BinaryReader(fs))
                {
                    if (fs.Length < 12) return "";
                    byte[] magic = br.ReadBytes(4);
                    if (magic[0] != 'f' || magic[1] != 'L' || magic[2] != 'a' || magic[3] != 'C') return "";

                    bool isLast = false;
                    while (!isLast && fs.Position + 4 < fs.Length)
                    {
                        byte hdr = br.ReadByte();
                        isLast = (hdr & 0x80) != 0;
                        int btype = hdr & 0x7F;
                        byte[] lb = br.ReadBytes(3);
                        int blen = (lb[0] << 16) | (lb[1] << 8) | lb[2];
                        if (blen < 0 || fs.Position + blen > fs.Length) break;

                        if (btype == 4 && blen >= 8)
                        {
                            long endPos = fs.Position + blen;
                            uint vlen = br.ReadUInt32();
                            if (fs.Position + vlen + 4 > endPos) break;
                            fs.Seek(vlen, SeekOrigin.Current);
                            uint cnt = br.ReadUInt32();
                            for (uint i = 0; i < cnt && fs.Position + 4 <= endPos; i++)
                            {
                                uint tlen = br.ReadUInt32();
                                if (tlen == 0 || fs.Position + tlen > endPos) break;
                                string tag = Encoding.UTF8.GetString(br.ReadBytes((int)tlen));
                                int eq = tag.IndexOf('=');
                                if (eq > 0)
                                {
                                    string k = tag.Substring(0, eq).Trim().ToUpperInvariant();
                                    if (k == "LYRICS" || k == "SYNCEDLYRICS" || k == "UNSYNCEDLYRICS")
                                    {
                                        string val = tag.Substring(eq + 1);
                                        if (_timeTagRx.IsMatch(val)) return val;
                                    }
                                }
                            }
                            break;
                        }
                        else
                        {
                            fs.Seek(blen, SeekOrigin.Current);
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        public static SongLyrics FetchLyrics(string title, string artist, string album = "", double durationSec = 0, string localFilePath = "", bool allowTranslation = true)
        {
            return FetchLyrics(title, artist, album, durationSec, localFilePath, () => allowTranslation);
        }

        public static SongLyrics FetchLyrics(string title, string artist, string album, double durationSec, string localFilePath, Func<bool> allowTranslationProvider)
        {
            Func<bool> canTranslate = () => allowTranslationProvider == null || allowTranslationProvider();
            // Tier 1: Instant 100% offline local sidecar .lrc or embedded FLAC lyrics!
            if (!string.IsNullOrWhiteSpace(localFilePath))
            {
                var local = TryLoadLocalLyrics(localFilePath);
                if (local != null && local.Lines != null && local.Lines.Count > 0)
                    return local;
            }

            string cleanT = CleanTitle(title);
            string cleanA = CleanArtist(artist);
            if (string.IsNullOrEmpty(cleanT)) return null;

            var artistTokens = ExtractArtistTokens(artist);
            string key = (Norm(cleanT) + "|" + Norm(cleanA) + "|" + Norm(album) + "|" + Math.Round(durationSec / 5.0)).ToLowerInvariant();
            string localKey = !string.IsNullOrWhiteSpace(localFilePath) ? ("file:" + Path.GetFileName(localFilePath).ToLowerInvariant()) : "";

            lock (_cacheLock)
            {
                SongLyrics hit;
                if (_memCache.TryGetValue(key, out hit)) return hit;
                if (!string.IsNullOrEmpty(localKey) && _memCache.TryGetValue(localKey, out hit)) return hit;
            }

            // Tier 2: Instant 100% offline disk cache!
            string cachePath = GetCachePath(key);
            string localCachePath = !string.IsNullOrEmpty(localKey) ? GetCachePath(localKey) : "";
            string diskPath = File.Exists(cachePath) ? cachePath : ((!string.IsNullOrEmpty(localCachePath) && File.Exists(localCachePath)) ? localCachePath : "");
            if (!string.IsNullOrEmpty(diskPath))
            {
                try
                {
                    var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                    var disk = ser.Deserialize<SongLyrics>(File.ReadAllText(diskPath, Encoding.UTF8));
                    if (disk != null && disk.Lines != null && disk.Lines.Count > 0)
                    {
                        if (canTranslate() && !disk.HasTrans && NeedsChineseTranslation(disk))
                        {
                            if (EnsureChineseTranslation(disk, canTranslate))
                            {
                                try { File.WriteAllText(diskPath, ser.Serialize(disk), Encoding.UTF8); } catch { }
                            }
                        }
                        StoreMemCache(key, localKey, disk);
                        return disk;
                    }
                }
                catch { }
            }

            // Tier 3: Smart Online Matching (QQ Music + NetEase + LRCLIB) with CJK/CV alias queries & tight-duration fallback
            EnsureTls();
            var queries = new List<string>();
            if (!string.IsNullOrEmpty(cleanA)) queries.Add(cleanT + " " + cleanA);
            // Prioritize CV / alias inside parentheses (e.g. "茅野愛衣" from "(CV:茅野愛衣)")
            foreach (Match m in _parenRx.Matches(artist ?? ""))
            {
                string inner = _cvPrefixRx.Replace(m.Groups[1].Value.Trim(), "").Trim();
                if (!string.IsNullOrEmpty(inner) && inner.Length <= 20)
                {
                    string q = cleanT + " " + inner;
                    if (!queries.Contains(q)) queries.Add(q);
                    break;
                }
            }
            if (!queries.Contains(cleanT)) queries.Add(cleanT);

            SongLyrics qqLrc = null;
            SongLyrics ncmLrc = null;

            foreach (var q in queries)
            {
                if (qqLrc == null || qqLrc.Lines.Count < 3 || !qqLrc.HasTrans)
                {
                    var cand = TryFetchQQMusic(q, title, cleanT, artistTokens, album, durationSec, false);
                    if (cand != null && cand.Lines.Count >= 3 && (qqLrc == null || (!qqLrc.HasTrans && cand.HasTrans)))
                        qqLrc = cand;
                }
                if (qqLrc != null && qqLrc.Lines.Count >= 3 && qqLrc.HasTrans) break;
            }

            bool needNetEase = (qqLrc == null || qqLrc.Lines.Count < 3 || !qqLrc.HasTrans);
            if (needNetEase)
            {
                foreach (var q in queries)
                {
                    var cand = TryFetchNetEase(q, title, cleanT, artistTokens, album, durationSec, false);
                    if (cand != null && cand.Lines.Count >= 3)
                    {
                        if (ncmLrc == null || (!ncmLrc.HasTrans && cand.HasTrans)) ncmLrc = cand;
                        if (ncmLrc.HasTrans) break;
                    }
                }
            }

            // Tight-duration fallback pass (ONLY when strict artist pass missed due to anime CV/unit naming & duration matches ±8s!)
            if ((qqLrc == null || qqLrc.Lines.Count < 3) && (ncmLrc == null || ncmLrc.Lines.Count < 3) && durationSec > 20.0)
            {
                qqLrc = TryFetchQQMusic(cleanT, title, cleanT, artistTokens, album, durationSec, true);
                if (qqLrc == null || !qqLrc.HasTrans)
                    ncmLrc = TryFetchNetEase(cleanT, title, cleanT, artistTokens, album, durationSec, true);
            }

            // Cover / 翻唱 fallback pass: when title explicitly marks a cover and artist search missed, match exact original song title (length >= 4)
            if ((qqLrc == null || qqLrc.Lines.Count < 3) && (ncmLrc == null || ncmLrc.Lines.Count < 3) &&
                _coverHintRx.IsMatch(title ?? "") && Norm(cleanT).Length >= 4)
            {
                var emptyArt = new List<string>();
                ncmLrc = TryFetchNetEase(cleanT, cleanT, cleanT, emptyArt, "", durationSec, false);
                if (ncmLrc == null || ncmLrc.Lines.Count < 3)
                    qqLrc = TryFetchQQMusic(cleanT, cleanT, cleanT, emptyArt, "", durationSec, false);
            }

            SongLyrics best = ChooseBest(qqLrc, ncmLrc);
            if (best == null || best.Lines.Count == 0)
            {
                best = TryFetchLrcLib(queries[0], title, cleanT, artistTokens, album, durationSec, false);
                if ((best == null || best.Lines.Count == 0) && durationSec > 20.0)
                    best = TryFetchLrcLib(cleanT, title, cleanT, artistTokens, album, durationSec, true);
            }

            if (best != null && best.Lines != null && best.Lines.Count > 0)
            {
                // Auto-fill Chinese translation ONLY when user's live translation switch is still enabled
                if (canTranslate() && !best.HasTrans && NeedsChineseTranslation(best))
                    EnsureChineseTranslation(best, canTranslate);

                best.Key = key;
                StoreMemCache(key, localKey, best);
                try
                {
                    var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                    string json = ser.Serialize(best);
                    File.WriteAllText(cachePath, json, Encoding.UTF8);
                    if (!string.IsNullOrEmpty(localCachePath))
                        File.WriteAllText(localCachePath, json, Encoding.UTF8);
                    MaybePruneDiskCache();
                }
                catch { }
            }
            return best;
        }

        public static bool NeedsChineseTranslation(SongLyrics lrc)
        {
            if (lrc == null || lrc.Lines == null || lrc.Lines.Count == 0 || lrc.HasTrans) return false;
            int kanaOrHangul = 0;
            int latinLetters = 0;
            int hanChars = 0;
            int sampled = 0;
            for (int i = 0; i < lrc.Lines.Count && sampled < 32; i++)
            {
                string t = lrc.Lines[i].Text ?? "";
                if (string.IsNullOrWhiteSpace(t)) continue;
                if (t.StartsWith("作词") || t.StartsWith("作曲") || t.StartsWith("编曲") || t.StartsWith("制作")) continue;
                sampled++;
                for (int j = 0; j < t.Length; j++)
                {
                    char c = t[j];
                    if ((c >= 0x3040 && c <= 0x30FF) || (c >= 0x31F0 && c <= 0x31FF) || (c >= 0xAC00 && c <= 0xD7AF))
                        kanaOrHangul++;
                    else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
                        latinLetters++;
                    else if (c >= 0x4E00 && c <= 0x9FFF)
                        hanChars++;
                }
            }
            if (kanaOrHangul >= 5) return true;
            if (latinLetters >= 24 && latinLetters > hanChars * 2) return true;
            return false;
        }

        private static string TranslateBatchGoogle(List<string> chunk)
        {
            if (chunk == null || chunk.Count == 0) return null;
            try
            {
                string joined = string.Join("\n", chunk.ToArray());
                string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=zh-CN&dt=t&q=" + Uri.EscapeDataString(joined);
                string raw = HttpGet(url, null);
                if (string.IsNullOrWhiteSpace(raw)) return null;
                var ser = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024 };
                var outer = ser.DeserializeObject(raw) as object[];
                if (outer == null || outer.Length == 0) return null;
                var segs = outer[0] as object[];
                if (segs == null) return null;
                var sb = new StringBuilder();
                for (int i = 0; i < segs.Length; i++)
                {
                    var pair = segs[i] as object[];
                    if (pair != null && pair.Length > 0 && pair[0] != null)
                        sb.Append(Convert.ToString(pair[0]));
                }
                return sb.ToString();
            }
            catch { return null; }
        }

        private static string TranslateBatchMyMemory(List<string> chunk, string srcLang)
        {
            if (chunk == null || chunk.Count == 0) return null;
            try
            {
                string joined = string.Join("\n", chunk.ToArray());
                string url = "https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(joined) + "&langpair=" + srcLang + "|zh-CN";
                string raw = HttpGet(url, null);
                if (string.IsNullOrWhiteSpace(raw)) return null;
                var ser = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024 };
                var root = ser.DeserializeObject(raw) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("responseData")) return null;
                var rd = root["responseData"] as Dictionary<string, object>;
                if (rd == null || !rd.ContainsKey("translatedText") || rd["translatedText"] == null) return null;
                string tr = Convert.ToString(rd["translatedText"]);
                if (tr.IndexOf("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase) >= 0) return null;
                return tr;
            }
            catch { return null; }
        }

        private static string GuessSourceLang(SongLyrics lrc)
        {
            int kana = 0, hangul = 0;
            for (int i = 0; i < lrc.Lines.Count && i < 30; i++)
            {
                string t = lrc.Lines[i].Text ?? "";
                for (int j = 0; j < t.Length; j++)
                {
                    char c = t[j];
                    if ((c >= 0x3040 && c <= 0x30FF) || (c >= 0x31F0 && c <= 0x31FF)) kana++;
                    else if (c >= 0xAC00 && c <= 0xD7AF) hangul++;
                }
            }
            if (kana >= 4) return "ja";
            if (hangul >= 4) return "ko";
            return "en";
        }

        public static bool EnsureChineseTranslation(SongLyrics lrc)
        {
            return EnsureChineseTranslation(lrc, null);
        }

        public static bool EnsureChineseTranslation(SongLyrics lrc, Func<bool> shouldContinue)
        {
            Func<bool> isAllowed = () => shouldContinue == null || shouldContinue();
            if (!isAllowed()) return false;
            if (lrc == null || lrc.Lines == null || lrc.Lines.Count == 0) return false;
            if (lrc.HasTrans) return true;
            if (!NeedsChineseTranslation(lrc)) return false;

            EnsureTls();
            var uniq = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < lrc.Lines.Count; i++)
            {
                string t = (lrc.Lines[i].Text ?? "").Trim();
                if (t.Length < 2 || t.StartsWith("作词") || t.StartsWith("作曲") || t.StartsWith("编曲") || t.StartsWith("制作")) continue;
                if (seen.Add(t)) uniq.Add(t);
            }
            if (uniq.Count == 0) return false;

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            string srcLang = GuessSourceLang(lrc);
            int idx = 0;
            while (idx < uniq.Count)
            {
                if (!isAllowed()) return false;
                var chunk = new List<string>();
                int chars = 0;
                while (idx < uniq.Count && chunk.Count < 16 && chars + uniq[idx].Length < 420)
                {
                    chunk.Add(uniq[idx]);
                    chars += uniq[idx].Length + 1;
                    idx++;
                }
                if (chunk.Count == 0) chunk.Add(uniq[idx++]);

                if (!isAllowed()) return false;
                string translated = TranslateBatchGoogle(chunk);
                if (string.IsNullOrWhiteSpace(translated))
                {
                    if (!isAllowed()) return false;
                    translated = TranslateBatchMyMemory(chunk, srcLang);
                }

                if (!string.IsNullOrWhiteSpace(translated))
                {
                    var outLines = translated.Replace("\r\n", "\n").Split('\n');
                    int n = Math.Min(chunk.Count, outLines.Length);
                    for (int k = 0; k < n; k++)
                    {
                        string tr = (outLines[k] ?? "").Trim();
                        if (!string.IsNullOrEmpty(tr) && !string.Equals(tr, chunk[k], StringComparison.OrdinalIgnoreCase))
                            map[chunk[k]] = tr;
                    }
                }
            }

            if (!isAllowed()) return false;
            if (map.Count == 0) return false;
            int filled = 0;
            for (int i = 0; i < lrc.Lines.Count; i++)
            {
                string t = (lrc.Lines[i].Text ?? "").Trim();
                string tr;
                if (map.TryGetValue(t, out tr) && !string.IsNullOrEmpty(tr))
                {
                    lrc.Lines[i].Trans = tr;
                    filled++;
                }
            }
            if (filled > 0 && isAllowed())
            {
                lrc.HasTrans = true;
                if (!string.IsNullOrEmpty(lrc.Key))
                {
                    try
                    {
                        var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                        File.WriteAllText(GetCachePath(lrc.Key), ser.Serialize(lrc), Encoding.UTF8);
                    }
                    catch { }
                }
                return true;
            }
            return false;
        }

        private static SongLyrics ChooseBest(SongLyrics qq, SongLyrics ncm)
        {
            if (qq != null && qq.Lines.Count >= 3 && qq.HasTrans) return qq;
            if (ncm != null && ncm.Lines.Count >= 3 && (ncm.HasTrans || ncm.HasRoma)) return ncm;
            if (qq != null && qq.Lines.Count >= 3) return qq;
            if (ncm != null && ncm.Lines.Count >= 3) return ncm;
            return qq ?? ncm;
        }

        private static string HttpGet(string url, string referer)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 4500;
            req.ReadWriteTimeout = 4500;
            req.KeepAlive = true;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36";
            if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            {
                if (stream == null) return "";
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
        }

        private static string DecodeBase64Safe(string b64)
        {
            if (string.IsNullOrWhiteSpace(b64)) return "";
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
            catch { return ""; }
        }

        private static byte[] HttpGetBytes(string url, string referer)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 4500;
            req.ReadWriteTimeout = 4500;
            req.KeepAlive = true;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36";
            if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                if (stream == null) return null;
                byte[] buf = new byte[8192];
                int n;
                while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > 4 * 1024 * 1024)
                    {
                        try { req.Abort(); } catch { }
                        return null;
                    }
                }
                return ms.ToArray();
            }
        }

        private static string GetCoverCachePath(string key)
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lyrics_cache");
            try { Directory.CreateDirectory(dir); } catch { }
            ulong h = 14695981039346656037UL;
            string s = (key ?? "").ToLowerInvariant();
            for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
            return Path.Combine(dir, string.Format("cov1_{0:x16}.img", h));
        }

        private static bool LooksLikeImageBytes(byte[] b)
        {
            if (b == null || b.Length < 128) return false;
            // JPEG (FF D8 FF), PNG (89 50 4E 47), GIF (47 49 46), WEBP (RIFF), BMP (42 4D)
            if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return true;
            if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return true;
            if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46) return true;
            if (b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46) return true;
            if (b[0] == 0x42 && b[1] == 0x4D) return true;
            return false;
        }

        private static string[] PickItunesStores(string title, string artist)
        {
            string s = (title ?? "") + (artist ?? "");
            bool hasKana = false;
            bool hasCjk = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= 0x3040 && c <= 0x30FF) || (c >= 0x31F0 && c <= 0x31FF)) { hasKana = true; break; }
                if (c >= 0x4E00 && c <= 0x9FFF) hasCjk = true;
            }
            if (hasKana) return new[] { "jp", "tw", "us" };
            if (hasCjk) return new[] { "tw", "us", "jp" };
            return new[] { "us", "jp", "tw" };
        }

        // Online Album Cover Fallback for players (e.g. Win10 QQ Music) whose SMTC Thumbnail is null!
        // Uses strict 4D song scoring (Title + Artist + Album + Duration) + permanent disk cache cov1_*.img.
        public static byte[] FetchAlbumCoverBytes(string title, string artist, string album, double durationSec)
        {
            string cleanT = CleanTitle(title);
            string cleanA = CleanArtist(artist);
            if (string.IsNullOrWhiteSpace(cleanT)) return null;

            string key = Norm(cleanT) + "|" + Norm(cleanA) + "|" + Norm(album);
            string cachePath = GetCoverCachePath(key);
            if (File.Exists(cachePath))
            {
                try
                {
                    byte[] disk = File.ReadAllBytes(cachePath);
                    if (LooksLikeImageBytes(disk)) return disk;
                }
                catch { }
            }

            EnsureTls();
            var artistTokens = ExtractArtistTokens(artist);
            string query = string.IsNullOrEmpty(cleanA) ? cleanT : (cleanT + " " + cleanA);
            string picUrl = null;

            // 1. NetEase cloudsearch/pc (returns crisp al.picUrl for CJK/global catalog!)
            try
            {
                string searchUrl = "https://music.163.com/api/cloudsearch/pc?s=" + Uri.EscapeDataString(query) + "&type=1&limit=10";
                string sRaw = HttpGet(searchUrl, "https://music.163.com/");
                var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                var root = ser.DeserializeObject(sRaw) as Dictionary<string, object>;
                var res = (root != null && root.ContainsKey("result")) ? root["result"] as Dictionary<string, object> : null;
                var songs = (res != null && res.ContainsKey("songs")) ? res["songs"] as object[] : null;
                if (songs != null && songs.Length > 0)
                {
                    int bestScore = 0;
                    foreach (var obj in songs)
                    {
                        var item = obj as Dictionary<string, object>;
                        if (item == null) continue;
                        string cTitle = item.ContainsKey("name") ? Convert.ToString(item["name"]) : "";
                        string cAlbum = ExtractNestedString(item, "al", "name");
                        if (string.IsNullOrEmpty(cAlbum)) cAlbum = ExtractNestedString(item, "album", "name");
                        string cPic = ExtractNestedString(item, "al", "picUrl");
                        if (string.IsNullOrEmpty(cPic)) cPic = ExtractNestedString(item, "album", "picUrl");
                        if (string.IsNullOrEmpty(cPic)) continue;

                        double cDur = ExtractNetEaseDurationSec(item);
                        var cSingers = ExtractNetEaseSingers(item);
                        int sc = ScoreCandidate(title, cleanT, artistTokens, album, durationSec, cTitle, cSingers, cAlbum, cDur, true);
                        if (sc > bestScore)
                        {
                            bestScore = sc;
                            picUrl = cPic.Replace("http://", "https://") + (cPic.Contains("?") ? "&" : "?") + "param=300y300";
                        }
                    }
                }
            }
            catch { }

            // 2. Fallback: iTunes Search API across priority stores (jp / tw / us -> 300x300bb)
            if (string.IsNullOrEmpty(picUrl))
            {
                string[] stores = PickItunesStores(title, artist);
                for (int si = 0; si < stores.Length && string.IsNullOrEmpty(picUrl); si++)
                {
                    try
                    {
                        string itUrl = "https://itunes.apple.com/search?term=" + Uri.EscapeDataString(query) + "&media=music&entity=song&limit=8&country=" + stores[si];
                        string iRaw = HttpGet(itUrl, null);
                        var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                        var root = ser.DeserializeObject(iRaw) as Dictionary<string, object>;
                        var results = (root != null && root.ContainsKey("results")) ? root["results"] as object[] : null;
                        if (results != null && results.Length > 0)
                        {
                            int bestScore = 0;
                            foreach (var obj in results)
                            {
                                var item = obj as Dictionary<string, object>;
                                if (item == null) continue;
                                string cTitle = item.ContainsKey("trackName") ? Convert.ToString(item["trackName"]) : "";
                                string cArtist = item.ContainsKey("artistName") ? Convert.ToString(item["artistName"]) : "";
                                string cAlbum = item.ContainsKey("collectionName") ? Convert.ToString(item["collectionName"]) : "";
                                string art100 = item.ContainsKey("artworkUrl100") ? Convert.ToString(item["artworkUrl100"]) : "";
                                if (string.IsNullOrEmpty(art100)) continue;
                                double cDur = 0;
                                if (item.ContainsKey("trackTimeMillis") && item["trackTimeMillis"] != null)
                                {
                                    double ms;
                                    if (double.TryParse(Convert.ToString(item["trackTimeMillis"]), out ms)) cDur = ms / 1000.0;
                                }
                                int sc = ScoreCandidate(title, cleanT, artistTokens, album, durationSec, cTitle, new List<string> { cArtist }, cAlbum, cDur, true);
                                if (sc > bestScore)
                                {
                                    bestScore = sc;
                                    picUrl = art100.Replace("100x100bb", "300x300bb");
                                }
                            }
                        }
                    }
                    catch { }
                }
            }

            if (string.IsNullOrEmpty(picUrl)) return null;
            try
            {
                string refUrl = picUrl.IndexOf("126.net", StringComparison.OrdinalIgnoreCase) >= 0 ? "https://music.163.com/" : null;
                byte[] imgBytes = HttpGetBytes(picUrl, refUrl);
                if (LooksLikeImageBytes(imgBytes))
                {
                    try { File.WriteAllBytes(cachePath, imgBytes); MaybePruneDiskCache(); } catch { }
                    return imgBytes;
                }
            }
            catch { }
            return null;
        }

        private static double ExtractNetEaseDurationSec(Dictionary<string, object> item)
        {
            double ms;
            if (item.ContainsKey("dt") && item["dt"] != null && double.TryParse(Convert.ToString(item["dt"]), out ms))
                return ms / 1000.0;
            if (item.ContainsKey("duration") && item["duration"] != null && double.TryParse(Convert.ToString(item["duration"]), out ms))
                return ms / 1000.0;
            return 0;
        }

        private static List<string> ExtractNetEaseSingers(Dictionary<string, object> item)
        {
            var cSingers = new List<string>();
            object rawArr = null;
            if (item.ContainsKey("ar")) rawArr = item["ar"];
            else if (item.ContainsKey("artists")) rawArr = item["artists"];
            var arr = rawArr as object[];
            if (arr != null)
            {
                foreach (var ar in arr)
                {
                    var ad = ar as Dictionary<string, object>;
                    if (ad != null && ad.ContainsKey("name"))
                        cSingers.Add(Convert.ToString(ad["name"]));
                }
            }
            return cSingers;
        }

        private static SongLyrics TryFetchQQMusic(string query, string rawTitle, string cleanTitle, List<string> artistTokens, string album, double durationSec, bool allowDurFallback)
        {
            try
            {
                string searchUrl = "https://c.y.qq.com/soso/fcgi-bin/client_search_cp?w=" + Uri.EscapeDataString(query) + "&format=json&n=10";
                string sRaw = HttpGet(searchUrl, "https://y.qq.com/");
                var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                var root = ser.DeserializeObject(sRaw) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("data")) return null;
                var data = root["data"] as Dictionary<string, object>;
                if (data == null || !data.ContainsKey("song")) return null;
                var song = data["song"] as Dictionary<string, object>;
                if (song == null || !song.ContainsKey("list")) return null;
                var list = song["list"] as object[];
                if (list == null || list.Length == 0) return null;

                var ranked = new List<KeyValuePair<int, string>>();
                foreach (var obj in list)
                {
                    var item = obj as Dictionary<string, object>;
                    if (item == null || !item.ContainsKey("songmid")) continue;
                    string cTitle = item.ContainsKey("songname") ? Convert.ToString(item["songname"]) : "";
                    string cAlbum = item.ContainsKey("albumname") ? Convert.ToString(item["albumname"]) : "";
                    double cDur = 0;
                    if (item.ContainsKey("interval") && item["interval"] != null)
                        double.TryParse(Convert.ToString(item["interval"]), out cDur);

                    var cSingers = new List<string>();
                    if (item.ContainsKey("singer") && item["singer"] is object[])
                    {
                        foreach (var sg in (object[])item["singer"])
                        {
                            var sd = sg as Dictionary<string, object>;
                            if (sd != null && sd.ContainsKey("name"))
                                cSingers.Add(Convert.ToString(sd["name"]));
                        }
                    }

                    int sc = ScoreCandidate(rawTitle, cleanTitle, artistTokens, album, durationSec, cTitle, cSingers, cAlbum, cDur, allowDurFallback);
                    if (sc > 0)
                        ranked.Add(new KeyValuePair<int, string>(sc, Convert.ToString(item["songmid"])));
                }

                if (ranked.Count == 0) return null;
                ranked.Sort((a, b) => b.Key.CompareTo(a.Key));

                SongLyrics bestLrc = null;
                int tries = Math.Min(3, ranked.Count);
                for (int i = 0; i < tries; i++)
                {
                    string mid = ranked[i].Value;
                    string lrcUrl = "https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?songmid=" + Uri.EscapeDataString(mid) + "&format=json";
                    string lRaw = HttpGet(lrcUrl, "https://y.qq.com/");
                    var lRoot = ser.DeserializeObject(lRaw) as Dictionary<string, object>;
                    if (lRoot == null) continue;

                    string orig = lRoot.ContainsKey("lyric") ? DecodeBase64Safe(Convert.ToString(lRoot["lyric"])) : "";
                    string trans = lRoot.ContainsKey("trans") ? DecodeBase64Safe(Convert.ToString(lRoot["trans"])) : "";
                    var parsed = BuildSongLyrics(L10n.T("lrc_src_qq"), orig, trans, "");
                    if (parsed != null && !IsPlaceholderLyrics(parsed) && parsed.Lines.Count >= 3)
                    {
                        if (parsed.HasTrans) return parsed;
                        if (bestLrc == null) bestLrc = parsed;
                    }
                }
                return bestLrc;
            }
            catch { return null; }
        }

        private static SongLyrics TryFetchNetEaseFromEndpoint(string endpointUrl, string rawTitle, string cleanTitle, List<string> artistTokens, string album, double durationSec, bool allowDurFallback)
        {
            try
            {
                string sRaw = HttpGet(endpointUrl, "https://music.163.com/");
                var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                var root = ser.DeserializeObject(sRaw) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("result")) return null;
                var res = root["result"] as Dictionary<string, object>;
                if (res == null || !res.ContainsKey("songs")) return null;
                var songs = res["songs"] as object[];
                if (songs == null || songs.Length == 0) return null;

                var ranked = new List<KeyValuePair<int, string>>();
                foreach (var obj in songs)
                {
                    var item = obj as Dictionary<string, object>;
                    if (item == null || !item.ContainsKey("id")) continue;
                    string cTitle = item.ContainsKey("name") ? Convert.ToString(item["name"]) : "";
                    string cAlbum = ExtractNestedString(item, "al", "name");
                    if (string.IsNullOrEmpty(cAlbum)) cAlbum = ExtractNestedString(item, "album", "name");
                    double cDur = ExtractNetEaseDurationSec(item);
                    var cSingers = ExtractNetEaseSingers(item);

                    int sc = ScoreCandidate(rawTitle, cleanTitle, artistTokens, album, durationSec, cTitle, cSingers, cAlbum, cDur, allowDurFallback);
                    if (sc > 0)
                        ranked.Add(new KeyValuePair<int, string>(sc, Convert.ToString(item["id"])));
                }

                if (ranked.Count == 0) return null;
                ranked.Sort((a, b) => b.Key.CompareTo(a.Key));

                SongLyrics bestLrc = null;
                int tries = Math.Min(4, ranked.Count);
                for (int i = 0; i < tries; i++)
                {
                    string id = ranked[i].Value;
                    string lrcUrl = "https://music.163.com/api/song/lyric?id=" + Uri.EscapeDataString(id) + "&lv=1&tv=1&rv=1";
                    string lRaw = HttpGet(lrcUrl, "https://music.163.com/");
                    var lRoot = ser.DeserializeObject(lRaw) as Dictionary<string, object>;
                    if (lRoot == null) continue;

                    string orig = ExtractNestedString(lRoot, "lrc", "lyric");
                    string trans = ExtractNestedString(lRoot, "tlyric", "lyric");
                    string roma = ExtractNestedString(lRoot, "romalrc", "lyric");
                    var parsed = BuildSongLyrics(L10n.T("lrc_src_ncm"), orig, trans, roma);
                    if (parsed != null && !IsPlaceholderLyrics(parsed) && parsed.Lines.Count >= 3)
                    {
                        if (parsed.HasTrans || parsed.HasRoma) return parsed;
                        if (bestLrc == null) bestLrc = parsed;
                    }
                }
                return bestLrc;
            }
            catch { return null; }
        }

        private static SongLyrics TryFetchNetEase(string query, string rawTitle, string cleanTitle, List<string> artistTokens, string album, double durationSec, bool allowDurFallback)
        {
            string qEsc = Uri.EscapeDataString(query);
            // Prefer modern cloudsearch/pc (full Japanese / Vocaloid / indie / cover catalog + bilingual translations!)
            var pc = TryFetchNetEaseFromEndpoint("https://music.163.com/api/cloudsearch/pc?s=" + qEsc + "&type=1&limit=12",
                rawTitle, cleanTitle, artistTokens, album, durationSec, allowDurFallback);
            if (pc != null && pc.Lines.Count >= 3 && (pc.HasTrans || pc.HasRoma)) return pc;

            var legacy = TryFetchNetEaseFromEndpoint("https://music.163.com/api/search/get/web?s=" + qEsc + "&type=1&limit=10",
                rawTitle, cleanTitle, artistTokens, album, durationSec, allowDurFallback);
            if (legacy != null && legacy.Lines.Count >= 3 && (legacy.HasTrans || legacy.HasRoma)) return legacy;
            return pc ?? legacy;
        }

        private static SongLyrics TryFetchLrcLib(string query, string rawTitle, string cleanTitle, List<string> artistTokens, string album, double durationSec, bool allowDurFallback)
        {
            try
            {
                string url = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query);
                string raw = HttpGet(url, null);
                var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                var arr = ser.DeserializeObject(raw) as object[];
                if (arr == null || arr.Length == 0) return null;

                string bestSynced = null;
                int bestScore = 0;

                foreach (var o in arr)
                {
                    var d = o as Dictionary<string, object>;
                    if (d == null || !d.ContainsKey("syncedLyrics") || d["syncedLyrics"] == null) continue;
                    string sl = Convert.ToString(d["syncedLyrics"]);
                    if (string.IsNullOrWhiteSpace(sl)) continue;

                    string cTitle = d.ContainsKey("trackName") ? Convert.ToString(d["trackName"]) : "";
                    string cArtist = d.ContainsKey("artistName") ? Convert.ToString(d["artistName"]) : "";
                    string cAlbum = d.ContainsKey("albumName") ? Convert.ToString(d["albumName"]) : "";
                    double cDur = 0;
                    if (d.ContainsKey("duration") && d["duration"] != null)
                        double.TryParse(Convert.ToString(d["duration"]), out cDur);

                    int sc = ScoreCandidate(rawTitle, cleanTitle, artistTokens, album, durationSec, cTitle, new List<string> { cArtist }, cAlbum, cDur, allowDurFallback);
                    if (sc > bestScore)
                    {
                        bestScore = sc;
                        bestSynced = sl;
                    }
                }
                if (!string.IsNullOrEmpty(bestSynced))
                    return BuildSongLyrics("LRCLIB", bestSynced, "", "");
            }
            catch { }
            return null;
        }

        private static string ExtractNestedString(Dictionary<string, object> root, string k1, string k2)
        {
            if (root == null || !root.ContainsKey(k1)) return "";
            var sub = root[k1] as Dictionary<string, object>;
            if (sub == null || !sub.ContainsKey(k2) || sub[k2] == null) return "";
            return Convert.ToString(sub[k2]);
        }

        private static SongLyrics BuildSongLyrics(string source, string origRaw, string transRaw, string romaRaw)
        {
            var mainList = ParseLrc(origRaw);
            if (mainList.Count == 0) return null;

            var transList = ParseLrc(transRaw);
            var romaList = ParseLrc(romaRaw);

            bool hasTrans = false;
            bool hasRoma = false;

            foreach (var line in mainList)
            {
                if (transList.Count > 0)
                {
                    var m = FindClosest(transList, line.TimeSec, 0.55);
                    if (m != null && !string.IsNullOrWhiteSpace(m.Text) && m.Text != "//")
                    {
                        line.Trans = m.Text;
                        hasTrans = true;
                    }
                }
                if (romaList.Count > 0)
                {
                    var r = FindClosest(romaList, line.TimeSec, 0.55);
                    if (r != null && !string.IsNullOrWhiteSpace(r.Text) && r.Text != "//")
                    {
                        line.Roma = r.Text;
                        hasRoma = true;
                    }
                }
            }

            return new SongLyrics
            {
                Source = source,
                HasTrans = hasTrans,
                HasRoma = hasRoma,
                Lines = mainList
            };
        }

        private static LyricLine FindClosest(List<LyricLine> list, double t, double tol)
        {
            LyricLine best = null;
            double bestDiff = tol;
            for (int i = 0; i < list.Count; i++)
            {
                double d = Math.Abs(list[i].TimeSec - t);
                if (d <= bestDiff)
                {
                    bestDiff = d;
                    best = list[i];
                }
            }
            return best;
        }

        private static List<LyricLine> ParseLrc(string raw)
        {
            var result = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(raw)) return result;

            raw = raw.Replace("&apos;", "'").Replace("&quot;", "\"").Replace("&amp;", "&").Replace("&#39;", "'");

            double offsetSec = 0;
            var lines = raw.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var ln in lines)
            {
                string trimmed = ln.Trim();
                if (trimmed.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith("]"))
                {
                    int ms;
                    if (int.TryParse(trimmed.Substring(8, trimmed.Length - 9).Trim(), out ms))
                        offsetSec = ms / 1000.0;
                    continue;
                }

                var matches = _timeTagRx.Matches(trimmed);
                if (matches.Count == 0) continue;

                string text = _timeTagRx.Replace(trimmed, "").Trim();
                if (string.IsNullOrWhiteSpace(text) || text == "//") continue;

                foreach (Match m in matches)
                {
                    int min = int.Parse(m.Groups[1].Value);
                    int sec = int.Parse(m.Groups[2].Value);
                    double frac = 0;
                    if (m.Groups[3].Success)
                    {
                        string fs = m.Groups[3].Value;
                        if (fs.Length == 1) frac = int.Parse(fs) / 10.0;
                        else if (fs.Length == 2) frac = int.Parse(fs) / 100.0;
                        else frac = int.Parse(fs) / 1000.0;
                    }
                    double t = Math.Max(0.0, min * 60.0 + sec + frac - offsetSec);
                    result.Add(new LyricLine { TimeSec = t, Text = text });
                }
            }

            result.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            return result;
        }
    }
}
