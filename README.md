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

What to expect from the boost: it should help most on a hard disk and little on an SSD. It cannot
speed up the login or the servers. Restart the PC before each start you compare, because a second
start is always faster.

### See what is slow, in milliseconds

![Load times, example data](pictures/times.png)

1. Close the game and press **Install load timer**. It puts one small mod, `load_timer.wotmod`, into
   the game's `mods` folder.
2. Start the game and go into the garage.
3. Press **Show load times**. The picture above shows example data.

It measures every other mod, the 15 account steps and the garage stages. The result is also saved as
text in `mods/configs/load_timer/last_start.txt`. If the game gets stuck, it shows the last stage reached.

**Delaying:** tick a mod to load it after the garage is ready. Not every mod works when it loads late,
so untick it if something is wrong. The game's own steps cannot be delayed: each one needs the one before.

The load timer was written against the scripts of game version 1.47. After a game update, install it
again. It is an unofficial mod, so check Wargaming's current rules on mods.

## Windows warning

The apps are not signed, so Windows may show "Windows protected your PC". The full source is in
`src`. The mod is in `mod`. Build the apps yourself with `build.bat` on Windows or `build.sh` on Linux. Every change is tested
on Windows against a stand-in game (`test`), not the real one.

Not affiliated with Wargaming.
