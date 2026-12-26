using System;
using System.Globalization;

namespace Lighter
{
    /// <summary>
    /// UI language (Russian / English). Strings are written as pairs right where they are used:
    /// L.T("Обновить", "Update"). The choice is remembered (Settings); the first run
    /// follows the Windows display language.
    /// </summary>
    static class L
    {
        public static bool En;

        // Every pair seen, both ways: a control sized for its text can take the longer of the two, so
        // nothing moves when the language changes (Other).
        static readonly System.Collections.Generic.Dictionary<string, string> pairs = new System.Collections.Generic.Dictionary<string, string>();

        public static string T(string ru, string en)
        {
            if (ru != en && ru.Length > 0 && en.Length > 0)
                lock (pairs)
                    if (!pairs.ContainsKey(ru))
                    {
                        pairs[ru] = en;
                        if (!pairs.ContainsKey(en)) pairs[en] = ru;
                    }
            return En ? en : ru;
        }

        /// <summary>The same text in the other language (null when it was not made by T, e.g. with a number in it).</summary>
        public static string Other(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string o;
            lock (pairs) return pairs.TryGetValue(text, out o) ? o : null;
        }

        /// <summary>The wider of a text and its other-language twin, as measure() sees them.</summary>
        public static int Widest(string text, Func<string, int> measure)
        {
            int w = measure(text ?? "");
            string o = Other(text);
            return o != null ? Math.Max(w, measure(o)) : w;
        }

        public static void Init()
        {
            string saved = Settings.Language;
            En = saved == "en" || (saved != "ru" && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ru");
        }

        public static void Save()
        {
            Settings.Language = En ? "en" : "ru";
            Settings.Save();
        }

        /// <summary>«name» in Russian, "name" in English.</summary>
        public static string Quote(string name)
        {
            return En ? "\"" + name + "\"" : "«" + name + "»";
        }

        /// <summary>Numbers, dates and times as the interface language writes them, whatever Windows' own is.</summary>
        public static CultureInfo Culture { get { return En ? CultureInfo.GetCultureInfo("en-US") : CultureInfo.GetCultureInfo("ru-RU"); } }

        /// <summary>"сегодня, 10:42" / "вчера" / a date, for "last checked".</summary>
        public static string When(DateTime d)
        {
            var ci = En ? CultureInfo.GetCultureInfo("en-US") : CultureInfo.GetCultureInfo("ru-RU");
            if (d.Date == DateTime.Today) return T("сегодня, ", "today, ") + d.ToString("t", ci);
            if (d.Date == DateTime.Today.AddDays(-1)) return T("вчера, ", "yesterday, ") + d.ToString("t", ci);
            return d.ToString("d", ci);
        }

        /// <summary>Human-readable size: 512 КБ, 3,4 ГБ / 512 KB, 3.4 GB.</summary>
        public static string Size(long bytes)
        {
            var ci = En ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo("ru-RU");
            if (bytes < 1024) return bytes + (En ? "\u00A0B" : "\u00A0Б");
            double v = bytes / 1024.0;
            string[] units = En ? new[] { "KB", "MB", "GB", "TB" } : new[] { "КБ", "МБ", "ГБ", "ТБ" };
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            string fmt = v >= 100 || u == 0 ? "0" : (v >= 10 ? "0.#" : "0.##");
            return v.ToString(fmt, ci) + "\u00A0" + units[u];
        }
    }
}
