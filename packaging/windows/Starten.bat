@echo off
rem Startet das Programm in diesem Fenster. Zum Beenden das Fenster schliessen.
cd /d "%~dp0"
set PORT=5100
for /f "usebackq" %%p in (`powershell -NoProfile -Command "[regex]::Match((Get-Content -Raw appsettings.json),'\*:(\d+)').Groups[1].Value"`) do set PORT=%%p
rem Der Browser kommt etwas spaeter, dann antwortet das Programm schon
start "" /min cmd /c "timeout /t 5 /nobreak >nul & start http://localhost:%PORT%"
Abgesucht.exe
pause
