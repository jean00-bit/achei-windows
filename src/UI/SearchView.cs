using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;

namespace Achei
{
    /// <summary>Paleta do tema Omarchy "Matte Black" (themes/matte-black/colors.toml).</summary>
    static class Theme
    {
        public static readonly Color Bg = Hex(0x121212), BgDark = Hex(0x0d0d0d), BgLight = Hex(0x1e1e1e);
        public static readonly Color Selection = Hex(0x2a2a2a), Muted = Hex(0x333333);
        public static readonly Color Fg = Hex(0xeaeaea), FgDim = Hex(0xbebebe), FgMuted = Hex(0x8a8a8d), FgFaint = Hex(0x555555);
        public static readonly Color Accent = Hex(0xe68e0d), AccentBright = Hex(0xf59e0b), Yellow = Hex(0xFFC107), Red = Hex(0xD35F5F);
        public static readonly Color SelBg = Mix(Bg, Accent, 0.15f);

        static Color Hex(int v) { return Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255); }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb(255, (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        static string mono;
        /// <summary>Fonte monoespaçada como no Omarchy (JetBrains Mono se tiver; senão Cascadia; senão Consolas).</summary>
        public static string Mono
        {
            get
            {
                if (mono != null) return mono;
                string[] pref = { "JetBrainsMono Nerd Font", "JetBrains Mono", "Cascadia Mono", "Cascadia Code", "Consolas", "DejaVu Sans Mono" };
                try
                {
                    using (var fc = new InstalledFontCollection())
                    {
                        var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var f in fc.Families) have.Add(f.Name);
                        foreach (var p in pref) if (have.Contains(p)) return mono = p;
                    }
                }
                catch { }
                return mono = "Consolas";
            }
        }
    }

    /// <summary>
    /// Estado e desenho da janela de busca. Tudo em unidades lógicas (100%);
    /// quem chama aplica a escala do monitor. O fundo fixo é desenhado uma vez (RenderBase)
    /// e só o conteúdo é redesenhado a cada mudança (RenderContent).
    /// </summary>
    sealed class SearchView : IDisposable
    {
        public const float W = 660, H = 608, M = 16, RowH = 56, ListTop = 118, FooterH = 38;
        public static int VisibleRows { get { return (int)((H - FooterH - ListTop - 4) / RowH); } }

        // estado
        public string Text = "";
        public int Caret;
        public bool CaretOn = true;
        public int SelAnchor = -1;          // início da seleção (-1 = nada selecionado); o fim é o Caret
        public float InputShift;            // quanto o texto rolou para a esquerda (texto longo)
        public bool HasSel { get { return SelAnchor >= 0 && SelAnchor != Caret; } }
        public int SelStart { get { return Math.Min(SelAnchor, Caret); } }
        public int SelEnd { get { return Math.Max(SelAnchor, Caret); } }
        public bool SelAll
        {
            get { return HasSel && SelStart == 0 && SelEnd == Text.Length; }
            set { if (value && Text.Length > 0) { SelAnchor = 0; Caret = Text.Length; } else SelAnchor = -1; }
        }

        Graphics measureG;
        /// <summary>Posição do cursor (índice no texto) mais perto de um ponto X lógico.</summary>
        public int IndexAtX(float lx)
        {
            if (string.IsNullOrEmpty(Text)) return 0;
            if (measureG == null) { measureG = Graphics.FromImage(new Bitmap(1, 1)); measureG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; }
            float target = lx - InputRect.X + InputShift;
            if (target <= 0) return 0;
            float prev = 0;
            for (int i = 1; i <= Text.Length; i++)
            {
                float w = Measure(measureG, Text.Substring(0, i), fInput);
                if (w >= target) return (target - prev) < (w - target) ? i - 1 : i;
                prev = w;
            }
            return Text.Length;
        }
        public int Filter;
        public string ScopeLabel = "PC inteiro";
        public bool ScopeIsFolder;
        public List<ResultItem> Items = new List<ResultItem>();
        public int Sel, Scroll, Hover = -1, HoverChip = -1;
        public bool HoverScope, ShowingRecent, Searching;
        public string Status = "", Notice, NoticeSub;
        public Func<ResultItem, int, Image> IconProvider;

