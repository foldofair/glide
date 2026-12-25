@echo off
rem Builds and runs the tests.
rem   test.cmd         safe while you work: nothing leaves this PC, no microphone, no mouse or keyboard input
rem   test.cmd --live  moves the real mouse and types for about a minute, in the practice window only
rem   test.cmd --speed fails if understanding speech takes much more of the PC again than it has to
setlocal
cd /d "%~dp0"
if not "%GLIDE_SKIP_BUILD%"=="1" call "%~dp0build.cmd" || exit /b 1
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /utf8output /warn:4 /warnaserror+ /platform:x64 /lib:"%FW%\WPF" /target:exe /out:bin\GlideTests.exe /win32manifest:src\App\app.manifest /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll /r:System.Xaml.dll /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:System.Speech.dll /r:System.Drawing.dll /r:System.Management.dll /r:bin\Glide.Core.dll /r:bin\Glide.exe tests\*.cs || exit /b 1
copy /y src\App\app.config bin\GlideTests.exe.config >nul
bin\GlideTests.exe %*
exit /b %ERRORLEVEL%
