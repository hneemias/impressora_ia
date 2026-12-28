from __future__ import annotations

import asyncio
import json
import logging
import shutil
import uuid
from datetime import datetime
from pathlib import Path
from typing import Any, Callable, Literal, Optional

from app.ai_processor import process_document_with_gemini
from app.config import JOBS_DIR, ensure_directories, get_profile, load_config
from app.error_formatter import FriendlyError, classify_error
from app.printer_manager import send_raw_to_printer
from app.schemas import AppConfig, PrintJob
from app.thermal_renderer import render_escpos, render_preview_text

logger = logging.getLogger(__name__)


class JobManager:
    """Gerencia historico, processamento via Gemini e despacho para impressora real."""

    def __init__(self, on_job_error: Optional[Callable[[PrintJob], None]] = None) -> None:
        ensure_directories()
        self._jobs: dict[str, PrintJob] = {}
        self._subscribers: set[asyncio.Queue[dict[str, Any]]] = set()
        self.on_job_error: Optional[Callable[[PrintJob], None]] = on_job_error
        self._load_existing_jobs()

    @staticmethod
    def _clear_job_error(job: PrintJob) -> None:
        job.error_code = None
        job.error_title = None
        job.error_message = None
        job.error_hint = None
        job.error_technical = None

    def _record_job_error(
        self,
        job: PrintJob,
        exc: Exception,
        context: str = "gemini",
        printer_name: str = "",
    ) -> FriendlyError:
        fe = classify_error(exc, context=context, printer_name=printer_name)
        job.status = "error"
        job.error_code = fe.code
        job.error_title = fe.title
        job.error_message = fe.message
        job.error_hint = fe.hint
        job.error_technical = fe.technical
        self._save_job(job)
        if self.on_job_error is not None:
            try:
                self.on_job_error(job)
            except Exception:
                logger.exception("Falha ao disparar notificacao de erro para job %s", job.id)
        return fe

    def _job_dir(self, job_id: str) -> Path:
        return JOBS_DIR / job_id

    def _job_meta_path(self, job_id: str) -> Path:
        return self._job_dir(job_id) / "job.json"

    def _load_existing_jobs(self) -> None:
        if not JOBS_DIR.exists():
            return
        for folder in JOBS_DIR.iterdir():
            if not folder.is_dir():
                continue
            meta_file = folder / "job.json"
            if not meta_file.exists():
                continue
            try:
                raw = json.loads(meta_file.read_text(encoding="utf-8"))
                job = PrintJob(**raw)
                # Se o app foi fechado no meio do processamento, marca como erro recuperavel
                if job.status in ("received", "processing", "printing"):
                    job.status = "error"
                    job.error_message = "Processamento interrompido ao encerrar o aplicativo. Clique em Reprocessar."
                self._jobs[job.id] = job
            except Exception as exc:
                logger.warning("Ignorando job corrompido em %s: %s", folder, exc)

    def _save_job(self, job: PrintJob) -> None:
        job.updated_at = datetime.now()
        folder = self._job_dir(job.id)
        folder.mkdir(parents=True, exist_ok=True)
        self._job_meta_path(job.id).write_text(
            json.dumps(job.model_dump(mode="json"), indent=2, ensure_ascii=False),
            encoding="utf-8",
        )
        self._jobs[job.id] = job
        self._notify({"type": "job_updated", "job": job.model_dump(mode="json")})

    def _notify(self, payload: dict[str, Any]) -> None:
        dead: list[asyncio.Queue[dict[str, Any]]] = []
        for queue in list(self._subscribers):
            try:
                queue.put_nowait(payload)
            except asyncio.QueueFull:
                dead.append(queue)
        for q in dead:
            self._subscribers.discard(q)

    def subscribe(self) -> asyncio.Queue[dict[str, Any]]:
        queue: asyncio.Queue[dict[str, Any]] = asyncio.Queue(maxsize=100)
        self._subscribers.add(queue)
        return queue

    def unsubscribe(self, queue: asyncio.Queue[dict[str, Any]]) -> None:
        self._subscribers.discard(queue)

    def list_jobs(self) -> list[PrintJob]:
        return sorted(self._jobs.values(), key=lambda j: j.created_at, reverse=True)

    def get_job(self, job_id: str) -> Optional[PrintJob]:
        return self._jobs.get(job_id)

    def get_original_file_path(self, job_id: str) -> Optional[Path]:
        folder = self._job_dir(job_id)
        if not folder.exists():
            return None
        for file in folder.iterdir():
            if file.is_file() and file.name.startswith("original"):
                return file
        return None

    async def ingest_job(
        self,
        raw_bytes: bytes,
        mime_type: str,
        filename: str,
        source: Literal["virtual_printer", "manual_upload", "test"] = "virtual_printer",
        profile_id: Optional[str] = None,
        custom_instructions: Optional[str] = None,
        auto_print_override: Optional[bool] = None,
    ) -> PrintJob:
        cfg = load_config()
        profile = get_profile(cfg, profile_id)
        job_id = uuid.uuid4().hex[:10]
        now = datetime.now()

        ext = Path(filename).suffix or self._guess_ext(mime_type)
        folder = self._job_dir(job_id)
        folder.mkdir(parents=True, exist_ok=True)
        (folder / f"original{ext}").write_bytes(raw_bytes)

        job = PrintJob(
            id=job_id,
            created_at=now,
            updated_at=now,
            source=source,
            original_filename=filename,
            mime_type=mime_type,
            raw_size_bytes=len(raw_bytes),
            status="processing",
            profile_id=profile.id,
            profile_name=profile.name,
            target_printer=cfg.target_printer,
            model_used=cfg.gemini_model,
        )
        self._save_job(job)

        await self._run_ai_and_maybe_print(
            job=job,
            raw_bytes=raw_bytes,
            cfg=cfg,
            profile_id=profile.id,
            custom_instructions=custom_instructions,
            auto_print=cfg.auto_print if auto_print_override is None else auto_print_override,
        )
        return self._jobs[job.id]

    async def reprocess_job(
        self,
        job_id: str,
        profile_id: Optional[str] = None,
        custom_instructions: Optional[str] = None,
    ) -> PrintJob:
        job = self.get_job(job_id)
        if not job:
            raise KeyError("Impressão não encontrada.")
        original_path = self.get_original_file_path(job_id)
        if not original_path or not original_path.exists():
            raise FileNotFoundError("Arquivo original desta impressão não foi encontrado em disco.")

        cfg = load_config()
        profile = get_profile(cfg, profile_id or job.profile_id)

        job.status = "processing"
        self._clear_job_error(job)
        job.warnings = []
        job.profile_id = profile.id
        job.profile_name = profile.name
        job.model_used = cfg.gemini_model
        job.target_printer = cfg.target_printer
        self._save_job(job)

        raw_bytes = original_path.read_bytes()
        await self._run_ai_and_maybe_print(
            job=job,
            raw_bytes=raw_bytes,
            cfg=cfg,
            profile_id=profile.id,
            custom_instructions=custom_instructions,
            auto_print=False,  # Reprocessamento sempre permite conferir antes de imprimir
        )
        return self._jobs[job.id]

    async def _run_ai_and_maybe_print(
        self,
        job: PrintJob,
        raw_bytes: bytes,
        cfg: AppConfig,
        profile_id: str,
        custom_instructions: Optional[str],
        auto_print: bool,
    ) -> None:
        profile = get_profile(cfg, profile_id)
        try:
            receipt, duration_ms, warnings = await asyncio.to_thread(
                process_document_with_gemini,
                raw_bytes,
                job.mime_type,
                cfg,
                profile,
                custom_instructions,
            )
            job.receipt = receipt
            job.duration_ms = duration_ms
            job.warnings = warnings
            job.preview_text = render_preview_text(receipt, cfg.chars_per_line)
            self._clear_job_error(job)
            job.status = "awaiting_approval"
            self._save_job(job)
        except Exception as exc:
            logger.exception("Falha ao processar job %s", job.id)
            self._record_job_error(job, exc, context="gemini")
            return

        if auto_print:
            if not cfg.target_printer:
                job.warnings.append(
                    "Impressão automática ativa, mas nenhuma impressora real está configurada."
                )
                self._save_job(job)
            else:
                try:
                    await self.print_job(job.id, cfg.target_printer)
                except Exception:
                    # print_job ja registrou o erro formatado e disparou notificacao
                    pass

    async def print_job(self, job_id: str, target_printer: Optional[str] = None) -> PrintJob:
        job = self.get_job(job_id)
        if not job:
            raise KeyError("Impressão não encontrada.")
        if not job.receipt:
            raise ValueError("Esta impressão ainda não possui cupom processado pela IA.")

        cfg = load_config()
        printer_name = (target_printer or cfg.target_printer).strip()
        if not printer_name:
            raise ValueError("Selecione uma impressora de destino nas Configurações antes de imprimir.")

        job.status = "printing"
        job.target_printer = printer_name
        self._clear_job_error(job)
        self._save_job(job)

        try:
            escpos_bytes = render_escpos(job.receipt, cfg)
            await asyncio.to_thread(
                send_raw_to_printer,
                printer_name,
                escpos_bytes,
                f"Impressora IA - {job.receipt.title[:40]}",
            )
            job.status = "printed"
            job.printed_at = datetime.now()
            self._save_job(job)
        except Exception as exc:
            logger.exception("Falha ao enviar job %s para '%s'", job.id, printer_name)
            self._record_job_error(job, exc, context="printer", printer_name=printer_name)
            raise

        return job

    def refresh_preview_for_config(self, cfg: AppConfig) -> None:
        """Atualiza o preview em texto dos jobs caso o usuario mude a largura do papel (58mm/80mm)."""
        for job in self._jobs.values():
            if job.receipt:
                job.preview_text = render_preview_text(job.receipt, cfg.chars_per_line)
                self._save_job(job)

    def delete_job(self, job_id: str) -> None:
        self._jobs.pop(job_id, None)
        folder = self._job_dir(job_id)
        if folder.exists():
            shutil.rmtree(folder, ignore_errors=True)
        self._notify({"type": "job_deleted", "job_id": job_id})

    def clear_jobs(self) -> None:
        for job_id in list(self._jobs.keys()):
            self.delete_job(job_id)

    @staticmethod
    def _guess_ext(mime_type: str) -> str:
        mapping = {
            "application/pdf": ".pdf",
            "image/png": ".png",
            "image/jpeg": ".jpg",
            "image/webp": ".webp",
            "text/plain": ".txt",
            "application/postscript": ".ps",
        }
        return mapping.get(mime_type, ".bin")
