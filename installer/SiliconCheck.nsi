Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"

Name "SiliconCheck ${VERSION}"
OutFile "${OUTPUT}${SEP}SiliconCheck-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\SiliconCheck"
RequestExecutionLevel user
SetCompressor /SOLID lzma
ShowInstDetails show
ShowUninstDetails show
Icon "../src/SiliconCheck/SiliconCheck.ico"
UninstallIcon "../src/SiliconCheck/SiliconCheck.ico"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "SiliconCheck"
VIAddVersionKey "LegalCopyright" "SiliconCheck contributors"
VIAddVersionKey "FileDescription" "SiliconCheck Windows Installer"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"

!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\SiliconCheck.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch SiliconCheck"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\SiliconCheck"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Var architecture
Var stageUpdate

Function .onInit
  SetShellVarContext current
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/StageUpdate" $R1
  ${If} ${Errors}
    StrCpy $stageUpdate "0"
  ${Else}
    IfSilent stageOnly 0
    SetErrorLevel 2
    Abort
    stageOnly:
    StrCpy $stageUpdate "1"
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "SiliconCheck requires Windows 10 or later." /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}

  ${If} ${RunningX64}
    SetRegView 64
  ${EndIf}
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} ${IsNativeARM64}
    StrCpy $architecture "arm64"
    StrCpy $1 533320
  ${ElseIf} ${IsNativeAMD64}
    StrCpy $architecture "x64"
    StrCpy $1 528040
  ${Else}
    StrCpy $architecture "x86"
    StrCpy $1 528040
  ${EndIf}
  ${If} $0 < $1
    MessageBox MB_OK|MB_ICONSTOP "SiliconCheck requires .NET Framework 4.8 on x64 and x86, or 4.8.1 on ARM64." /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
FunctionEnd

Function CloseCheck
  FindWindow $0 "" "SiliconCheck"
  ${If} $0 != 0
    MessageBox MB_OK|MB_ICONEXCLAMATION "Close SiliconCheck, then run Setup again to continue." /SD IDOK
    SetErrorLevel 3
    Abort
  ${EndIf}
FunctionEnd

Section "SiliconCheck" MainSection
  SectionIn RO
  ${If} $stageUpdate == "0"
    Call CloseCheck
  ${EndIf}
  ClearErrors
  SetOutPath "$INSTDIR"
  SetOverwrite on
  ${If} $architecture == "arm64"
    File /r "${STAGE}${SEP}win-arm64${SEP}*.*"
  ${ElseIf} $architecture == "x64"
    File /r "${STAGE}${SEP}win-x64${SEP}*.*"
  ${Else}
    File /r "${STAGE}${SEP}win-x86${SEP}*.*"
  ${EndIf}

  WriteUninstaller "$INSTDIR\Uninstall.exe"
  ${If} ${Errors}
    SetErrorLevel 4
    Abort
  ${EndIf}
  ${If} $stageUpdate == "1"
    Goto finished
  ${EndIf}
  CreateShortCut "$SMPROGRAMS\SiliconCheck.lnk" "$INSTDIR\SiliconCheck.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "SiliconCheck"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\SiliconCheck.exe,0"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "URLInfoAbout" "https://babycrttv.github.io/SiliconCheck/"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  finished:
SectionEnd

Section /o "Desktop shortcut" DesktopSection
  ${If} $stageUpdate == "0"
    CreateShortCut "$DESKTOP\SiliconCheck.lnk" "$INSTDIR\SiliconCheck.exe"
  ${EndIf}
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  ${If} ${RunningX64}
    SetRegView 64
  ${EndIf}
  FindWindow $0 "" "SiliconCheck"
  ${If} $0 != 0
    MessageBox MB_OK|MB_ICONEXCLAMATION "Close SiliconCheck, then run Uninstall again to continue." /SD IDOK
    SetErrorLevel 3
    Abort
  ${EndIf}
  Delete "$SMPROGRAMS\SiliconCheck.lnk"
  Delete "$DESKTOP\SiliconCheck.lnk"
  !include "${STAGE}${SEP}remove-files.nsh"
  RMDir "$INSTDIR\licenses"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
SectionEnd
