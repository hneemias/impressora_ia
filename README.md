# Impressora IA — Conversor de Relatórios A4 para Térmica com Gemini

Middleware local para Windows que simula uma impressora virtual (**`Impressora IA`**), intercepta relatórios A4 enviados por ERPs ou outros sistemas, envia o documento para o **Google Gemini** reestruturar no formato de bobina térmica (**80mm** ou **58mm**) e despacha os comandos **ESC/POS** diretamente para a impressora térmica física (Tanca, Elgin, Epson, Bematech, Daruma, Sweda, etc.).

## Baixar para Windows (Usuários Finais)

Não precisa instalar Python nem configurar ambiente de desenvolvimento:

- **[Baixar Última Versão (Releases)](https://github.com/hneemias/impressora_ia/releases/latest)**
  - **Windows 10 / 11 (64-bit):** baixe `ImpressoraIA_Win11_Setup.exe`
  - **Windows 7 SP1 (32/64-bit):** baixe `ImpressoraIA_Win7_32_64_Setup.exe` *(requer .NET Framework 4.6.2+ / 4.8)*

---

## Sumário

- [Visão Geral da Arquitetura](#visão-geral-da-arquitetura)
- [Principais Recursos](#principais-recursos)
- [Instalação Rápida (Usuários Finais)](#instalação-rápida-usuários-finais)
- [Primeiros Passos no Painel](#primeiros-passos-no-painel)
- [Desenvolvimento e Execução em Python](#desenvolvimento-e-execução-em-python)
- [Compilação dos Executáveis e Instaladores (.NET)](#compilação-dos-executáveis-e-instaladores-net)
- [Estrutura do Projeto](#estrutura-do-projeto)
- [Endpoints da API Local](#endpoints-da-api-local)
- [Testes](#testes)
- [Autor](#autor)

---

## Visão Geral da Arquitetura

O projeto possui **duas implementações de backend** equivalentes que compartilham o mesmo frontend web (`static/`) e os mesmos contratos de API:

1. **Versão Nativa Windows (`native_src/` — C# / .NET Framework 4.x AnyCPU)**
   - Compilada para `build_output/ImpressoraIA.exe` e distribuída nos instaladores em `dist/`.
   - **Não depende de Python** nem de servidor HTTP privilegiado (`HttpServer` usa `TcpListener` puro).
   - Compatível com **Windows 10/11** e **Windows 7 SP1 (32/64-bit)** (com suporte explícito a TLS 1.2 para a API do Gemini).

2. **Versão Python (`app/` — FastAPI + Uvicorn)**
   - Ideal para desenvolvimento local, depuração e execução via `iniciar.bat` ou `python -m app.main`.

### Fluxo de Processamento

```text
ERP / Sistema (Relatório A4)
        │
        ▼  Imprime na "Impressora IA"
Spooler do Windows
  ├─ Win 10/11: driver "Microsoft Print To PDF" ──► PDF
  └─ Win 7:     driver PostScript (ntprint.inf) ──► Ghostscript (gswin32c.exe) ──► PDF
        │
        ▼  Porta TCP RAW 127.0.0.1:9100
SpoolerServer (limpa cabeçalhos PJL e detecta PDF / PNG / JPG / PS / TXT)
        │
        ▼  Google Gemini API (responseSchema -> ReceiptDocument JSON)
AI Processor + Validação Numérica
        │
        ├──► Painel Web (http://127.0.0.1:8765) via SSE (/api/events)
        │      └─ Revisão manual, reprocessamento, fixação de layout
        │
        ▼  Conversão binária ESC/POS (CP860 / CP850 / CP1252 / ASCII)
Winspool / win32print (RAW) ──► Impressora Térmica Real (80mm / 58mm)
```

---

## Principais Recursos

- **Captura nativa sem driver de terceiros pago**:
  - No Windows 10/11 utiliza `Microsoft Print To PDF` apontado para a porta local `IAPrintPort_9100` (`127.0.0.1:9100`).
  - No Windows 7 utiliza drivers PostScript nativos (`MS Publisher Imagesetter` / `ntprint.inf`) com conversão automática PS → PDF via Ghostscript 32-bit embutido.
- **Saída Estruturada & Fidelidade Numérica**:
  - Usa `responseSchema` no Gemini (`temperature=0.0`) para preencher o objeto `ReceiptDocument` (`title`, `subtitle`, `metadata`, `sections`, `totals`, `footer_lines`, `qr_code`).
  - Compara automaticamente a soma dos itens com o total destacado e exibe alertas caso haja divergência.
- **Fallback Automático de Modelo Gemini**:
  - Se o modelo configurado estiver indisponível ou descontinuado para a chave informada, consulta os modelos disponíveis e alterna automaticamente para um modelo compatível (`gemini-flash-latest`, `gemini-flash-lite-latest`, `gemini-pro-latest`, etc.).
- **Criador de Layout com IA (`/criar-layout`) & Fixação de Molde**:
  - Envie um PDF, imagem ou texto de exemplo e a IA cria um perfil completo com instruções reutilizáveis e `reference_example` fixado.
  - Qualquer cupom aprovado na fila também pode ser fixado como molde oficial de um perfil (*Pin Template*), travando rótulos, ordem dos campos e seções em impressões futuras.
- **Renderização ESC/POS Completa**:
  - Suporte a bobinas de **80mm** (padrão 48 colunas) e **58mm** (32 colunas), acentuação PT-BR (`cp860`, `cp850`, `cp1252`, `ascii_clean`), negrito, altura dupla, tamanho duplo, QR Code nativo (`GS ( k`), avanço configurável, corte parcial e abertura de gaveta.
- **Bandeja do Windows & Painel SPA em Tempo Real**:
  - Ícone na área de notificação (*System Tray*), tema claro/escuro, upload manual de arquivos e atualização instantânea da fila via Server-Sent Events (SSE).

---

## Instalação Rápida (Usuários Finais)

Os instaladores prontos ficam em `dist/` e já incluem o executável nativo `ImpressoraIA.exe`, a interface web e os scripts da impressora virtual:

| Sistema Operacional | Instalador | Driver Virtual Utilizado | Pré-requisitos |
| :--- | :--- | :--- | :--- |
| **Windows 10 / 11 (64-bit)** | `dist/ImpressoraIA_Win11_Setup.exe` | `Microsoft Print To PDF` | Recurso *Imprimir para PDF da Microsoft* ativo (padrão do Windows) |
| **Windows 7 SP1 (32/64-bit)** | `dist/ImpressoraIA_Win7_32_64_Setup.exe` | PostScript nativo + Ghostscript 32-bit embutido | Microsoft `.NET Framework 4.6.2+` (recomendado `4.8`) para TLS 1.2 |

> **Observação sobre dados:** Na versão nativa (`.exe`), configurações, logs e histórico de impressões são salvos em `%LocalAppData%\ImpressoraIA`. Para rodar em modo portátil, crie um arquivo vazio chamado `.portable` na mesma pasta do `ImpressoraIA.exe` para que ele salve na subpasta `data/`.

---

## Primeiros Passos no Painel

Ao iniciar o aplicativo, o painel web abre em `http://127.0.0.1:8765` com 5 seções: **Fila & Preview** (`/fila`), **Criar Layout (IA)** (`/criar-layout`), **Perfis de IA** (`/perfis`), **Configurações** (`/configuracoes`) e **Sobre & Apoiar** (`/sobre`).

1. Acesse **Configurações** (`/configuracoes`).
2. Cole sua **Gemini API Key** e clique em **Testar Conexão** (o botão de listar modelos preenche automaticamente os modelos disponíveis para a sua chave).
3. Caso o instalador ainda não tenha criado a impressora, clique em **Instalar Impressora Virtual (Admin)** e aceite a solicitação UAC do Windows.
4. Selecione sua **impressora térmica física** de destino, ajuste largura (`80mm` / `58mm`), colunas e codificação (`cp860` padrão para Tanca/Elgin/Epson/Bematech) e clique em **Imprimir Teste Térmico**.
5. Em **Fila & Preview** (`/fila`), arraste um PDF/imagem para testar ou imprima diretamente do seu ERP selecionando a **`Impressora IA`**. Use o seletor no topo para alternar entre **Revisar antes** e **Impressão automática**.

---

## Desenvolvimento e Execução em Python

### Pré-requisitos
- Windows 10/11 (ou Windows 7 com Python compatível)
- Python 3.10+

### Configuração do ambiente

```powershell
python -m venv .venv
.\.venv\Scripts\pip install -r requirements.txt
```

Opcionalmente, crie um `.env` na raiz (ignorado pelo Git) com sua chave:

```env
GEMINI_API_KEY=sua_chave_aqui
```

### Executando

Clique duas vezes em `iniciar.bat` ou execute via terminal:

```powershell
.\.venv\Scripts\python.exe -m app.main
```

Opções de linha de comando suportadas (tanto em `app.main` quanto em `ImpressoraIA.exe`):
- `--no-browser`: não abre o navegador automaticamente ao iniciar.
- `--no-tray`: executa sem ícone na bandeja do sistema.
- `--port <numero>`: sobrescreve a porta do painel web (padrão `8765`).

---

## Compilação dos Executáveis e Instaladores (.NET)

### Pré-requisitos de Build
- **Compilador C# (.NET Framework 4.x)**: `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`
- **Inno Setup 6**: `ISCC.exe` instalado no caminho padrão (`%LOCALAPPDATA%\Programs\Inno Setup 6\` ou `Program Files`)

### Gerando executável e instaladores

```powershell
.\build_installers.ps1
```

O script executa 3 etapas:
1. Compila `native_src/*.cs` em `build_output/ImpressoraIA.exe` (`/platform:anycpu /target:winexe`).
2. Gera `dist/ImpressoraIA_Win11_Setup.exe` a partir de `installer/setup_win11.iss`.
3. Gera `dist/ImpressoraIA_Win7_32_64_Setup.exe` a partir de `installer/setup_win7.iss`.

### Checklist para Publicar Nova Versão (Release)

Antes de rodar `.\build_installers.ps1` e publicar uma nova tag `vX.Y.Z`:
1. Atualize `CurrentVersion` em `native_src/UpdateChecker.cs` (ex.: `"1.0.1"`).
2. Atualize `MyAppVersion` em `installer/setup_win11.iss` e `installer/setup_win7.iss` (ex.: `"1.0.1"`).
3. Rode `.\build_installers.ps1` para gerar o novo `ImpressoraIA.exe` e os instaladores em `dist/`.
4. Faça o commit e push na `main`, depois crie e envie a tag:
   ```powershell
   git tag v1.0.1
   git push origin v1.0.1
   ```
   O workflow `.github/workflows/release.yml` publicará automaticamente o novo Release e notificará os usuários via auto-update.

---

## Estrutura do Projeto

```text
Impressora IA/
├── app/                         # Backend Python (FastAPI)
│   ├── main.py                  # Ponto de entrada, CLI, logging e Uvicorn
│   ├── server.py                # Rotas REST, upload multipart, SSE e SPA
│   ├── spooler_server.py        # Servidor TCP RAW (porta 9100) e parser PJL/PDF
│   ├── ai_processor.py          # Cliente Google Gemini, fallback de modelo e validação
│   ├── thermal_renderer.py      # Preview em texto e gerador binário ESC/POS
│   ├── printer_manager.py       # Enumeração/envio RAW (win32print) e scripts UAC
│   ├── job_manager.py           # Fila de impressões, persistência e eventos SSE
│   ├── config.py                # Carga/salvamento de config.json e perfis padrão
│   ├── schemas.py               # Modelos Pydantic (ReceiptDocument, AppConfig, PrintJob)
│   └── tray.py                  # Ícone na bandeja do Windows (pystray)
├── native_src/                  # Port nativo em C# (.NET Framework 4.x)
│   ├── Program.cs               # Single-instance, TLS 1.2, TrayIcon e inicialização
│   ├── HttpServer.cs            # Servidor HTTP + SSE + parser multipart sobre TcpListener
│   ├── SpoolerServer.cs         # Servidor TCP RAW (9100) com conversão PS -> PDF
│   ├── GhostscriptConverter.cs  # Invocação do gswin32c.exe para PostScript (Win7)
│   ├── GeminiClient.cs          # Cliente REST v1beta do Gemini com responseSchema
│   ├── ThermalRenderer.cs       # Preview e renderizador ESC/POS nativo
│   ├── PrinterManager.cs        # P/Invoke em winspool.drv e elevação UAC
│   ├── JobManager.cs            # Fila, persistência em disco e broadcast SSE
│   ├── ConfigStore.cs           # Persistência em %LocalAppData%\ImpressoraIA (ou .portable)
│   └── Models.cs                # Classes de domínio serializáveis
├── static/                      # Interface web SPA (HTML/CSS/JS vanilla)
│   ├── index.html
│   ├── app.js
│   ├── styles.css
│   └── pix-qrcode.svg
├── installer/                   # Scripts Inno Setup e PowerShell por versão do Windows
│   ├── setup_win11.iss
│   ├── setup_win7.iss
│   ├── scripts_win11/
│   └── scripts_win7/
├── scripts/                     # Scripts PowerShell para instalação local da impressora
├── build_assets/                # Ícone (app.ico) e Ghostscript 32-bit (gs_win32/)
├── build_output/                # Saída do executável compilado (ImpressoraIA.exe)
├── dist/                        # Instaladores gerados (Win11 e Win7 32/64-bit)
├── tests/                       # Testes unitários da pipeline
├── build_installers.ps1         # Script de build completo (.exe + instaladores)
├── iniciar.bat                  # Atalho para iniciar a versão Python
└── requirements.txt             # Dependências Python
```

---

## Endpoints da API Local

| Método | Rota | Descrição |
| :--- | :--- | :--- |
| `GET` | `/api/status` | Estado do spooler TCP, impressora virtual, destino e configuração Gemini |
| `GET` / `PUT` | `/api/config` | Lê ou atualiza `AppConfig` (reinicia spooler se host/porta mudarem) |
| `GET` | `/api/printers` | Lista impressoras do Windows e status da impressora virtual |
| `POST` | `/api/virtual-printer/install` | Executa script PowerShell (UAC) para instalar a impressora virtual |
| `POST` | `/api/virtual-printer/uninstall` | Executa script PowerShell (UAC) para remover a impressora virtual |
| `POST` | `/api/test-gemini` | Testa chave da API e modelo (com fallback automático) |
| `POST` | `/api/gemini-models` | Lista modelos compatíveis com `generateContent` para a chave |
| `POST` | `/api/test-print` | Envia cupom de teste ESC/POS para a impressora térmica selecionada |
| `GET` / `DELETE` | `/api/jobs` | Lista todos os jobs da fila ou limpa o histórico |
| `POST` | `/api/jobs/upload` | Envia manualmente um PDF/imagem/texto para processamento |
| `POST` | `/api/jobs/{id}/print` | Despacha o cupom processado para a impressora térmica |
| `POST` | `/api/jobs/{id}/reprocess` | Reprocessa o arquivo original com outro perfil ou instrução |
| `POST` | `/api/jobs/{id}/pin-template` | Fixa o layout do job como modelo oficial (`reference_example`) do perfil |
| `GET` / `DELETE` | `/api/jobs/{id}/original` / `/api/jobs/{id}` | Baixa o arquivo original ou exclui o job |
| `POST` | `/api/profiles/generate-from-file` | Gera rascunho de perfil + molde térmico a partir de arquivo modelo |
| `POST` | `/api/profiles/save-generated` | Salva o perfil gerado na configuração |
| `DELETE` | `/api/profiles/{id}/reference` | Remove o molde fixado de um perfil |
| `POST` | `/api/preview/print-draft` | Imprime um rascunho de layout direto na térmica para validação |
| `GET` | `/api/events` | Stream SSE (`text/event-stream`) de atualizações em tempo real |

---

## Testes

Os testes unitários cobrem detecção de PDF com cabeçalho PJL, largura de colunas do preview, comandos ESC/POS (init, corte parcial, QR Code), validação numérica, contrato de layout fixado no prompt e recepção TCP no spooler:

```powershell
.\.venv\Scripts\python.exe -m unittest discover -s tests -v
```

---

## Autor

**Hneemias Souza Barbosa** — `hneemias.barbosa@gmail.com`
