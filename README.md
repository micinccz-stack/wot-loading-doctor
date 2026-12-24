# WoT Loading Doctor

Finds out why World of Tanks (PC) is stuck on loading.

1. Download **[WoT-Loading-Doctor.exe](https://github.com/micinccz-stack/wot-loading-doctor/raw/main/WoT-Loading-Doctor.exe)** and open it.
2. Start the game and let it get stuck.
3. Answer one question (where it is stuck).
4. Read the result. A full report is saved on the Desktop.

It checks what the game is doing (CPU, disk, memory, frozen window), the game log, mods,
Windows crash and disk errors, the graphics driver, free space and the internet connection.

It only reads information. It does not change or inject into the game. It makes two connection
tests (the World of Tanks website and microsoft.com) and does not upload the report.

The exe is not signed, so Windows may show "Windows protected your PC". The full source is in this
repository: `WoT-Loading-Doctor.ps1` is the check and `Launcher.cs` starts it. Build with `build.sh`.

The report can contain your player name. Look it over before posting it publicly.

Not affiliated with Wargaming.
