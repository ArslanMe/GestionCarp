; Instalador de GestionCarp (Inno Setup 6).
; Lo compila GitHub Actions:  iscc /DAppVersion=0.1.N installer\GestionCarp.iss
; Instala para el usuario actual (sin permisos de administrador) en %LocalAppData%\Programs\GestionCarp,
; así la propia app puede actualizarse sola igual que la versión portable.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

[Setup]
; No cambiar nunca: identifica la app para actualizar e instalar encima.
AppId={{6CBBB277-81D3-4484-8511-3C5D4535DA11}
AppName=GestionCarp
AppVersion={#AppVersion}
AppVerName=GestionCarp {#AppVersion}
AppPublisher=Raudel Camacho
AppPublisherURL=https://github.com/ArslanMe/GestionCarp
AppSupportURL=https://github.com/ArslanMe/GestionCarp/issues
AppUpdatesURL=https://github.com/ArslanMe/GestionCarp/releases
AppCopyright=© 2026 Raudel Camacho
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\GestionCarp
DisableDirPage=auto
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\publish
OutputBaseFilename=GestionCarp-Setup
SetupIconFile=..\src\GestionCarp.App\Assets\app.ico
UninstallDisplayIcon={app}\GestionCarp.exe
UninstallDisplayName=GestionCarp
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 1809 o posterior (lo que necesita el reconocimiento de texto).
MinVersion=10.0.17763
; Si GestionCarp está abierto (o en la bandeja), se cierra antes de instalar.
CloseApplications=force
RestartApplications=no

[Languages]
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[CustomMessages]
es.RemoveData=¿Borrar también tus ajustes, presets, etiquetas e índices de búsqueda?%n%n(Elige «No» si piensas volver a instalar GestionCarp.)
en.RemoveData=Also delete your settings, presets, tags and search indexes?%n%n(Choose “No” if you plan to install GestionCarp again.)
pt.RemoveData=Apagar também suas configurações, presets, etiquetas e índices de busca?%n%n(Escolha «Não» se pretende instalar o GestionCarp de novo.)

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\publish\GestionCarp.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\GestionCarp"; Filename: "{app}\GestionCarp.exe"
Name: "{autodesktop}\GestionCarp"; Filename: "{app}\GestionCarp.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\GestionCarp.exe"; Description: "{cm:LaunchProgram,GestionCarp}"; Flags: nowait postinstall skipifsilent

[Registry]
; Lo que la app añade a Windows (inicio automático y menú contextual) se quita al desinstalar.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "GestionCarp"; Flags: dontcreatekey uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\Directory\shell\GestionCarp"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\Background\shell\GestionCarp"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\*\shell\GestionCarp"; Flags: dontcreatekey uninsdeletekey

[UninstallDelete]
; Restos de las actualizaciones automáticas.
Type: files; Name: "{app}\GestionCarp.old.exe"
Type: files; Name: "{app}\GestionCarp.new.exe"

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
    if MsgBox(CustomMessage('RemoveData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{localappdata}\GestionCarp'), True, True, True);
end;
