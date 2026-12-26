from __future__ import annotations

import logging
import re
import time
from decimal import Decimal, InvalidOperation
from typing import Any, Optional

import httpx
from google import genai
from google.genai import types

from app.schemas import AppConfig, GeneratedProfileDraft, PromptProfile, ReceiptDocument

logger = logging.getLogger(__name__)

DEFAULT_GEMINI_MODEL = "gemini-flash-latest"
_EXCLUDED_MODEL_KEYWORDS = ("tts", "image", "nano-banana", "transcribe", "robotics", "computer-use", "embedding", "aqa", "imagen", "veo")


def is_model_unavailable_error(exc: Exception) -> bool:
    msg = str(exc).lower()
    markers = (
        "not found",
        "404",
        "deprecated",
        "discontinued",
        "retired",
        "is not supported for generatecontent",
        "no longer available",
        "not available",
        "invalid model",
    )
    return any(m in msg for m in markers)


def list_available_gemini_models(api_key: str) -> list[dict[str, str]]:
    """Consulta a API do Google Gemini e retorna modelos compativeis disponiveis para esta chave."""
    clean_key = (api_key or "").strip()
    if not clean_key:
        raise ValueError("Informe uma Gemini API Key para consultar os modelos disponíveis.")

    resp = httpx.get(
        "https://generativelanguage.googleapis.com/v1beta/models",
        params={"key": clean_key, "pageSize": 100},
        timeout=20.0,
    )
    if resp.status_code >= 400:
        detail = resp.text
        try:
            err = resp.json().get("error", {})
            if err.get("message"):
                detail = err["message"]
        except Exception:
            pass
        raise RuntimeError(f"Erro ao consultar modelos do Gemini ({resp.status_code}): {detail}")

    models: list[dict[str, str]] = []
    for item in resp.json().get("models", []):
        methods = item.get("supportedGenerationMethods") or []
        if "generateContent" not in methods:
            continue
        raw_name = item.get("name", "")
        model_id = raw_name.replace("models/", "").strip()
        lower = model_id.lower()
        if "gemini" not in lower:
            continue
        if any(bad in lower for bad in _EXCLUDED_MODEL_KEYWORDS):
            continue
        models.append(
            {
                "id": model_id,
                "display_name": item.get("displayName") or model_id,
            }
        )

    def sort_key(m: dict[str, str]) -> tuple[int, str]:
        mid = m["id"].lower()
        if mid == "gemini-flash-latest":
            return (0, mid)
        if mid == "gemini-flash-lite-latest":
            return (1, mid)
        if mid == "gemini-pro-latest":
            return (2, mid)
        if "flash" in mid and "preview" not in mid:
            return (3, mid)
        if "flash" in mid:
            return (4, mid)
        if "pro" in mid and "preview" not in mid:
            return (5, mid)
        return (6, mid)

    models.sort(key=sort_key)
    return models


def pick_fallback_model(api_key: str, failed_model: str) -> Optional[str]:
    """Escolhe automaticamente um modelo compativel disponivel para a chave quando o atual falha."""
    try:
        available = list_available_gemini_models(api_key)
    except Exception:
        return DEFAULT_GEMINI_MODEL if failed_model != DEFAULT_GEMINI_MODEL else None

    ids = [m["id"] for m in available if m["id"] != failed_model]
    for preferred in ("gemini-flash-latest", "gemini-flash-lite-latest", "gemini-pro-latest"):
        if preferred in ids:
            return preferred
    for mid in ids:
        if "flash" in mid.lower():
            return mid
    return ids[0] if ids else None


