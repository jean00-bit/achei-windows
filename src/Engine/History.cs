using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Achei
{
    /// <summary>
    /// Lembra o que foi aberto pelo Achei. Arquivos que você abre com frequência
    /// sobem no ranking. Formato do arquivo: vezes \t ticks-UTC \t caminho (uma linha cada).
    /// </summary>
    sealed class History
    {
        public sealed class Item { public string Path; public int Count; public DateTime LastUtc; }

        readonly Dictionary<string, Item> map = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        readonly string file;
        readonly object gate = new object();

        public History(string file)
        {
            this.file = file;
            try
            {
                if (file == null || !File.Exists(file)) return;
                foreach (var line in File.ReadAllLines(file, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p.Length != 3) continue;
                    int c; long t;
                    if (!int.TryParse(p[0], out c) || !long.TryParse(p[1], out t)) continue;
                    map[p[2]] = new Item { Path = p[2], Count = c, LastUtc = new DateTime(t, DateTimeKind.Utc) };
                }
            }
            catch { }
        }

        public void Touch(string path)
        {
            lock (gate)
            {
                Item it;
                if (!map.TryGetValue(path, out it)) { it = new Item { Path = path }; map[path] = it; }
                it.Count++;
                it.LastUtc = DateTime.UtcNow;
                if (map.Count > 300)
                    foreach (var old in map.Values.OrderBy(x => x.LastUtc).Take(map.Count - 300).ToList()) map.Remove(old.Path);
                Save();
            }
        }

        public void Forget(string path)
        {
            lock (gate) { if (map.Remove(path)) Save(); }
        }

        void Save()
        {
            if (file == null) return;
            try
            {
                var sb = new StringBuilder();
                foreach (var it in map.Values) sb.Append(it.Count).Append('\t').Append(it.LastUtc.Ticks).Append('\t').Append(it.Path).Append('\n');
                File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        public List<Item> All()
        {
            lock (gate) return map.Values.Select(x => new Item { Path = x.Path, Count = x.Count, LastUtc = x.LastUtc }).ToList();
        }

        public bool TryGet(string path, out Item it)
        {
            lock (gate) return map.TryGetValue(path, out it);
        }

        public List<Item> Recent(int n)
        {
            lock (gate) return map.Values.OrderByDescending(x => x.LastUtc).Take(n).ToList();
        }

        /// <summary>Bônus no ranking para o que já foi aberto antes.</summary>
        public static double Boost(Item it)
        {
            if (it == null) return 0;
            double b = 14 + 5 * Math.Min(it.Count, 5);
            double days = (DateTime.UtcNow - it.LastUtc).TotalDays;
            if (days < 2) b += 10; else if (days < 14) b += 5;
            return b;
        }
    }
}
