using System;
using System.Drawing;
using System.Windows.Forms;

namespace Achei
{
    /// <summary>
    /// Janela com transparência real por pixel (vidro, sombra, cantos arredondados).
    /// O conteúdo é uma imagem desenhada por nós e entregue ao Windows de uma vez.
    /// </summary>
    class LayeredWindow : Form
    {
        protected bool NoActivate;
        public int PosX, PosY, PxW, PxH;

        public LayeredWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = true;
            Text = "Achei";
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW;
                if (NoActivate) cp.ExStyle |= Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        protected override void WndProc(ref Message m)
        {
            const int WM_DPICHANGED = 0x02E0;
            if (m.Msg == WM_DPICHANGED) { m.Result = IntPtr.Zero; return; } // nós mesmos cuidamos da escala
            base.WndProc(ref m);
        }

        public Rectangle ScreenRect { get { return new Rectangle(PosX, PosY, PxW, PxH); } }

        public void Present(Bitmap bmp, int x, int y, byte alpha)
        {
            PosX = x; PosY = y; PxW = bmp.Width; PxH = bmp.Height;
            if (!Native.IsWindows) return;
            if (!IsHandleCreated) CreateHandle();
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            IntPtr mem = Native.CreateCompatibleDC(screen);
            IntPtr hb = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hb = bmp.GetHbitmap(Color.FromArgb(0));
                old = Native.SelectObject(mem, hb);
                var size = new Native.SIZE(bmp.Width, bmp.Height);
                var src = new Native.POINT(0, 0);
                var dst = new Native.POINT(x, y);
                var bl = new Native.BLENDFUNCTION { BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = alpha, AlphaFormat = Native.AC_SRC_ALPHA };
                Native.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref bl, Native.ULW_ALPHA);
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, screen);
                if (hb != IntPtr.Zero) { Native.SelectObject(mem, old); Native.DeleteObject(hb); }
                Native.DeleteDC(mem);
            }
        }

        /// <summary>Move e/ou muda a opacidade sem redesenhar (animações leves).</summary>
        public void MoveAlpha(int x, int y, byte alpha)
        {
            PosX = x; PosY = y;
            if (!Native.IsWindows || !IsHandleCreated) return;
            var dst = new Native.POINT(x, y);
            var bl = new Native.BLENDFUNCTION { BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = alpha, AlphaFormat = Native.AC_SRC_ALPHA };
            Native.UpdateLayeredWindowPos(Handle, IntPtr.Zero, ref dst, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref bl, Native.ULW_ALPHA);
        }
    }
}
