@echo off
rem Build, then start CsvDiffMerge.exe if the build succeeded.
rem Usage: build_run.bat [left folder or csv] [right folder or csv]
call "%~dp0build.bat" nopause
if errorlevel 1 (
  pause
  exit /b 1
)
start "" "%~dp0CsvDiffMerge\bin\CsvDiffMerge.exe" %*
