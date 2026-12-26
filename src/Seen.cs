using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Lighter
{
    /// <summary>
    /// Remembers every entry Lighter has met and when, so that one that appears later stands out. What was there at the
    /// first run is not news; nor is what a user or a place had when it was read for the first time.
    /// </summary>
    static class Seen
    {
        /// <summary>An entry counts as new for this long.</summary>
        public const int Days = 7;

        static string FilePath { get { return Path.Combine(Backup.Root, "seen.txt"); } }
        const string Mark = "#";   // "#<place>": that place has been read before

        /// <summary>Sets FirstSeen; failed: the kinds that could not be read this time. Returns how many appeared since the last look.</summary>
        public static int Look(List<AutorunItem> items, HashSet<SourceKind> failed)
        {
            Backup.EnsureDir();   // (someone else's folder there, with a list of their own, would hide what they added)
            var known = Read();
            var add = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
            var places = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SourceKind k in Enum.GetValues(typeof(SourceKind)))
            {
                if (failed.Contains(k)) continue;
                places.Add(Mark + k);
                if (k == SourceKind.Task || k == SourceKind.Service) continue;
                foreach (var u in UserProfile.All())
                    if (!HiveRoot.Unread(u.Sid)) places.Add(Mark + k + u.Sid);
            }
            var now = DateTime.Now;
            int fresh = 0;
            foreach (var it in items)
            {
                string key = it.SeenKey, place = Mark + it.Kind + (it.User != null ? it.User.Sid : "");
                DateTime? at;
                if (known.TryGetValue(key, out at) || add.TryGetValue(key, out at)) { it.FirstSeen = at; continue; }
                if (!places.Contains(place)) continue;   // read only in part: decided next time
                bool news = known.ContainsKey(place);
                it.FirstSeen = news ? (DateTime?)now : null;
                if (news) fresh++;
                add[key] = it.FirstSeen;
            }
            foreach (string p in places) if (!known.ContainsKey(p)) add[p] = null;
            if (add.Count > 0) Write(known, add);
            return fresh;
        }

        static Dictionary<string, DateTime?> Read()
        {
            var d = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(FilePath)) return d;
            foreach (string line in File.ReadAllLines(FilePath))
            {
                int tab = line.IndexOf('\t');
                if (tab < 0) continue;
                DateTime at;
                bool dated = DateTime.TryParseExact(line.Substring(0, tab), "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
                d[line.Substring(tab + 1)] = dated ? (DateTime?)at : null;
            }
            return d;
        }

        static void Write(Dictionary<string, DateTime?> known, Dictionary<string, DateTime?> add)
        {
            Backup.EnsureDir();
            var sb = new StringBuilder();
            foreach (var kv in known.Concat(add))
                sb.Append(kv.Value.HasValue ? kv.Value.Value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) : "").Append('\t').Append(kv.Key).Append("\r\n");
            string next = FilePath + ".new";
            File.WriteAllText(next, sb.ToString(), Encoding.UTF8);
            if (File.Exists(FilePath)) File.Replace(next, FilePath, null);
            else File.Move(next, FilePath);
        }
    }
}
