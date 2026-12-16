// Fight'N Rage RG353V: 4:3 picture ("4:3, everything fits", the Cosmic Invasion way).
// The game draws every screen into Assets.SURFACE_INGAME (354x200, 16:9) and composes it onto the main surface.
// Here the main surface and SURFACE_INGAME are 354x266 (4:3, patcher), and:
//  - stages (GameplayState): a 266x200 window of the 354x200 world picture, panning inside the game's own
//    354-wide arenas to keep the players in view, zoomed to fill 354x266; the HUD and overlays are drawn on top
//    at their own size (nothing cut or scaled down), bottom-anchored ones moved to the new bottom (patcher).
//  - every other screen (menus, title, logos, loading...): its 354x200 layout drawn Band (33) px lower (MenuDraw),
//    full-screen fills, tints and clips stretched to the whole 354x266 picture (ShownRect, Gradient, LayerGradient, Clip).
// FNR_43=0 turns it off (16:9 letterboxed as the game draws it).
using System;
using BeatEmUpGame.Data;
using SebaGames.Core;
using SebaGames.Framework;
using SebaGames.Framework.Utils;

namespace FnrHelpers
{
    public static class FnrView
    {
        public static readonly bool On = Environment.GetEnvironmentVariable("FNR_43") != "0";
        public const int W = 354, H = 266, OldH = 200, WinW = 266, Band = 33;
        public const float Zoom = 266f / 200f;   // world zoom in stages (also 354/266)

        static bool gameplayFrame;
        // the shown screen is GameplayState (set by FnrTest.State); the title and main menu also paint a demo stage
        public static bool StateIsGameplay;
        // GameplayState painted this frame -> stage picture
        static float ox = (W - WinW) / 2f;   // window offset inside the 354-wide world picture
        static int lastFrame = -1;
        public static float WindowX => ox;
        // the world picture's framebuffer (SURFACE_INGAME_CLEAN), learned in DrawWorld: quads drawn into it outside the
        // visible 4:3 window are skipped (FnrBatch.Quad), FNR_CULL=0 turns it off
        public static int WorldFbo = -1;
        static float visLo = 0, visHi = W;   // world-picture x range shown last frame (DrawWorld)
        static readonly bool Cull = Environment.GetEnvironmentVariable("FNR_CULL") != "0";
        static int bgFbo = -2, altFbo = -2;
        // the stage world's surfaces: _CLEAN (final world picture) and _BG / _ALT, which the game draws the
        // layers and sprites into and copies 1:1 into _CLEAN
        public static bool IsWorld(int fbo)
        {
            if (bgFbo == -2)
            {
                var bg = BeatEmUpGame.Assets.SURFACE_INGAME_BG.GetBaseSurface() as OpenTK_Implementation.otkTypes.OTKFrameBuffer;
                var alt = BeatEmUpGame.Assets.SURFACE_INGAME_ALT.GetBaseSurface() as OpenTK_Implementation.otkTypes.OTKFrameBuffer;
                bgFbo = bg != null ? bg.Id : -1; altFbo = alt != null ? alt.Id : -1;
            }
            return fbo == WorldFbo || fbo == bgFbo || fbo == altFbo;
        }
        public static bool Culled(int fbo, float minX, float maxX)
        {
            if (!Cull || !InStage || WorldFbo < 0 || !IsWorld(fbo)) return false;
            const float margin = 24;   // world shake offsets, filtering, one frame of panning
            return maxX < visLo - margin || minX > visHi + margin;
        }
        public static bool InStage => On && gameplayFrame;

        // patcher: at the start of GameplayState.Paint
        public static void GameplayPaint() { gameplayFrame = true; }

