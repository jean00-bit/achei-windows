using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Achei;

// Teste do motor fora do Windows: cria uma árvore falsa, indexa e roda buscas.
static class EngineTest
{
    static void Main(string[] args)
    {
        string root = "/tmp/acheitest";
        if (!Directory.Exists(root)) MakeTree(root);

        var sw = Stopwatch.StartNew();
        var b = new IndexBuilder();
        Scanner.Scan(b, root, false, CancellationToken.None, null);
        var ix = b.Build(new[] { root }, DateTime.UtcNow);
        Console.WriteLine("Indexados: {0:N0} itens em {1} ms", ix.Count, sw.ElapsedMilliseconds);
        long bytes = ix.NameBlob.Length + ix.KeyBlob.Length + ix.Count * 17L;
        Console.WriteLine("Memória do índice: ~{0:N1} MB", bytes / 1048576.0);

        sw.Restart(); ix.Save("/tmp/acheitest.idx"); Console.WriteLine("Salvo em {0} ms", sw.ElapsedMilliseconds);
        sw.Restart(); var ix2 = FileIndex.Load("/tmp/acheitest.idx"); Console.WriteLine("Carregado em {0} ms ({1:N0} itens)", sw.ElapsedMilliseconds, ix2.Count);
        if (ix2.Count != ix.Count || ix2.FullPath(ix.Count - 1) != ix.FullPath(ix.Count - 1)) throw new Exception("cache diferente!");

        var hist = new History(null);
        string[] queries = {
            "apolice joao", "joão apólice", "apolcie joao", "proposta bela vista", "sinistro .pdf",
            "comissoes", "cnh", "joao", "relatorio sinistro 0045", "condominio", "boleto marcos", "aplice", "zzzzqqq"
        };
        foreach (var qtext in queries) Run(ix2, hist, qtext, 0, null);
        Run(ix2, hist, "joao", 2, null);   // só PDF
        Run(ix2, hist, "joao", 5, null);   // só pastas
        Run(ix2, hist, "apolice", 0, Path.Combine(root, "Users", "Jean", "Documentos", "Clientes", "Maria Souza"));
        Run(ix2, hist, "apolice", 0, "/tmp/naoexiste");

        // histórico deve subir o item aberto
        var target = ix2.FullPath(FindByName(ix2, "Apólice Auto - João Silva 2023.pdf"));
        hist.Touch(target); hist.Touch(target);
        Run(ix2, hist, "apolice joao", 0, null);

        // velocidade média
        sw.Restart();
        int reps = 20;
        for (int r = 0; r < reps; r++) Run(ix2, hist, "proposta", 0, null, false);
        Console.WriteLine("\nTempo médio de busca 'proposta': {0:N1} ms", sw.ElapsedMilliseconds / (double)reps);
        sw.Restart();
        for (int r = 0; r < 10; r++) Run(ix2, hist, "a", 0, null, false);
        Console.WriteLine("Tempo médio de busca 'a' (muitos resultados): {0:N1} ms", sw.ElapsedMilliseconds / 10.0);
        sw.Restart();
        for (int r = 0; r < 5; r++) Run(ix2, hist, "aplicce", 0, null, false);
        Console.WriteLine("Tempo médio com tolerância a erro 'aplicce': {0:N1} ms", sw.ElapsedMilliseconds / 5.0);

        // vigia (itens novos e apagados)
        var live = new LiveChanges();
        string novo = Path.Combine(root, "Users", "Jean", "Downloads", "Apólice Nova Cliente Zélia.pdf");
        File.WriteAllText(novo, "x");
        live.OnCreated(novo);
        string apagado = ix2.FullPath(FindByName(ix2, "Apólice Auto - João Silva 2025.pdf"));
        live.OnDeleted(apagado);
        Console.WriteLine("\n[vigia] criado: Apólice Nova Cliente Zélia.pdf / apagado: Apólice Auto - João Silva 2025.pdf");
        RunLive(ix2, live, hist, "apolice zelia");
        RunLive(ix2, live, hist, "apolice joao silva");
        File.Delete(novo);
    }

    static int FindByName(FileIndex ix, string name)
    {
        for (int i = 0; i < ix.Count; i++) if (ix.Name(i) == name) return i;
        throw new Exception("não achei " + name);
    }

    static void RunLive(FileIndex ix, LiveChanges live, History hist, string q)
    {
        SearchOutcome last = null;
        Searcher.Run(1, ix, live, hist, q, 0, null, CancellationToken.None, o => last = o);
        Console.WriteLine("\n> \"{0}\"", q);
        foreach (var it in last.Items.Take(4)) Console.WriteLine("   {0,6:F1}  {1}", it.Score, it.Path.Replace("/tmp/acheitest/", ""));
    }

