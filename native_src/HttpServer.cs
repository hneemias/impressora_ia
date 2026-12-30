using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ImpressoraIA
{
    public class MultipartPart
    {
        public string Name;
        public string FileName;
        public string ContentType;
        public byte[] Data;
    }

    /// <summary>
    /// Servidor HTTP leve sobre TcpListener (nao exige netsh urlacl nem privilegios de Admin no Windows 7/10/11).
    /// </summary>
    public class LocalHttpServer
    {
        private readonly string _host;
        private readonly int _port;
        private readonly JobManager _jobs;
        private readonly Func<SpoolerServer> _getSpooler;
        private readonly Action<AppConfig> _restartSpooler;
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _stopRequested;

        public int ActivePort { get; private set; }

        public LocalHttpServer(
            string host,
            int port,
            JobManager jobs,
            Func<SpoolerServer> getSpooler,
            Action<AppConfig> restartSpooler)
        {
            _host = host;
            _port = port;
            _jobs = jobs;
            _getSpooler = getSpooler;
            _restartSpooler = restartSpooler;
        }

        public void Start()
        {
            _stopRequested = false;
            int candidate = _port;
            for (int offset = 0; offset <= 20; offset++)
            {
                int tryPort = candidate + offset;
                try
                {
                    var listener = new TcpListener(IPAddress.Parse(_host), tryPort);
                    listener.ExclusiveAddressUse = true;
                    listener.Start();
                    _listener = listener;
                    ActivePort = tryPort;
                    if (offset > 0)
                        Logger.Warn(string.Format("Porta {0} já estava em uso; painel web iniciado na porta {1}.", _port, ActivePort));
                    break;
                }
                catch (SocketException ex)
                {
                    if (offset == 20)
                        throw new InvalidOperationException(string.Format("Nenhuma porta livre encontrada a partir da {0}: {1}", _port, ex.Message));
                }
            }

            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Name = "HttpAccept";
            _acceptThread.Start();
            Logger.Info(string.Format("Painel web ativo em http://{0}:{1}", _host, ActivePort));
        }

        public void Stop()
        {
            _stopRequested = true;
            try { if (_listener != null) _listener.Stop(); } catch { }
        }

        private void AcceptLoop()
        {
            while (!_stopRequested)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate { HandleClient(client); });
                }
                catch
                {
                    if (_stopRequested) break;
                    Thread.Sleep(100);
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    stream.ReadTimeout = 15000;
                    string method;
                    string path;
                    Dictionary<string, string> headers;
                    byte[] body;
                    if (!ReadHttpRequest(stream, out method, out path, out headers, out body))
                        return;

                    RouteRequest(stream, method, path, headers, body);
                }
            }
            catch
            {
            }
        }

        private static bool ReadHttpRequest(
            NetworkStream stream,
            out string method,
            out string path,
            out Dictionary<string, string> headers,
            out byte[] body)
        {
            method = "";
            path = "/";
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            body = new byte[0];

            var headerBuf = new MemoryStream();
            byte[] single = new byte[4096];
            int headerEnd = -1;
            byte[] allSoFar = null;

            while (headerEnd < 0)
            {
                int n = stream.Read(single, 0, single.Length);
                if (n <= 0) return false;
                headerBuf.Write(single, 0, n);
                allSoFar = headerBuf.ToArray();
                headerEnd = FindHeaderEnd(allSoFar);
                if (allSoFar.Length > 1024 * 64 && headerEnd < 0) return false;
            }

            string headerText = Encoding.ASCII.GetString(allSoFar, 0, headerEnd);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return false;

            string[] reqLine = lines[0].Split(' ');
            if (reqLine.Length < 2) return false;
            method = reqLine[0].Trim().ToUpperInvariant();
            string rawTarget = reqLine[1].Trim();
            int qIdx = rawTarget.IndexOf('?');
            path = qIdx >= 0 ? rawTarget.Substring(0, qIdx) : rawTarget;

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    string k = lines[i].Substring(0, colon).Trim();
                    string v = lines[i].Substring(colon + 1).Trim();
                    headers[k] = v;
                }
            }

            int contentLength = 0;
            if (headers.ContainsKey("Content-Length"))
                int.TryParse(headers["Content-Length"], out contentLength);

            int bodyStart = headerEnd + 4;
            int already = allSoFar.Length - bodyStart;
            if (contentLength > 0)
            {
                if (contentLength > 60 * 1024 * 1024) return false;
                body = new byte[contentLength];
                int copied = Math.Min(already, contentLength);
                if (copied > 0) Buffer.BlockCopy(allSoFar, bodyStart, body, 0, copied);
                int offset = copied;
                while (offset < contentLength)
                {
                    int n = stream.Read(body, offset, contentLength - offset);
                    if (n <= 0) break;
                    offset += n;
                }
            }
            return true;
        }

        private static int FindHeaderEnd(byte[] data)
        {
            for (int i = 0; i <= data.Length - 4; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        private static void WriteResponse(NetworkStream stream, int statusCode, string statusText, string contentType, byte[] payload, string extraHeaders)
        {
            byte[] body = payload ?? new byte[0];
            var sb = new StringBuilder();
            sb.AppendFormat("HTTP/1.1 {0} {1}\r\n", statusCode, statusText);
            sb.AppendFormat("Content-Type: {0}\r\n", contentType);
            sb.AppendFormat("Content-Length: {0}\r\n", body.Length);
            sb.Append("Cache-Control: no-cache\r\n");
            sb.Append("Connection: close\r\n");
            if (!string.IsNullOrEmpty(extraHeaders)) sb.Append(extraHeaders);
            sb.Append("\r\n");

            byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(head, 0, head.Length);
            if (body.Length > 0) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static void WriteJson(NetworkStream stream, int statusCode, object obj)
        {
            string json = JsonHelper.Serialize(obj);
            string statusText = statusCode == 200 ? "OK" : (statusCode == 400 ? "Bad Request" : (statusCode == 404 ? "Not Found" : "Error"));
            WriteResponse(stream, statusCode, statusText, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), null);
        }

        private static void WriteError(NetworkStream stream, int statusCode, string detail)
        {
            WriteJson(stream, statusCode, new Dictionary<string, object> { { "detail", detail } });
        }

        private static void WriteFriendlyError(NetworkStream stream, int statusCode, Exception ex, string context, string printerName)
        {
            FriendlyError fe = ErrorFormatter.ClassifyError(ex, context, printerName);
            WriteJson(stream, statusCode, fe.ToDictionary());
        }

        private static void WriteFriendlyMessage(NetworkStream stream, int statusCode, string message, string context, string printerName)
        {
            FriendlyError fe = ErrorFormatter.ClassifyMessage(message, context, printerName);
            WriteJson(stream, statusCode, fe.ToDictionary());
        }

        private void RouteRequest(NetworkStream stream, string method, string path, Dictionary<string, string> headers, byte[] body)
        {
            try
            {
                // Rotas SPA
                if (method == "GET" && (path == "/" || path == "/fila" || path == "/criar-layout" || path == "/perfis" || path == "/configuracoes" || path == "/sobre"))
                {
                    ServeFile(stream, Path.Combine(AppPaths.StaticDir, "index.html"), "text/html; charset=utf-8", null);
                    return;
                }

                // Favicon na raiz
                if (method == "GET" && path == "/favicon.ico")
                {
                    ServeFile(stream, Path.Combine(AppPaths.StaticDir, "favicon.ico"), "image/x-icon", null);
                    return;
                }

                // Arquivos estaticos
                if (method == "GET" && path.StartsWith("/static/", StringComparison.OrdinalIgnoreCase))
                {
                    string rel = path.Substring("/static/".Length).Replace("..", "").TrimStart('/');
                    string full = Path.Combine(AppPaths.StaticDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    ServeFile(stream, full, GuessContentType(full), null);
                    return;
                }

                // SSE
                if (method == "GET" && path == "/api/events")
                {
                    HandleSse(stream);
                    return;
                }

                // Status
                if (method == "GET" && path == "/api/status")
                {
                    var cfg = ConfigStore.Load();
                    var sp = _getSpooler();
                    WriteJson(stream, 200, new Dictionary<string, object>
                    {
                        {
                            "spooler", new Dictionary<string, object>
                            {
                                { "running", sp != null && sp.IsRunning },
                                { "host", cfg.listen_host },
                                { "port", cfg.listen_port },
                                { "error", sp != null ? sp.LastError : null }
                            }
                        },
                        { "virtual_printer", PrinterManager.GetVirtualPrinterStatus(cfg.virtual_printer_name, cfg.listen_port) },
                        { "target_printer", cfg.target_printer },
                        { "auto_print", cfg.auto_print },
                        { "gemini_configured", !string.IsNullOrWhiteSpace(cfg.gemini_api_key) },
                        { "gemini_model", cfg.gemini_model },
                        { "paper_width_mm", cfg.paper_width_mm },
                        { "chars_per_line", cfg.chars_per_line }
                    });
                    return;
                }

                // Config
                if (method == "GET" && path == "/api/config")
                {
                    WriteJson(stream, 200, ConfigStore.Load());
                    return;
                }

                if (method == "PUT" && path == "/api/config")
                {
                    var oldCfg = ConfigStore.Load();
                    var newCfg = JsonHelper.Deserialize<AppConfig>(Encoding.UTF8.GetString(body));
                    var saved = ConfigStore.Save(newCfg);
                    if (oldCfg.listen_host != saved.listen_host || oldCfg.listen_port != saved.listen_port)
                        _restartSpooler(saved);
                    if (oldCfg.chars_per_line != saved.chars_per_line)
                        _jobs.RefreshPreviews(saved);
                    WriteJson(stream, 200, saved);
                    return;
                }

                // Impressoras
                if (method == "GET" && path == "/api/printers")
                {
                    var cfg = ConfigStore.Load();
                    WriteJson(stream, 200, new Dictionary<string, object>
                    {
                        { "printers", PrinterManager.ListWindowsPrinters(cfg.virtual_printer_name) },
                        { "virtual_printer", PrinterManager.GetVirtualPrinterStatus(cfg.virtual_printer_name, cfg.listen_port) }
                    });
                    return;
                }

                if (method == "POST" && path == "/api/virtual-printer/install")
                {
                    var cfg = ConfigStore.Load();
                    bool ok = PrinterManager.TriggerInstallVirtualPrinter(cfg.virtual_printer_name, cfg.listen_port);
                    if (!ok) { WriteError(stream, 400, "Execução cancelada ou bloqueada pelo UAC do Windows."); return; }
                    WriteJson(stream, 200, new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "message", string.Format("Instalador iniciado para '{0}' (porta {1}). Aceite a janela de Administrador.", cfg.virtual_printer_name, cfg.listen_port) }
                    });
                    return;
                }

                if (method == "POST" && path == "/api/virtual-printer/uninstall")
                {
                    var cfg = ConfigStore.Load();
                    bool ok = PrinterManager.TriggerUninstallVirtualPrinter(cfg.virtual_printer_name, cfg.listen_port);
                    if (!ok) { WriteError(stream, 400, "Execução cancelada ou bloqueada pelo UAC do Windows."); return; }
                    WriteJson(stream, 200, new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "message", string.Format("Desinstalador iniciado para '{0}'. Aceite a janela de Administrador.", cfg.virtual_printer_name) }
                    });
                    return;
                }

                // Test Gemini
                if (method == "POST" && path == "/api/test-gemini")
                {
                    try
                    {
                        var req = JsonHelper.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body)) ?? new Dictionary<string, object>();
                        string key = req.ContainsKey("api_key") ? Convert.ToString(req["api_key"]) : "";
                        string model = req.ContainsKey("model") ? Convert.ToString(req["model"]) : GeminiClient.DefaultModel;
                        WriteJson(stream, 200, GeminiClient.TestConnection(key, model));
                    }
                    catch (Exception ex)
                    {
                        WriteFriendlyError(stream, 400, ex, "gemini", "");
                    }
                    return;
                }

                // List available Gemini models for this API key
                if (method == "POST" && path == "/api/gemini-models")
                {
                    try
                    {
                        var req = body.Length > 0 ? JsonHelper.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body)) : null;
                        var cfg = ConfigStore.Load();
                        string key = (req != null && req.ContainsKey("api_key") && req["api_key"] != null && !string.IsNullOrWhiteSpace(Convert.ToString(req["api_key"])))
                            ? Convert.ToString(req["api_key"]).Trim()
                            : cfg.gemini_api_key;
                        var models = GeminiClient.ListAvailableModels(key);
                        WriteJson(stream, 200, new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "models", models }
                        });
                    }
                    catch (Exception ex)
                    {
                        WriteFriendlyError(stream, 400, ex, "gemini", "");
                    }
                    return;
                }

                // Test Print
                if (method == "POST" && path == "/api/test-print")
                {
                    var cfg = ConfigStore.Load();
                    var req = JsonHelper.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body)) ?? new Dictionary<string, object>();
                    string target = req.ContainsKey("target_printer") && req["target_printer"] != null
                        ? Convert.ToString(req["target_printer"]).Trim()
                        : cfg.target_printer;
                    if (string.IsNullOrWhiteSpace(target)) { WriteFriendlyMessage(stream, 400, "Selecione uma impressora térmica real antes de testar.", "printer", ""); return; }

                    try
                    {
                        var receipt = ThermalRenderer.BuildTestReceipt(target, cfg.paper_width_mm, cfg.chars_per_line);
                        byte[] raw = ThermalRenderer.RenderEscPos(receipt, cfg);
                        PrinterManager.SendRawToPrinter(target, raw, "Impressora IA - Teste");
                        WriteJson(stream, 200, new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "printer", target },
                            { "bytes_sent", raw.Length },
                            { "preview_text", ThermalRenderer.RenderPreviewText(receipt, cfg.chars_per_line) }
                        });
                    }
                    catch (Exception ex)
                    {
                        WriteFriendlyError(stream, 500, ex, "printer", target);
                    }
                    return;
                }

                // Jobs list / clear
                if (method == "GET" && path == "/api/jobs")
                {
                    WriteJson(stream, 200, _jobs.ListJobs());
                    return;
                }

                if (method == "DELETE" && path == "/api/jobs")
                {
                    _jobs.ClearJobs();
                    WriteJson(stream, 200, new Dictionary<string, object> { { "ok", true } });
                    return;
                }

                // Upload job
                if (method == "POST" && path == "/api/jobs/upload")
                {
                    string ct = headers.ContainsKey("Content-Type") ? headers["Content-Type"] : "";
                    var parts = ParseMultipart(ct, body);
                    var filePart = FindPart(parts, "file");
                    if (filePart == null || filePart.Data == null || filePart.Data.Length == 0)
                    {
                        WriteError(stream, 400, "Arquivo enviado está vazio.");
                        return;
                    }

                    string detectedMime;
                    string ext;
                    byte[] cleaned = SpoolerServer.DetectPayloadFormat(filePart.Data, out detectedMime, out ext);
                    string mime = (filePart.ContentType == "application/pdf" || filePart.ContentType == "image/png" || filePart.ContentType == "image/jpeg" || filePart.ContentType == "image/webp" || filePart.ContentType == "text/plain")
                        ? filePart.ContentType
                        : detectedMime;
                    byte[] finalBytes = detectedMime == "application/pdf" ? cleaned : filePart.Data;
                    if (mime == "application/postscript" && GhostscriptConverter.IsAvailable())
                    {
                        finalBytes = GhostscriptConverter.ConvertPostScriptToPdf(cleaned);
                        mime = "application/pdf";
                        ext = ".pdf";
                    }

                    string profileId = GetFormField(parts, "profile_id");
                    string customInstr = GetFormField(parts, "custom_instructions");
                    bool autoPrint = string.Equals(GetFormField(parts, "auto_print"), "true", StringComparison.OrdinalIgnoreCase);
                    string filename = string.IsNullOrWhiteSpace(filePart.FileName) ? ("upload" + ext) : filePart.FileName;

                    var job = _jobs.IngestJob(finalBytes, mime, filename, "manual_upload", profileId, customInstr, autoPrint);
                    WriteJson(stream, 200, job);
                    return;
                }

                // Generate profile from file
                if (method == "POST" && path == "/api/profiles/generate-from-file")
                {
                    string ct = headers.ContainsKey("Content-Type") ? headers["Content-Type"] : "";
                    var parts = ParseMultipart(ct, body);
                    var filePart = FindPart(parts, "file");
                    if (filePart == null || filePart.Data == null || filePart.Data.Length == 0)
                    {
                        WriteError(stream, 400, "Arquivo enviado está vazio.");
                        return;
                    }

                    string detectedMime;
                    string ext;
                    byte[] cleaned = SpoolerServer.DetectPayloadFormat(filePart.Data, out detectedMime, out ext);
                    string mime = (filePart.ContentType == "application/pdf" || filePart.ContentType == "image/png" || filePart.ContentType == "image/jpeg" || filePart.ContentType == "image/webp" || filePart.ContentType == "text/plain")
                        ? filePart.ContentType
                        : detectedMime;
                    byte[] finalBytes = detectedMime == "application/pdf" ? cleaned : filePart.Data;
                    if (mime == "application/postscript" && GhostscriptConverter.IsAvailable())
                    {
                        finalBytes = GhostscriptConverter.ConvertPostScriptToPdf(cleaned);
                        mime = "application/pdf";
                    }

                    string userGoal = GetFormField(parts, "user_goal") ?? "";
                    var cfg = ConfigStore.Load();
                    try
                    {
                        int durationMs;
                        List<string> warnings;
                        var draft = GeminiClient.GenerateProfileFromDocument(finalBytes, mime, cfg, userGoal, out durationMs, out warnings);
                        string preview = ThermalRenderer.RenderPreviewText(draft.reference_example, cfg.chars_per_line);

                        WriteJson(stream, 200, new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "draft", draft },
                            { "preview_text", preview },
                            { "duration_ms", durationMs },
                            { "warnings", warnings },
                            { "filename", string.IsNullOrWhiteSpace(filePart.FileName) ? "modelo" : filePart.FileName }
                        });
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Falha ao gerar perfil via Gemini: " + ex.Message);
                        WriteFriendlyError(stream, 500, ex, "gemini", "");
                    }
                    return;
                }

                // Refine generated profile iteratively with chat memory
                if (method == "POST" && path == "/api/profiles/refine-draft")
                {
                    string ct = headers.ContainsKey("Content-Type") ? headers["Content-Type"] : "";
                    var parts = ParseMultipart(ct, body);
                    string draftJson = GetFormField(parts, "current_draft_json");
                    string feedback = GetFormField(parts, "feedback");
                    string historyJson = GetFormField(parts, "history_json");

                    var currentDraft = !string.IsNullOrWhiteSpace(draftJson)
                        ? JsonHelper.Deserialize<GeneratedProfileDraft>(draftJson)
                        : null;
                    if (currentDraft == null)
                    {
                        WriteError(stream, 400, "Rascunho atual inválido.");
                        return;
                    }

                    var history = new List<Dictionary<string, string>>();
                    if (!string.IsNullOrWhiteSpace(historyJson))
                    {
                        try
                        {
                            var parsedHist = JsonHelper.Deserialize<List<Dictionary<string, string>>>(historyJson);
                            if (parsedHist != null) history = parsedHist;
                        }
                        catch { }
                    }

                    byte[] finalBytes = null;
                    string mime = null;
                    var filePart = FindPart(parts, "file");
                    if (filePart != null && filePart.Data != null && filePart.Data.Length > 0)
                    {
                        string detectedMime;
                        string ext;
                        byte[] cleaned = SpoolerServer.DetectPayloadFormat(filePart.Data, out detectedMime, out ext);
                        mime = (filePart.ContentType == "application/pdf" || filePart.ContentType == "image/png" || filePart.ContentType == "image/jpeg" || filePart.ContentType == "image/webp" || filePart.ContentType == "text/plain")
                            ? filePart.ContentType
                            : detectedMime;
                        finalBytes = detectedMime == "application/pdf" ? cleaned : filePart.Data;
                        if (mime == "application/postscript" && GhostscriptConverter.IsAvailable())
                        {
                            finalBytes = GhostscriptConverter.ConvertPostScriptToPdf(cleaned);
                            mime = "application/pdf";
                        }
                    }

                    var cfg = ConfigStore.Load();
                    try
                    {
                        int durationMs;
                        List<string> warnings;
                        var refined = GeminiClient.RefineProfileDraft(currentDraft, feedback, history, cfg, finalBytes, mime, out durationMs, out warnings);
                        string preview = ThermalRenderer.RenderPreviewText(refined.reference_example, cfg.chars_per_line);
                        string changeSummary = !string.IsNullOrWhiteSpace(refined.reference_example.ai_notes)
                            ? refined.reference_example.ai_notes.Trim()
                            : "Ajuste aplicado ao layout e às instruções.";

                        WriteJson(stream, 200, new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "draft", refined },
                            { "preview_text", preview },
                            { "duration_ms", durationMs },
                            { "warnings", warnings },
                            { "change_summary", changeSummary }
                        });
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Falha ao refinar perfil via Gemini: " + ex.Message);
                        WriteFriendlyError(stream, 500, ex, "gemini", "");
                    }
                    return;
                }

                // Save generated profile
                if (method == "POST" && path == "/api/profiles/save-generated")
                {
                    var req = JsonHelper.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body));
                    string name = req != null && req.ContainsKey("name") ? Convert.ToString(req["name"]).Trim() : "";
                    string desc = req != null && req.ContainsKey("description") ? Convert.ToString(req["description"]).Trim() : "";
                    string instr = req != null && req.ContainsKey("instructions") ? Convert.ToString(req["instructions"]).Trim() : "";
                    bool activate = req != null && req.ContainsKey("activate") && Convert.ToBoolean(req["activate"]);
                    ReceiptDocument refEx = null;
                    if (req != null && req.ContainsKey("reference_example") && req["reference_example"] != null)
                        refEx = JsonHelper.Deserialize<ReceiptDocument>(JsonHelper.Serialize(req["reference_example"]));

                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(instr))
                    {
                        WriteError(stream, 400, "Informe o nome e as instruções do perfil.");
                        return;
                    }

                    var cfg = ConfigStore.Load();
                    var existingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in cfg.profiles) existingIds.Add(p.id);
                    string newId = SlugifyProfileId(name, existingIds);

                    var newProf = new PromptProfile
                    {
                        id = newId,
                        name = name,
                        description = desc,
                        instructions = instr,
                        reference_example = refEx
                    };
                    cfg.profiles.Add(newProf);
                    if (activate) cfg.active_profile_id = newId;
                    var saved = ConfigStore.Save(cfg);

                    WriteJson(stream, 200, new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "profile", newProf },
                        { "config", saved }
                    });
                    return;
                }

                // Render preview text for any ReceiptDocument (ex: pinned template viewer)
                if (method == "POST" && path == "/api/preview/render")
                {
                    var req = JsonHelper.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body));
                    if (req == null || !req.ContainsKey("receipt") || req["receipt"] == null)
                    {
                        WriteError(stream, 400, "Documento inválido.");
                        return;
                    }
                    var receipt = JsonHelper.Deserialize<ReceiptDocument>(JsonHelper.Serialize(req["receipt"]));
                    var cfg = ConfigStore.Load();
                    WriteJson(stream, 200, new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "preview_text", ThermalRenderer.RenderPreviewText(receipt, cfg.chars_per_line) },
                        { "chars_per_line", cfg.chars_per_line },
                        { "paper_width_mm", cfg.paper_width_mm }
                    });
                    return;
                }

                // Print draft
                if (method == "POST" && path == "/api/preview/print-draft")
                {
                    var req = JsonHelper.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body));
                    if (req == null || !req.ContainsKey("receipt") || req["receipt"] == null)
                    {
                        WriteError(stream, 400, "Rascunho de cupom inválido.");
                        return;
                    }
                    var receipt = JsonHelper.Deserialize<ReceiptDocument>(JsonHelper.Serialize(req["receipt"]));
                    var cfg = ConfigStore.Load();
                    string target = req.ContainsKey("target_printer") && req["target_printer"] != null
                        ? Convert.ToString(req["target_printer"]).Trim()
                        : cfg.target_printer;
                    if (string.IsNullOrWhiteSpace(target))
                    {
                        WriteFriendlyMessage(stream, 400, "Selecione uma impressora térmica nas Configurações antes de imprimir.", "printer", "");
                        return;
                    }
                    try
                    {
                        byte[] raw = ThermalRenderer.RenderEscPos(receipt, cfg);
                        PrinterManager.SendRawToPrinter(target, raw, "Impressora IA - Teste Layout");
                        WriteJson(stream, 200, new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "printer", target },
                            { "bytes_sent", raw.Length }
                        });
                    }
                    catch (Exception ex)
                    {
                        WriteFriendlyError(stream, 500, ex, "printer", target);
                    }
                    return;
                }

                // DELETE /api/profiles/{id}/reference
                var mUnpin = Regex.Match(path, @"^/api/profiles/([^/]+)/reference$");
                if (method == "DELETE" && mUnpin.Success)
                {
                    string pid = Uri.UnescapeDataString(mUnpin.Groups[1].Value);
                    var cfg = ConfigStore.Load();
                    var prof = cfg.profiles.Find(delegate(PromptProfile p) { return p.id == pid; });
                    if (prof == null) { WriteError(stream, 404, "Perfil de IA não encontrado."); return; }
                    prof.reference_example = null;
                    prof.reference_source_job_id = null;
                    var saved = ConfigStore.Save(cfg);
                    WriteJson(stream, 200, new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "profile_id", prof.id },
                        { "config", saved }
                    });
                    return;
                }

                // Job specific routes: /api/jobs/{id}...
                var mJobAction = Regex.Match(path, @"^/api/jobs/([^/]+)(?:/([^/]+))?$");
                if (mJobAction.Success)
                {
                    string jobId = Uri.UnescapeDataString(mJobAction.Groups[1].Value);
                    string action = mJobAction.Groups[2].Success ? mJobAction.Groups[2].Value : "";

                    if (method == "POST" && action == "print")
                    {
                        var req = body.Length > 0 ? JsonHelper.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body)) : null;
                        string target = (req != null && req.ContainsKey("target_printer") && req["target_printer"] != null)
                            ? Convert.ToString(req["target_printer"]) : null;
                        try
                        {
                            WriteJson(stream, 200, _jobs.PrintJobNow(jobId, target));
                        }
                        catch (KeyNotFoundException ex)
                        {
                            WriteError(stream, 404, ex.Message);
                        }
                        catch (Exception ex)
                        {
                            var cfg = ConfigStore.Load();
                            string pName = string.IsNullOrWhiteSpace(target) ? cfg.target_printer : target;
                            WriteFriendlyError(stream, 500, ex, "printer", pName);
                        }
                        return;
                    }
                    if (method == "POST" && action == "reprocess")
                    {
                        var req = body.Length > 0 ? JsonHelper.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body)) : null;
                        string pid = (req != null && req.ContainsKey("profile_id") && req["profile_id"] != null) ? Convert.ToString(req["profile_id"]) : null;
                        string cust = (req != null && req.ContainsKey("custom_instructions") && req["custom_instructions"] != null) ? Convert.ToString(req["custom_instructions"]) : null;
                        try
                        {
                            WriteJson(stream, 200, _jobs.ReprocessJob(jobId, pid, cust));
                        }
                        catch (KeyNotFoundException ex)
                        {
                            WriteError(stream, 404, ex.Message);
                        }
                        catch (FileNotFoundException ex)
                        {
                            WriteError(stream, 404, ex.Message);
                        }
                        catch (Exception ex)
                        {
                            WriteFriendlyError(stream, 500, ex, "gemini", "");
                        }
                        return;
                    }
                    if (method == "POST" && action == "pin-template")
                    {
                        var job = _jobs.GetJob(jobId);
                        if (job == null) { WriteError(stream, 404, "Impressão não encontrada."); return; }
                        if (job.receipt == null) { WriteError(stream, 400, "Esta impressão ainda não possui layout processado pela IA."); return; }

                        var req = body.Length > 0 ? JsonHelper.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body)) : null;
                        var cfg = ConfigStore.Load();
                        string pid = (req != null && req.ContainsKey("profile_id") && req["profile_id"] != null)
                            ? Convert.ToString(req["profile_id"])
                            : (string.IsNullOrWhiteSpace(job.profile_id) ? cfg.active_profile_id : job.profile_id);

                        var prof = cfg.profiles.Find(delegate(PromptProfile p) { return p.id == pid; });
                        if (prof == null) { WriteError(stream, 404, "Perfil de IA não encontrado."); return; }

                        prof.reference_example = JsonHelper.Clone(job.receipt);
                        prof.reference_source_job_id = job.id;
                        var saved = ConfigStore.Save(cfg);
                        WriteJson(stream, 200, new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "profile_id", prof.id },
                            { "profile_name", prof.name },
                            { "config", saved }
                        });
                        return;
                    }
                    if (method == "GET" && action == "original")
                    {
                        var job = _jobs.GetJob(jobId);
                        string orig = _jobs.GetOriginalFilePath(jobId);
                        if (job == null || string.IsNullOrEmpty(orig) || !File.Exists(orig))
                        {
                            WriteError(stream, 404, "Arquivo original não encontrado.");
                            return;
                        }
                        string disp = string.Format("Content-Disposition: inline; filename=\"{0}\"\r\n", (job.original_filename ?? "arquivo").Replace("\"", ""));
                        ServeFile(stream, orig, job.mime_type ?? "application/octet-stream", disp);
                        return;
                    }
                    if (method == "DELETE" && string.IsNullOrEmpty(action))
                    {
                        _jobs.DeleteJob(jobId);
                        WriteJson(stream, 200, new Dictionary<string, object> { { "ok", true } });
                        return;
                    }
                }

                WriteError(stream, 404, "Rota não encontrada: " + path);
            }
            catch (KeyNotFoundException ex)
            {
                WriteError(stream, 404, ex.Message);
            }
            catch (ArgumentException ex)
            {
                WriteError(stream, 400, ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                WriteError(stream, 400, ex.Message);
            }
            catch (Exception ex)
            {
                Logger.Error("Erro na rota " + method + " " + path + ": " + ex.Message);
                WriteError(stream, 500, ex.Message);
            }
        }

        private void HandleSse(NetworkStream stream)
        {
            string head =
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/event-stream; charset=utf-8\r\n" +
                "Cache-Control: no-cache\r\n" +
                "Connection: keep-alive\r\n\r\n" +
                "event: ping\ndata: {}\n\n";
            byte[] initBytes = Encoding.UTF8.GetBytes(head);
            stream.Write(initBytes, 0, initBytes.Length);
            stream.Flush();

            var queue = _jobs.Subscribe();
            try
            {
                while (!_stopRequested)
                {
                    string msg;
                    if (queue.TryTake(out msg, 1500))
                    {
                        byte[] chunk = Encoding.UTF8.GetBytes("data: " + msg + "\n\n");
                        stream.Write(chunk, 0, chunk.Length);
                        stream.Flush();
                    }
                    else
                    {
                        byte[] ping = Encoding.ASCII.GetBytes("event: ping\ndata: {}\n\n");
                        stream.Write(ping, 0, ping.Length);
                        stream.Flush();
                    }
                }
            }
            catch
            {
            }
            finally
            {
                _jobs.Unsubscribe(queue);
            }
        }

        private static void ServeFile(NetworkStream stream, string filePath, string contentType, string extraHeaders)
        {
            if (!File.Exists(filePath))
            {
                WriteError(stream, 404, "Arquivo não encontrado.");
                return;
            }
            byte[] data = File.ReadAllBytes(filePath);
            WriteResponse(stream, 200, "OK", contentType, data, extraHeaders);
        }

        private static string GuessContentType(string path)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (ext == ".html") return "text/html; charset=utf-8";
            if (ext == ".css") return "text/css; charset=utf-8";
            if (ext == ".js") return "application/javascript; charset=utf-8";
            if (ext == ".json") return "application/json; charset=utf-8";
            if (ext == ".png") return "image/png";
            if (ext == ".jpg" || ext == ".jpeg") return "image/jpeg";
            if (ext == ".svg") return "image/svg+xml";
            if (ext == ".ico") return "image/x-icon";
            return "application/octet-stream";
        }

        private static string SlugifyProfileId(string name, HashSet<string> existing)
        {
            string clean = ThermalRenderer.StripAccents(name ?? "").ToLowerInvariant();
            clean = Regex.Replace(clean, @"[^a-z0-9]+", "_").Trim('_');
            if (clean.Length > 36) clean = clean.Substring(0, 36);
            if (string.IsNullOrEmpty(clean)) clean = "perfil_ia";
            string candidate = clean;
            int n = 2;
            while (existing.Contains(candidate))
            {
                candidate = clean + "_" + n;
                n++;
            }
            return candidate;
        }

        // ---------- Parser Multipart binario seguro para PDFs e Imagens ----------
        private static List<MultipartPart> ParseMultipart(string contentType, byte[] body)
        {
            var result = new List<MultipartPart>();
            var m = Regex.Match(contentType ?? "", @"boundary=(?:""([^""]+)""|([^\s;]+))", RegexOptions.IgnoreCase);
            if (!m.Success) return result;
            string boundaryStr = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            byte[] boundaryBytes = Encoding.ASCII.GetBytes("--" + boundaryStr);

            var positions = new List<int>();
            int searchFrom = 0;
            while (searchFrom <= body.Length - boundaryBytes.Length)
            {
                int found = FindBytes(body, boundaryBytes, searchFrom);
                if (found < 0) break;
                positions.Add(found);
                searchFrom = found + boundaryBytes.Length;
            }

            for (int i = 0; i < positions.Count - 1; i++)
            {
                int start = positions[i] + boundaryBytes.Length;
                if (start + 2 <= body.Length && body[start] == '\r' && body[start + 1] == '\n') start += 2;
                int end = positions[i + 1];
                if (end >= 2 && body[end - 2] == '\r' && body[end - 1] == '\n') end -= 2;
                if (end <= start) continue;

                byte[] sep = { (byte)'\r', (byte)'\n', (byte)'\r', (byte)'\n' };
                int hEnd = FindBytes(body, sep, start);
                if (hEnd < 0 || hEnd >= end) continue;

                string partHeaders = Encoding.UTF8.GetString(body, start, hEnd - start);
                int dataStart = hEnd + 4;
                int dataLen = end - dataStart;
                byte[] partData = new byte[Math.Max(0, dataLen)];
                if (dataLen > 0) Buffer.BlockCopy(body, dataStart, partData, 0, dataLen);

                var part = new MultipartPart { Data = partData, ContentType = "" };
                var mName = Regex.Match(partHeaders, @"name=""([^""]+)""", RegexOptions.IgnoreCase);
                if (mName.Success) part.Name = mName.Groups[1].Value;
                var mFile = Regex.Match(partHeaders, @"filename=""([^""]*)""", RegexOptions.IgnoreCase);
                if (mFile.Success) part.FileName = mFile.Groups[1].Value;
                var mCt = Regex.Match(partHeaders, @"Content-Type:\s*([^\r\n]+)", RegexOptions.IgnoreCase);
                if (mCt.Success) part.ContentType = mCt.Groups[1].Value.Trim();

                result.Add(part);
            }
            return result;
        }

        private static int FindBytes(byte[] haystack, byte[] needle, int startIndex)
        {
            int limit = haystack.Length - needle.Length;
            for (int i = startIndex; i <= limit; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        private static MultipartPart FindPart(List<MultipartPart> parts, string name)
        {
            foreach (var p in parts)
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        private static string GetFormField(List<MultipartPart> parts, string name)
        {
            var p = FindPart(parts, name);
            if (p == null || p.Data == null) return "";
            return Encoding.UTF8.GetString(p.Data);
        }
    }
}
