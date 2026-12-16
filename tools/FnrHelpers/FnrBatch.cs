// Fight'N Rage RG353V: sprite batching for the game's OpenTK renderer.
// The game draws every sprite as its own glBegin/glEnd quad after a full GLHelper.Prepare (projection reload,
// blend, texture, filter state). Through gl4es on the Mali each such draw costs a lot of CPU (device samples
// 2026-12-16: ~55 % of the main thread inside GL calls). Here OTKFrameBuffer.Draw adds the quad to a batch
// instead (vertices transformed on the CPU exactly like the game's GL.Translate/Rotate/Scale/Translate), and
// the batch is drawn with one glDrawArrays when the draw state changes or anything else touches GL
// (the patcher puts FnrBatch.Flush() at the start of every other OpenTK_Implementation method and before
// SwapBuffers). FNR_BATCH=0 turns it off (the game's own path runs).
using System;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL;
using OpenTK_Implementation;
using OpenTK_Implementation.otkTypes;
using SebaGames.Core;
using SebaGames.Framework;

namespace FnrHelpers
{
    public static class FnrBatch
    {
        public static readonly bool Enabled = Environment.GetEnvironmentVariable("FNR_BATCH") != "0";
        static readonly bool Stats = Environment.GetEnvironmentVariable("FNR_BATCHSTATS") == "1";

        const int MaxQuads = 4096;
        // 4 vertices per quad + a fixed index list (0,1,2, 0,2,3): the Mali driver transforms every vertex on the CPU
        // (gles_vertexp_bb_neon_transform_and_produce_clip_bits, 14-20 % of the main thread with 6 vertices per quad)
        // interleaved vertices: x y u v r g b a (8 floats, 32 bytes)
        const int VF = 8;
        static readonly float[] vb = new float[MaxQuads * 4 * VF];
        static readonly ushort[] idx = new ushort[MaxQuads * 6];
        static GCHandle hVb, hIdx;
        // FNR_VBO=1: stream the batch through a GL buffer object instead of client arrays (the Mali driver reads
        // client arrays on the CPU)
        static readonly bool UseVbo = Environment.GetEnvironmentVariable("FNR_VBO") == "1";
        static int vbo, ibo;
        static int nv;              // vertices queued this frame (the buffer keeps the whole frame's quads)
        static int bStart;          // first vertex of the current batch
        static bool ptrsSet;
        // FNR_FRAMEBUF=0: each batch starts the buffer again and sets the pointers (the previous way, for A/B)
        static readonly bool FrameBuf = Environment.GetEnvironmentVariable("FNR_FRAMEBUF") != "0";        // client array pointers point at the frame buffer (re-set after other GL code)
        static bool flushing;

        // state of the batch
        static OTKFrameBuffer bFb;
        static OTKTexture bTex;
        static bool bSmooth;
        static BLEND_MODE bBlend;
        static IShader bShader;
        static OpenTK.Matrix4d bMat;
        static int cX, cY, cW, cH;  // the surface's clip rect when the batch started (scissor at draw time in the game)

        public static int Draws, Quads, Frames, Culls, WhiteSubs;

        // "White substitution" (FNR_WHITESUB=0 off): the game draws filled rectangles (menu panels, bars) as quads of a
        // plain white texture (DefaultAssets' 1x1 / 3x5 bitmaps), which breaks the batch between font / art textures
        // (main menu ~180 draws). At load, every texture is scanned for an opaque white texel; a plain-white quad
        // then joins the current batch by sampling that texel's centre (same colour with nearest or linear filtering).
        static readonly bool WhiteSub = Environment.GetEnvironmentVariable("FNR_WHITESUB") != "0";
        static readonly System.Collections.Generic.Dictionary<int, long> whiteAt = new System.Collections.Generic.Dictionary<int, long>();  // tex id -> (x << 32 | y)
        static readonly System.Collections.Generic.HashSet<int> pureWhite = new System.Collections.Generic.HashSet<int>();

        // patcher: in OTKTexture.CreateFromBitmap, while the bitmap is locked (Format32bppArgb, BGRA bytes)
        public static unsafe void ScanWhite(int id, System.Drawing.Imaging.BitmapData bd)
        {
            FixScoreFont(bd);
            if (!WhiteSub) return;
            try
            {
                whiteAt.Remove(id); pureWhite.Remove(id);   // GL ids are reused after a texture is deleted
                int w = bd.Width, h = bd.Height, stride = bd.Stride;
                byte* b0 = (byte*)bd.Scan0;
                bool all = true; long found = -1; long budget = 1 << 21;   // stop after ~2 M texels
                for (int y = 0; y < h && budget > 0; y++)
                {
                    uint* row = (uint*)(b0 + (long)y * stride);
                    for (int x = 0; x < w; x++)
                    {
                        if (row[x] == 0xFFFFFFFFu) { if (found < 0) found = ((long)x << 32) | (uint)y; }
                        else all = false;
                        if (found >= 0 && !all) { budget = 0; break; }
                    }
                    budget -= w;
                }
                if (found >= 0) whiteAt[id] = found;
                if (found >= 0 && all && w * h <= 64) pureWhite.Add(id);
            }
            catch (Exception) { }
        }

