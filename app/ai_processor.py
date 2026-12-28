from __future__ import annotations

import logging
import re
import time
from decimal import Decimal, InvalidOperation
from typing import Any, Optional

import httpx
from google import genai
from google.genai import types

from app.error_formatter import classify_error
from app.qr_extractor import extract_qr_codes, is_truncated_or_invalid_qr, pick_best_qr
from app.schemas import AppConfig, GeneratedProfileDraft, PromptProfile, ReceiptDocument

logger = logging.getLogger(__name__)

DEFAULT_GEMINI_MODEL = "gemini-flash-latest"
FALLBACK_LITE_MODEL = "gemini-flash-lite-latest"
RETRY_DELAY_SECONDS = 4.0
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
3. ORGANIZAÇÃO DO CONTEÚDO:
   - Título principal: nome da empresa emissora (ou tipo de documento, conforme o perfil).
   - Subtítulo: dados da empresa emissora (endereço, CNPJ, Inscrição Estadual, telefones). NUNCA coloque endereço/CNPJ/telefone da empresa no meio das seções de produtos ou serviços.
   - Campos de cabeçalho: dados essenciais como Número, Data/Hora, Colaborador, Cliente, CPF/CNPJ, Endereço do cliente, Telefone, Situação, Equipamento.
   - Produtos e serviços: sempre preencha o código do produto (quando existir no documento), a descrição, a quantidade, o preço unitário e o valor total do item (nunca deixe o valor total vazio se o preço estiver no documento).
   - Blocos de texto livre (como observações ou forma de pagamento): mantenha limpos e separados da lista de produtos.
   - Resumo financeiro: liste os totais e marque o total final como destaque.
4. QR CODE (REGRA RÍGIDA):
   - NUNCA invente, adivinhe ou resuma um código Pix/QR Code usando reticências ("...").
   - Se o sistema informar um bloco "QR CODES DECODIFICADOS DO DOCUMENTO", copie o código EXATAMENTE caractere por caractere para o campo de QR Code.
   - Se o documento NÃO tiver QR Code real nem código copia-e-cola completo em texto, deixe o campo de QR Code nulo.
5. PROIBIÇÃO DE VAZAMENTO TÉCNICO:
   - NUNCA escreva nomes internos de variáveis ou campos do JSON (como title, subtitle, metadata, sections, items, lines, totals, highlight, highlight=true, footer_lines, qr_code, unit_price, total_price) dentro dos textos visíveis do cupom.
