# WoT Loading Doctor - finds out why World of Tanks (PC) hangs on loading.
# Read-only: it does not change, inject into, or close the game, and sends nothing anywhere.
# The only file it writes is a text report on the Desktop. Works with Windows PowerShell 5.1.

$ErrorActionPreference = 'SilentlyContinue'
$SampleSeconds = 2
$WatchSeconds  = 120     # how long to watch the game
$StartWait     = 300     # how long to wait for the game to be started
$TailSeconds   = 30      # the verdict is based on the last part of the watch

$script:Findings = New-Object System.Collections.ArrayList
$script:Report   = New-Object System.Collections.ArrayList
$script:Rank     = @{ LIKELY = 0; POSSIBLE = 1; INFO = 2 }

function Out-Line([string]$Text = '', [string]$Color = 'Gray') {
    Write-Host $Text -ForegroundColor $Color
    [void]$script:Report.Add($Text)
}
function Out-Section([string]$Text) { Out-Line; Out-Line "=== $Text ===" 'Cyan' }
function Add-Finding([string]$Level, [string]$Title, [string]$Evidence, [string]$Fix) {
    [void]$script:Findings.Add([pscustomobject]@{ Level = $Level; Title = $Title; Evidence = $Evidence; Fix = $Fix })
}
function Hide-Personal([string]$Text) {
    foreach ($pair in @(@($env:USERPROFILE, '%USERPROFILE%'), @($env:COMPUTERNAME, '<PC>'), @($env:USERNAME, '<USER>'))) {
        if ($pair[0] -and $pair[0].Length -ge 3) { $Text = $Text -ireplace [regex]::Escape($pair[0]), $pair[1].Replace('$', '$$') }
    }
    $Text
}

# ---------------------------------------------------------------- finding the game
function Get-GameProcess {
    # The small starter and the real client share one name; the client is the bigger one.
    Get-CimInstance Win32_Process -Filter "Name='WorldOfTanks.exe'" |
        Sort-Object { [double]$_.WorkingSetSize } -Descending | Select-Object -First 1
}
function Get-GameRoot([string]$ExePath) {
    if (-not $ExePath) { return $null }
    $dir = Split-Path $ExePath -Parent
    if ((Split-Path $dir -Leaf) -match '^win(32|64)$') { $dir = Split-Path $dir -Parent }
    $dir
}
function Find-GameFolders {
    $c = New-Object System.Collections.ArrayList
    foreach ($k in 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
                   'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
                   'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*') {
        Get-ItemProperty $k | Where-Object { $_.DisplayName -match '^World of Tanks' -and $_.InstallLocation } |
            ForEach-Object { [void]$c.Add($_.InstallLocation.Trim('"')) }
    }
    $libs = @()
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath
    if ($steam) {
        $libs += $steam
        $vdf = Get-Content -Raw -LiteralPath (Join-Path $steam 'steamapps/libraryfolders.vdf')
        if ($vdf) { $libs += [regex]::Matches($vdf, '"path"\s+"([^"]+)"') | ForEach-Object { $_.Groups[1].Value -replace '\\\\', '\' } }
    }
    foreach ($l in $libs) {
        $s = Join-Path $l 'steamapps/common/World of Tanks'
        [void]$c.Add($s)
        Get-ChildItem -LiteralPath $s -Directory | ForEach-Object { [void]$c.Add($_.FullName) }
    }
    foreach ($d in [IO.DriveInfo]::GetDrives() | Where-Object { $_.DriveType -eq 'Fixed' -and $_.IsReady }) {
        foreach ($p in 'Games', 'Program Files', 'Program Files (x86)', '') {
            Get-ChildItem -Path (Join-Path (Join-Path $d.Name $p) 'World_of_Tanks*') -Directory |
                ForEach-Object { [void]$c.Add($_.FullName) }
        }
    }
    $c | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'WorldOfTanks.exe')) } | Select-Object -Unique
}

