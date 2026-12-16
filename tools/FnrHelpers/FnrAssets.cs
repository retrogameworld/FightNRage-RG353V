// Fight'N Rage RG353V: replacement pictures for a few game assets, loaded from gamedata/fnr/ instead of the game's
// packed data files (PathIndexer maps asset keys to data/<n>.dat; an entry pointing at a plain file loads as is).
// - clearly_font.png: the HUD score's dim leading-zero glyph (char 1) had a dark grey top that the colour shader
//   turned into a dark band over the zeros ("fix that"); its top greys now match the rest of the glyph.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace FnrHelpers
{
    public static class FnrAssets
    {
        static readonly string[] Files = { };   // clearly_font.png: now fixed at load time (FnrBatch.FixScoreFont)

        // patcher: end of SebaGames.Core.PathIndexer.SetFromDatFile
        public static void Override()
        {
            try
            {
                var f = typeof(SebaGames.Core.PathIndexer).GetField("mDictionary", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var dict = f?.GetValue(null) as Dictionary<string, string>;
                if (dict == null) return;
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fnr");
                foreach (var key in Files)
                {
                    string file = Path.Combine(dir, Path.GetFileName(key));
                    if (File.Exists(file) && dict.ContainsKey(key)) { dict[key] = file.Replace('\\', '/'); Console.WriteLine("FNR asset: " + key + " -> fnr/" + Path.GetFileName(key)); }
                }
            }
            catch (Exception e) { Console.WriteLine("FNR asset override failed: " + e.Message); }
        }
    }
}
