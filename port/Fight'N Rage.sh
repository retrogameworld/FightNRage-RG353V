#!/bin/bash
# Fight'N Rage for the RG353V and other 64-bit ARM PortMaster handhelds (https://github.com/retrogameworld/FightNRage-RG353V)
# The game's own .NET code (your Steam copy, Windows version, in fightnrage/gamedata/) on PortMaster's ARM Mono, patched
# and LLVM-compiled on the first start (fightnrage/install/setup.sh); OpenTK (SDL2 backend) desktop GL through gl4es on
# the GPU's GLES; libgdiplus for System.Drawing; FMOD 2.02 aarch64 with a 1.07 shim; a Steam stand-in.

XDG_DATA_HOME=${XDG_DATA_HOME:-$HOME/.local/share}
if [ -d "/opt/system/Tools/PortMaster/" ]; then
  controlfolder="/opt/system/Tools/PortMaster"
elif [ -d "/opt/tools/PortMaster/" ]; then
  controlfolder="/opt/tools/PortMaster"
elif [ -d "$XDG_DATA_HOME/PortMaster/" ]; then
  controlfolder="$XDG_DATA_HOME/PortMaster"
else
  controlfolder="/roms/ports/PortMaster"
fi
source $controlfolder/control.txt
[ -f "${controlfolder}/mod_${CFW_NAME}.txt" ] && source "${controlfolder}/mod_${CFW_NAME}.txt"
get_controls

GAMEDIR="/$directory/ports/fightnrage"
cd "$GAMEDIR/gamedata"
> "$GAMEDIR/log.txt" && exec > >(tee "$GAMEDIR/log.txt") 2>&1

# PortMaster's Mono 6.12 runtime
monodir="$HOME/mono"
monofile="$controlfolder/libs/mono-6.12.0.122-aarch64.squashfs"
$ESUDO mkdir -p "$monodir"
for t in $(grep " $monodir/" /proc/mounts | awk '{print $2}'); do $ESUDO umount "$t"; done
$ESUDO umount "$monodir" 2>/dev/null || true
$ESUDO mount "$monofile" "$monodir"

# LLVM-compiled images of the runtime's own libraries (aot/) mounted over PortMaster's plain ones for this
# run only (the squashfs itself is not changed; unmounted at exit). Same images as the Cosmic Invasion port.
BOUND=""
for so in $([ "$FNR_NOBIND" = 1 ] || ls "$GAMEDIR"/aot/*.dll.so 2>/dev/null); do
  n=$(basename "$so"); a=${n%.dll.so}
  if [ "$a" = "mscorlib" ]; then t="$monodir/lib/mono/4.5/$n"; else t=$(ls -d "$monodir"/lib/mono/gac/"$a"/*/"$n" 2>/dev/null | head -1); fi
  [ -n "$t" ] && [ -f "$t" ] && $ESUDO mount --bind "$so" "$t" && BOUND="$BOUND $t"
done

# Saves: the game writes %USERPROFILE%/AppData/LocalLow/sebagamesdev/fightnrage/savedata/data.sav
mkdir -p "$GAMEDIR/savedata"
export USERPROFILE="${FNR_SAVEDIR:-$GAMEDIR/savedata}"   # FNR_SAVEDIR: test copies only

export MONO_PATH="$GAMEDIR/gamedata"
# gdiplus/ last: libgdiplus and its own libraries (System.Drawing decodes the game's PNG images)
export LD_LIBRARY_PATH="$GAMEDIR/libs:$monodir/lib:$LD_LIBRARY_PATH:$GAMEDIR/libs/gdiplus"
export PATH="$monodir/bin:$PATH"

# Desktop GL (OpenTK, immediate mode + GLSL 1.20) through gl4es on the Mali's GLES 2, set up the way
# PortMaster's libgl_default.txt does it (GBM backend, gl4es first on the library path; it loads the
# system's libEGL.so / libGLESv2.so by those names). LIBGL_FB=2 without a DRM device.
export LIBGL_ES=2 LIBGL_GL=21 LIBGL_FB=4
[ -e /dev/dri/card0 ] || export LIBGL_FB=2
GL4ES="${FNR_GL4ES_DIR:-$GAMEDIR/libs/gl4es}"   # FNR_GL4ES_DIR: test builds only
export LD_LIBRARY_PATH="$GL4ES:$LD_LIBRARY_PATH"
export SDL_VIDEO_GL_DRIVER="$GL4ES/libGL.so.1"
export SDL_VIDEO_EGL_DRIVER="$GL4ES/libEGL.so.1"
# Input: SDL game controller (the game's own input method)
export SDL_GAMECONTROLLERCONFIG="$sdl_controllerconfig"
# Sound through the system's softvol "default" device (volume keys work)
export AUDIODEV="${AUDIODEV:-default}"
[ -f "$GAMEDIR/port.env" ] && source "$GAMEDIR/port.env"

# First start (and after a port update): check your game copy, patch it and compile it for the handheld.
# Stops here with a message on screen if the game is missing or another version.
if ! GAMEDIR="$GAMEDIR" bash "$GAMEDIR/install/setup.sh"; then
  for t in $BOUND; do $ESUDO umount "$t"; done; $ESUDO umount "$monodir"; sleep 1; printf "\033c" > /dev/tty1; exit 1
fi

