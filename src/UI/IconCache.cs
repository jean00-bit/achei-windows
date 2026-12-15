using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace Achei
{
    /// <summary>
    /// Ícones reais do Windows (os mesmos do Explorer: PDF, Word, Excel, pasta...).
    /// Cada tipo é pedido ao Windows uma vez e guardado já no tamanho exato da tela.
    /// Se um método falhar, tenta outro; só em último caso usa o desenho próprio.
    /// </summary>
    static class IconCache
    {
        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<int, IntPtr> lists = new Dictionary<int, IntPtr>();
        static Guid IID_IImageList = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
        static readonly HashSet<string> PerFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "exe", "lnk", "ico", "url", "appref-ms" };
        static bool logged;

        public static Image Get(ResultItem it, int px)
        {
            if (!Native.IsWindows || it == null || px <= 0) return null;
            bool real = !it.IsDir && PerFile.Contains(it.Ext ?? "");
            string key = (it.IsDir ? "<pasta>" : real ? it.Path : "." + (it.Ext ?? "")) + "|" + px;
            Bitmap b;
            if (cache.TryGetValue(key, out b)) return b;
            string path = it.IsDir ? "pasta" : real ? it.Path : "arquivo." + (it.Ext ?? "");
            Bitmap raw = FromImageList(it.IsDir, path, real, px <= 32 ? 0 : 2) ?? Direct(it.IsDir, path, real);
            b = raw != null ? Resize(raw, px) : null;
            if (raw != null) raw.Dispose();
            if (cache.Count > 600)
            {
                foreach (var v in cache.Values) if (v != null) v.Dispose();
                cache.Clear();
            }
            cache[key] = b;
            return b;
        }

        /// <summary>Dá outra chance aos ícones que falharam (chamado ao abrir a janela).</summary>
        public static void RetryMissing()
        {
            foreach (var k in cache.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) cache.Remove(k);
        }

        static Bitmap FromImageList(bool dir, string path, bool real, int list)
        {
            try
            {
                var sfi = new Native.SHFILEINFO();
                uint flags = Native.SHGFI_SYSICONINDEX | (real ? 0 : Native.SHGFI_USEFILEATTRIBUTES);
                IntPtr r = Native.SHGetFileInfo(path, dir ? 0x10u : 0x80u, ref sfi, (uint)Marshal.SizeOf(typeof(Native.SHFILEINFO)), flags);
                if (r == IntPtr.Zero) return null;
                IntPtr himl;
                if (!lists.TryGetValue(list, out himl))
                {
                    var iid = IID_IImageList;
                    if (Native.SHGetImageList(list, ref iid, out himl) != 0) himl = IntPtr.Zero;
                    lists[list] = himl;
                }
                if (himl == IntPtr.Zero) return null;
                IntPtr hicon = Native.ImageList_GetIcon(himl, sfi.iIcon, 1 /* ILD_TRANSPARENT */);
                return ToBitmap(hicon);
            }
            catch (Exception ex) { LogOnce(ex); return null; }
        }

        static Bitmap Direct(bool dir, string path, bool real)
        {
            try
            {
                var sfi = new Native.SHFILEINFO();
                uint flags = 0x100 /* SHGFI_ICON */ | 0x0 /* SHGFI_LARGEICON */ | (real ? 0 : Native.SHGFI_USEFILEATTRIBUTES);
                IntPtr r = Native.SHGetFileInfo(path, dir ? 0x10u : 0x80u, ref sfi, (uint)Marshal.SizeOf(typeof(Native.SHFILEINFO)), flags);
                if (r == IntPtr.Zero) return null;
                return ToBitmap(sfi.hIcon);
            }
            catch (Exception ex) { LogOnce(ex); return null; }
        }

        static Bitmap ToBitmap(IntPtr hicon)
        {
            if (hicon == IntPtr.Zero) return null;
            try { using (var ic = Icon.FromHandle(hicon)) return ic.ToBitmap(); }
            finally { Native.DestroyIcon(hicon); }
        }

        static Bitmap Resize(Bitmap src, int px)
        {
            var b = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, px, px));
            }
            return b;
        }

        static void LogOnce(Exception ex)
        {
            if (logged) return;
            logged = true;
            Log.Error(ex);
        }
    }
}
