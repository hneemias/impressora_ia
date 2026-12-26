from __future__ import annotations

import textwrap
import unicodedata
from datetime import datetime
from typing import Literal

from app.schemas import AppConfig, KeyValueField, ReceiptDocument, ReceiptItem, ReceiptSection, TextLine, TotalRow

# Comandos padrao ESC/POS
ESC = b"\x1b"
GS = b"\x1d"
CMD_INIT = ESC + b"@"
CMD_ALIGN_LEFT = ESC + b"a\x00"
CMD_ALIGN_CENTER = ESC + b"a\x01"
CMD_ALIGN_RIGHT = ESC + b"a\x02"
CMD_BOLD_ON = ESC + b"E\x01"
CMD_BOLD_OFF = ESC + b"E\x00"
CMD_SIZE_NORMAL = GS + b"!\x00"
CMD_SIZE_DOUBLE_H = GS + b"!\x01"
CMD_SIZE_DOUBLE = GS + b"!\x11"
CMD_CUT_PARTIAL = GS + b"V\x42\x00"
CMD_CASH_DRAWER = ESC + b"p\x00\x19\xfa"

CODEPAGE_COMMANDS: dict[str, bytes] = {
    "cp860": ESC + b"t\x03",   # Portugues (padrao Tanca / Elgin / Epson / Bematech)
    "cp850": ESC + b"t\x02",   # Multilingual Latin 1
    "cp1252": ESC + b"t\x10",  # Windows-1252
    "ascii_clean": b"",
}


def strip_accents(text: str) -> str:
    normalized = unicodedata.normalize("NFKD", text)
    return "".join(ch for ch in normalized if not unicodedata.combining(ch))


def sanitize_text(text: str, encoding: str) -> str:
    """Normaliza caracteres especiais que impressoras termicas nao suportam (ex: travessao, aspas curvas)."""
    replacements = {
        "\u2013": "-",
        "\u2014": "-",
        "\u2018": "'",
        "\u2019": "'",
        "\u201c": '"',
        "\u201d": '"',
        "\u2022": "*",
        "\u00a0": " ",
    }
    for src, dst in replacements.items():
        text = text.replace(src, dst)
    if encoding == "ascii_clean":
        return strip_accents(text)
    return text


def encode_thermal(text: str, encoding: str) -> bytes:
    cleaned = sanitize_text(text, encoding)
    if encoding == "ascii_clean":
        return cleaned.encode("ascii", errors="replace")
    try:
        return cleaned.encode(encoding, errors="replace")
    except LookupError:
        return strip_accents(cleaned).encode("ascii", errors="replace")


def _wrap_text(text: str, width: int) -> list[str]:
    if width <= 4:
        return [text]
    lines: list[str] = []
    for paragraph in text.splitlines() or [""]:
        if not paragraph.strip():
            lines.append("")
            continue
        wrapped = textwrap.wrap(
            paragraph,
            width=width,
            break_long_words=True,
            break_on_hyphens=False,
        )
        lines.extend(wrapped or [""])
    return lines


def _format_lr_line(left: str, right: str, width: int) -> list[str]:
    """Alinha um rotulo a esquerda e um valor a direita em `width` colunas."""
    left = left.strip()
    right = right.strip()
    if not right:
        return _wrap_text(left, width)
    if not left:
        return [right.rjust(width)]

    gap = width - len(left) - len(right)
    if gap >= 1:
        return [f"{left}{' ' * gap}{right}"]

    # Se nao couber em 1 linha, quebra a esquerda e coloca o valor alinhado a direita na ultima linha
    wrapped_left = _wrap_text(left, width)
    last = wrapped_left[-1]
    if len(last) + 1 + len(right) <= width:
        wrapped_left[-1] = f"{last}{' ' * (width - len(last) - len(right))}{right}"
    else:
        wrapped_left.append(right.rjust(width))
    return wrapped_left


def _align_preview(line: str, width: int, align: Literal["left", "center", "right"]) -> str:
    if align == "center":
        return line.center(width)
    if align == "right":
        return line.rjust(width)
    return line


def _build_escpos_qr(data: str) -> bytes:
    """Gera comandos nativos ESC/POS GS ( k para impressao de QR Code (Model 2)."""
    payload = data.encode("utf-8", errors="ignore")
    if not payload:
        return b""
    store_len = len(payload) + 3
    pl = store_len & 0xFF
    ph = (store_len >> 8) & 0xFF

    parts = [
        CMD_ALIGN_CENTER,
        # Seleciona Model 2
        GS + b"(k\x04\x00\x31\x41\x32\x00",
        # Tamanho do modulo (6 = bom equilibrio em 80mm/58mm)
        GS + b"(k\x03\x00\x31\x43\x06",
        # Nivel de correcao de erro M (49)
        GS + b"(k\x03\x00\x31\x45\x31",
        # Armazena dados
        GS + b"(k" + bytes([pl, ph]) + b"\x31\x50\x30" + payload,
        # Imprime QR Code
        GS + b"(k\x03\x00\x31\x51\x30",
        b"\n",
        CMD_ALIGN_LEFT,
    ]
    return b"".join(parts)


