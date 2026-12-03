@echo off
rem ===================================================================
rem  SWT PoC launcher - runs at logon inside the Win7 test VM
rem  Pulls the published PoC from the VMware shared folder to C:\SWT
rem  then launches it. Result report goes to C:\SWT\poc-result.txt
rem ===================================================================
setlocal
set LOG=C:\swt-launch.log
echo [start] %DATE% %TIME% > "%LOG%"

rem give the shared folder service time to come up after boot
timeout /t 20 /nobreak >nul

if not exist C:\SWT mkdir C:\SWT

set RETRY=0
:copyloop
set /a RETRY+=1
echo [copy] attempt %RETRY% >> "%LOG%"
xcopy "\\vmware-host\Shared Folders\guest\poc\*" "C:\SWT\" /E /Y /Q >> "%LOG%" 2>&1
if exist C:\SWT\SWT-PoC.exe goto launch
if %RETRY% GEQ 12 goto fail
timeout /t 10 /nobreak >nul
goto copyloop

:launch
echo [launch] starting PoC >> "%LOG%"
start "" "C:\SWT\SWT-PoC.exe"
echo [done] %DATE% %TIME% >> "%LOG%"
goto end

:fail
echo [fail] could not copy PoC from shared folder >> "%LOG%"

:end
endlocal
