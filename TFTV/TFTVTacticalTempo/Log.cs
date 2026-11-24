using System;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>Tactical Tempo lines go to TFTV.log and to Player.log, tagged [TacticalTempo].</summary>
    internal static class Log
    {
        private const string Tag = "[TacticalTempo] ";

        internal static bool DebugEnabled => TacticalTempoMain.Settings?.DebugLog == true;

        internal static void Info(string message)
        {
            TFTVLogger.Always(Tag + message);
            UnityEngine.Debug.Log(Tag + message);
        }

        internal static void Debug(string message)
        {
            if (DebugEnabled)
            {
                Info(message);
            }
        }

        internal static void Error(string message, Exception e)
        {
            TFTVLogger.Always(Tag + message);
            TFTVLogger.Error(e);
            UnityEngine.Debug.LogError(Tag + message + ": " + e);
        }
    }
}