SYSTEM_INSTRUCTIONS = """Você é um especialista em conversão de relatórios de ERP (formato A4) para impressão em impressoras térmicas (cupom 80mm ou 58mm).

REGRAS CRÍTICAS:
1. FIDELIDADE NUMÉRICA ABSOLUTA: Nunca invente, altere, omita dígitos ou erre quantidades, valores unitários, subtotais, descontos, totais, CNPJs, datas ou códigos.
2. ADAPTAÇÃO PARA BOBINA TÉRMICA: Transforme tabelas largas de A4 em estrutura clara e enxuta para papel estreito. Remova cabeçalhos repetidos de página A4, rodapés genéricos de "Página 1 de 1" e bordas decorativas.
3. ESTRUTURA LIMPA:
   - Preencha `title` com o título principal conciso.
   - Use `metadata` para campos curtos de cabeçalho (Pedido, Data, Cliente, Pagamento, etc.).
   - Use `sections[].items` sempre que houver lista de produtos/serviços/lançamentos com quantidade/preço.
   - Use `sections[].lines` para blocos textuais, observações, endereços ou resumos.
   - Use `totals` para o resumo financeiro final, marcando o total principal com `highlight=true`.
   - Só preencha `qr_code` se houver um código Pix/URL/Chave de acesso explícita para QR Code no documento ou se o usuário pedir explicitamente.
4. Responda sempre em Português do Brasil, mantendo os dados originais intactos."""


def _parse_br_decimal(raw: Optional[str]) -> Optional[Decimal]:
    """Converte strings monetarias como 'R$ 1.234,56' ou '30.00' em Decimal."""
    if not raw:
        return None
    cleaned = re.sub(r"[^\d,.\-]", "", raw.strip())
    if not cleaned:
        return None
    if "," in cleaned and "." in cleaned:
        if cleaned.rfind(",") > cleaned.rfind("."):
            cleaned = cleaned.replace(".", "").replace(",", ".")
        else:
            cleaned = cleaned.replace(",", "")
    elif "," in cleaned:
        cleaned = cleaned.replace(",", ".")
    try:
        return Decimal(cleaned)
    except InvalidOperation:
        return None


def validate_receipt_numbers(receipt: ReceiptDocument) -> list[str]:
    """Valida a consistencia basica entre a soma dos itens e o total destacado."""
    warnings: list[str] = []

    item_totals: list[Decimal] = []
    for section in receipt.sections:
        for item in section.items:
            val = _parse_br_decimal(item.total_price)
            if val is not None:
                item_totals.append(val)

    if not item_totals or not receipt.totals:
        return warnings

    items_sum = sum(item_totals, Decimal("0"))
    highlighted = [t for t in receipt.totals if t.highlight]
    candidate_total = highlighted[-1] if highlighted else receipt.totals[-1]
    declared_total = _parse_br_decimal(candidate_total.value)

    if declared_total is not None:
        diff = abs(items_sum - declared_total)
        # Se houver desconto/frete/acrescimo listado em totals, avisamos apenas como informativo se diferir muito
        has_adjustments = len(receipt.totals) > 1
        if diff > Decimal("0.05") and not has_adjustments:
            warnings.append(
                f"Atenção: soma dos itens (R$ {items_sum:.2f}) difere do total '{candidate_total.label}' ({candidate_total.value}). Confira antes de imprimir."
            )

    return warnings


def build_layout_contract(example: ReceiptDocument) -> str:
    """Monta um contrato rigido + exemplo few-shot a partir de um ReceiptDocument aprovado."""
    meta_labels = [f.label for f in example.metadata]
    section_specs = [
        f"{idx}. heading={s.heading!r} (usar {'items' if s.items else 'lines'})"
        for idx, s in enumerate(example.sections, start=1)
    ]
    total_specs = [
        f"{t.label!r} (highlight={'true' if t.highlight else 'false'})"
        for t in example.totals
    ]

    example_json = example.model_dump_json(indent=2, exclude={"ai_notes"})

    return (
        "\n\n=== MODELO DE LAYOUT FIXADO (OBRIGATÓRIO SEGUIR RIGOROSAMENTE) ===\n"
        "O usuário aprovou e fixou o layout abaixo como PADRÃO OFICIAL deste perfil.\n"
        "REGRAS OBRIGATÓRIAS DE PADRONIZAÇÃO:\n"
        f"- `title`: siga exatamente o mesmo padrão do exemplo (ex: {example.title!r} -> use o equivalente do documento atual, como o nome da empresa se o exemplo usa o nome da empresa).\n"
        f"- `subtitle`: siga exatamente o mesmo formato do exemplo (ex: {example.subtitle!r}).\n"
        f"- `metadata`: mantenha EXATAMENTE estes rótulos e nesta mesma ordem: {meta_labels}. Só omita um campo se ele realmente não existir no novo documento.\n"
        "- `sections`: mantenha EXATAMENTE os mesmos títulos de seção, na mesma ordem e usando a mesma estrutura (`items` vs `lines`):\n"
        + "\n".join(f"  {spec}" for spec in section_specs)
        + "\n"
        f"- `totals`: mantenha EXATAMENTE os mesmos rótulos, na mesma ordem e destaque: {', '.join(total_specs)}.\n"
        f"- `footer_lines`: siga exatamente o mesmo estilo do exemplo ({example.footer_lines!r}).\n"
        "- IMPORTANTE: Copie APENAS a estrutura, rótulos e ordem do exemplo abaixo. TODOS os valores, nomes, datas, itens e números devem vir EXCLUSIVAMENTE do novo documento enviado agora!\n\n"
        f"EXEMPLO DE REFERÊNCIA (JSON):\n{example_json}\n"
        "=== FIM DO MODELO FIXADO ==="
    )


