using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Lighter
{
    /// <summary>A user profile on this PC (from ProfileList).</summary>
    class UserProfile
    {
        public string Sid;
        public string Name;   // profile folder name, e.g. "ivanov"
        public string Dir;    // C:\Users\ivanov
        public bool IsMe;     // the account Lighter runs under

        const string ProfileList = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

        /// <summary>
        /// Every real user profile: local and domain accounts (S-1-5-21-…) and Microsoft Entra accounts (S-1-12-1-…).
        /// System accounts, backup copies (.bak) and profiles whose folder is gone are skipped.
        /// </summary>
        public static List<UserProfile> All()
        {
            var list = new List<UserProfile>();
            string me = null;
            try { me = WindowsIdentity.GetCurrent().User.Value; }
            catch { }
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var pl = hklm.OpenSubKey(ProfileList))
            {
                if (pl == null) return list;
                foreach (string sid in pl.GetSubKeyNames())
                {
                    if (sid.IndexOf('.') >= 0) continue;
                    if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !sid.StartsWith("S-1-12-1-", StringComparison.Ordinal)) continue;
                    string dir = null;
                    try
                    {
                        using (var k = pl.OpenSubKey(sid))
                            if (k != null) dir = Environment.ExpandEnvironmentVariables(Convert.ToString(k.GetValue("ProfileImagePath")) ?? "");
                    }
                    catch { }
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                    list.Add(new UserProfile
                    {
                        Sid = sid,
                        Name = Path.GetFileName(dir.TrimEnd('\\')),
                        Dir = dir,
                        IsMe = sid == me,
                    });
                }
            }
            // The current account first, the rest by name.
            list.Sort((a, b) => a.IsMe != b.IsMe ? (a.IsMe ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return list;
        }

        /// <summary>
        /// Expands a "User Shell Folders" path (e.g. %USERPROFILE%\AppData\…) for this user rather than for
        /// the account Lighter runs under.
        /// </summary>
        public string ExpandPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.IndexOf('%') < 0) return path ?? "";
            path = Replace(path, "%USERPROFILE%", Dir);
            path = Replace(path, "%APPDATA%", Path.Combine(Dir, @"AppData\Roaming"));
            path = Replace(path, "%LOCALAPPDATA%", Path.Combine(Dir, @"AppData\Local"));
            path = Replace(path, "%TEMP%", Path.Combine(Dir, @"AppData\Local\Temp"));
            path = Replace(path, "%TMP%", Path.Combine(Dir, @"AppData\Local\Temp"));
            if (path.IndexOf("%USERNAME%", StringComparison.OrdinalIgnoreCase) >= 0)
                path = Replace(path, "%USERNAME%", AccountName);  // the folder can be "ivanov.CONTOSO" or "ivanov.000"
            return Environment.ExpandEnvironmentVariables(path);
        }

        /// <summary>The account name (without domain); the folder name if the SID cannot be resolved.</summary>
        public string AccountName
        {
            get
            {
                string n = Accounts.Name(Sid);
                return n.StartsWith("S-1-", StringComparison.Ordinal) ? Name : n;
            }
        }

        static string Replace(string s, string token, string value)
        {
            int i;
            while ((i = s.IndexOf(token, StringComparison.OrdinalIgnoreCase)) >= 0)
                s = s.Substring(0, i) + value + s.Substring(i + token.Length);
            return s;
        }
    }

    /// <summary>One name per account, whichever way a task or service spells it (SID, "NT AUTHORITY\…", localized).</summary>
    static class Accounts
    {
        public const string System = "SYSTEM", LocalService = "LOCAL SERVICE", NetworkService = "NETWORK SERVICE";

        static readonly Dictionary<string, string> cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string Name(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            lock (cache)
            {
                string hit;
                if (cache.TryGetValue(id, out hit)) return hit;
            }
            string name = id;
            if (id.StartsWith("S-1-", StringComparison.Ordinal))
            {
                if (id == "S-1-5-18") name = System;
                else if (id == "S-1-5-19") name = LocalService;
                else if (id == "S-1-5-20") name = NetworkService;
                else
                {
                    try { name = new SecurityIdentifier(id).Translate(typeof(NTAccount)).Value; }
                    catch { }
                }
            }
            int slash = name.LastIndexOf('\\');
            if (slash >= 0) name = name.Substring(slash + 1);
            switch (name.Replace(" ", "").ToUpperInvariant())
            {
                case "SYSTEM": case "LOCALSYSTEM": case "СИСТЕМА": name = System; break;
                case "LOCALSERVICE": name = LocalService; break;
                case "NETWORKSERVICE": name = NetworkService; break;
            }
            lock (cache) cache[id] = name;
            return name;
        }
    }

    /// <summary>
    /// The registry root of HKLM (user == null) or of a user profile. A logged-on user's hive is in HKEY_USERS.
    /// The hive of a user who is not logged on is loaded from NTUSER.DAT only while this object lives
    /// for as long as it is read or written, so the user can still log on (see <see cref="Hive"/>).
    /// Keep it short-lived and always dispose it.
    /// </summary>
    sealed class HiveRoot : IDisposable
    {
        public readonly RegistryKey Key;
        /// <summary>Root name for .reg files: HKEY_LOCAL_MACHINE or HKEY_USERS\S-1-…</summary>
        public readonly string Name;

        readonly IDisposable parent;
        readonly object gate;

        static readonly Dictionary<string, object> Gates = new Dictionary<string, object>();

        static readonly HashSet<string> unread = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The last attempt to open this user's registry (or their classes) failed: what they have is known only in part.</summary>
        public static bool Unread(string sid) { lock (Gates) return unread.Contains(sid) || unread.Contains(sid + "_Classes"); }

        const int KEY_READ = 0x20019;
        const int KEY_ALL_ACCESS = 0xF003F;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegLoadAppKey(string file, out IntPtr key, int samDesired, int options, int reserved);

        HiveRoot(RegistryKey key, IDisposable parent, string name, object gate)
        {
            Key = key; this.parent = parent; Name = name; this.gate = gate;
        }

        public static HiveRoot Open(UserProfile user, bool writable)
        {
            if (user == null)
                return new HiveRoot(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64), null,
                    "HKEY_LOCAL_MACHINE", null);
            return OpenUser(user, user.Sid, "NTUSER.DAT", writable);
        }

        /// <summary>
        /// The user's classes hive (HKCU\Software\Classes, file UsrClass.dat): HKEY_USERS\&lt;SID&gt;_Classes while
        /// the user is logged on, otherwise loaded privately like <see cref="Open"/>.
        /// </summary>
        public static HiveRoot OpenClasses(UserProfile user, bool writable)
        {
            if (user == null) throw new ArgumentNullException("user");
            return OpenUser(user, user.Sid + "_Classes", @"AppData\Local\Microsoft\Windows\UsrClass.dat", writable);
        }

        static HiveRoot OpenUser(UserProfile user, string keyName, string file, bool writable)
        {
            // One open hive per file at a time: the loaders run in parallel and a private hive
            // cannot be loaded twice.
            object gate;
            lock (Gates)
                if (!Gates.TryGetValue(keyName, out gate)) Gates[keyName] = gate = new object();
            Monitor.Enter(gate);
            RegistryKey users = null;
            try
            {
                string name = @"HKEY_USERS\" + keyName;
                users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
                RegistryKey k = users.OpenSubKey(keyName, writable);
                lock (Gates) unread.Remove(keyName);
                if (k != null) return new HiveRoot(k, users, name, gate);
                users.Dispose();
                users = null;

                // Private to Lighter and unloaded by itself when the handle closes. Windows does it only for a file whose
                // keys all have the same permissions: UsrClass.dat has, NTUSER.DAT of a real user has not.
                string path = Path.Combine(user.Dir, file);
                // (A missing file would be made by the next call: an empty registry in someone's profile.)
                File.GetAttributes(path);
                IntPtr h;
                int rc = RegLoadAppKey(path, out h, writable ? KEY_ALL_ACCESS : KEY_READ, 0, 0);
                if (rc == 0) return new HiveRoot(RegistryKey.FromHandle(new SafeRegistryHandle(h, true)), null, name, gate);
                if (rc != 1009 /* ERROR_BADDB */) throw new Win32Exception(rc);
                var hive = new Hive(path, writable);
                return new HiveRoot(hive.Key, hive, name, gate);
            }
            catch (Exception ex)
            {
                // No file: a profile nobody has signed in to yet. There is nothing in it to miss.
                if (!(ex is FileNotFoundException || ex is DirectoryNotFoundException)) lock (Gates) unread.Add(keyName);
                if (users != null) users.Dispose();
                Monitor.Exit(gate);
                throw;
            }
        }

        public void Dispose()
        {
            Key.Dispose();
            if (parent != null) parent.Dispose();
            if (gate != null) Monitor.Exit(gate);
        }
    }

    /// <summary>
    /// The registry file of a user who is not signed in, loaded under HKEY_USERS\Lighter.Hive.N. To read it a copy is
    /// loaded, never the file itself: whatever happens to Lighter then, the user can sign in. Only a change opens the
    /// file, for some milliseconds.
    /// </summary>
    sealed class Hive : IDisposable
    {
        const string Prefix = "Lighter.Hive.";
        static readonly IntPtr Users = new IntPtr(unchecked((int)0x80000003));
        static int count;
        static bool allowed;

        public readonly RegistryKey Key;
        readonly string name, copies;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegLoadKey(IntPtr root, string name, string file);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegUnLoadKey(IntPtr root, string name);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool LookupPrivilegeValue(string system, string name, out long luid);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref Privilege state, int length, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct Privilege { public int Count; public long Luid; public int Attributes; }

        public Hive(string file, bool writable)
        {
            Allow();
            name = Prefix + System.Diagnostics.Process.GetCurrentProcess().Id + "." + System.Threading.Interlocked.Increment(ref count);
            if (!writable)
            {
                // (In Lighter's own folder, closed to everyone but administrators: there are secrets in a registry.)
                Backup.EnsureDir();
                copies = Path.Combine(Backup.Root, name);
                Directory.CreateDirectory(copies);
            }
            try
            {
                if (!writable)
                {
                    // What was not yet written into the file itself is in its two journals.
                    foreach (string end in new[] { "", ".LOG1", ".LOG2" })
                        if (File.Exists(file + end))
                        {
                            string to = Path.Combine(copies, "hive" + end);
                            File.Copy(file + end, to);
                            File.SetAttributes(to, FileAttributes.Normal);
                        }
                    file = Path.Combine(copies, "hive");
                }
                int rc = RegLoadKey(Users, name, file);
                if (rc != 0) throw new Win32Exception(rc);
                Key = Registry.Users.OpenSubKey(name, writable);
                if (Key == null) throw new Win32Exception(2);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (Key != null) Key.Dispose();
            for (int i = 0; i < 20; i++)
            {
                if (Unload()) return;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(10);
            }
            // Someone else looks into it (an antivirus): its owner could not sign in properly meanwhile, so it is not left
            // like that. (Not a background thread: closing the window does not end it.)
            new Thread(() => { for (int i = 0; i < 120 && !Unload(); i++) Thread.Sleep(500); }) { Name = "hive" }.Start();
        }

        /// <summary>False: a key in it is still open.</summary>
        bool Unload()
        {
            if (RegUnLoadKey(Users, name) == 5 /* ERROR_ACCESS_DENIED */) return false;
            if (copies != null) Drop(copies);
            return true;
        }

        static void Drop(string dir)
        {
            try { Directory.Delete(dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>What a Lighter that was cut off (power, Task Manager) left loaded. The hives of a running one are in use and stay.</summary>
        public static void CleanUp()
        {
            if (!UserShell.IsElevated) return;
            try
            {
                Allow();
                foreach (string n in Registry.Users.GetSubKeyNames())
                    if (n.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && !Alive(n)) RegUnLoadKey(Users, n);
                // (Closed to everyone but administrators first: what is deleted in it must be ours.)
                if (Directory.Exists(Backup.Root)) Backup.EnsureDir();
                if (Directory.Exists(Backup.Root))
                    foreach (string d in Directory.GetDirectories(Backup.Root, Prefix + "*"))
                        if (!Alive(Path.GetFileName(d))) Drop(d);
            }
            catch (Exception ex) { if (!(ex is IOException || ex is UnauthorizedAccessException || ex is Win32Exception || ex is System.Security.SecurityException)) throw; }
        }

        static bool Alive(string hive)
        {
            int pid;
            if (!int.TryParse(hive.Substring(Prefix.Length).Split('.')[0], out pid)) return false;
            try { using (var p = System.Diagnostics.Process.GetProcessById(pid)) return p.ProcessName.StartsWith("Lighter", StringComparison.OrdinalIgnoreCase); }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }   // ended just now
        }

        /// <summary>Loading a hive takes two rights an administrator has but must switch on.</summary>
        static void Allow()
        {
            if (allowed) return;
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x28 /* TOKEN_QUERY | TOKEN_ADJUST_PRIVILEGES */, out token)) throw new Win32Exception();
            try
            {
                foreach (string right in new[] { "SeBackupPrivilege", "SeRestorePrivilege" })
                {
                    var p = new Privilege { Count = 1, Attributes = 2 /* SE_PRIVILEGE_ENABLED */ };
                    if (!LookupPrivilegeValue(null, right, out p.Luid) || !AdjustTokenPrivileges(token, false, ref p, 0, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();
                    int rc = Marshal.GetLastWin32Error();
                    if (rc != 0) throw new Win32Exception(rc);   // ERROR_NOT_ALL_ASSIGNED: not an administrator
                }
                allowed = true;
            }
            finally { CloseHandle(token); }
        }
    }
}
