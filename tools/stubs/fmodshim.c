/* Fight'N Rage FMOD shim: lets the game's FMOD 1.07 C# wrapper run on FMOD 2.02 (libfmod.so.13).
 * FIGHT_N_RAGE.exe.config maps the wrapper's FMOD_* imports to FMOD5_* in libfmod.so.13 and these three to
 * FNR_* here (scripts/gen_config.py).
 * Differences handled here:
 *  - FMOD5_System_Create: 2.02 takes a second argument (header version); the 1.07 wrapper passes only one.
 *  - FMOD5_System_CreateSound / CreateStream: the 1.07 FMOD_CREATESOUNDEXINFO is smaller than 2.02's and FMOD
 *    checks cbsize. The game only passes an empty one (cbsize set, rest zero) -> pass NULL instead.
 * FNR_FMOD_LOG=1 prints what the shim does to stderr. */
#define _GNU_SOURCE
#include <dlfcn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define E __attribute__((visibility("default")))
#define FMOD_HEADER_VERSION 0x00020220u

typedef int (*create_fn)(void **, unsigned int);
typedef int (*setoutput_fn)(void *, int);
typedef int (*csound_fn)(void *, const char *, unsigned int, void *, void **);

static void *real(const char *name)
{
    static void *h;
    if (!h) h = dlopen("libfmod.so.13", RTLD_NOW | RTLD_GLOBAL);
    void *f = h ? dlsym(h, name) : NULL;
    if (!f) fprintf(stderr, "FNR fmodshim: no %s in libfmod.so.13 (%s)\n", name, dlerror());
    return f;
}

static int logging(void)
{
    static int v = -1;
    if (v < 0) { const char *s = getenv("FNR_FMOD_LOG"); v = s && *s == '1'; }
    return v;
}

E int FNR_System_Create(void **system)
{
    static create_fn f;
    if (!f) f = (create_fn)real("FMOD5_System_Create");
    int r = f ? f(system, FMOD_HEADER_VERSION) : 18 /* FMOD_ERR_FILE_NOTFOUND-ish */;
    /* FNR_FMOD_NOSOUND=1 (every test run, "run only in silent mode"): FMOD mixes but outputs nothing */
    const char *ns = getenv("FNR_FMOD_NOSOUND");
    if (r == 0 && ns && *ns == '1') {
        setoutput_fn so = (setoutput_fn)real("FMOD5_System_SetOutput");
        int r2 = so ? so(*system, 2 /* FMOD_OUTPUTTYPE_NOSOUND */) : -1;
        fprintf(stderr, "FNR fmodshim: test run, FMOD output NOSOUND (%d)\n", r2);
    }
    if (logging()) fprintf(stderr, "FNR fmodshim: System_Create -> %d\n", r);
    return r;
}

static void *exinfo_fix(const char *what, const char *name, void *exinfo)
{
    if (!exinfo) return NULL;
    int cb = *(int *)exinfo;
    const unsigned char *b = exinfo;
    for (int i = 4; i < cb && i < 512; i++)
        if (b[i]) { fprintf(stderr, "FNR fmodshim: %s(%s) had a non-empty 1.07 exinfo (byte %d), ignored\n", what, name ? name : "?", i); break; }
    return NULL;
}

E int FNR_System_CreateSound(void *system, const char *name, unsigned int mode, void *exinfo, void **sound)
{
    static csound_fn f;
    if (!f) f = (csound_fn)real("FMOD5_System_CreateSound");
    int r = f(system, name, mode, exinfo_fix("CreateSound", name, exinfo), sound);
    if (logging() || r) fprintf(stderr, "FNR fmodshim: CreateSound(%s, 0x%x) -> %d\n", name ? name : "?", mode, r);
    return r;
}

E int FNR_System_CreateStream(void *system, const char *name, unsigned int mode, void *exinfo, void **sound)
{
    static csound_fn f;
    if (!f) f = (csound_fn)real("FMOD5_System_CreateStream");
    int r = f(system, name, mode, exinfo_fix("CreateStream", name, exinfo), sound);
    if (logging() || r) fprintf(stderr, "FNR fmodshim: CreateStream(%s, 0x%x) -> %d\n", name ? name : "?", mode, r);
    return r;
}
