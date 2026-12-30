from __future__ import annotations

import asyncio
import json
import logging
import re
import unicodedata
from contextlib import asynccontextmanager
from pathlib import Path
from typing import Any, Optional

from fastapi import FastAPI, File, Form, HTTPException, Request, UploadFile
from fastapi.responses import FileResponse, JSONResponse, StreamingResponse
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel

from app.ai_processor import (
    DEFAULT_GEMINI_MODEL,
    generate_profile_from_document,
    list_available_gemini_models,
    refine_profile_draft,
    test_gemini_connection,
)
from app.config import load_config, save_config
from app.error_formatter import FriendlyError, classify_error
from app.job_manager import JobManager
from app.printer_manager import (
    get_virtual_printer_status,
    list_windows_printers,
    send_raw_to_printer,
    trigger_install_virtual_printer,
    trigger_uninstall_virtual_printer,
)
from app.schemas import AppConfig, GeneratedProfileDraft, PromptProfile, ReceiptDocument
from app.spooler_server import VirtualPrinterSpoolerServer, detect_payload_format
from app.thermal_renderer import build_test_receipt, render_escpos, render_preview_text

logger = logging.getLogger(__name__)

STATIC_DIR = Path(__file__).resolve().parent.parent / "static"

job_manager = JobManager()
spooler_server: Optional[VirtualPrinterSpoolerServer] = None
shutdown_signal = asyncio.Event()


async def _on_spooler_job(raw_bytes: bytes, mime_type: str, filename: str) -> None:
    await job_manager.ingest_job(
        raw_bytes=raw_bytes,
        mime_type=mime_type,
        filename=filename,
        source="virtual_printer",
    )


async def _restart_spooler(cfg: AppConfig) -> None:
    global spooler_server
    if spooler_server is not None:
        await spooler_server.stop()
    spooler_server = VirtualPrinterSpoolerServer(
        host=cfg.listen_host,
        port=cfg.listen_port,
        on_job_received=_on_spooler_job,
    )
    await spooler_server.start()


@asynccontextmanager
async def lifespan(_app: FastAPI):
    shutdown_signal.clear()
    cfg = load_config()
    await _restart_spooler(cfg)
    yield
    shutdown_signal.set()
    if spooler_server is not None:
        await spooler_server.stop()


app = FastAPI(title="Impressora IA", version="1.4.0", lifespan=lifespan)


class FriendlyAPIError(Exception):
    def __init__(self, friendly: FriendlyError, status_code: int = 500) -> None:
        super().__init__(friendly.message)
        self.friendly = friendly
        self.status_code = status_code


@app.exception_handler(FriendlyAPIError)
async def _friendly_api_error_handler(_request: Request, exc: FriendlyAPIError) -> JSONResponse:
    return JSONResponse(status_code=exc.status_code, content=exc.friendly.to_dict())


class TestGeminiRequest(BaseModel):
    api_key: str
    model: str = DEFAULT_GEMINI_MODEL


class ListGeminiModelsRequest(BaseModel):
    api_key: str = ""


class PrintJobRequest(BaseModel):
    target_printer: Optional[str] = None


class ReprocessJobRequest(BaseModel):
    profile_id: Optional[str] = None
    custom_instructions: Optional[str] = None


class PinTemplateRequest(BaseModel):
    profile_id: Optional[str] = None


class SaveGeneratedProfileRequest(BaseModel):
    name: str
    description: str = ""
    instructions: str
    reference_example: ReceiptDocument
    activate: bool = True


class PrintDraftRequest(BaseModel):
    receipt: ReceiptDocument
    target_printer: Optional[str] = None


class TestPrintRequest(BaseModel):
    target_printer: Optional[str] = None


@app.get("/api/status")
async def get_status() -> dict[str, Any]:
    cfg = load_config()
    virtual_status = get_virtual_printer_status(cfg.virtual_printer_name, cfg.listen_port)
    return {
        "spooler": {
            "running": bool(spooler_server and spooler_server.is_running),
            "host": cfg.listen_host,
            "port": cfg.listen_port,
            "error": spooler_server.last_error if spooler_server else None,
        },
        "virtual_printer": virtual_status,
        "target_printer": cfg.target_printer,
        "auto_print": cfg.auto_print,
        "gemini_configured": bool(cfg.gemini_api_key.strip()),
        "gemini_model": cfg.gemini_model,
        "paper_width_mm": cfg.paper_width_mm,
        "chars_per_line": cfg.chars_per_line,
    }


