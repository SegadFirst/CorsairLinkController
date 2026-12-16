; Instalador de Comet (Inno Setup 6.1 o superior).
; Lo genera installer\build.ps1: no se compila a mano.
;   /DAppVersion=1.5.0   versión
;   /DSourceDir=...      carpeta publicada (autocontenida, con el .NET dentro)

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif

[Setup]
AppId={{B3E0C7A4-5D2F-4C1E-9A57-6F3D2B8E1C40}
AppName=Comet
AppVersion={#AppVersion}
AppVerName=Comet {#AppVersion}
AppPublisher=SegadFirst
AppPublisherURL=https://github.com/SegadFirst/CorsairLinkController
AppSupportURL=https://github.com/SegadFirst/CorsairLinkController/issues
AppUpdatesURL=https://github.com/SegadFirst/CorsairLinkController/releases
DefaultDirName={autopf}\Comet
DefaultGroupName=Comet
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\CorsairLinkController.exe
SetupIconFile={#SourceDir}\Assets\app.ico
OutputBaseFilename=Comet-Setup-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; la app controla hardware: necesita administrador
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "startup"; Description: "Iniciar Comet con Windows (recomendado: mantiene los ventiladores y las luces)"
Name: "desktopicon"; Description: "Crear un acceso directo en el escritorio"
Name: "ffmpeg"; Description: "Instalar ffmpeg (para usar vídeos como fondo de la pantalla LCD; se descarga con winget)"; Check: WingetAvailable

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Comet"; Filename: "{app}\CorsairLinkController.exe"
Name: "{autodesktop}\Comet"; Filename: "{app}\CorsairLinkController.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\CorsairLinkController.exe"; Parameters: "--enable-startup"; Flags: runhidden; Tasks: startup; StatusMsg: "Configurando el arranque con Windows…"
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""winget install --id Gyan.FFmpeg -e --silent --accept-package-agreements --accept-source-agreements"""; Flags: runhidden; Tasks: ffmpeg; StatusMsg: "Instalando ffmpeg (puede tardar un minuto)…"
Filename: "{app}\CorsairLinkController.exe"; Description: "Abrir Comet"; Flags: nowait postinstall skipifsilent runasoriginaluser

[InstallDelete]
; the shortcuts of the app's old name
Type: files; Name: "{autoprograms}\CorsairLink Controller.lnk"
Type: files; Name: "{autodesktop}\CorsairLink Controller.lnk"

[UninstallRun]
Filename: "schtasks.exe"; Parameters: "/Delete /TN ""Comet"" /F"; Flags: runhidden; RunOnceId: "RemoveStartupTask"
Filename: "schtasks.exe"; Parameters: "/Delete /TN ""CorsairLink Controller"" /F"; Flags: runhidden; RunOnceId: "RemoveOldStartupTask"

[Code]
const
  WebView2Guid = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  WebView2Url = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703';
  UserDataDir = '{commonappdata}\FanControl.CorsairLink';

function WingetAvailable: Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\cmd.exe'), '/c winget --version', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

function WebView2Installed: Boolean;
var
  Version: String;
begin
  Result := False;
  if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\' + WebView2Guid, 'pv', Version) or
     RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\' + WebView2Guid, 'pv', Version) or
     RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\' + WebView2Guid, 'pv', Version) then
    Result := (Version <> '') and (Version <> '0.0.0.0');
end;

procedure StopApp;
var
  Code: Integer;
begin
  // primero con educación (cierra las ventanas y libera los controladores), después a la fuerza
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM CorsairLinkController.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(2500);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM CorsairLinkController.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopApp;
  Result := '';
end;

{ El instalador de WebView2 (Microsoft) se descarga y solo se ejecuta si está firmado por Microsoft. }
procedure InstallWebView2;
var
  Installer, Check: String;
  Code: Integer;
begin
  if WebView2Installed then
    Exit;

  WizardForm.StatusLabel.Caption := 'Descargando el componente WebView2 de Microsoft…';
  try
    DownloadTemporaryFile(WebView2Url, 'MicrosoftEdgeWebview2Setup.exe', '', nil);
  except
    MsgBox('No se pudo descargar WebView2 (hace falta conexión a internet). La app no abrirá su ventana hasta que lo instales desde https://developer.microsoft.com/microsoft-edge/webview2/', mbError, MB_OK);
    Exit;
  end;

  Installer := ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe');
  Check := '-NoProfile -ExecutionPolicy Bypass -Command "$s = Get-AuthenticodeSignature -LiteralPath ''' + Installer + '''; if ($s.Status -eq ''Valid'' -and $s.SignerCertificate.Subject -match ''Microsoft Corporation'') { exit 0 } else { exit 1 }"';
  if not Exec('powershell.exe', Check, '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
  begin
    MsgBox('El archivo descargado no tiene la firma de Microsoft: no se ha ejecutado. Instala WebView2 a mano desde https://developer.microsoft.com/microsoft-edge/webview2/', mbError, MB_OK);
    Exit;
  end;

  WizardForm.StatusLabel.Caption := 'Instalando WebView2…';
  Exec(Installer, '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    InstallWebView2;
end;

function InitializeUninstall: Boolean;
begin
  StopApp;
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and DirExists(ExpandConstant(UserDataDir)) and (not UninstallSilent) then
    if MsgBox('¿Borrar también tu configuración (curvas, iluminación, diseños de la pantalla y registros)?' + #13#10 + ExpandConstant(UserDataDir) + #13#10#13#10 + 'Si piensas volver a instalar la app, elige No.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant(UserDataDir), True, True, True);
end;
