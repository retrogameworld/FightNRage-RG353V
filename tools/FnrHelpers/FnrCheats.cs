// Fight'N Rage RG353V: a "Cheats" page (god mode, unlock everything, ...), opened from the pause menu and from
// Settings. Uses the game's own menu class (GameCascadeMenu), so it looks and reads like the other menus.
// FNR_GOD=1 starts with god mode on (scripted tests, so the player never dies).
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BeatEmUpGame;
using BeatEmUpGame.Data;
using BeatEmUpGame.GameUI;
using SebaGames.Services;

namespace FnrHelpers
{
    public static class FnrCheats
    {
        public static bool God = Environment.GetEnvironmentVariable("FNR_GOD") == "1";
        static bool godWas;

        static readonly Dictionary<string, string> Texts = new Dictionary<string, string>
        {
            { "FNR_CHEATS", "Cheats" }, { "TIP_FOR_FNR_CHEATS", "God mode, unlock everything and more." },
            { "FNR_GOD", "God Mode" }, { "TIP_FOR_FNR_GOD", "The players take no damage." },
            { "FNR_HUD", "Show HUD" }, { "TIP_FOR_FNR_HUD", "Hide the life bars and score." },
            { "FNR_UNLOCK_ALL", "Unlock Everything" }, { "TIP_FOR_FNR_UNLOCK_ALL", "Every mode, character, costume, stage, ending and extra. Off: back to what you have earned." },
            { "FNR_COINS", "Add 1000 Coins" }, { "TIP_FOR_FNR_COINS", "Coins for the shop." },
            { "FNR_ON", "On" }, { "FNR_OFF", "Off" }, { "FNR_DONE_UNLOCK", "Everything is unlocked." },
            { "FNR_RESET", "Reset Progress" }, { "TIP_FOR_FNR_RESET", "Start over: coins, unlocks, costumes, belts, records and endings back to a new game. Controls, display and sound stay." },
            { "FNR_RESET_MSG", "All progress goes back to a new game. A copy of the old save is kept." },
        };
        static bool textsAdded;

        // The game's text table throws on unknown keys: add ours to every language (English text) once.
        static void AddTexts()
        {
            if (textsAdded) return;
            textsAdded = true;
            var tm = LocalizableTextManager.Inst;
            var f = typeof(LocalizableTextManager).GetField("mTextByLanguage", BindingFlags.NonPublic | BindingFlags.Instance);
            var all = f?.GetValue(tm) as Dictionary<string, Dictionary<string, string>>;
            if (all == null) return;
            foreach (var lang in all.Values) foreach (var kv in Texts) lang[kv.Key] = kv.Value;
        }

        // patcher: PauseMenu and SettingsMenu InitializeComponent call this after their first entries. Settings also gets
        // "Unlock Everything" itself (an option in Settings that opens every "? ? ?", hidden character, etc.).
        public static void AddEntry(GameCascadeMenu menu)
        {
            AddTexts();
            menu.AddOption("FNR_CHEATS", () => menu.Container.Push(new FnrCheatsMenu()));
            if (menu.GetType().Name == "SettingsMenu") { AddUnlockSelector(menu); menu.AddOptionNotSurely("FNR_RESET", () => { ResetProgress(); menu.CloseAndPop(); }, "FNR_RESET_MSG"); }   // Settings closes after a reset: its Unlock switch would still show the old value
        }

        // Unlock Everything = the game's own all-content switch (Program.ENABLED_ALL_CONTENT: every lock in SaveData and
        // the menus asks it first). The save itself is not changed, so Off brings back exactly what was earned. Kept
        // on across launches by a file next to the save (savedata/fnr_unlock_all).
        static string Marker => Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ?? AppDomain.CurrentDomain.BaseDirectory, "fnr_unlock_all");
        public static bool Unlocked => Program.ENABLED_ALL_CONTENT;
        public static void SetUnlocked(bool on)
        {
            Program.ENABLED_ALL_CONTENT = on;
            try { if (on) File.WriteAllText(Marker, "Unlock Everything (Fight'N Rage RG353V port): delete this file or turn it Off in Settings.\n"); else if (File.Exists(Marker)) File.Delete(Marker); }
            catch (Exception e) { Console.WriteLine("FNR unlock-all: " + e.Message); }
            Console.WriteLine("FNR unlock-all: " + (on ? "on" : "off"));
        }
        // FnrTest.State, first screen (after Program's own settings, which switch it off in the Steam build)
        public static void ApplySaved()
        {
            try { if (File.Exists(Marker)) { Program.ENABLED_ALL_CONTENT = true; Console.WriteLine("FNR unlock-all: on (saved)"); } }
            catch (Exception) { }
        }
        internal static void AddUnlockSelector(GameCascadeMenu menu)
        {
            menu.AddSelector("FNR_UNLOCK_ALL", Unlocked ? "FNR_ON" : "FNR_OFF", new[] { "FNR_OFF", "FNR_ON" }, v => SetUnlocked(v == "FNR_ON"));
        }

