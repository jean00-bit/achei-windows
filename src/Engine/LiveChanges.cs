using System;
using System.Collections.Generic;
using System.IO;

namespace Achei
{
    sealed class LiveEntry
    {
        public string Path, Name, Key, DirKey;
        public bool IsDir;
        public int MTime;
        public DateTime At;
    }

    /// <summary>
    /// Vigia as pastas e guarda o que foi criado/apagado desde a última varredura,
    /// para o resultado já aparecer na hora, sem esperar reindexar.
    /// </summary>
    sealed class LiveChanges : IDisposable
    {
        readonly object gate = new object();
        readonly Dictionary<string, LiveEntry> added = new Dictionary<string, LiveEntry>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, DateTime> removed = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        bool includeSystem;

        public volatile bool Dirty;
        public event Action Overflow;

        public void Watch(IEnumerable<string> roots, bool includeSys)
        {
            StopWatching();
            includeSystem = includeSys;
            foreach (var root in roots)
            {
                try
                {
                    string rp = root.EndsWith(":") ? root + "\\" : root; // "C:" sozinho seria a pasta atual
                    if (!Directory.Exists(rp)) continue;
                    var w = new FileSystemWatcher(rp)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                        InternalBufferSize = 64 * 1024
                    };
                    w.Created += (s, e) => OnCreated(e.FullPath);
                    w.Deleted += (s, e) => OnDeleted(e.FullPath);
                    w.Renamed += (s, e) => { OnDeleted(e.OldFullPath); OnCreated(e.FullPath); if (Directory.Exists(e.FullPath)) Dirty = true; };
                    w.Error += (s, e) => { Dirty = true; var o = Overflow; if (o != null) o(); };
                    w.EnableRaisingEvents = true;
                    watchers.Add(w);
                }
                catch { }
            }
        }

        void StopWatching()
        {
            foreach (var w in watchers) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
            watchers.Clear();
        }

        public void OnCreated(string path)
        {
            try
            {
                if (Scanner.IsExcludedPath(path, includeSystem)) return;
                string name = Path.GetFileName(path);
                if (string.IsNullOrEmpty(name)) return;
                FileAttributes attr;
                try { attr = File.GetAttributes(path); } catch { return; } // sumiu antes de olharmos
                if (!includeSystem && (attr & FileAttributes.Hidden) != 0) return;
                bool dir = (attr & FileAttributes.Directory) != 0;
                var e = new LiveEntry
                {
                    Path = path,
                    Name = name,
                    Key = Norm.Fold(name),
                    DirKey = Norm.Fold(Path.GetDirectoryName(path) ?? ""),
                    IsDir = dir,
                    MTime = FileIndex.NowMinutes(),
                    At = DateTime.UtcNow
                };
                bool overflow = false;
                lock (gate)
                {
                    removed.Remove(path);
                    added[path] = e;
                    if (added.Count > 4000) { Dirty = true; overflow = true; added.Clear(); }
                }
                if (overflow) { var o = Overflow; if (o != null) o(); }
            }
            catch { }
        }

        public void OnDeleted(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string prefix = path.TrimEnd('\\', '/') + FileIndex.Sep;
            lock (gate)
            {
                removed[path] = DateTime.UtcNow;
                if (removed.Count > 20000) { removed.Clear(); Dirty = true; }
                if (added.Remove(path) || Path.HasExtension(path)) return;
                List<string> kill = null;
                foreach (var k in added.Keys) if (k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) (kill ?? (kill = new List<string>())).Add(k);
                if (kill != null) foreach (var k in kill) added.Remove(k);
            }
        }

        public void Snapshot(out List<LiveEntry> add, out HashSet<string> rem)
        {
            lock (gate)
            {
                add = new List<LiveEntry>(added.Values);
                rem = new HashSet<string>(removed.Keys, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>Depois de uma varredura completa, descarta o que ela já incluiu.</summary>
        public void Trim(DateTime scanStartUtc)
        {
            lock (gate)
            {
                var oldAdd = new List<string>();
                foreach (var kv in added) if (kv.Value.At < scanStartUtc) oldAdd.Add(kv.Key);
                foreach (var k in oldAdd) added.Remove(k);
                var old = new List<string>();
                foreach (var kv in removed) if (kv.Value < scanStartUtc) old.Add(kv.Key);
                foreach (var k in old) removed.Remove(k);
            }
        }

        /// <summary>O caminho (ou alguma pasta acima dele) foi apagado?</summary>
        public static bool IsRemoved(string path, HashSet<string> rem)
        {
            if (rem == null || rem.Count == 0) return false;
            string p = path;
            while (!string.IsNullOrEmpty(p))
            {
                if (rem.Contains(p)) return true;
                int k = p.LastIndexOfAny(new[] { '\\', '/' });
                if (k <= 0) break;
                p = p.Substring(0, k);
            }
            return false;
        }

        public void Dispose() { StopWatching(); }
    }
}
