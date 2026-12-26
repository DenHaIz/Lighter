using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Lighter
{
    enum AutorunTab { Startup, Tasks, Services }

    /// <summary>Entries that start by themselves: the startup places, the Task Scheduler or the services.</summary>
    class AutorunPage : ListPage
    {
        const int ThirdParty = 0, New = 1, Unsigned = 2, All = 3;
        const int ColState = 1, ColImpact = 3;

        readonly AutorunTab kind;
        readonly Segmented filter;
        readonly FlatButton btnUser = Button("@id"), btnToggle = Button("@pause"), btnDelete = Button("@trash", ButtonKind.Danger),
            btnInfo = Button("@info"), btnFile = Button("@folder");
        readonly ContextMenuStrip users = new ContextMenuStrip();
        readonly ToolStripMenuItem miInfo, miOn, miOff, miDelay, miDelete, miFile, miEntry, miCopy, miWeb, miVirus;
        /// <summary>Show only this user's entries (see AutorunItem.UserKey); null: everyone's.</summary>
        string user;

        public AutorunPage(IHost host, AutorunTab kind) : base(host,
            new Column(190, 140) { Cap = 0.42f, Grow = 3 }, new Column(140, 64) { Grow = 0.4f }, new Column(144, 104) { Cap = 0.2f, Grow = 1.5f },
            new Column(96, 72) { Cap = 0.18f, Grow = 0.6f }, new Column(104, 80) { Cap = 0.16f, Grow = 0.8f }, new Column(190, 110) { Path = true, Grow = 3 })
        {
            this.kind = kind;
            filter = new Segmented(new[] { "", "", "", "" }, new[] { "", "", "", "" }, ThirdParty);
            filter.SelectedIndexChanged += (s, e) => Transition.Through(ListHost, Render, filter.Side, true);
            btnUser.Click += (s, e) => ShowUsers();
            btnToggle.Click += (s, e) => Space();
            btnDelete.Click += (s, e) => Remove();
            btnInfo.Click += (s, e) => Open();
            btnFile.Click += (s, e) => ShowFile();
            Filters.Add(filter);
            Filters.Add(btnUser);
            Spare = btnUser;
            Unneeded.Add(btnUser);
            btnUser.Visible = false;
            Actions.Add(btnToggle);
            // Services are only switched off, never deleted.
            if (kind != AutorunTab.Services) Actions.Add(btnDelete);
            Actions.Add(btnInfo);
            Actions.Add(btnFile);
            Assemble();

            miInfo = MenuItem("@info", Open);
            Menu.Items.Add(new ToolStripSeparator());
            miOn = MenuItem("@play", () => Toggle(SelectedRows, true));
            miOff = MenuItem("@pause", () => Toggle(SelectedRows, false));
            miDelay = MenuItem("@timer", Delay);
            miDelete = MenuItem("@trash", Remove);
            miDelay.Visible = kind == AutorunTab.Services;
            miDelete.Visible = kind != AutorunTab.Services;
            Menu.Items.Add(new ToolStripSeparator());
            miFile = MenuItem("@folder", ShowFile);
            miEntry = MenuItem("@open", () => { if (One != null) Places.Open(Host, One); });
            miCopy = MenuItem("@copy", () => { if (One != null) CopyText(One.Command); });
            miWeb = MenuItem("@globe", () => { if (One != null) Lookup.Web(Host, One.Name, One.SignPath, One.PublisherText); });
            miVirus = MenuItem("@shield", () => { if (One != null) Lookup.VirusTotal(Host, this, One.SignPath); });

            Lv.Icons = Inventory.Icons;
            Lv.SwitchColumn = ColState;
            Lv.DotColumn = 2;
            Lv.DefaultGlyph = "@window";
            Lv.Switched += (row, on) => Toggle(new List<Row> { row }, on);
            Lv.SortBy = (tag, column) =>
            {
                var it = (AutorunItem)tag;
                if (column == ColState) return it.CanToggle ? it.Enabled ? it.Delayed ? 1 : 0 : 2 : -1;
                if (column == ColImpact && kind == AutorunTab.Startup) return it.Enabled && it.Impact != null ? (IComparable)((long)it.Impact.Level * 100000000000L + it.Impact.CpuMs * 1000 + it.Impact.Disk / 1024) : null;
                return null;
            };
            // (The first click puts what slows the start down most at the top.)
            Lv.Columns[ColImpact].Number = kind == AutorunTab.Startup;
            Inventory.Changed += onlyProcs => { if (!onlyProcs && !IsDisposed) { ShowUserButton(); DataChanged(); } };
            Inventory.StateChanged += () => { if (!IsDisposed) UpdateButtons(); };
        }

        List<AutorunItem> Items
        {
            get { return kind == AutorunTab.Startup ? Inventory.Startup : kind == AutorunTab.Tasks ? Inventory.Tasks : Inventory.Services; }
        }

        public bool HasNew { get { return Items.Any(i => i.IsNew); } }

        /// <summary>Only the entries that appeared lately.</summary>
        public void ShowNew()
        {
            // (Whoever they belong to and whatever was looked for.)
            bool narrowed = user != null || Search.Text.Length > 0;
            user = null;
            Search.Text = "";
            ShowUserButton();
            if (filter.SelectedIndex != New) filter.SelectedIndex = New;
            else if (narrowed) DataChanged();
        }

        // ---------- texts ----------

        public override void ApplyLanguage()
        {
            filter.SetTexts(new[] { L.T("Сторонние", "Third-party"), L.T("Новые", "New"), L.T("Без подписи", "Unsigned"), L.T("Все", "All") });
            Tip.SetToolTip(filter, L.T("Сторонние — без компонентов Windows.\nНовые — появились за последние 7 дней (с первого запуска Lighter).\nБез подписи — файл не подписан или подпись недействительна: стоит проверить.",
                "Third-party: without Windows components.\nNew: appeared in the last 7 days (since Lighter first ran).\nUnsigned: the file has no valid signature, worth a look."), L.T("Что показывать", "What to show"));
            NameUserTip();
            Tip.SetToolTip(btnToggle, L.T("Запись остаётся на месте и включается обратно в один щелчок (Пробел)", "The entry stays and is turned back on with one click (Space)"));
            Tip.SetToolTip(btnDelete, L.T("Копия сохраняется на вкладке «Копии», оттуда запись можно вернуть (Del)", "A copy is kept on the Backups tab, the entry can be put back from there (Del)"));
            Tip.SetToolTip(btnInfo, L.T("Файл, подпись, версия, SHA-256, где записано (двойной щелчок)", "File, signature, version, SHA-256, where it is written (double click)"));
            Tip.SetToolTip(btnFile, L.T("Показать файл в Проводнике", "Show the file in Explorer"));
            Tip.SetToolTip(BtnRefresh, L.T("Прочитать всё заново (F5)", "Read everything again (F5)"), L.T("Обновить", "Refresh"));
            Search.SetCue(L.T("Поиск", "Search"));
            miInfo.Text = L.T("Подробнее", "Details");
            miOn.Text = L.T("Включить", "Enable");
            miOff.Text = L.T("Отключить", "Disable");
            miFile.Text = L.T("Показать файл", "Show the file");
            miEntry.Text = kind == AutorunTab.Startup ? L.T("Открыть место записи", "Open where it is written") : kind == AutorunTab.Tasks ? L.T("Открыть Планировщик", "Open Task Scheduler") : L.T("Открыть «Службы»", "Open Services");
            miCopy.Text = L.T("Копировать команду", "Copy the command");
            miWeb.Text = L.T("Найти в интернете", "Search the web");
            miVirus.Text = L.T("Проверить на VirusTotal", "Check on VirusTotal");
            Lv.SetTitles(L.T("Имя", "Name"), kind == AutorunTab.Services ? L.T("Запуск", "Start") : L.T("Состояние", "State"), L.T("Издатель", "Publisher"),
                kind == AutorunTab.Startup ? L.T("Влияние", "Impact") : kind == AutorunTab.Tasks ? L.T("Когда", "When") : L.T("Сейчас", "Now"),
                kind == AutorunTab.Startup ? L.T("Пользователь", "User") : L.T("От имени", "Runs as"), L.T("Команда", "Command"));
            ShowUserButton();
            if (Inventory.Loaded) Render();
            UpdateButtons();
            LayoutToolbar();
        }

        protected override string[] Captions()
        {
            string toggle = AnyOn ? L.T("Отключить", "Disable") : L.T("Включить", "Enable");
            string delete = AllReset ? L.T("Сбросить", "Reset") : L.T("Удалить", "Delete");
            string info = L.T("Подробнее", "Details"), file = L.T("Файл", "File");
            return kind == AutorunTab.Services ? new[] { toggle, info, file } : new[] { toggle, delete, info, file };
        }

        // ---------- users ----------

        static string UserText(string key)
        {
            return key == null ? L.T("Все пользователи", "All users") : key == AutorunItem.EveryoneKey ? L.T("Для всех", "Everyone") : key;
        }

        /// <summary>(In a narrow window the button has no words: the note tells whose entries are shown.)</summary>
        void NameUserTip()
        {
            Tip.SetToolTip(btnUser, L.T("Записи только одного пользователя этого ПК", "The entries of one user of this PC only"),
                L.T("Пользователь", "User") + (user == null ? "" : ": " + UserText(user)));
        }

        /// <summary>One person on the PC: nobody to choose between.</summary>
        void ShowUserButton()
        {
            bool need = Inventory.People > 1 || user != null;
            if (need) Unneeded.Remove(btnUser); else Unneeded.Add(btnUser);
            btnUser.Visible = need;
            SpareText = UserText(user);
            btnUser.Tint = user == null ? (Func<System.Drawing.Color>)null : () => Theme.Current.AccentInk;
            NameUserTip();
            LayoutToolbar();
        }

        void ShowUsers()
        {
            users.Items.Clear();
            var cmp = StringComparer.CurrentCultureIgnoreCase;
            var keys = new List<string> { null };
            keys.AddRange(Items.Select(i => i.UserKey).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k == AutorunItem.EveryoneKey ? 0 : 1).ThenBy(k => k, cmp));
            foreach (string k in keys)
            {
                string key = k;
                var mi = new ToolStripMenuItem(UserText(key)) { Tag = string.Equals(key, user, StringComparison.OrdinalIgnoreCase) ? "@check" : "" };
                mi.Click += (s, e) =>
                {
                    if (string.Equals(key, user, StringComparison.OrdinalIgnoreCase)) return;
                    user = key;
                    Transition.CrossFade(new Control[] { Toolbar, ListHost }, () => { ShowUserButton(); Render(); }, 200);
                };
                users.Items.Add(mi);
                if (key == null && keys.Count > 1) users.Items.Add(new ToolStripSeparator());
            }
            ThemedRenderer.Dress(users);
            users.Show(btnUser, new Point(0, btnUser.Height + S(4)));
        }

        // ---------- rows ----------

        bool Passes(AutorunItem it)
        {
            if (filter.SelectedIndex == ThirdParty && it.IsSystem) return false;
            if (filter.SelectedIndex == New && !it.IsNew) return false;
            if (filter.SelectedIndex == Unsigned && !it.Unsigned) return false;
            return user == null || string.Equals(it.UserKey, user, StringComparison.OrdinalIgnoreCase);
        }

        string[] Cells(AutorunItem it)
        {
            string third = kind == AutorunTab.Startup ? it.Enabled && it.Impact != null ? it.Impact.Text : "" : kind == AutorunTab.Tasks ? it.TriggersText : it.RunningText;
            return new[] { it.Name, it.StateText, it.PublisherText, third, it.UserName, it.Command };
        }

        protected override void Render()
        {
            if (!Inventory.Loaded) return;
            var chosen = new HashSet<string>(SelectedRows.Select(r => ((AutorunItem)r.Tag).Key));
            string q = Search.Text.Trim();
            var rows = new List<Row>();
            int hidden = 0;   // of the chosen user, by the first filter
            foreach (var it in Items)
            {
                if (!Passes(it))
                {
                    if (it.IsSystem && (user == null || string.Equals(it.UserKey, user, StringComparison.OrdinalIgnoreCase))) hidden++;
                    continue;
                }
                var cells = Cells(it);
                if (!Matches(q, cells[0], cells[2], cells[4], cells[5], it.Location, it.ExePath)) continue;
                rows.Add(new Row(it, cells));
            }
            if (q.Length > 0) { Lv.EmptyGlyph = "@search"; Lv.EmptyText = NotFound(q); }
            else if (filter.SelectedIndex == New) { Lv.EmptyGlyph = "@check"; Lv.EmptyText = user != null ? L.T("У этого пользователя за 7 дней ничего нового", "Nothing new for this user in the last 7 days") : L.T("За последние 7 дней ничего нового не появилось", "Nothing new appeared in the last 7 days"); }
            else if (filter.SelectedIndex == Unsigned) { Lv.EmptyGlyph = "@check"; Lv.EmptyText = user != null ? L.T("У этого пользователя все файлы подписаны", "Every file of this user is signed") : L.T("Все файлы здесь подписаны", "Every file here is signed"); }
            else if (hidden > 0 && filter.SelectedIndex == ThirdParty)
            {
                Lv.EmptyGlyph = "@check";
                Lv.EmptyText = L.T("Сторонних записей нет. Скрыто фильтром: ", "No third-party entries. Hidden by the filter: ") + hidden;
            }
            else { Lv.EmptyGlyph = "@power"; Lv.EmptyText = L.T("Записей нет", "No entries"); }
            // By key, not by object: a refresh builds new objects for the same entries.
            Fill(rows, tag => chosen.Contains(((AutorunItem)tag).Key), filter.SelectedIndex + "|" + user + "|" + q);
        }

        List<AutorunItem> Selected { get { return SelectedRows.Select(r => (AutorunItem)r.Tag).ToList(); } }
        /// <summary>The one selected entry (the first of several).</summary>
        AutorunItem One { get { var r = Lv.FirstChosen; return r != null ? (AutorunItem)r.Tag : null; } }
        bool AnyOn { get { var s = Selected; return s.Any(i => i.CanToggle && i.Enabled) || !s.Any(i => i.CanToggle); } }
        bool AllReset { get { var s = Selected; return s.Count > 0 && s.All(i => i.ResetToDefault); } }

        protected override void UpdateActions()
        {
            var s = Selected;
            // Nothing is changed while the lists are being read: what was read would overwrite it on the screen.
            bool free = !Inventory.Loading, one = s.Count == 1;
            btnToggle.Enabled = free && s.Any(i => i.CanToggle);
            if (s.Count > 0) btnToggle.Glyph = AnyOn ? "@pause" : "@play";
            miOn.Enabled = free && s.Any(i => i.CanToggle && !i.Enabled);
            miOff.Enabled = free && s.Any(i => i.CanToggle && i.Enabled);
            btnDelete.Enabled = miDelete.Enabled = free && s.Any(i => i.CanDelete);
            btnDelete.Glyph = AllReset ? "@undo" : "@trash";
            miDelete.Tag = btnDelete.Glyph;
            miDelete.Text = AllReset ? L.T("Вернуть значение Windows", "Put the Windows value back") : L.T("Удалить", "Delete");
            miDelay.Enabled = free && one && s[0].Enabled;
            miDelay.Text = one && s[0].Delayed ? L.T("Запускать сразу", "Start at once") : L.T("Запускать с задержкой", "Start with a delay");
            btnInfo.Enabled = miInfo.Enabled = miEntry.Enabled = miCopy.Enabled = miWeb.Enabled = one;
            btnFile.Enabled = miFile.Enabled = one && s[0].FileExists && s[0].OpenPath.Length > 0;
            miVirus.Enabled = one && s[0].Sig != null && s[0].Sig.State != SigState.NoFile;   // (known since the reading: a dead server is not asked again)
        }

        public override string Status
        {
            get
            {
                if (!Inventory.Loaded) return L.T("Читаю…", "Reading…");
                var shown = Lv.Rows.Select(r => (AutorunItem)r.Tag).ToList();
                int on = shown.Count(i => i.Enabled), bare = shown.Count(i => i.Unsigned), gone = shown.Count(i => !i.FileExists);
                string s = L.T("Показано: ", "Shown: ") + shown.Count + L.T("  ·  включено: ", "  ·  enabled: ") + on;
                if (bare > 0) s += L.T("  ·  без подписи: ", "  ·  unsigned: ") + bare;
                if (gone > 0) s += L.T("  ·  без файла: ", "  ·  file missing: ") + gone;
                if (kind == AutorunTab.Startup && Inventory.Boot != null)
                    s += L.T("  ·  Windows запустилась за ", "  ·  Windows started in ") + (Inventory.Boot.Ms / 1000.0).ToString("0.0", L.Culture) + L.T(" с (", " s (") + L.When(Inventory.Boot.When) + ")";
                return s;
            }
        }

        public override void RefreshData() { Settle(); Inventory.Load(Host, this); }

        // ---------- actions ----------

        protected override void Space()
        {
            // (First what was asked a moment ago: this one is its opposite.)
            Settle();
            var s = Selected;
            if (s.Any(i => i.CanToggle)) Toggle(SelectedRows, !AnyOn);
        }

        bool leaving;

        /// <summary>The window closes: a change that still waits is made now, and a failure is told in a window of its own.</summary>
        public void Finish()
        {
            leaving = true;
            Settle();
            leaving = false;
        }

        /// <summary>A switch that was just turned: the change itself, made once its knob has arrived.</summary>
        Action waiting;

        /// <summary>Makes a change that still waits for its knob (the window closes, something else is about to be changed).</summary>
        public void Settle()
        {
            var now = waiting;
            waiting = null;
            if (now != null) now();
        }

        void Toggle(List<Row> rows, bool on)
        {
            Settle();
            if (Inventory.Loading) { PutBack(rows); return; }
            var asked = rows;
            rows = rows.Where(r => { var it = (AutorunItem)r.Tag; return it.CanToggle && it.Enabled != on; }).ToList();
            if (rows.Count == 0) { PutBack(asked); return; }
            if (!on && kind == AutorunTab.Services && !ThemedDialog.Confirm(Host.Window, L.T("Отключить службу?", "Disable the service?"),
                    (rows.Count == 1 ? L.Quote(((AutorunItem)rows[0].Tag).Name) : L.T("Выбрано служб: ", "Services selected: ") + rows.Count)
                    + L.T("\n\nБез неё может перестать работать Windows или установленная программа. Сейчас служба продолжит работать, но при следующей загрузке не запустится. Включить обратно можно в этом же списке.",
                          "\n\nWindows or an installed program may stop working without it. The service keeps running now but will not start at the next boot. It can be turned back on in this list."),
                    L.T("Отключить", "Disable"), "@pause", false))
            {
                PutBack(rows);
                return;
            }
            if (!StillThere(rows)) { PutBack(rows); return; }
            foreach (var r in rows) Lv.SwitchTo(r, on);
            // The knob glides first: Windows takes up to a tenth of a second for a task, and the movement would stand still.
            Action change = () => Change(rows, on);
            waiting = change;
            Anim.Delay(Switch.Slide + 20, () => { if (waiting == change) Settle(); });
        }

        /// <summary>The knobs go to where their entries are.</summary>
        void PutBack(List<Row> rows)
        {
            foreach (var r in rows) if (r.List == Lv) Lv.SwitchTo(r, ((AutorunItem)r.Tag).Enabled);
        }

        void Change(List<Row> rows, bool on)
        {
            var done = new List<Row>();
            var names = new List<string>();
            var errors = new List<string>();
            foreach (var row in rows)
            {
                var it = (AutorunItem)row.Tag;
                try
                {
                    Autoruns.SetEnabled(it, on);
                    Refresh(row, it);
                    done.Add(row);
                    names.Add(it.Name);
                }
                catch (Exception ex) { errors.Add(it.Name + ": " + ex.Message); }
            }
            if (IsDisposed || Host.Window.IsDisposed) return;
            PutBack(rows);
            Lv.Glow(done, on ? Theme.Current.Success : Theme.Current.Amber);
            UpdateButtons();
            Host.UpdateStatus();
            if (names.Count > 0) Inventory.Remark();
            // Read anew in that fifth of a second: what was read is older than the change.
            if (names.Count > 0 && !StillThere(rows)) Anim.WhenStill(300, () => { if (!IsDisposed) Inventory.ReadAgain(Host, this); });
            if (errors.Count > 0 && leaving) { ThemedDialog.Info(Host.Window, L.T("Не удалось изменить", "Could not change it"), string.Join("\n", errors), true); return; }
            if (errors.Count > 0) { ReportErrors(errors); return; }
            string text = on ? Describe(names, L.T("включено", "enabled"), L.T("Включено записей: ", "Entries enabled: "))
                             : Describe(names, L.T("отключено", "disabled"), L.T("Отключено записей: ", "Entries disabled: "));
            Host.ShowToast(text + (kind == AutorunTab.Services ? L.T(" — со следующей загрузки", " — from the next boot") : ""), ToastKind.Success);
        }

        void Refresh(Row row, AutorunItem it)
        {
            Cells(it).CopyTo(row.Cells, 0);
            Lv.Touch(row);
        }

        void Delay()
        {
            var chosen = SelectedRows;
            if (Inventory.Loading || chosen.Count != 1) return;
            var row = chosen[0];
            var it = (AutorunItem)row.Tag;
            try
            {
                ServiceSource.SetDelayed(it, !it.Delayed);
                Refresh(row, it);
                Lv.Glow(new[] { row }, Theme.Current.Success);
                Host.ShowToast(L.Quote(it.Name) + (it.Delayed ? L.T(" запустится через пару минут после загрузки", " will start a couple of minutes after boot") : L.T(" запустится сразу при загрузке", " will start right at boot")), ToastKind.Success);
            }
            catch (Exception ex) { Host.ShowToast(it.Name + ": " + ex.Message, ToastKind.Error); }
            UpdateButtons();
        }

        protected override void Remove()
        {
            Settle();
            if (Inventory.Loading) return;
            var rows = SelectedRows.Where(r => ((AutorunItem)r.Tag).CanDelete).ToList();
            if (rows.Count == 0)
            {
                var it = One;
                if (it != null && it.Kind == SourceKind.Packaged) Host.ShowToast(L.T("Приложение из Магазина можно только отключить", "A Store app can only be disabled"), ToastKind.Info);
                else if (it != null && it.Kind == SourceKind.Service) Host.ShowToast(L.T("Службы не удаляются, их можно отключить", "Services are not deleted, they can be disabled"), ToastKind.Info);
                return;
            }
            var first = (AutorunItem)rows[0].Tag;
            bool reset = rows.All(r => ((AutorunItem)r.Tag).ResetToDefault);
            string msg = rows.Count > 1 ? L.T("Выбрано записей: ", "Entries selected: ") + rows.Count
                : reset ? L.Quote(first.Name) + L.T("\n\nСейчас: ", "\n\nNow: ") + first.Command + L.T("\nСтанет: ", "\nWill be: ") + first.DefaultValue
                : L.Quote(first.Name) + "\n" + first.Command;
            msg += L.T("\n\nСама программа останется. Копия записи сохранится на вкладке «Копии».", "\n\nThe program itself stays. A copy of the entry is kept on the Backups tab.");
            if (rows.Any(r => ((AutorunItem)r.Tag).KeepsPassword))
                msg += L.T("\n\nВ задании сохранён пароль, в копию он не попадёт. Вернуть задание можно будет только через Планировщик Windows, введя пароль заново. Надёжнее его отключить.",
                           "\n\nThe task keeps a password, which cannot be copied. It can only be put back through Windows Task Scheduler by entering the password again. Disabling it is safer.");
            if (!ThemedDialog.Confirm(Host.Window, reset ? L.T("Вернуть значение Windows?", "Put the Windows value back?") : L.T("Удалить из автозапуска?", "Delete from startup?"), msg,
                    reset ? L.T("Вернуть", "Put back") : L.T("Удалить", "Delete"), reset ? "@undo" : "@trash", !reset)) return;
            if (!StillThere(rows)) return;

            var gone = new List<Row>();
            var names = new List<string>();
            var errors = new List<string>();
            foreach (var row in rows)
            {
                var it = (AutorunItem)row.Tag;
                try
                {
                    Autoruns.Delete(it);
                    Inventory.ListOf(it).Remove(it);
                    gone.Add(row);
                    names.Add(it.Name);
                }
                catch (Exception ex) { errors.Add(it.Name + ": " + ex.Message); }
            }
            FadeOut(gone);
            if (gone.Count > 0) Inventory.Remark();
            if (errors.Count > 0) ReportErrors(errors);
            else if (reset) Host.ShowToast(Describe(names, L.T("снова со значением Windows", "has the Windows value again"), L.T("Возвращено значений Windows: ", "Windows values put back: ")), ToastKind.Success);
            else Host.ShowToast(Describe(names, L.T("удалено. Копия — на вкладке «Копии»", "deleted. A copy is on the Backups tab"), L.T("Удалено записей: ", "Entries deleted: ")), ToastKind.Success);
        }

        void ShowFile()
        {
            if (One != null) Places.ShowFile(Host, One.OpenPath);
        }

        protected override void Open()
        {
            if (SelectedRows.Count == 1) DetailsForm.ShowFor(Host, this, One);
        }
    }
}
