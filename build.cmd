@echo off
rem Builds Glide with the C# compiler that is part of Windows. Installs and downloads nothing.
rem   build.cmd        builds, then switches to the new version
rem   build.cmd --use  only switches to a version that is built and waiting
setlocal
set TRIES=0
cd /d "%~dp0"
if "%~1"=="--use" goto use
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" (
  echo The .NET Framework 4.8 compiler was not found at %FW%.
  exit /b 1
)
set CSC="%FW%\csc.exe" /nologo /utf8output /optimize+ /warn:4 /warnaserror+ /platform:x64 /lib:"%FW%\WPF"
set WPF=/r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll /r:System.Xaml.dll
if exist bin\new rmdir /s /q bin\new
mkdir bin\new

%CSC% /target:library /out:bin\new\Glide.Core.dll /r:WindowsBase.dll /r:PresentationCore.dll /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:System.Web.Extensions.dll /r:System.Drawing.dll src\Core\*.cs || goto failed
%CSC% /target:winexe /out:bin\new\Glide.exe /win32manifest:src\App\app.manifest /win32icon:src\App\Glide.ico %WPF% /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:bin\new\Glide.Core.dll /resource:src\App\Glide.ico,Glide.ico /resource:src\App\Microphone.png,Microphone.png /resource:src\App\Theme.xaml,Theme.xaml /resource:src\App\MainWindow.xaml,MainWindow.xaml /resource:src\App\ControlBar.xaml,ControlBar.xaml /resource:src\App\Paint.hlsl,Paint.hlsl src\App\*.cs || goto failed
%CSC% /target:winexe /out:bin\new\GlideSandbox.exe /win32manifest:src\App\app.manifest /r:System.Drawing.dll /r:System.Windows.Forms.dll src\Sandbox\*.cs || goto failed
copy /y src\App\app.config bin\new\Glide.exe.config >nul
copy /y src\App\app.config bin\new\GlideSandbox.exe.config >nul

:use
rem The library goes first. It cannot be replaced while any part of Glide runs, so the versions never get mixed.
for %%F in (Glide.Core.dll Glide.exe GlideSandbox.exe Glide.exe.config GlideSandbox.exe.config) do (
  if exist "bin\new\%%F" move /y "bin\new\%%F" "bin\%%F" >nul 2>nul
  if exist "bin\new\%%F" goto open
)
rmdir bin\new
echo Built bin\Glide.exe
exit /b 0

:open
rem Without the library here, Glide is on its way out, and Windows lets go of the program a little later. So wait for it, up to 20 seconds.
if not exist bin\new\Glide.Core.dll if %TRIES% lss 20 (
  set /a TRIES+=1 >nul
  ping -n 2 127.0.0.1 >nul
  goto use
)
echo The new version of Glide is ready, but the old one is still open.
echo Start Glide once more, and it changes over by itself.
exit /b 2

:failed
rmdir /s /q bin\new
echo Build failed.
exit /b 1
