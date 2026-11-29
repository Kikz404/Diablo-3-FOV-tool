@echo off
cd /d "%~dp0"
taskkill /f /im D3Fov.exe >nul 2>&1
rem a copy started with admin rights can only be closed with admin rights
tasklist /fi "imagename eq D3Fov.exe" | find /i "D3Fov.exe" >nul && powershell -NoProfile -Command "Start-Process taskkill -ArgumentList '/f /im D3Fov.exe' -Verb RunAs -Wait"
timeout /t 1 /nobreak >nul
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /optimize+ /target:winexe /platform:x64 /out:D3Fov.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll D3Fov.cs > build.log 2>&1
if errorlevel 1 (
  echo Build failed, see build.log
  type build.log
  pause
  exit /b 1
)
echo Build OK>> build.log
powershell -NoProfile -Command "$d=[Environment]::GetFolderPath('Desktop'); $s=(New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $d 'D3Fov.lnk')); $s.TargetPath='%~dp0D3Fov.exe'; $s.WorkingDirectory='%~dp0'; $s.Description='D3Fov - Diablo 3 camera zoom'; $s.Save()"
start "" D3Fov.exe