@app.get("/api/config")
async def get_config() -> AppConfig:
    return load_config()


@app.put("/api/config")
async def update_config(new_cfg: AppConfig) -> AppConfig:
    old_cfg = load_config()
    saved = save_config(new_cfg)
    if (old_cfg.listen_host, old_cfg.listen_port) != (saved.listen_host, saved.listen_port):
        await _restart_spooler(saved)
    if old_cfg.chars_per_line != saved.chars_per_line:
        job_manager.refresh_preview_for_config(saved)
    return saved


@app.get("/api/printers")
async def get_printers() -> dict[str, Any]:
    cfg = load_config()
    printers = list_windows_printers(cfg.virtual_printer_name)
    virtual_status = get_virtual_printer_status(cfg.virtual_printer_name, cfg.listen_port)
    return {"printers": printers, "virtual_printer": virtual_status}


@app.post("/api/virtual-printer/install")
async def install_virtual_printer() -> dict[str, Any]:
    cfg = load_config()
    try:
        started = trigger_install_virtual_printer(cfg.virtual_printer_name, cfg.listen_port)
        if not started:
            raise HTTPException(
                status_code=400,
                detail="Execução cancelada ou bloqueada pelo UAC do Windows.",
            )
        return {
            "ok": True,
            "message": f"Instalador iniciado para '{cfg.virtual_printer_name}' (porta {cfg.listen_port}). Aceite a janela de Administrador.",
        }
    except FileNotFoundError as exc:
        raise HTTPException(status_code=500, detail=str(exc)) from exc


@app.post("/api/virtual-printer/uninstall")
async def uninstall_virtual_printer() -> dict[str, Any]:
    cfg = load_config()
    try:
        started = trigger_uninstall_virtual_printer(cfg.virtual_printer_name, cfg.listen_port)
        if not started:
            raise HTTPException(
                status_code=400,
                detail="Execução cancelada ou bloqueada pelo UAC do Windows.",
            )
        return {
            "ok": True,
            "message": f"Desinstalador iniciado para '{cfg.virtual_printer_name}'. Aceite a janela de Administrador.",
        }
    except FileNotFoundError as exc:
        raise HTTPException(status_code=500, detail=str(exc)) from exc


@app.post("/api/test-gemini")
async def api_test_gemini(payload: TestGeminiRequest) -> dict[str, Any]:
    try:
        return await asyncio.to_thread(test_gemini_connection, payload.api_key, payload.model)
    except Exception as exc:
        raise FriendlyAPIError(classify_error(exc, context="gemini"), status_code=400) from exc


@app.post("/api/gemini-models")
async def api_list_gemini_models(payload: ListGeminiModelsRequest) -> dict[str, Any]:
    cfg = load_config()
    key = payload.api_key.strip() or cfg.gemini_api_key.strip()
    try:
        models = await asyncio.to_thread(list_available_gemini_models, key)
        return {"ok": True, "models": models}
    except Exception as exc:
        raise FriendlyAPIError(classify_error(exc, context="gemini"), status_code=400) from exc


@app.post("/api/test-print")
async def api_test_print(payload: TestPrintRequest) -> dict[str, Any]:
    cfg = load_config()
    printer_name = (payload.target_printer or cfg.target_printer).strip()
    if not printer_name:
        raise FriendlyAPIError(
            classify_error("Selecione uma impressora térmica real antes de testar.", context="printer"),
            status_code=400,
        )

    receipt = build_test_receipt(printer_name, cfg.paper_width_mm, cfg.chars_per_line)
    escpos_data = render_escpos(receipt, cfg)
    try:
        await asyncio.to_thread(send_raw_to_printer, printer_name, escpos_data, "Impressora IA - Teste")
        return {
            "ok": True,
            "printer": printer_name,
            "bytes_sent": len(escpos_data),
            "preview_text": render_preview_text(receipt, cfg.chars_per_line),
        }
    except Exception as exc:
        raise FriendlyAPIError(
            classify_error(exc, context="printer", printer_name=printer_name),
            status_code=500,
        ) from exc


@app.get("/api/jobs")
async def list_jobs() -> list[dict[str, Any]]:
    return [job.model_dump(mode="json") for job in job_manager.list_jobs()]


