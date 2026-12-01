@echo off
taskkill /IM AntigravityDesktopBeautify.exe /F >nul 2>&1
timeout /t 1 /nobreak >nul
if exist "%~dp0dist-prism\AntigravityDesktopBeautify.new.exe" (
    move /Y "%~dp0dist-prism\AntigravityDesktopBeautify.new.exe" "%~dp0dist-prism\AntigravityDesktopBeautify.exe" >nul 2>&1
)
start "" "%~dp0dist-prism\AntigravityDesktopBeautify.exe" --expand
