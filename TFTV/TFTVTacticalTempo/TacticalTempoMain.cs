using Base.Levels;
using System;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// Tactical Tempo: simultaneous moves (player and AI), the action cam (move and bullet shots), idles frozen
    /// while aiming and hurt reactions allowed to finish. Its Harmony patches are picked up by TFTV's PatchAll;
    /// TFTVMain forwards the mod lifecycle calls here.
    /// </summary>
    internal static class TacticalTempoMain
    {
        internal static TacticalTempoSettings Settings => TacticalTempoSettings.Current;

        internal static void OnModEnabled()
        {
            try
            {
                ActionCam.Hook();
                TacticalTempoSettings s = Settings;
                Log.Info("enabled: simultaneous moves " + s.SimultaneousMoves + ", AI " + s.AISimultaneousMoves
                    + ", freeze idles " + s.FreezeIdleWhileAiming + ", move cam " + s.MoveCam + ", bullet cam " + s.BulletCam);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        internal static void OnLevelStart(Level level)
        {
            ResetAll("level start");
        }

        internal static void OnLevelEnd(Level level)
        {
            ResetAll("level end");
        }

        private static void ResetAll(string reason)
        {
            try
            {
                ActionCam.Stop(reason);
                ConcurrentMoves.Reset(reason);
                AIMoves.Reset(reason);
                IdleFreeze.Release(reason);
                HurtReactions.Reset();
                TFTVBashAnimProbe.Clear();
                AIThinkBudget.Reset();
                TFTVAIProfiler.Clear();
                AIRedecideProbe.Clear();
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
