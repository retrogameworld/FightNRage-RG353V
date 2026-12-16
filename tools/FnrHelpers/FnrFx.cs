// Fight'N Rage RG353V: cheaper particles ("reduce graphics as long as the player does not notice").
// In stage 1 particles are ~3/4 of all sprites. Particles fading in/out at almost no alpha are not drawn.
// FNR_PART_MINALPHA (default 0.06; 0 = draw all).
using System;
using SebaGames.Core;
using SebaGames.Framework;
using SebaGames.Framework.Utils;

namespace FnrHelpers
{
    public static class FnrFx
    {
        static readonly float MinAlpha = ParseF(Environment.GetEnvironmentVariable("FNR_PART_MINALPHA"), 0.06f);
        public static int Drawn, Skipped;
        // FNR_PART_THIN=n (test): in emitters of 8+ particles, every n-th particle slot is not drawn and the others get n/(n-1) of their
        // alpha (same overall brightness, fewer sprites). 0 = off. The slot is stable, so no flicker.
        static readonly int Thin = (int)ParseF(Environment.GetEnvironmentVariable("FNR_PART_THIN"), 0f);
        static readonly float ThinBoost = Thin > 1 ? (float)Thin / (Thin - 1) : 1f;
        static float ParseF(string s, float d) { float v; return float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : d; }

        // patcher: replaces TinyEmitter.Draw's aPainter.DrawImage(img, x, y, sx, sy, angle, color, alpha)
        public static void DrawParticle(Painter p, Image img, float x, float y, float sx, float sy, float rot, Color c, float alpha, int slot, int count)
        {
            if (Thin > 1 && count >= 8)
            {   // only in emitters of 8+ particles; the choice is per slot for the particle's whole life (no popping)
                if (slot % Thin == Thin - 1) { Skipped++; return; }
                alpha = Math.Min(1f, alpha * ThinBoost);
            }
            if (alpha < MinAlpha) { Skipped++; return; }
            Drawn++;
            p.DrawImage(img, x, y, sx, sy, rot, c, alpha);
        }
    }
}