        // The HUD score font (clearly_font, 160x96): its dim leading-zero glyph has a dark grey top that the colour shader
        // turns into a dark band over the zeros ("fix that"). Its 12 dark grey pixels get the glyph's light grey and
        // the texture (still bound here, right after its upload) is uploaded again. Only a 160x96 picture with exactly
        // these pixels is touched; nothing of the game is shipped. FNR_FONTFIX=0 off.
        static readonly bool FontFix = Environment.GetEnvironmentVariable("FNR_FONTFIX") != "0";
        static readonly int[] fontPx = { 134,74, 135,74, 136,74, 132,75, 133,75, 136,75, 137,75, 132,76, 133,76, 135,76, 136,76, 137,76 };
        static unsafe void FixScoreFont(System.Drawing.Imaging.BitmapData bd)
        {
            if (!FontFix || bd.Width != 160 || bd.Height != 96) return;
            byte* b0 = (byte*)bd.Scan0;
            for (int i = 0; i < fontPx.Length; i += 2) if (*(uint*)(b0 + fontPx[i + 1] * bd.Stride + fontPx[i] * 4) != 0xFF4F4F4Fu) return;
            for (int i = 0; i < fontPx.Length; i += 2) *(uint*)(b0 + fontPx[i + 1] * bd.Stride + fontPx[i] * 4) = 0xFFADADADu;
            GL.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, bd.Width, bd.Height, PixelFormat.Bgra, PixelType.UnsignedByte, bd.Scan0);
            Console.WriteLine("FNR score font: zero glyph top fixed");
        }

        static bool IsPure(OTKTexture t) { return t != null && t.mFrameBufferId == -1 && pureWhite.Contains(t.Id); }
        // The game hands out several OTKTexture objects for one GL texture (sprite sheets): batches compare the GL id.
        // FNR_SAMEID=0: compare the objects (the earlier way, for A/B)
        static readonly bool SameId = Environment.GetEnvironmentVariable("FNR_SAMEID") != "0";
        static bool SameTex(OTKTexture a, OTKTexture b) { return a == b || (SameId && a != null && b != null && a.Id == b.Id && a.mFrameBufferId == b.mFrameBufferId); }
        // FNR_WHITEWIDE=0: white substitution only within one blend mode (the earlier way, for A/B)
        static readonly bool WhiteWide = Environment.GetEnvironmentVariable("FNR_WHITEWIDE") != "0";
        static bool Plain(OTKTexture t) { return t == null || IsPure(t); }   // no texture, or a plain white one: colour only
        static bool WhiteTexel(OTKTexture t, out float u, out float v)
        {
            u = v = 0; long p;
            if (t == null || t.mFrameBufferId != -1 || !whiteAt.TryGetValue(t.Id, out p)) return false;
            u = ((p >> 32) + 0.5f) / t.Width; v = ((int)(p & 0xFFFFFFFF) + 0.5f) / t.Height;
            return true;
        }
        public static int FrameNo;   // frames shown since start
        // FNR_DUMPFRAME=N (rig analysis): every batch of frame N with its state and the game method that queued its first quad
        static readonly int DumpAt = int.TryParse(Environment.GetEnvironmentVariable("FNR_DUMPFRAME"), out var df) ? df : -1;
        static bool dumping; static string bWho;
        static string Who()
        {
            var st = new System.Diagnostics.StackTrace(2, false);
            for (int i = 0; i < st.FrameCount; i++)
            {
                var m = st.GetFrame(i).GetMethod(); if (m == null) continue; var t = m.DeclaringType;
                string ns = t == null ? "" : (t.Namespace ?? "");
                if (ns.StartsWith("OpenTK") || ns == "SebaGames.Framework" || ns == "FnrHelpers" || ns == "SebaGames.Core") continue;
                return t.Name + "." + m.Name;
            }
            return "?";
        }

        static FnrBatch()
        {
            hVb = GCHandle.Alloc(vb, GCHandleType.Pinned);
            for (int i = 0; i < MaxQuads; i++)
            {
                int v = i * 4, k = i * 6;
                idx[k] = (ushort)v; idx[k + 1] = (ushort)(v + 1); idx[k + 2] = (ushort)(v + 2);
                idx[k + 3] = (ushort)v; idx[k + 4] = (ushort)(v + 2); idx[k + 5] = (ushort)(v + 3);
            }
            hIdx = GCHandle.Alloc(idx, GCHandleType.Pinned);
            Console.WriteLine("FNR batch: " + (Enabled ? "on" : "off (FNR_BATCH=0)") + (UseVbo ? ", VBO" : ""));
        }

