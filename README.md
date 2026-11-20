# Youtube Downloader

A clean, simple Windows app for downloading YouTube videos, built on top of [yt-dlp](https://github.com/yt-dlp/yt-dlp).

- **Best quality**: the highest resolution available (4K / 8K, HDR), saved as MP4 or MKV
- **Compatible MP4**: H.264 up to 1080p, plays and edits anywhere
- **Audio only**: best audio, saved as MP3
- **Batch mode**: paste up to 100 links and they download one after another. Failed links stay in the list so you can retry them
- Pick any save folder, and reopen past downloads from the recent downloads list
- Progress bar with speed and time left, plus a one-click yt-dlp update

## Setup

1. **Get yt-dlp.** Download [`yt-dlp.exe`](https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe) and put it in this folder.
2. **Install FFmpeg and Deno.** FFmpeg joins video and audio together. Deno lets yt-dlp see every YouTube format.
   ```
   winget install Gyan.FFmpeg
   winget install DenoLand.Deno
   ```
3. **Build the app.** Double-click `src\build.bat`. It uses the C# compiler that comes with Windows, so there's nothing else to install, and it creates `YouTube Downloader.exe` in this folder.
4. **Run it.** Double-click `YouTube Downloader.exe`.

`Download.bat` is a simpler command-line version, if you'd rather use that.

## Files

| File | What it is |
| --- | --- |
| `src/App.cs` | App logic: download queue, history, settings, folder picker |
| `src/MainWindow.xaml` | The window layout and styling (WPF) |
| `src/build.bat` | Builds `YouTube Downloader.exe` |
| `src/make-icon.ps1` | Draws `app.ico` |
| `Download.bat` | Command-line downloader |

The app keeps `settings.txt`, `history.txt` and `batch.txt` next to the exe. They're personal, so they aren't included in this repo.