@app.post("/api/jobs/upload")
async def upload_job(
    file: UploadFile = File(...),
    profile_id: Optional[str] = Form(default=None),
    custom_instructions: Optional[str] = Form(default=None),
    auto_print: bool = Form(default=False),
) -> dict[str, Any]:
    raw_bytes = await file.read()
    if not raw_bytes:
        raise HTTPException(status_code=400, detail="Arquivo enviado está vazio.")

    cleaned, detected_mime, ext = detect_payload_format(raw_bytes)
    mime_type = file.content_type if file.content_type in (
        "application/pdf",
        "image/png",
        "image/jpeg",
        "image/webp",
        "text/plain",
    ) else detected_mime
    filename = file.filename or f"upload{ext}"

    job = await job_manager.ingest_job(
        raw_bytes=cleaned if detected_mime == "application/pdf" else raw_bytes,
        mime_type=mime_type,
        filename=filename,
        source="manual_upload",
        profile_id=profile_id or None,
        custom_instructions=custom_instructions or None,
        auto_print_override=auto_print,
    )
    return job.model_dump(mode="json")


@app.post("/api/jobs/{job_id}/print")
async def api_print_job(job_id: str, payload: PrintJobRequest) -> dict[str, Any]:
    try:
        job = await job_manager.print_job(job_id, payload.target_printer)
        return job.model_dump(mode="json")
    except KeyError as exc:
        raise HTTPException(status_code=404, detail=str(exc)) from exc
    except ValueError as exc:
        raise FriendlyAPIError(
            classify_error(exc, context="printer", printer_name=payload.target_printer or ""),
            status_code=400,
        ) from exc
    except Exception as exc:
        cfg = load_config()
        printer_name = (payload.target_printer or cfg.target_printer).strip()
        raise FriendlyAPIError(
            classify_error(exc, context="printer", printer_name=printer_name),
            status_code=500,
        ) from exc


@app.post("/api/jobs/{job_id}/reprocess")
async def api_reprocess_job(job_id: str, payload: ReprocessJobRequest) -> dict[str, Any]:
    try:
        job = await job_manager.reprocess_job(
            job_id,
            profile_id=payload.profile_id,
            custom_instructions=payload.custom_instructions,
        )
        return job.model_dump(mode="json")
    except KeyError as exc:
        raise HTTPException(status_code=404, detail=str(exc)) from exc
    except FileNotFoundError as exc:
        raise HTTPException(status_code=404, detail=str(exc)) from exc
    except Exception as exc:
        raise FriendlyAPIError(classify_error(exc, context="gemini"), status_code=500) from exc


@app.post("/api/jobs/{job_id}/pin-template")
async def api_pin_job_template(job_id: str, payload: PinTemplateRequest) -> dict[str, Any]:
    """Fixa o layout (ReceiptDocument) de um job aprovado como modelo obrigatorio de um perfil."""
    job = job_manager.get_job(job_id)
    if not job:
        raise HTTPException(status_code=404, detail="Impressão não encontrada.")
    if not job.receipt:
        raise HTTPException(status_code=400, detail="Esta impressão ainda não possui layout processado pela IA.")

    cfg = load_config()
    target_profile_id = payload.profile_id or job.profile_id or cfg.active_profile_id
    profile = next((p for p in cfg.profiles if p.id == target_profile_id), None)
    if not profile:
        raise HTTPException(status_code=404, detail="Perfil de IA não encontrado.")

    profile.reference_example = job.receipt.model_copy(deep=True)
    profile.reference_source_job_id = job.id
    saved = save_config(cfg)
    return {
        "ok": True,
        "profile_id": profile.id,
        "profile_name": profile.name,
        "config": saved.model_dump(mode="json"),
    }


@app.delete("/api/profiles/{profile_id}/reference")
async def api_unpin_profile_template(profile_id: str) -> dict[str, Any]:
    """Remove o layout fixado de um perfil, voltando ao modo livre."""
    cfg = load_config()
    profile = next((p for p in cfg.profiles if p.id == profile_id), None)
    if not profile:
        raise HTTPException(status_code=404, detail="Perfil de IA não encontrado.")

    profile.reference_example = None
    profile.reference_source_job_id = None
    saved = save_config(cfg)
    return {
        "ok": True,
        "profile_id": profile.id,
        "config": saved.model_dump(mode="json"),
    }


