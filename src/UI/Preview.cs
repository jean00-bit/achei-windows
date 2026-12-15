using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Achei
{
    /// <summary>Gera imagens de prévia (bolinha, janela e ícones). Usado com: Achei.exe --preview pasta</summary>
    static class Preview
    {
        public static void Run(string dir)
        {
            Directory.CreateDirectory(dir);

            // bolinha em 200% (normal, mouse em cima, indexando) sobre fundos claro e escuro
            foreach (var bg in new[] { Color.FromArgb(240, 242, 246), Color.FromArgb(32, 36, 44) })
            {
                using (var sheet = new Bitmap(520, 180))
                using (var g = Graphics.FromImage(sheet))
                {
                    g.Clear(bg);
                    float[] hov = { 0, 1, 0 };
                    float[] spin = { -1, -1, 300 };
                    for (int i = 0; i < 3; i++)
                        using (var b = Gfx.RenderBubble(2f, hov[i], spin[i]))
                            g.DrawImage(b, 30 + i * 165, 24, b.Width, b.Height);
                    sheet.Save(Path.Combine(dir, bg.R > 128 ? "bolinha_fundo_claro.png" : "bolinha_fundo_escuro.png"), ImageFormat.Png);
                }
            }

            // ícones do programa
            foreach (int s in new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 })
                using (var b = Gfx.RenderAppIcon(s)) b.Save(Path.Combine(dir, "icon_" + s + ".png"), ImageFormat.Png);

            // janela de busca com resultados
            var now = DateTime.Now;
            var items = new List<ResultItem>
            {
                Item(@"C:\Users\Jean\Documents\Clientes\João Silva\Apólice Auto - João Silva 2025.pdf", now.AddHours(-2), "apolice joao", recent: true),
                Item(@"C:\Users\Jean\Downloads\apolice_joao_silva_scan.pdf", now.AddDays(-1), "apolice joao"),
                Item(@"C:\Users\Jean\Documents\Clientes\João Silva\Apólice Auto - João Silva 2024.pdf", now.AddDays(-300), "apolice joao"),
                Item(@"C:\Users\Jean\Documents\Clientes\João Silva\Apólice Residencial João.docx", now.AddDays(-40), "apolice joao"),
                Item(@"C:\Users\Jean\OneDrive\Zakar\Renovações\Planilha apólices João e Maria.xlsx", now.AddDays(-3), "apolice joao"),
                Item(@"C:\Users\Jean\Documents\Clientes\João Silva", now.AddDays(-2), "apolice joao", dir: true),
                Item(@"C:\Users\Jean\Desktop\Apolice Joao CNH.jpg", now.AddDays(-12), "apolice joao", fuzzy: true),
                Item(@"C:\Users\Jean\Documents\Arquivo\2023\Apólice João Pereira 2023.pdf", now.AddDays(-500), "apolice joao"),
            };
            using (var v = new SearchView())
            {
                v.Text = "apolice joao"; v.Caret = v.Text.Length; v.Items = items; v.Sel = 0; v.Hover = 2;
                v.Status = "248.512 itens · há 3 min";
                RenderView(v, 1.5f, Path.Combine(dir, "janela_resultados.png"));

                v.Text = ""; v.Caret = 0; v.Items = new List<ResultItem>(); v.Filter = 0;
                RenderView(v, 1.5f, Path.Combine(dir, "janela_vazia.png"));

                v.Text = "proposta bela vista"; v.Caret = v.Text.Length; v.Filter = 2; v.ScopeLabel = "Clientes"; v.ScopeIsFolder = true;
                v.Items = new List<ResultItem>();
                RenderView(v, 1.25f, Path.Combine(dir, "janela_nada.png"));
            }
        }

        static ResultItem Item(string path, DateTime mod, string q, bool dir = false, bool recent = false, bool fuzzy = false)
        {
            string name = Path.GetFileName(path.Replace('\\', '/'));
            var it = new ResultItem { Path = path.Replace('\\', '/'), Name = name, IsDir = dir, Modified = mod, Recent = recent, Fuzzy = fuzzy };
            it.Ext = dir ? "" : Searcher.ExtOf(name);
            it.Marks = Searcher.Marks(name, Query.Parse(q));
            return it;
        }

        static void RenderView(SearchView v, float s, string file)
        {
            int w = (int)Math.Ceiling((SearchView.W + 2 * SearchView.M) * s), h = (int)Math.Ceiling((SearchView.H + 2 * SearchView.M) * s);
            using (var bmp = Gfx.NewCanvas(w, h))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.ScaleTransform(s, s);
                    v.Render(g);
                }
                // composição sobre um "papel de parede" para ver a transparência
                using (var bg = new Bitmap(w, h))
                using (var g = Graphics.FromImage(bg))
                {
                    using (var lg = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(255, 60, 52, 44), Color.FromArgb(255, 28, 30, 34), 35f))
                        g.FillRectangle(lg, 0, 0, w, h);
                    using (var f = new Font("Segoe UI", 60, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var tb = new SolidBrush(Color.FromArgb(255, 70, 66, 60)))
                        for (int y = 0; y < h; y += 90)
                            g.DrawString("Documento de fundo  Planilha  E-mail  ", f, tb, -40 + (y % 180), y);
                    g.DrawImage(bmp, 0, 0, w, h);
                    bg.Save(file, ImageFormat.Png);
                }
            }
        }
    }
}
