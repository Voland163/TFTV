using Base.Core;
using Base.UI;
using Base.UI.MessageBox;
using PhoenixPoint.Modding;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using TFTV.Renderforge;
using TFTV.TFTVTacticalTempo;

namespace TFTV.TFTVUI.Common
{
    /// <summary>One setting shown in the TFTV options tab.</summary>
    internal abstract class TFTVOption
    {
        internal string LabelKey;
        internal string LabelFallback;
        internal string DescriptionKey;
        internal string DescriptionFallback;

        internal string Label => TFTVOptionsText.Get(LabelKey, LabelFallback);
        internal string Description => TFTVOptionsText.Get(DescriptionKey, DescriptionFallback);

        internal abstract bool IsDefault { get; }
        internal abstract void ResetToDefault();

        /// <summary>The current value as shown in the changed-settings list, with the default.</summary>
        internal abstract string ChangeText();
    }

    /// <summary>A section title on the ALL page; not a setting.</summary>
    internal sealed class TFTVHeaderOption : TFTVOption
    {
        internal override bool IsDefault => true;
        internal override void ResetToDefault() { }
        internal override string ChangeText() => "";
    }

    internal sealed class TFTVBoolOption : TFTVOption
    {
        internal Func<bool> Get;
        internal Action<bool> Set;
        internal bool Default;

        internal override bool IsDefault => Get() == Default;

        internal override void ResetToDefault()
        {
            if (!IsDefault)
            {
                Set(Default);
            }
        }

        internal override string ChangeText() => OnOff(Get()) + "  (default " + OnOff(Default) + ")";

        private static string OnOff(bool value) => value ? TFTVOptionsText.Get("TFTV_OPTIONS_ON", "ON") : TFTVOptionsText.Get("TFTV_OPTIONS_OFF", "OFF");
    }

    /// <summary>A number picked from a fixed list of values with an arrow picker.</summary>
    internal sealed class TFTVChoiceOption : TFTVOption
    {
        internal float[] Values;
        internal string Unit;
        internal Func<float> Get;
        internal Action<float> Set;
        internal float Default;

        internal override bool IsDefault => Math.Abs(Get() - Default) < 0.001f;

        internal override void ResetToDefault()
        {
            if (!IsDefault)
            {
                Set(Default);
            }
        }

        internal override string ChangeText() => Format(Get()) + "  (default " + Format(Default) + ")";

        /// <summary>The listed values, plus the current one if it was set to something off the list.</summary>
        internal float[] ValuesWithCurrent()
        {
            float current = Get();
            foreach (float v in Values)
            {
                if (Math.Abs(v - current) < 0.001f)
                {
                    return Values;
                }
            }

            List<float> list = new List<float>(Values) { current };
            list.Sort();
            return list.ToArray();
        }

        internal string Format(float value)
        {
            return value.ToString("0.##", CultureInfo.InvariantCulture) + Unit;
        }
    }

    internal sealed class TFTVOptionsPage
    {
        internal string TitleKey;
        internal string TitleFallback;
        internal readonly List<TFTVOption> Options = new List<TFTVOption>();

        internal string Title => TFTVOptionsText.Get(TitleKey, TitleFallback);
    }

    internal static class TFTVOptionsText
    {
        /// <summary>The localized text, or the fallback when the key has no entry.</summary>
        internal static string Get(string key, string fallback)
        {
            if (string.IsNullOrEmpty(key))
            {
                return fallback ?? "";
            }

            try
            {
                string text = new LocalizedTextBind(key).Localize();
                if (!string.IsNullOrEmpty(text) && text != key && !text.StartsWith("<!-MISSING KEY"))
                {
                    return text;
                }
            }
            catch
            {
            }

            return fallback ?? key;
        }
    }

