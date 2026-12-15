using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using FormsTimer = System.Windows.Forms.Timer;

namespace Achei
{
    /// <summary>A janela de busca: teclado, mouse, arrastar arquivo, abrir, filtros e "onde procurar".</summary>
    sealed class SearchWindow : LayeredWindow
    {
        readonly AppCore core;
        readonly SearchView v = new SearchView();
        readonly SearchWorker worker = new SearchWorker();
        readonly FormsTimer debounce = new FormsTimer { Interval = 35 };
        readonly FormsTimer anim = new FormsTimer { Interval = 15 };
        readonly FormsTimer statusTimer = new FormsTimer { Interval = 1000 };
        readonly FormsTimer outside = new FormsTimer { Interval = 30 }; // reserva, se a escuta não puder ser ligada
        bool wasDown;
        IntPtr hook;
        Native.LowLevelMouseProc hookProc; // guardado para o coletor de memória não apagar
        public Func<Rectangle> BubbleRect;
        readonly Stopwatch animClock = new Stopwatch();
        static readonly CultureInfo PtBr = new CultureInfo("pt-BR");

        float scale = 1;
        int pxW, pxH, baseX, baseY, curOffset, animDir, seq, appliedSeq = -1;
        byte curAlpha;
        bool open, dragOut;
        int modal; // menus/caixas abertos por cima: não fechar a janela
        int pressedRow = -1;
        Point pressPt;
        DibCanvas canvas;
        Bitmap baseLayer;
        float baseScale = -1;
        bool redrawPending;
        CancellationTokenSource cts;
        string flash;
        DateTime flashUntil;

