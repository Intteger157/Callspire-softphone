Callspire — ffmpeg (для записи звонков)

Зачем
-----
Без ffmpeg записи остаются в PCM / WebM; WAV и микширование не выполняются:
  • SIP    — PCM inbound/outbound → WAV
  • WebRTC — WebM → WAV / MP3

Структура в репозитории (dev / publish)
---------------------------------------
tools/
  README_FFMPEG.txt          ← этот файл
  Windows/
    ffmpeg-…-essentials_build/
      bin/ffmpeg.exe         ← Windows x64
  MacOS/
    ffmpeg                   ← macOS binary (без расширения)

При dotnet build / publish проекта Callspire.Desktop из tools/Windows/
копируются только файлы ffmpeg.exe с сохранением структуры каталогов.
Приложение ищет ffmpeg так:

  1. tools/<платформа>/…  (Windows → tools/Windows/, macOS → tools/MacOS/)
  2. tools/ffmpeg(.exe)     (плоская раскладка)
  3. Системный PATH

Как положить бинарники
----------------------
Windows
  • essentials build с https://www.gyan.dev/ffmpeg/builds/
  • Распаковать в tools/Windows/ (как ffmpeg-…-essentials_build/bin/ffmpeg.exe)

macOS
  • cp $(which ffmpeg) tools/MacOS/ffmpeg
  • или brew install ffmpeg (PATH, без tools/)

Linux
  • tools/Linux/ffmpeg  или  apt/dnf install ffmpeg

В git
-----
Бинарники ffmpeg большие и не коммитятся (.gitignore).
В репозитории остаётся README. Бинарники для разработки кладите локально
перед build/publish.

Установщик Windows
------------------
GitHub Actions готовит ffmpeg.exe и лицензию из архива для нужной архитектуры
отдельно от dotnet publish. Inno Setup устанавливает их в tools/Windows/ рядом
с Callspire.exe только при выбранном пункте «Install FFmpeg».

Для локальной сборки установщика с FFmpeg из корня репозитория:
  pwsh -File installer/Stage-Ffmpeg.ps1 -ArchivePath <архив.zip> -OutputDirectory publish/ffmpeg
  ISCC /DFfmpegSourceDir=..\publish\ffmpeg installer\Callspire.iss

Для ARM64 используйте соответствующий архив и installer\Callspire-arm64.iss.
В релизах x64 используется Gyan essentials (https://www.gyan.dev/ffmpeg/builds/),
для ARM64 — статическая сборка FFmpeg-Builds (https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases).

Без ffmpeg звонки работают; записи могут остаться без финального WAV.
