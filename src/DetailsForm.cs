using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>Everything known about one entry or process. A click on a line copies it.</summary>
    class DetailsForm : ThemedWindow
    {
        class Row
        {
            public string Label, Value;
            public Color? Color;
            /// <summary>What takes a while to find out: done in the background, "…" stands there until then.</summary>
            public Action<Row> Late;
        }

        readonly Sheet sheet;
        readonly SoftTip tip = new SoftTip();

        DetailsForm(IHost host, Control page, string name, string under, string file, List<Row> rows, Action openPlace, string openText)
            : base(L.T("Подробнее", "Details"), new Size(S(820), S(640)))
        {
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            bool exists = PathUtil.SafeExists(file);
            if (exists) AddFileRows(rows, file);

            var head = new Head(name, under, exists ? Native.GetIcon(file, true) : null) { Dock = DockStyle.Top, Height = S(64) };
            sheet = new Sheet(rows) { Dock = DockStyle.Fill };
            var bar = new BufferedPanel { Dock = DockStyle.Bottom, Height = S(52), BackColor = Theme.Current.Bg };
            var buttons = new List<FlatButton>();
            Action<string, string, string, bool, Action> add = (glyph, text, note, on, act) =>
            {
                var b = new FlatButton(text, glyph) { Enabled = on };
                b.Click += (s, e) => act();
                tip.SetToolTip(b, note);
                buttons.Add(b);
                bar.Controls.Add(b);
            };
            add("@folder", L.T("Показать файл", "Show the file"), L.T("Открыть папку с файлом в Проводнике", "Open the file's folder in Explorer"), exists, () => Places.ShowFile(host, file));
            if (openPlace != null) add("@open", openText, L.T("Открыть запись в программе Windows, где она хранится", "Open the entry in the Windows tool that keeps it"), true, openPlace);
            add("@globe", L.T("Найти в интернете", "Search the web"), L.T("Откроет браузер с поиском по имени", "Opens the browser and searches by the name"), true, () => Lookup.Web(host, name, file, under));
            add("@shield", "VirusTotal", L.T("Откроет в браузере, что антивирусы знают об этом файле. Сам файл не отправляется, только его SHA-256", "Shows in the browser what antivirus engines know about this file. The file is not sent, only its SHA-256"), exists, () => Lookup.VirusTotal(host, page, file));
            int x = 0;
            foreach (var b in buttons)
            {
                b.Location = new Point(x, S(14));
                x = b.Right + S(8);
            }
            Body.Controls.Add(sheet);
            Body.Controls.Add(bar);
            Body.Controls.Add(head);
            AddButton(L.T("Закрыть", "Close"), "", ButtonKind.Primary, DialogResult.OK);
            var copy = new FlatButton(L.T("Копировать всё", "Copy everything"), "@copy", ButtonKind.Ghost);
            copy.Location = new Point(S(16), (Footer.Height - copy.Height) / 2);
            copy.Click += (s, e) => Copy(name + Environment.NewLine + string.Join(Environment.NewLine, rows.Select(r => r.Label + ": " + r.Value)));
            Footer.Controls.Add(copy);
            // As wide as its buttons take, as tall as its lines take: a dialog has no empty room at its end.
            int w = Math.Max(S(720), x - S(8) + Body.Padding.Horizontal);
            ClientSize = new Size(Math.Min(w, Screen.FromPoint(MousePosition).WorkingArea.Width - S(40)), ClientSize.Height);
            int need = head.Height + bar.Height + Body.Padding.Vertical + Footer.Height + sheet.Needed(ClientSize.Width - Body.Padding.Horizontal);
            ClientSize = new Size(ClientSize.Width, Math.Min(need, Screen.FromPoint(MousePosition).WorkingArea.Height - S(80)));

            if (exists)
            {
                var th = new Thread(() =>
                {
                    foreach (var late in rows.Where(r => r.Late != null).ToList())
                    {
                        var found = new Row { Value = "" };
                        try { late.Late(found); }
                        catch (Exception ex) { found.Value = ex.Message; }
                        var row = late;
                        try { BeginInvoke((MethodInvoker)delegate { row.Value = found.Value; row.Color = found.Color; sheet.Invalidate(); }); }
                        catch (InvalidOperationException) { return; }
                    }
                    string hash;
                    try { hash = Lookup.Sha256(file); }
                    catch (Exception ex) { hash = ex.Message; }
                    try { BeginInvoke((MethodInvoker)delegate { rows.First(r => r.Label == "SHA-256").Value = hash; sheet.Invalidate(); }); }
                    catch (InvalidOperationException) { }
                }) { IsBackground = true, Name = "hash" };
                Shown += (s, e) => th.Start();
            }
        }

        static void Copy(string text)
        {
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }

        static void AddFileRows(List<Row> rows, string file)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(file);
                string about = string.Join(" · ", new[] { v.FileDescription, v.ProductVersion ?? v.FileVersion }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct());
                if (about.Length > 0) rows.Add(new Row { Label = L.T("Описание и версия", "Description and version"), Value = about });
                var f = new FileInfo(file);
                rows.Add(new Row { Label = L.T("Размер и дата файла", "File size and date"), Value = L.Size(f.Length) + " · " + f.LastWriteTime.ToString("g", L.Culture) });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            rows.Add(new Row { Label = "SHA-256", Value = "…" });
        }

        public static void ShowFor(IHost host, Control page, AutorunItem it)
        {
            var p = Theme.Current;
            var rows = new List<Row>();
            Action<string, string, Color?> add = (label, value, color) => { if (!string.IsNullOrEmpty(value)) rows.Add(new Row { Label = label, Value = value, Color = color }); };
            string state = it.StateText;
            if (!it.Enabled && it.DisabledSince.HasValue) state += L.T(" с ", " since ") + it.DisabledSince.Value.ToString("g", L.Culture);
            if (it.Kind == SourceKind.Service && it.Enabled) state = L.T("Автоматически · ", "Automatic · ") + state.ToLower(L.Culture);
            if (it.RunningText.Length > 0) state += " · " + it.RunningText.ToLower(L.Culture);
            add(it.Kind == SourceKind.Service ? L.T("Запуск", "Start") : L.T("Состояние", "State"), state, null);
            if (it.Kind == SourceKind.Task) add(L.T("Когда запускается", "When it starts"), it.TriggersText, null);
            add(L.T("Команда", "Command"), it.Command, null);
            string file = it.SignPath.Length > 0 ? it.SignPath : it.ExePath;
            add(L.T("Файл", "File"), file + (it.FileExists ? "" : L.T(" — не найден", " — not found")), it.FileExists ? (Color?)null : p.Danger);
            add(L.T("Издатель", "Publisher"), it.FileExists ? it.PublisherText : "", it.Unsigned ? (Color?)p.Warning : null);
            if (it.Kind != SourceKind.Service && it.Kind != SourceKind.Task || it.Impact != null)
                add(L.T("Влияние на запуск", "Startup impact"), !it.Enabled ? "" : it.Impact != null ? it.Impact.Details : it.Special == Special.None ? L.T("Windows ещё не измерила", "Not measured by Windows yet") : "", null);
            add(L.T("Где записано", "Where it is written"), it.Kind == SourceKind.Registry ? Places.FullKey(it) + "\\" + it.ApprovedName
                : it.Kind == SourceKind.StartupFolder ? it.FilePath : it.Kind == SourceKind.Task ? it.TaskPath : it.Kind == SourceKind.Service ? it.ServiceName : it.PackageFamily + " · " + it.TaskId, null);
            add(it.Kind == SourceKind.Task || it.Kind == SourceKind.Service ? L.T("От имени", "Runs as") : L.T("Пользователь", "User"), it.PerUser ? L.T("каждый, кто вошёл в систему", "everyone who signs in") : it.UserName, null);
            if (it.FirstSeen.HasValue) add(L.T("Впервые замечено", "First seen"), it.FirstSeen.Value.ToString("g", L.Culture), null);
            string open = it.Kind == SourceKind.Registry ? L.T("Открыть реестр", "Open the registry") : it.Kind == SourceKind.StartupFolder ? null
                : it.Kind == SourceKind.Task ? L.T("Планировщик", "Task Scheduler") : it.Kind == SourceKind.Service ? L.T("Службы", "Services") : L.T("Параметры", "Settings");
            using (var f = new DetailsForm(host, page, it.Name, it.Location, file, rows, open != null ? () => Places.Open(host, it) : (Action)null, open)) f.ShowDialog(host.Window);
        }

        public static void ShowFor(IHost host, Control page, ProcInfo pi)
        {
            var rows = new List<Row>();
            if (pi.Path.Length > 0)
            {
                rows.Add(new Row { Label = L.T("Файл", "File"), Value = pi.Path });
                rows.Add(new Row
                {
                    Label = L.T("Издатель", "Publisher"),
                    Value = "…",
                    Late = r =>
                    {
                        var sig = Signature.Check(pi.Path);
                        r.Value = sig.State == SigState.Signed ? sig.Signer : (sig.State == SigState.Invalid ? L.T("Подпись недействительна", "Invalid signature") : L.T("Нет подписи", "Not signed")) + (pi.Publisher.Length > 0 ? " · " + pi.Publisher : "");
                        r.Color = sig.State == SigState.Signed ? (Color?)null : Theme.Current.Warning;
                    },
                });
            }
            rows.Add(new Row { Label = L.T("Память", "Memory"), Value = L.Size(pi.Memory) });
            try
            {
                using (var p = Process.GetProcessById(pi.Pid)) rows.Add(new Row { Label = L.T("Запущен", "Started"), Value = p.StartTime.ToString("g", L.Culture) });
            }
            catch (Exception ex) { if (!(ex is ArgumentException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)) throw; }
            // Whose doing it is: the entries that start this file.
            var by = Inventory.Startup.Concat(Inventory.Tasks).Concat(Inventory.Services).Where(i => i.Enabled && pi.Autorun && string.Equals(i.ExePath, pi.Path, StringComparison.OrdinalIgnoreCase)).Select(i => i.Location + " · " + i.Name).Distinct().Take(3).ToList();
            if (by.Count > 0) rows.Add(new Row { Label = L.T("Запускает", "Started by"), Value = string.Join("\n", by) });
            using (var f = new DetailsForm(host, page, pi.Name, "PID " + pi.Pid, pi.Path, rows, null, null)) f.ShowDialog(host.Window);
        }

        /// <summary>The icon, the name and where it is from.</summary>
        class Head : SkinControl
        {
            readonly string name, under;
            readonly Bitmap icon;

            public Head(string name, string under, Bitmap icon)
            {
                this.name = name; this.under = under; this.icon = icon;
                SetStyle(ControlStyles.Selectable, false);
            }

            public override string AccessName { get { return name + ", " + under; } }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = Theme.Current;
                var g = e.Graphics;
                g.Clear(ParentBg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var tile = new RectangleF(0, 0, S(48), S(48));
                Theme.FillRound(g, p.Surface, tile, S(10));
                if (icon != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(icon, new Rectangle(S(8), S(8), S(32), S(32)));
                }
                else Signs.Draw(g, "@window", new PointF(tile.Width / 2, tile.Height / 2), S(Signs.InTile), p.AccentInk);
                TextDraw.DrawText(g, name, Theme.TitleFont, new Rectangle(S(62), 0, Width - S(62), S(28)), p.Text, TextLeft);
                TextDraw.DrawText(g, under, Theme.UiFont, new Rectangle(S(62), S(27), Width - S(62), S(22)), p.TextDim, TextLeft);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && icon != null) icon.Dispose();
                base.Dispose(disposing);
            }
        }

        /// <summary>Lines of "what: value" on a card.</summary>
        class Sheet : SkinControl
        {
            const TextFormatFlags Wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            readonly List<Row> rows;
            readonly Tweened lit;
            int over = -1, copied = -1;

            public Sheet(List<Row> rows)
            {
                this.rows = rows;
                lit = new Tweened(Invalidate);
                SetStyle(ControlStyles.Selectable, false);
            }

            public override string AccessName { get { return string.Join(". ", rows.Select(r => r.Label + ": " + r.Value)); } }

            int LabelW { get { return S(16) + rows.Max(r => L.Widest(r.Label, t => MeasureWidth(t, Theme.UiFont))) + S(20); } }

            /// <summary>One line's height (measured without a middle to stand in: with it, Windows tells only a part).</summary>
            static int Line { get { return TextDraw.MeasureText("Ag", Theme.UiFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Height; } }

            int RowH(Row r, int width)
            {
                int line = Line;
                // (The hash comes later: its line is as tall as it will be.)
                string text = r.Label == "SHA-256" ? new string('8', 64) : r.Value;
                int h = TextDraw.MeasureText(text, Theme.UiFont, new Size(width - LabelW - S(16), 0), Wrap & ~TextFormatFlags.EndEllipsis).Height;
                return Math.Max(line, Math.Min(h, line * 3)) + S(12);
            }

            /// <summary>It fits into three lines. (Told to shorten, Windows shortens a long path in its first line, though there is room for the rest below.)</summary>
            bool Whole(string text)
            {
                return TextDraw.MeasureText(text, Theme.UiFont, new Size(Width - LabelW - S(16), 0), Wrap & ~TextFormatFlags.EndEllipsis).Height
                    <= 3 * Line;
            }

            public int Needed(int width) { return rows.Sum(r => RowH(r, width)) + S(16); }

            int At(int y)
            {
                int top = S(8);
                for (int i = 0; i < rows.Count; i++)
                {
                    int h = RowH(rows[i], Width);
                    if (y >= top && y < top + h) return i;
                    top += h;
                }
                return -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int i = At(e.Y);
                if (i == over) return;
                over = i;
                copied = -1;
                Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
                lit.Set(0);
                if (i >= 0) lit.To(1, 120); else Invalidate();
            }

            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = copied = -1; Invalidate(); }

            protected override void OnClick(EventArgs e)
            {
                base.OnClick(e);
                if (!LeftClick(e) || over < 0) return;
                Copy(rows[over].Value);
                copied = over;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = Theme.Current;
                var g = e.Graphics;
                g.Clear(ParentBg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.FillRoundFast(g, p.Surface, new RectangleF(0, 0, Width, Height), S(10));
                int y = S(8), left = LabelW;
                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    int h = RowH(r, Width);
                    if (i == over) Theme.FillRound(g, Anim.Blend(p.Surface, p.Hover, lit.Value * 0.7f), new RectangleF(S(6), y, Width - S(12), h), S(6));
                    bool said = i == copied;
                    TextDraw.DrawText(g, said ? L.T("Скопировано", "Copied") : r.Label, Theme.UiFont, new Rectangle(S(16), y + S(6), left - S(20), h - S(12)), said ? p.Success : p.TextDim, TextLeft & ~TextFormatFlags.VerticalCenter);
                    TextDraw.DrawText(g, r.Value, Theme.UiFont, new Rectangle(left, y + S(6), Width - left - S(16), h - S(12) + 1), r.Color ?? p.Text, Whole(r.Value) ? Wrap & ~TextFormatFlags.EndEllipsis : Wrap);
                    y += h;
                }
            }
        }
    }
}
