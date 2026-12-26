using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace ImpressoraIA
{
    public static class AppPaths
    {
        public static string BaseDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory; }
        }

        public static string StaticDir
        {
            get { return Path.Combine(BaseDir, "static"); }
        }

        public static string ScriptsDir
        {
            get { return Path.Combine(BaseDir, "scripts"); }
        }

        public static string GhostscriptExe
        {
            get { return Path.Combine(Path.Combine(BaseDir, "gs"), "gswin32c.exe"); }
        }

        public static string DataDir
        {
            get
            {
                string portableFlag = Path.Combine(BaseDir, ".portable");
                if (File.Exists(portableFlag))
                {
                    return Path.Combine(BaseDir, "data");
                }
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(localAppData))
                {
                    return Path.Combine(BaseDir, "data");
                }
                return Path.Combine(localAppData, "ImpressoraIA");
            }
        }

        public static string JobsDir
        {
            get { return Path.Combine(DataDir, "jobs"); }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(DataDir, "config.json"); }
        }

        public static string LogPath
        {
            get { return Path.Combine(DataDir, "app.log"); }
        }

        public static void EnsureAll()
        {
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(JobsDir);
        }
    }

    public static class JsonHelper
    {
        public static JavaScriptSerializer CreateSerializer()
        {
            var s = new JavaScriptSerializer();
            s.MaxJsonLength = int.MaxValue;
            s.RecursionLimit = 64;
            return s;
        }

        public static string Serialize(object obj)
        {
            return CreateSerializer().Serialize(obj);
        }

        public static T Deserialize<T>(string json)
        {
            return CreateSerializer().Deserialize<T>(json);
        }

        public static T Clone<T>(T obj)
        {
            if (obj == null) return default(T);
            return Deserialize<T>(Serialize(obj));
        }
    }

    public static class Logger
    {
        private static readonly object Sync = new object();

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Warn(string message)
        {
            Write("WARN", message);
        }

        public static void Error(string message)
        {
            Write("ERROR", message);
        }

        private static void Write(string level, string message)
        {
            try
            {
                AppPaths.EnsureAll();
                string line = string.Format("{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}", DateTime.Now, level, message);
                lock (Sync)
                {
                    File.AppendAllText(AppPaths.LogPath, line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
            }
        }
    }

    public static class ConfigStore
    {
        private static readonly object Sync = new object();

        /// <summary>
        /// Apenas os 4 perfis genericos padrao (nenhum layout especifico de cliente embutido).
        /// </summary>
        public static List<PromptProfile> GetDefaultProfiles()
        {
            return new List<PromptProfile>
            {
                new PromptProfile
                {
                    id = "cupom_padrao",
                    name = "Cupom / Pedido Padrão (80mm)",
                    description = "Converte pedidos, orçamentos, recibos e vendas A4 em cupom térmico limpo com itens e totais.",
                    instructions =
                        "Converta este relatório A4 do ERP em um cupom térmico objetivo e legível.\n" +
                        "- Coloque o nome da empresa/documento no título e CNPJ/telefone no subtítulo (se houver).\n" +
                        "- Em metadata, inclua apenas os dados essenciais (Número, Data/Hora, Cliente, Vendedor, Forma de Pagamento).\n" +
                        "- Liste todos os produtos/serviços na seção de itens mantendo quantidades, valores unitários e subtotais EXATAMENTE como no documento original.\n" +
                        "- Nunca invente, arredonde ou altere valores numéricos.\n" +
                        "- Coloque subtotal, descontos, acréscimos e TOTAL GERAL em totals (marque o total final com highlight=true).\n" +
                        "- Remova textos jurídicos longos, colunas vazias e espaços em branco desnecessários do A4."
                },
                new PromptProfile
                {
                    id = "ordem_servico",
                    name = "Ordem de Serviço / Comanda",
                    description = "Destaca número da OS, cliente, equipamento/serviço, observações técnicas e campo de assinatura.",
                    instructions =
                        "Converta este documento A4 em uma Ordem de Serviço ou Comanda para impressora térmica.\n" +
                        "- Destaque o número da OS/Pedido no título.\n" +
                        "- Agrupe os dados do cliente e equipamento/referência em metadata.\n" +
                        "- Crie seções claras para defeito relatado/descrição, serviços/peças e observações.\n" +
                        "- Preserve valores financeiros exatamente como aparecem, se houver.\n" +
                        "- Adicione ao rodapé uma linha tracejada para assinatura do cliente."
                },
                new PromptProfile
                {
                    id = "relatorio_resumo",
                    name = "Relatório Gerencial Compacto",
                    description = "Transforma relatórios extensos (fechamento de caixa, vendas do dia) em resumo térmico.",
                    instructions =
                        "Adapte este relatório A4 para leitura rápida em papel térmico.\n" +
                        "- Mantenha o período, título e indicadores principais no topo.\n" +
                        "- Agrupe os lançamentos ou totalizadores em seções organizadas com alinhamento limpo.\n" +
                        "- Preserve 100% da precisão de todos os números e totalizadores.\n" +
                        "- Destaque o saldo/total final em totals."
                },
                new PromptProfile
                {
                    id = "fiel_compacto",
                    name = "Conversão Fiel (Sem Omitir Dados)",
                    description = "Mantém praticamente todas as informações do documento A4, apenas reorganizadas para bobina térmica.",
                    instructions =
                        "Reorganize TODO o conteúdo deste relatório A4 para caber confortavelmente em uma bobina térmica estreita.\n" +
                        "- Não omita informações relevantes, códigos, observações ou valores.\n" +
                        "- Apenas elimine cabeçalhos repetitivos de página A4, bordas gráficas e quebras de coluna que ficariam ilegíveis.\n" +
                        "- Preserve rigorosamente todos os números, datas e códigos."
                }
            };
        }

        private static string DetectDefaultThermalPrinter()
        {
            try
            {
                var printers = PrinterManager.ListWindowsPrinters("Impressora IA");
                string[] keywords = { "tanca", "elgin", "bematech", "epson tm", "daruma", "sweda", "mp-4200", "tp-", "termica", "thermal", "pos" };
                // Prioriza impressora local antes de compartilhada em rede
                foreach (var p in printers)
                {
                    string name = (string)p["name"];
                    if (name.StartsWith("\\\\")) continue;
                    string lower = name.ToLowerInvariant();
                    foreach (var kw in keywords)
                    {
                        if (lower.Contains(kw)) return name;
                    }
                }
                foreach (var p in printers)
                {
                    string name = (string)p["name"];
                    string lower = name.ToLowerInvariant();
                    foreach (var kw in keywords)
                    {
                        if (lower.Contains(kw)) return name;
                    }
                }
            }
            catch
            {
            }
            return "";
        }

        public static AppConfig Load()
        {
            lock (Sync)
            {
                AppPaths.EnsureAll();
                if (File.Exists(AppPaths.ConfigPath))
                {
                    try
                    {
                        string text = File.ReadAllText(AppPaths.ConfigPath, Encoding.UTF8);
                        var cfg = JsonHelper.Deserialize<AppConfig>(text);
                        if (cfg != null)
                        {
                            if (cfg.profiles == null || cfg.profiles.Count == 0)
                                cfg.profiles = GetDefaultProfiles();
                            if (string.IsNullOrWhiteSpace(cfg.gemini_model))
                                cfg.gemini_model = "gemini-flash-latest";
                            if (string.IsNullOrWhiteSpace(cfg.virtual_printer_name))
                                cfg.virtual_printer_name = "Impressora IA";
                            if (string.IsNullOrWhiteSpace(cfg.listen_host))
                                cfg.listen_host = "127.0.0.1";
                            if (cfg.listen_port <= 0) cfg.listen_port = 9100;
                            if (cfg.web_port <= 0) cfg.web_port = 8765;
                            if (cfg.paper_width_mm != 58 && cfg.paper_width_mm != 80) cfg.paper_width_mm = 80;
                            if (cfg.chars_per_line < 24 || cfg.chars_per_line > 64) cfg.chars_per_line = cfg.paper_width_mm == 58 ? 32 : 48;
                            if (string.IsNullOrWhiteSpace(cfg.encoding)) cfg.encoding = "cp860";
                            if (cfg.feed_lines < 1) cfg.feed_lines = 4;
                            return cfg;
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("Config corrompido, recriando padrao: " + ex.Message);
                    }
                }

                var fresh = new AppConfig();
                fresh.target_printer = DetectDefaultThermalPrinter();
                fresh.profiles = GetDefaultProfiles();
                Save(fresh);
                return fresh;
            }
        }

        public static AppConfig Save(AppConfig cfg)
        {
            lock (Sync)
            {
                AppPaths.EnsureAll();
                if (cfg.profiles == null || cfg.profiles.Count == 0)
                {
                    cfg.profiles = GetDefaultProfiles();
                }
                string json = JsonHelper.Serialize(cfg);
                File.WriteAllText(AppPaths.ConfigPath, json, Encoding.UTF8);
                return cfg;
            }
        }

        public static PromptProfile GetProfile(AppConfig cfg, string profileId)
        {
            string target = string.IsNullOrWhiteSpace(profileId) ? cfg.active_profile_id : profileId;
            if (cfg.profiles != null)
            {
                foreach (var p in cfg.profiles)
                {
                    if (string.Equals(p.id, target, StringComparison.OrdinalIgnoreCase))
                        return p;
                }
                if (cfg.profiles.Count > 0) return cfg.profiles[0];
            }
            return GetDefaultProfiles()[0];
        }
    }
}
