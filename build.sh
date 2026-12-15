#!/bin/bash
# Compila o Achei.exe (.NET Framework 4.8, já vem no Windows 10/11)
set -e
cd "$(dirname "$0")"
R=/home/claude/refasm/v4.8
CSC="dotnet /usr/lib/dotnet/sdk/8.0.134/Roslyn/bincore/csc.dll"
mkdir -p out/app
$CSC -nologo -langversion:7.3 -nostdlib -noconfig -optimize+ -platform:anycpu -target:winexe \
  -out:out/app/Achei.exe -win32icon:res/Achei.ico -win32manifest:res/app.manifest -resource:res/Achei.ico,Achei.ico \
  -r:$R/mscorlib.dll -r:$R/System.dll -r:$R/System.Core.dll -r:$R/System.Drawing.dll -r:$R/System.Windows.Forms.dll \
  src/Native.cs src/Engine/*.cs src/UI/*.cs src/App/*.cs
cp res/Achei.exe.config out/app/Achei.exe.config
ls -la out/app
