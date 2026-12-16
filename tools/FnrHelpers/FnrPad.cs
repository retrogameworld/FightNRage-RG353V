// Fight'N Rage RG353V: the controls screen names pad buttons by the RG353V's printed letters, in the RG353V's
// button colours (A red, B yellow, X blue, Y green; as the Cosmic Invasion and Karate Kid ports).
// The game's SDL layer (SDL_InputExtension) numbers SDL game-controller buttons 0..12 in this order, and the
// device's controller mapping follows the printed letters (SDL "A" = the RG353V's A).
using System.Text;
using System.Text.RegularExpressions;
using SebaGames.Core;
using SebaGames.Framework;
using SebaGames.Framework.Utils;

namespace FnrHelpers
{
    public static class FnrPad
    {
        static readonly string[] Names = { "A", "B", "X", "Y", "L1", "R1", "SELECT", "START", "FN", "L3", "R3", "L2", "R2" };
        // the game's text colour code: '{' 'c' R G B '}' (Painter.AddDrawText with codes)
        static string Code(int r, int g, int b) { return "{c" + (char)r + (char)g + (char)b + "}"; }
        static readonly string[] Colours = { Code(236, 48, 48), Code(248, 204, 24), Code(56, 120, 240), Code(48, 196, 72) };
        static readonly string White = Code(255, 255, 255);
        static readonly Regex Btn = new Regex(@"BUTTON (\d+)");
        static readonly Regex Codes = new Regex(@"\{c[\s\S]{3}\}");

        // patcher: InputConfigComponent.Draw's mapping text ("ATTACK = BUTTON 2" -> "ATTACK = X", X in blue)
        public static string Name(int i)
        {
            if (i < 0 || i >= Names.Length) return "BUTTON " + i;
            // the game's code parser draws the character right after a code without checking for a line break,
            // so the colour reset is followed by a space (never by '\n' or another code)
            return i < 4 ? Colours[i] + Names[i] + White + " " : Names[i];
        }
        public static string Letters(string text) => text == null ? null : Btn.Replace(text, m => Name(int.Parse(m.Groups[1].Value)));