def build_user_prompt(
    cfg: AppConfig,
    profile: PromptProfile,
    custom_instructions: Optional[str] = None,
) -> str:
    instructions_text = (custom_instructions or profile.instructions).strip()
    prompt = (
        f"PERFIL DE TRANSFORMAÇÃO: {profile.name}\n"
        f"LARGURA DO PAPEL TÉRMICO: {cfg.paper_width_mm}mm ({cfg.chars_per_line} caracteres por linha)\n\n"
        f"INSTRUÇÕES DO USUÁRIO:\n{instructions_text}"
    )
    if profile.reference_example is not None:
        prompt += build_layout_contract(profile.reference_example)
    prompt += "\n\nAnalise o documento anexo e retorne o JSON estruturado pronto para impressão térmica."
    return prompt


def process_document_with_gemini(
    raw_bytes: bytes,
    mime_type: str,
    cfg: AppConfig,
    profile: PromptProfile,
    custom_instructions: Optional[str] = None,
) -> tuple[ReceiptDocument, int, list[str]]:
    """Envia o documento (PDF, imagem ou texto) ao Gemini e retorna o ReceiptDocument estruturado."""
    if not cfg.gemini_api_key.strip():
        raise ValueError(
            "Chave da API do Gemini não configurada. Acesse 'Configurações' e informe sua Gemini API Key."
        )

    started = time.perf_counter()
    client = genai.Client(api_key=cfg.gemini_api_key.strip())

    user_prompt = build_user_prompt(cfg, profile, custom_instructions)

    contents: list[object] = [user_prompt]

    if mime_type == "text/plain":
        try:
            decoded_text = raw_bytes.decode("utf-8")
        except UnicodeDecodeError:
            decoded_text = raw_bytes.decode("latin-1", errors="replace")
        contents.append(f"CONTEÚDO DO DOCUMENTO ORIGINAL:\n\n{decoded_text}")
    elif mime_type in ("application/pdf", "image/png", "image/jpeg", "image/webp"):
        contents.append(types.Part.from_bytes(data=raw_bytes, mime_type=mime_type))
    elif mime_type == "application/postscript":
        raise ValueError(
            "Arquivo recebido está em formato PostScript (.ps). Reconfigure a impressora virtual para usar o driver 'Microsoft Print To PDF' (botão Instalar Impressora Virtual nas Configurações)."
        )
    else:
        raise ValueError(f"Formato de arquivo não suportado para IA: {mime_type}")

    model_to_use = cfg.gemini_model.strip() or DEFAULT_GEMINI_MODEL
    gen_config = types.GenerateContentConfig(
        system_instruction=SYSTEM_INSTRUCTIONS,
        response_mime_type="application/json",
        response_schema=ReceiptDocument,
        temperature=0.0,
    )

    fallback_warning: Optional[str] = None
    try:
        response = client.models.generate_content(
            model=model_to_use,
            contents=contents,
            config=gen_config,
        )
    except Exception as exc:
        if is_model_unavailable_error(exc):
            fallback = pick_fallback_model(cfg.gemini_api_key, model_to_use)
            if fallback:
                logger.warning("Modelo '%s' indisponível para esta chave; usando fallback '%s'", model_to_use, fallback)
                fallback_warning = f"Modelo '{model_to_use}' indisponível para sua chave; usado automaticamente '{fallback}'. Atualize em Configurações."
                model_to_use = fallback
                response = client.models.generate_content(
                    model=model_to_use,
                    contents=contents,
                    config=gen_config,
                )
            else:
                raise
        else:
            raise

    duration_ms = int((time.perf_counter() - started) * 1000)

    if response.parsed is not None and isinstance(response.parsed, ReceiptDocument):
        receipt = response.parsed
    elif response.text:
        receipt = ReceiptDocument.model_validate_json(response.text)
    else:
        raise RuntimeError("O Gemini retornou uma resposta vazia.")

    warnings = validate_receipt_numbers(receipt)
    if fallback_warning:
        warnings.insert(0, fallback_warning)
    logger.info(
        "Documento processado via Gemini (%s) em %dms: tipo=%s, secoes=%d",
        model_to_use,
        duration_ms,
        receipt.document_type,
        len(receipt.sections),
    )
    return receipt, duration_ms, warnings


