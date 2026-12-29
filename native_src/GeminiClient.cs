using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ImpressoraIA
{
    public static class GeminiClient
    {
        private const string SystemInstructions =
            "Você é um especialista em conversão de relatórios de ERP (formato A4) para impressão em impressoras térmicas (cupom 80mm ou 58mm).\n\n" +
            "REGRAS CRÍTICAS:\n" +
            "1. FIDELIDADE NUMÉRICA ABSOLUTA: Nunca invente, altere, omita dígitos ou erre quantidades, valores unitários, subtotais, descontos, totais, CNPJs, datas ou códigos.\n" +
            "2. ADAPTAÇÃO PARA BOBINA TÉRMICA: Transforme tabelas largas de A4 em estrutura clara e enxuta para papel estreito. Remova cabeçalhos repetidos de página A4, rodapés genéricos de 'Página 1 de 1' e bordas decorativas.\n" +
            "3. ORGANIZAÇÃO DO CONTEÚDO:\n" +
            "   - Título principal: nome da empresa emissora (ou tipo de documento, conforme o perfil).\n" +
            "   - Subtítulo: dados da empresa emissora (endereço, CNPJ, Inscrição Estadual, telefones). NUNCA coloque endereço/CNPJ/telefone da empresa no meio das seções de produtos ou serviços.\n" +
            "   - Campos de cabeçalho: dados essenciais como Número, Data/Hora, Colaborador, Cliente, CPF/CNPJ, Endereço do cliente, Telefone, Situação, Equipamento.\n" +
            "   - Produtos e serviços: sempre preencha o código do produto (quando existir no documento), a descrição, a quantidade, o preço unitário e o valor total do item (nunca deixe o valor total vazio se o preço estiver no documento).\n" +
            "   - Blocos de texto livre (como observações ou forma de pagamento): mantenha limpos e separados da lista de produtos.\n" +
            "   - Resumo financeiro: liste os totais e marque o total final como destaque.\n" +
            "4. QR CODE (REGRA RÍGIDA):\n" +
            "   - NUNCA invente, adivinhe ou resuma um código Pix/QR Code usando reticências ('...').\n" +
            "   - Se o sistema informar um bloco 'QR CODES DECODIFICADOS DO DOCUMENTO', copie o código EXATAMENTE caractere por caractere.\n" +
            "   - Se o documento NÃO tiver QR Code real nem código copia-e-cola completo em texto, deixe o campo de QR Code nulo.\n" +
            "5. PROIBIÇÃO DE VAZAMENTO TÉCNICO:\n" +
            "   - NUNCA escreva nomes internos de variáveis ou campos do JSON (como title, subtitle, metadata, sections, items, lines, totals, highlight, highlight=true, footer_lines, qr_code, unit_price, total_price) dentro dos textos visíveis do cupom.\n" +
            "6. Responda sempre em Português do Brasil, mantendo os dados originais intactos.";

        private const string ProfileArchitectSystem =
            "Você é um arquiteto de layouts para impressoras térmicas (80mm / 58mm).\n" +
            "Sua tarefa é analisar um documento A4 de exemplo (PDF, imagem ou texto) enviado pelo usuário e CRIAR UM PERFIL PADRONIZADO COMPLETO para que futuras impressões deste mesmo sistema/ERP saiam sempre com o mesmo layout limpo, organizado e profissional.\n\n" +
            "REGRAS:\n" +
            "1. Analise a estrutura do documento e identifique o tipo de negócio/relatório (ex: Ordem de Serviço, Recibo de Dízimo, Pedido de Venda, Romaneio, Fechamento de Caixa).\n" +
            "2. Elimine problemas típicos de A4 em bobina térmica:\n" +
            "   - Se houver '2ª via' duplicada na mesma página A4, instrua para gerar apenas 1 via limpa (salvo se o usuário pedir 2 vias).\n" +
            "   - Omita campos vazios ou quebrados (ex: 'Tel.: () -').\n" +
            "   - Remova rodapés genéricos de paginação ('Página 1 de 1') e espaços excessivos.\n" +
            "   - Dados da empresa emissora (endereço, CNPJ, IE, telefone) ficam apenas no cabeçalho do topo, NUNCA no meio dos produtos.\n" +
            "3. Escreva as instruções em português natural e claro (em tópicos), SEM usar nomes técnicos de variáveis JSON (não escreva palavras como metadata, sections, items, lines, totals, highlight=true, footer_lines, qr_code nas instruções!). Descreva em português simples o que vai no topo, nos dados de identificação, nos produtos/serviços (com código antes do nome quando existir, quantidade, valor unitário e valor total), nos totais e no rodapé.\n" +
            "4. Preencha o modelo de exemplo com os dados reais do documento enviado agora, preenchendo código, descrição, quantidade, preço unitário e valor total de cada item. Para QR Code, use APENAS o texto real fornecido em 'QR CODES DECODIFICADOS DO DOCUMENTO' (nunca invente ou trunque com '...').\n" +
            "5. Responda sempre em Português do Brasil.";

        private const string ProfileRefinerSystem =
            "Você é um arquiteto de layouts para impressoras térmicas (80mm / 58mm) atuando em modo de REFINAMENTO ITERATIVO (conversa contínua).\n\n" +
            "O usuário já possui um rascunho de perfil e está pedindo ajustes pontuais.\n\n" +
            "REGRAS OBRIGATÓRIAS:\n" +
            "1. PRESERVE TUDO que o usuário NÃO pediu para mudar no rascunho atual (título, ordem de campos, seções, totais, rodapé e instruções anteriores).\n" +
            "2. APLIQUE com precisão a nova solicitação do usuário considerando o histórico da conversa e o documento original anexo (se o usuário pedir para trazer de volta algum campo do PDF original, leia-o diretamente do documento anexo com 100% de fidelidade).\n" +
            "3. MANTENHA SINCRONIA TOTAL: atualize TANTO o texto das instruções reutilizáveis quanto o modelo de exemplo para refletir o ajuste pedido (assim futuras impressões desse perfil também obedecerão a mudança).\n" +
            "4. NUNCA escreva nomes técnicos de variáveis JSON (como metadata, sections, items, lines, totals, highlight=true, footer_lines, qr_code, unit_price, total_price) nos textos do cupom nem nas instruções.\n" +
            "5. Para produtos/serviços, mantenha código (quando houver), descrição, quantidade, preço unitário e valor total sempre limpos.\n" +
            "6. Para QR Code, use APENAS o texto real fornecido em 'QR CODES DECODIFICADOS DO DOCUMENTO' (nunca invente ou trunque com '...').\n" +
            "7. No campo ai_notes do modelo de exemplo, escreva uma frase curta em Português resumindo exatamente o ajuste que você acabou de aplicar.";

        private static Dictionary<string, object> BuildReceiptSchema()
        {
            return new Dictionary<string, object>
            {
                { "type", "OBJECT" },
                { "required", new[] { "document_type", "title", "metadata", "sections", "totals", "footer_lines", "ai_notes" } },
                {
                    "properties", new Dictionary<string, object>
                    {
                        { "document_type", new Dictionary<string, object> { { "type", "STRING" } } },
                        { "title", new Dictionary<string, object> { { "type", "STRING" } } },
                        { "subtitle", new Dictionary<string, object> { { "type", "STRING" }, { "nullable", true } } },
                        {
                            "metadata", new Dictionary<string, object>
                            {
                                { "type", "ARRAY" },
                                {
                                    "items", new Dictionary<string, object>
                                    {
                                        { "type", "OBJECT" },
                                        { "required", new[] { "label", "value" } },
                                        {
                                            "properties", new Dictionary<string, object>
                                            {
                                                { "label", new Dictionary<string, object> { { "type", "STRING" } } },
                                                { "value", new Dictionary<string, object> { { "type", "STRING" } } }
                                            }
                                        }
                                    }
                                }
                            }
                        },
                        {
                            "sections", new Dictionary<string, object>
                            {
                                { "type", "ARRAY" },
                                {
                                    "items", new Dictionary<string, object>
                                    {
                                        { "type", "OBJECT" },
                                        { "required", new[] { "items", "lines" } },
                                        {
                                            "properties", new Dictionary<string, object>
                                            {
                                                { "heading", new Dictionary<string, object> { { "type", "STRING" }, { "nullable", true } } },
                                                {
                                                    "items", new Dictionary<string, object>
                                                    {
                                                        { "type", "ARRAY" },
                                                        {
                                                            "items", new Dictionary<string, object>
                                                            {
                                                                { "type", "OBJECT" },
                                                                { "required", new[] { "description" } },
                                                                {
                                                                    "properties", new Dictionary<string, object>
                                                                    {
                                                                        { "code", new Dictionary<string, object> { { "type", "STRING" }, { "nullable", true } } },
                                                                        { "description", new Dictionary<string, object> { { "type", "STRING" } } },
                                                                        { "quantity", new Dictionary<string, object> { { "type", "STRING" }, { "nullable", true } } },
                                                                        { "unit_price", new Dictionary<string, object> { { "type", "STRING" }, { "nullable", true } } },
                                                                        { "total_price", new Dictionary<string, object> { { "type", "STRING" }, { "nullable", true } } },
                                                                        { "details", new Dictionary<string, object> { { "type", "STRING" }, { "nullable", true } } }
                                                                    }
                                                                }
                                                            }
                                                        }
                                                    }
                                                },
                                                {
                                                    "lines", new Dictionary<string, object>
                                                    {
                                                        { "type", "ARRAY" },
                                                        {
                                                            "items", new Dictionary<string, object>
                                                            {
                                                                { "type", "OBJECT" },
                                                                { "required", new[] { "text", "align", "bold", "size" } },
                                                                {
                                                                    "properties", new Dictionary<string, object>
                                                                    {
                                                                        { "text", new Dictionary<string, object> { { "type", "STRING" } } },
                                                                        { "align", new Dictionary<string, object> { { "type", "STRING" }, { "enum", new[] { "left", "center", "right" } } } },
                                                                        { "bold", new Dictionary<string, object> { { "type", "BOOLEAN" } } },
                                                                        { "size", new Dictionary<string, object> { { "type", "STRING" }, { "enum", new[] { "normal", "double_height", "double" } } } }
                                                                    }
                                                                }
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        },
                        {
                            "totals", new Dictionary<string, object>
                            {
                                { "type", "ARRAY" },
                                {
                                    "items", new Dictionary<string, object>
                                    {
                                        { "type", "OBJECT" },
                                        { "required", new[] { "label", "value", "highlight" } },
                                        {
                                            "properties", new Dictionary<string, object>
                                            {
                                                { "label", new Dictionary<string, object> { { "type", "STRING" } } },
                                                { "value", new Dictionary<string, object> { { "type", "STRING" } } },
                                                { "highlight", new Dictionary<string, object> { { "type", "BOOLEAN" } } }
                                            }
                                        }
                                    }
                                }
                            }
                        },
                        {
                            "footer_lines", new Dictionary<string, object>
                            {
                                { "type", "ARRAY" },
                                { "items", new Dictionary<string, object> { { "type", "STRING" } } }
                            }
                        },
                        { "qr_code", new Dictionary<string, object> { { "type", "STRING" }, { "nullable", true } } },
                        { "ai_notes", new Dictionary<string, object> { { "type", "STRING" } } }
                    }
                }
            };
        }

        private static Dictionary<string, object> BuildDraftSchema()
        {
            return new Dictionary<string, object>
            {
                { "type", "OBJECT" },
                { "required", new[] { "name", "description", "instructions", "reference_example" } },
                {
                    "properties", new Dictionary<string, object>
                    {
                        { "name", new Dictionary<string, object> { { "type", "STRING" } } },
                        { "description", new Dictionary<string, object> { { "type", "STRING" } } },
                        { "instructions", new Dictionary<string, object> { { "type", "STRING" } } },
                        { "reference_example", BuildReceiptSchema() }
                    }
                }
            };
        }

        private static readonly Regex LeakedTechRegex = new Regex(
            @"\s*\(?\b(?:highlight\s*=\s*(?:true|false)|usar\s+(?:items|lines)|metadata|footer_lines|unit_price|total_price)\b\)?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );
        private static readonly Regex NonLatinGlitchRegex = new Regex(
            @"[\u0400-\u04FF\u0590-\u06FF\u0750-\u077F\u08A0-\u08FF\u4E00-\u9FFF\u3040-\u30FF\uAC00-\uD7AF]+.*$",
            RegexOptions.Singleline | RegexOptions.Compiled
        );
        private static readonly Regex RecoverTotalRegex = new Regex(
            @"total_price[^0-9\-]*([\d.,]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );
        private static readonly Regex StrictMoneyRegex = new Regex(
            @"(?:R\$\s*)?-?\d{1,3}(?:\.\d{3})*(?:,\d{1,4})?|(?:R\$\s*)?-?\d+(?:[.,]\d{1,4})?",
            RegexOptions.Compiled
        );
        private static readonly Regex StrictQtyRegex = new Regex(
            @"-?\d+(?:[.,]\d{1,4})?(?:\s*[a-zA-Z]{1,4}\b)?",
            RegexOptions.Compiled
        );
        private static readonly Regex CompanyHeaderRegex = new Regex(
            @"(?:cnpj\s*:|i\.e\.?\s*:|insc\.?\s*est|tel\s*:|@hotmail\.|@gmail\.|@outlook\.)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );

        private static string CleanLeakedTokens(string text)
        {
            if (text == null) return null;
            string cleaned = NonLatinGlitchRegex.Replace(text, "");
            return LeakedTechRegex.Replace(cleaned, "").Trim();
        }

        private static string CleanMoneyField(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = NonLatinGlitchRegex.Replace(raw.Trim(), "");
            string firstChunk = Regex.Split(s, "[\"\\u201c\\u201d\\n\\r{}]")[0].Trim().TrimEnd(',');
            var m = StrictMoneyRegex.Match(firstChunk);
            if (!m.Success) m = StrictMoneyRegex.Match(s);
            return m.Success ? m.Value.Trim() : null;
        }

        private static string CleanQtyField(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = NonLatinGlitchRegex.Replace(raw.Trim(), "");
            string firstChunk = Regex.Split(s, "[\"\\u201c\\u201d\\n\\r{}]")[0].Trim().TrimEnd(',');
            var m = StrictQtyRegex.Match(firstChunk);
            return m.Success ? m.Value.Trim() : null;
        }

        private static string FormatDecodedQrBlock(List<string> decodedQrs)
        {
            if (decodedQrs == null || decodedQrs.Count == 0)
            {
                return "\n\nQR CODES DECODIFICADOS DO DOCUMENTO: Nenhum QR Code em imagem foi detectado neste arquivo. Deixe o campo de QR Code nulo (a menos que exista um código completo legível em texto).";
            }
            var sb = new StringBuilder();
            sb.Append("\n\nQR CODES DECODIFICADOS DO DOCUMENTO (DADOS REAIS EXTRAÍDOS DA IMAGEM — USE EXATAMENTE SEM TRUNCAR):");
            for (int i = 0; i < decodedQrs.Count; i++)
                sb.AppendFormat("\n  QR #{0}: {1}", i + 1, decodedQrs[i]);
            return sb.ToString();
        }

        public static void SanitizeAndReconcileReceipt(ReceiptDocument receipt, List<string> decodedQrs, List<string> warnings)
        {
            if (receipt == null) return;
            receipt.title = CleanLeakedTokens(receipt.title) ?? receipt.title;
            if (receipt.subtitle != null)
            {
                receipt.subtitle = CleanLeakedTokens(receipt.subtitle);
                if (!string.IsNullOrWhiteSpace(receipt.subtitle) &&
                    string.Equals(receipt.subtitle.Trim(), (receipt.title ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    receipt.subtitle = null;
                }
            }
            if (receipt.metadata != null)
            {
                foreach (var f in receipt.metadata)
                {
                    f.label = CleanLeakedTokens(f.label) ?? f.label;
                    f.value = CleanLeakedTokens(f.value) ?? f.value;
                }
            }
            if (receipt.sections != null)
            {
                foreach (var s in receipt.sections)
                {
                    if (s.heading != null) s.heading = CleanLeakedTokens(s.heading);
                    if (s.items != null)
                    {
                        foreach (var item in s.items)
                        {
                            if (!string.IsNullOrWhiteSpace(item.unit_price) && string.IsNullOrWhiteSpace(item.total_price))
                            {
                                var mTot = RecoverTotalRegex.Match(item.unit_price);
                                if (mTot.Success) item.total_price = mTot.Groups[1].Value.Trim();
                            }
                            item.quantity = CleanQtyField(item.quantity);
                            item.unit_price = CleanMoneyField(item.unit_price);
                            item.total_price = CleanMoneyField(item.total_price);
                            if (item.code != null) item.code = CleanLeakedTokens(item.code);
                            item.description = CleanLeakedTokens(item.description) ?? item.description;
                            if (item.details != null) item.details = CleanLeakedTokens(item.details);
                        }
                    }
                    if (s.items != null && s.items.Count > 0 && s.lines != null && s.lines.Count > 0)
                    {
                        bool hasCompanyBlock = false;
                        foreach (var l in s.lines)
                        {
                            if (CompanyHeaderRegex.IsMatch(l.text ?? "")) { hasCompanyBlock = true; break; }
                        }
                        if (hasCompanyBlock)
                        {
                            var kept = new List<TextLine>();
                            var moved = new List<string>();
                            foreach (var l in s.lines)
                            {
                                string txt = (CleanLeakedTokens(l.text) ?? "").Trim();
                                if (string.IsNullOrEmpty(txt)) continue;
                                if (l.align == "center" || CompanyHeaderRegex.IsMatch(txt))
                                    moved.Add(txt);
                                else
                                {
                                    l.text = txt;
                                    kept.Add(l);
                                }
                            }
                            s.lines = kept;
                            if (moved.Count > 0 && string.IsNullOrWhiteSpace(receipt.subtitle))
                                receipt.subtitle = string.Join("\n", moved.ToArray());
                        }
                        else
                        {
                            foreach (var l in s.lines)
                                l.text = CleanLeakedTokens(l.text) ?? "";
                        }
                    }
                    else if (s.lines != null)
                    {
                        foreach (var l in s.lines)
                            l.text = CleanLeakedTokens(l.text) ?? "";
                    }
                }
            }
            if (receipt.totals != null)
            {
                foreach (var t in receipt.totals)
                {
                    t.label = CleanLeakedTokens(t.label) ?? t.label;
                    t.value = CleanMoneyField(t.value) ?? t.value;
                }
            }
            if (receipt.footer_lines != null)
            {
                for (int i = 0; i < receipt.footer_lines.Count; i++)
                    receipt.footer_lines[i] = CleanLeakedTokens(receipt.footer_lines[i]) ?? "";
            }

            string bestRealQr = QrCodeExtractor.PickBestQr(decodedQrs);
            if (!string.IsNullOrEmpty(bestRealQr))
            {
                if (string.IsNullOrWhiteSpace(receipt.qr_code) ||
                    QrCodeExtractor.IsTruncatedOrInvalidQr(receipt.qr_code) ||
                    receipt.qr_code.Trim() != bestRealQr)
                {
                    receipt.qr_code = bestRealQr;
                }
            }
            else if (!string.IsNullOrWhiteSpace(receipt.qr_code) && QrCodeExtractor.IsTruncatedOrInvalidQr(receipt.qr_code))
            {
                receipt.qr_code = null;
                warnings.Add("QR Code ignorado porque a IA tentou gerar um código truncado/incompleto e nenhum QR Code legível foi encontrado no documento.");
            }
        }

        public static string BuildLayoutContract(ReceiptDocument example)
        {
            var metaLabels = new List<string>();
            if (example.metadata != null)
            {
                foreach (var f in example.metadata) metaLabels.Add("'" + (f.label ?? "") + "'");
            }
            var secSpecs = new List<string>();
            if (example.sections != null)
            {
                for (int i = 0; i < example.sections.Count; i++)
                {
                    var s = example.sections[i];
                    string kind = (s.items != null && s.items.Count > 0) ? "tabela de produtos/serviços" : "linhas de texto";
                    secSpecs.Add(string.Format("  {0}. {1} ({2})", i + 1, s.heading ?? "Seção", kind));
                }
            }
            var totSpecs = new List<string>();
            if (example.totals != null)
            {
                foreach (var t in example.totals)
                    totSpecs.Add((t.label ?? "") + (t.highlight ? " [DESTAQUE]" : ""));
            }

            var clone = JsonHelper.Clone(example);
            clone.ai_notes = "";
            string exampleJson = JsonHelper.Serialize(clone);

            return
                "\n\n=== MODELO DE LAYOUT FIXADO (OBRIGATÓRIO SEGUIR RIGOROSAMENTE) ===\n" +
                "O usuário aprovou e fixou o layout abaixo como PADRÃO OFICIAL deste perfil.\n" +
                "REGRAS OBRIGATÓRIAS DE PADRONIZAÇÃO:\n" +
                string.Format("- Título principal: siga exatamente o mesmo padrão do exemplo ('{0}').\n", example.title ?? "") +
                string.Format("- Subtítulo: siga exatamente o mesmo formato do exemplo ('{0}').\n", example.subtitle ?? "") +
                string.Format("- Campos de cabeçalho: mantenha EXATAMENTE estes rótulos e nesta mesma ordem: [{0}]. Só omita um campo se ele realmente não existir no novo documento.\n", string.Join(", ", metaLabels.ToArray())) +
                "- Seções do corpo: mantenha EXATAMENTE os mesmos títulos e ordem:\n" +
                string.Join("\n", secSpecs.ToArray()) + "\n" +
                string.Format("- Totais: mantenha EXATAMENTE os mesmos rótulos e ordem: {0}.\n", string.Join(", ", totSpecs.ToArray())) +
                "- IMPORTANTE: Copie APENAS a estrutura, rótulos e ordem. TODOS os valores, nomes, datas, itens, códigos e QR Code devem vir EXCLUSIVAMENTE do novo documento enviado agora! Nunca imprima palavras técnicas ou instruções no cupom.\n\n" +
                "EXEMPLO DE REFERÊNCIA (JSON):\n" + exampleJson + "\n" +
                "=== FIM DO MODELO FIXADO ===";
        }

        private static decimal? ParseBrDecimal(string raw)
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

        public static List<string> ValidateReceiptNumbers(ReceiptDocument receipt)
        {
            var warnings = new List<string>();
            if (receipt == null || receipt.sections == null || receipt.totals == null || receipt.totals.Count == 0)
                return warnings;

            var itemTotals = new List<decimal>();
            foreach (var sec in receipt.sections)
            {
                if (sec.items == null) continue;
                foreach (var item in sec.items)
                {
                    var v = ParseBrDecimal(item.total_price);
                    if (v.HasValue) itemTotals.Add(v.Value);
                }
            }
            if (itemTotals.Count == 0) return warnings;

            decimal sum = 0m;
            foreach (var d in itemTotals) sum += d;

            TotalRow candidate = null;
            foreach (var t in receipt.totals)
            {
                if (t.highlight) candidate = t;
            }
            if (candidate == null) candidate = receipt.totals[receipt.totals.Count - 1];

            var declared = ParseBrDecimal(candidate.value);
            if (declared.HasValue && receipt.totals.Count <= 1)
            {
                if (Math.Abs(sum - declared.Value) > 0.05m)
                {
                    warnings.Add(string.Format(
                        "Atenção: soma dos itens (R$ {0:F2}) difere do total '{1}' ({2}). Confira antes de imprimir.",
                        sum, candidate.label, candidate.value
                    ));
                }
            }
            return warnings;
        }

        public const string DefaultModel = "gemini-flash-latest";
        public const string FallbackLiteModel = "gemini-flash-lite-latest";
        private const int RetryDelayMs = 4000;

        private static readonly string[] ExcludedModelKeywords =
        {
            "tts", "image", "nano-banana", "transcribe", "robotics",
            "computer-use", "embedding", "aqa", "imagen", "veo"
        };

        public static bool IsModelUnavailableError(Exception ex)
        {
            string msg = (ex != null ? ex.Message : "").ToLowerInvariant();
            string[] markers =
            {
                "not found", "404", "deprecated", "discontinued", "retired",
                "is not supported for generatecontent", "no longer available",
                "not available", "invalid model"
            };
            foreach (string m in markers)
            {
                if (msg.Contains(m)) return true;
            }
            return false;
        }

        public static List<Dictionary<string, string>> ListAvailableModels(string apiKey)
        {
            string cleanKey = (apiKey ?? "").Trim();
            if (string.IsNullOrEmpty(cleanKey))
                throw new InvalidOperationException("Informe uma Gemini API Key para consultar os modelos disponíveis.");

            if (!NetworkInterface.GetIsNetworkAvailable())
                throw new InvalidOperationException("Sem conexão com a internet no momento. Conecte o computador à rede para consultar os modelos do Gemini.");

            string url = string.Format(
                "https://generativelanguage.googleapis.com/v1beta/models?pageSize=100&key={0}",
                Uri.EscapeDataString(cleanKey)
            );

            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 20000;

            string respJson;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    respJson = reader.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                string detail = wex.Message;
                int statusCode = 0;
                if (wex.Response != null)
                {
                    var httpResp = wex.Response as HttpWebResponse;
                    if (httpResp != null) statusCode = (int)httpResp.StatusCode;
                    try
                    {
                        using (var reader = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                        {
                            string errBody = reader.ReadToEnd();
                            var parsedErr = JsonHelper.Deserialize<Dictionary<string, object>>(errBody);
                            if (parsedErr != null && parsedErr.ContainsKey("error"))
                            {
                                var inner = parsedErr["error"] as Dictionary<string, object>;
                                if (inner != null && inner.ContainsKey("message"))
                                    detail = Convert.ToString(inner["message"]);
                            }
                        }
                    }
                    catch { }
                }
                string prefix = statusCode > 0 ? string.Format("Erro ao consultar modelos do Gemini ({0}): ", statusCode) : "Erro ao consultar modelos do Gemini: ";
                throw new InvalidOperationException(prefix + detail, wex);
            }

            var root = JsonHelper.Deserialize<Dictionary<string, object>>(respJson);
            var models = new List<Dictionary<string, string>>();
            if (root == null || !root.ContainsKey("models")) return models;

            var list = root["models"] as System.Collections.ArrayList;
            if (list == null) return models;

            foreach (var itemObj in list)
            {
                var item = itemObj as Dictionary<string, object>;
                if (item == null) continue;

                bool supportsGen = false;
                if (item.ContainsKey("supportedGenerationMethods"))
                {
                    var methods = item["supportedGenerationMethods"] as System.Collections.ArrayList;
                    if (methods != null)
                    {
                        foreach (var m in methods)
                        {
                            if (string.Equals(Convert.ToString(m), "generateContent", StringComparison.OrdinalIgnoreCase))
                            {
                                supportsGen = true;
                                break;
                            }
                        }
                    }
                }
                if (!supportsGen) continue;

                string rawName = item.ContainsKey("name") ? Convert.ToString(item["name"]) : "";
                string modelId = rawName.StartsWith("models/") ? rawName.Substring("models/".Length).Trim() : rawName.Trim();
                string lower = modelId.ToLowerInvariant();
                if (!lower.Contains("gemini")) continue;

                bool excluded = false;
                foreach (string bad in ExcludedModelKeywords)
                {
                    if (lower.Contains(bad)) { excluded = true; break; }
                }
                if (excluded) continue;

                string display = item.ContainsKey("displayName") && item["displayName"] != null
                    ? Convert.ToString(item["displayName"])
                    : modelId;

                models.Add(new Dictionary<string, string>
                {
                    { "id", modelId },
                    { "display_name", display }
                });
            }

            models.Sort(delegate(Dictionary<string, string> a, Dictionary<string, string> b)
            {
                int pa = ModelPriority(a["id"]);
                int pb = ModelPriority(b["id"]);
                if (pa != pb) return pa.CompareTo(pb);
                return string.Compare(a["id"], b["id"], StringComparison.OrdinalIgnoreCase);
            });

            return models;
        }

        private static int ModelPriority(string modelId)
        {
            string m = (modelId ?? "").ToLowerInvariant();
            if (m == "gemini-flash-latest") return 0;
            if (m == "gemini-flash-lite-latest") return 1;
            if (m == "gemini-pro-latest") return 2;
            if (m.Contains("flash") && !m.Contains("preview")) return 3;
            if (m.Contains("flash")) return 4;
            if (m.Contains("pro") && !m.Contains("preview")) return 5;
            return 6;
        }

        public static string PickFallbackModel(string apiKey, string failedModel)
        {
            try
            {
                var available = ListAvailableModels(apiKey);
                var ids = new List<string>();
                foreach (var m in available)
                {
                    if (!string.Equals(m["id"], failedModel, StringComparison.OrdinalIgnoreCase))
                        ids.Add(m["id"]);
                }
                string[] preferred = { "gemini-flash-latest", "gemini-flash-lite-latest", "gemini-pro-latest" };
                foreach (string p in preferred)
                {
                    if (ids.Contains(p)) return p;
                }
                foreach (string id in ids)
                {
                    if (id.ToLowerInvariant().Contains("flash")) return id;
                }
                if (ids.Count > 0) return ids[0];
            }
            catch
            {
                if (!string.Equals(failedModel, DefaultModel, StringComparison.OrdinalIgnoreCase))
                    return DefaultModel;
            }
            return null;
        }

        private static string CallGeminiRaw(
            string apiKey,
            string model,
            string systemInstruction,
            List<object> parts,
            Dictionary<string, object> responseSchema,
            double temperature,
            int? maxOutputTokens)
        {
            string cleanKey = (apiKey ?? "").Trim();
            if (string.IsNullOrEmpty(cleanKey))
                throw new InvalidOperationException("Chave da API do Gemini não configurada. Acesse 'Configurações' e informe sua Gemini API Key.");

            string cleanModel = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
            string url = string.Format(
                "https://generativelanguage.googleapis.com/v1beta/models/{0}:generateContent?key={1}",
                Uri.EscapeDataString(cleanModel),
                Uri.EscapeDataString(cleanKey)
            );

            var genConfig = new Dictionary<string, object>
            {
                { "temperature", temperature }
            };
            if (responseSchema != null)
            {
                genConfig["responseMimeType"] = "application/json";
                genConfig["responseSchema"] = responseSchema;
            }
            if (maxOutputTokens.HasValue)
            {
                genConfig["maxOutputTokens"] = maxOutputTokens.Value;
            }

            var bodyObj = new Dictionary<string, object>
            {
                {
                    "contents", new object[]
                    {
                        new Dictionary<string, object>
                        {
                            { "role", "user" },
                            { "parts", parts.ToArray() }
                        }
                    }
                },
                { "generationConfig", genConfig }
            };

            if (!string.IsNullOrEmpty(systemInstruction))
            {
                bodyObj["systemInstruction"] = new Dictionary<string, object>
                {
                    {
                        "parts", new object[]
                        {
                            new Dictionary<string, object> { { "text", systemInstruction } }
                        }
                    }
                };
            }

            if (!NetworkInterface.GetIsNetworkAvailable())
                throw new InvalidOperationException("Sem conexão com a internet no momento. Conecte o computador à rede para processar documentos com o Google Gemini.");

            string reqJson = JsonHelper.Serialize(bodyObj);
            byte[] reqBytes = Encoding.UTF8.GetBytes(reqJson);

            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.ContentLength = reqBytes.Length;
            req.Timeout = 90000;
            req.ReadWriteTimeout = 90000;

            string respJson;
            try
            {
                using (var reqStream = req.GetRequestStream())
                {
                    reqStream.Write(reqBytes, 0, reqBytes.Length);
                }

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    respJson = reader.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                string detail = wex.Message;
                int statusCode = 0;
                if (wex.Response != null)
                {
                    var httpResp = wex.Response as HttpWebResponse;
                    if (httpResp != null) statusCode = (int)httpResp.StatusCode;
                    try
                    {
                        using (var reader = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                        {
                            string errBody = reader.ReadToEnd();
                            var parsedErr = JsonHelper.Deserialize<Dictionary<string, object>>(errBody);
                            if (parsedErr != null && parsedErr.ContainsKey("error"))
                            {
                                var inner = parsedErr["error"] as Dictionary<string, object>;
                                if (inner != null && inner.ContainsKey("message"))
                                    detail = Convert.ToString(inner["message"]);
                            }
                            else if (!string.IsNullOrWhiteSpace(errBody))
                            {
                                detail = errBody;
                            }
                        }
                    }
                    catch { }
                }
                string prefix = statusCode > 0 ? string.Format("Erro na API do Gemini ({0}): ", statusCode) : "Erro na API do Gemini: ";
                throw new InvalidOperationException(prefix + detail, wex);
            }

            var root = JsonHelper.Deserialize<Dictionary<string, object>>(respJson);
            if (root == null || !root.ContainsKey("candidates"))
                throw new InvalidOperationException("Resposta inesperada da API do Gemini.");

            var candidates = root["candidates"] as System.Collections.ArrayList;
            if (candidates == null || candidates.Count == 0)
                throw new InvalidOperationException("O Gemini não retornou candidatos na resposta.");

            var first = candidates[0] as Dictionary<string, object>;
            var content = first != null && first.ContainsKey("content") ? first["content"] as Dictionary<string, object> : null;
            var respParts = content != null && content.ContainsKey("parts") ? content["parts"] as System.Collections.ArrayList : null;
            if (respParts == null || respParts.Count == 0)
                throw new InvalidOperationException("O Gemini retornou uma resposta vazia.");

            var sb = new StringBuilder();
            foreach (var pObj in respParts)
            {
                var pDict = pObj as Dictionary<string, object>;
                if (pDict != null && pDict.ContainsKey("text") && pDict["text"] != null)
                    sb.Append(Convert.ToString(pDict["text"]));
            }
            return sb.ToString().Trim();
        }

        private static void AppendDocumentPart(List<object> parts, byte[] rawBytes, string mimeType, string textPrefix)
        {
            if (mimeType == "text/plain")
            {
                string decoded;
                try { decoded = Encoding.UTF8.GetString(rawBytes); }
                catch { decoded = Encoding.GetEncoding(1252).GetString(rawBytes); }
                parts.Add(new Dictionary<string, object> { { "text", textPrefix + "\n\n" + decoded } });
            }
            else if (mimeType == "application/pdf" || mimeType == "image/png" || mimeType == "image/jpeg" || mimeType == "image/webp")
            {
                parts.Add(new Dictionary<string, object>
                {
                    {
                        "inlineData", new Dictionary<string, object>
                        {
                            { "mimeType", mimeType },
                            { "data", Convert.ToBase64String(rawBytes) }
                        }
                    }
                });
            }
            else
            {
                throw new InvalidOperationException("Formato de arquivo não suportado para IA: " + mimeType);
            }
        }

        private static string CallGeminiWithResilience(
            string apiKey,
            string requestedModel,
            string systemInstruction,
            List<object> parts,
            Dictionary<string, object> responseSchema,
            double temperature,
            int? maxOutputTokens,
            out string usedModel,
            out List<string> resilienceNotes)
        {
            resilienceNotes = new List<string>();
            usedModel = string.IsNullOrWhiteSpace(requestedModel) ? DefaultModel : requestedModel.Trim();

            try
            {
                return CallGeminiRaw(apiKey, usedModel, systemInstruction, parts, responseSchema, temperature, maxOutputTokens);
            }
            catch (Exception firstEx)
            {
                if (IsModelUnavailableError(firstEx))
                {
                    string fb = PickFallbackModel(apiKey, usedModel);
                    if (!string.IsNullOrEmpty(fb))
                    {
                        Logger.Warn(string.Format("Modelo '{0}' indisponivel; usando fallback '{1}'", usedModel, fb));
                        resilienceNotes.Add(string.Format("Modelo '{0}' indisponível para sua chave; usado automaticamente '{1}'. Atualize em Configurações.", usedModel, fb));
                        usedModel = fb;
                        return CallGeminiRaw(apiKey, usedModel, systemInstruction, parts, responseSchema, temperature, maxOutputTokens);
                    }
                    throw;
                }

                FriendlyError err = ErrorFormatter.ClassifyError(firstEx, "gemini", "");
                Exception latestEx = firstEx;

                if (err.Retryable)
                {
                    Logger.Warn(string.Format("Erro transiente ({0}) no Gemini ({1}). Aguardando {2}ms para retry...", err.Code, usedModel, RetryDelayMs));
                    Thread.Sleep(RetryDelayMs);
                    try
                    {
                        return CallGeminiRaw(apiKey, usedModel, systemInstruction, parts, responseSchema, temperature, maxOutputTokens);
                    }
                    catch (Exception retryEx)
                    {
                        latestEx = retryEx;
                        err = ErrorFormatter.ClassifyError(retryEx, "gemini", "");
                    }
                }

                if (err.IsRateLimit && !string.Equals(usedModel, FallbackLiteModel, StringComparison.OrdinalIgnoreCase))
                {
                    Logger.Warn(string.Format("Limite 429 persistiu em '{0}'. Tentativa pontual com '{1}' sem alterar a configuracao.", usedModel, FallbackLiteModel));
                    try
                    {
                        string liteReply = CallGeminiRaw(apiKey, FallbackLiteModel, systemInstruction, parts, responseSchema, temperature, maxOutputTokens);
                        resilienceNotes.Add(string.Format(
                            "Limite temporário (429) no modelo '{0}'. Usado '{1}' apenas nesta execução (seu modelo padrão não foi alterado).",
                            usedModel,
                            FallbackLiteModel
                        ));
                        usedModel = FallbackLiteModel;
                        return liteReply;
                    }
                    catch
                    {
                        throw latestEx;
                    }
                }

                throw latestEx;
            }
        }

        public static ReceiptDocument ProcessDocument(
            byte[] rawBytes,
            string mimeType,
            AppConfig cfg,
            PromptProfile profile,
            string customInstructions,
            out int durationMs,
            out List<string> warnings)
        {
            var sw = Stopwatch.StartNew();
            var decodedQrs = QrCodeExtractor.ExtractQrCodes(rawBytes, mimeType);
            string instr = string.IsNullOrWhiteSpace(customInstructions) ? profile.instructions : customInstructions.Trim();
            string prompt =
                string.Format("PERFIL DE TRANSFORMAÇÃO: {0}\n", profile.name) +
                string.Format("LARGURA DO PAPEL TÉRMICO: {0}mm ({1} caracteres por linha)\n\n", cfg.paper_width_mm, cfg.chars_per_line) +
                "INSTRUÇÕES DO USUÁRIO:\n" + instr;

            if (profile.reference_example != null)
                prompt += BuildLayoutContract(profile.reference_example);

            prompt += FormatDecodedQrBlock(decodedQrs);
            prompt += "\n\nAnalise o documento anexo e retorne o JSON estruturado pronto para impressão térmica.";

            var parts = new List<object>
            {
                new Dictionary<string, object> { { "text", prompt } }
            };
            AppendDocumentPart(parts, rawBytes, mimeType, "CONTEÚDO DO DOCUMENTO ORIGINAL:");

            string modelToUse;
            List<string> resilienceNotes;
            string text = CallGeminiWithResilience(
                cfg.gemini_api_key,
                cfg.gemini_model,
                SystemInstructions,
                parts,
                BuildReceiptSchema(),
                0.0,
                null,
                out modelToUse,
                out resilienceNotes
            );

            sw.Stop();
            durationMs = (int)sw.ElapsedMilliseconds;

            var receipt = JsonHelper.Deserialize<ReceiptDocument>(text);
            if (receipt == null)
                throw new InvalidOperationException("Não foi possível interpretar o JSON retornado pelo Gemini.");

            warnings = ValidateReceiptNumbers(receipt);
            SanitizeAndReconcileReceipt(receipt, decodedQrs, warnings);
            for (int i = resilienceNotes.Count - 1; i >= 0; i--)
                warnings.Insert(0, resilienceNotes[i]);
            Logger.Info(string.Format("Documento processado via Gemini ({0}) em {1}ms: tipo={2}", modelToUse, durationMs, receipt.document_type));
            return receipt;
        }

        public static GeneratedProfileDraft GenerateProfileFromDocument(
            byte[] rawBytes,
            string mimeType,
            AppConfig cfg,
            string userGoal,
            out int durationMs,
            out List<string> warnings)
        {
            var sw = Stopwatch.StartNew();
            var decodedQrs = QrCodeExtractor.ExtractQrCodes(rawBytes, mimeType);
            string goalBlock = !string.IsNullOrWhiteSpace(userGoal)
                ? "\nORIENTAÇÕES ADICIONAIS DO USUÁRIO:\n" + userGoal.Trim() + "\n"
                : "\nORIENTAÇÕES ADICIONAIS DO USUÁRIO: Nenhuma — crie o melhor layout térmico profissional para este tipo de documento.\n";

            string prompt =
                string.Format("LARGURA DA BOBINA TÉRMICA: {0}mm ({1} caracteres por linha)\n", cfg.paper_width_mm, cfg.chars_per_line) +
                goalBlock +
                FormatDecodedQrBlock(decodedQrs) +
                "\n\nAnalise o documento anexo e retorne o perfil completo.";

            var parts = new List<object>
            {
                new Dictionary<string, object> { { "text", prompt } }
            };
            AppendDocumentPart(parts, rawBytes, mimeType, "CONTEÚDO DO DOCUMENTO MODELO:");

            string modelToUse;
            List<string> resilienceNotes;
            string text = CallGeminiWithResilience(
                cfg.gemini_api_key,
                cfg.gemini_model,
                ProfileArchitectSystem,
                parts,
                BuildDraftSchema(),
                0.1,
                null,
                out modelToUse,
                out resilienceNotes
            );

            sw.Stop();
            durationMs = (int)sw.ElapsedMilliseconds;

            var draft = JsonHelper.Deserialize<GeneratedProfileDraft>(text);
            if (draft == null || draft.reference_example == null)
                throw new InvalidOperationException("Não foi possível interpretar o perfil gerado pelo Gemini.");

            warnings = ValidateReceiptNumbers(draft.reference_example);
            SanitizeAndReconcileReceipt(draft.reference_example, decodedQrs, warnings);
            for (int i = resilienceNotes.Count - 1; i >= 0; i--)
                warnings.Insert(0, resilienceNotes[i]);
            Logger.Info(string.Format("Perfil gerado via Gemini ({0}) em {1}ms: '{2}'", modelToUse, durationMs, draft.name));
            return draft;
        }

        public static GeneratedProfileDraft RefineProfileDraft(
            GeneratedProfileDraft currentDraft,
            string feedback,
            List<Dictionary<string, string>> history,
            AppConfig cfg,
            byte[] rawBytes,
            string mimeType,
            out int durationMs,
            out List<string> warnings)
        {
            if (currentDraft == null)
                throw new ArgumentException("Rascunho atual inválido.");
            if (string.IsNullOrWhiteSpace(feedback))
                throw new ArgumentException("Descreva qual melhoria ou ajuste você deseja aplicar ao layout.");

            var sw = Stopwatch.StartNew();
            var decodedQrs = (rawBytes != null && rawBytes.Length > 0 && !string.IsNullOrEmpty(mimeType))
                ? QrCodeExtractor.ExtractQrCodes(rawBytes, mimeType)
                : new List<string>();

            var histSb = new StringBuilder();
            if (history != null && history.Count > 0)
            {
                int startIdx = Math.Max(0, history.Count - 12);
                histSb.Append("HISTÓRICO DA CONVERSA ANTERIOR:\n");
                for (int i = startIdx; i < history.Count; i++)
                {
                    var item = history[i];
                    string role = (item != null && item.ContainsKey("role") && item["role"] == "user") ? "Usuário" : "IA";
                    string txt = (item != null && item.ContainsKey("text") && item["text"] != null) ? item["text"].Trim() : "";
                    if (!string.IsNullOrEmpty(txt))
                        histSb.AppendFormat("- {0}: {1}\n", role, txt);
                }
                histSb.Append("\n");
            }

            string currentJson = JsonHelper.Serialize(currentDraft);
            string prompt =
                string.Format("LARGURA DA BOBINA TÉRMICA: {0}mm ({1} caracteres por linha)\n\n", cfg.paper_width_mm, cfg.chars_per_line) +
                histSb.ToString() +
                "RASCUNHO ATUAL DO PERFIL E MOLDE (JSON):\n" + currentJson +
                FormatDecodedQrBlock(decodedQrs) +
                "\n\nNOVA SOLICITAÇÃO DE AJUSTE DO USUÁRIO:\n" + feedback.Trim() +
                "\n\nAplique exatamente este ajuste mantendo o restante do rascunho intacto e retorne o perfil completo atualizado.";

            var parts = new List<object>
            {
                new Dictionary<string, object> { { "text", prompt } }
            };
            if (rawBytes != null && rawBytes.Length > 0 && !string.IsNullOrEmpty(mimeType))
                AppendDocumentPart(parts, rawBytes, mimeType, "CONTEÚDO DO DOCUMENTO ORIGINAL:");

            string modelToUse;
            List<string> resilienceNotes;
            string text = CallGeminiWithResilience(
                cfg.gemini_api_key,
                cfg.gemini_model,
                ProfileRefinerSystem,
                parts,
                BuildDraftSchema(),
                0.05,
                null,
                out modelToUse,
                out resilienceNotes
            );

            sw.Stop();
            durationMs = (int)sw.ElapsedMilliseconds;

            var refined = JsonHelper.Deserialize<GeneratedProfileDraft>(text);
            if (refined == null || refined.reference_example == null)
                throw new InvalidOperationException("Não foi possível interpretar o perfil refinado pelo Gemini.");

            warnings = ValidateReceiptNumbers(refined.reference_example);
            SanitizeAndReconcileReceipt(refined.reference_example, decodedQrs, warnings);
            for (int i = resilienceNotes.Count - 1; i >= 0; i--)
                warnings.Insert(0, resilienceNotes[i]);
            Logger.Info(string.Format("Perfil refinado via Gemini ({0}) em {1}ms: '{2}'", modelToUse, durationMs, refined.name));
            return refined;
        }

        public static Dictionary<string, object> TestConnection(string apiKey, string model)
        {
            var sw = Stopwatch.StartNew();
            var parts = new List<object>
            {
                new Dictionary<string, object> { { "text", "Responda apenas: OK" } }
            };
            string usedModel = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
            string switchedFrom = null;
            string reply;
            try
            {
                reply = CallGeminiRaw(apiKey, usedModel, null, parts, null, 0.0, 256);
            }
            catch (Exception ex)
            {
                if (IsModelUnavailableError(ex))
                {
                    string fb = PickFallbackModel(apiKey, usedModel);
                    if (!string.IsNullOrEmpty(fb))
                    {
                        switchedFrom = usedModel;
                        usedModel = fb;
                        reply = CallGeminiRaw(apiKey, usedModel, null, parts, null, 0.0, 256);
                    }
                    else throw;
                }
                else throw;
            }
            sw.Stop();

            List<Dictionary<string, string>> avail = new List<Dictionary<string, string>>();
            try { avail = ListAvailableModels(apiKey); } catch { }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "model", usedModel },
                { "switched_from", switchedFrom },
                { "latency_ms", (int)sw.ElapsedMilliseconds },
                { "reply", string.IsNullOrWhiteSpace(reply) ? "OK" : reply },
                { "available_models", avail }
            };
        }
    }
}
