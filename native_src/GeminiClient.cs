using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ImpressoraIA
{
    public static class GeminiClient
    {
        private const string SystemInstructions =
            "Você é um especialista em conversão de relatórios de ERP (formato A4) para impressão em impressoras térmicas (cupom 80mm ou 58mm).\n\n" +
            "REGRAS CRÍTICAS:\n" +
            "1. FIDELIDADE NUMÉRICA ABSOLUTA: Nunca invente, altere, omita dígitos ou erre quantidades, valores unitários, subtotais, descontos, totais, CNPJs, datas ou códigos.\n" +
            "2. ADAPTAÇÃO PARA BOBINA TÉRMICA: Transforme tabelas largas de A4 em estrutura clara e enxuta para papel estreito. Remova cabeçalhos repetidos de página A4, rodapés genéricos de 'Página 1 de 1' e bordas decorativas.\n" +
            "3. ESTRUTURA LIMPA:\n" +
            "   - Preencha `title` com o título principal conciso.\n" +
            "   - Use `metadata` para campos curtos de cabeçalho (Pedido, Data, Cliente, Pagamento, etc.).\n" +
            "   - Use `sections[].items` sempre que houver lista de produtos/serviços/lançamentos com quantidade/preço.\n" +
            "   - Use `sections[].lines` para blocos textuais, observações, endereços ou resumos.\n" +
            "   - Use `totals` para o resumo financeiro final, marcando o total principal com `highlight=true`.\n" +
            "   - Só preencha `qr_code` se houver um código Pix/URL/Chave de acesso explícita para QR Code no documento ou se o usuário pedir explicitamente.\n" +
            "4. Responda sempre em Português do Brasil, mantendo os dados originais intactos.";

        private const string ProfileArchitectSystem =
            "Você é um arquiteto de layouts para impressoras térmicas (80mm / 58mm).\n" +
            "Sua tarefa é analisar um documento A4 de exemplo (PDF, imagem ou texto) enviado pelo usuário e CRIAR UM PERFIL PADRONIZADO COMPLETO para que futuras impressões deste mesmo sistema/ERP saiam sempre com o mesmo layout limpo, organizado e profissional.\n\n" +
            "REGRAS:\n" +
            "1. Analise a estrutura do documento e identifique o tipo de negócio/relatório (ex: Ordem de Serviço, Recibo de Dízimo, Pedido de Venda, Romaneio, Fechamento de Caixa).\n" +
            "2. Elimine problemas típicos de A4 em bobina térmica:\n" +
            "   - Se houver '2ª via' duplicada na mesma página A4, instrua para gerar apenas 1 via limpa (salvo se o usuário pedir 2 vias).\n" +
            "   - Omita campos vazios ou quebrados (ex: 'Tel.: () -').\n" +
            "   - Remova rodapés genéricos de paginação ('Página 1 de 1') e espaços excessivos.\n" +
            "3. Crie `instructions` claras, em tópicos, especificando o que vai em `title`, `subtitle`, `metadata`, `sections`, `totals` e `footer_lines`, mantendo a regra de fidelidade numérica absoluta. As `instructions` devem ser REUTILIZÁVEIS para qualquer documento futuro desse tipo.\n" +
            "4. Preencha `reference_example` com o `ReceiptDocument` perfeito extraído do documento modelo enviado agora, com 100% de fidelidade aos dados originais dele.\n" +
            "5. Responda sempre em Português do Brasil.";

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
                    string kind = (s.items != null && s.items.Count > 0) ? "items" : "lines";
                    secSpecs.Add(string.Format("  {0}. heading='{1}' (usar {2})", i + 1, s.heading ?? "", kind));
                }
            }
            var totSpecs = new List<string>();
            if (example.totals != null)
            {
                foreach (var t in example.totals)
                    totSpecs.Add(string.Format("'{0}' (highlight={1})", t.label ?? "", t.highlight ? "true" : "false"));
            }

            var clone = JsonHelper.Clone(example);
            clone.ai_notes = "";
            string exampleJson = JsonHelper.Serialize(clone);

            return
                "\n\n=== MODELO DE LAYOUT FIXADO (OBRIGATÓRIO SEGUIR RIGOROSAMENTE) ===\n" +
                "O usuário aprovou e fixou o layout abaixo como PADRÃO OFICIAL deste perfil.\n" +
                "REGRAS OBRIGATÓRIAS DE PADRONIZAÇÃO:\n" +
                string.Format("- `title`: siga exatamente o mesmo padrão do exemplo (ex: '{0}').\n", example.title ?? "") +
                string.Format("- `subtitle`: siga exatamente o mesmo formato do exemplo (ex: '{0}').\n", example.subtitle ?? "") +
                string.Format("- `metadata`: mantenha EXATAMENTE estes rótulos e nesta mesma ordem: [{0}]. Só omita um campo se ele realmente não existir no novo documento.\n", string.Join(", ", metaLabels.ToArray())) +
                "- `sections`: mantenha EXATAMENTE os mesmos títulos de seção, na mesma ordem e usando a mesma estrutura (`items` vs `lines`):\n" +
                string.Join("\n", secSpecs.ToArray()) + "\n" +
                string.Format("- `totals`: mantenha EXATAMENTE os mesmos rótulos, na mesma ordem e destaque: {0}.\n", string.Join(", ", totSpecs.ToArray())) +
                "- IMPORTANTE: Copie APENAS a estrutura, rótulos e ordem do exemplo abaixo. TODOS os valores, nomes, datas, itens e números devem vir EXCLUSIVAMENTE do novo documento enviado agora!\n\n" +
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
                if (wex.Response != null)
                {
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
                throw new InvalidOperationException("Erro ao consultar modelos do Gemini: " + detail);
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

            string reqJson = JsonHelper.Serialize(bodyObj);
            byte[] reqBytes = Encoding.UTF8.GetBytes(reqJson);

            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.ContentLength = reqBytes.Length;
            req.Timeout = 90000;
            req.ReadWriteTimeout = 90000;

            using (var reqStream = req.GetRequestStream())
            {
                reqStream.Write(reqBytes, 0, reqBytes.Length);
            }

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
                if (wex.Response != null)
                {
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
                throw new InvalidOperationException("Erro na API do Gemini: " + detail);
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
            string instr = string.IsNullOrWhiteSpace(customInstructions) ? profile.instructions : customInstructions.Trim();
            string prompt =
                string.Format("PERFIL DE TRANSFORMAÇÃO: {0}\n", profile.name) +
                string.Format("LARGURA DO PAPEL TÉRMICO: {0}mm ({1} caracteres por linha)\n\n", cfg.paper_width_mm, cfg.chars_per_line) +
                "INSTRUÇÕES DO USUÁRIO:\n" + instr;

            if (profile.reference_example != null)
                prompt += BuildLayoutContract(profile.reference_example);

            prompt += "\n\nAnalise o documento anexo e retorne o JSON estruturado pronto para impressão térmica.";

            var parts = new List<object>
            {
                new Dictionary<string, object> { { "text", prompt } }
            };
            AppendDocumentPart(parts, rawBytes, mimeType, "CONTEÚDO DO DOCUMENTO ORIGINAL:");

            string modelToUse = string.IsNullOrWhiteSpace(cfg.gemini_model) ? DefaultModel : cfg.gemini_model.Trim();
            string fallbackWarning = null;
            string text;
            try
            {
                text = CallGeminiRaw(
                    cfg.gemini_api_key,
                    modelToUse,
                    SystemInstructions,
                    parts,
                    BuildReceiptSchema(),
                    0.0,
                    null
                );
            }
            catch (Exception ex)
            {
                if (IsModelUnavailableError(ex))
                {
                    string fb = PickFallbackModel(cfg.gemini_api_key, modelToUse);
                    if (!string.IsNullOrEmpty(fb))
                    {
                        Logger.Warn(string.Format("Modelo '{0}' indisponivel; usando fallback '{1}'", modelToUse, fb));
                        fallbackWarning = string.Format("Modelo '{0}' indisponível para sua chave; usado automaticamente '{1}'. Atualize em Configurações.", modelToUse, fb);
                        modelToUse = fb;
                        text = CallGeminiRaw(
                            cfg.gemini_api_key,
                            modelToUse,
                            SystemInstructions,
                            parts,
                            BuildReceiptSchema(),
                            0.0,
                            null
                        );
                    }
                    else throw;
                }
                else throw;
            }

            sw.Stop();
            durationMs = (int)sw.ElapsedMilliseconds;

            var receipt = JsonHelper.Deserialize<ReceiptDocument>(text);
            if (receipt == null)
                throw new InvalidOperationException("Não foi possível interpretar o JSON retornado pelo Gemini.");

            warnings = ValidateReceiptNumbers(receipt);
            if (!string.IsNullOrEmpty(fallbackWarning))
                warnings.Insert(0, fallbackWarning);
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
            string goalBlock = !string.IsNullOrWhiteSpace(userGoal)
                ? "\nORIENTAÇÕES ADICIONAIS DO USUÁRIO:\n" + userGoal.Trim() + "\n"
                : "\nORIENTAÇÕES ADICIONAIS DO USUÁRIO: Nenhuma — crie o melhor layout térmico profissional para este tipo de documento.\n";

            string prompt =
                string.Format("LARGURA DA BOBINA TÉRMICA: {0}mm ({1} caracteres por linha)\n", cfg.paper_width_mm, cfg.chars_per_line) +
                goalBlock +
                "\nAnalise o documento anexo e retorne o perfil completo (`name`, `description`, `instructions` e `reference_example`).";

            var parts = new List<object>
            {
                new Dictionary<string, object> { { "text", prompt } }
            };
            AppendDocumentPart(parts, rawBytes, mimeType, "CONTEÚDO DO DOCUMENTO MODELO:");

            string modelToUse = string.IsNullOrWhiteSpace(cfg.gemini_model) ? DefaultModel : cfg.gemini_model.Trim();
            string fallbackWarning = null;
            string text;
            try
            {
                text = CallGeminiRaw(
                    cfg.gemini_api_key,
                    modelToUse,
                    ProfileArchitectSystem,
                    parts,
                    BuildDraftSchema(),
                    0.1,
                    null
                );
            }
            catch (Exception ex)
            {
                if (IsModelUnavailableError(ex))
                {
                    string fb = PickFallbackModel(cfg.gemini_api_key, modelToUse);
                    if (!string.IsNullOrEmpty(fb))
                    {
                        fallbackWarning = string.Format("Modelo '{0}' indisponível para sua chave; usado automaticamente '{1}'.", modelToUse, fb);
                        modelToUse = fb;
                        text = CallGeminiRaw(
                            cfg.gemini_api_key,
                            modelToUse,
                            ProfileArchitectSystem,
                            parts,
                            BuildDraftSchema(),
                            0.1,
                            null
                        );
                    }
                    else throw;
                }
                else throw;
            }

            sw.Stop();
            durationMs = (int)sw.ElapsedMilliseconds;

            var draft = JsonHelper.Deserialize<GeneratedProfileDraft>(text);
            if (draft == null || draft.reference_example == null)
                throw new InvalidOperationException("Não foi possível interpretar o perfil gerado pelo Gemini.");

            warnings = ValidateReceiptNumbers(draft.reference_example);
            if (!string.IsNullOrEmpty(fallbackWarning))
                warnings.Insert(0, fallbackWarning);
            Logger.Info(string.Format("Perfil gerado via Gemini ({0}) em {1}ms: '{2}'", modelToUse, durationMs, draft.name));
            return draft;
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