        // patcher: replaces StagePlayer.Draw's g.DrawBitmapPart(world, 0, 0, zoom, zoom, zoomRect, c, a)
        public static void DrawWorld(Painter g, IBitmap bmp, float x, float y, float sx, float sy, Rectangle r, Color c, float a)
        {
            if (!InStage) { g.DrawBitmapPart(bmp, x, y, sx, sy, r, c, a); return; }
            var tex = bmp.GetBaseBitmap() as OpenTK_Implementation.otkTypes.OTKTexture;
            if (tex != null) WorldFbo = tex.mFrameBufferId;
            UpdatePan(r);
            float k = r.Width / (float)W;                       // the game's own zoom effect shrinks r
            float vw = ViewW;                                   // shown width of the world picture (266, up to 354 in openings)
            int sw = Math.Max(1, (int)Math.Round(vw * k));
            int sx0 = r.X + (int)Math.Round(ox * k);
            if (sx0 + sw > r.Right) sx0 = r.Right - sw;
            if (sx0 < r.X) sx0 = r.X;
            visLo = sx0; visHi = sx0 + sw;
            // behind the title / main menu (drawn Band px lower) the demo stage still fills the whole picture
            float oy = StateIsGameplay ? WideY : -Band;
            float sc = W / (float)sw;
            g.DrawBitmapPart(bmp, 0f, oy, sc, StateIsGameplay ? sc : H / (float)r.Height, new Rectangle(sx0, r.Y, sw, r.Height), c, a);
            if (StateIsGameplay && WideY > 0.5f)
            {   // film bars above and below the full-width picture
                int bar = (int)Math.Ceiling(WideY);
                g.DrawRectangle(new Rectangle(0, 0, W, bar), Palette.BLACK, 1f);
                g.DrawRectangle(new Rectangle(0, H - bar, W, bar), Palette.BLACK, 1f);
            }
        }

        // Stage openings ("when you start the game and the sky shows up ... you can see some brazier at the right
        // side but nothing else, until the camera swoops down"): while the game's camera looks far away from the fighters
        // (GameField.CameraOffsetY beyond WideOff: stage 1 starts at -287 in the sky), the whole 354-wide world picture is
        // shown as the game shows it, with bars above and below; easing into the 4:3 window as the camera comes back.
        // FNR_WIDEOPEN=0 turns it off.
        static readonly bool WideOn = Environment.GetEnvironmentVariable("FNR_WIDEOPEN") != "0";
        const int WideOff = 100;
        static float wide;                                       // 0 = 4:3 window, 1 = full width
        static float ViewW => WinW + (W - WinW) * wide;
        static float WideY => (H - OldH * W / ViewW) / 2f;       // bar height at this width (0 .. 33)

        // Window follows the human players (their middle), clamped to the world picture; eased.
        static readonly bool panLog = Environment.GetEnvironmentVariable("FNR_PANLOG") == "1";
        static void UpdatePan(Rectangle r)
        {
            StagePlayer sp = StagePlayer.Inst; GameField gf = GameField.Inst;
            if (sp == null || gf == null) return;
            float min = 9999, max = -9999; int n = 0;
            for (int i = 0; i < 3; i++)
            {
                var p = sp.GetPlayerByIndex(i);
                if (p == null || p.IsDead) continue;
                float px = p.X - gf.Camera.X;
                if (px < min) min = px; if (px > max) max = px; n++;
            }
            if (panLog && FnrBatch.FrameNo % 15 == 0)
            {
                var sb = new System.Text.StringBuilder("FNR_PAN f" + FnrBatch.FrameNo + " cam " + gf.Camera.X + "," + gf.Camera.Y + " off " + gf.CameraOffsetX + "," + gf.CameraOffsetY + " pos " + sp.CurrentCameraPos + " n" + n);
                for (int i = 0; i < 3; i++) { var p = sp.GetPlayerByIndex(i); if (p == null) continue; var v = p.GetVisualWorldPosition(); sb.Append(" p" + i + " xyz " + (int)p.X + "," + (int)p.Y + "," + (int)p.Z + " vis " + v.X + "," + v.Y + "," + v.Z + (p.IsDead ? " dead" : "")); }
                Console.WriteLine(sb.ToString());
            }
            int f = FnrBatch.FrameNo;
            if (f != lastFrame)
            {
                float wt = WideOn && StateIsGameplay && Math.Abs(gf.CameraOffsetY) > WideOff ? 1f : 0f;
                wide += (wt - wide) * 0.08f; if (wide < 0.002f) wide = 0; if (wide > 0.998f) wide = 1;
            }
            float vw = ViewW;
            float target = n == 0 ? (W - vw) / 2f : (min + max) / 2f - vw / 2f;
            if (target < 0) target = 0; if (target > W - vw) target = W - vw;
            if (f != lastFrame) { ox += (target - ox) * (wide > 0 ? 0.25f : 0.12f); lastFrame = f; }
            if (ox < 0) ox = 0; if (ox > W - vw) ox = W - vw;
        }

