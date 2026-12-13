@echo off
chcp 65001 >nul
set CSC="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set WPF="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
set FX="C:\Windows\Microsoft.NET\Framework64\v4.0.30319"

echo Parallels.exe derleniyor...
%CSC% /nologo /target:winexe /optimize+ /out:"%~dp0Parallels.exe" ^
  /r:%FX%\System.dll ^
  /r:%FX%\System.Core.dll ^
  /r:%FX%\System.Xaml.dll ^
  /r:%FX%\System.Windows.Forms.dll ^
  /r:%FX%\System.Web.Extensions.dll ^
  /r:%WPF%\WindowsBase.dll ^
  /r:%WPF%\PresentationCore.dll ^
  /r:%WPF%\PresentationFramework.dll ^
  "%~dp0src\Program.cs" ^
  "%~dp0src\Models.cs" ^
  "%~dp0src\DomainGuard.cs" ^
  "%~dp0src\SpeedLimiter.cs" ^
  "%~dp0src\DownloadEngine.cs" ^
  "%~dp0src\LocalBridgeServer.cs" ^
  "%~dp0src\ConfirmDialog.cs" ^
  "%~dp0src\MainWindow.cs"

if %ERRORLEVEL% EQU 0 (
    echo Basarili: Parallels.exe olusturuldu.
) else (
    echo Derleme hatasi olustu!
)
pause
