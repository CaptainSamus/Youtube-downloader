@echo off
rem Rebuilds "YouTube Downloader.exe" using the C# compiler that ships with Windows (.NET Framework 4.8)
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist app.ico powershell -NoProfile -ExecutionPolicy Bypass -File make-icon.ps1
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /out:"..\YouTube Downloader.exe" /win32icon:app.ico ^
  /resource:MainWindow.xaml,MainWindow.xaml ^
  /r:"%FW%\WPF\PresentationFramework.dll" /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\WindowsBase.dll" ^
  /r:"%FW%\System.Xaml.dll" /r:"%FW%\System.Windows.Forms.dll" ^
  App.cs
