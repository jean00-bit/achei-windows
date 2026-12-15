using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Achei
{
    /// <summary>
    /// Mantém o índice: carrega do cache na hora (abre instantâneo), varre de novo em
    /// segundo plano com prioridade baixa, e o vigia de pastas cobre o que muda no meio tempo.
    /// Cache: %LOCALAPPDATA%\Achei\indice.bin
    /// </summary>
    sealed class IndexService : IDisposable
    {
        readonly Settings st;
        readonly string cacheFile;
        readonly object gate = new object();
        volatile FileIndex current;
        volatile bool scanning;
        bool pending;
        CancellationTokenSource scanCts;
        Timer timer;

        public readonly LiveChanges Live = new LiveChanges();
        public volatile int ScanProgress;
        public DateTime LastScanUtc;
        public event Action StatusChanged;
        public bool LaunchedAtStartup;

        public FileIndex Current { get { return current; } }
        public bool Scanning { get { return scanning; } }

        public IndexService(Settings st)
        {
            this.st = st;
            cacheFile = Path.Combine(Settings.Dir, "indice.bin");
        }

        public string[] Roots()
        {
            var list = new List<string>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try { if (d.DriveType == DriveType.Fixed && d.IsReady) list.Add(d.RootDirectory.FullName.TrimEnd('\\')); }
                    catch { }
                }
            }
            catch { }
            foreach (var r in st.ExtraRoots)
            {
                string t = (r ?? "").TrimEnd('\\');
                if (t.Length > 0 && !list.Any(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase))) list.Add(t);
            }
            return list.ToArray();
        }

        static bool SameRoots(string[] a, string[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        public void Start()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (File.Exists(cacheFile))
                    {
                        var ix = FileIndex.Load(cacheFile);
                        if (ix != null) { current = ix; LastScanUtc = ix.BuiltUtc; Raise(); }
                    }
                }
                catch (Exception ex) { Log.Error(ex); }
                Watch();
                var cur = current;
                bool must = cur == null || !SameRoots(cur.Roots, Roots());
                bool old = (DateTime.UtcNow - LastScanUtc).TotalHours > 6;
                if (must) Rescan();
                else if (old)
                {
                    // ao ligar o PC espera ele "assentar" antes de reler as pastas
                    if (LaunchedAtStartup) Thread.Sleep(120000);
                    Rescan();
                }
                timer = new Timer(__ => Periodic(), null, 10 * 60000, 10 * 60000);
            });
        }

        void Periodic()
        {
            var age = DateTime.UtcNow - LastScanUtc;
            if (!scanning && ((Live.Dirty && age.TotalMinutes > 45) || age.TotalHours > 6)) Rescan();
        }

        public void Rescan()
        {
            lock (gate)
            {
                if (scanning) { pending = true; return; }
                scanning = true;
            }
            var th = new Thread(ScanWork) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Achei indice" };
            th.Start();
            Raise();
        }

        void Watch()
        {
            try { Live.Watch(Scanner.WatchFolders(Roots(), st.IncludeSystem), st.IncludeSystem); } catch (Exception ex) { Log.Error(ex); }
        }

        void ScanWork()
        {
            Native.BackgroundMode(true);
            var start = DateTime.UtcNow;
            var cts = new CancellationTokenSource();
            scanCts = cts;
            try
            {
                var roots = Roots();
                var b = new IndexBuilder();
                var sw = Stopwatch.StartNew();
                long lastRaise = 0;
                foreach (var r in roots)
                {
                    string rp = r.EndsWith(":") ? r + "\\" : r;
                    if (!Directory.Exists(rp)) continue;
                    Scanner.Scan(b, r, st.IncludeSystem, cts.Token, n =>
                    {
                        ScanProgress = n;
                        if (sw.ElapsedMilliseconds - lastRaise > 400) { lastRaise = sw.ElapsedMilliseconds; Raise(); }
                    });
                    if (cts.IsCancellationRequested) return;
                }
                var ix = b.Build(roots, start);
                b = null;
                current = ix;
                Live.Trim(start);
                Live.Dirty = false;
                LastScanUtc = DateTime.UtcNow;
                ScanProgress = ix.Count;
                try { ix.Save(cacheFile); } catch (Exception ex) { Log.Error(ex); }
            }
            catch (Exception ex) { Log.Error(ex); }
            finally
            {
                bool again;
                lock (gate) { scanning = false; again = pending; pending = false; }
                Native.BackgroundMode(false);
                GC.Collect();
                Native.TrimMemory();
                Raise();
                if (again && !cts.IsCancellationRequested) Rescan();
            }
        }

        /// <summary>Inclui uma pasta que está fora do índice (pen drive, rede, pasta oculta).</summary>
        public void AddExtraRoot(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string t = path.TrimEnd('\\');
            if (!st.ExtraRoots.Any(x => string.Equals(x.TrimEnd('\\'), t, StringComparison.OrdinalIgnoreCase)))
            {
                st.ExtraRoots.Add(t);
                st.Save();
            }
            Reconfigure();
        }

        public void Reconfigure()
        {
            Watch();
            Rescan();
        }

        void Raise()
        {
            var h = StatusChanged;
            if (h != null) try { h(); } catch { }
        }

        public void Dispose()
        {
            try { if (timer != null) timer.Dispose(); } catch { }
            try { var c = scanCts; if (c != null) c.Cancel(); } catch { }
            Live.Dispose();
        }
    }

    /// <summary>Uma única linha de execução para as buscas: só a mais recente importa.</summary>
    sealed class SearchWorker
    {
        readonly object gate = new object();
        readonly AutoResetEvent ev = new AutoResetEvent(false);
        Action pending;

        public SearchWorker()
        {
            var th = new Thread(Loop) { IsBackground = true, Name = "Achei busca", Priority = ThreadPriority.AboveNormal };
            th.Start();
        }

        public void Post(Action a)
        {
            lock (gate) pending = a;
            ev.Set();
        }

        void Loop()
        {
            while (true)
            {
                ev.WaitOne();
                Action a;
                lock (gate) { a = pending; pending = null; }
                if (a == null) continue;
                try { a(); } catch (Exception ex) { Log.Error(ex); }
            }
        }
    }
}
