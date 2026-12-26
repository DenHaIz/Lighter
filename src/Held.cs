using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Lighter
{
    /// <summary>
    /// A startup folder kept open while Lighter moves a file out of it or into it. The folder belongs to an ordinary
    /// person, who may swap it for a link to a Windows folder; Lighter has an administrator's rights and would then move
    /// the files of Windows. The folder is asked where it really is, and while it is open nobody can rename it or
    /// anything above it.
    /// </summary>
    sealed class Held : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, uint size, uint flags);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct FileInformation
        {
            public uint Attributes;
            public long Created, Read, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, out FileInformation info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeInformationW(string root, IntPtr name, uint nameSize, out uint serial, out uint longest, out uint flags, IntPtr system, uint systemSize);

        readonly SafeFileHandle handle;
        /// <summary>A file of our own in the folder while it is held: an empty folder could still be made a link, one with a file in it cannot.</summary>
        SafeFileHandle guard;

        Held(SafeFileHandle handle) { this.handle = handle; }

        public void Dispose()
        {
            if (guard != null) guard.Dispose();   // (Windows deletes it then)
            handle.Dispose();
        }

        /// <summary>Puts the guard in and looks where it came to lie.</summary>
        void Guard(string dir, string real)
        {
            string name = "~lighter-" + Guid.NewGuid().ToString("N") + ".tmp";
            var g = CreateFileW(dir + "\\" + name, 0x00010080 /* DELETE | FILE_READ_ATTRIBUTES */, 0, IntPtr.Zero, 1 /* CREATE_NEW */, 0x04000102 /* deleted when closed, hidden, temporary */, IntPtr.Zero);
            if (g.IsInvalid)
            {
                int why = Marshal.GetLastWin32Error();
                g.Dispose();
                throw new IOException(new System.ComponentModel.Win32Exception(why).Message + " " + dir);
            }
            guard = g;
            string lies = Real(g);
            if (!string.Equals(lies, real + "\\" + name, StringComparison.OrdinalIgnoreCase)) throw Link(lies);
        }

        static Exception Link(string real)
        {
            return new InvalidOperationException(L.T("Папка автозагрузки — ссылка на другую папку: ", "The startup folder is a link to another folder: ") + real);
        }

        /// <summary>\\localhost\C$\… is this very PC, and the links in it lead to its own folders.</summary>
        static bool OnThisPc(SafeFileHandle h)
        {
            FileInformation info;
            if (!GetFileInformationByHandle(h, out info)) return true;   // (not known: better not)
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType == DriveType.Network) continue;
                uint serial, longest, flags;
                if (GetVolumeInformationW(d.Name, IntPtr.Zero, 0, out serial, out longest, out flags, IntPtr.Zero, 0) && serial == info.Volume) return true;
            }
            return false;
        }

        /// <summary>
        /// A person may name any folder as their startup folder. Outside the profile it may well be one of their own, but
        /// never one of Windows, of the programs, or of somebody else.
        /// </summary>
        static bool Shared(string real, string home)
        {
            var closed = new System.Collections.Generic.List<string>();
            foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
                closed.Add(Environment.GetFolderPath(f));
            closed.Add(Environment.GetEnvironmentVariable("ProgramW6432"));
            string people = Path.GetDirectoryName(home);
            if (people != null && Path.GetDirectoryName(people) != null) closed.Add(people);
            foreach (string c in closed)
                if (!string.IsNullOrEmpty(c) && (real + "\\").StartsWith(c.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            return Path.GetDirectoryName(real) == null;   // (a whole disk)
        }

        static SafeFileHandle Open(string dir)
        {
            var h = CreateFileW(dir, 0x1 /* FILE_LIST_DIRECTORY */, 0x3 /* read and write, but not delete or rename */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS: a folder */, IntPtr.Zero);
            if (!h.IsInvalid) return h;
            int why = Marshal.GetLastWin32Error();
            h.Dispose();
            throw new IOException(new System.ComponentModel.Win32Exception(why).Message + " " + dir);
        }

        static string Real(SafeFileHandle h)
        {
            var sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n == 0 || n >= sb.Capacity) throw new IOException(new System.ComponentModel.Win32Exception().Message);
            string s = sb.ToString();
            return s.StartsWith(@"\\?\", StringComparison.Ordinal) && !s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? s.Substring(4) : s;
        }

        /// <summary>Throws when the folder is not where it says. (That the whole profile is a link is an administrator's doing, and fine.)</summary>
        public static Held Folder(string dir, UserProfile user)
        {
            dir = dir.TrimEnd('\\');
            var h = Open(dir);
            var held = new Held(h);
            try
            {
                if (dir.StartsWith(@"\\", StringComparison.Ordinal))
                {
                    // On a server, links lead nowhere on this PC.
                    if (OnThisPc(h)) throw new InvalidOperationException(L.T("Папка автозагрузки указана сетевым путём к этому же компьютеру: ", "The startup folder is given as a network path to this very PC: ") + dir);
                    return held;
                }
                string expected = dir, home = user != null ? user.Dir.TrimEnd('\\') : null;
                if (home != null && dir.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase))
                    using (var top = Open(home)) expected = Real(top).TrimEnd('\\') + dir.Substring(home.Length);
                string real = Real(h).TrimEnd('\\');
                if (!string.Equals(real, expected, StringComparison.OrdinalIgnoreCase)) throw Link(real);
                if (home != null && !dir.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase) && Shared(real, home))
                    throw new InvalidOperationException(L.T("Папкой автозагрузки у пользователя указана чужая папка, файлы в ней не трогаю: ", "The user's startup folder is set to a folder that is not theirs, its files are left alone: ") + real);
                held.Guard(dir, real);
                return held;
            }
            catch
            {
                held.Dispose();
                throw;
            }
        }

        /// <summary>Makes a startup folder that is gone, unless a link stands on the way to it.</summary>
        public static void Make(string dir, UserProfile user)
        {
            if (Directory.Exists(dir)) return;
            for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
            {
                if (user != null && string.Equals(d.FullName.TrimEnd('\\'), user.Dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) break;
                if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(L.T("Папка автозагрузки — ссылка на другую папку: ", "The startup folder is a link to another folder: ") + d.FullName);
            }
            Directory.CreateDirectory(dir);
        }
    }
}
