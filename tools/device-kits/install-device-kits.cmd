@echo off
rem Install the Kits in hapbeat-demos\device-kits on Hapbeats over Wi-Fi. Example: install-device-kits.cmd --erase-first   (see install-device-kits.py)
set "PY=python"
where python >nul 2>nul || set "PY=py -3"
%PY% "%~dp0install-device-kits.py" %*
pause
