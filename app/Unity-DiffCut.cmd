@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
set "game=%~f1"
cd /d "%~dp0" || exit /b 1
"engine\unityfs-container-portable\python\python.exe" -I -B -X utf8 Unity-DiffCut.py "%game%"
pause
