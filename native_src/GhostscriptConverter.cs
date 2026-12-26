using System;
using System.Diagnostics;
using System.IO;

namespace ImpressoraIA
{
    public static class GhostscriptConverter
    {
        public static bool IsAvailable()
        {
            return File.Exists(AppPaths.GhostscriptExe);
        }

        public static byte[] ConvertPostScriptToPdf(byte[] psBytes)
        {
            if (!IsAvailable())
            {
                throw new InvalidOperationException(
                    "Documento recebido em PostScript (.ps), mas o conversor Ghostscript embutido (gs\\gswin32c.exe) não foi encontrado. " +
                    "No Windows 7 use o instalador Impressora IA Win7; no Windows 10/11 reinstale a impressora virtual com Microsoft Print To PDF."
                );
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "ImpressoraIA_GS_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            string inPs = Path.Combine(tempDir, "input.ps");
            string outPdf = Path.Combine(tempDir, "output.pdf");

            try
            {
                File.WriteAllBytes(inPs, psBytes);
                var psi = new ProcessStartInfo
                {
                    FileName = AppPaths.GhostscriptExe,
                    Arguments = string.Format(
                        "-q -dNOPAUSE -dBATCH -dSAFER -sDEVICE=pdfwrite -dCompatibilityLevel=1.4 -sOutputFile=\"{0}\" \"{1}\"",
                        outPdf, inPs
                    ),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };

                using (var proc = Process.Start(psi))
                {
                    string stderr = proc.StandardError.ReadToEnd();
                    if (!proc.WaitForExit(30000))
                    {
                        try { proc.Kill(); } catch { }
                        throw new TimeoutException("Tempo esgotado ao converter PostScript para PDF.");
                    }
                    if (proc.ExitCode != 0 || !File.Exists(outPdf))
                    {
                        throw new InvalidOperationException("Falha ao converter PostScript para PDF: " + stderr);
                    }
                }

                byte[] pdf = File.ReadAllBytes(outPdf);
                Logger.Info(string.Format("PostScript ({0} bytes) convertido para PDF ({1} bytes) via Ghostscript.", psBytes.Length, pdf.Length));
                return pdf;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
