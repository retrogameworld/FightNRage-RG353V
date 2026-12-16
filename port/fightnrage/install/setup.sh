#!/bin/bash
# Fight'N Rage port: first-start setup (run by "Fight'N Rage.sh" with PortMaster's Mono on the PATH).
# 1. checks your game copy in gamedata/ (Steam, Windows version: FIGHT_N_RAGE.exe must be the known version),
# 2. keeps the original FIGHT_N_RAGE.exe in install/original/ and writes the patched one (fnr-patcher.exe: the port's
#    changes, listed in README.md; FnrHelpers.dll: the port's own code),
# 3. compiles the game for the handheld with LLVM (install/aot: Mono's LLVM opt/llc, binutils as/ld): FIGHT_N_RAGE.exe.so,
#    OpenTK.dll.so, SDL2-CS.dll.so, FnrHelpers.dll.so next to them (a few minutes, once).
# Done when gamedata/.fnr-setup holds this port's VERSION; a new port version runs it again (your saves stay).
G="$GAMEDIR/gamedata"; I="$GAMEDIR/install"; VER=$(cat "$GAMEDIR/VERSION" 2>/dev/null)
LOG="$GAMEDIR/setup.log"
say() { echo "$*"; echo "$*" > /dev/tty1 2>/dev/null; }
fail() { say ""; say "Setup stopped: $*"; say "Details: ports/fightnrage/setup.log"; sleep 12; exit 1; }

# the port's own files next to the game (a copied game folder must not replace them)
for f in FIGHT_N_RAGE.exe.config OpenTK.dll.config SDL2-CS.dll.config; do
  [ -f "$G/$f" ] && cmp -s "$I/config/$f" "$G/$f" || cp "$I/config/$f" "$G/$f"
done
[ -f "$G/.fnr-setup" ] && [ "$(cat "$G/.fnr-setup")" = "$VER" ] && exit 0

printf "\033c" > /dev/tty1 2>/dev/null
say "Fight'N Rage port $VER: setting up (first start)"
say ""
: > "$LOG"
ORIG="$I/original/FIGHT_N_RAGE.exe"
if [ -f "$G/FIGHT_N_RAGE.exe" ] && ! cmp -s "$G/FIGHT_N_RAGE.exe" "$ORIG"; then
  # a game copy that is not the patched one: check its version, keep it as the original
  SUM=$(md5sum "$G/FIGHT_N_RAGE.exe" | cut -d' ' -f1)
  if ! grep -q "^$SUM" "$I/game.md5"; then
    [ -f "$G/FnrHelpers.dll" ] || fail "FIGHT_N_RAGE.exe is not the version this port is made for (md5 $SUM)."
  else
    mkdir -p "$I/original"; cp "$G/FIGHT_N_RAGE.exe" "$ORIG"
  fi
fi
[ -f "$ORIG" ] || fail "no game found. Copy everything from your Fight'N Rage folder (Steam, Windows version) into ports/fightnrage/gamedata/ (see README)."
for f in OpenTK.dll SDL2-CS.dll data/0.dat; do [ -f "$G/$f" ] || fail "gamedata/$f is missing: copy the whole Fight'N Rage folder."; done

say "1/2 Patching the game..."
rm -rf "$I/tmp"; mkdir -p "$I/tmp/in" "$I/tmp/out"
cp "$ORIG" "$G/OpenTK.dll" "$G/SDL2-CS.dll" "$I/tmp/in/"
mono "$I/fnr-patcher.exe" "$I/tmp/in" "$I/tmp/out" "$I/FnrHelpers.dll" >> "$LOG" 2>&1 || fail "the patch did not apply."
grep -q "patched OK" "$LOG" || fail "the patch did not apply."
cp "$I/tmp/out/FIGHT_N_RAGE.exe" "$I/FnrHelpers.dll" "$G/"
rm -f "$G"/*.so

say "2/2 Compiling the game for this handheld (about 15 minutes, only this once)..."
n=0
for a in FnrHelpers.dll SDL2-CS.dll OpenTK.dll FIGHT_N_RAGE.exe; do
  n=$((n + 1)); say "    $n/4 $a"
  ( cd "$G" && PATH="$I/aot:$PATH" LD_LIBRARY_PATH="$I/aot/lib:$LD_LIBRARY_PATH" MONO_PATH="$G" \
      mono --aot=llvm,llvm-path="$I/aot/",outfile="$G/$a.so" -O=all "$a" >> "$LOG" 2>&1 ) || fail "compiling $a failed."
  [ -s "$G/$a.so" ] || fail "compiling $a gave no image."
done
rm -rf "$I/tmp"
echo "$VER" > "$G/.fnr-setup"
say ""; say "Done. Starting the game..."; sleep 2
printf "\033c" > /dev/tty1 2>/dev/null
exit 0
