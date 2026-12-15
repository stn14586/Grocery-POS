; Inno Setup script - builds GroceryPOS-Setup-<version>.exe
; GitHub Actions passes /DAppVersion=x.y.z ; local build: iscc installer\GroceryPOS.iss

#ifndef AppVersion
  #define AppVersion "0.0.0-dev"
#endif

[Setup]
AppId={{06621095-CC9F-4CFB-81E4-EC5374F4F7F5}
AppName=Grocery POS
AppVersion={#AppVersion}
AppPublisher=Grocery POS
DefaultDirName={autopf}\GroceryPOS
DefaultGroupName=Grocery POS
OutputDir=..\dist
OutputBaseFilename=GroceryPOS-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
; Data lives in %LOCALAPPDATA%\GroceryPOS, so upgrades and uninstalls never touch bills or stock.

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "autostart"; Description: "Start Grocery POS when Windows starts"; GroupDescription: "Shortcuts:"
Name: "lanaccess"; Description: "Allow the owner's phone on shop Wi-Fi to open the owner view (firewall rule, port 8765)"; GroupDescription: "Network:"

[Files]
Source: "..\dist\GroceryPOS\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Grocery POS"; Filename: "{app}\GroceryPOS.exe"
Name: "{group}\Uninstall Grocery POS"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Grocery POS"; Filename: "{app}\GroceryPOS.exe"; Tasks: desktopicon
Name: "{userstartup}\Grocery POS"; Filename: "{app}\GroceryPOS.exe"; Parameters: "--no-browser"; Tasks: autostart

[Run]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""Grocery POS"" dir=in action=allow protocol=TCP localport=8765 profile=private"; Flags: runhidden; Tasks: lanaccess
Filename: "{app}\GroceryPOS.exe"; Description: "Open Grocery POS now"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM GroceryPOS.exe"; Flags: runhidden; RunOnceId: "KillPOS"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Grocery POS"""; Flags: runhidden; RunOnceId: "DelFw"

[Code]
// Stop a running copy before upgrading so files can be replaced.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM GroceryPOS.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;