        // áreas clicáveis (lógicas)
        public readonly RectangleF[] ChipRects = new RectangleF[Filters.Names.Length];
        public RectangleF ScopeRect, InputRect;

        readonly Font fInput, fName, fNameBold, fSmall, fChip, fFoot, fBig, fTag;
        readonly StringFormat sf;
        readonly SolidBrush bFg, bDim, bMuted, bFaint, bAccent;
        static readonly CultureInfo PtBr = new CultureInfo("pt-BR");

        public SearchView()
        {
            string mono = Theme.Mono;
            fInput = new Font(mono, 18f, FontStyle.Regular, GraphicsUnit.Pixel);
            fName = new Font(mono, 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            fNameBold = new Font(mono, 13.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            fSmall = new Font(mono, 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            fChip = new Font(mono, 12f, FontStyle.Regular, GraphicsUnit.Pixel);
            fFoot = new Font(mono, 11f, FontStyle.Regular, GraphicsUnit.Pixel);
            fBig = new Font(mono, 17f, FontStyle.Regular, GraphicsUnit.Pixel);
            fTag = new Font(mono, 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            sf = (StringFormat)StringFormat.GenericTypographic.Clone();
            sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
            bFg = new SolidBrush(Theme.Fg); bDim = new SolidBrush(Theme.FgDim); bMuted = new SolidBrush(Theme.FgMuted);
            bFaint = new SolidBrush(Theme.FgFaint); bAccent = new SolidBrush(Theme.Accent);
        }

        public void Dispose()
        {
            foreach (var f in new[] { fInput, fName, fNameBold, fSmall, fChip, fFoot, fBig, fTag }) f.Dispose();
            foreach (var b in new[] { bFg, bDim, bMuted, bFaint, bAccent }) b.Dispose();
            sf.Dispose();
            if (measureG != null) measureG.Dispose();
        }

        float Measure(Graphics g, string s, Font f)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return g.MeasureString(s, f, PointF.Empty, sf).Width;
        }

        string Fit(Graphics g, string s, Font f, float max, bool fromLeft)
        {
            if (Measure(g, s, f) <= max) return s;
            int lo = 0, hi = s.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                string t = fromLeft ? "…" + s.Substring(s.Length - mid) : s.Substring(0, mid) + "…";
                if (Measure(g, t, f) <= max) lo = mid; else hi = mid - 1;
            }
            return fromLeft ? "…" + s.Substring(s.Length - lo) : s.Substring(0, lo) + "…";
        }

        static void Fast(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingQuality = CompositingQuality.HighSpeed;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        }

        // ---------------- desenho ----------------

        /// <summary>Tudo (usado nas prévias).</summary>
        public void Render(Graphics g) { RenderBase(g); RenderContent(g); }

        /// <summary>Parte fixa: sombra, fundo preto fosco, bordas, divisórias, faixa do rodapé.</summary>
        public void RenderBase(Graphics g)
        {
            Gfx.Quality(g);
            var gs = g.Save();
            g.TranslateTransform(M, M);
            Gfx.Shadow(g, new RectangleF(0, 0, W, H), 2, M - 2, 4, 130);
            g.SmoothingMode = SmoothingMode.None;
            using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, 0, 0, W, H);
            using (var b = new SolidBrush(Theme.BgDark)) g.FillRectangle(b, 0, H - FooterH, W, FooterH);
            using (var pen = new Pen(Theme.Selection, 1f))
            {
                g.DrawLine(pen, 0, 66, W, 66);
                g.DrawLine(pen, 0, H - FooterH, W, H - FooterH);
            }
            // borda da janela ativa, como no Hyprland do Omarchy
            // sempre 1 pixel real do monitor, em qualquer escala do Windows (100%, 125%, 150%...)
            var c = new[] { new PointF(0, 0), new PointF(W, H) };
            using (var mx = g.Transform) mx.TransformPoints(c);
            int x0 = (int)Math.Round(c[0].X), y0 = (int)Math.Round(c[0].Y), x1 = (int)Math.Round(c[1].X), y1 = (int)Math.Round(c[1].Y);
            g.ResetTransform();
            using (var b = new SolidBrush(Theme.Accent))
            {
                g.FillRectangle(b, x0, y0, x1 - x0, 1);
                g.FillRectangle(b, x0, y1 - 1, x1 - x0, 1);
                g.FillRectangle(b, x0, y0, 1, y1 - y0);
                g.FillRectangle(b, x1 - 1, y0, 1, y1 - y0);
            }
            g.Restore(gs);
        }

        /// <summary>Parte que muda: texto, filtros, resultados, rodapé.</summary>
        public void RenderContent(Graphics g)
        {
            Fast(g);
            var gs = g.Save();
            g.TranslateTransform(M, M);
            g.SetClip(new RectangleF(2, 2, W - 4, H - 4));
            DrawHeader(g);
            DrawChips(g);
            DrawList(g);
            DrawFooter(g);
            g.Restore(gs);
        }

        void DrawHeader(Graphics g)
        {
            Gfx.SmallMagnifier(g, 22, 23, 19, Theme.Accent);

            // onde procurar (direita)
            string scopeText = Fit(g, ScopeLabel, fChip, 160, false);
            float sw = Measure(g, scopeText, fChip) + 60;
            ScopeRect = new RectangleF(W - 16 - sw, 18, sw, 30);
            using (var b = new SolidBrush(HoverScope ? Theme.BgLight : Theme.Bg)) g.FillRectangle(b, ScopeRect);
            using (var pen = new Pen(HoverScope ? Theme.Accent : Theme.Muted, 1f)) g.DrawRectangle(pen, ScopeRect.X, ScopeRect.Y, ScopeRect.Width, ScopeRect.Height);
            DrawScopeGlyph(g, ScopeRect.X + 11, ScopeRect.Y + 8, ScopeIsFolder);
            g.DrawString(scopeText, fChip, HoverScope ? bFg : bDim, ScopeRect.X + 32, ScopeRect.Y + 8, sf);
            using (var pen = new Pen(Theme.FgMuted, 1.4f))
            {
                float ax = ScopeRect.Right - 14, ay = ScopeRect.Y + 13;
                g.DrawLines(pen, new[] { new PointF(ax - 3.5f, ay), new PointF(ax, ay + 3.5f), new PointF(ax + 3.5f, ay) });
            }

            // campo de texto
            InputRect = new RectangleF(52, 14, ScopeRect.X - 52 - 14, 40);
            var clip = g.Clip;
            g.SetClip(InputRect, CombineMode.Intersect);
            float ty = InputRect.Y + 9;
            if (string.IsNullOrEmpty(Text))
            {
                if (CaretOn) DrawCaret(g, InputRect.X, ty);
                g.DrawString("procurar arquivos e pastas…", fInput, bFaint, InputRect.X + 6, ty, sf);
            }
            else
            {
                float cx = Measure(g, Text.Substring(0, Math.Min(Caret, Text.Length)), fInput);
                float shift = Math.Max(0, cx - (InputRect.Width - 6));
                InputShift = shift;
                if (HasSel)
                {
                    float x1 = Measure(g, Text.Substring(0, SelStart), fInput), x2 = Measure(g, Text.Substring(0, SelEnd), fInput);
                    using (var b = new SolidBrush(Theme.Mix(Theme.Bg, Theme.Accent, 0.35f)))
                        g.FillRectangle(b, InputRect.X + x1 - shift, ty - 3, x2 - x1, 26);
                }
                g.DrawString(Text, fInput, bFg, InputRect.X - shift, ty, sf);
                if (CaretOn) DrawCaret(g, InputRect.X + cx - shift, ty);
            }
            g.Clip = clip;
        }

        void DrawCaret(Graphics g, float x, float ty)
        {
            g.FillRectangle(bAccent, x + 0.5f, ty - 1, 2f, 23);
        }

        static void DrawScopeGlyph(Graphics g, float x, float y, bool folder)
        {
            using (var pen = new Pen(Theme.Accent, 1.3f))
            {
                if (folder)
                {
                    using (var p = new GraphicsPath())
                    {
                        p.AddLines(new[] { new PointF(x, y + 2), new PointF(x + 5, y + 2), new PointF(x + 7, y + 4), new PointF(x + 14, y + 4),
                                           new PointF(x + 14, y + 13), new PointF(x, y + 13) });
                        p.CloseFigure();
                        g.DrawPath(pen, p);
                    }
                }
                else
                {
                    g.DrawRectangle(pen, x, y + 1, 14, 9.5f);
                    g.DrawLine(pen, x + 7, y + 10.5f, x + 7, y + 13.5f);
                    g.DrawLine(pen, x + 3.5f, y + 13.8f, x + 10.5f, y + 13.8f);
                }
            }
        }

        void DrawChips(Graphics g)
        {
            float x = 16, y = 78, h = 28;
            for (int i = 0; i < Filters.Names.Length; i++)
            {
                string t = Filters.Names[i].ToLowerInvariant();
                float w = Measure(g, t, fChip) + 22;
                var r = new RectangleF(x, y, w, h);
                ChipRects[i] = r;
                bool sel = i == Filter, hov = i == HoverChip;
                if (sel)
                {
                    using (var b = new SolidBrush(Theme.SelBg)) g.FillRectangle(b, r);
                    using (var pen = new Pen(Theme.Accent, 1f)) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                }
                else
                {
                    if (hov) using (var b = new SolidBrush(Theme.BgLight)) g.FillRectangle(b, r);
                    using (var pen = new Pen(hov ? Theme.FgFaint : Theme.Selection, 1f)) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                }
                g.DrawString(t, fChip, sel ? bAccent : (hov ? bFg : bMuted), x + 11, y + 7, sf);
                x += w + 6;
            }

            string right = null;
            if (ShowingRecent) right = Items.Count > 0 ? "recentes" : null;
            else if (!string.IsNullOrEmpty(Text) && Items.Count > 0)
                right = Items.Count >= 150 ? "150+" : Items.Count.ToString(PtBr);
            if (right != null)
            {
                float w = Measure(g, right, fFoot);
                g.DrawString(right, fFoot, bFaint, W - 18 - w, y + 8, sf);
            }
        }

        void DrawList(Graphics g)
        {
            int vis = VisibleRows;
            if (Items.Count == 0) { DrawEmpty(g); return; }
            if (Sel >= Items.Count) Sel = Items.Count - 1;
            for (int row = 0; row < vis; row++)
            {
                int i = Scroll + row;
                if (i >= Items.Count) break;
                DrawRow(g, Items[i], i, ListTop + row * RowH);
            }
            if (Items.Count > vis)
            {
                float trackH = vis * RowH - 8, trackY = ListTop + 4;
                float thumbH = Math.Max(28, trackH * vis / Items.Count);
                float thumbY = trackY + (trackH - thumbH) * Scroll / Math.Max(1, Items.Count - vis);
                using (var b = new SolidBrush(Theme.Muted)) g.FillRectangle(b, W - 7, thumbY, 3, thumbH);
            }
        }

        void DrawRow(Graphics g, ResultItem it, int i, float y)
        {
            var rr = new RectangleF(8, y + 2, W - 20, RowH - 4);
            bool sel = i == Sel, hov = i == Hover;
            if (sel)
            {
                using (var b = new SolidBrush(Theme.SelBg)) g.FillRectangle(b, rr);
                g.FillRectangle(bAccent, rr.X, rr.Y, 3, rr.Height);
            }
            else if (hov) using (var b = new SolidBrush(Theme.BgLight)) g.FillRectangle(b, rr);

            // ícone real do arquivo (o mesmo do Windows Explorer)
            var ir = new RectangleF(24, y + (RowH - 32) / 2, 32, 32);
            Image icon = IconProvider != null ? IconProvider(it, 32) : null;
            if (icon != null) g.DrawImage(icon, ir);
            else Gfx.GenericIcon(g, ir, it.IsDir, it.Ext);

            // data + etiqueta
            string date = FormatDate(it.Modified);
            float dw = Measure(g, date, fSmall);
            g.DrawString(date, fSmall, sel ? bMuted : bFaint, rr.Right - 12 - dw, y + 11, sf);
            string tag = it.Fuzzy ? "~parecido" : (it.Recent ? "já aberto" : (it.IsDir ? "pasta" : null));
            if (tag != null)
            {
                float tw = Measure(g, tag, fTag);
                g.DrawString(tag, fTag, it.Fuzzy ? bAccent : bFaint, rr.Right - 12 - tw, y + 31, sf);
            }

            // textos cortados uma vez só (cache no próprio item)
            float nx = 68, maxW = rr.Right - 12 - 96 - 10 - nx;
            if (it.DName == null)
            {
                it.DName = Fit(g, it.Name, fName, maxW, false);
                it.DKeep = it.DName.EndsWith("…") && it.DName.Length - 1 < it.Name.Length ? it.DName.Length - 1 : it.Name.Length;
                it.DPath = Fit(g, FriendlyDir(it.Path), fSmall, rr.Right - 12 - 84 - nx, true);
            }

            string name = it.Name;
            int keep = it.DKeep;
            float x = nx, ny = y + 9;
            int pos = 0;
            var marks = it.Marks ?? new List<int>();
            var bText = sel ? bFg : bDim;
            for (int k = 0; k + 1 < marks.Count && pos < keep; k += 2)
            {
                int ms = Math.Min(marks[k], keep), me = Math.Min(marks[k] + marks[k + 1], keep);
                if (ms > pos) { string s = name.Substring(pos, ms - pos); g.DrawString(s, fName, bText, x, ny, sf); x += Measure(g, s, fName); }
                if (me > ms) { string s = name.Substring(ms, me - ms); g.DrawString(s, fNameBold, bAccent, x, ny, sf); x += Measure(g, s, fNameBold); }
                pos = Math.Max(pos, me);
            }
            if (pos < keep) { string s = name.Substring(pos, keep - pos); g.DrawString(s, fName, bText, x, ny, sf); x += Measure(g, s, fName); }
            if (keep < name.Length) g.DrawString("…", fName, bText, x, ny, sf);

            g.DrawString(it.DPath, fSmall, bMuted, nx, y + 31, sf);
        }

        void DrawEmpty(Graphics g)
        {
            float cy = ListTop + 64;
            string title, sub;
            string[] tips = null;
            if (Notice != null) { title = Notice; sub = NoticeSub; }
            else if (string.IsNullOrEmpty(Text))
            {
                title = "o que você procura?";
                sub = "digite parte do nome — os resultados aparecem na hora";
                tips = new[]
                {
                    "sem acento e fora de ordem:  joao apolice",
                    "só um tipo:  .pdf  ou os filtros (tab troca)",
                    "arraste um resultado para o whatsapp ou e-mail",
                    "ctrl+alt+espaço abre o achei de qualquer lugar"
                };
            }
            else if (Searching) { title = "procurando…"; sub = null; }
            else
            {
                title = "nada encontrado";
                sub = ScopeIsFolder ? "confira a escrita ou troque para “PC inteiro” lá em cima" : "confira a escrita ou tente outra palavra";
            }
            float tw = Measure(g, title, fBig);
            g.DrawString(title, fBig, bFg, (W - tw) / 2, cy, sf);
            if (sub != null)
            {
                string s2 = Fit(g, sub, fSmall, W - 60, false);
                float sw = Measure(g, s2, fSmall);
                g.DrawString(s2, fSmall, bMuted, (W - sw) / 2, cy + 34, sf);
            }
            if (tips != null)
            {
                float ty = cy + 92, bx = 140;
                foreach (var t in tips)
                {
                    g.DrawString("›", fSmall, bAccent, bx - 16, ty, sf);
                    g.DrawString(t, fSmall, bMuted, bx, ty, sf);
                    ty += 26;
                }
            }
        }

        void DrawFooter(Graphics g)
        {
            float y = H - FooterH;
            g.DrawString(Fit(g, Status ?? "", fFoot, 250, false), fFoot, bFaint, 18, y + 13, sf);
            string[] hints = { "enter", "abrir", "ctrl+enter", "pasta", "esc", "fechar" };
            float x = W - 18;
            for (int i = hints.Length - 2; i >= 0; i -= 2)
            {
                float lw = Measure(g, hints[i + 1], fFoot);
                x -= lw;
                g.DrawString(hints[i + 1], fFoot, bFaint, x, y + 13, sf);
                float kw = Measure(g, hints[i], fFoot);
                x -= 6 + kw;
                g.DrawString(hints[i], fFoot, bAccent, x, y + 13, sf);
                x -= 18;
            }
        }

        // ---------------- textos ----------------

        public static string FormatDate(DateTime d)
        {
            if (d == DateTime.MinValue || d.Year < 1990) return "";
            var today = DateTime.Today;
            if (d.Date == today) return "hoje " + d.ToString("HH:mm", PtBr);
            if (d.Date == today.AddDays(-1)) return "ontem " + d.ToString("HH:mm", PtBr);
            if ((today - d.Date).TotalDays < 6 && d < today) return PtBr.DateTimeFormat.GetDayName(d.DayOfWeek).Split('-')[0];
            return d.ToString("dd/MM/yyyy", PtBr);
        }

        static List<KeyValuePair<string, string>> known;

        /// <summary>Caminho da pasta com nomes amigáveis: "Documentos › Clientes › João".</summary>
        public static string FriendlyDir(string path)
        {
            string dir;
            try { dir = Path.GetDirectoryName(path); } catch { dir = null; }
            if (string.IsNullOrEmpty(dir)) return path;
            if (known == null)
            {
                var k = new List<KeyValuePair<string, string>>();
                Action<string, string> add = (p, label) => { if (!string.IsNullOrEmpty(p)) k.Add(new KeyValuePair<string, string>(p.TrimEnd('\\', '/'), label)); };
                try
                {
                    string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Área de Trabalho");
                    add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Documentos");
                    add(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Imagens");
                    add(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Vídeos");
                    add(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Músicas");
                    if (!string.IsNullOrEmpty(up)) add(Path.Combine(up, "Downloads"), "Downloads");
                    add(Environment.GetEnvironmentVariable("OneDriveCommercial"), "OneDrive");
                    add(Environment.GetEnvironmentVariable("OneDrive"), "OneDrive");
                    if (!string.IsNullOrEmpty(up)) add(up, Path.GetFileName(up.TrimEnd('\\', '/')));
                }
                catch { }
                k.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
                known = k;
            }
            foreach (var kv in known)
            {
                if (dir.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)) { dir = kv.Value; break; }
                if (dir.StartsWith(kv.Key + "\\", StringComparison.OrdinalIgnoreCase) || dir.StartsWith(kv.Key + "/", StringComparison.Ordinal))
                {
                    dir = kv.Value + dir.Substring(kv.Key.Length);
                    break;
                }
            }
            return dir.Replace("\\", " › ").Replace("/", " › ").Trim().TrimStart('›').Trim();
        }

        // ---------------- toque/mouse ----------------

        public int RowAt(PointF p)
        {
            if (p.X < 8 || p.X > W - 8 || p.Y < ListTop || p.Y >= ListTop + VisibleRows * RowH) return -1;
            int i = Scroll + (int)((p.Y - ListTop) / RowH);
            return i < Items.Count ? i : -1;
        }

        public int ChipAt(PointF p)
        {
            for (int i = 0; i < ChipRects.Length; i++) if (ChipRects[i].Contains(p)) return i;
            return -1;
        }

        public void EnsureVisible()
        {
            int vis = VisibleRows;
            if (Sel < Scroll) Scroll = Sel;
            if (Sel >= Scroll + vis) Scroll = Sel - vis + 1;
            ClampScroll();
        }

        public void ClampScroll()
        {
            int max = Math.Max(0, Items.Count - VisibleRows);
            if (Scroll > max) Scroll = max;
            if (Scroll < 0) Scroll = 0;
        }
    }
}
