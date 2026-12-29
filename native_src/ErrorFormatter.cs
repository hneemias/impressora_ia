using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;

namespace ImpressoraIA
{
    public class FriendlyError
    {
        public string Code { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
        public string Hint { get; set; }
        public string Technical { get; set; }
        public bool Retryable { get; set; }
        public bool IsRateLimit { get; set; }

        public Dictionary<string, object> ToDictionary()
        {
            return new Dictionary<string, object>
            {
                { "detail", Message ?? "" },
                { "error_code", Code ?? "ERROR" },
                { "error_title", Title ?? "Erro" },
                { "error_hint", Hint ?? "" },
                { "error_technical", Technical ?? "" }
            };
        }
    }

    public static class ErrorFormatter
    {
        private static readonly Regex ApiKeyParamRegex = new Regex(@"([?&]key=)[^&\s""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex AiKeyRawRegex = new Regex(@"\bAIza[0-9A-Za-z_\-]{20,}\b", RegexOptions.Compiled);

        public static string SanitizeTechnicalDetail(string raw)
        {
            string text = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(text)) return "";
            text = ApiKeyParamRegex.Replace(text, "$1***");
            text = AiKeyRawRegex.Replace(text, "AIza***");
            if (text.Length > 1200) text = text.Substring(0, 1200) + "...";
            return text;
        }

        private static bool ContainsAny(string haystack, params string[] needles)
        {
            if (string.IsNullOrEmpty(haystack)) return false;
            foreach (string n in needles)
            {
                if (haystack.Contains(n)) return true;
            }
            return false;
        }

        private static WebException FindWebException(Exception ex)
        {
            var cur = ex;
            while (cur != null)
            {
                var wex = cur as WebException;
                if (wex != null) return wex;
                cur = cur.InnerException;
            }
            return null;
        }

        public static FriendlyError ClassifyError(Exception ex, string context, string printerName)
        {
            string raw = ex != null ? (ex.Message ?? "") : "";
            string excType = ex != null ? ex.GetType().Name : "";
            string techRaw = !string.IsNullOrEmpty(excType) && !raw.Contains(excType)
                ? (excType + ": " + raw)
                : raw;

            WebException wex = FindWebException(ex);
            int httpStatus = 0;
            if (wex != null)
            {
                var httpResp = wex.Response as HttpWebResponse;
                if (httpResp != null)
                    httpStatus = (int)httpResp.StatusCode;
                if (!techRaw.Contains(wex.Status.ToString()))
                    techRaw = string.Format("{0} [WebStatus={1}, HTTP={2}]", techRaw, wex.Status, httpStatus);
            }

            string tech = SanitizeTechnicalDetail(techRaw);
            string low = (excType + " " + raw + " " + (wex != null ? wex.Status.ToString() : "") + " " + (httpStatus > 0 ? httpStatus.ToString() : "")).ToLowerInvariant();

            if (string.Equals(context, "printer", StringComparison.OrdinalIgnoreCase))
                return ClassifyPrinterError(raw, low, tech, printerName);

            return ClassifyGeminiError(raw, low, tech, wex, httpStatus);
        }

        public static FriendlyError ClassifyMessage(string message, string context, string printerName)
        {
            return ClassifyError(new InvalidOperationException(message ?? ""), context, printerName);
        }

        private static FriendlyError ClassifyPrinterError(string raw, string low, string tech, string printerName)
        {
            string target = !string.IsNullOrWhiteSpace(printerName) ? ("'" + printerName.Trim() + "'") : "selecionada";

            if (ContainsAny(low, "selecione uma impressora", "nenhuma impressora", "not configured"))
            {
                return new FriendlyError
                {
                    Code = "PRINTER_NOT_SELECTED",
                    Title = "Impressora térmica não selecionada",
                    Message = "Nenhuma impressora térmica real está configurada para receber o cupom.",
                    Hint = "Acesse Configurações, selecione sua impressora térmica e clique em Salvar.",
                    Technical = tech
                };
            }

            if (ContainsAny(low, "1801", "invalid printer", "nome da impressora", "não encontrada", "openprinter"))
            {
                return new FriendlyError
                {
                    Code = "PRINTER_NOT_FOUND",
                    Title = "Impressora não encontrada",
                    Message = string.Format("Não foi possível abrir a impressora {0} no Windows.", target),
                    Hint = "Verifique se a impressora está ligada, instalada/compartilhada na rede e selecionada corretamente em Configurações.",
                    Technical = tech
                };
            }

            if (ContainsAny(low, "access is denied", "acesso negado", "error 5", "permission", "logon failure"))
            {
                return new FriendlyError
                {
                    Code = "PRINTER_ACCESS_DENIED",
                    Title = "Sem permissão na impressora",
                    Message = string.Format("O Windows negou acesso para imprimir em {0}.", target),
                    Hint = "Se for uma impressora de rede, abra o compartilhamento no Windows Explorer e confirme as credenciais.",
                    Technical = tech
                };
            }

            if (ContainsAny(low, "writeprinter", "startdocprinter", "startpageprinter", "spooler", "offline", "1722", "rpc"))
            {
                return new FriendlyError
                {
                    Code = "PRINTER_COMM_ERROR",
                    Title = "Erro de comunicação com a impressora",
                    Message = string.Format("A impressora {0} não respondeu ou recusou os dados de impressão.", target),
                    Hint = "Confira se o cabo USB/rede está firme, se há papel na bobina e se o serviço Spooler de Impressão do Windows está ativo.",
                    Technical = tech
                };
            }

            return new FriendlyError
            {
                Code = "PRINTER_ERROR",
                Title = "Falha ao enviar para a impressora",
                Message = string.Format("Não foi possível concluir a impressão em {0}.", target),
                Hint = "Verifique se a impressora está pronta e clique em Tentar Novamente.",
                Technical = tech
            };
        }

