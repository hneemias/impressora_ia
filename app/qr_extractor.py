from __future__ import annotations

import io
import logging
from typing import Optional

logger = logging.getLogger(__name__)


def is_pix_payload(text: str) -> bool:
    t = (text or "").strip()
    return t.startswith("000201") or "br.gov.bcb.pix" in t.lower()


def is_truncated_or_invalid_qr(text: Optional[str]) -> bool:
    if not text or not text.strip():
        return True
    t = text.strip()
    if "..." in t or "…" in t:
        return True
    # Payload Pix EMV real tem no minimo ~40 caracteres e termina com 6304XXXX
    if t.startswith("000201") and len(t) < 35:
        return True
    return False


def _decode_pil_image(pil_img) -> list[str]:
    """Decodifica QR Codes de uma imagem PIL usando OpenCV QRCodeDetector."""
    try:
        import cv2
        import numpy as np
    except ImportError:
        return []

    results: list[str] = []
    detector = cv2.QRCodeDetector()

    rgb = pil_img.convert("RGB")
    arr = np.array(rgb)
    bgr = cv2.cvtColor(arr, cv2.COLOR_RGB2BGR)

    def try_detect(mat) -> None:
        try:
            ok, decoded_info, _, _ = detector.detectAndDecodeMulti(mat)
            if ok and decoded_info:
                for val in decoded_info:
                    if val and val.strip() and val.strip() not in results:
                        results.append(val.strip())
        except Exception:
            pass
        if not results:
            try:
                val, _, _ = detector.detectAndDecode(mat)
                if val and val.strip() and val.strip() not in results:
                    results.append(val.strip())
            except Exception:
                pass

    try_detect(bgr)
    if not results:
        gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY)
        _, thresh = cv2.threshold(gray, 0, 255, cv2.THRESH_BINARY + cv2.THRESH_OTSU)
        try_detect(thresh)

    # Se a imagem for uma pagina A4 inteira, tenta tambem recortes (metade inferior / quadrantes)
    h, w = bgr.shape[:2]
    if not results and max(h, w) >= 900:
        crops = [
            bgr[h // 2 :, :],
            bgr[h // 2 :, w // 2 :],
            bgr[h // 2 :, : w // 2],
            bgr[: h // 2, w // 2 :],
        ]
        for crop in crops:
            try_detect(crop)
            if results:
                break

    return results


def extract_qr_codes(raw_bytes: bytes, mime_type: str) -> list[str]:
    """Extrai payloads reais de QR Codes embutidos em PDFs ou imagens (nunca inventa/trunca)."""
    found: list[str] = []

    def add_unique(items: list[str]) -> None:
        for val in items:
            if val and not is_truncated_or_invalid_qr(val) and val not in found:
                found.append(val)

    try:
        from PIL import Image
    except ImportError:
        return found

    if mime_type in ("image/png", "image/jpeg", "image/webp"):
        try:
            pil = Image.open(io.BytesIO(raw_bytes))
            add_unique(_decode_pil_image(pil))
        except Exception as exc:
            logger.debug("Falha ao ler QR da imagem: %s", exc)
        return found

    if mime_type == "application/pdf":
        # 1) Tenta imagens embutidas diretamente nas paginas do PDF (super rapido)
        try:
            from pypdf import PdfReader

            reader = PdfReader(io.BytesIO(raw_bytes))
            for page in reader.pages[:5]:
                for img in page.images:
                    try:
                        pil = Image.open(io.BytesIO(img.data))
                        add_unique(_decode_pil_image(pil))
                    except Exception:
                        continue
        except Exception as exc:
            logger.debug("Falha ao inspecionar imagens do PDF: %s", exc)

        # 2) Se nao encontrou em imagens embutidas, renderiza paginas (pega QR Codes vetoriais!)
        if not found:
            try:
                import pypdfium2 as pdfium

                doc = pdfium.PdfDocument(raw_bytes)
                max_pages = min(len(doc), 4)
                for idx in range(max_pages):
                    page = doc[idx]
                    bitmap = page.render(scale=3.0)  # ~216 DPI
                    pil = bitmap.to_pil()
                    add_unique(_decode_pil_image(pil))
                    if found:
                        break
            except Exception as exc:
                logger.debug("Falha ao renderizar PDF para decodificacao QR: %s", exc)

    # Prioriza payloads Pix primeiro
    found.sort(key=lambda x: (0 if is_pix_payload(x) else 1, -len(x)))
    if found:
        logger.info("Decodificado(s) %d QR Code(s) real(is) do documento.", len(found))
    return found


def pick_best_qr(decoded_list: list[str]) -> Optional[str]:
    for item in decoded_list:
        if is_pix_payload(item):
            return item
    return decoded_list[0] if decoded_list else None