        // Called at the start of OTKFrameBuffer.Draw. true = handled here (the original body is skipped).
        public static bool Quad(OTKFrameBuffer fb, IBitmap bmp, Rectangle src, Transformation tr, Vector2D axis)
        {
            if (!Enabled) return false;
            // The game's scissor for a draw is the surface's ClipRect at that moment (RefreshClipRect / Prepare's bind).
            // Here it is part of the batch state and applied at Flush.
            Rectangle clip = fb.ClipRect;

            OTKTexture tex = null;
            float s = 0, s2 = 0, t = 0, t2 = 0;
            if (bmp != null)
            {
                tex = bmp.GetBaseBitmap() as OTKTexture;
                s = (float)src.Left / bmp.Width; s2 = (float)src.Right / bmp.Width;
                t = (float)src.Top / bmp.Height; t2 = (float)src.Bottom / bmp.Height;
            }
            bool smooth = fb.Smoothing;

            // GL order in the game: Translate(x,y) Rotate(deg) Scale(sx,sy) Translate(-ax,-ay) applied to (vx,vy)
            float x = tr.X, y = tr.Y, sx = tr.Scale.X, sy = tr.Scale.Y, ax = axis.X, ay = axis.Y;
            float w = src.Width, h = src.Height;
            float c = 1, sn = 0;
            if (tr.Rotation != 0) { double r = tr.Rotation; c = (float)Math.Cos(r); sn = (float)Math.Sin(r); }
            // corners after axis + scale
            float x0 = -ax * sx, x1 = (w - ax) * sx, y0 = -ay * sy, y1 = (h - ay) * sy;
            float ax0 = c * x0 - sn * y0 + x, ay0 = sn * x0 + c * y0 + y;   // (0,0)
            float ax1 = c * x1 - sn * y0 + x, ay1 = sn * x1 + c * y0 + y;   // (w,0)
            float ax2 = c * x1 - sn * y1 + x, ay2 = sn * x1 + c * y1 + y;   // (w,h)
            float ax3 = c * x0 - sn * y1 + x, ay3 = sn * x0 + c * y1 + y;   // (0,h)

            if (FnrView.InStage)
            {   // stages: skip quads wholly outside the shown 4:3 window of the world picture (after the surface's shake offset)
                float mx = (float)fb.mMatrix.M41;
                float lo = Math.Min(Math.Min(ax0, ax1), Math.Min(ax2, ax3)) + mx, hi = Math.Max(Math.Max(ax0, ax1), Math.Max(ax2, ax3)) + mx;
                if (FnrView.Culled(fb.Id, lo, hi)) { Culls++; return true; }
            }
            ColorF cf = fb.Color.ToColorF();
            // corners 0..3; the index list makes the two triangles
            V(0, ax0, ay0, s, t, cf); V(VF, ax1, ay1, s2, t, cf); V(2 * VF, ax2, ay2, s2, t2, cf); V(3 * VF, ax3, ay3, s, t2, cf);
            sv = 4;
            Submit(fb, tex, smooth, clip);
            return true;
        }

        // The staged vertices (sv, 4 per index-list entry) of one game draw go to the batch: in order (Join), or with
        // FNR_REORDER=1 (default off) into an earlier open batch of the same state when nothing drawn since overlaps them.
        static readonly float[] stage = new float[MaxQuads * 4 * VF / 2];
        static int sv;
        static void Submit(OTKFrameBuffer fb, OTKTexture tex, bool smooth, Rectangle clip)
        {
            if (Reorder) { Add(fb, tex, smooth, clip); return; }
            InOrder(fb, tex, smooth, clip);
        }
        static void InOrder(OTKFrameBuffer fb, OTKTexture tex, bool smooth, Rectangle clip)
        {
            float wu, wv;
            bool white = Join(fb, ref tex, ref smooth, clip, sv, out wu, out wv);
            Array.Copy(stage, 0, vb, nv * VF, sv * VF);
            if (white) for (int k = 0; k < sv; k++) { vb[(nv + k) * VF + 2] = wu; vb[(nv + k) * VF + 3] = wv; }
            nv += sv; Quads += sv / 4;
        }

        // ---- reordering: open batches of one surface + matrix ("segment"), oldest first ----
        // A draw joins the newest open batch with its state (texture, smoothing, blend, shader, clip) unless a newer
        // open batch overlaps it (bounding boxes before the surface matrix; disjoint pixels give the same picture in any
        // order, whatever the blend). Plain-white / untextured draws join through the batch texture's white texel.
        // The segment is drawn in order when the surface or matrix changes, before any other GL work and at frame end.
        static readonly bool Reorder = Environment.GetEnvironmentVariable("FNR_REORDER") == "1";   // off: no gain on the main menu (its rows overlap)
        const int OBMax = 16, OBVerts = 4096;
        sealed class OB
        {
            public OTKTexture tex; public bool smooth; public BLEND_MODE blend; public IShader shader;
            public int cx, cy, cw, ch; public float x0, y0, x1, y1; public int n; public string who;
            public readonly float[] buf = new float[OBVerts * VF];
            // the box of each draw in the batch (up to RectMax; past that the union box x0..y1 stands for them all)
            public readonly float[] rects = new float[RectMax * 4]; public int rn;
            public bool Hits(float a0, float b0, float a1, float b1)
            {
                if (!(a0 < x1 && x0 < a1 && b0 < y1 && y0 < b1)) return false;
                if (rn > RectMax) return true;
                for (int k = 0; k < rn * 4; k += 4)
                    if (a0 < rects[k + 2] && rects[k] < a1 && b0 < rects[k + 3] && rects[k + 1] < b1) return true;
                return false;
            }
            public void AddRect(float a0, float b0, float a1, float b1)
            {
                if (rn < RectMax) { int k = rn * 4; rects[k] = a0; rects[k + 1] = b0; rects[k + 2] = a1; rects[k + 3] = b1; }
                rn++;
                if (a0 < x0) x0 = a0; if (b0 < y0) y0 = b0; if (a1 > x1) x1 = a1; if (b1 > y1) y1 = b1;
            }
        }
        const int RectMax = 48;
        static readonly OB[] obs = new OB[OBMax];
        static readonly System.Collections.Generic.Stack<OB> obFree = new System.Collections.Generic.Stack<OB>();
        static int obN;
        static OTKFrameBuffer segFb; static OpenTK.Matrix4d segMat;
        public static int Reordered, NewBatches;

