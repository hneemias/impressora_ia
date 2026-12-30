using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ImpressoraIA
{
    public static class Program
    {
        private static SpoolerServer _spooler;
        private static LocalHttpServer _http;
        private static JobManager _jobs;
        private static NotifyIcon _trayIcon;
        private static Control _uiMarshal;
        private static string _panelUrl = "http://127.0.0.1:8765";
        private static string _lastBalloonUrl = "";
        private static readonly object _spoolerLock = new object();
        private const string AppUserModelId = "ImpressoraIA.Desktop";

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

        private static void ConfigureWindowsAppIdentity()
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppUserModelId))
                {
                    if (key != null)
                    {
                        key.SetValue("DisplayName", "Impressora IA", RegistryValueKind.String);
                    }
                }
            }
            catch
            {
            }

            try
            {
                SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
            }
            catch
            {
            }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            ConfigureWindowsAppIdentity();

            // Essencial para conectar na API do Google Gemini no Windows 7 SP1
            ServicePointManager.SecurityProtocol =
                SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;

            bool noBrowser = false;
            bool noTray = false;
            int portOverride = 0;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--no-browser") noBrowser = true;
                else if (args[i] == "--no-tray") noTray = true;
                else if (args[i] == "--port" && i + 1 < args.Length)
                    int.TryParse(args[++i], out portOverride);
            }

            var cfg = ConfigStore.Load();
            int webPort = portOverride > 0 ? portOverride : cfg.web_port;
            string panelUrl = string.Format("http://127.0.0.1:{0}", webPort);

            bool createdNew;
            using (var mutex = new Mutex(true, "Local\\ImpressoraIA_SingleInstance_" + webPort, out createdNew))
            {
                if (!createdNew)
                {
                    if (!noBrowser) OpenUrl(panelUrl);
                    return;
                }

                AppPaths.EnsureAll();
                Logger.Info("Iniciando Impressora IA (.NET Native, OS=" + Environment.OSVersion + ", 64bitOS=" + Environment.Is64BitOperatingSystem + ")");

                _jobs = new JobManager();
                RestartSpooler(cfg);

                _http = new LocalHttpServer("127.0.0.1", webPort, _jobs, delegate { return _spooler; }, RestartSpooler);
                _http.Start();
                panelUrl = string.Format("http://127.0.0.1:{0}", _http.ActivePort);
                _panelUrl = panelUrl;
                _jobs.OnJobError = NotifyJobError;

                if (!noBrowser)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        Thread.Sleep(600);
                        OpenUrl(panelUrl);
                    });
                }

                if (noTray)
                {
                    var exitEvt = new ManualResetEvent(false);
                    Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e)
                    {
                        e.Cancel = true;
                        exitEvt.Set();
                    };
                    exitEvt.WaitOne();
                    Shutdown();
                }
                else
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    RunTrayLoop(panelUrl);
                }
            }
        }

        private static void RestartSpooler(AppConfig cfg)
        {
            lock (_spoolerLock)
            {
                if (_spooler != null) _spooler.Stop();
                _spooler = new SpoolerServer(cfg.listen_host, cfg.listen_port, delegate(byte[] data, string mime, string filename)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        _jobs.IngestJob(data, mime, filename, "virtual_printer", null, null, null);
                    });
                });
                _spooler.Start();
            }
        }

        private static void Shutdown()
        {
            Logger.Info("Encerrando Impressora IA...");
            try { if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); } } catch { }
            try { if (_http != null) _http.Stop(); } catch { }
            try { if (_spooler != null) _spooler.Stop(); } catch { }
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private static void NotifyJobError(PrintJob job)
        {
            if (job == null) return;
            try
            {
                var cfg = ConfigStore.Load();
                if (!cfg.tray_notifications) return;

                var tray = _trayIcon;
                var marshal = _uiMarshal;
                if (tray == null || marshal == null || marshal.IsDisposed) return;

                string title = !string.IsNullOrWhiteSpace(job.error_title) ? job.error_title : "Erro na impressão";
                if (title.Length > 63) title = title.Substring(0, 60) + "...";

                string msg = !string.IsNullOrWhiteSpace(job.error_message)
                    ? job.error_message
                    : "Ocorreu um erro ao processar a impressão.";
                if (!string.IsNullOrWhiteSpace(job.error_hint))
                    msg = msg + "\n" + job.error_hint;
                if (msg.Length > 240) msg = msg.Substring(0, 237) + "...";

                marshal.BeginInvoke((Action)delegate
                {
                    try
                    {
                        if (_trayIcon != null && _trayIcon.Visible)
                        {
                            _lastBalloonUrl = _panelUrl + "/fila";
                            _trayIcon.ShowBalloonTip(8000, title, msg, ToolTipIcon.Error);
                        }
                    }
                    catch
                    {
                    }
                });
            }
            catch
            {
            }
        }

        private static void RunTrayLoop(string panelUrl)
        {
            var uiMarshal = new Control();
            uiMarshal.CreateControl();
            _uiMarshal = uiMarshal;

            var menu = new ContextMenuStrip();
            var itemOpen = new ToolStripMenuItem("Abrir Painel (Fila & Preview)");
            itemOpen.Font = new Font(itemOpen.Font, FontStyle.Bold);
            itemOpen.Click += delegate { OpenUrl(panelUrl + "/fila"); };

            var itemCreator = new ToolStripMenuItem("Criar Layout com IA");
            itemCreator.Click += delegate { OpenUrl(panelUrl + "/criar-layout"); };

            var itemConfig = new ToolStripMenuItem("Configurações & Impressoras");
            itemConfig.Click += delegate { OpenUrl(panelUrl + "/configuracoes"); };

            var itemUpdate = new ToolStripMenuItem("Verificar atualização...");
            itemUpdate.Click += delegate { UpdateChecker.CheckInBackground(true, uiMarshal, _trayIcon, Shutdown); };

            var itemQuit = new ToolStripMenuItem("Encerrar");
            itemQuit.Click += delegate
            {
                Shutdown();
                Application.Exit();
            };

            menu.Items.Add(itemOpen);
            menu.Items.Add(itemCreator);
            menu.Items.Add(itemConfig);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(itemUpdate);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(itemQuit);

            _trayIcon = new NotifyIcon
            {
                Icon = CreateAppIcon(),
                Text = "Impressora IA — Conversor Térmico",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += delegate { OpenUrl(panelUrl + "/fila"); };
            _trayIcon.BalloonTipClicked += delegate
            {
                if (!string.IsNullOrWhiteSpace(_lastBalloonUrl))
                    OpenUrl(_lastBalloonUrl);
                else
                    OpenUrl(panelUrl + "/fila");
            };

            UpdateChecker.CheckInBackground(false, uiMarshal, _trayIcon, Shutdown);

            Application.Run();
        }

        private static Icon CreateAppIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var bg = new SolidBrush(Color.FromArgb(79, 70, 229)))
                    g.FillRectangle(bg, 2, 2, 28, 28);
                using (var white = new SolidBrush(Color.White))
                {
                    g.FillRectangle(white, 6, 12, 20, 10);
                    g.FillRectangle(white, 10, 6, 12, 6);
                    g.FillRectangle(white, 10, 19, 12, 8);
                }
                using (var green = new SolidBrush(Color.FromArgb(16, 185, 129)))
                    g.FillEllipse(green, 21, 14, 4, 4);

                IntPtr hIcon = bmp.GetHicon();
                return Icon.FromHandle(hIcon);
            }
        }
    }
}
