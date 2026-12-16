// Fight'N Rage RG353V: start-up screens (no logos, a plain "LOADING" in the middle; dots grow to the right).
using SebaGames.Core;
using SebaGames.Framework.Utils;

namespace FnrHelpers
{
    public static class FnrScreens
    {
        // patcher: SaveData.ApplyInitialValues. The PC version's default look (CRT "arcade cabinet" curve + slight
        // scanlines) becomes the flat picture in saves that still have it ("turn that option off").
        public static string FlatEffect(string e) => e == "POST_EFFECT_CRT_TV_OLD" ? "POST_EFFECT_NONE" : e;
        public static string FlatScanlines(string s) => s == "SCANLINES_SLIGHT" ? "SCANLINES_NONE" : s;

        // patcher: start of LoadingState.Paint. true = drawn here (the game's boot text is skipped); errors keep the game's screen.
        public static bool LoadingPaint(string error, Painter g, float time, ImageFont font)
        {
            if (!string.IsNullOrEmpty(error) || font == null) return false;
            const string word = "LOADING";
            int w = font.MeasureString(word).X, h = font.MeasureString(word).Y;
            int dots = (int)(time * 3f) % 4;
            float x = 177 - w / 2, y = 100 - h / 2;
            g.DrawText(word + new string('.', dots), font, new Vector2D(x, y), 0, Color.White, 1f);
            return true;
        }
    }
}
