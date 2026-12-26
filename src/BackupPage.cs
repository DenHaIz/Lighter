using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>What was deleted here, with a way back.</summary>
    class BackupPage : ListPage
    {
        readonly FlatButton btnBack = Button("@undo"), btnDrop = Button("@trash", ButtonKind.Danger), btnFile = Button("@folder");
        readonly ToolStripMenuItem miBack, miDrop, miFile, miCopy;
        List<BackupEntry> copies;
        string error;
        bool reading;
        /// <summary>How many copies were put back or deleted here.</summary>
        int changes;

        public BackupPage(IHost host) : base(host,
            new Column(190, 150) { Cap = 0.42f, Grow = 3 }, new Column(150, 110) { Cap = 0.22f, Grow = 1.5f }, new Column(104, 80) { Cap = 0.16f },
            new Column(130, 110) { Number = true, Grow = 0.6f }, new Column(190, 110) { Path = true, Grow = 3 })
        {
            btnBack.Click += (s, e) => PutBack();
            btnDrop.Click += (s, e) => Remove();
            btnFile.Click += (s, e) => ShowFile();
            Actions.AddRange(new[] { btnBack, btnDrop, btnFile });
            Assemble();
            miBack = MenuItem("@undo", PutBack);
            miFile = MenuItem("@folder", ShowFile);
            miCopy = MenuItem("@copy", () => { if (One != null) CopyText(One.Command.Length > 0 ? One.Command : One.From); });
            Menu.Items.Add(new ToolStripSeparator());
            miDrop = MenuItem("@trash", Remove);
            Lv.SortColumn = 3;
            Lv.SortDesc = true;
            Lv.SortBy = (tag, c) => c == 3 ? (IComparable)((BackupEntry)tag).When : null;
            Inventory.StateChanged += () => { if (!IsDisposed) UpdateButtons(); };
        }

        BackupEntry One { get { var r = Lv.FirstChosen; return r != null ? (BackupEntry)r.Tag : null; } }

        public override void ApplyLanguage()
        {
            Tip.SetToolTip(btnBack, L.T("Запись вернётся на своё место такой, какой была. Копия после этого не нужна и удаляется (Enter)", "The entry goes back to its place as it was. The copy is then no longer needed and is deleted (Enter)"));
            Tip.SetToolTip(btnDrop, L.T("Удалить копию навсегда (Del)", "Delete the copy for good (Del)"));
            Tip.SetToolTip(btnFile, L.T("Показать файл копии в Проводнике", "Show the copy in Explorer"));
            Tip.SetToolTip(BtnRefresh, L.T("Прочитать копии заново (F5)", "Read the copies again (F5)"), L.T("Обновить", "Refresh"));
            Search.SetCue(L.T("Поиск", "Search"));
            miBack.Text = L.T("Вернуть", "Put back");
            miDrop.Text = L.T("Удалить навсегда", "Delete for good");
            miFile.Text = L.T("Показать файл", "Show the file");
            miCopy.Text = L.T("Копировать команду", "Copy the command");
            Lv.SetTitles(L.T("Имя", "Name"), L.T("Что это", "What it is"), L.T("Пользователь", "User"), L.T("Удалено", "Deleted"), L.T("Команда", "Command"));
            if (copies != null || error != null) Render();
            LayoutToolbar();
        }

        protected override string[] Captions() { return new[] { L.T("Вернуть", "Put back"), L.T("Удалить навсегда", "Delete for good"), L.T("Файл", "File") }; }

        protected override void FirstActivate() { }

        /// <summary>Read every time the tab opens: something may have been deleted on the other tabs meanwhile.</summary>
        protected override void OnActivated()
        {
            base.OnActivated();
            Read(false);
        }

        public override void RefreshData() { Read(true); }

        void Read(bool asked)
        {
            if (reading) return;
            reading = true;
            int began = changes;
            new Thread(() =>
            {
                List<BackupEntry> list = null;
                string why = null;
                try { list = Backup.List(); }
                catch (Exception ex) { why = ex.Message; }
                Post(() =>
                {
                    reading = false;
                    // Something was put back or deleted meanwhile: what was read is already old.
                    if (began != changes) { Read(asked); return; }
                    bool same = copies != null && list != null && why == error && copies.Select(c => c.Path).SequenceEqual(list.Select(c => c.Path));
                    copies = list ?? new List<BackupEntry>();
                    error = why;
                    if (!same) DataChanged();
                    if (asked) Host.ShowToast(why ?? L.T("Список обновлён", "List refreshed"), why != null ? ToastKind.Error : ToastKind.Success);
                });
            }) { IsBackground = true, Name = "copies" }.Start();
        }

        protected override void Render()
        {
            if (copies == null) return;
            var chosen = new HashSet<string>(SelectedRows.Select(r => ((BackupEntry)r.Tag).Path));
            string q = Search.Text.Trim();
            var rows = new List<Row>();
            foreach (var c in copies)
            {
                if (!Matches(q, c.Name, c.TypeText, c.Owner, c.Command, c.From)) continue;
                rows.Add(new Row(c, c.Name, c.TypeText, c.Owner, L.When(c.When), c.Command.Length > 0 ? c.Command : c.From));
            }
            Lv.EmptyGlyph = error != null ? "@error" : q.Length > 0 ? "@search" : "@history";
            Lv.EmptyText = error ?? (q.Length > 0 ? NotFound(q) : L.T("Здесь появятся копии удалённых записей. Любую можно вернуть", "Copies of deleted entries will appear here. Any of them can be put back"));
            Fill(rows, tag => chosen.Contains(((BackupEntry)tag).Path), q);
        }

        protected override void UpdateActions()
        {
            int n = SelectedRows.Count;
            btnBack.Enabled = miBack.Enabled = n > 0 && !Inventory.Loading;
            btnDrop.Enabled = miDrop.Enabled = n > 0;
            btnFile.Enabled = miFile.Enabled = miCopy.Enabled = n == 1;
        }

        public override string Status
        {
            get
            {
                if (copies == null) return "";   // for some milliseconds
                return copies.Count == 0 ? L.T("Копий нет", "No copies") : L.T("Копий: ", "Copies: ") + copies.Count;
            }
        }

        protected override void Open() { PutBack(); }

        void PutBack()
        {
            if (Inventory.Loading) return;
            var rows = SelectedRows;
            if (rows.Count == 0) return;
            var names = new List<string>();
            var errors = new List<string>();
            var done = new List<Row>();
            bool replaced = false;
            foreach (var row in rows)
            {
                var c = (BackupEntry)row.Tag;
                try
                {
                    string there = Backup.InTheWay(c);
                    if (there != null)
                    {
                        if (!ThemedDialog.Confirm(Host.Window, L.T("Заменить?", "Replace?"), L.Quote(c.Name) + "\n\n" + there + (c.Command.Length > 0 ? L.T("\nВернётся: ", "\nWill be put back: ") + c.Command : "")
                                + L.T("\n\nТо, что там сейчас, тоже сохранится в копиях.", "\n\nA copy of what is there now is kept too."),
                                L.T("Заменить", "Replace"), "@undo", false)) continue;
                        if (row.List != Lv) break;
                    }
                    Backup.Restore(c);
                    copies.Remove(c);
                    changes++;
                    if (there != null) replaced = true;
                    done.Add(row);
                    names.Add(c.Name);
                }
                catch (Exception ex) { errors.Add(c.Name + ": " + ex.Message); }
            }
            if (done.Count > 0) FadeOut(done);
            if (errors.Count > 0) ReportErrors(errors);
            else if (names.Count > 0) Host.ShowToast(Describe(names, L.T("снова на своём месте", "is back in its place"), L.T("Возвращено записей: ", "Entries put back: ")), ToastKind.Success);
            if (done.Count > 0) Inventory.Load(Host, this, true);
            if (replaced) Anim.Delay(700, () => Read(false));   // what was there has a copy of its own now
        }

        protected override void Remove()
        {
            var rows = SelectedRows;
            if (rows.Count == 0) return;
            if (!ThemedDialog.Confirm(Host.Window, L.T("Удалить навсегда?", "Delete for good?"),
                    (rows.Count == 1 ? L.Quote(((BackupEntry)rows[0].Tag).Name) : L.T("Выбрано копий: ", "Copies selected: ") + rows.Count)
                    + L.T("\n\nВернуть запись после этого будет не из чего.", "\n\nThere will be nothing left to put the entry back from."), L.T("Удалить", "Delete"), "@trash", true)) return;
            if (rows.Any(r => r.List != Lv)) return;
            var errors = new List<string>();
            var done = new List<Row>();
            foreach (var row in rows)
            {
                var c = (BackupEntry)row.Tag;
                try { Backup.Forget(c); copies.Remove(c); changes++; done.Add(row); }
                catch (Exception ex) { errors.Add(c.Name + ": " + ex.Message); }
            }
            FadeOut(done);
            if (errors.Count > 0) ReportErrors(errors);
        }

        void ShowFile() { if (One != null) Places.ShowFile(Host, One.Path); }
    }
}