def render_preview_text(receipt: ReceiptDocument, chars_per_line: int = 48) -> str:
    """Renderiza uma pre-visualizacao fiel em texto monoespacado para o papel termico."""
    width = max(24, min(64, int(chars_per_line)))
    sep_double = "=" * width
    sep_single = "-" * width
    out: list[str] = []

    # Cabecalho
    for line in _wrap_text(receipt.title.upper(), width):
        out.append(_align_preview(line, width, "center"))
    if receipt.subtitle:
        for line in _wrap_text(receipt.subtitle, width):
            out.append(_align_preview(line, width, "center"))
    out.append(sep_double)

    # Metadados
    if receipt.metadata:
        for field in receipt.metadata:
            out.extend(_format_lr_line(f"{field.label}:", field.value, width))
        out.append(sep_single)

    # Secoes
    for idx, section in enumerate(receipt.sections):
        if section.heading:
            for line in _wrap_text(section.heading.upper(), width):
                out.append(_align_preview(line, width, "center"))
            out.append(sep_single)

        if section.items:
            header_left = "ITEM / DESCRICAO"
            header_right = "VALOR"
            out.extend(_format_lr_line(header_left, header_right, width))
            out.append(sep_single)
            for item_idx, item in enumerate(section.items, start=1):
                desc = f"{item_idx:02d} {item.description}"
                if item.quantity or item.unit_price:
                    out.extend(_wrap_text(desc, width))
                    qty_part = f"   {item.quantity or '1'} x {item.unit_price or ''}".rstrip(" x")
                    out.extend(_format_lr_line(qty_part, item.total_price or "", width))
                else:
                    out.extend(_format_lr_line(desc, item.total_price or "", width))
                if item.details:
                    for det_line in _wrap_text(f"   ({item.details})", width):
                        out.append(det_line)

        if section.lines:
            for line_obj in section.lines:
                for wrapped in _wrap_text(line_obj.text, width):
                    out.append(_align_preview(wrapped, width, line_obj.align))

        if idx < len(receipt.sections) - 1 or receipt.totals or receipt.footer_lines:
            out.append(sep_single)

    # Totais
    if receipt.totals:
        for row in receipt.totals:
            label = row.label.upper() if row.highlight else row.label
            formatted = _format_lr_line(label, row.value, width)
            if row.highlight:
                out.append(sep_double)
                out.extend(formatted)
                out.append(sep_double)
            else:
                out.extend(formatted)

    # QR Code
    if receipt.qr_code:
        out.append("")
        out.append(_align_preview("[ QR CODE ]", width, "center"))
        short_qr = receipt.qr_code if len(receipt.qr_code) <= width else receipt.qr_code[: width - 3] + "..."
        out.append(_align_preview(short_qr, width, "center"))

    # Rodape
    if receipt.footer_lines:
        out.append("")
        for footer_line in receipt.footer_lines:
            for wrapped in _wrap_text(footer_line, width):
                out.append(_align_preview(wrapped, width, "center"))

    return "\n".join(out)


