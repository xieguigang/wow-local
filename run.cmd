@echo off
cd /d "%~dp0"
"%~dp0bin\x64\Release\net10.0\LLMBot.exe" --config "%~dp0LLMBot.ini" %*