def _slugify_profile_id(name: str, existing_ids: set[str]) -> str:
    ascii_name = unicodedata.normalize("NFKD", name).encode("ascii", "ignore").decode("ascii").lower()
    base = re.sub(r"[^a-z0-9]+", "_", ascii_name).strip("_")[:36] or "perfil_ia"
    candidate = base
    counter = 2
    while candidate in existing_ids:
        candidate = f"{base}_{counter}"
        counter += 1
    return candidate


@app.post("/api/profiles/generate-from-file")
async def api_generate_profile_from_file(
    file: UploadFile = File(...),
    user_goal: str = Form(default=""),
) -> dict[str, Any]:
    """Recebe um PDF/imagem/texto modelo e pede ao Gemini para criar um perfil + molde termico."""
    raw_bytes = await file.read()
    if not raw_bytes:
        raise HTTPException(status_code=400, detail="Arquivo enviado está vazio.")

    cleaned, detected_mime, _ext = detect_payload_format(raw_bytes)
    mime_type = file.content_type if file.content_type in (
        "application/pdf",
        "image/png",
        "image/jpeg",
        "image/webp",
        "text/plain",
    ) else detected_mime

    cfg = load_config()
    payload_bytes = cleaned if detected_mime == "application/pdf" else raw_bytes
    try:
        draft, duration_ms, warnings = await asyncio.to_thread(
            generate_profile_from_document,
            payload_bytes,
            mime_type,
            cfg,
            user_goal,
        )
    except ValueError as exc:
        raise FriendlyAPIError(classify_error(exc, context="gemini"), status_code=400) from exc
    except Exception as exc:
        logger.exception("Falha ao gerar layout/perfil via Gemini")
        raise FriendlyAPIError(classify_error(exc, context="gemini"), status_code=500) from exc

    preview_text = render_preview_text(draft.reference_example, cfg.chars_per_line)
    return {
        "ok": True,
        "draft": draft.model_dump(mode="json"),
        "preview_text": preview_text,
        "duration_ms": duration_ms,
        "warnings": warnings,
        "filename": file.filename or "modelo",
    }


@app.post("/api/profiles/refine-draft")
async def api_refine_profile_draft(
    current_draft_json: str = Form(...),
    feedback: str = Form(...),
    history_json: str = Form(default="[]"),
    file: Optional[UploadFile] = File(default=None),
) -> dict[str, Any]:
    """Refina um rascunho de perfil mantendo o contexto atual, o historico da conversa e o arquivo original."""
    try:
        current_draft = GeneratedProfileDraft.model_validate_json(current_draft_json)
    except Exception as exc:
        raise HTTPException(status_code=400, detail=f"Rascunho atual inválido: {exc}") from exc

    try:
        history = json.loads(history_json) if history_json else []
        if not isinstance(history, list):
            history = []
    except Exception:
        history = []

    raw_bytes: Optional[bytes] = None
    mime_type: Optional[str] = None
    if file is not None:
        raw_upload = await file.read()
        if raw_upload:
            cleaned, detected_mime, _ext = detect_payload_format(raw_upload)
            mime_type = file.content_type if file.content_type in (
                "application/pdf",
                "image/png",
                "image/jpeg",
                "image/webp",
                "text/plain",
            ) else detected_mime
            raw_bytes = cleaned if detected_mime == "application/pdf" else raw_upload

    cfg = load_config()
    try:
        refined, duration_ms, warnings = await asyncio.to_thread(
            refine_profile_draft,
            current_draft,
            feedback,
            history,
            cfg,
            raw_bytes,
            mime_type,
        )
    except ValueError as exc:
        raise FriendlyAPIError(classify_error(exc, context="gemini"), status_code=400) from exc
    except Exception as exc:
        logger.exception("Falha ao refinar layout/perfil via Gemini")
        raise FriendlyAPIError(classify_error(exc, context="gemini"), status_code=500) from exc

    preview_text = render_preview_text(refined.reference_example, cfg.chars_per_line)
    change_summary = (refined.reference_example.ai_notes or "").strip() or "Ajuste aplicado ao layout e às instruções."
    return {
        "ok": True,
        "draft": refined.model_dump(mode="json"),
        "preview_text": preview_text,
        "duration_ms": duration_ms,
        "warnings": warnings,
        "change_summary": change_summary,
    }


