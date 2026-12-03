Unicode true
ManifestDPIAware true
RequestExecutionLevel user
Name "LiveDesk Engine"
Caption "LiveDesk Engine 1.5.0 Alpha 13"
BrandingText "LiveDesk Engine"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\LiveDeskEngine"
Icon "..\LiveDeskEngine\Assets\app.ico"
UninstallIcon "..\LiveDeskEngine\Assets\app.ico"
SetCompressor lzma
SetCompressorDictSize 32
VIProductVersion "1.5.0.13"
VIAddVersionKey /LANG=1033 "ProductName" "LiveDesk Engine"
VIAddVersionKey /LANG=1033 "FileDescription" "LiveDesk Engine Setup"
VIAddVersionKey /LANG=1033 "FileVersion" "1.5.0.13"
VIAddVersionKey /LANG=1033 "ProductVersion" "1.5.0-alpha.13"
!ifdef BUILD_COMMIT
VIAddVersionKey /LANG=1033 "Comments" "Source commit: ${BUILD_COMMIT}"
!endif
VIAddVersionKey /LANG=1033 "LegalCopyright" "LiveDesk Engine contributors"

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!ifdef ONLINE_PACKAGE
  !include "FileFunc.nsh"
  Var PortableMode
!endif
!define APP_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiveDeskEngine"
!define RUNTIME_KEY "Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"

!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\app\LiveDeskEngine.exe"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Russian"
!insertmacro MUI_LANGUAGE "English"

LangString PlatformError ${LANG_RUSSIAN} "Требуется Windows 10 версии 2004 или новее либо Windows 11 (x64)."
LangString PlatformError ${LANG_ENGLISH} "Windows 10 version 2004 or later, or Windows 11 (x64), is required."
LangString RunningError ${LANG_RUSSIAN} "Закройте LiveDesk Engine через меню в трее и повторите операцию."
LangString RunningError ${LANG_ENGLISH} "Quit LiveDesk Engine from the tray and retry."
LangString RuntimeError ${LANG_RUSSIAN} "Установка Microsoft WebView2 завершилась с ошибкой. Код: $0"
LangString RuntimeError ${LANG_ENGLISH} "Microsoft WebView2 installation failed. Exit code: $0"
LangString FilesError ${LANG_RUSSIAN} "Не удалось записать файлы LiveDesk Engine."
LangString FilesError ${LANG_ENGLISH} "Could not write the LiveDesk Engine files."
LangString PathError ${LANG_RUSSIAN} "Запустите удаление из списка установленных приложений."
LangString PathError ${LANG_ENGLISH} "Uninstall LiveDesk Engine from the installed apps list."

!macro VerifyClosed
  System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "Local\LiveDeskEngine") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONSTOP "$(RunningError)" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
!macroend

Function .onInit
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\LiveDeskEngine"
!ifdef ONLINE_PACKAGE
  StrCpy $PortableMode 0
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/PORTABLE" $1
  ${IfNot} ${Errors}
    StrCpy $PortableMode 1
    StrCpy $INSTDIR "$EXEDIR\Portable"
  ${EndIf}
!endif
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP "$(PlatformError)" /SD IDOK
    SetErrorLevel 3
    Abort
  ${EndIf}
  SetRegView 64
  ReadRegStr $0 HKLM "Software\Microsoft\Windows NT\CurrentVersion" "CurrentBuildNumber"
  ${If} $0 < 19041
    MessageBox MB_ICONSTOP "$(PlatformError)" /SD IDOK
    SetErrorLevel 3
    Abort
  ${EndIf}
  !insertmacro VerifyClosed
FunctionEnd

Function un.onInit
  !insertmacro VerifyClosed
  SetRegView 64
  ReadRegStr $0 HKCU "${APP_KEY}" "InstallLocation"
  ${If} $0 == ""
  ${OrIf} $0 != $INSTDIR
    MessageBox MB_ICONSTOP "$(PathError)" /SD IDOK
    SetErrorLevel 6
    Abort
  ${EndIf}
FunctionEnd

Section "LiveDesk Engine"
  SetShellVarContext current
!ifdef ONLINE_PACKAGE
  ${If} $PortableMode == 1
    Goto app_files
  ${EndIf}
!endif
  SetRegView 32
  ReadRegStr $0 HKLM "${RUNTIME_KEY}" "pv"
  ${If} $0 == ""
  ${OrIf} $0 == "0.0.0.0"
    ReadRegStr $0 HKCU "${RUNTIME_KEY}" "pv"
  ${EndIf}
  ${If} $0 == ""
  ${OrIf} $0 == "0.0.0.0"
    InitPluginsDir
    SetOutPath "$PLUGINSDIR"
    SetCompress off
    File /oname=WebView2Setup.exe "${WEBVIEW}"
    SetCompress auto
    ExecWait '"$PLUGINSDIR\WebView2Setup.exe" /silent /install' $0
    ${If} $0 != 0
      MessageBox MB_ICONSTOP "$(RuntimeError)" /SD IDOK
      SetErrorLevel 4
      Abort
    ${EndIf}
  ${EndIf}

!ifdef ONLINE_PACKAGE
  app_files:
!endif
  SetRegView 64
  SetOutPath "$INSTDIR\app"
  ClearErrors
  ; Resolve the publish directory first so both Windows and POSIX makensis
  ; expand a local wildcard instead of parsing a mixed-separator path.
  !cd "${PUBLISH}"
  File /r "*"
  !cd "${__FILEDIR__}"
  IfErrors file_error
!ifdef ONLINE_PACKAGE
  ${If} $PortableMode == 1
    FileOpen $0 "$INSTDIR\app\portable.flag" w
    IfErrors file_error
    FileClose $0
    SetOutPath "$INSTDIR\app\Dependencies"
    File /oname=MicrosoftEdgeWebview2Setup.exe "${WEBVIEW}"
    IfErrors file_error
    SetOutPath "$INSTDIR\app"
    Goto done
  ${EndIf}
!endif
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  IfErrors file_error
  CreateDirectory "$SMPROGRAMS\LiveDesk Engine"
  CreateShortcut "$SMPROGRAMS\LiveDesk Engine\LiveDesk Engine.lnk" "$INSTDIR\app\LiveDeskEngine.exe"
  CreateShortcut "$DESKTOP\LiveDesk Engine.lnk" "$INSTDIR\app\LiveDeskEngine.exe"
  WriteRegStr HKCU "${APP_KEY}" "DisplayName" "LiveDesk Engine"
  WriteRegStr HKCU "${APP_KEY}" "DisplayVersion" "1.5.0-alpha.13"
  WriteRegStr HKCU "${APP_KEY}" "Publisher" "LiveDesk Engine"
  WriteRegStr HKCU "${APP_KEY}" "DisplayIcon" "$INSTDIR\app\LiveDeskEngine.exe"
  WriteRegStr HKCU "${APP_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${APP_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${APP_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${APP_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${APP_KEY}" "NoRepair" 1
  Goto done

  file_error:
    MessageBox MB_ICONSTOP "$(FilesError)" /SD IDOK
    SetErrorLevel 5
    Abort
  done:
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "LiveDeskEngine"
  StrCpy $1 '"$INSTDIR\app\LiveDeskEngine.exe" --background'
  ${If} $0 == $1
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "LiveDeskEngine"
  ${EndIf}
  Delete "$DESKTOP\LiveDesk Engine.lnk"
  Delete "$SMPROGRAMS\LiveDesk Engine\LiveDesk Engine.lnk"
  RMDir "$SMPROGRAMS\LiveDesk Engine"
  RMDir /r "$INSTDIR\app"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "${APP_KEY}"
SectionEnd