        private static FriendlyError ClassifyGeminiError(string raw, string low, string tech, WebException wex, int httpStatus)
        {
            // 1. Chave ausente
            if (ContainsAny(low,
                "chave da api do gemini não configurada",
                "informe uma gemini api key",
                "informe uma chave de api",
                "api key not configured"))
            {
                return new FriendlyError
                {
                    Code = "API_KEY_MISSING",
                    Title = "Chave do Gemini não configurada",
                    Message = "Você ainda não informou sua Gemini API Key.",
                    Hint = "Acesse Configurações, cole sua chave gratuita do Google AI Studio e clique em Salvar.",
                    Technical = tech
                };
            }

            // 2. Formato nao suportado / PostScript
            if (ContainsAny(low, "postscript", "formato de arquivo não suportado", "formato não suportado"))
            {
                return new FriendlyError
                {
                    Code = "UNSUPPORTED_FORMAT",
                    Title = "Formato de documento incompatível",
                    Message = !string.IsNullOrWhiteSpace(raw) ? raw.Trim() : "O formato do arquivo recebido não é suportado pela IA.",
                    Hint = "Envie arquivos PDF, imagem (PNG/JPG/WebP) ou TXT. Se veio do ERP, reinstale a Impressora Virtual em Configurações.",
                    Technical = tech
                };
            }

            // 3. Chave invalida / bloqueada / sem permissao
            if (httpStatus == 401 || httpStatus == 403 || ContainsAny(low,
                "api_key_invalid", "api key not valid", "invalid api key",
                "api key expired", "reported as leaked", "permission_denied",
                "unauthenticated", "(401)", "(403)", "401 ", "403 "))
            {
                return new FriendlyError
                {
                    Code = "API_KEY_INVALID",
                    Title = "Chave do Gemini inválida ou bloqueada",
                    Message = "O Google Gemini recusou a chave de API configurada.",
                    Hint = "Confira em Configurações se a chave foi colada inteira (sem espaços) ou gere uma nova chave no Google AI Studio.",
                    Technical = tech
                };
            }

            // 4. Limite 429 / cota esgotada
            bool is429 = httpStatus == 429 || ContainsAny(low,
                "429", "resource_exhausted", "too many requests", "rate limit", "quota");
            if (is429)
            {
                bool isHardQuota = ContainsAny(low,
                    "limit: 0", "billing", "per day", "daily",
                    "requests per day", "exceeded your current quota")
                    && !ContainsAny(low, "per minute", "rpm", "retry in");

                if (isHardQuota)
                {
                    return new FriendlyError
                    {
                        Code = "GEMINI_QUOTA_EXCEEDED",
                        Title = "Cota do Gemini esgotada",
                        Message = "Sua chave atingiu o limite diário ou de uso do plano atual no Google Gemini.",
                        Hint = "Aguarde a renovação da cota, troque para 'gemini-flash-lite-latest' em Configurações ou verifique o faturamento no Google AI Studio.",
                        Technical = tech,
                        Retryable = false,
                        IsRateLimit = true
                    };
                }

                return new FriendlyError
                {
                    Code = "GEMINI_RATE_LIMIT",
                    Title = "Limite de requisições atingido (429)",
                    Message = "Muitas requisições foram enviadas em sequência para o Google Gemini.",
                    Hint = "Aguarde alguns segundos e clique em Tentar Novamente. Se acontece com frequência, teste o modelo 'gemini-flash-lite-latest' em Configurações.",
                    Technical = tech,
                    Retryable = true,
                    IsRateLimit = true
                };
            }

            // 5. Timeout
            if ((wex != null && wex.Status == WebExceptionStatus.Timeout) || httpStatus == 504 ||
                ContainsAny(low, "timeout", "timed out", "tempo limite", "deadline_exceeded", "deadline exceeded", "504", "gateway timeout"))
            {
                return new FriendlyError
                {
                    Code = "GEMINI_TIMEOUT",
                    Title = "Tempo limite excedido (Timeout)",
                    Message = "O Google Gemini demorou mais do que o esperado para processar este documento.",
                    Hint = "Verifique a estabilidade da internet e clique em Tentar Novamente. PDFs com muitas páginas podem levar mais tempo.",
                    Technical = tech,
                    Retryable = true
                };
            }

            // 6. Sobrecarga / erro temporario do servidor Google (500/502/503)
            if (httpStatus == 500 || httpStatus == 502 || httpStatus == 503 ||
                ContainsAny(low, "503", "502", "500", "service unavailable", "bad gateway",
                    "overloaded", "high demand", "temporarily unavailable", "internal error"))
            {
                return new FriendlyError
                {
                    Code = "GEMINI_OVERLOADED",
                    Title = "Servidor do Gemini temporariamente instável",
                    Message = "Os servidores do Google Gemini estão sobrecarregados ou indisponíveis neste momento.",
                    Hint = "Isso costuma se normalizar em poucos segundos. Clique em Tentar Novamente.",
                    Technical = tech,
                    Retryable = true
                };
            }

            // 7. Modelo indisponivel / descontinuado (404)
            if (httpStatus == 404 || ContainsAny(low,
                "404", "not found", "deprecated", "discontinued", "retired",
                "is not supported for generatecontent", "no longer available", "invalid model"))
            {
                return new FriendlyError
                {
                    Code = "GEMINI_MODEL_UNAVAILABLE",
                    Title = "Modelo de IA indisponível",
                    Message = "O modelo configurado não está mais disponível para a sua chave do Gemini.",
                    Hint = "Acesse Configurações, clique em 'Atualizar Lista' e selecione 'gemini-flash-latest'.",
                    Technical = tech
                };
            }

            // 8. Erro SSL / TLS / Certificado
            if ((wex != null && (wex.Status == WebExceptionStatus.SecureChannelFailure || wex.Status == WebExceptionStatus.TrustFailure)) ||
                ContainsAny(low, "ssl", "tls", "certificate", "certificado", "handshake", "securechannel", "trustfailure"))
            {
                return new FriendlyError
                {
                    Code = "NETWORK_TLS_ERROR",
                    Title = "Erro de conexão segura (SSL/TLS)",
                    Message = "Não foi possível estabelecer uma conexão HTTPS segura com a API do Google.",
                    Hint = "Confira a data e hora do relógio do Windows, bloqueios de antivírus/proxy ou atualizações de TLS 1.2 (Windows 7).",
                    Technical = tech
                };
            }

            // 9. Sem internet / DNS / Rede
            if (!NetworkInterface.GetIsNetworkAvailable() ||
                (wex != null && (wex.Status == WebExceptionStatus.NameResolutionFailure ||
                                 wex.Status == WebExceptionStatus.ConnectFailure ||
                                 wex.Status == WebExceptionStatus.ConnectionClosed ||
                                 wex.Status == WebExceptionStatus.ProxyNameResolutionFailure ||
                                 wex.Status == WebExceptionStatus.ReceiveFailure ||
                                 wex.Status == WebExceptionStatus.SendFailure)) ||
                ContainsAny(low, "sem conexão", "nameresolution", "connectfailure", "connection refused", "connection reset",
                    "failed to resolve", "network is unreachable", "unreachable network", "no such host",
                    "nome remoto não pôde ser resolvido", "impossível conectar", "não foi possível conectar", "rede inacessível"))
            {
                return new FriendlyError
                {
                    Code = "NETWORK_OFFLINE",
                    Title = "Sem conexão com a internet",
                    Message = "O computador parece estar sem internet. A Impressora IA precisa de conexão para enviar documentos ao Google Gemini.",
                    Hint = "Verifique o Wi-Fi/cabo de rede e clique em Tentar Novamente. Se o erro persistir, confira se o firewall permite acesso a generativelanguage.googleapis.com.",
                    Technical = tech,
                    Retryable = true
                };
            }

            // 10. Resposta vazia / bloqueada / JSON invalido
            if (ContainsAny(low, "resposta vazia", "não retornou candidatos", "não foi possível interpretar",
                "safety", "recitation", "blocked", "invalid json"))
            {
                return new FriendlyError
                {
                    Code = "GEMINI_INVALID_RESPONSE",
                    Title = "Resposta incompleta da IA",
                    Message = "O Gemini não conseguiu montar a estrutura do cupom para este arquivo.",
                    Hint = "Clique em Tentar Novamente. Se o documento for uma imagem borrada ou vazia, envie um arquivo mais nítido.",
                    Technical = tech
                };
            }

            // 11. Erro generico
            return new FriendlyError
            {
                Code = "GEMINI_ERROR",
                Title = "Erro ao processar com a IA",
                Message = "Ocorreu um erro inesperado ao comunicar com o Google Gemini.",
                Hint = "Clique em Tentar Novamente ou abra os detalhes técnicos para ver a mensagem original.",
                Technical = tech
            };
        }
    }
}
