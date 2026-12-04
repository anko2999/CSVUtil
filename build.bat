@echo off
rem Build CsvDiffMerge.exe with the csc.exe bundled in .NET Framework (no Visual Studio needed).
rem Usage: build.bat [nopause]
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
pushd "%~dp0CsvDiffMerge"
if not exist bin mkdir bin
"%CSC%" /nologo /target:winexe /optimize+ /out:bin\CsvDiffMerge.exe /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll *.cs Properties\AssemblyInfo.cs
if errorlevel 1 (
  echo BUILD FAILED
  popd
  if /i not "%~1"=="nopause" pause
  exit /b 1
)
copy /y App.config bin\CsvDiffMerge.exe.config >nul
echo OK: %~dp0CsvDiffMerge\bin\CsvDiffMerge.exe
popd
if /i not "%~1"=="nopause" pause
exit /b 0
