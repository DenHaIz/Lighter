using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Lighter
{
    /// <summary>
    /// Copies of everything Lighter deletes, in %ProgramData%\Lighter\Backup: one place for the whole PC,
    /// readable only by administrators. Not %LOCALAPPDATA%: Lighter runs elevated, and with Windows 11
    /// Administrator protection the elevated profile is a hidden account of its own, so copies kept there
    /// could not be found from the user's desktop.
    /// </summary>
    static class Backup
    {
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Lighter", "Backup");

        /// <summary>Creates the folder (administrators and SYSTEM only) if it is not there yet.</summary>
        public static void EnsureDir()
        {
            if (Directory.Exists(Dir)) return;
            // Not elevated (the dev build): a folder only administrators can write to would lock us out.
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Directory.CreateDirectory(Dir);
                return;
            }
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                    inherit, PropagationFlags.None, AccessControlType.Allow));
            try { Directory.CreateDirectory(Dir, sec); }
            catch (UnauthorizedAccessException) { Directory.CreateDirectory(Dir); } // not elevated (dev build)
            catch (InvalidOperationException) { Directory.CreateDirectory(Dir); }
        }

        /// <summary>
        /// A new file name: time, whose entry (two users often have entries of the same name) and the name.
        /// A counter keeps several deletions within one second apart.
        /// </summary>
        static string NewPath(string name, string ext, UserProfile user)
        {
            EnsureDir();
            string stem = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + (user != null ? user.Name + "_" : "") + name;
            stem = new string(stem.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
            if (stem.Length > 150) stem = stem.Substring(0, 150);
            string path = Path.Combine(Dir, stem + ext);
            for (int n = 2; File.Exists(path); n++) path = Path.Combine(Dir, stem + "_" + n + ext);
            return path;
        }

        public static string SaveText(string name, string ext, string text, UserProfile user = null)
        {
            string path = NewPath(name, ext, user);
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            using (var w = new StreamWriter(fs, Encoding.Unicode))
                w.Write(text);
            return path;
        }

        public static string MoveFile(string src, UserProfile user = null)
        {
            string dest = NewPath(Path.GetFileNameWithoutExtension(src), Path.GetExtension(src), user);
            File.Move(src, dest);
            return dest;
        }

        /// <summary>
        /// Writes one registry value as a .reg file that can be double-clicked to restore it. A user's entry is
        /// written under HKEY_USERS\&lt;SID&gt;, which exists only while that user is logged on: the file says so.
        /// </summary>
        public static string ExportRegValue(string keyFullName, string valueName, object value, RegistryValueKind kind,
            string fileName = null, UserProfile user = null)
        {
            var sb = new StringBuilder();
            sb.Append("Windows Registry Editor Version 5.00\r\n\r\n");
            if (user != null)
                sb.Append("; ").Append(user.Name).Append(" (").Append(user.Sid).Append("): ")
                  .Append(L.T("восстанавливать, пока этот пользователь в системе.", "restore while this user is logged on."))
                  .Append("\r\n\r\n");
            sb.Append("[").Append(keyFullName).Append("]\r\n");
            sb.Append(valueName.Length == 0 ? "@" : RegQuote(valueName)).Append('=');
            switch (kind)
            {
                case RegistryValueKind.String:
                    sb.Append(RegQuote((string)value));
                    break;
                case RegistryValueKind.DWord:
                    sb.Append("dword:").Append(((int)value).ToString("x8"));
                    break;
                case RegistryValueKind.ExpandString:
                    sb.Append("hex(2):").Append(Hex(Encoding.Unicode.GetBytes((string)value + "\0")));
                    break;
                case RegistryValueKind.MultiString:
                    sb.Append("hex(7):").Append(Hex(Encoding.Unicode.GetBytes(string.Join("\0", (string[])value) + "\0\0")));
                    break;
                case RegistryValueKind.QWord:
                    sb.Append("hex(b):").Append(Hex(BitConverter.GetBytes((long)value)));
                    break;
                default:
                    sb.Append("hex:").Append(Hex(value as byte[] ?? new byte[0]));
                    break;
            }
            sb.Append("\r\n");
            return SaveText(fileName ?? (valueName.Length == 0 ? "default" : valueName), ".reg", sb.ToString(), user);
        }

        static string RegQuote(string s)
        {
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        static string Hex(byte[] bytes)
        {
            return string.Join(",", bytes.Select(b => b.ToString("x2")));
        }
    }
}
