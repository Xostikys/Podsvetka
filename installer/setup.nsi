Unicode true
RequestExecutionLevel user
!include "MUI2.nsh"
!include "x64.nsh"
Name "Podsvetka 0.3.2"
OutFile "../dist/Podsvetka-0.3.2-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\Podsvetka"
BrandingText "Podsvetka · Windows x64"
SetCompressor /SOLID zlib
AutoCloseWindow true
VIProductVersion "0.3.2.0"
VIAddVersionKey "ProductName" "Podsvetka"
VIAddVersionKey "FileDescription" "Podsvetka Setup"
VIAddVersionKey "FileVersion" "0.3.2"
VIAddVersionKey "LegalCopyright" "Xostikys"
!define MUI_ICON "../ui/icon.ico"
!define MUI_UNICON "../ui/icon.ico"
!define MUI_WELCOMEPAGE_TITLE "Установка Podsvetka"
!define MUI_WELCOMEPAGE_TEXT "Мониторинг компьютера, управление подсветкой и профилями охлаждения.$\r$\n$\r$\nПрограмма установится для текущего пользователя. Затем мастер проверит компоненты и предложит установить недостающие. Для этого нужны интернет и подтверждение Windows.$\r$\n$\r$\nПеред обновлением закройте Podsvetka в системном трее."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Russian"
!define UNKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Podsvetka"

!macro CheckClosed
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\PodsvetkaDesktop") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONSTOP "Закройте Podsvetka в трее и повторите попытку."
    Abort
  ${EndIf}
!macroend

Function .onInit
  ${IfNot} ${IsNativeAMD64}
    MessageBox MB_ICONSTOP "Требуется Windows x64."
    Abort
  ${EndIf}
  !insertmacro CheckClosed
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\Podsvetka"
FunctionEnd

Function un.onInit
  !insertmacro CheckClosed
FunctionEnd

Section
  SetOutPath "$INSTDIR"
  SetOverwrite on
  File /r "../dist/v3/*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateDirectory "$SMPROGRAMS\Podsvetka"
  CreateShortCut "$SMPROGRAMS\Podsvetka\Podsvetka.lnk" "$INSTDIR\Podsvetka.exe"
  CreateShortCut "$SMPROGRAMS\Podsvetka\Компоненты.lnk" "$INSTDIR\Podsvetka.exe" "--setup"
  CreateShortCut "$DESKTOP\Podsvetka.lnk" "$INSTDIR\Podsvetka.exe"
  WriteRegStr HKCU "${UNKEY}" "DisplayName" "Podsvetka"
  WriteRegStr HKCU "${UNKEY}" "DisplayVersion" "0.3.2"
  WriteRegStr HKCU "${UNKEY}" "DisplayIcon" "$INSTDIR\Podsvetka.exe"
  WriteRegStr HKCU "${UNKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNKEY}" "NoRepair" 1
SectionEnd

Function .onInstSuccess
  IfSilent done
  Exec '"$INSTDIR\Podsvetka.exe" --setup'
  done:
FunctionEnd

Section "Uninstall"
  Delete "$DESKTOP\Podsvetka.lnk"
  Delete "$SMPROGRAMS\Podsvetka\Podsvetka.lnk"
  Delete "$SMPROGRAMS\Podsvetka\Компоненты.lnk"
  RMDir "$SMPROGRAMS\Podsvetka"
  DeleteRegKey HKCU "${UNKEY}"
  !include "../dist/remove-files.nsh"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
