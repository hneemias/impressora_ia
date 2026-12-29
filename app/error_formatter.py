from __future__ import annotations

import re
from dataclasses import dataclass
from typing import Union

_API_KEY_PARAM_RE = re.compile(r"([?&]key=)[^&\s\"']+", re.IGNORECASE)
_AI_KEY_RAW_RE = re.compile(r"\bAIza[0-9A-Za-z_\-]{20,}\b")


def sanitize_technical_detail(raw: str) -> str:
    """Remove eventuais chaves de API de mensagens tecnicas antes de exibir/salvar."""
    text = (raw or "").strip()
    if not text:
        return ""
    text = _API_KEY_PARAM_RE.sub(r"\1***", text)
    text = _AI_KEY_RAW_RE.sub("AIza***", text)
    if len(text) > 1200:
        text = text[:1200] + "..."
    return text


@dataclass
class FriendlyError:
    code: str
    title: str
    message: str
    hint: str
    technical: str
    retryable: bool = False
    is_rate_limit: bool = False

    def to_dict(self) -> dict[str, str]:
        return {
            "detail": self.message,
            "error_code": self.code,
            "error_title": self.title,
            "error_hint": self.hint,
            "error_technical": self.technical,
        }


def classify_error(
    exc: Union[Exception, str],
    context: str = "gemini",
    printer_name: str = "",
) -> FriendlyError:
    """Traduz excecoes tecnicas do Gemini, rede ou impressora para mensagens contextuais amigaveis."""
    raw = str(exc) if exc is not None else ""
    exc_type = type(exc).__name__ if isinstance(exc, Exception) else ""
    tech = sanitize_technical_detail(f"{exc_type}: {raw}" if exc_type and exc_type not in raw else raw)
    low = f"{exc_type} {raw}".lower()

    if context == "printer":
        return _classify_printer_error(raw, low, tech, printer_name)

    return _classify_gemini_error(raw, low, tech)


def _classify_printer_error(raw: str, low: str, tech: str, printer_name: str) -> FriendlyError:
    target = f"'{printer_name}'" if printer_name else "selecionada"

    if any(m in low for m in ("selecione uma impressora", "nenhuma impressora", "not configured")):
        return FriendlyError(
            code="PRINTER_NOT_SELECTED",
            title="Impressora térmica não selecionada",
            message="Nenhuma impressora térmica real está configurada para receber o cupom.",
            hint="Acesse Configurações, selecione sua impressora térmica e clique em Salvar.",
            technical=tech,
        )

    if any(m in low for m in ("1801", "invalid printer", "nome da impressora", "não encontrada", "openprinter")):
        return FriendlyError(
            code="PRINTER_NOT_FOUND",
            title="Impressora não encontrada",
            message=f"Não foi possível abrir a impressora {target} no Windows.",
            hint="Verifique se a impressora está ligada, instalada/compartilhada na rede e selecionada corretamente em Configurações.",
            technical=tech,
        )

    if any(m in low for m in ("access is denied", "acesso negado", "error 5", "permission", "logon failure")):
        return FriendlyError(
            code="PRINTER_ACCESS_DENIED",
            title="Sem permissão na impressora",
            message=f"O Windows negou acesso para imprimir em {target}.",
            hint="Se for uma impressora de rede, abra o compartilhamento no Windows Explorer e confirme as credenciais.",
            technical=tech,
        )

    if any(m in low for m in ("writeprinter", "startdocprinter", "startpageprinter", "spooler", "offline", "1722", "rpc")):
        return FriendlyError(
            code="PRINTER_COMM_ERROR",
            title="Erro de comunicação com a impressora",
            message=f"A impressora {target} não respondeu ou recusou os dados de impressão.",
            hint="Confira se o cabo USB/rede está firme, se há papel na bobina e se o serviço Spooler de Impressão do Windows está ativo.",
            technical=tech,
        )

    return FriendlyError(
        code="PRINTER_ERROR",
        title="Falha ao enviar para a impressora",
        message=f"Não foi possível concluir a impressão em {target}.",
        hint="Verifique se a impressora está pronta e clique em Tentar Novamente.",
        technical=tech,
    )


