using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Lighter
{
    /// <summary>Opens the place an entry comes from in Windows' own tools.</summary>
    static class Places
    {
        public static void ShowFile(IHost host, string path)
        {
            try
            {
                if (PathUtil.SafeExists(path)) Run("explorer.exe", "/select,\"" + path + "\"");
                else if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) Run("explorer.exe", "\"" + path + "\"");
                else host.ShowToast(L.T("Файл не найден: ", "File not found: ") + path, ToastKind.Error);
            }
            catch (Exception ex) { host.ShowToast(L.T("Не удалось открыть: ", "Could not open: ") + ex.Message, ToastKind.Error); }
        }

        /// <summary>By the full path: never a program of that name planted elsewhere.</summary>
        static void Run(string exe, string args)
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string at = Path.Combine(windows, exe);
            if (!File.Exists(at)) at = Path.Combine(Environment.SystemDirectory, exe);
            using (Process.Start(new ProcessStartInfo(at, args) { UseShellExecute = false })) { }
        }

        public static void Open(IHost host, AutorunItem it)
        {
            try
            {
                switch (it.Kind)
                {
                    case SourceKind.Registry: OpenRegistry(it); break;
                    case SourceKind.StartupFolder: ShowFile(host, it.FilePath); break;
                    case SourceKind.Task: Run("mmc.exe", "\"" + Path.Combine(Environment.SystemDirectory, "taskschd.msc") + "\""); break;
                    case SourceKind.Service: Run("mmc.exe", "\"" + Path.Combine(Environment.SystemDirectory, "services.msc") + "\""); break;
                    default: UserShell.OpenUrl("ms-settings:startupapps"); break;
                }
            }
            catch (Exception ex) { host.ShowToast(L.T("Не удалось открыть: ", "Could not open: ") + ex.Message, ToastKind.Error); }
        }

        /// <summary>The full key of a registry entry, as regedit names it.</summary>
        public static string FullKey(AutorunItem it)
        {
            return (it.User != null ? @"HKEY_USERS\" + it.User.Sid : "HKEY_LOCAL_MACHINE") + "\\" + it.RegPath;
        }

        static void OpenRegistry(AutorunItem it)
        {
            if (it.User != null)
                using (var k = Registry.Users.OpenSubKey(it.User.Sid))
                    if (k == null) throw new InvalidOperationException(L.T("реестр этого пользователя закрыт, пока он не вошёл в систему", "this user's registry is closed until they sign in"));
            // Regedit opens where it was closed last.
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit"))
                k.SetValue("LastKey", FullKey(it));
            Run("regedit.exe", "-m");   // -m: a window of its own even when one is open already
        }
    }

    /// <summary>What others know about a program. Nothing is sent by itself: only on a press of the button, and only a name or a hash.</summary>
    static class Lookup
    {
        public static void Web(IHost host, string name, string path, string publisher)
        {
            string file = "";
            try { file = Path.GetFileName(path ?? ""); } catch (ArgumentException) { }
            string q = file.Length > 0 && !string.Equals(file, name, StringComparison.OrdinalIgnoreCase) ? name + " " + file : name;
            OpenUrl(host, "https://www.google.com/search?q=" + Uri.EscapeDataString(q));
        }

        /// <summary>Opens the page about the file with this SHA-256. The file itself is not uploaded.</summary>
        public static void VirusTotal(IHost host, Control ui, string path)
        {
            var task = host.BeginTask(L.T("Считаю SHA-256…", "Computing SHA-256…"), 1, 1500);
            new Thread(() =>
            {
                string hash = null, error = null;
                try { hash = Sha256(path); }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    ui.BeginInvoke((MethodInvoker)delegate
                    {
                        host.EndTask(task, error == null);
                        if (error != null) host.ShowToast(error, ToastKind.Error);
                        else OpenUrl(host, "https://www.virustotal.com/gui/file/" + hash);
                    });
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true, Name = "hash" }.Start();
        }

        public static void OpenUrl(IHost host, string url)
        {
            try { UserShell.OpenUrl(url); }
            catch (Exception ex) { host.ShowToast(L.T("Не удалось открыть: ", "Could not open: ") + ex.Message, ToastKind.Error); }
        }

        public static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                return string.Concat(sha.ComputeHash(fs).Select(b => b.ToString("x2")));
        }
    }
}