    /// <summary>
    /// What the TFTV options tab shows: TFTV's settings that can change during a campaign, and Tactical Tempo's.
    /// Settings fixed for a campaign (new game options, tactical difficulty, tactical saves) stay on the new game
    /// screen.
    /// </summary>
    internal static class TFTVOptionsTabRows
    {
        private static readonly HashSet<string> CheatFields = new HashSet<string>
        {
            "AllowFullAugmentations", "MercsCanBeAugmented", "DeadDropAllLoot", "UnLimitedDeployment", "DeliriumCappedAt4",
            "VehicleAndMutogSize1", "MultipleVehiclesInAircraftAllowed", "EasyAirCombat", "BehemothSubmergesForever"
        };

        /// <summary>Settings that change defs: they are re-applied as soon as they change.</summary>
        private static readonly HashSet<string> DefFields = new HashSet<string>
        {
            "Trading", "LimitedRaiding", "HandGrenadeScatter", "EquipBeforeAmbush"
        };

        private static TFTVConfig _defaultConfig;
        private static readonly TacticalTempoSettings DefaultTempo = new TacticalTempoSettings();
        private static readonly RenderforgeSettings DefaultPicture = new RenderforgeSettings();

        /// <summary>A fresh TFTVConfig holds the field initialisers, which are the defaults.</summary>
        private static TFTVConfig DefaultConfig => _defaultConfig ?? (_defaultConfig = new TFTVConfig());

