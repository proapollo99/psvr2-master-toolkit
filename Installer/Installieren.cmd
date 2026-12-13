@echo off
rem Startet die Installation (PowerShell, ohne Aenderung der Systemrichtlinie)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Installieren.ps1"
