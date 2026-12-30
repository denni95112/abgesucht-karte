@echo off
rem Erfundene Drohnen zum Ueben und Zeigen, mit eigener Datenbank und ohne Verbindung zu UAV-BOS
cd /d "%~dp0"
start "" /min cmd /c "timeout /t 5 /nobreak >nul & start http://localhost:5101"
Abgesucht.exe --demo --urls=http://*:5101
pause
