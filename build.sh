#!/bin/sh
# The mod itself (load_timer.wotmod) is built with: python2.7 mod/build.py
# Builds on Linux: needs mono-mcs, curl and unzip. On Windows use build.bat.
set -e
cd "$(dirname "$0")"
V=1.0.3; P=microsoft.netframework.referenceassemblies.net45
if [ ! -d refs ]; then
  curl -fsSL -o refs.zip "https://api.nuget.org/v3-flatcontainer/$P/$V/$P.$V.nupkg"
  unzip -q refs.zip -d refs && rm refs.zip
fi
D=refs/build/.NETFramework/v4.5
R="-langversion:5 -optimize -target:winexe -nostdlib -noconfig -lib:$D -r:mscorlib.dll,System.dll,System.Core.dll,System.Windows.Forms.dll,System.Drawing.dll,System.Management.dll"
mcs $R -out:WoT-Loading-Doctor.exe src/Doctor.cs src/Common.cs
mcs $R -out:WoT-Garage-Booster.exe -resource:load_timer.wotmod,load_timer.wotmod src/Booster.cs src/Times.cs src/Common.cs
