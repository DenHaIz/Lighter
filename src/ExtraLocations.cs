using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Lighter
{
    /// <summary>
    /// Places where programs start that Task Manager does not show, and where malware likes to hide:
    /// Winlogon Shell/Userinit, Image File Execution Options "Debugger" (hijacks a program's start), SilentProcessExit,
    /// Active Setup, BootExecute, AppInit_DLLs, a user's Load/Run values and logon script. Windows defaults are marked as system (hidden by the
    /// "Third-party" filter); anything else is always shown, whoever signed it.
    /// </summary>
    static class ExtraLocations
    {
        const string Winlogon = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
        const string Ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
        const string Ifeo32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
        const string ActiveSetup = @"SOFTWARE\Microsoft\Active Setup\Installed Components";
        const string ActiveSetup32 = @"SOFTWARE\WOW6432Node\Microsoft\Active Setup\Installed Components";
        const string SessionManager = @"SYSTEM\CurrentControlSet\Control\Session Manager";
        const string Windows = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows";
        const string Windows32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Windows";

        const string SilentExit = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SilentProcessExit";

        const string DefaultShell = "explorer.exe";
        const string DefaultBoot = "autocheck autochk *";
        static readonly string DefaultUserinit = Path.Combine(Environment.SystemDirectory, "userinit.exe") + ",";

        public static void AddMachine(List<AutorunItem> list, RegistryKey root)
        {
            Try(() =>
            {
                using (var k = root.OpenSubKey(Winlogon))
                    if (k != null)
                    {
                        AddWinlogon(list, k, "Shell", DefaultShell);
                        AddWinlogon(list, k, "Userinit", DefaultUserinit);
                    }
            });
            Try(() => AddIfeo(list, root, Ifeo, false));
            Try(() => AddIfeo(list, root, Ifeo32, true));
            Try(() => AddSilentExit(list, root));
            Try(() => AddActiveSetup(list, root, ActiveSetup, false));
            Try(() => AddActiveSetup(list, root, ActiveSetup32, true));
            Try(() => AddBootExecute(list, root));
            Try(() => AddAppInit(list, root, Windows, false));
            Try(() => AddAppInit(list, root, Windows32, true));
        }

        /// <summary>
        /// A user's own places: Shell (replaces Explorer for that user), the old Load and Run values, the logon script.
        /// Only the registry is read here (the hive of a user who is not signed in is open): the caller looks at the files.
        /// </summary>
        public static void AddUser(List<AutorunItem> list, RegistryKey root, UserProfile user)
        {
            const string nt = @"Software\Microsoft\Windows NT\CurrentVersion\";
            Try(() => AddUserValue(list, root, user, Special.Winlogon, nt + "Winlogon", "Shell", "Winlogon Shell", @"HKCU\Winlogon\Shell"));
            Try(() => AddUserValue(list, root, user, Special.UserLoad, nt + "Windows", "Load", "Windows Load", @"HKCU\Windows\Load"));
            Try(() => AddUserValue(list, root, user, Special.UserLoad, nt + "Windows", "Run", "Windows Run", @"HKCU\Windows\Run"));
            Try(() => AddUserValue(list, root, user, Special.LogonScript, "Environment", "UserInitMprLogonScript", "UserInitMprLogonScript", @"HKCU\Environment"));
        }

        static void AddUserValue(List<AutorunItem> list, RegistryKey root, UserProfile user, Special special, string path, string value, string name, string label)
        {
            using (var k = root.OpenSubKey(path))
            {
                string cmd = k == null ? "" : (Convert.ToString(k.GetValue(value, "", RegistryValueOptions.DoNotExpandEnvironmentNames)) ?? "").Trim();
                if (cmd.Length == 0) return;
                list.Add(new AutorunItem
                {
                    Kind = SourceKind.Registry, Special = special, Name = name, Command = cmd, RegPath = path, ApprovedName = value,
                    RegLabel = label, User = user, CanDelete = true, AlwaysShow = true,
                });
            }
        }

        static void Try(Action a)
        {
            try { a(); }
            catch { }
        }

        static AutorunItem Item(Special special, string name, string command, string regPath, string valueName, string label, bool wow32)
        {
            var it = new AutorunItem
            {
                Kind = SourceKind.Registry,
                Special = special,
                Name = name,
                Command = command,
                RegPath = regPath,
                ApprovedName = valueName,
                RegLabel = label,
                Wow32 = wow32,
                CanDelete = true,
            };
            it.ExePath = it.SignPath = PathUtil.ExtractExe(command);
            it.FileExists = it.ExePath.Length == 0 || PathUtil.SafeExists(it.ExePath);
            it.Publisher = PathUtil.GetPublisher(it.ExePath);
            return it;
        }

        static bool SameCommand(string a, string b)
        {
            return string.Equals(Environment.ExpandEnvironmentVariables(a ?? "").Trim().TrimEnd(','),
                Environment.ExpandEnvironmentVariables(b ?? "").Trim().TrimEnd(','), StringComparison.OrdinalIgnoreCase);
        }

        static void AddWinlogon(List<AutorunItem> list, RegistryKey k, string value, string def)
        {
            string cmd = Convert.ToString(k.GetValue(value, "", RegistryValueOptions.DoNotExpandEnvironmentNames)).Trim();
            var it = Item(Special.Winlogon, "Winlogon " + value, cmd, Winlogon, value, @"HKLM\Winlogon\" + value, false);
            bool isDefault = (SameCommand(cmd, def) || (value == "Userinit" && SameCommand(cmd, "userinit.exe")));
            if (isDefault)
            {
                it.IsSystem = true;
                it.CanDelete = false;
            }
            else
            {
                it.AlwaysShow = true;
                // The machine-wide value cannot go: it is put back to the Windows default instead.
                it.ResetToDefault = true;
                it.DefaultValue = def;
                // Userinit is a list: what matters is whatever was added next to userinit.exe.
                string extra = cmd.Split(',').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0 && !SameCommand(x, DefaultUserinit) && !SameCommand(x, "userinit.exe"));
                if (value == "Userinit" && extra != null)
                {
                    it.ExePath = it.SignPath = PathUtil.ExtractExe(extra);
                    it.FileExists = PathUtil.SafeExists(it.ExePath);
                    it.Publisher = PathUtil.GetPublisher(it.ExePath);
                }
            }
            list.Add(it);
        }

        static void AddIfeo(List<AutorunItem> list, RegistryKey root, string path, bool wow32)
        {
            using (var k = root.OpenSubKey(path))
            {
                if (k == null) return;
                foreach (string exe in k.GetSubKeyNames())
                {
                    try
                    {
                        using (var sub = k.OpenSubKey(exe))
                        {
                            AddFiltered(list, sub, exe, path + "\\" + exe, wow32);
                            string dbg = sub == null ? null : sub.GetValue("Debugger") as string;
                            if (string.IsNullOrEmpty(dbg)) continue;
                            // IFEO is shared between the 64- and 32-bit views on current Windows: the same value
                            // shows up under WOW6432Node too.
                            if (wow32 && list.Any(x => x.Special == Special.Ifeo && !x.Wow32
                                    && string.Equals(x.Name, exe, StringComparison.OrdinalIgnoreCase) && x.Command == dbg))
                                continue;
                            var it = Item(Special.Ifeo, exe, dbg, path + "\\" + exe, "Debugger", "IFEO\\" + exe + " (Debugger)", wow32);
                            it.AlwaysShow = true;
                            list.Add(it);
                        }
                    }
                    catch { } // a subkey locked by security software must not hide the rest
                }
            }
        }

        /// <summary>"UseFilter": a debugger for the program only when it starts from a given folder, in a numbered subkey.</summary>
        static void AddFiltered(List<AutorunItem> list, RegistryKey exeKey, string exe, string path, bool wow32)
        {
            if (exeKey == null || ToInt(exeKey.GetValue("UseFilter"), 0) == 0) return;
            foreach (string id in exeKey.GetSubKeyNames())
                using (var sub = exeKey.OpenSubKey(id))
                {
                    string dbg = sub == null ? null : sub.GetValue("Debugger") as string;
                    if (string.IsNullOrEmpty(dbg)) continue;
                    if (wow32 && list.Any(x => x.Special == Special.Ifeo && !x.Wow32 && x.Command == dbg && x.RegPath.EndsWith("\\" + exe + "\\" + id, StringComparison.OrdinalIgnoreCase))) continue;
                    var it = Item(Special.Ifeo, exe, dbg, path + "\\" + id, "Debugger", "IFEO\\" + exe + "\\" + id + " (Debugger)", wow32);
                    it.AlwaysShow = true;
                    list.Add(it);
                }
        }

        /// <summary>SilentProcessExit: a program started whenever another one closes.</summary>
        static void AddSilentExit(List<AutorunItem> list, RegistryKey root)
        {
            using (var k = root.OpenSubKey(SilentExit))
            {
                if (k == null) return;
                foreach (string exe in k.GetSubKeyNames())
                    using (var sub = k.OpenSubKey(exe))
                    {
                        string run = sub == null ? null : sub.GetValue("MonitorProcess") as string;
                        if (string.IsNullOrEmpty(run)) continue;
                        var it = Item(Special.Ifeo, exe, run, SilentExit + "\\" + exe, "MonitorProcess", "SilentProcessExit\\" + exe, false);
                        it.AlwaysShow = true;
                        list.Add(it);
                    }
            }
        }

        static void AddActiveSetup(List<AutorunItem> list, RegistryKey root, string path, bool wow32)
        {
            using (var k = root.OpenSubKey(path))
            {
                if (k == null) return;
                foreach (string id in k.GetSubKeyNames())
                {
                    try { AddActiveSetupEntry(list, k, id, path, wow32); }
                    catch { } // one unreadable component must not hide the rest
                }
            }
        }

        static int ToInt(object v, int fallback)
        {
            if (v is int) return (int)v;
            int n;
            return v != null && int.TryParse(Convert.ToString(v).Trim(), out n) ? n : fallback;
        }

        static void AddActiveSetupEntry(List<AutorunItem> list, RegistryKey k, string id, string path, bool wow32)
        {
            using (var sub = k.OpenSubKey(id))
            {
                if (sub == null) return;
                string stub = sub.GetValue("StubPath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if (string.IsNullOrEmpty(stub)) return;
                string name = sub.GetValue("") as string;
                if (string.IsNullOrEmpty(name) || name.StartsWith("@")) name = id;
                var it = Item(Special.ActiveSetup, name, stub, path + "\\" + id, "StubPath", "Active Setup\\" + id, wow32);
                // ShellComponent: Active Setup calls this DLL with StubPath as its argument.
                string shell = sub.GetValue("ShellComponent") as string;
                if (!string.IsNullOrEmpty(shell))
                {
                    string dll = Environment.ExpandEnvironmentVariables(shell);
                    if (!Path.IsPathRooted(dll)) dll = Path.Combine(wow32 ? Environment.GetFolderPath(Environment.SpecialFolder.SystemX86) : Environment.SystemDirectory, dll);
                    it.ExePath = it.SignPath = dll;
                    it.FileExists = PathUtil.SafeExists(dll);
                    it.Publisher = PathUtil.GetPublisher(dll);
                    it.Command = dll + " " + stub;
                }
                object installed = sub.GetValue("IsInstalled");
                it.Enabled = ToInt(installed, 1) != 0;
                it.CanToggle = true;
                list.Add(it);
            }
        }

        static void AddBootExecute(List<AutorunItem> list, RegistryKey root)
        {
            using (var k = root.OpenSubKey(SessionManager))
            {
                var lines = k == null ? null : k.GetValue("BootExecute") as string[];
                if (lines == null) return;
                foreach (string line in lines.Where(x => !string.IsNullOrWhiteSpace(x)))
                {
                    // "autocheck autochk *": a native program from System32 with its arguments.
                    string[] words = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    string prog = words.Length > 1 && words[0].Equals("autocheck", StringComparison.OrdinalIgnoreCase) ? words[1] : words[0];
                    var it = Item(Special.BootExecute, prog, line.Trim(), SessionManager, "BootExecute", "BootExecute", false);
                    string exe = PathUtil.InSystem(prog.LastIndexOf('.') > 0 ? prog : prog + ".exe");
                    it.ExePath = it.SignPath = exe;
                    it.FileExists = PathUtil.SafeExists(exe);
                    it.Publisher = PathUtil.GetPublisher(exe);
                    // Windows itself writes "autocheck autochk *", sometimes with switches (/q /v ...).
                    string norm = line.Trim();
                    if (norm.StartsWith("autocheck autochk ", StringComparison.OrdinalIgnoreCase) && norm.EndsWith("*")
                        && norm.Substring(18, norm.Length - 19).Split(' ').All(x => x.Length == 0 || x.StartsWith("/")))
                    {
                        it.IsSystem = true;
                        it.CanDelete = false;
                    }
                    else it.AlwaysShow = true;
                    list.Add(it);
                }
            }
        }

        static void AddAppInit(List<AutorunItem> list, RegistryKey root, string path, bool wow32)
        {
            using (var k = root.OpenSubKey(path))
            {
                string dlls = k == null ? null : k.GetValue("AppInit_DLLs") as string;
                if (string.IsNullOrWhiteSpace(dlls)) return;
                var it = Item(Special.AppInit, "AppInit_DLLs", dlls.Trim(), path, "AppInit_DLLs", "AppInit_DLLs", wow32);
                string first = dlls.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                it.ExePath = it.SignPath = PathUtil.ExtractExe(first);
                it.FileExists = PathUtil.SafeExists(it.ExePath);
                it.Publisher = PathUtil.GetPublisher(it.ExePath);
                it.Enabled = ToInt(k.GetValue("LoadAppInit_DLLs"), 0) == 1;
                it.CanToggle = true;
                it.AlwaysShow = true;
                list.Add(it);
            }
        }

        // ----- actions -----

        /// <summary>Active Setup: IsInstalled 1/0. AppInit_DLLs: LoadAppInit_DLLs 1/0.</summary>
        public static void SetEnabled(AutorunItem it, bool enabled)
        {
            if (it.Special != Special.ActiveSetup && it.Special != Special.AppInit)
                throw new InvalidOperationException(L.T("Эту запись нельзя отключить, только удалить.", "This entry cannot be disabled, only deleted."));
            using (var root = HiveRoot.Open(it.User, true))
            using (var k = root.Key.OpenSubKey(it.RegPath, true))
            {
                if (k == null) throw new InvalidOperationException(L.T("Раздел реестра не найден.", "Registry key not found."));
                k.SetValue(it.Special == Special.ActiveSetup ? "IsInstalled" : "LoadAppInit_DLLs", enabled ? 1 : 0, RegistryValueKind.DWord);
            }
            it.Enabled = enabled;
        }

        /// <summary>Removes the entry after a .reg backup of the value as it was; returns the backup path.</summary>
        public static string Delete(AutorunItem it)
        {
            using (var root = HiveRoot.Open(it.User, true))
            using (var k = root.Key.OpenSubKey(it.RegPath, true))
            {
                if (k == null) throw new InvalidOperationException(L.T("Раздел реестра не найден.", "Registry key not found."));
                object value = k.GetValue(it.ApprovedName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (value == null) throw new InvalidOperationException(L.T("Запись уже удалена.", "The entry has already been deleted."));
                string backup = Backup.SaveValue(it, root.Name + "\\" + it.RegPath, it.ApprovedName, value, k.GetValueKind(it.ApprovedName));
                try
                {
                    switch (it.Special)
                    {
                        case Special.Winlogon:
                            if (it.ResetToDefault) k.SetValue(it.ApprovedName, it.DefaultValue, RegistryValueKind.String);
                            else k.DeleteValue(it.ApprovedName);
                            break;
                        case Special.BootExecute:
                            var lines = ((string[])value).Where(x => !string.Equals(x.Trim(), it.Command, StringComparison.OrdinalIgnoreCase)).ToArray();
                            k.SetValue(it.ApprovedName, lines, RegistryValueKind.MultiString);
                            break;
                        case Special.AppInit:
                            k.SetValue(it.ApprovedName, "", RegistryValueKind.String);
                            break;
                        default:
                            k.DeleteValue(it.ApprovedName);
                            break;
                    }
                }
                catch { Backup.Discard(backup); throw; }
                return backup;
            }
        }
    }
}
