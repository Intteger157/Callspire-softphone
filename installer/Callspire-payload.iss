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