# Clocks: GPU and memory at full speed, CPU 1608 MHz with a heat watch (below); restored at exit (system defaults).
GOV=$(cat /sys/devices/system/cpu/cpu0/cpufreq/scaling_governor 2>/dev/null)
OLDMAX=$(cat /sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_max_freq 2>/dev/null)
GPUDIR=/sys/devices/platform/fde60000.gpu/devfreq/fde60000.gpu
GPUGOV=$GPUDIR/governor
DMCGOV=/sys/devices/platform/dmc/devfreq/dmc/governor
GPUTOP=$(tr ' ' '\n' < $GPUDIR/available_frequencies 2>/dev/null | sort -n | tail -1)
restore_clocks() {
  echo simple_ondemand | $ESUDO tee $GPUGOV > /dev/null 2>&1
  awk '{print $1}' $GPUDIR/available_frequencies 2>/dev/null | $ESUDO tee $GPUDIR/max_freq > /dev/null 2>&1
  echo dmc_ondemand | $ESUDO tee $DMCGOV > /dev/null 2>&1
  [ -n "$GOV" ] && echo "$GOV" | $ESUDO tee /sys/devices/system/cpu/cpu*/cpufreq/scaling_governor > /dev/null 2>&1
  [ -n "$OLDMAX" ] && echo "$OLDMAX" | $ESUDO tee /sys/devices/system/cpu/cpu*/cpufreq/scaling_max_freq > /dev/null 2>&1
}
echo ${FNR_GPU_GOV:-performance} | $ESUDO tee $GPUGOV > /dev/null 2>&1
# Heat (RG353V, stage 1 crowd): CPU at 1.8 GHz heats the chip to 83-84 C within a minute, then the
# kernel drops the CPU to 1.1 GHz and the GPU to 200 MHz (37-40 fps). With the GPU at full speed: CPU 1416 MHz
# ~70 C, 47 fps; CPU 1608 MHz ~82 C, 58 fps. So the CPU runs at 1608 MHz and a small heat watch below steps it to
# 1416 MHz at 82 C and back at 78 C, before the kernel's own (much harder) cut near 84 C. FNR_CPU_MAX fixes the CPU cap
# (no heat watch); FNR_GPU_MAX (Hz, 0 = no GPU cap).
G=${FNR_GPU_MAX:-0}; [ "$G" = 0 ] && G=$GPUTOP
echo $G | $ESUDO tee $GPUDIR/max_freq > /dev/null 2>&1
echo ${FNR_DMC_GOV:-performance} | $ESUDO tee $DMCGOV > /dev/null 2>&1
echo ${FNR_CPU_GOV:-performance} | $ESUDO tee /sys/devices/system/cpu/cpu*/cpufreq/scaling_governor > /dev/null 2>&1
CPUMAXF=/sys/devices/system/cpu/cpu*/cpufreq/scaling_max_freq
echo ${FNR_CPU_MAX:-1608000} | $ESUDO tee $CPUMAXF > /dev/null 2>&1
HEATPID=
if [ -z "$FNR_CPU_MAX" ]; then
  ( HI=${FNR_HEAT_HI:-82000}; LO=${FNR_HEAT_LO:-78000}; cur=1608000
    while sleep 2; do
      kill -0 $$ 2>/dev/null || break   # launcher gone: stop
      t=$(cat /sys/class/thermal/thermal_zone0/temp 2>/dev/null) || break
      if [ "$cur" = 1608000 ] && [ "$t" -ge "$HI" ]; then cur=1416000; echo "heat watch: $t -> 1416 MHz"
      elif [ "$cur" = 1416000 ] && [ "$t" -le "$LO" ]; then cur=1608000; echo "heat watch: $t -> 1608 MHz"
      else continue; fi
      echo $cur | $ESUDO tee $CPUMAXF > /dev/null 2>&1
    done ) &
  HEATPID=$!
fi

# Select+Start: gptokeyb sends SIGTERM, waits 3 s, then SIGKILL. SDL turns SIGTERM into a quit event the game does not
# act on, so exiting took 3-4 s; without SDL's signal handlers SIGTERM ends the game at once.
export SDL_NO_SIGNAL_HANDLERS=1
$GPTOKEYB "mono" &
# -window_x1: 354x200 internal picture (the game's own size; it also skips WinForms' Screen, which needs X11)
# -disable_bug_support: no replay/feedback files. FNR_ARGS / FNR_ARGS2 add more (e.g. -display_fps, -no_vsync).
# Particles (FnrHelpers/FnrFx.cs): in emitters of 8+ particles every 3rd is not drawn and the rest are drawn 1.5x as
# opaque (same glow, fewer sprites; stage 1 fights 47 -> 50 fps). FNR_PART_THIN=0: all particles.
export FNR_PART_THIN="${FNR_PART_THIN:-3}"
export MONO_GC_PARAMS="${MONO_GC_PARAMS:-nursery-size=32m,major=marksweep-conc}"   # as Cosmic Invasion: fewer GCs
# Game code: LLVM-precompiled images next to the assemblies (FIGHT_N_RAGE.exe.so, OpenTK.dll.so, SDL2-CS.dll.so)
AOTPATH="--aot-path=$GAMEDIR/aot"; [ "$FNR_NOAOTPATH" = 1 ] && AOTPATH=""
mono --ffast-math -O=all $AOTPATH FIGHT_N_RAGE.exe -window_x${FNR_SCALE:-1} -disable_bug_support $FNR_ARGS $FNR_ARGS2

[ -n "$HEATPID" ] && kill $HEATPID 2>/dev/null
restore_clocks
$ESUDO kill -9 $(pidof gptokeyb) 2>/dev/null
for t in $BOUND; do $ESUDO umount "$t"; done
$ESUDO umount "$monodir"
$ESUDO systemctl restart oga_events &
printf "\033c" > /dev/tty1
