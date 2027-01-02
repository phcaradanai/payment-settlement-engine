@echo off
rem Double-click this file to open the shop. The guide: docs\shop\README.th.md
title Shop
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0deploy\shop\shop.ps1"
if errorlevel 1 pause
