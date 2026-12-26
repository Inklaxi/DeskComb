@echo off
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /win32icon:deskcomb.ico /out:DeskComb.exe DeskComb.cs
if errorlevel 1 (echo Build failed.) else (echo Done: DeskComb.exe is ready.)
pause