@app.post("/api/profiles/save-generated")
async def api_save_generated_profile(payload: SaveGeneratedProfileRequest) -> dict[str, Any]:
    """Salva o perfil criado pela IA na configuracao (com molde fixado) e opcionalmente ativa."""
    name = payload.name.strip()
    instructions = payload.instructions.strip()
    if not name or not instructions:
        raise HTTPException(status_code=400, detail="Informe o nome e as instruções do perfil.")

    cfg = load_config()
    existing_ids = {p.id for p in cfg.profiles}
    new_id = _slugify_profile_id(name, existing_ids)
    new_profile = PromptProfile(
        id=new_id,
        name=name,
        description=payload.description.strip(),
        instructions=instructions,
        reference_example=payload.reference_example,
    )
    cfg.profiles.append(new_profile)
    if payload.activate:
        cfg.active_profile_id = new_id

    saved = save_config(cfg)
    return {
        "ok": True,
        "profile": new_profile.model_dump(mode="json"),
        "config": saved.model_dump(mode="json"),
    }


@app.post("/api/preview/render")
async def api_render_preview(payload: PrintDraftRequest) -> dict[str, Any]:
    """Renderiza o texto de preview termico para qualquer ReceiptDocument (ex: molde fixado)."""
    cfg = load_config()
    return {
        "ok": True,
        "preview_text": render_preview_text(payload.receipt, cfg.chars_per_line),
        "chars_per_line": cfg.chars_per_line,
        "paper_width_mm": cfg.paper_width_mm,
    }


@app.post("/api/preview/print-draft")
async def api_print_draft(payload: PrintDraftRequest) -> dict[str, Any]:
    """Permite imprimir um rascunho de layout direto na impressora termica para validar no papel."""
    cfg = load_config()
    printer_name = (payload.target_printer or cfg.target_printer).strip()
    if not printer_name:
        raise FriendlyAPIError(
            classify_error("Selecione uma impressora térmica nas Configurações antes de imprimir.", context="printer"),
            status_code=400,
        )

    escpos_data = render_escpos(payload.receipt, cfg)
    try:
        await asyncio.to_thread(
            send_raw_to_printer,
            printer_name,
            escpos_data,
            f"Impressora IA - Teste Layout ({payload.receipt.title[:30]})",
        )
        return {"ok": True, "printer": printer_name, "bytes_sent": len(escpos_data)}
    except Exception as exc:
        raise FriendlyAPIError(
            classify_error(exc, context="printer", printer_name=printer_name),
            status_code=500,
        ) from exc


@app.get("/api/jobs/{job_id}/original")
async def get_job_original(job_id: str) -> FileResponse:
    job = job_manager.get_job(job_id)
    if not job:
        raise HTTPException(status_code=404, detail="Impressão não encontrada.")
    original_path = job_manager.get_original_file_path(job_id)
    if not original_path or not original_path.exists():
        raise HTTPException(status_code=404, detail="Arquivo original não encontrado.")
    return FileResponse(path=original_path, media_type=job.mime_type, filename=job.original_filename)


@app.delete("/api/jobs/{job_id}")
async def delete_job(job_id: str) -> dict[str, bool]:
    job_manager.delete_job(job_id)
    return {"ok": True}


@app.delete("/api/jobs")
async def clear_all_jobs() -> dict[str, bool]:
    job_manager.clear_jobs()
    return {"ok": True}


@app.get("/api/events")
async def sse_events() -> StreamingResponse:
    """Canal SSE para atualizar a fila na interface em tempo real quando o ERP imprimir."""

    async def event_generator():
        queue = job_manager.subscribe()
        try:
            yield "event: ping\ndata: {}\n\n"
            while not shutdown_signal.is_set():
                try:
                    event = await asyncio.wait_for(queue.get(), timeout=1.0)
                    yield f"data: {json.dumps(event, ensure_ascii=False)}\n\n"
                except asyncio.TimeoutError:
                    if shutdown_signal.is_set():
                        break
                    yield "event: ping\ndata: {}\n\n"
        finally:
            job_manager.unsubscribe(queue)

    return StreamingResponse(event_generator(), media_type="text/event-stream")


if STATIC_DIR.exists():
    app.mount("/static", StaticFiles(directory=STATIC_DIR), name="static")


@app.get("/favicon.ico")
async def favicon() -> FileResponse:
    return FileResponse(STATIC_DIR / "favicon.ico", media_type="image/x-icon")


@app.get("/")
@app.get("/fila")
@app.get("/criar-layout")
@app.get("/perfis")
@app.get("/configuracoes")
@app.get("/sobre")
async def index() -> FileResponse:
    return FileResponse(STATIC_DIR / "index.html")
