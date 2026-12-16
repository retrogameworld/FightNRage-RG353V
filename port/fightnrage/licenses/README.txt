What the Fight'N Rage port ships, and under which licence
=========================================================
The port's own files (launcher, setup, patcher, FnrHelpers.dll, shims): MIT, see LICENSE in the repository
(https://github.com/retrogameworld/FightNRage-RG353V; source in tools/).

Bundled third-party parts:
- libs/gl4es/              gl4es (MIT)                                           gl4es-LICENSE.txt
- libs/gdiplus/            libgdiplus and its libraries, Debian 10 "buster" arm64  libgdiplus-debian10/ (one copyright file
                           packages (MIT, LGPL, GPL and others, see each file)     per package; PACKAGES.txt has the versions;
                                                                                   sources: https://snapshot.debian.org)
- libs/libfmod.so.13       FMOD Engine 2.02.20 for Linux arm64, by Firelight      FMOD-LICENSE.txt
                           Technologies Pty Ltd (FMOD's own licence)
- aot/*.dll.so             Mono 6.12 class library images (MIT)                    Mono-LICENSE.txt
- install/Mono.Cecil.dll   Mono.Cecil 0.11.6 (MIT)                                 Mono.Cecil-LICENSE.txt
- install/aot/opt, llc     Mono's LLVM (Apache 2.0 with LLVM exceptions)           LLVM-LICENSE.txt
- install/aot/as, ld, lib/ GNU binutils 2.35.2, Debian 11 arm64 build (GPL 3)       binutils-copyright.txt
                           sources: https://snapshot.debian.org/package/binutils/2.35.2-2/

The game itself (FIGHT_N_RAGE.exe, its data, OpenTK.dll, SDL2-CS.dll) is not included: it is your own copy.
