# Fight'N Rage for the RG353V (PortMaster port)

**Fight'N Rage** (SebaGamesDev), the beat 'em up, on the **Anbernic RG353V** and other 64-bit ARM Linux handhelds,
as a **PortMaster port**. It runs the game's own .NET code on PortMaster's Mono, in a 4:3 picture that fills the
handheld's screen, with the handheld's buttons, at the game's full speed.

![Fight'N Rage on the RG353V](images/preview.png)

**No game files are or will be included.** You need your own copy of **Fight'N Rage from Steam** (the game is
Windows-only on Steam; the port runs those Windows files). On the first start the port checks your copy, patches it
and compiles it for the handheld (about 15 minutes, once). Please support the developer: buy the game on Steam.

## What's new in v1.0.0 (2026-12-16)
- First release, tested on the RG353V (ArkOS 2.0, PortMaster 2026.11).

## What the port changes

| | The PC game | This port |
|---|---|---|
| Picture | 16:9 (354x200 scaled up) | **4:3 filling the screen**: fights show a 4:3 window of the arena that follows the players, the HUD on top at its own size; menus and screens use the full height (nothing cut, help bars at the bottom); stage openings show the full width while the camera swoops in |
| Buttons | Xbox layout | the RG353V's letters: fights **Y** attack, **B** jump, **X** special; menus **A** confirm, **B** back; the controls screen shows the RG353V's letters in its colours (remap there, as in the game) |
| Settings | | **Unlock Everything** (every mode, character, costume, stage, ending and extra; Off brings back what you earned, your save is not changed), **Reset Progress** (a new game, with your controls and settings kept and a copy of the old save), and a **Cheats** page (also in the pause menu: God Mode, Show HUD, Unlock Everything, Add 1000 Coins) |
| Quit | | **Select + Start** closes the game at once |
| Speed | | the game's drawing batched for the handheld's GPU, the game compiled ahead of time with LLVM (first start), CPU at 1608 MHz with a small heat watch: fights 50-60 fps, menus about 50, game speed always 100 % |
| Small things | | the title's "Game by... Music by..." line removed (the Credits page has the full credits); the small menu logo drawn smoother; the score's leading zeros without the dark band |

The game itself is unchanged: its stages, saves, music and sounds. Every change to its code is in
`tools/patcher/Program.cs` (the patch steps, one comment each) and `tools/FnrHelpers/` (the port's own code).

## Requirements
- **Fight'N Rage from Steam** (app 674520, Windows version): `FIGHT_N_RAGE.exe` must be the version this port is made
  for (md5 `29333140e6e0d7750f13b13d89c8ea1d`, Steam's current build). Another version is refused with a message.
- **A 64-bit ARM handheld with PortMaster** and **PortMaster's Mono runtime** (`mono-6.12.0.122-aarch64.squashfs` in
  `PortMaster/libs`; PortMaster installs it with any Mono port, or from its runtime list).
- About **450 MB free** in the ports folder (the game 256 MB, the port 130 MB, the compiled game 35 MB).

| | |
|---|---|
| **Tested** | Anbernic **RG353V**: ArkOS 2.0, PortMaster 2026.11 (a fresh install: setup 12.5 minutes, then the game) |
| **Should work** | other RK3566 devices (RG353P/M/VS, RG503) and 64-bit ARM PortMaster systems; the buttons assume the device's own pad has Nintendo-style letters (A right, B bottom) |

## Getting the game files
Fight'N Rage on Steam is a Windows game. You copy its whole folder (about 256 MB: `FIGHT_N_RAGE.exe`, `OpenTK.dll`,
`SDL2-CS.dll`, `data/` and the rest).

**On Windows:** install it in Steam, then **Library > Fight'N Rage > right click > Manage > Browse local files**.
That folder (`steamapps/common/fightnrage`) is the one to copy.

