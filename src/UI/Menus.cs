using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Achei
{
    /// <summary>Menus escuros combinando com o vidro.</summary>
    static class DarkMenu
    {
        public static ContextMenuStrip Create()
        {
            var m = new ContextMenuStrip
            {
                Renderer = new DarkRenderer(),
                ShowImageMargin = false,
                ShowCheckMargin = true,
                BackColor = DarkColors.Bg,
                ForeColor = Color.FromArgb(235, 240, 248),
                Font = new Font("Segoe UI", 9.75f),
                Padding = new Padding(2, 4, 2, 4)
            };
            return m;
        }

        public static ToolStripMenuItem Item(string text, Action onClick, bool check = false, bool bold = false)
        {
            var it = new ToolStripMenuItem(text) { Checked = check, Padding = new Padding(4, 3, 8, 3) };
            if (bold) it.Font = new Font("Segoe UI Semibold", 9.75f);
            if (onClick != null) it.Click += (s, e) => onClick();
            return it;
        }
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        public static readonly Color Bg = Color.FromArgb(30, 34, 44);
        static readonly Color Hi = Color.FromArgb(48, 76, 124);
        static readonly Color Border = Color.FromArgb(64, 74, 94);
        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin { get { return Bg; } }
        public override Color ImageMarginGradientMiddle { get { return Bg; } }
        public override Color ImageMarginGradientEnd { get { return Bg; } }
        public override Color MenuBorder { get { return Border; } }
        public override Color MenuItemBorder { get { return Hi; } }
        public override Color MenuItemSelected { get { return Hi; } }
        public override Color MenuItemSelectedGradientBegin { get { return Hi; } }
        public override Color MenuItemSelectedGradientEnd { get { return Hi; } }
        public override Color MenuItemPressedGradientBegin { get { return Hi; } }
        public override Color MenuItemPressedGradientEnd { get { return Hi; } }
        public override Color SeparatorDark { get { return Color.FromArgb(58, 64, 78); } }
        public override Color SeparatorLight { get { return Bg; } }
        public override Color CheckBackground { get { return Bg; } }
        public override Color CheckSelectedBackground { get { return Hi; } }
        public override Color CheckPressedBackground { get { return Hi; } }
    }

    sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(236, 241, 248) : Color.FromArgb(120, 128, 142);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Color.FromArgb(200, 210, 226);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            using (var pen = new Pen(Color.FromArgb(130, 200, 255), Math.Max(1.6f, r.Height / 9f)))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new[]
                {
                    new PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.52f),
                    new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f),
                    new PointF(r.Left + r.Width * 0.80f, r.Top + r.Height * 0.30f)
                });
            }
        }
    }

    /// <summary>Janela moderna do Windows para escolher uma pasta.</summary>
    static class FolderPicker
    {
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7"), ClassInterface(ClassInterfaceType.None)]
        class FileOpenDialogRCW { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint c, IntPtr specs);
            void SetFileTypeIndex(uint i);
            void GetFileTypeIndex(out uint i);
            void Advise(IntPtr sink, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint fos);
            void GetOptions(out uint fos);
            void SetDefaultFolder(IShellItem si);
            void SetFolder(IShellItem si);
            void GetFolder(out IShellItem si);
            void GetCurrentSelection(out IShellItem si);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetResult(out IShellItem si);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem si);
            void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attrs);
            void Compare(IShellItem si, uint hint, out int order);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItem item);

        public static string Pick(IWin32Window owner, string title, string initial)
        {
            try
            {
                var dlg = (IFileDialog)new FileOpenDialogRCW();
                uint o;
                dlg.GetOptions(out o);
                dlg.SetOptions(o | 0x20 | 0x40 | 0x800); // pastas, só sistema de arquivos, precisa existir
                dlg.SetTitle(title);
                dlg.SetOkButtonLabel("Procurar aqui");
                if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
                {
                    try
                    {
                        var iid = typeof(IShellItem).GUID;
                        IShellItem si;
                        SHCreateItemFromParsingName(initial, IntPtr.Zero, ref iid, out si);
                        dlg.SetFolder(si);
                    }
                    catch { }
                }
                int hr = dlg.Show(owner != null ? owner.Handle : IntPtr.Zero);
                if (hr != 0) return null;
                IShellItem res;
                dlg.GetResult(out res);
                string path;
                res.GetDisplayName(0x80058000, out path);
                return path;
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                using (var f = new FolderBrowserDialog { Description = title, ShowNewFolderButton = false })
                {
                    if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial)) f.SelectedPath = initial;
                    return f.ShowDialog(owner) == DialogResult.OK ? f.SelectedPath : null;
                }
            }
        }
    }

    /// <summary>Atalho global de teclado (Ctrl+Alt+Espaço) e janela invisível de apoio.</summary>
    sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        public event Action Pressed;
        bool registered;

        public HotkeyWindow() { CreateHandle(new CreateParams { Caption = "Achei.Atalho" }); }

        public bool Register(uint mods, uint vk)
        {
            if (!Native.IsWindows) return false;
            registered = Native.RegisterHotKey(Handle, 1, mods | 0x4000, vk);
            return registered;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY) { var p = Pressed; if (p != null) p(); return; }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (registered) Native.UnregisterHotKey(Handle, 1);
            DestroyHandle();
        }
    }
}