def render_escpos(receipt: ReceiptDocument, cfg: AppConfig) -> bytes:
    """Converte um ReceiptDocument em stream binario ESC/POS pronto para impressora termica."""
    width = max(24, min(64, int(cfg.chars_per_line)))
    encoding = cfg.encoding
    sep_double = ("=" * width) + "\n"
    sep_single = ("-" * width) + "\n"

    buf = bytearray()
    buf.extend(CMD_INIT)
    buf.extend(CODEPAGE_COMMANDS.get(encoding, b""))

    def write_line(
        text: str,
        align: Literal["left", "center", "right"] = "left",
        bold: bool = False,
        size: Literal["normal", "double_height", "double"] = "normal",
    ) -> None:
        effective_width = max(12, width // 2) if size == "double" else width
        if align == "center":
            buf.extend(CMD_ALIGN_CENTER)
        elif align == "right":
            buf.extend(CMD_ALIGN_RIGHT)
        else:
            buf.extend(CMD_ALIGN_LEFT)

        if bold:
            buf.extend(CMD_BOLD_ON)
        if size == "double":
            buf.extend(CMD_SIZE_DOUBLE)
        elif size == "double_height":
            buf.extend(CMD_SIZE_DOUBLE_H)

        for wrapped in _wrap_text(text, effective_width):
            buf.extend(encode_thermal(wrapped, encoding))
            buf.extend(b"\n")

        if size != "normal":
            buf.extend(CMD_SIZE_NORMAL)
        if bold:
            buf.extend(CMD_BOLD_OFF)
        if align != "left":
            buf.extend(CMD_ALIGN_LEFT)

    # Cabecalho
    write_line(receipt.title.upper(), align="center", bold=True, size="double_height")
    if receipt.subtitle:
        write_line(receipt.subtitle, align="center", bold=False, size="normal")
    buf.extend(encode_thermal(sep_double, encoding))

    # Metadados
    if receipt.metadata:
        for field in receipt.metadata:
            for row in _format_lr_line(f"{field.label}:", field.value, width):
                buf.extend(encode_thermal(row + "\n", encoding))
        buf.extend(encode_thermal(sep_single, encoding))

    # Secoes
    for idx, section in enumerate(receipt.sections):
        if section.heading:
            write_line(section.heading.upper(), align="center", bold=True, size="normal")
            buf.extend(encode_thermal(sep_single, encoding))

        if section.items:
            buf.extend(CMD_BOLD_ON)
            for row in _format_lr_line("ITEM / DESCRICAO", "VALOR", width):
                buf.extend(encode_thermal(row + "\n", encoding))
            buf.extend(CMD_BOLD_OFF)
            buf.extend(encode_thermal(sep_single, encoding))

            for item_idx, item in enumerate(section.items, start=1):
                desc = f"{item_idx:02d} {item.description}"
                if item.quantity or item.unit_price:
                    for row in _wrap_text(desc, width):
                        buf.extend(encode_thermal(row + "\n", encoding))
                    qty_part = f"   {item.quantity or '1'} x {item.unit_price or ''}".rstrip(" x")
                    for row in _format_lr_line(qty_part, item.total_price or "", width):
                        buf.extend(encode_thermal(row + "\n", encoding))
                else:
                    for row in _format_lr_line(desc, item.total_price or "", width):
                        buf.extend(encode_thermal(row + "\n", encoding))
                if item.details:
                    for det_line in _wrap_text(f"   ({item.details})", width):
                        buf.extend(encode_thermal(det_line + "\n", encoding))

        if section.lines:
            for line_obj in section.lines:
                write_line(
                    line_obj.text,
                    align=line_obj.align,
                    bold=line_obj.bold,
                    size=line_obj.size,
                )

        if idx < len(receipt.sections) - 1 or receipt.totals or receipt.footer_lines:
            buf.extend(encode_thermal(sep_single, encoding))

    # Totais
    if receipt.totals:
        for row in receipt.totals:
            if row.highlight:
                buf.extend(encode_thermal(sep_double, encoding))
                buf.extend(CMD_BOLD_ON)
                buf.extend(CMD_SIZE_DOUBLE_H)
                for line in _format_lr_line(row.label.upper(), row.value, width):
                    buf.extend(encode_thermal(line + "\n", encoding))
                buf.extend(CMD_SIZE_NORMAL)
                buf.extend(CMD_BOLD_OFF)
                buf.extend(encode_thermal(sep_double, encoding))
            else:
                for line in _format_lr_line(row.label, row.value, width):
                    buf.extend(encode_thermal(line + "\n", encoding))

    # QR Code
    if receipt.qr_code:
        buf.extend(b"\n")
        buf.extend(_build_escpos_qr(receipt.qr_code))

    # Rodape
    if receipt.footer_lines:
        buf.extend(b"\n")
        for footer_line in receipt.footer_lines:
            write_line(footer_line, align="center", bold=False, size="normal")

    # Avanco + corte + gaveta
    buf.extend(b"\n" * max(1, int(cfg.feed_lines)))
    if cfg.auto_cut:
        buf.extend(CMD_CUT_PARTIAL)
    if cfg.open_cash_drawer:
        buf.extend(CMD_CASH_DRAWER)

    return bytes(buf)


def build_test_receipt(printer_name: str, paper_width_mm: int, chars_per_line: int) -> ReceiptDocument:
    """Cria um cupom de teste para validar acentuacao, colunas e corte na impressora termica."""
    now_str = datetime.now().strftime("%d/%m/%Y %H:%M:%S")
    return ReceiptDocument(
        document_type="Teste de Impressao",
        title="IMPRESSORA IA - TESTE",
        subtitle=f"Papel {paper_width_mm}mm ({chars_per_line} colunas)",
        metadata=[
            KeyValueField(label="Data/Hora", value=now_str),
            KeyValueField(label="Destino", value=printer_name or "Nao selecionada"),
            KeyValueField(label="Status", value="Conexao ESC/POS OK"),
        ],
        sections=[
            ReceiptSection(
                heading="Teste de Itens e Alinhamento",
                items=[
                    ReceiptItem(description="Servico de Impressao IA", quantity="1", unit_price="0,00", total_price="0,00"),
                    ReceiptItem(description="Acentuacao: áéíóú ãõ çÇ", quantity="2", unit_price="10,00", total_price="20,00"),
                ],
                lines=[
                    TextLine(text="Linha alinhada a esquerda", align="left"),
                    TextLine(text="Linha centralizada em negrito", align="center", bold=True),
                    TextLine(text="Linha alinhada a direita", align="right"),
                ],
            )
        ],
        totals=[
            TotalRow(label="TOTAL TESTE", value="R$ 20,00", highlight=True),
        ],
        footer_lines=[
            "Se este cupom imprimiu nitido e cortou,",
            "sua impressora termica esta pronta!",
        ],
        ai_notes="Cupom de teste gerado localmente sem consumo de API.",
    )
