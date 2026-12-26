using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>What runs now, and which of it started by itself.</summary>
    class ProcessPage : ListPage
    {
        readonly Segmented filter;
        readonly FlatButton btnEnd = Button("@close", ButtonKind.Danger), btnInfo = Button("@info"), btnFile = Button("@folder");
        readonly ToolStripMenuItem miInfo, miEnd, miFile, miCopy, miWeb, miVirus;

        public ProcessPage(IHost host) : base(host,
            new Column(190, 150) { Cap = 0.4f, Grow = 3 }, new Column(72, 60) { Number = true, Grow = 0.4f }, new Column(100, 84) { Number = true, Grow = 0.4f },
            new Column(130, 90) { Cap = 0.22f, Grow = 1.5f }, new Column(110, 76) { Grow = 0.4f }, new Column(190, 110) { Path = true, Grow = 3 })
        {
            filter = new Segmented(new[] { "", "" }, new[] { "", "" }, 0);
            filter.SelectedIndexChanged += (s, e) => Transition.Through(ListHost, Render, filter.Side, true);
            Filters.Add(filter);
            btnEnd.Click += (s, e) => Remove();
            btnInfo.Click += (s, e) => Open();
            btnFile.Click += (s, e) => ShowFile();
            Actions.AddRange(new[] { btnEnd, btnInfo, btnFile });
            Assemble();
            miInfo = MenuItem("@info", Open);
            miEnd = MenuItem("@close", Remove);
            Menu.Items.Add(new ToolStripSeparator());
            miFile = MenuItem("@folder", ShowFile);
            miCopy = MenuItem("@copy", () => { if (One != null) CopyText(One.Path); });
            miWeb = MenuItem("@globe", () => { if (One != null) Lookup.Web(Host, One.Name, One.Path, One.Publisher); });
            miVirus = MenuItem("@shield", () => { if (One != null) Lookup.VirusTotal(Host, this, One.Path); });

            Lv.Icons = Inventory.Icons;
            Lv.DotColumn = 4;
            Lv.SortColumn = 2;
            Lv.SortDesc = true;
            Lv.SortBy = (tag, c) =>
            {
                var p = (ProcInfo)tag;
                return c == 1 ? p.Pid : c == 2 ? p.Memory : c == 4 ? (IComparable)(p.Autorun ? 0 : 1) : null;
            };
            Inventory.Changed += onlyProcs => { if (!IsDisposed) DataChanged(); };
            Inventory.StateChanged += () => { if (!IsDisposed) UpdateButtons(); };
        }

        ProcInfo One { get { var r = Lv.FirstChosen; return r != null ? (ProcInfo)r.Tag : null; } }

        public override void ApplyLanguage()
        {
            filter.SetTexts(new[] { L.T("Все", "All"), L.T("Из автозапуска", "From startup") });
            Tip.SetToolTip(filter, L.T("Из автозапуска — программы, у которых есть включённая запись на первых трёх вкладках", "From startup: programs with an enabled entry on the first three tabs"), L.T("Что показывать", "What to show"));
            Tip.SetToolTip(btnEnd, L.T("Закрыть программу сразу: несохранённое пропадёт (Del)", "Close the program at once: unsaved work is lost (Del)"));
            Tip.SetToolTip(btnInfo, L.T("Файл, подпись, версия, SHA-256 (двойной щелчок)", "File, signature, version, SHA-256 (double click)"));
            Tip.SetToolTip(btnFile, L.T("Показать файл в Проводнике", "Show the file in Explorer"));
            Tip.SetToolTip(BtnRefresh, L.T("Прочитать процессы заново (F5)", "Read the processes again (F5)"), L.T("Обновить", "Refresh"));
            Search.SetCue(L.T("Поиск", "Search"));
            miInfo.Text = L.T("Подробнее", "Details");
            miEnd.Text = L.T("Завершить", "End");
            miFile.Text = L.T("Показать файл", "Show the file");
            miCopy.Text = L.T("Копировать путь", "Copy the path");
            miWeb.Text = L.T("Найти в интернете", "Search the web");
            miVirus.Text = L.T("Проверить на VirusTotal", "Check on VirusTotal");
            Lv.SetTitles(L.T("Имя", "Name"), "PID", L.T("Память", "Memory"), L.T("Издатель", "Publisher"), L.T("Автозапуск", "Startup"), L.T("Путь", "Path"));
            if (Inventory.Loaded) Render();
            LayoutToolbar();
        }

        protected override string[] Captions() { return new[] { L.T("Завершить", "End"), L.T("Подробнее", "Details"), L.T("Файл", "File") }; }

        protected override void Render()
        {
            if (!Inventory.Loaded) return;
            // (By its program too: Windows gives a number away again once a process has ended.)
            Func<object, string> key = tag => ((ProcInfo)tag).Pid + "|" + ((ProcInfo)tag).Name + "|" + ((ProcInfo)tag).Path;
            var chosen = new HashSet<string>(SelectedRows.Select(r => key(r.Tag)));
            string q = Search.Text.Trim(), yes = L.T("Да", "Yes");
            var rows = new List<Row>();
            foreach (var p in Inventory.Procs)
            {
                if (filter.SelectedIndex == 1 && !p.Autorun) continue;
                if (!Matches(q, p.Name, p.Path, p.Publisher, p.Pid.ToString())) continue;
                rows.Add(new Row(p, p.Name, p.Pid.ToString(), L.Size(p.Memory), p.Publisher, p.Autorun ? yes : "", p.Path));
            }
            Lv.EmptyGlyph = q.Length > 0 ? "@search" : "@pulse";
            Lv.EmptyText = q.Length > 0 ? NotFound(q) : L.T("Процессов нет", "No processes");
            Fill(rows, tag => chosen.Contains(key(tag)), filter.SelectedIndex + "|" + q);
        }

        protected override void UpdateActions()
        {
            int n = SelectedRows.Count;
            var p = One;
            btnEnd.Enabled = miEnd.Enabled = n > 0 && !Inventory.Loading;
            btnInfo.Enabled = miInfo.Enabled = miWeb.Enabled = n == 1;
            btnFile.Enabled = miFile.Enabled = miCopy.Enabled = miVirus.Enabled = n == 1 && p.Path.Length > 0;
        }

        public override string Status
        {
            get
            {
                if (!Inventory.Loaded) return L.T("Читаю…", "Reading…");
                var shown = Lv.Rows.Select(r => (ProcInfo)r.Tag).ToList();
                return L.T("Процессов: ", "Processes: ") + shown.Count + L.T("  ·  из автозапуска: ", "  ·  from startup: ") + shown.Count(p => p.Autorun)
                    + L.T("  ·  память: ", "  ·  memory: ") + L.Size(shown.Sum(p => p.Memory));
            }
        }

        public override void RefreshData()
        {
            if (Inventory.Loaded) Inventory.LoadProcs(Host, this);
            else Inventory.Load(Host, this);
        }

        protected override void Remove()
        {
            if (Inventory.Loading) return;
            int self;
            using (var me = Process.GetCurrentProcess()) self = me.Id;
            var rows = SelectedRows.Where(r => ((ProcInfo)r.Tag).Pid != self).ToList();
            if (rows.Count == 0) return;
            var first = (ProcInfo)rows[0].Tag;
            if (!ThemedDialog.Confirm(Host.Window, L.T("Завершить процесс?", "End the process?"),
                    (rows.Count == 1 ? L.Quote(first.Name) + " (PID " + first.Pid + ")" : L.T("Выбрано процессов: ", "Processes selected: ") + rows.Count)
                    + L.T("\n\nНесохранённые данные в нём пропадут.", "\n\nUnsaved data in it will be lost."), L.T("Завершить", "End"), "@close", true)) return;
            if (!StillThere(rows)) return;
            var gone = new List<Row>();
            var names = new List<string>();
            var errors = new List<string>();
            Host.Window.UseWaitCursor = true;
            foreach (var row in rows)
            {
                var p = (ProcInfo)row.Tag;
                try
                {
                    ProcessList.Kill(p);
                    Inventory.Procs.Remove(p);
                    gone.Add(row);
                    names.Add(p.Name);
                }
                catch (Exception ex) { errors.Add(p.Name + ": " + ex.Message); }
            }
            Host.Window.UseWaitCursor = false;
            FadeOut(gone);
            if (errors.Count > 0) ReportErrors(errors);
            else Host.ShowToast(Describe(names, L.T("завершён", "ended"), L.T("Завершено процессов: ", "Processes ended: ")), ToastKind.Success);
        }

        void ShowFile() { if (One != null) Places.ShowFile(Host, One.Path); }
        protected override void Open() { if (SelectedRows.Count == 1) DetailsForm.ShowFor(Host, this, One); }
    }
}
