from __future__ import annotations

import json
import os
from pathlib import Path
from typing import Optional

from app.schemas import (
    AppConfig,
    KeyValueField,
    PromptProfile,
    ReceiptDocument,
    ReceiptSection,
    TextLine,
    TotalRow,
)

BASE_DIR = Path(__file__).resolve().parent.parent
DATA_DIR = BASE_DIR / "data"
JOBS_DIR = DATA_DIR / "jobs"
CONFIG_PATH = DATA_DIR / "config.json"
ENV_PATH = BASE_DIR / ".env"


def load_dotenv_file() -> None:
    """Carrega variaveis de ambiente do arquivo .env na raiz do projeto, se existir."""
    if not ENV_PATH.exists():
        return
    try:
        for raw_line in ENV_PATH.read_text(encoding="utf-8").splitlines():
            line = raw_line.strip()
            if not line or line.startswith("#") or "=" not in line:
                continue
            key, value = line.split("=", 1)
            key = key.strip()
            value = value.strip().strip('"').strip("'")
            if key and value and not os.environ.get(key):
                os.environ[key] = value
    except Exception:
        pass


load_dotenv_file()


DEFAULT_PROFILES: list[PromptProfile] = [
    PromptProfile(
        id="cupom_padrao",
        name="Cupom / Pedido Padrão (80mm)",
        description="Converte pedidos, orçamentos, recibos e vendas A4 em cupom térmico limpo com itens e totais.",
        instructions=(
            "Converta este relatório A4 do ERP em um cupom térmico objetivo e legível.\n"
            "- Coloque o nome da empresa/documento no título e CNPJ/telefone no subtítulo (se houver).\n"
            "- Em metadata, inclua apenas os dados essenciais (Número, Data/Hora, Cliente, Vendedor, Forma de Pagamento).\n"
            "- Liste todos os produtos/serviços na seção de itens mantendo quantidades, valores unitários e subtotais EXATAMENTE como no documento original.\n"
            "- Nunca invente, arredonde ou altere valores numéricos.\n"
            "- Coloque subtotal, descontos, acréscimos e TOTAL GERAL em totals (marque o total final com highlight=true).\n"
            "- Remova textos jurídicos longos, colunas vazias e espaços em branco desnecessários do A4."
        ),
    ),
    PromptProfile(
        id="ordem_servico",
        name="Ordem de Serviço / Comanda",
        description="Destaca número da OS, cliente, equipamento/serviço, observações técnicas e campo de assinatura.",
        instructions=(
            "Converta este documento A4 em uma Ordem de Serviço ou Comanda para impressora térmica.\n"
            "- Destaque o número da OS/Pedido no título.\n"
            "- Agrupe os dados do cliente e equipamento/referência em metadata.\n"
            "- Crie seções claras para defeito relatado/descrição, serviços/peças e observações.\n"
            "- Preserve valores financeiros exatamente como aparecem, se houver.\n"
            "- Adicione ao rodapé uma linha tracejada para assinatura do cliente."
        ),
    ),
    PromptProfile(
        id="relatorio_resumo",
        name="Relatório Gerencial Compacto",
        description="Transforma relatórios extensos (fechamento de caixa, vendas do dia) em resumo térmico.",
        instructions=(
            "Adapte este relatório A4 para leitura rápida em papel térmico.\n"
            "- Mantenha o período, título e indicadores principais no topo.\n"
            "- Agrupe os lançamentos ou totalizadores em seções organizadas com alinhamento limpo.\n"
            "- Preserve 100% da precisão de todos os números e totalizadores.\n"
            "- Destaque o saldo/total final em totals."
        ),
    ),
    PromptProfile(
        id="fiel_compacto",
        name="Conversão Fiel (Sem Omitir Dados)",
        description="Mantém praticamente todas as informações do documento A4, apenas reorganizadas para bobina térmica.",
        instructions=(
            "Reorganize TODO o conteúdo deste relatório A4 para caber confortavelmente em uma bobina térmica estreita.\n"
            "- Não omita informações relevantes, códigos, observações ou valores.\n"
            "- Apenas elimine cabeçalhos repetitivos de página A4, bordas gráficas e quebras de coluna que ficariam ilegíveis.\n"
            "- Preserve rigorosamente todos os números, datas e códigos."
        ),
    ),
    PromptProfile(
        id="recibo_dizimo_igreja",
        name="Recibo de Dízimo / Contribuição (Igreja)",
        description="Padroniza recibos de dízimo/ofertas de igreja em 1 via limpa para bobina térmica 80mm com assinatura.",
        instructions=(
            "Converta este Recibo de Contribuição/Dízimo de igreja (A4) para impressão térmica em 1 ÚNICA VIA limpa e formal.\n"
            "- ATENÇÃO: Se o documento A4 contiver '2ª via' duplicada na mesma folha, IGNORE a repetição e gere apenas 1 via.\n"
            "- Em `title`, coloque apenas o nome da igreja.\n"
            "- Em `subtitle`, coloque o endereço da igreja e na linha abaixo o CNPJ (omita telefone se estiver vazio como '() -').\n"
            "- Em `metadata`, preencha exatamente: Recibo Nº, Contribuinte, Tipo (ex: DÍZIMOS/OFERTAS), Forma (ex: Pix/Dinheiro, se houver), Data Contrib., Entidade, Emissão e Usuário.\n"
            "- Crie uma única seção com heading 'RECIBO DE CONTRIBUIÇÃO' contendo o texto formal do recebimento com o valor por extenso.\n"
            "- Em `totals`, destaque apenas o total principal com label 'VALOR RECEBIDO' e `highlight=true`.\n"
            "- No rodapé (`footer_lines`), mantenha a linha para 'Assinatura ou Carimbo da Igreja' e o texto 'Contribuição Voluntária'.\n"
            "- Nunca altere nomes, datas, número do recibo ou valores."
        ),
        reference_example=ReceiptDocument(
            document_type="Recibo de Contribuição",
            title="II IGREJA PRESBITERIANA RENOVADA DE EDÉIA",
            subtitle="RUA TIRADENTES, Qd. 2 Lt. 8 - SETOR MANGUEIRAS - Edéia - GO\nCNPJ: 12.368.328/0001-44",
            metadata=[
                KeyValueField(label="Recibo Nº", value="6978"),
                KeyValueField(label="Contribuinte", value="Maria Cristina Ferreira Reis Leandro"),
                KeyValueField(label="Tipo", value="DÍZIMOS"),
                KeyValueField(label="Forma", value="Pix"),
                KeyValueField(label="Data Contrib.", value="30/11/2026"),
                KeyValueField(label="Entidade", value="Caixa"),
                KeyValueField(label="Emissão", value="03/12/2026"),
                KeyValueField(label="Usuário", value="TESOUREIRO"),
            ],
            sections=[
                ReceiptSection(
                    heading="RECIBO DE CONTRIBUIÇÃO",
                    items=[],
                    lines=[
                        TextLine(
                            text=(
                                "Recebemos de Maria Cristina Ferreira Reis Leandro a contribuição "
                                "referente a DÍZIMOS (Pix), no valor de trezentos e setenta e dois "
                                "reais e trinta centavos."
                            ),
                            align="left",
                            bold=False,
                            size="normal",
                        )
                    ],
                )
            ],
            totals=[
                TotalRow(label="VALOR RECEBIDO", value="R$ 372,30", highlight=True),
            ],
            footer_lines=[
                "",
                "____________________________________",
                "Assinatura ou Carimbo da Igreja",
                "",
                "Contribuição Voluntária",
            ],
            qr_code=None,
            ai_notes="Recibo convertido em 1 via padronizada para bobina térmica.",
        ),
    ),
]


