using System.Collections.Generic;
// Fight'N Rage RG353V patcher: small, explicit IL patches to the player's own copy of FIGHT_N_RAGE.exe.
// usage: patcher <gameDir> <outDir> [FnrHelpers.dll]   (without the helper: stage 1 only, to build the helper against)
// FNR_SKIP=a,b skips patches by key (for testing).
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

class P
{
    static bool Skip(string k) => ("," + (Environment.GetEnvironmentVariable("FNR_SKIP") ?? "") + ",").Contains("," + k + ",");
    static int fails;

    static MethodDefinition M(ModuleDefinition mod, string type, string name)
    {
        var t = mod.GetType(type) ?? throw new Exception("no type " + type);
        return t.Methods.Single(x => x.Name == name);
    }

    // Replace a method body with "return" (void methods only).
    static void Empty(ModuleDefinition mod, string key, string type, string name)
    {
        if (Skip(key)) { Console.WriteLine($"  skip {key}"); return; }
        var m = M(mod, type, name);
        if (m.ReturnType.FullName != "System.Void") throw new Exception(name + " is not void");
        m.Body.Instructions.Clear(); m.Body.ExceptionHandlers.Clear(); m.Body.Variables.Clear();
        m.Body.GetILProcessor().Emit(OpCodes.Ret);
        Console.WriteLine($"  {key}: {type}.{name} -> empty");
    }

    // true when a comes before b in b's method body with only a's argument pushes between (same basic block)
    static bool IsBefore(Instruction a, Instruction b)
    {
        int n = 0; for (var i = a; i != null && n < 40; i = i.Next, n++) if (i == b) return true; return false;
    }

    static int Main(string[] a)
    {
        string game = a[0], outDir = a[1];
        Directory.CreateDirectory(outDir);
        var res = new DefaultAssemblyResolver();
        res.AddSearchDirectory(game);
        var rp = new ReaderParameters { AssemblyResolver = res, InMemory = true };
        var asm = AssemblyDefinition.ReadAssembly(Path.Combine(game, "FIGHT_N_RAGE.exe"), rp);
        var mod = asm.MainModule;

        // 1. CenterWindow uses System.Drawing.Graphics.FromHwnd + gdi32 GetDeviceCaps (Windows only).
        //    The window is full screen on the device anyway.
        Empty(mod, "center", "OpenTK_Implementation.OTKCore", "CenterWindow");
        // 2. Mouse enter/leave call WinForms Cursor.Show/Hide, which starts Mono's X11 WinForms driver.
        Empty(mod, "cursor", "OpenTK_Implementation.OTKCore", "mGameWindow_MouseEnter");
        Empty(mod, "cursor", "OpenTK_Implementation.OTKCore", "mGameWindow_MouseLeave");
        // 3. The window icon (an Icon from the resources -> System.Drawing/WinForms) is not needed.
        if (!Skip("icon"))
        {
            var main = M(mod, "SteamWindowsLauncher.Program", "Main");
            var get = main.Body.Instructions.Where(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference r && r.Name == "get_fightnrage_small_icon").ToList();
            if (get.Count != 1) { Console.WriteLine("  icon: FAILED, found " + get.Count); fails++; }
            else { get[0].OpCode = OpCodes.Ldnull; get[0].Operand = null; Console.WriteLine("  icon: Main sets no window icon"); }
        }

        // 5. No window-mode switching: on KMSDRM the window is always the whole screen, and SDL rebuilding the EGL
        //    surface for "fullscreen" left no GL context current (device test d2: black screen, gl4es shader
        //    compiles failed with an empty log, first eglSwapBuffers failed).
        Empty(mod, "nofs", "OpenTK_Implementation.OTKCore", "SetFullScreenMode");
        Empty(mod, "nofs", "OpenTK_Implementation.OTKCore", "SwitchFullScreenMode");
        Empty(mod, "nofs", "OpenTK_Implementation.OTKCore", "SetWindowMode");
        // 7. No window resize/border calls at start-up. On the device (SDL 2.30 KMSDRM) SDL_SetWindowSize marks the EGL
        //    surface for rebuild; with OpenTK's GL attributes (desktop profile, GL 1.0) the rebuild never happens and
        //    every later frame draws into nothing (device test d6 + glprobe "late:8:8:8:8:16 BSPVEWE", 2026-12-15).
        if (!Skip("nosize"))
        {
            var bi = M(mod, "OpenTK_Implementation.OTKCore", "BaseInitialization");
            int n = 0;
            foreach (var ins in bi.Body.Instructions.ToList())
                if ((ins.OpCode == OpCodes.Callvirt || ins.OpCode == OpCodes.Call) && ins.Operand is MethodReference r &&
                    (r.Name == "set_ClientRectangle" || r.Name == "set_WindowBorder"))
                {   // (window, value) on the stack -> drop both
                    var il = bi.Body.GetILProcessor();
                    ins.OpCode = OpCodes.Pop; ins.Operand = null;
                    il.InsertAfter(ins, il.Create(OpCodes.Pop));
                    n++;
                }
            Console.WriteLine($"  nosize: {n} window size/border calls removed from BaseInitialization");
            if (n != 3) { Console.WriteLine("  nosize: expected 3"); fails++; }
        }

        // 6. FNR_MAKECURRENT set: make the GL context current again at the start of each rendered frame.
        if (!Skip("makecurrent"))
        {
            var rf = M(mod, "OpenTK_Implementation.OTKCore", "GameWindow_RenderFrame");
            var core = mod.GetType("OpenTK_Implementation.OTKCore");
            var gw = core.Fields.Single(f => f.Name == "mGameWindow");
            var gwType = gw.FieldType.Resolve();
            var mc = mod.ImportReference(gwType.Methods.Single(x => x.Name == "MakeCurrent" && x.Parameters.Count == 0));
            var ts = mod.TypeSystem;
            var envT = new TypeReference("System", "Environment", mod, ts.CoreLibrary);
            var gev = new MethodReference("GetEnvironmentVariable", ts.String, envT); gev.Parameters.Add(new ParameterDefinition(ts.String));
            var il = rf.Body.GetILProcessor(); var first = rf.Body.Instructions[0];
            foreach (var ins in new[] { il.Create(OpCodes.Ldstr, "FNR_MAKECURRENT"), il.Create(OpCodes.Call, gev), il.Create(OpCodes.Brfalse, first),
                                        il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, gw), il.Create(OpCodes.Callvirt, mc) })
                il.InsertBefore(first, ins);
            Console.WriteLine("  makecurrent: RenderFrame calls MakeCurrent when FNR_MAKECURRENT is set");
        }

