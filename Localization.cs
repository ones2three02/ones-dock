using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Media;

namespace LucDockApp
{
    public sealed class LangMeta
    {
        public string Code;
        public string NativeName;
        public string FontFamilyName;
        public bool DayFirstDate;
        public bool DotDate;
        public bool ShowLunar;
    }

    public static class L10n
    {
        // Order: 0=zh-CN, 1=zh-TW, 2=en, 3=ja, 4=ko, 5=es, 6=fr, 7=de, 8=ru, 9=pt
        public static readonly LangMeta[] SupportedLanguages = new[]
        {
            new LangMeta { Code = "zh-CN", NativeName = "简体中文",   FontFamilyName = "Segoe UI Variable Text, Microsoft YaHei UI",     DayFirstDate = false, DotDate = false, ShowLunar = true  },
            new LangMeta { Code = "zh-TW", NativeName = "繁體中文",   FontFamilyName = "Segoe UI Variable Text, Microsoft JhengHei UI",  DayFirstDate = false, DotDate = false, ShowLunar = true  },
            new LangMeta { Code = "en",    NativeName = "English",    FontFamilyName = "Segoe UI Variable Text, Segoe UI",               DayFirstDate = false, DotDate = false, ShowLunar = false },
            new LangMeta { Code = "ja",    NativeName = "日本語",     FontFamilyName = "Segoe UI Variable Text, Yu Gothic UI, Meiryo UI", DayFirstDate = false, DotDate = false, ShowLunar = false },
            new LangMeta { Code = "ko",    NativeName = "한국어",     FontFamilyName = "Segoe UI Variable Text, Malgun Gothic",          DayFirstDate = false, DotDate = false, ShowLunar = true  },
            new LangMeta { Code = "es",    NativeName = "Español",    FontFamilyName = "Segoe UI Variable Text, Segoe UI",               DayFirstDate = true,  DotDate = false, ShowLunar = false },
            new LangMeta { Code = "fr",    NativeName = "Français",   FontFamilyName = "Segoe UI Variable Text, Segoe UI",               DayFirstDate = true,  DotDate = false, ShowLunar = false },
            new LangMeta { Code = "de",    NativeName = "Deutsch",    FontFamilyName = "Segoe UI Variable Text, Segoe UI",               DayFirstDate = true,  DotDate = true,  ShowLunar = false },
            new LangMeta { Code = "ru",    NativeName = "Русский",    FontFamilyName = "Segoe UI Variable Text, Segoe UI",               DayFirstDate = true,  DotDate = true,  ShowLunar = false },
            new LangMeta { Code = "pt",    NativeName = "Português",  FontFamilyName = "Segoe UI Variable Text, Segoe UI",               DayFirstDate = true,  DotDate = false, ShowLunar = false }
        };

        private static string _prefCode = "auto";
        private static int _langIdx = 0;
        private static FontFamily _uiFont = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");

        public static string PrefCode { get { return _prefCode; } }
        public static string CurrentCode { get { return SupportedLanguages[_langIdx].Code; } }
        public static LangMeta CurrentMeta { get { return SupportedLanguages[_langIdx]; } }
        public static FontFamily UiFont { get { return _uiFont; } }
        public static bool SupportsLunar { get { return SupportedLanguages[_langIdx].ShowLunar; } }

        static L10n()
        {
            SetLanguage("auto");
        }

        public static string DetectSystemLanguage()
        {
            try
            {
                string ui = (CultureInfo.CurrentUICulture != null ? CultureInfo.CurrentUICulture.Name : "").ToLowerInvariant();
                if (ui.StartsWith("zh-tw") || ui.StartsWith("zh-hk") || ui.StartsWith("zh-mo") || ui.StartsWith("zh-hant")) return "zh-TW";
                if (ui.StartsWith("zh")) return "zh-CN";
                if (ui.StartsWith("ja")) return "ja";
                if (ui.StartsWith("ko")) return "ko";
                if (ui.StartsWith("es")) return "es";
                if (ui.StartsWith("fr")) return "fr";
                if (ui.StartsWith("de")) return "de";
                if (ui.StartsWith("ru")) return "ru";
                if (ui.StartsWith("pt")) return "pt";
                return "en";
            }
            catch { return "en"; }
        }