        internal static List<TFTVOptionsPage> BuildPages()
        {
            bool rework = TFTVAircraftReworkMain.AircraftReworkOn;
            List<TFTVOptionsPage> pages = new List<TFTVOptionsPage>();

            TFTVOptionsPage tactical = Page(pages, "TFTV_OPTIONS_PAGE_TACTICAL", "TACTICAL");
            Config(tactical, "NoDropReinforcements");
            Config(tactical, "Flinching");
            Config(tactical, "HandGrenadeScatter");
            Config(tactical, "EquipBeforeAmbush");
            Config(tactical, "TFTVSuppression");
            Config(tactical, "PlayerDeploymentPhase");
            Config(tactical, "DeactivateTacticalAutoStandby");

            TFTVOptionsPage campaign = Page(pages, "TFTV_OPTIONS_PAGE_CAMPAIGN", "CAMPAIGN");
            Config(campaign, "Trading");
            Config(campaign, "LimitedRaiding");
            Config(campaign, "HavenSOS");
            Config(campaign, "LearnFirstSkill");
            if (!rework)
            {
                // The FAR-M module this governs only exists without the rework.
                Config(campaign, "StaminaRecuperation");
            }
            Config(campaign, "MoreMistVO");
            Config(campaign, "LimitedDeploymentVO");

            TFTVOptionsPage interfacePage = Page(pages, "TFTV_OPTIONS_PAGE_INTERFACE", "INTERFACE");
            Config(interfacePage, "SkipMovies");
            Config(interfacePage, "NoBarks");
            Config(interfacePage, "ShowAmbushExfil");
            Config(interfacePage, "ShowMeleeThreatMarkers");
            Config(interfacePage, "CustomPortraits");
            Tempo(interfacePage, "HitShapesWhileHeld", "HIT SHAPES: HOLD THE KEY",
                "While aiming, holding the key shows both enemies you have no line of fire to (red) and where a shot can land on the target (blue); they disappear when you let go. Off: the first press shows the enemies in red, the second also shows where a shot can land, the third hides both. The key can be changed in the controls.");
            if (rework)
            {
                Config(interfacePage, "ShowBaseReworkHints");
            }
            else
            {
                // The rework removes Festering Skies and with it the air combat tutorial.
                Config(interfacePage, "SkipFSTutorial");
            }

            TFTVOptionsPage tempo = Page(pages, "TFTV_OPTIONS_PAGE_TEMPO", "TACTICAL TEMPO");
            Tempo(tempo, "SimultaneousMoves", "SIMULTANEOUS MOVES",
                "Move orders no longer lock the screen: you can select and move other soldiers while one is still walking. Shots, abilities, the inventory, saving and the options menu still wait until everyone has arrived.");
            Tempo(tempo, "AISimultaneousMoves", "SIMULTANEOUS AI MOVES",
                "Enemy and allied AI units start their plain moves without waiting for the previous unit to arrive. Shots and abilities still wait until every walking unit has arrived.");
            Tempo(tempo, "FreezeIdleWhileAiming", "FREEZE IDLES WHILE AIMING",
                "When you pick an attack, every other unit snaps to the start of its idle animation and holds still until you fire or cancel, so you can't wait for an enemy to sway into a better pose for the shot.");
            Tempo(tempo, "LetHurtReactionsFinish", "LET HURT REACTIONS FINISH",
                "With idles frozen while aiming: a unit that was just hit plays its hurt animation out before it freezes, and you can't fire the next attack until every hurt animation has finished.");
            TempoChoice(tempo, "ActionCamPerTurn", "ACTION CAM: SHOTS PER TURN",
                "Most action cam shots (moves and bullets together) in one side's turn. Key moments get them first: a dash or a move of 12 m or more; a bullet that hits a badly hurt target, the last enemy, a big target, or from 20 m or more. 0 = no limit.", "", 0, 1, 2, 3, 5);
            TempoChoice(tempo, "ActionCamCooldownSeconds", "ACTION CAM: PAUSE BETWEEN SHOTS",
                "Seconds after one action cam shot before another may play.", " s", 0, 10, 20, 30, 60);
            Tempo(tempo, "MoveCam", "ACTION CAM: FOLLOW MOVES",
                "Shows the start of a soldier's move from a three-quarter view behind them, for a few seconds. While it plays, the screen waits for the move as in the unmodded game.");
            TempoChoice(tempo, "MoveCamChancePercent", "ACTION CAM: ORDINARY MOVE CHANCE",
                "Chance that a move that isn't a key moment (a dash or a move of 12 m or more) is shown with the follow camera.", "%", 0, 5, 10, 20, 35, 50, 100);
            TempoChoice(tempo, "MoveCamMinDistance", "ACTION CAM: SHORTEST MOVE",
                "Moves shorter than this, in a straight line, never get the follow camera.", " m", 3, 4, 6, 8, 10, 15);
            Tempo(tempo, "BulletCam", "ACTION CAM: FOLLOW BULLETS",
                "Follows one bullet of your soldier's shot from over their shoulder to the target, slowing down as it arrives, when it will hit or land close.");
            TempoChoice(tempo, "BulletCamChancePercent", "ACTION CAM: ORDINARY SHOT CHANCE",
                "Chance that a shot that isn't a key moment is followed. Key shots hit a badly hurt target, the last enemy, a big target, or fly 20 m or more.", "%", 0, 5, 10, 20, 30, 50, 100);
            TempoChoice(tempo, "BulletCamNearMissRadius", "ACTION CAM: NEAR MISS RADIUS",
                "How close a bullet must pass the target, or the cover hit next to it, to be worth following.", " m", 0.5f, 1, 1.5f, 2, 3);
            TempoChoice(tempo, "BulletCamFlightSeconds", "ACTION CAM: BULLET FLIGHT TIME",
                "How long the followed bullet's flight lasts on screen. Slow motion is set to match.", " s", 0.6f, 0.9f, 1.2f, 1.5f, 2, 3);
            Tempo(tempo, "BulletCamEnemyShots", "ACTION CAM: ENEMY SHOTS TOO",
                "Also lets the bullet camera follow shots fired by enemies on their turn.");
            Tempo(tempo, "HideHudDuringActionCam", "ACTION CAM: HIDE INTERFACE",
                "Hides the interface while an action cam shot plays.");
            Tempo(tempo, "DebugLog", "TACTICAL TEMPO: DEBUG LOG",
                "Writes extra lines to the log for every simultaneous move, frozen idle and action cam decision.");

            AddPicturePage(pages);

            TFTVOptionsPage cheats = Page(pages, "TFTV_OPTIONS_PAGE_CHEATS", "CHEATS");
            Config(cheats, "DeadDropAllLoot");
            Config(cheats, "UnLimitedDeployment");
            Config(cheats, "DeliriumCappedAt4");
            Config(cheats, "AllowFullAugmentations");
            Config(cheats, "MercsCanBeAugmented");
            Config(cheats, "VehicleAndMutogSize1");
            Config(cheats, "MultipleVehiclesInAircraftAllowed");
            if (!rework)
            {
                // Both only affect air combat, which the rework removes.
                Config(cheats, "EasyAirCombat");
                Config(cheats, "BehemothSubmergesForever");
            }

            return pages;
        }

