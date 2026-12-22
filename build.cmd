@echo off
rem Builds MotiveFix.exe into the "dist" folder.
rem
rem  * If the .NET SDK is installed, this uses "dotnet build" on the project (same as CI).
rem  * Otherwise it falls back to the C# compiler that ships with Windows itself,
rem    so you can build without installing anything.
rem  * "build.cmd legacy" forces the built-in compiler (CI uses this to make sure it keeps working).
setlocal
cd /d "%~dp0"
set OUT=dist
if not exist "%OUT%" mkdir "%OUT%"

if /i "%~1"=="legacy" goto :legacy
where dotnet >nul 2>nul
if %errorlevel%==0 (
  dotnet build src\MotiveFix\MotiveFix.csproj -c Release -o "%OUT%" --nologo -v minimal
  if errorlevel 1 goto :fail
  goto :ok
)

echo .NET SDK not found, using the compiler built into Windows.
:legacy
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ ^
  /win32manifest:src\MotiveFix\app.manifest ^
  /win32icon:src\MotiveFix\app.ico ^
  /resource:src\MotiveFix\app.ico,MotiveFix.app.ico ^
  /out:"%OUT%\MotiveFix.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /recurse:src\MotiveFix\*.cs
if errorlevel 1 goto :fail

:ok
echo.
echo Built %OUT%\MotiveFix.exe
exit /b 0

:fail
echo.
echo Build failed.
exit /b 1
