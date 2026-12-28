; Inno Setup Script for Zero-Config Pharmacy Management System Client Installer
; 1. First run: .\scripts\publish-client.ps1
; 2. Compile this script with Inno Setup Compiler (iscc .\installer\PharmacySetup.iss)
; Result: dist\installer\PharmacySetup.exe (Zero prerequisites required on client PC)

#define MyAppName "نظام إدارة الصيدلية"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Pharmacy Management System"
#define MyAppExeName "Pharmacy.Desktop.exe"

[Setup]
AppId={{8F54C0B2-5E7D-4C24-8F39-78C4A01C3B91}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\PharmacyManagement
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist\installer
OutputBaseFilename=PharmacySetup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
Source: "..\dist\PharmacyDesktop-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

; The program writes these itself at startup (Windows notifications); uninstalling removes them.
[Registry]
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\PharmacyManagement.Desktop"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\PharmacyManagement.Desktop.Trial"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\CLSID\{{6B0B5E0C-3C1D-4C59-9E0B-52C2B8C0A5D1}"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\CLSID\{{6B0B5E0C-3C1D-4C59-9E0B-52C2B8C0A5D2}"; Flags: dontcreatekey uninsdeletekey

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
