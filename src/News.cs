using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>"What's new": what this version added and where to find it, each with its sign, all of it seen at once.</summary>
    class NewsForm : ThemedWindow
    {
        class Item { public string Sign, Title, Text; }

        NewsForm() : base(L.T("Что нового в 1.3", "What's new in 1.3"), new Size(S(860), S(640)))
        {
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            var view = new Sheet(new[]
            {
                New("@layout", L.T("Новый вид", "New look"), L.T("Размер следует за окном, списки прокручиваются плавно, длинные названия видны целиком. Кнопки действий появляются, когда выбрана запись.", "The size follows the window, lists scroll smoothly, long names take a second line. Action buttons show once an entry is selected.")),
                New("@power", L.T("Выключатель в строке", "A switch in the row"), L.T("Включить или отключить запись — один щелчок в столбце «Состояние».", "Turn an entry on or off with one click in the State column.")),
                New("@history", L.T("Вернуть удалённое", "Put back what was deleted"), L.T("Вкладка «Копии»: любая удалённая запись возвращается на место.", "Backups tab: any deleted entry goes back to its place.")),
                New("@gauge", L.T("Влияние на запуск", "Startup impact"), L.T("Сколько процессора и диска программа забирает при входе — по замерам самой Windows.", "How much processor and disk a program takes at sign-in, as measured by Windows itself.")),
                New("@megaphone", L.T("Новые записи", "New entries"), L.T("Что появилось в автозапуске с прошлого раза: жёлтая кнопка внизу и фильтр «Новые».", "What appeared in startup since last time: an amber button at the bottom and the New filter.")),
                New("@info", L.T("Подробнее о записи", "Details of an entry"), L.T("Двойной щелчок: подпись, версия, SHA-256, где записано, поиск в интернете и VirusTotal.", "Double click: signature, version, SHA-256, location, web search and VirusTotal.")),
                New("@timer", L.T("Службы с задержкой", "Delayed services"), L.T("Правая кнопка по службе: запускать её через пару минут после загрузки.", "Right-click a service to start it a couple of minutes after boot.")),
                New("@report", L.T("Отчёт", "Report"), L.T("Меню → «Сохранить отчёт»: все записи в таблице CSV или на странице HTML.", "Menu → Save a report: every entry as a CSV table or an HTML page.")),
            }) { Dock = DockStyle.Fill };
            Body.Controls.Add(view);
            AddButton(L.T("Понятно", "Got it"), "", ButtonKind.Primary, DialogResult.OK);
            // As tall as its text takes: a dialog has no empty room at its end.
            ClientSize = new Size(ClientSize.Width, Math.Min(ClientSize.Height, view.Needed(ClientSize.Width - Body.Padding.Horizontal) + Body.Padding.Vertical + Footer.Height));
        }

        static Item New(string sign, string title, string text) { return new Item { Sign = sign, Title = title, Text = text }; }

        public static void ShowFor(IWin32Window owner)
        {
            using (var f = new NewsForm()) f.ShowDialog(owner);
        }

        /// <summary>The items in two columns on cards.</summary>
        class Sheet : SkinControl
        {
            const TextFormatFlags Wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            readonly Item[] items;

            public Sheet(Item[] items)
            {
                this.items = items;
                SetStyle(ControlStyles.Selectable, false);
            }

            public override string AccessName { get { return string.Join(". ", items.Select(i => i.Title + ": " + i.Text)); } }

            int TextWidth(int card) { return card - S(84); }

            public int CardHeight(int width)
            {
                int card = (width - S(10)) / 2;
                return S(40) + S(14) + items.Max(i => TextDraw.MeasureText(i.Text, Theme.UiFont, new Size(TextWidth(card), 0), Wrap).Height);
            }

            public int Needed(int width) { int rows = (items.Length + 1) / 2; return rows * CardHeight(width) + (rows - 1) * S(10); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = Theme.Current;
                var g = e.Graphics;
                g.Clear(ParentBg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int w = (Width - S(10)) / 2, h = CardHeight(Width);
                for (int i = 0; i < items.Length; i++)
                {
                    var it = items[i];
                    int x = i % 2 * (w + S(10)), y = i / 2 * (h + S(10));
                    Theme.FillRound(g, p.Surface, new RectangleF(x, y, w, h), S(10));
                    var tile = new RectangleF(x + S(14), y + S(14), S(40), S(40));
                    Theme.FillRound(g, Signs.Tile(p.Surface, p.Accent, 1), tile, S(10));
                    Signs.Draw(g, it.Sign, new PointF(tile.X + tile.Width / 2, tile.Y + tile.Height / 2), S(Signs.InTile), p.Accent);
                    int tx = x + S(68);
                    TextDraw.DrawText(g, it.Title, Theme.UiBold, new Rectangle(tx, y + S(12), TextWidth(w), S(22)), p.Text, TextLeft);
                    TextDraw.DrawText(g, it.Text, Theme.UiFont, new Rectangle(tx, y + S(36), TextWidth(w), h - S(40)), p.TextDim, Wrap);
                }
            }
        }
    }
}
