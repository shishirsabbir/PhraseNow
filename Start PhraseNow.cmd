@echo off
cd /d "%~dp0"
if exist "PhraseNow.exe" (
    start "" "%~dp0PhraseNow.exe"
    exit /b 0
)
if not exist ".venv\Scripts\pythonw.exe" (
    echo Run the setup commands in README.md first.
    pause
    exit /b 1
)
start "" ".venv\Scripts\pythonw.exe" "app.py"