        // 4. With -display_fps, also print "FNR_FPS <frames> upd <updates>" once a second (device logs).
        if (!Skip("fpslog"))
        {
            var upd = M(mod, "OpenTK_Implementation.OTKCore", "GameWindow_UpdateFrame");
            var st = upd.Body.Instructions.Where(i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference f && f.Name == "mFpsReport").ToList();
            var core = mod.GetType("OpenTK_Implementation.OTKCore");
            var showFps = mod.GetType("LaunchParams.Info").Fields.Single(f => f.Name == "SHOW_FPS");
            if (st.Count != 1) { Console.WriteLine("  fpslog: FAILED, found " + st.Count); fails++; }
            else
            {
                var il = upd.Body.GetILProcessor();
                var after = st[0].Next;
                // references into the game's own mscorlib (.NET 4.0), not the patcher's runtime
                var ts = mod.TypeSystem;
                var concat = new MethodReference("Concat", ts.String, ts.String);
                for (int k = 0; k < 4; k++) concat.Parameters.Add(new ParameterDefinition(ts.String));
                var toStr = new MethodReference("ToString", ts.String, ts.Int32) { HasThis = true };
                var conT = new TypeReference("System", "Console", mod, ts.CoreLibrary);
                var wl = new MethodReference("WriteLine", ts.Void, conT); wl.Parameters.Add(new ParameterDefinition(ts.String));
                var seq = new[] {
                    il.Create(OpCodes.Ldsfld, showFps), il.Create(OpCodes.Brfalse, after),
                    il.Create(OpCodes.Ldstr, "FNR_FPS "), il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldflda, core.Fields.Single(f => f.Name == "frameCount")), il.Create(OpCodes.Call, toStr),
                    il.Create(OpCodes.Ldstr, " game "), il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldflda, core.Fields.Single(f => f.Name == "updateCount")), il.Create(OpCodes.Call, toStr),
                    il.Create(OpCodes.Call, concat), il.Create(OpCodes.Call, wl) };   // game = fixed 1/60 s game updates that second (60 = full speed)
                foreach (var ins in seq) il.InsertBefore(after, ins);
                Console.WriteLine("  fpslog: FNR_FPS <frames> game <game updates> each second with -display_fps");
            }
        }

        // 8. Stage 1: members the batcher (FnrHelpers) needs become public.
        {
            var fbT = mod.GetType("OpenTK_Implementation.otkTypes.OTKFrameBuffer");
            var f = fbT.Fields.Single(x => x.Name == "mClipRectMustChange");
            f.Attributes = (f.Attributes & ~FieldAttributes.FieldAccessMask) | FieldAttributes.Public;
            var rc = fbT.Methods.Single(x => x.Name == "RefreshClipRect");
            rc.Attributes = (rc.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Public;
            foreach (var tn in new[] { "BeatEmUpGame.Data.StagePlayer", "BeatEmUpGame.Data.TextSticker" })
            {
                var ty = mod.GetType(tn); ty.Attributes = (ty.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.Public;
            }
            var lt = mod.GetType("OpenTK_Implementation.GLHelper").Fields.Single(x => x.Name == "mLastTexture");
            lt.Attributes = (lt.Attributes & ~FieldAttributes.FieldAccessMask) | FieldAttributes.Public;
            foreach (var sm in mod.GetType("OpenTK_Implementation.otkTypes.OTKTexture").Properties.Single(x => x.Name == "Smoothing").SetMethod is MethodDefinition sm0 ? new[] { sm0 } : new MethodDefinition[0])
                sm.Attributes = (sm.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Public;
            {   // cheats page (FnrCheats): the game's menu base class and a few SaveData methods
                var gcm = mod.GetType("BeatEmUpGame.GameUI.GameCascadeMenu");
                gcm.Attributes = (gcm.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.Public;
                foreach (var md in gcm.Methods.Where(x => (x.Name == "AddOption" && x.Parameters.Count == 2) || x.Name == "AddSelector" || x.Name == "AddOptionNotSurely"))
                    md.Attributes = (md.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Public;
                // Reset Progress (FnrCheats.ResetProgress) puts the settings back through these setters
                var sdPub = new HashSet<string> { "MeetNewRequeriment", "IsMeetsRequeriments", "AddCoins", "SetVideoEffect", "SetScanlinesMode", "SetHDRMode",
                    "SetColorMode", "SetBrightnessMode", "SetDisplayCurve", "SetDisplayScanlines", "SetDisplayContrast", "SetDisplayBrightness", "SetDisplayColor",
                    "SetMasterVolume", "SetSfxVolume", "SetBgmVolume", "SetVoiceVolume", "SetDifficulty", "SetSpeed", "SetExtraHud" };
                foreach (var md in mod.GetType("BeatEmUpGame.Data.SaveData").Methods.Where(x => sdPub.Contains(x.Name)))
                    md.Attributes = (md.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Public;
            }
            var tfb = mod.GetType("OpenTK_Implementation.otkTypes.OTKTexture").Fields.Single(x => x.Name == "mFrameBufferId");
            tfb.Attributes = (tfb.Attributes & ~FieldAttributes.FieldAccessMask) | FieldAttributes.Public;
            var gp = mod.GetType("BeatEmUpGame.Data.StagePlayer").Methods.Single(x => x.Name == "GetPlayerByIndex");
            gp.Attributes = (gp.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Public;
            Console.WriteLine("  public: OTKFrameBuffer.mClipRectMustChange, RefreshClipRect, StagePlayer(+GetPlayerByIndex), TextSticker");
        }
        // 9. Sprite batching (FnrHelpers.FnrBatch): Draw -> batch; Flush at the start of every other GL-layer method; EndFrame before SwapBuffers.
        if (a.Length > 2 && !Skip("batch"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var bt = help.MainModule.GetType("FnrHelpers.FnrBatch");
            var quad = mod.ImportReference(bt.Methods.Single(x => x.Name == "Quad"));
            var flush = mod.ImportReference(bt.Methods.Single(x => x.Name == "ExternalGL"));
            var endf = mod.ImportReference(bt.Methods.Single(x => x.Name == "EndFrame"));
            var afts = mod.ImportReference(bt.Methods.Single(x => x.Name == "AfterSwap"));
            var fbT = mod.GetType("OpenTK_Implementation.otkTypes.OTKFrameBuffer");
            var draw = fbT.Methods.Single(x => x.Name == "Draw" && x.Parameters.Count == 4);
            {
                var il = draw.Body.GetILProcessor(); var first = draw.Body.Instructions[0];
                foreach (var ins in new[] { il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldarg_1), il.Create(OpCodes.Ldarg_2), il.Create(OpCodes.Ldarg_3),
                                            il.Create(OpCodes.Ldarg, draw.Parameters[3]), il.Create(OpCodes.Call, quad), il.Create(OpCodes.Brfalse, first), il.Create(OpCodes.Ret) })
                    il.InsertBefore(first, ins);
            }
            // DrawVertexs (5 params: bitmap, primitive, addressing, count, vertices) -> FnrBatch.Verts; when that declines,
            // the batch is flushed (ExternalGL) and the game's own glBegin/glEnd path runs
            var dv = fbT.Methods.Single(x => x.Name == "DrawVertexs" && x.Parameters.Count == 5);
            {
                var verts = mod.ImportReference(bt.Methods.Single(x => x.Name == "Verts"));
                var il = dv.Body.GetILProcessor(); var fl = il.Create(OpCodes.Call, flush);
                il.InsertBefore(dv.Body.Instructions[0], fl);
                foreach (var ins in new[] { il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldarg_1), il.Create(OpCodes.Ldarg_2), il.Create(OpCodes.Ldarg_3),
                                            il.Create(OpCodes.Ldarg, dv.Parameters[3]), il.Create(OpCodes.Ldarg, dv.Parameters[4]),
                                            il.Create(OpCodes.Call, verts), il.Create(OpCodes.Brfalse, fl), il.Create(OpCodes.Ret) })
                    il.InsertBefore(fl, ins);
            }
            int nf = 0;
            foreach (var ty in mod.GetTypes().Where(x => { var o = x; while (o.IsNested) o = o.DeclaringType; return o.Namespace == "OpenTK_Implementation" || o.Namespace == "OpenTK_Implementation.otkTypes"; }))
                foreach (var md in ty.Methods.Where(x => x.HasBody && x != draw && x != dv && x.Name != ".cctor" &&
                         x.Body.Instructions.Any(i => i.Operand is MethodReference r && r.DeclaringType.Namespace.StartsWith("OpenTK.Graphics"))))
                {   // only methods that call GL themselves (others, e.g. GetBaseBitmap, run per sprite)
                    var il = md.Body.GetILProcessor();
                    il.InsertBefore(md.Body.Instructions[0], il.Create(OpCodes.Call, flush));
                    nf++;
                }
            var rf = M(mod, "OpenTK_Implementation.OTKCore", "GameWindow_RenderFrame");
            var swaps = rf.Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "SwapBuffers").ToList();
            foreach (var sw in swaps)
            {   // "ldarg.0; ldfld mGameWindow; callvirt SwapBuffers": put EndFrame before the loads (stack-neutral)
                var start = sw.Previous.Previous;
                var il = rf.Body.GetILProcessor(); var e = il.Create(OpCodes.Call, endf);
                il.InsertBefore(start, e);
                foreach (var ins in rf.Body.Instructions) if (ins.Operand == start && ins != e) ins.Operand = e;
                il.InsertAfter(sw, il.Create(OpCodes.Call, afts));   // timing stats (FNR_BATCHSTATS)
            }
            Console.WriteLine($"  batch: Draw -> FnrBatch.Quad, DrawVertexs -> FnrBatch.Verts, Flush in {nf} methods, EndFrame before {swaps.Count} SwapBuffers");
            if (swaps.Count != 1) { Console.WriteLine("  batch: expected 1 SwapBuffers"); fails++; }
        }


        // 10. 4:3 picture (FnrHelpers.FnrView): main surface and the screen surfaces 354x266; stages zoom a panned
        //     4:3 window of the world, menus are centred with filled bands; bottom-anchored stage HUD moved down.
        if (a.Length > 2 && !Skip("43"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var vt = help.MainModule.GetType("FnrHelpers.FnrView");
            MethodReference V(string n) => mod.ImportReference(vt.Methods.Single(x => x.Name == n));
            int Ld(Instruction i) => i.OpCode == OpCodes.Ldc_I4 ? (int)i.Operand : i.OpCode == OpCodes.Ldc_I4_S ? (sbyte)i.Operand
                : i.OpCode.Code >= Code.Ldc_I4_M1 && i.OpCode.Code <= Code.Ldc_I4_8 ? (int)i.OpCode.Code - (int)Code.Ldc_I4_0 : int.MinValue;
            void SetI(Instruction i, int v) { i.OpCode = OpCodes.Ldc_I4; i.Operand = v; }
            int Repl(MethodDefinition md, int from, int to) { int n = 0; foreach (var i in md.Body.Instructions) if (Ld(i) == from) { SetI(i, to); n++; } return n; }
            int ReplF(MethodDefinition md, float from, float to) { int n = 0; foreach (var i in md.Body.Instructions) if (i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == from) { i.Operand = to; n++; } return n; }
            void Need(string what, int got, int want) { Console.WriteLine($"  43: {what}: {got}"); if (got != want) { Console.WriteLine($"  43: {what}: expected {want}"); fails++; } }

            Need("SCREEN_HEIGHT 200->266", Repl(M(mod, "BeatEmUpGame.Constants", "get_SCREEN_HEIGHT"), 200, 266), 1);
            {   // screen surfaces 354x200 -> 354x266 (the world ones, _CLEAN and _BG, stay 354x200); HDR 177x100 -> 177x133
                var cc = M(mod, "BeatEmUpGame.Assets", ".cctor"); int n = 0;
                var big = new[] { "SURFACE_INGAME", "SURFACE_INGAME_BLUR", "SURFACE_INGAME_ALT_2", "SURFACE_TRANSITION" };   // _ALT is also the world's alt surface (GameField wants it = _BG)
                foreach (var i in cc.Body.Instructions.Where(x => x.OpCode == OpCodes.Stsfld).ToList())
                {
                    var f = ((FieldReference)i.Operand).Name; var h = i.Previous.Previous;
                    if (i.Previous.OpCode != OpCodes.Newobj) continue;
                    if (big.Contains(f) && Ld(h) == 200) { SetI(h, 266); n++; }
                    if (f == "SURFACE_HDR" && Ld(h) == 100) { SetI(h, 133); n++; }
                }
                Need("screen surfaces resized", n, 5);
            }
            {   // composition: BaseGameState.OnPaint's DrawBitmap(SURFACE_INGAME ...) -> FnrView.Compose; HDR bloom off (fps)
                var op = M(mod, "BeatEmUpGame.GameStates.BaseGameState", "OnPaint");
                var db = op.Body.Instructions.First(i => i.Operand is MethodReference r && r.Name == "DrawBitmap" && r.Parameters.Count == 7);
                db.OpCode = OpCodes.Call; db.Operand = V("Compose");
                int h = 0; foreach (var i in op.Body.Instructions) if (i.OpCode == OpCodes.Ldsfld && ((FieldReference)i.Operand).Name == "HdrValue") { i.OpCode = OpCodes.Ldc_R4; i.Operand = 0f; h++; }
                Need("compose + HDR off", h, 1);
            }
            {   // GameplayState.Paint: mark the stage picture; pause/continue/results UI centred (y 0 -> 33)
                var gpm = M(mod, "BeatEmUpGame.GameStates.GameplayState", "Paint");
                var il = gpm.Body.GetILProcessor(); il.InsertBefore(gpm.Body.Instructions[0], il.Create(OpCodes.Call, V("GameplayPaint")));
                var ud = gpm.Body.Instructions.First(i => i.Operand is MethodReference r && r.Name == "Draw" && r.Parameters.Count == 5 && i.Previous.OpCode == OpCodes.Ldc_R4);
                var y = ud.Previous.Previous; Need("UI layer y", Ld(y) == 0 ? 1 : 0, 1); SetI(y, 33);
            }
            {   // StagePlayer.Draw: world window, speech bubble mapping, fade/skip covers to the full height
                var sd = M(mod, "BeatEmUpGame.Data.StagePlayer", "Draw");
                var dp = sd.Body.Instructions.First(i => i.Operand is MethodReference r && r.Name == "DrawBitmapPart");
                dp.OpCode = OpCodes.Call; dp.Operand = V("DrawWorld");
                var st = sd.Body.Instructions.First(i => i.Operand is MethodReference r && r.Name == "Draw" && r.DeclaringType.Name == "TextSticker");
                st.OpCode = OpCodes.Call; st.Operand = V("DrawSticker");
                Need("skip cover 200f", ReplF(sd, 200f, 266f), 2);
                Need("skip cover 100", Repl(sd, 100, 133), 3);
                var dh = M(mod, "BeatEmUpGame.Data.StagePlayer", "DrawHud");
                Need("hud bottom bar 200", Repl(dh, 200, 266), 1);
                Need("boss bars 188", Repl(dh, 188, 254), 1);
                Need("hurry arrows + combo line 180f", ReplF(dh, 180f, 246f), 2);
                // HUD panels the game starts above the screen (score panel: a blank first line above the top edge): the
                // frame is closed at the screen's top edge (the score panel's top must show) -> FnrPad.HudPanel
                var hp = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrPad").Methods.Single(x => x.Name == "HudPanel"));
                int nhp = 0;
                foreach (var c in dh.Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "DrawTextOnPanel" && r.Parameters.Count == 12).ToList())
                { c.Operand = hp; nhp++; }
                Need("hud panels", nhp > 0 ? 1 : 0, 1);
            }
        }

        // 11. Start-up: no logos (LogoState goes straight to the title; music logo / FMOD splash never shown),
        //     loading screen = a plain "LOADING" in the middle (FnrScreens).
        if (a.Length > 2 && !Skip("screens"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var sc = help.MainModule.GetType("FnrHelpers.FnrScreens");
            var lu = M(mod, "BeatEmUpGame.GameStates.LogoState", "Update");
            int n5 = 0; foreach (var i in lu.Body.Instructions) if (i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 5f) { i.Operand = 0.05f; n5++; }
            var toTitle = mod.ImportReference(mod.GetType("BeatEmUpGame.Commands").Methods.Single(x => x.Name == "GoToTitle"));
            int nm = 0; foreach (var i in lu.Body.Instructions) if (i.Operand is MethodReference r && r.Name == "GoToMusicLogo") { i.Operand = toTitle; nm++; }
            Console.WriteLine($"  screens: logo time {n5}, music logo -> title {nm}");
            if (n5 != 1 || nm != 1) fails++;
            var lp = M(mod, "BeatEmUpGame.GameStates.LoadingState", "Paint");
            var il = lp.Body.GetILProcessor(); var first = lp.Body.Instructions[0];
            var err = lp.DeclaringType.Fields.Single(x => x.Name == "mErrorReport");
            var st = mod.ImportReference(mod.GetType("BeatEmUpGame.GameStates.BaseGameState").Methods.Single(x => x.Name == "get_StateTime"));
            var font = mod.GetType("BeatEmUpGame.Constants").Fields.Single(x => x.Name == "FNT_DEFAULT");
            foreach (var ins in new[] { il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, err), il.Create(OpCodes.Ldarg_1), il.Create(OpCodes.Ldarg_0),
                                        il.Create(OpCodes.Call, st), il.Create(OpCodes.Ldsfld, font),
                                        il.Create(OpCodes.Call, mod.ImportReference(sc.Methods.Single(x => x.Name == "LoadingPaint"))),
                                        il.Create(OpCodes.Brfalse, first), il.Create(OpCodes.Ret) })
                il.InsertBefore(first, ins);
            Console.WriteLine("  screens: LoadingState.Paint -> FnrScreens.LoadingPaint");
        }
        // 12. Display settings: no SCREEN_MODE (fullscreen/window, PC only).
        if (!Skip("nopc"))
        {
            var dm = M(mod, "BeatEmUpGame.GameUI.DisplaySettingsMenu", "InitializeComponent");
            var ls = dm.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "SCREEN_MODE");
            var start = ls.Previous;   // ldarg.0
            var call = ls; while (!(call.Operand is MethodReference r && r.Name == "AddSelector")) call = call.Next;
            var end = call.Next;       // pop of the unused Selector
            if (start.OpCode != OpCodes.Ldarg_0 || end.OpCode != OpCodes.Pop) { Console.WriteLine("  nopc: unexpected IL"); fails++; }
            else
            {
                var stop = end.Next; var il = dm.Body.GetILProcessor();
                for (var i = start; i != stop; ) { var nx = i.Next; i.OpCode = OpCodes.Nop; i.Operand = null; i = nx; }
                Console.WriteLine("  nopc: SCREEN_MODE entry removed from Display settings");
            }
        }

        // 13. Controls screen: "BUTTON n" -> the RG353V's letters (FnrPad).
        if (a.Length > 2 && !Skip("padnames"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var name = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrPad").Methods.Single(x => x.Name == "Name"));
            var dr = M(mod, "BeatEmUpGame.GameUI.InputConfigComponent", "Draw");
            // ldstr "BUTTON "; ldloca.s v; call Int32::ToString(); call String::Concat(string,string)
            //   -> nop; ldloc v; call FnrPad.Name(int); nop
            var ls = dr.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "BUTTON ");
            var la = ls.Next; var ts = la.Next; var cc = ts.Next;
            if (la.OpCode != OpCodes.Ldloca_S || !(ts.Operand is MethodReference r1 && r1.Name == "ToString") || !(cc.Operand is MethodReference r2 && r2.Name == "Concat"))
            { Console.WriteLine("  padnames: unexpected IL"); fails++; }
            else { ls.OpCode = OpCodes.Nop; ls.Operand = null; la.OpCode = OpCodes.Ldloc_S; ts.OpCode = OpCodes.Call; ts.Operand = name; cc.OpCode = OpCodes.Nop; cc.Operand = null; }
            // the mapping list's panel (the first DrawTextOnPanel in Draw) -> FnrPad.ControlsPanel (draws the colour codes)
            var cp = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrPad").Methods.Single(x => x.Name == "ControlsPanel"));
            var dp = dr.Body.Instructions.First(i => i.Operand is MethodReference r && r.Name == "DrawTextOnPanel");
            dp.Operand = cp;
            Console.WriteLine("  padnames: controls screen shows RG353V letters in RG353V colours (FnrPad.Name, ControlsPanel)");
            // default pad layout by position (FnrPad.DefaultLayout at the end of Data.CreateXboxGamePad)
            var dl = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrPad").Methods.Single(x => x.Name == "DefaultLayout"));
            var cx = mod.GetTypes().Single(t => t.Name == "Data" && t.DeclaringType != null && t.DeclaringType.Name == "InputConfigComponent").Methods.Single(x => x.Name == "CreateXboxGamePad");
            var cil = cx.Body.GetILProcessor();
            foreach (var r in cx.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
            {
                var dup = cil.Create(OpCodes.Dup);
                cil.InsertBefore(r, dup); cil.InsertBefore(r, cil.Create(OpCodes.Call, dl));
                foreach (var ins in cx.Body.Instructions) if (ins.Operand == r && ins != dup) ins.Operand = dup;
            }
            Console.WriteLine("  padnames: default pad layout (ATTACK = Y, JUMP = B, SPECIAL = X)");
            // menus: A = confirm, B = back (FnrPad.MenuAccept / MenuBack)
            var gsT = mod.GetType("BeatEmUpGame.Data.GameSession");
            var ma = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrPad").Methods.Single(x => x.Name == "MenuAccept"));
            var mb = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrPad").Methods.Single(x => x.Name == "MenuBack"));
            int nm = 0;
            foreach (var i in gsT.Methods.Single(x => x.Name == "IsPressedAnyAccept").Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "IsPressedAnyButton" && r.Parameters.Count == 2
                         && (i.Previous.Previous.OpCode == OpCodes.Ldc_I4_5)).ToList()) { i.OpCode = OpCodes.Call; i.Operand = ma; nm++; }
            foreach (var i in gsT.Methods.Single(x => x.Name == "IsPressedAnyBackOnMenu").Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "IsPressedAnyButton" && r.Parameters.Count == 1
                         && i.Previous.OpCode == OpCodes.Ldc_I4_6).ToList()) { i.OpCode = OpCodes.Call; i.Operand = mb; nm++; }
            Console.WriteLine($"  padnames: menus A = confirm, B = back ({nm} checks)");
            if (nm != 2) fails++;
        }

        // 14. Display defaults : normal flat picture, no CRT curve, no scanlines (new saves and the menu's
        //     "default settings"); the CRT looks stay selectable in Display settings.
        if (!Skip("flat"))
        {
            int n = 0;
            void Flat(MethodDefinition md)
            {
                foreach (var i in md.Body.Instructions.Where(x => x.OpCode == OpCodes.Ldstr))
                {
                    if ((string)i.Operand == "POST_EFFECT_CRT_TV_OLD") { i.Operand = "POST_EFFECT_NONE"; n++; }
                    else if ((string)i.Operand == "SCANLINES_SLIGHT") { i.Operand = "SCANLINES_NONE"; n++; }
                }
            }
            Flat(M(mod, "BeatEmUpGame.Data.SaveData", "Reset"));
            var dsm = mod.GetType("BeatEmUpGame.GameUI.DisplaySettingsMenu");
            foreach (var ty in new[] { dsm }.Concat(dsm.NestedTypes)) foreach (var md in ty.Methods.Where(x => x.HasBody)) Flat(md);
            Console.WriteLine($"  flat: {n} CRT/scanline defaults -> none");
            if (a.Length > 2)
            {   // saves that still have the PC default look: flat on load
                var help = AssemblyDefinition.ReadAssembly(a[2], rp);
                var sc = help.MainModule.GetType("FnrHelpers.FnrScreens");
                var sd = mod.GetType("BeatEmUpGame.Data.SaveData");
                var ai = M(mod, "BeatEmUpGame.Data.SaveData", "ApplyInitialValues");
                var il = ai.Body.GetILProcessor(); var first = ai.Body.Instructions[0];
                MethodDefinition SM(string nm) => sd.Methods.Single(x => x.Name == nm);
                var seq = new[] {
                    il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Call, SM("get_CurrentVideoEffect")),
                    il.Create(OpCodes.Call, mod.ImportReference(sc.Methods.Single(x => x.Name == "FlatEffect"))), il.Create(OpCodes.Call, SM("set_CurrentVideoEffect")),
                    il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Call, SM("get_CurrentScanlinesMode")),
                    il.Create(OpCodes.Call, mod.ImportReference(sc.Methods.Single(x => x.Name == "FlatScanlines"))), il.Create(OpCodes.Call, SM("set_CurrentScanlinesMode")),
                    il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Call, SM("get_CurrentScanlinesMode")), il.Create(OpCodes.Call, SM("SetScanlinesMode")) };
                foreach (var ins in seq) il.InsertBefore(first, ins);
                Console.WriteLine("  flat: saves with the CRT default are switched to flat on load");
            }
            if (n != 4) { Console.WriteLine("  flat: expected 4"); fails++; }
        }

        // 15. Cheats page (FnrCheats) in the pause menu and in Settings.
        if (a.Length > 2 && !Skip("cheats"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var add = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrCheats").Methods.Single(x => x.Name == "AddEntry"));
            void After(string type, string afterCall)
            {
                var md = M(mod, type, "InitializeComponent");
                var at = md.Body.Instructions.First(i => i.Operand is MethodReference r && r.Name == afterCall);
                var il = md.Body.GetILProcessor();
                var c = il.Create(OpCodes.Call, add); il.InsertAfter(at, c); il.InsertAfter(at, il.Create(OpCodes.Ldarg_0));
                Console.WriteLine($"  cheats: entry in {type} after {afterCall}");
            }
            After("BeatEmUpGame.GameUI.PauseMenu", "SetLastAsCancelComponent");
            After("BeatEmUpGame.GameUI.SettingsMenu", "AddAudioConfigOption");
        }

        // 16. Test only: FNR_NOPART=1 skips particle drawing (to measure what particles cost). Off unless set.
        if (!Skip("nopart"))
        {
            var ty = mod.GetType("SebaGames.Framework.Utils.Effects.TinyEmitter");
            var ts = mod.TypeSystem;
            var envT = new TypeReference("System", "Environment", mod, ts.CoreLibrary);
            var gev = new MethodReference("GetEnvironmentVariable", ts.String, envT); gev.Parameters.Add(new ParameterDefinition(ts.String));
            int n = 0;
            foreach (var md in ty.Methods.Where(x => x.Name == "Draw" && x.HasBody && x.ReturnType.FullName == "System.Void"))
            {
                var il = md.Body.GetILProcessor(); var first = md.Body.Instructions[0];
                foreach (var ins in new[] { il.Create(OpCodes.Ldstr, "FNR_NOPART"), il.Create(OpCodes.Call, gev), il.Create(OpCodes.Brfalse, first), il.Create(OpCodes.Ret) })
                    il.InsertBefore(first, ins);
                n++;
            }
            Console.WriteLine($"  nopart: {n} TinyEmitter.Draw (test switch)");
        }

        // 17. Particles: nearly invisible ones (alpha < FNR_PART_MINALPHA, 0.06) are not drawn (FnrFx).
        if (a.Length > 2 && !Skip("partalpha"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var dp = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrFx").Methods.Single(x => x.Name == "DrawParticle"));
            var ty = mod.GetType("SebaGames.Framework.Utils.Effects.TinyEmitter");
            int n = 0;
            foreach (var md in ty.Methods.Where(x => x.Name == "Draw" && x.HasBody && x.Parameters[0].ParameterType.Name == "Painter"))
            {
                // the particle's slot (loop index i in mOwnedParticles[i]) goes in as a 9th argument: thinning keeps the same slots every frame
                var own = md.Body.Instructions.First(i => i.Operand is FieldReference f && f.Name == "mOwnedParticles" && i.Next.OpCode.Code.ToString().StartsWith("Ldloc"));
                var li = own.Next;
                var slot = li.Operand as VariableDefinition ?? md.Body.Variables[li.OpCode == OpCodes.Ldloc_0 ? 0 : li.OpCode == OpCodes.Ldloc_1 ? 1 : li.OpCode == OpCodes.Ldloc_2 ? 2 : 3];
                Console.WriteLine($"  partalpha: slot local {slot.Index} ({slot.VariableType.Name})");
                var il = md.Body.GetILProcessor();
                foreach (var i in md.Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "DrawImage" && r.Parameters.Count == 8 && r.DeclaringType.Name == "Painter").ToList())
                {   // + slot, + emitter size (mOwnedParticles.Length)
                    foreach (var ins in new[] { il.Create(OpCodes.Ldloc, slot), il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, (FieldReference)own.Operand),
                                                il.Create(OpCodes.Ldlen), il.Create(OpCodes.Conv_I4) })
                        il.InsertBefore(i, ins);
                    i.OpCode = OpCodes.Call; i.Operand = dp; n++;
                }
            }
            Console.WriteLine($"  partalpha: {n} particle draw calls through FnrFx.DrawParticle");
            if (n != 1) fails++;
        }

        // 18. White texels for FnrBatch's white substitution: OTKTexture.CreateFromBitmap calls FnrBatch.ScanWhite(id,
        //     BitmapData) just before UnlockBits.
        if (a.Length > 2 && !Skip("whitetex"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var sw = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrBatch").Methods.Single(x => x.Name == "ScanWhite"));
            var md = mod.GetType("OpenTK_Implementation.otkTypes.OTKTexture").Methods.Single(x => x.Name == "CreateFromBitmap");
            var il = md.Body.GetILProcessor();
            var unlock = md.Body.Instructions.Single(i => i.Operand is MethodReference r && r.Name == "UnlockBits");
            // the texture id: the local loaded right before GL.BindTexture; the locked data: stored after LockBits
            var bind = md.Body.Instructions.First(i => i.Operand is MethodReference r && r.Name == "BindTexture");
            Func<Instruction, VariableDefinition> loc = i => i.Operand as VariableDefinition ?? md.Body.Variables[
                i.OpCode == OpCodes.Ldloc_0 || i.OpCode == OpCodes.Stloc_0 ? 0 : i.OpCode == OpCodes.Ldloc_1 || i.OpCode == OpCodes.Stloc_1 ? 1 :
                i.OpCode == OpCodes.Ldloc_2 || i.OpCode == OpCodes.Stloc_2 ? 2 : 3];
            var vId = loc(bind.Previous);
            var lockI = md.Body.Instructions.Single(i => i.Operand is MethodReference r && r.Name == "LockBits");
            var vBd = loc(lockI.Next);
            Console.WriteLine($"  whitetex: id local {vId.Index} ({vId.VariableType.Name}), data local {vBd.Index} ({vBd.VariableType.Name})");
            var start = unlock.Previous.Previous;   // ldarg.0 (bitmap), ldloc (data), callvirt UnlockBits
            bool ok = start.OpCode == OpCodes.Ldarg_0;
            if (ok)
                foreach (var ins in new[] { il.Create(OpCodes.Ldloc, vId), il.Create(OpCodes.Ldloc, vBd), il.Create(OpCodes.Call, sw) })
                    il.InsertBefore(start, ins);
            Console.WriteLine($"  whitetex: ScanWhite in CreateFromBitmap {(ok ? "added" : "NOT added")}");
            if (!ok) fails++;
        }

        // 19. Test hooks (FnrTest): BaseGameState.OnPaint logs screen changes ("FNR_STATE TitleState"); FNR_NOTUTORIAL=1
        //     makes Commands.StartHowToPlay run the tutorial's end action at once (scripted runs start the same way every time).
        if (a.Length > 2 && !Skip("testhooks"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var ft = help.MainModule.GetType("FnrHelpers.FnrTest");
            var st = mod.ImportReference(ft.Methods.Single(x => x.Name == "State"));
            var nt = mod.ImportReference(ft.Methods.Single(x => x.Name == "NoTutorial"));
            var op = mod.GetType("BeatEmUpGame.GameStates.BaseGameState").Methods.Single(x => x.Name == "OnPaint");
            var il = op.Body.GetILProcessor(); var first = op.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_0)); il.InsertBefore(first, il.Create(OpCodes.Call, st));
            var cm = mod.GetType("BeatEmUpGame.Commands");
            var sh = cm.Methods.Single(x => x.Name == "StartHowToPlay");
            var eh = cm.Methods.Single(x => x.Name == "EndHowToPlay");
            il = sh.Body.GetILProcessor(); first = sh.Body.Instructions[0];
            foreach (var ins in new[] { il.Create(OpCodes.Call, nt), il.Create(OpCodes.Brfalse, first), il.Create(OpCodes.Call, eh), il.Create(OpCodes.Ret) })
                il.InsertBefore(first, ins);
            Console.WriteLine("  testhooks: FNR_STATE log, FNR_NOTUTORIAL");
        }

        // 20. 4:3 menus (FnrView.MenuDraw): GameStateWithPainter.Draw's mPainter.Draw(SURFACE_INGAME, 0f) draws the screen
        //     33 px lower (centred in the 354x266 picture) for every screen but gameplay.
        if (a.Length > 2 && !Skip("menu43"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var md = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrView").Methods.Single(x => x.Name == "MenuDraw"));
            int nc = 0;
            // GameStateWithPainter.Draw, and TitleState.Paint (it draws its painter itself)
            foreach (var dr in new[] { M(mod, "BeatEmUpGame.GameStates.GameStateWithPainter", "Draw"), M(mod, "BeatEmUpGame.GameStates.TitleState", "Paint") })
            {
                var calls = dr.Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "Draw" && r.Parameters.Count == 2
                                                             && r.Parameters[0].ParameterType.Name == "IDrawableSurface").ToList();
                foreach (var c in calls) { c.OpCode = OpCodes.Call; c.Operand = md; nc++; }
            }
            Console.WriteLine($"  menu43: {nc} state painter draws through FnrView.MenuDraw");
            if (nc != 2) fails++;
            var gr = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrView").Methods.Single(x => x.Name == "Gradient"));
            var mm = M(mod, "BeatEmUpGame.GameStates.MainMenuState", "Paint");
            int ng = 0;
            foreach (var c in mm.Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "DrawGradient" && r.Parameters.Count == 8).ToList())
            { c.OpCode = OpCodes.Call; c.Operand = gr; ng++; }
            Console.WriteLine($"  menu43: {ng} main menu gradients through FnrView.Gradient");
            // full-screen rectangles: SURFACE_INGAME.FullRect feeding a DrawRectangle -> FnrView.ShownRect(surface)
            var sr = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrView").Methods.Single(x => x.Name == "ShownRect"));
            int nr = 0;
            foreach (var t in mod.GetTypes().Where(t => t.Namespace.StartsWith("BeatEmUpGame")))
                foreach (var m in t.Methods.Where(m => m.HasBody))
                    foreach (var i in m.Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "get_FullRect"
                                && i.Previous != null && i.Previous.Operand is FieldReference f && f.Name == "SURFACE_INGAME").ToList())
                    {
                        var k = i.Next; bool rect = false;
                        for (int n = 0; n < 24 && k != null; n++, k = k.Next)   // 24: the main menu's dim has a long alpha expression
                            if (k.Operand is MethodReference q && (q.Name == "DrawRectangle" || q.Name == "Draw" || q.Name.StartsWith("Draw"))) { rect = q.Name == "DrawRectangle"; break; }
                        if (!rect) continue;
                        i.OpCode = OpCodes.Call; i.Operand = sr; nr++;
                    }
            Console.WriteLine($"  menu43: {nr} full-screen rectangles through FnrView.ShownRect");
            if (ng != 2) fails++;
        }

        // 21. Menu selection highlight ("make the highlighting show better and not flicker", it runs out of the box):
        //     CascadeMenu.Draw's DrawFlashLight(selected row): half width box/2 + 96 -> box/2 (stays inside the box);
        //     alpha 0.75 + sin(t * 16 Hz) * 0.25 -> a steady 1.0 (brighter than its 0.75 average, no flicker).
        if (!Skip("highlight"))
        {
            var cd = mod.GetType("BeatEmUpGame.UI.CascadeMenu").Methods.Single(x => x.Name == "Draw");
            var i96 = cd.Body.Instructions.Where(i => (i.OpCode == OpCodes.Ldc_I4_S && (sbyte)i.Operand == 96) || (i.OpCode == OpCodes.Ldc_I4 && (int)i.Operand == 96)).ToList();
            var f16 = cd.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 16f).ToList();
            int ok = 0;
            if (i96.Count == 1) { i96[0].OpCode = OpCodes.Ldc_I4_0; i96[0].Operand = null; ok++; }
            if (f16.Count == 1)
            {
                f16[0].Operand = 0f;   // sin(0) = 0
                var k = f16[0]; Instruction f75 = null;
                for (int n = 0; n < 30 && k != null; n++, k = k.Previous) if (k.OpCode == OpCodes.Ldc_R4 && (float)k.Operand == 0.75f) { f75 = k; break; }
                if (f75 != null) { f75.Operand = 1f; ok++; }
            }
            Console.WriteLine($"  highlight: {ok}/2 changes (inside the box, steady)");
            if (ok != 2) fails++;
        }

        // 22. Replacement assets (FnrAssets.Override at the end of PathIndexer.SetFromDatFile): gamedata/fnr/*.png
        if (a.Length > 2 && !Skip("assets"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var ov = mod.ImportReference(help.MainModule.GetType("FnrHelpers.FnrAssets").Methods.Single(x => x.Name == "Override"));
            var sf = mod.GetType("SebaGames.Core.PathIndexer").Methods.Single(x => x.Name == "SetFromDatFile");
            var il = sf.Body.GetILProcessor(); int n = 0;
            foreach (var r in sf.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
            {
                var c = il.Create(OpCodes.Call, ov); il.InsertBefore(r, c);
                foreach (var ins in sf.Body.Instructions) if (ins.Operand == r && ins != c) ins.Operand = c;
                foreach (var h in sf.Body.ExceptionHandlers) { if (h.HandlerEnd == r) h.HandlerEnd = c; }
                n++;
            }
            Console.WriteLine($"  assets: FnrAssets.Override at {n} exit(s) of PathIndexer.SetFromDatFile");
        }

        // 23. 4:3 clips and layer tints (main menu cut below the old bottom, tint missing at the top):
        //     Painter.SetClipRegionInstruction.Draw's aSurface.ClipRect = rect -> FnrView.Clip (moves with the screen,
        //     full-screen layer clips become the whole picture); ComponentLayerGroup.Draw's two back-cover gradients ->
        //     FnrView.LayerGradient; MainMenuComponent.Draw's row shrink (num13 += num4) -> FnrView.MenuRow (names fit).
        if (a.Length > 2 && !Skip("clip43"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var fv = help.MainModule.GetType("FnrHelpers.FnrView");
            var clip = mod.ImportReference(fv.Methods.Single(x => x.Name == "Clip"));
            var lg = mod.ImportReference(fv.Methods.Single(x => x.Name == "LayerGradient"));
            var mr = mod.ImportReference(fv.Methods.Single(x => x.Name == "MenuRow"));
            int nc = 0, ng = 0, nr = 0;
            var ci = mod.GetType("SebaGames.Framework.Utils.Painter").NestedTypes.Single(x => x.Name == "SetClipRegionInstruction");
            foreach (var i in ci.Methods.Single(x => x.Name == "Draw").Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "set_ClipRect").ToList())
            { i.OpCode = OpCodes.Call; i.Operand = clip; nc++; }
            var cl = M(mod, "BeatEmUpGame.UI.ComponentLayerGroup", "Draw");
            foreach (var i in cl.Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "DrawGradient" && r.Parameters.Count == 8).ToList())
            { i.OpCode = OpCodes.Call; i.Operand = lg; ng++; }
            var mm = M(mod, "BeatEmUpGame.GameUI.MainMenuComponent", "Draw");
            var ins = mm.Body.Instructions;
            Func<Instruction, int> li = x => x.Operand is VariableDefinition v ? v.Index : x.OpCode == OpCodes.Ldloc_0 || x.OpCode == OpCodes.Stloc_0 ? 0 :
                x.OpCode == OpCodes.Ldloc_1 || x.OpCode == OpCodes.Stloc_1 ? 1 : x.OpCode == OpCodes.Ldloc_2 || x.OpCode == OpCodes.Stloc_2 ? 2 : x.OpCode == OpCodes.Ldloc_3 || x.OpCode == OpCodes.Stloc_3 ? 3 : -1;
            // num4 = -12: the local stored right after ldc.i4.s -12
            var c12 = ins.First(i => (i.OpCode == OpCodes.Ldc_I4_S && (sbyte)i.Operand == -12) || (i.OpCode == OpCodes.Ldc_I4 && (int)i.Operand == -12));
            int vStep = li(c12.Next);
            var mTime = mm.DeclaringType.Fields.Single(f => f.Name == "mTime");
            MethodReference fget = null;
            for (var bt = mm.DeclaringType.BaseType?.Resolve(); bt != null && fget == null; bt = bt.BaseType?.Resolve())
            { var pr = bt.Properties.SingleOrDefault(p => p.Name == "FocusedValue"); if (pr != null) fget = mod.ImportReference(pr.GetMethod); }
            var il = mm.Body.GetILProcessor();
            foreach (var add in ins.Where(i => i.OpCode == OpCodes.Add && i.Previous != null && i.Previous.OpCode.Code.ToString().StartsWith("Ldloc") && li(i.Previous) == vStep
                                               && i.Previous.Previous.OpCode.Code.ToString().StartsWith("Ldloc") && i.Next.OpCode.Code.ToString().StartsWith("Stloc")
                                               && li(i.Previous.Previous) == li(i.Next)).ToList())
            {
                foreach (var x in new[] { il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, mTime), il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Call, fget) })
                    il.InsertBefore(add, x);
                add.OpCode = OpCodes.Call; add.Operand = mr; nr++;
            }
            // shop room picture: ShopState.Paint's first DrawBitmap(IBitmap, x, y, sx, sy, Color, a) -> FnrView.ShopBg
            var sb = mod.ImportReference(fv.Methods.Single(x => x.Name == "ShopBg"));
            var sp = M(mod, "BeatEmUpGame.GameStates.ShopState", "Paint");
            var db = sp.Body.Instructions.First(i => i.Operand is MethodReference r && r.Name == "DrawBitmap" && r.Parameters.Count == 7);
            db.OpCode = OpCodes.Call; db.Operand = sb;
            // title / main menu logo ("around the logo there's a flickering green"): TitleState.DrawNewTitle tints the
            // logo's green border at 12 Hz (GetLoopRad(t, 12)) and shimmers its intro lines and its shine at 24 Hz: all held steady (rate 0).
            var nt = M(mod, "BeatEmUpGame.GameStates.TitleState", "DrawNewTitle");
            int nl = 0;
            foreach (var i in nt.Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "GetLoopRad" && i.Previous.OpCode == OpCodes.Ldc_R4
                                                              && ((float)i.Previous.Operand == 12f || (float)i.Previous.Operand == 24f)).ToList())
            { i.Previous.Operand = 0f; nl++; }
            Console.WriteLine($"  clip43: logo border/shine pulses held steady: {nl}");
            if (nl != 3) fails++;   // border 12 Hz, intro lines 24 Hz, shine 24 Hz
            Console.WriteLine($"  clip43: {nc} clip set(s) through FnrView.Clip, {ng} layer tints through FnrView.LayerGradient, {nr} main menu row shrink(s) through FnrView.MenuRow (num4 = local {vStep})");
            if (nc != 1 || ng != 2 || nr != 1) fails++;
        }

        // 24. 4:3 bottom bars and character select ("switch character and switch appearance should be at the
        //     bottom", "the character itself is cut off at the bottom of the frame"): Commands.DrawInputHelpPanel's y ->
        //     FnrView.HelpY (bars below the old bottom move to the new one: character select, main menu, shop);
        //     SelectionScreen.DrawPanel's panel height 200 -> FnrView.SelPanelH(), DrawPanelEntrance's half height 100 ->
        //     FnrView.SelHalfH() (panels reach the new bottom, more of the character shows).
        if (a.Length > 2 && !Skip("bottom43"))
        {
            var help = AssemblyDefinition.ReadAssembly(a[2], rp);
            var fv = help.MainModule.GetType("FnrHelpers.FnrView");
            var hy = mod.ImportReference(fv.Methods.Single(x => x.Name == "HelpY"));
            var ph = mod.ImportReference(fv.Methods.Single(x => x.Name == "SelPanelH"));
            var hh = mod.ImportReference(fv.Methods.Single(x => x.Name == "SelHalfH"));
            var dh = M(mod, "BeatEmUpGame.Commands", "DrawInputHelpPanel");
            {
                var il = dh.Body.GetILProcessor(); var first = dh.Body.Instructions[0];
                foreach (var x in new[] { il.Create(OpCodes.Ldarg, dh.Parameters[2]), il.Create(OpCodes.Call, hy), il.Create(OpCodes.Starg, dh.Parameters[2]) })
                    il.InsertBefore(first, x);
            }
            var dp = M(mod, "BeatEmUpGame.GameStates.SelectionScreen", "DrawPanel");
            var p200 = dp.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldc_I4 && (int)i.Operand == 200 && (i.Next.OpCode == OpCodes.Newobj || i.Next.OpCode == OpCodes.Call)
                                                       && i.Next.Operand is MethodReference nr && nr.Name == ".ctor" && nr.DeclaringType.Name == "Rectangle").ToList();
            foreach (var i in p200) { i.OpCode = OpCodes.Call; i.Operand = ph; }
            var de = M(mod, "BeatEmUpGame.GameStates.SelectionScreen", "DrawPanelEntrance");
            var p100 = de.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 100f).ToList();
            foreach (var i in p100) { i.OpCode = OpCodes.Call; i.Operand = hh; }
            // the character art (full_portrait x3: shadow, picture, flash; selection_panel x1) hangs from the panel top
            // (r.Y + 2 + 1 / r.Y + 2): Band lower, so the taller panel's bottom edge cuts it as the old one did
            var sa = mod.ImportReference(fv.Methods.Single(x => x.Name == "SelArtY"));
            var dil = dp.Body.GetILProcessor(); int na = 0;
            Func<Instruction, int, bool> isC = (x, v) => x != null && ((v == 1 && x.OpCode == OpCodes.Ldc_I4_1) || (v == 2 && x.OpCode == OpCodes.Ldc_I4_2));
            foreach (var gy in dp.Body.Instructions.Where(i => i.Operand is MethodReference r && r.Name == "get_Y" && r.DeclaringType.Name == "Rectangle").ToList())
            {
                var a1 = gy.Next?.Next;   // ldc 2; add
                if (!isC(gy.Next, 2) || a1 == null || a1.OpCode != OpCodes.Add) continue;
                Instruction end = null;
                if (isC(a1.Next, 1) && a1.Next.Next?.OpCode == OpCodes.Add && a1.Next.Next.Next?.OpCode == OpCodes.Conv_R4) end = a1.Next.Next;   // r.Y + 2 + 1
                else if (a1.Next?.OpCode == OpCodes.Conv_R4 && a1.Next.Next?.OpCode == OpCodes.Ldc_R4 && (float)a1.Next.Next.Operand == 1f) end = a1; // r.Y + 2 (then scale 1f)
                if (end == null) continue;
                dil.InsertAfter(end, dil.Create(OpCodes.Call, sa)); na++;
            }
            Console.WriteLine($"  bottom43: help bars through FnrView.HelpY, {p200.Count} character panel height(s), {p100.Count} entrance half height(s), {na} character art y(s) through FnrView.SelArtY");
            if (p200.Count != 1 || p100.Count != 1 || na != 4) fails++;
        }

        // 25. Title / main menu credits line removed ("remove that text 'game by sebastian music by..' its all over the
        //     menu"): TitleState.Paint's DrawTextLine string -> "" (the Credits page still has the full credits).
        if (a.Length > 2 && !Skip("credits"))
        {
            var tp = mod.GetType("BeatEmUpGame.GameStates.TitleState");
            int nk = 0;
            foreach (var md in tp.Methods.Where(x => x.HasBody))
                foreach (var i in md.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldstr && ((string)i.Operand).StartsWith("GAME BY ")))
                { i.Operand = ""; nk++; }
            Console.WriteLine($"  credits: {nk} title credits line(s) blanked");
            if (nk != 1) fails++;
        }

        asm.Write(Path.Combine(outDir, "FIGHT_N_RAGE.exe"));
        Console.WriteLine(fails == 0 ? "patched OK" : $"patched with {fails} failures");
        return fails == 0 ? 0 : 1;
    }
}
