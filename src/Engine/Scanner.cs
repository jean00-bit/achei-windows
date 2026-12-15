using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Achei
{
    /// <summary>Varre as pastas e alimenta o índice. Pula pastas de sistema e lixo.</summary>
    static class Scanner
    {
        static readonly HashSet<string> SkipAnywhere = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", ".git", ".svn", ".hg", "__pycache__", "$Recycle.Bin", "System Volume Information",
            ".vs", ".idea", ".gradle", ".nuget", ".cache", ".tmp.drivedownload", ".tmp.driveupload", "AppData"
        };

        static readonly HashSet<string> SkipAtDriveRoot = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Recovery", "PerfLogs", "$WinREAgent",
            "$SysReset", "$Windows.~BT", "$Windows.~WS", "Windows.old", "MSOCache", "Config.Msi", "OneDriveTemp",
            "ESD", "$GetCurrent", "inetpub", "Intel", "AMD", "NVIDIA", "XboxGames", "msys64", "cygwin64"
        };

        public static bool SkipFileName(string nm)
        {
            return nm.StartsWith("~$") || nm.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                || nm.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || nm.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsDriveRoot(string root)
        {
            return root.Length <= 3 && root.Length >= 2 && root[1] == ':';
        }

        /// <summary>Usado pelo vigia de mudanças: o caminho fica fora do índice?</summary>
        public static bool IsExcludedPath(string full, bool includeSystem)
        {
            if (string.IsNullOrEmpty(full)) return true;
            string name = Path.GetFileName(full);
            if (SkipFileName(name)) return true;
            if (includeSystem) return false;
            var parts = full.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (SkipAnywhere.Contains(parts[i])) return true;
                if (i == 1 && parts[0].EndsWith(":") && SkipAtDriveRoot.Contains(parts[i])) return true;
            }
            return false;
        }

        /// <summary>
        /// Pastas que o vigia acompanha: as pastas de primeiro nível de cada disco (menos as do sistema),
        /// e dentro de "Users" só o seu perfil, sem AppData. Assim ele não fica soterrado pelo
        /// que o Windows e os navegadores gravam o tempo todo.
        /// </summary>
        public static List<string> WatchFolders(IEnumerable<string> roots, bool includeSystem)
        {
            var list = new List<string>();
            string profile = "";
            try { profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\'); } catch { }
            foreach (var r in roots)
            {
                if (!IsDriveRoot(r)) { list.Add(r); continue; }
                if (includeSystem) { list.Add(r); continue; }
                string rp = r.TrimEnd('\\') + "\\";
                try
                {
                    foreach (var d in new DirectoryInfo(rp).EnumerateDirectories())
                    {
                        try
                        {
                            if ((d.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0) continue;
                            if (SkipAtDriveRoot.Contains(d.Name) || SkipAnywhere.Contains(d.Name)) continue;
                            if (d.Name.Equals("Users", StringComparison.OrdinalIgnoreCase))
                            {
                                if (profile.Length > 0 && profile.StartsWith(d.FullName, StringComparison.OrdinalIgnoreCase) && Directory.Exists(profile))
                                    foreach (var u in new DirectoryInfo(profile).EnumerateDirectories())
                                        if ((u.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) == 0 && !SkipAnywhere.Contains(u.Name)) list.Add(u.FullName);
                                string pub = Path.Combine(d.FullName, "Public");
                                if (Directory.Exists(pub)) list.Add(pub);
                                continue;
                            }
                            list.Add(d.FullName);
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return list;
        }

        public static void Scan(IndexBuilder b, string root, bool includeSystem, CancellationToken ct, Action<int> progress)
        {
            string rootName = root.TrimEnd('\\', '/');
            if (rootName.Length == 0) rootName = root;
            long ft = 0;
            try { ft = Directory.GetLastWriteTimeUtc(root).ToFileTimeUtc(); } catch { }
            int rootId = b.Add(-1, rootName, true, ft);
            if (Native.IsWindows) ScanWin(b, rootName, rootId, includeSystem, IsDriveRoot(root), ct, progress);
            else ScanGeneric(b, rootName, rootId, includeSystem, ct, progress);
        }

        struct Pending { public string Path; public int Id; public int Depth; }

        static void ScanWin(IndexBuilder b, string rootPath, int rootId, bool includeSystem, bool driveRoot, CancellationToken ct, Action<int> progress)
        {
            const int FindExInfoBasic = 1, FindExSearchNameMatch = 0, FIND_FIRST_EX_LARGE_FETCH = 2;
            var stack = new Stack<Pending>();
            stack.Push(new Pending { Path = rootPath, Id = rootId, Depth = 0 });
            int lastReport = 0;
            while (stack.Count > 0)
            {
                if (ct.IsCancellationRequested) return;
                var cur = stack.Pop();
                string pattern = cur.Path + "\\*";
                if (pattern.Length >= 240)
                    pattern = cur.Path.StartsWith(@"\\") ? @"\\?\UNC\" + cur.Path.Substring(2) + "\\*" : @"\\?\" + pattern;
                Native.WIN32_FIND_DATAW d;
                IntPtr h = Native.FindFirstFileExW(pattern, FindExInfoBasic, out d, FindExSearchNameMatch, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
                if (h == Native.INVALID_HANDLE || h == IntPtr.Zero) continue;
                try
                {
                    do
                    {
                        string nm = d.cFileName;
                        if (nm == "." || nm == ".." || string.IsNullOrEmpty(nm)) continue;
                        uint a = d.dwFileAttributes;
                        bool dir = (a & 0x10) != 0;
                        if (!includeSystem && (a & 0x2) != 0) continue; // oculto (AppData, Lixeira, etc.)
                        long ft = ((long)d.ftLastWriteTime.High << 32) | d.ftLastWriteTime.Low;
                        if (dir)
                        {
                            if ((a & 0x400) != 0 && (d.dwReserved0 == 0xA0000003 || d.dwReserved0 == 0xA000000C)) continue; // atalhos de pasta (evita voltas)
                            if (!includeSystem && (SkipAnywhere.Contains(nm) || (cur.Depth == 0 && driveRoot && SkipAtDriveRoot.Contains(nm)))) continue;
                            int id = b.Add(cur.Id, nm, true, ft);
                            stack.Push(new Pending { Path = cur.Path + "\\" + nm, Id = id, Depth = cur.Depth + 1 });
                        }
                        else
                        {
                            if (SkipFileName(nm)) continue;
                            b.Add(cur.Id, nm, false, ft);
                        }
                    } while (Native.FindNextFileW(h, out d));
                }
                finally { Native.FindClose(h); }

                if (progress != null && b.Count - lastReport > 4096) { lastReport = b.Count; progress(b.Count); }
            }
        }

        // Versão genérica (testes fora do Windows / reserva).
        static void ScanGeneric(IndexBuilder b, string rootPath, int rootId, bool includeSystem, CancellationToken ct, Action<int> progress)
        {
            var stack = new Stack<Pending>();
            stack.Push(new Pending { Path = rootPath, Id = rootId, Depth = 0 });
            while (stack.Count > 0)
            {
                if (ct.IsCancellationRequested) return;
                var cur = stack.Pop();
                IEnumerable<FileSystemInfo> items;
                try { items = new DirectoryInfo(cur.Path).EnumerateFileSystemInfos(); } catch { continue; }
                try
                {
                    foreach (var fi in items)
                    {
                        string nm = fi.Name;
                        bool dir = (fi.Attributes & FileAttributes.Directory) != 0;
                        if (!includeSystem && ((fi.Attributes & FileAttributes.Hidden) != 0 || nm.StartsWith("."))) continue;
                        long ft = 0; try { ft = fi.LastWriteTimeUtc.ToFileTimeUtc(); } catch { }
                        if (dir)
                        {
                            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if (!includeSystem && SkipAnywhere.Contains(nm)) continue;
                            int id = b.Add(cur.Id, nm, true, ft);
                            stack.Push(new Pending { Path = Path.Combine(cur.Path, nm), Id = id, Depth = cur.Depth + 1 });
                        }
                        else
                        {
                            if (SkipFileName(nm)) continue;
                            b.Add(cur.Id, nm, false, ft);
                        }
                    }
                }
                catch { }
                if (progress != null) progress(b.Count);
            }
        }
    }
}
