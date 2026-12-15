using System;
using System.Drawing;
using System.Windows.Forms;

namespace Achei
{
    /// <summary>
    /// A bolinha de vidro flutuante. Fica sempre por cima, não rouba o foco, pode ser
    /// arrastada (gruda na borda da tela) e some sozinha em vídeo/apresentação em tela cheia.
    /// </summary>
    sealed class BubbleWindow : LayeredWindow
    {
        readonly Settings st;
        readonly Timer anim = new Timer { Interval = 16 };
        readonly Timer hoverTimer = new Timer();
        readonly Timer keepTop = new Timer { Interval = 1500 };
        float scale = 1, hover, hoverTarget, spin = -1;
        bool pressed, dragging, userHidden, autoHidden;
        Point downCursor;
        int downX, downY;

        public event Action Clicked, HoverOpen, DragStarted, RightClicked;
        public Func<bool> Indexing, SearchOpen;
        public Func<IntPtr[]> OurWindows;

        public BubbleWindow(Settings st)
        {
            this.st = st;
            NoActivate = true;
            anim.Tick += AnimTick;
            hoverTimer.Tick += HoverTick;
            keepTop.Tick += KeepTopTick;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        int SizePx { get { return (int)Math.Ceiling(Gfx.BubbleLogical * scale); } }

        public void Start()
        {
            int x = st.BubbleX, y = st.BubbleY;
            if (x == int.MinValue || y == int.MinValue || !OnAnyScreen(x, y))
            {
                var wa = Screen.PrimaryScreen.WorkingArea;
                scale = Native.ScaleAt(wa.Right - 40, wa.Top + wa.Height / 2);
                x = wa.Right - SizePx - (int)(6 * scale);
                y = wa.Top + (int)(wa.Height * 0.40);
            }
            else scale = Native.ScaleAt(x + 30, y + 30);
            PosX = x; PosY = y;
            Clamp();
            Render();
            userHidden = st.BubbleHidden;
            if (!userHidden) Show();
            keepTop.Start();
            anim.Start();
        }

        static bool OnAnyScreen(int x, int y)
        {
            foreach (var s in Screen.AllScreens) if (s.WorkingArea.Contains(x + 20, y + 20)) return true;
            return false;
        }

        void Clamp()
        {
            int size = SizePx;
            var wa = Screen.FromPoint(new Point(PosX + size / 2, PosY + size / 2)).WorkingArea;
            PosX = Math.Max(wa.Left, Math.Min(PosX, wa.Right - size));
            PosY = Math.Max(wa.Top, Math.Min(PosY, wa.Bottom - size));
        }

        void Render()
        {
            using (var b = Gfx.RenderBubble(scale, hover, spin)) Present(b, PosX, PosY, 255);
        }

        public void SetUserHidden(bool hidden)
        {
            userHidden = hidden;
            st.BubbleHidden = hidden;
            st.Save();
            if (hidden) Hide();
            else { autoHidden = false; Render(); Show(); }
        }

        public bool UserHidden { get { return userHidden; } }

        // ---------- mouse ----------
        protected override void OnMouseEnter(EventArgs e)
        {
            hoverTarget = 1;
            anim.Start();
            if (st.HoverOpen && !pressed && (SearchOpen == null || !SearchOpen()))
            {
                hoverTimer.Stop();
                hoverTimer.Interval = Math.Max(80, st.HoverDelay);
                hoverTimer.Start();
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (!pressed) hoverTarget = 0;
            anim.Start();
            hoverTimer.Stop();
            base.OnMouseLeave(e);
        }

        void HoverTick(object s, EventArgs e)
        {
            hoverTimer.Stop();
            if (pressed || dragging) return;
            if (new Rectangle(PosX, PosY, SizePx, SizePx).Contains(Cursor.Position)) { var h = HoverOpen; if (h != null) h(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressed = true;
                dragging = false;
                downCursor = Cursor.Position;
                downX = PosX; downY = PosY;
                hoverTimer.Stop();
                Capture = true;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pressed)
            {
                var c = Cursor.Position;
                int dx = c.X - downCursor.X, dy = c.Y - downCursor.Y;
                if (!dragging && dx * dx + dy * dy > 25)
                {
                    dragging = true;
                    var d = DragStarted; if (d != null) d();
                }
                if (dragging) MoveAlpha(downX + dx, downY + dy, 255);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && pressed)
            {
                bool wasDrag = dragging;
                pressed = dragging = false;
                Capture = false;
                if (wasDrag) SnapAndSave();
                else { var c = Clicked; if (c != null) c(); }
                if (!new Rectangle(PosX, PosY, SizePx, SizePx).Contains(Cursor.Position)) { hoverTarget = 0; anim.Start(); }
            }
            else if (e.Button == MouseButtons.Right)
            {
                var r = RightClicked; if (r != null) r();
            }
            base.OnMouseUp(e);
        }

        void SnapAndSave()
        {
            int size = SizePx;
            var center = new Point(PosX + size / 2, PosY + size / 2);
            float ns = Native.ScaleAt(center.X, center.Y);
            if (Math.Abs(ns - scale) > 0.01f)
            {
                scale = ns;
                PosX = center.X - SizePx / 2; PosY = center.Y - SizePx / 2;
                size = SizePx;
            }
            Clamp();
            var wa = Screen.FromPoint(new Point(PosX + size / 2, PosY + size / 2)).WorkingArea;
            int snap = (int)(30 * scale);
            int margin = (int)((Gfx.BubbleLogical / 2 - Gfx.BubbleRadius) * scale); // espaço da sombra em volta do vidro
            int pad = (int)(4 * scale) - margin;
            if (PosX - wa.Left < snap) PosX = wa.Left + pad;
            if (wa.Right - (PosX + size) < snap) PosX = wa.Right - size - pad;
            Render();
            st.BubbleX = PosX; st.BubbleY = PosY;
            st.Save();
        }

        // ---------- animação e "sempre por cima" ----------
        void AnimTick(object s, EventArgs e)
        {
            bool idx = Indexing != null && Indexing();
            hover += (hoverTarget - hover) * 0.25f;
            if (Math.Abs(hoverTarget - hover) < 0.02f) hover = hoverTarget;
            spin = idx ? (spin < 0 ? 270 : (spin + 7) % 360) : -1;
            if (Visible && !dragging) Render();
            if (!idx && hover == hoverTarget) anim.Stop();
        }

        void KeepTopTick(object s, EventArgs e)
        {
            if (userHidden || pressed) return;
            bool searchOpen = SearchOpen != null && SearchOpen();
            if (!searchOpen)
            {
                bool fs = Native.ForegroundIsFullscreen(OurWindows != null ? OurWindows() : new IntPtr[0]);
                if (fs && Visible) { Hide(); autoHidden = true; }
                else if (!fs && autoHidden) { autoHidden = false; Render(); Show(); }
            }
            if (Visible && !searchOpen && Native.IsWindows)
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            if (Indexing != null && Indexing() && !anim.Enabled) anim.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { anim.Dispose(); hoverTimer.Dispose(); keepTop.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