        public static void SetLanguage(string prefCode)
        {
            _prefCode = string.IsNullOrWhiteSpace(prefCode) ? "auto" : prefCode.Trim();
            string resolved = _prefCode.Equals("auto", StringComparison.OrdinalIgnoreCase)
                ? DetectSystemLanguage()
                : _prefCode;

            int idx = 2; // fallback English
            for (int i = 0; i < SupportedLanguages.Length; i++)
            {
                if (SupportedLanguages[i].Code.Equals(resolved, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            _langIdx = idx;
            _uiFont = new FontFamily(SupportedLanguages[_langIdx].FontFamilyName);
        }

        public static string T(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            string[] row;
            if (_dict.TryGetValue(key, out row))
            {
                if (_langIdx >= 0 && _langIdx < row.Length && !string.IsNullOrEmpty(row[_langIdx]))
                    return row[_langIdx];
                if (row.Length > 2 && !string.IsNullOrEmpty(row[2])) return row[2];
                if (row.Length > 0 && !string.IsNullOrEmpty(row[0])) return row[0];
            }
            return key;
        }

        public static string F(string key, params object[] args)
        {
            string fmt = T(key);
            try { return string.Format(fmt, args); }
            catch { return fmt; }
        }

        // =========================================================================
        // CULTURAL LOCALIZATION HELPERS (Dates, Weekdays, Greetings, Quotes, Categories)
        // =========================================================================
        public static string FormatDockShortDate(DateTime dt)
        {
            var m = CurrentMeta;
            if (m.DotDate) return string.Format("{0:00}.{1:00}.", dt.Day, dt.Month);
            if (m.DayFirstDate) return string.Format("{0}/{1}", dt.Day, dt.Month);
            return string.Format("{0}/{1}", dt.Month, dt.Day);
        }

        public static string FormatCalendarMonthTitle(DateTime dt)
        {
            string code = CurrentCode;
            if (code == "zh-CN" || code == "zh-TW" || code == "ja")
                return string.Format("{0}年 {1}月", dt.Year, dt.Month);
            if (code == "ko")
                return string.Format("{0}년 {1}월", dt.Year, dt.Month);
            try
            {
                var ci = GetCultureInfo(code);
                string s = dt.ToString("MMMM yyyy", ci);
                return s.Length > 0 ? char.ToUpper(s[0], ci) + s.Substring(1) : s;
            }
            catch { return dt.ToString("yyyy-MM"); }
        }

        public static string FormatCalendarLiveDate(DateTime dt)
        {
            string code = CurrentCode;
            if (code == "zh-CN" || code == "zh-TW")
                return string.Format("{0}年{1}月{2}日 · {3}", dt.Year, dt.Month, dt.Day, GetWeekdayFull(dt.DayOfWeek));
            if (code == "ja")
                return string.Format("{0}年{1}月{2}日（{3}）", dt.Year, dt.Month, dt.Day, GetWeekdayShort(dt.DayOfWeek));
            if (code == "ko")
                return string.Format("{0}년 {1}월 {2}일 ({3})", dt.Year, dt.Month, dt.Day, GetWeekdayShort(dt.DayOfWeek));
            try
            {
                var ci = GetCultureInfo(code);
                string s = dt.ToString("ddd, d MMM yyyy", ci);
                return s.Length > 0 ? char.ToUpper(s[0], ci) + s.Substring(1) : s;
            }
            catch { return dt.ToString("yyyy-MM-dd"); }
        }

        public static string FormatSolarDate(DateTime dt, string formatPref)
        {
            string fmt = (formatPref ?? "standard").ToLowerInvariant();
            string code = CurrentCode;
            if (fmt == "slash")
            {
                if (CurrentMeta.DayFirstDate)
                    return string.Format("{0:dd/MM/yyyy} · {1}", dt, GetWeekdayShort(dt.DayOfWeek));
                return string.Format("{0:yyyy/MM/dd} · {1}", dt, GetWeekdayShort(dt.DayOfWeek));
            }
            if (fmt == "dot")
            {
                if (CurrentMeta.DayFirstDate)
                    return string.Format("{0:dd.MM} · {1}", dt, GetWeekdayShort(dt.DayOfWeek));
                return string.Format("{0:MM.dd} · {1}", dt, GetWeekdayShort(dt.DayOfWeek));
            }
            if (fmt == "en" || fmt == "english")
                return dt.ToString("ddd, MMM d", CultureInfo.InvariantCulture);

            // Standard culturally localized format
            if (code == "zh-CN" || code == "zh-TW")
                return string.Format("{0}月{1}日 · {2}", dt.Month, dt.Day, GetWeekdayFull(dt.DayOfWeek));
            if (code == "ja")
                return string.Format("{0}月{1}日 ({2})", dt.Month, dt.Day, GetWeekdayShort(dt.DayOfWeek));
            if (code == "ko")
                return string.Format("{0}월 {1}일 ({2})", dt.Month, dt.Day, GetWeekdayShort(dt.DayOfWeek));
            try
            {
                var ci = GetCultureInfo(code);
                string s = dt.ToString("ddd, d MMM", ci);
                return s.Length > 0 ? char.ToUpper(s[0], ci) + s.Substring(1) : s;
            }
            catch { return dt.ToString("ddd, MMM d", CultureInfo.InvariantCulture); }
        }

        public static string FormatShortMonthDay(DateTime dt)
        {
            string code = CurrentCode;
            if (code == "zh-CN" || code == "zh-TW" || code == "ja")
                return string.Format("{0}月{1}日", dt.Month, dt.Day);
            if (code == "ko")
                return string.Format("{0}월 {1}일", dt.Month, dt.Day);
            try { return dt.ToString("d MMM", GetCultureInfo(code)); }
            catch { return dt.ToString("MMM d", CultureInfo.InvariantCulture); }
        }

        public static string[] GetCalendarWeekdayHeaders()
        {
            switch (CurrentCode)
            {
                case "zh-CN":
                case "zh-TW": return new[] { "一", "二", "三", "四", "五", "六", "日" };
                case "ja":    return new[] { "月", "火", "水", "木", "金", "土", "日" };
                case "ko":    return new[] { "월", "화", "수", "목", "금", "토", "일" };
                case "es":    return new[] { "Lu", "Ma", "Mi", "Ju", "Vi", "Sá", "Do" };
                case "fr":    return new[] { "Lu", "Ma", "Me", "Je", "Ve", "Sa", "Di" };
                case "de":    return new[] { "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So" };
                case "ru":    return new[] { "Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс" };
                case "pt":    return new[] { "Seg", "Ter", "Qua", "Qui", "Sex", "Sáb", "Dom" };
                default:      return new[] { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" };
            }
        }

        public static string GetWeekdayShort(DayOfWeek dow)
        {
            int monIdx = ((int)dow + 6) % 7;
            if (CurrentCode == "zh-CN" || CurrentCode == "zh-TW")
            {
                string[] zh = { "周一", "周二", "周三", "周四", "周五", "周六", "周日" };
                string[] tw = { "週一", "週二", "週三", "週四", "週五", "週六", "週日" };
                return CurrentCode == "zh-TW" ? tw[monIdx] : zh[monIdx];
            }
            var arr = GetCalendarWeekdayHeaders();
            return arr[monIdx];
        }

        public static string GetWeekdayFull(DayOfWeek dow)
        {
            int idx = (int)dow;
            switch (CurrentCode)
            {
                case "zh-CN":
                case "zh-TW":
                    return (new[] { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" })[idx];
                case "ja":
                    return (new[] { "日曜日", "月曜日", "火曜日", "水曜日", "木曜日", "金曜日", "土曜日" })[idx];
                case "ko":
                    return (new[] { "일요일", "월요일", "화요일", "수요일", "목요일", "금요일", "토요일" })[idx];
                default:
                    try
                    {
                        var ci = GetCultureInfo(CurrentCode);
                        string name = ci.DateTimeFormat.DayNames[idx];
                        return name.Length > 0 ? char.ToUpper(name[0], ci) + name.Substring(1) : name;
                    }
                    catch { return dow.ToString(); }
            }
        }

        public static string GetGreeting(int hour)
        {
            if (hour >= 5 && hour < 11) return T("greet_morning");
            if (hour >= 11 && hour < 14) return T("greet_noon");
            if (hour >= 14 && hour < 18) return T("greet_afternoon");
            return T("greet_evening");
        }

        public static string FormatRelativeDay(int diff)
        {
            if (diff == 0) return T("rel_today");
            if (diff == 1) return T("rel_tomorrow");
            if (diff == -1) return T("rel_yesterday");
            if (diff > 1) return F("rel_in_days", diff);
            return F("rel_days_ago", -diff);
        }

        public static string FormatNextFestivalCountdown(string festName, int days)
        {
            return F("fest_countdown_fmt", festName, days);
        }

        public static string[] GetDailyQuotes()
        {
            switch (CurrentCode)
            {
                case "zh-TW":
                    return new[]
                    {
                        "保持克制，留白自成風景",
                        "少即是多，專注當下這一刻",
                        "山海自有歸期，風雨自有相逢",
                        "慢慢來，比較快",
                        "把時間留給真正重要的事",
                        "心有靜氣，萬物澄明"
                    };
                case "en":
                    return new[]
                    {
                        "Simplicity is the ultimate sophistication.",
                        "Less, but better. Focus on now.",
                        "Calm mind brings clarity to everything.",
                        "Make time for what truly matters.",
                        "Quiet focus builds extraordinary work.",
                        "Breathe deep and keep moving forward."
                    };
                case "ja":
                    return new[]
                    {
                        "余白が、美しさを引き立てる",
                        "少なく、しかしより良く。今この瞬間に集中",
                        "静かな心が、すべてを澄み渡らせる",
                        "本当に大切なことに時間を使おう",
                        "焦らず一歩ずつ、着実に前へ",
                        "シンプルさは、究極の洗練"
                    };
                case "ko":
                    return new[]
                    {
                        "여백이 풍경이 되는 미니멀한 하루",
                        "덜어낼수록 선명해지는 지금 이 순간",
                        "고요한 마음이 모든 일을 맑게 비춘다",
                        "정말 중요한 일에 시간을 아끼지 말자",
                        "천천히 가도 멈추지 않으면 닿는다",
                        "단순함이 곧 궁극의 세련됨"
                    };
                case "es":
                    return new[]
                    {
                        "La simplicidad es la máxima sofisticación.",
                        "Menos, pero mejor. Enfócate en el presente.",
                        "Una mente serena todo lo aclara.",
                        "Dedica tiempo a lo que de verdad importa.",
                        "Despacio se llega más lejos.",
                        "Orden en el escritorio, claridad en la mente."
                    };
                case "fr":
                    return new[]
                    {
                        "La simplicité est la sophistication suprême.",
                        "Moins, mais mieux. Savourez l'instant présent.",
                        "Un esprit calme éclaire chaque idée.",
                        "Consacrez du temps à l'essentiel.",
                        "Avancez sereinement, un pas après l'autre.",
                        "La clarté naît de l'épure."
                    };
                case "de":
                    return new[]
                    {
                        "Weniger, aber besser. Fokus auf das Jetzt.",
                        "Einfachheit ist die höchste Vollendung.",
                        "Ein ruhiger Geist sieht das Wesentliche.",
                        "Nimm dir Zeit für das wirklich Wichtige.",
                        "Schritt für Schritt zum besten Ergebnis.",
                        "Klarheit beginnt auf dem Schreibtisch."
                    };
                case "ru":
                    return new[]
                    {
                        "Простота — высшая степень утончённости.",
                        "Меньше, но лучше. Фокус на настоящем.",
                        "Спокойный ум видит яснее всего.",
                        "Уделяйте время по-настоящему важному.",
                        "Тише едешь — дальше будешь.",
                        "Порядок вокруг рождает ясность внутри."
                    };
                case "pt":
                    return new[]
                    {
                        "A simplicidade é o último grau de sofisticação.",
                        "Menos, porém melhor. Foco no agora.",
                        "Mente tranquila enxerga tudo com clareza.",
                        "Dedique tempo ao que realmente importa.",
                        "Um passo de cada vez, sempre em frente.",
                        "Espaço limpo, ideias claras."
                    };
                default:
                    return new[]
                    {
                        "保持克制，留白自成风景",
                        "少即是多，专注当下这一刻",
                        "山海自有归期，风雨自有相逢",
                        "慢慢来，比较快",
                        "把时间留给真正重要的事",
                        "心有静气，万物澄明"
                    };
            }
        }

        public static string LocalizeCategory(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return T("cat_all");
            switch (raw.Trim())
            {
                case "全部": return T("cat_all");
                case "系统应用": return T("cat_sys");
                case "AI与开发": return T("cat_dev");
                case "创作与办公": return T("cat_office");
                case "游戏与娱乐": return T("cat_game");
                case "系统与工具": return T("cat_tools");
                case "浏览器": return T("cat_browser");
                case "社交": return T("cat_social");
                case "常用": return T("cat_common");
                case "自定义": return T("cat_custom");
                default: return raw;
            }
        }

        public static string LocalizeAppName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return raw;
            switch (raw.Trim())
            {
                case "文件资源管理器": return T("app_explorer");
                case "此电脑": return T("app_thispc");
                case "系统设置": return T("app_settings");
                case "控制面板": return T("app_controlpanel");
                case "任务管理器": return T("app_taskmgr");
                case "终端": return T("app_terminal");
                case "记事本": return T("app_notepad");
                case "计算器": return T("app_calc");
                case "自定义中心": return T("app_customizer");
                case "回收站": return T("app_recyclebin");
                default: return raw;
            }
        }

        public static CultureInfo GetCultureInfo(string code)
        {
            try
            {
                if (code == "en") return CultureInfo.GetCultureInfo("en-US");
                if (code == "es") return CultureInfo.GetCultureInfo("es-ES");
                if (code == "fr") return CultureInfo.GetCultureInfo("fr-FR");
                if (code == "de") return CultureInfo.GetCultureInfo("de-DE");
                if (code == "ru") return CultureInfo.GetCultureInfo("ru-RU");
                if (code == "pt") return CultureInfo.GetCultureInfo("pt-BR");
                if (code == "ja") return CultureInfo.GetCultureInfo("ja-JP");
                if (code == "ko") return CultureInfo.GetCultureInfo("ko-KR");
                if (code == "zh-TW") return CultureInfo.GetCultureInfo("zh-TW");
                return CultureInfo.GetCultureInfo("zh-CN");
            }
            catch { return CultureInfo.InvariantCulture; }
        }

        // =========================================================================
        // AUTHENTIC 10-REGION HOLIDAY ENGINE (Lunar + Solar + Equinox + Easter Computus!)
        // =========================================================================
        private static DateTime ComputeGregorianEaster(int year)
        {
            int a = year % 19;
            int b = year / 100;
            int c = year % 100;
            int d = b / 4;
            int e = b % 4;
            int f = (b + 8) / 25;
            int g = (b - f + 1) / 3;
            int h = (19 * a + b - d - g + 15) % 30;
            int i = c / 4;
            int k = c % 4;
            int l = (32 + 2 * e + 2 * i - h - k) % 7;
            int m = (a + 11 * h + 22 * l) / 451;
            int month = (h + l - 7 * m + 114) / 31;
            int day = ((h + l - 7 * m + 114) % 31) + 1;
            return new DateTime(year, month, day);
        }

        private static bool IsNthWeekday(DateTime dt, int month, DayOfWeek dow, int n)
        {
            return dt.Month == month && dt.DayOfWeek == dow && ((dt.Day - 1) / 7 + 1) == n;
        }

        private static bool IsLastWeekday(DateTime dt, int month, DayOfWeek dow)
        {
            return dt.Month == month && dt.DayOfWeek == dow && dt.AddDays(7).Month != month;
        }

        public static string ToTraditionalSolarTerm(string scTerm)
        {
            if (string.IsNullOrEmpty(scTerm)) return scTerm;
            switch (scTerm)
            {
                case "惊蛰": return "驚蟄";
                case "谷雨": return "穀雨";
                case "小满": return "小滿";
                case "芒种": return "芒種";
                case "处暑": return "處暑";
                default: return scTerm;
            }
        }

        public static string ToTraditionalLunar(string sc)
        {
            if (string.IsNullOrEmpty(sc)) return sc;
            return sc.Replace("闰", "閏").Replace("腊", "臘").Replace("龙", "龍").Replace("马", "馬").Replace("鸡", "雞").Replace("猪", "豬");
        }

        public static void ResolveRegionalHoliday(
            DateTime dt,
            int lunarMonth,
            int lunarDay,
            bool isLunarLeap,
            bool isLunarNewYearsEve,
            string cnFestival,
            bool cnMajor,
            string cnSolarTerm,
            out string festival,
            out bool isMajor,
            out string solarTermOut)
        {
            string code = CurrentCode;
            festival = null;
            isMajor = false;
            solarTermOut = null;
            int m = dt.Month;
            int d = dt.Day;

            if (code == "zh-CN")
            {
                festival = cnFestival;
                isMajor = cnMajor;
                solarTermOut = cnSolarTerm;
                return;
            }

            if (code == "zh-TW")
            {
                solarTermOut = ToTraditionalSolarTerm(cnSolarTerm);
                if (isLunarNewYearsEve) { festival = "除夕"; isMajor = true; return; }
                if (!isLunarLeap && lunarMonth > 0)
                {
                    if (lunarMonth == 1 && lunarDay == 1) { festival = "春節"; isMajor = true; return; }
                    if (lunarMonth == 1 && lunarDay == 15) { festival = "元宵節"; isMajor = true; return; }
                    if (lunarMonth == 5 && lunarDay == 5) { festival = "端午節"; isMajor = true; return; }
                    if (lunarMonth == 7 && lunarDay == 7) { festival = "七夕"; isMajor = true; return; }
                    if (lunarMonth == 7 && lunarDay == 15) { festival = "中元節"; return; }
                    if (lunarMonth == 8 && lunarDay == 15) { festival = "中秋節"; isMajor = true; return; }
                    if (lunarMonth == 9 && lunarDay == 9) { festival = "重陽節"; return; }
                    if (lunarMonth == 12 && lunarDay == 8) { festival = "臘八節"; return; }
                }
                if (cnSolarTerm == "清明") { festival = "清明節"; isMajor = true; return; }
                if (m == 1 && d == 1) { festival = "元旦"; isMajor = true; }
                else if (m == 2 && d == 14) { festival = "情人節"; }
                else if (m == 2 && d == 28) { festival = "和平紀念日"; isMajor = true; }
                else if (m == 4 && d == 4) { festival = "兒童節"; isMajor = true; }
                else if (m == 5 && d == 1) { festival = "勞動節"; isMajor = true; }
                else if (m == 9 && d == 28) { festival = "教師節"; }
                else if (m == 10 && d == 10) { festival = "國慶日"; isMajor = true; }
                else if (m == 10 && d == 31) { festival = "萬聖夜"; }
                else if (m == 12 && d == 24) { festival = "平安夜"; }
                else if (m == 12 && d == 25) { festival = "聖誕節"; isMajor = true; }
                else if (IsNthWeekday(dt, 5, DayOfWeek.Sunday, 2)) { festival = "母親節"; }
                else if (m == 8 && d == 8) { festival = "父親節"; }
                return;
            }

            if (code == "ja")
            {
                if (cnSolarTerm == "立春" || cnSolarTerm == "夏至" || cnSolarTerm == "冬至" || cnSolarTerm == "立夏" || cnSolarTerm == "立秋" || cnSolarTerm == "立冬")
                    solarTermOut = cnSolarTerm;

                if (m == 1 && d == 1) { festival = "元日"; isMajor = true; }
                else if (IsNthWeekday(dt, 1, DayOfWeek.Monday, 2)) { festival = "成人の日"; isMajor = true; }
                else if (m == 2 && d == 3) { festival = "節分"; }
                else if (m == 2 && d == 11) { festival = "建国記念日"; isMajor = true; }
                else if (m == 2 && d == 14) { festival = "バレンタイン"; }
                else if (m == 2 && d == 23) { festival = "天皇誕生日"; isMajor = true; }
                else if (m == 3 && d == 3) { festival = "ひな祭り"; }
                else if (cnSolarTerm == "春分") { festival = "春分の日"; isMajor = true; }
                else if (m == 4 && d == 29) { festival = "昭和の日"; isMajor = true; }
                else if (m == 5 && d == 3) { festival = "憲法記念日"; isMajor = true; }
                else if (m == 5 && d == 4) { festival = "みどりの日"; isMajor = true; }
                else if (m == 5 && d == 5) { festival = "こどもの日"; isMajor = true; }
                else if (IsNthWeekday(dt, 5, DayOfWeek.Sunday, 2)) { festival = "母の日"; }
                else if (IsNthWeekday(dt, 6, DayOfWeek.Sunday, 3)) { festival = "父の日"; }
                else if (m == 7 && d == 7) { festival = "七夕"; }
                else if (IsNthWeekday(dt, 7, DayOfWeek.Monday, 3)) { festival = "海の日"; isMajor = true; }
                else if (m == 8 && d == 11) { festival = "山の日"; isMajor = true; }
                else if (IsNthWeekday(dt, 9, DayOfWeek.Monday, 3)) { festival = "敬老の日"; isMajor = true; }
                else if (cnSolarTerm == "秋分") { festival = "秋分の日"; isMajor = true; }
                else if (IsNthWeekday(dt, 10, DayOfWeek.Monday, 2)) { festival = "スポーツの日"; isMajor = true; }
                else if (m == 10 && d == 31) { festival = "ハロウィン"; }
                else if (m == 11 && d == 3) { festival = "文化の日"; isMajor = true; }
                else if (m == 11 && d == 23) { festival = "勤労感謝"; isMajor = true; }
                else if (m == 12 && d == 24) { festival = "イブ"; }
                else if (m == 12 && d == 25) { festival = "クリスマス"; isMajor = true; }
                else if (m == 12 && d == 31) { festival = "大晦日"; }
                return;
            }

            if (code == "ko")
            {
                if (isLunarNewYearsEve) { festival = "설 연휴"; isMajor = true; return; }
                if (!isLunarLeap && lunarMonth > 0)
                {
                    if (lunarMonth == 1 && lunarDay == 1) { festival = "설날"; isMajor = true; return; }
                    if (lunarMonth == 1 && lunarDay == 2) { festival = "설 연휴"; return; }
                    if (lunarMonth == 1 && lunarDay == 15) { festival = "대보름"; return; }
                    if (lunarMonth == 4 && lunarDay == 8) { festival = "석가탄신일"; isMajor = true; return; }
                    if (lunarMonth == 8 && lunarDay == 15) { festival = "추석"; isMajor = true; return; }
                }
                if (m == 1 && d == 1) { festival = "신정"; isMajor = true; }
                else if (m == 2 && d == 14) { festival = "발렌타인"; }
                else if (m == 3 && d == 1) { festival = "삼일절"; isMajor = true; }
                else if (m == 5 && d == 5) { festival = "어린이날"; isMajor = true; }
                else if (m == 5 && d == 8) { festival = "어버이날"; }
                else if (m == 6 && d == 6) { festival = "현충일"; isMajor = true; }
                else if (m == 8 && d == 15) { festival = "광복절"; isMajor = true; }
                else if (m == 10 && d == 3) { festival = "개천절"; isMajor = true; }
                else if (m == 10 && d == 9) { festival = "한글날"; isMajor = true; }
                else if (m == 12 && d == 24) { festival = "크리스마스 이브"; }
                else if (m == 12 && d == 25) { festival = "성탄절"; isMajor = true; }
                return;
            }

            DateTime easter = ComputeGregorianEaster(dt.Year);

            if (code == "es")
            {
                if (m == 1 && d == 1) { festival = "Año Nuevo"; isMajor = true; }
                else if (m == 1 && d == 6) { festival = "Reyes"; isMajor = true; }
                else if (m == 2 && d == 14) { festival = "S. Valentín"; }
                else if (dt.Date == easter.AddDays(-2)) { festival = "V. Santo"; isMajor = true; }
                else if (dt.Date == easter) { festival = "Pascua"; isMajor = true; }
                else if (m == 5 && d == 1) { festival = "Trabajo"; isMajor = true; }
                else if (m == 8 && d == 15) { festival = "Asunción"; }
                else if (m == 10 && d == 12) { festival = "Hispanidad"; isMajor = true; }
                else if (m == 11 && d == 1) { festival = "T. Santos"; }
                else if (m == 12 && d == 24) { festival = "Nochebuena"; }
                else if (m == 12 && d == 25) { festival = "Navidad"; isMajor = true; }
                else if (m == 12 && d == 31) { festival = "Nochevieja"; }
                return;
            }

            if (code == "fr")
            {
                if (m == 1 && d == 1) { festival = "Nouvel An"; isMajor = true; }
                else if (m == 2 && d == 14) { festival = "St-Valentin"; }
                else if (dt.Date == easter) { festival = "Pâques"; isMajor = true; }
                else if (m == 5 && d == 1) { festival = "1er Mai"; isMajor = true; }
                else if (m == 5 && d == 8) { festival = "Victoire 45"; isMajor = true; }
                else if (m == 7 && d == 14) { festival = "14 Juillet"; isMajor = true; }
                else if (m == 8 && d == 15) { festival = "Assomption"; }
                else if (m == 11 && d == 1) { festival = "Toussaint"; }
                else if (m == 11 && d == 11) { festival = "Armistice"; isMajor = true; }
                else if (m == 12 && d == 24) { festival = "Réveillon"; }
                else if (m == 12 && d == 25) { festival = "Noël"; isMajor = true; }
                return;
            }

            if (code == "de")
            {
                if (m == 1 && d == 1) { festival = "Neujahr"; isMajor = true; }
                else if (m == 2 && d == 14) { festival = "Valentin"; }
                else if (dt.Date == easter.AddDays(-2)) { festival = "Karfreitag"; isMajor = true; }
                else if (dt.Date == easter) { festival = "Ostern"; isMajor = true; }
                else if (m == 5 && d == 1) { festival = "Tag d. Arb."; isMajor = true; }
                else if (m == 10 && d == 3) { festival = "Tag d. Einh."; isMajor = true; }
                else if (m == 11 && d == 1) { festival = "Allerheil."; }
                else if (m == 12 && d == 6) { festival = "Nikolaus"; }
                else if (m == 12 && d == 24) { festival = "Heiligabend"; isMajor = true; }
                else if (m == 12 && d == 25) { festival = "Weihnacht."; isMajor = true; }
                else if (m == 12 && d == 31) { festival = "Silvester"; }
                return;
            }

            if (code == "ru")
            {
                if (m == 1 && d == 1) { festival = "Новый год"; isMajor = true; }
                else if (m == 1 && d == 7) { festival = "Рождество"; isMajor = true; }
                else if (m == 2 && d == 14) { festival = "14 Февр."; }
                else if (m == 2 && d == 23) { festival = "23 Февр."; isMajor = true; }
                else if (m == 3 && d == 8) { festival = "8 Марта"; isMajor = true; }
                else if (m == 5 && d == 1) { festival = "1 Мая"; isMajor = true; }
                else if (m == 5 && d == 9) { festival = "День Победы"; isMajor = true; }
                else if (m == 6 && d == 12) { festival = "День России"; isMajor = true; }
                else if (m == 11 && d == 4) { festival = "Единство"; isMajor = true; }
                else if (m == 12 && d == 31) { festival = "Канун НГ"; }
                return;
            }

            if (code == "pt")
            {
                if (m == 1 && d == 1) { festival = "Ano Novo"; isMajor = true; }
                else if (dt.Date == easter.AddDays(-47)) { festival = "Carnaval"; isMajor = true; }
                else if (dt.Date == easter.AddDays(-2)) { festival = "Sexta Santa"; isMajor = true; }
                else if (dt.Date == easter) { festival = "Páscoa"; isMajor = true; }
                else if (m == 4 && d == 21) { festival = "Tiradentes"; isMajor = true; }
                else if (m == 5 && d == 1) { festival = "Trabalho"; isMajor = true; }
                else if (m == 6 && d == 12) { festival = "Namorados"; }
                else if (m == 9 && d == 7) { festival = "Independ."; isMajor = true; }
                else if (m == 10 && d == 12) { festival = "Aparecida"; isMajor = true; }
                else if (m == 11 && d == 2) { festival = "Finados"; }
                else if (m == 11 && d == 15) { festival = "República"; isMajor = true; }
                else if (m == 12 && d == 24) { festival = "Véspera"; }
                else if (m == 12 && d == 25) { festival = "Natal"; isMajor = true; }
                return;
            }

            // Default: English (International / US / UK)
            if (m == 1 && d == 1) { festival = "New Year"; isMajor = true; }
            else if (m == 2 && d == 14) { festival = "Valentine"; }
            else if (m == 3 && d == 17) { festival = "St. Patrick"; }
            else if (dt.Date == easter.AddDays(-2)) { festival = "Good Friday"; }
            else if (dt.Date == easter) { festival = "Easter"; isMajor = true; }
            else if (IsNthWeekday(dt, 5, DayOfWeek.Sunday, 2)) { festival = "Mother's"; }
            else if (IsLastWeekday(dt, 5, DayOfWeek.Monday)) { festival = "Memorial"; isMajor = true; }
            else if (IsNthWeekday(dt, 6, DayOfWeek.Sunday, 3)) { festival = "Father's"; }
            else if (m == 7 && d == 4) { festival = "July 4th"; isMajor = true; }
            else if (IsNthWeekday(dt, 9, DayOfWeek.Monday, 1)) { festival = "Labor Day"; isMajor = true; }
            else if (m == 10 && d == 31) { festival = "Halloween"; }
            else if (IsNthWeekday(dt, 11, DayOfWeek.Thursday, 4)) { festival = "Thanksgiv."; isMajor = true; }
            else if (m == 12 && d == 24) { festival = "Xmas Eve"; }
            else if (m == 12 && d == 25) { festival = "Christmas"; isMajor = true; }
            else if (m == 12 && d == 26) { festival = "Boxing Day"; }
        }

        // =========================================================================
        // 10-LANGUAGE CURATED UI STRING TABLE
        // Columns: [0]zh-CN, [1]zh-TW, [2]en, [3]ja, [4]ko, [5]es, [6]fr, [7]de, [8]ru, [9]pt
        // =========================================================================
        private static readonly Dictionary<string, string[]> _dict = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            // Language selector
            { "lang_section", new[] { "界面语言与本土化适配（10 种语言 · 实时生效）", "介面語言與在地化適配（10 種語言 · 即時生效）", "Language & Regional Adaptation (10 Languages · Instant)", "表示言語と地域ローカライズ（10言語・即時反映）", "표시 언어 및 현지화 설정 (10개 언어 · 즉시 적용)", "Idioma y adaptación regional (10 idiomas · Al instante)", "Langue et adaptation régionale (10 langues · Instantané)", "Sprache & regionale Anpassung (10 Sprachen · Sofort)", "Язык и региональная адаптация (10 языков · Сразу)", "Idioma e adaptação regional (10 idiomas · Instantâneo)" } },
            { "lang_auto",    new[] { "自动跟随系统", "自動跟隨系統", "Auto (System)", "システム自動", "시스템 자동", "Automático", "Automatique", "Automatisch", "Авто (Система)", "Automático" } },

            // Greetings & Relative Time
            { "greet_morning",   new[] { "早上好", "早安", "Good morning", "おはようございます", "좋은 아침이에요", "Buenos días", "Bonjour", "Guten Morgen", "Доброе утро", "Bom dia" } },
            { "greet_noon",      new[] { "中午好", "午安", "Good afternoon", "こんにちは", "점심 맛있게 드세요", "Buenas tardes", "Bon après-midi", "Guten Tag", "Добрый день", "Boa tarde" } },
            { "greet_afternoon", new[] { "下午好", "下午好", "Good afternoon", "こんにちは", "좋은 오후예요", "Buenas tardes", "Bon après-midi", "Guten Tag", "Добрый день", "Boa tarde" } },
            { "greet_evening",   new[] { "晚上好", "晚安", "Good evening", "こんばんは", "좋은 저녁이에요", "Buenas noches", "Bonsoir", "Guten Abend", "Добрый вечер", "Boa noite" } },
            { "rel_today",       new[] { "今天", "今天", "Today", "今日", "오늘", "Hoy", "Aujourd'hui", "Heute", "Сегодня", "Hoje" } },
            { "rel_tomorrow",    new[] { "明天", "明天", "Tomorrow", "明日", "내일", "Mañana", "Demain", "Morgen", "Завтра", "Amanhã" } },
            { "rel_yesterday",   new[] { "昨天", "昨天", "Yesterday", "昨日", "어제", "Ayer", "Hier", "Gestern", "Вчера", "Ontem" } },
            { "rel_in_days",     new[] { "{0} 天后", "{0} 天後", "In {0}d", "{0}日後", "{0}일 후", "En {0} d.", "Dans {0} j.", "In {0} T.", "Через {0} дн.", "Em {0} d." } },
            { "rel_days_ago",    new[] { "{0} 天前", "{0} 天前", "{0}d ago", "{0}日前", "{0}일 전", "Hace {0} d.", "Il y a {0} j.", "Vor {0} T.", "{0} дн. назад", "Há {0} d." } },
            { "fest_countdown_fmt", new[] { "距{0} {1}天", "距{0} {1}天", "{0} in {1}d", "{0}まで{1}日", "{0} D-{1}", "{0} en {1}d", "{0} dans {1}j", "{0} in {1}T", "{0}: {1} дн.", "{0} em {1}d" } },
            { "lunar_prefix",    new[] { "农历", "農曆", "", "", "음 ", "", "", "", "", "" } },
            { "year_suffix",     new[] { "年", "年", "", "年", "년", "", "", "", "", "" } },

            // System App Display Names & Categories
            { "app_explorer",     new[] { "文件资源管理器", "檔案總管", "File Explorer", "エクスプローラー", "파일 탐색기", "Explorador", "Explorateur", "Explorer", "Проводник", "Explorador" } },
            { "app_thispc",       new[] { "此电脑", "本機", "This PC", "PC", "내 PC", "Este equipo", "Ce PC", "Dieser PC", "Этот ПК", "Este Computador" } },
            { "app_settings",     new[] { "系统设置", "系統設定", "Settings", "設定", "설정", "Configuración", "Paramètres", "Einstellungen", "Параметры", "Configurações" } },
            { "app_controlpanel", new[] { "控制面板", "控制台", "Control Panel", "コントロールパネル", "제어판", "Panel de control", "Panneau de config.", "Systemsteuerung", "Панель управления", "Painel de Controle" } },
            { "app_taskmgr",      new[] { "任务管理器", "工作管理員", "Task Manager", "タスクマネージャー", "작업 관리자", "Admin. tareas", "Gest. des tâches", "Task-Manager", "Диспетчер задач", "Gerenc. Tarefas" } },
            { "app_terminal",     new[] { "终端", "終端機", "Terminal", "ターミナル", "터미널", "Terminal", "Terminal", "Terminal", "Терминал", "Terminal" } },
            { "app_notepad",      new[] { "记事本", "記事本", "Notepad", "メモ帳", "메모장", "Bloc de notas", "Bloc-notes", "Editor", "Блокнот", "Bloco de Notas" } },
            { "app_calc",         new[] { "计算器", "小算盤", "Calculator", "電卓", "계산기", "Calculadora", "Calculatrice", "Rechner", "Калькулятор", "Calculadora" } },
            { "app_customizer",   new[] { "自定义中心", "自訂中心", "Customize", "カスタマイズ", "사용자 지정", "Personalizar", "Personnaliser", "Anpassen", "Настройки", "Personalizar" } },
            { "app_recyclebin",   new[] { "回收站", "資源回收筒", "Recycle Bin", "ごみ箱", "휴지통", "Papelera", "Corbeille", "Papierkorb", "Корзина", "Lixeira" } },
            { "cat_all",          new[] { "全部", "全部", "All", "すべて", "전체", "Todo", "Tout", "Alle", "Все", "Tudo" } },
            { "cat_sys",          new[] { "系统应用", "系統應用", "System", "システム", "시스템", "Sistema", "Système", "System", "Система", "Sistema" } },
            { "cat_dev",          new[] { "AI与开发", "AI與開發", "AI & Dev", "AI・開発", "AI·개발", "IA y Dev", "IA & Dev", "KI & Dev", "ИИ и Разраб.", "IA e Dev" } },
            { "cat_office",       new[] { "创作与办公", "創作與辦公", "Work & Create", "仕事・制作", "업무·창작", "Oficina", "Bureautique", "Büro & Kreativ", "Офис", "Trabalho" } },
            { "cat_game",         new[] { "游戏与娱乐", "遊戲與娛樂", "Games & Media", "ゲーム・娯楽", "게임·엔터", "Juegos", "Jeux & Média", "Spiele & Medien", "Игры и Медиа", "Jogos e Mídia" } },
            { "cat_tools",        new[] { "系统与工具", "系統與工具", "Utilities", "ツール", "유틸리티", "Utilidades", "Utilitaires", "Werkzeuge", "Утилиты", "Utilitários" } },
            { "cat_browser",      new[] { "浏览器", "瀏覽器", "Browser", "ブラウザ", "브라우저", "Navegador", "Navigateur", "Browser", "Браузер", "Navegador" } },
            { "cat_social",       new[] { "社交", "社交", "Social", "SNS", "소셜", "Social", "Social", "Soziales", "Общение", "Social" } },
            { "cat_common",       new[] { "常用", "常用", "Pinned", "よく使う", "자주 사용", "Frecuentes", "Favoris", "Häufig", "Частые", "Comuns" } },
            { "cat_custom",       new[] { "自定义", "自訂", "Custom", "カスタム", "사용자 지정", "Personalizado", "Perso", "Benutzerdef.", "Свои", "Personalizado" } },

            // Control Center
            { "cc_wifi",            new[] { "WLAN 网络", "Wi-Fi 網路", "Wi-Fi", "Wi-Fi", "Wi-Fi", "Wi-Fi", "Wi-Fi", "WLAN", "Wi-Fi", "Wi-Fi" } },
            { "cc_wifi_sub",        new[] { "管理连接与代理", "管理連線與代理", "Network & proxy", "接続とプロキシ", "네트워크 및 프록시", "Red y proxy", "Réseau et proxy", "Netzwerk & Proxy", "Сеть и прокси", "Rede e proxy" } },
            { "cc_bt",              new[] { "蓝牙设备", "藍牙裝置", "Bluetooth", "Bluetooth", "블루투스", "Bluetooth", "Bluetooth", "Bluetooth", "Bluetooth", "Bluetooth" } },
            { "cc_bt_sub",          new[] { "耳机与外设连接", "耳機與周邊連線", "Audio & devices", "イヤホン・周辺機器", "오디오 및 기기", "Audio y equipos", "Audio & appareils", "Audio & Geräte", "Аудио и устр.", "Áudio e disp." } },
            { "cc_settings",        new[] { "系统设置", "系統設定", "Settings", "システム設定", "시스템 설정", "Configuración", "Paramètres", "Einstellungen", "Параметры", "Configurações" } },
            { "cc_settings_sub",    new[] { "Windows 设置", "Windows 設定", "Windows Settings", "Windows 設定", "Windows 설정", "Ajustes Windows", "Réglages Windows", "Windows-Einst.", "Параметры Win", "Ajustes Windows" } },
            { "cc_night",           new[] { "夜间模式", "夜間光線", "Night Light", "夜間モード", "야간 모드", "Luz nocturna", "Éclairage noct.", "Nachtmodus", "Ночной свет", "Luz noturna" } },
            { "cc_night_on",        new[] { "已开启 · 暖屏护眼", "已開啟 · 暖屏護眼", "On · Warm eye care", "オン・ブルーライト軽減", "켜짐 · 눈 보호", "Activada · Cálida", "Activé · Confort", "An · Augenschutz", "Вкл. · Тёплый", "Ativada · Suave" } },
            { "cc_night_off",       new[] { "已关闭 · 点击直开", "已關閉 · 點擊開啟", "Off · Click to enable", "オフ・クリックで切替", "꺼짐 · 클릭해 켜기", "Desactivada · Activar", "Désactivé · Cliquer", "Aus · Zum Aktivieren", "Выкл. · Включить", "Desativada · Ativar" } },
            { "cc_muted",           new[] { "静音", "靜音", "Mute", "消音", "음소거", "Sil.", "Muet", "Stumm", "Без зв.", "Mudo" } },
            { "cc_no_media",        new[] { "未播放媒体", "未播放媒體", "No media playing", "再生中のメディアなし", "재생 중인 미디어 없음", "Sin reproducción", "Aucun média", "Keine Wiedergabe", "Нет медиа", "Sem mídia" } },
            { "cc_no_media_sub",    new[] { "点击左侧封面切换媒体", "點擊封面切換媒體", "Click cover to switch", "カバーをクリックして切替", "커버를 눌러 소스 전환", "Pulsa portada para cambiar", "Cliquer pour changer", "Cover klicken z. Wechseln", "Нажмите для смены", "Clique na capa p/ trocar" } },

            // Calendar & Notification Center
            { "cal_notif_title",    new[] { "通知与日程", "通知與行事曆", "Notifications & Tasks", "通知と予定", "알림 및 일정", "Notificaciones", "Notifications", "Benachrichtigungen", "Уведомления", "Notificações" } },
            { "cal_notif_settings", new[] { "通知设置", "通知設定", "Settings", "通知設定", "알림 설정", "Ajustes", "Réglages", "Einst.", "Настройки", "Ajustes" } },
            { "cal_sys_notif",      new[] { "系统通知", "系統通知", "Win Notif", "通知", "시스템 알림", "Sistema", "Système", "System", "Система", "Sistema" } },
            { "cal_no_todo",        new[] { "暂无未完成提醒 · 右上角可直达 Windows 通知", "暫無未完成提醒 · 右上角可直達系統通知", "All caught up · Open Windows Notifications above", "未完了タスクなし・右上から Windows 通知へ", "남은 할 일 없음 · 우측 상단에서 시스템 알림 열기", "Todo al día · Abre notificaciones arriba", "Aucun rappel · Notifications Windows en haut", "Alles erledigt · Windows-Benachrichtigungen oben", "Нет задач · Уведомления Windows сверху", "Tudo em dia · Notificações do Windows acima" } },
            { "cal_today_btn",      new[] { "今天", "今天", "Today", "今日", "오늘", "Hoy", "Auj.", "Heute", "Сегодня", "Hoje" } },
            { "cal_focus_btn",      new[] { "▶  专注时段", "▶  專注時段", "▶  Focus", "▶  フォーカス", "▶  집중 세션", "▶  Concentración", "▶  Concentration", "▶  Fokus", "▶  Фокус", "▶  Foco" } },
            { "cal_focus_label",    new[] { "时钟与专注会话", "時鐘與專注工作階段", "Clock & Focus Sessions", "時計とフォーカス", "시계 및 집중 세션", "Reloj y enfoque", "Horloge et focus", "Uhr & Fokuszeit", "Часы и фокус", "Relógio e Foco" } },

            // Tray & Window Switcher & Task Overview & Brightness
            { "tray_title",         new[] { "系统托盘", "系統匣", "System Tray", "システムトレイ", "시스템 트레이", "Bandeja", "Zone notif.", "Infobereich", "Системный трей", "Bandeja" } },
            { "tray_empty",         new[] { "当前没有系统托盘图标", "目前沒有系統匣圖示", "No tray icons found", "トレイアイコンがありません", "시스템 트레이 아이콘이 없습니다", "No hay iconos en la bandeja", "Aucune icône système", "Keine Infobereich-Symbole", "Нет значков в трее", "Nenhum ícone na bandeja" } },
            { "ws_close_all",       new[] { "全部关闭", "全部關閉", "Close All", "すべて閉じる", "모두 닫기", "Cerrar todo", "Tout fermer", "Alle schließen", "Закрыть все", "Fechar tudo" } },
            { "ws_new_win",         new[] { "+ 新建窗口", "+ 新增視窗", "+ New Window", "+ 新規ウィンドウ", "+ 새 창", "+ Nueva ventana", "+ Nouvelle fenêtre", "+ Neues Fenster", "+ Новое окно", "+ Nova janela" } },
            { "ws_pages_fmt",       new[] { "· {0} 个打开的页面", "· {0} 個開啟的視窗", "· {0} open windows", "· {0} 個のウィンドウ", "· 열린 창 {0}개", "· {0} ventanas", "· {0} fenêtres", "· {0} Fenster", "· {0} окон", "· {0} janelas" } },
            { "ws_minimized",       new[] { "已最小化 · 点击还原", "已最小化 · 點擊還原", "Minimized · Click to restore", "最小化・クリックで復元", "최소화됨 · 눌러서 복원", "Minimizada · Restaurar", "Réduite · Cliquer", "Minimiert · Wiederherstellen", "Свёрнуто · Нажмите", "Minimizada · Restaurar" } },
            { "ws_loading",         new[] { "加载实时预览...", "載入即時預覽…", "Loading preview...", "プレビュー読込中...", "미리보기 로드 중...", "Cargando vista...", "Chargement...", "Vorschau lädt...", "Загрузка...", "Carregando..." } },
            { "ws_click_switch",    new[] { "点击切换至此页面", "點擊切換至此視窗", "Click to switch", "クリックして切替", "클릭하여 전환", "Clic para cambiar", "Cliquer pour basculer", "Zum Wechseln klicken", "Нажмите для перехода", "Clique para alternar" } },
            { "ov_title",           new[] { "已打开窗口", "已開啟視窗", "Open Windows", "開いているウィンドウ", "열린 창", "Ventanas abiertas", "Fenêtres ouvertes", "Geöffnete Fenster", "Открытые окна", "Janelas abertas" } },
            { "ov_filter_ph",       new[] { "筛选窗口…", "篩選視窗…", "Filter windows...", "ウィンドウを検索…", "창 필터링…", "Filtrar ventanas…", "Filtrer les fenêtres…", "Fenster filtern…", "Фильтр окон…", "Filtrar janelas…" } },
            { "ov_no_match",        new[] { "无匹配窗口", "無符合的視窗", "No matching windows", "一致するウィンドウなし", "일치하는 창 없음", "Sin coincidencias", "Aucune fenêtre", "Keine Treffer", "Нет совпадений", "Sem resultados" } },
            { "mp_title",           new[] { "切换媒体", "切換媒體", "Switch Media", "メディア切替", "미디어 전환", "Cambiar medio", "Changer de média", "Medien wechseln", "Сменить медиа", "Trocar mídia" } },
            { "mp_active_fmt",      new[] { "{0} 个活跃媒体", "{0} 個活躍媒體", "{0} active", "{0} 件再生中", "활성 {0}개", "{0} activos", "{0} actifs", "{0} aktiv", "Активно: {0}", "{0} ativos" } },
            { "mp_none_short",      new[] { "暂无播放", "暫無播放", "Idle", "停止中", "재생 없음", "Inactivo", "Inactif", "Inaktiv", "Нет", "Parado" } },
            { "mp_playing",         new[] { "播放中", "播放中", "Playing", "再生中", "재생 중", "Reprod.", "Lecture", "Läuft", "Играет", "Tocando" } },
            { "mp_switch_player",   new[] { "点击切换至此播放器", "點擊切換至此播放器", "Click to select player", "クリックして選択", "눌러서 플레이어 선택", "Seleccionar reproductor", "Sélectionner ce lecteur", "Player auswählen", "Выбрать плеер", "Selecionar player" } },
            { "mp_video",           new[] { "视频播放", "影片播放", "Video playback", "動画再生", "동영상 재생", "Video", "Vidéo", "Video", "Видео", "Vídeo" } },
            { "mp_media",           new[] { "媒体播放", "媒體播放", "Media playback", "メディア再生", "미디어 재생", "Multimedia", "Média", "Medien", "Медиа", "Mídia" } },
            { "mp_empty",           new[] { "当前没有活跃媒体，可点击下方快速启动播放器", "目前沒有活躍媒體，可點擊下方快速啟動播放器", "No active media. Launch a player below.", "アクティブなメディアがありません。", "활성 미디어가 없습니다. 아래에서 플레이어를 실행하세요.", "No hay medios activos. Inicia un reproductor abajo.", "Aucun média actif. Lancez un lecteur ci-dessous.", "Keine aktiven Medien. Player unten starten.", "Нет активных медиа. Запустите плеер ниже.", "Nenhuma mídia ativa. Inicie um player abaixo." } },
            { "ddc_title",          new[] { "调整显示器亮度", "調整顯示器亮度", "Display Brightness", "ディスプレイ輝度", "모니터 밝기 조절", "Brillo de pantalla", "Luminosité d'écran", "Monitorhelligkeit", "Яркость монитора", "Brilho do monitor" } },
            { "ddc_loading",        new[] { "正在读取显示器硬件参数…", "正在讀取顯示器硬體參數…", "Reading monitor DDC/CI...", "モニター情報を取得中…", "모니터 DDC/CI 읽는 중…", "Leyendo monitor DDC/CI…", "Lecture DDC/CI…", "Lese Monitor-DDC/CI…", "Чтение DDC/CI…", "Lendo DDC/CI…" } },
            { "ddc_none",           new[] { "未检测到支持 DDC/CI 硬件调光的显示器", "未偵測到支援 DDC/CI 硬體調光的顯示器", "No DDC/CI monitor detected", "DDC/CI 対応モニターが見つかりません", "DDC/CI 지원 모니터를 찾을 수 없습니다", "No se detectó monitor DDC/CI", "Aucun écran DDC/CI détecté", "Kein DDC/CI-Monitor erkannt", "Монитор с DDC/CI не найден", "Nenhum monitor DDC/CI detectado" } },
            { "ddc_disabled",       new[] { "该显示器未开启 DDC/CI 调节", "此顯示器未開啟 DDC/CI 調整", "DDC/CI control unavailable on this display", "このモニターは DDC/CI 無効です", "이 모니터에서 DDC/CI가 비활성화됨", "DDC/CI no disponible", "DDC/CI non disponible", "DDC/CI nicht verfügbar", "DDC/CI недоступен", "DDC/CI indisponível" } },
            { "ddc_monitor_n",      new[] { "显示器 {0}", "顯示器 {0}", "Monitor {0}", "モニター {0}", "모니터 {0}", "Monitor {0}", "Écran {0}", "Monitor {0}", "Монитор {0}", "Monitor {0}" } },

            // Start Hub & Power Overlay
            { "start_search_ph",    new[] { "搜索应用、设置和文档...", "搜尋應用、設定與文件…", "Search apps, settings, files...", "アプリ・設定・ファイルを検索…", "앱, 설정 및 파일 검색…", "Buscar apps, ajustes, archivos…", "Rechercher applis, paramètres…", "Apps, Einstellungen suchen…", "Поиск приложений и файлов…", "Pesquisar apps e arquivos…" } },
            { "start_pinned",       new[] { "已固定", "已釘選", "Pinned", "ピン留め済み", "고정됨", "Anclados", "Épinglés", "Angeheftet", "Закреплено", "Fixados" } },
            { "start_all_apps",     new[] { "所有应用  ›", "所有應用  ›", "All Apps  ›", "すべて  ›", "모든 앱  ›", "Todas  ›", "Toutes  ›", "Alle Apps  ›", "Все  ›", "Todos  ›" } },
            { "start_utils",        new[] { "实用工具", "實用工具", "Quick Utilities", "ユーティリティ", "빠른 도구", "Utilidades", "Utilitaires", "Werkzeuge", "Утилиты", "Utilitários" } },
            { "util_clip",          new[] { "剪贴板历史", "剪貼簿歷程", "Clipboard", "クリップボード", "클립보드 기록", "Portapapeles", "Presse-papiers", "Zwischenablage", "Буфер обмена", "Área de transf." } },
            { "util_clip_sub",      new[] { "查看近期复制内容", "檢視近期複製內容", "Recent copied items", "コピー履歴を表示", "최근 복사한 항목", "Elementos recientes", "Éléments récents", "Letzte Einträge", "История копий", "Itens recentes" } },
            { "util_snip",          new[] { "屏幕截图", "螢幕擷取", "Screenshot", "スクリーンショット", "화면 캡처", "Captura", "Capture d'écran", "Screenshot", "Снимок экрана", "Captura de tela" } },
            { "util_snip_sub",      new[] { "快速区域或窗口截图", "快速區域或視窗擷取", "Snip region or window", "領域・ウィンドウ撮影", "영역 또는 창 캡처", "Recorte rápido", "Capture rapide", "Bereich aufnehmen", "Быстрый скриншот", "Recorte rápido" } },
            { "util_apps",          new[] { "应用与卸载", "應用與解除安裝", "Installed Apps", "アプリ管理", "앱 및 제거", "Aplicaciones", "Applications", "Installierte Apps", "Приложения", "Aplicativos" } },
            { "util_apps_sub",      new[] { "管理已安装软件与卸载", "管理已安裝軟體與移除", "Manage & uninstall", "管理とアンインストール", "설치된 앱 관리", "Gestionar y quitar", "Gérer et désinstaller", "Verwalten & entfernen", "Управление ПО", "Gerenciar apps" } },
            { "util_storage",       new[] { "磁盘与存储", "磁碟與儲存空間", "Storage", "ストレージ", "저장소 관리", "Almacenamiento", "Stockage", "Speicher", "Память и диски", "Armazenamento" } },
            { "util_storage_sub",   new[] { "查看 C/D 盘空间与清理", "檢視磁碟空間與清理", "Check space & cleanup", "空き容量とクリーンアップ", "디스크 공간 및 정리", "Espacio y limpieza", "Espace et nettoyage", "Speicher & Bereinigung", "Место на дисках", "Espaço e limpeza" } },
            { "pwr_title",          new[] { "电源控制", "電源控制", "Power", "電源コントロール", "전원 제어", "Energía", "Alimentation", "Energie", "Питание", "Energia" } },
            { "pwr_esc",            new[] { "按 Esc 取消", "按 Esc 取消", "Press Esc to cancel", "Esc でキャンセル", "Esc로 취소", "Esc para cancelar", "Échap pour annuler", "Esc zum Abbrechen", "Esc — отмена", "Esc para cancelar" } },
            { "pwr_lock",           new[] { "锁定", "鎖定", "Lock", "ロック", "잠금", "Bloquear", "Verrouiller", "Sperren", "Блокировка", "Bloquear" } },
            { "pwr_sleep",          new[] { "睡眠", "睡眠", "Sleep", "スリープ", "절전", "Suspender", "Veille", "Energie sparen", "Сон", "Suspender" } },
            { "pwr_restart",        new[] { "重启", "重新啟動", "Restart", "再起動", "다시 시작", "Reiniciar", "Redémarrer", "Neu starten", "Перезагрузка", "Reiniciar" } },
            { "pwr_shutdown",       new[] { "关机", "關機", "Shut down", "シャットダウン", "시스템 종료", "Apagar", "Arrêter", "Herunterfahren", "Выключение", "Desligar" } },
            { "pwr_hint",           new[] { "重启和关机需二次点击确认，避免误触", "重新啟動與關機需再次點擊確認，避免誤觸", "Click Restart or Shut down twice to confirm", "再起動・終了は誤操作防止のため2回クリック", "실수 방지를 위해 다시 시작/종료는 두 번 클릭하세요", "Haz doble clic en Reiniciar o Apagar para confirmar", "Double-cliquez sur Redémarrer ou Arrêter pour confirmer", "Zum Bestätigen doppelt auf Neustart/Herunterfahren klicken", "Нажмите дважды для подтверждения перезагрузки или выключения", "Clique duas vezes em Reiniciar ou Desligar para confirmar" } },
            { "pwr_confirm",        new[] { "确认{0}", "確認{0}", "Confirm", "{0}を実行", "{0} 확인", "Confirmar", "Confirmer", "Bestätigen", "Подтвердить", "Confirmar" } },
            { "pwr_confirm_hint",   new[] { "再次点击「确认{0}」即可立即执行，按 Esc 取消", "再次點擊「確認{0}」立即執行，按 Esc 取消", "Click again to {0} immediately, or Esc to cancel", "もう一度クリックして{0}、Escでキャンセル", "한 번 더 눌러 {0} 실행 (Esc 취소)", "Pulsa de nuevo para {0} ahora, Esc para cancelar", "Cliquez à nouveau pour {0}, Échap pour annuler", "Erneut klicken für {0}, Esc zum Abbrechen", "Нажмите ещё раз для подтверждения (Esc — отмена)", "Clique novamente para {0} agora, Esc para cancelar" } },

            // Desktop File Zone (Shelf) & QuickLook
            { "shelf_title",        new[] { "桌面文件", "桌面檔案", "Desktop Files", "デスクトップ", "데스크톱 파일", "Escritorio", "Bureau", "Desktop-Ablage", "Рабочий стол", "Área de Trab." } },
            { "shelf_back",         new[] { "‹ 返回", "‹ 返回", "‹ Back", "‹ 戻る", "‹ 뒤로", "‹ Atrás", "‹ Retour", "‹ Zurück", "‹ Назад", "‹ Voltar" } },
            { "shelf_search_ph",    new[] { "输入关键词快速定位桌面文件…", "輸入關鍵字快速定位桌面檔案…", "Filter desktop files...", "ファイルを素早く検索…", "파일 빠른 검색…", "Filtrar archivos…", "Filtrer les fichiers…", "Dateien filtern…", "Поиск файлов…", "Filtrar arquivos…" } },
            { "shelf_cat_all",      new[] { "全部", "全部", "All", "すべて", "전체", "Todo", "Tout", "Alle", "Все", "Tudo" } },
            { "shelf_cat_img",      new[] { "图片", "圖片", "Images", "画像", "이미지", "Imágenes", "Images", "Bilder", "Фото", "Imagens" } },
            { "shelf_cat_doc",      new[] { "文档", "文件", "Docs", "書類", "문서", "Docs", "Docs", "Doks", "Доки", "Docs" } },
            { "shelf_cat_media",    new[] { "影音", "影音", "Media", "メディア", "미디어", "Medios", "Médias", "Medien", "Медиа", "Mídia" } },
            { "shelf_cat_folder",   new[] { "文件夹", "資料夾", "Folders", "フォルダ", "폴더", "Carpetas", "Dossiers", "Ordner", "Папки", "Pastas" } },
            { "shelf_empty_hint",   new[] { "拖放图片或文档到此处，或 Ctrl+V 直接粘贴截图", "拖放圖片或文件至此，或 Ctrl+V 直接貼上截圖", "Drop files here or press Ctrl+V to paste screenshots", "ファイルをドロップ、または Ctrl+V で画像を貼付", "파일을 끌어놓거나 Ctrl+V로 스크린샷 붙여넣기", "Arrastra archivos aquí o pulsa Ctrl+V para pegar", "Déposez des fichiers ici ou Ctrl+V pour coller", "Dateien hier ablegen oder Strg+V zum Einfügen", "Перетащите файлы или нажмите Ctrl+V", "Arraste arquivos aqui ou Ctrl+V para colar" } },
            { "shelf_empty_cat",    new[] { "当前分类下暂无文件", "目前分類下暫無檔案", "No files in this category", "このカテゴリにファイルなし", "이 카테고리에 파일 없음", "Sin archivos en esta categoría", "Aucun fichier ici", "Keine Dateien in dieser Kategorie", "В этой категории нет файлов", "Sem arquivos nesta categoria" } },
            { "shelf_no_match",     new[] { "没有匹配「{0}」的文件", "沒有符合「{0}」的檔案", "No files matching \"{0}\"", "「{0}」に一致するファイルなし", "'{0}'에 일치하는 파일 없음", "Sin archivos para \"{0}\"", "Aucun fichier pour « {0} »", "Keine Dateien für „{0}“", "Нет файлов по запросу «{0}»", "Nenhum arquivo para \"{0}\"" } },
            { "shelf_drop_move",    new[] { "松手放入当前桌面专区", "放開放入目前桌面專區", "Drop to place here", "ここにドロップ", "놓아서 여기에 추가", "Soltar para colocar aquí", "Déposer ici", "Hier ablegen", "Отпустите для переноса", "Solte para colocar aqui" } },
            { "shelf_drop_copy",    new[] { "松手复制到当前专区", "放開複製到目前專區", "Drop to copy here", "ここにコピー", "놓아서 여기에 복사", "Soltar para copiar aquí", "Déposer pour copier", "Hierher kopieren", "Отпустите для копирования", "Solte para copiar aqui" } },
            { "shelf_empty_badge",  new[] { "空", "空", "0", "空", "비어있음", "0", "0", "0", "0", "0" } },
            { "ql_open",            new[] { "打开", "開啟", "Open", "開く", "열기", "Abrir", "Ouvrir", "Öffnen", "Открыть", "Abrir" } },
            { "ql_locate",          new[] { "定位", "定位", "Locate", "場所", "위치", "Ubicar", "Afficher", "Zeigen", "Показать", "Localizar" } },
            { "ql_copy_img",        new[] { "复制图片", "複製圖片", "Copy Image", "画像をコピー", "이미지 복사", "Copiar imagen", "Copier l'image", "Bild kopieren", "Копировать", "Copiar imagem" } },
            { "ql_copy_txt",        new[] { "复制全文", "複製全文", "Copy Text", "全文コピー", "텍스트 복사", "Copiar texto", "Copier texte", "Text kopieren", "Копировать", "Copiar texto" } },
            { "ql_copied",          new[] { "已复制", "已複製", "Copied", "コピー済み", "복사됨", "Copiado", "Copié", "Kopiert", "Скопировано", "Copiado" } },
            { "ql_folder_items",    new[] { "文件夹 · {0} 项", "資料夾 · {0} 項", "Folder · {0} items", "フォルダ · {0} 項目", "폴더 · {0}개 항목", "Carpeta · {0} elem.", "Dossier · {0} élém.", "Ordner · {0} Elem.", "Папка · {0} элем.", "Pasta · {0} itens" } },
            { "ql_modified",        new[] { "{0}  ·  修改于 {1:yyyy/MM/dd HH:mm}", "{0}  ·  修改於 {1:yyyy/MM/dd HH:mm}", "{0}  ·  Modified {1:yyyy/MM/dd HH:mm}", "{0}  ·  更新 {1:yyyy/MM/dd HH:mm}", "{0}  ·  수정 {1:yyyy/MM/dd HH:mm}", "{0}  ·  Mod. {1:dd/MM/yyyy HH:mm}", "{0}  ·  Mod. {1:dd/MM/yyyy HH:mm}", "{0}  ·  Geänd. {1:dd.MM.yyyy HH:mm}", "{0}  ·  Изм. {1:dd.MM.yyyy HH:mm}", "{0}  ·  Mod. {1:dd/MM/yyyy HH:mm}" } },
            { "ql_folder_summary",  new[] { "包含 {0} 个子文件夹、{1} 个文件", "包含 {0} 個子資料夾、{1} 個檔案", "{0} folders, {1} files", "{0} 個のフォルダ、{1} 個のファイル", "폴더 {0}개, 파일 {1}개", "{0} carpetas, {1} archivos", "{0} dossiers, {1} fichiers", "{0} Ordner, {1} Dateien", "Папок: {0}, файлов: {1}", "{0} pastas, {1} arquivos" } },
            { "ql_folder_empty",    new[] { "此文件夹为空", "此資料夾為空", "This folder is empty", "このフォルダは空です", "이 폴더가 비어 있습니다", "Esta carpeta está vacía", "Ce dossier est vide", "Dieser Ordner ist leer", "Эта папка пуста", "Esta pasta está vazia" } },
            { "ql_meta_fmt",        new[] { "格式：{0}   ·   大小：{1}", "格式：{0}   ·   大小：{1}", "Type: {0}   ·   Size: {1}", "形式: {0}   ·   サイズ: {1}", "형식: {0}   ·   크기: {1}", "Tipo: {0}   ·   Tamaño: {1}", "Type : {0}   ·   Taille : {1}", "Typ: {0}   ·   Größe: {1}", "Тип: {0}   ·   Размер: {1}", "Tipo: {0}   ·   Tamanho: {1}" } },
            { "dlg_ok",             new[] { "确定", "確定", "OK", "OK", "확인", "Aceptar", "OK", "OK", "ОК", "OK" } },
            { "dlg_cancel",         new[] { "取消", "取消", "Cancel", "キャンセル", "취소", "Cancelar", "Annuler", "Abbrechen", "Отмена", "Cancelar" } },
            { "dlg_new_folder",     new[] { "新建文件夹", "新增資料夾", "New Folder", "新しいフォルダ", "새 폴더", "Nueva carpeta", "Nouveau dossier", "Neuer Ordner", "Новая папка", "Nova pasta" } },
            { "dlg_new_note",       new[] { "新建文本文档", "新增文字文件", "New Text File", "新しいテキスト", "새 텍스트 문서", "Nuevo texto", "Nouveau fichier texte", "Neue Textdatei", "Новый текст", "Novo arquivo" } },
            { "dlg_rename",         new[] { "重命名", "重新命名", "Rename", "名前の変更", "이름 바꾸기", "Renombrar", "Renommer", "Umbenennen", "Переименовать", "Renomear" } },
            { "shelf_m_quick",      new[] { "👁  快速预览（Space）", "👁  快速預覽（Space）", "👁  Quick Look (Space)", "👁  クイックルック (Space)", "👁  빠른 미리보기 (Space)", "👁  Vista rápida (Space)", "👁  Aperçu rapide (Space)", "👁  Schnellvorschau (Space)", "👁  Быстрый просмотр (Space)", "👁  Visualização rápida (Space)" } },
            { "shelf_m_open_in",    new[] { "📂  在专区中打开此文件夹", "📂  在專區中開啟此資料夾", "📂  Open Folder Here", "📂  ここでフォルダを開く", "📂  여기서 폴더 열기", "📂  Abrir carpeta aquí", "📂  Ouvrir le dossier ici", "📂  Ordner hier öffnen", "📂  Открыть папку здесь", "📂  Abrir pasta aqui" } },
            { "shelf_m_open_exp",   new[] { "在资源管理器中打开", "在檔案總管中開啟", "Open in File Explorer", "エクスプローラーで開く", "파일 탐색기에서 열기", "Abrir en Explorador", "Ouvrir dans l'Explorateur", "Im Explorer öffnen", "Открыть в Проводнике", "Abrir no Explorador" } },
            { "shelf_m_open",       new[] { "打开", "開啟", "Open", "開く", "열기", "Abrir", "Ouvrir", "Öffnen", "Открыть", "Abrir" } },
            { "shelf_m_copy_file",  new[] { "复制文件", "複製檔案", "Copy File", "ファイルをコピー", "파일 복사", "Copiar archivo", "Copier le fichier", "Datei kopieren", "Копировать файл", "Copiar arquivo" } },
            { "shelf_m_copy_img",   new[] { "复制图片内容", "複製圖片內容", "Copy Image Bitmap", "画像をコピー", "이미지 복사", "Copiar imagen", "Copier l'image", "Bild kopieren", "Копировать картинку", "Copiar imagem" } },
            { "shelf_m_copy_path",  new[] { "复制完整路径", "複製完整路徑", "Copy Full Path", "パスをコピー", "경로 복사", "Copiar ruta", "Copier le chemin", "Pfad kopieren", "Копировать путь", "Copiar caminho" } },
            { "shelf_m_reveal",     new[] { "在资源管理器中定位", "在檔案總管中定位", "Show in Explorer", "エクスプローラーで表示", "탐색기에서 위치 열기", "Mostrar en Explorador", "Afficher dans l'Explorateur", "Im Explorer anzeigen", "Показать в Проводнике", "Mostrar no Explorador" } },
            { "shelf_m_rename",     new[] { "重命名（F2）", "重新命名（F2）", "Rename (F2)", "名前の変更 (F2)", "이름 바꾸기 (F2)", "Renombrar (F2)", "Renommer (F2)", "Umbenennen (F2)", "Переименовать (F2)", "Renomear (F2)" } },
            { "shelf_m_del",        new[] { "移入回收站（Delete）", "移至資源回收筒（Delete）", "Move to Recycle Bin (Del)", "ごみ箱へ移動 (Del)", "휴지통으로 이동 (Del)", "Enviar a papelera (Supr)", "Mettre à la corbeille", "In Papierkorb (Entf)", "В корзину (Del)", "Mover para Lixeira (Del)" } },
            { "shelf_m_paste_img",  new[] { "🖼  粘贴剪贴板截图 (.png)", "🖼  貼上剪貼簿截圖 (.png)", "🖼  Paste Screenshot (.png)", "🖼  画像を貼り付け (.png)", "🖼  스크린샷 붙여넣기 (.png)", "🖼  Pegar captura (.png)", "🖼  Coller capture (.png)", "🖼  Screenshot einfügen (.png)", "🖼  Вставить скриншот (.png)", "🖼  Colar captura (.png)" } },
            { "shelf_m_paste_file", new[] { "📋  粘贴剪贴板文件 (Ctrl+V)", "📋  貼上剪貼簿檔案 (Ctrl+V)", "📋  Paste Files (Ctrl+V)", "📋  ファイルを貼付 (Ctrl+V)", "📋  파일 붙여넣기 (Ctrl+V)", "📋  Pegar archivos (Ctrl+V)", "📋  Coller fichiers (Ctrl+V)", "📋  Dateien einfügen (Strg+V)", "📋  Вставить файлы (Ctrl+V)", "📋  Colar arquivos (Ctrl+V)" } },
            { "shelf_m_paste_txt",  new[] { "📝  保存剪贴板文字为便签 (.txt)", "📝  儲存剪貼簿文字為便條 (.txt)", "📝  Save Clipboard Text (.txt)", "📝  テキストを保存 (.txt)", "📝  텍스트 메모로 저장 (.txt)", "📝  Guardar texto (.txt)", "📝  Enregistrer texte (.txt)", "📝  Text speichern (.txt)", "📝  Сохранить текст (.txt)", "📝  Salvar texto (.txt)" } },
            { "shelf_m_paste",      new[] { "粘贴文件或截图 (Ctrl+V)", "貼上檔案或截圖 (Ctrl+V)", "Paste Files / Image (Ctrl+V)", "貼り付け (Ctrl+V)", "파일/이미지 붙여넣기 (Ctrl+V)", "Pegar archivo/imagen (Ctrl+V)", "Coller (Ctrl+V)", "Einfügen (Strg+V)", "Вставить (Ctrl+V)", "Colar (Ctrl+V)" } },
            { "shelf_m_pure_img",   new[] { "图片纯图无字展示（悬停显名）", "圖片純圖無字顯示（懸停顯名）", "Borderless Pure Photos (Hover Name)", "画像を文字なしで表示", "이미지 이름 숨김 (호버 시 표시)", "Fotos sin texto (nombre al pasar)", "Photos sans texte (au survol)", "Reine Fotokarten (Name bei Hover)", "Фото без подписей (имя при наведении)", "Fotos sem texto (nome ao passar)" } },
            { "shelf_m_hide_lnk",   new[] { "过滤软件快捷方式 (.lnk)", "過濾軟體捷徑 (.lnk)", "Hide App Shortcuts (.lnk)", "ショートカット (.lnk) を隠す", "바로 가기 (.lnk) 숨기기", "Ocultar accesos directos (.lnk)", "Masquer les raccourcis (.lnk)", "Verknüpfungen (.lnk) ausblenden", "Скрывать ярлыки (.lnk)", "Ocultar atalhos (.lnk)" } },
            { "shelf_m_expand",     new[] { "展开桌面文件专区", "展開桌面檔案專區", "Expand Desktop Shelf", "デスクトップを展開", "데스크톱 파일 펼치기", "Expandir zona", "Déplier le panneau", "Ablage ausklappen", "Развернуть панель", "Expandir painel" } },
            { "shelf_m_collapse",   new[] { "折叠为桌面胶囊", "摺疊為桌面膠囊", "Collapse to Pill", "カプセルに折りたたむ", "캡슐로 접기", "Contraer a cápsula", "Réduire en pilule", "Einklappen", "Свернуть в капсулу", "Recolher em cápsula" } },
            { "shelf_m_refresh",    new[] { "刷新列表", "重新整理清單", "Refresh", "更新", "새로 고침", "Actualizar", "Actualiser", "Aktualisieren", "Обновить", "Atualizar" } },
            { "shelf_m_open_desk",  new[] { "在资源管理器中打开桌面", "在檔案總管中開啟桌面", "Open Desktop in Explorer", "デスクトップをフォルダで開く", "탐색기에서 바탕화면 열기", "Abrir Escritorio en Explorador", "Ouvrir le Bureau", "Desktop im Explorer öffnen", "Открыть Рабочий стол", "Abrir Área de Trabalho" } },
            { "shelf_m_reset_pos",  new[] { "↺  重置专区位置到右上角", "↺  重設專區位置到右上角", "↺  Reset Position (Top-Right)", "↺  位置を右上にリセット", "↺  오른쪽 상단으로 위치 초기화", "↺  Restablecer posición", "↺  Réinitialiser la position", "↺  Position zurücksetzen", "↺  Сбросить позицию", "↺  Redefinir posição" } },
            { "shelf_m_settings",   new[] { "⚙  桌面文件专区自定义设置…", "⚙  桌面檔案專區自訂設定…", "⚙  Desktop Shelf Settings...", "⚙  デスクトップ設定…", "⚙  데스크톱 파일 설정…", "⚙  Ajustes de archivos…", "⚙  Paramètres des fichiers…", "⚙  Ablage-Einstellungen…", "⚙  Настройки панели…", "⚙  Ajustes de arquivos…" } },
            { "sort_recent",        new[] { "最新修改优先", "最新修改優先", "Most Recent", "更新日時順", "최근 수정순", "Más recientes", "Plus récents", "Zuletzt geändert", "Сначала новые", "Mais recentes" } },
            { "sort_type",          new[] { "按文件类型分组", "依檔案類型分組", "Group by Type", "種類別", "종류별 정렬", "Por tipo", "Par type", "Nach Typ", "По типу", "Por tipo" } },
            { "sort_name",          new[] { "按名称排序 (A–Z)", "依名稱排序 (A–Z)", "Name (A–Z)", "名前順 (A–Z)", "이름순 (A–Z)", "Nombre (A–Z)", "Nom (A–Z)", "Name (A–Z)", "По имени (А–Я)", "Nome (A–Z)" } },
            { "sort_size",          new[] { "按文件大小降序", "依檔案大小遞減", "Largest First", "サイズ順", "크기순", "Por tamaño", "Par taille", "Nach Größe", "По размеру", "Por tamanho" } },

            // Widgets
            { "w_menu_custom",      new[] { "✨ 自定义桌面小组件（字体 / 音乐 / 模块）…", "✨ 自訂桌面小工具（字體 / 音樂 / 模組）…", "✨ Customize Desktop Widgets...", "✨ ウィジェットをカスタマイズ…", "✨ 데스크톱 위젯 사용자 지정…", "✨ Personalizar widgets…", "✨ Personnaliser les widgets…", "✨ Widgets anpassen…", "✨ Настроить виджеты…", "✨ Personalizar widgets…" } },
            { "w_menu_reset",       new[] { "↺ 重置小组件位置到左上角", "↺ 重設小工具位置到左上角", "↺ Reset Widget Position", "↺ 位置を左上にリセット", "↺ 위젯 위치 초기화", "↺ Restablecer posición", "↺ Réinitialiser la position", "↺ Position zurücksetzen", "↺ Сбросить позицию", "↺ Redefinir posição" } },
            { "w_pomo",             new[] { "番茄专注", "番茄專注", "Pomodoro", "ポモドーロ", "뽀모도로", "Pomodoro", "Pomodoro", "Pomodoro", "Помодоро", "Pomodoro" } },
            { "w_start",            new[] { "开始", "開始", "Start", "開始", "시작", "Iniciar", "Démarrer", "Start", "Старт", "Iniciar" } },
            { "w_pause",            new[] { "暂停", "暫停", "Pause", "一時停止", "일시정지", "Pausa", "Pause", "Pause", "Пауза", "Pausar" } },
            { "w_todo",             new[] { "桌面待办", "桌面待辦", "Tasks", "タスク", "할 일", "Tareas", "Tâches", "Aufgaben", "Задачи", "Tarefas" } },
            { "w_clear_done",       new[] { "清理已完成", "清除已完成", "Clear done", "完了を削除", "완료 삭제", "Limpiar", "Effacer", "Erledigte", "Очистить", "Limpar" } },
            { "w_todo_ph",          new[] { "+ 新增待办，回车保存…", "+ 新增待辦，按 Enter 儲存…", "+ Add a task, press Enter...", "+ タスクを追加 (Enter)…", "+ 할 일 추가 후 Enter…", "+ Nueva tarea (Enter)…", "+ Ajouter une tâche…", "+ Aufgabe hinzufügen…", "+ Новая задача (Enter)…", "+ Nova tarefa (Enter)…" } },
            { "w_todo_def1",        new[] { "单击这里即可勾选完成待办", "單擊這裡即可勾選完成待辦", "Click here to mark a task complete", "ここをクリックしてタスクを完了", "여기를 클릭해 할 일을 완료하세요", "Haz clic aquí para completar", "Cliquez ici pour terminer", "Hier klicken zum Abhaken", "Нажмите, чтобы отметить", "Clique aqui para concluir" } },
            { "w_todo_def2",        new[] { "在下方输入框直接添加新事项", "在下方輸入框直接新增事項", "Type below to add a new task", "下の入力欄から新しいタスクを追加", "아래 입력창에서 새 할 일을 추가하세요", "Escribe abajo para añadir", "Tapez ci-dessous pour ajouter", "Unten neue Aufgabe eingeben", "Введите новую задачу ниже", "Digite abaixo para adicionar" } },
            { "w_media_remote",     new[] { "媒体遥控", "媒體遙控", "Media Control", "メディア操作", "미디어 제어", "Control multimedia", "Contrôle média", "Mediensteuerung", "Медиаплеер", "Controle de mídia" } },
            { "w_media_waiting",    new[] { "等待媒体播放", "等待媒體播放", "No media playing", "再生待機中", "미디어 재생 대기 중", "Esperando medios", "En attente de média", "Keine Wiedergabe", "Ожидание медиа", "Aguardando mídia" } },
            { "w_media_sub_hint",   new[] { "点击封面切换媒体源", "點擊封面切換媒體來源", "Click cover to switch source", "カバーをクリックして切替", "커버를 눌러 소스 전환", "Pulsa portada para cambiar", "Cliquer pour changer", "Cover klicken z. Wechseln", "Нажмите на обложку", "Clique na capa p/ trocar" } },
            { "w_video_tag",        new[] { "视频", "影片", "Video", "動画", "동영상", "Video", "Vidéo", "Video", "Видео", "Vídeo" } },
            { "w_lyric_trans",      new[] { "译", "譯", "Tr", "訳", "번", "Tr", "Tr", "Üb", "Пр", "Tr" } },
            { "w_lyric_roma",       new[] { "音", "音", "Rm", "読", "발", "Rm", "Rm", "Rm", "Рм", "Rm" } },
            { "w_instrumental",     new[] { "♪ 纯音乐，请静心欣赏", "♪ 純音樂，請靜心欣賞", "♪ Instrumental — enjoy the music", "♪ インストゥルメンタル", "♪ 연주곡 감상 중", "♪ Música instrumental", "♪ Instrumental", "♪ Instrumental", "♪ Инструментал", "♪ Instrumental" } },
            { "w_day_passed",       new[] { "今日已过", "今日已過", "Day", "今日", "오늘", "Día", "Jour", "Tag", "День", "Dia" } },
            { "w_month_passed",     new[] { "本月已过", "本月已過", "Month", "今月", "이번 달", "Mes", "Mois", "Monat", "Месяц", "Mês" } },
            { "w_year_passed",      new[] { "今年已过", "今年已過", "Year", "今年", "올해", "Año", "Année", "Jahr", "Год", "Ano" } },
            { "w_mem",              new[] { "内存", "記憶體", "RAM", "メモリ", "메모리", "RAM", "RAM", "RAM", "ОЗУ", "RAM" } },
            { "w_disk",             new[] { "C盘余", "C槽餘", "C: Free", "C空き", "C 여유", "Disco C", "Disque C", "C: Frei", "Диск C", "Disco C" } },
            { "w_cd_future",        new[] { "距「{0}」还有 {1} 天", "距「{0}」還有 {1} 天", "{1} days until \"{0}\"", "「{0}」まであと {1} 日", "'{0}'까지 {1}일 남음", "Faltan {1} d. para «{0}»", "J-{1} avant « {0} »", "Noch {1} T. bis „{0}“", "До «{0}»: {1} дн.", "Faltam {1} d. p/ \"{0}\"" } },
            { "w_cd_today",         new[] { "今天就是「{0}」！", "今天就是「{0}」！", "Today is \"{0}\"!", "今日は「{0}」です！", "오늘은 '{0}'입니다!", "¡Hoy es «{0}»!", "C'est « {0} » aujourd'hui !", "Heute ist „{0}“!", "Сегодня «{0}»!", "Hoje é \"{0}\"!" } },
            { "w_cd_past",          new[] { "「{0}」已过去 {1} 天", "「{0}」已過去 {1} 天", "{1} days since \"{0}\"", "「{0}」から {1} 日経過", "'{0}' 이후 {1}일 경과", "Hace {1} d. de «{0}»", "Il y a {1} j. (« {0} »)", "Vor {1} T. („{0}“)", "Прошло {1} дн. («{0}»)", "Há {1} d. de \"{0}\"" } },

            // Spotlight
            { "sp_ph",              new[] { "极速搜索应用、文件、设置、算术或网页…", "極速搜尋應用、檔案、設定、算式或網頁…", "Search apps, files, settings, math, or web...", "アプリ・ファイル・設定・計算・Webを高速検索…", "앱, 파일, 설정, 계산 또는 웹 빠른 검색…", "Buscar apps, archivos, ajustes, cálculos o web…", "Rechercher applis, fichiers, calculs ou web…", "Apps, Dateien, Mathe oder Web blitzschnell suchen…", "Быстрый поиск приложений, файлов, расчётов и сети…", "Buscar apps, arquivos, cálculos ou web…" } },
            { "sp_footer",          new[] { "↑↓ 选择 · Enter 打开 · Ctrl+Enter 打开目录 · 点右上引擎图标直接搜网页", "↑↓ 選擇 · Enter 開啟 · Ctrl+Enter 開啟目錄 · 點右上引擎直接搜網頁", "↑↓ Navigate · Enter Open · Ctrl+Enter Reveal · Click icon for Web", "↑↓ 選択・Enter 開く・Ctrl+Enter フォルダを開く・右上アイコンでWeb検索", "↑↓ 이동 · Enter 열기 · Ctrl+Enter 폴더 열기 · 우상단 웹 검색", "↑↓ Elegir · Enter Abrir · Ctrl+Enter Carpeta · Clic arriba para Web", "↑↓ Choisir · Entrée Ouvrir · Ctrl+Entrée Dossier · Web en haut", "↑↓ Wählen · Enter Öffnen · Strg+Enter Ordner · Oben Websuche", "↑↓ Выбор · Enter Открыть · Ctrl+Enter Папка · Поиск вверху", "↑↓ Escolher · Enter Abrir · Ctrl+Enter Pasta · Web acima" } },
            { "sp_tag_sys",         new[] { "系统", "系統", "Sys", "システム", "시스템", "Sist.", "Syst.", "Sys.", "Сист.", "Sist." } },
            { "sp_tag_app",         new[] { "应用", "應用", "App", "アプリ", "앱", "App", "Appli", "App", "Прил.", "App" } },
            { "sp_tag_calc",        new[] { "计算", "計算", "Calc", "計算", "계산", "Cálc.", "Calc.", "Rech.", "Кальк.", "Cálc." } },
            { "sp_tag_web",         new[] { "网页", "網頁", "Web", "Web", "웹", "Web", "Web", "Web", "Веб", "Web" } },
            { "sp_tag_all",         new[] { "全盘", "全碟", "Disk", "全検索", "전체", "Disco", "Disque", "Platte", "Диск", "Disco" } },
            { "sp_tag_file",        new[] { "文件", "檔案", "File", "ファイル", "파일", "Archivo", "Fichier", "Datei", "Файл", "Arquivo" } },
            { "sp_tag_folder",      new[] { "文件夹", "資料夾", "Folder", "フォルダ", "폴더", "Carpeta", "Dossier", "Ordner", "Папка", "Pasta" } },
            { "sp_calc_sub",        new[] { "{0}  · 回车复制计算结果", "{0}  · 按 Enter 複製結果", "{0}  · Press Enter to copy result", "{0}  · Enterで結果をコピー", "{0}  · Enter로 결과 복사", "{0}  · Enter para copiar", "{0}  · Entrée pour copier", "{0}  · Enter zum Kopieren", "{0}  · Enter — копировать", "{0}  · Enter para copiar" } },
            { "sp_open_url",        new[] { "打开网址 {0}", "開啟網址 {0}", "Open URL {0}", "URLを開く {0}", "URL 열기 {0}", "Abrir URL {0}", "Ouvrir l'URL {0}", "URL öffnen {0}", "Открыть {0}", "Abrir URL {0}" } },
            { "sp_open_browser",    new[] { "使用默认浏览器打开", "使用預設瀏覽器開啟", "Open in default browser", "既定のブラウザで開く", "기본 브라우저로 열기", "Abrir en navegador predeterminado", "Ouvrir dans le navigateur", "Im Standardbrowser öffnen", "Открыть в браузере", "Abrir no navegador padrão" } },
            { "sp_ev_title",        new[] { "在 Everything 中全盘搜「{0}」", "在 Everything 中全碟搜尋「{0}」", "Search entire PC in Everything for \"{0}\"", "Everything で「{0}」を全検索", "Everything에서 '{0}' 전체 검색", "Buscar «{0}» en Everything", "Rechercher « {0} » dans Everything", "In Everything nach „{0}“ suchen", "Искать «{0}» в Everything", "Buscar \"{0}\" no Everything" } },
            { "sp_ev_sub",          new[] { "极速检索全电脑任意文件与文件夹", "極速檢索全電腦任意檔案與資料夾", "Instant file & folder search across all drives", "PC内の全ファイル・フォルダを瞬時に検索", "모든 드라이브의 파일과 폴더 즉시 검색", "Búsqueda instantánea en todos los discos", "Recherche instantanée sur tous vos disques", "Sofortige Dateisuche auf allen Laufwerken", "Мгновенный поиск по всем дискам", "Busca instantânea em todos os discos" } },
            { "sp_web_fmt",         new[] { "在 {0} 中搜索「{1}」", "在 {0} 中搜尋「{1}」", "Search {0} for \"{1}\"", "{0} で「{1}」を検索", "{0}에서 '{1}' 검색", "Buscar «{1}» en {0}", "Rechercher « {1} » sur {0}", "Auf {0} nach „{1}“ suchen", "Искать «{1}» в {0}", "Pesquisar \"{1}\" no {0}" } },
            { "sp_start_app",       new[] { "开始菜单应用", "開始功能表應用", "Start Menu App", "スタートメニューアプリ", "시작 메뉴 앱", "App del menú Inicio", "Appli du menu Démarrer", "Startmenü-App", "Приложение", "App do Menu Iniciar" } },
            { "sp_inst_app",        new[] { "已安装应用", "已安裝應用", "Installed App", "インストール済み", "설치된 앱", "App instalada", "Application installée", "Installierte App", "Установлено", "App instalado" } },

            // Dock, TopBar, Launchpad & Context Menus
            { "dock_desktop",       new[] { "桌面", "桌面", "Desktop", "デスクトップ", "바탕화면", "Escritorio", "Bureau", "Desktop", "Рабочий стол", "Área de Trab." } },
            { "dock_stash",         new[] { "桌面收纳", "桌面收納", "Desktop Stash", "デスクトップ整理", "바탕화면 정리", "Organizador", "Rangement", "Ablage", "Папка стола", "Organizador" } },
            { "lp_title",           new[] { "全部应用", "全部應用", "All Applications", "すべてのアプリ", "모든 앱", "Todas las apps", "Applications", "Alle Apps", "Все приложения", "Todos os Apps" } },
            { "lp_custom_btn",      new[] { "⚙ 自定义", "⚙ 自訂", "⚙ Customize", "⚙ 設定", "⚙ 설정", "⚙ Ajustes", "⚙ Perso", "⚙ Anpassen", "⚙ Настройки", "⚙ Ajustes" } },
            { "lp_ph",              new[] { "搜索应用 · 方向键选择 · Tab 切分类 · Enter 打开", "搜尋應用 · 方向鍵選擇 · Tab 切分類 · Enter 開啟", "Search apps · Arrows select · Tab category · Enter open", "アプリ検索・矢印選択・Tab分類・Enter起動", "앱 검색 · 방향키 선택 · Tab 분류 · Enter 실행", "Buscar apps · Flechas · Tab categoría · Enter abrir", "Rechercher · Flèches · Tab catégorie · Entrée ouvrir", "Apps suchen · Pfeile · Tab Kategorie · Enter öffnen", "Поиск приложений · Стрелки · Tab категория · Enter", "Buscar apps · Setas · Tab categoria · Enter abrir" } },
            { "lp_count",           new[] { "共 {0} 个应用 · 按 Esc 关闭", "共 {0} 個應用 · 按 Esc 關閉", "{0} apps · Press Esc to close", "{0} 個のアプリ・Esc で閉じる", "앱 {0}개 · Esc로 닫기", "{0} apps · Esc para cerrar", "{0} applis · Échap pour fermer", "{0} Apps · Esc zum Schließen", "Приложений: {0} · Esc — закрыть", "{0} apps · Esc para fechar" } },
            { "m_hide_dock",        new[] { "隐藏到 Dock", "隱藏至 Dock", "Hide to Dock", "Dockへ最小化", "Dock으로 숨기기", "Ocultar al Dock", "Masquer dans le Dock", "Im Dock ausblenden", "Свернуть в Dock", "Ocultar no Dock" } },
            { "m_open_custom",      new[] { "打开自定义中心", "開啟自訂中心", "Open Customizer", "カスタマイズを開く", "사용자 지정 열기", "Abrir personalización", "Ouvrir la personnalisation", "Anpassung öffnen", "Открыть настройки", "Abrir personalização" } },
            { "m_close_custom",     new[] { "关闭自定义中心", "關閉自訂中心", "Close Customizer", "カスタマイズを閉じる", "사용자 지정 닫기", "Cerrar personalización", "Fermer", "Schließen", "Закрыть настройки", "Fechar" } },
            { "m_open_bin",         new[] { "打开回收站", "開啟資源回收筒", "Open Recycle Bin", "ごみ箱を開く", "휴지통 열기", "Abrir Papelera", "Ouvrir la Corbeille", "Papierkorb öffnen", "Открыть Корзину", "Abrir Lixeira" } },
            { "m_empty_bin_n",      new[] { "清空回收站（共 {0} 项）", "清理資源回收筒（共 {0} 項）", "Empty Recycle Bin ({0} items)", "ごみ箱を空にする（{0} 項目）", "휴지통 비우기 ({0}개)", "Vaciar Papelera ({0})", "Vider la Corbeille ({0})", "Papierkorb leeren ({0})", "Очистить Корзину ({0})", "Esvaziar Lixeira ({0})" } },
            { "m_empty_bin_0",      new[] { "清空回收站（已空）", "清理資源回收筒（已空）", "Empty Recycle Bin (Empty)", "ごみ箱を空にする（空）", "휴지통 비우기 (비어 있음)", "Papelera vacía", "Corbeille vide", "Papierkorb (leer)", "Корзина пуста", "Lixeira vazia" } },
            { "m_unpin",            new[] { "从常驻栏移除", "從常駐列移除", "Unpin from Dock", "Dock からピン留め解除", "Dock에서 고정 해제", "Desanclar del Dock", "Détacher du Dock", "Vom Dock lösen", "Открепить от Dock", "Desafixar do Dock" } },
            { "m_pin",              new[] { "固定到常驻栏", "釘選至常駐列", "Pin to Dock", "Dock にピン留め", "Dock에 고정", "Anclar al Dock", "Épingler au Dock", "An Dock anheften", "Закрепить в Dock", "Fixar no Dock" } },
            { "m_min_app",          new[] { "最小化 {0}", "最小化 {0}", "Minimize {0}", "{0} を最小化", "{0} 최소화", "Minimizar {0}", "Réduire {0}", "{0} minimieren", "Свернуть {0}", "Minimizar {0}" } },
            { "m_focus_app",        new[] { "切到前台 · {0}", "切換至前景 · {0}", "Bring to Front · {0}", "前面に表示 · {0}", "앞으로 가져오기 · {0}", "Traer al frente · {0}", "Afficher · {0}", "In den Vordergrund · {0}", "На передний план · {0}", "Trazer à frente · {0}" } },
            { "m_new_win",          new[] { "新建窗口", "新增視窗", "New Window", "新しいウィンドウ", "새 창", "Nueva ventana", "Nouvelle fenêtre", "Neues Fenster", "Новое окно", "Nova janela" } },
            { "m_open_app",         new[] { "打开 {0}", "開啟 {0}", "Open {0}", "{0} を開く", "{0} 열기", "Abrir {0}", "Ouvrir {0}", "{0} öffnen", "Открыть {0}", "Abrir {0}" } },
            { "m_close_win",        new[] { "关闭窗口", "關閉視窗", "Close Window", "ウィンドウを閉じる", "창 닫기", "Cerrar ventana", "Fermer la fenêtre", "Fenster schließen", "Закрыть окно", "Fechar janela" } },
            { "m_quit_app",         new[] { "彻底退出程序", "徹底結束程式", "Quit Application", "アプリを完全に終了", "프로그램 완전 종료", "Salir de la aplicación", "Quitter l'application", "App beenden", "Завершить программу", "Encerrar aplicativo" } },
            { "m_dock_settings",    new[] { "⚙  自定义中心（固定应用 / 外观 / 语言 / 小组件）…", "⚙  自訂中心（釘選應用 / 外觀 / 語言 / 小工具）…", "⚙  Customizer (Apps / Theme / Language / Widgets)...", "⚙  カスタマイズ（アプリ・外観・言語・ウィジェット）…", "⚙  사용자 지정 (앱 / 테마 / 언어 / 위젯)…", "⚙  Personalizar (Apps / Tema / Idioma / Widgets)…", "⚙  Personnaliser (Applis / Thème / Langue / Widgets)…", "⚙  Anpassen (Apps / Design / Sprache / Widgets)…", "⚙  Настройки (Приложения / Тема / Язык / Виджеты)…", "⚙  Personalizar (Apps / Tema / Idioma / Widgets)…" } },
            { "m_dock_shelf",       new[] { "📁  桌面文件专区设置…", "📁  桌面檔案專區設定…", "📁  Desktop Shelf Settings...", "📁  デスクトップファイル設定…", "📁  데스크톱 파일 설정…", "📁  Ajustes de archivos…", "📁  Paramètres fichiers…", "📁  Desktop-Ablage…", "📁  Настройки панели файлов…", "📁  Ajustes de arquivos…" } },
            { "m_dock_lp",          new[] { "打开全部应用（启动台）", "開啟全部應用（啟動台）", "Open All Apps (Launchpad)", "すべてのアプリを開く", "모든 앱 열기 (런치패드)", "Abrir todas las apps", "Ouvrir toutes les applis", "Alle Apps öffnen", "Открыть все приложения", "Abrir todos os apps" } },
            { "m_layout_top",       new[] { "布局 1：双悬浮灵动顶栏 + 纯享底栏", "版面 1：雙懸浮靈動頂列 + 純享底列", "Layout 1: Floating Top Bar + Pure Dock", "レイアウト1: トップバー + ピュア Dock", "레이아웃 1: 상단 바 + 순수 Dock", "Diseño 1: Barra superior + Dock", "Disposition 1 : Barre haute + Dock", "Layout 1: Obere Leiste + Dock", "Макет 1: Верхняя панель + Dock", "Layout 1: Barra superior + Dock" } },
            { "m_layout_dock",      new[] { "布局 2：底栏融合控制中心", "版面 2：底列融合控制中心", "Layout 2: All-in-One Control Dock", "レイアウト2: コントロール統合 Dock", "레이아웃 2: 하단 통합 제어 Dock", "Diseño 2: Dock con centro de control", "Disposition 2 : Dock tout-en-un", "Layout 2: All-in-One Dock", "Макет 2: Dock с центром управления", "Layout 2: Dock com Central integrada" } },
            { "m_smart_hide",       new[] { "智能避让（全屏 / 最大化隐藏）", "智慧避讓（全螢幕 / 最大化隱藏）", "Smart Auto-Hide (Fullscreen / Maximized)", "自動非表示（全画面・最大化時）", "자동 숨김 (전체 화면 / 최대화)", "Ocultar auto. (Pantalla completa)", "Masquage auto (Plein écran)", "Smart-Ausblenden (Vollbild)", "Автоскрытие (Полный экран)", "Ocultar auto (Tela cheia)" } },
            { "m_tb_hide",          new[] { "原生任务栏：彻底隐藏（推荐）", "原生工作列：徹底隱藏（推薦）", "Windows Taskbar: Completely Hidden", "標準タスクバー: 完全非表示（推奨）", "Windows 작업 표시줄: 완전 숨김", "Barra Windows: Ocultar totalmente", "Barre Windows : Masquée", "Windows-Taskleiste: Ausblenden", "Панель Windows: Скрыть полностью", "Barra Windows: Ocultar totalmente" } },
            { "m_tb_auto",          new[] { "原生任务栏：自动隐藏", "原生工作列：自動隱藏", "Windows Taskbar: Auto-hide", "標準タスクバー: 自動で隠す", "Windows 작업 표시줄: 자동 숨김", "Barra Windows: Ocultar autom.", "Barre Windows : Masquage auto", "Windows-Taskleiste: Auto-Ausblenden", "Панель Windows: Автоскрытие", "Barra Windows: Ocultar autom." } },
            { "m_tb_norm",          new[] { "原生任务栏：恢复常显", "原生工作列：恢復常駐顯示", "Windows Taskbar: Always Visible", "標準タスクバー: 常に表示", "Windows 작업 표시줄: 항상 표시", "Barra Windows: Siempre visible", "Barre Windows : Toujours visible", "Windows-Taskleiste: Immer anzeigen", "Панель Windows: Всегда показывать", "Barra Windows: Sempre visível" } },
            { "m_exit",             new[] { "退出 Mac Dock（自动恢复原生任务栏）", "結束 Mac Dock（自動恢復原生工作列）", "Exit Mac Dock (Restores Taskbar)", "Mac Dock を終了（タスクバー復元）", "Mac Dock 종료 (작업 표시줄 복원)", "Salir de Mac Dock (Restaura barra)", "Quitter Mac Dock (Restaure la barre)", "Mac Dock beenden (Taskleiste herstellen)", "Выйти из Mac Dock (Вернуть панель)", "Sair do Mac Dock (Restaura barra)" } },
            { "m_spot_open",        new[] { "打开极简极速搜索（左键）", "開啟極簡極速搜尋（左鍵）", "Open Spotlight Search (Left-click)", "クイック検索を開く（左クリック）", "빠른 검색 열기 (좌클릭)", "Abrir búsqueda rápida (Clic izq.)", "Ouvrir la recherche rapide", "Schnellsuche öffnen", "Открыть быстрый поиск", "Abrir busca rápida" } },
            { "m_spot_wins",        new[] { "打开 Windows 原生搜索 (Win+S)", "開啟 Windows 原生搜尋 (Win+S)", "Open Windows Search (Win+S)", "Windows 検索を開く (Win+S)", "Windows 검색 열기 (Win+S)", "Abrir búsqueda de Windows (Win+S)", "Ouvrir recherche Windows (Win+S)", "Windows-Suche öffnen (Win+S)", "Поиск Windows (Win+S)", "Pesquisa do Windows (Win+S)" } },
            { "m_spot_ev",          new[] { "打开 Everything 全盘搜索", "開啟 Everything 全碟搜尋", "Open Everything Disk Search", "Everything 全文検索を開く", "Everything 전체 검색 열기", "Abrir Everything", "Ouvrir Everything", "Everything öffnen", "Открыть Everything", "Abrir Everything" } },
            { "m_hub_open",         new[] { "打开系统快捷中心（左键）", "開啟系統快捷中心（左鍵）", "Open Start Hub (Left-click)", "スタートハブを開く（左クリック）", "시작 허브 열기 (좌클릭)", "Abrir centro de inicio", "Ouvrir le menu Démarrer", "Start-Hub öffnen", "Открыть меню Пуск", "Abrir Central Iniciar" } },
            { "m_hub_win",          new[] { "打开 Windows 原生开始菜单", "開啟 Windows 原生開始功能表", "Open Windows Start Menu", "Windows スタートメニューを開く", "Windows 시작 메뉴 열기", "Abrir menú Inicio de Windows", "Ouvrir Démarrer de Windows", "Windows-Startmenü öffnen", "Стандартное меню Пуск", "Menu Iniciar do Windows" } },
            { "m_hub_pwr",          new[] { "⏻  全屏电源面板…", "⏻  全螢幕電源面板…", "⏻  Full Power Overlay...", "⏻  電源メニューを表示…", "⏻  전체 화면 전원 패널…", "⏻  Panel de energía…", "⏻  Panneau d'alimentation…", "⏻  Energie-Menü…", "⏻  Панель питания…", "⏻  Painel de energia…" } },

            // Settings Window
            { "set_win_title",      new[] { "LucDock 桌面自定义中心", "LucDock 桌面自訂中心", "LucDock Customization Studio", "LucDock カスタマイズセンター", "LucDock 사용자 지정 센터", "Centro de personalización LucDock", "Centre de personnalisation LucDock", "LucDock Anpassungszentrum", "Центр настройки LucDock", "Central de Personalização LucDock" } },
            { "set_logo",           new[] { "自定义中心", "自訂中心", "Customize", "カスタマイズ", "사용자 지정", "Personalizar", "Personnaliser", "Anpassen", "Настройки", "Personalizar" } },
            { "set_reset",          new[] { "恢复默认设置", "恢復預設設定", "Reset to Defaults", "初期設定に戻す", "기본값으로 재설정", "Restablecer valores", "Réinitialiser", "Zurücksetzen", "Сбросить настройки", "Restaurar padrões" } },
            { "set_autosave",       new[] { "所有修改实时生效并自动保存", "所有修改即時生效並自動儲存", "All changes apply live & auto-save", "すべての変更は即時反映・自動保存", "모든 변경 사항이 즉시 적용 및 자동 저장됩니다", "Cambios en vivo y guardado automático", "Effet immédiat et sauvegarde auto", "Änderungen gelten sofort & automatisch", "Изменения применяются и сохраняются сразу", "Alterações aplicadas e salvas ao vivo" } },
            { "tab_0",              new[] { "常驻应用与排序", "常駐應用與排序", "Pinned Apps", "アプリと並び順", "고정 앱 및 정렬", "Apps fijadas", "Applis épinglées", "Angeheftete Apps", "Приложения", "Apps fixados" } },
            { "tab_1",              new[] { "外观、主题与语言", "外觀、主題與語言", "Appearance & Language", "外観・テーマ・言語", "외관 · 테마 · 언어", "Aspecto e idioma", "Apparence & Langue", "Design & Sprache", "Дизайн и язык", "Visual e Idioma" } },
            { "tab_2",              new[] { "桌面小组件", "桌面小工具", "Desktop Widgets", "ウィジェット", "데스크톱 위젯", "Widgets", "Widgets", "Widgets", "Виджеты", "Widgets" } },
            { "tab_3",              new[] { "桌面文件专区", "桌面檔案專區", "Desktop Shelf", "デスクトップ整理", "데스크톱 파일", "Zona de archivos", "Fichiers bureau", "Desktop-Ablage", "Файлы стола", "Arquivos" } },
            { "tab_4",              new[] { "交互与一键切换", "互動與一鍵切換", "Behavior & Backup", "動作・復元", "동작 및 원클릭 복원", "Comportamiento", "Comportement", "Verhalten", "Поведение", "Comportamento" } },
            { "t0_add",             new[] { "+ 添加本地软件…", "+ 新增本機軟體…", "+ Add App...", "+ アプリを追加…", "+ 로컬 앱 추가…", "+ Añadir app…", "+ Ajouter appli…", "+ App hinzufügen…", "+ Добавить ПО…", "+ Adicionar app…" } },
            { "t0_repair",          new[] { "一键修复图标", "一鍵修復圖示", "Repair Icons", "アイコン修復", "아이콘 복구", "Reparar iconos", "Réparer icônes", "Symbole reparieren", "Починить иконки", "Reparar ícones" } },
            { "t0_search_ph",       new[] { "搜索应用名以固定或取消固定…", "搜尋應用名稱以釘選或取消釘選…", "Filter apps to pin or unpin...", "アプリ名で検索…", "고정할 앱 검색…", "Buscar apps para fijar…", "Rechercher une appli…", "Apps zum Anheften suchen…", "Поиск приложений…", "Buscar apps para fixar…" } },
            { "t0_pinned_hdr",      new[] { "已固定在底部 Dock（{0} 个，可上下调顺序）", "已釘選於底部 Dock（{0} 個，可調整順序）", "Pinned to Dock ({0} apps · reorder anytime)", "Dock にピン留め済み（{0} 個・順序変更可）", "Dock에 고정됨 ({0}개 · 순서 변경 가능)", "Fijadas en el Dock ({0})", "Épinglées au Dock ({0})", "Im Dock angeheftet ({0})", "Закреплено в Dock ({0})", "Fixados no Dock ({0})" } },
            { "t0_all_hdr",         new[] { "启动台全部应用（点击即可固定到 Dock，共 {0} 个）", "啟動台全部應用（點擊即可釘選至 Dock，共 {0} 個）", "All Launchpad Apps (Click to pin · {0} total)", "すべてのアプリ（クリックで追加・計 {0} 個）", "전체 앱 (클릭하여 Dock에 추가 · 총 {0}개)", "Todas las apps ({0} en total)", "Toutes les applis ({0})", "Alle Apps ({0} gesamt)", "Все приложения ({0})", "Todos os apps ({0})" } },
            { "t0_unpin_btn",       new[] { "移出 Dock", "移出 Dock", "Unpin", "解除", "해제", "Quitar", "Retirer", "Lösen", "Убрать", "Remover" } },
            { "t0_pin_btn",         new[] { "+ 固定到 Dock", "+ 釘選至 Dock", "+ Pin", "+ 追加", "+ 고정", "+ Fijar", "+ Épingler", "+ Anheften", "+ Закрепить", "+ Fixar" } },

            // Tab 1 Appearance
            { "t1_presets",         new[] { "一键美学方案（秒切整套风格）", "一鍵美學方案（秒切整套風格）", "One-Click Aesthetic Presets", "ワンクリックテーマプリセット", "원클릭 스타일 프리셋", "Preajustes estéticos", "Préréglages esthétiques", "Design-Vorlagen", "Готовые стили", "Predefinições" } },
            { "t1_p1",              new[] { "极简纯享浅色", "極簡純享淺色", "Minimal Frost", "ミニマルホワイト", "미니멀 프로스트", "Minimal Claro", "Givre Minimal", "Minimal Hell", "Светлый минимал", "Minimal Claro" } },
            { "t1_p1_sub",          new[] { "底栏融合 · 磨砂白 · 无边框白字", "底列融合 · 磨砂白 · 無邊框白字", "Control Dock · Light Glass · Borderless", "統合Dock・白ガラス・枠なし", "통합 Dock · 라이트 글래스", "Dock control · Cristal claro", "Dock tout-en-un · Verre clair", "All-in-One · Hellglas", "Единый Dock · Белый", "Dock integrado · Vidro claro" } },
            { "t1_p2",              new[] { "暖珊瑚海浪", "暖珊瑚海浪", "Coral Breeze", "コーラルウェーブ", "코랄 브리즈", "Brisa Coral", "Brise Corail", "Korallenbrise", "Тёплый коралл", "Brisa Coral" } },
            { "t1_p2_sub",          new[] { "底栏融合 · 暖珊瑚 · 衬线字", "底列融合 · 暖珊瑚 · 襯線字", "Control Dock · Warm Peach · Serif", "統合Dock・コーラル・セリフ体", "통합 Dock · 웜 피치 · 세리프", "Dock control · Coral cálido", "Dock tout-en-un · Corail", "All-in-One · Koralle", "Объедин. Dock · Коралл", "Dock integrado · Coral" } },
            { "t1_p3",              new[] { "暗夜深空极客", "暗夜深空極客", "Midnight Pro", "ミッドナイトプロ", "미드나잇 프로", "Medianoche Pro", "Nuit Sombre Pro", "Mitternacht Pro", "Ночной Про", "Meia-Noite Pro" } },
            { "t1_p3_sub",          new[] { "双灵动顶栏 · 深空灰 · 等宽字", "雙靈動頂列 · 深空灰 · 等寬字", "Top Bar + Dock · Dark Glass · Mono", "トップバー+Dock・ダーク・等幅", "상단바+Dock · 다크 글래스", "Barra + Dock · Oscuro", "Barre + Dock · Sombre", "Topbar + Dock · Dunkel", "Топбар + Dock · Тёмный", "Topo + Dock · Escuro" } },
            { "t1_layout",          new[] { "系统栏布局", "系統列版面", "Shell Layout", "レイアウト", "시스템 바 레이아웃", "Diseño de barra", "Disposition", "Leisten-Layout", "Макет панели", "Layout da barra" } },
            { "t1_l_min",           new[] { "极简纯底栏", "極簡純底列", "Minimal Pure Dock", "ピュア Dock", "미니멀 순수 Dock", "Dock puro", "Dock pur", "Reines Dock", "Чистый Dock", "Dock puro" } },
            { "t1_l_dock",          new[] { "底栏融合控制中心（推荐）", "底列融合控制中心（推薦）", "All-in-One Dock (Recommended)", "統合コントロール Dock（推奨）", "하단 통합 제어 Dock (추천)", "Dock todo en uno (Rec.)", "Dock tout-en-un (Rec.)", "All-in-One Dock (Empf.)", "Единый Dock (Реком.)", "Dock integrado (Rec.)" } },
            { "t1_l_top",           new[] { "双悬浮灵动顶栏 + 底栏", "雙懸浮靈動頂列 + 底列", "Floating Top Bar + Dock", "トップバー + Dock", "상단 바 + 하단 Dock", "Barra superior + Dock", "Barre haute + Dock", "Topbar + Dock", "Верхняя панель + Dock", "Barra topo + Dock" } },
            { "t1_theme",           new[] { "玻璃色调主题", "玻璃色調主題", "Glass Theme", "ガラステーマ", "글래스 테마", "Tema de cristal", "Thème de verre", "Glas-Design", "Тема стекла", "Tema de vidro" } },
            { "t1_th_light",        new[] { "清透磨砂白", "清透磨砂白", "Light Frost", "クリアホワイト", "라이트 프로스트", "Blanco mate", "Blanc givré", "Hellfrost", "Светлый", "Branco fosco" } },
            { "t1_th_peach",        new[] { "暖珊瑚微光", "暖珊瑚微光", "Warm Peach", "ウォームコーラル", "웜 코랄", "Coral cálido", "Pêche chaude", "Warmkoralle", "Тёплый персик", "Pêssego suave" } },
            { "t1_th_ocean",        new[] { "海浪冰蓝", "海浪冰藍", "Ocean Ice", "オーシャンブルー", "오션 블루", "Azul océano", "Bleu océan", "Ozeanblau", "Океан", "Azul oceano" } },
            { "t1_th_dark",         new[] { "暗夜深空灰", "暗夜深空灰", "Dark Space", "ダークスペース", "다크 스페이스", "Oscuro espacial", "Sombre spatial", "Dunkelgrau", "Тёмный космос", "Escuro espacial" } },
            { "t1_tb",              new[] { "Windows 原生任务栏", "Windows 原生工作列", "Windows Native Taskbar", "Windows 標準タスクバー", "Windows 기본 작업 표시줄", "Barra de tareas Windows", "Barre des tâches Windows", "Windows-Taskleiste", "Панель задач Windows", "Barra de tarefas Windows" } },
            { "t1_tb_hide",         new[] { "彻底隐藏（满屏高刷）", "徹底隱藏（滿屏高刷）", "Completely Hidden", "完全非表示", "완전 숨김", "Ocultar totalmente", "Masquer totalement", "Komplett ausblenden", "Полностью скрыть", "Ocultar totalmente" } },
            { "t1_tb_auto",         new[] { "自动隐藏", "自動隱藏", "Auto-Hide", "自動非表示", "자동 숨김", "Ocultar auto.", "Masquage auto", "Auto-Ausblenden", "Автоскрытие", "Ocultar auto" } },
            { "t1_tb_norm",         new[] { "恢复常显", "恢復常駐顯示", "Always Visible", "常に表示", "항상 표시", "Siempre visible", "Toujours visible", "Immer sichtbar", "Всегда видна", "Sempre visível" } },
            { "t1_tuning",          new[] { "尺寸与手感实时微调", "尺寸與手感即時微調", "Size & Feel Fine-Tuning", "サイズと操作感の微調整", "크기 및 감도 미세 조정", "Tamaño y tacto", "Taille et sensations", "Größe & Gefühl", "Размеры и отклик", "Tamanho e sensação" } },
            { "t1_sl_icon",         new[] { "Dock 图标大小", "Dock 圖示大小", "Dock Icon Size", "Dock アイコンサイズ", "Dock 아이콘 크기", "Tamaño de iconos", "Taille des icônes", "Symbolgröße", "Размер значков", "Tamanho dos ícones" } },
            { "t1_sl_scale",        new[] { "悬停放大倍率", "懸停放大倍率", "Hover Magnification", "ホバー拡大率", "호버 확대 배율", "Ampliación al pasar", "Zoom au survol", "Vergrößerung", "Увеличение", "Zoom ao passar" } },
            { "t1_sl_scale_off",    new[] { "关闭放大", "關閉放大", "Off", "オフ", "끔", "Desact.", "Désact.", "Aus", "Выкл.", "Deslig." } },
            { "t1_sl_glass",        new[] { "玻璃不透明度", "玻璃不透明度", "Glass Opacity", "ガラス不透明度", "유리 불투명도", "Opacidad cristal", "Opacité du verre", "Glas-Deckkraft", "Непрозрачность", "Opacidade do vidro" } },
            { "t1_sl_rad",          new[] { "玻璃底座圆角", "玻璃底座圓角", "Dock Corner Radius", "角丸の半径", "Dock 모서리 반경", "Radio de esquinas", "Rayon des coins", "Eckenradius", "Скругление углов", "Raio dos cantos" } },
            { "t1_sl_bot",          new[] { "底部悬浮边距", "底部懸浮邊距", "Bottom Float Margin", "下端からの余白", "하단 부유 여백", "Margen inferior", "Marge inférieure", "Unterer Abstand", "Нижний отступ", "Margem inferior" } },

            // Tab 2 Widgets Studio
            { "t2_s1",              new[] { "一、互动模块开关（按需自由组合，桌面直接拖动位置）", "一、互動模組開關（按需自由組合，桌面直接拖曳位置）", "1. Interactive Widget Modules (Drag anywhere on desktop)", "1. ウィジェットモジュール（デスクトップ上で自由に配置）", "1. 위젯 모듈 켜기/끄기 (바탕화면에서 드래그 이동)", "1. Módulos de widgets (arrastrables en escritorio)", "1. Modules de widgets (déplaçables sur le bureau)", "1. Widget-Module (frei verschiebbar)", "1. Модули виджетов (перетаскиваемые)", "1. Módulos de widgets (arrastáveis)" } },
            { "t2_m_clock",         new[] { "美学主时钟", "美學主時鐘", "Aesthetic Clock", "メイン時計", "메인 시계", "Reloj estético", "Horloge", "Hauptuhr", "Часы", "Relógio" } },
            { "t2_m_todo",          new[] { "桌面待办清单", "桌面待辦清單", "Desktop To-Do", "タスク一覧", "할 일 목록", "Lista de tareas", "Liste de tâches", "Aufgabenliste", "Список задач", "Lista de tarefas" } },
            { "t2_m_music",         new[] { "音乐遥控与音量", "音樂遙控與音量", "Music & Volume", "音楽リモコン", "음악 및 볼륨", "Música y volumen", "Musique & Volume", "Musik & Lautst.", "Музыка и звук", "Música e volume" } },
            { "t2_m_lyrics",        new[] { "实时同步双语歌词", "即時同步雙語歌詞", "Live Synced Lyrics", "リアルタイム歌詞", "실시간 가사", "Letras en vivo", "Paroles en direct", "Live-Songtexte", "Текст песен", "Letras ao vivo" } },
            { "t2_m_vis",           new[] { "底部中央音乐律动条", "底部中央音樂律動條", "Bottom Audio Visualizer", "オーディオビジュアライザ", "하단 음악 비주얼라이저", "Visualizador audio", "Visualiseur audio", "Audio-Visualizer", "Визуализатор", "Visualizador" } },
            { "t2_m_pomo",          new[] { "番茄专注钟", "番茄專注鐘", "Pomodoro Timer", "ポモドーロ", "뽀모도로 타이머", "Temporizador", "Minuteur Pomodoro", "Pomodoro-Timer", "Помодоро", "Pomodoro" } },
            { "t2_m_cd",            new[] { "时间沙漏与倒数日", "時間沙漏與倒數日", "Progress & Countdown", "時間進捗・カウントダウン", "시간 진행 및 D-Day", "Progreso y cuenta", "Chrono & Compte", "Fortschritt & Countd.", "Прогресс и отсчёт", "Progresso e contagem" } },
            { "t2_m_stats",         new[] { "硬件状态 (CPU/内存/GPU)", "硬體狀態 (CPU/記憶體/GPU)", "System Stats (CPU/RAM/GPU)", "CPU / メモリ / GPU", "하드웨어 상태 (CPU/RAM/GPU)", "Monitor (CPU/RAM/GPU)", "Stats (CPU/RAM/GPU)", "Systemstatus (CPU/RAM/GPU)", "CPU / ОЗУ / GPU", "Status (CPU/RAM/GPU)" } },
            { "t2_s2",              new[] { "二、时钟美学与独立字号", "二、時鐘美學與獨立字號", "2. Clock Typography & Surface", "2. 時計デザインと文字サイズ", "2. 시계 스타일 및 글꼴 크기", "2. Estilo y tamaño del reloj", "2. Style et police d'horloge", "2. Uhrenstil & Schriftgröße", "2. Стиль и размер часов", "2. Estilo e fonte do relógio" } },
            { "t2_clk_dig",         new[] { "杂志数字时钟", "雜誌數字時鐘", "Editorial Digital", "デジタル時計", "디지털 시계", "Digital moderno", "Numérique", "Digitaluhr", "Цифровые", "Digital" } },
            { "t2_clk_flip",        new[] { "复古翻页时钟", "復古翻頁時鐘", "Retro Flip Clock", "フリップ時計", "플립 시계", "Reloj abatible", "Horloge à volets", "Klappuhr", "Перекидные", "Relógio Flip" } },
            { "t2_clk_ana",         new[] { "极简模拟表盘", "極簡類比錶盤", "Minimal Analog", "アナログ時計", "아날로그 시계", "Analógico", "Analogique", "Analoguhr", "Аналоговые", "Analógico" } },
            { "t2_st_bw",           new[] { "纯白无底框（推荐）", "純白無底框（推薦）", "Frameless White", "枠なし白文字", "프레임리스 화이트", "Sin marco blanco", "Sans cadre blanc", "Rahmenlos Weiß", "Без рамки (бел.)", "Sem borda branco" } },
            { "t2_st_bd",           new[] { "深墨无底框", "深墨無底框", "Frameless Dark", "枠なしダーク", "프레임리스 다크", "Sin marco oscuro", "Sans cadre sombre", "Rahmenlos Dunkel", "Без рамки (тёмн.)", "Sem borda escuro" } },
            { "t2_st_cl",           new[] { "浅色磨砂卡", "淺色磨砂卡", "Light Frosted Card", "ライトガラス", "라이트 카드", "Tarjeta clara", "Carte givrée claire", "Helle Glaskarte", "Светлая карта", "Cartão claro" } },
            { "t2_st_cp",           new[] { "暖珊瑚微光卡", "暖珊瑚微光卡", "Warm Peach Card", "コーラルカード", "웜 코랄 카드", "Tarjeta coral", "Carte corail", "Korallenkarte", "Коралл. карта", "Cartão coral" } },
            { "t2_st_cd",           new[] { "深色毛玻璃卡", "深色毛玻璃卡", "Dark Frosted Card", "ダークガラス", "다크 글래스 카드", "Tarjeta oscura", "Carte sombre", "Dunkle Glaskarte", "Тёмная карта", "Cartão escuro" } },
            { "t2_sl_tfs",          new[] { "时钟主时间字号（独立调节）", "時鐘主時間字號（獨立調整）", "Clock Main Time Size", "時計メイン文字サイズ", "시계 메인 글자 크기", "Tamaño de la hora", "Taille de l'heure", "Uhrzeit-Schriftgröße", "Размер цифр часов", "Tamanho da hora" } },
            { "t2_sl_sfs",          new[] { "问候语与日期字号（独立调节）", "問候語與日期字號（獨立調整）", "Greeting & Date Font Size", "挨拶・日付の文字サイズ", "인사말 및 날짜 크기", "Tamaño de fecha", "Taille date & accueil", "Datums-Schriftgröße", "Размер даты", "Tamanho da data" } },
            { "t2_tg_greet",        new[] { "顶部问候语", "頂部問候語", "Greeting", "挨拶テキスト", "인사말 표시", "Saludo", "Message d'accueil", "Begrüßung", "Приветствие", "Saudação" } },
            { "t2_tg_date",         new[] { "日期与星期", "日期與星期", "Date & Weekday", "日付と曜日", "날짜 및 요일", "Fecha y día", "Date et jour", "Datum & Tag", "Дата и день", "Data e dia" } },
            { "t2_tg_sec",          new[] { "跳动秒数", "跳動秒數", "Live Seconds", "秒表示", "초 표시", "Segundos", "Secondes", "Sekunden", "Секунды", "Segundos" } },
            { "t2_date_hdr",        new[] { "日期格式、农历小字与传统节日 / 节气", "日期格式、農曆小字與傳統節日 / 節氣", "Date Format, Holidays & Lunar Calendar", "日付形式・祝日・季節表示", "날짜 형식 · 공휴일 · 음력 표시", "Formato de fecha y festivos", "Format de date et jours fériés", "Datumsformat & Feiertage", "Формат даты и праздники", "Formato de data e feriados" } },
            { "t2_tg_wlunar",       new[] { "桌面时钟显示农历小字", "桌面時鐘顯示農曆小字", "Clock Lunar Subtitle (CJK)", "時計に季節・旧暦表示", "시계에 음력 소표기", "Subtítulo lunar", "Sous-titre lunaire", "Mondkalender (Uhr)", "Лунный календарь", "Subtítulo lunar" } },
            { "t2_tg_wfest",        new[] { "桌面时钟显示节日与节气徽标", "桌面時鐘顯示節日與節氣徽標", "Clock Holiday Badge", "時計に祝日バッジ表示", "시계에 공휴일 배지", "Insignia de festivos", "Badge jours fériés", "Feiertags-Badge", "Значки праздников", "Selo de feriados" } },
            { "t2_tg_wnext",        new[] { "显示下一重要节日倒计时", "顯示下一重要節日倒數", "Next Holiday Countdown", "次の祝日カウントダウン", "다음 공휴일 D-Day", "Cuenta atrás festivo", "Compte à rebours férié", "Feiertags-Countdown", "Отсчёт до праздника", "Contagem p/ feriado" } },
            { "t2_tg_clunar",       new[] { "日历面板显示农历小字", "日曆面板顯示農曆小字", "Calendar Lunar Sub-labels", "カレンダー詳細表示", "달력에 음력 표시", "Subtítulos en calendario", "Détails calendrier", "Kalender-Untertitel", "Подписи в календаре", "Detalhes no calendário" } },
            { "t2_tg_cfest",        new[] { "日历面板高亮节日与节气", "日曆面板高亮節日與節氣", "Highlight Holidays in Calendar", "カレンダーで祝日を強調", "달력에서 공휴일 강조", "Resaltar festivos", "Surligner jours fériés", "Feiertage hervorheben", "Выделять праздники", "Destacar feriados" } },
            { "t2_s3",              new[] { "三、音乐卡片、歌词与中央音乐律动条", "三、音樂卡片、歌詞與中央音樂律動條", "3. Music Card, Lyrics & Audio Visualizer", "3. 音楽カード・歌詞・ビジュアライザ", "3. 음악 카드 · 가사 · 비주얼라이저", "3. Música, letras y visualizador", "3. Musique, paroles et visualiseur", "3. Musik, Songtexte & Visualizer", "3. Музыка, тексты и визуализатор", "3. Música, letras e visualizador" } },
            { "t2_mv_art",          new[] { "专辑封面 + 角标", "專輯封面 + 角標", "Album Art + Badge", "カバー + アイコン", "앨범 커버 + 배지", "Portada + insignia", "Pochette + badge", "Cover + Symbol", "Обложка + значок", "Capa + ícone" } },
            { "t2_mv_vin",          new[] { "黑胶圆形封面", "黑膠圓形封面", "Vinyl Disc", "レコード風", "바이닐 원형", "Disco vinilo", "Vinyle rond", "Schallplatte", "Винил", "Vinil redondo" } },
            { "t2_mv_app",          new[] { "播放器图标", "播放器圖示", "App Icon", "アプリアイコン", "앱 아이콘", "Icono app", "Icône appli", "App-Symbol", "Значок плеера", "Ícone do app" } },
            { "t2_mv_min",          new[] { "纯文字极简", "純文字極簡", "Text Only", "テキストのみ", "텍스트만", "Solo texto", "Texte seul", "Nur Text", "Только текст", "Apenas texto" } },
            { "t2_mi_src",          new[] { "歌名 + 歌手 · 来源", "歌名 + 歌手 · 來源", "Title + Artist · Source", "曲名 + 歌手・ソース", "제목 + 아티스트 · 소스", "Título + Artista · Fuente", "Titre + Artiste · Source", "Titel + Interpret · Quelle", "Трек + Артист · Источник", "Título + Artista · Fonte" } },
            { "t2_mi_alb",          new[] { "歌名 + 歌手 · 专辑", "歌名 + 歌手 · 專輯", "Title + Artist · Album", "曲名 + 歌手・アルバム", "제목 + 아티스트 · 앨범", "Título + Artista · Álbum", "Titre + Artiste · Album", "Titel + Interpret · Album", "Трек + Артист · Альбом", "Título + Artista · Álbum" } },
            { "t2_mi_tit",          new[] { "仅显示歌名", "僅顯示歌名", "Title Only", "曲名のみ", "제목만 표시", "Solo título", "Titre seul", "Nur Titel", "Только название", "Apenas título" } },
            { "t2_tg_prog",         new[] { "播放进度条", "播放進度條", "Progress Bar", "再生バー", "재생 진행률", "Barra progreso", "Progression", "Fortschritt", "Прогресс", "Progresso" } },
            { "t2_tg_autohide",     new[] { "空闲自动隐藏", "閒置自動隱藏", "Auto-Hide Idle", "停止時非表示", "유휴 시 숨김", "Ocultar inactivo", "Masquer inactif", "Bei Pause ausbl.", "Скрывать в простое", "Ocultar parado" } },
            { "t2_tg_trans",        new[] { "同步双语翻译", "同步雙語翻譯", "Translated Lyrics", "翻訳歌詞を表示", "번역 가사 표시", "Letras traducidas", "Traduction paroles", "Übersetzung", "Перевод текста", "Tradução da letra" } },
            { "t2_ly_card",         new[] { "磨砂玻璃歌词卡", "磨砂玻璃歌詞卡", "Frosted Lyrics Card", "ガラス歌詞カード", "글래스 가사 카드", "Tarjeta de letras", "Carte de paroles", "Glas-Songtextkarte", "Карта текста", "Cartão de letras" } },
            { "t2_ly_float",        new[] { "无底框电影字幕", "無底框電影字幕", "Floating Cinema Subtitles", "枠なし映画字幕", "자막 스타일 가사", "Subtítulos flotantes", "Sous-titres cinéma", "Schwebende Untertitel", "Субтитры", "Legendas flutuantes" } },
            { "t2_ly_3",            new[] { "沉浸三行", "沉浸三行", "3-Line Immersive", "3行表示", "3줄 몰입", "3 líneas", "3 lignes", "3 Zeilen", "3 строки", "3 linhas" } },
            { "t2_ly_1",            new[] { "极简单行", "極簡單行", "1-Line Minimal", "1行シンプル", "1줄 미니멀", "1 línea", "1 ligne", "1 Zeile", "1 строка", "1 linha" } },
            { "t2_sl_lyfs",         new[] { "歌词主句字号", "歌詞主句字號", "Lyrics Font Size", "歌詞フォントサイズ", "가사 글꼴 크기", "Tamaño de letra", "Taille des paroles", "Songtext-Größe", "Размер текста", "Tamanho da letra" } },
            { "t2_vis_hdr",         new[] { "中央音乐律动条形态（自动提取封面主色调 · 实时跟随节奏）", "中央音樂律動條形態（自動提取封面主色調 · 即時跟隨節奏）", "Audio Visualizer Style (Adaptive Cover Accent Color)", "ビジュアライザ形態（カバー色自動連動）", "오디오 비주얼라이저 형태 (커버 색상 자동 추출)", "Estilo del visualizador de audio", "Style du visualiseur audio", "Audio-Visualizer-Stil", "Стиль визуализатора", "Estilo do visualizador" } },
            { "t2_vis_mir",         new[] { "中心对称液态声波（推荐）", "中心對稱液態聲波（推薦）", "Symmetric Liquid Wave", "対称ウェーブ（推奨）", "대칭 리퀴드 웨이브", "Onda simétrica", "Onde symétrique", "Symmetrische Welle", "Симметричная волна", "Onda simétrica" } },
            { "t2_vis_bar",         new[] { "极简贴底跃动线条", "極簡貼底躍動線條", "Minimal Bars", "ミニマルバー", "미니멀 바", "Barras mínimas", "Barres minimalistes", "Minimal-Balken", "Полосы", "Barras mínimas" } },
            { "t2_vis_wav",         new[] { "柔美丝带频谱曲线", "柔美絲帶頻譜曲線", "Silk Ribbon Curve", "リボンカーブ", "실크 리본 커브", "Curva de cinta", "Courbe ruban", "Seidenkurve", "Лента спектра", "Curva de fita" } },
            { "t2_sl_vgain",        new[] { "音乐律动幅度增益", "音樂律動幅度增益", "Visualizer Gain", "振幅ゲイン", "비주얼라이저 게인", "Ganancia", "Gain", "Verstärkung", "Усиление", "Ganho" } },
            { "t2_sl_vw",           new[] { "音乐律动条横向长度", "音樂律動條橫向長度", "Visualizer Width", "横幅サイズ", "비주얼라이저 너비", "Ancho", "Largeur", "Breite", "Ширина", "Largura" } },
            { "t2_sl_vh",           new[] { "音乐律动条最大高度", "音樂律動條最大高度", "Visualizer Height", "最大高さ", "비주얼라이저 높이", "Altura", "Hauteur", "Höhe", "Высота", "Altura" } },
            { "t2_s4",              new[] { "四、整体缩放、倒数日与位置", "四、整體縮放、倒數日與位置", "4. Overall Scale, Countdown & Position", "4. 全体スケール・カウントダウン・位置", "4. 전체 배율 · D-Day · 위치", "4. Escala, cuenta atrás y posición", "4. Échelle, compte à rebours & position", "4. Skalierung, Countdown & Position", "4. Масштаб, отсчёт и позиция", "4. Escala, contagem e posição" } },
            { "t2_sl_wscale",       new[] { "小组件卡片整体缩放", "小工具卡片整體縮放", "Overall Widget Scale", "全体スケール", "위젯 전체 배율", "Escala general", "Échelle globale", "Gesamtskalierung", "Общий масштаб", "Escala geral" } },
            { "t2_cd_title",        new[] { "倒数日事件名", "倒數日事件名稱", "Countdown Event", "イベント名", "D-Day 이벤트명", "Evento", "Événement", "Ereignis", "Событие", "Evento" } },
            { "t2_cd_date",         new[] { "目标日期 (YYYY-MM-DD)", "目標日期 (YYYY-MM-DD)", "Target Date (YYYY-MM-DD)", "目標日 (YYYY-MM-DD)", "목표 날짜 (YYYY-MM-DD)", "Fecha (YYYY-MM-DD)", "Date (AAAA-MM-JJ)", "Datum (JJJJ-MM-TT)", "Дата (ГГГГ-ММ-ДД)", "Data (AAAA-MM-DD)" } },
            { "t2_reset_pos",       new[] { "↺ 重置小组件位置到左上角 (48, 44)", "↺ 重設小工具位置到左上角 (48, 44)", "↺ Reset Widget Position to Top-Left", "↺ 左上へ位置リセット", "↺ 왼쪽 상단으로 위치 초기화", "↺ Restablecer posición", "↺ Réinitialiser la position", "↺ Position zurücksetzen", "↺ Сбросить позицию", "↺ Redefinir posição" } },

            // Tab 3 Desktop Shelf
            { "t3_s1",              new[] { "一、桌面文件专区开关与外观形态", "一、桌面檔案專區開關與外觀形態", "1. Desktop Shelf Toggle & Style", "1. デスクトップファイルの表示と外観", "1. 데스크톱 파일 영역 켜기 및 스타일", "1. Activar y estilo de zona de archivos", "1. Activation et style du panneau", "1. Desktop-Ablage & Stil", "1. Панель файлов и оформление", "1. Ativar e estilo dos arquivos" } },
            { "t3_enable",          new[] { "开启桌面文件专区（贴合壁纸底层，支持拖放、Space 极速预览、Ctrl+V 截图直存）", "開啟桌面檔案專區（貼合桌布底層，支援拖放、Space 快速預覽、Ctrl+V 截圖直存）", "Enable Desktop File Shelf (Wallpaper layer, Drag & Drop, Space QuickLook, Ctrl+V Paste)", "デスクトップファイルを有効化（ドラッグ＆ドロップ・Spaceプレビュー・Ctrl+V貼付対応）", "데스크톱 파일 영역 사용 (드래그 앤 드롭, Space 미리보기, Ctrl+V 붙여넣기 지원)", "Activar zona de archivos (arrastrar, Space vista rápida, Ctrl+V pegar)", "Activer le panneau de fichiers (Glisser-déposer, Espace, Ctrl+V)", "Desktop-Ablage aktivieren (Drag & Drop, Leertaste Vorschau, Strg+V)", "Включить панель файлов (Drag & Drop, Пробел просмотр, Ctrl+V)", "Ativar painel de arquivos (Arrastar, Espaço visualizar, Ctrl+V)" } },
            { "t3_st_glass",        new[] { "通透磨砂舱（推荐 · 与 Dock 一致）", "通透磨砂艙（推薦 · 與 Dock 一致）", "Frosted Glass (Matches Dock)", "フロストガラス（推奨）", "프로스트 글래스 (추천)", "Cristal esmerilado", "Verre dépoli", "Milchglas (Empfohlen)", "Матовое стекло", "Vidro fosco" } },
            { "t3_st_amb",          new[] { "极简轻烟（更淡更融于壁纸）", "極簡輕煙（更淡更融於桌布）", "Ambient Mist", "アンビエントミスト", "앰비언트 미스트", "Bruma sutil", "Brume légère", "Sanfter Nebel", "Лёгкая дымка", "Névoa suave" } },
            { "t3_st_free",         new[] { "纯享悬浮画廊（无外框直浮壁纸）", "純享懸浮藝廊（無外框直浮桌布）", "Frameless Gallery", "フレームレスギャラリー", "프레임리스 갤러리", "Galería sin marco", "Galerie sans cadre", "Rahmenlose Galerie", "Галерея без рамки", "Galeria sem borda" } },
            { "t3_s2",              new[] { "二、文件呈现美学与过滤习惯", "二、檔案呈現美學與過濾習慣", "2. Presentation & Filtering", "2. 表示スタイルとフィルタ", "2. 표시 스타일 및 필터", "2. Presentación y filtros", "2. Présentation et filtres", "2. Darstellung & Filter", "2. Отображение и фильтры", "2. Exibição e filtros" } },
            { "t3_o_pure",          new[] { "图片/视频纯图无字（悬停显名）", "圖片/影片純圖無字（懸停顯名）", "Borderless Pure Images (Hover Name)", "画像・動画を文字なしで表示", "이미지/영상 이름 숨김 (호버 표시)", "Imágenes sin texto", "Images sans texte", "Reine Fotokarten", "Фото без текста", "Fotos sem texto" } },
            { "t3_o_ext",           new[] { "文档与音乐隐藏后缀名", "文件與音樂隱藏副檔名", "Hide File Extensions", "拡張子を非表示", "파일 확장자 숨김", "Ocultar extensiones", "Masquer extensions", "Dateiendungen ausbl.", "Скрыть расширения", "Ocultar extensões" } },
            { "t3_o_lnk",           new[] { "自动过滤软件快捷方式 (.lnk)", "自動過濾軟體捷徑 (.lnk)", "Hide App Shortcuts (.lnk)", "ショートカット (.lnk) 除外", "바로 가기 (.lnk) 제외", "Ocultar accesos (.lnk)", "Masquer raccourcis (.lnk)", "Verknüpfungen ausbl.", "Скрыть ярлыки (.lnk)", "Ocultar atalhos (.lnk)" } },
            { "t3_o_single",        new[] { "单击直接打开文件（关则双击）", "單擊直接開啟檔案（關則雙擊）", "Single-Click to Open Files", "シングルクリックで開く", "원클릭으로 파일 열기", "Abrir con un clic", "Ouvrir en un clic", "Mit Einzelklick öffnen", "Открывать одним кликом", "Abrir com um clique" } },
            { "t3_o_cat",           new[] { "显示顶部分类筛选胶囊", "顯示頂部分類篩選膠囊", "Show Category Filter Bar", "カテゴリバーを表示", "카테고리 필터 표시", "Mostrar categorías", "Afficher catégories", "Kategorien anzeigen", "Показать категории", "Mostrar categorias" } },
            { "t3_o_stash",         new[] { "隐藏「桌面收纳」文件夹", "隱藏「桌面收納」資料夾", "Hide Desktop Stash Folder", "整理フォルダを隠す", "정리 폴더 숨기기", "Ocultar carpeta Stash", "Masquer dossier Stash", "Stash-Ordner ausblenden", "Скрыть папку Stash", "Ocultar pasta Stash" } },
            { "t3_o_col",           new[] { "折叠为极简桌面胶囊", "摺疊為極簡桌面膠囊", "Collapse to Compact Pill", "カプセル表示に折りたたむ", "컴팩트 캡슐로 접기", "Contraer en cápsula", "Réduire en pilule", "Kompakt einklappen", "Свернуть в капсулу", "Recolher em cápsula" } },
            { "t3_s3",              new[] { "三、布局尺寸与默认排序", "三、版面尺寸與預設排序", "3. Grid Size & Default Sort", "3. グリッドサイズと並び順", "3. 크기 및 기본 정렬", "3. Tamaño y orden", "3. Taille et tri par défaut", "3. Größe & Sortierung", "3. Размеры и сортировка", "3. Tamanho e ordenação" } },
            { "t3_sl_card",         new[] { "文件卡片尺寸", "檔案卡片尺寸", "File Card Size", "カードサイズ", "파일 카드 크기", "Tamaño de tarjeta", "Taille des cartes", "Kartengröße", "Размер карточек", "Tamanho do cartão" } },
            { "t3_sl_cols",         new[] { "每行显示列数", "每行顯示欄數", "Columns per Row", "1行の列数", "가로 열 수", "Columnas por fila", "Colonnes par ligne", "Spalten pro Zeile", "Колонок в ряду", "Colunas por linha" } },
            { "t3_col_unit",        new[] { "{0} 列", "{0} 欄", "{0} cols", "{0} 列", "{0}열", "{0} col.", "{0} col.", "{0} Sp.", "{0} кол.", "{0} col." } },
            { "t3_sl_maxh",         new[] { "专区最大高度", "專區最大高度", "Max Shelf Height", "最大高さ", "최대 높이", "Altura máxima", "Hauteur max", "Max. Höhe", "Макс. высота", "Altura máxima" } },
            { "t3_s4",              new[] { "四、监控目录与位置管理", "四、監控目錄與位置管理", "4. Watched Folder & Position", "4. 対象フォルダと位置管理", "4. 모니터링 폴더 및 위치", "4. Carpeta y posición", "4. Dossier surveillé & position", "4. Ordner & Position", "4. Папка и расположение", "4. Pasta monitorada e posição" } },
            { "t3_dir_sub",         new[] { "当前同步目录（支持直接把文件拖入或拖出到任意应用 / 回收站）", "目前同步目錄（支援直接將檔案拖入或拖出至任意應用 / 資源回收筒）", "Synced folder (drag files in/out to any app or Recycle Bin)", "同期フォルダ（他アプリやごみ箱へドラッグ＆ドロップ可能）", "동기화 폴더 (다른 앱이나 휴지통으로 드래그 앤 드롭 가능)", "Carpeta sincronizada (arrastra hacia/desde cualquier app)", "Dossier synchronisé (glisser-déposer bidirectionnel)", "Synchronisierter Ordner (Drag & Drop in beide Richtungen)", "Синхронизируемая папка (Drag & Drop в любые окна)", "Pasta sincronizada (arraste para qualquer app)" } },
            { "t3_pick_dir",        new[] { "更换监控目录…", "更換監控目錄…", "Change Folder...", "フォルダ変更…", "폴더 변경…", "Cambiar carpeta…", "Changer de dossier…", "Ordner ändern…", "Выбрать папку…", "Alterar pasta…" } },
            { "t3_reset_desk",      new[] { "恢复默认真实桌面", "恢復預設真實桌面", "Reset to Desktop", "デスクトップに戻す", "기본 바탕화면 복원", "Restaurar Escritorio", "Bureau par défaut", "Standard-Desktop", "Вернуть Рабочий стол", "Restaurar Área de Trab." } },
            { "t3_reset_pos",       new[] { "↺ 重置专区位置到右上角", "↺ 重設專區位置到右上角", "↺ Reset Position", "↺ 右上にリセット", "↺ 위치 초기화", "↺ Restablecer pos.", "↺ Réinitialiser pos.", "↺ Position zurücks.", "↺ Сбросить позицию", "↺ Redefinir posição" } },
            { "t3_toggle_icons",    new[] { "切换系统原生桌面图标显隐", "切換系統原生桌面圖示顯隱", "Toggle Windows Desktop Icons", "Windows デスクトップアイコン切替", "Windows 바탕화면 아이콘 토글", "Mostrar/ocultar iconos Escritorio", "Afficher/masquer icônes Bureau", "Desktop-Symbole umschalten", "Скрыть/показать иконки стола", "Alternar ícones do Windows" } },
            { "t3_tip_banner",      new[] { "高效快捷键：单击直接打开 · Space 空格（或中键）高清预览 · 拖放到文件夹卡片直接归档 · Ctrl+V 直接把剪贴板截图存为桌面图片 · F2 重命名 · Delete 移入回收站。", "高效快捷鍵：單擊直接開啟 · Space 空白鍵（或中鍵）高畫質預覽 · 拖放至資料夾直接歸檔 · Ctrl+V 剪貼簿截圖直存桌面 · F2 重新命名 · Delete 移至資源回收筒。", "Shortcuts: Click to open · Space / Middle-click for QuickLook · Drop onto folders to move · Ctrl+V pastes screenshots as PNG · F2 rename · Delete to Recycle Bin.", "ショートカット: クリックで開く・Space/中クリックでプレビュー・フォルダへドロップで整理・Ctrl+Vで画像保存・F2名前変更・Delごみ箱へ。", "단축키: 클릭 열기 · Space/가운데 클릭 빠른 미리보기 · 폴더로 드래그 정리 · Ctrl+V 스크린샷 저장 · F2 이름 변경 · Delete 휴지통 이동.", "Atajos: Clic abrir · Espacio/Botón central vista rápida · Arrastrar a carpetas · Ctrl+V pegar captura · F2 renombrar · Supr papelera.", "Raccourcis : Clic ouvrir · Espace aperçu · Déposer sur dossier · Ctrl+V coller capture · F2 renommer · Suppr corbeille.", "Kurzbefehle: Klick Öffnen · Leertaste Vorschau · Auf Ordner ziehen · Strg+V Screenshot einfügen · F2 Umbenennen · Entf Papierkorb.", "Клавиши: Клик — открыть · Пробел — просмотр · Перетащите на папку · Ctrl+V — вставить скриншот · F2 — переименовать · Del — в корзину.", "Atalhos: Clique abrir · Espaço visualizar · Soltar em pastas · Ctrl+V colar captura · F2 renomear · Del lixeira." } },

            // Tab 4 Behavior & Backup
            { "t4_behavior",        new[] { "交互行为", "互動行為", "Interaction & Behavior", "動作と挙動", "동작 및 상호작용", "Comportamiento", "Comportement", "Verhalten", "Поведение", "Comportamento" } },
            { "t4_min_startup",     new[] { "开机自启窗口自动静默最小化（登录后自动收起弹出的自启软件）", "開機自啟視窗自動靜默最小化（登入後自動收起彈出的自啟軟體）", "Auto-minimize startup apps silently after login", "起動時の自動実行ウィンドウを自動で最小化", "로그인 후 시작 프로그램 창 자동 최소화", "Minimizar apps de inicio automáticamente", "Réduire automatiquement les applis au démarrage", "Autostart-Fenster beim Login minimieren", "Автосворачивание окон при запуске системы", "Minimizar apps de inicialização automaticamente" } },
            { "t4_smart_hide",      new[] { "智能避让（全屏游戏/视频与最大化窗口自动隐藏）", "智慧避讓（全螢幕遊戲/影片與最大化視窗自動隱藏）", "Smart Auto-Hide (hide for fullscreen / maximized windows)", "スマート自動非表示（全画面ゲーム・動画・最大化時）", "스마트 자동 숨김 (전체 화면 게임/영상 및 최대화 시)", "Ocultado inteligente (pantalla completa / maximizado)", "Masquage intelligent (plein écran / maximisé)", "Smart-Ausblenden (Vollbild & maximierte Fenster)", "Умное автоскрытие (полный экран и развёрнутые окна)", "Ocultamento inteligente (tela cheia / maximizado)" } },
            { "t4_dyn_apps",        new[] { "动态运行区（新打开的未固定应用自动显示在 Dock 中区）", "動態執行區（新開啟的未釘選應用自動顯示在 Dock 中區）", "Dynamic Running Zone (show unpinned open apps on Dock)", "実行中アプリゾーン（未ピン留めアプリを Dock に表示）", "실행 중인 앱 영역 (미고정 실행 앱을 Dock에 표시)", "Zona dinámica (mostrar apps abiertas no fijadas)", "Zone dynamique (afficher les applis ouvertes)", "Dynamischer Bereich (geöffnete Apps im Dock zeigen)", "Динамическая зона (показывать открытые приложения)", "Zona dinâmica (mostrar apps abertos no Dock)" } },
            { "t4_lp_labels",       new[] { "启动台显示应用名称（关闭则为纯图标网格）", "啟動台顯示應用名稱（關閉則為純圖示網格）", "Show app labels in Launchpad (off for icon-only grid)", "ランチャーにアプリ名を表示（オフでアイコンのみ）", "런치패드에 앱 이름 표시 (끄면 아이콘만 표시)", "Mostrar nombres en Launchpad", "Afficher les noms dans le Launchpad", "App-Namen im Launchpad anzeigen", "Показывать подписи в Launchpad", "Mostrar nomes no Launchpad" } },
            { "t4_top_stats",       new[] { "顶部灵动栏显示 CPU / 内存占用", "頂部靈動列顯示 CPU / 記憶體使用率", "Show CPU / RAM usage on Top Bar", "トップバーに CPU / メモリ使用率を表示", "상단 바에 CPU / 메모리 사용량 표시", "Mostrar CPU / RAM en la barra superior", "Afficher CPU / RAM dans la barre haute", "CPU / RAM in der oberen Leiste zeigen", "Показывать CPU / ОЗУ в верхней панели", "Mostrar CPU / RAM na barra superior" } },
            { "t4_search_eng",      new[] { "Spotlight 极速搜索默认网页引擎", "Spotlight 極速搜尋預設網頁引擎", "Spotlight Default Web Search Engine", "Spotlight 既定の検索エンジン", "Spotlight 기본 웹 검색 엔진", "Buscador web predeterminado", "Moteur de recherche par défaut", "Standard-Suchmaschine", "Поисковик по умолчанию", "Buscador padrão do Spotlight" } },
            { "t4_quick_ops",       new[] { "快捷桌面操作", "快捷桌面操作", "Quick Desktop Actions", "クイック操作", "빠른 데스크톱 작업", "Acciones rápidas", "Actions rapides", "Schnellaktionen", "Быстрые действия", "Ações rápidas" } },
            { "t4_btn_deskicons",   new[] { "一键切换：显示 / 隐藏桌面图标", "一鍵切換：顯示 / 隱藏桌面圖示", "Toggle Desktop Icons", "デスクトップアイコン表示切替", "바탕화면 아이콘 표시 전환", "Mostrar/ocultar iconos", "Afficher/masquer icônes", "Desktop-Symbole umschalten", "Показать/скрыть иконки", "Alternar ícones da área" } },
            { "t4_btn_stash",       new[] { "打开「桌面收纳」文件夹", "開啟「桌面收納」資料夾", "Open Desktop Stash Folder", "整理フォルダを開く", "바탕화면 정리 폴더 열기", "Abrir carpeta Stash", "Ouvrir le dossier Stash", "Stash-Ordner öffnen", "Открыть папку Stash", "Abrir pasta Stash" } },
            { "t4_btn_cache",       new[] { "清理图标启动缓存（图标异常时用）", "清理圖示快取（圖示異常時使用）", "Clear Icon Cache", "アイコンキャッシュをクリア", "아이콘 캐시 정리", "Limpiar caché de iconos", "Vider le cache d'icônes", "Symbol-Cache leeren", "Очистить кэш значков", "Limpar cache de ícones" } },
            { "t4_switch_hdr",      new[] { "一键切换状态（零文件丢失，随时双向来回切换）", "一鍵切換狀態（零檔案遺失，隨時雙向來回切換）", "One-Click State Switch (Zero File Loss)", "ワンクリック切替（ファイル消失なし）", "원클릭 상태 전환 (파일 손실 없음)", "Cambio de estado en un clic", "Bascule en un clic", "Ein-Klick-Umschaltung", "Переключение в один клик", "Alternância em um clique" } },
            { "t4_btn_apply",       new[] { "一键恢复美化设置…", "一鍵恢復美化設定…", "Restore Theme...", "美化状態を復元…", "테마 복원…", "Restaurar tema…", "Restaurer thème…", "Design herstellen…", "Восстановить…", "Restaurar tema…" } },
            { "t4_apply_title",     new[] { "一键恢复到完整美化状态", "一鍵恢復至完整美化狀態", "Restore Full Customized Desktop", "フルカスタマイズ状態を復元", "전체 꾸미기 상태로 복원", "Restaurar escritorio personalizado", "Restaurer le bureau personnalisé", "Anpassung vollständig herstellen", "Восстановить оформление", "Restaurar personalização" } },
            { "t4_live_badge",      new[] { "实时追踪最新版", "即時追蹤最新版", "Live Synced", "最新版を自動追従", "최신 버전 자동 추적", "Sincronizado", "À jour en direct", "Immer aktuell", "Актуальная версия", "Sempre atualizado" } },
            { "t4_btn_restore",     new[] { "一键还原美化前…", "一鍵還原美化前…", "Restore Native...", "標準状態に戻す…", "원래대로 복원…", "Restaurar Windows…", "Restaurer Windows…", "Originalzustand…", "Вернуть Windows…", "Restaurar Windows…" } },
            { "t4_restore_title",   new[] { "一键还原到美化前初始状态", "一鍵還原至美化前初始狀態", "Restore Original Windows Desktop", "Windows 標準状態へ完全復元", "Windows 초기 상태로 복원", "Restaurar Windows original", "Restaurer Windows d'origine", "Windows-Originalzustand herstellen", "Вернуть исходный Windows", "Restaurar Windows original" } },
            { "t4_restore_sub",     new[] { "恢复原生任务栏、还原全部原始桌面图标、移除自启任务与注册表修改（需二次确认）", "恢復原生工作列、還原全部原始桌面圖示、移除自啟工作與登錄檔修改（需二次確認）", "Restores native taskbar, original desktop icons, and removes startup task (confirmation required)", "標準タスクバー・元のアイコンを復元し、自動起動を解除します（確認あり）", "기본 작업 표시줄과 바탕화면 아이콘을 복원하고 시작 작업을 제거합니다", "Restaura la barra de Windows, iconos originales y quita el inicio automático", "Restaure la barre des tâches, les icônes d'origine et supprime le démarrage auto", "Stellt Taskleiste und Original-Symbole wieder her und entfernt Autostart", "Восстанавливает панель задач, исходные ярлыки и удаляет автозапуск", "Restaura barra do Windows, ícones originais e remove a inicialização" } },
            { "tog_on",             new[] { "开", "開", "On", "オン", "켬", "Sí", "Oui", "An", "Вкл", "Sim" } },
            { "tog_off",            new[] { "关", "關", "Off", "オフ", "끔", "No", "Non", "Aus", "Выкл", "Não" } },
            { "val_empty",          new[] { "名称不能为空", "名稱不能為空", "Name cannot be empty", "名前を入力してください", "이름을 입력하세요", "El nombre no puede estar vacío", "Le nom ne peut pas être vide", "Name darf nicht leer sein", "Имя не может быть пустым", "O nome não pode ficar vazio" } },
            { "val_invalid",        new[] { "名称不能包含特殊符号 \\ / : * ? \" < > |", "名稱不能包含特殊符號 \\ / : * ? \" < > |", "Name cannot contain \\ / : * ? \" < > |", "名前に \\ / : * ? \" < > | は使えません", "이름에 \\ / : * ? \" < > | 를 쓸 수 없습니다", "No puede contener \\ / : * ? \" < > |", "Ne peut pas contenir \\ / : * ? \" < > |", "Darf kein \\ / : * ? \" < > | enthalten", "Нельзя использовать \\ / : * ? \" < > |", "Não pode conter \\ / : * ? \" < > |" } },
            { "val_exists",         new[] { "当前目录已存在同名文件或文件夹", "目前目錄已存在同名檔案或資料夾", "An item with this name already exists", "同じ名前のファイルまたはフォルダが存在します", "같은 이름의 항목이 이미 존재합니다", "Ya existe un elemento con ese nombre", "Un élément porte déjà ce nom", "Ein Element mit diesem Namen existiert bereits", "Файл или папка с таким именем уже существует", "Já existe um item com esse nome" } },
            { "val_rename_fail",    new[] { "重命名失败：{0}", "重新命名失敗：{0}", "Rename failed: {0}", "名前変更に失敗: {0}", "이름 바꾸기 실패: {0}", "Error al renombrar: {0}", "Échec du renommage : {0}", "Umbenennen fehlgeschlagen: {0}", "Ошибка переименования: {0}", "Falha ao renomear: {0}" } },
            { "dlg_def_folder",     new[] { "新建文件夹", "新增資料夾", "New Folder", "新しいフォルダ", "새 폴더", "Nueva carpeta", "Nouveau dossier", "Neuer Ordner", "Новая папка", "Nova pasta" } },
            { "dlg_def_note",       new[] { "新建笔记.txt", "新增筆記.txt", "New Note.txt", "新規メモ.txt", "새 메모.txt", "Nueva nota.txt", "Nouvelle note.txt", "Neue Notiz.txt", "Новая заметка.txt", "Nova nota.txt" } },
            { "ql_text_trunc",      new[] { "\r\n\r\n……（仅预览前 128 KB，按 Enter 或点击右上角「打开」查看完整内容）", "\r\n\r\n……（僅預覽前 128 KB，按 Enter 或點擊右上角「開啟」檢視完整內容）", "\r\n\r\n... (Showing first 128 KB — press Enter or click Open for full file)", "\r\n\r\n…（先頭 128 KB のみ表示・Enter または「開く」で全文を表示）", "\r\n\r\n… (처음 128 KB만 미리보기 · Enter 또는 열기로 전체 보기)", "\r\n\r\n… (Vista previa de 128 KB · Pulsa Enter o Abrir para ver completo)", "\r\n\r\n… (Aperçu 128 Ko · Entrée ou Ouvrir pour le fichier complet)", "\r\n\r\n… (Vorschau 128 KB · Enter oder Öffnen für vollständige Datei)", "\r\n\r\n… (Показаны первые 128 КБ · Enter или Открыть для всего файла)", "\r\n\r\n… (Prévia de 128 KB · Enter ou Abrir para ver completo)" } },
            { "ql_text_err",        new[] { "无法读取文件内容。", "無法讀取檔案內容。", "Unable to read file.", "ファイルを読み込めません。", "파일을 읽을 수 없습니다.", "No se puede leer el archivo.", "Impossible de lire le fichier.", "Datei kann nicht gelesen werden.", "Не удалось прочитать файл.", "Não foi possível ler o arquivo." } },
            { "ql_folder_err",      new[] { "无法读取文件夹内容", "無法讀取資料夾內容", "Unable to read folder", "フォルダを読み込めません", "폴더를 읽을 수 없습니다", "No se puede leer la carpeta", "Impossible de lire le dossier", "Ordner nicht lesbar", "Не удалось прочитать папку", "Não foi possível ler a pasta" } },
            { "shelf_m_open_dir",   new[] { "在资源管理器中打开此目录", "在檔案總管中開啟此目錄", "Open Folder in Explorer", "エクスプローラーでこの場所を開く", "탐색기에서 이 폴더 열기", "Abrir carpeta en Explorador", "Ouvrir dans l'Explorateur", "Ordner im Explorer öffnen", "Открыть папку в Проводнике", "Abrir pasta no Explorador" } },
            { "shelf_m_new_txt_ext", new[] { "新建文本文档 (.txt)", "新增文字文件 (.txt)", "New Text Document (.txt)", "新しいテキスト (.txt)", "새 텍스트 문서 (.txt)", "Nuevo documento (.txt)", "Nouveau fichier (.txt)", "Neue Textdatei (.txt)", "Новый текстовый (.txt)", "Novo texto (.txt)" } },
            { "m_pwr_lock",         new[] { "🔒  锁定屏幕", "🔒  鎖定螢幕", "🔒  Lock Screen", "🔒  画面をロック", "🔒  화면 잠금", "🔒  Bloquear pantalla", "🔒  Verrouiller l'écran", "🔒  Bildschirm sperren", "🔒  Блокировать экран", "🔒  Bloquear tela" } },
            { "m_pwr_sleep",        new[] { "🌙  进入睡眠", "🌙  進入睡眠", "🌙  Sleep", "🌙  スリープ", "🌙  절전 모드", "🌙  Suspender", "🌙  Mettre en veille", "🌙  Energie sparen", "🌙  Спящий режим", "🌙  Suspender" } },
            { "m_pwr_restart",      new[] { "↻  重启电脑…", "↻  重新啟動電腦…", "↻  Restart PC...", "↻  PC を再起動…", "↻  PC 다시 시작…", "↻  Reiniciar PC…", "↻  Redémarrer le PC…", "↻  PC neu starten…", "↻  Перезагрузить…", "↻  Reiniciar PC…" } },
            { "m_pwr_shutdown",     new[] { "⏻  关闭电脑…", "⏻  關閉電腦…", "⏻  Shut down PC...", "⏻  PC をシャットダウン…", "⏻  PC 종료…", "⏻  Apagar PC…", "⏻  Éteindre le PC…", "⏻  PC herunterfahren…", "⏻  Выключить ПК…", "⏻  Desligar PC…" } },
            { "eng_bing",           new[] { "必应", "Bing", "Bing", "Bing", "Bing", "Bing", "Bing", "Bing", "Bing", "Bing" } },
            { "eng_baidu",          new[] { "百度", "百度", "Baidu", "Baidu", "Baidu", "Baidu", "Baidu", "Baidu", "Baidu", "Baidu" } },
            { "w_cd_default_title", new[] { "新年", "新年", "New Year", "新年", "새해", "Año Nuevo", "Nouvel An", "Neujahr", "Новый год", "Ano Novo" } },
            { "w_copied_toast",     new[] { "✓ 已复制", "✓ 已複製", "✓ Copied", "✓ コピー済", "✓ 복사됨", "✓ Copiado", "✓ Copié", "✓ Kopiert", "✓ Скопировано", "✓ Copiado" } },
            { "ddc_bri",            new[] { "亮度", "亮度", "Brightness", "輝度", "밝기", "Brillo", "Luminosité", "Helligkeit", "Яркость", "Brilho" } },
            { "ddc_vol",            new[] { "显示器音量", "顯示器音量", "Monitor Volume", "モニター音量", "모니터 볼륨", "Volumen monitor", "Volume écran", "Monitor-Lautstärke", "Громкость монитора", "Volume do monitor" } },
            { "ddc_con",            new[] { "对比度", "對比度", "Contrast", "コントラスト", "명암", "Contraste", "Contraste", "Kontrast", "Контраст", "Contraste" } },
            { "sp_cmd_bt",          new[] { "蓝牙和其他设备 (Bluetooth)", "藍牙與其他裝置 (Bluetooth)", "Bluetooth & Devices", "Bluetooth とデバイス (Bluetooth)", "블루투스 및 기기 (Bluetooth)", "Bluetooth y dispositivos", "Bluetooth et appareils", "Bluetooth & Geräte", "Bluetooth и устройства", "Bluetooth e dispositivos" } },
            { "sp_cmd_bt_sub",      new[] { "系统设置 · 蓝牙配对与管理", "系統設定 · 藍牙配對與管理", "Settings · Pair & manage devices", "設定・ペアリングと管理", "설정 · 블루투스 연결 관리", "Ajustes · Vincular dispositivos", "Paramètres · Appairage Bluetooth", "Einstellungen · Geräte koppeln", "Параметры · Подключение устройств", "Configurações · Parear dispositivos" } },
            { "sp_cmd_wifi",        new[] { "网络与 Wi-Fi (Network)", "網路與 Wi-Fi (Network)", "Network & Wi-Fi", "ネットワークと Wi-Fi (Network)", "네트워크 및 Wi-Fi (Network)", "Red y Wi-Fi (Network)", "Réseau et Wi-Fi", "Netzwerk & WLAN (Network)", "Сеть и Wi-Fi (Network)", "Rede e Wi-Fi (Network)" } },
            { "sp_cmd_wifi_sub",    new[] { "系统设置 · WLAN 与代理", "系統設定 · Wi-Fi 與代理", "Settings · WLAN & Proxy", "設定・WLANとプロキシ", "설정 · Wi-Fi 및 프록시", "Ajustes · Wi-Fi y proxy", "Paramètres · Wi-Fi et proxy", "Einstellungen · WLAN & Proxy", "Параметры · Wi-Fi и прокси", "Configurações · Wi-Fi e proxy" } },
            { "sp_cmd_disp",        new[] { "显示与分辨率 (Display)", "顯示與解析度 (Display)", "Display & Resolution", "ディスプレイと解像度 (Display)", "디스플레이 및 해상도 (Display)", "Pantalla y resolución (Display)", "Affichage et résolution (Display)", "Anzeige & Auflösung (Display)", "Дисплей и разрешение (Display)", "Tela e resolução (Display)" } },
            { "sp_cmd_disp_sub",    new[] { "系统设置 · 刷新率与缩放", "系統設定 · 更新率與縮放", "Settings · Refresh rate & scaling", "設定・リフレッシュレート・倍率", "설정 · 주사율 및 배율", "Ajustes · Frecuencia y escala", "Paramètres · Fréquence et échelle", "Einstellungen · Bildrate & Skalierung", "Параметры · Частота и масштаб", "Configurações · Taxa e escala" } },
            { "sp_cmd_snd",         new[] { "声音与音量 (Sound)", "聲音與音量 (Sound)", "Sound & Volume", "サウンドと音量 (Sound)", "소리 및 볼륨 (Sound)", "Sonido y volumen (Sound)", "Son et volume (Sound)", "Sound & Lautstärke (Sound)", "Звук и громкость (Sound)", "Som e volume (Sound)" } },
            { "sp_cmd_snd_sub",     new[] { "系统设置 · 音频输出与输入", "系統設定 · 音訊輸出與輸入", "Settings · Audio output & input", "設定・オーディオ入出力", "설정 · 오디오 출력 및 입력", "Ajustes · Salida y entrada de audio", "Paramètres · Sortie et entrée audio", "Einstellungen · Audioausgabe", "Параметры · Аудиоустройства", "Configurações · Saída e entrada" } },
            { "sp_cmd_night",       new[] { "夜间模式 / 护眼 (Night Light)", "夜間光線 / 護眼 (Night Light)", "Night Light / Eye Care", "夜間モード (Night Light)", "야간 모드 / 눈 보호 (Night Light)", "Luz nocturna (Night Light)", "Éclairage nocturne (Night Light)", "Nachtmodus (Night Light)", "Ночной свет (Night Light)", "Luz noturna (Night Light)" } },
            { "sp_cmd_night_sub",   new[] { "系统设置 · 色温调节", "系統設定 · 色溫調整", "Settings · Color temperature", "設定・色温度の調整", "설정 · 색온도 조절", "Ajustes · Temperatura de color", "Paramètres · Température couleur", "Einstellungen · Farbtemperatur", "Параметры · Цветовая температура", "Configurações · Temperatura de cor" } },
            { "sp_cmd_upd",         new[] { "Windows 更新 (Update)", "Windows 更新 (Update)", "Windows Update", "Windows Update (更新)", "Windows 업데이트 (Update)", "Windows Update", "Windows Update", "Windows Update", "Центр обновления Windows (Update)", "Windows Update" } },
            { "sp_cmd_upd_sub",     new[] { "系统设置 · 检查系统更新", "系統設定 · 檢查系統更新", "Settings · Check for updates", "設定・更新プログラムの確認", "설정 · 시스템 업데이트 확인", "Ajustes · Buscar actualizaciones", "Paramètres · Rechercher mises à jour", "Einstellungen · Nach Updates suchen", "Параметры · Проверка обновлений", "Configurações · Buscar atualizações" } },
            { "sp_cmd_pers",        new[] { "个性化与壁纸 (Personalize)", "個人化與桌布 (Personalize)", "Personalization & Wallpaper", "個人用設定・壁紙 (Personalize)", "개인 설정 및 배경 (Personalize)", "Personalización y fondo", "Personnalisation et fond", "Personalisierung & Hintergrund", "Персонализация и обои", "Personalização e papel de parede" } },
            { "sp_cmd_pers_sub",    new[] { "系统设置 · 主题与颜色", "系統設定 · 主題與色彩", "Settings · Themes & colors", "設定・テーマと色", "설정 · 테마 및 색상", "Ajustes · Temas y colores", "Paramètres · Thèmes et couleurs", "Einstellungen · Designs & Farben", "Параметры · Темы и цвета", "Configurações · Temas e cores" } },
            { "sp_cmd_apps",        new[] { "已安装的应用与卸载 (Apps)", "已安裝的應用與移除 (Apps)", "Installed Apps & Uninstall", "インストール済みアプリ (Apps)", "설치된 앱 및 제거 (Apps)", "Apps instaladas y desinstalar", "Applis installées et désinstaller", "Installierte Apps & Deinstallieren", "Установленные приложения (Apps)", "Apps instalados e desinstalar" } },
            { "sp_cmd_apps_sub",    new[] { "系统设置 · 应用管理", "系統設定 · 應用管理", "Settings · Manage applications", "設定・アプリ管理", "설정 · 앱 관리", "Ajustes · Gestión de apps", "Paramètres · Gérer les applis", "Einstellungen · App-Verwaltung", "Параметры · Управление ПО", "Configurações · Gerenciar apps" } },
            { "sp_cmd_set_sub",     new[] { "Windows 11 设置首页", "Windows 11 設定首頁", "Windows Settings Home", "Windows 設定ホーム", "Windows 설정 홈", "Inicio de Configuración", "Accueil des Paramètres", "Windows-Einstellungen Startseite", "Главная страница параметров", "Início das Configurações" } },
            { "sp_cmd_cp_sub",      new[] { "经典 Windows 控制面板", "傳統 Windows 控制台", "Classic Windows Control Panel", "クラシック コントロールパネル", "클래식 Windows 제어판", "Panel de control clásico", "Panneau de configuration classique", "Klassische Systemsteuerung", "Классическая панель управления", "Painel de Controle clássico" } },
            { "sp_cmd_tm_sub",      new[] { "查看进程与性能占用", "檢視處理程序與效能使用率", "Monitor processes & performance", "プロセスとパフォーマンスを確認", "프로세스 및 성능 모니터링", "Ver procesos y rendimiento", "Processus et performances", "Prozesse & Leistung prüfen", "Процессы и производительность", "Processos e desempenho" } },
            { "sp_cmd_mac_sub",     new[] { "管理常驻应用、外观、语言与小组件", "管理常駐應用、外觀、語言與小工具", "Manage Dock, theme, language & widgets", "Dock・外観・言語・ウィジェット設定", "Dock, 테마, 언어 및 위젯 관리", "Gestionar Dock, tema, idioma y widgets", "Gérer Dock, thème, langue et widgets", "Dock, Design, Sprache & Widgets verwalten", "Настройка Dock, тем, языка и виджетов", "Gerenciar Dock, tema, idioma e widgets" } },
            { "sp_cmd_stash_sub",   new[] { "打开桌面或收纳文件夹", "開啟桌面或收納資料夾", "Open Desktop or Stash folder", "デスクトップ・整理フォルダを開く", "바탕화면 또는 정리 폴더 열기", "Abrir carpeta de Escritorio", "Ouvrir le dossier du Bureau", "Desktop- oder Ablageordner öffnen", "Открыть папку Рабочего стола", "Abrir pasta da Área de Trabalho" } },
            { "sp_cmd_snip",        new[] { "截图工具 (Snip / Screenshot)", "螢幕擷取工具 (Screenshot)", "Snipping Tool / Screenshot", "スクリーンショット (Snip)", "스크린샷 캡처 (Snip)", "Recorte de pantalla (Snip)", "Capture d'écran (Snip)", "Screenshot / Ausschneiden (Snip)", "Снимок экрана (Screenshot)", "Captura de tela (Snip)" } },
            { "sp_cmd_snip_sub",    new[] { "区域截图 Win+Shift+S", "區域擷取 Win+Shift+S", "Region capture Win+Shift+S", "領域キャプチャ Win+Shift+S", "영역 캡처 Win+Shift+S", "Captura de región Win+Shift+S", "Capture de zone Win+Shift+S", "Bereich aufnehmen Win+Shift+S", "Снимок области Win+Shift+S", "Captura de área Win+Shift+S" } },
            { "sp_cmd_lock_sub",    new[] { "立即锁屏", "立即鎖定螢幕", "Lock PC immediately", "今すぐ画面をロック", "즉시 화면 잠금", "Bloquear equipo ahora", "Verrouiller immédiatement", "PC sofort sperren", "Мгновенная блокировка", "Bloquear PC agora" } },
            { "sp_cmd_pwr",         new[] { "睡眠 / 关机 / 重启 (Power / Shutdown)", "睡眠 / 關機 / 重新啟動 (Power)", "Sleep / Shut down / Restart (Power)", "スリープ・終了・再起動 (Power)", "절전 / 종료 / 다시 시작 (Power)", "Suspender / Apagar / Reiniciar (Power)", "Veille / Arrêter / Redémarrer (Power)", "Energie / Herunterfahren / Neustart (Power)", "Сон / Выключение / Перезагрузка (Power)", "Suspender / Desligar / Reiniciar (Power)" } },
            { "sp_cmd_pwr_sub",     new[] { "打开电源控制面板", "開啟電源控制面板", "Open Power Control Overlay", "電源コントロールを開く", "전원 제어 패널 열기", "Abrir panel de energía", "Ouvrir le panneau d'alimentation", "Energie-Steuerung öffnen", "Открыть панель питания", "Abrir painel de energia" } },
            { "dlg_add_app_title",  new[] { "选择要添加到应用栏的程序或快捷方式", "選擇要新增至應用列的程式或捷徑", "Select an app or shortcut to pin to Dock", "Dock に追加するアプリやショートカットを選択", "Dock에 추가할 프로그램 또는 바로 가기 선택", "Seleccionar app o acceso directo para el Dock", "Choisir une appli ou un raccourci pour le Dock", "App oder Verknüpfung für das Dock wählen", "Выберите программу или ярлык для Dock", "Selecionar app ou atalho para o Dock" } },
            { "dlg_add_app_filter", new[] { "应用与快捷方式 (*.lnk;*.exe)|*.lnk;*.exe|所有文件 (*.*)|*.*", "應用與捷徑 (*.lnk;*.exe)|*.lnk;*.exe|所有檔案 (*.*)|*.*", "Apps & Shortcuts (*.lnk;*.exe)|*.lnk;*.exe|All Files (*.*)|*.*", "アプリとショートカット (*.lnk;*.exe)|*.lnk;*.exe|すべてのファイル (*.*)|*.*", "앱 및 바로 가기 (*.lnk;*.exe)|*.lnk;*.exe|모든 파일 (*.*)|*.*", "Apps y accesos (*.lnk;*.exe)|*.lnk;*.exe|Todos (*.*)|*.*", "Applis et raccourcis (*.lnk;*.exe)|*.lnk;*.exe|Tous (*.*)|*.*", "Apps & Verknüpfungen (*.lnk;*.exe)|*.lnk;*.exe|Alle (*.*)|*.*", "Программы и ярлыки (*.lnk;*.exe)|*.lnk;*.exe|Все файлы (*.*)|*.*", "Apps e atalhos (*.lnk;*.exe)|*.lnk;*.exe|Todos (*.*)|*.*" } },
            { "dlg_pick_icon_title", new[] { "为「{0}」选择新图标（支持图片、ICO 或程序 EXE）", "為「{0}」選擇新圖示（支援圖片、ICO 或程式 EXE）", "Choose a new icon for \"{0}\" (PNG, ICO, EXE)", "「{0}」の新しいアイコンを選択 (PNG / ICO / EXE)", "'{0}'의 새 아이콘 선택 (PNG / ICO / EXE)", "Elegir icono para «{0}» (PNG, ICO, EXE)", "Choisir une icône pour « {0} » (PNG, ICO, EXE)", "Neues Symbol für „{0}“ wählen (PNG, ICO, EXE)", "Выберите значок для «{0}» (PNG, ICO, EXE)", "Escolher ícone para \"{0}\" (PNG, ICO, EXE)" } },
            { "dlg_pick_icon_filter", new[] { "图标与图片 (*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe|所有文件 (*.*)|*.*", "圖示與圖片 (*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe|所有檔案 (*.*)|*.*", "Icons & Images (*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe|All Files (*.*)|*.*", "アイコン・画像 (*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe|すべて (*.*)|*.*", "아이콘 및 이미지 (*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe|모든 파일 (*.*)|*.*", "Iconos e imágenes (*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe|Todos (*.*)|*.*", "Icônes et images (*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe|Tous (*.*)|*.*", "Symbole & Bilder (*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe|Alle (*.*)|*.*", "Значки и картинки (*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe|Все (*.*)|*.*", "Ícones e imagens (*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe|Todos (*.*)|*.*" } },
            { "dlg_repair_done",    new[] { "图标修复完成：{0} 个图标已重建，{1} 条路径已自动校正。", "圖示修復完成：{0} 個圖示已重建，{1} 條路徑已自動校正。", "Icon repair complete: {0} icons rebuilt, {1} paths remapped.", "アイコン修復完了：{0} 個のアイコンを再構築、{1} 件のパスを修正しました。", "아이콘 복구 완료: 아이콘 {0}개 재생성, 경로 {1}개 자동 수정.", "Reparación completa: {0} iconos reconstruidos, {1} rutas corregidas.", "Réparation terminée : {0} icônes reconstruites, {1} chemins corrigés.", "Reparatur abgeschlossen: {0} Symbole erneuert, {1} Pfade korrigiert.", "Готово: восстановлено значков — {0}, исправлено путей — {1}.", "Reparo concluído: {0} ícones recriados, {1} caminhos corrigidos." } },
            { "err_no_apps",        new[] { "找不到 apps.json 配置文件。", "找不到 apps.json 設定檔。", "Configuration file apps.json was not found.", "設定ファイル apps.json が見つかりません。", "apps.json 설정 파일을 찾을 수 없습니다.", "No se encontró el archivo apps.json.", "Fichier apps.json introuvable.", "Konfigurationsdatei apps.json nicht gefunden.", "Файл конфигурации apps.json не найден.", "Arquivo de configuração apps.json não encontrado." } },
            { "shelf_shot_prefix",  new[] { "截图", "截圖", "Screenshot", "スクショ", "스크린샷", "Captura", "Capture", "Screenshot", "Скриншот", "Captura" } },
            { "shelf_note_prefix",  new[] { "便签", "便條", "Note", "メモ", "메모", "Nota", "Note", "Notiz", "Заметка", "Nota" } },
            { "ime_kb_layout",      new[] { "键盘布局", "鍵盤配置", "Keyboard Layout", "キーボード配列", "키보드 레이아웃", "Teclado", "Clavier", "Tastaturlayout", "Раскладка", "Teclado" } },
            { "w_media_player",     new[] { "媒体播放器", "媒體播放器", "Media Player", "メディアプレーヤー", "미디어 플레이어", "Reproductor", "Lecteur média", "Medienplayer", "Медиаплеер", "Reprodutor" } },
            { "tip_win_quick",      new[] { "原生快速设置 (Win+A)", "原生快速設定 (Win+A)", "Windows Quick Settings (Win+A)", "Windows クイック設定 (Win+A)", "Windows 빠른 설정 (Win+A)", "Ajustes rápidos de Windows (Win+A)", "Paramètres rapides Windows (Win+A)", "Windows-Schnelleinstellungen (Win+A)", "Быстрые параметры Windows (Win+A)", "Configurações rápidas do Windows (Win+A)" } },
            { "tip_open_customizer", new[] { "打开自定义中心", "開啟自訂中心", "Open Customize Center", "カスタマイズを開く", "사용자 지정 센터 열기", "Abrir centro de personalización", "Ouvrir la personnalisation", "Anpassungszentrum öffnen", "Открыть центр настройки", "Abrir central de personalização" } },
            { "tip_power_opts",     new[] { "电源选项", "電源選項", "Power Options", "電源オプション", "전원 옵션", "Opciones de energía", "Options d'alimentation", "Energieoptionen", "Параметры питания", "Opções de energia" } },
            { "tip_turn_off_disp",  new[] { "关闭显示器", "關閉顯示器", "Turn Off Display", "ディスプレイの電源を切る", "모니터 끄기", "Apagar pantalla", "Éteindre l'écran", "Bildschirm ausschalten", "Выключить дисплей", "Desligar tela" } },
            { "tip_disp_settings",  new[] { "显示器设置", "顯示器設定", "Display Settings", "ディスプレイ設定", "디스플레이 설정", "Configuración de pantalla", "Paramètres d'affichage", "Anzeigeeinstellungen", "Параметры дисплея", "Configurações de tela" } },
            { "tip_close_ql",       new[] { "关闭 (Esc / Space)", "關閉 (Esc / Space)", "Close (Esc / Space)", "閉じる (Esc / Space)", "닫기 (Esc / Space)", "Cerrar (Esc / Espacio)", "Fermer (Échap / Espace)", "Schließen (Esc / Leertaste)", "Закрыть (Esc / Пробел)", "Fechar (Esc / Espaço)" } },
            { "tip_shelf_filter",   new[] { "筛选文件", "篩選檔案", "Filter Files", "ファイルを絞り込む", "파일 필터", "Filtrar archivos", "Filtrer les fichiers", "Dateien filtern", "Фильтр файлов", "Filtrar arquivos" } },
            { "tip_shelf_sort_fmt", new[] { "排序方式：{0}", "排序方式：{0}", "Sort by: {0}", "並び替え：{0}", "정렬 기준: {0}", "Ordenar por: {0}", "Trier par : {0}", "Sortieren nach: {0}", "Сортировка: {0}", "Ordenar por: {0}" } },
            { "tip_shelf_add",      new[] { "新建或粘贴（支持剪贴板图片直存桌面）", "新增或貼上（支援剪貼簿圖片直存桌面）", "New or Paste (save clipboard image directly)", "新規作成・貼り付け（クリップボード画像を直接保存）", "새로 만들기 또는 붙여넣기 (클립보드 이미지 바로 저장)", "Nuevo o Pegar (guardar imagen del portapapeles)", "Nouveau ou Coller (enregistrer l'image du presse-papiers)", "Neu oder Einfügen (Zwischenablagebild direkt speichern)", "Создать или Вставить (сохранить картинку из буфера)", "Novo ou Colar (salvar imagem da área de transferência)" } },
            { "tip_shelf_collapse", new[] { "折叠为胶囊", "摺疊為膠囊", "Collapse to Capsule", "カプセルに折りたたむ", "캡슐로 접기", "Contraer en cápsula", "Réduire en capsule", "Als Kapsel einklappen", "Свернуть в капсулу", "Recolher em cápsula" } },
            { "tip_shelf_settings", new[] { "桌面文件专区设置", "桌面檔案專區設定", "Desktop File Zone Settings", "デスクトップファイルゾーン設定", "바탕화면 파일 구역 설정", "Ajustes de zona de archivos", "Paramètres de la zone de fichiers", "Dateizonen-Einstellungen", "Настройки файловой зоны", "Configurações da zona de arquivos" } },
            { "sp_eng_google",      new[] { "Google 搜索", "Google 搜尋", "Google Search", "Google 検索", "Google 검색", "Búsqueda en Google", "Recherche Google", "Google-Suche", "Поиск Google", "Pesquisa Google" } },
            { "sp_eng_bing",        new[] { "必应搜索", "Bing 搜尋", "Bing Search", "Bing 検索", "Bing 검색", "Búsqueda en Bing", "Recherche Bing", "Bing-Suche", "Поиск Bing", "Pesquisa Bing" } },
            { "sp_eng_baidu",       new[] { "百度搜索", "百度搜尋", "Baidu Search", "Baidu 検索", "Baidu 검색", "Búsqueda en Baidu", "Recherche Baidu", "Baidu-Suche", "Поиск Baidu", "Pesquisa Baidu" } },
            { "tray_phonelink",     new[] { "手机连接", "手機連結", "Phone Link", "スマートフォン連携", "휴대폰과 연결", "Enlace Móvil", "Mobile connecté", "Smartphone-Link", "Связь с телефоном", "Vincular ao Celular" } },
            { "tray_eject",         new[] { "弹出设备", "退出裝置", "Safely Remove", "ハードウェアの安全な取り外し", "하드웨어 안전하게 제거", "Quitar hardware", "Retirer le périphérique", "Hardware sicher entfernen", "Безопасное извлечение", "Remover dispositivo" } },
            { "tray_security",      new[] { "安全中心", "Windows 安全性", "Windows Security", "Windows セキュリティ", "Windows 보안", "Seguridad de Windows", "Sécurité Windows", "Windows-Sicherheit", "Безопасность Windows", "Segurança do Windows" } },
            { "tray_intel",         new[] { "Intel 助手", "Intel 助理", "Intel Assistant", "Intel アシスタント", "Intel 도우미", "Asistente Intel", "Assistant Intel", "Intel-Assistent", "Помощник Intel", "Assistente Intel" } },
            { "lrc_src_local",      new[] { "本地歌词", "本機歌詞", "Local Lyrics", "ローカル歌詞", "로컬 가사", "Letra local", "Paroles locales", "Lokaler Liedtext", "Локальный текст", "Letra local" } },
            { "lrc_src_embed",      new[] { "内嵌歌词", "內嵌歌詞", "Embedded Lyrics", "埋め込み歌詞", "내장 가사", "Letra incrustada", "Paroles intégrées", "Eingebetteter Text", "Встроенный текст", "Letra embutida" } },
            { "lrc_src_qq",         new[] { "QQ音乐", "QQ音樂", "QQ Music", "QQ Music", "QQ 뮤직", "QQ Music", "QQ Music", "QQ Music", "QQ Music", "QQ Music" } },
            { "lrc_src_ncm",        new[] { "网易云歌词库", "網易雲歌詞庫", "NetEase Lyrics", "NetEase 歌詞", "NetEase 가사", "Letras NetEase", "Paroles NetEase", "NetEase-Texte", "Текст NetEase", "Letras NetEase" } },
            { "lp_open_app",        new[] { "打开", "開啟", "Open", "開く", "열기", "Abrir", "Ouvrir", "Öffnen", "Открыть", "Abrir" } },
            { "lp_manage_btn",      new[] { "管理隐藏", "管理隱藏", "Manage", "非表示管理", "숨김 관리", "Gestionar", "Gérer", "Verwalten", "Скрытые", "Gerenciar" } },
            { "lp_manage_btn_n",    new[] { "管理隐藏 ({0})", "管理隱藏 ({0})", "Manage ({0})", "非表示管理 ({0})", "숨김 관리 ({0})", "Gestionar ({0})", "Gérer ({0})", "Verwalten ({0})", "Скрытые ({0})", "Gerenciar ({0})" } },
            { "lp_manage_done",     new[] { "完成", "完成", "Done", "完了", "완료", "Listo", "Terminé", "Fertig", "Готово", "Concluir" } },
            { "lp_hide_app",        new[] { "不在全部应用中显示", "不在全部應用中顯示", "Hide from All Apps", "すべてのアプリから非表示", "모든 앱에서 숨기기", "Ocultar de Todas las apps", "Masquer de Toutes les applis", "Aus „Alle Apps“ ausblenden", "Скрыть из «Всех приложений»", "Ocultar de Todos os apps" } },
            { "lp_unhide_app",      new[] { "恢复显示此应用", "恢復顯示此應用", "Restore to All Apps", "表示を復元", "표시 복원", "Restaurar app", "Afficher à nouveau", "Wieder einblenden", "Показать снова", "Restaurar app" } },
            { "lp_restore_all",     new[] { "全部恢复显示", "全部恢復顯示", "Restore All", "すべて復元", "모두 복원", "Restaurar todo", "Tout restaurer", "Alle wiederherstellen", "Показать все", "Restaurar tudo" } },
            { "lp_manage_hint",     new[] { "点击任意图标即可切换隐藏 / 显示（当前已隐藏 {0} 项）", "點擊任意圖示即可切換隱藏 / 顯示（目前已隱藏 {0} 項）", "Click any icon to hide or restore ({0} hidden)", "アイコンをクリックして非表示／表示を切替（現在 {0} 件非表示）", "아이콘을 클릭하여 숨김/표시 전환 (현재 {0}개 숨김)", "Haz clic en cualquier icono para ocultar o mostrar ({0} ocultas)", "Cliquez sur une icône pour masquer ou afficher ({0} masquées)", "Symbol anklicken zum Aus-/Einblenden ({0} ausgeblendet)", "Нажмите на значок, чтобы скрыть или показать (скрыто: {0})", "Clique em qualquer ícone para ocultar ou restaurar ({0} ocultos)" } },
            { "m_exp_home",         new[] { "快速访问 / 主页", "快速存取 / 首頁", "Quick Access / Home", "ホーム / クイックアクセス", "홈 / 빠른 실행", "Inicio / Acceso rápido", "Accueil / Accès rapide", "Start / Schnellzugriff", "Главная / Быстрый доступ", "Início / Acesso rápido" } },
            { "m_exp_downloads",    new[] { "下载", "下載", "Downloads", "ダウンロード", "다운로드", "Descargas", "Téléchargements", "Downloads", "Загрузки", "Downloads" } },
            { "m_exp_desktop",      new[] { "桌面", "桌面", "Desktop", "デスクトップ", "바탕 화면", "Escritorio", "Bureau", "Desktop", "Рабочий стол", "Área de Trabalho" } },
            { "m_exp_docs",         new[] { "文档", "文件", "Documents", "ドキュメント", "문서", "Documentos", "Documents", "Dokumente", "Документы", "Documentos" } },
            { "t4_patch_hdr",       new[] { "版本与无损补丁更新", "版本與無損修補程式更新", "Version & Lossless Patch Update", "バージョンと無損失パッチ更新", "버전 및 무손실 패치 업데이트", "Versión y actualización por parche", "Version et mise à jour par correctif", "Version & verlustfreies Patch-Update", "Версия и обновление патчами", "Versão e atualização por patch" } },
            { "t4_patch_title",     new[] { "在线补丁 / 增量热更新", "增量修補程式熱更新", "Incremental Patch Hot-Update", "差分パッチ即時アップデート", "증분 패치 핫 업데이트", "Actualización incremental por parche", "Mise à jour incrémentielle par patch", "Inkrementelles Patch-Update", "Обновление патчем без переустановки", "Atualização incremental via patch" } },
            { "t4_patch_sub",       new[] { "导入 .zip 补丁包或新版整合包，自动热替换程序并 100% 保留你的应用栏、偏好设置与自定义图标，失败自动回滚。", "匯入 .zip 修補套件或新版整合包，自動熱替換程式並 100% 保留你的應用列、偏好設定與自訂圖示，失敗自動回滾。", "Import a .zip patch or release package to hot-update while preserving 100% of your Dock apps, preferences & custom icons (auto-rollback on error).", ".zip パッチまたは新版を読み込み、Dock・設定・カスタムアイコンを100%保持したまま自動更新（失敗時は自動ロールバック）。", ".zip 패치 또는 새 버전을 가져와 Dock·설정·커스텀 아이콘을 100% 유지한 채 자동 업데이트(실패 시 자동 복구).", "Importa un parche .zip para actualizar sin perder apps, ajustes ni iconos personalizados (con reversión automática).", "Importez un correctif .zip pour mettre à jour tout en conservant 100 % de vos applis, réglages et icônes (retour auto en cas d'erreur).", "Importiere eine .zip-Patchdatei für Updates bei 100 % Erhalt deiner Apps, Einstellungen & Symbole (mit Auto-Rollback).", "Импортируйте .zip патч для обновления с полным сохранением настроек, Dock и значков (автооткат при сбое).", "Importe um patch .zip para atualizar preservando 100% dos apps, ajustes e ícones (com reversão automática)." } },
            { "t4_btn_patch",       new[] { "导入补丁更新 (.zip)", "匯入修補更新 (.zip)", "Import Patch (.zip)", "パッチを適用 (.zip)", "패치 적용 (.zip)", "Importar parche (.zip)", "Importer patch (.zip)", "Patch anwenden (.zip)", "Установить патч (.zip)", "Importar patch (.zip)" } },
            { "dlg_patch_title",    new[] { "选择 LucDock 补丁包或新版整合包 (.zip)", "選擇 LucDock 修補套件或新版整合包 (.zip)", "Select LucDock Patch or Release Package (.zip)", "LucDock パッチまたは新版 (.zip) を選択", "LucDock 패치 또는 새 버전 (.zip) 선택", "Seleccionar paquete de parche LucDock (.zip)", "Choisir le correctif LucDock (.zip)", "LucDock-Patchdatei (.zip) auswählen", "Выберите патч LucDock (.zip)", "Selecionar patch LucDock (.zip)" } },
            { "dlg_patch_filter",   new[] { "补丁与整合压缩包 (*.zip)|*.zip", "修補與整合壓縮包 (*.zip)|*.zip", "Patch & Release Packages (*.zip)|*.zip", "パッチ・配布パッケージ (*.zip)|*.zip", "패치 및 패키지 (*.zip)|*.zip", "Paquetes ZIP (*.zip)|*.zip", "Archives ZIP (*.zip)|*.zip", "ZIP-Pakete (*.zip)|*.zip", "Архивы патчей (*.zip)|*.zip", "Pacotes ZIP (*.zip)|*.zip" } },
            { "dlg_patch_missing",  new[] { "当前目录缺少 ApplyPatch.ps1，请使用最新完整包或补丁脚本。", "目前目錄缺少 ApplyPatch.ps1，請使用最新完整包或修補腳本。", "ApplyPatch.ps1 was not found in the app directory.", "アプリフォルダ内に ApplyPatch.ps1 が見つかりません。", "현재 폴더에 ApplyPatch.ps1 파일이 없습니다.", "No se encontró ApplyPatch.ps1 en la carpeta.", "ApplyPatch.ps1 est introuvable dans le dossier.", "ApplyPatch.ps1 wurde im Programmordner nicht gefunden.", "Файл ApplyPatch.ps1 не найден в папке программы.", "ApplyPatch.ps1 não foi encontrado na pasta." } },
            { "t2_mod_hdr",         new[] { "小组件自由拆分 · 磁吸融合与独立大小", "小工具自由拆分 · 磁吸融合與獨立大小", "Modular Widgets · Detach, Magnetic Fuse & Size", "ウィジェット分割・マグネット結合・個別サイズ", "위젯 개별 분리 · 자석 병합 및 크기 설정", "Widgets modulares · Separar, fusionar y tamaño", "Widgets modulaires · Détacher, fusionner et taille", "Modulare Widgets · Trennen, Magnet-Fusion & Größe", "Модульные виджеты · Разделение, слияние и размер", "Widgets modulares · Separar, fundir e tamanho" } },
            { "t2_mod_split_all",   new[] { "全部拆分为独立组件", "全部拆分為獨立小工具", "Detach All Widgets", "すべて個別に分割", "모든 위젯 개별 분리", "Separar todos los widgets", "Tout détacher", "Alle Widgets trennen", "Разделить все виджеты", "Separar todos os widgets" } },
            { "t2_mod_merge_all",   new[] { "全部融合为一体", "全部融合為一體", "Fuse All Together", "すべて結合する", "모두 하나로 병합", "Fusionar todos", "Tout fusionner", "Alle zusammenführen", "Объединить все", "Fundir todos" } },
            { "t2_mod_tip",         new[] { "操作提示：普通状态下悬停不打扰，双击任意小组件即可弹出「大小 (S/M/L) · 拆分/融合」悬浮条；拖动独立小组件靠近另一小组件，出现光晕松开即可磁吸融合！", "操作提示：平時懸停不打擾，雙擊任意小工具即可彈出「大小 (S/M/L) · 拆分/融合」操作條；拖動獨立小工具靠近另一小工具，出現光暈放開即可磁吸融合！", "Tip: Hover stays distraction-free. Double-click any widget to reveal size (S/M/L) & detach controls. Drag any detached widget onto another until it glows, then release to fuse!", "ヒント：通常ホバーでは邪魔せず、ウィジェットをダブルクリックでサイズ(S/M/L)や分割バーを表示。ドラッグで重ねて光ったら離すと磁力結合します！", "팁: 일반 호버 시 방해하지 않으며, 위젯을 더블클릭하면 크기(S/M/L)·분리 바가 열립니다. 다른 위젯 위로 드래그해 빛날 때 놓으면 자석처럼 병합됩니다!", "Consejo: al pasar el ratón no molesta; haz doble clic en un widget para mostrar tamaño (S/M/L) y separar. Arrastra sobre otro hasta que brille y suelta para fusionar.", "Astuce : le survol reste épuré. Double-cliquez sur un widget pour afficher taille (S/M/L) et détachement. Glissez sur un autre jusqu'au halo pour fusionner !", "Tipp: Schlichtes Hovern ohne Ablenkung. Doppelklick auf ein Widget zeigt Größe (S/M/L) & Trennen. Auf ein anderes ziehen bis zum Leuchten zum Verbinden!", "Совет: наведение не мешает; двойной клик по виджету открывает размер (S/M/L) и отделение. Перетащите на другой виджет до свечения для слияния!", "Dica: passar o mouse não atrapalha; dê clique duplo em um widget para ver tamanho (S/M/L) e separar. Arraste sobre outro até brilhar e solte para fundir!" } },
            { "t2_mod_detach",      new[] { "拆分独立", "拆分獨立", "Detach", "分割", "분리", "Separar", "Détacher", "Trennen", "Отделить", "Separar" } },
            { "t2_mod_merge",       new[] { "融合回主栈", "融合回主棧", "Fuse Back", "結合", "병합", "Fusionar", "Fusionner", "Verbinden", "Объединить", "Fundir" } },
            { "t2_mod_state_grp",   new[] { "融合组", "融合組", "Fused", "結合中", "병합됨", "Fusionado", "Fusionné", "Verbunden", "В группе", "Fundido" } },
            { "t2_mod_state_solo",  new[] { "独立自由", "獨立自由", "Independent", "独立", "독립", "Independiente", "Indépendant", "Einzeln", "Отдельный", "Independente" } },
            { "w_fuse_hint",        new[] { "✦ 松开融合为一体", "✦ 放開融合為一體", "✦ Release to Fuse", "✦ 離して結合", "✦ 놓아서 병합", "✦ Suelta para fusionar", "✦ Relâcher pour fusionner", "✦ Loslassen zum Verbinden", "✦ Отпустите для слияния", "✦ Solte para fundir" } },
            { "w_menu_detach",      new[] { "拆分为独立小组件", "拆分為獨立小工具", "Detach as Independent Widget", "独立ウィジェットに分割", "독립 위젯으로 분리", "Separar como widget independiente", "Détacher en widget indépendant", "Als eigenes Widget trennen", "Отделить как отдельный виджет", "Separar como widget independente" } },
            { "w_menu_fuse_main",   new[] { "融合回主小组件栈", "融合回主小工具棧", "Fuse Back into Main Stack", "メインスタックに結合", "메인 스택으로 병합", "Fusionar al grupo principal", "Fusionner dans la pile principale", "Mit Hauptstapel verbinden", "Объединить с основной группой", "Fundir à pilha principal" } },
            { "w_menu_size_s",      new[] { "大小：小 (S · 0.84×)", "大小：小 (S · 0.84×)", "Size: Small (S · 0.84×)", "サイズ：小 (S · 0.84×)", "크기: 작게 (S · 0.84×)", "Tamaño: Pequeño (S · 0.84×)", "Taille : Petit (S · 0.84×)", "Größe: Klein (S · 0.84×)", "Размер: Малый (S · 0.84×)", "Tamanho: Pequeno (S · 0.84×)" } },
            { "w_menu_size_m",      new[] { "大小：中 (M · 1.00×)", "大小：中 (M · 1.00×)", "Size: Medium (M · 1.00×)", "サイズ：中 (M · 1.00×)", "크기: 보통 (M · 1.00×)", "Tamaño: Mediano (M · 1.00×)", "Taille : Moyen (M · 1.00×)", "Größe: Mittel (M · 1.00×)", "Размер: Средний (M · 1.00×)", "Tamanho: Médio (M · 1.00×)" } },
            { "w_menu_size_l",      new[] { "大小：大 (L · 1.22×)", "大小：大 (L · 1.22×)", "Size: Large (L · 1.22×)", "サイズ：大 (L · 1.22×)", "크기: 크게 (L · 1.22×)", "Tamaño: Grande (L · 1.22×)", "Taille : Grand (L · 1.22×)", "Größe: Groß (L · 1.22×)", "Размер: Большой (L · 1.22×)", "Tamanho: Grande (L · 1.22×)" } },
            { "w_gpu",              new[] { "GPU", "GPU", "GPU", "GPU", "GPU", "GPU", "GPU", "GPU", "GPU", "GPU" } },
            { "t2_m_weather",       new[] { "实时天气卡片", "即時天氣卡片", "Live Weather", "リアルタイム天気", "실시간 날씨", "Clima en vivo", "Météo en direct", "Live-Wetter", "Погода", "Clima ao vivo" } },
            { "w_weather",          new[] { "实时天气", "即時天氣", "Weather", "天気", "날씨", "Clima", "Météo", "Wetter", "Погода", "Clima" } },
            { "w_weather_loading",  new[] { "正在获取天气…", "正在取得天氣…", "Loading weather…", "天気を取得中…", "날씨 불러오는 중…", "Cargando clima…", "Chargement météo…", "Wetter wird geladen…", "Загрузка погоды…", "Carregando clima…" } },
            { "w_weather_err",      new[] { "点击重试获取天气", "點擊重試取得天氣", "Click to retry weather", "クリックして再取得", "클릭하여 다시 시도", "Clic para reintentar", "Cliquer pour réessayer", "Klicken zum Neuversuch", "Нажмите для повтора", "Clique para tentar novamente" } },
            { "w_weather_feels",    new[] { "体感", "體感", "Feels", "体感", "체감", "Sens.", "Ress.", "Gef.", "Ощущ.", "Sens." } },
            { "w_weather_hum",      new[] { "湿度", "濕度", "Hum", "湿度", "습도", "Hum", "Hum", "Feuch.", "Влажн.", "Umid." } },
            { "w_weather_wind",     new[] { "风速", "風速", "Wind", "風速", "바람", "Viento", "Vent", "Wind", "Ветер", "Vento" } },
            { "t2_weather_hdr",     new[] { "天气小组件地区设置", "天氣小工具地區設定", "Weather Widget Location", "天気ウィジェット地域設定", "날씨 위젯 지역 설정", "Ubicación del clima", "Lieu du widget météo", "Wetter-Standort", "Локация погоды", "Local do clima" } },
            { "t2_weather_auto",    new[] { "自动定位当前城市", "自動定位目前城市", "Auto-detect current city", "現在地を自動検出", "현재 도시 자동 감지", "Detectar ciudad automáticamente", "Détecter la ville auto", "Stadt automatisch erkennen", "Автоопределение города", "Detectar cidade auto" } },
            { "t2_weather_city",    new[] { "手动城市（如：北京 / 上海 / Tokyo）", "手動城市（如：台北 / 香港 / Tokyo）", "Manual City (e.g. Tokyo, London, Beijing)", "手動都市名（例：Tokyo / 大阪）", "수동 도시 (예: Seoul / 서울 / Tokyo)", "Ciudad manual (ej. Madrid, Tokyo)", "Ville manuelle (ex. Paris, Tokyo)", "Manuelle Stadt (z.B. Berlin, Tokyo)", "Город вручную (напр. Москва, Tokyo)", "Cidade manual (ex. São Paulo, Tokyo)" } },
            { "t2_tg_prog_note",    new[] { "提示：播放进度条已默认开启；QQ音乐客户端的 Windows 媒体接口暂不支持外部拖动进度条，PotPlayer / Edge / Chrome / Spotify 等均支持直接拖动。", "提示：播放進度條已預設開啟；QQ音樂的 Windows 媒體介面暫不支援外部拖動進度，PotPlayer / Edge / Chrome / Spotify 等均支援直接拖動。", "Note: Progress bar is on by default. QQ Music's Windows SMTC does not support external seeking; PotPlayer, Edge, Chrome & Spotify support direct scrubbing.", "注：再生バーは既定でオンです。QQ Music は外部シーク非対応ですが、PotPlayer / Edge / Chrome / Spotify 等はシーク可能です。", "참고: 재생 바는 기본 활성화됩니다. QQ Music은 외부 탐색을 지원하지 않으며 PotPlayer / Edge / Chrome / Spotify 등은 직접 탐색이 가능합니다.", "Nota: la barra está activa por defecto. QQ Music no admite búsqueda externa; PotPlayer, Edge, Chrome y Spotify sí.", "Info : barre activée par défaut. QQ Music ne gère pas le déplacement externe ; PotPlayer, Edge, Chrome et Spotify oui.", "Hinweis: Standardmäßig aktiv. QQ Music unterstützt kein externes Spulen; PotPlayer, Edge, Chrome & Spotify schon.", "Примечание: шкала включена по умолчанию. QQ Music не поддерживает перемотку; PotPlayer, Edge, Chrome и Spotify поддерживают.", "Nota: barra ativa por padrão. QQ Music não suporta busca externa; PotPlayer, Edge, Chrome e Spotify suportam." } },
            { "start_fridge",       new[] { "磁吸冰箱贴", "磁吸冰箱貼", "Fridge Magnets", "マグネットメモ", "자석 메모판", "Imanes de notas", "Aimants mémo", "Magnet-Notizen", "Магниты-стикеры", "Ímãs de recados" } },
            { "start_fridge_add",   new[] { "+ 贴一张", "+ 貼一張", "+ Stick", "+ 追加", "+ 붙이기", "+ Pegar", "+ Coller", "+ Anheften", "+ Приклеить", "+ Colar" } },
            { "start_fridge_ph",    new[] { "写一句灵感或提醒，回车吸到面板上…", "寫一句靈感或提醒，Enter 吸到面板上…", "Type a quick note, press Enter to stick…", "メモを入力して Enter で貼り付け…", "짧은 메모를 입력하고 Enter로 붙이기…", "Escribe una nota y pulsa Enter…", "Écrivez une note puis Entrée…", "Notiz tippen und mit Enter anheften…", "Напишите заметку и нажмите Enter…", "Digite um recado e pressione Enter…" } },
            { "start_fridge_def1",  new[] { "✨ 记得多喝水，保持好心情", "✨ 記得多喝水，保持好心情", "✨ Stay hydrated & keep shining", "✨ 水分補給して今日もいい日に", "✨ 물 자주 마시고 좋은 하루 보내세요", "✨ Hidrátate y disfruta tu día", "✨ Hydratez-vous et gardez le sourire", "✨ Genug trinken & gut drauf bleiben", "✨ Пейте воду и берегите настроение", "✨ Beba água e tenha um ótimo dia" } },
            { "start_fridge_def2",  new[] { "🎯 点击磁贴可换色，右键删除", "🎯 點擊磁貼可換色，右鍵刪除", "🎯 Click a magnet to recolor, right-click to remove", "🎯 クリックで色変更・右クリックで削除", "🎯 클릭해 색상 변경 · 우클릭으로 삭제", "🎯 Clic para cambiar color, clic der. para quitar", "🎯 Clic pour changer la couleur, clic droit pour retirer", "🎯 Klick ändert Farbe, Rechtsklick entfernt", "🎯 Клик — сменить цвет, ПКМ — удалить", "🎯 Clique para mudar a cor, botão direito remove" } },
            { "cc_net_eth",         new[] { "以太网已连接", "乙太網路已連線", "Ethernet Connected", "有線LAN接続済み", "이더넷 연결됨", "Ethernet conectado", "Ethernet connecté", "Ethernet verbunden", "Ethernet подключён", "Ethernet conectado" } },
            { "cc_net_offline",     new[] { "未连接网络", "未連線網路", "Not Connected", "未接続", "연결 안 됨", "Sin conexión", "Non connecté", "Nicht verbunden", "Нет сети", "Desconectado" } },
            { "cc_wifi_title",      new[] { "WLAN 网络列表", "WLAN 網路列表", "Wi-Fi Networks", "Wi-Fi ネットワーク", "Wi-Fi 네트워크", "Redes Wi-Fi", "Réseaux Wi-Fi", "WLAN-Netzwerke", "Сети Wi-Fi", "Redes Wi-Fi" } },
            { "cc_wifi_scan",       new[] { "刷新", "重新整理", "Refresh", "更新", "새로고침", "Actualizar", "Actualiser", "Aktualisieren", "Обновить", "Atualizar" } },
            { "cc_wifi_connect",    new[] { "连接", "連線", "Connect", "接続", "연결", "Conectar", "Connecter", "Verbinden", "Подкл.", "Conectar" } },
            { "cc_wifi_disconnect", new[] { "断开", "中斷", "Disconnect", "切断", "연결 끊기", "Desconectar", "Déconnecter", "Trennen", "Откл.", "Desconectar" } },
            { "cc_wifi_connected",  new[] { "已连接 · 安全", "已連線 · 安全", "Connected", "接続済み", "연결됨", "Conectado", "Connecté", "Verbunden", "Подключено", "Conectado" } },
            { "cc_wifi_pwd_ph",     new[] { "输入 Wi-Fi 密码后回车连接…", "輸入 Wi-Fi 密碼後按 Enter 連線…", "Enter Wi-Fi password & press Enter…", "パスワードを入力して Enter…", "Wi-Fi 비밀번호 입력 후 Enter…", "Contraseña Wi-Fi y Enter…", "Mot de passe Wi-Fi + Entrée…", "WLAN-Passwort + Enter…", "Пароль Wi-Fi и Enter…", "Senha do Wi-Fi + Enter…" } },
            { "cc_wifi_none",       new[] { "未检测到可用无线网卡或周边 Wi-Fi 信号", "未偵測到可用無線網卡或周邊 Wi-Fi 訊號", "No Wi-Fi adapter or nearby networks detected", "利用可能な Wi-Fi アダプタまたはネットワークが見つかりません", "사용 가능한 Wi-Fi 어댑터나 주변 네트워크가 없습니다", "No se detectaron redes Wi-Fi cercanas", "Aucun réseau Wi-Fi détecté", "Keine WLAN-Netzwerke gefunden", "Wi-Fi адаптер или сети не найдены", "Nenhuma rede Wi-Fi detectada" } },
            { "cc_wifi_more",       new[] { "更多网络与 Wi-Fi 设置", "更多網路與 Wi-Fi 設定", "More Wi-Fi Settings", "その他の Wi-Fi 設定", "추가 Wi-Fi 설정", "Más ajustes Wi-Fi", "Plus de paramètres Wi-Fi", "Weitere WLAN-Einstellungen", "Доп. настройки Wi-Fi", "Mais ajustes de Wi-Fi" } },
            { "cc_night_unavail",   new[] { "当前系统尚未初始化夜间模式，请先在系统设置中开启一次", "目前系統尚未初始化夜間模式，請先在系統設定中開啟一次", "Night Light isn't initialized on this display yet — open Settings to enable it once.", "夜間モードが未初期化です。Windows 設定から一度有効にしてください。", "야간 모드가 초기화되지 않았습니다. Windows 설정에서 한 번 켜주세요.", "Luz nocturna no inicializada; actívala una vez en Configuración.", "Éclairage nocturne non initialisé ; activez-le une fois dans Paramètres.", "Nachtmodus noch nicht initialisiert — einmal in Einstellungen aktivieren.", "Ночной свет не настроен — включите его один раз в Параметрах.", "Luz noturna não inicializada — ative uma vez nas Configurações." } },
            { "cc_night_guide",     new[] { "前往开启", "前往開啟", "Open Night Light", "設定を開く", "설정 열기", "Abrir", "Ouvrir", "Öffnen", "Открыть", "Abrir" } },
            { "cc_ddc_unavail",     new[] { "显示器未开启或暂不支持 DDC/CI 亮度调节", "顯示器未開啟或暫不支援 DDC/CI 亮度調節", "Display doesn't expose DDC/CI brightness", "DDC/CI 輝度調整が未対応/オフです", "모니터 DDC/CI 밝기 미지원/꺼짐", "Monitor sin DDC/CI activo", "Luminosité DDC/CI indisponible", "Monitor-DDC/CI nicht aktiv", "Яркость DDC/CI недоступна", "Brilho DDC/CI indisponível" } },
            { "cc_ddc_guide",       new[] { "开启指引", "開啟指引", "Guide", "ガイド", "가이드", "Guía", "Guide", "Hilfe", "Справка", "Guia" } },
            { "ddc_guide_title",    new[] { "如何开启外接显示器 DDC/CI 亮度调节", "如何開啟外接顯示器 DDC/CI 亮度調節", "How to Enable Monitor DDC/CI Brightness", "外部モニターの DDC/CI 輝度調整を有効にする方法", "외장 모니터 DDC/CI 밝기 조절 활성화 방법", "Cómo activar el brillo DDC/CI", "Activer la luminosité DDC/CI", "DDC/CI-Helligkeit aktivieren", "Как включить яркость DDC/CI", "Como ativar brilho DDC/CI" } },
            { "ddc_guide_body",     new[] { "1. 按显示器物理按键打开 OSD 菜单，进入「系统 / 其他设置」，将「DDC/CI」设为「开启」。\n2. 部分笔记本内置屏或经由老旧转接头（如 VGA / 部分扩展坞）连接的屏幕暂不支持 DDC/CI，可点击下方按钮打开 Windows 显示设置调节。\n3. 开启后重新打开控制中心即可直接拖动硬件亮度条。", "1. 按顯示器實體按鍵開啟 OSD 選單，進入「系統 / 其他設定」，將「DDC/CI」設為「開啟」。\n2. 部分筆電內建螢幕或經由轉接頭連接的螢幕暫不支援 DDC/CI，可開啟 Windows 顯示設定調節。\n3. 開啟後重新打開控制中心即可直接拖動硬體亮度條。", "1. Open your monitor's physical OSD menu -> System/Other -> turn DDC/CI ON.\n2. Some laptop panels or HDMI/VGA adapters don't support DDC/CI; use Windows Display Settings instead.\n3. Reopen Control Center after enabling DDC/CI to drag brightness smoothly.", "1. モニター本体の OSD メニューから「DDC/CI」をオンにしてください。\n2. 一部の変換アダプタや内蔵ディスプレイでは非対応のため、Windows のディスプレイ設定をご利用ください。\n3. 有効化後、コントロールセンターを開き直すと調整できます。", "1. 모니터 물리 버튼 OSD 메뉴에서 'DDC/CI' 옵션을 켜주세요.\n2. 일부 노트북 내장 화면이나 어댑터는 DDC/CI를 지원하지 않으므로 Windows 디스플레이 설정을 이용해 주세요.\n3. 활성화 후 제어 센터를 다시 열면 즉시 조절할 수 있습니다.", "1. Abre el menú OSD del monitor y activa DDC/CI.\n2. Algunos adaptadores o portátiles no soportan DDC/CI; usa Configuración de pantalla de Windows.\n3. Vuelve a abrir el Centro de control tras activarlo.", "1. Ouvrez le menu OSD de votre écran et activez DDC/CI.\n2. Certains adaptateurs ou écrans portables ne prennent pas en charge DDC/CI ; utilisez les Paramètres d'affichage Windows.\n3. Rouvrez le Centre de contrôle après activation.", "1. Öffne das OSD-Menü deines Monitors und aktiviere DDC/CI.\n2. Manche Adapter oder Laptop-Displays unterstützen kein DDC/CI; nutze die Windows-Anzeigeeinstellungen.\n3. Öffne danach das Kontrollzentrum erneut.", "1. Откройте OSD-меню монитора и включите пункт DDC/CI.\n2. Некоторые ноутбуки и переходники не поддерживают DDC/CI — используйте параметры экрана Windows.\n3. После включения откройте Центр управления снова.", "1. Abra o menu OSD do monitor e ative DDC/CI.\n2. Alguns adaptadores ou notebooks não suportam DDC/CI; use as Configurações de vídeo do Windows.\n3. Reabra a Central de Controle após ativar." } },
            { "t4_exit_title",      new[] { "自由退出美化程序（保留全部设置）", "自由退出美化程式（保留全部設定）", "Exit Beautifier (Keep All Settings)", "美化プログラムを終了（設定をすべて保持）", "꾸미기 프로그램 종료 (모든 설정 유지)", "Salir del programa (conservar ajustes)", "Quitter l'application (garder réglages)", "Programm beenden (alle Einstellungen behalten)", "Выйти из программы (сохранить настройки)", "Sair do programa (manter configurações)" } },
            { "t4_exit_sub",        new[] { "仅关闭当前运行的 LucDock 并恢复系统原生任务栏，100% 保留你的应用栏、主题、小组件与所有自定义设置；下次直接双击 LucDock.exe 即可原样恢复。", "僅關閉目前執行的 LucDock 並恢復系統原生工作列，100% 保留你的應用列、主題、小工具與所有自訂設定；下次雙擊 LucDock.exe 即可原樣恢復。", "Closes LucDock cleanly and restores the Windows taskbar while keeping 100% of your Dock apps, theme, widgets & preferences intact. Relaunch LucDock.exe anytime to resume.", "LucDock を終了し標準タスクバーを復元します。アプリ・テーマ・ウィジェット設定は100%保持され、次回起動時にそのまま復元されます。", "LucDock만 종료하고 기본 작업 표시줄을 복원합니다. 앱·테마·위젯 설정은 100% 유지되며 다음 실행 시 그대로 돌아옵니다.", "Cierra LucDock y restaura la barra de Windows conservando el 100 % de tus apps, tema y widgets. Ábrelo de nuevo cuando quieras.", "Ferme LucDock et restaure la barre Windows en conservant 100 % de vos réglages, thème et widgets. Relancez LucDock.exe à tout moment.", "Beendet LucDock und stellt die Taskleiste wieder her. Alle Apps, Designs und Widgets bleiben zu 100 % erhalten.", "Закрывает LucDock и возвращает панель задач Windows, на 100 % сохраняя все настройки, темы и виджеты.", "Fecha o LucDock e restaura a barra do Windows mantendo 100% dos seus apps, tema e widgets intactos." } },
            { "t4_btn_exit",        new[] { "退出程序", "退出程式", "Exit Now", "今すぐ終了", "지금 종료", "Salir ahora", "Quitter", "Beenden", "Выйти", "Sair agora" } },
            { "set_exit_btn",       new[] { "退出美化（保留设置）", "退出美化（保留設定）", "Exit (Keep Settings)", "終了（設定保持）", "종료 (설정 유지)", "Salir (guardar)", "Quitter (garder)", "Beenden (behalten)", "Выход (сохр.)", "Sair (manter)" } },
            { "dlg_quit_stubborn",  new[] { "该应用仍有进程未响应正常关闭（可能有未保存的内容）。\r\n强制结束进程将导致未保存的数据丢失，确定强制结束吗？", "該應用程式仍有處理程序未回應正常關閉（可能有未儲存的內容）。\r\n強制結束處理程序將導致未儲存的資料遺失，確定強制結束嗎？", "This app still has processes that did not close normally (possible unsaved work).\r\nForce terminating may lose unsaved data. Force quit anyway?", "このアプリは通常終了に応答していません（未保存データがある可能性があります）。\r\n強制終了すると未保存データが失われます。続行しますか？", "이 앱의 프로세스가 정상 종료에 응답하지 않습니다(저장되지 않은 작업 가능).\r\n강제 종료 시 저장되지 않은 데이터가 손실될 수 있습니다. 강제 종료할까요?", "Esta app aún tiene procesos abiertos (posibles datos sin guardar).\r\nForzar el cierre puede perder datos no guardados. ¿Continuar?", "Cette application ne s'est pas fermée normalement (données non enregistrées possibles).\r\nForcer la fermeture peut perdre des données. Continuer ?", "Diese App reagiert nicht auf das normale Schließen (möglicherweise ungespeicherte Daten).\r\nErzwungenes Beenden kann Datenverlust verursachen. Fortfahren?", "Приложение не закрылось штатно (возможны несохранённые данные).\r\nПринудительное завершение может привести к потере данных. Продолжить?", "Este app ainda possui processos abertos (possíveis dados não salvos).\r\nForçar encerramento pode perder dados. Continuar?" } },
            { "dlg_apply_confirm",  new[] { "将重新应用 LucDock 美化设置、刷新开机自启并隐藏原生桌面图标。\r\n你当前的 Dock 应用、偏好设置和自定义图标将完整保留，且不会修改资源管理器系统偏好。\r\n\r\n确定继续吗？", "將重新套用 LucDock 美化設定、重新整理開機自啟並隱藏原生桌面圖示。\r\n你目前的 Dock 應用、偏好設定與自訂圖示將完整保留，且不會修改檔案總管系統偏好。\r\n\r\n確定繼續嗎？", "Re-apply LucDock styling, refresh startup entry, and hide native desktop icons.\r\nYour Dock apps, preferences, and custom icons will be preserved without changing Explorer tweaks.\r\n\r\nContinue?", "LucDock の外観・自動起動・デスクトップアイコン非表示を再適用します。\r\n既存の Dock アプリ、設定、カスタムアイコンはすべて保持され、エクスプローラー設定は変更しません。\r\n\r\n続行しますか？", "LucDock 꾸미기, 자동 시작 경로 및 바탕화면 아이콘 숨김을 다시 적용합니다.\r\n현재 Dock 앱, 설정 및 사용자 아이콘은 유지되며 탐색기 설정은 변경되지 않습니다.\r\n\r\n계속할까요?", "Se volverá a aplicar LucDock, el inicio automático y la ocultación de iconos del escritorio.\r\nTus apps, preferencias e iconos se conservarán sin cambiar ajustes del Explorador.\r\n\r\n¿Continuar?", "Réappliquer LucDock, le démarrage automatique et masquer les icônes du bureau.\r\nVos apps, réglages et icônes seront conservés sans modifier l'Explorateur.\r\n\r\nContinuer ?", "LucDock-Design, Autostart und Ausblenden der Desktop-Symbole erneut anwenden.\r\nApps, Einstellungen und eigene Symbole bleiben erhalten; Explorer-Optionen bleiben unverändert.\r\n\r\nFortfahren?", "Повторно применить LucDock, обновить автозапуск и скрыть значки рабочего стола.\r\nПриложения, настройки и значки сохранятся без изменения настроек Проводника.\r\n\r\nПродолжить?", "Reaplicar LucDock, atualizar inicialização e ocultar ícones da área de trabalho.\r\nSeus apps, preferências e ícones serão mantidos sem alterar o Explorador.\r\n\r\nContinuar?" } },
            { "dlg_restore_confirm", new[] { "确认退出 LucDock 并还原 Windows 原生任务栏、桌面图标与开机自启设置吗？\r\n（你的个人文件和本地配置 JSON 不会被删除）", "確認退出 LucDock 並還原 Windows 原生工作列、桌面圖示與開機自啟設定嗎？\r\n（你的個人檔案與本地設定 JSON 不會被刪除）", "Exit LucDock and restore native Windows taskbar, desktop icons, and startup settings?\r\n(Your personal files and local JSON configs will not be deleted.)", "LucDock を終了し、標準の Windows タスクバー・デスクトップアイコン・自動起動設定を復元しますか？\r\n（個人ファイルや設定 JSON は削除されません）", "LucDock을 종료하고 기본 Windows 작업 표시줄, 바탕화면 아이콘 및 자동 시작을 복원할까요?\r\n(개인 파일과 로컬 JSON 설정은 삭제되지 않습니다.)", "¿Salir de LucDock y restaurar la barra de tareas, los iconos del escritorio y el inicio de Windows?\r\n(Tus archivos personales y JSON locales no se eliminarán.)", "Quitter LucDock et restaurer la barre des tâches, les icônes du bureau et le démarrage Windows ?\r\n(Vos fichiers personnels et JSON locaux ne seront pas supprimés.)", "LucDock beenden und Windows-Taskleiste, Desktop-Symbole sowie Autostart wiederherstellen?\r\n(Persönliche Dateien und lokale JSON-Konfigurationen bleiben erhalten.)", "Выйти из LucDock и восстановить панель задач, значки рабочего стола и автозапуск Windows?\r\n(Личные файлы и локальные JSON не будут удалены.)", "Sair do LucDock e restaurar a barra de tarefas, ícones da área de trabalho e inicialização do Windows?\r\n(Seus arquivos pessoais e JSON locais não serão excluídos.)" } },
            { "dlg_patch_sha_ok",   new[] { "已检测到同名 .sha256 校验文件，将自动强制验证完整性。", "已偵測到同名 .sha256 校驗檔案，將自動強制驗證完整性。", "Companion .sha256 checksum file detected; integrity will be strictly verified.", "同名の .sha256 検証ファイルを検出しました。整合性を厳密に検証します。", "동일 이름의 .sha256 체크섬 파일을 감지하여 무결성을 자동 검증합니다.", "Se detectó archivo .sha256 adjunto; se verificará la integridad.", "Fichier .sha256 détecté ; l'intégrité sera strictement vérifiée.", "Zugehörige .sha256-Datei gefunden; Integrität wird strikt geprüft.", "Найден файл .sha256; целостность будет строго проверена.", "Arquivo .sha256 detectado; a integridade será verificada." } },
            { "dlg_patch_sha_none", new[] { "未检测到同名 .sha256 校验文件，将仅通过清单与白名单校验。请确认补丁来自可信来源。", "未偵測到同名 .sha256 校驗檔案，將僅透過清單與白名單校驗。請確認修補包來自可信來源。", "No companion .sha256 file found; only manifest & whitelist checks will run. Ensure this package is from a trusted source.", "同名の .sha256 ファイルが見つかりません。マニフェストとホワイトリストのみ検証します。信頼できる配布元か確認してください。", ".sha256 파일이 없어 매니페스트 및 화이트리스트만 검증합니다. 신뢰할 수 있는 출처인지 확인하세요.", "No se encontró .sha256; solo se validará el manifiesto y la lista blanca. Verifica la fuente.", "Aucun fichier .sha256 trouvé ; seuls le manifeste et la liste blanche seront vérifiés.", "Keine .sha256-Datei gefunden; nur Manifest & Whitelist werden geprüft. Quelle überprüfen.", "Файл .sha256 не найден; будут проверены только манифест и белый список. Убедитесь в надёжности источника.", "Nenhum .sha256 encontrado; apenas manifesto e lista branca serão verificados. Confirme a fonte." } },
            { "dlg_patch_confirm",  new[] { "即将应用补丁包：\r\n{0}\r\n\r\n{1}\r\n\r\n确定继续更新吗？", "即將套用修補套件：\r\n{0}\r\n\r\n{1}\r\n\r\n確定繼續更新嗎？", "Apply patch package:\r\n{0}\r\n\r\n{1}\r\n\r\nContinue?", "パッチパッケージを適用します：\r\n{0}\r\n\r\n{1}\r\n\r\n更新を続行しますか？", "패치 패키지를 적용합니다:\r\n{0}\r\n\r\n{1}\r\n\r\n계속할까요?", "Aplicar paquete de parche:\r\n{0}\r\n\r\n{1}\r\n\r\n¿Continuar?", "Appliquer le correctif :\r\n{0}\r\n\r\n{1}\r\n\r\nContinuer ?", "Patch-Paket anwenden:\r\n{0}\r\n\r\n{1}\r\n\r\nFortfahren?", "Применить пакет обновления:\r\n{0}\r\n\r\n{1}\r\n\r\nПродолжить?", "Aplicar pacote de patch:\r\n{0}\r\n\r\n{1}\r\n\r\nContinuar?" } },
            { "shelf_xfer_partial", new[] { "文件操作未完全成功：成功 {0} 项，失败 {1} 项，跳过链接/云盘项 {2} 项。\r\n首个错误：{3}", "檔案操作未完全成功：成功 {0} 項，失敗 {1} 項，略過連結/雲端項 {2} 項。\r\n首個錯誤：{3}", "File transfer completed with issues: {0} succeeded, {1} failed, {2} links/reparse items skipped.\r\nFirst error: {3}", "ファイル操作に問題がありました：成功 {0}、失敗 {1}、スキップ(リンク等) {2}。\r\n最初のエラー：{3}", "파일 작업 중 문제가 발생했습니다: 성공 {0}, 실패 {1}, 건너뜀(링크 등) {2}.\r\n첫 오류: {3}", "Transferencia incompleta: {0} correctos, {1} fallidos, {2} enlaces omitidos.\r\nPrimer error: {3}", "Transfert incomplet : {0} réussis, {1} échecs, {2} liens ignorés.\r\nPremière erreur : {3}", "Dateiübertragung unvollständig: {0} OK, {1} fehlgeschlagen, {2} Links übersprungen.\r\nErster Fehler: {3}", "Передача завершена с ошибками: успешно {0}, ошибок {1}, пропущено ссылок {2}.\r\nПервая ошибка: {3}", "Transferência incompleta: {0} concluídos, {1} falhas, {2} links ignorados.\r\nPrimeiro erro: {3}" } },
            { "shelf_xfer_skipped", new[] { "文件复制已完成，但跳过了 {1} 个符号链接/目录连接或云盘占位项（成功 {0} 项）。", "檔案複製已完成，但略過了 {1} 個符號連結/目錄連結或雲端佔位項（成功 {0} 項）。", "Copy finished ({0} succeeded), but {1} symbolic link/junction or cloud reparse item(s) were skipped.", "コピーが完了しました（成功 {0}）が、{1} 件のシンボリックリンク/ジャンクション等をスキップしました。", "복사가 완료되었으나(성공 {0}), 심볼릭 링크/정션 등 {1}개 항목을 건너뛰었습니다.", "Copia completada ({0} correctos), pero se omitieron {1} enlaces simbólicos o de nube.", "Copie terminée ({0} réussis), mais {1} lien(s) symbolique(s) ou cloud ignoré(s).", "Kopie abgeschlossen ({0} OK), aber {1} symbolische Links/Cloud-Einträge übersprungen.", "Копирование завершено ({0} успешно), но пропущено ссылок/облачных элементов: {1}.", "Cópia concluída ({0} concluídos), mas {1} link(s) simbólico(s) ou de nuvem foram ignorados." } },
            { "shelf_del_fail",     new[] { "未能将 \"{0}\" 移至回收站：\r\n{1}", "未能將 \"{0}\" 移至資源回收筒：\r\n{1}", "Could not move \"{0}\" to Recycle Bin:\r\n{1}", "\"{0}\" をごみ箱に移動できませんでした：\r\n{1}", "\"{0}\" 항목을 휴지통으로 이동하지 못했습니다:\r\n{1}", "No se pudo mover \"{0}\" a la Papelera:\r\n{1}", "Impossible de déplacer \"{0}\" vers la Corbeille :\r\n{1}", "\"{0}\" konnte nicht in den Papierkorb verschoben werden:\r\n{1}", "Не удалось переместить \"{0}\" в корзину:\r\n{1}", "Não foi possível mover \"{0}\" para a Lixeira:\r\n{1}" } },
            { "todo_save_err",      new[] { "无法保存待办事项（请检查程序目录写入权限或磁盘空间）。", "無法儲存待辦事項（請檢查程式目錄寫入權限或磁碟空間）。", "Failed to save to-do list (check folder write permission or disk space).", "ToDo の保存に失敗しました（フォルダの書き込み権限や空き容量を確認してください）。", "할 일을 저장하지 못했습니다(폴더 쓰기 권한 또는 디스크 공간을 확인하세요).", "No se pudo guardar la lista de tareas (revisa permisos o espacio en disco).", "Impossible d'enregistrer les tâches (vérifiez les droits d'écriture ou l'espace disque).", "Aufgaben konnten nicht gespeichert werden (Schreibrechte/Speicherplatz prüfen).", "Не удалось сохранить задачи (проверьте права записи или место на диске).", "Não foi possível salvar as tarefas (verifique permissões ou espaço em disco)." } },
            { "wifi_connecting",    new[] { "正在连接…", "正在連線…", "Connecting…", "接続中…", "연결 중…", "Conectando…", "Connexion…", "Verbinden…", "Подключение…", "Conectando…" } },
            { "wifi_err_timeout",   new[] { "连接超时或认证失败，请核对密码或前往系统网络设置确认。", "連線逾時或驗證失敗，請核對密碼或前往系統網路設定確認。", "Connection timed out or authentication failed. Verify password or check Windows Wi-Fi settings.", "接続がタイムアウトしたか認証に失敗しました。パスワードや Windows 設定を確認してください。", "연결 시간이 초과되었거나 인증에 실패했습니다. 비밀번호 또는 Windows 설정을 확인하세요.", "Tiempo agotado o fallo de autenticación. Verifica la contraseña o los ajustes de Windows.", "Délai dépassé ou échec d'authentification. Vérifiez le mot de passe ou les paramètres Windows.", "Zeitüberschreitung oder Authentifizierungsfehler. Passwort oder Windows-Einstellungen prüfen.", "Превышено время ожидания или ошибка авторизации. Проверьте пароль или настройки Windows.", "Tempo esgotado ou falha na autenticação. Verifique a senha ou os ajustes do Windows." } },
            { "wifi_err_enterprise", new[] { "企业级 802.1X Wi-Fi 请在 Windows 系统网络设置中连接。", "企業級 802.1X Wi-Fi 請在 Windows 系統網路設定中連線。", "Enterprise 802.1X Wi-Fi must be connected via Windows Network Settings.", "エンタープライズ 802.1X Wi-Fi は Windows のネットワーク設定から接続してください。", "기업용 802.1X Wi-Fi는 Windows 네트워크 설정에서 연결해 주세요.", "Las redes Wi-Fi empresariales 802.1X requieren conectarse desde Configuración de Windows.", "Le Wi-Fi d'entreprise 802.1X doit être connecté via les Paramètres Windows.", "Enterprise-802.1X-WLAN bitte über die Windows-Netzwerkeinstellungen verbinden.", "Корпоративный Wi-Fi 802.1X подключается через параметры сети Windows.", "Redes Wi-Fi corporativas 802.1X devem ser conectadas nas Configurações do Windows." } },
            { "wifi_err_wpanone",   new[] { "不支持旧式 WPA-NONE 网络一键连接。", "不支援舊式 WPA-NONE 網路一鍵連線。", "Legacy WPA-NONE networks are not supported for quick connect.", "旧式の WPA-NONE ネットワークはクイック接続非対応です。", "구형 WPA-NONE 네트워크는 빠른 연결을 지원하지 않습니다.", "Las redes WPA-NONE heredadas no admiten conexión rápida.", "Les réseaux WPA-NONE anciens ne sont pas pris en charge.", "Veraltete WPA-NONE-Netzwerke werden nicht unterstützt.", "Устаревшие сети WPA-NONE не поддерживаются.", "Redes WPA-NONE legadas não são suportadas." } },
            { "wifi_err_generic",   new[] { "连接失败。", "連線失敗。", "Connection failed.", "接続に失敗しました。", "연결에 실패했습니다.", "Error de conexión.", "Échec de connexion.", "Verbindung fehlgeschlagen.", "Ошибка подключения.", "Falha na conexão." } },
            { "wifi_err_invalid_ssid", new[] { "无效的网络名称。", "無效的網路名稱。", "Invalid network name.", "無効なネットワーク名です。", "유효하지 않은 네트워크 이름입니다.", "Nombre de red no válido.", "Nom de réseau invalide.", "Ungültiger Netzwerkname.", "Недопустимое имя сети.", "Nome de rede inválido." } },
            { "wifi_err_wlan_service", new[] { "无法打开 Windows WLAN 服务句柄。", "無法開啟 Windows WLAN 服務控制代碼。", "Unable to open Windows WLAN service.", "Windows WLAN サービスを開けません。", "Windows WLAN 서비스를 열 수 없습니다.", "No se puede abrir el servicio WLAN de Windows.", "Impossible d'ouvrir le service WLAN Windows.", "Windows-WLAN-Dienst konnte nicht geöffnet werden.", "Не удалось открыть службу WLAN Windows.", "Não foi possível abrir o serviço WLAN do Windows." } },
            { "wifi_err_no_adapter", new[] { "未检测到可用无线网卡。", "未偵測到可用無線網卡。", "No Wi-Fi adapter detected.", "利用可能な Wi-Fi アダプターが見つかりません。", "사용 가능한 Wi-Fi 어댑터를 찾을 수 없습니다.", "No se detectó ningún adaptador Wi-Fi.", "Aucune carte Wi-Fi détectée.", "Kein WLAN-Adapter gefunden.", "Wi-Fi адаптер не обнаружен.", "Nenhum adaptador Wi-Fi detectado." } },
            { "wifi_err_adapter_missing", new[] { "目标无线网卡已不可用，正在刷新列表。", "目標無線網卡已不可用，正在重新整理清單。", "Target Wi-Fi adapter is no longer available; refreshing list.", "対象の Wi-Fi アダプターが見つかりません。一覧を更新します。", "대상 Wi-Fi 어댑터를 사용할 수 없어 목록을 새로 고칩니다.", "El adaptador Wi-Fi ya no está disponible; actualizando lista.", "La carte Wi-Fi cible n'est plus disponible ; actualisation.", "Ziel-WLAN-Adapter nicht mehr verfügbar; Liste wird aktualisiert.", "Выбранный Wi-Fi адаптер недоступен; обновление списка.", "Adaptador Wi-Fi alvo indisponível; atualizando lista." } },
            { "w_lyric_translating", new[] { "正在翻译…", "正在翻譯…", "Translating…", "翻訳中…", "번역 중…", "Traduciendo…", "Traduction…", "Übersetze…", "Перевод…", "Traduzindo…" } },
            { "w_weather_need_city", new[] { "请在设置中填写城市", "請在設定中填寫城市", "Set a city in Settings", "設定で都市名を入力", "설정에서 도시 입력", "Configura una ciudad", "Définir une ville", "Stadt in Einstellungen festlegen", "Укажите город в настройках", "Defina uma cidade nos ajustes" } }
        };
    }
}