        /// <summary>Every setting of the other pages, under a title per page. The option objects are shared.</summary>
        internal static TFTVOptionsPage BuildAllPage(List<TFTVOptionsPage> pages)
        {
            TFTVOptionsPage all = new TFTVOptionsPage { TitleKey = "TFTV_OPTIONS_PAGE_ALL", TitleFallback = "ALL" };
            foreach (TFTVOptionsPage page in pages)
            {
                all.Options.Add(new TFTVHeaderOption { LabelKey = page.TitleKey, LabelFallback = page.TitleFallback });
                all.Options.AddRange(page.Options);
            }

            return all;
        }

        private static TFTVOptionsPage Page(List<TFTVOptionsPage> pages, string key, string fallback)
        {
            TFTVOptionsPage page = new TFTVOptionsPage { TitleKey = key, TitleFallback = fallback };
            pages.Add(page);
            return page;
        }

        /// <summary>A bool field of TFTVConfig, labelled with the keys the title screen's mod settings use.</summary>
        private static void Config(TFTVOptionsPage page, string fieldName)
        {
            FieldInfo field = typeof(TFTVConfig).GetField(fieldName, BindingFlags.Public | BindingFlags.Instance);
            if (field == null || field.FieldType != typeof(bool))
            {
                TFTVLogger.Always($"[TFTV options tab] no bool config field {fieldName}; row left out");
                return;
            }

            page.Options.Add(new TFTVBoolOption
            {
                LabelKey = "KEY_" + fieldName,
                LabelFallback = fieldName,
                DescriptionKey = "KEY_" + fieldName + "_DESCRIPTION",
                DescriptionFallback = "",
                Get = () => (bool)field.GetValue(TFTVMain.Main.Config),
                Set = value => SetConfigField(field, value),
                Default = (bool)field.GetValue(DefaultConfig)
            });
        }

        private static void SetConfigField(FieldInfo field, bool value)
        {
            TFTVConfig config = TFTVMain.Main.Config;
            if ((bool)field.GetValue(config) == value)
            {
                return;
            }

            field.SetValue(config, value);
            TFTVLogger.Always($"[TFTV options tab] {field.Name} set to {value}");
            SaveConfig();

            if (DefFields.Contains(field.Name))
            {
                ApplyDefChanges();
            }

            if (field.Name == nameof(TFTVConfig.Flinching))
            {
                // Otherwise only applied at tactical start.
                TFTVDrills.DrillsHarmony.BulletHell.FlinchingSuppression.ApplyConfig(
                    GameUtl.CurrentLevel()?.GetComponent<PhoenixPoint.Tactical.Levels.TacticalLevelController>());
            }

            if (value && CheatFields.Contains(field.Name))
            {
                GameUtl.GetMessageBox().ShowSimplePrompt(TFTVCommonMethods.ConvertKeyToString("TFTV_CHEAT_OPTIONS_WARNING"),
                    MessageBoxIcon.Warning, MessageBoxButtons.OK, null);
            }
        }