        // Stage screen coordinates (354x200 world picture) -> 4:3 picture coordinates.
        static float ZoomNow => W / ViewW;
        public static float MapX(float x) => InStage ? (x - ox) * ZoomNow : x;
        public static float MapY(float y) => InStage ? y * ZoomNow + WideY : y;

        // patcher: StagePlayer.Draw's speech bubble draw (mTextSticker.Draw(g, x, y, border)) gets its position mapped.
        public static int StickerX(int x, int w) { if (!InStage) return x; int v = (int)((x + w / 2f - ox) * ZoomNow - w / 2f); return Clamp(v, 8, W - 8 - w); }
        public static int StickerY(int y, int h) { if (!InStage) return y; int v = (int)((y + h / 2f) * ZoomNow + WideY - h / 2f); return Clamp(v, 8, H - 8 - h); }
        // patcher: replaces StagePlayer.Draw's mTextSticker.Draw(g, x, y, margin)
        public static void DrawSticker(TextSticker s, Painter g, int x, int y, int margin)
        {
            s.Draw(g, StickerX(x, s.Width), StickerY(y, s.Height), margin);
        }
        static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

        // Menus and other screens in 4:3 (as the Cosmic Invasion port): the screen's own 354x200 layout is drawn
        // unchanged, Band (33) px lower in the 354x266 picture, so it sits centred. Parts the game already draws
        // against the screen height (Constants.SCREEN_HEIGHT is 266 now: tiled backgrounds, bottom prompts) fill the
        // rest. Only the drawing moves (the surface matrix while the state's painter draws), never the positions,
        // so menus nested in menus and parts with absolute positions stay together.
        // patcher: replaces GameStateWithPainter.Draw's mPainter.Draw(SURFACE_INGAME, 0f)
        public static void MenuDraw(DisplayObject p, IDrawableSurface s, float dt)
        {
            if (!On || StateIsGameplay) { p.Draw(s, dt); return; }
            var keep = s.GetMatrix();
            s.ApplyMatrixTransformation(Transformation.Create(0f, Band, 1f, 1f, 0f));
            menuShift = true;
            try { p.Draw(s, dt); }
            finally { s.SetMatrix(keep); menuShift = false; }
        }
        // bottom help bars (y >= 150 in the game's 200-high picture) sit at the new bottom outside fights;
        // character select panels are Band taller (the screen is drawn Band lower, so they reach the bottom)
        public static int HelpY(int y) { return On && !StateIsGameplay && y >= 150 ? y + Band : y; }
        public static int SelPanelH() { return On ? OldH + Band : OldH; }
        public static int SelArtY(int y) { return On ? y + Band : y; }
        public static float SelHalfH() { return On ? (OldH + Band) / 2f : OldH / 2f; }
        static bool menuShift;   // MenuDraw is replaying a screen Band px lower

        // patcher: Painter.SetClipRegionInstruction.Draw's aSurface.ClipRect = rect. Clip rectangles are raw framebuffer
        // pixels (the surface matrix does not move them): on a screen drawn Band px lower they move down with it, and
        // the game's full-screen layer clip (0,0,354,200: menus, pop-ups, the title's main menu) becomes the whole
        // 354x266 picture (main menu cut below the old 16:9 bottom, its tint missing above the old top).
        public static void Clip(IDrawableSurface s, Rectangle r)
        {
            if (On && (menuShift || StateIsGameplay))
            {
                if (r.X == 0 && r.Y == 0 && r.Width == W && r.Height == OldH) r = new Rectangle(0, 0, W, H);
                else if (menuShift) r.Y += Band;
            }
            s.ClipRect = r;
        }

