using System;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>What a page can ask of the main window.</summary>
    interface IHost
    {
        Form Window { get; }
        void ShowToast(string text, ToastKind kind);
        void UpdateStatus();
        /// <summary>
        /// A job starts: the footer shows its text and a bar that fills as it goes (stages: how many steps; expectMs:
        /// how long a step whose share is unknown usually takes); cancel (null: cannot be stopped) is the footer's
        /// stop button, returning false when the person changes their mind. UI thread; the Activity itself is set
        /// from any thread.
        /// </summary>
        /// quiet: a background job the person did not start (a tab reading ahead): it never takes the footer from one they did.
        Activity BeginTask(string text, int stages = 1, int expectMs = 15000, Func<bool> cancel = null, bool quiet = false);
        /// <summary>The job ended (a second call does nothing): the bar ends with a tick, or red when ok is false.</summary>
        void EndTask(Activity a, bool ok = true);
        void OpenTab(int index);
    }

    /// <summary>One tab of the main window.</summary>
    abstract class Page : BufferedPanel, IScalable
    {
        /// <summary>The window's border is being dragged: only what is in sight is laid out, the rest follows at the end (<see cref="Rest"/>).</summary>
        internal static bool Dragged;
        /// <summary>The window goes to another size at once (the whole screen and back): things stand at their places, Windows does the movement.</summary>
        internal static bool Jump;
        /// <summary>The zoom its controls have.</summary>
        internal float Scaled = Theme.Zoom;
        /// <summary>Lays out what was left out meanwhile.</summary>
        public virtual void Rest() { }
        protected static bool Now(Control c) { return !Dragged || c.Visible; }

        /// <summary>Re-applies sizes set in design pixels and lays the page out again.</summary>
        public virtual void ApplyScale() { }

        protected readonly IHost Host;
        bool activated;

        protected Page(IHost host)
        {
            Host = host;
        }

        protected static int S(int v) { return Theme.S(v); }

        public virtual void ApplyTheme()
        {
            BackColor = Theme.Current.Bg;
        }

        public abstract void ApplyLanguage();

        /// <summary>Called every time the tab is shown; the first time also starts loading.</summary>
        public void Activate()
        {
            if (!activated)
            {
                activated = true;
                FirstActivate();
            }
            OnActivated();
        }

        protected virtual void FirstActivate() { }
        protected virtual void OnActivated() { }

        public virtual string Status { get { return ""; } }
        public virtual void RefreshData() { }
        public virtual void FocusSearch() { }

        /// <summary>Queues to the UI thread without waiting.</summary>
        protected void Post(System.Action a)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)delegate { a(); });
            }
            catch (System.InvalidOperationException) { }
        }

        protected static FlatButton Button(string glyph, ButtonKind kind = ButtonKind.Normal)
        {
            return new FlatButton("", glyph, kind);
        }
    }
}
