@echo off
chcp 936 >nul 2>&1
title SWT Environment Probe
echo.
echo  ============================================
echo    银狼以太工坊 - 环境检测
echo  ============================================
echo.
echo  正在收集系统信息，请稍候（约 10-30 秒）...
echo.

set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS%" set "PS=powershell.exe"

"%PS%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0SWT-Probe.ps1"

echo.
echo  完成。报告已生成在同目录：SWT-EnvReport.txt
echo.
pause
