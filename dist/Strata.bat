@echo off
chcp 65001 >nul
title Strata
setlocal
set "STRATA_DATA_DIR=W:\Strata"
set "STRATA=W:\Strata\terminal\current\bin\strata.cmd"
for /f %%a in ('echo prompt $E^| cmd') do set "E=%%a"
rem Strata Terminal theme: dark slate background, teal-green accent, white headings, gray hints
set "BG=%E%[48;2;30;34;38m"
set "N=%E%[0m%BG%%E%[38;2;220;222;224m"
set "G=%E%[1;38;2;46;204;143m"
set "W=%E%[1;38;2;245;245;245m"
set "D=%E%[22;38;2;140;142;144m"
set "R=%E%[1;38;2;230;40;90m"
set "VIS=cpu"
set "ESP=on"
set "ESPARGS=--set control-vector-scaled=W:\Strata\terminal\current\data\experimental-speed-projection\Qwen3.8-Flash-Next-experimental-speed-projection.gguf:1.0 --set control-vector-layer-range=4-44 --set cvec-mode=project --set cvec-dir=per-layer"

:menu
set "EL=%G%ON%N%   %D%refusal-direction projection, layers 4-44%N%"
if "%ESP%"=="off" set "EL=%R%OFF%N%"
set "VL=%G%ON%N%   %D%pictures are read on the CPU%N%"
if "%VIS%"=="off" set "VL=%R%OFF%N%  %D%text only%N%"
echo %N%%E%[2J%E%[H
echo  %G%STRATA  Start%N%     %D%W:\Strata%N%                          %G%[READY]%N%
echo  %G%[Presets]%N%  V Vision  P Projection  L Launcher  S Stop
echo  %D%--------------------------------------------------------------------%N%
echo.
echo  %G%███████╗████████╗██████╗  █████╗ ████████╗ █████╗%N%
echo  %G%██╔════╝╚══██╔══╝██╔══██╗██╔══██╗╚══██╔══╝██╔══██╗%N%
echo  %G%███████╗   ██║   ██████╔╝███████║   ██║   ███████║%N%
echo  %G%╚════██║   ██║   ██╔══██╗██╔══██║   ██║   ██╔══██║%N%
echo  %G%███████║   ██║   ██║  ██║██║  ██║   ██║   ██║  ██║%N%
echo  %G%╚══════╝   ╚═╝   ╚═╝  ╚═╝╚═╝  ╚═╝   ╚═╝   ╚═╝  ╚═╝%N%
echo.
echo  %W%Saved presets%N%
set CNT=0
for /f "usebackq delims=" %%p in (`powershell -NoProfile -Command "try { (& $env:STRATA launch --list-presets --output json | ConvertFrom-Json).presets.name } catch {}"`) do call :add "%%p"
if %CNT%==0 echo    %D%none yet: press l to make one%N%
echo.
echo  %W%Vision%N%       %VL%
echo  %W%Projection%N%   %EL%
echo.
echo  %D%1-9 preset   v vision   p projection   l launcher   s stop   q quit%N%
echo.
set "c="
set /p "c= %G%>%N% "
if /i "%c%"=="q" goto end
if /i "%c%"=="v" goto togglevision
if /i "%c%"=="p" goto toggleesp
if /i "%c%"=="l" goto launcher
if /i "%c%"=="s" goto stop
if not defined c goto menu
if not defined p%c% goto menu
call set "pick=%%p%c%%%"
set "X="
if "%ESP%"=="on" set "X=%ESPARGS%"
echo %E%[0m
powershell -NoLogo -NoExit -Command "& $env:STRATA launch --preset $env:pick --vision $env:VIS %X% --restart"
exit /b

:toggleesp
if "%ESP%"=="off" goto espon
set "ESP=off"
goto menu
:espon
set "ESP=on"
goto menu

:togglevision
if "%VIS%"=="off" goto vison
set "VIS=off"
goto menu
:vison
set "VIS=cpu"
goto menu

:launcher
echo %E%[0m
powershell -NoLogo -NoExit -Command "& $env:STRATA launch"
exit /b

:stop
call "%STRATA%" launch --stop
pause
goto menu

:end
echo %E%[0m
exit /b

:add
set /a CNT+=1
set "p%CNT%=%~1"
echo    %G%[%CNT%]%N% %W%%~1%N%
exit /b
