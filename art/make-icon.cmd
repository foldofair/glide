@echo off
rem Paints src\App\Glide.ico again after a change in icon.cs. Then run build.cmd.
setlocal
cd /d "%~dp0.."
if not exist bin mkdir bin
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /utf8output /optimize+ /platform:x64 /out:bin\icon.exe /r:System.Drawing.dll art\icon.cs || exit /b 1
bin\icon.exe src\App\Glide.ico art\glide-512.png && del bin\icon.exe