        internal static void SaveConfig()
        {
            try
            {
                ModManager modManager = TFTVMain.Main.GetGame().ModManager;
                modManager.OnConfigChanged(TFTVMain.Main.Instance.Entry);
                modManager.SaveModConfig();
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>The def-backed settings are idempotent: each applies or reverts its def changes to match the config.</summary>
        private static void ApplyDefChanges()
        {
            try
            {
                TFTVDefsWithConfigDependency.TradeAndRaiding.ImplementTradeAndRaidingConfig();
                TFTVDefsWithConfigDependency.HandGrenadeScatter.ImplementHandGrenadeScatterConfig();
                TFTVDefsWithConfigDependency.EquipBeforeAmbush.ImplementEquipBeforeAmbush();
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>The Renderforge parts TFTV carries. With the Renderforge mod itself enabled they are off, and so is their page.</summary>
        private static void AddPicturePage(List<TFTVOptionsPage> pages)
        {
            if (!RenderforgeHost.Running)
            {
                return;
            }

            TFTVOptionsPage picture = Page(pages, "TFTV_OPTIONS_PAGE_PICTURE", "PERFORMANCE");
            Picture(picture, "PerformanceFixes", "PERFORMANCE FIXES",
                "Faster versions of many of the game's own calculations: loading, enemy turns, the Geoscape, the interface and drawing. They change nothing in how the game plays. From the Renderforge mod by Morgott.",
                () => RenderforgeSettings.Current.PerformanceFixes, v => RenderforgeSettings.Current.PerformanceFixes = v, DefaultPicture.PerformanceFixes);
            PictureChoice(picture, "FrameRateLimit", "FRAME RATE LIMIT",
                "Most frames drawn per second. The game's own limit is 60. 0 = no limit, which makes the graphics card work as hard as it can. With VSync on, the monitor decides and this does nothing.", " FPS",
                () => RenderforgeSettings.Current.FrameRateLimit, v => RenderforgeSettings.Current.FrameRateLimit = (int)Math.Round(v), DefaultPicture.FrameRateLimit, 0, 30, 60, 75, 90, 120, 144, 165, 240);
            Picture(picture, "ShowFrameRate", "SHOW THE FRAME RATE",
                "Shows the frames per second and the time per frame at the top of the screen.",
                () => RenderforgeSettings.Current.ShowFrameRate, v => RenderforgeSettings.Current.ShowFrameRate = v, DefaultPicture.ShowFrameRate);
            Picture(picture, "PixelPerfectUi", "SHARPER INTERFACE",
                "Lines the interface up with the screen's pixels and uses its pictures at full size: sharper text, and no thin lines at the edges of icons. Moving panels may move in steps of one pixel.",
                () => RenderforgeSettings.Current.PixelPerfectUi, v => RenderforgeSettings.Current.PixelPerfectUi = v, DefaultPicture.PixelPerfectUi);
            Picture(picture, "Vignette", "DARK SCREEN EDGES",
                "The game darkens the edges of the screen in missions. Off: no darkening.",
                () => RenderforgeSettings.Current.Vignette == VignetteMode.Vanilla, v => RenderforgeSettings.Current.Vignette = v ? VignetteMode.Vanilla : VignetteMode.Off, true);
            Picture(picture, "ShadowResolution", "SHARPER SHADOWS",
                "Draws shadows in more detail than the game's highest graphics setting. Costs graphics card time.",
                () => RenderforgeSettings.Current.ShadowResolution == ShadowResolutionMode.VeryHigh, v => RenderforgeSettings.Current.ShadowResolution = v ? ShadowResolutionMode.VeryHigh : ShadowResolutionMode.Vanilla, false);
            Picture(picture, "ShadowCascades", "SIMPLER SHADOWS",
                "Draws the sun's shadows in two steps of detail instead of four: more frames per second at high resolutions, coarser shadows at a distance.",
                () => RenderforgeSettings.Current.ShadowCascades == ShadowCascadesMode.Two, v => RenderforgeSettings.Current.ShadowCascades = v ? ShadowCascadesMode.Two : ShadowCascadesMode.Vanilla, false);
            Picture(picture, "BloomFastMode", "SIMPLER GLOW",
                "A cheaper glow around bright things: more frames per second at high resolutions, a slightly wider glow.",
                () => RenderforgeSettings.Current.BloomFastMode, v => RenderforgeSettings.Current.BloomFastMode = v, DefaultPicture.BloomFastMode);
            Picture(picture, "Anisotropic", "SHARPER GROUND TEXTURES",
                "Keeps the ground and other surfaces seen at a shallow angle sharp (16x anisotropic filtering).",
                () => RenderforgeSettings.Current.Anisotropic == AnisotropicMode.Force16, v => RenderforgeSettings.Current.Anisotropic = v ? AnisotropicMode.Force16 : AnisotropicMode.Vanilla, false);
            PictureChoice(picture, "LodBias", "DETAIL AT A DISTANCE",
                "How far away things keep their detailed models. 0 = what the graphics setting gives; higher numbers keep the detail for longer and cost graphics card time.", "",
                () => RenderforgeSettings.Current.LodBias, v => RenderforgeSettings.Current.LodBias = v, DefaultPicture.LodBias, 0, 1, 1.5f, 2, 3, 4);
        }

        private static void Picture(TFTVOptionsPage page, string name, string label, string description, Func<bool> get, Action<bool> set, bool standard)
        {
            page.Options.Add(new TFTVBoolOption
            {
                LabelKey = "KEY_RF_" + name,
                LabelFallback = label,
                DescriptionKey = "KEY_RF_" + name + "_DESCRIPTION",
                DescriptionFallback = description,
                Get = get,
                Default = standard,
                Set = value =>
                {
                    set(value);
                    RenderforgeHost.SettingsChanged();
                    TFTVLogger.Always($"[TFTV options tab] performance page: {name} set to {value}");
                }
            });
        }

        private static void PictureChoice(TFTVOptionsPage page, string name, string label, string description, string unit, Func<float> get, Action<float> set, float standard, params float[] values)
        {
            page.Options.Add(new TFTVChoiceOption
            {
                LabelKey = "KEY_RF_" + name,
                LabelFallback = label,
                DescriptionKey = "KEY_RF_" + name + "_DESCRIPTION",
                DescriptionFallback = description,
                Unit = unit,
                Values = values,
                Get = get,
                Default = standard,
                Set = value =>
                {
                    set(value);
                    RenderforgeHost.SettingsChanged();
                    TFTVLogger.Always($"[TFTV options tab] performance page: {name} set to {value}");
                }
            });
        }

        private static void Tempo(TFTVOptionsPage page, string fieldName, string label, string description)
        {
            FieldInfo field = typeof(TacticalTempoSettings).GetField(fieldName);
            page.Options.Add(new TFTVBoolOption
            {
                LabelKey = "KEY_TT_" + fieldName,
                LabelFallback = label,
                DescriptionKey = "KEY_TT_" + fieldName + "_DESCRIPTION",
                DescriptionFallback = description,
                Get = () => (bool)field.GetValue(TacticalTempoSettings.Current),
                Default = (bool)field.GetValue(DefaultTempo),
                Set = value =>
                {
                    field.SetValue(TacticalTempoSettings.Current, value);
                    TacticalTempoSettings.Save();
                    TFTVLogger.Always($"[TFTV options tab] Tactical Tempo {fieldName} set to {value}");
                }
            });
        }

        private static void TempoChoice(TFTVOptionsPage page, string fieldName, string label, string description, string unit, params float[] values)
        {
            FieldInfo field = typeof(TacticalTempoSettings).GetField(fieldName);
            bool isInt = field.FieldType == typeof(int);
            page.Options.Add(new TFTVChoiceOption
            {
                LabelKey = "KEY_TT_" + fieldName,
                LabelFallback = label,
                DescriptionKey = "KEY_TT_" + fieldName + "_DESCRIPTION",
                DescriptionFallback = description,
                Unit = unit,
                Values = values,
                Get = () => Convert.ToSingle(field.GetValue(TacticalTempoSettings.Current)),
                Default = Convert.ToSingle(field.GetValue(DefaultTempo)),
                Set = value =>
                {
                    field.SetValue(TacticalTempoSettings.Current, isInt ? (object)(int)Math.Round(value) : value);
                    TacticalTempoSettings.Save();
                    TFTVLogger.Always($"[TFTV options tab] Tactical Tempo {fieldName} set to {value}");
                }
            });
        }
    }
}
