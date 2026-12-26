using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Lighter
{
    enum RowKind { Normal, Dim, Danger }

    /// <summary>Rows with a picture of their own (the program's icon) before the name.</summary>
    interface IIconRow
    {
        /// <summary>Key in <see cref="RowList.Icons"/>; null or unknown: the sign is drawn.</summary>
        string IconPath { get; }
    }

    /// <summary>Rows of a list with a switch in one of the columns (SwitchColumn).</summary>
    interface ISwitchRow
    {
        bool SwitchOn { get; }
        /// <summary>False: the row has no switch (its place stays empty, the text is in line with the others).</summary>
        bool SwitchShown { get; }
    }

    /// <summary>What the list needs to draw a row: text color, icon and status dot.</summary>
    interface IRowInfo
    {
        RowKind RowKind { get; }
        /// <summary>The sign before its name ("" = the list's own).</summary>
        string Sign { get; }
        /// <summary>0 = none, 1 = ok (green), 2 = off (gray), 3 = problem (red), 4 = news (accent), 5 = attention (amber).</summary>
        int Dot { get; }
    }

    /// <summary>One line of a <see cref="RowList"/>.</summary>
    sealed class Row
    {
        public readonly object Tag;
        public readonly string[] Cells;
        /// <summary>The list it is in; null once it was removed or the list was filled anew.</summary>
        public RowList List { get; internal set; }
        public string Name { get { return Cells[0]; } }
        public bool Chosen { get; internal set; }

        internal int Top, Height;
        /// <summary>The name as it is written: one line, or two when it does not fit one.</summary>
        internal string Line1, Line2;
        // How far each of its states is (0..1). Turn: where the knob of its switch is, -1: where the entry says.
        internal float Hover, Pick, Flash, Gone, Over, Press, Turn = -1;
        internal Color FlashColor;

        public Row(object tag, params string[] cells) { Tag = tag; Cells = cells; }
    }

    sealed class Column
    {
        public string Text = "";
        /// <summary>Design pixels: the width it keeps while others have some to give, and the least when nobody has.</summary>
        public int Min, Low;
        /// <summary>No wider than this part of the list, however long its texts are.</summary>
        public float Cap = 0.24f;
        /// <summary>Its part of the room that nobody needs.</summary>
        public float Grow = 1;
        public bool Number;
        /// <summary>A command line: too long, it is shortened in the middle, so that the file's name is always seen.</summary>
        public bool Path;
        internal int Need, Left, Width;

        public Column(int min, int low = 0) { Min = min; Low = low > 0 ? low : min; }
    }

    /// <summary>
    /// The table of a page: its own header, rows and scroll bar in one surface. The Windows list could only jump by whole
    /// rows, painted its header, its rows and its bar one after another, and cut every long name. Here the rows glide by
    /// the pixel (what is already drawn is moved, only what comes into sight is drawn), and a name that does not fit goes
    /// on in a second line.
    /// </summary>
    sealed class RowList : SkinControl, IScalable, IAccessParts
    {
        public readonly List<Column> Columns = new List<Column>();
        readonly List<Row> rows = new List<Row>();
        /// <summary>In the order they stand in.</summary>
        public IList<Row> Rows { get { return rows; } }

        public int DotColumn = -1, SwitchColumn = -1;
        /// <summary>The programs' own icons by path (see <see cref="IIconRow"/>); shared by the lists.</summary>
        public Dictionary<string, Bitmap> Icons;
        /// <summary>The sign of a row that has none of its own.</summary>
        public string DefaultGlyph = "@file";
        public string EmptyText = "", EmptyGlyph = "";
        public int SortColumn;
        public bool SortDesc;
        /// <summary>A column's value to sort by (null: the text).</summary>
        public Func<object, int, IComparable> SortBy;

        /// <summary>A row's switch was pressed; the page changes the entry and calls <see cref="SwitchTo"/>.</summary>
        public event Action<Row, bool> Switched;
        public event Action ChosenChanged;
        /// <summary>Enter or a double click.</summary>
        public event Action Opened;

        public RowList()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer, false);   // it keeps its picture itself
            SetStyle(ControlStyles.Opaque | ControlStyles.StandardDoubleClick, true);
            UseKeyboard();
            lit = new Tweened(() => { barStale = true; InvalidateBar(); });
        }

        // ---------- sizes ----------

        int HeadH { get { return S(32); } }
        int BarRoom { get { return S(12); } }
        int RowW { get { return Math.Max(1, Width - BarRoom); } }
        int ViewH { get { return Math.Max(1, Height - HeadH); } }
        int IconSize { get { return S(16); } }
        int content;
        int MaxPos { get { return Math.Max(0, content - ViewH); } }

        const int SwitchDesignW = 38, SwitchDesignH = 21;
        static int SwitchRoom { get { return S(SwitchDesignW) + S(10); } }

        public void ApplyScale()
        {
            foreach (var c in Columns) c.Need = 0;
            usual = 0;
            DropPictures();
            Measure();
            Arrange(true);
        }

        /// <summary>Other words in the columns (a language): they are measured anew.</summary>
        public void SetTitles(params string[] names)
        {
            for (int i = 0; i < names.Length; i++) { Columns[i].Text = names[i]; Columns[i].Need = 0; }
            usual = 0;
            Measure();
            Arrange(true);
        }

        public void ApplyTheme()
        {
            BackColor = Theme.Current.Surface;
            DropPictures();
            Redraw();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Arrange(true);
        }

        /// <summary>How wide each column has to be to show every row whole. It only grows (a filter must not move the columns).</summary>
        void Measure()
        {
            for (int c = 0; c < Columns.Count; c++)
            {
                var col = Columns[c];
                int need = Math.Max(col.Need, S(12) + Letters.Width(col.Text, Theme.UiBold) + S(28));
                var wide = rows.Where(r => r.Cells[c].Length > 0).Select(r => TextStart(r, c) + Letters.Width(r.Cells[c], Font) + S(18)).ToList();
                if (wide.Count > 0)
                {
                    int most = wide.Max();
                    // Where it is tight one name in seven may take a second line when it is much longer than the others.
                    if (c == 0 && wide.Count > 7)
                    {
                        wide.Sort();
                        int most7 = wide[wide.Count * 6 / 7];
                        usual = Math.Max(usual, most > most7 * 1.35f ? most7 : most);
                    }
                    else if (c == 0) usual = Math.Max(usual, most);
                    need = Math.Max(need, most);
                }
                col.Need = need;
            }
        }

        /// <summary>What the names need but for a few very long ones.</summary>
        int usual;

        /// <summary>From the left edge of a cell to its text: the icon, the dot and the switch stand before it.</summary>
        int TextStart(Row r, int column)
        {
            int x = S(12);
            if (column == 0) x += IconSize + S(10);
            var info = r.Tag as IRowInfo;
            if (column == DotColumn && info != null && info.Dot > 0) x += S(16);
            if (column == SwitchColumn) x += SwitchRoom;
            return x;
        }

        /// <summary>The switches stand without their words: there is no room for the longest of them.</summary>
        bool bare;

        /// <summary>The widths the person gave the columns (design pixels, all but the last); null: they arrange themselves.</summary>
        float[] own;

        /// <summary>Columns, names and the places of the rows for the size it has. keep: the topmost row in sight stays where it is.</summary>
        void Arrange(bool keep)
        {
            if (Columns.Count == 0 || Width < 2) return;
            Row top = null;
            float off = 0;
            if (keep && pos > 0) { top = RowAtY((int)pos); if (top != null) off = pos - top.Top; }
            Share();
            int name = Columns[0].Width - S(12) - IconSize - S(10) - S(8);
            foreach (var r in rows) Write(r, name);
            Place();
            if (top != null)
            {
                float was = pos;
                pos = Math.Max(0, Math.Min(MaxPos, top.Top + off));
                goal = Math.Max(0, Math.Min(MaxPos, goal + pos - was));
            }
            else { pos = Math.Min(pos, MaxPos); goal = Math.Min(goal, MaxPos); }
            Redraw();
        }

        void Place()
        {
            int y = S(2);
            foreach (var r in rows)
            {
                r.Top = y;
                int full = S(32) + (r.Line2 != null ? Letters.Height(Font) : 0);
                r.Height = r.Gone > 0 ? (int)Math.Round(full * (1 - r.Gone)) : full;
                y += r.Height;
            }
            content = y + S(4);
        }

        /// <summary>
        /// Every column gets what its texts need. When that is too much the command gives first, then the names (down to a
        /// third of the width: they have a second line), then the others; at last the switches stand without their words.
        /// What nobody needs is shared out.
        /// </summary>
        void Share()
        {
            int n = Columns.Count, all = RowW;
            var w = new double[n];
            if (own != null)
            {
                double sum = 0, least = S(90);
                for (int i = 0; i < n - 1; i++) sum += w[i] = own[i] * Theme.Scale;
                if (sum > all - least) for (int i = 0; i < n - 1; i++) w[i] *= Math.Max(0.1, (all - least) / sum);
                w[n - 1] = all - w.Take(n - 1).Sum();
                bare = SwitchColumn >= 0 && w[SwitchColumn] < Columns[SwitchColumn].Need - S(8);
            }
            else
            {
                for (int i = 0; i < n; i++) w[i] = Math.Max(S(Columns[i].Min), Math.Min(Columns[i].Need, i == n - 1 ? int.MaxValue : all * Columns[i].Cap));
                Func<int, int> min = i => S(Columns[i].Min), low = i => S(Columns[i].Low);
                Give(w, all, i => i == n - 1, i => Math.Max(min(i), all * 3 / 10));
                Give(w, all, i => i == 0, i => Math.Max(min(i), usual));
                Give(w, all, i => i == n - 1, min);
                Give(w, all, i => i == 0, i => Math.Max(min(i), all / 3));
                Give(w, all, i => i > 0, min);
                bare = SwitchColumn >= 0 && (w.Sum() > all + 1 || w[SwitchColumn] < Columns[SwitchColumn].Need - S(8));
                if (bare) w[SwitchColumn] = low(SwitchColumn);
                Give(w, all, i => i == n - 1, low);
                Give(w, all, i => i > 0, low);
                Give(w, all, i => i == 0, low);
                Give(w, all, i => true, i => S(20));
                double spare = all - w.Sum(), share = Columns.Sum(c => c.Grow);
                if (spare > 0 && share > 0) for (int i = 0; i < n; i++) w[i] += spare * Columns[i].Grow / share;
            }
            double x = 0;
            for (int i = 0; i < n; i++)
            {
                Columns[i].Left = (int)Math.Round(x);
                x += w[i];
                Columns[i].Width = (int)Math.Round(x) - Columns[i].Left;
            }
        }

        static void Give(double[] w, int all, Func<int, bool> who, Func<int, int> least)
        {
            double over = w.Sum() - all, has = 0;
            if (over <= 0) return;
            for (int i = 0; i < w.Length; i++) if (who(i)) has += Math.Max(0, w[i] - least(i));
            if (has <= 0) return;
            double part = Math.Min(1, over / has);
            for (int i = 0; i < w.Length; i++) if (who(i)) w[i] -= Math.Max(0, w[i] - least(i)) * part;
        }

        /// <summary>The name in one line or two: broken after a space or a sign, inside a word only when there is none.</summary>
        void Write(Row r, int room)
        {
            r.Line1 = r.Name;
            r.Line2 = null;
            if (room < S(40) || Letters.Width(r.Name, Font) <= room) return;
            int fit = Letters.Fit(r.Name, Font, room), at = -1;
            for (int i = Math.Min(fit, r.Name.Length - 1); i > fit / 2; i--)
            {
                if (r.Name[i] == ' ') { at = i; break; }
                if (i < fit && " -_./\\)".IndexOf(r.Name[i]) >= 0) { at = i + 1; break; }
            }
            if (at <= 0) at = Math.Max(1, fit);
            if (at < r.Name.Length && char.IsLowSurrogate(r.Name[at])) at--;
            if (at <= 0 || at >= r.Name.Length) return;
            r.Line1 = r.Name.Substring(0, at).TrimEnd();
            r.Line2 = r.Name.Substring(at).TrimStart();
            if (r.Line2.Length == 0) r.Line2 = null;
        }

        // ---------- rows ----------

        bool loading, quiet;

        /// <summary>While true and empty, shimmering placeholder rows stand in for the rows.</summary>
        public bool Loading
        {
            get { return loading; }
            set
            {
                loading = value;
                Redraw();
                if (value) Wait();
            }
        }

        /// <summary>The waiting rows shimmer while they can be seen: out of sight they would keep the clock running for good.</summary>
        void Wait()
        {
            Shimmer.Run(this, this, () => { if (IsDisposed || !Visible || !loading || rows.Count > 0) return false; whole = true; return true; });
        }

        /// <summary>Other rows, in the order of the chosen column. The place it is scrolled to stays, unless it is a new content.</summary>
        public void Fill(List<Row> fresh, Func<Row, bool> chosen, bool stay)
        {
            foreach (var r in rows) r.List = null;
            rows.Clear();
            rows.AddRange(fresh);
            over = switchOver = held = null;
            current = anchor = null;
            foreach (var r in rows)
            {
                r.List = this;
                if (!chosen(r)) continue;
                r.Chosen = true;
                r.Pick = 1;
            }
            loading = false;
            Order();
            current = anchor = rows.FirstOrDefault(r => r.Chosen);
            if (!stay) { Anim.Cancel(glide); gliding = false; pos = goal = 0; }
            Measure();
            Arrange(false);
            if (ChosenChanged != null) ChosenChanged();
        }

        void Order()
        {
            var by = new Comparer(this);
            // (List.Sort does not keep equal ones in order.)
            var sorted = rows.OrderBy(r => r, by).ToList();
            rows.Clear();
            rows.AddRange(sorted);
        }

        sealed class Comparer : IComparer<Row>
        {
            readonly RowList list;
            public Comparer(RowList list) { this.list = list; }

            public int Compare(Row x, Row y)
            {
                int c = list.SortColumn, turn = list.SortDesc ? -1 : 1;
                if (list.SortBy != null)
                {
                    IComparable a = list.SortBy(x.Tag, c), b = list.SortBy(y.Tag, c);
                    if (a != null || b != null)
                    {
                        // Rows without a value stand at the end, whichever way it is sorted.
                        if (a == null) return 1;
                        if (b == null) return -1;
                        int k = a.CompareTo(b);
                        return k != 0 ? k * turn : string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase);
                    }
                }
                return turn * string.Compare(x.Cells[c], y.Cells[c], StringComparison.CurrentCultureIgnoreCase);
            }
        }

        void SortFrom(int column)
        {
            Transition.CrossFade(this, () =>
            {
                if (column == SortColumn) SortDesc = !SortDesc;
                else { SortColumn = column; SortDesc = Columns[column].Number; }
                Order();
                Place();
                Redraw();
            }, 180);
        }

        /// <summary>The texts of a row changed.</summary>
        public void Touch(Row r) { Stale(r); }

        /// <summary>The rows go: they fade while those below close up.</summary>
        public void Remove(List<Row> gone, Action done)
        {
            gone = gone.Where(r => r.List == this).ToList();
            if (gone.Count == 0) { if (done != null) done(); return; }
            Anim.Run(new object(), 280, t =>
            {
                foreach (var r in gone) r.Gone = Math.Max(0.001f, t);
                Place();
                pos = Math.Min(pos, MaxPos);
                goal = Math.Min(goal, MaxPos);
                Redraw();
            }, () =>
            {
                // The keyboard goes on from the row that takes the place.
                int at = current != null && gone.Contains(current) ? rows.IndexOf(current) : -1;
                var next = at < 0 ? null : rows.Skip(at).FirstOrDefault(r => !gone.Contains(r)) ?? rows.Take(at).LastOrDefault(r => !gone.Contains(r));
                foreach (var r in gone)
                {
                    if (r.List != this) continue;
                    r.List = null;
                    rows.Remove(r);
                    if (r == over) over = null;
                    if (r == switchOver) switchOver = null;
                    if (r == current) current = null;
                    if (r == anchor) anchor = null;
                }
                if (current == null) current = anchor = next;
                Place();
                Redraw();
                if (done != null) done();
            }, Anim.SineInOut);
        }

        /// <summary>Briefly tints rows to confirm an action on them.</summary>
        public void Glow(IEnumerable<Row> which, Color color)
        {
            foreach (var row in which)
            {
                var r = row;
                r.FlashColor = color;
                Anim.Run(Tuple.Create(r, "flash"), 1100, t => { r.Flash = 1 - t; Stale(r); }, null, t => t >= 1 ? 1 : Anim.SineInOut(t));
            }
        }

        /// <summary>The entry behind the row is (or is about to be) on or off: its knob slides there.</summary>
        public void SwitchTo(Row r, bool on)
        {
            float to = on ? 1 : 0, from = r.Turn >= 0 ? r.Turn : r.Tag is ISwitchRow && ((ISwitchRow)r.Tag).SwitchOn ? 1 : 0;
            r.Turn = from;
            if (from == to) { Stale(r); return; }
            Anim.Run(Tuple.Create(r, "turn"), Switch.Slide, t => { r.Turn = from + (to - from) * t; Stale(r); }, null, Switch.Ease);
        }

        // ---------- which rows are chosen ----------

        Row current, anchor;
        /// <summary>The row the keyboard is on.</summary>
        public Row Current { get { return current; } }
        public List<Row> Chosen { get { return rows.Where(r => r.Chosen && r.Gone == 0).ToList(); } }
        public bool AnyChosen { get { return rows.Exists(r => r.Chosen && r.Gone == 0); } }
        public Row FirstChosen { get { return rows.Find(r => r.Chosen && r.Gone == 0); } }

        /// <summary>Exactly these.</summary>
        void Choose(Func<Row, bool> which)
        {
            var change = rows.Where(r => r.Gone == 0 && r.Chosen != which(r)).ToList();
            if (change.Count == 0) return;
            foreach (var row in change)
            {
                var r = row;
                r.Chosen = !r.Chosen;
                float from = r.Pick, to = r.Chosen ? 1 : 0;
                // Many at once: animating each would only cost frames.
                if (quiet || change.Count > 24) { Anim.Cancel(Tuple.Create(r, "pick")); r.Pick = to; Stale(r); }
                else Anim.Run(Tuple.Create(r, "pick"), r.Chosen ? 130 : 200, t => { r.Pick = from + (to - from) * t; Stale(r); });
            }
            if (ChosenChanged != null) ChosenChanged();
        }

        public void ChooseOnly(Row r) { Choose(x => x == r); GoTo(r); anchor = r; }
        public void ChooseAll() { Choose(x => true); }
        public void ChooseNone(bool at_once = false) { quiet = at_once; Choose(x => false); quiet = false; }

        void ChooseTo(Row r, bool more)
        {
            int a = anchor != null ? rows.IndexOf(anchor) : 0, b = rows.IndexOf(r);
            if (a < 0) a = 0;
            var part = new HashSet<Row>(rows.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1));
            Choose(x => part.Contains(x) || more && x.Chosen);
        }

        void GoTo(Row r)
        {
            if (current == r) return;
            if (current != null) Stale(current);
            current = r;
            if (r == null) return;
            Stale(r);
            if (Focused) AccessibilityNotifyClients(AccessibleEvents.Focus, rows.IndexOf(r));
        }

        // ---------- scrolling ----------

        /// <summary>Where it stands and where it is going (pixels).</summary>
        float pos, goal, pace, stiff;
        bool gliding;
        readonly object glide = new object();

        /// <summary>
        /// Goes there as a critically damped spring: the speed carries over when the goal moves on, so turns of the wheel
        /// one after another make one even movement.
        /// </summary>
        void Glide(float to, float firm)
        {
            goal = Math.Max(0, Math.Min(MaxPos, to));
            stiff = firm;
            if (gliding || Math.Abs(goal - pos) < 0.5f) return;
            gliding = true;
            pace = 0;
            SetOver(null);
            double last = -1;
            Anim.Frame(glide, () =>
            {
                double now = Anim.FrameNow;
                float dt = last < 0 ? 1 / 60f : (float)Math.Max(0, Math.Min(0.05, (now - last) / 1000));
                last = now;
                float x = pos - goal, tmp = (pace + stiff * x) * dt, e = (float)Math.Exp(-stiff * dt), next = (x + tmp) * e;
                pace = (pace - stiff * tmp) * e;
                bool there = Math.Abs(next) < 0.5f && Math.Abs(pace) < 30;
                pos = there ? goal : goal + next;
                if (there) { gliding = false; UnderPointer(); }
                InvalidateRows();
                return !there;
            });
        }

        /// <summary>There at once (the bar is dragged).</summary>
        void Jump(float to)
        {
            Anim.Cancel(glide);
            gliding = false;
            pos = goal = Math.Max(0, Math.Min(MaxPos, to));
            InvalidateRows();
        }

        /// <summary>Scrolls just as far as it takes to see all of the row.</summary>
        void Reveal(Row r)
        {
            float to = goal;
            if (r.Top < to + S(2)) to = r.Top - S(2);
            else if (r.Top + r.Height > to + ViewH - S(4)) to = r.Top + r.Height - ViewH + S(4);
            if (to != goal) Glide(to, 30);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            var h = e as HandledMouseEventArgs;
            if (h != null) h.Handled = true;
            if (MaxPos == 0 || dragBar || ModifierKeys == Keys.Control) return;
            int lines = SystemInformation.MouseWheelScrollLines;
            float step = lines < 0 ? ViewH * 0.9f : Math.Min(ViewH * 0.9f, lines * S(32));   // (set to turn whole pages: -1)
            // A touchpad sends many small parts of a turn: the rows stay with the fingers.
            Glide(goal - e.Delta / 120f * step, Math.Abs(e.Delta) % 120 != 0 ? 48 : 22);
        }

        // ---------- the scroll bar ----------

        readonly Tweened lit;
        bool dragBar;
        float dragFrom;
        int dragY;

        Rectangle Track { get { return new Rectangle(Width - S(10), HeadH + S(4), S(8), Math.Max(1, ViewH - S(8))); } }
        RectangleF Thumb
        {
            get
            {
                var t = Track;
                float h = Math.Min(t.Height, Math.Max(S(36), t.Height * (float)ViewH / Math.Max(1, content)));
                return new RectangleF(t.X, t.Y + (MaxPos > 0 ? pos / MaxPos : 0) * (t.Height - h), t.Width, h);
            }
        }

        void InvalidateBar() { Invalidate(new Rectangle(RowW, HeadH, BarRoom, ViewH)); }

        void DrawBar(Graphics g)
        {
            var p = Theme.Current;
            using (var b = new SolidBrush(p.Surface)) g.FillRectangle(b, RowW, HeadH, BarRoom, ViewH);
            if (MaxPos == 0 || rows.Count == 0) return;
            float w = S(4) + S(3) * lit.Value;
            var t = Thumb;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.FillRound(g, Anim.Blend(Anim.Blend(p.Border, p.TextDim, 0.25f), p.TextDim, lit.Value * 0.7f), new RectangleF(t.Right - w, t.Y, w, t.Height), w / 2);
            g.SmoothingMode = SmoothingMode.None;
        }

        // ---------- the mouse ----------

        Row over, switchOver, held;
        int heldX, headOver = -1, sizing = -1, sizeX, pressedHead = -1;
        float heldFrom, sizeFrom;
        bool slid;

        Row RowAtY(int y)
        {
            int a = 0, b = rows.Count - 1;
            while (a <= b)
            {
                int m = (a + b) / 2;
                var r = rows[m];
                if (y < r.Top) b = m - 1;
                else if (y >= r.Top + r.Height) a = m + 1;
                else return r;
            }
            return null;
        }

        /// <summary>The row at a point of the control; null: none.</summary>
        public Row RowAt(Point at)
        {
            if (at.Y < HeadH || at.Y >= Height || at.X < 0 || at.X >= RowW) return null;
            var r = RowAtY(at.Y - HeadH + (int)Math.Round(pos));
            return r != null && r.Gone == 0 ? r : null;
        }

        public Rectangle PlaceOf(Row r) { return new Rectangle(0, HeadH + r.Top - (int)Math.Round(pos), RowW, r.Height); }

        /// <summary>The whole cell with the switch and its word counts: a large, easy target.</summary>
        Row SwitchAt(Point at)
        {
            if (SwitchColumn < 0) return null;
            var c = Columns[SwitchColumn];
            var r = at.X >= c.Left && at.X < c.Left + c.Width - S(8) ? RowAt(at) : null;
            var s = r != null ? r.Tag as ISwitchRow : null;
            return s != null && s.SwitchShown ? r : null;
        }

        int EdgeAt(Point at)
        {
            if (at.Y >= HeadH) return -1;
            for (int i = 0; i < Columns.Count - 1; i++) if (Math.Abs(at.X - (Columns[i].Left + Columns[i].Width)) <= S(5)) return i;
            return -1;
        }

        int HeadAt(Point at)
        {
            if (at.Y >= HeadH || at.Y < 0) return -1;
            return Columns.FindIndex(c => at.X >= c.Left && at.X < c.Left + c.Width);
        }

        void SetOver(Row r)
        {
            if (r == over) return;
            var was = over;
            over = r;
            if (was != null) Lead(was, "hover", 0, 200, was.Hover, v => was.Hover = v);
            if (r != null) Lead(r, "hover", 1, 90, r.Hover, v => r.Hover = v);
        }

        void SetSwitchOver(Row r)
        {
            if (r == switchOver) return;
            var was = switchOver;
            switchOver = r;
            if (was != null) Lead(was, "over", 0, 180, was.Over, v => was.Over = v);
            if (r != null) Lead(r, "over", 1, 120, r.Over, v => r.Over = v);
        }

        void Lead(Row r, string what, float to, int ms, float from, Action<float> set)
        {
            Anim.Run(Tuple.Create(r, what), ms, t => { set(from + (to - from) * t); Stale(r); });
        }

        /// <summary>The rows moved under a resting pointer.</summary>
        void UnderPointer()
        {
            if (!IsHandleCreated || !Visible) return;
            var at = PointToClient(Cursor.Position);
            bool on = ClientRectangle.Contains(at) && MouseButtons == MouseButtons.None;
            SetOver(on ? RowAt(at) : null);
            SetSwitchOver(on ? SwitchAt(at) : null);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (!Focused) Focus();
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (e.X >= RowW)
            {
                if (MaxPos == 0 || e.Y < HeadH) return;
                var t = Thumb;
                // Beside the thumb: it glides under the pointer.
                if (e.Y < t.Top || e.Y > t.Bottom) { Glide((e.Y - Track.Y - t.Height / 2) / Math.Max(1, Track.Height - t.Height) * MaxPos, 22); return; }
                dragBar = true;
                dragY = e.Y;
                dragFrom = pos;
                return;
            }
            if (e.Y < HeadH)
            {
                int edge = EdgeAt(e.Location);
                if (edge < 0) { pressedHead = HeadAt(e.Location); return; }
                if (own == null) own = Columns.Take(Columns.Count - 1).Select(c => c.Width / Theme.Scale).ToArray();
                if (e.Clicks > 1) { own[edge] = Math.Min(Columns[edge].Need, RowW * 0.7f) / Theme.Scale; Arrange(true); return; }
                sizing = edge;
                sizeX = e.X;
                sizeFrom = Columns[edge].Width;
                return;
            }
            var s = Switched != null ? SwitchAt(e.Location) : null;
            if (s != null)
            {
                // (The second of two quick clicks neither turns it back nor opens the row.)
                if (e.Clicks > 1) return;
                held = s;
                heldX = e.X;
                heldFrom = s.Turn >= 0 ? s.Turn : ((ISwitchRow)s.Tag).SwitchOn ? 1 : 0;
                slid = false;
                Lead(s, "press", 1, 110, s.Press, v => s.Press = v);
                return;
            }
            var r = RowAt(e.Location);
            if (r == null) { if (ModifierKeys == Keys.None) Choose(x => false); return; }
            bool ctrl = (ModifierKeys & Keys.Control) != 0;
            if ((ModifierKeys & Keys.Shift) != 0) { if (anchor == null) anchor = r; ChooseTo(r, ctrl); }
            else if (ctrl) { Choose(x => x == r ? !x.Chosen : x.Chosen); anchor = r; }
            else { Choose(x => x == r); anchor = r; }
            GoTo(r);
            Reveal(r);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragBar) { Jump(dragFrom + (e.Y - dragY) / Math.Max(1, Track.Height - Thumb.Height) * MaxPos); return; }
            if (sizing >= 0)
            {
                float room = RowW - S(90) - own.Where((w, i) => i != sizing).Sum() * Theme.Scale;
                own[sizing] = Math.Max(S(56), Math.Min(room, sizeFrom + e.X - sizeX)) / Theme.Scale;
                Arrange(true);
                return;
            }
            if (held != null)
            {
                // The knob goes with the pointer.
                if (!slid && Math.Abs(e.X - heldX) < S(4)) return;
                slid = true;
                Anim.Cancel(Tuple.Create(held, "turn"));
                held.Turn = Math.Max(0, Math.Min(1, heldFrom + (e.X - heldX) / (float)(S(SwitchDesignW) - S(SwitchDesignH))));
                Stale(held);
                return;
            }
            if (!gliding) { SetOver(RowAt(e.Location)); SetSwitchOver(Switched != null ? SwitchAt(e.Location) : null); }
            int head = HeadAt(e.Location);
            if (head != headOver) { headOver = head; headStale = true; Invalidate(new Rectangle(0, 0, Width, HeadH)); }
            lit.To(e.X >= RowW && e.Y >= HeadH ? 1 : 0, 140);
            Cursor = EdgeAt(e.Location) >= 0 ? Cursors.VSplit : head >= 0 || switchOver != null ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            var r = held;
            int head = pressedHead;
            Release();
            if (r != null && e.Button == MouseButtons.Left && r.List == this)
            {
                bool was = ((ISwitchRow)r.Tag).SwitchOn, on = slid ? r.Turn > 0.5f : SwitchAt(e.Location) == r ? !was : was;
                // Not from inside the mouse message: the page may ask.
                if (on != was) BeginInvoke((MethodInvoker)delegate { if (r.List == this && Switched != null) Switched(r, on); });
                else SwitchTo(r, was);
            }
            else if (head >= 0 && head == HeadAt(e.Location)) SortFrom(head);
            base.OnMouseUp(e);
        }

        void Release()
        {
            if (held != null) { var r = held; held = null; Lead(r, "press", 0, 180, r.Press, v => r.Press = v); }
            dragBar = false;
            sizing = pressedHead = -1;
        }

        /// <summary>A dialog came up in the middle of a drag: there will be no button-up.</summary>
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || held == null && !dragBar && sizing < 0) return;
            // (Capture is given up just before the button-up arrives, too: that one is let through first.)
            BeginInvoke((MethodInvoker)delegate
            {
                if (Capture || MouseButtons == MouseButtons.Left) return;
                var r = held;
                Release();
                if (r != null && r.List == this) SwitchTo(r, ((ISwitchRow)r.Tag).SwitchOn);
            });
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetOver(null);
            SetSwitchOver(null);
            if (!dragBar) lit.To(0, 220);
            if (headOver >= 0) { headOver = -1; headStale = true; Invalidate(new Rectangle(0, 0, Width, HeadH)); }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && SwitchAt(e.Location) == null && RowAt(e.Location) != null && Opened != null) Opened();
        }

        // ---------- the keyboard ----------

        protected override bool IsInputKey(Keys key)
        {
            switch (key & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End: return true;
                case Keys.Enter: return true;
            }
            return base.IsInputKey(key);
        }

        public override void Press() { if (AnyChosen && Opened != null) Opened(); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            // Held down, it would turn the entry on and off all the time.
            if (e.KeyCode == Keys.Space && KeyRepeats) { e.Handled = e.SuppressKeyPress = true; return; }
            base.OnKeyDown(e);
            if (e.Handled || rows.Count == 0 || e.Alt) return;
            int at = current != null ? rows.IndexOf(current) : -1, to = at, page = Math.Max(1, ViewH / S(32) - 1);
            switch (e.KeyCode)
            {
                case Keys.Up: to = at < 0 ? 0 : at - 1; break;
                case Keys.Down: to = at + 1; break;
                case Keys.PageUp: to = at - page; break;
                case Keys.PageDown: to = at + page; break;
                case Keys.Home: to = 0; break;
                case Keys.End: to = rows.Count - 1; break;
                case Keys.Space:
                    if (!e.Control || current == null) return;
                    var c = current;
                    Choose(x => x == c ? !x.Chosen : x.Chosen);
                    e.Handled = e.SuppressKeyPress = true;
                    return;
                default: return;
            }
            e.Handled = true;
            var r = rows[Math.Max(0, Math.Min(rows.Count - 1, to))];
            if (e.Shift) { if (anchor == null) anchor = current ?? r; ChooseTo(r, false); }
            else if (!e.Control) { Choose(x => x == r); anchor = r; }
            GoTo(r);
            Reveal(r);
        }

        string typed = "";
        double typedAt;

        /// <summary>Letters go to the next name that begins with them.</summary>
        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (e.Handled || char.IsControl(e.KeyChar) || rows.Count == 0) return;
            typed = Anim.Now - typedAt > 900 ? e.KeyChar.ToString() : typed + e.KeyChar;
            typedAt = Anim.Now;
            // The same letter again: the next one with it.
            bool again = typed.Length > 1 && typed.All(c => c == typed[0]);
            string want = again ? typed.Substring(0, 1) : typed;
            int from = Math.Max(0, current != null ? rows.IndexOf(current) + (typed.Length == 1 || again ? 1 : 0) : 0);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[(from + i) % rows.Count];
                if (!r.Name.StartsWith(want, StringComparison.CurrentCultureIgnoreCase)) continue;
                ChooseOnly(r);
                Reveal(r);
                break;
            }
            e.Handled = true;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); FocusMoved(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); FocusMoved(); }

        void FocusMoved() { foreach (var r in rows) if (r.Chosen || r == current) Stale(r); }

        // ---------- screen readers ----------

        public override AccessibleRole AccessRole { get { return AccessibleRole.List; } }
        public int PartCount { get { return rows.Count; } }
        public string PartName(int i) { return string.Join(", ", rows[i].Cells.Where((c, k) => c.Length > 0 && !Columns[k].Path)); }
        public Rectangle PartRect(int i) { return Rectangle.Intersect(PlaceOf(rows[i]), new Rectangle(0, HeadH, RowW, ViewH)); }
        public AccessibleRole PartRole(int i) { return AccessibleRole.ListItem; }
        public AccessibleStates PartState(int i) { return AccessibleStates.Selectable | AccessibleStates.Focusable | (rows[i].Chosen ? AccessibleStates.Selected : 0) | (rows[i] == current && Focused ? AccessibleStates.Focused : 0); }
        public void PartDo(int i) { ChooseOnly(rows[i]); Reveal(rows[i]); }
        public int PartFocused { get { return current != null ? rows.IndexOf(current) : -1; } }

        // ---------- the picture ----------

        /// <summary>All of the control as it was drawn last; the rows in it stand as they did when it was scrolled to <see cref="drawn"/>.</summary>
        GdiBitmap sheet;
        int drawn;
        bool whole = true, headStale, barStale;
        readonly HashSet<Row> stale = new HashSet<Row>();
        RowBuffer buffer;

        void Redraw() { whole = true; Invalidate(); }
        void InvalidateRows() { barStale = true; Invalidate(new Rectangle(0, HeadH, Width, ViewH)); }

        void Stale(Row r)
        {
            if (r.List != this) return;
            stale.Add(r);
            var place = Rectangle.Intersect(PlaceOf(r), new Rectangle(0, HeadH, RowW, ViewH));
            if (place.Height > 0) Invalidate(place);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible)
            {
                UnderPointer();
                if (loading && rows.Count == 0) Wait();
                return;
            }
            // Several megabytes: not kept for a page that is out of sight.
            Anim.Cancel(glide);
            gliding = false;
            pos = goal;
            Release();
            DropSheet();
        }

        void DropSheet() { if (sheet != null) sheet.Dispose(); sheet = null; whole = true; }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Columns.Count == 0 || Width < 2 || Height < 2) return;
            double t0 = Anim.FrameLog != null ? Anim.Now : 0;
            bool all = whole;
            var clip = Rectangle.Intersect(e.ClipRectangle, ClientRectangle);
            if (!Compose()) { e.Graphics.Clear(Theme.Current.Surface); return; }
            IntPtr dc = e.Graphics.GetHdc();
            try { GdiBitmap.BitBlt(dc, clip.X, clip.Y, clip.Width, clip.Height, sheet.Dc, clip.X, clip.Y, GdiBitmap.SRCCOPY); }
            finally { e.Graphics.ReleaseHdc(dc); }
            if (t0 > 0) Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "P\t{0:F1}\t{1}\t{2} rows at {3}\t{4:F1} ms", t0, all ? "all" : "part", rows.Count, drawn, Anim.Now - t0));
        }

        /// <summary>Brings the picture up to date: moves what is there, draws what is new.</summary>
        bool Compose()
        {
            if (sheet == null || sheet.Size.Width < Width || sheet.Size.Height < Height)
            {
                DropSheet();
                // (With some to spare: while the border is dragged a new one at every step would take longer than drawing it.)
                sheet = GdiBitmap.Create((Width + 255) / 256 * 256, (Height + 255) / 256 * 256);
                if (sheet == null) return false;
            }
            int at = (int)Math.Round(pos), moved = at - drawn;
            // Taken before anything is drawn: what changes in the middle of it (a step of an animation may come in between)
            // is marked for the next picture and not lost.
            bool all = whole, head = headStale, bar = barStale;
            var changed = stale.Count > 0 && !all ? stale.ToArray() : null;
            stale.Clear();
            whole = headStale = barStale = false;
            if (all || Math.Abs(moved) >= ViewH)
            {
                using (var g = Graphics.FromHdc(sheet.Dc))
                {
                    using (var b = new SolidBrush(Theme.Current.Surface)) g.FillRectangle(b, 0, 0, Width, Height);
                    DrawHead(g);
                    if (rows.Count == 0) { if (loading) DrawWaiting(g); else DrawEmpty(g); }
                    DrawBar(g);
                }
                drawn = at;
                DrawRows(0, ViewH);
            }
            else
            {
                if (moved != 0)
                {
                    int from = moved > 0 ? HeadH + moved : HeadH, h = ViewH - Math.Abs(moved);
                    GdiBitmap.BitBlt(sheet.Dc, 0, from - moved, RowW, h, sheet.Dc, 0, from, GdiBitmap.SRCCOPY);
                    drawn = at;
                    int gap = moved > 0 ? ViewH - moved : 0, size = Math.Abs(moved);
                    using (var g = Graphics.FromHdc(sheet.Dc)) using (var b = new SolidBrush(Theme.Current.Surface)) g.FillRectangle(b, 0, HeadH + gap, RowW, size);
                    DrawRows(gap, size);
                }
                if (changed != null) foreach (var r in changed) if (r.List == this && r.Top + r.Height > at && r.Top < at + ViewH) DrawRow(r);
                if (head || bar)
                    using (var g = Graphics.FromHdc(sheet.Dc)) { if (head) DrawHead(g); if (bar) DrawBar(g); }
            }
            return true;
        }

        /// <summary>The rows in a strip of the view.</summary>
        void DrawRows(int from, int size)
        {
            for (int i = FirstAt(drawn + from); i < rows.Count && rows[i].Top < drawn + from + size; i++) DrawRow(rows[i]);
        }

        int FirstAt(int y)
        {
            int a = 0, b = rows.Count;
            while (a < b) { int m = (a + b) / 2; if (rows[m].Top + rows[m].Height <= y) a = m + 1; else b = m; }
            return a;
        }

        void DrawHead(Graphics g)
        {
            var p = Theme.Current;
            using (var b = new SolidBrush(p.Surface)) g.FillRectangle(b, 0, 0, Width, HeadH);
            for (int i = 0; i < Columns.Count; i++)
            {
                var c = Columns[i];
                bool sorted = i == SortColumn;
                int words = Letters.Width(c.Text, Theme.UiBold), room = c.Width - S(12) - S(8) - (sorted ? S(18) : 0);
                Color ink = sorted || i == headOver ? p.Text : p.TextDim;
                TextDraw.DrawText(g, c.Text, Theme.UiBold, new Rectangle(c.Left + S(12), 0, room, HeadH), ink, words <= room ? TextLeft & ~TextFormatFlags.EndEllipsis : TextLeft);
                // The arrow stands by its word, not at the far end of the column.
                if (sorted) Signs.Draw(g, SortDesc ? "@down" : "@up", new RectangleF(c.Left + S(12) + Math.Min(words, room) + S(4), 0, S(14), HeadH), S(Signs.Small), p.AccentInk);
            }
            using (var pen = new Pen(p.Border)) g.DrawLine(pen, S(8), HeadH - 1, Width - S(8), HeadH - 1);
        }

        void DrawEmpty(Graphics g)
        {
            if (string.IsNullOrEmpty(EmptyText)) return;
            var p = Theme.Current;
            // Upper third of the list: close enough to the header to read as "this list", not lost in the middle.
            int y = Math.Max(HeadH + S(28), (Height - S(120)) / 3);
            if (EmptyGlyph.Length > 0)
            {
                Signs.Draw(g, EmptyGlyph, new PointF(Width / 2f, y + S(22)), S(Signs.Empty), Anim.Blend(p.Surface, p.TextDim, 0.6f));
                y += S(56);
            }
            TextDraw.DrawText(g, EmptyText, Font, new Rectangle(S(24), y, Width - S(48), S(60)), p.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
        }

        /// <summary>Placeholder rows that follow the columns.</summary>
        void DrawWaiting(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int h = S(32);
            using (var b = Shimmer.Make(Width, Theme.Current.Surface))
                for (int row = 0, y = HeadH + S(2); y < Height; row++, y += h)
                {
                    float cy = y + h / 2f;
                    for (int c = 0; c < Columns.Count; c++)
                    {
                        float x = Columns[c].Left + S(12), room = Columns[c].Left + Columns[c].Width - S(14);
                        if (c == 0) { Shimmer.Tile(g, b, new RectangleF(x, cy - S(8), S(16), S(16)), S(4)); x += S(26); }
                        if (c == SwitchColumn) { Shimmer.Bar(g, b, new RectangleF(x, cy - S(SwitchDesignH) / 2f, S(SwitchDesignW), S(SwitchDesignH))); x += SwitchRoom; }
                        float len = (room - x) * (c == 0 ? 0.45f + 0.4f * Shimmer.Vary(row, c) : 0.35f + 0.45f * Shimmer.Vary(row, c));
                        if (len > S(8)) Shimmer.Bar(g, b, new RectangleF(x, cy - S(5), len, S(10)));
                    }
                }
            g.SmoothingMode = SmoothingMode.None;
        }

        Color BackOf(Row r)
        {
            var p = Theme.Current;
            Color c = p.Surface;
            if (r.Hover > 0) c = Anim.Blend(c, p.Hover, r.Hover * 0.7f);
            if (r.Pick > 0) c = Anim.Blend(c, Focused ? p.Selected : p.SelectedInactive, r.Pick);
            if (r.Flash > 0) c = Anim.Blend(c, r.FlashColor, r.Flash * 0.18f);
            if (r.Gone > 0) c = Anim.Blend(c, p.Surface, r.Gone);
            return c;
        }

        /// <summary>A row is drawn aside, shapes first and then its texts through one device, and put into the picture at once.</summary>
        void DrawRow(Row r)
        {
            int w = RowW, h = r.Height;
            if (h < 1) return;
            if (buffer == null || buffer.Width < w || buffer.Height < h)
            {
                if (buffer != null) buffer.Dispose();
                buffer = new RowBuffer((w + 255) / 256 * 256, Math.Max(h, S(56)));
            }
            var p = Theme.Current;
            var g = buffer.G;
            Color bg = BackOf(r);
            g.SmoothingMode = SmoothingMode.None;
            using (var b = new SolidBrush(p.Surface)) g.FillRectangle(b, 0, 0, w, h);
            if (bg.ToArgb() != p.Surface.ToArgb())
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.FillRoundFast(g, bg, new RectangleF(S(2), 0.5f, w - S(4), h - 1), S(6));
            }
            if (r.Pick > 0.01f && r.Gone == 0)
            {
                // The accent bar at the left grows as the row is chosen.
                float bar = (h - S(14)) * r.Pick;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.FillRound(g, Anim.Blend(bg, p.AccentInk, r.Pick), new RectangleF(S(3), (h - bar) / 2, S(3), bar), S(3) / 2f);
            }
            if (r == current && !r.Chosen && Focused && ShowFocusCues) DrawFocus(g, new RectangleF(S(2), 1, w - S(4), h - 2), S(6));
            g.SmoothingMode = SmoothingMode.None;

            var info = r.Tag as IRowInfo;
            var x = new int[Columns.Count];
            for (int c = 0; c < x.Length; c++) x[c] = DrawParts(g, r, info, c, h, bg);
            g.Flush(FlushIntention.Sync);

            var texts = Texts(r, x, h);
            foreach (var t in texts)
            {
                Color ink = t.Column == 0 ? p.Text : Anim.Blend(p.Text, p.TextDim, 0.45f);
                if (info != null && info.RowKind == RowKind.Dim) ink = p.TextDim;
                else if (info != null && info.RowKind == RowKind.Danger) ink = p.Danger;
                if (r.Gone > 0) ink = Anim.Blend(ink, bg, r.Gone);
                Letters.Draw(buffer, t.Text, Font, t.Place, ink, t.Cut ? bg : Color.Empty);
            }
            Letters.Flush();

            // Only the part of it that lies in the view.
            int y = HeadH + r.Top - drawn, skip = Math.Max(0, HeadH - y), show = Math.Min(h, Height - y) - skip;
            if (show > 0) GdiBitmap.BitBlt(sheet.Dc, 0, y + skip, w, show, buffer.Dc, 0, skip, GdiBitmap.SRCCOPY);
        }

        struct Written
        {
            public string Text, Full;
            public int Column;
            public Rectangle Place;
            /// <summary>It runs out of its place (and fades there). Short of its full text: Text is not all of it.</summary>
            public bool Cut;
        }

        /// <summary>What is written in a row and where (relative to the row).</summary>
        List<Written> Texts(Row r, int[] x, int h)
        {
            var all = new List<Written>(x.Length + 1);
            int line = Letters.Height(Font);
            for (int c = 0; c < x.Length; c++)
            {
                string full = r.Cells[c];
                int right = Columns[c].Left + Columns[c].Width - S(8), room = right - x[c];
                if (string.IsNullOrEmpty(full) || room < S(6)) continue;
                if (c == 0 && r.Line2 != null)
                {
                    int y = (h - line * 2) / 2;
                    all.Add(new Written { Text = r.Line1, Full = full, Place = new Rectangle(x[c], y, room, line), Cut = Letters.Width(r.Line1, Font) > room });
                    all.Add(new Written { Text = r.Line2, Full = full, Place = new Rectangle(x[c], y + line, room, line), Cut = Letters.Width(r.Line2, Font) > room });
                    continue;
                }
                if (c == SwitchColumn && bare) continue;
                string text = Columns[c].Path ? Shorten(full, room) : full;
                bool cut = Letters.Width(text, Font) > room;
                all.Add(new Written { Text = text, Full = full, Column = c, Place = new Rectangle(x[c], 0, room, h), Cut = cut });
            }
            return all;
        }

        static readonly Regex FileEnd = new Regex(@"\.(exe|cmd|bat|ps1|vbs|js|com|msc|lnk|scr|dll)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// "C:\Program Files\Maker\Product\1.2.3\app.exe" -start → C:\…\1.2.3\app.exe -start: what says least goes first.
        /// </summary>
        string Shorten(string command, int room)
        {
            string file = command, rest = "";
            int end = command.StartsWith("\"") ? command.IndexOf('"', 1) : -1;
            if (end > 0) { file = command.Substring(1, end - 1); rest = command.Substring(end + 1); }
            else
            {
                var m = FileEnd.Match(command);
                if (m.Success) { file = command.Substring(0, m.Index + m.Length); rest = command.Substring(m.Index + m.Length); }
            }
            if (Letters.Width(file + rest, Font) <= room) return file + rest;
            var parts = file.Split('\\');
            // (The drive, or the computer of a path on the network.)
            bool far = file.StartsWith("\\\\") && parts.Length > 3;
            int head = far ? 3 : 1;
            string root = far ? "\\\\" + parts[2] : parts[0];
            if (parts.Length < head + 3) return file + rest;
            // The folder of the file stays while there is room for it (and for some of what follows).
            foreach (int tail in new[] { 3, 2, 1 })
            {
                if (parts.Length - tail < head + 1) continue;
                string s = root + "\\…\\" + string.Join("\\", parts.Skip(parts.Length - tail));
                if (tail == 1 || Letters.Width(s, Font) <= room - (rest.Length > 0 ? S(24) : 0)) return s + rest;
            }
            return file + rest;
        }

        /// <summary>For <see cref="FullText"/>: the text at a point, when not all of it is written there.</summary>
        internal void Look(TextLook look)
        {
            var r = RowAt(look.At);
            if (r == null) return;
            var x = new int[Columns.Count];
            for (int c = 0; c < x.Length; c++) x[c] = Columns[c].Left + TextStart(r, c);
            var place = PlaceOf(r);
            if (bare && SwitchAt(look.At) == r) { look.Text = r.Cells[SwitchColumn]; look.Place = new Rectangle(Columns[SwitchColumn].Left, place.Y, Columns[SwitchColumn].Width, place.Height); return; }
            var texts = Texts(r, x, r.Height);
            foreach (var t in texts)
            {
                var at = t.Place;
                at.Offset(0, place.Y);   // (from the row to the list)
                if (!at.Contains(look.At)) continue;
                if (t.Cut || Columns[t.Column].Path && t.Text != t.Full && t.Text.Contains("…") || t.Column == 0 && texts.Any(o => o.Column == 0 && o.Cut)) { look.Text = t.Full; look.Place = at; }
            }
        }

        /// <summary>Icon, dot and switch of one cell; returns where its text starts.</summary>
        int DrawParts(Graphics g, Row r, IRowInfo info, int column, int h, Color bg)
        {
            var p = Theme.Current;
            int x = Columns[column].Left + S(12);
            if (column == 0)
            {
                DrawIcon(g, info, new Rectangle(x, (h - IconSize) / 2, IconSize, IconSize), bg, r.Gone);
                x += IconSize + S(10);
            }
            if (column == DotColumn && info != null && info.Dot > 0)
            {
                Color dc = info.Dot == 1 ? p.Success : info.Dot == 2 ? p.TextDim : info.Dot == 4 ? p.Accent : info.Dot == 5 ? p.Warning : p.Danger;
                int d = S(8);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(Anim.Blend(dc, bg, r.Gone))) g.FillEllipse(b, x, (h - d) / 2f, d, d);
                g.SmoothingMode = SmoothingMode.None;
                x += S(16);
            }
            if (column == SwitchColumn)
            {
                var s = r.Tag as ISwitchRow;
                if (s != null && s.SwitchShown) DrawSwitch(g, x, h, r.Turn >= 0 ? r.Turn : s.SwitchOn ? 1 : 0, r.Over, r.Press, bg, r.Gone);
                x += SwitchRoom;
            }
            return x;
        }

        /// <summary>The switches at rest are the same picture row after row: drawn once for its colours, copied after that.</summary>
        void DrawSwitch(Graphics g, int x, int h, float on, float hover, float press, Color bg, float dim)
        {
            int w = S(SwitchDesignW), sh = S(SwitchDesignH), room = S(2);
            var place = new RectangleF(room, room, w, sh);
            bool rest = (on == 0 || on == 1) && (hover == 0 || hover == 1) && press == 0 && dim == 0;
            string key = rest ? on + "|" + hover + "|" + bg.ToArgb() + "|" + w : null;
            int y = (h - sh) / 2 - room;
            x -= room;
            Bitmap b = null;
            if (rest && !switches.TryGetValue(key, out b))
            {
                if (switches.Count > 60) DropPictures();
                switches[key] = b = new Bitmap(w + room * 2, sh + room * 2 + 1, PixelFormat.Format32bppPArgb);
                using (var to = Graphics.FromImage(b)) { to.Clear(bg); Switch.Draw(to, place, on, hover, 0, bg, 0); }
            }
            if (b != null) { g.DrawImage(b, new Rectangle(x, y, b.Width, b.Height), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel); return; }
            place.Offset(x, y);
            Switch.Draw(g, place, on, hover, press, bg, dim);
        }

        readonly Dictionary<string, Bitmap> switches = new Dictionary<string, Bitmap>();
        readonly Dictionary<Bitmap, Bitmap> scaled = new Dictionary<Bitmap, Bitmap>();

        void DropPictures()
        {
            foreach (var b in switches.Values) b.Dispose();
            switches.Clear();
        }

        /// <summary>Icons are scaled once, in high quality, to the size they are drawn at.</summary>
        Bitmap Scaled(Bitmap src, int size)
        {
            Bitmap b;
            if (scaled.TryGetValue(src, out b) && b.Width == size) return b;
            if (b != null) b.Dispose();   // the zoom changed
            b = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, size, size));
            }
            return scaled[src] = b;
        }

        void DrawIcon(Graphics g, IRowInfo info, Rectangle r, Color bg, float gone)
        {
            var p = Theme.Current;
            var own = info as IIconRow;
            Bitmap bmp;
            if (own != null && Icons != null && !string.IsNullOrEmpty(own.IconPath) && Icons.TryGetValue(own.IconPath, out bmp))
            {
                bmp = Scaled(bmp, r.Width);
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                // What is switched off steps back, its picture too.
                float pale = Math.Max(gone, info.RowKind == RowKind.Dim ? 0.45f : 0);
                if (pale <= 0) { g.DrawImage(bmp, r); return; }
                using (var ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(new ColorMatrix { Matrix33 = 1 - pale });
                    g.DrawImage(bmp, r, 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
                }
                return;
            }
            bool missing = info != null && info.RowKind == RowKind.Danger;
            string sign = missing ? "@warning" : info != null && info.Sign.Length > 0 ? info.Sign : DefaultGlyph;
            Signs.Draw(g, sign, r, r.Width, Anim.Blend(missing ? p.Danger : p.TextDim, bg, gone));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DropSheet();
                DropPictures();
                foreach (var b in scaled.Values) b.Dispose();
                scaled.Clear();
                if (buffer != null) buffer.Dispose();
                buffer = null;
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Pixels in memory, reachable both by GDI+ (shapes, icons) and by GDI (text): GDI+ drawing straight onto a window has
    /// to read the screen back for every shape.
    /// </summary>
    sealed class RowBuffer : IDisposable
    {
        public readonly int Width, Height;
        public readonly Graphics G;
        readonly GdiBitmap bits;
        readonly Bitmap bmp;

        public IntPtr Dc { get { return bits.Dc; } }
        public IntPtr Bits { get { return bits.Bits; } }

        public RowBuffer(int w, int h)
        {
            bits = GdiBitmap.Create(w, h);
            if (bits == null) throw new OutOfMemoryException();
            bmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppRgb, bits.Bits);
            G = Graphics.FromImage(bmp);
            Width = w;
            Height = h;
        }

        public void Dispose()
        {
            G.Dispose();
            bmp.Dispose();
            bits.Dispose();
        }
    }

    /// <summary>
    /// Text of the rows, straight through GDI: every text is measured once and kept (DrawText measures anew each time: for
    /// a screenful of rows half of a 60 Hz frame). One that is too long fades out at the edge of its place.
    /// </summary>
    static unsafe class Letters
    {
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr hdc, int color);
        [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool GetTextExtentPoint32W(IntPtr hdc, string text, int len, out SIZE size);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool GetTextExtentExPointW(IntPtr hdc, string text, int len, int max, out int fit, IntPtr each, out SIZE size);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool ExtTextOutW(IntPtr hdc, int x, int y, uint options, ref RECT rc, string text, int len, IntPtr gaps);

        sealed class Face
        {
            public IntPtr Handle;
            public readonly Dictionary<string, SIZE> Sizes = new Dictionary<string, SIZE>();
        }

        static readonly Dictionary<Font, Face> faces = new Dictionary<Font, Face>();
        static Font last;
        static Face lastFace;
        static readonly IntPtr own = CreateCompatibleDC(IntPtr.Zero);

        static Face Of(Font f)
        {
            if (ReferenceEquals(f, last)) return lastFace;
            Face face;
            if (!faces.TryGetValue(f, out face)) faces[f] = face = new Face { Handle = f.ToHfont() };
            last = f;
            return lastFace = face;
        }

        static SIZE SizeOf(string text, Face face)
        {
            SIZE s;
            if (face.Sizes.TryGetValue(text, out s)) return s;
            var old = SelectObject(own, face.Handle);
            GetTextExtentPoint32W(own, text, text.Length, out s);
            SelectObject(own, old);
            if (face.Sizes.Count > 30000) face.Sizes.Clear();
            face.Sizes[text] = s;
            return s;
        }

        public static int Width(string text, Font f) { return string.IsNullOrEmpty(text) ? 0 : SizeOf(text, Of(f)).W; }
        public static int Height(Font f) { return SizeOf("Ag", Of(f)).H; }

        /// <summary>How many of its letters fit.</summary>
        public static int Fit(string text, Font f, int room)
        {
            int fit;
            SIZE s;
            var old = SelectObject(own, Of(f).Handle);
            GetTextExtentExPointW(own, text, text.Length, Math.Max(0, room), out fit, IntPtr.Zero, out s);
            SelectObject(own, old);
            return fit;
        }

        /// <param name="fade">The colour it goes over into at the right edge (empty: it fits).</param>
        public static void Draw(RowBuffer to, string text, Font f, Rectangle r, Color c, Color fade)
        {
            if (r.Width <= 0) return;
            if (TextDraw.Cut != null && !fade.IsEmpty) TextDraw.Cut(text);
            var face = Of(f);
            var old = SelectObject(to.Dc, face.Handle);
            SetTextColor(to.Dc, ColorTranslator.ToWin32(c));
            SetBkMode(to.Dc, 1 /* TRANSPARENT */);
            var rc = new RECT { Left = r.Left, Top = Math.Max(0, r.Top - 2), Right = r.Right, Bottom = Math.Min(to.Height, r.Bottom + 2) };
            ExtTextOutW(to.Dc, r.Left, r.Top + (r.Height - SizeOf(text, face).H) / 2 - TextDraw.Lift(f, r.Height), 0x4 /* ETO_CLIPPED */, ref rc, text, text.Length, IntPtr.Zero);
            SelectObject(to.Dc, old);
            if (fade.IsEmpty) return;
            GdiFlush();
            int wide = Math.Min(Theme.S(28), r.Width / 2), from = r.Right - wide;
            for (int x = 0; x < wide; x++)
            {
                int k = 256 * (x + 1) / wide, px = from + x;
                if (px < 0 || px >= to.Width) continue;
                for (int y = rc.Top; y < rc.Bottom; y++)
                {
                    byte* b = (byte*)to.Bits + (y * to.Width + px) * 4;
                    b[0] = (byte)(b[0] + ((fade.B - b[0]) * k >> 8));
                    b[1] = (byte)(b[1] + ((fade.G - b[1]) * k >> 8));
                    b[2] = (byte)(b[2] + ((fade.R - b[2]) * k >> 8));
                }
            }
        }

        public static void Flush() { GdiFlush(); }
    }

    /// <summary>
    /// The on/off switch: a full round track and a knob nearly as high that lies on it. The knob grows a little under the
    /// pointer, stretches while it is held and glides over.
    /// </summary>
    static class Switch
    {
        public const int Slide = 220;

        /// <summary>Off quickly, a long soft landing.</summary>
        public static float Ease(float t) { float u = 1 - t; return 1 - u * u * u * u; }

        /// <param name="on">Where the knob is, 0 to 1.</param>
        /// <param name="dim">How much it all goes into the background.</param>
        public static void Draw(Graphics g, RectangleF r, float on, float hover, float press, Color back, float dim)
        {
            var p = Theme.Current;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Color off = p.IsDark ? Anim.Blend(Color.FromArgb(0x4A, 0x4D, 0x56), Color.FromArgb(0x5A, 0x5E, 0x69), hover) : Anim.Blend(Color.FromArgb(0xC3, 0xC7, 0xD0), Color.FromArgb(0xAF, 0xB4, 0xBF), hover);
            Color lit = Anim.Blend(p.Accent, Color.White, 0.10f * hover);
            Color track = Anim.Blend(Anim.Blend(off, lit, on), back, dim), top = Anim.Blend(track, Color.White, 0.10f * on * (1 - dim));
            using (var path = Theme.RoundRect(r, r.Height / 2))
            using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), top, track, 90f))
                g.FillPath(b, path);

            float gap = r.Height * 0.135f, d = r.Height - gap * 2 + hover * r.Height * 0.03f, w = d + press * r.Height * 0.22f;
            gap = (r.Height - d) / 2;
            float x = Anim.Lerp(r.X + gap, r.Right - gap - w, on), y = r.Y + gap;
            // Two faint rounds under it, the wider the fainter: a shadow without an edge.
            for (int i = 2; i > 0; i--)
                using (var b = new SolidBrush(Color.FromArgb((int)((p.IsDark ? 38 : 26) * (1 - dim)), 0, 0, 0)))
                using (var path = Theme.RoundRect(new RectangleF(x - i * 0.5f, y + i * 0.6f - 0.3f, w + i, d + i * 0.5f), (d + i) / 2)) g.FillPath(b, path);
            Color knob = Anim.Blend(p.IsDark ? Color.FromArgb(0xD5, 0xD8, 0xDF) : Color.White, Color.White, on);
            using (var path = Theme.RoundRect(new RectangleF(x, y, w, d), d / 2))
            using (var b = new SolidBrush(Anim.Blend(knob, back, dim))) g.FillPath(b, path);
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.SmoothingMode = SmoothingMode.None;
        }
    }
}