# ---------------------------------------------------------------- game log
function Get-LogFile([string]$Root) {
    if (-not $Root) { return $null }
    'python.log', 'win64/python.log', 'win32/python.log' | ForEach-Object { Get-Item -LiteralPath (Join-Path $Root $_) } |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
}
function Read-LogFrom([string]$Path, [long]$Offset, [int]$MaxBytes = 400000) {
    # Opened with full sharing so the running game is never disturbed.
    $fs = $null
    try {
        $fs = New-Object IO.FileStream($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]'ReadWrite,Delete'))
        if ($Offset -gt $fs.Length) { $Offset = 0 }          # the game started a new log
        $start = [Math]::Max($Offset, $fs.Length - $MaxBytes)
        [void]$fs.Seek($start, [IO.SeekOrigin]::Begin)
        $sr = New-Object IO.StreamReader($fs, [Text.Encoding]::UTF8)
        return @($sr.ReadToEnd() -split "`r?`n" | Where-Object { $_.Trim() })
    } catch { return @() } finally { if ($fs) { $fs.Dispose() } }
}
function Get-LogProblems([string[]]$Lines) {
    $all = $Lines -join "`n"
    [pscustomobject]@{
        Errors = @($Lines | Where-Object { $_ -match '\bERROR\b|\bCRITICAL\b|EXCEPTION|Traceback|^\s*\w+(Error|Exception):' })
        Mods   = @([regex]::Matches($all, '(?i)gui[\\/]mods[\\/](mod_\w+)') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
        Memory = [bool]($all -match '(?i)MemoryError|out of memory|bad_alloc|E_OUTOFMEMORY')
        Device = [bool]($all -match '(?i)DXGI_ERROR|device (was )?(lost|removed|hung)')
    }
}

# ---------------------------------------------------------------- watching
function Get-Sample($Proc, $Prev, [string]$LogPath) {
    $id = $Proc.ProcessId
    $os = Get-CimInstance Win32_OperatingSystem
    $disk = Get-CimInstance Win32_PerfFormattedData_PerfDisk_PhysicalDisk -Filter "Name='_Total'"
    $gpu = $null
    $eng = @(Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine -Filter "Name LIKE 'pid[_]$id[_]%'")
    if ($eng.Count) { $gpu = [double]($eng | Measure-Object UtilizationPercentage -Maximum).Maximum }
    $now = Get-Date
    $s = [pscustomobject]@{
        Time = $now; Cpu100ns = [double]$Proc.KernelModeTime + [double]$Proc.UserModeTime
        IoBytes = [double]$Proc.ReadTransferCount
        CorePct = $null; ReadMBs = $null; GpuPct = $gpu
        MemMB = [Math]::Round([double]$Proc.WorkingSetSize / 1MB)
        FreeMB = [Math]::Round([double]$os.FreePhysicalMemory / 1KB)
        FreeCommitMB = [Math]::Round([double]$os.FreeVirtualMemory / 1KB)
        DiskBusy = if ($disk) { [Math]::Max(0, 100 - [double]$disk.PercentIdleTime) } else { $null }
        Responding = (Get-Process -Id $id).Responding
        LogBytes = if ($LogPath) { [double](Get-Item -LiteralPath $LogPath).Length } else { $null }
    }
    if ($Prev) {
        $sec = ($now - $Prev.Time).TotalSeconds
        if ($sec -gt 0) {
            $s.CorePct = [Math]::Round([Math]::Max(0, ($s.Cpu100ns - $Prev.Cpu100ns) / 1e7 / $sec * 100))
            $s.ReadMBs = [Math]::Round([Math]::Max(0, ($s.IoBytes - $Prev.IoBytes) / 1MB / $sec), 2)
        }
    }
    $s
}
function Get-Average($Items, [string]$Name) {
    $v = @($Items | Where-Object { $null -ne $_.$Name } | ForEach-Object { [double]$_.$Name })
    if ($v.Count) { [Math]::Round(($v | Measure-Object -Average).Average, 2) } else { $null }
}
function Add-RuntimeFindings($Samples, [bool]$Exited, [string]$Stage) {
    if ($Exited) {
        Add-Finding 'LIKELY' 'The game closed by itself (crash, not just slow loading)' 'WorldOfTanks.exe disappeared while being watched.' 'Look at the crash events and log errors in this report. Try safe mode (no mods), then "Check and repair" in Wargaming Game Center.'
        return
    }
    if ($Stage -eq '5') { return }
    $valid = @($Samples | Where-Object { $null -ne $_.CorePct })
    if ($valid.Count -lt 3) {
        Add-Finding 'INFO' 'Not enough measurements to judge what the game was doing' "$($valid.Count) usable samples." 'Run the tool again and let it watch for at least 30 seconds while the game is stuck.'
        return
    }
    $end = $valid[-1].Time
    $tail = @($valid | Where-Object { ($end - $_.Time).TotalSeconds -le $TailSeconds })
    $cpu = Get-Average $tail 'CorePct'; $read = Get-Average $tail 'ReadMBs'; $busy = Get-Average $tail 'DiskBusy'
    $free = Get-Average $tail 'FreeMB'; $commit = Get-Average $tail 'FreeCommitMB'
    $frozen = @($tail | Where-Object { $_.Responding -eq $false }).Count / $tail.Count
    $ev = "Last $($tail.Count) samples: CPU $cpu% of one core, reading $read MB/s, disk busy $busy%, window frozen in $([Math]::Round($frozen * 100))% of samples."

    if ($free -lt 700 -or $commit -lt 1000) {
        Add-Finding 'LIKELY' 'The PC is running out of memory' "Average free RAM $free MB, free RAM + page file $commit MB." 'Close browsers and other apps, set the Windows page file to "System managed", and lower the texture quality.'
    }
    if ($busy -ge 85 -and $read -lt 20) {
        Add-Finding 'LIKELY' 'The disk is the bottleneck' $ev 'Stop downloads, updates and scans. Check the disk health. If the game is on a hard disk, move it to an SSD.'
    } elseif ($read -ge 1) {
        Add-Finding 'POSSIBLE' 'The game is still loading files (slow, not frozen)' $ev 'Give it a few more minutes. If it never finishes, run "Check and repair" in Wargaming Game Center.'
    } elseif ($cpu -lt 5) {
        Add-Finding 'LIKELY' 'The game is waiting for something and doing no work' $ev 'Usual reasons are the network/login, antivirus or overlay software, or a deadlock. Turn off VPN and overlays, add the game folder to antivirus exceptions, and try safe mode.'
    } elseif ($frozen -ge 0.5 -and $cpu -ge 60) {
        Add-Finding 'LIKELY' 'The game is stuck in a busy loop' $ev 'Usual reasons are a broken mod or damaged game files. Try safe mode first, then "Check and repair".'
    } else {
        Add-Finding 'POSSIBLE' 'The game is running but not loading files' $ev 'It is probably waiting for the server, or a script or mod failed. See the network section and the log errors.'
    }
    if ($Stage -eq '3') {
        Add-Finding 'POSSIBLE' 'Stuck while logging in or entering the garage' 'You chose this stage.' 'Check the server status on the Wargaming site, try another server on the login screen, turn off VPN, restart the router, or try a phone hotspot.'
    } elseif ($Stage -eq '4') {
        Add-Finding 'POSSIBLE' 'Stuck while loading a battle' 'You chose this stage.' 'Usual reasons are mods, a slow disk, a damaged map file or packet loss. Try safe mode, then "Check and repair".'
    }
}

# ---------------------------------------------------------------- PC checks
function Test-Tcp([string]$HostName, [int]$Port) {
    $c = New-Object Net.Sockets.TcpClient
    try {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $a = $c.BeginConnect($HostName, $Port, $null, $null)
        if (-not $a.AsyncWaitHandle.WaitOne(5000)) { return $null }
        $c.EndConnect($a)
        return [int]$sw.ElapsedMilliseconds
    } catch { return $null } finally { $c.Close() }
}
function Show-System([string]$Root) {
    Out-Section 'PC'
    $os = Get-CimInstance Win32_OperatingSystem
    $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
    Out-Line "Windows : $($os.Caption) build $($os.BuildNumber)"
    Out-Line "CPU     : $($cpu.Name)"
    Out-Line ("RAM     : {0:N1} GB total, {1:N1} GB free" -f ($os.TotalVisibleMemorySize / 1MB), ($os.FreePhysicalMemory / 1MB))
    foreach ($g in Get-CimInstance Win32_VideoController) {
        $date = if ($g.DriverDate) { ([datetime]$g.DriverDate).ToString('yyyy-MM-dd') } else { 'unknown' }
        Out-Line "GPU     : $($g.Name), driver $($g.DriverVersion) from $date"
        if ($g.DriverDate -and ((Get-Date) - [datetime]$g.DriverDate).TotalDays -gt 730 -and $g.Name -notmatch 'Basic|Virtual|Remote') {
            Add-Finding 'POSSIBLE' 'Old graphics driver' "$($g.Name) driver is from $date." 'Install the newest driver from NVIDIA, AMD or Intel.'
        }
        if ($g.Name -match 'Microsoft Basic') {
            Add-Finding 'LIKELY' 'No real graphics driver is installed' "Windows is using $($g.Name)." 'Install the driver from NVIDIA, AMD or Intel.'
        }
    }
    foreach ($p in @($env:SystemDrive, $Root) | Where-Object { $_ } | ForEach-Object { [IO.Path]::GetPathRoot("$_\") } | Select-Object -Unique) {
        $d = New-Object IO.DriveInfo($p)
        $gb = [Math]::Round($d.AvailableFreeSpace / 1GB, 1)
        Out-Line "Drive   : $p $gb GB free"
        if ($d.IsReady -and $gb -lt 5) { Add-Finding 'LIKELY' "Drive $p is almost full" "$gb GB free." 'Free at least 15-20 GB. Windows and the game need working space.' }
    }
    foreach ($d in Get-PhysicalDisk) {
        Out-Line "Disk    : $($d.FriendlyName), $($d.MediaType), health $($d.HealthStatus)"
        if ("$($d.HealthStatus)" -match 'Warning|Unhealthy|^1$|^2$') { Add-Finding 'LIKELY' 'Windows reports a failing disk' "$($d.FriendlyName): $($d.HealthStatus)" 'Back up important files now, then replace the disk.' }
    }
    if ("$((Get-MpPreference).EnableControlledFolderAccess)" -eq '1') {
        Add-Finding 'POSSIBLE' 'Windows "Controlled folder access" is on' 'It can block the game from writing its files.' 'Allow WorldOfTanks.exe in Windows Security > Ransomware protection.'
    }
    $names = @{ RTSS = 'RivaTuner'; MSIAfterburner = 'MSI Afterburner'; Discord = 'Discord overlay'; obs64 = 'OBS'
                'NVIDIA Overlay' = 'NVIDIA overlay'; GameOverlayUI = 'Steam overlay'; Overwolf = 'Overwolf'; ReShade = 'ReShade' }
    $run = @(Get-Process | Where-Object { $names.ContainsKey($_.ProcessName) } | ForEach-Object { $names[$_.ProcessName] } | Select-Object -Unique)
    if ($run.Count) { Add-Finding 'INFO' 'Overlay or recording programs are running' ($run -join ', ') 'As a test, close them completely and start the game again.' }
}
function Show-Events {
    Out-Section 'Windows errors in the last 7 days'
    $since = (Get-Date).AddDays(-7)
    $app = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000, 1002; StartTime = $since } |
        Where-Object { $_.ProviderName -in 'Application Error', 'Application Hang' -and "$($_.Properties[0].Value)" -match 'WorldOfTanks' })
    foreach ($e in $app | Select-Object -First 8) {
        # Properties are the same in every Windows language: 0 = program, 3 = faulting module, 6 = code
        $extra = if ($e.Id -eq 1000) { "crash in $($e.Properties[3].Value), code $($e.Properties[6].Value)" } else { 'stopped responding' }
        Out-Line "$($e.TimeCreated.ToString('yyyy-MM-dd HH:mm'))  WorldOfTanks $extra"
    }
    if ($app.Count) {
        $mods = ($app | Where-Object Id -eq 1000 | ForEach-Object { $_.Properties[3].Value } | Group-Object | Sort-Object Count -Descending | Select-Object -First 3 | ForEach-Object { "$($_.Name) x$($_.Count)" }) -join ', '
        Add-Finding 'POSSIBLE' 'Windows recorded game crashes or hangs' "$($app.Count) events. Crashing modules: $(if ($mods) { $mods } else { 'none, only hangs' })" 'nvwgf2umx/nvlddmkm/atidxx/amdxx = graphics driver. Another program''s DLL = close or remove that program. WorldOfTanks.exe = safe mode, then repair.'
    }
    $sys = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; StartTime = $since; Level = 1, 2, 3 } | Where-Object {
        ($_.ProviderName -eq 'disk' -and $_.Id -in 7, 11, 51, 153) -or ($_.ProviderName -match 'Ntfs' -and $_.Id -eq 55) -or
        ($_.ProviderName -eq 'Display' -and $_.Id -eq 4101) -or ($_.ProviderName -match '^nvlddmkm$|^amdkmdag$|WHEA-Logger') })
    foreach ($g in $sys | Group-Object ProviderName, Id) { Out-Line "$($g.Count)x $($g.Name), last $($g.Group[0].TimeCreated.ToString('yyyy-MM-dd HH:mm'))" }
    $n = @($sys | Where-Object { $_.ProviderName -match 'disk|Ntfs' }).Count
    if ($n) { Add-Finding 'LIKELY' 'Windows recorded disk errors' "$n events." 'Back up important files, check the disk with CrystalDiskInfo, and run: chkdsk /scan' }
    $n = @($sys | Where-Object { $_.ProviderName -match 'Display|nvlddmkm|amdkmdag' }).Count
    if ($n) { Add-Finding 'POSSIBLE' 'The graphics driver had errors or restarted' "$n events." 'Do a clean driver install and remove any GPU overclock.' }
    $n = @($sys | Where-Object { $_.ProviderName -match 'WHEA' }).Count
    if ($n) { Add-Finding 'POSSIBLE' 'Windows recorded hardware errors' "$n events." 'Remove CPU/RAM/GPU overclocks (including XMP as a test) and check temperatures.' }
    if (-not $app.Count -and -not $sys.Count) { Out-Line 'None found.' }
}
function Show-Mods([string]$Root) {
    Out-Section 'Mods'
    $paths = Get-Content -Raw -LiteralPath (Join-Path $Root 'paths.xml')
    $ver = if ($paths -match '(?<!_)mods[\\/](\d+(\.\d+)+)') { $Matches[1] } else { $null }
    Out-Line "Game version folder: $(if ($ver) { $ver } else { 'unknown' })"
    $files = @()
    foreach ($kind in 'mods', 'res_mods') {
        foreach ($d in Get-ChildItem -LiteralPath (Join-Path $Root $kind) -Directory | Where-Object { $_.Name -match '^\d+(\.\d+)+$' }) {
            if ($ver -and $d.Name -ne $ver) { continue }     # the game ignores folders of other versions
            $files += Get-ChildItem -LiteralPath $d.FullName -Recurse -File | Where-Object { $_.Name -notmatch '(?i)^readme' }
        }
    }
    $pk = @($files | Where-Object Extension -eq '.wotmod')
    Out-Line "Active mod files: $($files.Count) ($($pk.Count) .wotmod packages)"
    $pk | Select-Object -First 60 | ForEach-Object { Out-Line "  $($_.Name)" }
    if ($files.Count) { Add-Finding 'POSSIBLE' 'Mods are installed' "$($files.Count) active files." 'Mods are a very common reason for endless loading, especially after an update. In Wargaming Game Center open the arrow next to Play and start in safe mode. If that works, remove the mods.' }
}
function Show-Network([string]$Root) {
    Out-Section 'Network'
    $site = 'worldoftanks.eu'
    if ($Root -match '(?i)(_|[\\/])NA$') { $site = 'worldoftanks.com' } elseif ($Root -match '(?i)(_|[\\/])ASIA$') { $site = 'worldoftanks.asia' }
    $game = Test-Tcp $site 443
    $other = Test-Tcp 'www.microsoft.com' 443
    Out-Line "$site : $(if ($null -ne $game) { "reachable, $game ms" } else { 'NOT reachable' })"
    Out-Line "Internet : $(if ($null -ne $other) { "reachable, $other ms" } else { 'NOT reachable' })"
    Out-Line '(This tests the website only. The game servers use other ports and can still have a problem.)'
    if ($null -eq $game -and $null -eq $other) { Add-Finding 'LIKELY' 'No internet connection' 'Two different sites could not be reached.' 'Check the router, cable or Wi-Fi, VPN and firewall.' }
    elseif ($null -eq $game) { Add-Finding 'POSSIBLE' 'Wargaming cannot be reached but the internet works' "$site did not answer." 'Servers may be down, or DNS, firewall, VPN or provider is blocking it. Try a phone hotspot.' }
    $vpn = @(Get-NetAdapter | Where-Object { $_.Status -eq 'Up' -and $_.InterfaceDescription -match 'VPN|TAP-|WireGuard|Wintun|NordLynx|Hamachi|ZeroTier' })
    if ($vpn.Count) { Add-Finding 'POSSIBLE' 'A VPN or virtual network is active' (($vpn | ForEach-Object InterfaceDescription) -join ', ') 'Turn it off and try again.' }
}
function Show-Log([string]$LogPath, [long]$Offset, [bool]$FromStart) {
    Out-Section 'Game log (python.log)'
    if (-not $LogPath) { Out-Line 'Not found.'; return }
    $age = (Get-Date) - (Get-Item -LiteralPath $LogPath).LastWriteTime
    Out-Line ("File: $LogPath, last written {0:N0} minutes ago" -f $age.TotalMinutes)
    $lines = @(Read-LogFrom $LogPath $Offset)
    if (-not $FromStart) { $lines = @($lines | Select-Object -Last 400); Out-Line 'Note: some of these lines may be from an earlier start of the game.' }
    $p = Get-LogProblems $lines
    if ($p.Errors.Count) {
        Out-Line "Error lines: $($p.Errors.Count) (last 25 shown)" 'Yellow'
        $p.Errors | Select-Object -Last 25 | ForEach-Object { Out-Line "  $_" }
    } else { Out-Line 'No error lines.' }
    Out-Line 'Last 15 lines, showing how far the game got:'
    $lines | Select-Object -Last 15 | ForEach-Object { Out-Line "  $_" }
    $when = if ($FromStart) { 'during this start' } else { 'recently' }
    if ($p.Mods.Count -and $p.Errors.Count) { Add-Finding 'POSSIBLE' 'Mods appear in the log together with errors' (($p.Mods | Select-Object -First 10) -join ', ') 'Remove these mods first, or start in safe mode.' }
    elseif ($p.Errors.Count) { Add-Finding 'INFO' 'The game log contains errors' "$($p.Errors.Count) error lines $when." 'A few errors are normal. The ones just before it got stuck matter most.' }
    if ($p.Memory) { Add-Finding 'LIKELY' 'The game log mentions running out of memory' 'See the log section.' 'Close other programs, set the page file to system managed, and lower texture quality.' }
    if ($p.Device) { Add-Finding 'LIKELY' 'The game log mentions a graphics device failure' 'See the log section.' 'Reinstall the graphics driver and remove any overclock.' }
}
function Save-Report {
    $order = @($script:Findings | Sort-Object { $script:Rank[$_.Level] })
    Out-Section 'RESULT'
    if (-not @($order | Where-Object Level -ne 'INFO').Count) { Out-Line 'No clear cause was found. Send this report to someone who can read it.' 'Yellow' }
    $i = 0
    foreach ($f in $order) {
        $i++
        $col = @{ LIKELY = 'Red'; POSSIBLE = 'Yellow'; INFO = 'Gray' }[$f.Level]
        Out-Line; Out-Line "$i. [$($f.Level)] $($f.Title)" $col
        Out-Line "   Why: $($f.Evidence)"; Out-Line "   Try: $($f.Fix)" 'Green'
    }
    $dir = [Environment]::GetFolderPath('Desktop')
    if (-not $dir -or -not (Test-Path -LiteralPath $dir)) { $dir = $env:TEMP }
    $file = Join-Path $dir ("WoT-report-{0:yyyyMMdd-HHmmss}.txt" -f (Get-Date))
    try { Hide-Personal ($script:Report -join "`r`n") | Set-Content -LiteralPath $file -Encoding UTF8 -ErrorAction Stop }
    catch { Write-Host "Could not save the report: $_" -ForegroundColor Red; return }
    Write-Host "`nReport saved: $file" -ForegroundColor Cyan
    Write-Host 'Your Windows user name is hidden, but the game log can contain your player name. Look it over before posting it publicly.'
    Start-Process notepad.exe "`"$file`""
}

# ---------------------------------------------------------------- main
function Test-StopKey {
    try { while ([Console]::KeyAvailable) { if ([Console]::ReadKey($true).Key -eq 'Q') { return $true } } } catch { }
    $false
}
function Start-Doctor {
    Out-Line 'WoT Loading Doctor - read-only check for World of Tanks (PC)' 'Cyan'
    Out-Line "Started $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))"
    $root = $null; $offset = 0; $fromStart = $false; $offsets = @{}
    $proc = Get-GameProcess
    if (-not $proc) {
        $folders = @(Find-GameFolders)
        foreach ($f in $folders) { $l = Get-LogFile $f; if ($l) { $offsets[$l.FullName] = $l.Length } }
        Write-Host "`nNow START THE GAME the normal way and let it get stuck." -ForegroundColor Yellow
        Write-Host 'Waiting up to 5 minutes. Press Q if the game never starts.'
        $limit = (Get-Date).AddSeconds($StartWait)
        while (-not $proc -and (Get-Date) -lt $limit -and -not (Test-StopKey)) { Start-Sleep -Seconds 1; $proc = Get-GameProcess }
        if ($proc) { $fromStart = $true; $root = Get-GameRoot $proc.ExecutablePath }
        if (-not $root) { $root = $folders | Select-Object -First 1 }
    } else { $root = Get-GameRoot $proc.ExecutablePath; if (-not $root) { $root = Find-GameFolders | Select-Object -First 1 } }
    Out-Line "Game folder: $(if ($root) { $root } else { 'not found' })"

    if (-not $proc) {
        $wgc = @(Get-Process -Name wgc).Count -gt 0
        Add-Finding 'LIKELY' 'The game itself never started' "WorldOfTanks.exe was not seen. Wargaming Game Center running: $wgc" 'The problem is in the launcher. Close Game Center from the tray, start it as administrator, run "Check and repair", and check that antivirus did not quarantine WorldOfTanks.exe.'
    } else {
        Out-Section 'Watching the game'
        Write-Host "Watching for $WatchSeconds seconds. Leave the game stuck. Press Q here to finish early." -ForegroundColor Yellow
        Out-Line 'time      CPU%core  read MB/s  GPU%  disk%  game MB  free MB  window'
        $samples = @(); $prev = $null; $missing = 0
        $limit = (Get-Date).AddSeconds($WatchSeconds)
        while ((Get-Date) -lt $limit) {
            if (Test-StopKey) { break }
            $p = Get-GameProcess
            if (-not $p) { $missing++; if ($missing -ge 4) { break }; Start-Sleep -Seconds $SampleSeconds; continue }
            $missing = 0
            if ($prev -and $p.ProcessId -ne $proc.ProcessId) { $prev = $null }   # starter handed over to the client
            $proc = $p
            if (-not $root) { $root = Get-GameRoot $p.ExecutablePath }
            $log = Get-LogFile $root
            $s = Get-Sample $p $prev $(if ($log) { $log.FullName })
            $samples += $s; $prev = $s
            Out-Line ('{0:HH:mm:ss}  {1,8}  {2,9}  {3,4}  {4,5}  {5,7}  {6,7}  {7}' -f $s.Time, $s.CorePct, $s.ReadMBs, $s.GpuPct, $s.DiskBusy, $s.MemMB, $s.FreeMB, $(if ($s.Responding -eq $false) { 'FROZEN' } else { 'ok' }))
            Start-Sleep -Seconds $SampleSeconds
        }
        $exited = $missing -gt 0 -and -not (Get-GameProcess)
        $stage = ''
        if (-not $exited) {
            Write-Host "`nWhere is the game now?" -ForegroundColor Yellow
            Write-Host "  1 = black screen or logo, before the login screen`n  2 = loading screen before login`n  3 = logging in / entering the garage`n  4 = loading a battle`n  5 = it is not stuck any more"
            while ($stage -notmatch '^[1-5]$') { $stage = "$(Read-Host 'Type 1-5')".Trim() }
            Out-Line "Stage chosen: $stage"
            if ($stage -eq '5') { Add-Finding 'INFO' 'The game got past loading this time' 'You chose 5.' 'Run the tool again the next time it gets stuck.' }
        }
        Add-RuntimeFindings $samples $exited $stage
        if ($samples.Count -gt 1 -and $null -ne $samples[0].LogBytes) {
            Out-Line "Game log grew by $([Math]::Max(0, $samples[-1].LogBytes - $samples[0].LogBytes)) bytes while watching."
        }
    }
    $log = Get-LogFile $root
    if ($log -and $offsets.ContainsKey($log.FullName)) { $offset = $offsets[$log.FullName] }
    # If the log was not measured before the start, its older content cannot be told apart.
    $known = $fromStart -and $log -and $offsets.ContainsKey($log.FullName)
    Write-Host "`nChecking the PC, this can take a minute..."
    Show-Log $(if ($log) { $log.FullName }) $offset $known
    if ($root) { Show-Mods $root }
    Show-System $root
    Show-Events
    Show-Network $root
    Save-Report
}
if (-not $env:WOTDOC_TEST) { Start-Doctor }