        static void Add(OTKFrameBuffer fb, OTKTexture tex, bool smooth, Rectangle clip)
        {
            if (sv > OBVerts) { FlushSegment(); InOrder(fb, tex, smooth, clip); return; }
            BLEND_MODE blend = fb.BlendMode; IShader shader = fb.Shader;
            if (obN > 0 && (fb != segFb || !(fb.mMatrix == segMat))) FlushSegment();
            if (obN == 0) { Flush(); segFb = fb; segMat = fb.mMatrix; }
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            for (int k = 0; k < sv; k++)
            {
                float x = stage[k * VF], y = stage[k * VF + 1];
                if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y;
            }
            bool plain = WhiteSub && shader == null && Plain(tex);
            OB hit = null; float wu = 0, wv = 0; bool white = false;
            for (int i = obN - 1; i >= 0; i--)
            {
                OB b = obs[i];
                if (b.blend == blend && b.shader == shader && b.cx == clip.X && b.cy == clip.Y && b.cw == clip.Width && b.ch == clip.Height && b.n + sv <= OBVerts)
                {
                    if (SameTex(b.tex, tex) && b.smooth == smooth) { hit = b; break; }
                    if (plain && !Plain(b.tex) && WhiteTexel(b.tex, out wu, out wv)) { hit = b; white = true; WhiteSubs++; break; }
                    if (WhiteSub && shader == null && Plain(b.tex) && !Plain(tex) && WhiteTexel(tex, out wu, out wv))
                    {   // a batch of plain-white quads only: point them at this texture's white texel
                        for (int k = 0; k < b.n; k++) { b.buf[k * VF + 2] = wu; b.buf[k * VF + 3] = wv; }
                        b.tex = tex; b.smooth = smooth; hit = b; WhiteSubs++; break;
                    }
                }
                if (b.Hits(x0, y0, x1, y1))
                {   // overlaps a newer batch: no further back
                    if (dumping) Console.WriteLine("FNR_DUMP blocked: " + (tex == null ? "-" : tex.Id.ToString()) + " " + blend + string.Format(" [{0:0},{1:0} {2:0},{3:0}]", x0, y0, x1, y1) + " by " + (b.tex == null ? "-" : b.tex.Id.ToString()) + " " + b.blend + string.Format(" [{0:0},{1:0} {2:0},{3:0}]", b.x0, b.y0, b.x1, b.y1) + " at " + (obN - 1 - i));
                    break;
                }
            }
            if (hit != null) { if (hit != obs[obN - 1]) Reordered++; }
            else
            {
                if (obN == OBMax) { DrawOB(obs[0]); Array.Copy(obs, 1, obs, 0, obN - 1); obN--; }
                hit = obFree.Count > 0 ? obFree.Pop() : new OB();
                if (plain && WhiteWide)
                {   // keep a texture bound (light flush): the newest open batch's or the last drawn one's white texel
                    OTKTexture cand = obN > 0 ? (obs[obN - 1].shader == null ? obs[obN - 1].tex : null) : (fb == lastFb && lastShaderNull ? lastTex : null);
                    if (cand != null && !Plain(cand) && WhiteTexel(cand, out wu, out wv)) { tex = cand; smooth = obN > 0 ? obs[obN - 1].smooth : lastSmooth; white = true; WhiteSubs++; }
                }
                hit.tex = tex; hit.smooth = smooth; hit.blend = blend; hit.shader = shader;
                hit.cx = clip.X; hit.cy = clip.Y; hit.cw = clip.Width; hit.ch = clip.Height;
                hit.x0 = x0; hit.y0 = y0; hit.x1 = x1; hit.y1 = y1; hit.rn = 0; hit.n = 0; hit.who = dumping ? Who() : null;
                obs[obN++] = hit; NewBatches++;
            }
            Array.Copy(stage, 0, hit.buf, hit.n * VF, sv * VF);
            if (white) for (int k = 0; k < sv; k++) { hit.buf[(hit.n + k) * VF + 2] = wu; hit.buf[(hit.n + k) * VF + 3] = wv; }
            hit.n += sv; Quads += sv / 4;
            hit.AddRect(x0, y0, x1, y1);
        }

        static void DrawOB(OB b)
        {
            Flush();
            if (nv + b.n > MaxQuads * 4) { nv = bStart = 0; ptrsSet = false; }
            Array.Copy(b.buf, 0, vb, nv * VF, b.n * VF);
            bFb = segFb; bTex = b.tex; bSmooth = b.smooth; bBlend = b.blend; bShader = b.shader; bMat = segMat;
            cX = b.cx; cY = b.cy; cW = b.cw; cH = b.ch; bWho = b.who;
            nv += b.n;
            Flush();
            b.tex = null; b.shader = null; obFree.Push(b);
        }

        static void FlushSegment()
        {
            for (int i = 0; i < obN; i++) { DrawOB(obs[i]); obs[i] = null; }
            obN = 0; segFb = null;
        }

