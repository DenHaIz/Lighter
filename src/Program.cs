using System;
using System.Drawing;
using System.Windows.Forms;

namespace Lighter
{
    static class Program
    {
        static bool reporting;

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Report(e.Exception);
            // Errors inside animation frames: shown after the frame, not from inside the animation timer.
            Anim.Error = ex =>
            {
                var form = Application.OpenForms.Count > 0 ? Application.OpenForms[0] : null;
                if (form != null && form.IsHandleCreated && !form.IsDisposed)
                    form.BeginInvoke((MethodInvoker)delegate { Report(ex); });
            };

            float scale;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            L.Init();
            Theme.Init(scale);

            Application.Run(new MainForm());
        }

        /// <summary>One error dialog at a time: a repeating error must not stack up dialogs.</summary>
        static void Report(Exception ex)
        {
            if (reporting) return;
            reporting = true;
            try { ThemedDialog.Info(null, L.T("Ошибка", "Error"), ex.Message, true); }
            finally { reporting = false; }
        }
    }
}
