using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>
    /// A child window that Windows itself blends over what is under it (WS_EX_LAYERED, Windows 8 and later). It is painted
    /// once; changing its opacity then costs microseconds at any size and refresh rate, and what lies beneath goes on
    /// painting. (Moving one is not free, about half a frame: such windows fade, they do not travel.)
    /// </summary>
    static class Layer
    {
        static int style = -1;

        /// <summary>0 where Windows gives a control no transparency of its own (compatibility mode): there things change at once.</summary>
        public static int Style
        {
            get
            {
                if (style < 0) style = Probe() ? 0x00080000 : 0;
                return style;
            }
        }

        static bool Probe()
        {
            var host = new NativeWindow();
            var child = new NativeWindow();
            try
            {
                host.CreateHandle(new CreateParams { Caption = "" });
                child.CreateHandle(new CreateParams { Parent = host.Handle, Style = 0x40000000 /* WS_CHILD */, ExStyle = 0x00080000 });
                return true;
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
            finally { child.DestroyHandle(); host.DestroyHandle(); }
        }

        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);

        public static void Alpha(Control c, float a)
        {
            if (c.IsHandleCreated && !c.IsDisposed) SetLayeredWindowAttributes(c.Handle, 0, Byte(a), 2 /* LWA_ALPHA */);
        }

        public static byte Byte(float a) { return (byte)Math.Round(255 * Math.Max(0, Math.Min(1, a))); }
    }

    /// <summary>
    /// Content changes. A picture of what is there is laid over the place, the change happens under it, then the new pushes
    /// the old out, from the side it lies on; the same place in another state dissolves. Everything is mixed here, in the window's own surface: the first
    /// step is seen with the very next refresh. (Handed to the graphics card, the pictures had to arrive there first: from
    /// a thirtieth to half a second in which nothing moved, and over Remote Desktop there is no card at all.)
    /// </summary>
    static class Transition
    {
        /// <summary>How long the new content travels. The tab underline takes as long.</summary>
        public const int Travel = 320;
        /// <summary>A page that comes into the place of one still in sight comes up over it.</summary>
        const int Swap = 110;
        /// <summary>Over Remote Desktop, with some thirty pictures a second at best, a dissolve is this short.</summary>
        const int Far = 140;

        static readonly List<Overlay> active = new List<Overlay>();

        /// <summary>Ends every running transition at once (before a layout-wide change).</summary>
        public static void FinishAll()
        {
            foreach (var o in active.ToArray()) o.Finish();
        }

        /// <summary>The same place in another state (a filter, a colour): one dissolves into the other where it stands.</summary>
        public static void CrossFade(Control target, Action change, int ms = 180) { Run(new[] { target }, change, o => o.Dissolve(ms)); }
        public static void CrossFade(Control[] targets, Action change, int ms = 180) { Run(targets, change, o => o.Dissolve(ms)); }

        /// <summary>One content gives way to another. side: where the new one lies (1 to the right or below, -1 to the left or above).</summary>
        public static void Through(Control target, Action change, int side = 1, bool across = false) { Run(new[] { target }, change, o => o.Push(side, across), across); }

        /// <param name="on">Content on its way in this place, moving across (or not), goes on, and the new follows it.</param>
        static void Run(Control[] targets, Action change, Action<Overlay> start, bool? on = null)
        {
            double t0 = Anim.Now;
            var made = Cover(targets, on);
            double t1 = Anim.Now;
            try { change(); }
            catch { foreach (var o in made) o.Finish(); throw; }
            double t2 = Anim.Now;
            foreach (var o in made) start(o);
            if (Anim.FrameLog != null && targets.Length > 0)
                Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "T\t{0:F1}\t{1}\tbefore {2:F1}\tchange {3:F1}\tafter {4:F1}",
                    t0, targets[0].GetType().Name + " " + targets[0].Width + "x" + targets[0].Height, t1 - t0, t2 - t1, Anim.Now - t2));
        }

        /// <summary>Pictures of what is there over each place.</summary>
        static List<Overlay> Cover(Control[] targets, bool? on)
        {
            var made = new List<Overlay>();
            foreach (var target in targets)
            {
                if (target == null || target.Parent == null || !target.IsHandleCreated || !target.Visible || target.Width < 2 || target.Height < 2) continue;
                var at = target.Bounds;
                if (at.Width < 2 || at.Height < 2) continue;
                var moving = on != null ? active.FirstOrDefault(o => o.Parent == target.Parent && o.Bounds == at && o.Travels(on.Value)) : null;
                if (moving != null)
                {
                    foreach (var o in active.ToArray()) if (o != moving && (target.Contains(o) || (o.Parent == target.Parent && o.Bounds.IntersectsWith(at)))) o.Finish();
                    made.Add(moving);
                    continue;
                }
                // Drawn anew, never read back from the screen: a read waits for the graphics card.
                var before = GdiBitmap.Create(at.Width, at.Height);
                if (before == null) continue;
                before.Put(target, target.Left - at.Left, target.Top - at.Top, false);
                var past = new List<Overlay>();
                foreach (var o in active.ToArray())
                {
                    // On its way already: what is on screen now is where this one starts.
                    if (o.Parent == target.Parent && o.Bounds.IntersectsWith(target.Bounds) && !made.Contains(o))
                    {
                        o.DrawTo(before.Dc, o.Left - at.Left, o.Top - at.Top);
                        past.Add(o);
                    }
                    else if (target.Contains(o)) past.Add(o);   // (it is in the picture)
                }
                var next = new Overlay(at, before);
                target.Parent.Controls.Add(next);
                next.BringToFront();
                // A tip or a menu on its way out stays above and ends its own fade.
                foreach (var card in target.Parent.Controls.OfType<IFloating>().Cast<Control>().ToList()) if (card.Visible) card.BringToFront();
                next.Update();
                active.Add(next);
                made.Add(next);
                // Only now, when the new picture is over them.
                foreach (var o in past) o.Finish();
            }
            return made;
        }

        /// <summary>A movement: from standing still, or (On) from the speed another one had, to rest.</summary>
        internal struct Path
        {
            const float Turn = 0.35f;
            readonly float from, to, pace;
            readonly int ms;
            readonly bool going;

            Path(float from, float to, int ms, float pace, bool going) { this.from = from; this.to = to; this.ms = ms; this.pace = pace; this.going = going; }
            public Path(float from, float to, int ms) : this(from, to, ms, 0, false) { }

            /// <summary>Goes on from here at the speed it has, and comes to rest at another place.</summary>
            public static Path On(float from, float to, int ms, float pace) { return new Path(from, to, ms, pace, true); }

            /// <summary>The speed at a moment, a millisecond's way.</summary>
            public float Pace(double t) { return At(t + 0.5) - At(t - 0.5); }

            public float At(double t)
            {
                if (ms == 0 || t >= ms) return to;
                float x = (float)Math.Max(0, t / ms), way = to - from;
                if (!going) return from + way * (x < Turn ? x * x / Turn : 1 - (1 - x) * (1 - x) / (1 - Turn));
                float v = pace * ms;
                return from + x * (v + x * (3 * way - 2 * v + x * (v - 2 * way)));
            }
        }

        internal class Overlay : Control
        {
            /// <summary>Pages side by side, moved as one strip: between two of them there is never a gap.</summary>
            class Piece
            {
                public GdiBitmap Picture;
                /// <summary>Its place in the strip.</summary>
                public int Off;
                /// <summary>Comes up in this time (ms) over the one whose place it takes; 0: it is there.</summary>
                public int Rises;
            }

            readonly List<Piece> strip = new List<Piece>();
            Piece coming;
            Path way;
            bool across;
            /// <summary>How far on its way (ms) the strip was drawn last, and when that was.</summary>
            double shown, drawn;

            /// <summary>Pages are moving here right now.</summary>
            public bool Travels(bool across) { return coming != null && this.across == across && !finished && shown < Travel - 20; }

            [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, ref RECT rect, IntPtr region, uint flags);
            [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

            /// <summary>What was there, what comes, and both as they are mixed now (null: before the start, the old alone).</summary>
            readonly GdiBitmap old;
            GdiBitmap fresh, mixed;
            bool finished;
            readonly object key = new object();
            /// <summary>What changed underneath meanwhile and waits to be seen.</summary>
            readonly List<Action> after = new List<Action>();

            public Overlay(Rectangle at, GdiBitmap old)
            {
                this.old = old;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                Bounds = at;
            }

            protected override void WndProc(ref Message m)
            {
                // The pointer is already with the new content underneath.
                if (m.Msg == 0x84 /* WM_NCHITTEST */) { m.Result = (IntPtr)(-1); return; }
                // Into another picture (a larger area changes at the same time): as it is on screen.
                if (m.Msg == 0x317 /* WM_PRINT */) { if (!Hidden) DrawTo(m.WParam, 0, 0); return; }
                base.WndProc(ref m);
            }

            /// <summary>What is on screen now, drawn into another picture.</summary>
            public void DrawTo(IntPtr dc, int x, int y)
            {
                if (!finished) GdiBitmap.BitBlt(dc, x, y, Width, Height, (mixed ?? old).Dc, 0, 0, GdiBitmap.SRCCOPY);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (finished) return;
                var r = e.ClipRectangle;
                IntPtr dc = e.Graphics.GetHdc();
                try { GdiBitmap.BitBlt(dc, r.X, r.Y, r.Width, r.Height, (mixed ?? old).Dc, r.X, r.Y, GdiBitmap.SRCCOPY); }
                finally { e.Graphics.ReleaseHdc(dc); }
            }

            /// <summary>That one lies in the place this one is over, deeper down.</summary>
            bool Covers(Overlay o)
            {
                if (o == this || finished || Parent == null || o.Parent == null || o.Parent == Parent || !Parent.Contains(o)) return false;
                return Bounds.IntersectsWith(Parent.RectangleToClient(o.Parent.RectangleToScreen(o.Bounds)));
            }

            /// <summary>
            /// False when it cannot start now. A list filled while its page is still coming would change unseen and be there
            /// all at once at the end: it waits for the page, then gives way.
            /// </summary>
            bool Start(Action again)
            {
                if (finished || Parent == null) return false;
                var top = active.FirstOrDefault(o => o.Covers(this));
                if (top != null) { top.after.Add(again); return false; }
                // Covered itself: over before anyone sees it.
                foreach (var o in active.Where(Covers).ToList()) o.Finish();
                return true;
            }

            /// <summary>The old gives way to what is under it.</summary>
            public void Dissolve(int ms)
            {
                if (!Start(() => Dissolve(ms))) return;
                fresh = Below();
                mixed = fresh != null ? GdiBitmap.Create(Width, Height) : null;
                if (mixed == null) { Finish(); return; }
                Mix(0);
                if (SystemInformation.TerminalServerSession) ms = Math.Min(ms, Far);
                Anim.Run(key, ms, Mix, Finish, Anim.EaseInOut);
            }

            /// <summary>
            /// What is now at this place comes in from the given side and moves the old out. While others are still moving it
            /// joins the strip next to the one that was coming, and the strip goes on at the speed it has: no stop, no step back.
            /// </summary>
            public void Push(int side, bool across)
            {
                if (!Start(() => Push(side, across))) return;
                var next = new Piece { Picture = Below() };
                if (next.Picture != null && mixed == null) mixed = GdiBitmap.Create(Width, Height);
                if (next.Picture == null || mixed == null) { if (next.Picture != null) next.Picture.Dispose(); Finish(); return; }
                int size = across ? Width : Height;
                if (coming == null)
                {
                    this.across = across;
                    strip.Add(new Piece { Picture = old });
                    next.Off = side * size;
                    way = new Path(0, -next.Off, Travel);
                }
                else
                {
                    // (Where it would be by now, but no further on than one picture: it must not leap.)
                    double t = shown + Math.Min(17, Anim.Now - drawn);
                    float at = way.At(t), pace = way.Pace(t), last = coming.Off + at;
                    next.Off = coming.Off + side * size;
                    // Back the other way: not so far on that the edge of the strip comes into sight.
                    if (pace * -(next.Off + at) < 0) pace = Math.Sign(pace) * Math.Min(Math.Abs(pace), Math.Abs(last) / (0.15f * Travel));
                    foreach (var p in strip.ToArray())
                    {
                        float now = p.Off + at, then = p.Off - next.Off;
                        bool taken = p.Off == next.Off;
                        // (Of several pages that have been at this place the last one covers the others.)
                        if (taken && strip.FindLast(q => q.Off == p.Off) != p) { Drop(p); continue; }
                        if (taken && Math.Abs(now) < size) next.Rises = Swap;
                        // Out of sight from here to the end.
                        else if (taken || Math.Min(Math.Abs(now), Math.Abs(then)) >= 2 * size && now * then > 0) Drop(p);
                        p.Rises = 0;
                    }
                    way = Path.On(at, -next.Off, Travel, pace);
                }
                strip.Add(next);
                coming = next;
                Step(0);
                Anim.Run(key, Travel, t => Step(t * Travel), Finish, t => t);
            }

            void Drop(Piece p)
            {
                strip.Remove(p);
                if (p.Picture != old) p.Picture.Dispose();
            }

            /// <summary>The strip as it is so many ms after it set out.</summary>
            void Step(double t)
            {
                if (finished) return;
                shown = t;
                drawn = Anim.Now;
                int at = (int)Math.Round(way.At(t)), size = across ? Width : Height;
                foreach (var p in strip)
                {
                    int off = p.Off + at, x = across ? off : 0, y = across ? 0 : off;
                    if (Math.Abs(off) >= size) continue;
                    if (p.Rises == 0 || t >= p.Rises) GdiBitmap.BitBlt(mixed.Dc, x, y, Width, Height, p.Picture.Dc, 0, 0, GdiBitmap.SRCCOPY);
                    else GdiBitmap.Blend(mixed.Dc, x, y, Width, Height, p.Picture, Layer.Byte((float)(t / p.Rises)));
                }
                Invalidate();
            }

            /// <summary>One step of a dissolve: so much of the new over the old.</summary>
            void Mix(float share)
            {
                if (finished) return;
                byte a = Layer.Byte(share);
                GdiBitmap.BitBlt(mixed.Dc, 0, 0, Width, Height, (a == 255 ? fresh : old).Dc, 0, 0, GdiBitmap.SRCCOPY);
                if (a > 0 && a < 255) GdiBitmap.Blend(mixed.Dc, 0, 0, Width, Height, fresh, a);
                Invalidate();
            }

            void RunAfter()
            {
                var all = after.ToArray();
                after.Clear();
                foreach (var a in all) a();
            }

            /// <summary>A picture of what is at this place now: the change may have put another window there.</summary>
            GdiBitmap Below()
            {
                var b = GdiBitmap.Create(Width, Height);
                if (b == null) return null;
                using (var g = Graphics.FromHdc(b.Dc)) g.Clear(Parent.BackColor);
                // (the first in the list is the topmost)
                foreach (var c in Parent.Controls.Cast<Control>().Where(c => c.Visible && !(c is Overlay) && !(c is IFloating) && c.Bounds.IntersectsWith(Bounds)).Reverse())
                {
                    Settle(c);
                    b.Put(c, c.Left - Left, c.Top - Top, true);
                }
                return b;
            }

            static void Settle(Control c)
            {
                var s = c as ISettles;
                if (s != null) s.Settle();
                foreach (Control k in c.Controls) if (k.Visible) Settle(k);
            }

            /// <summary>The live content again, at once: what changed in it meanwhile (a pointer over a row) was not painted.</summary>
            public void Finish()
            {
                if (finished) return;
                finished = true;
                Anim.Cancel(key);
                active.Remove(this);
                var place = Parent;
                var r = new RECT { Left = Left, Top = Top, Right = Right, Bottom = Bottom };
                if (place != null) place.Controls.Remove(this);
                Dispose();
                // RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW
                if (place != null && place.IsHandleCreated) RedrawWindow(place.Handle, ref r, IntPtr.Zero, 0x0001 | 0x0080 | 0x0100);
                RunAfter();
            }

            /// <summary>Set while a picture of what lies underneath is taken.</summary>
            internal static bool Hidden;

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    foreach (var p in strip) if (p.Picture != old) p.Picture.Dispose();
                    strip.Clear();
                    old.Dispose();
                    if (fresh != null) fresh.Dispose();
                    if (mixed != null) mixed.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>Lies over the rest of its window for a while (a tip, a menu) and fades by itself.</summary>
    interface IFloating { }

    /// <summary>
    /// Changes by degrees (a colour, a caption). In a picture that travels it is where it was going already: half-way,
    /// it would stay blurred the whole way and snap at the end.
    /// </summary>
    interface ISettles { void Settle(); }

    static class WindowFx
    {
        [DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

        /// <summary>
        /// Paints the whole window now, while it is still transparent: the first paint (with code
        /// being compiled on first use) takes long enough to eat the start of a fade-in.
        /// </summary>
        public static void PaintNow(Form f)
        {
            // RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW
            if (f.IsHandleCreated) RedrawWindow(f.Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0100);
        }

        /// <summary>
        /// How much of the window shows. Windows refuses it where there is no screen (a disconnected session, a service):
        /// a fade is never a reason to fail, <see cref="EndFade"/> shows the window anyway.
        /// </summary>
        public static void Fade(Form f, double shown)
        {
            try { f.Opacity = shown; }
            catch (System.ComponentModel.Win32Exception) { }
        }

        /// <summary>
        /// The window is in: drops the layered style (layered windows repaint slower, which shows in
        /// every later animation) and redraws the window whole.
        /// </summary>
        public static void EndFade(Form f)
        {
            Fade(f, 1);
            f.AllowTransparency = false;
            // RDW_INVALIDATE | RDW_ERASE | RDW_FRAME | RDW_ALLCHILDREN
            if (f.IsHandleCreated) RedrawWindow(f.Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0400 | 0x0080);
        }
    }

    /// <summary>A GDI bitmap selected into its own memory DC.</summary>
    sealed class GdiBitmap : IDisposable
    {
        public IntPtr Dc { get; private set; }
        public Size Size { get; private set; }
        /// <summary>The pixels, four bytes each, from the top row down.</summary>
        public IntPtr Bits { get; private set; }
        IntPtr bitmap, old;

        public const int SRCCOPY = 0x00CC0020;
        const int WM_PRINT = 0x0317;
        const int PRF_CHECKVISIBLE = 0x1, PRF_NONCLIENT = 0x2, PRF_CLIENT = 0x4, PRF_ERASEBKGND = 0x8, PRF_CHILDREN = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        struct BLENDFUNCTION
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, int[] info, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("msimg32.dll")] static extern bool AlphaBlend(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, BLENDFUNCTION bf);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);
        [DllImport("gdi32.dll")] static extern int SelectClipRgn(IntPtr hdc, IntPtr region);
        [DllImport("gdi32.dll")] static extern int OffsetRgn(IntPtr region, int x, int y);

        GdiBitmap() { }

        public static GdiBitmap Create(int w, int h)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            try
            {
                var b = new GdiBitmap { Size = new Size(w, h) };
                b.Dc = CreateCompatibleDC(screen);
                IntPtr bits;
                b.bitmap = CreateDIBSection(screen, new[] { 40, w, -h, 1 | 32 << 16, 0, 0, 0, 0, 0, 0 }, 0, out bits, IntPtr.Zero, 0);
                b.Bits = bits;
                if (b.Dc == IntPtr.Zero || b.bitmap == IntPtr.Zero)
                {
                    b.Dispose();
                    return null;
                }
                b.old = SelectObject(b.Dc, b.bitmap);
                return b;
            }
            finally { ReleaseDC(IntPtr.Zero, screen); }
        }

        /// <summary>Renders a control and its visible children off-screen (WM_PRINT), without touching the screen.</summary>
        public static GdiBitmap Snap(Control c)
        {
            var b = Create(c.Width, c.Height);
            if (b != null) b.Put(c, 0, 0, false);
            return b;
        }

        /// <summary>Draws a control into this picture at a place.</summary>
        /// <param name="bare">Without the pictures of transitions still running in it.</param>
        public void Put(Control c, int x, int y, bool bare)
        {
            if (x != 0 || y != 0)
            {
                // (each window draws from its own corner)
                using (var one = Create(c.Width, c.Height))
                {
                    if (one == null) return;
                    one.Put(c, 0, 0, bare);
                    BitBlt(Dc, x, y, c.Width, c.Height, one.Dc, 0, 0, SRCCOPY);
                }
                return;
            }
            Transition.Overlay.Hidden = bare;
            try { SendMessage(c.Handle, WM_PRINT, Dc, (IntPtr)(PRF_CHECKVISIBLE | PRF_NONCLIENT | PRF_CLIENT | PRF_ERASEBKGND | PRF_CHILDREN)); }
            finally { Transition.Overlay.Hidden = false; }
            Raise(c, 0, 0, bare);
        }

        /// <summary>
        /// Windows prints the children from the top one down, so of two that overlap the lower one ends up on top. Those
        /// that lie over another are drawn once more, in their order.
        /// </summary>
        void Raise(Control c, int x, int y, bool bare)
        {
            // (the first in the list is the topmost)
            var all = c.Controls.Cast<Control>().Where(k => k.Visible && k.IsHandleCreated && k.Width > 0 && k.Height > 0).ToList();
            for (int i = all.Count - 1; i >= 0; i--)
            {
                var k = all[i];
                bool over = false;
                for (int j = i + 1; j < all.Count && !over; j++) over = all[j].Bounds.IntersectsWith(k.Bounds);
                if (over) Over(k, x + k.Left, y + k.Top, bare);
                else if (k.Controls.Count > 0) Raise(k, x + k.Left, y + k.Top, bare);
            }
        }

        /// <summary>A control over what is already in this picture: in its own shape and as see-through as it is now.</summary>
        void Over(Control c, int x, int y, bool bare)
        {
            using (var one = Create(c.Width, c.Height))
            {
                if (one == null) return;
                // One that leaves itself out of pictures (a menu on its way out) shows what is under it.
                BitBlt(one.Dc, 0, 0, c.Width, c.Height, Dc, x, y, SRCCOPY);
                one.Put(c, 0, 0, bare);
                uint key, flags;
                byte alpha;
                if (!GetLayeredWindowAttributes(c.Handle, out key, out alpha, out flags) || (flags & 2 /* LWA_ALPHA */) == 0) alpha = 255;
                var shape = c.Region;
                IntPtr clip = IntPtr.Zero;
                if (shape != null) using (var g = Graphics.FromHwnd(c.Handle)) clip = shape.GetHrgn(g);
                if (clip != IntPtr.Zero) { OffsetRgn(clip, x, y); SelectClipRgn(Dc, clip); }
                Blend(Dc, x, y, c.Width, c.Height, one, alpha);
                if (clip != IntPtr.Zero) { SelectClipRgn(Dc, IntPtr.Zero); shape.ReleaseHrgn(clip); }
            }
        }

        public static void Blend(IntPtr dst, int x, int y, int w, int h, GdiBitmap src, byte alpha)
        {
            var bf = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = alpha, AlphaFormat = 0 };
            AlphaBlend(dst, x, y, w, h, src.Dc, 0, 0, src.Size.Width, src.Size.Height, bf);
        }

        public void Dispose()
        {
            if (Dc != IntPtr.Zero)
            {
                if (old != IntPtr.Zero) SelectObject(Dc, old);
                DeleteDC(Dc);
                Dc = IntPtr.Zero;
            }
            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
                bitmap = IntPtr.Zero;
            }
        }
    }
}
