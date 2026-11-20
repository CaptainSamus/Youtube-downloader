@echo off
title YouTube Downloader
cd /d "%~dp0"

:start
cls
echo ============================================
echo            YouTube Downloader
echo ============================================
echo.
echo Paste a YouTube link (right-click to paste), then press Enter.
echo.
set "URL="
set /p "URL=Link: "
if "%URL%"=="" goto start

echo.
echo What do you want?
echo   1 = Video (best quality, MP4)
echo   2 = Audio only (MP3)
echo.
set "CHOICE=1"
set /p "CHOICE=Type 1 or 2 and press Enter [1]: "

echo.
if "%CHOICE%"=="2" (
    yt-dlp.exe -x --audio-format mp3 -o "Downloads\%%(title)s.%%(ext)s" "%URL%"
) else (
    yt-dlp.exe -f "bv*[ext=mp4]+ba[ext=m4a]/b[ext=mp4]/bv*+ba/b" --merge-output-format mp4 -o "Downloads\%%(title)s.%%(ext)s" "%URL%"
)

echo.
echo Done! Your file is in the "Downloads" folder next to this file.
echo.
set "AGAIN="
set /p "AGAIN=Download another? (y/n): "
if /i "%AGAIN%"=="y" goto start
