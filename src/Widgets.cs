using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>
    /// The footer's line: what runs now. It must inform without drawing the eye, so what stays the same in it stays
    /// still ("Downloading 2 of 5 ·"), numbers change in place, and only the rest fades over into the new words, slowly and
    /// not more often than once in a while; steps that pass quicker are never shown.
    /// </summary>
    class StatusLine : SkinControl
    {
        /// <summary>Other words come no sooner than this after the last ones (ms).</summary>
        const int Rest = 1500;

        readonly Tweened turn;
        string old = "", pending;
        double changedAt = -1e9;
        bool waiting;

        public StatusLine() { turn = new Tweened(Invalidate, 1f); }

        /// <summary>at once: a page's own line (another page, a filter), not another step of the same work.</summary>
        public void SetText(string text, bool atOnce = false)
        {
            text = text ?? "";
            pending = null;
            if (text == Text) return;
            if (Anim.OnlyNumbersDiffer(text, Text)) { Text = text; Invalidate(); return; }
            // (After an empty line there is nothing to read to the end.)
            double wait = (atOnce || Text.Length == 0) && turn.Value >= 1 ? 0 : Math.Max(changedAt + (atOnce ? 0 : Rest) - Anim.Now, turn.Value < 1 ? 60 : 0);
            if (wait > 0)
            {
                pending = text;
                if (waiting) return;
                waiting = true;
                Anim.Delay((int)wait + 1, () =>
                {
                    waiting = false;
                    if (pending != null && !IsDisposed) SetText(pending, atOnce);
                });
                return;
            }
            old = Text;
            Text = text;
            changedAt = Anim.Now;
            turn.Set(0);
            turn.To(1, atOnce ? 260 : old.Length == 0 ? 360 : 620);
        }

        /// <summary>How many characters at the start are the same words in both (numbers may differ).</summary>
        static int Same(string a, string b, out int inB)
        {
            string[] x = a.Split(' '), y = b.Split(' ');
            int n = 0, la = 0;
            inB = 0;
            while (n < x.Length - 1 && n < y.Length - 1 && (x[n] == y[n] || Anim.OnlyNumbersDiffer(x[n], y[n]))) { la += x[n].Length + 1; inB += y[n].Length + 1; n++; }
            return la;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color bg = ParentBg, fg = Theme.Current.TextDim;
            g.Clear(bg);
            float t = turn.Value;
            if (t >= 1) { TextDraw.DrawText(g, Text, Font, ClientRectangle, fg, TextLeft); return; }
            int inNew, inOld = Same(old, Text, out inNew);
            string head = Text.Substring(0, inNew);
            int at = head.Length == 0 ? 0 : MeasureWidth(head + "|", Font) - MeasureWidth("|", Font);
            if (at > Width - Theme.S(60)) { at = 0; inNew = inOld = 0; head = ""; }
            if (head.Length > 0) TextDraw.DrawText(g, head, Font, new Rectangle(0, 0, at + Theme.S(4), Height), fg, TextLeft & ~TextFormatFlags.EndEllipsis);
            var rest = new Rectangle(at, 0, Width - at, Height);
            // The old goes in the first third, the new takes its time.
            if (t < 0.36f) TextDraw.DrawText(g, old.Substring(inOld), Font, rest, Anim.Blend(fg, bg, Anim.SineInOut(t / 0.36f)), TextLeft);
            else TextDraw.DrawText(g, Text.Substring(inNew), Font, rest, Anim.Blend(bg, fg, Anim.SineInOut((t - 0.36f) / 0.64f)), TextLeft);
        }
    }

    /// <summary>
    /// Placeholder bars with a soft light band sweeping across them, shown where a list is still
    /// loading. All placeholders share one clock, so bands on the same screen move in step.
    /// </summary>
    static class Shimmer
    {

        const int Period = 1500;

        public static Brush Make(int width, Color bg)
        {
            var p = Theme.Current;
            Color bar = Anim.Blend(bg, p.Pressed, p.IsDark ? 0.5f : 0.55f);
            Color hi = Anim.Blend(bar, p.IsDark ? p.TextDim : Color.White, p.IsDark ? 0.16f : 0.75f);
            float w = Math.Max(1, width);
            float band = Math.Max(Theme.S(140), w * 0.3f);
            float left = -2 * band, span = w + 4 * band;
            float phase = Anim.EaseInOut((float)(Anim.FrameNow % Period) / Period);
            float c = -band + phase * (w + 2 * band);
            var brush = new LinearGradientBrush(new RectangleF(left, 0, span, 1), bar, bar, 0f);
            brush.InterpolationColors = new ColorBlend
            {
                Colors = new[] { bar, bar, hi, bar, bar },
                Positions = new[] { 0f, (c - band / 2 - left) / span, (c - left) / span, (c + band / 2 - left) / span, 1f },
            };
            return brush;
        }

        public static void Bar(Graphics g, Brush b, RectangleF r)
        {
            using (var path = Theme.RoundRect(r, Math.Min(r.Height, r.Width) / 2))
                g.FillPath(b, path);
        }

        public static void Tile(Graphics g, Brush b, RectangleF r, float radius)
        {
            using (var path = Theme.RoundRect(r, radius))
                g.FillPath(b, path);
        }

        /// <summary>A stable pseudo-random 0..1 per (row, column), so placeholder bars vary in length.</summary>
        public static float Vary(int row, int col)
        {
            unchecked
            {
                uint h = (uint)(row * 73856093) ^ (uint)(col * 19349663 + 7);
                h ^= h >> 13;
                h *= 0x5bd1e995;
                h ^= h >> 15;
                return (h % 1000) / 1000f;
            }
        }

        /// <summary>Repaints the control every frame while loading() holds.</summary>
        public static void Run(Control c, object key, Func<bool> loading)
        {
            Anim.Frame(key, () =>
            {
                if (c.IsDisposed || !loading()) return false;
                if (Anim.Shown(c)) c.Invalidate();
                return true;
            });
        }
    }
}
