from __future__ import annotations

import asyncio
import logging
from datetime import datetime
from typing import Awaitable, Callable, Optional

logger = logging.getLogger(__name__)

JobCallback = Callable[[bytes, str, str], Awaitable[None]]


def detect_payload_format(raw_bytes: bytes) -> tuple[bytes, str, str]:
    """Detecta o formato dos bytes enviados pelo spooler e limpa eventuais cabecalhos PJL."""
    # Alguns drivers enviam comandos PJL antes do PDF/PostScript
    pdf_idx = raw_bytes.find(b"%PDF-")
    if pdf_idx != -1 and pdf_idx < 4096:
        cleaned = raw_bytes[pdf_idx:]
        eof_idx = cleaned.rfind(b"%%EOF")
        if eof_idx != -1:
            cleaned = cleaned[: eof_idx + 5] + b"\n"
        return cleaned, "application/pdf", ".pdf"

    if raw_bytes.startswith(b"\x89PNG\r\n\x1a\n"):
        return raw_bytes, "image/png", ".png"

    if raw_bytes.startswith(b"\xff\xd8\xff"):
        return raw_bytes, "image/jpeg", ".jpg"

    ps_idx = raw_bytes.find(b"%!PS")
    if ps_idx != -1 and ps_idx < 4096:
        return raw_bytes[ps_idx:], "application/postscript", ".ps"

    return raw_bytes, "text/plain", ".txt"


class VirtualPrinterSpoolerServer:
    """Servidor TCP RAW (porta 9100) que recebe impressoes da impressora virtual do Windows."""

    def __init__(self, host: str, port: int, on_job_received: JobCallback) -> None:
        self.host = host
        self.port = port
        self.on_job_received = on_job_received
        self._server: Optional[asyncio.AbstractServer] = None
        self.is_running: bool = False
        self.last_error: Optional[str] = None

    async def start(self, retries: int = 8, delay_seconds: float = 0.8) -> None:
        last_exc: Optional[Exception] = None
        for attempt in range(1, retries + 1):
            try:
                self._server = await asyncio.start_server(
                    self._handle_client,
                    host=self.host,
                    port=self.port,
                    reuse_address=True,
                )
                self.is_running = True
                self.last_error = None
                logger.info("Spooler TCP escutando em %s:%d", self.host, self.port)
                return
            except OSError as exc:
                last_exc = exc
                logger.warning(
                    "Tentativa %d/%d de abrir spooler TCP em %s:%d falhou: %s",
                    attempt,
                    retries,
                    self.host,
                    self.port,
                    exc,
                )
                if attempt < retries:
                    await asyncio.sleep(delay_seconds)

        self.is_running = False
        self.last_error = str(last_exc) if last_exc else "Erro desconhecido"
        logger.error("Nao foi possivel iniciar o spooler TCP em %s:%d: %s", self.host, self.port, self.last_error)

    async def stop(self) -> None:
        if self._server is not None:
            self._server.close()
            await self._server.wait_closed()
            self._server = None
        self.is_running = False

    async def _handle_client(self, reader: asyncio.StreamReader, writer: asyncio.StreamWriter) -> None:
        peer = writer.get_extra_info("peername")
        chunks: list[bytes] = []
        total_bytes = 0

        try:
            while True:
                # Se ja recebemos dados, usamos timeout curto para nao travar se o spooler demorar a fechar
                timeout = 2.0 if total_bytes > 0 else 10.0
                try:
                    data = await asyncio.wait_for(reader.read(65536), timeout=timeout)
                except asyncio.TimeoutError:
                    break

                if not data:
                    break

                chunks.append(data)
                total_bytes += len(data)
        except Exception as exc:
            logger.warning("Erro lendo stream TCP de %s: %s", peer, exc)
        finally:
            try:
                writer.close()
                await writer.wait_closed()
            except Exception:
                pass

        if total_bytes == 0:
            # Sonda vazia do Windows Standard TCP/IP Port Monitor
            return

        raw_payload = b"".join(chunks)
        cleaned_payload, mime_type, ext = detect_payload_format(raw_payload)
        timestamp = datetime.now().strftime("%Y%m%d_%H%M%S")
        filename = f"impressao_{timestamp}{ext}"

        logger.info(
            "Recebido job de impressao via TCP (%d bytes, %s) de %s",
            len(cleaned_payload),
            mime_type,
            peer,
        )

        # Dispara processamento em background para liberar o socket imediatamente
        asyncio.create_task(self.on_job_received(cleaned_payload, mime_type, filename))