def test_gemini_connection(api_key: str, model: str) -> dict[str, Any]:
    """Valida a chave da API e o modelo selecionado; faz fallback automatico se o modelo foi descontinuado."""
    if not api_key.strip():
        raise ValueError("Informe uma chave de API do Gemini.")
    started = time.perf_counter()
    client = genai.Client(api_key=api_key.strip())
    requested_model = model.strip() or DEFAULT_GEMINI_MODEL
    used_model = requested_model
    switched_from: Optional[str] = None

    try:
        resp = client.models.generate_content(
            model=used_model,
            contents="Responda apenas: OK",
            config=types.GenerateContentConfig(max_output_tokens=256, temperature=0.0),
        )
    except Exception as exc:
        if is_model_unavailable_error(exc):
            fallback = pick_fallback_model(api_key, used_model)
            if fallback:
                switched_from = used_model
                used_model = fallback
                resp = client.models.generate_content(
                    model=used_model,
                    contents="Responda apenas: OK",
                    config=types.GenerateContentConfig(max_output_tokens=256, temperature=0.0),
                )
            else:
                raise
        else:
            raise

    latency_ms = int((time.perf_counter() - started) * 1000)
    available_models: list[dict[str, str]] = []
    try:
        available_models = list_available_gemini_models(api_key)
    except Exception:
        pass

    return {
        "ok": True,
        "model": used_model,
        "switched_from": switched_from,
        "latency_ms": latency_ms,
        "reply": (resp.text or "OK").strip(),
        "available_models": available_models,
    }


PROFILE_ARCHITECT_SYSTEM = """Você é um arquiteto de layouts para impressoras térmicas (80mm / 58mm).
Sua tarefa é analisar um documento A4 de exemplo (PDF, imagem ou texto) enviado pelo usuário e CRIAR UM PERFIL PADRONIZADO COMPLETO para que futuras impressões deste mesmo sistema/ERP saiam sempre com o mesmo layout limpo, organizado e profissional.

REGRAS:
1. Analise a estrutura do documento e identifique o tipo de negócio/relatório (ex: Ordem de Serviço, Recibo de Dízimo, Pedido de Venda, Romaneio, Fechamento de Caixa).
2. Elimine problemas típicos de A4 em bobina térmica:
   - Se houver '2ª via' duplicada na mesma página A4, instrua para gerar apenas 1 via limpa (salvo se o usuário pedir 2 vias).
   - Omita campos vazios ou quebrados (ex: 'Tel.: () -').
   - Remova rodapés genéricos de paginação ('Página 1 de 1') e espaços excessivos.
3. Crie `instructions` claras, em tópicos, especificando:
   - O que vai em `title` e `subtitle`
   - Quais campos exatos vão em `metadata` e em qual ordem
   - Quais seções criar (`sections`) e se usam `items` ou `lines`
   - Quais linhas vão em `totals` e qual deve ter `highlight=true`
   - O que vai em `footer_lines` (ex: linha de assinatura, observações)
   - Regra de fidelidade numérica absoluta (nunca alterar valores, datas ou códigos).
   - IMPORTANTE: As `instructions` devem ser REUTILIZÁVEIS para qualquer documento futuro desse tipo (não cite nomes de clientes específicos nas instruções).
4. Preencha `reference_example` com o `ReceiptDocument` perfeito extraído do documento modelo enviado agora, com 100% de fidelidade aos dados originais dele.
5. Responda sempre em Português do Brasil."""