6. Responda sempre em Português do Brasil, mantendo os dados originais intactos."""


_LEAKED_TECH_RE = re.compile(
    r"\s*\(?\b(?:highlight\s*=\s*(?:true|false)|usar\s+(?:items|lines)|metadata|footer_lines|unit_price|total_price)\b\)?",
    re.IGNORECASE,
)
_NON_LATIN_GLITCH_RE = re.compile(r"[\u0400-\u04FF\u0590-\u06FF\u0750-\u077F\u08A0-\u08FF\u4E00-\u9FFF\u3040-\u30FF\uAC00-\uD7AF]+.*$", re.DOTALL)
_RECOVER_TOTAL_RE = re.compile(r"total_price[^0-9\-]*([\d.,]+)", re.IGNORECASE)
_STRICT_MONEY_RE = re.compile(r"(?:R\$\s*)?-?\d{1,3}(?:\.\d{3})*(?:,\d{1,4})?|(?:R\$\s*)?-?\d+(?:[.,]\d{1,4})?")
_STRICT_QTY_RE = re.compile(r"-?\d+(?:[.,]\d{1,4})?(?:\s*[a-zA-Z]{1,4}\b)?")
_COMPANY_HEADER_RE = re.compile(r"(?:cnpj\s*:|i\.e\.?\s*:|insc\.?\s*est|tel\s*:|@hotmail\.|@gmail\.|@outlook\.)", re.IGNORECASE)


def _clean_leaked_tokens(text: Optional[str]) -> Optional[str]:
    if text is None:
        return None
    cleaned = _NON_LATIN_GLITCH_RE.sub("", text)
    cleaned = _LEAKED_TECH_RE.sub("", cleaned).strip()
    return cleaned


def _clean_money_field(raw: Optional[str]) -> Optional[str]:
    """Extrai estritamente o valor monetario limpo, descartando qualquer alucinacao ou lixo apos o numero."""
    if not raw or not raw.strip():
        return None
    s = _NON_LATIN_GLITCH_RE.sub("", raw.strip())
    first_chunk = re.split(r'["\u201c\u201d\n\r{}]', s, maxsplit=1)[0].strip().rstrip(",")
    m = _STRICT_MONEY_RE.search(first_chunk) or _STRICT_MONEY_RE.search(s)
    return m.group(0).strip() if m else None


def _clean_qty_field(raw: Optional[str]) -> Optional[str]:
    if not raw or not raw.strip():
        return None
    s = _NON_LATIN_GLITCH_RE.sub("", raw.strip())
    first_chunk = re.split(r'["\u201c\u201d\n\r{}]', s, maxsplit=1)[0].strip().rstrip(",")
    m = _STRICT_QTY_RE.search(first_chunk)
    return m.group(0).strip() if m else None


def sanitize_and_reconcile_receipt(
    receipt: ReceiptDocument,
    decoded_qrs: list[str],
    warnings: list[str],
) -> None:
    """Remove eventuais vazamentos tecnicos, corrige campos corrompidos por aspa curva e garante integridade do QR."""
    receipt.title = _clean_leaked_tokens(receipt.title) or receipt.title
    if receipt.subtitle:
        receipt.subtitle = _clean_leaked_tokens(receipt.subtitle)
        if receipt.subtitle and receipt.subtitle.strip().lower() == receipt.title.strip().lower():
            receipt.subtitle = None

    for field in receipt.metadata:
        field.label = _clean_leaked_tokens(field.label) or field.label
        field.value = _clean_leaked_tokens(field.value) or field.value

    for sec in receipt.sections:
        if sec.heading:
            sec.heading = _clean_leaked_tokens(sec.heading)
        for item in sec.items:
            # Recupera total_price se o LLM engoliu ele dentro de unit_price por aspa curva
            if item.unit_price and not item.total_price:
                m_tot = _RECOVER_TOTAL_RE.search(item.unit_price)
                if m_tot:
                    item.total_price = m_tot.group(1).strip()
            item.quantity = _clean_qty_field(item.quantity)
            item.unit_price = _clean_money_field(item.unit_price)
            item.total_price = _clean_money_field(item.total_price)
            if item.code:
                item.code = _clean_leaked_tokens(item.code)
            item.description = _clean_leaked_tokens(item.description) or item.description
            if item.details:
                item.details = _clean_leaked_tokens(item.details)

        # Se a secao ja tem produtos/servicos, remove linhas de cabecalho da empresa que vazaram no meio
        if sec.items and sec.lines:
            has_company_block = any(_COMPANY_HEADER_RE.search(l.text or "") for l in sec.lines)
            if has_company_block:
                kept = []
                moved = []
                for l in sec.lines:
                    txt = (_clean_leaked_tokens(l.text) or "").strip()
                    if not txt:
                        continue
                    if l.align == "center" or _COMPANY_HEADER_RE.search(txt):
                        moved.append(txt)
                    else:
                        l.text = txt
                        kept.append(l)
                sec.lines = kept
                if moved and not receipt.subtitle:
                    receipt.subtitle = "\n".join(moved)
            else:
                for line in sec.lines:
                    line.text = _clean_leaked_tokens(line.text) or ""
        else:
            for line in sec.lines:
                line.text = _clean_leaked_tokens(line.text) or ""

    for row in receipt.totals:
        row.label = _clean_leaked_tokens(row.label) or row.label
        row.value = _clean_money_field(row.value) or row.value
    receipt.footer_lines = [_clean_leaked_tokens(fl) or "" for fl in receipt.footer_lines]

    best_real_qr = pick_best_qr(decoded_qrs)
    if best_real_qr:
        # Sempre prioriza o payload real decodificado do PDF/imagem (100% fiel, CRC16 intacto)
        if not receipt.qr_code or is_truncated_or_invalid_qr(receipt.qr_code) or receipt.qr_code.strip() != best_real_qr:
            receipt.qr_code = best_real_qr
    elif receipt.qr_code and is_truncated_or_invalid_qr(receipt.qr_code):
        receipt.qr_code = None
        warnings.append(
            "QR Code ignorado porque a IA tentou gerar um código truncado/incompleto e nenhum QR Code legível foi encontrado no documento."
        )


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
        f"{idx}. {s.heading or 'Seção'} ({'tabela de produtos/serviços' if s.items else 'linhas de texto'})"
        for idx, s in enumerate(example.sections, start=1)
    ]
    total_specs = [
        f"{t.label}{' [DESTAQUE]' if t.highlight else ''}"
        for t in example.totals
    ]

    example_json = example.model_dump_json(indent=2, exclude={"ai_notes"})

    return (
        "\n\n=== MODELO DE LAYOUT FIXADO (OBRIGATÓRIO SEGUIR RIGOROSAMENTE) ===\n"
        "O usuário aprovou e fixou o layout abaixo como PADRÃO OFICIAL deste perfil.\n"
        "REGRAS OBRIGATÓRIAS DE PADRONIZAÇÃO:\n"
        f"- Título principal: siga exatamente o mesmo padrão do exemplo ({example.title!r}).\n"
        f"- Subtítulo: siga exatamente o mesmo formato do exemplo ({example.subtitle!r}).\n"
        f"- Campos de cabeçalho: mantenha EXATAMENTE estes rótulos e nesta mesma ordem: {meta_labels}. Só omita um campo se ele realmente não existir no novo documento.\n"
        "- Seções do corpo: mantenha EXATAMENTE os mesmos títulos e ordem:\n"
        + "\n".join(f"  {spec}" for spec in section_specs)
        + "\n"
        f"- Totais: mantenha EXATAMENTE os mesmos rótulos e ordem: {', '.join(total_specs)}.\n"
        f"- Rodapé: siga exatamente o mesmo estilo do exemplo ({example.footer_lines!r}).\n"
        "- IMPORTANTE: Copie APENAS a estrutura, rótulos e ordem. TODOS os valores, nomes, datas, itens, códigos e QR Code devem vir EXCLUSIVAMENTE do novo documento enviado agora! Nunca imprima palavras técnicas ou instruções no cupom.\n\n"
        f"EXEMPLO DE REFERÊNCIA (JSON):\n{example_json}\n"
        "=== FIM DO MODELO FIXADO ==="
    )


def _format_decoded_qr_block(decoded_qrs: list[str]) -> str:
    if not decoded_qrs:
        return "\n\nQR CODES DECODIFICADOS DO DOCUMENTO: Nenhum QR Code em imagem foi detectado neste arquivo. Deixe o campo qr_code como null (a menos que exista um código completo legível em texto)."
    lines = ["\n\nQR CODES DECODIFICADOS DO DOCUMENTO (DADOS REAIS EXTRAÍDOS DA IMAGEM — USE EXATAMENTE SEM TRUNCAR):"]
    for idx, val in enumerate(decoded_qrs, start=1):
        lines.append(f"  QR #{idx}: {val}")
    return "\n".join(lines)


def build_user_prompt(
    cfg: AppConfig,
    profile: PromptProfile,
    custom_instructions: Optional[str] = None,
    decoded_qrs: Optional[list[str]] = None,
) -> str:
    instructions_text = (custom_instructions or profile.instructions).strip()
    prompt = (
        f"PERFIL DE TRANSFORMAÇÃO: {profile.name}\n"
        f"LARGURA DO PAPEL TÉRMICO: {cfg.paper_width_mm}mm ({cfg.chars_per_line} caracteres por linha)\n\n"
        f"INSTRUÇÕES DO USUÁRIO:\n{instructions_text}"
    )
    if profile.reference_example is not None:
        prompt += build_layout_contract(profile.reference_example)
    prompt += _format_decoded_qr_block(decoded_qrs or [])
    prompt += "\n\nAnalise o documento anexo e retorne o JSON estruturado pronto para impressão térmica."
    return prompt


def _call_gemini_with_resilience(
    client: genai.Client,
    model_to_use: str,
    api_key: str,
    contents: list[object],
    gen_config: types.GenerateContentConfig,
    retry_delay_sec: float = RETRY_DELAY_SECONDS,
) -> tuple[Any, str, list[str]]:
    """Executa chamada ao Gemini com:
    1. Fallback de modelo descontinuado/404;
    2. 1 retry automatico (~4s) em erros transientes (429 RPM ou 500/502/503);
    3. 1 tentativa pontual com gemini-flash-lite-latest se 429 persistir (sem alterar a config salva).
    """
    notes: list[str] = []
    active_model = model_to_use

    try:
        response = client.models.generate_content(
            model=active_model,
            contents=contents,
            config=gen_config,
        )
        return response, active_model, notes
    except Exception as first_exc:
        if is_model_unavailable_error(first_exc):
            fallback = pick_fallback_model(api_key, active_model)
            if fallback:
                logger.warning("Modelo '%s' indisponível para esta chave; usando fallback '%s'", active_model, fallback)
                notes.append(
                    f"Modelo '{active_model}' indisponível para sua chave; usado automaticamente '{fallback}'. Atualize em Configurações."
                )
                active_model = fallback
                response = client.models.generate_content(
                    model=active_model,
                    contents=contents,
                    config=gen_config,
                )
                return response, active_model, notes
            raise

        err = classify_error(first_exc, context="gemini")
        latest_exc: Exception = first_exc

        if err.retryable:
            logger.warning(
                "Erro transiente (%s) no Gemini (%s). Aguardando %.1fs para tentar novamente...",
                err.code,
                active_model,
                retry_delay_sec,
            )
            if retry_delay_sec > 0:
                time.sleep(retry_delay_sec)
            try:
                response = client.models.generate_content(
                    model=active_model,
                    contents=contents,
                    config=gen_config,
                )
                return response, active_model, notes
            except Exception as retry_exc:
                latest_exc = retry_exc
                err = classify_error(retry_exc, context="gemini")

        if err.is_rate_limit and active_model.lower() != FALLBACK_LITE_MODEL:
            logger.warning(
                "Limite 429 persistiu em '%s'. Tentativa pontual com '%s' sem alterar a configuracao.",
                active_model,
                FALLBACK_LITE_MODEL,
            )
            try:
                response = client.models.generate_content(
                    model=FALLBACK_LITE_MODEL,
                    contents=contents,
                    config=gen_config,
                )
                notes.append(
                    f"Limite temporário (429) no modelo '{active_model}'. Usado '{FALLBACK_LITE_MODEL}' apenas nesta execução (seu modelo padrão não foi alterado)."
                )
                return response, FALLBACK_LITE_MODEL, notes
            except Exception:
                raise latest_exc

        raise latest_exc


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
    decoded_qrs = extract_qr_codes(raw_bytes, mime_type)
    client = genai.Client(api_key=cfg.gemini_api_key.strip())

    user_prompt = build_user_prompt(cfg, profile, custom_instructions, decoded_qrs=decoded_qrs)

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

    response, model_to_use, resilience_notes = _call_gemini_with_resilience(
        client=client,
        model_to_use=model_to_use,
        api_key=cfg.gemini_api_key,
        contents=contents,
        gen_config=gen_config,
    )

    duration_ms = int((time.perf_counter() - started) * 1000)

    if response.parsed is not None and isinstance(response.parsed, ReceiptDocument):
        receipt = response.parsed
    elif response.text:
        receipt = ReceiptDocument.model_validate_json(response.text)
    else:
        raise RuntimeError("O Gemini retornou uma resposta vazia.")

    warnings = validate_receipt_numbers(receipt)
    sanitize_and_reconcile_receipt(receipt, decoded_qrs, warnings)
    for note in reversed(resilience_notes):
        warnings.insert(0, note)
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
   - Dados da empresa emissora (endereço, CNPJ, IE, telefone) ficam apenas no cabeçalho do topo, NUNCA no meio dos produtos.
3. Escreva as instruções em português natural e claro (em tópicos), SEM usar nomes técnicos de variáveis JSON (não escreva palavras como metadata, sections, items, lines, totals, highlight=true, footer_lines, qr_code nas instruções!). Descreva em português simples:
   - O que vai no topo/cabeçalho
   - Quais campos de identificação incluir e em qual ordem
   - Quais seções criar (produtos/serviços sempre com código antes do nome quando existir, quantidade, valor unitário e valor total)
   - Quais totais destacar no final e o que vai no rodapé (observações, assinatura, QR Code se presente)
   - Fidelidade numérica absoluta e reutilização para qualquer documento futuro desse tipo (sem citar nomes de clientes específicos).
4. Preencha o modelo de exemplo com os dados reais do documento enviado agora:
   - Em cada item de produto/serviço, preencha código (se houver), descrição, quantidade, preço unitário e valor total.
   - Para QR Code, use APENAS o texto real fornecido em "QR CODES DECODIFICADOS DO DOCUMENTO" (nunca invente ou trunque com "...").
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
    decoded_qrs = extract_qr_codes(raw_bytes, mime_type)
    client = genai.Client(api_key=cfg.gemini_api_key.strip())

    goal_block = (
        f"\nORIENTAÇÕES ADICIONAIS DO USUÁRIO:\n{user_goal.strip()}\n"
        if user_goal.strip()
        else "\nORIENTAÇÕES ADICIONAIS DO USUÁRIO: Nenhuma — crie o melhor layout térmico profissional para este tipo de documento.\n"
    )
    prompt = (
        f"LARGURA DA BOBINA TÉRMICA: {cfg.paper_width_mm}mm ({cfg.chars_per_line} caracteres por linha)\n"
        f"{goal_block}"
        f"{_format_decoded_qr_block(decoded_qrs)}\n\n"
        "Analise o documento anexo e retorne o perfil completo."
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
    response, model_to_use, resilience_notes = _call_gemini_with_resilience(
        client=client,
        model_to_use=model_to_use,
        api_key=cfg.gemini_api_key,
        contents=contents,
        gen_config=gen_config,
    )

    duration_ms = int((time.perf_counter() - started) * 1000)

    if response.parsed is not None and isinstance(response.parsed, GeneratedProfileDraft):
        draft = response.parsed
    elif response.text:
        draft = GeneratedProfileDraft.model_validate_json(response.text)
    else:
        raise RuntimeError("O Gemini retornou uma resposta vazia ao gerar o layout.")

    warnings = validate_receipt_numbers(draft.reference_example)
    sanitize_and_reconcile_receipt(draft.reference_example, decoded_qrs, warnings)
    for note in reversed(resilience_notes):
        warnings.insert(0, note)
    logger.info("Layout/Perfil gerado via Gemini (%s) em %dms: '%s'", model_to_use, duration_ms, draft.name)
    return draft, duration_ms, warnings


PROFILE_REFINER_SYSTEM = """Você é um arquiteto de layouts para impressoras térmicas (80mm / 58mm) atuando em modo de REFINAMENTO ITERATIVO (conversa contínua).

