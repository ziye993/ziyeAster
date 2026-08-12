@echo off
setlocal EnableExtensions
REM Manual KMDF build. Must match OS Wdf01000.sys (this machine: 1.35).

set KIT=D:\Windows Kits\10
set KITVER=10.0.28000.0
set KMDFVER=1.35
set OUTDIR=%~dp0..\artifacts\driver\x64\Debug
set SRC=%~dp0..\src\driver\ZiyeAsterHidFilter

if not exist "%OUTDIR%" mkdir "%OUTDIR%"

set INCLUDE=%KIT%\Include\%KITVER%\km;%KIT%\Include\%KITVER%\shared;%KIT%\Include\wdf\kmdf\%KMDFVER%;%SRC%\..\..\common;%INCLUDE%
set LIB=%KIT%\Lib\%KITVER%\km\x64;%KIT%\Lib\wdf\kmdf\x64\%KMDFVER%;%LIB%

pushd "%SRC%"
cl /nologo /c /Zi /W3 /WX- /kernel /D_WIN64 /D_AMD64_ /DAMD64 ^
  /DKMDF_VERSION_MAJOR=1 /DKMDF_VERSION_MINOR=35 ^
  /Fo"%OUTDIR%\\" driver.c policy.c queue.c log.c connect.c
if errorlevel 1 goto :fail

link /nologo /driver /entry:FxDriverEntry /subsystem:native /debug ^
  /out:"%OUTDIR%\ZiyeAsterHidFilter.sys" ^
  "%OUTDIR%\driver.obj" "%OUTDIR%\policy.obj" "%OUTDIR%\queue.obj" "%OUTDIR%\log.obj" "%OUTDIR%\connect.obj" ^
  ntoskrnl.lib hal.lib wdfldr.lib wdfdriverentry.lib BufferOverflowFastFailK.lib wdmsec.lib
if errorlevel 1 goto :fail
popd

if exist "%SRC%\ZiyeAsterHidFilter.inf" copy /Y "%SRC%\ZiyeAsterHidFilter.inf" "%OUTDIR%\ZiyeAsterHidFilter.inf" >nul
echo Built: %OUTDIR%\ZiyeAsterHidFilter.sys (KMDF %KMDFVER%)
exit /b 0

:fail
popd
echo BUILD FAILED
exit /b 1