        // Batch state for the next 4*k vertices on surface fb (Quad and Verts): white substitution, flush when the draw state
        // differs, room in the buffer, state of a new batch. true = the caller must use (wu, wv) as every vertex's UV
        // (a plain-white or untextured draw joins the current texture's batch through its white texel).
        static bool Join(OTKFrameBuffer fb, ref OTKTexture tex, ref bool smooth, Rectangle clip, int verts, out float wu, out float wv)
        {
            BLEND_MODE blend = fb.BlendMode; IShader shader = fb.Shader;
            bool useWhite = false; wu = wv = 0;
            if (WhiteSub && shader == null && Plain(tex))
            {   // a plain-white / untextured draw samples the white texel of the texture in use: the queued batch's, or
                // (new batch) the last drawn one's. Same picture; a different blend still breaks the batch, but the
                // texture stays bound, so the flush is a light one instead of a full GLHelper.Prepare.
                bool queued = nv > bStart;
                OTKTexture cand = queued ? (fb == bFb && bShader == null && (WhiteWide || blend == bBlend) ? bTex : null) : (WhiteWide && fb == lastFb && lastShaderNull ? lastTex : null);
                if (cand != null && !SameTex(cand, tex) && WhiteTexel(cand, out wu, out wv))
                { tex = cand; smooth = queued ? bSmooth : lastSmooth; useWhite = true; WhiteSubs++; }
            }
            else if (WhiteSub && nv > bStart && !SameTex(tex, bTex) && shader == null && bShader == null && fb == bFb && blend == bBlend
                     && Plain(bTex) && WhiteTexel(tex, out wu, out wv))
            {   // the batch so far is plain-white quads only: point them at this texture's white texel
                for (int k = bStart; k < nv; k++) { vb[k * VF + 2] = wu; vb[k * VF + 3] = wv; }
                bTex = tex; bSmooth = smooth; WhiteSubs++;
            }
            if (nv > bStart && (fb != bFb || !SameTex(tex, bTex) || smooth != bSmooth || blend != bBlend || shader != bShader || !(fb.mMatrix == bMat)
                           || clip.X != cX || clip.Y != cY || clip.Width != cW || clip.Height != cH))
            {
                if (Stats)
                {
                    if (fb != bFb) Why[0]++; else if (shader != bShader) Why[1]++; else if (blend != bBlend) Why[2]++;
                    else if (!(fb.mMatrix == bMat)) Why[3]++; else if (clip.X != cX || clip.Y != cY || clip.Width != cW || clip.Height != cH) Why[4]++;
                    else if (smooth != bSmooth) Why[5]++;
                    else { Why[6]++; if (bTex != null) { int k = bTex.Id; TexSw[k] = (TexSw.TryGetValue(k, out var v) ? v : 0) + 1; TexWh[k] = bTex.Width + "x" + bTex.Height; } }
                }
                Flush();
            }
            if (nv + verts > MaxQuads * 4) { Flush(); nv = bStart = 0; ptrsSet = false; }
            if (nv == bStart) { bFb = fb; bTex = tex; bSmooth = smooth; bBlend = blend; bShader = shader; bMat = fb.mMatrix; cX = clip.X; cY = clip.Y; cW = clip.Width; cH = clip.Height; if (dumping) bWho = Who(); }
            return useWhite;
        }

        // FNR_VERTS=0 off: the game's DrawVertexs (gradients, slanted menu panels, tints: glBegin/glEnd with a full
        // GLHelper.Prepare each, ~28 per main menu frame) joins the batch. Quads, triangles, strips, fans and polygons
        // become 4-vertex entries of the index list (a triangle repeats its last vertex); a 4-vertex strip keeps the
        // strip's own diagonal. Lines, points and wrapped (non-clamp) textures keep the game's own path.
        static readonly bool VertsOn = Environment.GetEnvironmentVariable("FNR_VERTS") != "0";
        public static int VertsN;
        public static bool Verts(OTKFrameBuffer fb, IBitmap bmp, SebaGames.Framework.PrimitiveType pt, TextureAddressingMode am, int n, Vertex2D[] v)
        {
            if (!Enabled || !VertsOn || v == null || n > v.Length) return false;
            int entries;
            switch (pt)
            {
                case SebaGames.Framework.PrimitiveType.QUADS: if (n < 4 || n % 4 != 0) return false; entries = n / 4; break;
                case SebaGames.Framework.PrimitiveType.TRIANGLES: if (n < 3 || n % 3 != 0) return false; entries = n / 3; break;
                case SebaGames.Framework.PrimitiveType.TRIANGLE_STRIP:
                case SebaGames.Framework.PrimitiveType.TRIANGLE_FAN:
                case SebaGames.Framework.PrimitiveType.POLYGON: if (n < 3) return false; entries = n == 4 ? 1 : n - 2; break;
                default: return false;
            }
            if (entries * 4 > stage.Length / VF) return false;
            OTKTexture tex = bmp != null ? bmp.GetBaseBitmap() as OTKTexture : null;
            if (bmp != null && tex == null) return false;
            if (tex != null && am != TextureAddressingMode.CLAMP) return false;
            bool smooth = fb.Smoothing;
            sv = 0;
            switch (pt)
            {
                case SebaGames.Framework.PrimitiveType.QUADS:
                    for (int i = 0; i < n; i += 4) Entry(v, i, i + 1, i + 2, i + 3);
                    break;
                case SebaGames.Framework.PrimitiveType.TRIANGLES:
                    for (int i = 0; i < n; i += 3) Entry(v, i, i + 1, i + 2, i + 2);
                    break;
                case SebaGames.Framework.PrimitiveType.TRIANGLE_STRIP:
                    if (n == 4) Entry(v, 1, 3, 2, 0);   // triangles (1,3,2) (1,2,0) = the strip's (0,1,2) (1,2,3)
                    else for (int i = 0; i + 2 < n; i++) Entry(v, i, i + 1, i + 2, i + 2);
                    break;
                default:   // fan / polygon: (0, i, i+1)
                    if (n == 4) Entry(v, 0, 1, 2, 3);
                    else for (int i = 1; i + 1 < n; i++) Entry(v, 0, i, i + 1, i + 1);
                    break;
            }
            Submit(fb, tex, smooth, fb.ClipRect);
            VertsN++;
            return true;
        }

