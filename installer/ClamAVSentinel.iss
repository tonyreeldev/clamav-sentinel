; Instalador de ClamAV Sentinel para Windows (Inno Setup 6).
; Se compila con scripts/build-installer.ps1, que publica la app y pasa la versión.
; Instalación por usuario (sin permisos de administrador): la app, el tiempo real y las tareas programadas corren con
; la cuenta del usuario. ClamAV no viene incluido: si falta, el Panel general explica cómo instalarlo.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\win-x64"
#endif

#define AppName "ClamAV Sentinel"
#define AppExe "ClamAVSentinel.exe"
#define AppAumid "TonyReel.ClamAVSentinel"
#define KofiUrl "https://ko-fi.com/tonyreel"

[Setup]
AppId={{B6E2D4A1-7C3F-4E8B-9A15-3D2C8F6E0B47}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Tony Reel
AppPublisherURL=https://github.com/tonyreeldev
AppSupportURL={#KofiUrl}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=ClamAVSentinel-{#AppVersion}-setup-x64
SetupIconFile=..\src\ClamAVSentinel.App\Assets\app.ico
WizardImageFile=wizard-large.bmp,wizard-large@2x.bmp
WizardSmallImageFile=wizard-small.bmp,wizard-small@2x.bmp
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
es.WelcomeLabel1=Bienvenido a [name]
es.WelcomeLabel2=Este asistente instalará [name/ver] en tu equipo.%n%nClamAV Sentinel analiza tus archivos con ClamAV, vigila en tiempo real las carpetas donde llegan las descargas y corre análisis programados. Si ya tienes un antivirus activo (como Microsoft Defender), trabaja como complemento y te avisa si se apaga.%n%nEs software libre y gratuito. Si te sirve, puedes apoyarlo con un café en Ko-fi.
en.WelcomeLabel1=Welcome to [name]
en.WelcomeLabel2=This wizard will install [name/ver] on your computer.%n%nClamAV Sentinel scans your files with ClamAV, watches the folders where downloads arrive in real time and runs scheduled scans. If you already have an active antivirus (such as Microsoft Defender), it works as a complement and warns you if it is turned off.%n%nIt is free and open-source software. If you find it useful, you can support it with a coffee on Ko-fi.
es.FinishedLabel=Se instaló [name] en tu equipo. La primera vez que lo abras verás una bienvenida con lo que conviene saber.%n%nSi ClamAV aún no está instalado, el Panel general te dirá cómo hacerlo.
en.FinishedLabel=[name] has been installed. The first time you open it you will see a welcome with what is worth knowing.%n%nIf ClamAV is not installed yet, the Dashboard will tell you how.

[CustomMessages]
es.DesktopIcon=Crear un acceso directo en el escritorio
en.DesktopIcon=Create a desktop shortcut
es.Shortcuts=Accesos directos:
en.Shortcuts=Shortcuts:
es.OpenApp=Abrir ClamAV Sentinel
en.OpenApp=Open ClamAV Sentinel
es.Kofi=¿Te sirve? Invítame un café en Ko-fi ↗
en.Kofi=Find it useful? Buy me a coffee on Ko-fi ↗

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:Shortcuts}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
; Mismo nombre y AUMID que el acceso directo que crea la app para sus notificaciones: así no se duplica.
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; AppUserModelID: "{#AppAumid}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:OpenApp}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Cierra la app como "Salir" (apaga el tiempo real y su clamd); si no responde, la cierra a la fuerza.
Filename: "{app}\{#AppExe}"; Parameters: "--exit"; Flags: runhidden waituntilterminated; RunOnceId: "SalirSentinel"
Filename: "{sys}\taskkill.exe"; Parameters: "/IM {#AppExe} /F"; Flags: runhidden; RunOnceId: "CerrarSentinel"
; Quita los análisis programados de la app del Programador de tareas (carpeta \ClamAV Sentinel\).
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""Get-ScheduledTask -TaskPath '\ClamAV Sentinel\' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false"""; Flags: runhidden; RunOnceId: "QuitarProgramados"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Registry]
; Al desinstalar: quita el inicio con el sistema y el registro de notificaciones. La cuarentena, el historial y los
; ajustes (en %LOCALAPPDATA%\ClamAV Sentinel) se conservan: la cuarentena puede tener archivos que quieras recuperar.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#AppName}"; Flags: uninsdeletevalue dontcreatekey
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\{#AppAumid}"; Flags: uninsdeletekey dontcreatekey

[Code]
// Enlace de Ko-fi en la página de bienvenida y en la final.
procedure OpenKofi(Sender: TObject);
var
  ErrorCode: Integer;
begin
  ShellExecAsOriginalUser('open', '{#KofiUrl}', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

procedure AddKofiLink(Page: TNewNotebookPage; Left: Integer);
var
  Link: TNewStaticText;
begin
  Link := TNewStaticText.Create(WizardForm);
  Link.Parent := Page;
  Link.Caption := CustomMessage('Kofi');
  Link.Cursor := crHand;
  Link.Font.Color := $5B5EFF; { #FF5E5B en BGR }
  Link.Font.Style := [fsBold, fsUnderline];
  Link.OnClick := @OpenKofi;
  Link.Left := Left;
  Link.Top := Page.Height - Link.Height - ScaleY(16);
end;

procedure InitializeWizard();
begin
  // El texto de bienvenida ocupa toda la página: se acorta para dejar el enlace abajo.
  WizardForm.WelcomeLabel2.Height := WizardForm.WelcomeLabel2.Height - ScaleY(36);
  AddKofiLink(WizardForm.WelcomePage, WizardForm.WelcomeLabel2.Left);
  AddKofiLink(WizardForm.FinishedPage, WizardForm.FinishedLabel.Left);
end;
