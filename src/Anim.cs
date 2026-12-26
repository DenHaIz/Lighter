using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>
    /// Tween engine. A background clock paces frames to the display refresh (DWM vblank timing,
    /// 1 ms timer resolution) and posts one frame at a time to the UI thread, so animations run at
    /// an even 60+ fps instead of the jittery 15.6 ms WinForms timer. Progress is computed from the
    /// frame's scheduled time, so speed stays constant even when a frame is late.
    /// </summary>
    static class Anim
    {
        class Tween
        {
            public object Key;
            public double Start;
            public int Duration;
            public Action<float> Step;
            public Action Done;
            public Func<float, float> Ease;
            public Func<bool> Frame;   // continuous callback; returns false to stop
            public bool Dead;
            public bool Started;
            /// <summary>Only waits: nothing on the screen moves by it.</summary>
            public bool Waits;
        }

        static readonly List<Tween> tweens = new List<Tween>();
        static readonly Dictionary<object, Tween> byKey = new Dictionary<object, Tween>();
        static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        static SynchronizationContext ui;
        static Thread clockThread;
        static readonly AutoResetEvent wake = new AutoResetEvent(false);
        static volatile bool active;
        static int posted;
        static long frameStamp;

        /// <summary>Current time in milliseconds (QPC based).</summary>
        public static double Now { get { return Stopwatch.GetTimestamp() / TicksPerMs; } }

        static double lastFrame;

        /// <summary>
        /// The time continuous animations draw for (ms): the display frame being painted, so motion advances by
        /// exactly one refresh per frame however late the paint itself runs. Between animations, the clock.
        /// </summary>
        public static double FrameNow
        {
            get
            {
                double now = Now;
                return now - lastFrame < 100 ? lastFrame : now;
            }
        }

        /// <summary>Runs step(t) with t going 0..1 over ms milliseconds. A new tween with the same key replaces the old one.</summary>
        public static void Run(object key, int ms, Action<float> step, Action done = null, Func<float, float> ease = null)
        {
            Add(new Tween { Key = key, Duration = Math.Max(1, ms), Step = step, Done = done, Ease = ease ?? EaseOut });
        }

        /// <summary>Calls frame() once per display frame until it returns false.</summary>
        public static void Frame(object key, Func<bool> frame)
        {
            Add(new Tween { Key = key, Frame = frame });
        }

        /// <summary>Runs action after ms milliseconds, on the animation clock.</summary>
        public static void Delay(int ms, Action action)
        {
            Add(new Tween { Duration = Math.Max(1, ms), Step = t => { }, Done = action, Ease = t => t, Waits = true });
        }

        /// <summary>
        /// Work of several frames that nobody waits for: after ms, once nothing moves (a list being scrolled would jerk).
        /// Something that never rests does not hold it up for longer than 4 seconds.
        /// </summary>
        public static void WhenStill(int ms, Action action)
        {
            double latest = Now + ms + 4000;
            Action look = null;
            look = () =>
            {
                if (Now < latest && tweens.Exists(t => !t.Dead && !t.Waits)) Delay(60, look);
                else action();
            };
            Delay(ms, look);
        }

        public static void Cancel(object key)
        {
            Tween old;
            if (byKey.TryGetValue(key, out old))
            {
                old.Dead = true;
                byKey.Remove(key);
            }
        }

        static void Add(Tween tw)
        {
            if (tw.Key != null)
            {
                Cancel(tw.Key);
                byKey[tw.Key] = tw;
            }
            // The clock starts at the tween's first frame, not now: work done between starting an
            // animation and the next frame (snapshots, layout) must not eat into it and make it jump.
            tw.Start = Now;
            tweens.Add(tw);
            EnsureClock();
        }

        static void EnsureClock()
        {
            // (Only the windows' own one: the plain one, there between two message loops, would run the frames on a thread of the pool.)
            if (ui == null) ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
            if (clockThread == null)
            {
                clockThread = new Thread(ClockLoop) { IsBackground = true, Name = "Lighter animation clock", Priority = ThreadPriority.AboveNormal };
                clockThread.Start();
            }
            if (!active)
            {
                hidden = NothingOnScreen();   // (as it was when the last movement ended: the window may have been on the taskbar then)
                active = true;
                wake.Set();
            }
        }

        static bool heavy, gaveWay;
        [DllImport("user32.dll")] static extern uint GetQueueStatus(uint kinds);

        static void OnFrame(object state)
        {
            double now = Interlocked.Read(ref frameStamp) / TicksPerMs;
            double began = Now;
            Interlocked.Exchange(ref posted, 0);
            // Frames come before the mouse and the keys in the queue. Where one takes longer than the screen shows it, the next is
            // there already, and a click would wait for the end of the movement: every other one lets it through.
            if (heavy && !gaveWay && GetQueueStatus(0x407 /* QS_INPUT */) >> 16 != 0) { gaveWay = true; return; }
            gaveWay = false;
            lastFrame = now;
            RunTweens(now);
            PaintNow();
            hidden = NothingOnScreen();
            heavy = Now - began > 15;
            if (Now - screenRead > 1000) { screenRead = Now; otherHz = RateElsewhere(); }
            if (FrameLog != null) Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "F\t{0:F1}\t{1:F1}\t{2:F1}\t{3}", now, began - now, Now - began, tweens.Count));
        }

        // ---------- frame log (diagnostics: set LIGHTER_FRAMELOG to a file path) ----------

        /// <summary>Lines: "F stamp lateness work tweens" per frame, plus free-form notes. Null when off.</summary>
        public static readonly string FrameLog = Environment.GetEnvironmentVariable("LIGHTER_FRAMELOG");
        static readonly System.Text.StringBuilder logBuf = new System.Text.StringBuilder();
        static double logFlushed;

        public static void Log(string line)
        {
            if (FrameLog == null) return;
            logBuf.Append(line).Append('\n');
            if (logBuf.Length > 8192 || Now - logFlushed > 1000)
            {
                logFlushed = Now;
                try { System.IO.File.AppendAllText(FrameLog, logBuf.ToString()); } catch { }
                logBuf.Clear();
            }
        }

        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

        /// <summary>Every window minimized or hidden: the clock then ticks a few times a second, not at the display rate.</summary>
        static volatile bool hidden;

        /// <summary>The refresh rate of the screen the window is on, when it differs from the main one's; otherwise 0.</summary>
        static volatile int otherHz;
        /// <summary>The refresh rate the main screen is set to; 0 while unknown.</summary>
        static volatile int mainHz;
        static double screenRead;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int mode, byte[] devMode);

        static int Rate(string device)
        {
            var m = new byte[220];   // DEVMODEW; its size at 68, the refresh rate at 184
            BitConverter.GetBytes((short)220).CopyTo(m, 68);
            int hz = EnumDisplaySettingsW(device, -1, m) ? BitConverter.ToInt32(m, 184) : 0;
            return hz >= 30 && hz <= 1000 ? hz : 0;
        }

        static int RateElsewhere()
        {
            mainHz = Rate(Screen.PrimaryScreen.DeviceName);
            if (SystemInformation.MonitorCount < 2 || Application.OpenForms.Count == 0) return 0;
            var s = Screen.FromControl(Application.OpenForms[0]);
            if (s.Primary) return 0;
            int here = Rate(s.DeviceName);
            return here > 0 && Math.Abs(here - mainHz) > 1 ? here : 0;
        }

        static bool NothingOnScreen()
        {
            foreach (Form f in Application.OpenForms)
                if (f.Visible && f.WindowState != FormWindowState.Minimized) return false;
            return true;
        }

        /// <summary>
        /// Paints whatever this frame's tweens invalidated, now. WM_PAINT is the lowest-priority message: when a
        /// frame's work (a transition's synchronous overlay paint) takes most of the refresh interval, the next
        /// frame is already queued before Windows gets to it, so a control that only invalidates (the tab
        /// underline) stood still for several frames and then jumped. Painting here keeps every animation in step.
        /// </summary>
        static void PaintNow()
        {
            if (Application.OpenForms.Count == 0) return;
            foreach (Form f in new System.Collections.ArrayList(Application.OpenForms))
                // RDW_UPDATENOW | RDW_ALLCHILDREN: only what is invalid is painted.
                if (f.IsHandleCreated && f.Visible && !f.IsDisposed) RedrawWindow(f.Handle, IntPtr.Zero, IntPtr.Zero, 0x0100 | 0x0080);
        }

        static void RunTweens(double now)
        {
            foreach (var tw in tweens.ToArray())
            {
                if (tw.Dead) { tweens.Remove(tw); continue; }
                bool doneRan = false;
                try
                {
                    if (tw.Frame != null)
                    {
                        if (!tw.Frame()) Finish(tw);
                        continue;
                    }
                    if (!tw.Started)
                    {
                        tw.Started = true;
                        tw.Start = Math.Max(tw.Start, now - FramePeriod);
                    }
                    float t = (float)Math.Max(0, Math.Min(1, (now - tw.Start) / tw.Duration));
                    bool finished = t >= 1f;
                    if (finished) Finish(tw);
                    tw.Step(tw.Ease(t));
                    if (finished && tw.Done != null) { doneRan = true; tw.Done(); }
                }
                catch (ObjectDisposedException) { Finish(tw); }
                catch (Exception ex)
                {
                    // Dropped, reported once, and the other animations go on: left in the list it would throw
                    // again every frame, and the error dialog itself needs the clock to appear and close.
                    Finish(tw);
                    // Its Done still runs: a transition's Done unfreezes the page under the overlay — skipped, the
                    // page would stay frozen for the rest of the session.
                    if (tw.Done != null && !doneRan)
                        try { tw.Done(); } catch { }
                    var report = ex;
                    if (ui != null) ui.Post(_ => Application.OnThreadException(report), null);
                }
            }
            if (tweens.Count == 0) active = false;
        }

        /// <summary>Last measured display period (ms).</summary>
        static double FramePeriod = 1000.0 / 60;

        static void Finish(Tween tw)
        {
            tw.Dead = true;
            tweens.Remove(tw);
            Tween current;
            if (tw.Key != null && byKey.TryGetValue(tw.Key, out current) && current == tw) byKey.Remove(tw.Key);
        }

        // ---------- frame clock ----------

        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);
        [DllImport("dwmapi.dll")] static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, byte[] info);
        [DllImport("dwmapi.dll")] static extern int DwmFlush();

        const int TimingInfoSize = 292; // packed DWM_TIMING_INFO
        static readonly byte[] timing = new byte[TimingInfoSize];

        /// <summary>Last vblank (QPC ticks) and refresh period from DWM (over RDP the refresh it names stands still); false without composition.</summary>
        static bool TryVBlank(out long vblank, out long period)
        {
            vblank = period = 0;
            try
            {
                BitConverter.GetBytes(TimingInfoSize).CopyTo(timing, 0);
                if (DwmGetCompositionTimingInfo(IntPtr.Zero, timing) != 0) return false;
                period = BitConverter.ToInt64(timing, 12);  // qpcRefreshPeriod
                vblank = BitConverter.ToInt64(timing, 28);  // qpcVBlank
                // Sanity: 24..1000 Hz.
                return period > Stopwatch.Frequency / 1000 && period < Stopwatch.Frequency / 20 && vblank > 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// Over Remote Desktop Windows puts the picture together some 32 times a second and names no refresh to count from.
        /// Frames drawn at a pace of their own were shown one at a time and two at a time by turns: everything jerked, though
        /// none was missed. So one is drawn for each picture, midway between two: too near to either, it got into the one
        /// before or missed its own. False where that cannot be told.
        /// </summary>
        static bool TryBeat(long fired, out long stamp, out long period)
        {
            long began = Stopwatch.GetTimestamp();
            stamp = period = 0;
            try { if (DwmFlush() != 0) return false; }
            catch { return false; }
            long now = Stopwatch.GetTimestamp(), ms = Stopwatch.Frequency / 1000, vblank;
            TryVBlank(out vblank, out period);
            // (Named by Windows; 1/32 s until then. One that comes back at once waited for nothing.)
            if (period < ms * 4 || period > ms * 60) period = Stopwatch.Frequency / 32;
            if (now - began < ms / 4 && fired != 0 && now - fired < period / 2) return false;
            stamp = fired == 0 ? now : Beat(now, fired, period);
            // (Time enough to draw before the next one goes.)
            long rest = Math.Min(period * 2 / 5, period - ms * 14);
            if (rest > 0) Thread.Sleep((int)(rest / ms));
            return true;
        }

        /// <summary>The moment a frame is drawn for: a whole number of periods after the last one, led gently by the clock (waking up is uneven by some ms).</summary>
        internal static long Beat(long now, long fired, long period)
        {
            if (now - fired > period * 4) return now;
            long next = fired + Math.Max(1, (long)Math.Round((now - fired) / (double)period)) * period;
            return next + (now - next) / 8;
        }

        /// <summary>Tests only: frames at this rate, whatever the screen does.</summary>
        internal static int TestHz;

        /// <summary>
        /// The refresh to draw for next: each one once, none left out. The clock wakes up to a millisecond early, and
        /// Windows may already report the coming refresh as the last one: counted from "now" alone, one refresh came
        /// several times over and the one after it not at all. A refresh missed by a little is still drawn, at once.
        /// every: only each second, third… refresh is drawn; then the frames go on from the last one, not from
        /// whichever refresh Windows names now, or the step between them would vary.
        /// </summary>
        internal static long NextFrame(long now, long fired, long line, long refresh, int every)
        {
            long period = refresh * every;
            if (every > 1 && now - fired < period * 4) line += (long)Math.Round((fired - line) / (double)refresh) * refresh;
            long from = Math.Max(now - period / 3, fired + period / 2);
            return line + (long)Math.Ceiling((from - line) / (double)period) * period;
        }

        /// <summary>
        /// How many refreshes make one frame. Windows 11 at times reports a composition clock several times faster than
        /// the screen (240 a second on a 60 Hz one): frames follow the screen. Above 250 Hz each second or third
        /// refresh, with time enough to draw.
        /// </summary>
        internal static int Every(long refresh, long second, int screenHz)
        {
            int screen = screenHz > 0 ? (int)Math.Round(second / (double)screenHz / refresh) : 1;
            return Math.Max(Math.Max(1, screen), (int)Math.Ceiling(second / 250.0 / refresh));
        }

        static void ClockLoop()
        {
            bool hiRes = false;
            long fallbackPeriod = Stopwatch.Frequency / (TestHz > 0 ? TestHz : 60);
            long next = 0, fired = 0;
            // The last frame drawn in step with the pictures of a remote session; 0: none yet since something began to move.
            long inStep = 0;
            bool first = true;
            while (true)
            {
                if (!active)
                {
                    if (hiRes) { timeEndPeriod(1); hiRes = false; }
                    wake.WaitOne();
                    next = inStep = 0;
                    first = true;
                    continue;
                }
                if (!hiRes) { timeBeginPeriod(1); hiRes = true; }

                long now = Stopwatch.GetTimestamp();
                long vblank, period;
                // (asked every time: a session begun over RDP may go on at the screen itself)
                bool remote = TestHz > 0 || SystemInformation.TerminalServerSession;
                long beat;
                if (hidden)
                {
                    // Nothing to see (minimized): spinners and loaders only need to stay in time, ~8 ticks a second.
                    period = Stopwatch.Frequency / 8;
                    if (next <= now) next = now + period;
                }
                else if (!remote && otherHz > 0)
                {
                    // On a second screen with a rate of its own: at that rate, not at the first screen's.
                    period = Stopwatch.Frequency / otherHz;
                    period *= (long)Math.Ceiling(Stopwatch.Frequency / 250.0 / period);
                    if (next <= now) next = now + period;
                }
                else if (!remote && TryVBlank(out vblank, out period))
                {
                    // Fire just after each vblank: the frame then has a whole refresh interval to paint.
                    int every = Every(period, Stopwatch.Frequency, mainHz);
                    next = NextFrame(now, fired, vblank + (long)TicksPerMs, period, every);
                    period *= every;
                }
                else if (remote && TestHz == 0 && first)
                {
                    // At once: whoever has clicked waits for it.
                    next = now;
                    period = Stopwatch.Frequency / 32;
                }
                else if (remote && TestHz == 0 && TryBeat(inStep, out beat, out period))
                {
                    next = inStep = beat;
                }
                else
                {
                    period = fallbackPeriod;
                    if (next <= now) next = now + period;
                }

                first = false;
                FramePeriod = period / TicksPerMs;
                WaitUntil(next);
                Interlocked.Exchange(ref frameStamp, next);
                fired = next;
                if (Interlocked.CompareExchange(ref posted, 1, 0) == 0)
                    try { ui.Post(OnFrame, null); }
                    catch (InvalidOperationException) { return; }   // the UI thread is gone (closing; disposed too): no more frames
                next += period;
            }
        }

        static void WaitUntil(long stamp)
        {
            // Sleeps only (1 ms timer resolution): the frame is drawn for its scheduled time anyway, so waking up to
            // a millisecond early costs nothing, while spinning out the last 1.5 ms took ~9 % of a core all along.
            while (true)
            {
                double ms = (stamp - Stopwatch.GetTimestamp()) / TicksPerMs;
                if (ms <= 1) return;
                Thread.Sleep(Math.Max(1, (int)(ms - 0.5)));
            }
        }

        // ---------- helpers ----------

        public static float EaseOut(float t)
        {
            float u = 1 - t;
            return 1 - u * u * u;
        }

        /// <summary>Sine ease in-out: at its fastest only ~1.6× the average speed (cubic: 3×), so the steps stay small.</summary>
        public static float SineInOut(float t)
        {
            return (float)(0.5 - 0.5 * Math.Cos(Math.PI * Math.Max(0, Math.Min(1, t))));
        }

        public static float EaseInOut(float t)
        {
            return t < 0.5f ? 4 * t * t * t : 1 - (float)Math.Pow(-2 * t + 2, 3) / 2;
        }

        public static Color Blend(Color a, Color b, float t)
        {
            if (t <= 0) return a;
            if (t >= 1) return b;
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        public static float Lerp(float a, float b, float t)
        {
            return a + (b - a) * t;
        }

        /// <summary>
        /// Whether a control is on screen now: visible, with its window not minimized. Continuous animations
        /// (spinners, loaders) repaint only then — a minimized window kept repainting them for a whole scan.
        /// </summary>
        public static bool Shown(Control c)
        {
            if (c == null || c.IsDisposed || !c.Visible || !c.IsHandleCreated) return false;
            var f = c.FindForm();
            return f == null || f.WindowState != FormWindowState.Minimized;
        }

        /// <summary>
        /// Two texts that differ only in their numbers ("Install (3)" / "Install (4)", "1 of 5" / "2 of 5"):
        /// a counter, which just changes — fading it out and back in on every tick read as blinking.
        /// </summary>
        public static bool OnlyNumbersDiffer(string a, string b)
        {
            if (a == null || b == null || a.Length == 0 || b.Length == 0) return false;
            return System.Text.RegularExpressions.Regex.Replace(a, @"[\d\s.,]+", "#") == System.Text.RegularExpressions.Regex.Replace(b, @"[\d\s.,]+", "#");
        }
    }

    /// <summary>A float that animates toward a target and calls back on every change (hover, press, focus...).</summary>
    class Tweened
    {
        public float Value;
        /// <summary>Where it is going.</summary>
        public float Goal { get; private set; }
        readonly Action changed;
        readonly object key = new object();

        public Tweened(Action changed, float initial = 0f)
        {
            this.changed = changed;
            Value = Goal = initial;
        }

        public void To(float target, int ms, Action done = null)
        {
            float from = Value;
            Goal = target;
            if (Math.Abs(from - target) < 0.001f)
            {
                Anim.Cancel(key);
                Value = target;
                if (done != null) done();
                return;
            }
            Anim.Run(key, ms, t => { Value = from + (target - from) * t; changed(); }, done);
        }

        public void Set(float v)
        {
            Anim.Cancel(key);
            Value = Goal = v;
            changed();
        }
    }
}
