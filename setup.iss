#define AppName "Agents Monitor"
#define AppSlug "agentsmonitor-windows"
#define AppFolder "AgentsMonitor"
#define AppExe "AgentsMonitor.exe"
#define AppIcon "src\App\Assets\AppIcon.ico"
#define AppId "{B6F76C95-BAD0-4B1A-A026-5111E9133CAB}"
#define Publisher "Roy Padina"
#define RepoUrl "https://github.com/roypadina/AgentsMonitor-Windows"
#define DataDir "{localappdata}\AgentsMonitor"
#define SettingsFiles "state.json"
#define OldUninstallKey "AgentsMonitor"
; Copy and check the command first. The shared uninstall moves the whole program folder.
#define FirstFolder "bin"
#include "external\PadinaDesignSystem\windows\Setup\padina.iss"


[Setup]
ChangesEnvironment=yes

[UninstallDelete]
Type: dirifempty; Name: "{app}\bin"
