# Youtube Downloader

A clean, simple Windows app for downloading YouTube videos, built on top of [yt-dlp](https://github.com/yt-dlp/yt-dlp).

- **Best quality**: the highest resolution available (4K / 8K, HDR), saved as MP4 or MKV
- **Compatible MP4**: H.264 up to 1080p, plays and edits anywhere
- **Audio only**: best audio, saved as MP3
- **Batch mode**: paste up to 100 links and they download one after another. Failed links stay in the list so you can retry them
- **Video Compressor**: a dedicated **Compress Video** tab powered by FFmpeg with four compression methods:
  - **Compatible MP4 (H.264)**: plays everywhere with balanced CRF quality
  - **High Efficiency (H.265 / HEVC)**: ~40% smaller files at crisp quality
  - **Max Savings (SVT-AV1)**: state-of-the-art open-source AV1 compression for the smallest file sizes
  - **Target File Size (2-pass)**: hit an exact MB limit (e.g., 10 MB / 25 MB for Discord or email)
  - **Output format / re-encoder**: save as **MP4**, **Same as input** (keep `.avi`, `.mkv`, `.mov`, etc.), **MKV**, **MOV**, **WEBM**, or **AVI** — supports `.mp4`, `.mkv`, `.mov`, `.webm`, `.avi`, `.wmv`, `.flv`, `.ts`, `.mpg`, `.3gp`, `.ogv`, `.gif`, `.apng`, `.webp`, and more
  - Optional **GPU hardware acceleration** (auto-detects NVIDIA NVENC, Intel QSV, or AMD AMF), resolution downscaling (`1080p`, `720p`, `480p`), audio removal, drag-and-drop batch queue, and before/after size savings
- **Re-encode**: a dedicated **Re-encode** tab for stabilizing or converting videos without aggressive compression:
  - **Fast Remux (Lossless)**: instant container swap with zero quality loss (automatically falls back to stable H.264 if the source codecs aren't supported in the target container)
  - **Stable MP4 (H.264, CRF 16)**: near-lossless re-encode with optional constant frame rate (`-vsync cfr`) to fix playback and editing A/V sync issues
  - **Archival (H.265, CRF 18)**: near-lossless HEVC for long-term storage
  - Convert to **MP4**, **MKV**, **MOV**, **AVI**, or **WEBM**
- **Trim**: a dedicated **Trim** tab for cutting any video without opening a video editor:
  - **Cut from start / end** (by seconds or `mm:ss`) or **Keep time range** (`From` → `To`), with a live preview of the kept duration
  - **Fast Trim (Lossless)** (`-c copy`), **Accurate Trim (H.264)** (frame-exact), or **Trim + Target Size** (2-pass compression to hit an exact MB limit on the trimmed clip)
  - Supports any FFmpeg-readable format (`.mp4`, `.mkv`, `.mov`, `.avi`, `.webm`, `.wmv`, `.flv`, `.ts`, `.mpg`, `.gif`, etc.)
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
