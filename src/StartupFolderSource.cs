using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace Lighter
{
    static class StartupFolderSource
    {
        const string ShellFolders = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
        const string DefaultStartup = @"%USERPROFILE%\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup";

        /// <summary>The all-users folder plus the Startup folder of every user profile on the PC.</summary>
        public static List<AutorunItem> Load() { return Load(null); }

        /// <summary>What the registry of a user says of the startup folder.</summary>
        public sealed class Place
        {
            public string Dir;
            public Dictionary<string, DateTime?> Off;
        }

        public static Place PlaceOf(RegistryKey root, UserProfile user)
        {
            var p = new Place { Off = StartupApproved.ReadDisabled(root, "StartupFolder") };
            p.Dir = StartupDir(root, user);
            return p;
        }

        /// <param name="places">By SID: what is known already (the registry of someone signed out has to be copied to be read).</param>
        public static List<AutorunItem> Load(IDictionary<string, Place> places)
        {
            var list = new List<AutorunItem>();
            Dictionary<string, DateTime?> off;
            using (var root = HiveRoot.Open(null, false))
                off = StartupApproved.ReadDisabled(root.Key, "StartupFolder");
            AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), null, off);

            foreach (var user in UserProfile.All())
            {
                Place place = null;
                if (places == null || !places.TryGetValue(user.Sid, out place))
                    try
                    {
                        // Read what is needed and release the hive before touching files.
                        using (var root = HiveRoot.Open(user, false)) place = PlaceOf(root.Key, user);
                    }
                    catch { } // hive locked or missing (mandatory profile...): the folder itself is still readable
                string dir = place != null ? place.Dir : user.ExpandPath(DefaultStartup);
                off = place != null ? place.Off : null;
                try { AddFolder(list, dir, user, off ?? new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase)); }
                catch { }
            }
            return list;
        }

        /// <summary>The user's startup folder; null when it cannot be told.</summary>
        /// <param name="own">Only inside the profile: where the registry of an ordinary person points otherwise is not believed.</param>
        public static string FolderOf(UserProfile user, bool own)
        {
            try
            {
                string dir;
                using (var root = HiveRoot.Open(user, false)) dir = StartupDir(root.Key, user);
                return !own || Path.GetFullPath(dir).StartsWith(user.Dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ? dir : user.ExpandPath(DefaultStartup);
            }
            catch { return null; }
        }

        static string StartupDir(RegistryKey root, UserProfile user)
        {
            string path = null;
            using (var k = root.OpenSubKey(ShellFolders))
                if (k != null) path = k.GetValue("Startup", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (string.IsNullOrEmpty(path)) path = DefaultStartup;
            return user.ExpandPath(path);
        }

        static void AddFolder(List<AutorunItem> list, string dir, UserProfile user, Dictionary<string, DateTime?> off)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (string file in Directory.GetFiles(dir))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                string target = file, args = "";
                if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    try { Shortcut.Read(file, user, ref target, out args); }
                    catch { }
                }

                DateTime? since;
                bool isOff = off.TryGetValue(fileName, out since);
                var it = new AutorunItem
                {
                    Kind = SourceKind.StartupFolder,
                    Name = Path.GetFileNameWithoutExtension(file),
                    FilePath = file,
                    ExePath = target,
                    SignPath = target,
                    Command = PathUtil.Quote(target) + (args.Length > 0 ? " " + args : ""),
                    User = user,
                    ApprovedSub = "StartupFolder",
                    ApprovedName = fileName,
                    CommonFolder = user == null,
                    CanToggle = true,
                    CanDelete = true,
                    Enabled = !isOff,
                    DisabledSince = since,
                };
                it.FileExists = PathUtil.SafeExists(target) || Directory.Exists(target);
                it.Publisher = PathUtil.GetPublisher(target);
                list.Add(it);
            }
        }

        /// <summary>Moves the file into the backup folder instead of deleting it.</summary>
        public static string Delete(AutorunItem it)
        {
            // Hive first: if it cannot be opened, nothing has been touched yet.
            using (var root = HiveRoot.Open(it.User, true))
            using (Held.Folder(Path.GetDirectoryName(it.FilePath), it.User))
            {
                string backup = Backup.MoveFile(it);
                // (The entry is gone by now, whether or not Windows lets go of its switch.)
                try { StartupApproved.Remove(root.Key, it.ApprovedSub, it.ApprovedName); }
                catch (Exception ex) { if (!(ex is UnauthorizedAccessException || ex is IOException || ex is System.Security.SecurityException)) throw; }
                return backup;
            }
        }
    }

    /// <summary>Reads where a shortcut points, without Windows Script Host (some networks switch it off).</summary>
    static class Shortcut
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr find, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
        }

        /// <summary>target stays as it was when the shortcut names no file (a Store app, a web address).</summary>
        public static void Read(string file, UserProfile user, ref string target, out string args)
        {
            args = "";
            object link = new ShellLink();
            try
            {
                ((IPersistFile)link).Load(file, 0 /* STGM_READ */);
                var l = (IShellLinkW)link;
                var sb = new StringBuilder(2048);
                l.GetPath(sb, sb.Capacity, IntPtr.Zero, 4 /* SLGP_RAWPATH: %VARIABLES% as they are written */);
                // Another person's %LOCALAPPDATA% is not the administrator's.
                string path = user != null ? user.ExpandPath(sb.ToString()) : Environment.ExpandEnvironmentVariables(sb.ToString());
                if (path.Length > 0) target = path;
                var a = new StringBuilder(4096);
                l.GetArguments(a, a.Capacity);
                args = a.ToString();
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
    }
}
