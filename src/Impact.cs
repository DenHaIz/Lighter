using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;

namespace Lighter
{
    enum ImpactLevel { None, Low, Medium, High }

    /// <summary>What an entry cost at the last sign-in, as Windows itself measured it.</summary>
    class Impact
    {
        public long CpuMs, Disk;

        /// <summary>The same limits as Task Manager's "Startup impact".</summary>
        public ImpactLevel Level
        {
            get
            {
                if (CpuMs > 1000 || Disk > 3 * 1024 * 1024) return ImpactLevel.High;
                if (CpuMs >= 300 || Disk >= 300 * 1024) return ImpactLevel.Medium;
                return ImpactLevel.Low;
            }
        }

        public string Text
        {
            get
            {
                return Level == ImpactLevel.High ? L.T("Высокое", "High") : Level == ImpactLevel.Medium ? L.T("Среднее", "Medium") : L.T("Низкое", "Low");
            }
        }

        public string Details
        {
            get
            {
                return Text + L.T(" · процессор ", " · processor ") + (CpuMs / 1000.0).ToString("0.0#", L.Culture) + L.T(" с, диск ", " s, disk ") + L.Size(Disk);
            }
        }
    }

    /// <summary>
    /// The reports Windows writes after each sign-in (System32\wdi\LogFiles\StartupInfo\&lt;SID&gt;_StartupInfoN.xml, for
    /// administrators): every program started in the first minute or two with its processor time and disk traffic. Task
    /// Manager's "Startup impact" comes from them.
    /// </summary>
    static class StartupReports
    {
        class Proc
        {
            public string Name, Command;
            public int Pid, Parent;
            public long Cpu, Disk;
        }

        /// <summary>Sets Impact of the entries that ran at the last sign-in of their user (for everyone's: the latest one on the PC).</summary>
        public static void Apply(IEnumerable<AutorunItem> items)
        {
            string dir = Path.Combine(Environment.SystemDirectory, @"wdi\LogFiles\StartupInfo");
            if (!Directory.Exists(dir)) return;
            var newest = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in new DirectoryInfo(dir).GetFiles("*_StartupInfo*.xml"))
            {
                string sid = f.Name.Substring(0, f.Name.IndexOf('_'));
                FileInfo best;
                if (!newest.TryGetValue(sid, out best) || f.LastWriteTimeUtc > best.LastWriteTimeUtc) newest[sid] = f;
            }
            if (newest.Count == 0) return;
            string last = newest.OrderByDescending(x => x.Value.LastWriteTimeUtc).First().Key;
            var read = new Dictionary<string, List<Proc>>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items)
            {
                if (!it.Enabled || it.ExePath.Length == 0) continue;
                string sid = it.User != null ? it.User.Sid : last;
                if (!newest.ContainsKey(sid)) continue;
                List<Proc> all;
                if (!read.TryGetValue(sid, out all))
                {
                    try { all = Read(newest[sid].FullName); }
                    catch { all = new List<Proc>(); }
                    read[sid] = all;
                }
                it.Impact = Of(it, all);
            }
        }

        static List<Proc> Read(string file)
        {
            var list = new List<Proc>();
            var doc = new XmlDocument { XmlResolver = null };
            using (var r = XmlReader.Create(file, new XmlReaderSettings { CheckCharacters = false, DtdProcessing = DtdProcessing.Prohibit })) doc.Load(r);
            foreach (XmlElement e in doc.GetElementsByTagName("Process"))
                list.Add(new Proc
                {
                    Name = e.GetAttribute("Name"),
                    Command = TextOf(e, "CommandLine"),
                    Pid = (int)Number(e.GetAttribute("PID")),
                    Parent = (int)Number(TextOf(e, "ParentPID")),
                    Cpu = Number(TextOf(e, "CpuUsage")),
                    Disk = Number(TextOf(e, "DiskUsage")),
                });
            return list;
        }

        static string TextOf(XmlElement e, string child)
        {
            var c = e[child];
            return c != null ? c.InnerText.Trim() : "";
        }

        static long Number(string s)
        {
            long n;
            return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 0;
        }

        /// <summary>The entry's program with everything it started; null when it did not run then.</summary>
        static Impact Of(AutorunItem it, List<Proc> all)
        {
            // rundll32, cmd…: only the one that ran this entry's file.
            string file = null;
            if (PathUtil.IsLauncher(it.ExePath) || PathUtil.IsHost(it.ExePath))
            {
                if (string.IsNullOrEmpty(it.SignPath) || string.Equals(it.SignPath, it.ExePath, StringComparison.OrdinalIgnoreCase)) return null;
                file = Path.GetFileName(it.SignPath);
            }
            var mine = all.Where(p => string.Equals(p.Name, it.ExePath, StringComparison.OrdinalIgnoreCase)
                && (file == null || p.Command.IndexOf(file, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            if (mine.Count == 0) return null;
            var seen = new HashSet<Proc>(mine);
            var wait = new Queue<Proc>(mine);
            while (wait.Count > 0)
            {
                var p = wait.Dequeue();
                foreach (var c in all) if (c.Parent == p.Pid && c.Pid != p.Pid && seen.Add(c)) wait.Enqueue(c);
            }
            return new Impact { CpuMs = seen.Sum(p => p.Cpu) / 1000, Disk = seen.Sum(p => p.Disk) };
        }
    }

    /// <summary>How long Windows took to start last time (event 100 of its own performance log).</summary>
    class BootTime
    {
        public DateTime When;
        public int Ms;

        public static BootTime Last()
        {
            try
            {
                var q = new EventLogQuery("Microsoft-Windows-Diagnostics-Performance/Operational", PathType.LogName, "*[System[EventID=100]]") { ReverseDirection = true };
                using (var r = new EventLogReader(q))
                using (var e = r.ReadEvent())
                {
                    if (e == null) return null;
                    var doc = new XmlDocument { XmlResolver = null };
                    doc.LoadXml(e.ToXml());
                    var b = new BootTime();
                    foreach (XmlElement d in doc.GetElementsByTagName("Data"))
                    {
                        if (d.GetAttribute("Name") == "BootTime") int.TryParse(d.InnerText, NumberStyles.Integer, CultureInfo.InvariantCulture, out b.Ms);
                        else if (d.GetAttribute("Name") == "BootStartTime") DateTime.TryParse(d.InnerText, CultureInfo.InvariantCulture, DateTimeStyles.None, out b.When);
                    }
                    if (b.When == default(DateTime) && e.TimeCreated.HasValue) b.When = e.TimeCreated.Value;
                    return b.Ms > 0 ? b : null;
                }
            }
            catch { return null; } // the log is off, empty or closed to us
        }
    }
}
