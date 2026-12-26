using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>
    /// A tab with one list: a toolbar (filter at the left, the actions for the selected rows, refresh and search at the
    /// right) and the rows under it. The actions show once something is selected.
    /// </summary>
    abstract class ListPage : Page
    {
        protected readonly Panel Toolbar = new BufferedPanel(), ListHost = new ListFrame(), Content = new BufferedPanel();
        protected readonly SearchBox Search = new SearchBox();
        protected readonly FlatButton BtnRefresh = Button("@refresh", ButtonKind.Ghost);
        protected readonly RowList Lv = new RowList();
        protected readonly SoftTip Tip = new SoftTip();
        protected readonly ContextMenuStrip Menu = new ContextMenuStrip();
        readonly System.Windows.Forms.Timer searchDebounce = new System.Windows.Forms.Timer { Interval = 200 };
        /// <summary>What stands left of the actions (filters), and the actions with their captions; the first gives up its words last.</summary>
        protected readonly List<Control> Filters = new List<Control>();
        protected readonly List<FlatButton> Actions = new List<FlatButton>();
        /// <summary>Of <see cref="Filters"/>: not shown now.</summary>
        protected readonly HashSet<Control> Unneeded = new HashSet<Control>();
        /// <summary>The one of <see cref="Filters"/> that gives up its words too when even bare actions do not fit, and those words.</summary>
        protected FlatButton Spare;
        protected string SpareText = "";
        bool actionsShown, queued, dirty = true;

        protected ListPage(IHost host, params Column[] columns) : base(host)
        {
            Toolbar.Dock = DockStyle.Top;
            Toolbar.Height = S(60);
            Toolbar.Resize += (s, e) => LayoutToolbar();
            BtnRefresh.Click += (s, e) => RefreshData();
            Search.TextChanged += (s, e) => { searchDebounce.Stop(); searchDebounce.Start(); };
            searchDebounce.Tick += (s, e) =>
            {
                searchDebounce.Stop();
                Transition.CrossFade(ListHost, Render, 160);
            };

            Lv.Columns.AddRange(columns);
            Lv.Loading = true;
            Lv.Dock = DockStyle.Fill;
            Lv.ChosenChanged += QueueButtons;
            Lv.Opened += Open;
            Lv.KeyDown += OnListKey;
            Lv.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var row = Lv.RowAt(e.Location);
                if (row == null) return;
                if (!row.Chosen) Lv.ChooseOnly(row);
                ShowMenu(e.Location);
            };
            ListHost.Controls.Add(Lv);
            ListHost.Dock = DockStyle.Fill;
            Content.Padding = new Padding(S(16), 0, S(16), S(4));
            Content.Dock = DockStyle.Fill;
            Content.Controls.Add(ListHost);
            Controls.Add(Content);
            Controls.Add(Toolbar);
        }

        /// <summary>Puts the controls on the toolbar (called once the page has added its own).</summary>
        protected void Assemble()
        {
            foreach (var c in Filters) Toolbar.Controls.Add(c);
            foreach (var b in Actions) { b.Visible = false; Toolbar.Controls.Add(b); }
            Toolbar.Controls.Add(BtnRefresh);
            Toolbar.Controls.Add(Search);
        }

        protected ToolStripMenuItem MenuItem(string glyph, Action click)
        {
            var mi = new ToolStripMenuItem { Tag = glyph };
            mi.Click += (s, e) => click();
            Menu.Items.Add(mi);
            return mi;
        }

        void ShowMenu(Point at)
        {
            UpdateButtons();
            ThemedRenderer.Dress(Menu);
            Menu.Show(Lv, at);
        }

        // ---------- what each page fills in ----------

        /// <summary>The captions of <see cref="Actions"/> as they are now.</summary>
        protected abstract string[] Captions();
        protected abstract void Render();
        /// <summary>Which actions are possible with what is selected.</summary>
        protected abstract void UpdateActions();
        /// <summary>Enter or a double click on a row.</summary>
        protected abstract void Open();
        protected abstract void Remove();
        protected virtual void Space() { }

        // ---------- looks ----------

        public override void ApplyTheme()
        {
            base.ApplyTheme();
            Toolbar.BackColor = Content.BackColor = Theme.Current.Bg;
            ListHost.BackColor = Theme.Current.Surface;
            Search.ApplyTheme();
            Lv.ApplyTheme();
        }

        public override void ApplyScale()
        {
            Toolbar.Height = S(60);
            Content.Padding = new Padding(S(16), 0, S(16), S(4));
            ListHost.Padding = new Padding(S(6));
            LayoutToolbar();
        }

        static int CaptionWidth(string text)
        {
            // (A button is as wide as its words in the longer language.)
            return S(17) * 2 + S(16) + S(8) + L.Widest(text, t => TextDraw.MeasureText(t, Theme.UiFont, Size.Empty, TextFormatFlags.NoPadding).Width);
        }

        /// <summary>
        /// Refresh and search always stand at the right. In a narrow window the actions give up their words one by one
        /// (the notes still explain them), the last one first.
        /// </summary>
        protected void LayoutToolbar()
        {
            if (Toolbar.Width < 10) return;
            int x = S(16), y = (Toolbar.Height - S(Theme.ControlH)) / 2;
            var captions = Captions();
            // Without words a button still has a name (screen readers, its note).
            for (int i = 0; i < Actions.Count; i++) Actions[i].AccessibleName = captions[i];
            if (Spare != null) Spare.AccessibleName = SpareText;
            foreach (var f in Filters.OfType<Segmented>()) f.AccessibleName = L.T("Что показывать", "What to show");
            BtnRefresh.AccessibleName = L.T("Обновить", "Refresh");
            Lv.AccessibleName = L.T("Список", "List");
            int n = Actions.Count, bare = S(17) * 2 + S(16);
            int right = BtnRefresh.Width + S(8) + S(140) + S(28);
            // (The same whether the actions are shown or not: nothing moves when a row is selected.)
            if (Spare != null && !Unneeded.Contains(Spare))
            {
                int full = Math.Min(CaptionWidth(SpareText), S(210));   // a long account name must not push everything else aside
                int others = Filters.Where(c => c != Spare && !Unneeded.Contains(c)).Sum(c => c.Width + S(8));
                bool tight = x + others + full + S(16) + n * (bare + S(8)) + right > Toolbar.Width;
                string say = tight ? "" : SpareText;
                if (Spare.Text != say) Spare.Text = say;
                int w = tight ? bare : full;
                if (Spare.Width != w) Spare.Width = w;
            }
            foreach (var c in Filters)
            {
                if (Unneeded.Contains(c)) continue;
                c.Location = new Point(x, y);
                x = c.Right + S(8);
            }
            int from = Filters.Count > 0 ? x + S(8) : x;
            var widths = captions.Select(CaptionWidth).ToArray();
            int room = Toolbar.Width - from - right, folded = 0;
            while (folded < n && Enumerable.Range(0, n).Sum(i => (i >= n - folded ? bare : widths[i]) + S(8)) > room) folded++;
            x = from;
            for (int i = 0; i < n; i++)
            {
                string want = i >= n - folded ? "" : captions[i];
                var b = Actions[i];
                if (b.Text != want) b.Text = want;
                int w = b.PreferredWidth;
                if (b.Width != w) b.Width = w;
                b.Location = new Point(x, y);
                x = b.Right + S(8);
            }
            if (!actionsShown) x = from;
            int sw = Math.Max(S(140), Math.Min(S(260), Toolbar.Width - x - BtnRefresh.Width - S(8) - S(28)));
            Search.SetBounds(Toolbar.Width - S(16) - sw, y, sw, S(Theme.ControlH));
            BtnRefresh.Location = new Point(Search.Left - S(8) - BtnRefresh.Width, y);
        }

        public override void FocusSearch() { Search.FocusBox(); }

        // ---------- the rows ----------

        /// <summary>The data changed: a list in sight fades into it, a hidden one is filled when it is opened.</summary>
        protected void DataChanged(int ms = 240)
        {
            if (Visible) Transition.CrossFade(ListHost, Render, ms);
            else dirty = true;
        }

        /// <summary>Everything a hidden page missed.</summary>
        public void CatchUp()
        {
            if (dirty) Render();
        }

        protected void Rendered() { dirty = false; }

        protected override void OnActivated()
        {
            if (!Search.ContainsFocus) Lv.Focus();
        }

        protected static bool Matches(string q, params string[] fields)
        {
            if (q.Length == 0) return true;
            foreach (string f in fields)
                if (f != null && f.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        protected static string NotFound(string q)
        {
            return L.T("Ничего не найдено по запросу ", "Nothing matches ") + L.Quote(q);
        }

        /// <summary>What was looked at last (the filter, the user, the search): another one begins at the top.</summary>
        string shown;

        /// <summary>Puts the rows in, keeping what was selected and, with the same view, where the list stood.</summary>
        protected void Fill(List<Row> rows, Func<object, bool> selected, string view)
        {
            double t0 = Anim.Now;
            Lv.Fill(rows, r => selected(r.Tag), view == shown);
            shown = view;
            if (Anim.FrameLog != null) Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "L\t{0:F1}\t{1} rows\tfill {2:F1}", t0, rows.Count, Anim.Now - t0));
            Rendered();
            UpdateButtons();
            Host.UpdateStatus();
        }

        protected List<Row> SelectedRows { get { return Lv.Chosen; } }

        /// <summary>
        /// A question runs its own message loop: a refresh that finished meanwhile has built the list anew, and the rows
        /// the person agreed to are gone.
        /// </summary>
        protected bool StillThere(List<Row> rows)
        {
            return !Inventory.Loading && rows.All(r => r.List == Lv);
        }

        /// <summary>Rows on their way out are no longer selected, so a second Del or Space cannot reach them.</summary>
        protected void FadeOut(List<Row> rows)
        {
            Lv.ChooseNone(true);
            UpdateButtons();
            Lv.Remove(rows, () => { UpdateButtons(); Host.UpdateStatus(); });
        }

        /// <summary>Selecting many rows raises one event for each: the buttons are looked at once afterwards.</summary>
        void QueueButtons()
        {
            if (queued || !IsHandleCreated) return;
            queued = true;
            BeginInvoke((MethodInvoker)delegate { queued = false; UpdateButtons(); });
        }

        protected void UpdateButtons()
        {
            bool any = Lv.AnyChosen;
            UpdateActions();
            if (any != actionsShown)
            {
                actionsShown = any;
                LayoutToolbar();
                foreach (var b in Actions)
                    if (any) b.Appear(); else b.Vanish();
            }
            else if (any) LayoutToolbar();
            BtnRefresh.Enabled = !Inventory.Loading;
        }

        void OnListKey(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Delete) { Remove(); e.Handled = true; }
            else if (e.KeyCode == Keys.Space && e.Modifiers == Keys.None) { Space(); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.A && e.Control)
            {
                Lv.ChooseAll();
                e.Handled = e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Apps || e.KeyCode == Keys.F10 && e.Shift)
            {
                var row = Lv.Current ?? Lv.FirstChosen;
                if (row == null) return;
                if (!row.Chosen) Lv.ChooseOnly(row);
                ShowMenu(new Point(S(40), Math.Max(S(32), Math.Min(Lv.Height, Lv.PlaceOf(row).Bottom))));
                e.Handled = e.SuppressKeyPress = true;
            }
        }

        // ---------- telling what was done ----------

        /// <summary>"«name» done" for one, "Done: N" for several.</summary>
        protected static string Describe(List<string> names, string one, string many)
        {
            return names.Count == 1 ? L.Quote(names[0]) + " " + one : many + names.Count;
        }

        protected void ReportErrors(List<string> errors)
        {
            string text = errors[0];
            if (errors.Count > 1) text += L.T(" (и ещё ", " (and ") + (errors.Count - 1) + L.T(")", " more)");
            Host.ShowToast(text, ToastKind.Error);
        }

        protected void CopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                Clipboard.SetText(text);
                Host.ShowToast(L.T("Скопировано", "Copied"), ToastKind.Success);
            }
            catch (Exception ex) { Host.ShowToast(L.T("Не удалось скопировать: ", "Could not copy: ") + ex.Message, ToastKind.Error); }
        }
    }
}
