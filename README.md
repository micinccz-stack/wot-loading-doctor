# World of Tanks loading tools

Two small Windows 10/11 apps for World of Tanks on PC. Nothing to install.

| App | Use it when |
| --- | --- |
| **[WoT Loading Doctor](https://github.com/micinccz-stack/wot-loading-doctor/raw/main/WoT-Loading-Doctor.exe)** | The game is stuck on loading and you want to know why |
| **[WoT Garage Booster](https://github.com/micinccz-stack/wot-loading-doctor/raw/main/WoT-Garage-Booster.exe)** | The game works, but getting into the garage takes too long |

## WoT Loading Doctor

![WoT Loading Doctor](pictures/doctor.png)

1. Press **Start check**, then start the game and let it get stuck.
2. Choose where it is stuck.
3. Read the result, most likely causes first. A full report is saved on the Desktop.

It checks what the game is doing, its log, mods, Windows crash and disk errors, the graphics
driver, free space and the internet connection. It only reads information. It makes two connection
tests (the World of Tanks website and microsoft.com) and does not upload the report. The report can
contain your player name, so look it over before posting it publicly.

## WoT Garage Booster

![WoT Garage Booster](pictures/booster.png)

- **Boost and start game** reads the garage, interface and script files into memory (at most half of
  the free memory) and starts the game.
- **Switch mods off** moves all mods to the folder `_mods_off_by_booster` in the game folder.
  **Switch mods on** puts them back.
- **I am in the garage** stops the clock, so you can compare starts with and without the boost.

What to expect: it should help most on a hard disk and little on an SSD. It cannot speed up the
login or the servers. Restart the PC before each start you compare, because a second start is always
faster. This is a separate program, not a mod inside the game, and it does not change game files.

## Windows warning

The apps are not signed, so Windows may show "Windows protected your PC". The full source is in
`src`. Build it yourself with `build.bat` on Windows or `build.sh` on Linux. Every change is tested
on Windows against a stand-in game (`test`), not the real one.

Not affiliated with Wargaming.
