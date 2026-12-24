@echo off
setlocal
cd /d "%~dp0"
title OpenATC Radio

REM start-radio.bat [--mock] [brain]   brain: Api, Claude, Codex, OpenCode or Agy
set "OPTIONS="
:next
if "%~1"=="" goto start
if /I "%~1"=="--mock" (set "OPTIONS=%OPTIONS% -Mock") else if /I "%~1"=="-mock" (set "OPTIONS=%OPTIONS% -Mock") else (set "OPTIONS=%OPTIONS% -Brain %~1")
shift
goto next

:start
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\start-openatc.ps1 -Web%OPTIONS%
if errorlevel 1 pause
