using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ImpressoraIA
{
    public class SpoolerServer
    {
        private readonly string _host;
        private readonly int _port;
        private readonly Action<byte[], string, string> _onJobReceived;
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _stopRequested;

        public bool IsRunning { get; private set; }
        public string LastError { get; private set; }

        public SpoolerServer(string host, int port, Action<byte[], string, string> onJobReceived)
        {
            _host = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host;
            _port = port;
            _onJobReceived = onJobReceived;
        }

        public void Start()
        {
            _stopRequested = false;
            Exception lastEx = null;

            for (int attempt = 1; attempt <= 8; attempt++)
            {
                try
                {
                    IPAddress ip = IPAddress.Parse(_host);
                    _listener = new TcpListener(ip, _port);
                    _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    _listener.Start();
                    IsRunning = true;
                    LastError = null;
                    Logger.Info(string.Format("Spooler TCP escutando em {0}:{1}", _host, _port));

                    _acceptThread = new Thread(AcceptLoop);
                    _acceptThread.IsBackground = true;
                    _acceptThread.Name = "SpoolerAccept";
                    _acceptThread.Start();
                    return;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    Logger.Warn(string.Format("Tentativa {0}/8 de abrir spooler TCP {1}:{2} falhou: {3}", attempt, _host, _port, ex.Message));
                    if (attempt < 8) Thread.Sleep(700);
                }
            }

            IsRunning = false;
            LastError = lastEx != null ? lastEx.Message : "Erro ao iniciar spooler TCP.";
            Logger.Error("Não foi possível iniciar Spooler TCP: " + LastError);
        }

        public void Stop()
        {
            _stopRequested = true;
            IsRunning = false;
            try
            {
                if (_listener != null) _listener.Stop();
            }
            catch
            {
            }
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
            byte[] rawPayload = null;
            try
            {
                using (client)
                using (var stream = client.GetStream())
                using (var ms = new MemoryStream())
                {
                    byte[] buffer = new byte[65536];
                    stream.ReadTimeout = 10000;
                    while (true)
                    {
                        try
                        {
                            int read = stream.Read(buffer, 0, buffer.Length);
                            if (read <= 0) break;
                            ms.Write(buffer, 0, read);
                            stream.ReadTimeout = 2000;
                        }
                        catch (IOException)
                        {
                            break;
                        }
                    }
                    rawPayload = ms.ToArray();
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("Erro lendo stream TCP do spooler: " + ex.Message);
            }

            if (rawPayload == null || rawPayload.Length == 0)
                return;

            string mime;
            string ext;
            byte[] cleaned = DetectPayloadFormat(rawPayload, out mime, out ext);

            // Se veio PostScript (Windows 7 driver PostScript), converte para PDF via Ghostscript embutido
            if (mime == "application/postscript" && GhostscriptConverter.IsAvailable())
            {
                try
                {
                    cleaned = GhostscriptConverter.ConvertPostScriptToPdf(cleaned);
                    mime = "application/pdf";
                    ext = ".pdf";
                }
                catch (Exception ex)
                {
                    Logger.Error("Falha na conversão PS->PDF: " + ex.Message);
                }
            }

            string filename = string.Format("impressao_{0:yyyyMMdd_HHmmss}{1}", DateTime.Now, ext);
            Logger.Info(string.Format("Recebido job via TCP ({0} bytes, {1})", cleaned.Length, mime));
            _onJobReceived(cleaned, mime, filename);
        }

        private static int IndexOfBytes(byte[] haystack, byte[] needle, int maxSearchLen)
        {
            int limit = Math.Min(haystack.Length, maxSearchLen) - needle.Length;
            for (int i = 0; i <= limit; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return i;
            }
            return -1;
        }

        private static int LastIndexOfBytes(byte[] haystack, byte[] needle)
        {
            for (int i = haystack.Length - needle.Length; i >= 0; i--)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return i;
            }
            return -1;
        }

        public static byte[] DetectPayloadFormat(byte[] rawBytes, out string mimeType, out string ext)
        {
            byte[] pdfMagic = Encoding.ASCII.GetBytes("%PDF-");
            int pdfIdx = IndexOfBytes(rawBytes, pdfMagic, 4096);
            if (pdfIdx >= 0)
            {
                int len = rawBytes.Length - pdfIdx;
                byte[] sub = new byte[len];
                Buffer.BlockCopy(rawBytes, pdfIdx, sub, 0, len);
                byte[] eofMagic = Encoding.ASCII.GetBytes("%%EOF");
                int eofIdx = LastIndexOfBytes(sub, eofMagic);
                if (eofIdx >= 0)
                {
                    int finalLen = eofIdx + 5;
                    byte[] trimmed = new byte[finalLen + 1];
                    Buffer.BlockCopy(sub, 0, trimmed, 0, finalLen);
                    trimmed[finalLen] = (byte)'\n';
                    sub = trimmed;
                }
                mimeType = "application/pdf";
                ext = ".pdf";
                return sub;
            }

            if (rawBytes.Length >= 8 && rawBytes[0] == 0x89 && rawBytes[1] == 0x50 && rawBytes[2] == 0x4E && rawBytes[3] == 0x47)
            {
                mimeType = "image/png";
                ext = ".png";
                return rawBytes;
            }

            if (rawBytes.Length >= 3 && rawBytes[0] == 0xFF && rawBytes[1] == 0xD8 && rawBytes[2] == 0xFF)
            {
                mimeType = "image/jpeg";
                ext = ".jpg";
                return rawBytes;
            }

            byte[] psMagic = Encoding.ASCII.GetBytes("%!PS");
            int psIdx = IndexOfBytes(rawBytes, psMagic, 4096);
            if (psIdx >= 0)
            {
                int len = rawBytes.Length - psIdx;
                byte[] sub = new byte[len];
                Buffer.BlockCopy(rawBytes, psIdx, sub, 0, len);
                mimeType = "application/postscript";
                ext = ".ps";
                return sub;
            }

            mimeType = "text/plain";
            ext = ".txt";
            return rawBytes;
        }
    }
}