def generate_profile_from_document(
    raw_bytes: bytes,
    mime_type: str,
    cfg: AppConfig,
    user_goal: str = "",
) -> tuple[GeneratedProfileDraft, int, list[str]]:
    """Analisa um documento modelo e gera automaticamente nome, instrucoes e molde de referencia."""
    if not cfg.gemini_api_key.strip():
        raise ValueError(
            "Chave da API do Gemini não configurada. Acesse 'Configurações' e informe sua Gemini API Key."
        )

    started = time.perf_counter()
    client = genai.Client(api_key=cfg.gemini_api_key.strip())

    goal_block = (
        f"\nORIENTAÇÕES ADICIONAIS DO USUÁRIO:\n{user_goal.strip()}\n"
        if user_goal.strip()
        else "\nORIENTAÇÕES ADICIONAIS DO USUÁRIO: Nenhuma — crie o melhor layout térmico profissional para este tipo de documento.\n"
    )
    prompt = (
        f"LARGURA DA BOBINA TÉRMICA: {cfg.paper_width_mm}mm ({cfg.chars_per_line} caracteres por linha)\n"
        f"{goal_block}\n"
        "Analise o documento anexo e retorne o perfil completo (`name`, `description`, `instructions` e `reference_example`)."
    )

    contents: list[object] = [prompt]
    if mime_type == "text/plain":
        try:
            decoded_text = raw_bytes.decode("utf-8")
        except UnicodeDecodeError:
            decoded_text = raw_bytes.decode("latin-1", errors="replace")
        contents.append(f"CONTEÚDO DO DOCUMENTO MODELO:\n\n{decoded_text}")
    elif mime_type in ("application/pdf", "image/png", "image/jpeg", "image/webp"):
        contents.append(types.Part.from_bytes(data=raw_bytes, mime_type=mime_type))
    else:
        raise ValueError(f"Formato não suportado para criação de layout: {mime_type}")

    model_to_use = cfg.gemini_model.strip() or DEFAULT_GEMINI_MODEL
    gen_config = types.GenerateContentConfig(
        system_instruction=PROFILE_ARCHITECT_SYSTEM,
        response_mime_type="application/json",
        response_schema=GeneratedProfileDraft,
        temperature=0.1,
    )
    fallback_warning: Optional[str] = None
    try:
        response = client.models.generate_content(
            model=model_to_use,
            contents=contents,
            config=gen_config,
        )
    except Exception as exc:
        if is_model_unavailable_error(exc):
            fallback = pick_fallback_model(cfg.gemini_api_key, model_to_use)
            if fallback:
                fallback_warning = f"Modelo '{model_to_use}' indisponível para sua chave; usado automaticamente '{fallback}'."
                model_to_use = fallback
                response = client.models.generate_content(
                    model=model_to_use,
                    contents=contents,
                    config=gen_config,
                )
            else:
                raise
        else:
            raise

    duration_ms = int((time.perf_counter() - started) * 1000)

    if response.parsed is not None and isinstance(response.parsed, GeneratedProfileDraft):
        draft = response.parsed
    elif response.text:
        draft = GeneratedProfileDraft.model_validate_json(response.text)
    else:
        raise RuntimeError("O Gemini retornou uma resposta vazia ao gerar o layout.")

    warnings = validate_receipt_numbers(draft.reference_example)
    if fallback_warning:
        warnings.insert(0, fallback_warning)
    logger.info("Layout/Perfil gerado via Gemini (%s) em %dms: '%s'", model_to_use, duration_ms, draft.name)
    return draft, duration_ms, warnings
