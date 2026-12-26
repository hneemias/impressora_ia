# Impressora IA — Conversor de Relatórios A4 para Térmica com Gemini

Middleware local para Windows que simula uma impressora virtual (`Impressora IA`), intercepta relatórios A4 enviados pelo ERP, envia para o **Google Gemini** reestruturar no formato térmico (80mm ou 58mm) e despacha os comandos **ESC/POS** diretamente para sua impressora térmica real (ex: Tanca TP-620, Elgin i9, Epson, Bematech).

## Como funciona

1. **Captura nativa sem driver de terceiros**: utiliza o driver nativo `Microsoft Print To PDF` do Windows apontado para uma porta TCP local (`127.0.0.1:9100`). O ERP imprime normalmente na **Impressora IA** e o Windows entrega o PDF direto para este app.
2. **Transformação inteligente via Gemini**: usa `google-genai` com saída estruturada (JSON + validação numérica) e perfis de prompt editáveis para adaptar relatórios A4 sem alterar valores financeiros.
3. **Impressão térmica ESC/POS**: renderiza preview fiel na tela e envia bytes RAW (`win32print`) para a impressora térmica selecionada, com suporte a acentos PT-BR (`CP860`), negrito, tamanho duplo, QR Code nativo e guilhotina.

## Como executar

Clique duas vezes em `iniciar.bat` (abre na bandeja do Windows + painel web em `http://127.0.0.1:8765`), ou pelo terminal:

```powershell
.\.venv\Scripts\python.exe -m app.main
```

## Primeiros passos no painel

1. Abra a aba **Configurações & Impressoras**.
2. Cole sua **Gemini API Key** e clique em **Testar Conexão**.
3. Clique em **Instalar Impressora Virtual (Admin)** para registrar a `Impressora IA` no Windows.
4. Escolha sua impressora térmica real (ex: `Tanca TP-620`) e clique em **Imprimir Teste Térmico**.
5. Volte para **Fila & Preview**: arraste um PDF de teste ou imprima direto do seu ERP na `Impressora IA`.
