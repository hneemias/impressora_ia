#define MyAppName "Impressora IA"
#define MyAppVersion "1.4.4"
#define MyAppPublisher "Hneemias Souza Barbosa"
#define MyAppEmail "hneemias.barbosa@gmail.com"
#define MyAppExeName "ImpressoraIA.exe"

[Setup]
AppId={{8E7C3C2A-9D1A-4D2B-A9F5-11A001000700}
AppName={#MyAppName} (Windows 7 32/64-bit)
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppSupportURL=mailto:{#MyAppEmail}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
; Compativel com Windows 7 SP1 (6.1.7601) 32-bit e 64-bit, alem de Win8/10/11
MinVersion=6.1sp1
OutputDir=..\dist
OutputBaseFilename=ImpressoraIA_Win7_32_64_Setup
SetupIconFile=..\build_assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na Área de Trabalho"; GroupDescription: "Atalhos adicionais:"
Name: "startup"; Description: "Iniciar automaticamente junto com o Windows"; GroupDescription: "Inicialização:"; Flags: checkedonce
Name: "installprinter"; Description: "Instalar e configurar a impressora virtual 'Impressora IA' automaticamente"; GroupDescription: "Impressora Virtual:"; Flags: checkedonce

[Files]
Source: "..\build_output\ImpressoraIA.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\build_output\zxing.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\static\*"; DestDir: "{app}\static"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\build_assets\gs_win32\*"; DestDir: "{app}\gs"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "scripts_win7\*"; DestDir: "{app}\scripts"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; AppUserModelID: "ImpressoraIA.Desktop"
Name: "{group}\Desinstalar {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; AppUserModelID: "ImpressoraIA.Desktop"; Tasks: desktopicon

[Registry]
Root: HKLM; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ImpressoraIA"; ValueData: """{app}\{#MyAppExeName}"" --no-browser"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\install_virtual_printer.ps1"" -PrinterName ""Impressora IA"" -PortNumber 9100 -Silent"; StatusMsg: "Configurando impressora virtual 'Impressora IA' (Windows 7)..."; Flags: runhidden waituntilterminated; Tasks: installprinter
Filename: "{app}\{#MyAppExeName}"; Description: "Abrir {#MyAppName} agora"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/F /IM {#MyAppExeName}"; Flags: runhidden; RunOnceId: "KillApp"
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\uninstall_virtual_printer.ps1"" -PrinterName ""Impressora IA"" -PortNumber 9100 -Silent"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveVirtualPrinter"

[Code]
function InitializeSetup(): Boolean;
var
  ReleaseVer: Cardinal;
begin
  Result := True;
  { Verifica se .NET Framework 4.6.2+ (Release >= 394802) esta instalado para suporte a TLS 1.2 no Win7 }
  if (not RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', ReleaseVer)) or (ReleaseVer < 394802) then
  begin
    if MsgBox(
      'Este computador precisa do Microsoft .NET Framework 4.8 (ou 4.6.2+) instalado para o Impressora IA conectar na API do Gemini.' + #13#10 + #13#10 +
      'Deseja continuar a instalação mesmo assim? (Recomendamos instalar o .NET Framework 4.8 para Windows 7 SP1 caso o app não abra.)',
      mbConfirmation, MB_YESNO) = IDNO then
    begin
      Result := False;
    end;
  end;
end;
