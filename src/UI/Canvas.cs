using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace Achei
{
    /// <summary>
    /// Tela de desenho que o Windows usa direto (sem cópia a cada quadro): desenhamos com GDI+
    /// na mesma memória que vai para a janela transparente.
    /// </summary>
    sealed class DibCanvas : IDisposable
    {
        public readonly int W, H;
        public readonly Bitmap Bmp;
        readonly IntPtr memDc, hBmp, old;

        public DibCanvas(int w, int h)
        {
            W = Math.Max(1, w); H = Math.Max(1, h);
            if (Native.IsWindows)
            {
                IntPtr screen = Native.GetDC(IntPtr.Zero);
                memDc = Native.CreateCompatibleDC(screen);
                Native.ReleaseDC(IntPtr.Zero, screen);
                var bi = new Native.BITMAPINFOHEADER { biSize = 40, biWidth = W, biHeight = -H, biPlanes = 1, biBitCount = 32 };
                IntPtr bits;
                hBmp = Native.CreateDIBSection(memDc, ref bi, 0, out bits, IntPtr.Zero, 0);
                if (hBmp == IntPtr.Zero || bits == IntPtr.Zero) throw new InvalidOperationException("Não consegui criar a área de desenho.");
                old = Native.SelectObject(memDc, hBmp);
                Bmp = new Bitmap(W, H, W * 4, PixelFormat.Format32bppPArgb, bits);
            }
            else Bmp = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
        }

        public void Present(IntPtr hwnd, int x, int y, byte alpha)
        {
            if (!Native.IsWindows || memDc == IntPtr.Zero) return;
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            try
            {
                var size = new Native.SIZE(W, H);
                var src = new Native.POINT(0, 0);
                var dst = new Native.POINT(x, y);
                var bl = new Native.BLENDFUNCTION { BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = alpha, AlphaFormat = Native.AC_SRC_ALPHA };
                Native.UpdateLayeredWindow(hwnd, screen, ref dst, ref size, memDc, ref src, 0, ref bl, Native.ULW_ALPHA);
            }
            finally { Native.ReleaseDC(IntPtr.Zero, screen); }
        }

        public void Dispose()
        {
            Bmp.Dispose();
            if (memDc != IntPtr.Zero)
            {
                Native.SelectObject(memDc, old);
                Native.DeleteObject(hBmp);
                Native.DeleteDC(memDc);
            }
        }
    }
}
