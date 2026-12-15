using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace Achei
{
    /// <summary>Desenhos vetoriais (nítidos em qualquer escala): vidro, sombras, lupa.</summary>
    static class Gfx
    {
        public static readonly Color Accent = Color.FromArgb(255, 112, 186, 255);

        public static void Quality(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Sombra suave em volta de um retângulo arredondado.</summary>
        public static void Shadow(Graphics g, RectangleF r, float rad, float spread, float dy, int alpha)
        {
            int steps = Math.Max(8, (int)spread);
            int a = Math.Max(1, alpha / steps);
            for (int i = steps; i >= 1; i--)
            {
                float t = i / (float)steps;
                var rr = RectangleF.Inflate(r, spread * t, spread * t);
                rr.Offset(0, dy * (1 - t * 0.5f));
                using (var p = Round(rr, rad + spread * t))
                using (var b = new SolidBrush(Color.FromArgb(a, 0, 4, 14)))
                    g.FillPath(b, p);
            }
        }

        /// <summary>
        /// A bolinha de vidro. hover 0..1 acende a borda; spin &gt;= 0 desenha o arco de "indexando".
        /// </summary>
        public static void Orb(Graphics g, float cx, float cy, float r, float hover, float spin, bool withShadow, bool glyph = true)
        {
            Quality(g);
            var body = new RectangleF(cx - r, cy - r, 2 * r, 2 * r);

            if (withShadow)
            {
                using (var p = new GraphicsPath())
                {
                    float sr = r * 1.22f;
                    p.AddEllipse(cx - sr, cy - sr + r * 0.14f, 2 * sr, 2 * sr);
                    using (var b = new PathGradientBrush(p))
                    {
                        b.CenterColor = Color.FromArgb(95, 0, 6, 20);
                        b.SurroundColors = new[] { Color.FromArgb(0, 0, 6, 20) };
                        b.FocusScales = new PointF(0.70f, 0.70f);
                        g.FillPath(b, p);
                    }
                }
            }
            if (hover > 0.01f)
            {
                using (var p = new GraphicsPath())
                {
                    float gr = r * 1.34f;
                    p.AddEllipse(cx - gr, cy - gr, 2 * gr, 2 * gr);
                    using (var b = new PathGradientBrush(p))
                    {
                        b.CenterColor = Color.FromArgb((int)(120 * hover), 230, 142, 13);
                        b.SurroundColors = new[] { Color.FromArgb(0, 230, 142, 13) };
                        b.FocusScales = new PointF(0.72f, 0.72f);
                        g.FillPath(b, p);
                    }
                }
            }

            // corpo de vidro: azul translúcido, mais claro em cima
            var grow = RectangleF.Inflate(body, 1, 1);
            using (var lg = new LinearGradientBrush(grow, Color.FromArgb((int)(120 + 50 * hover), 105, 105, 112), Color.FromArgb((int)(222 + 30 * hover), 8, 8, 10), 90f))
                g.FillEllipse(lg, body);

            using (var clip = new GraphicsPath())
            {
                clip.AddEllipse(body);
                var oldClip = g.Clip;
                g.SetClip(clip, CombineMode.Intersect);

                // luz refratada no fundo (o "brilho" de vidro)
                using (var p = new GraphicsPath())
                {
                    var rr = new RectangleF(cx - r * 0.95f, cy + r * 0.05f, r * 1.9f, r * 1.25f);
                    p.AddEllipse(rr);
                    using (var b = new PathGradientBrush(p))
                    {
                        b.CenterPoint = new PointF(cx, cy + r * 0.78f);
                        b.CenterColor = Color.FromArgb((int)(120 + 70 * hover), 230, 142, 13);
                        b.SurroundColors = new[] { Color.FromArgb(0, 230, 142, 13) };
                        g.FillPath(b, p);
                    }
                }
                // borda mais escura = sensação de esfera
                using (var p = new GraphicsPath())
                {
                    p.AddEllipse(RectangleF.Inflate(body, r * 0.02f, r * 0.02f));
                    using (var b = new PathGradientBrush(p))
                    {
                        b.CenterColor = Color.FromArgb(0, 0, 10, 40);
                        b.SurroundColors = new[] { Color.FromArgb(90, 0, 0, 0) };
                        b.FocusScales = new PointF(0.80f, 0.80f);
                        g.FillPath(b, p);
                    }
                }
                // reflexo grande no topo
                var hi = new RectangleF(cx - r * 0.74f, cy - r * 0.95f, r * 1.48f, r * 0.92f);
                using (var lg = new LinearGradientBrush(RectangleF.Inflate(hi, 0, 1), Color.FromArgb(190, 255, 255, 255), Color.FromArgb(8, 255, 255, 255), 90f))
                    g.FillEllipse(lg, hi);
                // anel de refração na borda de baixo
                using (var pen = new Pen(Color.FromArgb((int)(110 + 80 * hover), 245, 170, 60), Math.Max(1f, r * 0.07f)))
                    g.DrawArc(pen, RectangleF.Inflate(body, -r * 0.07f, -r * 0.07f), 25, 130);

                g.Clip = oldClip;
            }

            // aro de vidro
            float rimW = Math.Max(1f, r * 0.055f);
            var rimR = RectangleF.Inflate(body, -rimW / 2, -rimW / 2);
            using (var lg = new LinearGradientBrush(RectangleF.Inflate(body, 1, 1), Color.FromArgb((int)(200 + 40 * hover), 255, 255, 255), Color.FromArgb((int)(40 + 60 * hover), 245, 190, 120), 90f))
            using (var pen = new Pen(lg, rimW))
                g.DrawEllipse(pen, rimR);
            using (var pen = new Pen(Color.FromArgb(110, 0, 0, 0), Math.Max(0.8f, r * 0.03f)))
                g.DrawEllipse(pen, RectangleF.Inflate(body, r * 0.02f, r * 0.02f));

            if (glyph)
            {
                // lupa (só no ícone do programa)
                Magnifier(g, cx, cy, r, Color.FromArgb(90, 0, 0, 0), r * 0.045f);
                Magnifier(g, cx, cy, r, Color.FromArgb(248, 255, 255, 255), 0);
            }
            else
            {
                // esfera limpa: brilho curvo extra e pequeno reflexo de luz
                using (var clip = new GraphicsPath())
                {
                    clip.AddEllipse(body);
                    var oldClip = g.Clip;
                    g.SetClip(clip, CombineMode.Intersect);
                    using (var pen = new Pen(Color.FromArgb((int)(70 + 50 * hover), 255, 255, 255), Math.Max(1f, r * 0.06f)))
                    {
                        pen.StartCap = pen.EndCap = LineCap.Round;
                        g.DrawArc(pen, RectangleF.Inflate(body, -r * 0.16f, -r * 0.16f), 200, 55);
                    }
                    var spot = new RectangleF(cx - r * 0.42f, cy - r * 0.70f, r * 0.34f, r * 0.20f);
                    using (var b = new SolidBrush(Color.FromArgb(200, 255, 255, 255))) g.FillEllipse(b, spot);
                    g.Clip = oldClip;
                }
            }

            if (spin >= 0)
            {
                var ar = RectangleF.Inflate(body, r * 0.13f, r * 0.13f);
                using (var pen = new Pen(Color.FromArgb(240, 230, 142, 13), Math.Max(1.2f, r * 0.085f)))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    g.DrawArc(pen, ar, spin, 100);
                }
            }
        }

        public static void Magnifier(Graphics g, float cx, float cy, float r, Color c, float dy)
        {
            float lr = r * 0.30f;
            float lx = cx - r * 0.10f, ly = cy - r * 0.10f + dy;
            using (var pen = new Pen(c, r * 0.105f))
                g.DrawEllipse(pen, lx - lr, ly - lr, 2 * lr, 2 * lr);
            float k = 0.7071f;
            using (var pen = new Pen(c, r * 0.135f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, lx + lr * k + r * 0.03f, ly + lr * k + r * 0.03f, cx + r * 0.37f, cy + r * 0.37f + dy);
            }
        }

        /// <summary>Lupa simples para dentro da caixa de busca.</summary>
        public static void SmallMagnifier(Graphics g, float x, float y, float size, Color c)
        {
            float lr = size * 0.34f;
            float lx = x + size * 0.42f, ly = y + size * 0.42f;
            using (var pen = new Pen(c, size * 0.11f))
                g.DrawEllipse(pen, lx - lr, ly - lr, 2 * lr, 2 * lr);
            using (var pen = new Pen(c, size * 0.13f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, lx + lr * 0.72f, ly + lr * 0.72f, x + size * 0.92f, y + size * 0.92f);
            }
        }

        /// <summary>Ícone genérico (quando o Windows não fornece um).</summary>
        public static void GenericIcon(Graphics g, RectangleF r, bool dir, string ext)
        {
            if (dir)
            {
                using (var b = new SolidBrush(Color.FromArgb(255, 245, 196, 82)))
                using (var p = Round(new RectangleF(r.X + r.Width * 0.06f, r.Y + r.Height * 0.22f, r.Width * 0.88f, r.Height * 0.62f), r.Width * 0.08f))
                    g.FillPath(b, p);
                using (var b = new SolidBrush(Color.FromArgb(255, 252, 214, 120)))
                using (var p = Round(new RectangleF(r.X + r.Width * 0.06f, r.Y + r.Height * 0.32f, r.Width * 0.88f, r.Height * 0.52f), r.Width * 0.08f))
                    g.FillPath(b, p);
                return;
            }
            Color c = Color.FromArgb(255, 120, 150, 190);
            switch (ext)
            {
                case "pdf": c = Color.FromArgb(255, 226, 64, 58); break;
                case "doc": case "docx": c = Color.FromArgb(255, 43, 110, 214); break;
                case "xls": case "xlsx": case "xlsm": case "csv": c = Color.FromArgb(255, 32, 140, 84); break;
                case "jpg": case "jpeg": case "png": case "heic": c = Color.FromArgb(255, 150, 90, 220); break;
            }
            var page = new RectangleF(r.X + r.Width * 0.18f, r.Y + r.Height * 0.06f, r.Width * 0.64f, r.Height * 0.88f);
            using (var b = new SolidBrush(Color.FromArgb(255, 236, 241, 248)))
            using (var p = Round(page, r.Width * 0.08f)) g.FillPath(b, p);
            var tag = new RectangleF(r.X + r.Width * 0.08f, r.Y + r.Height * 0.52f, r.Width * 0.6f, r.Height * 0.3f);
            using (var b = new SolidBrush(c))
            using (var p = Round(tag, r.Width * 0.06f)) g.FillPath(b, p);
            if (!string.IsNullOrEmpty(ext))
                using (var f = new Font("Segoe UI", r.Height * 0.2f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(ext.Length > 4 ? ext.Substring(0, 4).ToUpperInvariant() : ext.ToUpperInvariant(), f, Brushes.White, tag, sf);
        }

        public static Bitmap NewCanvas(int w, int h)
        {
            return new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppArgb);
        }

        /// <summary>A bolinha pronta, no tamanho exato da tela (logical 66 px).</summary>
        public const float BubbleLogical = 68f, BubbleRadius = 24f; // bloco fosco de 48 px (a 100%)

        public static Bitmap RenderBubble(float scale, float hover, float spin)
        {
            int px = (int)Math.Ceiling(BubbleLogical * scale);
            var bmp = NewCanvas(px, px);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                Quality(g);
                float size = 2 * BubbleRadius * scale;               // 48 px a 100%
                var box = new RectangleF((px - size) / 2f, (px - size) / 2f - scale, size, size);
                MatteBlock(g, box, hover, spin, scale);
            }
            return bmp;
        }

        /// <summary>
        /// Bolinha flutuante = o mesmo bloco preto fosco do ícone (opção A), sem borda e com transparência leve.
        /// Ao passar o mouse aparece um contorno laranja; ao indexar, o contorno pulsa.
        /// </summary>
        static void MatteBlock(Graphics g, RectangleF box, float hover, float spin, float scale)
        {
            float rad = box.Width * 0.23f;
            Shadow(g, box, rad, 6 * scale, 2f * scale, 70);
            using (var path = Round(box, rad))
            {
                Color top = Color.FromArgb((int)(214 + 20 * hover), 38 + (int)(10 * hover), 38 + (int)(10 * hover), 38 + (int)(10 * hover));
                Color bot = Color.FromArgb((int)(228 + 15 * hover), 18, 18, 18);
                using (var lg = new LinearGradientBrush(RectangleF.Inflate(box, 0, 1), top, bot, 90f)) g.FillPath(lg, path);
                float ring = 0;
                if (spin >= 0) ring = 0.45f + 0.45f * (float)Math.Sin(spin * Math.PI / 90.0); // pulso enquanto indexa
                ring = Math.Max(ring, hover);
                if (ring > 0.02f)
                {
                    float w = Math.Max(1.2f, 1.6f * scale);
                    using (var p2 = Round(RectangleF.Inflate(box, -w / 2, -w / 2), rad - w / 2))
                    using (var pen = new Pen(Color.FromArgb((int)(230 * ring), 230, 142, 13), w))
                        g.DrawPath(pen, p2);
                }
            }
        }

        /// <summary>Ícone do programa (sem sombra, preenchendo o quadro).</summary>
        public static Bitmap RenderAppIcon(int size)
        {
            return RenderMatteIcon(size, 0);
        }

        /// <summary>Ícone antigo (esfera de vidro com lupa).</summary>
        public static Bitmap RenderGlassIcon(int size)
        {
            var bmp = NewCanvas(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                float r = size * (size <= 24 ? 0.48f : 0.46f);
                Orb(g, size / 2f, size / 2f, r, size <= 32 ? 0.35f : 0.15f, -1, false);
            }
            return bmp;
        }
    
        // ---------- ícone fosco (tema Matte Black) ----------
        static readonly Color MOrange = Color.FromArgb(255, 230, 142, 13);

        /// <summary>
        /// Ícone sólido e fosco. variant 0 = grafite com lupa laranja; 1 = círculo preto com aro laranja;
        /// 2 = laranja com lupa preta.
        /// </summary>
        public static Bitmap RenderMatteIcon(int size, int variant)
        {
            var bmp = NewCanvas(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                Quality(g);
                float s = size;
                float pad = size <= 20 ? 0.5f : s * 0.04f;
                var box = new RectangleF(pad, pad, s - 2 * pad, s - 2 * pad);
                Color glyph;
                if (variant == 1)
                {
                    using (var b = new SolidBrush(Color.FromArgb(255, 18, 18, 18))) g.FillEllipse(b, box);
                    float rw = Math.Max(1.2f, s * 0.055f);
                    using (var pen = new Pen(MOrange, rw)) g.DrawEllipse(pen, RectangleF.Inflate(box, -rw / 2, -rw / 2));
                    glyph = Color.FromArgb(255, 234, 234, 234);
                }
                else
                {
                    float rad = s * 0.23f;
                    using (var path = Round(box, rad))
                    {
                        // opção A: preto fosco com transparência leve
                        Color top = variant == 0 ? Color.FromArgb(214, 38, 38, 38) : Color.FromArgb(255, 236, 152, 32);
                        Color bot = variant == 0 ? Color.FromArgb(228, 18, 18, 18) : Color.FromArgb(255, 214, 128, 8);
                        using (var lg = new LinearGradientBrush(RectangleF.Inflate(box, 0, 1), top, bot, 90f)) g.FillPath(lg, path);
                        if (size >= 24 && variant != 0) // opção A: sem borda
                        {
                            using (var pen = new Pen(variant == 0 ? Color.FromArgb(255, 58, 58, 58) : Color.FromArgb(120, 120, 60, 0), Math.Max(1f, s / 128f)))
                                g.DrawPath(pen, path);
                        }
                    }
                    glyph = variant == 0 ? MOrange : Color.FromArgb(255, 18, 18, 18);
                }
                if (variant == 0)
                {
                    // ícone de instalação/área de trabalho: bloco fosco + borda laranja + "A" branco pequeno
                    float bw = Math.Max(1.3f, s * 0.045f);
                    using (var p2 = Round(RectangleF.Inflate(box, -bw / 2, -bw / 2), s * 0.23f - bw / 2))
                    using (var pen = new Pen(MOrange, bw)) g.DrawPath(pen, p2);
                    using (var ff = new FontFamily("Segoe UI"))
                    using (var gp = new GraphicsPath())
                    {
                        gp.AddString("A", ff, (int)FontStyle.Bold, s * (size >= 32 ? 0.34f : 0.50f), PointF.Empty, StringFormat.GenericTypographic);
                        var bb = gp.GetBounds();
                        using (var m = new Matrix()) { m.Translate((s - bb.Width) / 2f - bb.X, (s - bb.Height) / 2f - bb.Y); gp.Transform(m); }
                        using (var b = new SolidBrush(Color.FromArgb(255, 240, 240, 240))) g.FillPath(b, gp);
                    }
                    return bmp;
                }
                // lupa grossa e reta (legível até em 16 px)
                float lw = Math.Max(1.7f, s * 0.085f), hw = Math.Max(2.2f, s * 0.115f);
                float cx = s * 0.445f, cy = s * 0.445f, r = s * 0.195f;
                using (var pen = new Pen(glyph, lw)) g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);
                using (var pen = new Pen(glyph, hw))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    float k = 0.7071f;
                    g.DrawLine(pen, cx + (r + lw * 0.3f) * k, cy + (r + lw * 0.3f) * k, s * 0.725f, s * 0.725f);
                }
            }
            return bmp;
        }
    }
}
