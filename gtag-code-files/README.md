# Gorilla Tag PC mods (BepInEx)

Unofficial mods for the Meta/Oculus PC version of Gorilla Tag. They do not run on a standalone Quest.
Use them in modded or private lobbies only. Modding normal public lobbies can get you banned.

| Mod | What it does | Keys |
|---|---|---|
| LucioKeys | Keyboard and mouse play, and the mod menu | F1 opens the menu |
| LucioMenuPlus | Red [RishuYtMenu] look, yellow clicking dot in VR, WalkSim and Freeze me buttons, WalkSim arm fix | S+L (Freeze me) |
| LucioModded | Makes the private code LUCIO a modded lobby when you create it | |
| LucioExtras | Swim fix, green hand markers, private modded rooms | |
| WalkToggle | Switches WalkSim on and off (modded rooms only) | Ctrl+Shift+S |
| StopAll | Turns every mod off until restart | Ctrl+S+T+O+P |
| NoFocus | Keys work when the game window is not selected | F8 |
| GTClockFps | Clock, FPS and timer overlay | |

**Note:** the LucioKeys source here is version 58. The version in use (124) is newer and its source is not included.

## Needed from their own authors
- [BepInEx 5.4.23+](https://github.com/BepInEx/BepInEx/releases)
- [WalkSimulator](https://github.com/KyleTheScientist/WalkSimulator/releases)
- [Utilla](https://github.com/sirkingbinx/Utilla/releases)

## Building
Each mod is a BepInEx plugin. Compile it against `BepInEx/core` and the DLLs in `Gorilla Tag_Data/Managed`
from your own game install. Do not upload game files to this repository.
