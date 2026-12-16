; QDM - Q Download Manager installer (NSIS 3, Unicode)
; Build:  makensis -DSRC=<publish folder> -DEXT=<extension dist folder> QDM.nsi
Unicode true
ManifestDPIAware true
SetCompressor /SOLID lzma
SetCompressorDictSize 64

!define APPNAME "QDM"
!define FULLNAME "QDM - Q Download Manager"
!ifndef VERSION
  !define VERSION "1.0.0"
!endif
!define PUBLISHER "Ebrahim Hamidi Mehr"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\QDM"
!ifndef SRC
  !define SRC "..\publish"
!endif
!ifndef EXT
  !define EXT "..\extension\dist"
!endif

Name "${FULLNAME}"
OutFile "QDM-Setup-${VERSION}.exe"
InstallDir "$LOCALAPPDATA\Programs\QDM"
InstallDirRegKey HKCU "Software\QDM" "InstallDir"
RequestExecutionLevel user
BrandingText "QDM ${VERSION}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${FULLNAME}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "CompanyName" "${PUBLISHER}"
VIAddVersionKey "FileDescription" "${FULLNAME} Setup"
VIAddVersionKey "LegalCopyright" "Copyright (C) 2026 QDM"

!include "MUI2.nsh"
!include "FileFunc.nsh"

!define MUI_ICON "qdm.ico"
!define MUI_UNICON "qdm.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEFINISHPAGE_BITMAP "wizard.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "wizard.bmp"
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_BITMAP "header.bmp"
!define MUI_FINISHPAGE_RUN "$INSTDIR\QDM.exe"
!define MUI_LANGDLL_ALLLANGUAGES

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "license.txt"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "Farsi"
!insertmacro MUI_LANGUAGE "English"

LangString SecMain ${LANG_ENGLISH} "QDM (required)"
LangString SecMain ${LANG_FARSI} "QDM (ضروری)"
LangString SecDesk ${LANG_ENGLISH} "Desktop shortcut"
LangString SecDesk ${LANG_FARSI} "میانبر روی دسکتاپ"
LangString SecStart ${LANG_ENGLISH} "Start with Windows"
LangString SecStart ${LANG_FARSI} "اجرا همراه ویندوز"
LangString Running ${LANG_ENGLISH} "QDM is running. It will be closed to continue."
LangString Running ${LANG_FARSI} "QDM در حال اجراست و برای ادامه بسته می‌شود."

Function .onInit
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/S" $R1
  IfErrors 0 +2
  !insertmacro MUI_LANGDLL_DISPLAY
FunctionEnd

Function CloseQDM
  nsExec::Exec 'taskkill /IM QDM.exe /F'
  Sleep 600
  ; remove the queue start entries QDM put in Windows Task Scheduler
  nsExec::Exec '"$INSTDIR\QDM.exe" /cleanup'

FunctionEnd

Section "!$(SecMain)" SEC_MAIN
  SectionIn RO
  Call CloseQDM
  ; a normal (re)install starts clean: no old download list or settings.
  ; the in-app updater runs with /UPDATE and keeps everything.
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/UPDATE" $R1
  IfErrors 0 keepdata
    Delete "$APPDATA\QDM\downloads.json"
    Delete "$APPDATA\QDM\settings.json"
    Delete "$APPDATA\QDM\*.tmp"
    Delete "$APPDATA\QDM\*.bak"
    Delete "$APPDATA\QDM\qdm.log"
    RMDir /r "$APPDATA\QDM\Temp"
  keepdata:
  SetOutPath "$INSTDIR"
  File /r "${SRC}\*.*"
  SetOutPath "$INSTDIR\Extensions"
  File /r "${EXT}\*.*"
  SetOutPath "$INSTDIR"
  File "qdm.ico"

  WriteRegStr HKCU "Software\QDM" "InstallDir" "$INSTDIR"
  ; uninstall entry (Apps & features)
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayName" "${FULLNAME}"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTKEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\QDM.exe"
  WriteRegStr HKCU "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  WriteRegDWORD HKCU "${UNINSTKEY}" "EstimatedSize" "$0"

  ; qdm:// protocol so web pages / scripts can hand links to QDM
  WriteRegStr HKCU "Software\Classes\qdm" "" "URL:QDM Protocol"
  WriteRegStr HKCU "Software\Classes\qdm" "URL Protocol" ""
  WriteRegStr HKCU "Software\Classes\qdm\DefaultIcon" "" "$INSTDIR\QDM.exe,0"
  WriteRegStr HKCU "Software\Classes\qdm\shell\open\command" "" '"$INSTDIR\QDM.exe" "%1"'

  CreateDirectory "$SMPROGRAMS\QDM"
  CreateShortcut "$SMPROGRAMS\QDM\QDM - Q Download Manager.lnk" "$INSTDIR\QDM.exe" "" "$INSTDIR\QDM.exe" 0
  CreateShortcut "$SMPROGRAMS\QDM\Uninstall QDM.lnk" "$INSTDIR\Uninstall.exe"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
SectionEnd

Section "$(SecDesk)" SEC_DESK
  CreateShortcut "$DESKTOP\QDM.lnk" "$INSTDIR\QDM.exe" "" "$INSTDIR\QDM.exe" 0
SectionEnd

Section "-RefreshIcons"
  ; ask Explorer to drop cached icons so shortcuts show the new logo straight away
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd

Section "$(SecStart)" SEC_START
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "QDM" '"$INSTDIR\QDM.exe" /tray'
SectionEnd

; silent update (/S /UPDATE) relaunches QDM afterwards
Function .onInstSuccess
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/UPDATE" $R1
  IfErrors +2 0
  Exec '"$INSTDIR\QDM.exe"'
FunctionEnd

Section "Uninstall"
  nsExec::Exec 'taskkill /IM QDM.exe /F'
  Sleep 600
  ; remove the queue start entries QDM put in Windows Task Scheduler
  nsExec::Exec '"$INSTDIR\QDM.exe" /cleanup'

  Delete "$DESKTOP\QDM.lnk"
  RMDir /r "$SMPROGRAMS\QDM"
  DeleteRegKey HKCU "${UNINSTKEY}"
  DeleteRegKey HKCU "Software\Classes\qdm"
  DeleteRegKey HKCU "Software\QDM"
  DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "QDM"
  RMDir /r "$INSTDIR"
  RMDir /r "$APPDATA\QDM"
SectionEnd

Function un.onInit
  !insertmacro MUI_UNGETLANGUAGE
FunctionEnd
