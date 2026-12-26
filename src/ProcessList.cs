using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;

namespace Lighter
{
    class ProcInfo : IRowInfo, IIconRow
    {
        public int Pid;
        public string Name = "";
        public long Memory;
        public string Path = "";
        public string Publisher = "";
        public bool Autorun;

        public RowKind RowKind { get { return RowKind.Normal; } }
        public string IconPath { get { return Path; } }
        public int Dot { get { return Autorun ? 1 : 0; } }
        public string Sign { get { return "@window"; } }
    }

    static class ProcessList
    {
        /// <summary>Flags processes whose executable is started by an enabled autorun entry.</summary>
        public static void MarkAutorun(List<ProcInfo> procs, HashSet<string> autorunPaths)
        {
            foreach (var pi in procs) pi.Autorun = pi.Path.Length > 0 && autorunPaths.Contains(pi.Path);
        }

        public static List<ProcInfo> Load()
        {
            var list = new List<ProcInfo>();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    if (p.Id == 0) continue;
                    var pi = new ProcInfo { Pid = p.Id, Name = p.ProcessName };
                    try { pi.Memory = p.WorkingSet64; }
                    catch { }
                    pi.Path = Native.GetProcessPath(p.Id);
                    if (pi.Path.Length > 0)
                    {
                        pi.Name = System.IO.Path.GetFileName(pi.Path);
                        pi.Publisher = PathUtil.GetPublisher(pi.Path);
                    }
                    list.Add(pi);
                }
            }
            return list;
        }

        /// <summary>
        /// Ends the process and waits until it is gone. The list may be minutes old: its number can belong to another
        /// program by now, and that one is left alone.
        /// </summary>
        public static void Kill(ProcInfo pi)
        {
            Process p;
            try { p = Process.GetProcessById(pi.Pid); }
            catch (ArgumentException) { return; }   // it has ended by itself
            using (p)
            {
                string path = Native.GetProcessPath(pi.Pid);
                string name = path.Length > 0 ? System.IO.Path.GetFileName(path) : p.ProcessName;
                if (path != pi.Path || !string.Equals(name, pi.Name, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(L.T("процесс уже завершился, его номер занял другой. Обновите список.", "it has already ended and another process has its number. Refresh the list."));
                // (Windows does not mark these two, but without lsass it restarts and without winlogon the user is signed out.)
                bool vital = new[] { "lsass.exe", "winlogon.exe" }.Any(n => string.Equals(path, System.IO.Path.Combine(Environment.SystemDirectory, n), StringComparison.OrdinalIgnoreCase));
                if (vital || Native.IsCritical(pi.Pid))
                    throw new InvalidOperationException(L.T("без этого процесса Windows перезагрузится или завершит сеанс.", "without it Windows restarts or signs the user out."));
                try { p.Kill(); }
                catch (InvalidOperationException) { return; }   // ended in between
                if (!p.WaitForExit(3000)) throw new InvalidOperationException(L.T("не завершился за 3 секунды.", "did not end within 3 seconds."));
            }
        }
    }
}