O usuário já possui um rascunho de perfil (`name`, `description`, `instructions` e `reference_example`) e está pedindo ajustes pontuais.

REGRAS OBRIGATÓRIAS:
1. PRESERVE TUDO que o usuário NÃO pediu para mudar no rascunho atual (título, ordem de campos, seções, totais, rodapé e instruções anteriores).
2. APLIQUE com precisão a nova solicitação do usuário considerando o histórico da conversa e o documento original anexo (se o usuário pedir para trazer de volta algum campo do PDF original, leia-o diretamente do documento anexo com 100% de fidelidade).
3. MANTENHA SINCRONIA TOTAL: atualize TANTO o texto das `instructions` reutilizáveis quanto o `reference_example` para refletir o ajuste pedido (assim futuras impressões desse perfil também obedecerão a mudança).
4. NUNCA escreva nomes técnicos de variáveis JSON (como metadata, sections, items, lines, totals, highlight=true, footer_lines, qr_code, unit_price, total_price) nos textos do cupom nem nas instruções.
5. Para produtos/serviços, mantenha código (quando houver), descrição, quantidade, preço unitário e valor total sempre limpos (sem aspas curvas nem quebras de linha dentro de valores).
6. Para QR Code, use APENAS o texto real fornecido em "QR CODES DECODIFICADOS DO DOCUMENTO" (nunca invente ou trunque com "...").
7. Em `reference_example.ai_notes`, escreva uma frase curta em Português resumindo exatamente o ajuste que você acabou de aplicar."""


def refine_profile_draft(
    current_draft: GeneratedProfileDraft,
    feedback: str,
    history: list[dict[str, str]],
    cfg: AppConfig,
    raw_bytes: Optional[bytes] = None,
    mime_type: Optional[str] = None,
) -> tuple[GeneratedProfileDraft, int, list[str]]:
    """Refina iterativamente um rascunho de perfil mantendo memoria da conversa e contexto atual."""
    if not cfg.gemini_api_key.strip():
        raise ValueError(
            "Chave da API do Gemini não configurada. Acesse 'Configurações' e informe sua Gemini API Key."
        )
    if not feedback or not feedback.strip():
        raise ValueError("Descreva qual melhoria ou ajuste você deseja aplicar ao layout.")

    started = time.perf_counter()
    decoded_qrs = extract_qr_codes(raw_bytes, mime_type) if (raw_bytes and mime_type) else []
    client = genai.Client(api_key=cfg.gemini_api_key.strip())

    history_lines: list[str] = []
    for entry in (history or [])[-12:]:
        role = "Usuário" if entry.get("role") == "user" else "IA"
        txt = (entry.get("text") or "").strip()
        if txt:
            history_lines.append(f"- {role}: {txt}")
    history_block = (
        "HISTÓRICO DA CONVERSA ANTERIOR:\n" + "\n".join(history_lines) + "\n\n"
        if history_lines
        else ""
    )

    current_json = current_draft.model_dump_json(indent=2)
    prompt = (
        f"LARGURA DA BOBINA TÉRMICA: {cfg.paper_width_mm}mm ({cfg.chars_per_line} caracteres por linha)\n\n"
        f"{history_block}"
        f"RASCUNHO ATUAL DO PERFIL E MOLDE (JSON):\n{current_json}\n"
        f"{_format_decoded_qr_block(decoded_qrs)}\n\n"
        f"NOVA SOLICITAÇÃO DE AJUSTE DO USUÁRIO:\n{feedback.strip()}\n\n"
        "Aplique exatamente este ajuste mantendo o restante do rascunho intacto e retorne o perfil completo atualizado."
    )

    contents: list[object] = [prompt]
    if raw_bytes and mime_type:
        if mime_type == "text/plain":
            try:
                decoded_text = raw_bytes.decode("utf-8")
            except UnicodeDecodeError:
                decoded_text = raw_bytes.decode("latin-1", errors="replace")
            contents.append(f"CONTEÚDO DO DOCUMENTO ORIGINAL:\n\n{decoded_text}")
        elif mime_type in ("application/pdf", "image/png", "image/jpeg", "image/webp"):
            contents.append(types.Part.from_bytes(data=raw_bytes, mime_type=mime_type))

    model_to_use = cfg.gemini_model.strip() or DEFAULT_GEMINI_MODEL
    gen_config = types.GenerateContentConfig(
        system_instruction=PROFILE_REFINER_SYSTEM,
        response_mime_type="application/json",
        response_schema=GeneratedProfileDraft,
        temperature=0.05,
    )
    response, model_to_use, resilience_notes = _call_gemini_with_resilience(
        client=client,
        model_to_use=model_to_use,
        api_key=cfg.gemini_api_key,
        contents=contents,
        gen_config=gen_config,
    )

    duration_ms = int((time.perf_counter() - started) * 1000)

    if response.parsed is not None and isinstance(response.parsed, GeneratedProfileDraft):
        refined = response.parsed
    elif response.text:
        refined = GeneratedProfileDraft.model_validate_json(response.text)
    else:
        raise RuntimeError("O Gemini retornou uma resposta vazia ao refinar o layout.")

    warnings = validate_receipt_numbers(refined.reference_example)
    sanitize_and_reconcile_receipt(refined.reference_example, decoded_qrs, warnings)
    for note in reversed(resilience_notes):
        warnings.insert(0, note)
    logger.info("Layout/Perfil refinado via Gemini (%s) em %dms: '%s'", model_to_use, duration_ms, refined.name)
    return refined, duration_ms, warnings
