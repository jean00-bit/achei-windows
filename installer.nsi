Unicode true
ManifestDPIAware true
!include "MUI2.nsh"

Name "Achei"
OutFile "out\AcheiSetup.exe"
InstallDir "$LOCALAPPDATA\Programs\Achei"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "Achei 2.1.10"

VIProductVersion "2.1.10.0"
VIAddVersionKey /LANG=1046 "ProductName" "Achei"
VIAddVersionKey /LANG=1046 "FileDescription" "Instalador do Achei - busca de arquivos"
VIAddVersionKey /LANG=1046 "FileVersion" "2.1.10"
VIAddVersionKey /LANG=1046 "ProductVersion" "2.1.10"
VIAddVersionKey /LANG=1046 "CompanyName" "Zakar"
VIAddVersionKey /LANG=1046 "LegalCopyright" "Jean - 2026"

!define UNINST "Software\Microsoft\Windows\CurrentVersion\Uninstall\Achei"
!define RUNKEY "Software\Microsoft\Windows\CurrentVersion\Run"

!define MUI_ICON "res\Achei.ico"
!define MUI_UNICON "res\Achei.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Instalar o Achei"
!define MUI_WELCOMEPAGE_TEXT "O Achei encontra qualquer arquivo do seu computador enquanto você digita.$\r$\n$\r$\nUm ícone preto fosco fica flutuando na tela: passe o mouse nela (ou aperte Ctrl+Alt+Espaço) e escreva parte do nome do arquivo.$\r$\n$\r$\nNão precisa de administrador. Para remover depois: Configurações > Aplicativos > Achei."
!define MUI_COMPONENTSPAGE_SMALLDESC
!define MUI_FINISHPAGE_RUN "$INSTDIR\Achei.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Abrir o Achei agora"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "PortugueseBR"

Function .onInit
  ; o Windows 10/11 já vem com o .NET Framework 4.8
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  IntCmp $0 528040 dotnet_ok 0 dotnet_ok
    MessageBox MB_YESNO|MB_ICONEXCLAMATION "O Achei precisa do .NET Framework 4.8 (da Microsoft), que não foi encontrado neste computador.$\r$\n$\r$\nQuer abrir a página de download agora?" IDNO +2
    ExecShell "open" "https://dotnet.microsoft.com/download/dotnet-framework/net48"
    Abort
  dotnet_ok:
FunctionEnd

Section "Achei (obrigatório)" SecMain
  SectionIn RO
  nsExec::Exec '"$SYSDIR\taskkill.exe" /F /IM Achei.exe'
  Sleep 500
  SetOutPath "$INSTDIR"
  File "out\app\Achei.exe"
  File "out\app\Achei.exe.config"
  WriteUninstaller "$INSTDIR\Desinstalar.exe"
  CreateShortcut "$SMPROGRAMS\Achei.lnk" "$INSTDIR\Achei.exe" "" "$INSTDIR\Achei.exe" 0 SW_SHOWNORMAL "" "Procurar arquivos no computador"
  ; atualização: recria o atalho da Área de Trabalho que já existia, para pegar o ícone novo
  IfFileExists "$DESKTOP\Achei.lnk" 0 +3
    Delete "$DESKTOP\Achei.lnk"
    CreateShortcut "$DESKTOP\Achei.lnk" "$INSTDIR\Achei.exe" "" "$INSTDIR\Achei.exe" 0
  Call RefreshIcons
  DeleteRegValue HKCU "${RUNKEY}" "Achei"
  WriteRegStr HKCU "${UNINST}" "DisplayName" "Achei"
  WriteRegStr HKCU "${UNINST}" "DisplayIcon" "$INSTDIR\Achei.exe"
  WriteRegStr HKCU "${UNINST}" "DisplayVersion" "2.1.10"
  WriteRegStr HKCU "${UNINST}" "Publisher" "Zakar"
  WriteRegStr HKCU "${UNINST}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST}" "UninstallString" '"$INSTDIR\Desinstalar.exe"'
  WriteRegStr HKCU "${UNINST}" "QuietUninstallString" '"$INSTDIR\Desinstalar.exe" /S'
  WriteRegDWORD HKCU "${UNINST}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINST}" "EstimatedSize" 600
SectionEnd

Section "Iniciar junto com o Windows" SecStartup
  WriteRegStr HKCU "${RUNKEY}" "Achei" '"$INSTDIR\Achei.exe" --startup'
SectionEnd

Section /o "Atalho na Área de Trabalho" SecDesktop
  Delete "$DESKTOP\Achei.lnk"
  CreateShortcut "$DESKTOP\Achei.lnk" "$INSTDIR\Achei.exe" "" "$INSTDIR\Achei.exe" 0
  Call RefreshIcons
SectionEnd

; o Windows guarda os ícones em cache: limpa o cache de ícones e avisa o Explorer
Function RefreshIcons
  nsExec::Exec '"$SYSDIR\ie4uinit.exe" -show'
  nsExec::Exec '"$SYSDIR\ie4uinit.exe" -ClearIconCache'
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
FunctionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "O programa de busca com a bolinha flutuante."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecStartup} "A bolinha aparece sozinha quando você liga o computador."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Um atalho do Achei na Área de Trabalho."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  nsExec::Exec '"$SYSDIR\taskkill.exe" /F /IM Achei.exe'
  Sleep 500
  Delete "$INSTDIR\Achei.exe"
  Delete "$INSTDIR\Achei.exe.config"
  Delete "$INSTDIR\Desinstalar.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\Achei.lnk"
  Delete "$DESKTOP\Achei.lnk"
  DeleteRegValue HKCU "${RUNKEY}" "Achei"
  DeleteRegKey HKCU "${UNINST}"
  ; índice, histórico e preferências
  RMDir /r "$LOCALAPPDATA\Achei"
SectionEnd
