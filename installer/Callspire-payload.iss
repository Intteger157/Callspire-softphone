[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
#ifdef FfmpegSourceDir
Name: "ffmpeg"; Description: "Install FFmpeg to convert and mix call recordings"; GroupDescription: "Call recording:"
#endif

[Files]
Source: "..\publish\windows\*"; Excludes: "\tools\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
#ifdef FfmpegSourceDir
Source: "{#FfmpegSourceDir}\ffmpeg.exe"; DestDir: "{app}\tools\Windows"; Tasks: ffmpeg; Flags: ignoreversion solidbreak
Source: "{#FfmpegSourceDir}\LICENSE.txt"; DestDir: "{app}\tools\Windows"; DestName: "FFmpeg-LICENSE.txt"; Tasks: ffmpeg; Flags: ignoreversion
#endif

[Registry]
Root: HKA; Subkey: "Software\Classes\Callspire.Telephone"; ValueType: string; ValueName: ""; ValueData: "Callspire"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Callspire.Telephone"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Callspire.Telephone\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\Callspire.exe"",0"
Root: HKA; Subkey: "Software\Classes\Callspire.Telephone\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Callspire.exe"" ""%1"""
Root: HKA; Subkey: "Software\Callspire\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "Callspire"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Callspire\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Callspire softphone"
Root: HKA; Subkey: "Software\Callspire\Capabilities\URLAssociations"; ValueType: string; ValueName: "tel"; ValueData: "Callspire.Telephone"
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "Callspire"; ValueData: "Software\Callspire\Capabilities"; Flags: uninsdeletevalue

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, 'Software\Classes\Callspire.Telephone\shell\open\command', '', Command) and
       (CompareText(Command, '"' + ExpandConstant('{app}\Callspire.exe') + '" "%1"') = 0) then
    begin
      RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\Callspire.Telephone');
      RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Callspire\Capabilities');
      RegDeleteValue(HKCU, 'Software\RegisteredApplications', 'Callspire');
    end;
end;