    static void Run(FileIndex ix, History hist, string q, int filter, string scope, bool print = true)
    {
        SearchOutcome last = null;
        long first = -1;
        var sw = Stopwatch.StartNew();
        Searcher.Run(1, ix, null, hist, q, filter, scope, CancellationToken.None, o => { last = o; if (first < 0) first = sw.ElapsedMilliseconds; });
        if (!print) return;
        Console.WriteLine("\n> \"{0}\"  filtro={1}{2}  -> {3} resultados, exatos em {6} ms, total {4} ms{5}", q, Filters.Names[filter],
            scope != null ? " pasta=" + Path.GetFileName(scope) : "", last.Items.Count, sw.ElapsedMilliseconds,
            last.ScopeMissing ? "  (PASTA FORA DO ÍNDICE)" : "", first);
        foreach (var it in last.Items.Take(6))
        {
            string marked = it.Name;
            for (int k = it.Marks.Count - 2; k >= 0; k -= 2)
                marked = marked.Insert(it.Marks[k] + it.Marks[k + 1], "]").Insert(it.Marks[k], "[");
            Console.WriteLine("   {0,6:F1}{1}{2}  {3}   ({4})", it.Score, it.Fuzzy ? " ~" : "  ", it.Recent ? "★" : " ", marked,
                Path.GetDirectoryName(it.Path).Replace("/tmp/acheitest/", ""));
        }
    }

    static void MakeTree(string root)
    {
        var rnd = new Random(7);
        string docs = Path.Combine(root, "Users", "Jean", "Documentos");
        string[] clientes = { "João Silva", "Maria Souza", "Marcos Pereira", "Ana Lúcia Ramos", "Condomínio Bela Vista", "Transportes Zé", "Clínica São Lucas" };
        foreach (var c in clientes)
        {
            string d = Path.Combine(docs, "Clientes", c);
            Directory.CreateDirectory(d);
            foreach (var y in new[] { 2023, 2024, 2025 })
            {
                Touch(Path.Combine(d, "Apólice Auto - " + c + " " + y + ".pdf"), rnd);
                Touch(Path.Combine(d, "Boleto " + c + " " + y + ".pdf"), rnd);
            }
            Touch(Path.Combine(d, "CNH " + c + ".jpg"), rnd);
            Touch(Path.Combine(d, "Proposta_Comercial_" + c.Replace(" ", "_") + ".docx"), rnd);
        }
        Directory.CreateDirectory(Path.Combine(docs, "Sinistros"));
        Touch(Path.Combine(docs, "Sinistros", "Relatório de Sinistro 0045.pdf"), rnd);
        Touch(Path.Combine(docs, "Sinistros", "relatorio-sinistro-0046.docx"), rnd);
        Directory.CreateDirectory(Path.Combine(docs, "Financeiro"));
        Touch(Path.Combine(docs, "Financeiro", "Planilha Comissões Novembro.xlsx"), rnd);
        Touch(Path.Combine(docs, "Financeiro", "comissoes_outubro.xlsx"), rnd);
        Directory.CreateDirectory(Path.Combine(root, "Users", "Jean", "Downloads"));
        Touch(Path.Combine(root, "Users", "Jean", "Downloads", "apolice_joao_silva_scan.pdf"), rnd);
        Directory.CreateDirectory(Path.Combine(root, "Users", "Jean", "Documentos", "node_modules", "lixo"));
        Touch(Path.Combine(root, "Users", "Jean", "Documentos", "node_modules", "lixo", "apolice joao.js"), rnd);

        // ruído: ~200 mil arquivos
        string[] w = { "foto", "imagem", "arquivo", "dados", "backup", "nota", "fiscal", "contrato", "relatorio", "planilha", "video", "musica",
                       "projeto", "final", "versao", "copia", "scan", "documento", "recibo", "extrato", "joana", "proposito", "aplicativo" };
        string[] ext = { "pdf", "jpg", "png", "docx", "xlsx", "txt", "mp4", "zip", "mp3" };
        for (int d = 0; d < 800; d++)
        {
            string dir = Path.Combine(root, "Users", "Jean", "Pessoal", "pasta" + (d / 40), "sub" + d);
            Directory.CreateDirectory(dir);
            for (int f = 0; f < 250; f++)
            {
                string name = w[rnd.Next(w.Length)] + "_" + w[rnd.Next(w.Length)] + "_" + rnd.Next(100000) + "." + ext[rnd.Next(ext.Length)];
                File.WriteAllText(Path.Combine(dir, name), "");
            }
        }
    }

    static void Touch(string p, Random rnd)
    {
        File.WriteAllText(p, "x");
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-rnd.Next(0, 400)));
    }
}