        // Default pad layout : ATTACK = Y (left), JUMP = B (bottom), SPECIAL = X (top), as the game's Xbox layout by
        // position with special on the free top button; A (right) is not used in fights. Menus: A = confirm, B = back
        // (MenuButton below). The game's own default (CreateXboxGamePad) used the letters: ATTACK X, JUMP A, SPECIAL B.
        // Indexs: UP DOWN LEFT RIGHT ATTACK JUMP SPECIAL START BACK; buttons 0 A, 1 B, 2 X, 3 Y (SDL = printed letters here).
        static void Positional(int[] ix)
        {
            if (ix == null || ix.Length < 7) return;
            if ((ix[4] == 2 && ix[5] == 0 && ix[6] == 1) || (ix[4] == 3 && ix[5] == 1 && ix[6] == 0)) { ix[4] = 3; ix[5] = 1; ix[6] = 2; }
        }
        static int[] IndexsOf(object data)
        {
            if (data == null) return null;
            var fl = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var pr = data.GetType().GetProperty("Indexs", fl);   // InputConfigComponent.Data.Indexs { get; private set; }
            if (pr != null) return pr.GetValue(data, null) as int[];
            return data.GetType().GetField("Indexs", fl)?.GetValue(data) as int[];
        }
        // patcher: end of InputConfigComponent.Data.CreateXboxGamePad (new pads and "reset to default")
        public static void DefaultLayout(object data) { try { Positional(IndexsOf(data)); } catch (System.Exception) { } }
        // FnrTest.State, once a save is loaded: pads saved with the game's old default get the positional layout
        static bool migrated;
        public static void MigrateSaved()
        {
            if (migrated) return;
            try
            {
                var sd = BeatEmUpGame.Data.SaveData.Inst;
                if (sd == null) return;
                var f = sd.GetType().GetField("InputData", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                var p = f == null ? sd.GetType().GetProperty("InputData", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                var dict = (f != null ? f.GetValue(sd) : p?.GetValue(sd, null)) as System.Collections.IDictionary;
                if (dict == null || dict.Count == 0) return;   // the save loads after the first screens: try again later
                migrated = true;
                foreach (System.Collections.DictionaryEntry e in dict)
                {
                    var kb = e.Value?.GetType().GetField("IsKeyboard");
                    if (kb != null && (bool)kb.GetValue(e.Value)) continue;
                    var ix = IndexsOf(e.Value);
                    if (ix != null && ix.Length >= 7 && !(ix[4] == 3 && ix[5] == 1 && ix[6] == 2)) System.Console.WriteLine("FNR pad layout: saved pad switched to ATTACK = Y, JUMP = B, SPECIAL = X");
                    Positional(ix);
                }
            }
            catch (System.Exception) { }
        }

        // Menus confirm with A and go back with B on pads, whatever the fight layout: the game checks the JUMP slot (5) for
        // confirm and the SPECIAL slot (6) for back (GameSession.IsPressedAnyAccept / IsPressedAnyBackOnMenu). For that one
        // check each pad's slot points at A (confirm) or B (back); edge detection is per raw button, so this is exact.
        static System.Reflection.MethodInfo pab1, pab2;
        static readonly object[] none = new object[0];
        static bool Check(object gs, int slot, int raw, ref string str, bool withStr)
        {
            var sd = BeatEmUpGame.Data.SaveData.Inst;
            var fl = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var dict = sd?.GetType().GetProperty("InputData", fl)?.GetValue(sd, null) as System.Collections.IDictionary;
            var saved = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int[], int>>();
            try
            {
                if (dict != null)
                    foreach (System.Collections.DictionaryEntry e in dict)
                    {
                        var kb = e.Value?.GetType().GetField("IsKeyboard");
                        if (kb != null && (bool)kb.GetValue(e.Value)) continue;
                        var ix = IndexsOf(e.Value);
                        if (ix == null || ix.Length <= slot) continue;
                        saved.Add(new System.Collections.Generic.KeyValuePair<int[], int>(ix, ix[slot]));
                        ix[slot] = raw;
                    }
                if (withStr)
                {
                    if (pab2 == null) pab2 = gs.GetType().GetMethod("IsPressedAnyButton", fl, null, new[] { typeof(int), typeof(string).MakeByRefType() }, null);
                    var args = new object[] { slot, str };
                    bool r = (bool)pab2.Invoke(gs, args);
                    str = (string)args[1];
                    return r;
                }
                if (pab1 == null) pab1 = gs.GetType().GetMethod("IsPressedAnyButton", fl, null, new[] { typeof(int) }, null);
                return (bool)pab1.Invoke(gs, new object[] { slot });
            }
            finally { foreach (var kv in saved) kv.Key[slot] = kv.Value; }
        }
        // patcher: GameSession.IsPressedAnyAccept's IsPressedAnyButton(5, ref str)
        public static bool MenuAccept(object gs, int slot, ref string str) { return Check(gs, slot, 0, ref str, true); }
        // patcher: GameSession.IsPressedAnyBackOnMenu's IsPressedAnyButton(6)
        public static bool MenuBack(object gs, int slot) { string s = null; return Check(gs, slot, 1, ref s, false); }

        // patcher: replaces InputConfigComponent.Draw's Commands.DrawTextOnPanel for the mapping list (same body, but the
        // panel is measured without the colour codes and the text is drawn with them)
        public static Rectangle ControlsPanel(Painter g, string aText, ImageFont aFont, int aX, int aY, Color aPanelColor, Color aPanelBorderColor,
                                              Color aTextColor, float aPanelAlpha, float aTextAlpha, int aAlign, Shader aTextShader)
        { return Panel(g, aText, aFont, aX, aY, aPanelColor, aPanelBorderColor, aTextColor, aPanelAlpha, aTextAlpha, aAlign, aTextShader, false); }

        // patcher: StagePlayer.DrawHud's Commands.DrawTextOnPanel calls: a panel starting above the screen (the score panel
        // has a blank first line above the top edge) gets its frame closed at the screen's top edge; text stays put.
        public static Rectangle HudPanel(Painter g, string aText, ImageFont aFont, int aX, int aY, Color aPanelColor, Color aPanelBorderColor,
                                         Color aTextColor, float aPanelAlpha, float aTextAlpha, int aAlign, Shader aTextShader)
        { return Panel(g, aText, aFont, aX, aY, aPanelColor, aPanelBorderColor, aTextColor, aPanelAlpha, aTextAlpha, aAlign, aTextShader, true); }

        static Rectangle Panel(Painter g, string aText, ImageFont aFont, int aX, int aY, Color aPanelColor, Color aPanelBorderColor,
                               Color aTextColor, float aPanelAlpha, float aTextAlpha, int aAlign, Shader aTextShader, bool clampTop)
        {
            string plain = clampTop ? (aText ?? "") : Codes.Replace(aText ?? "", "");
            Coord2D size = aFont.MeasureString(plain);
            Coord2D pos = new Coord2D(aX, aY);
            Rectangle r = new Rectangle(pos, size);
            if (aAlign == 0) { r.X -= r.Width / 2; pos.X -= r.Width / 2; }
            else if (aAlign == 1) { r.X -= r.Width; pos.X -= r.Width; }
            r = Rectangle.Constrain(r, -3);
            if (clampTop && r.Y < 0) { int bottom = r.Y + r.Height; r.Y = 0; r.Height = bottom; }
            g.DrawRectangle(r, aPanelColor, aPanelAlpha);
            r = Rectangle.Constrain(r, 1);
            g.DrawRectangleOutlinePointless(r, aPanelBorderColor, aTextAlpha);
            Shader keep = null;
            if (aTextShader != null) { keep = g.GetLastAddedShaderChange(); g.AddShaderModeChange(aTextShader); }
            if (clampTop) g.DrawText(aText ?? "", aFont, pos.ToVector2D(), 0, aTextColor, aTextAlpha);   // as the game (no codes)
            else g.DrawTextWithColorCodes(aText ?? "", aFont, pos.ToVector2D(), 0, aTextColor, aTextAlpha);
            if (aTextShader != null) g.AddShaderModeChange(keep);
            return r;
        }
    }
}