        // patcher: ComponentLayerGroup.Draw's back-cover gradients (the tint behind a full-screen menu layer, two halves
        // of 354x100): they reach the 4:3 picture's edges (menus: the bands; stages: scaled to 266 high).
        public static void LayerGradient(Painter g, int x, int y, int w, int h, bool hor, Color c1, Color c2, float a)
        {
            if (On && w == W && y >= 0 && y + h <= OldH)
            {
                if (StateIsGameplay) { int y2 = (y + h) * H / OldH; y = y * H / OldH; h = y2 - y; }
                else { if (y <= 0) { y -= Band; h += Band; } if (y + h >= OldH) h += Band; }
            }
            g.DrawGradient(x, y, w, h, hor, c1, c2, a);
        }

        // patcher: MainMenuComponent.Draw's "num13 += num4": the main menu's slanted list makes each row below the
        // selection 12 px shorter, so the lower rows' names ran off the left edge ("Extras" -> "xtras"). Rows stop
        // shrinking at RowFloor (every name fits); during the list's slide-in the floor slides in with it.
        const int RowFloor = 24;
        public static int MenuRow(int cur, int step, float time, float focused)
        {
            int v = cur + step;
            if (!On) return v;
            float p = Math.Max(0f, Math.Min(1f, time)) * focused;
            p = p * (2f - p); p = p * (2f - p);                 // the game's EaseOutQuad(EaseOutQuad(..))
            int floor = (int)(-200f + (RowFloor + 200f) * p);
            return v < floor ? floor : v;
        }

        // patcher: DrawRectangle(Assets.SURFACE_INGAME.FullRect, ...) (full-screen fades, flashes, dimming) outside gameplay:
        // the rectangle covers the whole 4:3 picture although the screen is drawn Band px lower
        public static Rectangle ShownRect(Surface s)
        {
            Rectangle r = s.FullRect;
            if (On && !StateIsGameplay) { r.Y -= Band; r.Height += Band; }
            return r;
        }

        // patcher: the main menu's full-screen dimming gradients (0..100, 100..200) reach the 4:3 picture's edges
        public static void Gradient(Painter g, int x, int y, int w, int h, bool hor, Color c1, Color c2, float a)
        {
            if (On && !StateIsGameplay)
            {
                if (y <= 0) { y -= Band; h += Band; }
                if (y + h >= OldH) h += Band;
            }
            g.DrawGradient(x, y, w, h, hor, c1, c2, a);
        }

        // patcher: ShopState.Paint's room picture (g.DrawBitmap(SURFACE_INGAME_ALT_2, 0, 0, ...), drawn through the
        // overlay shader): the room is drawn for a 200 px screen, so the 4:3 picture had a black band above it (no
        // bands). FNR_SHOPBG (rig tests): 0 as the game, 1 moved up by Band, 2 its top Band rows repeated above it.
        static readonly string shopMode = Environment.GetEnvironmentVariable("FNR_SHOPBG") ?? "1";
        public static void ShopBg(Painter g, IBitmap bmp, float x, float y, float sx, float sy, Color c, float a)
        {
            if (!On || StateIsGameplay || shopMode == "0") { g.DrawBitmap(bmp, x, y, sx, sy, c, a); return; }
            if (shopMode == "1") { g.DrawBitmap(bmp, x, y - Band, sx, sy, c, a); return; }
            g.DrawBitmap(bmp, x, y, sx, sy, c, a);
            g.DrawBitmapPart(bmp, x, y - Band, sx, sy, new Rectangle(0, 0, W, Band), c, a);
        }

        // patcher: replaces BaseGameState.OnPaint's g.DrawBitmap(SURFACE_INGAME, zx, zy, s, s, c, a)
        public static void Compose(Painter g, IBitmap bmp, float zx, float zy, float s, float s2, Color c, float a)
        {
            if (!On) { g.DrawBitmap(bmp, zx, zy, s, s2, c, a); return; }
            g.DrawBitmap(bmp, 0f, 0f, s, s2, c, a);   // the whole 4:3 picture (stages and menus)
            gameplayFrame = false;
        }
    }
}