        public SearchWindow(AppCore core)
        {
            this.core = core;
            KeyPreview = true;
            v.IconProvider = (it, px) => IconCache.Get(it, (int)Math.Round(px * scale));
            v.Filter = core.St.LastFilter;
            UpdateScopeLabel();
            debounce.Tick += (s, e) => { debounce.Stop(); RunSearch(); };
            anim.Tick += AnimTick;
            outside.Tick += OutsideTick;
            statusTimer.Tick += (s, e) => { if (UpdateStatus()) Redraw(); };
            core.Svc.StatusChanged += () =>
            {
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)OnIndexChanged); } catch { }
            };
        }

        public bool IsOpen { get { return open; } }

        // ---------------- abrir / fechar ----------------

        public void Open(Rectangle? bubble)
        {
            if (open)
            {
                Activate();
                Native.ForceForeground(Handle);
                return;
            }
            Point anchor = bubble.HasValue ? new Point(bubble.Value.X + bubble.Value.Width / 2, bubble.Value.Y + bubble.Value.Height / 2) : Cursor.Position;
            scale = Native.ScaleAt(anchor.X, anchor.Y);
            pxW = (int)Math.Ceiling((SearchView.W + 2 * SearchView.M) * scale);
            pxH = (int)Math.Ceiling((SearchView.H + 2 * SearchView.M) * scale);
            if (canvas == null || canvas.W != pxW || canvas.H != pxH)
            {
                if (canvas != null) canvas.Dispose();
                canvas = new DibCanvas(pxW, pxH);
            }
            if (baseLayer == null || baseScale != scale || baseLayer.Width != pxW || baseLayer.Height != pxH)
            {
                // fundo fixo (sombra, preto fosco, bordas) desenhado uma única vez
                if (baseLayer != null) baseLayer.Dispose();
                baseLayer = new Bitmap(pxW, pxH, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(baseLayer))
                {
                    g.Clear(Color.Transparent);
                    g.ScaleTransform(scale, scale);
                    v.RenderBase(g);
                }
                baseScale = scale;
            }
            var wa = Screen.FromPoint(anchor).WorkingArea;
            int m = (int)(SearchView.M * scale);
            int x, y;
            if (bubble.HasValue)
            {
                var b = bubble.Value;
                int gap = (int)(2 * scale);
                if (b.X + b.Width / 2 > wa.X + wa.Width / 2) x = b.Left - pxW + m - gap;
                else x = b.Right - m + gap;
                y = b.Top + b.Height / 2 - (int)(64 * scale) - m;
            }
            else
            {
                x = wa.X + (wa.Width - pxW) / 2;
                y = wa.Y + (int)(wa.Height * 0.14);
            }
            x = Math.Max(wa.Left - m, Math.Min(x, wa.Right - pxW + m));
            y = Math.Max(wa.Top - m, Math.Min(y, wa.Bottom - pxH + m));
            baseX = x; baseY = y;

            open = true;
            IconCache.RetryMissing();
            v.Hover = -1; v.HoverChip = -1; v.HoverScope = false;
            v.CaretOn = true;
            v.Caret = v.Text.Length;
            v.SelAll = v.Text.Length > 0;
            UpdateScopeLabel();
            UpdateStatus();
            if (v.Text.Trim().Length == 0) ShowRecent(); else RunSearch();

            curAlpha = 0; curOffset = (int)(10 * scale);
            DrawNow();
            Show();
            Activate();
            Native.ForceForeground(Handle);
            Focus();
            animDir = 1; animClock.Restart(); anim.Start();
            statusTimer.Start();
            wasDown = Native.MouseButtonDown();
            if (!InstallHook()) outside.Start();
        }

        /// <summary>Liga a escuta de cliques do Windows: recebe todo clique, mesmo um toque rápido no touchpad.</summary>
        bool InstallHook()
        {
            if (!Native.IsWindows) return false;
            if (hook != IntPtr.Zero) return true;
            try
            {
                if (hookProc == null) hookProc = HookCallback;
                hook = Native.SetWindowsHookEx(14 /* WH_MOUSE_LL */, hookProc, Native.GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero) Log.Error(new Exception("Escuta de cliques indisponível (erro " + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + "); usando reserva."));
            }
            catch (Exception ex) { Log.Error(ex); hook = IntPtr.Zero; }
            return hook != IntPtr.Zero;
        }

        void RemoveHook()
        {
            if (hook == IntPtr.Zero) return;
            try { Native.UnhookWindowsHookEx(hook); } catch { }
            hook = IntPtr.Zero;
        }

        IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                // botão esquerdo, direito, do meio ou laterais apertado
                if (msg == 0x0201 || msg == 0x0204 || msg == 0x0207 || msg == 0x020B)
                {
                    try
                    {
                        var info = (Native.MSLLHOOKSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                        var p = new Point(info.pt.x, info.pt.y);
                        if (IsOutside(p)) BeginInvoke((Action)(() => { if (IsOutside(p)) HidePanel(); }));
                    }
                    catch { }
                }
            }
            return Native.CallNextHookEx(hook, nCode, wParam, lParam);
        }

        bool IsOutside(Point p)
        {
            if (!open || modal != 0 || dragOut) return false;
            int m = (int)(SearchView.M * scale);
            var panel = new Rectangle(baseX + m, baseY + curOffset + m, pxW - 2 * m, pxH - 2 * m);
            var bubble = BubbleRect != null ? BubbleRect() : Rectangle.Empty;
            return !panel.Contains(p) && !bubble.Contains(p);
        }

        /// <summary>Se a janela abriu sem foco (só passando o mouse), pega o foco quando o mouse entra nela.</summary>
        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            if (open && Native.IsWindows && Native.GetForegroundWindow() != Handle)
            {
                Activate();
                Native.ForceForeground(Handle);
                Focus();
            }
        }

        /// <summary>
        /// Fecha ao clicar fora da janela — funciona mesmo quando o Windows não deu o foco
        /// para a janela (o que acontece quando ela abre só por passar o mouse).
        /// </summary>
        void OutsideTick(object s, EventArgs e)
        {
            bool down = Native.MouseButtonDown();
            if (down && !wasDown && IsOutside(Cursor.Position)) HidePanel();
            wasDown = down;
        }

        public void HidePanel()
        {
            if (!open) return;
            open = false;
            statusTimer.Stop(); debounce.Stop(); outside.Stop();
            RemoveHook();
            if (cts != null) cts.Cancel();
            pressedRow = -1;
            animDir = -1; animClock.Restart(); anim.Start();
            core.St.Save();
        }

        void AnimTick(object s, EventArgs e)
        {
            if (animDir == 0) { anim.Stop(); return; }
            double dur = animDir > 0 ? 110 : 90;
            double t = Math.Min(1, animClock.ElapsedMilliseconds / dur);
            double ease = 1 - Math.Pow(1 - t, 3);
            if (animDir > 0)
            {
                curAlpha = (byte)(255 * ease);
                curOffset = (int)((1 - ease) * 10 * scale);
            }
            else
            {
                curAlpha = (byte)(255 * (1 - ease));
                curOffset = (int)(ease * 6 * scale);
            }
            MoveAlpha(baseX, baseY + curOffset, curAlpha);
            if (t >= 1)
            {
                anim.Stop();
                if (animDir < 0) Hide();
                animDir = 0;
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (modal == 0 && !dragOut) HidePanel();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HidePanel(); return; }
            base.OnFormClosing(e);
        }

        // ---------------- desenho ----------------

        void DrawNow()
        {
            if (canvas == null || baseLayer == null) return;
            using (var g = Graphics.FromImage(canvas.Bmp))
            {
                // copia o fundo pronto e desenha só o conteúdo por cima
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.DrawImage(baseLayer, new Rectangle(0, 0, pxW, pxH), 0, 0, pxW, pxH, GraphicsUnit.Pixel);
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
                g.ScaleTransform(scale, scale);
                v.RenderContent(g);
            }
            PosX = baseX; PosY = baseY + curOffset; PxW = pxW; PxH = pxH;
            if (!IsHandleCreated) CreateHandle();
            canvas.Present(Handle, baseX, baseY + curOffset, curAlpha);
        }

        /// <summary>Junta vários pedidos de redesenho seguidos (digitação rápida) em um só.</summary>
        void Redraw()
        {
            if (redrawPending || !IsHandleCreated) return;
            redrawPending = true;
            BeginInvoke((Action)(() =>
            {
                redrawPending = false;
                if (Visible && open || animDir != 0) DrawNow();
            }));
        }

        bool UpdateStatus()
        {
            string old = v.Status;
            var s = core.Svc;
            var ix = s.Current;
            if (flash != null && DateTime.Now < flashUntil) v.Status = flash;
            else
            {
                flash = null;
                if (ix == null && s.Scanning) v.Status = "Preparando… " + s.ScanProgress.ToString("N0", PtBr) + " itens lidos";
                else if (ix != null && s.Scanning) v.Status = ix.Count.ToString("N0", PtBr) + " itens · atualizando…";
                else if (ix != null) v.Status = ix.Count.ToString("N0", PtBr) + " itens · " + Ago(s.LastScanUtc);
                else v.Status = "";
            }
            if (ix == null && v.Text.Trim().Length > 0)
            {
                v.Notice = "Preparando o Achei…";
                v.NoticeSub = s.ScanProgress.ToString("N0", PtBr) + " itens lidos. Na primeira vez leva alguns instantes.";
            }
            return old != v.Status || ix == null;
        }

        static string Ago(DateTime utc)
        {
            var d = DateTime.UtcNow - utc;
            if (d.TotalMinutes < 1) return "agora";
            if (d.TotalMinutes < 60) return "há " + (int)d.TotalMinutes + " min";
            if (d.TotalHours < 24) return "há " + (int)d.TotalHours + " h";
            return "há " + (int)d.TotalDays + (d.TotalDays < 2 ? " dia" : " dias");
        }

        void Flash(string msg)
        {
            flash = msg;
            flashUntil = DateTime.Now.AddSeconds(4);
            UpdateStatus();
            Redraw();
        }

        void OnIndexChanged()
        {
            if (!open) return;
            bool waiting = v.Notice != null;
            UpdateStatus();
            if (waiting && core.Svc.Current != null && (!core.Svc.Scanning || v.Notice.StartsWith("Preparando"))) { v.Notice = null; RunSearch(); }
            Redraw();
        }

        // ---------------- busca ----------------

        void RunSearch()
        {
            if (cts != null) cts.Cancel();
            string text = v.Text;
            if (text.Trim().Length == 0) { ShowRecent(); Redraw(); return; }
            var ix = core.Svc.Current;
            if (ix == null)
            {
                v.Items = new List<ResultItem>();
                v.ShowingRecent = false;
                v.Searching = false;
                UpdateStatus();
                Redraw();
                return;
            }
            v.Notice = null;
            cts = new CancellationTokenSource();
            var token = cts.Token;
            int my = ++seq;
            int filter = v.Filter;
            string scope = core.St.Scope;
            v.Searching = true;
            worker.Post(() =>
            {
                Searcher.Run(my, ix, core.Svc.Live, core.Hist, text, filter, scope, token, o =>
                {
                    if (token.IsCancellationRequested) return;
                    try { BeginInvoke((Action)(() => Apply(o))); } catch { }
                });
            });
        }

        void Apply(SearchOutcome o)
        {
            if (o.Seq != seq || !open) return;
            bool sameSearch = o.Seq == appliedSeq;
            appliedSeq = o.Seq;
            string selPath = sameSearch && v.Sel >= 0 && v.Sel < v.Items.Count ? v.Items[v.Sel].Path : null;
            v.Items = o.Items;
            v.ShowingRecent = false;
            v.Searching = !o.Final;
            v.Notice = null;
            if (o.ScopeMissing)
            {
                bool known = core.St.ExtraRoots.Any(x => string.Equals(x.TrimEnd('\\'), core.St.Scope.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                if (core.Svc.Scanning || !known)
                {
                    v.Notice = "Lendo a pasta escolhida…";
                    v.NoticeSub = core.St.Scope;
                    if (!known) core.Svc.AddExtraRoot(core.St.Scope);
                }
                else
                {
                    v.Notice = "Não consegui ler essa pasta";
                    v.NoticeSub = "Ela pode ter sido removida ou estar sem acesso. Escolha outra em “onde procurar”.";
                }
            }
            if (selPath != null)
            {
                int k = v.Items.FindIndex(x => x.Path == selPath);
                v.Sel = k >= 0 ? k : 0;
            }
            else { v.Sel = 0; v.Scroll = 0; }
            v.EnsureVisible();
            Redraw();
        }

        /// <summary>Lista de abertos recentemente. A conferência no disco roda fora da tela (não trava).</summary>
        void ShowRecent()
        {
            if (cts != null) cts.Cancel();
            int my = ++seq;
            v.ShowingRecent = true;
            v.Searching = false;
            v.Notice = null;
            int filter = v.Filter;
            string scope = core.St.Scope;
            var recent = core.Hist.Recent(40);
            worker.Post(() =>
            {
                var list = new List<ResultItem>();
                string prefix = string.IsNullOrEmpty(scope) ? null : scope.TrimEnd('\\') + "\\";
                foreach (var h in recent)
                {
                    if (list.Count >= 12 || my != seq) break;
                    if (prefix != null && !h.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileName(h.Path.TrimEnd('\\'));
                    bool isDir = false;
                    DateTime mod = h.LastUtc.ToLocalTime();
                    if (!Fs.MaybeSlow(h.Path))
                    {
                        try
                        {
                            var fi = new FileInfo(h.Path);
                            if (fi.Exists) mod = fi.LastWriteTime;
                            else if (Directory.Exists(h.Path)) { isDir = true; mod = Directory.GetLastWriteTime(h.Path); }
                            else continue;
                        }
                        catch { continue; }
                    }
                    string ext = isDir ? "" : Searcher.ExtOf(name);
                    if (!Filters.AcceptCode(filter, isDir, Filters.Code(ext))) continue;
                    list.Add(new ResultItem { Path = h.Path, Name = name, IsDir = isDir, Ext = ext, Modified = mod });
                }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (my != seq || !open) return;
                        v.Items = list;
                        v.Sel = 0; v.Scroll = 0;
                        Redraw();
                    }));
                }
                catch { }
            });
        }

        // ---------------- texto ----------------

        void Changed()
        {
            v.CaretOn = true;
            if (v.Text.Trim().Length == 0) { debounce.Stop(); ShowRecent(); }
            else { v.Searching = true; debounce.Stop(); debounce.Start(); }
            Redraw();
        }

        /// <summary>Apaga o trecho selecionado (se houver). Retorna true se apagou.</summary>
        bool DeleteSelection()
        {
            if (!v.HasSel) { v.SelAnchor = -1; return false; }
            int a = v.SelStart, b = v.SelEnd;
            v.Text = v.Text.Remove(a, b - a);
            v.Caret = a;
            v.SelAnchor = -1;
            return true;
        }

        string SelectedText { get { return v.HasSel ? v.Text.Substring(v.SelStart, v.SelEnd - v.SelStart) : ""; } }

        void Insert(string s)
        {
            DeleteSelection();
            if (v.Text.Length + s.Length > 200) s = s.Substring(0, Math.Max(0, 200 - v.Text.Length));
            if (s.Length == 0) { Changed(); return; }
            v.Text = v.Text.Insert(Math.Min(v.Caret, v.Text.Length), s);
            v.Caret = Math.Min(v.Text.Length, v.Caret + s.Length);
            Changed();
        }

        void SetText(string s)
        {
            v.Text = s; v.Caret = s.Length; v.SelAnchor = -1;
            Changed();
        }

        void Backspace()
        {
            if (DeleteSelection()) { Changed(); return; }
            if (v.Caret <= 0) return;
            v.Text = v.Text.Remove(v.Caret - 1, 1);
            v.Caret--;
            Changed();
        }

        void DeleteForward()
        {
            if (DeleteSelection()) { Changed(); return; }
            if (v.Caret >= v.Text.Length) return;
            v.Text = v.Text.Remove(v.Caret, 1);
            Changed();
        }

        void DeleteWordBack()
        {
            if (DeleteSelection()) { Changed(); return; }
            int i = WordLeft(v.Caret);
            v.Text = v.Text.Remove(i, v.Caret - i);
            v.Caret = i;
            Changed();
        }

        void DeleteWordForward()
        {
            if (DeleteSelection()) { Changed(); return; }
            int i = WordRight(v.Caret);
            v.Text = v.Text.Remove(v.Caret, i - v.Caret);
            Changed();
        }

        int WordLeft(int i)
        {
            while (i > 0 && v.Text[i - 1] == ' ') i--;
            while (i > 0 && v.Text[i - 1] != ' ') i--;
            return i;
        }

        int WordRight(int i)
        {
            int n = v.Text.Length;
            while (i < n && v.Text[i] != ' ') i++;
            while (i < n && v.Text[i] == ' ') i++;
            return i;
        }

        void Paste()
        {
            try
            {
                if (!Clipboard.ContainsText()) return;
                string t = Clipboard.GetText().Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
                if (t.Length > 0) Insert(t);
            }
            catch { }
        }

        void CopyText(bool cut)
        {
            if (!v.HasSel) return;
            try { Clipboard.SetText(SelectedText); } catch { }
            if (cut && DeleteSelection()) Changed();
        }

        /// <summary>Move o cursor; com extend (Shift) aumenta/diminui a seleção.</summary>
        void CaretTo(int pos, bool extend = false)
        {
            pos = Math.Max(0, Math.Min(v.Text.Length, pos));
            if (extend) { if (v.SelAnchor < 0) v.SelAnchor = v.Caret; }
            else v.SelAnchor = -1;
            v.Caret = pos;
            if (v.SelAnchor == v.Caret) v.SelAnchor = -1;
            v.CaretOn = true;
            Redraw();
        }

        void CaretLeft(bool word, bool extend)
        {
            if (v.HasSel && !extend) { CaretTo(v.SelStart); return; }
            CaretTo(word ? WordLeft(v.Caret) : v.Caret - 1, extend);
        }

        void CaretRight(bool word, bool extend)
        {
            if (v.HasSel && !extend) { CaretTo(v.SelEnd); return; }
            CaretTo(word ? WordRight(v.Caret) : v.Caret + 1, extend);
        }

        void SelectWordAt(int i)
        {
            int n = v.Text.Length;
            if (n == 0) return;
            i = Math.Max(0, Math.Min(n, i));
            int a = i, b = i;
            if (a < n && v.Text[a] == ' ' && (a == 0 || v.Text[a - 1] == ' ')) { while (b < n && v.Text[b] == ' ') b++; while (a > 0 && v.Text[a - 1] == ' ') a--; }
            else { while (a > 0 && v.Text[a - 1] != ' ') a--; while (b < n && v.Text[b] != ' ') b++; }
            v.SelAnchor = a; v.Caret = b;
            if (a == b) v.SelAnchor = -1;
            Redraw();
        }

        // ---------------- ações ----------------

        void MoveSel(int d)
        {
            if (v.Items.Count == 0) return;
            v.Sel = Math.Max(0, Math.Min(v.Items.Count - 1, v.Sel + d));
            v.EnsureVisible();
            Redraw();
        }

        void SetFilter(int f)
        {
            v.Filter = f;
            core.St.LastFilter = f;
            if (v.Text.Trim().Length == 0) ShowRecent(); else RunSearch();
            Redraw();
        }

        ResultItem Selected { get { return v.Sel >= 0 && v.Sel < v.Items.Count ? v.Items[v.Sel] : null; } }

        void OpenItem(ResultItem it, bool inFolder)
        {
            if (it == null) return;
            try
            {
                bool exists = it.IsDir ? Directory.Exists(it.Path) : File.Exists(it.Path);
                if (!exists)
                {
                    core.Svc.Live.OnDeleted(it.Path);
                    core.Hist.Forget(it.Path);
                    Flash("Esse item não existe mais (foi movido ou apagado).");
                    RunSearch();
                    return;
                }
                if (inFolder) Process.Start("explorer.exe", "/select,\"" + it.Path + "\"");
                else
                {
                    var psi = new ProcessStartInfo(it.Path) { UseShellExecute = true };
                    try { psi.WorkingDirectory = Path.GetDirectoryName(it.Path); } catch { }
                    Process.Start(psi);
                }
                core.Hist.Touch(it.Path);
                HidePanel();
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                Flash("Não consegui abrir: " + ex.Message);
            }
        }

        void CopyFile(ResultItem it)
        {
            if (it == null) return;
            try
            {
                var col = new StringCollection { it.Path };
                Clipboard.SetFileDropList(col);
                Flash("Arquivo copiado. Cole com Ctrl+V no WhatsApp, e-mail ou numa pasta.");
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        void CopyPath(ResultItem it)
        {
            if (it == null) return;
            try { Clipboard.SetText(it.Path); Flash("Caminho copiado."); } catch { }
        }

        void StartDrag(int row)
        {
            if (row < 0 || row >= v.Items.Count) return;
            var it = v.Items[row];
            pressedRow = -1;
            dragOut = true;
            try
            {
                var data = new DataObject();
                data.SetData(DataFormats.FileDrop, new[] { it.Path });
                data.SetData(DataFormats.UnicodeText, it.Path);
                var r = DoDragDrop(data, DragDropEffects.Copy | DragDropEffects.Link);
                if (r != DragDropEffects.None) core.Hist.Touch(it.Path);
            }
            catch (Exception ex) { Log.Error(ex); }
            finally { dragOut = false; }
            if (Native.IsWindows && Native.GetForegroundWindow() != Handle) HidePanel();
        }

        // ---------------- onde procurar ----------------

        void UpdateScopeLabel()
        {
            string s = core.St.Scope;
            v.ScopeIsFolder = !string.IsNullOrEmpty(s);
            if (!v.ScopeIsFolder) { v.ScopeLabel = "PC inteiro"; return; }
            string name = Path.GetFileName(s.TrimEnd('\\'));
            v.ScopeLabel = string.IsNullOrEmpty(name) ? "Disco " + s.TrimEnd('\\') : name;
        }

        public void SetScope(string path)
        {
            core.St.Scope = path ?? "";
            core.St.RememberScope(path);
            core.St.Save();
            UpdateScopeLabel();
            bool known = core.St.ExtraRoots.Any(x => string.Equals(x.TrimEnd('\\'), (path ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(path) && !known && core.Svc.Current != null && Searcher.FindScope(core.Svc.Current, path) < 0)
            {
                core.Svc.AddExtraRoot(path);
                Flash("Lendo a pasta escolhida…");
            }
            if (open) { if (v.Text.Trim().Length == 0) ShowRecent(); else RunSearch(); Redraw(); }
        }

        public void PickFolder()
        {
            modal++;
            string initial = !string.IsNullOrEmpty(core.St.Scope) ? core.St.Scope : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string path = null;
            try { path = FolderPicker.Pick(open ? this : null, "Escolha a pasta onde o Achei vai procurar", initial); }
            finally { modal--; }
            if (open) { Activate(); Native.ForceForeground(Handle); }
            if (path != null) SetScope(path);
        }

        public void FillScopeMenu(ToolStripItemCollection items)
        {
            items.Clear();
            string cur = core.St.Scope;
            items.Add(DarkMenu.Item("PC inteiro", () => SetScope(""), string.IsNullOrEmpty(cur)));
            if (core.St.RecentScopes.Count > 0)
            {
                items.Add(new ToolStripSeparator());
                foreach (var p in core.St.RecentScopes.ToList())
                {
                    string path = p;
                    string label = Path.GetFileName(path.TrimEnd('\\'));
                    if (string.IsNullOrEmpty(label)) label = path;
                    var it = DarkMenu.Item(label, () => SetScope(path), string.Equals(cur, path, StringComparison.OrdinalIgnoreCase));
                    it.ToolTipText = path;
                    items.Add(it);
                }
            }
            items.Add(new ToolStripSeparator());
            items.Add(DarkMenu.Item("Escolher pasta…", PickFolder));
        }

        Point LogicalToScreen(float lx, float ly)
        {
            return new Point(baseX + (int)((lx + SearchView.M) * scale), baseY + curOffset + (int)((ly + SearchView.M) * scale));
        }

        void ShowMenu(ContextMenuStrip m, Point screen)
        {
            modal++;
            m.Closed += (s, e) =>
            {
                modal--;
                BeginInvoke((Action)(() =>
                {
                    if (modal == 0 && open && Native.IsWindows && Native.GetForegroundWindow() != Handle && !ContainsFocus) HidePanel();
                    m.Dispose();
                }));
            };
            m.Show(screen);
        }

        void ShowScopeMenu()
        {
            var m = DarkMenu.Create();
            FillScopeMenu(m.Items);
            ShowMenu(m, LogicalToScreen(v.ScopeRect.X, v.ScopeRect.Bottom + 4));
        }

        void ShowRowMenu(ResultItem it, Point screen)
        {
            var m = DarkMenu.Create();
            m.Items.Add(DarkMenu.Item("Abrir", () => OpenItem(it, false), false, true));
            m.Items.Add(DarkMenu.Item("Mostrar na pasta", () => OpenItem(it, true)));
            m.Items.Add(new ToolStripSeparator());
            if (!it.IsDir) m.Items.Add(DarkMenu.Item("Copiar arquivo (para colar no WhatsApp/e-mail)", () => CopyFile(it)));
            m.Items.Add(DarkMenu.Item("Copiar caminho", () => CopyPath(it)));
            History.Item h;
            if (core.Hist.TryGet(it.Path, out h))
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add(DarkMenu.Item("Tirar dos recentes", () => { core.Hist.Forget(it.Path); if (v.ShowingRecent) ShowRecent(); else RunSearch(); Redraw(); }));
            }
            ShowMenu(m, screen);
        }

        // ---------------- teclado ----------------

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            int n = Filters.Names.Length;
            switch (keyData)
            {
                case Keys.Down: MoveSel(1); return true;
                case Keys.Up: MoveSel(-1); return true;
                case Keys.PageDown: MoveSel(SearchView.VisibleRows); return true;
                case Keys.PageUp: MoveSel(-SearchView.VisibleRows); return true;
                case Keys.Enter: OpenItem(Selected, false); return true;
                case Keys.Control | Keys.Enter:
                case Keys.Shift | Keys.Enter:
                case Keys.Alt | Keys.Enter:
                case Keys.Control | Keys.O: OpenItem(Selected, true); return true;
                case Keys.Escape:
                    if (v.Text.Length > 0) SetText(""); else HidePanel();
                    return true;
                case Keys.Tab: SetFilter((v.Filter + 1) % n); return true;
                case Keys.Shift | Keys.Tab: SetFilter((v.Filter + n - 1) % n); return true;
                case Keys.Left: CaretLeft(false, false); return true;
                case Keys.Right: CaretRight(false, false); return true;
                case Keys.Control | Keys.Left: CaretLeft(true, false); return true;
                case Keys.Control | Keys.Right: CaretRight(true, false); return true;
                case Keys.Shift | Keys.Left: CaretLeft(false, true); return true;
                case Keys.Shift | Keys.Right: CaretRight(false, true); return true;
                case Keys.Control | Keys.Shift | Keys.Left: CaretLeft(true, true); return true;
                case Keys.Control | Keys.Shift | Keys.Right: CaretRight(true, true); return true;
                case Keys.Home: CaretTo(0); return true;
                case Keys.End: CaretTo(v.Text.Length); return true;
                case Keys.Shift | Keys.Home: CaretTo(0, true); return true;
                case Keys.Shift | Keys.End: CaretTo(v.Text.Length, true); return true;
                case Keys.Back: Backspace(); return true;
                case Keys.Control | Keys.Back: DeleteWordBack(); return true;
                case Keys.Delete: DeleteForward(); return true;
                case Keys.Control | Keys.Delete: DeleteWordForward(); return true;
                case Keys.Control | Keys.A: v.SelAll = true; v.CaretOn = true; Redraw(); return true;
                case Keys.Control | Keys.V:
                case Keys.Shift | Keys.Insert: Paste(); return true;
                case Keys.Control | Keys.X: CopyText(true); return true;
                case Keys.Control | Keys.C:
                    if (v.HasSel) CopyText(false);   // texto selecionado → copia o texto
                    else CopyFile(Selected);         // nada selecionado → copia o arquivo da lista
                    return true;
                case Keys.Control | Keys.Shift | Keys.C: CopyPath(Selected); return true;
                case Keys.F5: core.Svc.Rescan(); Flash("Atualizando o índice…"); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (e.KeyChar >= ' ' && e.KeyChar != (char)127) { Insert(e.KeyChar.ToString()); e.Handled = true; }
            base.OnKeyPress(e);
        }

        // ---------------- mouse ----------------

        PointF L(MouseEventArgs e) { return new PointF(e.X / scale - SearchView.M, e.Y / scale - SearchView.M); }

        bool selectingText;
        DateTime lastDoubleClick;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (selectingText && e.Button == MouseButtons.Left)
            {
                int idx = v.IndexAtX(L(e).X);
                if (idx != v.Caret) { v.Caret = idx; Redraw(); }
                Cursor = Cursors.IBeam;
                return;
            }
            if (pressedRow >= 0 && e.Button == MouseButtons.Left && !dragOut)
            {
                int dx = e.X - pressPt.X, dy = e.Y - pressPt.Y;
                if (dx * dx + dy * dy > 36 * scale * scale) { StartDrag(pressedRow); return; }
            }
            var p = L(e);
            int h = v.RowAt(p), c = v.ChipAt(p);
            bool sc = v.ScopeRect.Contains(p);
            if (h != v.Hover || c != v.HoverChip || sc != v.HoverScope)
            {
                v.Hover = h; v.HoverChip = c; v.HoverScope = sc;
                Redraw();
            }
            Cursor = (h >= 0 || c >= 0 || sc) ? Cursors.Hand : (v.InputRect.Contains(p) ? Cursors.IBeam : Cursors.Default);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (v.Hover != -1 || v.HoverChip != -1 || v.HoverScope)
            {
                v.Hover = -1; v.HoverChip = -1; v.HoverScope = false;
                Redraw();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            var p = L(e);
            int r = v.RowAt(p);
            if (e.Button == MouseButtons.Left)
            {
                if (r >= 0) { v.Sel = r; pressedRow = r; pressPt = e.Location; Redraw(); return; }
                int c = v.ChipAt(p);
                if (c >= 0) { SetFilter(c); return; }
                if (v.ScopeRect.Contains(p)) { ShowScopeMenu(); return; }
                if (v.InputRect.Contains(p))
                {
                    int idx = v.IndexAtX(p.X);
                    if (e.Clicks >= 2) { SelectWordAt(idx); lastDoubleClick = DateTime.Now; return; }
                    if ((DateTime.Now - lastDoubleClick).TotalMilliseconds < SystemInformation.DoubleClickTime)
                    { v.SelAll = true; Redraw(); lastDoubleClick = DateTime.MinValue; return; } // clique triplo = tudo
                    if ((ModifierKeys & Keys.Shift) != 0) { CaretTo(idx, true); return; }
                    v.SelAnchor = idx; v.Caret = idx; v.CaretOn = true;
                    selectingText = true;
                    Capture = true;
                    Redraw();
                }
            }
            else if (e.Button == MouseButtons.Right && r >= 0)
            {
                v.Sel = r;
                Redraw();
                ShowRowMenu(v.Items[r], Cursor.Position);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            pressedRow = -1;
            if (selectingText)
            {
                selectingText = false;
                Capture = false;
                if (v.SelAnchor == v.Caret) v.SelAnchor = -1;
                Redraw();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;
            int r = v.RowAt(L(e));
            if (r >= 0) OpenItem(v.Items[r], false);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (v.Items.Count <= SearchView.VisibleRows) return;
            v.Scroll -= Math.Sign(e.Delta) * 3;
            v.ClampScroll();
            v.Hover = v.RowAt(L(e));
            Redraw();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                RemoveHook();
                debounce.Dispose(); anim.Dispose(); statusTimer.Dispose(); outside.Dispose();
                if (baseLayer != null) baseLayer.Dispose();
                v.Dispose();
                if (canvas != null) canvas.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
