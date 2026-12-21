@echo off
cd /d "%~dp0"
dotnet "%~dp0/Bot/LLMBot.dll" --config "%~dp0/configs/LLMBot.ini" %*
