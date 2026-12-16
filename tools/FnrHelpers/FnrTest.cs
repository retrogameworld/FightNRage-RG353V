// Fight'N Rage RG353V: hooks for scripted device tests.
// State(): logs "FNR_STATE <screen>" whenever the shown screen changes (tests wait for TitleState before pressing).
// NoTutorial(): FNR_NOTUTORIAL=1 (tests only) skips the "How to play" stage the game plays before a 1-player game.
// FNR_TEST_STAGE=<stage key> (tests only): Arcade Mode starts at that stage (the game's own FORCE_FIRST_STAGE
// developer switch), e.g. arid_lands, abandoned_city, slaughterhouse, dungeon, dark_forest.
using System;

namespace FnrHelpers
{
    public static class FnrTest
    {
        static Type last;
        static bool init;
        static readonly string testStage = Environment.GetEnvironmentVariable("FNR_TEST_STAGE");
        static readonly bool noTut = Environment.GetEnvironmentVariable("FNR_NOTUTORIAL") == "1";

        // patcher: start of BaseGameState.OnPaint
        public static void State(object s)
        {
            if (!init)
            {
                init = true;
                FnrCheats.ApplySaved();
                if (Environment.GetEnvironmentVariable("FNR_SHADERSRC") == "1")   // rig analysis: print the game's shader sources
                    foreach (var f in new[] { "replace", "grayscale", "colorized" })
                        try { Console.WriteLine("FNR_SHADER " + f + ":\n" + SebaGames.Core.PathIndexer.ReadAllText("assets/shaders/" + f + ".frag")); } catch (Exception e) { Console.WriteLine("FNR_SHADER " + f + " " + e.Message); }
                if (!string.IsNullOrEmpty(testStage))
                {
                    BeatEmUpGame.Program.ENABLE_STAGE_SELECTION = true;
                    BeatEmUpGame.Program.FORCE_FIRST_STAGE = testStage;
                    Console.WriteLine("FNR_TEST_STAGE " + testStage);
                }
            }
            FnrPad.MigrateSaved();
            if (s == null || s.GetType() == last) return;
            last = s.GetType();
            FnrView.StateIsGameplay = last.Name == "GameplayState";
            Console.WriteLine("FNR_STATE " + last.Name);
            if (last.Name == "TitleState")   // the logo's HUD texture for FnrBatch's mipmaps (looked up again each visit)
                try { var t = BeatEmUpGame.Assets.IMGLIB_HUD_PROPS.GetImage("fight_n_rage_logo_full").Bitmap.GetBaseBitmap() as OpenTK_Implementation.otkTypes.OTKTexture; if (t != null) FnrBatch.MipTexId = t.Id; }
                catch (Exception e) { Console.WriteLine("FNR logo texture: " + e.Message); }
        }

        // patcher: start of Commands.StartHowToPlay; true = go straight to what follows the tutorial
        public static bool NoTutorial() { return noTut; }
    }
}
