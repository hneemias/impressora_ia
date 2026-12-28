from __future__ import annotations

import argparse
import logging
import os
import sys
import threading
import time
import webbrowser
from pathlib import Path

import uvicorn

from app.config import DATA_DIR, ensure_directories, load_config, load_dotenv_file
from app.server import app, job_manager
from app.tray import start_tray_icon


def _setup_logging_and_streams() -> Path:
    """Garante stdout/stderr validos no pythonw.exe e grava logs em data/app.log."""
    ensure_directories()
    log_path = DATA_DIR / "app.log"
    if sys.stdout is None or sys.stderr is None:
        log_stream = open(log_path, "a", encoding="utf-8", buffering=1)
        if sys.stdout is None:
            sys.stdout = log_stream
        if sys.stderr is None:
            sys.stderr = log_stream

    handlers: list[logging.Handler] = [logging.FileHandler(log_path, encoding="utf-8")]
    if sys.stdout is not None and getattr(sys.stdout, "name", "") != str(log_path):
        handlers.append(logging.StreamHandler(sys.stdout))

    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s [%(levelname)s] %(name)s: %(message)s",
        handlers=handlers,
        force=True,
    )
    return log_path


logger = logging.getLogger("impressora_ia")


def main() -> None:
    _setup_logging_and_streams()
    load_dotenv_file()

    parser = argparse.ArgumentParser(description="Impressora IA - Impressora Virtual com Gemini")
    parser.add_argument("--no-browser", action="store_true", help="Nao abrir o navegador automaticamente")
    parser.add_argument("--no-tray", action="store_true", help="Nao criar icone na bandeja do sistema")
    parser.add_argument("--port", type=int, default=0, help="Porta do painel web (sobrescreve config)")
    args = parser.parse_args()

    cfg = load_config()
    web_port = args.port or int(os.getenv("APP_PORT", str(cfg.web_port)))
    panel_url = f"http://127.0.0.1:{web_port}"

    uvicorn_config = uvicorn.Config(
        app,
        host="127.0.0.1",
        port=web_port,
        log_level="info",
        log_config=None,
        timeout_graceful_shutdown=2,
    )
    server = uvicorn.Server(uvicorn_config)

    def shutdown_server() -> None:
        logger.info("Encerrando Impressora IA...")
        server.should_exit = True
        def _force_exit_if_stuck() -> None:
            time.sleep(2.5)
            os._exit(0)
        threading.Thread(target=_force_exit_if_stuck, daemon=True).start()

    if not args.no_tray:
        tray_ctrl = start_tray_icon(panel_url, on_quit=shutdown_server)
        if tray_ctrl is not None:
            def _notify_job_error(job) -> None:
                try:
                    current_cfg = load_config()
                    if not current_cfg.tray_notifications:
                        return
                    title = f"Impressora IA — {job.error_title or 'Erro na impressão'}"
                    msg_parts = [job.error_message or "Falha ao processar impressão."]
                    if job.error_hint:
                        msg_parts.append(job.error_hint)
                    tray_ctrl.notify_error(title, " ".join(msg_parts))
                except Exception:
                    logger.debug("Erro ao montar balao de notificacao.", exc_info=True)

            job_manager.on_job_error = _notify_job_error

    if not args.no_browser:
        def _open_when_ready() -> None:
            time.sleep(1.2)
            webbrowser.open(panel_url)

        threading.Thread(target=_open_when_ready, daemon=True).start()

    logger.info("Painel web disponivel em %s", panel_url)
    server.run()


if __name__ == "__main__":
    main()
