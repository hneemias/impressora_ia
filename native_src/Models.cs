using System;
using System.Collections.Generic;

namespace ImpressoraIA
{
    public class KeyValueField
    {
        public string label { get; set; }
        public string value { get; set; }

        public KeyValueField()
        {
            label = "";
            value = "";
        }

        public KeyValueField(string l, string v)
        {
            label = l ?? "";
            value = v ?? "";
        }
    }

    public class ReceiptItem
    {
        public string code { get; set; }
        public string description { get; set; }
        public string quantity { get; set; }
        public string unit_price { get; set; }
        public string total_price { get; set; }
        public string details { get; set; }

        public ReceiptItem()
        {
            description = "";
        }
    }

    public class TextLine
    {
        public string text { get; set; }
        public string align { get; set; }
        public bool bold { get; set; }
        public string size { get; set; }

        public TextLine()
        {
            text = "";
            align = "left";
            bold = false;
            size = "normal";
        }
    }

    public class ReceiptSection
    {
        public string heading { get; set; }
        public List<ReceiptItem> items { get; set; }
        public List<TextLine> lines { get; set; }

        public ReceiptSection()
        {
            items = new List<ReceiptItem>();
            lines = new List<TextLine>();
        }
    }

    public class TotalRow
    {
        public string label { get; set; }
        public string value { get; set; }
        public bool highlight { get; set; }

        public TotalRow()
        {
            label = "";
            value = "";
            highlight = false;
        }
    }

    public class ReceiptDocument
    {
        public string document_type { get; set; }
        public string title { get; set; }
        public string subtitle { get; set; }
        public List<KeyValueField> metadata { get; set; }
        public List<ReceiptSection> sections { get; set; }
        public List<TotalRow> totals { get; set; }
        public List<string> footer_lines { get; set; }
        public string qr_code { get; set; }
        public string ai_notes { get; set; }

        public ReceiptDocument()
        {
            document_type = "Documento";
            title = "";
            metadata = new List<KeyValueField>();
            sections = new List<ReceiptSection>();
            totals = new List<TotalRow>();
            footer_lines = new List<string>();
            ai_notes = "";
        }
    }

    public class PromptProfile
    {
        public string id { get; set; }
        public string name { get; set; }
        public string description { get; set; }
        public string instructions { get; set; }
        public ReceiptDocument reference_example { get; set; }
        public string reference_source_job_id { get; set; }

        public PromptProfile()
        {
            id = "";
            name = "";
            description = "";
            instructions = "";
        }
    }

    public class GeneratedProfileDraft
    {
        public string name { get; set; }
        public string description { get; set; }
        public string instructions { get; set; }
        public ReceiptDocument reference_example { get; set; }

        public GeneratedProfileDraft()
        {
            name = "";
            description = "";
            instructions = "";
            reference_example = new ReceiptDocument();
        }
    }

    public class AppConfig
    {
        public string gemini_api_key { get; set; }
        public string gemini_model { get; set; }
        public string virtual_printer_name { get; set; }
        public string target_printer { get; set; }
        public string listen_host { get; set; }
        public int listen_port { get; set; }
        public int web_port { get; set; }
        public int paper_width_mm { get; set; }
        public int chars_per_line { get; set; }
        public string encoding { get; set; }
        public bool auto_cut { get; set; }
        public int feed_lines { get; set; }
        public bool auto_print { get; set; }
        public bool open_cash_drawer { get; set; }
        public bool tray_notifications { get; set; }
        public string active_profile_id { get; set; }
        public string skipped_update_version { get; set; }
        public List<PromptProfile> profiles { get; set; }

        public AppConfig()
        {
            gemini_api_key = "";
            gemini_model = "gemini-flash-latest";
            virtual_printer_name = "Impressora IA";
            target_printer = "";
            listen_host = "127.0.0.1";
            listen_port = 9100;
            web_port = 8765;
            paper_width_mm = 80;
            chars_per_line = 48;
            encoding = "cp860";
            auto_cut = true;
            feed_lines = 4;
            auto_print = false;
            open_cash_drawer = false;
            tray_notifications = true;
            active_profile_id = "cupom_padrao";
            skipped_update_version = "";
            profiles = new List<PromptProfile>();
        }
    }

    public class PrintJob
    {
        public string id { get; set; }
        public string created_at { get; set; }
        public string updated_at { get; set; }
        public string source { get; set; }
        public string original_filename { get; set; }
        public string mime_type { get; set; }
        public int raw_size_bytes { get; set; }
        public string status { get; set; }
        public string profile_id { get; set; }
        public string profile_name { get; set; }
        public string target_printer { get; set; }
        public string model_used { get; set; }
        public int? duration_ms { get; set; }
        public ReceiptDocument receipt { get; set; }
        public string preview_text { get; set; }
        public List<string> warnings { get; set; }
        public string error_code { get; set; }
        public string error_title { get; set; }
        public string error_message { get; set; }
        public string error_hint { get; set; }
        public string error_technical { get; set; }
        public string printed_at { get; set; }

        public PrintJob()
        {
            id = "";
            source = "virtual_printer";
            original_filename = "";
            mime_type = "application/pdf";
            status = "received";
            profile_id = "cupom_padrao";
            profile_name = "";
            target_printer = "";
            model_used = "";
            preview_text = "";
            warnings = new List<string>();
        }
    }
}
