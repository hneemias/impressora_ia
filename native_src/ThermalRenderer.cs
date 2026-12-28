using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ImpressoraIA
{
    public static class ThermalRenderer
    {
        private static readonly byte[] CMD_INIT = { 0x1B, 0x40 };
        private static readonly byte[] CMD_ALIGN_LEFT = { 0x1B, 0x61, 0x00 };
        private static readonly byte[] CMD_ALIGN_CENTER = { 0x1B, 0x61, 0x01 };
        private static readonly byte[] CMD_ALIGN_RIGHT = { 0x1B, 0x61, 0x02 };
        private static readonly byte[] CMD_BOLD_ON = { 0x1B, 0x45, 0x01 };
        private static readonly byte[] CMD_BOLD_OFF = { 0x1B, 0x45, 0x00 };
        private static readonly byte[] CMD_SIZE_NORMAL = { 0x1D, 0x21, 0x00 };
        private static readonly byte[] CMD_SIZE_DOUBLE_H = { 0x1D, 0x21, 0x01 };
        private static readonly byte[] CMD_SIZE_DOUBLE = { 0x1D, 0x21, 0x11 };
        private static readonly byte[] CMD_CUT_PARTIAL = { 0x1D, 0x56, 0x42, 0x00 };
        private static readonly byte[] CMD_CASH_DRAWER = { 0x1B, 0x70, 0x00, 0x19, 0xFA };

        private static byte[] GetCodepageCommand(string encodingName)
        {
            if (encodingName == "cp860") return new byte[] { 0x1B, 0x74, 0x03 };
            if (encodingName == "cp850") return new byte[] { 0x1B, 0x74, 0x02 };
            if (encodingName == "cp1252") return new byte[] { 0x1B, 0x74, 0x10 };
            return new byte[0];
        }

        public static string StripAccents(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string normalized = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder();
            foreach (char ch in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(ch);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        public static string SanitizeText(string text, string encodingName)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string cleaned = text
                .Replace("\u2013", "-")
                .Replace("\u2014", "-")
                .Replace("\u2018", "'")
                .Replace("\u2019", "'")
                .Replace("\u201c", "\"")
                .Replace("\u201d", "\"")
                .Replace("\u2022", "*")
                .Replace("\u00a0", " ");
            if (encodingName == "ascii_clean")
                return StripAccents(cleaned);
            return cleaned;
        }

        public static byte[] EncodeThermal(string text, string encodingName)
        {
            string cleaned = SanitizeText(text, encodingName);
            if (encodingName == "ascii_clean")
                return Encoding.ASCII.GetBytes(cleaned);
            try
            {
                int cp = 860;
                if (encodingName == "cp850") cp = 850;
                else if (encodingName == "cp1252") cp = 1252;
                return Encoding.GetEncoding(cp).GetBytes(cleaned);
            }
            catch
            {
                return Encoding.ASCII.GetBytes(StripAccents(cleaned));
            }
        }

        private static List<string> WrapText(string text, int width)
        {
            var result = new List<string>();
            if (width <= 4)
            {
                result.Add(text ?? "");
                return result;
            }

            string normalized = (text ?? "").Replace("\r\n", "\n").Replace("\r", "\n");
            string[] paragraphs = normalized.Split('\n');
            foreach (string para in paragraphs)
            {
                if (string.IsNullOrWhiteSpace(para))
                {
                    result.Add("");
                    continue;
                }

                string[] words = para.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                string current = "";
                foreach (string word in words)
                {
                    if (word.Length > width)
                    {
                        if (current.Length > 0)
                        {
                            result.Add(current);
                            current = "";
                        }
                        int idx = 0;
                        while (idx < word.Length)
                        {
                            int len = Math.Min(width, word.Length - idx);
                            result.Add(word.Substring(idx, len));
                            idx += len;
                        }
                    }
                    else if (current.Length == 0)
                    {
                        current = word;
                    }
                    else if (current.Length + 1 + word.Length <= width)
                    {
                        current = current + " " + word;
                    }
                    else
                    {
                        result.Add(current);
                        current = word;
                    }
                }
                if (current.Length > 0) result.Add(current);
            }
            return result;
        }

        private static List<string> FormatLRLine(string left, string right, int width)
        {
            string l = (left ?? "").Trim();
            string r = (right ?? "").Trim();
            if (string.IsNullOrEmpty(r)) return WrapText(l, width);
            if (string.IsNullOrEmpty(l)) return new List<string> { r.PadLeft(width) };

            int gap = width - l.Length - r.Length;
            if (gap >= 1)
                return new List<string> { l + new string(' ', gap) + r };

            var wrapped = WrapText(l, width);
            string last = wrapped[wrapped.Count - 1];
            if (last.Length + 1 + r.Length <= width)
                wrapped[wrapped.Count - 1] = last + new string(' ', width - last.Length - r.Length) + r;
            else
                wrapped.Add(r.PadLeft(width));
            return wrapped;
        }

        private static string AlignPreview(string line, int width, string align)
        {
            string s = line ?? "";
            if (s.Length >= width) return s;
            if (align == "center")
            {
                int leftPad = (width - s.Length) / 2;
                int rightPad = width - s.Length - leftPad;
                return new string(' ', leftPad) + s + new string(' ', rightPad);
            }
            if (align == "right")
                return s.PadLeft(width);
            return s;
        }

        private static byte[] BuildEscPosQr(string data)
        {
            if (string.IsNullOrEmpty(data)) return new byte[0];
            byte[] payload = Encoding.UTF8.GetBytes(data);
            int storeLen = payload.Length + 3;
            byte pl = (byte)(storeLen & 0xFF);
            byte ph = (byte)((storeLen >> 8) & 0xFF);

            using (var ms = new MemoryStream())
            {
                ms.Write(CMD_ALIGN_CENTER, 0, CMD_ALIGN_CENTER.Length);
                byte[] model = { 0x1D, 0x28, 0x6B, 0x04, 0x00, 0x31, 0x41, 0x32, 0x00 };
                byte[] size = { 0x1D, 0x28, 0x6B, 0x03, 0x00, 0x31, 0x43, 0x06 };
                byte[] ecc = { 0x1D, 0x28, 0x6B, 0x03, 0x00, 0x31, 0x45, 0x31 };
                byte[] store = { 0x1D, 0x28, 0x6B, pl, ph, 0x31, 0x50, 0x30 };
                byte[] print = { 0x1D, 0x28, 0x6B, 0x03, 0x00, 0x31, 0x51, 0x30 };
                ms.Write(model, 0, model.Length);
                ms.Write(size, 0, size.Length);
                ms.Write(ecc, 0, ecc.Length);
                ms.Write(store, 0, store.Length);
                ms.Write(payload, 0, payload.Length);
                ms.Write(print, 0, print.Length);
                ms.WriteByte(0x0A);
                ms.Write(CMD_ALIGN_LEFT, 0, CMD_ALIGN_LEFT.Length);
                return ms.ToArray();
            }
        }

        private static decimal? ParseBrNum(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string cleaned = Regex.Replace(raw.Trim(), @"[^\d,.\-]", "");
            if (string.IsNullOrEmpty(cleaned)) return null;
            if (cleaned.Contains(",") && cleaned.Contains("."))
            {
                if (cleaned.LastIndexOf(',') > cleaned.LastIndexOf('.'))
                    cleaned = cleaned.Replace(".", "").Replace(",", ".");
                else
                    cleaned = cleaned.Replace(",", "");
            }
            else if (cleaned.Contains(","))
            {
                cleaned = cleaned.Replace(",", ".");
            }
            decimal val;
            if (decimal.TryParse(cleaned, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out val))
                return val;
            return null;
        }

        private static string FormatBrMoney(decimal val)
        {
            return val.ToString("#,##0.00", new CultureInfo("pt-BR"));
        }

        private static string FormatCompactQty(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string text = raw.Trim();
            if (Regex.IsMatch(text, "[a-zA-Z]")) return text;
            var num = ParseBrNum(text);
            if (!num.HasValue) return text;
            if (num.Value == decimal.Truncate(num.Value))
                return ((long)num.Value).ToString(CultureInfo.InvariantCulture);
            return num.Value.ToString("0.####", new CultureInfo("pt-BR"));
        }

        private static string ResolveItemDisplayPrice(ReceiptItem item, out decimal? qtyNum)
        {
            qtyNum = ParseBrNum(item.quantity);
            if (!string.IsNullOrWhiteSpace(item.total_price))
                return item.total_price.Trim();
            if (!string.IsNullOrWhiteSpace(item.unit_price))
            {
                var unitNum = ParseBrNum(item.unit_price);
                if (unitNum.HasValue && qtyNum.HasValue && qtyNum.Value != 1m)
                    return FormatBrMoney(unitNum.Value * qtyNum.Value);
                return item.unit_price.Trim();
            }
            return "";
        }

        private static List<string> WrapFirstAndRest(string text, int firstWidth, int restWidth)
        {
            var words = (text ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var lines = new List<string>();
            if (words.Length == 0) { lines.Add(""); return lines; }

            string cur = "";
            int limit = Math.Max(8, firstWidth);
            Action<string> push = delegate(string line)
            {
                lines.Add(line);
                limit = Math.Max(8, restWidth);
            };

            foreach (string word in words)
            {
                if (word.Length > limit)
                {
                    if (cur.Length > 0) { push(cur); cur = ""; }
                    int idx = 0;
                    while (idx < word.Length)
                    {
                        int len = Math.Min(limit, word.Length - idx);
                        string chunk = word.Substring(idx, len);
                        idx += len;
                        if (idx < word.Length) push(chunk);
                        else cur = chunk;
                    }
                }
                else if (cur.Length == 0)
                {
                    cur = word;
                }
                else if (cur.Length + 1 + word.Length <= limit)
                {
                    cur = cur + " " + word;
                }
                else
                {
                    push(cur);
                    cur = word;
                }
            }
            if (cur.Length > 0 || lines.Count == 0) lines.Add(cur);
            return lines;
        }

        private static List<string> FormatItemLines(ReceiptItem item, int width)
        {
            string qtyStr = FormatCompactQty(item.quantity);
            decimal? qtyNum;
            string priceStr = ResolveItemDisplayPrice(item, out qtyNum);

            string codeClean = (item.code ?? "").Trim();
            string descClean = (item.description ?? "").Trim();
            string fullDesc = (!string.IsNullOrEmpty(codeClean) && !descClean.StartsWith(codeClean, StringComparison.OrdinalIgnoreCase))
                ? (codeClean + " " + descClean).Trim()
                : descClean;

            var outLines = new List<string>();
            string qtyPrefix = "";
            if (!string.IsNullOrEmpty(qtyStr))
            {
                int colW = Math.Max(4, qtyStr.Length + 1);
                qtyPrefix = qtyStr.PadRight(colW);
            }

            string indent = new string(' ', qtyPrefix.Length);
            string rightPart = !string.IsNullOrEmpty(priceStr) ? (" " + priceStr) : "";
            int firstW = width - qtyPrefix.Length - rightPart.Length;
            int restW = width - indent.Length;

            if (firstW < 8 && !string.IsNullOrEmpty(priceStr))
            {
                var wrapped = WrapText((qtyPrefix + fullDesc).Trim(), width);
                for (int k = 0; k < wrapped.Count - 1; k++) outLines.Add(wrapped[k]);
                outLines.AddRange(FormatLRLine(wrapped[wrapped.Count - 1], priceStr, width));
            }
            else
            {
                var wrapped = WrapFirstAndRest(fullDesc, firstW, restW);
                string firstLine = wrapped[0];
                if (!string.IsNullOrEmpty(priceStr))
                {
                    int gap = Math.Max(1, width - qtyPrefix.Length - firstLine.Length - priceStr.Length);
                    outLines.Add(qtyPrefix + firstLine + new string(' ', gap) + priceStr);
                }
                else
                {
                    outLines.Add(qtyPrefix + firstLine);
                }
                for (int k = 1; k < wrapped.Count; k++)
                    outLines.Add(indent + wrapped[k]);
            }

            if (qtyNum.HasValue && qtyNum.Value != 1m && !string.IsNullOrWhiteSpace(item.unit_price) && item.unit_price.Trim() != priceStr)
            {
                outLines.Add(indent + "(" + qtyStr + " x " + item.unit_price.Trim() + ")");
            }

            if (!string.IsNullOrWhiteSpace(item.details))
            {
                string det = item.details.Trim();
                string detClean = det.Replace("Código:", "").Replace("Codigo:", "").Replace("código:", "").Replace("codigo:", "").Trim();
                if (string.IsNullOrEmpty(codeClean) || !string.Equals(detClean, codeClean, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string dl in WrapText("(" + det + ")", Math.Max(10, restW)))
                        outLines.Add(indent + dl);
                }
            }

            return outLines;
        }

        public static string RenderPreviewText(ReceiptDocument receipt, int charsPerLine)
        {
            if (receipt == null) return "";
            int width = Math.Max(24, Math.Min(64, charsPerLine));
            string sepDouble = new string('=', width);
            string sepSingle = new string('-', width);
            var lines = new List<string>();

            foreach (string l in WrapText((receipt.title ?? "").ToUpperInvariant(), width))
                lines.Add(AlignPreview(l, width, "center"));
            if (!string.IsNullOrWhiteSpace(receipt.subtitle))
            {
                foreach (string l in WrapText(receipt.subtitle, width))
                    lines.Add(AlignPreview(l, width, "center"));
            }
            lines.Add(sepDouble);

            if (receipt.metadata != null && receipt.metadata.Count > 0)
            {
                foreach (var f in receipt.metadata)
                    lines.AddRange(FormatLRLine((f.label ?? "") + ":", f.value ?? "", width));
                lines.Add(sepSingle);
            }

            var sections = receipt.sections ?? new List<ReceiptSection>();
            for (int i = 0; i < sections.Count; i++)
            {
                var sec = sections[i];
                if (!string.IsNullOrWhiteSpace(sec.heading))
                {
                    foreach (string l in WrapText(sec.heading.ToUpperInvariant(), width))
                        lines.Add(AlignPreview(l, width, "center"));
                    lines.Add(sepSingle);
                }

                if (sec.items != null && sec.items.Count > 0)
                {
                    bool hasQty = false;
                    foreach (var it in sec.items)
                    {
                        if (!string.IsNullOrWhiteSpace(it.quantity)) { hasQty = true; break; }
                    }
                    lines.AddRange(FormatLRLine(hasQty ? "QTD DESCRICAO" : "DESCRICAO", "VALOR", width));
                    lines.Add(sepSingle);
                    foreach (var item in sec.items)
                        lines.AddRange(FormatItemLines(item, width));
                }

                if (sec.lines != null)
                {
                    foreach (var lineObj in sec.lines)
                    {
                        foreach (string wrapped in WrapText(lineObj.text ?? "", width))
                            lines.Add(AlignPreview(wrapped, width, lineObj.align ?? "left"));
                    }
                }

                bool hasMore = i < sections.Count - 1
                    || (receipt.totals != null && receipt.totals.Count > 0)
                    || (receipt.footer_lines != null && receipt.footer_lines.Count > 0);
                if (hasMore) lines.Add(sepSingle);
            }

            if (receipt.totals != null && receipt.totals.Count > 0)
            {
                foreach (var row in receipt.totals)
                {
                    string lbl = row.highlight ? (row.label ?? "").ToUpperInvariant() : (row.label ?? "");
                    var formatted = FormatLRLine(lbl, row.value ?? "", width);
                    if (row.highlight)
                    {
                        lines.Add(sepDouble);
                        lines.AddRange(formatted);
                        lines.Add(sepDouble);
                    }
                    else
                    {
                        lines.AddRange(formatted);
                    }
                }
            }

            if (!QrCodeExtractor.IsTruncatedOrInvalidQr(receipt.qr_code))
            {
                lines.Add("");
                lines.Add(AlignPreview("[ QR CODE ]", width, "center"));
                string shortQr = receipt.qr_code.Length <= width
                    ? receipt.qr_code
                    : receipt.qr_code.Substring(0, width - 3) + "...";
                lines.Add(AlignPreview(shortQr, width, "center"));
            }

            if (receipt.footer_lines != null && receipt.footer_lines.Count > 0)
            {
                lines.Add("");
                foreach (string fl in receipt.footer_lines)
                {
                    foreach (string w in WrapText(fl ?? "", width))
                        lines.Add(AlignPreview(w, width, "center"));
                }
            }

            return string.Join("\n", lines.ToArray());
        }

        public static byte[] RenderEscPos(ReceiptDocument receipt, AppConfig cfg)
        {
            int width = Math.Max(24, Math.Min(64, cfg.chars_per_line));
            string enc = cfg.encoding ?? "cp860";
            string sepDouble = new string('=', width) + "\n";
            string sepSingle = new string('-', width) + "\n";

            using (var ms = new MemoryStream())
            {
                Action<byte[]> writeBytes = delegate(byte[] b)
                {
                    if (b != null && b.Length > 0) ms.Write(b, 0, b.Length);
                };

                Action<string, string, bool, string> writeLine = delegate(string text, string align, bool bold, string size)
                {
                    int effWidth = size == "double" ? Math.Max(12, width / 2) : width;
                    if (align == "center") writeBytes(CMD_ALIGN_CENTER);
                    else if (align == "right") writeBytes(CMD_ALIGN_RIGHT);
                    else writeBytes(CMD_ALIGN_LEFT);

                    if (bold) writeBytes(CMD_BOLD_ON);
                    if (size == "double") writeBytes(CMD_SIZE_DOUBLE);
                    else if (size == "double_height") writeBytes(CMD_SIZE_DOUBLE_H);

                    foreach (string wrapped in WrapText(text ?? "", effWidth))
                    {
                        writeBytes(EncodeThermal(wrapped, enc));
                        ms.WriteByte(0x0A);
                    }

                    if (size != "normal") writeBytes(CMD_SIZE_NORMAL);
                    if (bold) writeBytes(CMD_BOLD_OFF);
                    if (align != "left") writeBytes(CMD_ALIGN_LEFT);
                };

                writeBytes(CMD_INIT);
                writeBytes(GetCodepageCommand(enc));

                writeLine((receipt.title ?? "").ToUpperInvariant(), "center", true, "double_height");
                if (!string.IsNullOrWhiteSpace(receipt.subtitle))
                    writeLine(receipt.subtitle, "center", false, "normal");
                writeBytes(EncodeThermal(sepDouble, enc));

                if (receipt.metadata != null && receipt.metadata.Count > 0)
                {
                    foreach (var f in receipt.metadata)
                    {
                        foreach (string row in FormatLRLine((f.label ?? "") + ":", f.value ?? "", width))
                            writeBytes(EncodeThermal(row + "\n", enc));
                    }
                    writeBytes(EncodeThermal(sepSingle, enc));
                }

                var sections = receipt.sections ?? new List<ReceiptSection>();
                for (int i = 0; i < sections.Count; i++)
                {
                    var sec = sections[i];
                    if (!string.IsNullOrWhiteSpace(sec.heading))
                    {
                        writeLine(sec.heading.ToUpperInvariant(), "center", true, "normal");
                        writeBytes(EncodeThermal(sepSingle, enc));
                    }

                    if (sec.items != null && sec.items.Count > 0)
                    {
                        bool hasQty = false;
                        foreach (var it in sec.items)
                        {
                            if (!string.IsNullOrWhiteSpace(it.quantity)) { hasQty = true; break; }
                        }
                        writeBytes(CMD_BOLD_ON);
                        foreach (string row in FormatLRLine(hasQty ? "QTD DESCRICAO" : "DESCRICAO", "VALOR", width))
                            writeBytes(EncodeThermal(row + "\n", enc));
                        writeBytes(CMD_BOLD_OFF);
                        writeBytes(EncodeThermal(sepSingle, enc));

                        foreach (var item in sec.items)
                        {
                            foreach (string row in FormatItemLines(item, width))
                                writeBytes(EncodeThermal(row + "\n", enc));
                        }
                    }

                    if (sec.lines != null)
                    {
                        foreach (var lineObj in sec.lines)
                            writeLine(lineObj.text ?? "", lineObj.align ?? "left", lineObj.bold, lineObj.size ?? "normal");
                    }

                    bool hasMore = i < sections.Count - 1
                        || (receipt.totals != null && receipt.totals.Count > 0)
                        || (receipt.footer_lines != null && receipt.footer_lines.Count > 0);
                    if (hasMore) writeBytes(EncodeThermal(sepSingle, enc));
                }

                if (receipt.totals != null && receipt.totals.Count > 0)
                {
                    foreach (var row in receipt.totals)
                    {
                        if (row.highlight)
                        {
                            writeBytes(EncodeThermal(sepDouble, enc));
                            writeBytes(CMD_BOLD_ON);
                            writeBytes(CMD_SIZE_DOUBLE_H);
                            foreach (string l in FormatLRLine((row.label ?? "").ToUpperInvariant(), row.value ?? "", width))
                                writeBytes(EncodeThermal(l + "\n", enc));
                            writeBytes(CMD_SIZE_NORMAL);
                            writeBytes(CMD_BOLD_OFF);
                            writeBytes(EncodeThermal(sepDouble, enc));
                        }
                        else
                        {
                            foreach (string l in FormatLRLine(row.label ?? "", row.value ?? "", width))
                                writeBytes(EncodeThermal(l + "\n", enc));
                        }
                    }
                }

                if (!QrCodeExtractor.IsTruncatedOrInvalidQr(receipt.qr_code))
                {
                    ms.WriteByte(0x0A);
                    writeBytes(BuildEscPosQr(receipt.qr_code));
                }

                if (receipt.footer_lines != null && receipt.footer_lines.Count > 0)
                {
                    ms.WriteByte(0x0A);
                    foreach (string fl in receipt.footer_lines)
                        writeLine(fl ?? "", "center", false, "normal");
                }

                int feed = Math.Max(1, cfg.feed_lines);
                for (int f = 0; f < feed; f++) ms.WriteByte(0x0A);
                if (cfg.auto_cut) writeBytes(CMD_CUT_PARTIAL);
                if (cfg.open_cash_drawer) writeBytes(CMD_CASH_DRAWER);

                return ms.ToArray();
            }
        }

        public static ReceiptDocument BuildTestReceipt(string printerName, int paperWidthMm, int charsPerLine)
        {
            return new ReceiptDocument
            {
                document_type = "Teste de Impressão",
                title = "IMPRESSORA IA - TESTE",
                subtitle = string.Format("Papel {0}mm ({1} colunas)", paperWidthMm, charsPerLine),
                metadata = new List<KeyValueField>
                {
                    new KeyValueField("Data/Hora", DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss")),
                    new KeyValueField("Destino", string.IsNullOrWhiteSpace(printerName) ? "Não selecionada" : printerName),
                    new KeyValueField("Status", "Conexão ESC/POS OK")
                },
                sections = new List<ReceiptSection>
                {
                    new ReceiptSection
                    {
                        heading = "Teste de Itens e Alinhamento",
                        items = new List<ReceiptItem>
                        {
                            new ReceiptItem { description = "Serviço de Impressão IA", quantity = "1", unit_price = "0,00", total_price = "0,00" },
                            new ReceiptItem { description = "Acentuação: áéíóú ãõ çÇ", quantity = "2", unit_price = "10,00", total_price = "20,00" }
                        },
                        lines = new List<TextLine>
                        {
                            new TextLine { text = "Linha alinhada à esquerda", align = "left" },
                            new TextLine { text = "Linha centralizada em negrito", align = "center", bold = true },
                            new TextLine { text = "Linha alinhada à direita", align = "right" }
                        }
                    }
                },
                totals = new List<TotalRow>
                {
                    new TotalRow { label = "TOTAL TESTE", value = "R$ 20,00", highlight = true }
                },
                footer_lines = new List<string>
                {
                    "Se este cupom imprimiu nítido e cortou,",
                    "sua impressora térmica está pronta!"
                },
                ai_notes = "Cupom de teste gerado localmente sem consumo de API."
            };
        }
    }
}
