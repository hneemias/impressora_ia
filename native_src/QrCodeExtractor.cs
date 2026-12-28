using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ZXing;
using ZXing.Common;

namespace ImpressoraIA
{
    public static class QrCodeExtractor
    {
        public static bool IsPixPayload(string text)
        {
            string t = (text ?? "").Trim();
            return t.StartsWith("000201", StringComparison.Ordinal) ||
                   t.IndexOf("br.gov.bcb.pix", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsTruncatedOrInvalidQr(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            string t = text.Trim();
            if (t.Contains("...") || t.Contains("\u2026")) return true;
            if (t.StartsWith("000201", StringComparison.Ordinal) && t.Length < 35) return true;
            return false;
        }

        public static string PickBestQr(List<string> decoded)
        {
            if (decoded == null || decoded.Count == 0) return null;
            foreach (string s in decoded)
            {
                if (IsPixPayload(s)) return s;
            }
            return decoded[0];
        }

        public static List<string> ExtractQrCodes(byte[] rawBytes, string mimeType)
        {
            var found = new List<string>();
            if (rawBytes == null || rawBytes.Length == 0) return found;

            Action<string> addUnique = delegate(string val)
            {
                if (!string.IsNullOrWhiteSpace(val))
                {
                    string clean = val.Trim();
                    if (!IsTruncatedOrInvalidQr(clean) && !found.Contains(clean))
                        found.Add(clean);
                }
            };

            if (mimeType == "image/png" || mimeType == "image/jpeg" || mimeType == "image/webp")
            {
                try
                {
                    using (var ms = new MemoryStream(rawBytes))
                    using (var bmp = new Bitmap(ms))
                    {
                        foreach (string s in DecodeBitmap(bmp)) addUnique(s);
                    }
                }
                catch { }
                return SortResults(found);
            }

            if (mimeType == "application/pdf")
            {
                // 1) Extrai imagens embutidas direto do PDF (DCTDecode JPEG e FlateDecode RGB/Gray/1-bit)
                try
                {
                    foreach (Bitmap bmp in ExtractPdfEmbeddedImages(rawBytes))
                    {
                        using (bmp)
                        {
                            foreach (string s in DecodeBitmap(bmp)) addUnique(s);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn("Erro ao inspecionar imagens do PDF para QR: " + ex.Message);
                }

                // 2) Fallback: se Ghostscript estiver disponivel, renderiza paginas (pega QR Codes vetoriais!)
                if (found.Count == 0 && GhostscriptConverter.IsAvailable())
                {
                    try
                    {
                        foreach (string s in DecodePdfViaGhostscript(rawBytes)) addUnique(s);
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("Erro no fallback Ghostscript QR: " + ex.Message);
                    }
                }
            }

            var sorted = SortResults(found);
            if (sorted.Count > 0)
            {
                Logger.Info(string.Format("Decodificado(s) {0} QR Code(s) real(is) do documento.", sorted.Count));
            }
            return sorted;
        }

        private static List<string> SortResults(List<string> items)
        {
            items.Sort(delegate(string a, string b)
            {
                int pa = IsPixPayload(a) ? 0 : 1;
                int pb = IsPixPayload(b) ? 0 : 1;
                if (pa != pb) return pa.CompareTo(pb);
                return b.Length.CompareTo(a.Length);
            });
            return items;
        }

        private static BarcodeReader CreateReader()
        {
            return new BarcodeReader
            {
                AutoRotate = true,
                Options = new DecodingOptions
                {
                    TryHarder = true,
                    TryInverted = true,
                    PossibleFormats = new List<BarcodeFormat> { BarcodeFormat.QR_CODE }
                }
            };
        }

        private static List<string> DecodeBitmap(Bitmap bmp)
        {
            var results = new List<string>();
            if (bmp == null || bmp.Width < 20 || bmp.Height < 20) return results;

            var reader = CreateReader();
            Action<Bitmap> tryDecode = delegate(Bitmap img)
            {
                try
                {
                    var multi = reader.DecodeMultiple(img);
                    if (multi != null)
                    {
                        foreach (var r in multi)
                        {
                            if (r != null && !string.IsNullOrWhiteSpace(r.Text) && !results.Contains(r.Text.Trim()))
                                results.Add(r.Text.Trim());
                        }
                    }
                }
                catch { }

                if (results.Count == 0)
                {
                    try
                    {
                        var single = reader.Decode(img);
                        if (single != null && !string.IsNullOrWhiteSpace(single.Text) && !results.Contains(single.Text.Trim()))
                            results.Add(single.Text.Trim());
                    }
                    catch { }
                }
            };

            tryDecode(bmp);

            // Se for pagina A4 renderizada, tenta tambem recortes (metade inferior / quadrantes)
            if (results.Count == 0 && Math.Max(bmp.Width, bmp.Height) >= 900)
            {
                int w = bmp.Width;
                int h = bmp.Height;
                Rectangle[] rects =
                {
                    new Rectangle(0, h / 2, w, h - h / 2),
                    new Rectangle(w / 2, h / 2, w - w / 2, h - h / 2),
                    new Rectangle(0, h / 2, w / 2, h - h / 2),
                    new Rectangle(w / 2, 0, w - w / 2, h / 2)
                };
                foreach (var rect in rects)
                {
                    if (rect.Width < 50 || rect.Height < 50) continue;
                    using (var crop = bmp.Clone(rect, bmp.PixelFormat))
                    {
                        tryDecode(crop);
                        if (results.Count > 0) break;
                    }
                }
            }

            return results;
        }

        private static List<string> DecodePdfViaGhostscript(byte[] pdfBytes)
        {
            var results = new List<string>();
            string tempDir = Path.Combine(Path.GetTempPath(), "ImpressoraIA_QR_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            string inPdf = Path.Combine(tempDir, "in.pdf");
            string outPattern = Path.Combine(tempDir, "page_%d.png");

            try
            {
                File.WriteAllBytes(inPdf, pdfBytes);
                var psi = new ProcessStartInfo
                {
                    FileName = AppPaths.GhostscriptExe,
                    Arguments = string.Format(
                        "-q -dNOPAUSE -dBATCH -dSAFER -dFirstPage=1 -dLastPage=4 -sDEVICE=pnggray -r220 -sOutputFile=\"{0}\" \"{1}\"",
                        outPattern, inPdf
                    ),
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var proc = Process.Start(psi))
                {
                    if (!proc.WaitForExit(20000))
                    {
                        try { proc.Kill(); } catch { }
                        return results;
                    }
                }

                foreach (string png in Directory.GetFiles(tempDir, "page_*.png"))
                {
                    using (var bmp = new Bitmap(png))
                    {
                        foreach (string s in DecodeBitmap(bmp))
                        {
                            if (!results.Contains(s)) results.Add(s);
                        }
                    }
                    if (results.Count > 0) break;
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
            return results;
        }

        /// <summary>
        /// Extrator leve de imagens embutidas em streams PDF (/Subtype /Image) sem dependencias externas.
        /// Suporta DCTDecode (JPEG) e FlateDecode (RGB 24-bit, Gray 8-bit, Mono 1-bit).
        /// </summary>
        private static List<Bitmap> ExtractPdfEmbeddedImages(byte[] pdf)
        {
            var bitmaps = new List<Bitmap>();
            string latin = Encoding.GetEncoding(28591).GetString(pdf);

            int pos = 0;
            while (pos < latin.Length)
            {
                int streamIdx = latin.IndexOf("stream", pos, StringComparison.Ordinal);
                if (streamIdx < 0) break;

                int dictStart = latin.LastIndexOf("<<", streamIdx, Math.Min(streamIdx, 2048), StringComparison.Ordinal);
                int endStreamIdx = latin.IndexOf("endstream", streamIdx + 6, StringComparison.Ordinal);
                if (endStreamIdx < 0) break;

                pos = endStreamIdx + 9;
                if (dictStart < 0) continue;

                string dict = latin.Substring(dictStart, streamIdx - dictStart);
                if (dict.IndexOf("/Subtype", StringComparison.Ordinal) < 0 ||
                    dict.IndexOf("/Image", StringComparison.Ordinal) < 0)
                    continue;

                int dataStart = streamIdx + 6;
                if (dataStart < pdf.Length && pdf[dataStart] == '\r') dataStart++;
                if (dataStart < pdf.Length && pdf[dataStart] == '\n') dataStart++;

                int dataEnd = endStreamIdx;
                while (dataEnd > dataStart && (pdf[dataEnd - 1] == '\n' || pdf[dataEnd - 1] == '\r'))
                    dataEnd--;

                int dataLen = dataEnd - dataStart;
                if (dataLen <= 16) continue;

                byte[] streamBytes = new byte[dataLen];
                Buffer.BlockCopy(pdf, dataStart, streamBytes, 0, dataLen);

                try
                {
                    if (dict.IndexOf("/DCTDecode", StringComparison.Ordinal) >= 0)
                    {
                        using (var ms = new MemoryStream(streamBytes))
                        {
                            bitmaps.Add(new Bitmap(ms));
                        }
                    }
                    else if (dict.IndexOf("/FlateDecode", StringComparison.Ordinal) >= 0)
                    {
                        int width = ExtractPdfInt(dict, "/Width");
                        int height = ExtractPdfInt(dict, "/Height");
                        int bpc = ExtractPdfInt(dict, "/BitsPerComponent");
                        if (bpc <= 0) bpc = 8;
                        if (width >= 25 && height >= 25 && width <= 4000 && height <= 4000)
                        {
                            byte[] rawPixels = ZlibDecompress(streamBytes);
                            if (rawPixels != null && rawPixels.Length > 0)
                            {
                                bool isGray = dict.IndexOf("/DeviceGray", StringComparison.Ordinal) >= 0;
                                bool isRgb = dict.IndexOf("/DeviceRGB", StringComparison.Ordinal) >= 0;
                                var bmp = BuildBitmapFromRaw(rawPixels, width, height, bpc, isGray, isRgb);
                                if (bmp != null) bitmaps.Add(bmp);
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            return bitmaps;
        }

        private static int ExtractPdfInt(string dict, string key)
        {
            var m = Regex.Match(dict, Regex.Escape(key) + @"\s+(\d+)");
            if (m.Success)
            {
                int val;
                if (int.TryParse(m.Groups[1].Value, out val)) return val;
            }
            return 0;
        }

        private static byte[] ZlibDecompress(byte[] data)
        {
            if (data == null || data.Length < 6) return null;
            int offset = (data[0] == 0x78) ? 2 : 0;
            try
            {
                using (var input = new MemoryStream(data, offset, data.Length - offset))
                using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    deflate.CopyTo(output);
                    return output.ToArray();
                }
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap BuildBitmapFromRaw(byte[] raw, int w, int h, int bpc, bool isGray, bool isRgb)
        {
            // RGB 8-bit por canal
            if ((isRgb || (!isGray && raw.Length >= w * h * 3)) && bpc == 8 && raw.Length >= w * h * 3)
            {
                var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                var rect = new Rectangle(0, 0, w, h);
                var bd = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    byte[] row = new byte[bd.Stride];
                    for (int y = 0; y < h; y++)
                    {
                        int src = y * w * 3;
                        for (int x = 0; x < w; x++)
                        {
                            row[x * 3 + 0] = raw[src + x * 3 + 2]; // B
                            row[x * 3 + 1] = raw[src + x * 3 + 1]; // G
                            row[x * 3 + 2] = raw[src + x * 3 + 0]; // R
                        }
                        Marshal.Copy(row, 0, IntPtr.Add(bd.Scan0, y * bd.Stride), bd.Stride);
                    }
                }
                finally { bmp.UnlockBits(bd); }
                return bmp;
            }

            // Grayscale 8-bit
            if (bpc == 8 && raw.Length >= w * h)
            {
                var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                var rect = new Rectangle(0, 0, w, h);
                var bd = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    byte[] row = new byte[bd.Stride];
                    for (int y = 0; y < h; y++)
                    {
                        int src = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            byte v = raw[src + x];
                            row[x * 3 + 0] = v;
                            row[x * 3 + 1] = v;
                            row[x * 3 + 2] = v;
                        }
                        Marshal.Copy(row, 0, IntPtr.Add(bd.Scan0, y * bd.Stride), bd.Stride);
                    }
                }
                finally { bmp.UnlockBits(bd); }
                return bmp;
            }

            // 1-bit monocromatico (muito comum em QR Codes gerados por relatorios ERP!)
            int rowBytes = (w + 7) / 8;
            if (bpc == 1 && raw.Length >= rowBytes * h)
            {
                var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                var rect = new Rectangle(0, 0, w, h);
                var bd = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    byte[] row = new byte[bd.Stride];
                    for (int y = 0; y < h; y++)
                    {
                        int src = y * rowBytes;
                        for (int x = 0; x < w; x++)
                        {
                            int bit = (raw[src + (x >> 3)] >> (7 - (x & 7))) & 1;
                            byte v = (bit != 0) ? (byte)255 : (byte)0;
                            row[x * 3 + 0] = v;
                            row[x * 3 + 1] = v;
                            row[x * 3 + 2] = v;
                        }
                        Marshal.Copy(row, 0, IntPtr.Add(bd.Scan0, y * bd.Stride), bd.Stride);
                    }
                }
                finally { bmp.UnlockBits(bd); }
                return bmp;
            }

            return null;
        }
    }
}
