using System;
using Microsoft.Win32;

namespace Lighter
{
    /// <summary>Theme, language and interface size, kept in HKCU\Software\Lighter (the account Lighter runs under).</summary>
    static class Settings
    {
        /// <summary>The test build (Lighter.dev.exe): its own settings and data, so it never touches the real ones.</summary>
        public static readonly bool Dev = System.IO.Path.GetFileNameWithoutExtension(typeof(Settings).Assembly.Location).EndsWith(".dev", StringComparison.OrdinalIgnoreCase);

        // (The test build has its own: it never touches a person's settings.)
        static readonly string Key = Settings.Dev ? @"Software\Lighter.Dev" : @"Software\Lighter";

        public static string Theme = Read("Theme") as string;
        public static string Language = Read("Language") as string;
        /// <summary>Interface size in percent; 0: follows the window.</summary>
        public static int UiSize = Nearest(Read("UiSize") is int ? (int)Read("UiSize") : 0);

        /// <summary>The sizes in the menu, in percent; 0: the window decides.</summary>
        public static readonly int[] UiSizes = { 0, 80, 90, 100, 110, 125, 150, 175 };

        /// <summary>(Kept by an earlier version that had other sizes.)</summary>
        static int Nearest(int size)
        {
            int best = 0;
            if (size <= 0) return 0;
            foreach (int s in new[] { 80, 90, 100, 110, 125, 150, 175 }) if (best == 0 || Math.Abs(s - size) < Math.Abs(best - size)) best = s;
            return best;
        }

        static object Read(string name)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Key))
                    return k != null ? k.GetValue(name) : null;
            }
            catch { return null; }
        }

        public static void Save()
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    if (Theme != null) k.SetValue("Theme", Theme);
                    if (Language != null) k.SetValue("Language", Language);
                    k.SetValue("UiSize", UiSize, RegistryValueKind.DWord);
                }
            }
            catch { }
        }
    }
}