        // Reset Progress ("a way in settings to reset game to defaults in case we unlock everything"): the game's own
        // SaveData.Reset (a new game) with the player's settings put back through the game's setters (controls, display
        // effects, volumes, language, difficulty, speed, HUD), Unlock Everything off, then the game's save call (event 4).
        // The save file is copied first (savedata/.../data.sav.before-reset-<time>).
        public static void ResetProgress()
        {
            var sd = SaveData.Inst; if (sd == null) return;
            try
            {
                string save = Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ?? ".", "AppData/LocalLow/sebagamesdev/fightnrage/savedata/data.sav");
                if (File.Exists(save)) File.Copy(save, save + ".before-reset-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true);
            }
            catch (Exception e) { Console.WriteLine("FNR reset: backup failed: " + e.Message); }
            var input = new List<KeyValuePair<string, InputConfigComponent.Data>>(sd.InputData);
            string lang = sd.CurrentLang; var fh = sd.CurrentFriendlyHitMode; bool disc = sd.ReadDisclaimer;
            var diff = sd.CurrentDifficulty; var speed = sd.CurrentSpeed; var xhud = sd.CurrentExtraHudMode;
            string vm = sd.CurrentVideoMode, ve = sd.CurrentVideoEffect, sl = sd.CurrentScanlinesMode, hdr = sd.CurrentHDRMode, col = sd.CurrentColorMode, br = sd.CurrentBrightnessMode;
            int dcu = sd.CurrentDisplayCurve, dsc = sd.CurrentDisplayScanlines, dco = sd.CurrentDisplayContrast, dbr = sd.CurrentDisplayBrightness, dcl = sd.CurrentDisplayColor, hv = sd.CurrentHDRValue, mv = sd.CurrentMasterVolume;
            string sfx = sd.CurrentSfxVolume, bgm = sd.CurrentBgmVolume, voice = sd.CurrentVoiceVolume;
            SetUnlocked(false);
            sd.Reset();
            sd.InputData.Clear(); foreach (var kv in input) sd.InputData[kv.Key] = kv.Value;
            sd.CurrentLang = lang; sd.CurrentFriendlyHitMode = fh; sd.ReadDisclaimer = disc; sd.CurrentVideoMode = vm;
            sd.SetDifficulty(diff); sd.SetSpeed(speed); sd.SetExtraHud(xhud);
            sd.SetVideoEffect(ve); sd.SetScanlinesMode(sl); sd.SetHDRMode(hdr); sd.SetColorMode(col); sd.SetBrightnessMode(br);
            sd.SetDisplayCurve(dcu); sd.SetDisplayScanlines(dsc); sd.SetDisplayContrast(dco); sd.SetDisplayBrightness(dbr); sd.SetDisplayColor(dcl);
            sd.CurrentHDRValue = hv;
            sd.SetMasterVolume(mv); sd.SetSfxVolume(sfx); sd.SetBgmVolume(bgm); sd.SetVoiceVolume(voice);
            SebaGames.Framework.App.Inst.CallEvent(4);
            Console.WriteLine("FNR reset: progress reset, settings kept, saved (coins " + sd.Coins + ")");
        }

        // patcher: once per frame (FnrBatch.EndFrame). The game also switches this off after its cutscenes.
        public static void Tick()
        {
            if (!God && !godWas) return;
            try
            {   // the game's globals exist only once its data is loaded (crash 2026-12-16 with FNR_GOD=1 at start-up)
                if (God) Globals.SetGlobalBool("invincible_players", true);
                else Globals.SetGlobalBool("invincible_players", false);
                godWas = God;
            }
            catch (Exception) { }
        }

    }

    public class FnrCheatsMenu : GameCascadeMenu
    {
        protected override void InitializeComponent()
        {
            AddHeader("FNR_CHEATS");
            AddSelector("FNR_GOD", FnrCheats.God ? "FNR_ON" : "FNR_OFF", new[] { "FNR_OFF", "FNR_ON" }, v => FnrCheats.God = v == "FNR_ON");
            bool hud = Globals.GetGlobalBool("hud_visible", true);
            AddSelector("FNR_HUD", hud ? "FNR_ON" : "FNR_OFF", new[] { "FNR_OFF", "FNR_ON" }, v => Globals.SetGlobalBool("hud_visible", v == "FNR_ON"));
            FnrCheats.AddUnlockSelector(this);
            AddOption("FNR_COINS", () => { if (SaveData.Inst != null) SaveData.Inst.AddCoins(1000); });
            AddDoneButton();
            SetLastAsCancelComponent();   // B goes back (as the game's own menus)
            AutoCenter();
        }
    }
}
