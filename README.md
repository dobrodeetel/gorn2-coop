# GornCoop: Party Mode for GORN 2

One player in VR, up to four players on gamepads as arena gladiators, all on one PC.
Each gamepad player gets their own part of the game window (split screen, 11 layouts).
A MelonLoader mod for GORN 2 (Steam, app 3391450).

Русская инструкция для игроков: [package/README-RU.txt](package/README-RU.txt).

## What it does

- The headset player plays GORN 2 as usual. Gamepad players take over gladiators that come out of the gates.
- Everyone can hit everyone. The headset player's body is shown on the monitor; their death ends the match.
- Split screen: F7 picks one of 11 fixed layouts, with a live preview; each screen has its own camera
  (top, behind, first person; Y switches).
- F8 menu at the monitor: start a fight or a new round, arena, weapon corridor, enemy waves, respawn time,
  player screens, gladiator speed and turning, headset dying step, back to the Hub. Players' gladiators get
  random weapons, armour and size like the arena's own.
- Gamepad controls (0.8.0): A/R2 attack (one attack per press, no queue), X spin, B jump attack, RB kick,
  LB target lock (the gladiator turns to the target by itself; again for the next target, then off).
  Players' gladiators move and attack faster than arena ones (1.4×, setting) and turn faster (2.5×).
- Headset dying gets 1 s shorter with every rescue in a match, down to 3 s (settings).

## Install (players)

Download the zip from [Releases](../../releases), unpack it, close the game, run `Install.bat`.
The installer finds the game in Steam, downloads MelonLoader 0.7.3 from its GitHub release and checks its SHA-256,
then copies `GornCoop.dll` to `Mods`. `Uninstall.bat` removes it.

## Tested on

- GORN 2 v1.11.0 #146, Steam build id 26327679, `GORN2.exe` SHA-256 `BE04E30A…D8A8AF` (Unity 6000.3.23, IL2CPP),
  Windows 10, MelonLoader 0.7.3.
- Bot tests in a VM with SteamVR's null headset (tests/): party_test 12/12 (3 of 4 runs), moves_test 31/32 checks
  over 4 runs. Played by a person on a Quest 2 up to 0.7.0; 0.8.0 controls are bot-tested only.

## Known issues

- With target lock the gladiator turns smoothly and can lag a fast target by 20–30°.
- Spin and jump attack run at normal speed even when gladiators are sped up (a sped-up spin sometimes killed the spinner).
- Jump and spin can carry a gladiator into the lava or pit in the middle of some arenas.
- Gladiators sometimes die from a 90-damage hit to the spine with no source, at any speed (seen in tests, cause unknown).
- The headset dying time is converted from the game's own value by measurements (about ±1 s).

## Build

Needs the .NET 8 SDK and a copy of the game with MelonLoader 0.7.3 installed and run once
(it generates `MelonLoader/Il2CppAssemblies`).

```
cd src
dotnet build -c Release -o ../bin -p:GameDir="<game dir>"
```

`tools/` and `tests/` are the developer's test harness: `tools/launch.ps1` starts a test copy with the bridge
(environment variable `GORNCOOP_BRIDGE=1`), the tests drive bots through the bridge client from
[coop-anything](https://github.com/cranebeaker/coop-anything) `tools/bridge` (set `COOP_ANYTHING` to that checkout).

Write-up and research notes: [coop-anything games/gorn-2](https://github.com/cranebeaker/coop-anything/tree/main/games/gorn-2).

## License

MIT, see [LICENSE](LICENSE). Contains no game files.
