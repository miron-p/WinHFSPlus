Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!include "LogicLib.nsh"
Name "WinHFS+ 0.14 Preview"
OutFile "${OUTPUT}"
!ifdef TEST_ONLY
  RequestExecutionLevel user
!else
  RequestExecutionLevel admin
!endif
SetCompressor zlib
CRCCheck force
ManifestDPIAware true
VIProductVersion "0.14.0.0"
VIAddVersionKey "ProductName" "WinHFS+"
VIAddVersionKey "FileDescription" "WinHFS+ 0.14 Preview Setup"
VIAddVersionKey "FileVersion" "0.14.0.0"
VIAddVersionKey "LegalCopyright" "WinHFS+ contributors, GPL-3.0-only"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\WinHFSPlus"
!define MUI_ICON "..\Manager\WinHFSPlus.ico"
!define MUI_UNICON "..\Manager\WinHFSPlus.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Install WinHFS+ 0.14 Preview"
!define MUI_WELCOMEPAGE_TEXT "Open HFS+ drives read-only in Explorer. Setup installs WinHFS+ for all users and adds a Start menu shortcut.$\r$\n$\r$\nFinish transfers and exit WinHFS+ before upgrading. Setup reuses WinFsp 2.1 or later in the 2.x series. Otherwise it opens the official WinFsp 2.2 installer.$\r$\n$\r$\nWinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos$\r$\nhttps://github.com/winfsp/winfsp"
!insertmacro MUI_PAGE_WELCOME
!define MUI_LICENSEPAGE_BUTTON "Install"
!insertmacro MUI_PAGE_LICENSE "..\LICENSE"
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TEXT "Open WinHFS+ from the Start menu. Choose Run as admin in the app to scan physical drives. You can verify saved copies without administrator access."
!define MUI_FINISHPAGE_LINK "WinFsp project on GitHub"
!define MUI_FINISHPAGE_LINK_LOCATION "https://github.com/winfsp/winfsp"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Var Runtime
Function DetectRuntime
  StrCpy $Runtime "missing"
  SetRegView 32
  ReadRegStr $0 HKLM "SOFTWARE\WinFsp" "InstallDir"
  SetRegView 64
  StrCmp $0 "" done
  ClearErrors
  GetDLLVersion "$0\bin\winfsp-x64.dll" $1 $2
  IfErrors done
  IntOp $3 $1 >> 16
  ${If} $3 > 2
    StrCpy $Runtime "newer"
  ${ElseIf} $1 >= 0x00020001
    StrCpy $Runtime "ready"
  ${EndIf}
done:
FunctionEnd

Function .onInit
  ${IfNot} ${IsNativeAMD64}
  ${OrIfNot} ${AtLeastWin11}
    MessageBox MB_ICONSTOP "WinHFS+ requires Windows 11 x64." /SD IDOK
    Abort
  ${EndIf}
FunctionEnd

Section "WinHFS+"
  Call DetectRuntime
  !ifdef TEST_ONLY
    StrCpy $INSTDIR "$EXEDIR\test-install"
    SetOutPath "$INSTDIR"
    FileOpen $4 "$INSTDIR\detection.txt" w
    FileWrite $4 "$Runtime"
    FileClose $4
    StrCpy $Runtime "missing"
  !else
    StrCpy $INSTDIR "$PROGRAMFILES64\WinHFSPlus"
    SetShellVarContext all
  !endif
  ${If} $Runtime == "newer"
    MessageBox MB_ICONSTOP "An unsupported newer WinFsp version is installed. No changes were made." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  ${If} $Runtime != "ready"
    !ifndef TEST_ONLY
      InitPluginsDir
      SetOutPath "$PLUGINSDIR"
    !endif
    SetCompress off
    File "/oname=winfsp-2.2.26323.msi" "${MSI}"
    SetCompress auto
    !ifndef TEST_ONLY
      DetailPrint "Installing the WinFsp runtime..."
      ClearErrors
      StrCpy $0 -1
      ExecWait '"$SYSDIR\msiexec.exe" /i "$PLUGINSDIR\winfsp-2.2.26323.msi" /norestart' $0
      IfErrors failed
      ${If} $0 == 3010
        SetRebootFlag true
      ${ElseIf} $0 != 0
        Goto failed
      ${EndIf}
      Call DetectRuntime
      ${If} $Runtime != "ready"
        IfRebootFlag install
        MessageBox MB_ICONSTOP "WinFsp could not be detected. Check its installation before trying again." /SD IDOK
        SetErrorLevel 1
        Abort
      ${EndIf}
      Goto install
failed:
      MessageBox MB_ICONSTOP "WinFsp did not finish installing (code $0). WinHFS+ was not installed." /SD IDOK
      SetErrorLevel 1
      Abort
install:
    !endif
  ${EndIf}

  SetOutPath "$INSTDIR"
  SetCompress off
  File "${APP}\WinHFSPlus.exe"
  SetCompress auto
  File "${APP}\README.txt"
  File "${APP}\Mac-metadata.md"
  File "${APP}\LICENSE"
  File "${APP}\License.txt"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  !ifndef TEST_ONLY
    CreateShortcut "$SMPROGRAMS\WinHFS+.lnk" "$INSTDIR\WinHFSPlus.exe"
    WriteRegStr HKLM "${KEY}" "DisplayName" "WinHFS+ 0.14 Preview"
    WriteRegStr HKLM "${KEY}" "DisplayVersion" "0.14.0"
    WriteRegStr HKLM "${KEY}" "Publisher" "WinHFS+ contributors"
    WriteRegStr HKLM "${KEY}" "URLInfoAbout" "https://github.com/miron-p/WinHFSPlus"
    WriteRegStr HKLM "${KEY}" "DisplayIcon" "$INSTDIR\WinHFSPlus.exe"
    WriteRegStr HKLM "${KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKLM "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegDWORD HKLM "${KEY}" "NoModify" 1
    WriteRegDWORD HKLM "${KEY}" "NoRepair" 1
  !endif
SectionEnd

Section "Uninstall"
  !ifndef TEST_ONLY
    SetRegView 64
    SetShellVarContext all
    StrCpy $INSTDIR "$PROGRAMFILES64\WinHFSPlus"
  !endif
  ClearErrors
  Delete "$INSTDIR\WinHFSPlus.exe"
  IfFileExists "$INSTDIR\WinHFSPlus.exe" 0 remove
    MessageBox MB_ICONSTOP "Finish any transfers and exit WinHFS+ from the tray, then uninstall again." /SD IDOK
    SetErrorLevel 1
    Abort
remove:
  Delete "$INSTDIR\README.txt"
  Delete "$INSTDIR\Mac-metadata.md"
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\License.txt"
  Delete "$INSTDIR\Uninstall.exe"
  !ifndef TEST_ONLY
    Delete "$SMPROGRAMS\WinHFS+.lnk"
    DeleteRegKey HKLM "${KEY}"
  !endif
  RMDir "$INSTDIR"
SectionEnd
