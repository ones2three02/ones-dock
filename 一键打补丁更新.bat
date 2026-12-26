@echo off
chcp 65001 >nul
set "DIR=%~dp0"
if "%~1"=="" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%DIR%ApplyPatch.ps1"
) else (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%DIR%ApplyPatch.ps1" -PatchZip "%~1"
)