        static void Entry(Vertex2D[] v, int a, int b, int c, int d)
        {
            int p = sv * VF;
            Vx(p, ref v[a]); Vx(p + VF, ref v[b]); Vx(p + 2 * VF, ref v[c]); Vx(p + 3 * VF, ref v[d]);
            sv += 4;
        }

        static void Vx(int p, ref Vertex2D x)
        {
            stage[p] = x.Position.X; stage[p + 1] = x.Position.Y; stage[p + 2] = x.TextCoord.X; stage[p + 3] = x.TextCoord.Y;
            stage[p + 4] = x.Color.R; stage[p + 5] = x.Color.G; stage[p + 6] = x.Color.B; stage[p + 7] = x.Color.A;
        }

        static void V(int p, float x, float y, float u, float v, ColorF cf)
        {
            stage[p] = x; stage[p + 1] = y; stage[p + 2] = u; stage[p + 3] = v;
            stage[p + 4] = cf.R; stage[p + 5] = cf.G; stage[p + 6] = cf.B; stage[p + 7] = cf.A;
        }

        // State of the last flush. While no other GL code ran since ("clean"), a batch that differs only by its
        // texture skips the game's full GLHelper.Prepare (projection reload, blend, shader, ...): bind + filter only,
        // and the client arrays stay enabled. Every other GL-touching method of the game calls ExternalGL() first.
        static bool clean, arraysOn, texArrayOn;
        static OTKFrameBuffer lastFb; static OTKTexture lastTex; static bool lastSmooth, lastShaderNull;   // the last drawn batch (white substitution)
        static OTKFrameBuffer lFb; static OpenTK.Matrix4d lMat; static BLEND_MODE lBlend; static IShader lShader;
        static int lcX, lcY, lcW, lcH; static bool lTex;
        public static int LightFlushes;
        static readonly int[] Why = new int[8];
        static readonly System.Collections.Generic.Dictionary<int, int> TexSw = new System.Collections.Generic.Dictionary<int, int>();
        static readonly System.Collections.Generic.Dictionary<string, int> ExtSw = new System.Collections.Generic.Dictionary<string, int>();   // stats: which other GL method broke a batch
        static readonly System.Collections.Generic.Dictionary<int, string> TexWh = new System.Collections.Generic.Dictionary<int, string>();   // fb, shader, blend, matrix, clip, smoothing, texture, other GL

        // patcher: at the start of every other OpenTK_Implementation method that calls GL
        public static void ExternalGL()
        {
            if (flushing) return;
            FlushSegment();
            if (dumping) Console.WriteLine("FNR_DUMP extgl " + new System.Diagnostics.StackFrame(1).GetMethod().Name + (nv > bStart ? " (breaks)" : ""));
            if (Stats && nv > bStart) { Why[7]++; var m = new System.Diagnostics.StackFrame(1).GetMethod(); string k = m == null ? "?" : m.DeclaringType.Name + "." + m.Name; ExtSw[k] = (ExtSw.TryGetValue(k, out var c) ? c : 0) + 1; }
            Flush();
            ArraysOff();
            clean = false;
        }

