from __future__ import annotations

import asyncio
import unittest

from app.ai_processor import build_user_prompt, sanitize_and_reconcile_receipt, validate_receipt_numbers
from app.schemas import AppConfig, KeyValueField, PromptProfile, ReceiptDocument, ReceiptItem, ReceiptSection, TextLine, TotalRow
from app.spooler_server import VirtualPrinterSpoolerServer, detect_payload_format
from app.thermal_renderer import build_test_receipt, render_escpos, render_preview_text


class TestImpressoraIAPipeline(unittest.TestCase):
    def test_detect_pdf_with_pjl_header(self) -> None:
        raw = b"\x1b%-12345X@PJL ENTER LANGUAGE=PDF\r\n%PDF-1.7\nhello\n%%EOF\r\n\x1b%-12345X"
        cleaned, mime, ext = detect_payload_format(raw)
        self.assertEqual(mime, "application/pdf")
        self.assertEqual(ext, ".pdf")
        self.assertTrue(cleaned.startswith(b"%PDF-1.7"))
        self.assertTrue(cleaned.strip().endswith(b"%%EOF"))

    def test_preview_respects_column_width(self) -> None:
        receipt = build_test_receipt("Tanca TP-620", 58, 32)
        preview = render_preview_text(receipt, chars_per_line=32)
        for line in preview.splitlines():
            self.assertLessEqual(len(line), 32, f"Linha excedeu 32 colunas: {line!r}")

    def test_escpos_output_contains_init_and_cut(self) -> None:
        cfg = AppConfig(paper_width_mm=80, chars_per_line=48, encoding="cp860", auto_cut=True)
        receipt = build_test_receipt("Tanca TP-620", 80, 48)
        receipt.qr_code = "https://exemplo.com/pedido/123"
        raw = render_escpos(receipt, cfg)
        self.assertTrue(raw.startswith(b"\x1b@"))
        self.assertIn(b"\x1dV\x42\x00", raw)  # Corte parcial
        self.assertIn(b"\x1d(k", raw)  # QR Code nativo

    def test_numeric_validation_detects_mismatch(self) -> None:
        receipt = ReceiptDocument(
            title="PEDIDO 10",
            metadata=[KeyValueField(label="Cliente", value="Teste")],
            sections=[
                ReceiptSection(
                    items=[
                        ReceiptItem(description="Item A", quantity="1", unit_price="10,00", total_price="10,00"),
                        ReceiptItem(description="Item B", quantity="2", unit_price="15,00", total_price="30,00"),
                    ]
                )
            ],
            totals=[TotalRow(label="TOTAL", value="R$ 50,00", highlight=True)],
        )
        warnings = validate_receipt_numbers(receipt)
        self.assertEqual(len(warnings), 1)

    def test_prompt_includes_layout_contract_when_reference_pinned(self) -> None:
        cfg = AppConfig(paper_width_mm=80, chars_per_line=48)
        example = build_test_receipt("ELGIN i9", 80, 48)
        profile = PromptProfile(
            id="p1",
            name="Padrao OS",
            description="Teste",
            instructions="Converta.",
            reference_example=example,
        )
        prompt = build_user_prompt(cfg, profile)
        self.assertIn("MODELO DE LAYOUT FIXADO", prompt)
        self.assertIn(example.title, prompt)
        self.assertIn("Data/Hora", prompt)

    def test_item_first_line_has_qty_code_desc_and_price(self) -> None:
        receipt = ReceiptDocument(
            title="ELETROTECH ACCESSORY",
            sections=[
                ReceiptSection(
                    heading="PRODUTOS E SERVIÇOS",
                    items=[
                        ReceiptItem(
                            code="GB1751",
                            description="GABINETE PADRAO S/ FONTE HAYOM PRETO VIDRO TEMPERADO",
                            quantity="1,00",
                            unit_price="85,00",
                            total_price=None,
                        ),
                        ReceiptItem(
                            code="2058",
                            description="MEMORIA DDR4 8GB 3200MHZ KINGSTON",
                            quantity="2,00",
                            unit_price="639,00",
                            total_price=None,
                        ),
                    ],
                )
            ],
            qr_code="00020126580014BR.GOV.BCB.PIX...",
        )
        preview = render_preview_text(receipt, chars_per_line=48)
        lines = preview.splitlines()
        # Deve exibir qtd + codigo + inicio nome + preco na 1a linha
        line_gb = next(l for l in lines if "GB1751" in l)
        self.assertTrue(line_gb.startswith("1   GB1751 "))
        self.assertTrue(line_gb.endswith("85,00"))
        self.assertLessEqual(len(line_gb), 48)
        # Deve calcular 2 x 639,00 = 1.278,00 na 1a linha
        line_mem = next(l for l in lines if "2058" in l)
        self.assertTrue(line_mem.startswith("2   2058 "))
        self.assertTrue(line_mem.endswith("1.278,00"))
        # QR Code truncado com '...' NAO pode ser renderizado
        self.assertNotIn("[ QR CODE ]", preview)

    def test_sanitize_recovers_curly_quote_json_corruption_and_company_block(self) -> None:
        receipt = ReceiptDocument(
            title="ORDEM DE SERVIÇO",
            subtitle="Ordem de Serviço",
            sections=[
                ReceiptSection(
                    heading="PRODUTOS",
                    items=[
                        ReceiptItem(
                            code="2717",
                            description="GABINETE PADRAO S/ FONTE GB1751/1752 HAYOM",
                            quantity="1,00",
                            unit_price='85,00\u201d,\n            "total_price": "85,00',
                            total_price=None,
                        ),
                        ReceiptItem(
                            code="532",
                            description="MEMORIA DDR4 8GB 3200MHZ KINGSTON",
                            quantity="2,00",
                            unit_price='639,00\u201d,\n            "total_price": "1.278,00',
                            total_price=None,
                        ),
                    ],
                    lines=[
                        TextLine(text="ELETROTECH ACCESSORY", align="center"),
                        TextLine(text="CNPJ: 18.098.667/0001-34 - I.E.: 105677361", align="center"),
                    ],
                )
            ],
        )
        warnings: list[str] = []
        sanitize_and_reconcile_receipt(receipt, [], warnings)
        self.assertEqual(receipt.sections[0].items[0].unit_price, "85,00")
        self.assertEqual(receipt.sections[0].items[0].total_price, "85,00")
        self.assertEqual(receipt.sections[0].items[1].unit_price, "639,00")
        self.assertEqual(receipt.sections[0].items[1].total_price, "1.278,00")
        self.assertEqual(len(receipt.sections[0].lines), 0)
        self.assertIn("ELETROTECH ACCESSORY", receipt.subtitle or "")

        preview = render_preview_text(receipt, 48)
        self.assertNotIn("total_price", preview)
        self.assertIn("1   2717 GABINETE", preview)
        self.assertTrue(any(l.startswith("1   2717") and l.endswith("85,00") for l in preview.splitlines()))
        self.assertTrue(any(l.startswith("2   532") and l.endswith("1.278,00") for l in preview.splitlines()))

    def test_sanitize_strips_arabic_multilingual_token_hallucination_from_prices(self) -> None:
        receipt = ReceiptDocument(
            title="Ordem de Serviço",
            sections=[
                ReceiptSection(
                    heading="PRODUTOS / SERVIÇOS",
                    items=[
                        ReceiptItem(
                            code="2717",
                            description="GABINETE PADRAO HAYOM",
                            quantity="1,00",
                            unit_price="85,00تاجير سيارات مع سائق في اسطنبول هي إحدى الخدمات",
                            total_price=None,
                        ),
                        ReceiptItem(
                            code="532",
                            description="MEMORIA DDR4 8GB KINGSTON",
                            quantity="2,00",
                            unit_price="639,00تاجير سيارات مع سائق في اسطنبول",
                            total_price=None,
                        ),
                    ],
                )
            ],
        )
        warnings: list[str] = []
        sanitize_and_reconcile_receipt(receipt, [], warnings)
        self.assertEqual(receipt.sections[0].items[0].unit_price, "85,00")
        self.assertEqual(receipt.sections[0].items[1].unit_price, "639,00")
        preview = render_preview_text(receipt, 48)
        self.assertNotIn("اسطنبول", preview)
        self.assertTrue(any(l.startswith("1   2717") and l.endswith("85,00") for l in preview.splitlines()))
        self.assertTrue(any(l.startswith("2   532") and l.endswith("1.278,00") for l in preview.splitlines()))

    def test_tcp_spooler_receives_pdf_and_ignores_empty_probe(self) -> None:
        async def run_scenario() -> list[tuple[bytes, str, str]]:
            received: list[tuple[bytes, str, str]] = []

            async def on_job(data: bytes, mime: str, filename: str) -> None:
                received.append((data, mime, filename))

            server = VirtualPrinterSpoolerServer("127.0.0.1", 19199, on_job)
            await server.start()
            self.assertTrue(server.is_running)

            try:
                # Sonda vazia (deve ser ignorada)
                _r1, w1 = await asyncio.open_connection("127.0.0.1", 19199)
                w1.close()
                await w1.wait_closed()

                # Envio real de PDF
                _r2, w2 = await asyncio.open_connection("127.0.0.1", 19199)
                w2.write(b"%PDF-1.7\n1 0 obj\n<<>>\nendobj\n%%EOF\n")
                await w2.drain()
                w2.close()
                await w2.wait_closed()

                await asyncio.sleep(0.25)
            finally:
                await server.stop()

            return received

        received_jobs = asyncio.run(run_scenario())
        self.assertEqual(len(received_jobs), 1)
        self.assertEqual(received_jobs[0][1], "application/pdf")
        self.assertTrue(received_jobs[0][2].endswith(".pdf"))


if __name__ == "__main__":
    unittest.main()
