# Runs the committed exe files on real Windows against a stand-in game.
param([string]$Part)
$ErrorActionPreference = 'Stop'
$out = New-Item -ItemType Directory -Force out
$g = 'C:\Games\World_of_Tanks_EU'
New-Item -ItemType Directory -Force "$g\res\packages", "$g\mods\2.0.0.0", "$g\mods\1.9.0.0", "$g\res_mods\2.0.0.0" | Out-Null
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe "/out:$g\WorldOfTanks.exe" test\FakeGame.cs
Set-Content "$g\paths.xml" '<root><Paths><Path>./res_mods/2.0.0.0</Path><Path>./mods/2.0.0.0</Path></Paths></root>'
Set-Content "$g\mods\2.0.0.0\test.wotmod" x
Set-Content "$g\mods\1.9.0.0\old.wotmod" x
Set-Content "$g\python.log" "INFO: start by $env:USERNAME`r`n  File `"gui/mods/mod_test.py`", line 3`r`nERROR: [EXCEPTION] x"
foreach ($n in 'gui-part1.pkg', 'hangar_v3.pkg', '01_karelia.pkg') { [IO.File]::WriteAllBytes("$g\res\packages\$n", (New-Object byte[] 50MB)) }

function Check([string]$name, [bool]$ok) { if ($ok) { Write-Host "::notice::PASS $name" } else { Write-Host "::error::FAIL $name"; $script:failed = $true } }
function Stop-Fake { Get-Process WorldOfTanks -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2 }
function Doctor([string]$name, [int]$stage) {
    $p = Start-Process .\WoT-Loading-Doctor.exe "--auto $stage 24 `"$out\doctor-$name.png`"" -PassThru
    if (-not $p.WaitForExit(240000)) { $p.Kill(); Write-Host 'TIMEOUT' }
    $r = Get-ChildItem "$([Environment]::GetFolderPath('Desktop'))\WoT-report-*.txt" | Sort-Object LastWriteTime | Select-Object -Last 1
    Copy-Item $r "$out\doctor-$name.txt"; Get-Content -Raw $r
}
if ($Part -eq 'idle') {
$game = Start-Process "$g\WorldOfTanks.exe" -WorkingDirectory $g -PassThru; Start-Sleep 4
$t = Doctor 'idle' 3; Write-Host $t
Check 'idle game is reported as waiting' ($t -match 'waiting for something and doing no work')
Check 'mod found in log' ($t -match 'mod_test')
Check 'only active mods counted' ($t -match 'Active mod files: 1')
Check 'user name hidden' ($t -match 'start by <USER>')
Check 'every part finished' ($t -notmatch 'could not finish')
Stop-Fake
}
if ($Part -eq 'loop') {
Set-Content "$g\loop.txt" x
$game = Start-Process "$g\WorldOfTanks.exe" -WorkingDirectory $g -PassThru; Start-Sleep 8
$t = Doctor 'loop' 2
Check 'frozen game is reported as busy loop' ($t -match 'stuck in a busy loop')
Stop-Fake; Remove-Item "$g\loop.txt"
}
if ($Part -eq 'none') {
$t = Doctor 'none' 1
Check 'game that never starts is reported' ($t -match 'never started')
}
if ($Part -eq 'booster') {
$p = Start-Process .\WoT-Garage-Booster.exe "--mods off `"$g`"" -PassThru -Wait
Check 'mods off: files moved to backup' ((Test-Path "$g\_mods_off_by_booster\mods\2.0.0.0\test.wotmod") -and -not (Test-Path "$g\mods\2.0.0.0\test.wotmod") -and (Test-Path "$g\mods\2.0.0.0") -and (Test-Path "$g\mods\1.9.0.0\old.wotmod"))
Set-Content "$g\mods\2.0.0.0\new.wotmod" y
$p = Start-Process .\WoT-Garage-Booster.exe "--mods on `"$g`"" -PassThru -Wait
Check 'mods on: refuses to overwrite new files' ($p.ExitCode -eq 1 -and (Test-Path "$g\mods\2.0.0.0\new.wotmod") -and (Test-Path "$g\_mods_off_by_booster\mods\2.0.0.0\test.wotmod"))
Remove-Item "$g\mods\2.0.0.0\new.wotmod"
$p = Start-Process .\WoT-Garage-Booster.exe "--mods on `"$g`"" -PassThru -Wait
Check 'mods on: files are back, backup gone' ((Test-Path "$g\mods\2.0.0.0\test.wotmod") -and -not (Test-Path "$g\_mods_off_by_booster"))

$p = Start-Process .\WoT-Garage-Booster.exe "--auto `"$out\booster.png`"" -PassThru
if (-not $p.WaitForExit(120000)) { $p.Kill(); Write-Host 'TIMEOUT' }
Check 'booster started the game' ([bool](Get-Process WorldOfTanks -ErrorAction SilentlyContinue))
$times = Get-Content "$env:APPDATA\WoTGarageBooster\times.txt"; $times
Check 'booster recorded the time' ($times -match '\|boost\|mods on\|\d+$')
Stop-Fake
}
if ($Part -eq 'timer') {
$t = "$g\mods\2.0.0.0\load_timer.wotmod"
Start-Process .\WoT-Garage-Booster.exe "--timer on `"$g`"" -Wait
Check 'load timer installed unchanged' ((Test-Path $t) -and (Get-FileHash $t).Hash -eq (Get-FileHash load_timer.wotmod).Hash)
$c = New-Item -ItemType Directory -Force "$g\mods\configs\load_timer"
Copy-Item test\last_start.txt $c
Set-Content "$c\delay.txt" 'mod_battle_stats'
$p = Start-Process .\WoT-Garage-Booster.exe "--times `"$g`" `"$out\times.png`"" -PassThru -Wait
Check 'load times window opens' ($p.ExitCode -eq 0 -and (Test-Path "$out\times.png"))
Start-Process .\WoT-Garage-Booster.exe "--timer off `"$g`"" -Wait
Check 'load timer removed, other mods kept' (-not (Test-Path $t) -and (Test-Path "$g\mods\2.0.0.0\test.wotmod"))
Invoke-WebRequest https://www.python.org/ftp/python/2.7.18/python-2.7.18.amd64.msi -OutFile py.msi
Start-Process msiexec '/i py.msi /qn TARGETDIR=C:\py27 ADDLOCAL=DefaultFeature' -Wait
& C:\py27\python.exe test\test_mod.py
Check 'mod works with Python 2.7 on Windows' ($LASTEXITCODE -eq 0)
}
if ($script:failed) { exit 1 }
