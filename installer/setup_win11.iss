#define MyAppName "Impressora IA"
#define MyAppVersion "1.4.4"
#define MyAppPublisher "Hneemias Souza Barbosa"
#define MyAppEmail "hneemias.barbosa@gmail.com"
#define MyAppExeName "ImpressoraIA.exe"

[Setup]
AppId={{8E7C3C2A-9D1A-4D2B-A9F5-11A001001100}
AppName={#MyAppName} (Windows 10/11)
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppSupportURL=mailto:{#MyAppEmail}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=ImpressoraIA_Win11_Setup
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
Source: "scripts_win11\*"; DestDir: "{app}\scripts"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; AppUserModelID: "ImpressoraIA.Desktop"
Name: "{group}\Desinstalar {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; AppUserModelID: "ImpressoraIA.Desktop"; Tasks: desktopicon

[Registry]
Root: HKLM; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ImpressoraIA"; ValueData: """{app}\{#MyAppExeName}"" --no-browser"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\install_virtual_printer.ps1"" -PrinterName ""Impressora IA"" -PortNumber 9100 -Silent"; StatusMsg: "Configurando impressora virtual 'Impressora IA'..."; Flags: runhidden waituntilterminated; Tasks: installprinter
Filename: "{app}\{#MyAppExeName}"; Description: "Abrir {#MyAppName} agora"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/F /IM {#MyAppExeName}"; Flags: runhidden; RunOnceId: "KillApp"
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\uninstall_virtual_printer.ps1"" -PrinterName ""Impressora IA"" -PortNumber 9100 -Silent"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveVirtualPrinter"
