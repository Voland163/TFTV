using Base.Core;
using Base.Platforms;
using Newtonsoft.Json;
using System;
using System.IO;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// Tactical Tempo's settings. They live in their own small file rather than in TFTVConfig: a new TFTVConfig
    /// field changes the saved config's field count, and the game then ignores every player's saved TFTV settings
    /// once. Edited from the TFTV tab of the in-game options.
    /// </summary>
    public class TacticalTempoSettings
    {
        private const string FileName = "TFTV_TacticalTempo.json";

        public bool SimultaneousMoves = true;
        public bool AISimultaneousMoves = true;
        public bool FreezeIdleWhileAiming = true;
        public bool LetHurtReactionsFinish = true;
        public bool MoveCam = true;
        public int MoveCamChancePercent = 10;
        public float MoveCamMinDistance = 6f;
        public bool BulletCam = true;
        public int BulletCamChancePercent = 10;
        public float BulletCamNearMissRadius = 1.5f;
        public float BulletCamFlightSeconds = 1.2f;
        public bool BulletCamEnemyShots = false;

        /// <summary>
        /// Most action cam shots (moves and bullets together) in one side's turn; 0 = no limit. Key moments (a shot that
        /// hits a badly hurt target, the last enemy, a big target or from 20 m or more; a dash or a move of 12 m or
        /// more) get the camera when the limit allows; other moments only by the chance settings.
        /// </summary>
        public int ActionCamPerTurn = 1;

        /// <summary>Real seconds after one action cam shot ends before another may start.</summary>
        public float ActionCamCooldownSeconds = 20f;

        public bool HideHudDuringActionCam = true;
        public bool DebugLog = false;

        /// <summary>
        /// AI thinking time per frame while nothing is moving on screen (stock AISettingsDef value: 10 ms). While AI
        /// walkers walk or the action cam runs, the stock budget is kept so the motion stays smooth. 0 = stock always.
        /// </summary>
        public int AIThinkBudgetMs = 25;

        /// <summary>Logs, per AI decision, where its thinking time went ([AI profile] lines). Diagnostic.</summary>
        public bool AIProfiler = true;

        /// <summary>
        /// The hit shapes key shows them and the enemies behind cover while it is held, instead of stepping through them. Not a Tactical Tempo
        /// setting, but it is kept here for the reason above; its row is on the options tab's INTERFACE page.
        /// </summary>
        public bool HitShapesWhileHeld = false;

        private static TacticalTempoSettings _current;

        internal static TacticalTempoSettings Current => _current ?? (_current = Load());

        private static string FilePath()
        {
            string root = GameUtl.GameComponent<PlatformComponent>().Platform.GetPlatformData().GetFilePathRoot();
            return Path.Combine(root, FileName);
        }

        private static TacticalTempoSettings Load()
        {
            try
            {
                string path = FilePath();
                if (File.Exists(path))
                {
                    TacticalTempoSettings loaded = JsonConvert.DeserializeObject<TacticalTempoSettings>(File.ReadAllText(path));
                    if (loaded != null)
                    {
                        return loaded;
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Always("[TacticalTempo] could not read the settings file; using defaults");
                TFTVLogger.Error(e);
            }

            return new TacticalTempoSettings();
        }

        internal static void Save()
        {
            try
            {
                File.WriteAllText(FilePath(), JsonConvert.SerializeObject(Current, Formatting.Indented));
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
