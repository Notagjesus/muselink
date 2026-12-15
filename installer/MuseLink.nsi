; MuseLink (Project Janus) installer. Tailscale is required for the
; supported route today and is NEVER bundled; friends install it
; separately (see FIRST-RUN.txt). No third-party binaries redistributed.
; Created by Ivan Shaw with Daedalus (Muse), a team effort, 2026-12-14.
Unicode True
Name "MuseLink"
OutFile "MuseLink-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\MuseLink"
InstallDirRegKey HKCU "Software\MuseLink" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "MuseLink (Project Janus) — created by Ivan Shaw with Daedalus (Muse)"

!include "MUI2.nsh"
!define MUI_ICON "..\assets\muselink.ico"
!define MUI_UNICON "..\assets\muselink.ico"
!define MUI_ABORTWARNING
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\MuseLink.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch MuseLink and follow FIRST-RUN.txt to pair your Muse"
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\FIRST-RUN.txt"
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Show the first-run pairing guide"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Section "MuseLink"
  SetOutPath "$INSTDIR"
  File "..\dist\win-x64\MuseLink.exe"
  File "..\FIRST-RUN.txt"
  File "..\README.md"
  File "..\TUNNEL.md"
  File "..\LICENSE-NOTICE.txt"
  File "..\assets\muselink.ico"
  File "..\assets\muselink.png"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateDirectory "$SMPROGRAMS\MuseLink"
  CreateShortcut "$SMPROGRAMS\MuseLink\MuseLink.lnk" "$INSTDIR\MuseLink.exe" "" "$INSTDIR\muselink.ico"
  CreateShortcut "$SMPROGRAMS\MuseLink\First-run guide.lnk" "$INSTDIR\FIRST-RUN.txt"
  CreateShortcut "$SMPROGRAMS\MuseLink\Uninstall MuseLink.lnk" "$INSTDIR\Uninstall.exe"
  CreateShortcut "$DESKTOP\MuseLink.lnk" "$INSTDIR\MuseLink.exe" "" "$INSTDIR\muselink.ico"
  WriteRegStr HKCU "Software\MuseLink" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\MuseLink" "DisplayName" "MuseLink (Project Janus) — Muse Windows Companion Prototype"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\MuseLink" "UninstallString" "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\MuseLink" "DisplayVersion" "0.6.1"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\MuseLink" "DisplayIcon" "$INSTDIR\muselink.ico"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\MuseLink" "Publisher" "Ivan Shaw with Daedalus (Muse)"
  ; 0.5.1 rename: remove pre-rename Janus shortcuts/registry.
  Delete "$SMPROGRAMS\Janus\Janus.lnk"
  Delete "$SMPROGRAMS\Janus\First-run guide.lnk"
  Delete "$SMPROGRAMS\Janus\Uninstall Janus.lnk"
  RMDir "$SMPROGRAMS\Janus"
  Delete "$DESKTOP\Janus.lnk"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Janus"
SectionEnd

Section "Uninstall"
  Delete "$INSTDIR\MuseLink.exe"
  Delete "$INSTDIR\FIRST-RUN.txt"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\TUNNEL.md"
  Delete "$INSTDIR\LICENSE-NOTICE.txt"
  Delete "$INSTDIR\muselink.ico"
  Delete "$INSTDIR\muselink.png"
  Delete "$INSTDIR\Uninstall.exe"
  Delete "$SMPROGRAMS\MuseLink\MuseLink.lnk"
  Delete "$SMPROGRAMS\MuseLink\First-run guide.lnk"
  Delete "$SMPROGRAMS\MuseLink\Uninstall MuseLink.lnk"
  RMDir "$SMPROGRAMS\MuseLink"
  Delete "$DESKTOP\MuseLink.lnk"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "Software\MuseLink"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\MuseLink"
  ; User data in %APPDATA%\MuseLink (config, audit log, jobs) is kept.
  ; Legacy %APPDATA%\Janus data is migrated by the app, never deleted here.
SectionEnd
