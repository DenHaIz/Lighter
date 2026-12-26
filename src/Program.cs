using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Lighter
{
    static class Program
    {
        /// <summary>Name of the single-instance lock and of the "show" message; the test build has its own.</summary>
        public static readonly string Instance = Settings.Dev ? "Lighter.Dev" : "Lighter";

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        static extern bool SetDefaultDllDirectories(uint flags);

        /// <summary>
        /// Lighter.exe         - open the window
        /// Lighter.exe /tab:N  - open on tab N (1..5); brings up a running copy on that tab
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            // Elevated process: DLLs that LoadLibrary is asked for by name come from System32 only
            // (a DLL planted next to the exe, e.g. in Downloads, is never picked up).
            try { SetDefaultDllDirectories(0x800 /* LOAD_LIBRARY_SEARCH_SYSTEM32 */); } catch (EntryPointNotFoundException) { }

            int tab = 0;
            foreach (string a in args)
                if (a.StartsWith("/tab:", StringComparison.OrdinalIgnoreCase)) int.TryParse(a.Substring(5), out tab);

            // A failure on a background thread ends the program: it says why instead of just disappearing.
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                if (ex != null) MessageBox.Show(ex.Message + "\n\n" + ex.GetType().Name + ": " + (ex.StackTrace ?? "").Split('\n')[0].Trim(), "Lighter", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            L.Init();

            bool first;
            using (var mutex = new Mutex(true, @"Local\" + Instance + ".SingleInstance", out first))
            {
                if (!first)
                {
                    // Already running: that window comes up instead.
                    PostMessage((IntPtr)0xFFFF /* HWND_BROADCAST */, MainForm.ShowMessage, (IntPtr)tab, IntPtr.Zero);
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                MainForm form = null;
                bool telling = false;
                Application.ThreadException += (s, e) =>
                {
                    // One at a time: an error in painting would open a window on every frame.
                    if (telling) return;
                    telling = true;
                    try { ThemedDialog.Info(form != null && form.IsHandleCreated && !form.IsDisposed ? form : null, L.T("Ошибка", "Error"), e.Exception.Message, true); }
                    catch (InvalidOperationException) { }   // (no desktop to show it on: a service or a remote shell)
                    finally { telling = false; }
                };

                float scale;
                using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
                Theme.Init(scale);
                // While the window is being built, the code its first pictures need.
                Ahead.Compile(typeof(TabBar), typeof(TaskBar), typeof(StatusLine), typeof(Signs), typeof(FlatButton), typeof(RowList), typeof(Letters), typeof(Switch), typeof(Segmented), typeof(Transition), typeof(AutorunPage), typeof(ListPage));
                form = new MainForm();
                if (tab >= 1 && tab <= 5) form.StartTab = tab - 1;
                FullText.Start();
                Application.Run(form);
            }
            return 0;
        }
    }
}
