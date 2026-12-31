using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Achei")]
[assembly: AssemblyDescription("Achei - busca rápida de arquivos")]
[assembly: AssemblyProduct("Achei")]
[assembly: AssemblyCompany("Zakar")]
[assembly: AssemblyCopyright("Jean - 2026")]
[assembly: AssemblyVersion("2.1.10.0")]
[assembly: AssemblyFileVersion("2.1.10.0")]

namespace Achei
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--preview") { Preview.Run(args[1]); return 0; }
            bool startup = args.Contains("--startup");

            bool created;
            var mutex = new Mutex(true, @"Local\Achei.Instancia", out created);
            if (!created)
            {
                // já está aberto: só pede para mostrar a busca
                if (!startup) try { using (var ev = EventWaitHandle.OpenExisting(@"Local\Achei.Mostrar")) ev.Set(); } catch { }
                return 0;
            }
            var showEv = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Achei.Mostrar");

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Log.Error(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error(e.ExceptionObject as Exception);

            try { Application.Run(new AppCore(startup, showEv)); }
            catch (Exception ex)
            {
                Log.Error(ex);
                MessageBox.Show("O Achei encontrou um problema ao iniciar:\n\n" + ex.Message, "Achei", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            GC.KeepAlive(mutex);
            return 0;
        }
    }

    /// <summary>Liga tudo: índice, bolinha, janela, bandeja, atalho de teclado.</summary>
    sealed class AppCore : ApplicationContext
    {
        public readonly Settings St;
        public readonly History Hist;
        public readonly IndexService Svc;
        readonly BubbleWindow bubble;
        readonly SearchWindow search;
        readonly NotifyIcon tray;
        readonly HotkeyWindow hotkey;
        readonly Icon appIcon;
        readonly EventWaitHandle showEv;

        public AppCore(bool startup, EventWaitHandle showEv)
        {
            this.showEv = showEv;
            Directory.CreateDirectory(Settings.Dir);
            St = Settings.Load();
            Hist = new History(Path.Combine(Settings.Dir, "historico.txt"));
            Svc = new IndexService(St) { LaunchedAtStartup = startup };

            appIcon = LoadIcon();
            search = new SearchWindow(this);
            var unused = search.Handle; // cria a janela já (para receber avisos do índice)

            bubble = new BubbleWindow(St);
            bubble.Indexing = () => Svc.Current == null && Svc.Scanning;
            bubble.SearchOpen = () => search.IsOpen;
            bubble.OurWindows = () => new[] { bubble.Handle, search.Handle };
            bubble.Clicked += () => { if (search.IsOpen) search.HidePanel(); else OpenSearch(true); };
            bubble.HoverOpen += () => OpenSearch(true);
            search.BubbleRect = () => bubble.Visible ? bubble.ScreenRect : Rectangle.Empty;
            bubble.DragStarted += () => search.HidePanel();
            bubble.RightClicked += () => ShowMainMenu(Cursor.Position);

            tray = new NotifyIcon { Icon = appIcon, Text = "Achei — busca de arquivos (Ctrl+Alt+Espaço)", Visible = true };
            var trayMenu = DarkMenu.Create();
            trayMenu.Opening += (s, e) => { FillMainMenu(trayMenu); e.Cancel = false; };
            FillMainMenu(trayMenu);
            tray.ContextMenuStrip = trayMenu;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) OpenSearch(false); };

            hotkey = new HotkeyWindow();
            hotkey.Pressed += () => OpenSearch(false);
            if (!hotkey.Register(0x2 | 0x1, 0x20)) Log.Error(new Exception("Não foi possível registrar Ctrl+Alt+Espaço (outro programa já usa)."));

            Svc.Start();
            bubble.Start();

            var th = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        showEv.WaitOne();
                        search.BeginInvoke((Action)(() => OpenSearch(false)));
                    }
                    catch { return; }
                }
            }) { IsBackground = true, Name = "Achei sinal" };
            th.Start();

            if (!St.Welcomed)
            {
                St.Welcomed = true;
                St.Save();
                tray.ShowBalloonTip(8000, "O Achei está pronto",
                    "Passe o mouse na bolinha de vidro ou aperte Ctrl+Alt+Espaço. Na primeira vez ele lê os nomes das suas pastas em segundo plano.",
                    ToolTipIcon.None);
            }
            if (!startup)
            {
                var t = new System.Windows.Forms.Timer { Interval = 450 };
                t.Tick += (s, e) => { t.Stop(); t.Dispose(); OpenSearch(!bubble.UserHidden); };
                t.Start();
            }
        }

        void OpenSearch(bool fromBubble)
        {
            search.Open(fromBubble && bubble.Visible ? bubble.ScreenRect : (Rectangle?)null);
        }

        void ShowMainMenu(Point at)
        {
            var m = DarkMenu.Create();
            FillMainMenu(m);
            Native.ForceForeground(hotkey.Handle); // faz o menu fechar ao clicar fora
            m.Closed += (s, e) => search.BeginInvoke((Action)m.Dispose);
            m.Show(at);
        }

        void FillMainMenu(ContextMenuStrip m)
        {
            m.Items.Clear();
            m.Items.Add(DarkMenu.Item("Procurar   (Ctrl+Alt+Espaço)", () => OpenSearch(!bubble.UserHidden), false, true));
            m.Items.Add(new ToolStripSeparator());

            var where = DarkMenu.Item("Onde procurar", null);
            where.DropDown = DarkMenu.Create();
            search.FillScopeMenu(where.DropDownItems);
            m.Items.Add(where);

            m.Items.Add(DarkMenu.Item("Abrir ao passar o mouse", () => { St.HoverOpen = !St.HoverOpen; St.Save(); }, St.HoverOpen));
            m.Items.Add(DarkMenu.Item("Mostrar a bolinha flutuante", () => bubble.SetUserHidden(!bubble.UserHidden), !bubble.UserHidden));
            m.Items.Add(DarkMenu.Item("Iniciar junto com o Windows", () => Startup.Enabled = !Startup.Enabled, Startup.Enabled));
            m.Items.Add(DarkMenu.Item("Incluir pastas do sistema e programas", () =>
            {
                St.IncludeSystem = !St.IncludeSystem;
                St.Save();
                Svc.Reconfigure();
            }, St.IncludeSystem));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(DarkMenu.Item("Atualizar o índice agora", () => Svc.Rescan()));
            m.Items.Add(DarkMenu.Item("Sair do Achei", Quit));
        }

        static Icon LoadIcon()
        {
            try
            {
                var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Achei.ico");
                if (s != null) return new Icon(s, SystemInformation.SmallIconSize);
            }
            catch { }
            using (var b = Gfx.RenderAppIcon(32)) return Icon.FromHandle(b.GetHicon());
        }

        void Quit()
        {
            try { tray.Visible = false; } catch { }
            try { St.Save(); } catch { }
            try { Svc.Dispose(); } catch { }
            try { hotkey.Dispose(); } catch { }
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { tray.Dispose(); } catch { }
                try { bubble.Dispose(); search.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
