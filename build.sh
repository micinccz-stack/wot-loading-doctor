#!/bin/sh
# Needs mono-mcs. Output runs on Windows 10/11 with nothing to install.
cd "$(dirname "$0")" && mcs -optimize -target:exe -out:WoT-Loading-Doctor.exe -resource:WoT-Loading-Doctor.ps1,doctor.ps1 Launcher.cs
