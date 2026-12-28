from __future__ import annotations

import logging
import threading
import webbrowser
from typing import Callable, Optional

from PIL import Image, ImageDraw

logger = logging.getLogger(__name__)


def _create_tray_icon_image() -> Image.Image:
    """Desenha um icone minimalista de impressora + faísca IA (64x64)."""
    img = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)

    # Fundo arredondado indigo
    draw.rounded_rectangle((4, 4, 60, 60), radius=14, fill=(79, 70, 229, 255))
    # Corpo da impressora
    draw.rounded_rectangle((14, 24, 50, 44), radius=4, fill=(255, 255, 255, 255))
    # Papel topo
    draw.rectangle((21, 14, 43, 24), fill=(224, 231, 255, 255))
    # Cupom saindo embaixo
    draw.rectangle((21, 38, 43, 52), fill=(248, 250, 252, 255))
    draw.line((25, 43, 39, 43), fill=(79, 70, 229, 255), width=2)
    draw.line((25, 47, 35, 47), fill=(79, 70, 229, 255), width=2)
    # Ponto de status verde
    draw.ellipse((42, 28, 47, 33), fill=(16, 185, 129, 255))
    return img


class TrayController:
    """Controlador do icone na bandeja para exibir baloes de erro."""

    def __init__(self, icon: object, thread: threading.Thread, panel_url: str) -> None:
        self._icon = icon
        self.thread = thread
        self.panel_url = panel_url

    def notify_error(self, title: str, message: str) -> None:
        if self._icon is None:
            return
        try:
            safe_title = (title or "Impressora IA — Erro").strip()[:63]
            safe_msg = (message or "Ocorreu um erro ao processar a impressão.").strip()[:240]
            self._icon.notify(safe_msg, safe_title)  # type: ignore[attr-defined]
        except Exception as exc:
            logger.debug("Nao foi possivel exibir notificacao na bandeja: %s", exc)


def start_tray_icon(panel_url: str, on_quit: Callable[[], None]) -> Optional[TrayController]:
    """Inicia o icone na bandeja do Windows em uma thread separada."""
    try:
        import pystray
    except ImportError:
        logger.warning("pystray nao disponivel; executando sem icone na bandeja.")
        return None

    def open_panel(_icon: pystray.Icon, _item: pystray.MenuItem) -> None:
        webbrowser.open(panel_url)

    def quit_app(icon: pystray.Icon, _item: pystray.MenuItem) -> None:
        icon.stop()
        on_quit()

    menu = pystray.Menu(
        pystray.MenuItem("Abrir Painel Impressora IA", open_panel, default=True),
        pystray.Menu.SEPARATOR,
        pystray.MenuItem("Encerrar", quit_app),
    )

    icon = pystray.Icon("impressora_ia", _create_tray_icon_image(), "Impressora IA", menu)

    thread = threading.Thread(target=icon.run, daemon=True, name="TrayIconThread")
    thread.start()
    return TrayController(icon=icon, thread=thread, panel_url=panel_url)