def _classify_gemini_error(raw: str, low: str, tech: str) -> FriendlyError:
    # 1. Chave ausente
    if any(
        m in low
        for m in (
            "chave da api do gemini não configurada",
            "informe uma gemini api key",
            "informe uma chave de api",
            "api key not configured",
        )
    ):
        return FriendlyError(
            code="API_KEY_MISSING",
            title="Chave do Gemini não configurada",
            message="Você ainda não informou sua Gemini API Key.",
            hint="Acesse Configurações, cole sua chave gratuita do Google AI Studio e clique em Salvar.",
            technical=tech,
        )

    # 2. Formato de arquivo nao suportado / PostScript
    if any(m in low for m in ("postscript", "formato de arquivo não suportado", "formato não suportado")):
        return FriendlyError(
            code="UNSUPPORTED_FORMAT",
            title="Formato de documento incompatível",
            message=raw.strip() or "O formato do arquivo recebido não é suportado pela IA.",
            hint="Envie arquivos PDF, imagem (PNG/JPG/WebP) ou TXT. Se veio do ERP, reinstale a Impressora Virtual em Configurações.",
            technical=tech,
        )

    # 3. Chave invalida / bloqueada / sem permissao
    if any(
        m in low
        for m in (
            "api_key_invalid",
            "api key not valid",
            "invalid api key",
            "api key expired",
            "reported as leaked",
            "permission_denied",
            "unauthenticated",
            "status 401",
            "status 403",
            "401 ",
            "403 ",
            "(401)",
            "(403)",
        )
    ):
        return FriendlyError(
            code="API_KEY_INVALID",
            title="Chave do Gemini inválida ou bloqueada",
            message="O Google Gemini recusou a chave de API configurada.",
            hint="Confira em Configurações se a chave foi colada inteira (sem espaços) ou gere uma nova chave no Google AI Studio.",
            technical=tech,
        )

    # 4. Limite 429 / cota esgotada
    is_429 = any(
        m in low
        for m in (
            "429",
            "resource_exhausted",
            "too many requests",
            "rate limit",
            "quota",
        )
    )
    if is_429:
        is_hard_quota = (
            any(
                m in low
                for m in (
                    "limit: 0",
                    "billing",
                    "per day",
                    "daily",
                    "requests per day",
                    "exceeded your current quota",
                )
            )
            and not any(m in low for m in ("per minute", "rpm", "retry in"))
        )
        if is_hard_quota:
            return FriendlyError(
                code="GEMINI_QUOTA_EXCEEDED",
                title="Cota do Gemini esgotada",
                message="Sua chave atingiu o limite diário ou de uso do plano atual no Google Gemini.",
                hint="Aguarde a renovação da cota, troque para 'gemini-flash-lite-latest' em Configurações ou verifique o faturamento no Google AI Studio.",
                technical=tech,
                retryable=False,
                is_rate_limit=True,
            )
        return FriendlyError(
            code="GEMINI_RATE_LIMIT",
            title="Limite de requisições atingido (429)",
            message="Muitas requisições foram enviadas em sequência para o Google Gemini.",
            hint="Aguarde alguns segundos e clique em Tentar Novamente. Se acontece com frequência, teste o modelo 'gemini-flash-lite-latest' em Configurações.",
            technical=tech,
            retryable=True,
            is_rate_limit=True,
        )

    # 5. Timeout
    if any(
        m in low
        for m in (
            "timeout",
            "timed out",
            "deadline_exceeded",
            "deadline exceeded",
            "504",
            "gateway timeout",
        )
    ):
        return FriendlyError(
            code="GEMINI_TIMEOUT",
            title="Tempo limite excedido (Timeout)",
            message="O Google Gemini demorou mais do que o esperado para processar este documento.",
            hint="Verifique a estabilidade da internet e clique em Tentar Novamente. PDFs com muitas páginas podem levar mais tempo.",
            technical=tech,
            retryable=True,
        )

    # 6. Sobrecarga / erro temporario do servidor Google (500/502/503)
    if any(
        m in low
        for m in (
            "503",
            "502",
            "500",
            "service unavailable",
            "bad gateway",
            "overloaded",
            "high demand",
            "temporarily unavailable",
            "internal error",
            "status\": \"unavailable\"",
        )
    ):
        return FriendlyError(
            code="GEMINI_OVERLOADED",
            title="Servidor do Gemini temporariamente instável",
            message="Os servidores do Google Gemini estão sobrecarregados ou indisponíveis neste momento.",
            hint="Isso costuma se normalizar em poucos segundos. Clique em Tentar Novamente.",
            technical=tech,
            retryable=True,
        )

    # 7. Modelo indisponivel / descontinuado (404)
    if any(
        m in low
        for m in (
            "404",
            "not found",
            "deprecated",
            "discontinued",
            "retired",
            "is not supported for generatecontent",
            "no longer available",
            "invalid model",
        )
    ):
        return FriendlyError(
            code="GEMINI_MODEL_UNAVAILABLE",
            title="Modelo de IA indisponível",
            message="O modelo configurado não está mais disponível para a sua chave do Gemini.",
            hint="Acesse Configurações, clique em 'Atualizar Lista' e selecione 'gemini-flash-latest'.",
            technical=tech,
        )

    # 8. Erro SSL / TLS / Certificado (muito comum em Windows 7 ou horario errado)
    if any(
        m in low
        for m in (
            "ssl",
            "tls",
            "certificate",
            "handshake",
            "securechannel",
            "trustfailure",
        )
    ):
        return FriendlyError(
            code="NETWORK_TLS_ERROR",
            title="Erro de conexão segura (SSL/TLS)",
            message="Não foi possível estabelecer uma conexão HTTPS segura com a API do Google.",
            hint="Confira a data e hora do relógio do Windows, bloqueios de antivírus/proxy ou atualizações de TLS 1.2 (Windows 7).",
            technical=tech,
        )

    # 9. Sem internet / DNS / Rede
    if any(
        m in low
        for m in (
            "sem conexão",
            "connecterror",
            "connectionerror",
            "getaddrinfo",
            "nameresolution",
            "failed to resolve",
            "connection refused",
            "connection reset",
            "connection aborted",
            "network is unreachable",
            "remotehost",
            "proxyerror",
            "no such host",
        )
    ):
        return FriendlyError(
            code="NETWORK_OFFLINE",
            title="Sem conexão com a internet",
            message="O computador parece estar sem internet. A Impressora IA precisa de conexão para enviar documentos ao Google Gemini.",
            hint="Verifique o Wi-Fi/cabo de rede e clique em Tentar Novamente. Se o erro persistir, confira se o firewall permite acesso a generativelanguage.googleapis.com.",
            technical=tech,
            retryable=True,
        )

    # 10. Resposta vazia / bloqueada por seguranca / JSON invalido
    if any(
        m in low
        for m in (
            "resposta vazia",
            "safety",
            "recitation",
            "blocked",
            "validationerror",
            "jsondecodeerror",
            "invalid json",
            "expecting value",
        )
    ):
        return FriendlyError(
            code="GEMINI_INVALID_RESPONSE",
            title="Resposta incompleta da IA",
            message="O Gemini não conseguiu montar a estrutura do cupom para este arquivo.",
            hint="Clique em Tentar Novamente. Se o documento for uma imagem borrada ou vazia, envie um arquivo mais nítido.",
            technical=tech,
        )

    # 11. Erro generico
    return FriendlyError(
        code="GEMINI_ERROR",
        title="Erro ao processar com a IA",
        message="Ocorreu um erro inesperado ao comunicar com o Google Gemini.",
        hint="Clique em Tentar Novamente ou abra os detalhes técnicos para ver a mensagem original.",
        technical=tech,
    )
