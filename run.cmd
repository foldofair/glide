@echo off
rem Opens Glide. Builds it first if that has not been done yet, or switches to a new version that is waiting.
rem If Glide is open, it is only called, and changes over to the waiting version by itself.
if exist "%~dp0bin\new\" call "%~dp0build.cmd" --use >nul
if not exist "%~dp0bin\Glide.exe" call "%~dp0build.cmd" || (pause & exit /b 1)
start "" "%~dp0bin\Glide.exe" %*