        // GLHelper.Prepare's blend part. Its own bookkeeping leaves mLastBlendMode at NONE, so for any mode other
        // than NONE it enables blending and sets the function every time; NONE disables blending.
        static void SetBlend(BLEND_MODE b, BLEND_MODE was)
        {
            if (b == BLEND_MODE.NONE) { GL.Disable(EnableCap.Blend); return; }
            if (was == BLEND_MODE.NONE) GL.Enable(EnableCap.Blend);
            switch (b)
            {
                case BLEND_MODE.NORMAL:
                    GL.BlendEquation(BlendEquationMode.FuncAdd);
                    GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.SrcAlpha, BlendingFactorDest.One); break;
                case BLEND_MODE.ADD:
                    GL.BlendEquation(BlendEquationMode.FuncAdd); GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One); break;
                case BLEND_MODE.MAX:
                    GL.BlendEquation(BlendEquationMode.Max);
                    GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.SrcAlpha, BlendingFactorDest.One); break;
                case BLEND_MODE.MULTIPLY:
                    GL.BlendEquation(BlendEquationMode.FuncAdd); GL.BlendFunc(BlendingFactor.DstColor, BlendingFactor.OneMinusSrcAlpha); break;
                case BLEND_MODE.COLOR_ADD:
                    GL.BlendEquation(BlendEquationMode.FuncAdd); GL.BlendFunc(BlendingFactor.DstColor, BlendingFactor.One); break;
                case BLEND_MODE.INVERT:
                    GL.BlendEquation(BlendEquationMode.FuncAdd); GL.BlendFunc(BlendingFactor.OneMinusDstColor, BlendingFactor.OneMinusSrcColor); break;
                case BLEND_MODE.MASK:
                    GL.BlendEquation(BlendEquationMode.FuncAdd);
                    GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.OneMinusSrcAlpha, BlendingFactorDest.DstAlpha); break;
                case BLEND_MODE.MASK_BELOW:
                    GL.BlendEquation(BlendEquationMode.FuncAdd);
                    GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.OneMinusDstAlpha, BlendingFactorDest.OneMinusSrcAlpha); break;
            }
        }

        static void ArraysOff()
        {
            if (!arraysOn) return;
            if (texArrayOn) GL.DisableClientState(ArrayCap.TextureCoordArray);
            GL.DisableClientState(ArrayCap.ColorArray);
            GL.DisableClientState(ArrayCap.VertexArray);
            if (UseVbo) { GL.BindBuffer(BufferTarget.ArrayBuffer, 0); GL.BindBuffer(BufferTarget.ElementArrayBuffer, 0); }
            arraysOn = texArrayOn = false; ptrsSet = false;
        }

        // Mipmaps for the HUD picture the title logo is made of (the small logo's "RAGE" looks garbled): the game shrinks
        // the logo to 40 % with smoothing on, which samples only some of its pixels. With mipmaps (pre-averaged half,
        // quarter... copies) smoothed draws of this texture read the right-sized copy; unsmoothed draws stay NEAREST and
        // 1:1 smoothed draws use the full picture, so nothing else changes. FNR_LOGOMIP=0 turns it off.
        public static int MipTexId = -1;
        static readonly bool MipOn = Environment.GetEnvironmentVariable("FNR_LOGOMIP") != "0";
        static int mipMadeFor = -1;
        static void MipFilter(bool smooth)
        {
            if (!MipOn) return;
            if (mipMadeFor != MipTexId) { GL.GenerateMipmap(GenerateMipmapTarget.Texture2D); mipMadeFor = MipTexId; Console.WriteLine("FNR logo mipmaps: texture " + MipTexId); }
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, smooth ? 9987 : 9728);   // LINEAR_MIPMAP_LINEAR / NEAREST
        }

        public static void Flush()
        {
            if (nv == bStart || flushing) return;
            flushing = true;
            long t0 = Stats ? clock.ElapsedTicks : 0;
            try
            {
                bool light = clean && bFb == lFb && bShader == lShader && (bTex != null) == lTex
                             && cX == lcX && cY == lcY && cW == lcW && cH == lcH;
                if (light)
                {   // same surface, shader and clip as the last batch: apply only what changed, as GLHelper.Prepare would
                    if (bBlend != lBlend) SetBlend(bBlend, lBlend);
                    if (!(bMat == lMat))
                    {
                        GL.LoadIdentity();
                        if (bFb.IsBackBuffer) GL.Ortho(0.0, bFb.Width, bFb.Height, 0.0, -1.0, 1.0);
                        else GL.Ortho(0.0, bFb.Width, 0.0, bFb.Height, -1.0, 1.0);
                        OpenTK.Matrix4d m = bMat; GL.MultMatrix(ref m);
                    }
                    lBlend = bBlend; lMat = bMat;
                }
                if (light && bTex != null)
                {   // the texture (and its filter / wrap); the same as GLHelper.Prepare's texture part
                    if (bTex.Id != GLHelper.mLastTexture) { GL.BindTexture(TextureTarget.Texture2D, bTex.Id); GLHelper.mLastTexture = bTex.Id; }
                    if (bTex.Smoothing != bSmooth)
                    {
                        int f = bSmooth ? 9729 : 9728;
                        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, f);
                        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, f);
                        bTex.Smoothing = bSmooth;
                    }
                    if (bTex.mTextureAddressingMode != TextureAddressingMode.CLAMP)
                    {
                        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, 33071);
                        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, 33071);
                        bTex.mTextureAddressingMode = TextureAddressingMode.CLAMP;
                    }
                }
                if (light) LightFlushes++;
                else
                {
                    // the game's own state setup (binds FBO, projection = Ortho * fb.mMatrix, blend, shader, texture);
                    // with the matrix the quads were queued under (the game may have changed it since without GL)
                    OpenTK.Matrix4d keep = bFb.mMatrix;
                    bFb.mMatrix = bMat;
                    GLHelper.Prepare(bFb, bTex, bSmooth, TextureAddressingMode.CLAMP, bBlend, bShader);
                    bFb.mMatrix = keep;
                    GL.Scissor(cX, cY, cW, cH);
                    bFb.mClipRectMustChange = true;   // the next unbatched draw/clear sets its own scissor again
                    lFb = bFb; lMat = bMat; lBlend = bBlend; lShader = bShader; lTex = bTex != null;
                    lcX = cX; lcY = cY; lcW = cW; lcH = cH;
                    clean = true;
                }
                if (bTex != null && MipTexId > 0 && bTex.Id == MipTexId && bTex.mFrameBufferId == -1) MipFilter(bSmooth);
                IntPtr basePtr = hVb.AddrOfPinnedObject(), idxPtr = hIdx.AddrOfPinnedObject();
                int first = bStart / 4 * 6, count = (nv - bStart) / 4 * 6;
                if (UseVbo)
                {
                    if (vbo == 0)
                    {
                        GL.GenBuffers(1, out vbo); GL.GenBuffers(1, out ibo);
                        GL.BindBuffer(BufferTarget.ElementArrayBuffer, ibo);
                        GL.BufferData(BufferTarget.ElementArrayBuffer, (IntPtr)(idx.Length * 2), idxPtr, BufferUsageHint.StaticDraw);
                    }
                    GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
                    GL.BufferData(BufferTarget.ArrayBuffer, (IntPtr)(nv * VF * 4), basePtr, BufferUsageHint.StreamDraw);
                    GL.BindBuffer(BufferTarget.ElementArrayBuffer, ibo);
                    basePtr = IntPtr.Zero; idxPtr = IntPtr.Zero; ptrsSet = false;
                }
                if (!arraysOn) { GL.EnableClientState(ArrayCap.VertexArray); GL.EnableClientState(ArrayCap.ColorArray); arraysOn = true; ptrsSet = false; }
                if (bTex != null && !texArrayOn) { GL.EnableClientState(ArrayCap.TextureCoordArray); texArrayOn = true; ptrsSet = false; }
                else if (bTex == null && texArrayOn) { GL.DisableClientState(ArrayCap.TextureCoordArray); texArrayOn = false; }
                if (!ptrsSet)
                {   // the whole frame's vertex buffer: pointers set once, each batch draws its own index range
                    GL.VertexPointer(2, VertexPointerType.Float, VF * 4, basePtr);
                    GL.ColorPointer(4, ColorPointerType.Float, VF * 4, basePtr + 16);
                    GL.TexCoordPointer(2, TexCoordPointerType.Float, VF * 4, basePtr + 8);
                    ptrsSet = !UseVbo;
                }
                GL.DrawElements(OpenTK.Graphics.OpenGL.PrimitiveType.Triangles, count, DrawElementsType.UnsignedShort, idxPtr + first * 2);
                if (dumping) Console.WriteLine("FNR_DUMP fb" + bFb.Id + " tex" + (bTex == null ? "-" : bTex.Id + "(" + bTex.Width + "x" + bTex.Height + ")") + " " + bBlend + (bShader != null ? " shader" : "") + " q" + (nv - bStart) / 4 + " " + bWho + (light ? "" : " FULL"));
                Draws++;
                lastFb = bFb; lastTex = bTex; lastSmooth = bSmooth; lastShaderNull = bShader == null;
            }
            finally
            {
                bStart = nv; bFb = null; bTex = null; bShader = null;
                if (UseVbo || !FrameBuf) { nv = bStart = 0; ptrsSet = false; }
                flushing = false;
                if (Stats) flushT += clock.ElapsedTicks - t0;
            }
        }

        // timing (FNR_BATCHSTATS): frame period, time inside SwapBuffers (waiting for the GPU / display), time in Flush (GL)
        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        static long tEnd, tLast, frameT, swapT, flushT;
        public static void AfterSwap()
        {
            if (!Stats) return;
            long now = clock.ElapsedTicks;
            swapT += now - tEnd;
            if (tLast != 0) frameT += now - tLast;
            tLast = now;
        }
        static string Ms(long ticks, int frames) { return (ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, frames)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture); }

        // before SwapBuffers: draw what is left; with FNR_BATCHSTATS=1 print draws/quads per frame once a second
        public static void EndFrame()
        {
            FlushSegment();
            Flush();
            ArraysOff(); clean = false;
            nv = bStart = 0;
            lastTex = null; lastFb = null;
            if (dumping) Console.WriteLine("FNR_DUMP end of frame " + FrameNo);
            dumping = FrameNo + 1 == DumpAt;
            FnrCheats.Tick();
            FrameNo++;
            if (!Stats) return;
            tEnd = clock.ElapsedTicks;
            if (++Frames >= 60)
            {
                Console.WriteLine("FNR_TIME ms/frame " + Ms(frameT, Frames) + " swap " + Ms(swapT, Frames) + " gl-flush " + Ms(flushT, Frames));
                frameT = swapT = flushT = 0;
                Console.WriteLine("FNR_BATCH draws/frame " + (Draws / Frames) + " quads/frame " + (Quads / Frames) + " culled/frame " + (Culls / Frames) + " light/frame " + (LightFlushes / Frames) + " whitesub/frame " + (WhiteSubs / Frames) + " verts/frame " + (VertsN / Frames) + " batches/reordered " + (NewBatches / Frames) + "/" + (Reordered / Frames) +  " particles drawn/skipped " + (FnrFx.Drawn / Frames) + "/" + (FnrFx.Skipped / Frames) + " why fb/sh/bl/mat/clip/sm/tex/gl " + string.Join("/", Array.ConvertAll(Why, w => (w / Frames).ToString())));
                Array.Clear(Why, 0, Why.Length);
                var top = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int, int>>(TexSw);
                top.Sort((x, y) => y.Value.CompareTo(x.Value));
                var sb = new System.Text.StringBuilder("FNR_TEXSW");
                for (int i = 0; i < top.Count && i < 6; i++) sb.Append(" " + top[i].Key + "(" + TexWh[top[i].Key] + ")=" + top[i].Value / Frames);
                Console.WriteLine(sb.ToString()); TexSw.Clear();
                var ext = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, int>>(ExtSw);
                ext.Sort((x, y) => y.Value.CompareTo(x.Value));
                var eb = new System.Text.StringBuilder("FNR_EXTGL");
                for (int i = 0; i < ext.Count && i < 8; i++) eb.Append(" " + ext[i].Key + "=" + ext[i].Value / Frames);
                Console.WriteLine(eb.ToString()); ExtSw.Clear();
                Draws = Quads = Frames = Culls = LightFlushes = WhiteSubs = VertsN = NewBatches = Reordered = 0; FnrFx.Drawn = FnrFx.Skipped = 0;
            }
        }
    }
}
