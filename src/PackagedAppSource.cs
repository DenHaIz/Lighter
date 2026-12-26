using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using Microsoft.Win32;

namespace Lighter
{
    /// <summary>
    /// Startup tasks of packaged apps (MSIX / Microsoft Store: new Teams, WhatsApp, Spotify, Claude...).
    /// Task Manager and Settings › Startup list them next to the Run keys, but they live elsewhere:
    /// the task is declared in the package's AppxManifest.xml (windows.startupTask), and its on/off state is
    /// a per-user DWORD "State" in the user's classes hive (UsrClass.dat):
    /// Local Settings\…\AppModel\SystemAppData\&lt;PackageFamilyName&gt;\&lt;TaskId&gt;.
    /// State follows Windows.ApplicationModel.StartupTaskState: 0 off (by the app), 1 off by the user,
    /// 2 on, 3 off by policy, 4 on by policy. They cannot be deleted, only switched (or the app uninstalled).
    /// </summary>
    static class PackagedAppSource
    {
        const string AllUserStore = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore";
        const string Repository = @"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\PackageRepository\Packages";
        const string SystemAppData = @"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
        const string UserRepository = @"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

        public const int Disabled = 0, DisabledByUser = 1, Enabled = 2, DisabledByPolicy = 3, EnabledByPolicy = 4;

        class StartupTask
        {
            public string TaskId, Exe, DisplayName, Logo;
            public bool EnabledByDefault;
        }

        class Package
        {
            public string FullName, Family, Dir, Publisher;
            public List<StartupTask> Tasks;
        }

        public static List<AutorunItem> Load()
        {
            var list = new List<AutorunItem>();
            var cache = new Dictionary<string, Package>(StringComparer.OrdinalIgnoreCase);
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                foreach (var user in UserProfile.All())
                {
                    try { AddUser(list, hklm, user, cache); }
                    catch { } // a profile that cannot be read is skipped, like the Run keys
                }
            }
            return list;
        }

        static void AddUser(List<AutorunItem> list, RegistryKey hklm, UserProfile user, Dictionary<string, Package> cache)
        {
            // The user's own package list is in their classes hive (Repository\Packages); AppxAllUserStore in HKLM
            // is only a fallback: it is often stale (old versions, packages missing for some users).
            // Everything is read while the hive is open; the manifests are read after it is released.
            List<string> installed = null;
            Dictionary<string, int> states = null;
            try
            {
                using (var root = HiveRoot.OpenClasses(user, false))
                {
                    installed = UserPackages(root.Key);
                    states = ReadStates(root.Key);
                }
            }
            catch { } // hive busy or unreadable: AppxAllUserStore and the manifest defaults
            if (installed == null || installed.Count == 0) installed = StorePackages(hklm, user.Sid);

            var packages = new List<Package>();
            foreach (string fullName in Newest(installed))
            {
                Package p;
                if (!cache.TryGetValue(fullName, out p))
                {
                    try { p = ReadPackage(hklm, fullName); }
                    catch { p = null; }
                    cache[fullName] = p;
                }
                if (p != null && p.Tasks.Count > 0) packages.Add(p);
            }

            foreach (var p in packages)
                foreach (var t in p.Tasks)
                {
                    int state;
                    if (states == null || !states.TryGetValue(p.Family + "\\" + t.TaskId, out state))
                        state = t.EnabledByDefault ? Enabled : Disabled;
                    var it = new AutorunItem
                    {
                        Kind = SourceKind.Packaged,
                        Name = t.DisplayName,
                        Command = t.Exe,
                        ExePath = t.Exe,
                        SignPath = t.Exe,
                        User = user,
                        PackageFamily = p.Family,
                        PackageFullName = p.FullName,
                        PackagePublisher = p.Publisher,
                        TaskId = t.TaskId,
                        PackageState = state,
                        Enabled = state == Enabled || state == EnabledByPolicy,
                        CanToggle = state != DisabledByPolicy && state != EnabledByPolicy,
                        CanDelete = false,
                    };
                    it.FileExists = PathUtil.SafeExists(it.ExePath);
                    if (it.FileExists && t.Logo != null && !Native.HasIcon(it.ExePath)) it.LogoPath = t.Logo;
                    it.Publisher = PathUtil.GetPublisher(it.ExePath);
                    list.Add(it);
                }
        }

        static List<string> UserPackages(RegistryKey classes)
        {
            using (var k = classes.OpenSubKey(UserRepository))
                return k == null ? new List<string>() : k.GetSubKeyNames().ToList();
        }

