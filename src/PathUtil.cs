using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Lighter
{
    static class PathUtil
    {
        static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        static readonly Dictionary<string, string> publishers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Generic launchers: a process running one of these says nothing about which autorun started it.
        static readonly HashSet<string> hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "svchost.exe", "rundll32.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe",
            "cscript.exe", "mshta.exe", "conhost.exe", "explorer.exe", "dllhost.exe", "taskhostw.exe"
        };

        /// <summary>Forgets cached file versions (a refresh should see updated programs).</summary>
        public static void Reset()
        {
            lock (publishers) publishers.Clear();
            lock (far) far.Clear();
        }

        // A server that does not answer costs seconds for each question: it is asked about a file once in a reading.
        static readonly Dictionary<string, bool> far = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Extracts the executable path from a command line (quotes, spaces, env vars, NT prefixes). A bare name
        /// is looked up in workDir (a task's working folder) first, then in System32, Windows and PATH.
        /// </summary>
        public static string ExtractExe(string command, string workDir = null)
        {
            if (string.IsNullOrWhiteSpace(command)) return "";
            string s = Environment.ExpandEnvironmentVariables(command.Trim());
            if (s.StartsWith(@"\??\")) s = s.Substring(4);
            while (s.StartsWith("\"\"")) s = s.Substring(1);   // some installers write ""C:\...
            if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = WinDir + s.Substring(11);
            else if (s.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase)) s = WinDir.TrimEnd('\\') + "\\" + s;   // (joined by hand: quotes in it make Path.Combine throw)

            string exe = null;
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                exe = end > 0 ? s.Substring(1, end - 1) : s.Substring(1);
            }
            else
            {
                // Unquoted paths may contain spaces: grow the candidate word by word until it names a file.
                int idx = -1;
                while (true)
                {
                    idx = s.IndexOf(' ', idx + 1);
                    string cand = idx < 0 ? s : s.Substring(0, idx);
                    if (SafeExists(cand)) { exe = cand; break; }
                    if (SafeExists(cand + ".exe")) { exe = cand + ".exe"; break; }
                    if (cand.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { exe = cand; break; }
                    if (idx < 0) break;
                }
                if (exe == null)
                {
                    int sp = s.IndexOf(' ');
                    exe = sp > 0 ? s.Substring(0, sp) : s;
                }
            }
            return Resolve(exe.Trim().TrimEnd(','), workDir);
        }

        static string Resolve(string exe, string workDir)
        {
            if (exe.Length == 0) return exe;
            try
            {
                if (Path.IsPathRooted(exe)) return exe;
                string name = Path.HasExtension(exe) ? exe : exe + ".exe";
                var dirs = new List<string>();
                if (!string.IsNullOrEmpty(workDir)) dirs.Add(workDir);
                dirs.Add(Environment.SystemDirectory);
                dirs.Add(WinDir);
                string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
                dirs.AddRange(pathVar.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries));
                foreach (string d in dirs)
                {
                    string cand = Path.Combine(Environment.ExpandEnvironmentVariables(d.Trim()), name);
                    if (File.Exists(cand)) return cand;
                }
            }
            catch { }
            return exe;
        }

        public static bool SafeExists(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            bool there, server = path.StartsWith(@"\\", StringComparison.Ordinal);
            if (server) lock (far) if (far.TryGetValue(path, out there)) return there;
            try { there = File.Exists(path); }
            catch { there = false; }
            if (server) lock (far) far[path] = there;
            return there;
        }

        public static string GetPublisher(string path)
        {
            if (!SafeExists(path)) return "";
            lock (publishers)
            {
                string cached;
                if (publishers.TryGetValue(path, out cached)) return cached;
            }
            string result = "";
            try { result = (FileVersionInfo.GetVersionInfo(path).CompanyName ?? "").Trim(); }
            catch { }
            lock (publishers) publishers[path] = result;
            return result;
        }

        // Programs that run another file given on their command line, including Windows tools that malware
        // likes to start its payload with (they are signed by Microsoft, the payload is not).
        static readonly HashSet<string> launchers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "rundll32.exe", "regsvr32.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe",
            "mshta.exe", "msiexec.exe", "conhost.exe", "explorer.exe", "dllhost.exe",
            "forfiles.exe", "pcalua.exe", "msbuild.exe", "installutil.exe", "regasm.exe", "regsvcs.exe", "cmstp.exe",
            "bitsadmin.exe", "certutil.exe", "hh.exe", "odbcconf.exe", "msdt.exe", "schtasks.exe", "reg.exe",
            "wsl.exe", "bash.exe",
        };

        public static bool IsLauncher(string path)
        {
            try { return !string.IsNullOrEmpty(path) && launchers.Contains(Path.GetFileName(path)); }
            catch { return false; }
        }

        /// <summary>
        /// The file a launcher runs, from its arguments ("rundll32.exe C:\x\y.dll,Entry" gives y.dll; bare file
        /// names are looked up in System32), or null. A file outside Windows wins over a Windows one:
        /// "rundll32 url.dll,FileProtocolHandler C:\x\evil.exe" runs evil.exe, not url.dll.
        /// outside: the arguments also point outside Windows at something that is not a file here
        /// (a URL, a missing path), or it is one launcher starting another, or the command itself stands in the
        /// arguments (powershell -enc …, cmd /c net.exe …): the Windows file found says little.
        /// </summary>
        public static string FileInArgs(string command, out bool outside)
        {
            outside = false;
            if (string.IsNullOrEmpty(command)) return null;
            string s = Environment.ExpandEnvironmentVariables(command.Trim());
            int i;
            // skip the program itself
            if (s.StartsWith("\"")) { int e = s.IndexOf('"', 1); i = e < 0 ? s.Length : e + 1; }
            else { int e = s.IndexOf(' '); i = e < 0 ? s.Length : e; }
            string self = s.Substring(0, i).Trim('"', ' ');
            self = self.Substring(self.LastIndexOf('\\') + 1).ToLowerInvariant();
            if (self.EndsWith(".exe")) self = self.Substring(0, self.Length - 4);
            bool ps = self == "powershell" || self == "pwsh", shell = ps || self == "cmd" || self == "conhost";
            var tokens = new List<string>();
            while (i < s.Length)
            {
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                if (i >= s.Length) break;
                int start = i;
                if (s[i] == '"')
                {
                    int e = s.IndexOf('"', i + 1);
                    if (e < 0) e = s.Length;
                    tokens.Add(s.Substring(i + 1, e - i - 1));
                    i = e + 1;
                }
                else
                {
                    while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
                    tokens.Add(s.Substring(start, i - start));
                }
            }
            string windowsFile = null;
            foreach (string raw in tokens)
            {
                string t = raw;
                if (ps && t.Length > 1 && (t[0] == '-' || t[0] == '/') && IsCommandSwitch(t.Substring(1))) { outside = true; continue; }
                if (t.IndexOf("://", StringComparison.Ordinal) > 0) { outside = true; continue; }   // regsvr32 /i:http://…, mshta http://…
                int colon = t.IndexOf(':');
                if (t.StartsWith("/") && colon > 0) t = t.Substring(colon + 1);   // regsvr32 /i:file
                int comma = t.IndexOf(',');
                if (comma > 0) t = t.Substring(0, comma);                          // rundll32 file.dll,Entry
                t = t.Trim('"', ' ');
                if (t.Length < 4 || t.StartsWith("-") || t.StartsWith("/")) continue;
                try
                {
                    if (Path.IsPathRooted(t))
                    {
                        bool inWindows = IsUnderWindows(t);
                        if (SafeExists(t))
                        {
                            if (!inWindows) return t;
                            if (windowsFile == null) windowsFile = t;
                            if (Starts(t, shell)) outside = true;
                        }
                        else if (!inWindows && t.IndexOf('\\') >= 0) outside = true;
                        continue;
                    }
                    bool named = Path.GetExtension(t).Length > 1;
                    string sys = Path.Combine(Environment.SystemDirectory, named ? t : t + ".exe");
                    if (!named && !IsLauncher(sys) || !SafeExists(sys)) continue;
                    if (windowsFile == null) windowsFile = sys;
                    if (Starts(sys, shell)) outside = true;
                }
                catch { }
            }
            return windowsFile;
        }

        /// <summary>A program of Windows whose own arguments decide what happens.</summary>
        static bool Starts(string file, bool byShell)
        {
            return IsLauncher(file) || byShell && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>PowerShell takes any beginning of the words -EncodedCommand (and -ec) and -Command.</summary>
        static bool IsCommandSwitch(string s)
        {
            return s.Equals("ec", StringComparison.OrdinalIgnoreCase) || "encodedcommand".StartsWith(s, StringComparison.OrdinalIgnoreCase)
                || "command".StartsWith(s, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The same name in System32, or the name as it is when it cannot be a file's.</summary>
        public static string InSystem(string name)
        {
            try { return Path.IsPathRooted(name) ? name : Path.Combine(Environment.SystemDirectory, name); }
            catch { return name; }
        }

        static bool IsUnderWindows(string path)
        {
            return path.StartsWith(WinDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsHost(string path)
        {
            try { return hosts.Contains(Path.GetFileName(path)); }
            catch { return false; }
        }

        /// <summary>Wraps a path in quotes when it contains spaces.</summary>
        public static string Quote(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith("\"") || path.IndexOf(' ') < 0) return path ?? "";
            return "\"" + path + "\"";
        }
    }
}
