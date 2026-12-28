from __future__ import annotations

from datetime import datetime
from typing import Literal, Optional
from pydantic import BaseModel, Field


class KeyValueField(BaseModel):
    label: str = Field(description="Nome do campo (ex: Cliente, Data, Pedido)")
    value: str = Field(description="Valor do campo")


class ReceiptItem(BaseModel):
    code: Optional[str] = Field(default=None, description="Codigo/referencia do produto ou servico, se existir no documento")
    description: str = Field(description="Descricao do item ou produto/servico")
    quantity: Optional[str] = Field(default=None, description="Quantidade formatada (ex: 2, 1,5kg)")
    unit_price: Optional[str] = Field(default=None, description="Preco unitario formatado (ex: 15,00)")
    total_price: Optional[str] = Field(default=None, description="Subtotal do item formatado (ex: 30,00)")
    details: Optional[str] = Field(default=None, description="Detalhes extras opcionais do item")


class TextLine(BaseModel):
    text: str = Field(description="Conteudo da linha")
    align: Literal["left", "center", "right"] = Field(default="left")
    bold: bool = Field(default=False)
    size: Literal["normal", "double_height", "double"] = Field(default="normal")


class ReceiptSection(BaseModel):
    heading: Optional[str] = Field(default=None, description="Titulo opcional da secao")
    items: list[ReceiptItem] = Field(default_factory=list, description="Lista de itens tabulares, se houver")
    lines: list[TextLine] = Field(default_factory=list, description="Linhas de texto livre da secao")


class TotalRow(BaseModel):
    label: str = Field(description="Rotulo do total (ex: Subtotal, Desconto, TOTAL)")
    value: str = Field(description="Valor formatado (ex: R$ 150,00)")
    highlight: bool = Field(default=False, description="Destacar em negrito/tamanho maior")


class ReceiptDocument(BaseModel):
    """Estrutura padronizada gerada pela IA para renderizacao em impressora termica."""

    document_type: str = Field(default="Documento", description="Tipo do documento identificado")
    title: str = Field(description="Titulo principal exibido no topo do cupom")
    subtitle: Optional[str] = Field(default=None, description="Subtitulo opcional (ex: Empresa, CNPJ, Endereco)")
    metadata: list[KeyValueField] = Field(default_factory=list, description="Campos de cabecalho chave-valor")
    sections: list[ReceiptSection] = Field(default_factory=list, description="Blocos principais do conteudo")
    totals: list[TotalRow] = Field(default_factory=list, description="Linhas de totais/resumo financeiro")
    footer_lines: list[str] = Field(default_factory=list, description="Linhas de rodape e observacoes finais")
    qr_code: Optional[str] = Field(
        default=None,
        description="Conteudo para QR Code (somente se existir no documento original ou for solicitado)",
    )
    ai_notes: str = Field(
        default="",
        description="Resumo breve das adaptacoes feitas pela IA ou avisos sobre dados ilegiveis",
    )


class PromptProfile(BaseModel):
    id: str
    name: str
    description: str
    instructions: str
    reference_example: Optional[ReceiptDocument] = Field(
        default=None,
        description="Exemplo aprovado (few-shot) usado para travar estrutura, titulos e ordem de campos",
    )
    reference_source_job_id: Optional[str] = Field(
        default=None,
        description="ID do job original de onde este layout padrao foi fixado",
    )


class GeneratedProfileDraft(BaseModel):
    """Rascunho completo de perfil + molde de referencia criado automaticamente pelo Gemini."""

    name: str = Field(description="Nome curto e claro do perfil (ex: Recibo de Dízimo - Igreja)")
    description: str = Field(description="Descricao objetiva de 1 frase explicando quando usar este perfil")
    instructions: str = Field(
        description="Instrucoes reutilizaveis em topicos para padronizar futuros documentos deste mesmo tipo"
    )
    reference_example: ReceiptDocument = Field(
        description="Cupom termico estruturado e padronizado extraido do documento modelo enviado"
    )


class AppConfig(BaseModel):
    gemini_api_key: str = ""
    gemini_model: str = "gemini-flash-latest"
    virtual_printer_name: str = "Impressora IA"
    target_printer: str = ""
    listen_host: str = "127.0.0.1"
    listen_port: int = 9100
    web_port: int = 8765
    paper_width_mm: Literal[58, 80] = 80
    chars_per_line: int = 48
    encoding: Literal["cp860", "cp850", "cp1252", "ascii_clean"] = "cp860"
    auto_cut: bool = True
    feed_lines: int = 4
    auto_print: bool = False
    open_cash_drawer: bool = False
    tray_notifications: bool = True
    active_profile_id: str = "cupom_padrao"
    profiles: list[PromptProfile] = Field(default_factory=list)


JobStatus = Literal[
    "received",
    "processing",
    "awaiting_approval",
    "printing",
    "printed",
    "error",
]


class PrintJob(BaseModel):
    id: str
    created_at: datetime
    updated_at: datetime
    source: Literal["virtual_printer", "manual_upload", "test"] = "virtual_printer"
    original_filename: str
    mime_type: str
    raw_size_bytes: int
    status: JobStatus = "received"
    profile_id: str = "cupom_padrao"
    profile_name: str = ""
    target_printer: str = ""
    model_used: str = ""
    duration_ms: Optional[int] = None
    receipt: Optional[ReceiptDocument] = None
    preview_text: str = ""
    warnings: list[str] = Field(default_factory=list)
    error_code: Optional[str] = None
    error_title: Optional[str] = None
    error_message: Optional[str] = None
    error_hint: Optional[str] = None
    error_technical: Optional[str] = None
    printed_at: Optional[datetime] = None
