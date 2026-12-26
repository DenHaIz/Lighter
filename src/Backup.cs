using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Lighter
{
    enum BackupType { Registry, Task, File }

    /// <summary>One saved copy: what it was, whose, and where it goes back to.</summary>
    class BackupEntry : IRowInfo
    {
        public BackupType Type;
        public string Path, Name = "", UserSid = "", UserName = "";
        /// <summary>Registry: the full key; task: its path in the Scheduler; file: where it lay ("" for an old copy that does not say).</summary>
        public string From = "";
        /// <summary>StartupApproved subkey of the entry ("" when Windows had no switch for it).</summary>
        public string Approved = "";
        public bool WasEnabled = true;
        public DateTime When;
        /// <summary>What the entry ran, for the list.</summary>
        public string Command = "";

        public RowKind RowKind { get { return RowKind.Normal; } }
        public int Dot { get { return 0; } }
        public string Sign { get { return Type == BackupType.Registry ? "@sliders" : Type == BackupType.Task ? "@clock" : "@file"; } }

        public string TypeText
        {
            get
            {
                return Type == BackupType.Registry ? L.T("Запись реестра", "Registry entry")
                    : Type == BackupType.Task ? L.T("Задание планировщика", "Scheduled task") : L.T("Файл из папки автозагрузки", "Startup folder file");
            }
        }

        public string Owner { get { return UserName.Length > 0 ? UserName : L.T("Для всех", "Everyone"); } }
    }

    /// <summary>
    /// Copies of everything Lighter deletes, in %ProgramData%\Lighter\Backup: one place for the whole PC,
    /// readable only by administrators. Not %LOCALAPPDATA%: Lighter runs elevated, and with Windows 11
    /// Administrator protection the elevated profile is a hidden account of its own, so copies kept there
    /// could not be found from the user's desktop.
    /// Next to each copy lies "&lt;copy&gt;.info": what it was and where it goes back to.
    /// </summary>
    static class Backup
    {
        public static readonly string Root = Settings.Dev
            ? Path.Combine(Path.GetTempPath(), "Lighter.dev")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Lighter");
        public static readonly string Dir = Path.Combine(Root, "Backup");

        const string Info = ".info";

        // ---------- the folder ----------

        /// <summary>
        /// Creates the folders (administrators and SYSTEM only). Any user may create folders in %ProgramData%: one that
        /// was there first, and is not an administrator's, is set aside — its owner could change the copies, and a
        /// restored copy is written with administrator rights.
        /// </summary>
        public static void EnsureDir()
        {
            if (Settings.Dev && !UserShell.IsElevated) { Directory.CreateDirectory(Dir); return; }
            Secure(Root);
            Secure(Dir);
        }

        static void Secure(string dir)
        {
            var at = new DirectoryInfo(dir);
            if (at.Exists)
            {
                bool link = (at.Attributes & FileAttributes.ReparsePoint) != 0;
                if (!link && Trusted(at.GetAccessControl(AccessControlSections.Owner)))
                {
                    if (!Closed(at)) at.SetAccessControl(Rules());
                    return;
                }
                if (link) Directory.Delete(dir);   // the link itself, not what it points at
                else Directory.Move(dir, dir + ".untrusted-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
            }
            Directory.CreateDirectory(dir, Rules());
            if (!Trusted(Directory.GetAccessControl(dir, AccessControlSections.Owner)))
                throw new UnauthorizedAccessException(L.T("Папку копий создал другой пользователь: ", "Another user created the backup folder: ") + dir);
        }

        static DirectorySecurity Rules()
        {
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                    inherit, PropagationFlags.None, AccessControlType.Allow));
            return sec;
        }

        /// <summary>Owned by the administrators, the system or the administrator Lighter runs as.</summary>
        static bool Trusted(FileSystemSecurity sec)
        {
            var owner = (SecurityIdentifier)sec.GetOwner(typeof(SecurityIdentifier));
            return owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || owner.IsWellKnown(WellKnownSidType.LocalSystemSid)
                || owner.Equals(WindowsIdentity.GetCurrent().User);
        }

        /// <summary>Nobody but administrators and the system may write there (reading may have been granted by Explorer's "Continue").</summary>
        static bool Closed(DirectoryInfo at)
        {
            const FileSystemRights Change = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
                | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes;
            foreach (FileSystemAccessRule r in at.GetAccessControl(AccessControlSections.Access).GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                var who = (SecurityIdentifier)r.IdentityReference;
                if (who.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || who.IsWellKnown(WellKnownSidType.LocalSystemSid) || who.Equals(WindowsIdentity.GetCurrent().User)) continue;
                if (r.AccessControlType == AccessControlType.Allow && ((int)r.FileSystemRights & (int)Change | (int)r.FileSystemRights & 0x50000000 /* GENERIC_ALL, GENERIC_WRITE */) != 0) return false;
            }
            return true;
        }

        // ---------- saving ----------

        /// <summary>
        /// A new file name: time, whose entry (two users often have entries of the same name) and the name.
        /// A counter keeps several deletions within one second apart.
        /// </summary>
        static string NewPath(string name, string ext, UserProfile user)
        {
            EnsureDir();
            string stem = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "_" + (user != null ? user.Name + "_" : "") + name;
            var bad = Path.GetInvalidFileNameChars();
            stem = new string(stem.Select(c => bad.Contains(c) ? '_' : c).ToArray());
            if (stem.Length > 150) stem = stem.Substring(0, 150);
            string path = Path.Combine(Dir, stem + ext);
            for (int n = 2; File.Exists(path); n++) path = Path.Combine(Dir, stem + "_" + n + ext);
            return path;
        }

        static void WriteNew(string path, string text)
        {
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            using (var w = new StreamWriter(fs, Encoding.Unicode))
                w.Write(text);
        }

        static void WriteInfo(string copy, BackupType type, AutorunItem it, string from)
        {
            var sb = new StringBuilder();
            Action<string, string> line = (k, v) => sb.Append(k).Append('=').Append((v ?? "").Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n")).Append("\r\n");
            line("type", type.ToString());
            line("name", it.Name);
            line("sid", it.User != null ? it.User.Sid : "");
            line("user", it.User != null ? it.User.Name : type == BackupType.Task ? it.RunAs : "");
            line("from", from);
            line("approved", it.ApprovedSub);
            line("enabled", it.Enabled ? "1" : "0");
            line("command", it.Command);
            line("when", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            WriteNew(copy + Info, sb.ToString());
        }

        /// <summary>A task's definition, before the task is deleted.</summary>
        public static string SaveTask(AutorunItem it, string xml)
        {
            string path = NewPath(it.Name, ".xml", null);
            WriteNew(path, xml);
            WriteInfo(path, BackupType.Task, it, it.TaskPath);
            return path;
        }

        /// <summary>A file of a startup folder: moved here instead of being deleted.</summary>
        public static string MoveFile(AutorunItem it)
        {
            string dest = NewPath(Path.GetFileNameWithoutExtension(it.FilePath), Path.GetExtension(it.FilePath), it.User);
            WriteInfo(dest, BackupType.File, it, it.FilePath);
            try { File.Move(it.FilePath, dest); }
            catch { File.Delete(dest + Info); throw; }
            return dest;
        }

        /// <summary>
        /// Writes one registry value as a .reg file that can also be double-clicked to restore it. A user's entry is
        /// written under HKEY_USERS\&lt;SID&gt;, which exists only while that user is logged on: the file says so
        /// (Lighter itself restores it at any time).
        /// </summary>
        public static string SaveValue(AutorunItem it, string keyFullName, string valueName, object value, RegistryValueKind kind)
        {
            var sb = new StringBuilder();
            // A line break in a name cannot be written in a .reg file, and what follows it would be read as lines of their own:
            // without the first line regedit refuses such a file. Lighter reads it all the same.
            sb.Append(valueName.Any(char.IsControl) ? "; Lighter\r\n\r\n" : "Windows Registry Editor Version 5.00\r\n\r\n");
            if (it.User != null)
                sb.Append("; ").Append(it.User.Name).Append(" (").Append(it.User.Sid).Append("): ")
                  .Append(L.T("восстанавливать, пока этот пользователь в системе.", "restore while this user is logged on."))
                  .Append("\r\n\r\n");
            sb.Append("[").Append(keyFullName).Append("]\r\n");
            sb.Append(valueName.Length == 0 ? "@" : RegQuote(valueName)).Append('=');
            switch (kind)
            {
                case RegistryValueKind.String:
                    // A line break inside quotes breaks the .reg line: written as bytes then.
                    if (((string)value).Any(char.IsControl)) sb.Append("hex(1):").Append(Hex(Encoding.Unicode.GetBytes((string)value + "\0")));
                    else sb.Append(RegQuote((string)value));
                    break;
                case RegistryValueKind.DWord:
                    sb.Append("dword:").Append(((int)value).ToString("x8"));
                    break;
                case RegistryValueKind.ExpandString:
                    sb.Append("hex(2):").Append(Hex(Encoding.Unicode.GetBytes((string)value + "\0")));
                    break;
                case RegistryValueKind.MultiString:
                    sb.Append("hex(7):").Append(Hex(Encoding.Unicode.GetBytes(string.Concat(((string[])value).Select(s => s + "\0")) + "\0")));
                    break;
                case RegistryValueKind.QWord:
                    sb.Append("hex(b):").Append(Hex(BitConverter.GetBytes((long)value)));
                    break;
                case RegistryValueKind.Binary:
                    sb.Append("hex:").Append(Hex((byte[])value));
                    break;
                default:
                    // A type .reg cannot be written for here: better no deletion than a copy that restores something else.
                    throw new NotSupportedException(L.T("Неизвестный тип значения реестра, копию сделать нельзя.", "Unknown registry value type: a copy cannot be made."));
            }
            sb.Append("\r\n");
            string path = NewPath(it.Name, ".reg", it.User);
            WriteNew(path, sb.ToString());
            WriteInfo(path, BackupType.Registry, it, keyFullName);
            return path;
        }

        static string RegQuote(string s)
        {
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        static string Hex(byte[] bytes)
        {
            return string.Join(",", bytes.Select(b => b.ToString("x2")));
        }

        /// <summary>A copy of something that was not deleted after all.</summary>
        public static void Discard(string copy)
        {
            foreach (string f in new[] { copy, copy + Info })
                try { File.Delete(f); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }

        // ---------- the list ----------

        public static List<BackupEntry> List()
        {
            var list = new List<BackupEntry>();
            if (!Directory.Exists(Dir)) return list;
            if (!Settings.Dev) EnsureDir();
            foreach (string path in Directory.GetFiles(Dir))
            {
                try
                {
                    // (A note whose copy is gone is not a copy. Someone's own file may be called so too: that one is.)
                    if (path.EndsWith(Info, StringComparison.OrdinalIgnoreCase) && (File.Exists(path.Substring(0, path.Length - Info.Length)) || ReadInfo(path) != null)) continue;
                    list.Add(Read(path));
                }
                catch { } // one unreadable copy must not hide the rest
            }
            return list;
        }

        static BackupEntry Read(string path)
        {
            var e = new BackupEntry { Path = path, When = File.GetCreationTime(path) };
            // (Old versions could keep a person's own file under such a name: only what Lighter wrote is believed.)
            var info = File.Exists(path + Info) && (Settings.Dev || Trusted(File.GetAccessControl(path + Info, AccessControlSections.Owner))) ? ReadInfo(path + Info) : null;
            if (info != null)
            {
                e.Type = (BackupType)Enum.Parse(typeof(BackupType), Of(info, "type"));
                e.Name = Of(info, "name");
                e.UserSid = Of(info, "sid");
                e.UserName = Of(info, "user");
                e.From = Of(info, "from");
                e.Approved = Of(info, "approved");
                e.WasEnabled = Of(info, "enabled") != "0";
                e.Command = Of(info, "command");
                DateTime when;
                if (DateTime.TryParse(Of(info, "when"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out when)) e.When = when.ToLocalTime();
                return e;
            }
            // A copy made by Lighter 1.2 or older: only its name and contents tell.
            string stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path).ToLowerInvariant();
            DateTime at;
            if (stem.Length > 16 && DateTime.TryParseExact(stem.Substring(0, 15), "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out at))
            {
                e.When = at;
                stem = stem.Substring(16);
            }
            e.Name = stem;
            // A .reg or .xml that lay in someone's startup folder is that person's file, not a copy Lighter wrote.
            bool ours = Settings.Dev || Trusted(File.GetAccessControl(path, AccessControlSections.Owner));
            var owner = UserProfile.All().Where(u => stem.StartsWith(u.Name + "_", StringComparison.OrdinalIgnoreCase)).OrderByDescending(u => u.Name.Length).FirstOrDefault();
            if (ours && ext == ".reg")
            {
                string key, name;
                object value;
                RegistryValueKind kind;
                if (ParseReg(File.ReadAllText(path), out key, out name, out value, out kind))
                {
                    e.Type = BackupType.Registry;
                    e.From = key;
                    e.Command = value as string ?? (value is string[] ? string.Join(" | ", (string[])value) : "");
                    string sid = SidOf(key);
                    var u = sid != null ? UserProfile.All().FirstOrDefault(x => x.Sid == sid) : null;
                    e.UserSid = sid ?? "";
                    e.UserName = u != null ? u.Name : sid ?? "";
                    if (name.Length > 0) e.Name = name;
                    e.Approved = ApprovedOf(key);
                    return e;
                }
            }
            if (ours && ext == ".xml")
            {
                e.Type = BackupType.Task;
                e.From = "\\" + stem;
                try
                {
                    var doc = new System.Xml.XmlDocument { XmlResolver = null };
                    doc.LoadXml(File.ReadAllText(path));
                    var uri = doc.SelectSingleNode("//*[local-name()='RegistrationInfo']/*[local-name()='URI']");
                    if (uri != null && uri.InnerText.StartsWith("\\")) e.From = uri.InnerText.Trim();
                    var cmd = doc.SelectSingleNode("//*[local-name()='Exec']/*[local-name()='Command']");
                    if (cmd != null) e.Command = cmd.InnerText.Trim();
                }
                catch { }
                return e;
            }
            e.Type = BackupType.File;
            if (owner != null)
            {
                e.UserSid = owner.Sid;
                e.UserName = owner.Name;
                e.Name = stem.Substring(owner.Name.Length + 1);
            }
            e.Approved = "StartupFolder";
            string dir = owner != null ? StartupFolderSource.FolderOf(owner, true) : Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
            if (!string.IsNullOrEmpty(dir)) e.From = Path.Combine(dir, e.Name + Path.GetExtension(path));
            return e;
        }

        static string Of(Dictionary<string, string> d, string key)
        {
            string v;
            return d.TryGetValue(key, out v) ? v : "";
        }

        static Dictionary<string, string> ReadInfo(string path)
        {
            if (!File.Exists(path)) return null;
            var d = new Dictionary<string, string>();
            foreach (string line in File.ReadAllLines(path))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var sb = new StringBuilder();
                for (int i = eq + 1; i < line.Length; i++)
                {
                    char c = line[i];
                    if (c == '\\' && i + 1 < line.Length)
                    {
                        c = line[++i];
                        if (c == 'r') c = '\r'; else if (c == 'n') c = '\n';
                    }
                    sb.Append(c);
                }
                d[line.Substring(0, eq)] = sb.ToString();
            }
            return d.ContainsKey("type") ? d : null;
        }

        static string SidOf(string key)
        {
            const string Users = @"HKEY_USERS\";
            if (!key.StartsWith(Users, StringComparison.OrdinalIgnoreCase)) return null;
            int end = key.IndexOf('\\', Users.Length);
            return end < 0 ? key.Substring(Users.Length) : key.Substring(Users.Length, end - Users.Length);
        }

        static string ApprovedOf(string key)
        {
            if (!key.EndsWith(@"\CurrentVersion\Run", StringComparison.OrdinalIgnoreCase)) return "";
            return key.IndexOf("WOW6432Node", StringComparison.OrdinalIgnoreCase) >= 0 ? "Run32" : "Run";
        }

        /// <summary>Reads the .reg files written above (one key, one value).</summary>
        internal static bool ParseReg(string text, out string key, out string name, out object value, out RegistryValueKind kind)
        {
            key = name = "";
            value = null;
            kind = RegistryValueKind.String;
            int a = text.IndexOf("\n[", StringComparison.Ordinal), b = a < 0 ? -1 : text.IndexOf("]\r\n", a, StringComparison.Ordinal);
            if (b < 0) return false;
            key = text.Substring(a + 2, b - a - 2);
            int i = b + 3;
            if (i >= text.Length) return false;
            if (text[i] == '@') i++;
            else if (!Unquote(text, ref i, out name)) return false;
            if (i >= text.Length || text[i] != '=') return false;
            i++;
            if (i < text.Length && text[i] == '"')
            {
                string s;
                if (!Unquote(text, ref i, out s)) return false;
                value = s;
                return true;
            }
            string rest = text.Substring(i).Trim();
            int colon = rest.IndexOf(':');
            if (colon < 0) return false;
            string type = rest.Substring(0, colon), data = rest.Substring(colon + 1).Trim();
            if (type == "dword")
            {
                kind = RegistryValueKind.DWord;
                value = unchecked((int)uint.Parse(data, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                return true;
            }
            byte[] bytes = data.Length == 0 ? new byte[0] : data.Split(',').Select(x => byte.Parse(x.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
            switch (type)
            {
                case "hex": kind = RegistryValueKind.Binary; value = bytes; return true;
                case "hex(1)": value = Encoding.Unicode.GetString(bytes).TrimEnd('\0'); return true;
                case "hex(2)": kind = RegistryValueKind.ExpandString; value = Encoding.Unicode.GetString(bytes).TrimEnd('\0'); return true;
                case "hex(7)":
                    kind = RegistryValueKind.MultiString;
                    value = Encoding.Unicode.GetString(bytes).TrimEnd('\0').Split('\0');
                    if (((string[])value).Length == 1 && ((string[])value)[0].Length == 0) value = new string[0];
                    return true;
                case "hex(b)": kind = RegistryValueKind.QWord; value = BitConverter.ToInt64(bytes, 0); return bytes.Length == 8;
                default: return false;
            }
        }

        static bool Unquote(string text, ref int i, out string s)
        {
            s = "";
            if (i >= text.Length || text[i] != '"') return false;
            var sb = new StringBuilder();
            for (i++; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length) sb.Append(text[++i]);
                else if (text[i] == '"') { i++; s = sb.ToString(); return true; }
                else sb.Append(text[i]);
            }
            return false;
        }

        // ---------- putting back ----------

        static UserProfile UserOf(BackupEntry e)
        {
            if (e.UserSid.Length == 0) return null;
            var u = UserProfile.All().FirstOrDefault(x => x.Sid == e.UserSid);
            if (u == null) throw new InvalidOperationException(L.T("Профиля этого пользователя больше нет на компьютере.", "That user's profile is no longer on this PC."));
            return u;
        }

        /// <summary>What stands in the place of the copy now, when it is something else; null: the place is free.</summary>
        public static string InTheWay(BackupEntry e)
        {
            if (e.Type == BackupType.Task) return TaskSchedulerSource.Exists(e.From) ? L.T("Задание с этим именем уже есть.", "A task with this name already exists.") : null;
            if (e.Type == BackupType.File) return File.Exists(e.From) ? L.T("Файл с этим именем уже есть в папке автозагрузки.", "A file with this name is already in the startup folder.") : null;
            string key, name;
            object value;
            RegistryValueKind kind;
            if (!ParseReg(File.ReadAllText(e.Path), out key, out name, out value, out kind)) return null;
            using (var root = HiveRoot.Open(UserOf(e), false))
            using (var k = root.Key.OpenSubKey(Inside(key)))
            {
                object now = k == null ? null : k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (Nothing(now) || Same(now, value) || Lines(e, key, name, now, value) != null) return null;
                return L.T("Сейчас там: ", "There now: ") + Words(now);
            }
        }

        /// <summary>No value, or an empty one (that is how AppInit_DLLs is cleared): nothing to be asked about or kept.</summary>
        static bool Nothing(object now) { return now == null || now is string && ((string)now).Trim().Length == 0; }

        static string Words(object value) { return value as string ?? (value is string[] ? string.Join(" | ", (string[])value) : value.ToString()); }

        /// <summary>
        /// BootExecute is one value with a line for each program, and one line was deleted: that line goes back among those
        /// that are there now, not the whole old list. Null: not such a value.
        /// </summary>
        static string[] Lines(BackupEntry e, string key, string name, object now, object value)
        {
            var old = value as string[];
            var cur = now as string[];
            if (old == null || cur == null || !name.Equals("BootExecute", StringComparison.OrdinalIgnoreCase) || !key.EndsWith(@"\Session Manager", StringComparison.OrdinalIgnoreCase)) return null;
            Func<string, string> bare = s => s.Trim().ToUpperInvariant();
            int at = Array.FindIndex(old, s => bare(s) == bare(e.Command));
            if (at < 0) return null;
            var lines = cur.ToList();
            if (lines.Any(s => bare(s) == bare(e.Command))) return cur;
            int after = -1;
            for (int i = 0; i < at; i++) after = Math.Max(after, lines.FindIndex(s => bare(s) == bare(old[i])));
            lines.Insert(after + 1, old[at]);
            return lines.ToArray();
        }

        /// <summary>What a restored entry takes the place of, as an entry: it gets a copy of its own first.</summary>
        static AutorunItem Present(BackupEntry e, UserProfile user, string command, bool on)
        {
            return new AutorunItem { Name = e.Name, User = user, ApprovedSub = e.Approved, Command = command, Enabled = on, FilePath = e.From, TaskPath = e.From };
        }

        static bool Same(object a, object b)
        {
            if (a is string[] && b is string[]) return ((string[])a).SequenceEqual((string[])b);
            if (a is byte[] && b is byte[]) return ((byte[])a).SequenceEqual((byte[])b);
            return Equals(a, b);
        }

        /// <summary>The key's path below its root (HKEY_LOCAL_MACHINE or HKEY_USERS\SID).</summary>
        static string Inside(string key)
        {
            string sid = SidOf(key);
            string root = sid != null ? @"HKEY_USERS\" + sid : "HKEY_LOCAL_MACHINE";
            if (!key.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L.T("Копия повреждена: непонятный раздел реестра.", "The copy is damaged: unknown registry key."));
            return key.Substring(root.Length + 1);
        }

        /// <summary>Puts the entry back as it was (switched off, if it was) and checks that it is there; the copy is then no longer needed and goes.</summary>
        public static void Restore(BackupEntry e)
        {
            switch (e.Type)
            {
                case BackupType.Registry: RestoreValue(e); break;
                case BackupType.Task: RestoreTask(e); break;
                default: RestoreFile(e); break;
            }
            Forget(e);
        }

        static void RestoreTask(BackupEntry e)
        {
            string xml = File.ReadAllText(e.Path), aside = null;
            if (TaskSchedulerSource.Exists(e.From))
            {
                bool on;
                string there = TaskSchedulerSource.Definition(e.From, out on);
                aside = SaveTask(Present(e, null, "", on), there);
            }
            try { TaskSchedulerSource.Create(e.From, xml); }
            catch { if (aside != null) Discard(aside); throw; }   // (what is there stays there)
        }

        static void RestoreValue(BackupEntry e)
        {
            string key, name;
            object value;
            RegistryValueKind kind;
            if (!ParseReg(File.ReadAllText(e.Path), out key, out name, out value, out kind))
                throw new InvalidOperationException(L.T("Копия повреждена, прочитать её не удалось.", "The copy is damaged and cannot be read."));
            var user = UserOf(e);
            using (var root = HiveRoot.Open(user, true))
            {
                using (var k = root.Key.CreateSubKey(Inside(key)))
                {
                    object now = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    var nowKind = now != null ? k.GetValueKind(name) : RegistryValueKind.String;
                    string aside = null;
                    if (!Nothing(now) && !Same(now, value))
                    {
                        var lines = Lines(e, key, name, now, value);
                        if (lines != null) value = lines;
                        else aside = SaveValue(Present(e, user, Words(now), e.Approved.Length == 0 || !StartupApproved.ReadDisabled(root.Key, e.Approved).ContainsKey(name)), key, name, now, nowKind);
                    }
                    try
                    {
                        k.SetValue(name, value, kind);
                        if (!Same(k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), value))
                            throw new InvalidOperationException(L.T("Windows не сохранила запись.", "Windows did not keep the entry."));
                        if (e.Approved.Length > 0) StartupApproved.Set(root.Key, e.Approved, name, e.WasEnabled);
                    }
                    catch
                    {
                        // All or nothing: an entry that was off must not come back switched on.
                        try { if (now == null) k.DeleteValue(name, false); else k.SetValue(name, now, nowKind); } catch { }
                        if (aside != null) Discard(aside);
                        throw;
                    }
                }
            }
        }

        static void RestoreFile(BackupEntry e)
        {
            if (e.From.Length == 0) throw new InvalidOperationException(L.T("Неизвестно, откуда этот файл.", "It is not known where this file came from."));
            var user = UserOf(e);
            string dir = Path.GetDirectoryName(e.From);
            // The registry first: when it cannot be opened (the person is just signing in), nothing has been touched yet.
            using (var root = HiveRoot.Open(user, true))
            {
                Held.Make(dir, user);
                using (Held.Folder(dir, user))
                {
                    string name = Path.GetFileName(e.From), aside = null;
                    if (File.Exists(e.From))
                        aside = MoveFile(Present(e, user, e.From, !StartupApproved.ReadDisabled(root.Key, "StartupFolder").ContainsKey(name)));
                    try
                    {
                        File.Move(e.Path, e.From);
                        StartupApproved.Set(root.Key, "StartupFolder", name, e.WasEnabled);
                    }
                    catch
                    {
                        // All or nothing.
                        if (!File.Exists(e.Path) && File.Exists(e.From)) File.Move(e.From, e.Path);
                        if (aside != null && !File.Exists(e.From)) { File.Move(aside, e.From); Discard(aside); }
                        throw;
                    }
                }
            }
        }

        /// <summary>Deletes a copy for good.</summary>
        public static void Forget(BackupEntry e)
        {
            File.Delete(e.Path);
            File.Delete(e.Path + Info);
        }
    }
}
