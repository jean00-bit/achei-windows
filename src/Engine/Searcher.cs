using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Achei
{
    sealed class ResultItem
    {
        public string Path, Name, Ext;
        public bool IsDir, Fuzzy, Recent;
        public double Score;
        public DateTime Modified;
        public List<int> Marks = new List<int>(); // pares (início, tamanho) no nome para destacar
        public string DName, DPath; public int DKeep = -1; // textos já cortados para a tela (cache)
    }

    sealed class SearchOutcome
    {
        public int Seq;
        public List<ResultItem> Items = new List<ResultItem>();
        public int Total;
        public bool ScopeMissing, Final;
        public long Ms;
    }

    /// <summary>Texto digitado já preparado para comparar.</summary>
    sealed class Query
    {
        public string[] Tokens = new string[0];
        public byte[][] Bytes = new byte[0][];
        public byte[] Phrase;
        public HashSet<string> Exts;
        public int AllMask;

        static readonly Regex ExtRx = new Regex(@"^\*?\.([a-z0-9]{1,6})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public bool IsEmpty { get { return Tokens.Length == 0 && Exts == null; } }

        public static Query Parse(string text)
        {
            var q = new Query();
            var ordered = new List<string>();
            foreach (var raw in (text ?? "").Split(new[] { ' ', '\t', '"' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = ExtRx.Match(raw);
                if (m.Success)
                {
                    if (q.Exts == null) q.Exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    q.Exts.Add(m.Groups[1].Value.ToLowerInvariant());
                    continue;
                }
                foreach (var t in Norm.Fold(raw).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    if (!ordered.Contains(t)) ordered.Add(t);
            }
            if (ordered.Count > 12) ordered = ordered.Take(12).ToList();
            if (ordered.Count >= 2) q.Phrase = Encoding.UTF8.GetBytes(string.Join(" ", ordered));
            q.Tokens = ordered.OrderByDescending(t => t.Length).ToArray();
            q.Bytes = q.Tokens.Select(t => Encoding.UTF8.GetBytes(t)).ToArray();
            q.AllMask = q.Tokens.Length == 0 ? 0 : (1 << q.Tokens.Length) - 1;
            return q;
        }
    }

    /// <summary>
    /// A busca. Ordem de importância: nome idêntico &gt; começa com &gt; começo de palavra &gt;
    /// contém &gt; palavra na pasta. Depois desempata por: frase na ordem digitada,
    /// quanto do nome a busca cobre, aberto antes pelo Achei, modificado recentemente.
    /// Se achar pouco, procura também nomes parecidos (erro de digitação).
    /// </summary>
    static class Searcher
    {
        const int MaxShown = 150;

        [ThreadStatic] static int[] own, anc;
        [ThreadStatic] static byte[] inScope;

        static object scopeIxRef;
        static string scopePathCache;
        static int scopeIdCache = -1;

        public static int FindScope(FileIndex ix, string scope)
        {
            if (ix == null || string.IsNullOrEmpty(scope)) return -1;
            string want = scope.TrimEnd('\\', '/');
            lock (typeof(Searcher))
            {
                if (ReferenceEquals(scopeIxRef, ix) && string.Equals(scopePathCache, want, StringComparison.OrdinalIgnoreCase)) return scopeIdCache;
            }
            string last = Path.GetFileName(want);
            if (string.IsNullOrEmpty(last)) last = want;
            byte[] lastBytes = Encoding.UTF8.GetBytes(Norm.Fold(last));
            int found = -1;
            for (int i = 0; i < ix.Count && found < 0; i++)
            {
                if (!ix.IsDir(i)) continue;
                if (ix.Parent[i] < 0)
                {
                    if (string.Equals(ix.FullPath(i).TrimEnd('\\', '/'), want, StringComparison.OrdinalIgnoreCase)) found = i;
                    continue;
                }
                int off = ix.KeyOff[i], len = ix.KeyOff[i + 1] - off;
                if (len != lastBytes.Length) continue;
                if (Norm.IndexOf(ix.KeyBlob, off, len, lastBytes, 0) != 0) continue;
                if (string.Equals(ix.FullPath(i).TrimEnd('\\', '/'), want, StringComparison.OrdinalIgnoreCase)) found = i;
            }
            lock (typeof(Searcher)) { scopeIxRef = ix; scopePathCache = want; scopeIdCache = found; }
            return found;
        }

        static bool IsWordStart(byte[] key, int off, int pos)
        {
            if (pos == 0) return true;
            byte p = key[off + pos - 1], c = key[off + pos];
            if (p == (byte)' ') return true;
            bool pd = p >= '0' && p <= '9', cd = c >= '0' && c <= '9';
            return pd != cd;
        }

        /// <summary>Pontos de um token encontrado no próprio nome.</summary>
        static double TokenScore(byte[] key, int off, int len, int stemLen, byte[] tb)
        {
            int pos = Norm.IndexOf(key, off, len, tb, 0);
            double best = 0;
            while (pos >= 0)
            {
                double sc;
                if (pos == 0) sc = tb.Length == stemLen ? 100 : 62;
                else if (IsWordStart(key, off, pos)) sc = 46;
                else sc = 22;
                if (sc > best) best = sc;
                if (best >= 46) break;
                pos = Norm.IndexOf(key, off, len, tb, pos + 1);
            }
            double weight = 0.6 + 0.4 * Math.Min(1.0, tb.Length / 5.0);
            return best * weight;
        }

        static int StemLen(byte[] key, int off, int len, bool isDir, int extLen)
        {
            if (isDir || extLen <= 0) return len;
            int s = len - extLen - 1;
            return s > 0 ? s : len;
        }

        static double Score(byte[] key, int off, int len, int stemLen, Query q, int ownMask, int fuzzyMask, int[] fuzzyDist, int wholeMask,
                            int ageMinutes, bool isDir, bool docExt)
        {
            double total = 0;
            int ownLen = 0;
            for (int t = 0; t < q.Tokens.Length; t++)
            {
                int bit = 1 << t;
                if ((ownMask & bit) != 0)
                {
                    total += TokenScore(key, off, len, stemLen, q.Bytes[t]);
                    ownLen += q.Bytes[t].Length;
                }
                else if ((fuzzyMask & bit) != 0)
                {
                    total += ((wholeMask & bit) != 0 ? 42 : 14) - 8 * fuzzyDist[t];
                    ownLen += q.Bytes[t].Length - fuzzyDist[t];
                }
                else total += 12; // achado na pasta
            }
            if (q.Phrase != null)
            {
                int p = Norm.IndexOf(key, off, len, q.Phrase, 0);
                if (p >= 0) total += (p == 0 && q.Phrase.Length == stemLen) ? 60 : 25;
            }
            if (stemLen > 0) total += 20 * Math.Min(1.0, ownLen / (double)stemLen);
            if (ageMinutes >= 0)
            {
                double days = ageMinutes / 1440.0;
                if (days <= 1) total += 14; else if (days <= 7) total += 10; else if (days <= 30) total += 6; else if (days <= 180) total += 3;
            }
            if (docExt) total += 4;
            if (isDir && ownLen >= stemLen * 0.9) total += 4;
            return total;
        }

        /// <summary>
        /// Procura nas palavras do nome uma parecida com o token (letra trocada, faltando,
        /// sobrando ou invertida). Prefere a palavra inteira ao começo de palavra.
        /// </summary>
        static bool FuzzyWord(byte[] key, int off, int len, byte[] tok, int k, int[][] rows, out int bestD, out bool bestWhole)
        {
            int m = tok.Length;
            bestD = 99; bestWhole = false;
            int bestQ = -1;
            int p = 0;
            while (p < len)
            {
                while (p < len && key[off + p] == (byte)' ') p++;
                int ws = p;
                while (p < len && key[off + p] != (byte)' ') p++;
                int L = p - ws;
                if (L < m - k || L == 0) continue;
                if (L > 250) L = 250;
                int[] r2 = rows[0], r1 = rows[1], r0 = rows[2];
                for (int j = 0; j <= L; j++) r1[j] = j;
                bool dead = false;
                for (int i = 1; i <= m; i++)
                {
                    r0[0] = i;
                    int rowMin = i;
                    byte ti = tok[i - 1];
                    for (int j = 1; j <= L; j++)
                    {
                        byte wj = key[off + ws + j - 1];
                        int v = r1[j - 1] + (ti == wj ? 0 : 1);
                        int x = r1[j] + 1; if (x < v) v = x;
                        x = r0[j - 1] + 1; if (x < v) v = x;
                        if (i > 1 && j > 1 && ti == key[off + ws + j - 2] && tok[i - 2] == wj) { x = r2[j - 2] + 1; if (x < v) v = x; }
                        r0[j] = v;
                        if (v < rowMin) rowMin = v;
                    }
                    if (rowMin > k) { dead = true; break; }
                    var tmp = r2; r2 = r1; r1 = r0; r0 = tmp;
                }
                if (dead) continue;
                // r1 agora é a última linha (token inteiro contra cada começo da palavra)
                int whole = Math.Abs(L - m) <= k ? r1[L] : 99;
                int pre = 99;
                for (int j = Math.Max(1, m - k); j <= Math.Min(L, m + k); j++) if (r1[j] < pre) pre = r1[j];
                if (whole <= k)
                {
                    int qv = 2 * (k - whole) + 1;
                    if (qv > bestQ) { bestQ = qv; bestD = whole; bestWhole = true; }
                }
                if (pre <= k)
                {
                    int qv = 2 * (k - pre);
                    if (qv > bestQ) { bestQ = qv; bestD = pre; bestWhole = false; }
                }
            }
            return bestQ >= 0;
        }

        static uint Letters(byte[] b, int off, int len)
        {
            uint m = 0;
            for (int i = 0; i < len; i++)
            {
                int c = b[off + i] - 'a';
                if ((uint)c < 26) m |= 1u << c;
                else { c = b[off + i] - '0'; if ((uint)c < 10) m |= 1u << (26 + (c % 6)); }
            }
            return m;
        }

        static int BitCount(uint v) { int c = 0; while (v != 0) { v &= v - 1; c++; } return c; }

        static int FuzzyK(int len) { return len < 4 ? 0 : (len <= 6 ? 1 : 2); }

        sealed class Cand { public int Id = -1; public LiveEntry Live; public double Score; public bool Fuzzy; }

        /// <summary>Guarda só os K melhores (pilha mínima) e conta quantos bateram.</summary>
        sealed class TopK
        {
            readonly float[] s; readonly int[] id; int n; public int Seen;
            public TopK(int k) { s = new float[k]; id = new int[k]; }
            public void Add(float score, int i)
            {
                Seen++;
                if (n < s.Length) { int c = n++; s[c] = score; id[c] = i; Up(c); return; }
                if (score <= s[0]) return;
                s[0] = score; id[0] = i; Down(0);
            }
            void Up(int c) { while (c > 0) { int p = (c - 1) / 2; if (s[p] <= s[c]) break; Swap(p, c); c = p; } }
            void Down(int c)
            {
                while (true)
                {
                    int l = 2 * c + 1, r = l + 1, m = c;
                    if (l < n && s[l] < s[m]) m = l;
                    if (r < n && s[r] < s[m]) m = r;
                    if (m == c) return;
                    Swap(m, c); c = m;
                }
            }
            void Swap(int a, int b) { float t = s[a]; s[a] = s[b]; s[b] = t; int u = id[a]; id[a] = id[b]; id[b] = u; }
            public List<Cand> ToCands(bool fuzzy)
            {
                var l = new List<Cand>(n);
                for (int i = 0; i < n; i++) l.Add(new Cand { Id = id[i], Score = s[i], Fuzzy = fuzzy });
                return l;
            }
        }

        /// <summary>
        /// Executa a busca. onPartial recebe primeiro os resultados exatos e, se a busca
        /// tolerante a erros rodar, recebe de novo a lista completa (Final=true).
        /// </summary>
        public static void Run(int seq, FileIndex ix, LiveChanges live, History hist, string text, int filter, string scope,
                               CancellationToken ct, Action<SearchOutcome> onPartial)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var q = Query.Parse(text);
            var outcome = new SearchOutcome { Seq = seq };
            if (q.IsEmpty) { outcome.Final = true; onPartial(outcome); return; }

            List<LiveEntry> liveAdd = null; HashSet<string> liveRem = null;
            if (live != null) live.Snapshot(out liveAdd, out liveRem);
            int now = FileIndex.NowMinutes();
            int nTok = q.Tokens.Length;

            int scopeId = -1;
            string scopePrefix = null;
            if (!string.IsNullOrEmpty(scope))
            {
                scopePrefix = scope.TrimEnd('\\', '/') + FileIndex.Sep;
                scopeId = FindScope(ix, scope);
                if (scopeId < 0) outcome.ScopeMissing = true;
            }

            var cands = new List<Cand>(256);
            var top = new TopK(400);
            int n = ix != null ? ix.Count : 0;

            if (ix != null && !(scopePrefix != null && scopeId < 0))
            {
                if (own == null || own.Length < n) { own = new int[n + 1024]; anc = new int[n + 1024]; inScope = new byte[n + 1024]; }
                byte[] key = ix.KeyBlob;
                int[] ko = ix.KeyOff, par = ix.Parent;

                // 1) quais palavras aparecem no próprio nome de cada item
                //    (uma varredura contínua do bloco de nomes por palavra: bem mais rápido)
                Array.Clear(own, 0, n);
                int total = ko[n];
                for (int t = 0; t < nTok; t++)
                {
                    byte[] tb = q.Bytes[t];
                    int bit = 1 << t, e = 0, from = 0, tl = tb.Length;
                    while (true)
                    {
                        if (ct.IsCancellationRequested) return;
                        int pos = Norm.IndexOf(key, 0, total, tb, from);
                        if (pos < 0) break;
                        while (ko[e + 1] <= pos) e++;
                        if (pos + tl <= ko[e + 1]) { own[e] |= bit; from = ko[e + 1]; }
                        else from = pos + 1;
                        if (from >= total) break;
                    }
                }
                // 2) palavras herdadas das pastas acima + dentro da pasta escolhida
                for (int i = 0; i < n; i++)
                {
                    int p = par[i];
                    anc[i] = p < 0 ? 0 : (anc[p] | own[p]);
                    if (scopeId >= 0) inScope[i] = (byte)(i == scopeId ? 1 : (p >= 0 ? inScope[p] : 0));
                }
                if (ct.IsCancellationRequested) return;

                // 3) candidatos exatos (só os 400 melhores ficam guardados)
                byte[] codes = ix.ExtCode;
                for (int i = 0; i < n; i++)
                {
                    int o = own[i];
                    if (nTok > 0)
                    {
                        if (o == 0 || ((o | anc[i]) & q.AllMask) != q.AllMask) continue;
                    }
                    if (scopeId >= 0 && (inScope[i] == 0 || i == scopeId)) continue;
                    bool isDir = ix.IsDir(i);
                    byte code = codes[i];
                    if (filter != 0 && !Filters.AcceptCode(filter, isDir, code)) continue;
                    if (q.Exts != null && !q.Exts.Contains(ix.Ext(i))) continue;
                    int off = ko[i], len = ko[i + 1] - off;
                    int stem = StemLen(key, off, len, isDir, ix.ExtLen(i));
                    int age = ix.MTime[i] > 0 ? now - ix.MTime[i] : -1;
                    double sc = nTok == 0 ? RecencyOnly(age) : Score(key, off, len, stem, q, o, 0, null, 0, age, isDir, Filters.DocBonusCode(code));
                    top.Add((float)sc, i);
                    if ((top.Seen & 0x3FFF) == 0 && ct.IsCancellationRequested) return;
                }
                cands.AddRange(top.ToCands(false));
            }

            // itens novos vistos pelo vigia (ainda não varridos)
            if (liveAdd != null)
                foreach (var e in liveAdd)
                {
                    if (scopePrefix != null && !e.Path.StartsWith(scopePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    double sc;
                    if (MatchStrings(e.Key, e.DirKey, e.IsDir, e.Name, q, filter, now - e.MTime, out sc)) cands.Add(new Cand { Live = e, Score = sc });
                }

            outcome.Total = top.Seen + cands.Count - Math.Min(top.Seen, 400);
            var exact = Finish(ix, hist, q, filter, scopePrefix, cands, liveRem, false);
            outcome.Items = exact;
            outcome.Ms = sw.ElapsedMilliseconds;

            bool tryFuzzy = ix != null && nTok > 0 && exact.Count < 3 && q.Tokens.Any(t => t.Length >= 4)
                            && !(scopePrefix != null && scopeId < 0);
            outcome.Final = !tryFuzzy;
            onPartial(outcome);
            if (!tryFuzzy) return;

            // 4) tolerância a erros de digitação
            var fz = FuzzyPass(ix, q, filter, scopeId, now, ct, sw.ElapsedMilliseconds + 300);
            if (fz == null) return;
            var seen = new HashSet<int>(cands.Where(c => c.Id >= 0).Select(c => c.Id));
            var fcands = fz.Where(c => !seen.Contains(c.Id)).ToList();
            var fuzzyItems = Finish(ix, hist, q, filter, scopePrefix, fcands, liveRem, true);
            var merged = new SearchOutcome { Seq = seq, Final = true, ScopeMissing = outcome.ScopeMissing };
            merged.Items.AddRange(exact);
            var have = new HashSet<string>(exact.Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var f in fuzzyItems) if (have.Add(f.Path)) merged.Items.Add(f);
            merged.Total = merged.Items.Count;
            merged.Ms = sw.ElapsedMilliseconds;
            if (!ct.IsCancellationRequested) onPartial(merged);
        }

        static double RecencyOnly(int age)
        {
            if (age < 0) return 0;
            return 100.0 / (1.0 + age / 1440.0);
        }

        static List<Cand> FuzzyPass(FileIndex ix, Query q, int filter, int scopeId, int now, CancellationToken ct, long deadlineMs)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long budget = Math.Max(150, deadlineMs);
            int n = ix.Count, nTok = q.Tokens.Length;
            byte[] key = ix.KeyBlob; int[] ko = ix.KeyOff;
            int[][] rows = { new int[256], new int[256], new int[256] };
            uint[] tokLetters = q.Bytes.Select(b => Letters(b, 0, b.Length)).ToArray();
            int[] dist = new int[nTok];
            int wm;
            var res = new TopK(40);
            for (int i = 0; i < n; i++)
            {
                if ((i & 0x3FFF) == 0)
                {
                    if (ct.IsCancellationRequested) return null;
                    if (clock.ElapsedMilliseconds > budget) break; // não deixa a busca parecida pesar
                }
                int o = own[i], a = anc[i];
                int missing = q.AllMask & ~(o | a);
                if (missing == 0) continue; // já é resultado exato (ou só bate pelas pastas)
                if (scopeId >= 0 && (inScope[i] == 0 || i == scopeId)) continue;
                int off = ko[i], len = ko[i + 1] - off;
                uint have = 0; bool haveCalc = false;
                int fm = 0; bool ok = true; wm = 0;
                for (int t = 0; t < nTok && ok; t++)
                {
                    int bit = 1 << t;
                    if ((missing & bit) == 0) continue;
                    byte[] tb = q.Bytes[t];
                    int k = FuzzyK(tb.Length);
                    if (k == 0 || len < tb.Length - k) { ok = false; break; }
                    if (!haveCalc) { have = Letters(key, off, len); haveCalc = true; }
                    if (BitCount(tokLetters[t] & ~have) > k) { ok = false; break; }
                    int d; bool whole;
                    if (!FuzzyWord(key, off, len, tb, k, rows, out d, out whole)) { ok = false; break; }
                    dist[t] = d; fm |= bit; if (whole) wm |= bit;
                }
                if (!ok || fm == 0) continue;
                bool isDir = ix.IsDir(i);
                byte code = ix.ExtCode[i];
                if (filter != 0 && !Filters.AcceptCode(filter, isDir, code)) continue;
                if (q.Exts != null && !q.Exts.Contains(ix.Ext(i))) continue;
                int stem = StemLen(key, off, len, isDir, ix.ExtLen(i));
                int age = ix.MTime[i] > 0 ? now - ix.MTime[i] : -1;
                double sc = Score(key, off, len, stem, q, o, fm, dist, wm, age, isDir, Filters.DocBonusCode(code)) - 30;
                res.Add((float)sc, i);
            }
            return res.ToCands(true);
        }

        /// <summary>Compara usando textos (itens novos e histórico).</summary>
        static bool MatchStrings(string nameKey, string dirKey, bool isDir, string name, Query q, int filter, int age, out double score)
        {
            score = 0;
            string ext = isDir ? "" : ExtOf(name);
            byte code = Filters.Code(ext);
            if (!Filters.AcceptCode(filter, isDir, code)) return false;
            if (q.Exts != null && !q.Exts.Contains(ext)) return false;
            if (q.Tokens.Length == 0) { score = RecencyOnly(age); return true; }
            int ownMask = 0;
            for (int t = 0; t < q.Tokens.Length; t++)
            {
                if (nameKey.IndexOf(q.Tokens[t], StringComparison.Ordinal) >= 0) ownMask |= 1 << t;
                else if (dirKey.IndexOf(q.Tokens[t], StringComparison.Ordinal) < 0) return false;
            }
            if (ownMask == 0) return false;
            byte[] kb = Encoding.UTF8.GetBytes(nameKey);
            int stem = StemLen(kb, 0, kb.Length, isDir, ext.Length);
            score = Score(kb, 0, kb.Length, stem, q, ownMask, 0, null, 0, age, isDir, Filters.DocBonusCode(code));
            return true;
        }

        public static string ExtOf(string name)
        {
            int k = name.LastIndexOf('.');
            if (k <= 0 || k >= name.Length - 1 || name.Length - k > 11) return "";
            return name.Substring(k + 1).ToLowerInvariant();
        }

        static List<ResultItem> Finish(FileIndex ix, History hist, Query q, int filter, string scopePrefix, List<Cand> cands,
                                       HashSet<string> liveRem, bool fuzzy)
        {
            cands.Sort((a, b) => b.Score.CompareTo(a.Score));
            var items = new List<ResultItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int take = Math.Min(cands.Count, 400);
            for (int k = 0; k < take; k++)
            {
                var c = cands[k];
                ResultItem it;
                if (c.Id >= 0)
                {
                    it = new ResultItem
                    {
                        Path = ix.FullPath(c.Id), Name = ix.Name(c.Id), IsDir = ix.IsDir(c.Id),
                        Modified = FileIndex.FromMinutes(ix.MTime[c.Id]), Score = c.Score, Fuzzy = c.Fuzzy
                    };
                }
                else
                {
                    it = new ResultItem { Path = c.Live.Path, Name = c.Live.Name, IsDir = c.Live.IsDir, Modified = FileIndex.FromMinutes(c.Live.MTime), Score = c.Score };
                }
                if (LiveChanges.IsRemoved(it.Path, liveRem)) continue;
                if (!seen.Add(it.Path)) continue;
                it.Ext = it.IsDir ? "" : ExtOf(it.Name);
                History.Item h;
                if (hist != null && hist.TryGet(it.Path, out h)) { it.Score += History.Boost(h); it.Recent = true; }
                items.Add(it);
            }

            // itens do histórico que batem com a busca mas ficaram fora do corte
            if (hist != null && !fuzzy && q.Tokens.Length > 0)
            {
                int now = FileIndex.NowMinutes();
                foreach (var h in hist.All())
                {
                    if (seen.Contains(h.Path)) continue;
                    if (scopePrefix != null && !h.Path.StartsWith(scopePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (LiveChanges.IsRemoved(h.Path, liveRem)) continue;
                    string name = Path.GetFileName(h.Path.TrimEnd('\\'));
                    if (string.IsNullOrEmpty(name)) continue;
                    bool slow = Fs.MaybeSlow(h.Path);
                    bool isDir = !Path.HasExtension(name) && !slow && Directory.Exists(h.Path);
                    double sc;
                    if (!MatchStrings(Norm.Fold(name), Norm.Fold(Path.GetDirectoryName(h.Path) ?? ""), isDir, name, q, filter, -1, out sc)) continue;
                    if (!isDir && !slow && !File.Exists(h.Path)) continue;
                    seen.Add(h.Path);
                    items.Add(new ResultItem
                    {
                        Path = h.Path, Name = name, IsDir = isDir, Ext = isDir ? "" : ExtOf(name),
                        Modified = h.LastUtc.ToLocalTime(), Score = sc + History.Boost(h), Recent = true
                    });
                }
            }

            items.Sort((a, b) => b.Score.CompareTo(a.Score));
            if (items.Count > MaxShown) items.RemoveRange(MaxShown, items.Count - MaxShown);
            foreach (var it in items) it.Marks = Marks(it.Name, q);
            return items;
        }

        /// <summary>Trechos do nome a destacar (o texto dobrado tem o mesmo tamanho do original).</summary>
        public static List<int> Marks(string name, Query q)
        {
            var res = new List<int>();
            if (q.Tokens.Length == 0) return res;
            string f = Norm.Fold(name);
            var hit = new bool[f.Length];
            foreach (var t in q.Tokens)
            {
                int p = f.IndexOf(t, StringComparison.Ordinal);
                while (p >= 0)
                {
                    for (int i = p; i < p + t.Length && i < hit.Length; i++) hit[i] = true;
                    p = f.IndexOf(t, p + t.Length, StringComparison.Ordinal);
                }
            }
            int s = -1;
            for (int i = 0; i <= hit.Length; i++)
            {
                bool h = i < hit.Length && hit[i];
                if (h && s < 0) s = i;
                if (!h && s >= 0) { res.Add(s); res.Add(i - s); s = -1; }
            }
            return res;
        }
    }

    /// <summary>Evita esperar por discos lentos (rede, pen drive desconectado).</summary>
    static class Fs
    {
        static readonly Dictionary<char, bool> slow = new Dictionary<char, bool>();

        public static bool MaybeSlow(string p)
        {
            if (string.IsNullOrEmpty(p)) return true;
            if (p.StartsWith(@"\\")) return true;
            if (p.Length < 2 || p[1] != ':') return false;
            char d = char.ToUpperInvariant(p[0]);
            lock (slow)
            {
                bool s;
                if (slow.TryGetValue(d, out s)) return s;
                try
                {
                    var t = new DriveInfo(d.ToString()).DriveType;
                    s = t != DriveType.Fixed;
                }
                catch { s = true; }
                slow[d] = s;
                return s;
            }
        }
    }
}
