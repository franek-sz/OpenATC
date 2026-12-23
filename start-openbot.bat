@echo off
setlocal
cd /d "%~dp0"

set "MODE=Live"
if /I "%~1"=="--mock" set "MODE=Mock"
if /I "%~1"=="-mock" set "MODE=Mock"

title OpenATC Server (%MODE%) - OpenBot

REM Stop any stale OpenATC.Server instance holding port 5210
taskkill /IM OpenATC.Server.exe /F >nul 2>&1

echo Building OpenATC.Server (Release)...
dotnet build src\OpenATC.Server -c Release --nologo -v quiet
if errorlevel 1 (
    echo.
    echo Build failed.
    pause
    exit /b 1
)

echo.
echo ============================================
echo  OpenATC Server (%MODE% mode) for OpenBot
echo  MCP URL: http://127.0.0.1:5210/mcp
echo  Status:  http://127.0.0.1:5210/status
echo  Close this window or press Ctrl+C to stop.
echo ============================================
echo.

"src\OpenATC.Server\bin\Release\net9.0\OpenATC.Server.exe" --OpenAtc:Mode=%MODE% --OpenAtc:Url=http://127.0.0.1:5210
if errorlevel 1 (
    echo.
    echo OpenATC.Server exited with an error.
    pause
)
