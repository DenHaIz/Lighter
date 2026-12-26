using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Lighter
{
    class MainForm : Form, IHost
    {
        public static readonly int ShowMessage = RegisterWindowMessage(Program.Instance + ".Show");

        readonly Panel root = new BufferedPanel(), header = new BufferedPanel(), content = new BufferedPanel();
        readonly Panel pageHost = new BufferedPanel(), footer = new BufferedPanel();
        readonly TabBar tabBar = new TabBar();
        readonly FlatButton btnStop, btnNotice;
        readonly MenuButton btnMenu = new MenuButton();
        readonly MenuPanel menu = new MenuPanel();
        readonly SoftTip tip = new SoftTip();
        readonly TaskBar taskBar = new TaskBar();
        /// <summary>Running jobs, oldest first: the footer shows the newest.</summary>
        readonly List<Activity> tasks = new List<Activity>();
        /// <summary>A job of this run (since the bar last started) failed or was stopped: no tick at the end.</summary>
        bool runFailed, runStopped;
        /// <summary>When the bar's run started: a long one that ends in the background flashes the taskbar button.</summary>
        DateTime runSince;
        readonly System.Windows.Forms.Timer footerTimer = new System.Windows.Forms.Timer { Interval = 200 };
        readonly StatusLine status = new StatusLine();
        readonly Toast toast = new Toast();
        readonly AutorunPage startupPage, tasksPage, servicesPage;
        readonly ProcessPage processPage;
        readonly BackupPage backupPage;
        readonly ListPage[] pages;
        int currentTab;
        int titleWidth;
        bool instantTab;
        public int StartTab;

        static int S(int v) { return Theme.S(v); }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterWindowMessage(string name);

        public MainForm()
        {
            Font = Theme.UiFont;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            // Never larger than the screen (1080p at 150 %, a 1366×768 laptop): the footer would be under the taskbar.
            var room = Screen.FromPoint(MousePosition).WorkingArea.Size;
            var frame = SizeFromClientSize(Size.Empty);
            // (Before anything is made: the first size of everything is then already the right one.)
            var first = new Size(Math.Min(S(1180), room.Width - frame.Width), Math.Min(S(720), room.Height - frame.Height));
            MinimumSize = new Size(Math.Min(S(820), room.Width), Math.Min(S(520), room.Height));
            ClientSize = first;
            Theme.SetZoom(ZoomFor(first));
            Font = Theme.UiFont;
            KeyPreview = true;
            DoubleBuffered = true;
            // One paint buffer for everything, as large as the screen. The default (225 x 96) made every larger control
            // create and free a picture of its own size on every frame: megabytes sixty times a second.
            FitBuffer();
            Icon = Logo.AppIcon;
            Opacity = 0;

            // ----- header: brand, tabs, menu -----
            header.Dock = DockStyle.Top;
            header.Height = S(56);
            header.Paint += PaintHeader;
            tabBar.Height = header.Height;
            tabBar.AddTab("", "@power");
            tabBar.AddTab("", "@clock");
            tabBar.AddTab("", "@settings");
            tabBar.AddTab("", "@pulse");
            tabBar.AddTab("", "@history");
            tabBar.SelectedIndexChanged += (s, e) => OnTabChanged();
            // What starts by itself, what runs now, what was taken away.
            tabBar.Arrange(new[] { 0, 1, 2 }, new[] { 3 }, new[] { 4 });
            btnMenu.Click += (s, e) => ShowMenu();
            menu.Rows = MenuRows;
            menu.Button = btnMenu;
            menu.Room = () => new Rectangle(Side + S(12), header.Bottom + S(2), Math.Max(S(300), header.Width - Side * 2 - S(24)), root.ClientSize.Height - header.Bottom - S(12));
            menu.Closed += () => btnMenu.Open = false;
            header.Controls.Add(tabBar);
            header.Controls.Add(btnMenu);
            header.Resize += (s, e) => LayoutHeader();

            // ----- pages: not docked (docking skips hidden controls); sized by hand -----
            startupPage = new AutorunPage(this, AutorunTab.Startup);
            tasksPage = new AutorunPage(this, AutorunTab.Tasks);
            servicesPage = new AutorunPage(this, AutorunTab.Services);
            processPage = new ProcessPage(this);
            backupPage = new BackupPage(this);
            pages = new ListPage[] { startupPage, tasksPage, servicesPage, processPage, backupPage };
            foreach (var p in pages)
            {
                p.Visible = p == startupPage;
                pageHost.Controls.Add(p);
            }
            pageHost.Dock = DockStyle.Fill;
            pageHost.Resize += (s, e) => PlacePages();
            content.Dock = DockStyle.Fill;
            content.Controls.Add(pageHost);

            // ----- footer -----
            footer.Dock = DockStyle.Bottom;
            footer.Height = S(FooterH);
            status.SetBounds(S(18), 0, S(700), footer.Height);
            // What the person should look at: entries that were not there last time.
            btnNotice = new FlatButton("", "@megaphone", ButtonKind.Ghost);
            btnNotice.SetBaseHeight(36);
            btnNotice.Tint = () => Theme.Current.Warning;
            btnNotice.Visible = false;
            btnNotice.Click += (s, e) => NoticeClicked();
            footer.Controls.Add(status);
            footer.Controls.Add(btnNotice);
            taskBar.Size = new Size(S(150), S(28));
            taskBar.Source = () => Current;
            footer.Controls.Add(taskBar);
            // Stops the running job (a hung one too); shown only while that job can be stopped.
            taskBar.SeenChanged += LayoutFooter;
            btnStop = new FlatButton("", "@close", ButtonKind.Danger);
            btnStop.VisibleChanged += (s, e) => LayoutFooter();
            btnStop.SetBaseHeight(36);
            btnStop.Font = Theme.UiBold;
            btnStop.Visible = false;
            btnStop.Click += (s, e) =>
            {
                var a = Current;
                if (a != null) a.AskCancel();
                UpdateStatus();
            };
            footer.Controls.Add(btnStop);
            footer.Resize += (s, e) => LayoutFooter();
            // The status line follows the running job's stage a few times a second; StatusLine smooths the changes.
            footerTimer.Tick += (s, e) => UpdateStatus();

            // Docking: later-added controls are docked first (outermost).
            root.Dock = DockStyle.Fill;
            root.Controls.Add(content);
            root.Controls.Add(footer);
            root.Controls.Add(header);
            root.Controls.Add(toast);
            root.Controls.Add(menu);
            root.Resize += (s, e) => { toast.Reposition(ToastAnchor()); menu.Close(); };
            Deactivate += (s, e) => menu.Close();
            Controls.Add(root);

            Inventory.Changed += OnInventory;

            ApplyTheme();
            ApplyLanguage();
        }

        public Form Window { get { return this; } }

        static void FitBuffer()
        {
            BufferedGraphicsManager.Current.MaximumBuffer = new Size(SystemInformation.VirtualScreen.Width + 1, SystemInformation.VirtualScreen.Height + 1);
        }

        void PaintHeader(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            int size = S(30);
            Logo.DrawSharp(g, Side + S(18), (header.Height - size) / 2, size);
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            TextDraw.DrawText(g, "Lighter", Theme.TitleFont, new Rectangle(Side + S(58), 0, titleWidth, header.Height), Theme.Current.Text, flags);
        }

        // ---------- language ----------

        static void SetButton(FlatButton b, string text)
        {
            b.Text = text;
            b.Width = b.PreferredWidth;
        }

        void ApplyLanguage()
        {
            Text = L.T("Lighter — автозагрузка Windows", "Lighter — Windows startup manager");
            tabBar.SetTabText(0, L.T("Автозагрузка", "Startup"));
            tabBar.SetTabText(1, L.T("Планировщик", "Scheduler"));
            tabBar.SetTabText(2, L.T("Службы", "Services"));
            tabBar.SetTabText(3, L.T("Процессы", "Processes"));
            tabBar.SetTabText(4, L.T("Копии", "Backups"));
            btnMenu.Text = L.T("Меню", "Menu");
            tip.SetToolTip(btnMenu, L.T("Язык, тема, размер, отчёт", "Language, theme, size, report"));
            if (menu.IsOpen) menu.Refresh();
            ShowNotice();
            SetButton(btnStop, L.T("Прервать", "Stop"));
            tip.SetToolTip(btnStop, L.T("Остановить то, что выполняется сейчас (например, если зависло)", "Stop what is running now (for example, if it hangs)"));
            foreach (var p in pages) p.ApplyLanguage();
            LayoutHeader();
            LayoutFooter();
            UpdateStatus();
        }

        void OnLanguageClick()
        {
            Transition.CrossFade(root, () =>
            {
                L.En = !L.En;
                L.Save();
                ApplyLanguage();
            }, 340);
        }

        // ---------- theme ----------

        void ApplyTheme()
        {
            var p = Theme.Current;
            BackColor = p.Bg;
            foreach (Control c in new Control[] { root, header, content, pageHost, footer })
                c.BackColor = p.Bg;
            foreach (var page in pages) page.ApplyTheme();
            if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
            root.Invalidate(true);
        }

        void OnThemeClick()
        {
            Transition.CrossFade(root, () =>
            {
                Theme.Current = Theme.Current.IsDark ? Theme.Light : Theme.Dark;
                Theme.Save();
                ApplyTheme();
            }, 340);
        }

        // ---------- the menu ----------

        void SetSize(int size)
        {
            Settings.UiSize = size;
            Settings.Save();
            float z = ZoomFor(ClientSize);
            if (Math.Abs(z - Theme.Zoom) > 0.001f)
            {
                Transition.FinishAll();
                Grow(z);
            }
            if (size > 0 && z < size / 100f - 0.01f)
                ShowToast(L.T("Крупнее в этом окне не помещается — увеличьте окно", "Larger does not fit this window — make it bigger"), ToastKind.Info);
        }

        List<MenuRow> MenuRows()
        {
            var line = new MenuRow { Line = true };
            return new List<MenuRow>
            {
                new MenuRow { Key = "lang", Glyph = "@globe", Text = L.T("Язык", "Language"), Options = new[] { "Русский", "English" }, Picked = () => L.En ? 1 : 0, Pick = i => OnLanguageClick() },
                new MenuRow { Key = "theme", Glyph = Theme.Current.IsDark ? "@moon" : "@sun", Text = L.T("Тема", "Theme"), Options = new[] { L.T("Тёмная", "Dark"), L.T("Светлая", "Light") }, Picked = () => Theme.Current.IsDark ? 0 : 1, Pick = i => OnThemeClick() },
                new MenuRow { Key = "size", Glyph = "@text", Text = L.T("Размер интерфейса, %", "Interface size, %"), Below = true, Options = Settings.UiSizes.Select(z => z == 0 ? L.T("Авто", "Auto") : z.ToString()).ToArray(),
                    Picked = () => Math.Max(0, Array.IndexOf(Settings.UiSizes, Settings.UiSize)), Pick = i => SetSize(Settings.UiSizes[i]) },
                line,
                new MenuRow { Key = "report", Glyph = "@report", Text = L.T("Сохранить отчёт", "Save a report"), Do = () => Report.Ask(this) },
                new MenuRow { Key = "folder", Glyph = "@folder", Text = L.T("Открыть папку копий", "Open the backup folder"), Do = OpenBackups },
                line,
                new MenuRow { Key = "news", Glyph = "@info", Text = L.T("Что нового в ", "What's new in ") + "Lighter " + typeof(MainForm).Assembly.GetName().Version.ToString(3), Do = ShowNews },
            };
        }

        void ShowNews() { NewsForm.ShowFor(this); }

        void OpenBackups()
        {
            try
            {
                Backup.EnsureDir();
                Places.ShowFile(this, Backup.Dir);
            }
            catch (Exception ex) { ShowToast(L.T("Не удалось открыть папку: ", "Could not open the folder: ") + ex.Message, ToastKind.Error); }
        }

        void ShowMenu()
        {
            menu.Toggle();
            btnMenu.Open = menu.IsOpen;
        }

        // ---------- entries that were not there last time (footer, amber) ----------

        /// <summary>New data: the open tab fades into it by itself, the others are filled one by one while nothing moves, so they open ready.</summary>
        void OnInventory(bool onlyProcs)
        {
            if (IsDisposed) return;
            if (!onlyProcs) ShowNotice();
            UpdateStatus();
            int wait = 700;
            foreach (var p in pages)
            {
                var page = p;
                if (page.Visible) continue;
                Anim.WhenStill(wait, () => { if (!IsDisposed && !page.Visible) page.CatchUp(); });
                wait += 250;
            }
        }

        void ShowNotice()
        {
            int n = Inventory.Fresh;
            if (n > 0)
            {
                SetButton(btnNotice, L.T("Новых записей: ", "New entries: ") + n);
                tip.SetToolTip(btnNotice, L.T("Появились в автозапуске с прошлого раза. Нажмите, чтобы посмотреть", "Appeared in startup since last time. Click to see them"));
            }
            bool show = n > 0;
            if (show != btnNotice.Visible)
            {
                btnNotice.Visible = show;
                if (show) btnNotice.Appear();
            }
            LayoutFooter();
        }

        void NoticeClicked()
        {
            Inventory.Fresh = 0;
            var with = new[] { startupPage, tasksPage, servicesPage }.Where(p => p.HasNew).ToArray();
            foreach (var p in with) if (!p.Visible) p.ShowNew();
            if (with.Length > 0)
            {
                int tab = with.Contains(pages[currentTab]) ? currentTab : Array.IndexOf(pages, with[0]);
                OpenTab(tab);
                ((AutorunPage)pages[tab]).ShowNew();
            }
            ShowNotice();
        }

        // ---------- window lifetime ----------

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // Create every page's window now: background loads post back to them even while hidden.
            foreach (var p in pages) p.CreateControl();
            foreach (var p in pages)
            {
                IntPtr unused = p.Handle;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyTitleBar(Handle);
        }

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr window, int how);

        /// <summary>Brings the window up from the taskbar the way it was: a maximised one stays maximised.</summary>
        void Unminimise()
        {
            if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 9 /* SW_RESTORE */);
            Activate();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (StartTab > 0)
            {
                // Opened on another tab (/tab:N): switch before the window appears, no transition.
                instantTab = true;
                tabBar.SelectedIndex = StartTab;
                instantTab = false;
            }
            // The first tab starts its work once the window is in: results landing mid-fade made it stutter.
            FadeIn(() =>
            {
                pages[currentTab].Activate();
                Inventory.Load(this, this);
            });
        }

        /// <summary>
        /// Every tab is built and painted once off-screen before the window shows: on the first visit that work
        /// (window handles, code compiled on first use) held the switch for a tenth of a second.
        /// </summary>
        void Warm()
        {
            foreach (var p in pages)
            {
                if (p.Visible) continue;
                Fresh(p);
                p.SendToBack();
                p.Visible = true;
                var picture = GdiBitmap.Snap(p);
                if (picture != null) picture.Dispose();
                p.Visible = false;
            }
        }

        void FadeIn(Action done = null)
        {
            Warm();
            // The first opacity change composes the layered window once, which is slow: pay for it
            // (and for the first paint) before the clock starts.
            WindowFx.Fade(this, 0.01);
            WindowFx.PaintNow(this);
            Anim.Run(this, 230, t => WindowFx.Fade(this, 0.01 + 0.99 * t), () =>
            {
                WindowFx.EndFade(this);
                if (done != null) done();
            });
        }

        /// <summary>A dialog holds this window: Windows switches it off, and Enabled does not know of it.</summary>
        bool DialogOpen { get { return IsHandleCreated && !IsWindowEnabled(Handle); } }
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // (A switch turned a moment ago: the change waits for its knob, not for the next run.)
            foreach (var p in new[] { startupPage, tasksPage, servicesPage }) if (e.CloseReason == CloseReason.UserClosing) p.Finish(); else p.Settle();
            base.OnFormClosing(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x7E /* WM_DISPLAYCHANGE */) { FitBuffer(); FitZoom(); }
            if (m.Msg == ShowMessage && ShowMessage != 0)
            {
                // wParam 1..5 also opens that tab (Lighter.exe /tab:N while a copy runs).
                Unminimise();
                int tab = m.WParam.ToInt32();
                if (tab >= 1 && tab <= pages.Length && !DialogOpen) tabBar.SelectedIndex = tab - 1;
                return;
            }
            base.WndProc(ref m);
        }

        // ---------- layout ----------

        /// <summary>
        /// Free space at either side: on a wide window the content stays a column of a comfortable width in the middle,
        /// with the header and the footer in line with it.
        /// </summary>
        int Side { get { return Math.Max(0, (root.ClientSize.Width - S(2200)) / 2); } }

        void PlacePages()
        {
            var r = pageHost.ClientRectangle;
            r.Inflate(-Side, 0);
            foreach (var p in pages) if (p.Visible || !Page.Dragged && !Page.Jump) p.Bounds = r;
        }

        /// <summary>
        /// The size picked in the menu, as long as the layout fits the window at it. Otherwise the window itself decides, and
        /// only it (not the screen it is on): a window of medium size is written small and holds much, a whole Full HD or
        /// 2K screen gets larger letters, a 4K one larger still. In steps of 5 %, with a little play at each, so that a few
        /// pixels more or less change nothing.
        /// </summary>
        float ZoomFor(Size client)
        {
            float w = client.Width / Theme.Dpi, h = client.Height / Theme.Dpi, fit = Math.Min(w / 880, h / 500);
            if (Settings.UiSize > 0) return Math.Max(Theme.MinZoom, Math.Min(Settings.UiSize / 100f, Down(fit)));
            float raw = Math.Min(AutoZoom(w, h), fit), now = Theme.Zoom;
            // A maximised window never gets less than the usual size: there is nothing larger to make of it.
            if (WindowState == FormWindowState.Maximized) raw = Math.Max(raw, Math.Min(1, fit));
            float step = (float)Math.Round(raw * 20) / 20;
            if (Math.Abs(step - now) < 0.051f && Math.Abs(raw - now) < 0.032f) step = now;
            return Math.Max(Theme.MinZoom, Math.Min(Theme.MaxZoom, step));
        }

        /// <summary>The size for a window of so many design pixels: 0.95 for the usual one of 1180 × 720, 1.2 for all of a 2K screen at 125 %.</summary>
        internal static float AutoZoom(float w, float h)
        {
            float over = Math.Min(w / 1180, h / 720) - 1;
            return 0.95f + over * (over > 0 ? 0.5f : 0.6f);
        }

        static float Down(float zoom) { return (float)Math.Floor(zoom * 100 + 0.001f) / 100; }

        protected override void OnResizeBegin(EventArgs e) { base.OnResizeBegin(e); Page.Dragged = true; }

        /// <summary>
        /// What comes out is put on the screen as one picture. While the border is dragged the letters keep their size and only
        /// the places follow: a change of size in the middle made everything leap. It comes when the border is let go
        /// (<see cref="OnResizeEnd"/>), or at once when the window goes to the whole screen and back.
        /// </summary>
        protected override void OnResize(EventArgs e)
        {
            if (pages == null || !IsHandleCreated) { base.OnResize(e); return; }
            // On the way to the taskbar the window has no size at all: the pages are not laid out for that.
            if (WindowState == FormWindowState.Minimized || ClientSize.Width < 10) return;
            bool jump = !Page.Dragged, seen = Visible && Opacity > 0;
            if (jump && ClientSize == sized) { base.OnResize(e); return; }
            sized = ClientSize;
            Page.Jump = jump;
            double t0 = Anim.Now, t1 = t0, t2 = t0;
            bool zoomed = false;
            if (seen) Redraw(root, false);
            try
            {
                zoomed = jump && BeginZoom(ZoomFor(ClientSize));
                t1 = Anim.Now;
                base.OnResize(e);
                if (zoomed) EndZoom();
                t2 = Anim.Now;
            }
            finally { if (seen) Redraw(root, true); }
            if (seen) Present();
            if (Anim.FrameLog != null)
                Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "R\t{0:F1}\t{1}x{2}{3}\tzoom {4:F1}\tlayout {5:F1}\tpicture {6:F1}",
                    t0, ClientSize.Width, ClientSize.Height, zoomed ? " " + Theme.Zoom : "", t1 - t0, t2 - t1, Anim.Now - t2));
            Page.Jump = false;
            if (jump) RestLater();
        }

        /// <summary>The size laid out last (back from the taskbar there is nothing to do).</summary>
        Size sized;

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr GetDCEx(IntPtr h, IntPtr region, uint flags);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr region, uint flags);

        static void Redraw(Control c, bool on) { SendMessage(c.Handle, 0x0B /* WM_SETREDRAW */, (IntPtr)(on ? 1 : 0), IntPtr.Zero); }

        /// <summary>
        /// The whole window drawn aside, then shown at once. (Left to themselves some thirty controls paint one after
        /// another, and between two refreshes of the screen half of them stand where they were.)
        /// </summary>
        void Present()
        {
            double t0 = Anim.Now;
            // One sheet for the whole drag: a new one of seven megabytes at every step took a fifth of a frame by itself.
            var size = root.Size;
            if (sheet == null || sheet.Size.Width < size.Width || sheet.Size.Height < size.Height)
            {
                if (sheet != null) sheet.Dispose();
                var screen = Screen.FromControl(this).Bounds.Size;
                sheet = GdiBitmap.Create(Math.Max(size.Width, screen.Width), Math.Max(size.Height, screen.Height));
            }
            double t1 = Anim.Now;
            if (sheet != null) sheet.Put(root, 0, 0, false);
            double t2 = Anim.Now;
            IntPtr dc = sheet == null ? IntPtr.Zero : GetDCEx(root.Handle, IntPtr.Zero, 0x2 /* DCX_CACHE: over the children as well */);
            if (dc == IntPtr.Zero) { root.Invalidate(true); return; }
            GdiBitmap.BitBlt(dc, 0, 0, size.Width, size.Height, sheet.Dc, 0, 0, GdiBitmap.SRCCOPY);
            ReleaseDC(root.Handle, dc);
            if (!Page.Dragged) DropSheet();
            if (Anim.FrameLog != null) Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "S\t{0:F1}\tsheet {1:F1}\tprint {2:F1}\tblit {3:F1}", t0, t1 - t0, t2 - t1, Anim.Now - t2));
            RedrawWindow(root.Handle, IntPtr.Zero, IntPtr.Zero, 0x0008 | 0x0020 | 0x0080 /* valid, nothing to erase, all children */);
        }

        GdiBitmap sheet;

        void DropSheet()
        {
            if (sheet != null) sheet.Dispose();
            sheet = null;
        }

        /// <summary>(Moved to another screen without a new size: that one may be larger.)</summary>
        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            Page.Dragged = false;
            DropSheet();
            FitZoom(true);
            RestLater();
        }

        /// <summary>What is not in sight is laid out once the window stands. (A tab opened earlier: then.)</summary>
        void RestLater()
        {
            Anim.Run(restKey, 320, t => { }, () =>
            {
                if (Page.Dragged || IsDisposed) return;
                foreach (var p in pages) Fresh(p);
                PlacePages();
                foreach (var p in pages) p.Rest();
            }, t => t);
        }

        readonly object restKey = new object();

        /// <summary>The size for this window, now. softly: one size dissolves into the other.</summary>
        void FitZoom(bool softly = false)
        {
            if (WindowState == FormWindowState.Minimized || ClientSize.Width < 10 || pages == null) return;
            float z = ZoomFor(ClientSize);
            if (Math.Abs(z - Theme.Zoom) <= 0.001f) return;
            if (!softly) { ApplyZoom(z); return; }
            Transition.FinishAll();
            Grow(z);
        }

        /// <summary>
        /// The same window with larger or smaller letters: one picture dissolves into the other. (Pictures of texts that were
        /// stretched on the way shook and blurred.)
        /// </summary>
        void Grow(float zoom) { Transition.CrossFade(root, () => ApplyZoom(zoom, true), 220); }

        /// <summary>Switches every control to the new zoom: fonts, sizes, then the layout.</summary>
        /// <param name="fading">A picture of the whole window is over it: that one is to stay.</param>
        void ApplyZoom(float zoom, bool fading = false)
        {
            Page.Jump = true;
            if (BeginZoom(zoom, fading)) { EndZoom(); RestLater(); }
            Page.Jump = false;
        }

        /// <summary>Fonts and sizes of what is in sight; nothing is placed yet.</summary>
        bool BeginZoom(float zoom, bool fading = false)
        {
            if (!Theme.SetZoom(zoom)) return false;
            // Running transitions hold pictures of the old layout.
            if (!fading) Transition.FinishAll();
            root.SuspendLayout();
            foreach (Control c in new Control[] { header, footer, toast, menu }) Rescale(c);
            foreach (var p in pages) if (p.Visible) Rescale(p);
            header.Height = S(56);
            tabBar.Height = header.Height;
            footer.Height = S(FooterH);
            return true;
        }

        void EndZoom()
        {
            root.ResumeLayout(true);
            PlacePages();
            LayoutHeader();
            LayoutFooter();
            foreach (var p in pages) if (p.Visible) { p.ApplyScale(); p.Scaled = Theme.Zoom; }
            toast.Reposition(ToastAnchor());
            root.Invalidate(true);
        }

        /// <summary>A page that was out of sight while the size changed gets it now.</summary>
        static void Fresh(Page p)
        {
            if (p.Scaled == Theme.Zoom) return;
            p.Scaled = Theme.Zoom;
            Rescale(p);
            p.ApplyScale();
        }

        static void Rescale(Control c)
        {
            foreach (Control child in c.Controls) Rescale(child);
            var f = Theme.Remap(c.Font);
            if (f != c.Font) c.Font = f;
            var s = c as IScalable;
            if (s != null && !(c is Page)) s.ApplyScale();
        }

        void LayoutHeader()
        {
            titleWidth = TextDraw.MeasureText("Lighter", Theme.TitleFont, Size.Empty, TextFormatFlags.NoPadding).Width + S(4);
            tabBar.Location = new Point(Side + S(58) + titleWidth + S(20), 0);
            // A narrow window: first the menu's word goes, then the
            // names get smaller, then they become icons. Nothing overlaps.
            int right = header.Width - Side - S(16), room = 0;
            foreach (var letters in new[] { Theme.LeadBold, Theme.UiBold })
            {
                tabBar.Write(letters);
                btnMenu.Write(letters);
                btnMenu.Compact = tabBar.Left + tabBar.FullWidth + S(24) > right - btnMenu.FullWidth;
                btnMenu.Location = new Point(right - btnMenu.Width, (header.Height - btnMenu.Height) / 2);
                room = btnMenu.Left - S(24) - tabBar.Left;
                if (tabBar.FullWidth <= room) break;
            }
            tabBar.Compact = tabBar.FullWidth > room;
            tabBar.Span = room;
            header.Invalidate();
        }

        void LayoutFooter()
        {
            status.SetBounds(Side + S(18), 0, status.Width, footer.Height);
            int right = footer.Width - Side - S(18);
            if (btnNotice.Visible)
            {
                btnNotice.Location = new Point(footer.Width - Side - btnNotice.Width - S(10), (footer.Height - btnNotice.Height) / 2);
                right = btnNotice.Left - S(10);
            }
            // The bar at the right, the stop button left of it: the status line keeps its width whether they show
            // or not, so its text never jumps.
            // Long enough to see it move, short enough to leave the words their half.
            taskBar.Size = new Size(Math.Max(S(150), Math.Min(S(420), (right - status.Left) * 3 / 10)), S(28));
            taskBar.Location = new Point(right - taskBar.Width, (footer.Height - taskBar.Height) / 2);
            btnStop.Location = new Point(taskBar.Left - S(16) - btnStop.Width, (footer.Height - btnStop.Height) / 2);
            // Nothing runs: the line has the whole footer (a change of its width moves no word, it starts at the left).
            status.Width = Math.Max(S(100), (taskBar.Seen || btnStop.Visible ? btnStop.Left - S(12) : right) - status.Left);
        }

        Point ToastAnchor()
        {
            return new Point(root.ClientSize.Width - Side - S(28), footer.Top - S(14));
        }

        public void ShowToast(string text, ToastKind kind)
        {
            toast.Show(text, kind, ToastAnchor());
        }

        /// <summary>The newest running job the person started (quiet ones never show), or null.</summary>
        Activity Current
        {
            get
            {
                for (int i = tasks.Count - 1; i >= 0; i--) if (!tasks[i].Quiet) return tasks[i];
                return null;
            }
        }

        const int FooterH = 52;
        string lastJob;
        double jobSeen;
        int statusTab = -1;

        public void UpdateStatus()
        {
            if (pages == null) return;
            // What runs now, whichever tab it belongs to; otherwise the open tab's own line.
            var cur = Current;
            // A job of a moment is not announced, and between two steps the last one's words stay.
            bool worth = cur != null && (cur.CancelAsked || Anim.Now - cur.Began > TaskBar.Short);
            if (worth && cur.Text != null) { lastJob = cur.Text; jobSeen = Anim.Now; }
            bool after = lastJob != null && Anim.Now - jobSeen < 900;
            bool other = statusTab != tabBar.SelectedIndex;
            statusTab = tabBar.SelectedIndex;
            status.SetText(after ? lastJob : pages[tabBar.SelectedIndex].Status, (other || cur == null) && !after);
            if (cur != null) Taskbar.Progress(this, cur.Value);
            bool stop = worth && cur.CanCancel;
            if (stop && (!btnStop.Visible || btnStop.Leaving)) btnStop.Appear();
            else if (!stop) btnStop.Vanish();
        }

        public Activity BeginTask(string text, int stages = 1, int expectMs = 15000, Func<bool> cancel = null, bool quiet = false)
        {
            var a = new Activity(text, stages, expectMs, cancel) { Quiet = quiet };
            if (!quiet && !tasks.Any(t => !t.Quiet))
            {
                runFailed = runStopped = false;
                runSince = DateTime.UtcNow;
            }
            if (tasks.Count == 0)
            {
                footerTimer.Start();
            }
            tasks.Add(a);
            if (!quiet) taskBar.Begin();
            UpdateStatus();
            return a;
        }

        public void EndTask(Activity a, bool ok = true)
        {
            if (a == null || a.Ended) return;
            a.Ended = true;
            tasks.Remove(a);
            if (!a.Quiet)
            {
                // Stopped by the person: not a failure (no red), but no tick either.
                if (a.CancelAsked) runStopped = true;
                else if (!ok) runFailed = true;
            }
            // The bar ends with the last job the person started; quiet ones may go on behind it.
            if (!a.Quiet && !tasks.Any(t => !t.Quiet))
            {
                taskBar.Finish(!runFailed, runStopped && !runFailed);
                // The taskbar button: red for a moment after a failure, otherwise cleared.
                if (runFailed)
                {
                    Taskbar.Progress(this, 1, true);
                    Anim.Delay(2500, () => { if (Current == null) Taskbar.Progress(this, -1); });
                }
                else Taskbar.Progress(this, -1);
                if (!runStopped && DateTime.UtcNow - runSince > TimeSpan.FromSeconds(10)) Taskbar.Flash(this);
                runFailed = runStopped = false;
            }
            if (tasks.Count == 0)
            {
                footerTimer.Stop();
                Anim.Delay(950, () => { if (!IsDisposed) UpdateStatus(); });
            }
            UpdateStatus();
        }

        public void OpenTab(int index)
        {
            menu.Close();
            if (tabBar.SelectedIndex != index) tabBar.SelectedIndex = index;
        }

        // ---------- tabs ----------

        void OnTabChanged()
        {
            int idx = tabBar.SelectedIndex;
            currentTab = idx;
            Action show = () =>
            {
                Fresh(pages[idx]);
                pages[idx].CatchUp();
                PlacePages();
                for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == idx;
                // (Here, so that the focus is already in the picture that comes in.)
                pages[idx].Activate();
            };
            if (instantTab) show();
            // (The tab underline slides for as long.)
            else Transition.Through(pageHost, show, tabBar.Side, true);
            UpdateStatus();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.F5) { pages[currentTab].RefreshData(); e.Handled = true; }
            else if (e.KeyCode == Keys.F && e.Control) { pages[currentTab].FocusSearch(); e.Handled = true; }
            else if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode < Keys.D1 + pages.Length)
            {
                OpenTab(tabBar.At(e.KeyCode - Keys.D1));
                e.Handled = true;
            }
        }
    }
}