**On Linux, a Steam Deck or a Mac** (Steam doesn't offer the Windows download there by default), either:
- **Steam console:** open `steam://open/console` (paste it in a browser's address bar, or on Linux run
  `steam steam://open/console`), go to the **Console** tab and enter
  ```
  download_depot 674520 674521
  ```
  Steam downloads the Windows files (watch the console until it says the depot finished) into
  `Steam/steamapps/content/app_674520/depot_674521/`. Copy that folder's contents.
- **Or Proton** (Linux, Steam Deck): **Fight'N Rage > Properties > Compatibility > Force the use of a specific Steam
  Play compatibility tool** (any Proton), install the game, then **Manage > Browse local files** as on Windows.

## Installing
1. **Download** `FightNRage-RG353V-<version>.zip` from [Releases](../../releases).
2. **Unzip it into your ports folder** (on ArkOS `roms/ports/` or `roms2/ports/`): you get `Fight'N Rage.sh`, the
   `fightnrage` folder, and `images/Fight'N Rage.png` for the Ports menu.
3. **Copy your game files** (see above) into **`ports/fightnrage/gamedata/`**, everything as it is.
4. **Start Fight'N Rage** from Ports. The first start shows the setup on screen: it checks your copy, patches it
   and compiles it for the handheld (about 15 minutes; leave it plugged in). Then the game starts. Later starts go
   straight into the game.

If something is wrong (no game, another version) the screen says so; `ports/fightnrage/setup.log` has the details.
Your original `FIGHT_N_RAGE.exe` is kept in `fightnrage/install/original/`. Your saves are in `fightnrage/savedata/`;
a new port version runs the setup again and keeps them.

## Playing
| | |
|---|---|
| Fights | **Y** attack, **B** jump, **X** special, d-pad / left stick move (the game's own pad controls; remap in Settings > Configure Controls) |
| Menus | d-pad, **A** confirm, **B** back |
| Pause | **Start** |
| Quit | **Select + Start** |

**Settings:** Unlock Everything, Reset Progress, Cheats (God Mode, Show HUD, Add 1000 Coins), next to the game's own
Display, Audio and controls pages.

**FPS counter:** add `-display_fps` to `FNR_ARGS` in `ports/fightnrage/port.env` (create it:
`export FNR_ARGS=-display_fps`).

## How it works
Fight'N Rage is a .NET Framework game (OpenTK, SDL2, FMOD). The port runs it on PortMaster's Mono 6.12 for 64-bit ARM:
- **The patch** (`tools/patcher`, Mono.Cecil): small IL changes to `FIGHT_N_RAGE.exe` (Windows-only calls out, the 4:3
  picture, the buttons, the settings and speed hooks) plus `FnrHelpers.dll` (the port's own code: the 4:3 view, a
  sprite batcher for the GPU, the button layout, the settings pages). The setup applies it on the handheld to your own
  copy; nothing of the game is in this repository or the zip.
- **Speed:** the game's draws go into large batches (gl4es turns the game's desktop OpenGL into the GPU's GLES 2);
  the setup compiles the game ahead of time with Mono's LLVM (the tools are in `fightnrage/install/aot`), and the
  runtime's own libraries come LLVM-compiled too (`fightnrage/aot`).
- **Native parts:** gl4es (OpenGL), libgdiplus (System.Drawing, from Debian 10 arm64), FMOD 2.02 for ARM Linux with a
  small shim for the game's FMOD 1.07 calls (`tools/stubs/fmodshim.c`), and a stand-in for Steam's library
  (`tools/stubs/csteamworks_stub.c`; the game needs no Steam on the handheld).

## Building from source
`tools/` has the patcher (`patcher.csproj`, .NET Framework 4.7.2: `dotnet build`), the port's code (`FnrHelpers/`,
built against your copy of `FIGHT_N_RAGE.exe` after the patcher's first stage: `fnr-patcher <game> <out>` without the
helper gives that stage) and the shims (`stubs/`, built with an aarch64 gcc).

## Credits
- **Fight'N Rage** by Sebastián García (SebaGamesDev), music by Gonzalo Varela: the game.
- **PortMaster** and its Mono runtime; **gl4es** by ptitSeb (MIT); **libgdiplus** (Mono project, MIT) and its Debian
  libraries; **FMOD** by Firelight Technologies; **Mono.Cecil** by Jb Evain (MIT); Mono's **LLVM**; **GNU binutils**.
  Licences and sources: `fightnrage/licenses/`.
- The port: **retrogameworld** (Reddit u/evillurkz).

The port's own files (scripts, patcher, FnrHelpers, shims) are MIT (`LICENSE`). The game is SebaGamesDev's; this port
contains none of it.
