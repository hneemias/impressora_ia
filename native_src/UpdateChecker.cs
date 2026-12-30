using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ImpressoraIA
{
    public class ReleaseInfo
    {
        public string TagName { get; set; }
        public Version ParsedVersion { get; set; }
        public string HtmlUrl { get; set; }
        public string AssetName { get; set; }
        public string DownloadUrl { get; set; }
    }

    public static class UpdateChecker
    {
        public const string CurrentVersion = "1.4.3";
        private const string LatestReleaseApiUrl = "https://api.github.com/repos/hneemias/impressora_ia/releases/latest";

        private static UpdateToastForm _activeToast;

        public static bool IsWindows10OrHigher()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        object majorObj = key.GetValue("CurrentMajorVersionNumber");
                        if (majorObj != null && Convert.ToInt32(majorObj) >= 10)
                            return true;

                        object buildObj = key.GetValue("CurrentBuildNumber") ?? key.GetValue("CurrentBuild");
                        int build;
                        if (buildObj != null && int.TryParse(Convert.ToString(buildObj), out build) && build >= 10240)
                            return true;
                    }
                }
            }
            catch
            {
            }
            return Environment.OSVersion.Version.Major >= 10;
        }

        public static Version ParseVersion(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new Version(0, 0, 0);
            string clean = raw.Trim().TrimStart('v', 'V');
            int dashIdx = clean.IndexOf('-');
            if (dashIdx >= 0) clean = clean.Substring(0, dashIdx);
            Version v;
            if (Version.TryParse(clean, out v)) return v;
            return new Version(0, 0, 0);
        }

        public static ReleaseInfo FetchLatestRelease()
        {
            var req = (HttpWebRequest)WebRequest.Create(LatestReleaseApiUrl);
            req.Method = "GET";
            req.UserAgent = "ImpressoraIA/" + CurrentVersion;
            req.Accept = "application/vnd.github+json";
            req.Timeout = 15000;

            string json;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                json = reader.ReadToEnd();
            }

            var root = JsonHelper.Deserialize<Dictionary<string, object>>(json);
            if (root == null || !root.ContainsKey("tag_name")) return null;

            string tag = Convert.ToString(root["tag_name"]) ?? "";
            string htmlUrl = root.ContainsKey("html_url") ? Convert.ToString(root["html_url"]) : "https://github.com/hneemias/impressora_ia/releases/latest";

            bool isWin10Plus = IsWindows10OrHigher();
            string preferredAsset = isWin10Plus ? "ImpressoraIA_Win11_Setup.exe" : "ImpressoraIA_Win7_32_64_Setup.exe";
            string fallbackAsset = isWin10Plus ? "ImpressoraIA_Win7_32_64_Setup.exe" : "ImpressoraIA_Win11_Setup.exe";

            string chosenName = "";
            string chosenUrl = "";

            if (root.ContainsKey("assets"))
            {
                var assets = root["assets"] as ArrayList;
                if (assets != null)
                {
                    foreach (var obj in assets)
                    {
                        var a = obj as Dictionary<string, object>;
                        if (a == null) continue;
                        string name = a.ContainsKey("name") ? Convert.ToString(a["name"]) : "";
                        string dl = a.ContainsKey("browser_download_url") ? Convert.ToString(a["browser_download_url"]) : "";
                        if (string.Equals(name, preferredAsset, StringComparison.OrdinalIgnoreCase))
                        {
                            chosenName = name;
                            chosenUrl = dl;
                            break;
                        }
                        if (string.IsNullOrEmpty(chosenUrl) && string.Equals(name, fallbackAsset, StringComparison.OrdinalIgnoreCase))
                        {
                            chosenName = name;
                            chosenUrl = dl;
                        }
                    }
                }
            }

            return new ReleaseInfo
            {
                TagName = tag,
                ParsedVersion = ParseVersion(tag),
                HtmlUrl = htmlUrl,
                AssetName = chosenName,
                DownloadUrl = chosenUrl
            };
        }

        public static void CheckInBackground(bool manual, Control uiMarshal, NotifyIcon trayIcon, Action onShutdownForUpdate)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (!manual) Thread.Sleep(4000);

                    ReleaseInfo latest = FetchLatestRelease();
                    if (latest == null || latest.ParsedVersion == null)
                    {
                        if (manual) ShowTrayBalloon(trayIcon, "Atualização", "Não foi possível verificar atualizações agora.", ToolTipIcon.Warning);
                        return;
                    }

                    Version current = ParseVersion(CurrentVersion);
                    if (latest.ParsedVersion <= current)
                    {
                        if (manual)
                            ShowTrayBalloon(trayIcon, "Sistema atualizado", string.Format("Você já está na versão mais recente (v{0}).", CurrentVersion), ToolTipIcon.Info);
                        return;
                    }

                    if (!manual)
                    {
                        var cfg = ConfigStore.Load();
                        if (!string.IsNullOrWhiteSpace(cfg.skipped_update_version) &&
                            string.Equals(cfg.skipped_update_version.Trim(), latest.TagName.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }
                    }

                    if (uiMarshal != null && !uiMarshal.IsDisposed)
                    {
                        uiMarshal.BeginInvoke((Action)delegate
                        {
                            ShowUpdateToast(latest, onShutdownForUpdate);
                        });
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn("Falha ao verificar atualização: " + ex.Message);
                    if (manual)
                    {
                        var friendly = ErrorFormatter.ClassifyError(ex, "gemini", "");
                        string msg = friendly.Code == "NETWORK_OFFLINE"
                            ? "Sem conexão com a internet para verificar atualizações."
                            : friendly.Message;
                        ShowTrayBalloon(trayIcon, "Atualização", msg, ToolTipIcon.Warning);
                    }
                }
            });
        }

        private static void ShowTrayBalloon(NotifyIcon trayIcon, string title, string text, ToolTipIcon icon)
        {
            if (trayIcon == null) return;
            try { trayIcon.ShowBalloonTip(4000, title, text, icon); } catch { }
        }

        private static void ShowUpdateToast(ReleaseInfo release, Action onShutdownForUpdate)
        {
            if (_activeToast != null && !_activeToast.IsDisposed)
            {
                _activeToast.Activate();
                return;
            }
            _activeToast = new UpdateToastForm(release, onShutdownForUpdate);
            _activeToast.Show();
        }
    }

    internal class UpdateToastForm : Form
    {
        private readonly ReleaseInfo _release;
        private readonly Action _onShutdownForUpdate;
        private readonly Button _btnYes;
        private readonly Button _btnNo;
        private readonly Button _btnSkip;
        private readonly Label _lblStatus;
        private readonly ProgressBar _progress;

        public UpdateToastForm(ReleaseInfo release, Action onShutdownForUpdate)
        {
            _release = release;
            _onShutdownForUpdate = onShutdownForUpdate;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.White;
            Size = new Size(390, 178);

            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);

            // Borda sutil
            Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(Color.FromArgb(203, 213, 225), 1))
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                using (var accent = new SolidBrush(Color.FromArgb(79, 70, 229)))
                    e.Graphics.FillRectangle(accent, 0, 0, Width, 4);
            };

            var lblTitle = new Label
            {
                Text = "Atualização disponível — " + release.TagName,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(16, 16),
                Size = new Size(358, 24)
            };

            var lblMsg = new Label
            {
                Text = string.Format("Uma nova versão do Impressora IA ({0}) está pronta.\nVocê está usando a v{1}. Deseja atualizar agora?", release.TagName, UpdateChecker.CurrentVersion),
                Font = new Font("Segoe UI", 9f, FontStyle.Regular),
                ForeColor = Color.FromArgb(71, 85, 105),
                Location = new Point(16, 44),
                Size = new Size(358, 42)
            };

            _lblStatus = new Label
            {
                Text = "",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                ForeColor = Color.FromArgb(79, 70, 229),
                Location = new Point(16, 90),
                Size = new Size(358, 18),
                Visible = false
            };

            _progress = new ProgressBar
            {
                Location = new Point(16, 110),
                Size = new Size(358, 10),
                Minimum = 0,
                Maximum = 100,
                Visible = false
            };

            _btnYes = new Button
            {
                Text = "Sim, atualizar",
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                BackColor = Color.FromArgb(79, 70, 229),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Location = new Point(16, 128),
                Size = new Size(118, 32),
                Cursor = Cursors.Hand
            };
            _btnYes.FlatAppearance.BorderSize = 0;
            _btnYes.Click += OnYesClick;

            _btnNo = new Button
            {
                Text = "Não",
                Font = new Font("Segoe UI", 9f, FontStyle.Regular),
                BackColor = Color.FromArgb(241, 245, 249),
                ForeColor = Color.FromArgb(15, 23, 42),
                FlatStyle = FlatStyle.Flat,
                Location = new Point(142, 128),
                Size = new Size(76, 32),
                Cursor = Cursors.Hand
            };
            _btnNo.FlatAppearance.BorderSize = 0;
            _btnNo.Click += delegate { Close(); };

            _btnSkip = new Button
            {
                Text = "Pular esta versão",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                BackColor = Color.Transparent,
                ForeColor = Color.FromArgb(100, 116, 139),
                FlatStyle = FlatStyle.Flat,
                Location = new Point(226, 128),
                Size = new Size(148, 32),
                Cursor = Cursors.Hand
            };
            _btnSkip.FlatAppearance.BorderSize = 0;
            _btnSkip.Click += OnSkipClick;

            Controls.Add(lblTitle);
            Controls.Add(lblMsg);
            Controls.Add(_lblStatus);
            Controls.Add(_progress);
            Controls.Add(_btnYes);
            Controls.Add(_btnNo);
            Controls.Add(_btnSkip);
        }

        private void OnSkipClick(object sender, EventArgs e)
        {
            try
            {
                var cfg = ConfigStore.Load();
                cfg.skipped_update_version = _release.TagName;
                ConfigStore.Save(cfg);
            }
            catch
            {
            }
            Close();
        }

        private void OnYesClick(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(_release.DownloadUrl))
            {
                try { Process.Start(new ProcessStartInfo(_release.HtmlUrl) { UseShellExecute = true }); } catch { }
                Close();
                return;
            }

            _btnYes.Enabled = false;
            _btnNo.Enabled = false;
            _btnSkip.Enabled = false;
            _lblStatus.Text = "Baixando instalador...";
            _lblStatus.Visible = true;
            _progress.Visible = true;

            string tempExe = Path.Combine(Path.GetTempPath(), string.IsNullOrEmpty(_release.AssetName) ? "ImpressoraIA_Setup.exe" : _release.AssetName);
            try { if (File.Exists(tempExe)) File.Delete(tempExe); } catch { }

            var wc = new WebClient();
            wc.Headers.Add("User-Agent", "ImpressoraIA/" + UpdateChecker.CurrentVersion);
            wc.DownloadProgressChanged += delegate(object s, DownloadProgressChangedEventArgs args)
            {
                if (!IsDisposed)
                {
                    _progress.Value = Math.Max(0, Math.Min(100, args.ProgressPercentage));
                    _lblStatus.Text = string.Format("Baixando instalador... {0}%", args.ProgressPercentage);
                }
            };
            wc.DownloadFileCompleted += delegate(object s, AsyncCompletedEventArgs args)
            {
                wc.Dispose();
                if (args.Error != null)
                {
                    Logger.Error("Erro ao baixar atualização: " + args.Error.Message);
                    MessageBox.Show(
                        "Não foi possível baixar o instalador automaticamente.\nVamos abrir a página de download no navegador.",
                        "Impressora IA",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning
                    );
                    try { Process.Start(new ProcessStartInfo(_release.HtmlUrl) { UseShellExecute = true }); } catch { }
                    Close();
                    return;
                }

                try
                {
                    Process.Start(new ProcessStartInfo(tempExe) { UseShellExecute = true });
                    if (_onShutdownForUpdate != null) _onShutdownForUpdate();
                    Application.Exit();
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Erro ao iniciar instalador: " + ex.Message, "Impressora IA", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    Close();
                }
            };

            wc.DownloadFileAsync(new Uri(_release.DownloadUrl), tempExe);
        }
    }
}