def ensure_directories() -> None:
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    JOBS_DIR.mkdir(parents=True, exist_ok=True)


def _detect_default_thermal_printer() -> str:
    """Tenta sugerir automaticamente uma impressora termica ja instalada no Windows."""
    try:
        from app.printer_manager import list_windows_printers

        printers = list_windows_printers()
        thermal_keywords = ("tanca", "elgin", "bematech", "epson tm", "daruma", "sweda", "mp-4200", "tp-", "termica", "thermal", "pos")
        for p in printers:
            name_lower = p["name"].lower()
            if any(k in name_lower for k in thermal_keywords):
                return p["name"]
    except Exception:
        pass
    return ""


def load_config() -> AppConfig:
    ensure_directories()
    if CONFIG_PATH.exists():
        try:
            raw = json.loads(CONFIG_PATH.read_text(encoding="utf-8"))
            cfg = AppConfig(**raw)
            if not cfg.profiles:
                cfg.profiles = [p.model_copy() for p in DEFAULT_PROFILES]
            if not cfg.gemini_api_key:
                env_key = os.getenv("GEMINI_API_KEY", "").strip()
                if env_key:
                    cfg.gemini_api_key = env_key
            return cfg
        except Exception:
            pass

    cfg = AppConfig(
        gemini_api_key=os.getenv("GEMINI_API_KEY", "").strip(),
        target_printer=_detect_default_thermal_printer(),
        profiles=[p.model_copy() for p in DEFAULT_PROFILES],
    )
    save_config(cfg)
    return cfg


def save_config(cfg: AppConfig) -> AppConfig:
    ensure_directories()
    if not cfg.profiles:
        cfg.profiles = [p.model_copy() for p in DEFAULT_PROFILES]
    CONFIG_PATH.write_text(
        json.dumps(cfg.model_dump(mode="json"), indent=2, ensure_ascii=False),
        encoding="utf-8",
    )
    return cfg


def get_profile(cfg: AppConfig, profile_id: Optional[str] = None) -> PromptProfile:
    target_id = profile_id or cfg.active_profile_id
    for profile in cfg.profiles:
        if profile.id == target_id:
            return profile
    return cfg.profiles[0] if cfg.profiles else DEFAULT_PROFILES[0]
