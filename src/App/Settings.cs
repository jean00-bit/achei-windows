using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace Achei
{
    /// <summary>
    /// Preferências em %LOCALAPPDATA%\Achei\config.ini (chave=valor; listas separadas por |).
    /// Ex.: BubbleX=1830 / Scope=C:\Users\Exemplo\Documents / HoverOpen=1
    /// </summary>
    sealed class Settings
    {
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Achei");
        static string FilePath { get { return Path.Combine(Dir, "config.ini"); } }

        public int BubbleX = int.MinValue, BubbleY = int.MinValue;
        public string Scope = "";
        public List<string> RecentScopes = new List<string>();
        public List<string> ExtraRoots = new List<string>();
        public bool HoverOpen = true, IncludeSystem, BubbleHidden, Welcomed;
        public int HoverDelay = 300, LastFilter;
        bool hoverV2;

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int k = line.IndexOf('=');
                    if (k <= 0) continue;
                    string key = line.Substring(0, k).Trim(), val = line.Substring(k + 1);
                    int n;
                    switch (key)
                    {
                        case "BubbleX": if (int.TryParse(val, out n)) s.BubbleX = n; break;
                        case "BubbleY": if (int.TryParse(val, out n)) s.BubbleY = n; break;
                        case "Scope": s.Scope = val; break;
                        case "RecentScopes": s.RecentScopes = Split(val); break;
                        case "ExtraRoots": s.ExtraRoots = Split(val); break;
                        case "HoverOpen": s.HoverOpen = val == "1"; break;
                        case "HoverOpenV2": s.hoverV2 = val == "1"; break;
                        case "IncludeSystem": s.IncludeSystem = val == "1"; break;
                        case "BubbleHidden": s.BubbleHidden = val == "1"; break;
                        case "Welcomed": s.Welcomed = val == "1"; break;
                        case "HoverDelay": if (int.TryParse(val, out n)) s.HoverDelay = Math.Max(80, Math.Min(2000, n)); break;
                        case "LastFilter": if (int.TryParse(val, out n) && n >= 0 && n < Filters.Names.Length) s.LastFilter = n; break;
                    }
                }
            }
            catch { }
            if (!s.hoverV2) { s.HoverOpen = true; s.HoverDelay = Math.Min(s.HoverDelay, 250); s.hoverV2 = true; } // 2.1.1: liga o abrir ao passar o mouse
            return s;
        }

        static List<string> Split(string v)
        {
            return v.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var sb = new StringBuilder();
                sb.Append("BubbleX=").Append(BubbleX).Append('\n');
                sb.Append("BubbleY=").Append(BubbleY).Append('\n');
                sb.Append("Scope=").Append(Scope).Append('\n');
                sb.Append("RecentScopes=").Append(string.Join("|", RecentScopes)).Append('\n');
                sb.Append("ExtraRoots=").Append(string.Join("|", ExtraRoots)).Append('\n');
                sb.Append("HoverOpen=").Append(HoverOpen ? 1 : 0).Append('\n');
                sb.Append("HoverDelay=").Append(HoverDelay).Append('\n');
                sb.Append("HoverOpenV2=1\n");
                sb.Append("IncludeSystem=").Append(IncludeSystem ? 1 : 0).Append('\n');
                sb.Append("BubbleHidden=").Append(BubbleHidden ? 1 : 0).Append('\n');
                sb.Append("Welcomed=").Append(Welcomed ? 1 : 0).Append('\n');
                sb.Append("LastFilter=").Append(LastFilter).Append('\n');
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        public void RememberScope(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            RecentScopes.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase));
            RecentScopes.Insert(0, path);
            if (RecentScopes.Count > 6) RecentScopes.RemoveRange(6, RecentScopes.Count - 6);
        }
    }

    /// <summary>Iniciar junto com o Windows (registro do usuário, sem precisar de administrador).</summary>
    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool Enabled
        {
            get
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("Achei") != null; }
                catch { return false; }
            }
            set
            {
                try
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        if (value) k.SetValue("Achei", "\"" + System.Windows.Forms.Application.ExecutablePath + "\" --startup");
                        else k.DeleteValue("Achei", false);
                    }
                }
                catch { }
            }
        }
    }

    static class Log
    {
        public static void Error(Exception ex)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                string f = Path.Combine(Settings.Dir, "erros.log");
                if (File.Exists(f) && new FileInfo(f).Length > 512 * 1024) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + ex + "\r\n\r\n", Encoding.UTF8);
            }
            catch { }
        }
    }
}
