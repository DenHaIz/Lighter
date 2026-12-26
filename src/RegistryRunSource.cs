using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace Lighter
{
    static class RegistryRunSource
    {
        class RunKey
        {
            public string Path;
            public string Approved;
            public string Label;
            public bool Wow32;
            public bool Once;

            public RunKey(string path, string approved, string label, bool wow32, bool once)
            {
                Path = path; Approved = approved; Label = label; Wow32 = wow32; Once = once;
            }
        }

        const string Cv = @"Software\Microsoft\Windows\CurrentVersion\";
        const string Cv32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\";

        static readonly RunKey[] MachineKeys =
        {
            new RunKey(Cv + "Run", "Run", @"HKLM\Run", false, false),
            new RunKey(Cv + "RunOnce", null, @"HKLM\RunOnce", false, true),
            new RunKey(Cv32 + "Run", "Run32", @"HKLM\Run", true, false),
            new RunKey(Cv32 + "RunOnce", null, @"HKLM\RunOnce", true, true),
            new RunKey(Cv + @"Policies\Explorer\Run", null, @"HKLM\Policies\Run", false, false),
        };

        const string OnceEx = @"\RunOnceEx\";

        static readonly RunKey[] UserKeys =
        {
            new RunKey(Cv + "Run", "Run", @"HKCU\Run", false, false),
            new RunKey(Cv + "RunOnce", null, @"HKCU\RunOnce", false, true),
            new RunKey(Cv + @"Policies\Explorer\Run", null, @"HKCU\Policies\Run", false, false),
        };

        /// <summary>HKLM plus the HKCU of every user profile on the PC (users that cannot be read are skipped).</summary>
        public static List<AutorunItem> Load() { return Load(null, null); }

        /// <param name="also">Asked of each user while the registry is open (that of someone signed out has to be copied for it).</param>
        /// <param name="read">The registry is not needed any more.</param>
        public static List<AutorunItem> Load(Action<RegistryKey, UserProfile> also, Action read)
        {
            var list = new List<AutorunItem>();
            var run = new List<AutorunItem>();
            using (var root = HiveRoot.Open(null, false))
            {
                AddKeys(run, root.Key, null, MachineKeys);
                AddOnceEx(run, root.Key, Cv, false);
                AddOnceEx(run, root.Key, Cv32, true);
                ExtraLocations.AddMachine(list, root.Key);
            }
            foreach (var user in UserProfile.All())
            {
                try
                {
                    // Only registry reads while a logged-off user's hive is loaded: file checks (which can hang
                    // on a dead network path) come after it is released, so the user can still log on.
                    using (var root = HiveRoot.Open(user, false))
                    {
                        if (also != null) also(root.Key, user);
                        AddKeys(run, root.Key, user, UserKeys);
                        ExtraLocations.AddUser(run, root.Key, user);
                    }
                }
                catch { }
            }
            if (read != null) read();
            foreach (var it in run)
            {
                it.FileExists = false;
                try
                {
                    // %LOCALAPPDATA% in another user's entry means that user's folder, not the administrator's.
                    string command = Expand(it);
                    // RunOnceEx may name a library: "file.dll|function|arguments", or "||program arguments".
                    if (it.RegPath.IndexOf(OnceEx, StringComparison.OrdinalIgnoreCase) >= 0) command = command.TrimStart('|').Split('|')[0];
                    it.ExePath = it.SignPath = PathUtil.ExtractExe(command);
                    it.FileExists = PathUtil.SafeExists(it.ExePath);
                    it.Publisher = PathUtil.GetPublisher(it.ExePath);
                }
                catch { } // a command nobody can read (anyone may write one) must not hide the others
            }
            list.InsertRange(0, run);
            return list;
        }

        /// <summary>The command with environment variables expanded for the entry's own user.</summary>
        public static string Expand(AutorunItem it)
        {
            return it.User != null ? it.User.ExpandPath(it.Command) : Environment.ExpandEnvironmentVariables(it.Command);
        }

        static void AddKeys(List<AutorunItem> list, RegistryKey root, UserProfile user, RunKey[] keys)
        {
            var disabled = new Dictionary<string, Dictionary<string, DateTime?>>();
            foreach (var rk in keys)
            {
                try { AddKey(list, root, user, rk, disabled); }
                catch { } // one locked key (GPO, malware) must not hide the others
            }
        }

        /// <summary>RunOnceEx: its values are in numbered sections, run once in their order.</summary>
        static void AddOnceEx(List<AutorunItem> list, RegistryKey root, string cv, bool wow32)
        {
            string path = cv + OnceEx.Trim('\\');
            try
            {
                using (var k = root.OpenSubKey(path))
                    if (k != null)
                        foreach (string section in k.GetSubKeyNames())
                            AddKey(list, root, null, new RunKey(path + "\\" + section, null, @"HKLM\RunOnceEx\" + section, wow32, true), null);
            }
            catch { }
        }

        static void AddKey(List<AutorunItem> list, RegistryKey root, UserProfile user, RunKey rk, Dictionary<string, Dictionary<string, DateTime?>> disabled)
        {
            using (var k = root.OpenSubKey(rk.Path))
            {
                if (k == null) return;
                Dictionary<string, DateTime?> off = null;
                if (rk.Approved != null && !disabled.TryGetValue(rk.Approved, out off))
                {
                    try { off = StartupApproved.ReadDisabled(root, rk.Approved); }
                    catch { off = new Dictionary<string, DateTime?>(); }
                    disabled[rk.Approved] = off;
                }
                foreach (string name in k.GetValueNames())
                {
                    // Windows starts the nameless value of the key too (in RunOnceEx it is the title of the section).
                    bool nameless = name.Length == 0;
                    if (nameless && (rk.Path.IndexOf(OnceEx, StringComparison.OrdinalIgnoreCase) >= 0 || string.IsNullOrWhiteSpace(Convert.ToString(k.GetValue(""))))) continue;
                    DateTime? since = null;
                    bool isOff = !nameless && off != null && off.TryGetValue(name, out since);
                    var it = new AutorunItem
                    {
                        Kind = SourceKind.Registry,
                        Name = nameless ? L.T("(без имени)", "(no name)") : name,
                        // Unexpanded: %VAR% belongs to the entry's user (see Expand).
                        Command = Convert.ToString(k.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames)) ?? "",
                        User = user,
                        RegPath = rk.Path,
                        ApprovedSub = nameless ? null : rk.Approved,
                        ApprovedName = name,
                        RegLabel = rk.Label,
                        Wow32 = rk.Wow32,
                        Once = rk.Once,
                        // Policies\Run has no switch in Windows: delete only.
                        CanToggle = rk.Approved != null && !nameless,
                        CanDelete = true,
                        Enabled = !isOff,
                        DisabledSince = since,
                    };
                    list.Add(it);
                }
            }
        }

        public static string Delete(AutorunItem it)
        {
            using (var root = HiveRoot.Open(it.User, true))
            {
                string backup;
                using (var k = root.Key.OpenSubKey(it.RegPath, true))
                {
                    if (k == null) throw new InvalidOperationException(L.T("Раздел реестра не найден.", "Registry key not found."));
                    object value = k.GetValue(it.ApprovedName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (value == null) throw new InvalidOperationException(L.T("Запись уже удалена.", "The entry has already been deleted."));
                    backup = Backup.SaveValue(it, root.Name + "\\" + it.RegPath, it.ApprovedName, value, k.GetValueKind(it.ApprovedName));
                    try { k.DeleteValue(it.ApprovedName); }
                    catch { Backup.Discard(backup); throw; }
                }
                // (The entry is gone by now, whether or not Windows lets go of its switch.)
                try { if (it.ApprovedSub != null) StartupApproved.Remove(root.Key, it.ApprovedSub, it.ApprovedName); }
                catch (Exception ex) { if (!(ex is UnauthorizedAccessException || ex is System.IO.IOException || ex is System.Security.SecurityException)) throw; }
                return backup;
            }
        }
    }
}
