@echo off
rem Updates Autsheet from GitHub and installs it for AutoCAD 2021-2026. Close AutoCAD first.
cd /d "%~dp0"
tasklist /fi "imagename eq acad.exe" | find /i "acad.exe" >nul && (echo Close AutoCAD first, then run this again. & pause & exit /b 1)
git fetch origin claude/stoic-cannon-l9a9h1 || goto fail
git checkout claude/stoic-cannon-l9a9h1 || goto fail
git pull --ff-only origin claude/stoic-cannon-l9a9h1 || goto fail
powershell -ExecutionPolicy Bypass -File deploy\install.ps1 || goto fail
echo.
echo Done. Start AutoCAD and run ASSHEET.
pause
exit /b 0
:fail
echo.
echo Update failed. Nothing was installed. If git reports local changes, send Claude a screenshot.
pause
exit /b 1
