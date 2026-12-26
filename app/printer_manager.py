from __future__ import annotations

import ctypes
import logging
from pathlib import Path
from typing import Any

try:
    import win32print
except ImportError:  # pragma: no cover
    win32print = None  # type: ignore[assignment]

logger = logging.getLogger(__name__)

SCRIPTS_DIR = Path(__file__).resolve().parent.parent / "scripts"


def list_windows_printers(virtual_printer_name: str = "Impressora IA") -> list[dict[str, Any]]:
    """Lista todas as impressoras instaladas no spooler do Windows."""
    if win32print is None:
        return []

    default_printer = ""
    try:
        default_printer = win32print.GetDefaultPrinter()
    except Exception:
        pass

    flags = win32print.PRINTER_ENUM_LOCAL | win32print.PRINTER_ENUM_CONNECTIONS
    printers_info = win32print.EnumPrinters(flags, None, 2)

    results: list[dict[str, Any]] = []
    for info in printers_info:
        name = info.get("pPrinterName", "")
        driver = info.get("pDriverName", "")
        port = info.get("pPortName", "")
        status = info.get("Status", 0)
        is_virtual = (
            name.strip().lower() == virtual_printer_name.strip().lower()
            or "IAPrintPort" in port
            or port.startswith("127.0.0.1")
        )
        results.append(
            {
                "name": name,
                "driver": driver,
                "port": port,
                "status_code": status,
                "is_default": name == default_printer,
                "is_virtual": is_virtual,
            }
        )

    results.sort(key=lambda item: (item["is_virtual"], item["name"].lower()))
    return results


def get_virtual_printer_status(virtual_printer_name: str, expected_port: int) -> dict[str, Any]:
    """Verifica se a impressora virtual esta instalada no Windows."""
    printers = list_windows_printers(virtual_printer_name)
    for printer in printers:
        if printer["name"].strip().lower() == virtual_printer_name.strip().lower():
            return {
                "installed": True,
                "name": printer["name"],
                "driver": printer["driver"],
                "port": printer["port"],
                "expected_port": expected_port,
            }
    return {
        "installed": False,
        "name": virtual_printer_name,
        "driver": None,
        "port": None,
        "expected_port": expected_port,
    }


def send_raw_to_printer(printer_name: str, data: bytes, job_title: str = "Impressora IA") -> None:
    """Envia bytes RAW (ESC/POS) diretamente para a impressora selecionada no Windows."""
    if win32print is None:
        raise RuntimeError("Biblioteca pywin32 (win32print) nao disponivel neste ambiente.")
    if not printer_name:
        raise ValueError("Nenhuma impressora de destino selecionada nas configuracoes.")
    if not data:
        raise ValueError("Dados de impressao vazios.")

    handle = win32print.OpenPrinter(printer_name)
    try:
        job_id = win32print.StartDocPrinter(handle, 1, (job_title, None, "RAW"))
        try:
            win32print.StartPagePrinter(handle)
            written = win32print.WritePrinter(handle, data)
            win32print.EndPagePrinter(handle)
            logger.info("Enviados %d bytes RAW para '%s' (job_id=%s)", written, printer_name, job_id)
        finally:
            win32print.EndDocPrinter(handle)
    finally:
        win32print.ClosePrinter(handle)


def _run_elevated_powershell(script_path: Path, args: str) -> bool:
    """Dispara um script PowerShell com elevacao UAC (Executar como Administrador)."""
    if not script_path.exists():
        raise FileNotFoundError(f"Script nao encontrado: {script_path}")

    params = f'-NoProfile -ExecutionPolicy Bypass -File "{script_path}" {args}'
    ret = ctypes.windll.shell32.ShellExecuteW(None, "runas", "powershell.exe", params, None, 1)
    # ShellExecuteW retorna > 32 em caso de sucesso
    return int(ret) > 32


def trigger_install_virtual_printer(virtual_printer_name: str, port: int) -> bool:
    script = SCRIPTS_DIR / "install_virtual_printer.ps1"
    safe_name = virtual_printer_name.replace('"', "")
    return _run_elevated_powershell(script, f'-PrinterName "{safe_name}" -PortNumber {int(port)}')


def trigger_uninstall_virtual_printer(virtual_printer_name: str, port: int) -> bool:
    script = SCRIPTS_DIR / "uninstall_virtual_printer.ps1"
    safe_name = virtual_printer_name.replace('"', "")
    return _run_elevated_powershell(script, f'-PrinterName "{safe_name}" -PortNumber {int(port)}')
