using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ImpressoraIA
{
    public class JobManager
    {
        private readonly object _lock = new object();
        private readonly Dictionary<string, PrintJob> _jobs = new Dictionary<string, PrintJob>();
        private readonly List<BlockingCollection<string>> _subscribers = new List<BlockingCollection<string>>();

        public Action<PrintJob> OnJobError { get; set; }

        public JobManager()
        {
            AppPaths.EnsureAll();
            LoadExistingJobs();
        }

        private static void ClearJobError(PrintJob job)
        {
            job.error_code = null;
            job.error_title = null;
            job.error_message = null;
            job.error_hint = null;
            job.error_technical = null;
        }

        private void RecordJobError(PrintJob job, Exception ex, string context, string printerName)
        {
            FriendlyError fe = ErrorFormatter.ClassifyError(ex, context, printerName);
            job.status = "error";
            job.error_code = fe.Code;
            job.error_title = fe.Title;
            job.error_message = fe.Message;
            job.error_hint = fe.Hint;
            job.error_technical = fe.Technical;
            SaveJob(job);

            var handler = OnJobError;
            if (handler != null)
            {
                try { handler(job); }
                catch (Exception cbEx) { Logger.Warn("Falha ao disparar notificacao de erro: " + cbEx.Message); }
            }
        }

        private string JobDir(string jobId)
        {
            return Path.Combine(AppPaths.JobsDir, jobId);
        }

        private string JobMetaPath(string jobId)
        {
            return Path.Combine(JobDir(jobId), "job.json");
        }

        private void LoadExistingJobs()
        {
            if (!Directory.Exists(AppPaths.JobsDir)) return;
            foreach (string dir in Directory.GetDirectories(AppPaths.JobsDir))
            {
                string metaPath = Path.Combine(dir, "job.json");
                if (!File.Exists(metaPath)) continue;
                try
                {
                    var job = JsonHelper.Deserialize<PrintJob>(File.ReadAllText(metaPath, Encoding.UTF8));
                    if (job != null && !string.IsNullOrEmpty(job.id))
                    {
                        if (job.status == "received" || job.status == "processing" || job.status == "printing")
                        {
                            job.status = "error";
                            job.error_message = "Processamento interrompido ao encerrar o aplicativo. Clique em Reprocessar.";
                        }
                        _jobs[job.id] = job;
                    }
                }
                catch
                {
                }
            }
        }

        private void SaveJob(PrintJob job)
        {
            job.updated_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff");
            string dir = JobDir(job.id);
            Directory.CreateDirectory(dir);
            File.WriteAllText(JobMetaPath(job.id), JsonHelper.Serialize(job), Encoding.UTF8);

            lock (_lock)
            {
                _jobs[job.id] = job;
            }
            Broadcast(new Dictionary<string, object>
            {
                { "type", "job_updated" },
                { "job", job }
            });
        }

        public BlockingCollection<string> Subscribe()
        {
            var queue = new BlockingCollection<string>(100);
            lock (_lock)
            {
                _subscribers.Add(queue);
            }
            return queue;
        }

        public void Unsubscribe(BlockingCollection<string> queue)
        {
            lock (_lock)
            {
                _subscribers.Remove(queue);
            }
            try { queue.Dispose(); } catch { }
        }

        private void Broadcast(Dictionary<string, object> payload)
        {
            string json = JsonHelper.Serialize(payload);
            List<BlockingCollection<string>> snapshot;
            lock (_lock)
            {
                snapshot = new List<BlockingCollection<string>>(_subscribers);
            }
            foreach (var q in snapshot)
            {
                try { q.TryAdd(json); } catch { }
            }
        }

        public List<PrintJob> ListJobs()
        {
            lock (_lock)
            {
                var list = new List<PrintJob>(_jobs.Values);
                list.Sort(delegate(PrintJob a, PrintJob b)
                {
                    return string.Compare(b.created_at ?? "", a.created_at ?? "", StringComparison.Ordinal);
                });
                return list;
            }
        }

        public PrintJob GetJob(string jobId)
        {
            lock (_lock)
            {
                PrintJob job;
                return _jobs.TryGetValue(jobId, out job) ? job : null;
            }
        }

        public string GetOriginalFilePath(string jobId)
        {
            string dir = JobDir(jobId);
            if (!Directory.Exists(dir)) return null;
            foreach (string file in Directory.GetFiles(dir, "original*"))
                return file;
            return null;
        }

        private static string GuessExt(string mimeType)
        {
            if (mimeType == "application/pdf") return ".pdf";
            if (mimeType == "image/png") return ".png";
            if (mimeType == "image/jpeg") return ".jpg";
            if (mimeType == "image/webp") return ".webp";
            if (mimeType == "text/plain") return ".txt";
            if (mimeType == "application/postscript") return ".ps";
            return ".bin";
        }

        public PrintJob IngestJob(
            byte[] rawBytes,
            string mimeType,
            string filename,
            string source,
            string profileId,
            string customInstructions,
            bool? autoPrintOverride)
        {
            var cfg = ConfigStore.Load();
            var profile = ConfigStore.GetProfile(cfg, profileId);
            string jobId = Guid.NewGuid().ToString("N").Substring(0, 10);
            string nowStr = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff");

            string ext = Path.GetExtension(filename);
            if (string.IsNullOrEmpty(ext)) ext = GuessExt(mimeType);
            string dir = JobDir(jobId);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "original" + ext), rawBytes);

            var job = new PrintJob
            {
                id = jobId,
                created_at = nowStr,
                updated_at = nowStr,
                source = source,
                original_filename = filename,
                mime_type = mimeType,
                raw_size_bytes = rawBytes.Length,
                status = "processing",
                profile_id = profile.id,
                profile_name = profile.name,
                target_printer = cfg.target_printer,
                model_used = cfg.gemini_model
            };
            SaveJob(job);

            bool shouldAutoPrint = autoPrintOverride.HasValue ? autoPrintOverride.Value : cfg.auto_print;
            RunAiAndMaybePrint(job, rawBytes, cfg, profile, customInstructions, shouldAutoPrint);
            return GetJob(jobId);
        }

        public PrintJob ReprocessJob(string jobId, string profileId, string customInstructions)
        {
            var job = GetJob(jobId);
            if (job == null) throw new KeyNotFoundException("Impressão não encontrada.");
            string origPath = GetOriginalFilePath(jobId);
            if (string.IsNullOrEmpty(origPath) || !File.Exists(origPath))
                throw new FileNotFoundException("Arquivo original desta impressão não foi encontrado.");

            var cfg = ConfigStore.Load();
            var profile = ConfigStore.GetProfile(cfg, string.IsNullOrWhiteSpace(profileId) ? job.profile_id : profileId);

            job.status = "processing";
            ClearJobError(job);
            job.warnings = new List<string>();
            job.profile_id = profile.id;
            job.profile_name = profile.name;
            job.model_used = cfg.gemini_model;
            job.target_printer = cfg.target_printer;
            SaveJob(job);

            byte[] rawBytes = File.ReadAllBytes(origPath);
            RunAiAndMaybePrint(job, rawBytes, cfg, profile, customInstructions, false);
            return GetJob(jobId);
        }

        private void RunAiAndMaybePrint(
            PrintJob job,
            byte[] rawBytes,
            AppConfig cfg,
            PromptProfile profile,
            string customInstructions,
            bool autoPrint)
        {
            try
            {
                int durationMs;
                List<string> warnings;
                var receipt = GeminiClient.ProcessDocument(rawBytes, job.mime_type, cfg, profile, customInstructions, out durationMs, out warnings);
                job.receipt = receipt;
                job.duration_ms = durationMs;
                job.warnings = warnings ?? new List<string>();
                job.preview_text = ThermalRenderer.RenderPreviewText(receipt, cfg.chars_per_line);
                ClearJobError(job);
                job.status = "awaiting_approval";
                SaveJob(job);
            }
            catch (Exception ex)
            {
                Logger.Error("Falha ao processar job " + job.id + ": " + ex.Message);
                RecordJobError(job, ex, "gemini", "");
                return;
            }

            if (autoPrint)
            {
                if (string.IsNullOrWhiteSpace(cfg.target_printer))
                {
                    job.warnings.Add("Impressão automática ativa, mas nenhuma impressora real está configurada.");
                    SaveJob(job);
                }
                else
                {
                    try
                    {
                        PrintJobNow(job.id, cfg.target_printer);
                    }
                    catch
                    {
                        // PrintJobNow ja registrou o erro formatado e disparou notificacao na bandeja
                    }
                }
            }
        }

        public PrintJob PrintJobNow(string jobId, string targetPrinter)
        {
            var job = GetJob(jobId);
            if (job == null) throw new KeyNotFoundException("Impressão não encontrada.");
            if (job.receipt == null) throw new InvalidOperationException("Esta impressão ainda não possui cupom processado pela IA.");

            var cfg = ConfigStore.Load();
            string printerName = string.IsNullOrWhiteSpace(targetPrinter) ? cfg.target_printer : targetPrinter.Trim();
            if (string.IsNullOrWhiteSpace(printerName))
                throw new InvalidOperationException("Selecione uma impressora de destino nas Configurações antes de imprimir.");

            job.status = "printing";
            job.target_printer = printerName;
            ClearJobError(job);
            SaveJob(job);

            try
            {
                byte[] escpos = ThermalRenderer.RenderEscPos(job.receipt, cfg);
                string title = "Impressora IA - " + (job.receipt.title ?? "Cupom");
                if (title.Length > 55) title = title.Substring(0, 55);
                PrinterManager.SendRawToPrinter(printerName, escpos, title);
                job.status = "printed";
                job.printed_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff");
                SaveJob(job);
            }
            catch (Exception ex)
            {
                Logger.Error("Falha ao imprimir job " + job.id + " em '" + printerName + "': " + ex.Message);
                RecordJobError(job, ex, "printer", printerName);
                throw;
            }
            return job;
        }

        public void RefreshPreviews(AppConfig cfg)
        {
            foreach (var job in ListJobs())
            {
                if (job.receipt != null)
                {
                    job.preview_text = ThermalRenderer.RenderPreviewText(job.receipt, cfg.chars_per_line);
                    SaveJob(job);
                }
            }
        }

        public void DeleteJob(string jobId)
        {
            lock (_lock)
            {
                _jobs.Remove(jobId);
            }
            string dir = JobDir(jobId);
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            Broadcast(new Dictionary<string, object>
            {
                { "type", "job_deleted" },
                { "job_id", jobId }
            });
        }

        public void ClearJobs()
        {
            foreach (var job in ListJobs())
                DeleteJob(job.id);
        }
    }
}
