using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>Everything the pages show, read once for all of them. Changed only on the UI thread.</summary>
    static class Inventory
    {
        public static List<AutorunItem> Startup = new List<AutorunItem>(), Tasks = new List<AutorunItem>(), Services = new List<AutorunItem>();
        public static List<ProcInfo> Procs = new List<ProcInfo>();
        public static readonly Dictionary<string, Bitmap> Icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        public static BootTime Boot;
        /// <summary>Entries that appeared since the last look (this run).</summary>
        public static int Fresh;
        /// <summary>How many people have a profile on this PC.</summary>
        public static int People = 1;
        public static bool Loaded { get; private set; }
        public static bool Loading { get; private set; }
        /// <summary>New data is in (UI thread); true: only the processes.</summary>
        public static event Action<bool> Changed;
        /// <summary>Loading has begun or ended.</summary>
        public static event Action StateChanged;

        public static List<AutorunItem> ListOf(AutorunItem it)
        {
            return it.Kind == SourceKind.Task ? Tasks : it.Kind == SourceKind.Service ? Services : Startup;
        }

        static void State(bool on)
        {
            Loading = on;
            if (StateChanged != null) StateChanged();
        }

        static bool again;

        /// <summary>Something changed while the lists were being read: they are read once more, now or right after.</summary>
        public static void ReadAgain(IHost host, Control ui)
        {
            if (Loading) again = true;
            else Load(host, ui, true);
        }

        /// <summary>Which processes start by themselves, after an entry was turned on, off or deleted.</summary>
        public static void Remark()
        {
            ProcessList.MarkAutorun(Procs, Starters(Startup, Tasks, Services));
            if (Changed != null) Changed(true);
        }

        /// <summary>Reads everything again, in the background.</summary>
        public static void Load(IHost host, Control ui, bool quiet = false)
        {
            if (Loading) return;
            State(true);
            bool first = !Loaded;
            var task = host.BeginTask(first ? L.T("Читаю автозагрузку…", "Reading startup entries…") : L.T("Обновляю списки…", "Refreshing the lists…"), 1, 4000);
            var known = new HashSet<string>(Icons.Keys, StringComparer.OrdinalIgnoreCase);
            var t = new Thread(() =>
            {
                var r = new Reading();
                try { r.All(known, done => task.Progress(done)); }
                catch (Exception ex) { r.Errors.Add(ex.Message); }
                Post(ui, () =>
                {
                    foreach (var kv in r.Icons) Icons[kv.Key] = kv.Value;
                    Startup = r.Startup; Tasks = r.Tasks; Services = r.Services; Procs = r.Procs;
                    Boot = r.Boot;
                    Fresh = first ? r.Fresh : Fresh + r.Fresh;
                    People = r.People;
                    Loaded = true;
                    State(false);
                    if (Changed != null) Changed(false);
                    host.EndTask(task, r.Errors.Count == 0 && r.Closed.Count == 0);
                    if (again) { again = false; Load(host, ui, true); }
                    if (r.Errors.Count > 0) host.ShowToast(L.T("Не удалось прочитать: ", "Could not read: ") + string.Join("; ", r.Errors), ToastKind.Error);
                    else if (r.Closed.Count > 0 && !quiet)
                        host.ShowToast(L.T("Реестр занят, показано не всё: ", "Registry in use, not everything is shown: ") + string.Join(", ", r.Closed), ToastKind.Error);
                    else if (!first && !quiet) host.ShowToast(L.T("Списки обновлены", "Lists refreshed"), ToastKind.Success);
                    // Loading leaves a lot of short-lived garbage (COM wrappers, task XML, old rows): collected once the
                    // transition is over and off the UI thread, so it never costs an animation frame.
                    Anim.Delay(900, () => ThreadPool.QueueUserWorkItem(_ => GC.Collect(2, GCCollectionMode.Optimized, false)));
                });
            }) { IsBackground = true, Name = "inventory" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        /// <summary>Only the running processes again (they change by the minute, the rest does not).</summary>
        public static void LoadProcs(IHost host, Control ui)
        {
            if (Loading) return;
            State(true);
            var task = host.BeginTask(L.T("Обновляю процессы…", "Refreshing processes…"), 1, 1500);
            var known = new HashSet<string>(Icons.Keys, StringComparer.OrdinalIgnoreCase);
            var starters = Starters(Startup, Tasks, Services);
            var t = new Thread(() =>
            {
                List<ProcInfo> list = null;
                var icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
                string error = null;
                try
                {
                    list = ProcessList.Load();
                    ProcessList.MarkAutorun(list, starters);
                    Reading.Extract(list.Select(p => p.IconPath), known, icons);
                }
                catch (Exception ex) { error = ex.Message; }
                Post(ui, () =>
                {
                    foreach (var kv in icons) Icons[kv.Key] = kv.Value;
                    if (list != null) Procs = list;
                    State(false);
                    if (Changed != null) Changed(true);
                    host.EndTask(task, error == null);
                    if (again) { again = false; Load(host, ui, true); }
                    if (error != null) host.ShowToast(L.T("Не удалось прочитать: ", "Could not read: ") + error, ToastKind.Error);
                });
            }) { IsBackground = true, Name = "processes" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        static void Post(Control ui, Action a)
        {
            try { ui.BeginInvoke((MethodInvoker)delegate { a(); }); }
            catch (InvalidOperationException) { } // the window was closed meanwhile
        }

        /// <summary>Programs started by an enabled entry.</summary>
        static HashSet<string> Starters(params List<AutorunItem>[] lists)
        {
            return new HashSet<string>(lists.SelectMany(l => l).Where(i => i.Enabled && i.ExePath.Length > 0 && !PathUtil.IsHost(i.ExePath)).Select(i => i.ExePath),
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>One reading of everything, on background threads.</summary>
        class Reading
        {
            public List<AutorunItem> Startup = new List<AutorunItem>(), Tasks = new List<AutorunItem>(), Services = new List<AutorunItem>();
            public List<ProcInfo> Procs = new List<ProcInfo>();
            public readonly Dictionary<string, Bitmap> Icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Errors = new List<string>();
            /// <summary>Whose registry could not be read: what they have is not all in the lists.</summary>
            public readonly List<string> Closed = new List<string>();
            public BootTime Boot;
            public int Fresh, People;

            readonly HashSet<SourceKind> failed = new HashSet<SourceKind>();
            int ended;

            /// <summary>Runs a reader on its own STA thread (shortcuts and the Task Scheduler are COM).</summary>
            Thread Job(string what, SourceKind? kind, Action<float> progress, Action act)
            {
                var t = new Thread(() =>
                {
                    try { act(); }
                    catch (Exception ex)
                    {
                        lock (Errors)
                        {
                            Errors.Add(what + " (" + ex.Message + ")");
                            if (kind.HasValue) failed.Add(kind.Value);
                        }
                    }
                    progress(Interlocked.Increment(ref ended) / 8f);
                })
                { IsBackground = true, Name = what, Priority = ThreadPriority.BelowNormal };   // the window's animation goes first
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                return t;
            }

            public void All(HashSet<string> known, Action<float> progress)
            {
                // Programs may have been updated or replaced since the last reading.
                try { if (!Loaded) Hive.CleanUp(); } catch { }   // (tried again at the next start)
                Signature.Reset();
                PathUtil.Reset();
                List<AutorunItem> reg = new List<AutorunItem>(), files = new List<AutorunItem>(), packs = new List<AutorunItem>();
                var procIcons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
                // The sources do not depend on each other: side by side they take as long as the slowest one.
                // (But for one thing: where a user's startup folder is stands in the registry, which is opened once for both.)
                var places = new Dictionary<string, StartupFolderSource.Place>();
                var opened = new ManualResetEvent(false);
                Action<Microsoft.Win32.RegistryKey, UserProfile> also = (root, user) => { try { places[user.Sid] = StartupFolderSource.PlaceOf(root, user); } catch { } };
                var jobs = new[]
                {
                    Job(L.T("реестр", "registry"), SourceKind.Registry, progress, () => { try { reg = RegistryRunSource.Load(also, () => opened.Set()); } finally { opened.Set(); } Signature.Apply(reg); }),
                    Job(L.T("папки автозагрузки", "startup folders"), SourceKind.StartupFolder, progress, () => { opened.WaitOne(); files = StartupFolderSource.Load(places); Signature.Apply(files); }),
                    Job(L.T("приложения из пакетов", "app packages"), SourceKind.Packaged, progress, () => { packs = PackagedAppSource.Load(); Signature.Apply(packs); }),
                    Job(L.T("планировщик", "task scheduler"), SourceKind.Task, progress, () => { Tasks = TaskSchedulerSource.Load(); Signature.Apply(Tasks); }),
                    Job(L.T("службы", "services"), SourceKind.Service, progress, () => { Services = ServiceSource.Load(); Signature.Apply(Services); }),
                    Job(L.T("процессы", "processes"), null, progress, () => { Procs = ProcessList.Load(); Extract(Procs.Select(p => p.IconPath), known, procIcons); }),
                    Job(L.T("время запуска", "start time"), null, progress, () => Boot = BootTime.Last()),
                };
                foreach (var j in jobs) j.Join();
                Startup = reg.Concat(files).Concat(packs).ToList();
                foreach (var kv in procIcons) Icons[kv.Key] = kv.Value;
                ProcessList.MarkAutorun(Procs, Starters(Startup, Tasks, Services));
                var all = Startup.Concat(Tasks).Concat(Services).ToList();
                Extract(all.Select(i => i.IconPath), known, Icons);
                try { People = Math.Max(1, UserProfile.All().Count); } catch { People = 1; }
                if (UserShell.IsElevated)
                    try { Closed.AddRange(UserProfile.All().Where(u => HiveRoot.Unread(u.Sid)).Select(u => u.Name)); } catch { }
                // Neither may spoil the lists: without them only the measurements and the "new" marks are missing.
                try { StartupReports.Apply(Startup.Concat(Tasks)); } catch { }
                try { Fresh = Seen.Look(all, failed); } catch { }
                progress(1);
            }

            /// <summary>A Store app's picture, no larger than it is ever drawn.</summary>
            static Bitmap Picture(string path)
            {
                using (var src = new Bitmap(path))
                {
                    int size = Math.Min(48, Math.Max(src.Width, src.Height));
                    var b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(b))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        float k = size / (float)Math.Max(src.Width, src.Height);
                        g.DrawImage(src, new RectangleF((size - src.Width * k) / 2, (size - src.Height * k) / 2, src.Width * k, src.Height * k));
                    }
                    return b;
                }
            }

            public static void Extract(IEnumerable<string> paths, HashSet<string> known, Dictionary<string, Bitmap> into)
            {
                foreach (string path in paths)
                {
                    if (string.IsNullOrEmpty(path) || known.Contains(path) || into.ContainsKey(path)) continue;
                    if (!PathUtil.SafeExists(path) && !Directory.Exists(path)) continue;
                    try
                    {
                        var bmp = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? Picture(path) : Native.GetIcon(path, false);
                        if (bmp != null) into[path] = bmp;
                    }
                    catch { }
                }
            }
        }
    }
}