        static List<string> StorePackages(RegistryKey hklm, string sid)
        {
            using (var k = hklm.OpenSubKey(AllUserStore + "\\" + sid))
                return k == null ? new List<string>() : k.GetSubKeyNames().ToList();
        }

        /// <summary>Package full names, only the newest version of each family.</summary>
        static IEnumerable<string> Newest(IEnumerable<string> fullNames)
        {
            var best = new Dictionary<string, Tuple<Version, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string fullName in fullNames)
            {
                // Name_Version_Architecture_ResourceId_PublisherId
                string[] parts = fullName.Split('_');
                if (parts.Length != 5) continue;
                Version v;
                if (!Version.TryParse(parts[1], out v)) continue;
                string family = parts[0] + "_" + parts[4];
                // Resource packages share the family with the main package: keep them apart.
                string key = family + "|" + parts[3];
                Tuple<Version, string> cur;
                if (!best.TryGetValue(key, out cur) || v > cur.Item1) best[key] = Tuple.Create(v, fullName);
            }
            return best.Values.Select(t => t.Item2).ToList();
        }

        static Package ReadPackage(RegistryKey hklm, string fullName)
        {
            string dir = null;
            using (var k = hklm.OpenSubKey(Repository + "\\" + fullName))
                if (k != null) dir = Convert.ToString(k.GetValue("Path"));
            if (string.IsNullOrEmpty(dir))
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps", fullName);
            string manifest = Path.Combine(dir, "AppxManifest.xml");
            var p = new Package
            {
                FullName = fullName,
                Family = fullName.Split('_')[0] + "_" + fullName.Split('_')[4],
                Dir = dir,
                Tasks = new List<StartupTask>(),
            };
            if (!File.Exists(manifest)) return p;
            string text = File.ReadAllText(manifest);
            // Most packages have no startup task: skip the XML parse for them.
            if (text.IndexOf("windows.startupTask", StringComparison.OrdinalIgnoreCase) < 0) return p;

            var doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(text);
            string packageName = fullName.Split('_')[0];
            var identity = doc.SelectSingleNode("//*[local-name()='Package']/*[local-name()='Identity']") as XmlElement;
            p.Publisher = identity != null ? CommonName(identity.GetAttribute("Publisher")) : "";
            Guid code;
            if (Guid.TryParse(p.Publisher, out code))
            {
                // The Store signs some packages with the developer's number: their name is in the manifest.
                var shown = doc.SelectSingleNode("//*[local-name()='Package']/*[local-name()='Properties']/*[local-name()='PublisherDisplayName']");
                string who = shown != null ? Resolve(shown.InnerText.Trim(), fullName, packageName) : null;
                if (!string.IsNullOrEmpty(who)) p.Publisher = who;
            }
            var props = doc.SelectSingleNode("//*[local-name()='Package']/*[local-name()='Properties']/*[local-name()='DisplayName']");
            string packageTitle = props != null ? Resolve(props.InnerText.Trim(), fullName, packageName) : null;

            foreach (XmlElement ext in doc.SelectNodes("//*[local-name()='Extension']"))
            {
                if (!string.Equals(ext.GetAttribute("Category"), "windows.startupTask", StringComparison.OrdinalIgnoreCase)) continue;
                var task = ext.SelectSingleNode("*[local-name()='StartupTask']") as XmlElement;
                if (task == null) continue;
                var app = Ancestor(ext, "Application");
                string exe = ext.GetAttribute("Executable");
                if (exe.Length == 0 && app != null) exe = app.GetAttribute("Executable");
                string name = Resolve(task.GetAttribute("DisplayName"), fullName, packageName);
                if (string.IsNullOrEmpty(name) && app != null)
                {
                    var ve = app.SelectSingleNode("*[local-name()='VisualElements']") as XmlElement;
                    if (ve != null) name = Resolve(ve.GetAttribute("DisplayName"), fullName, packageName);
                }
                if (string.IsNullOrEmpty(name)) name = packageTitle;
                if (string.IsNullOrEmpty(name)) name = packageName;
                p.Tasks.Add(new StartupTask
                {
                    TaskId = task.GetAttribute("TaskId"),
                    Exe = exe.Length > 0 ? Path.Combine(dir, exe) : "",
                    DisplayName = name,
                    Logo = Logo(dir, app),
                    EnabledByDefault = string.Equals(task.GetAttribute("Enabled"), "true", StringComparison.OrdinalIgnoreCase),
                });
            }
            p.Tasks.RemoveAll(t => string.IsNullOrEmpty(t.TaskId));
            return p;
        }

        /// <summary>The small picture of an application, in the size nearest to what the lists draw; null: none.</summary>
        static string Logo(string dir, XmlElement app)
        {
            var ve = app != null ? app.SelectSingleNode("*[local-name()='VisualElements']") as XmlElement : null;
            string rel = ve != null ? ve.GetAttribute("Square44x44Logo") : "";
            if (rel.Length == 0) return null;
            try
            {
                string whole = Path.Combine(dir, rel), stem = Path.GetFileNameWithoutExtension(whole), folder = Path.GetDirectoryName(whole);
                foreach (string end in new[] { ".targetsize-32_altform-unplated", ".targetsize-48_altform-unplated", ".targetsize-24_altform-unplated", ".targetsize-32", ".targetsize-48",
                                               ".targetsize-24", ".scale-100", ".scale-200", ".scale-150", ".scale-125", "" })
                {
                    string file = Path.Combine(folder, stem + end + ".png");
                    if (File.Exists(file)) return file;
                }
            }
            catch (ArgumentException) { }
            return null;
        }

        static XmlElement Ancestor(XmlNode n, string localName)
        {
            for (n = n.ParentNode; n != null; n = n.ParentNode)
                if (n.LocalName == localName) return n as XmlElement;
            return null;
        }

        /// <summary>"CN=Contoso, O=Contoso, C=US" → "Contoso".</summary>
        static string CommonName(string dn)
        {
            if (string.IsNullOrEmpty(dn)) return "";
            foreach (string part in SplitDn(dn))
            {
                string s = part.Trim();
                if (s.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)) return s.Substring(3).Trim('"', ' ');
            }
            return dn;
        }

        static IEnumerable<string> SplitDn(string dn)
        {
            var sb = new StringBuilder();
            bool quoted = false;
            foreach (char c in dn)
            {
                if (c == '"') quoted = !quoted;
                if (c == ',' && !quoted) { yield return sb.ToString(); sb.Clear(); }
                else sb.Append(c);
            }
            yield return sb.ToString();
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string source, StringBuilder outBuf, int cchOutBuf, IntPtr reserved);

        /// <summary>Plain text, or an "ms-resource:" reference looked up in the package's resources.</summary>
        static string Resolve(string s, string fullName, string packageName)
        {
            if (string.IsNullOrEmpty(s) || !s.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return s;
            string res = s.Substring("ms-resource:".Length);
            string uri;
            if (res.StartsWith("//", StringComparison.Ordinal)) uri = "ms-resource:" + res;
            else if (res.StartsWith("/", StringComparison.Ordinal)) uri = "ms-resource://" + packageName + res;
            else if (res.IndexOf('/') >= 0) uri = "ms-resource://" + packageName + "/" + res;
            else uri = "ms-resource://" + packageName + "/Resources/" + res;
            var sb = new StringBuilder(512);
            if (SHLoadIndirectString("@{" + fullName + "?" + uri + "}", sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0)
                return sb.ToString();
            // The same string is often in the package's own resource map under another path.
            if (res.IndexOf('/') < 0 && SHLoadIndirectString("@{" + fullName + "?ms-resource://" + packageName + "/" + res + "}", sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0)
                return sb.ToString();
            return null;
        }

        /// <summary>"Family\TaskId" → State, for every startup task the user's hive has a state for.</summary>
        static Dictionary<string, int> ReadStates(RegistryKey classes)
        {
            var states = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using (var root = classes.OpenSubKey(SystemAppData))
            {
                if (root == null) return states;
                foreach (string family in root.GetSubKeyNames())
                {
                    try
                    {
                        using (var fk = root.OpenSubKey(family))
                        {
                            if (fk == null) continue;
                            foreach (string task in fk.GetSubKeyNames())
                                using (var k = fk.OpenSubKey(task))
                                {
                                    object v = k != null ? k.GetValue("State") : null;
                                    if (v is int) states[family + "\\" + task] = (int)v;
                                }
                        }
                    }
                    catch { }
                }
            }
            return states;
        }

        /// <summary>Switches the task the way Task Manager does: on = 2, off = 1 (by the user).</summary>
        public static void SetEnabled(AutorunItem it, bool enabled)
        {
            if (it.PackageState == DisabledByPolicy || it.PackageState == EnabledByPolicy)
                throw new InvalidOperationException(L.T("Состояние задано групповой политикой.", "The state is set by Group Policy."));
            int state = enabled ? Enabled : DisabledByUser;
            using (var root = HiveRoot.OpenClasses(it.User, true))
            using (var k = root.Key.CreateSubKey(SystemAppData + "\\" + it.PackageFamily + "\\" + it.TaskId))
                k.SetValue("State", state, RegistryValueKind.DWord);
            it.PackageState = state;
            it.Enabled = enabled;
        }
    }
}
