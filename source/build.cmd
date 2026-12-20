@echo off
rem Rebuilds "AI Installer.exe" with the C# compiler that comes with Windows.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize /target:winexe /win32icon:icon.ico /out:"..\AI Installer.exe" /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /resource:catalog.json,catalog.json /resource:ui\index.html,index.html /resource:scripts\container.sh,container.sh /resource:scripts\dify.sh,dify.sh /resource:scripts\docker.sh,docker.sh /resource:scripts\gpu.sh,gpu.sh /resource:scripts\khoj.sh,khoj.sh /resource:scripts\lib.sh,lib.sh /resource:scripts\librechat.sh,librechat.sh /resource:scripts\models.sh,models.sh /resource:scripts\odysseus.sh,odysseus.sh /resource:scripts\ollama.sh,ollama.sh /resource:scripts\open-notebook.sh,open-notebook.sh /resource:scripts\relay.sh,relay.sh /resource:scripts\speed.sh,speed.sh /resource:scripts\split.sh,split.sh Program.cs
if errorlevel 1 (echo Build failed.) else (echo Built.)
pause
