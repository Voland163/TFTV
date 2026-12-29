using UnityEngine;

namespace TFTV.Renderforge
{
    /// <summary>Stands in for Renderforge's mod class, for the Upstream code that asks it for settings and the log. Instance is null
    /// while TFTV's copy is off, as it is in Renderforge while the mod is disabled.</summary>
    internal sealed class RenderforgeMod
    {
        internal static RenderforgeMod Instance { get; set; }

        internal RenderforgeSettings Cfg => RenderforgeSettings.Current;
        internal readonly RenderforgeLog Logger = new RenderforgeLog();
        internal object HarmonyInstance;

        internal static void SaveConfig() => RenderforgeSettings.Save();

        /// <summary>The game pins 60 frames a second in one place (OptionsManager.InitVideoOptions); this runs after it.
        /// With VSync on Unity ignores the number and follows the monitor.</summary>
        internal static void ApplyFrameRate()
        {
            if (Instance == null)
            {
                return;
            }

            int limit = Instance.Cfg.FrameRateLimit;
            Application.targetFrameRate = limit > 0 ? limit : -1;
        }
    }

    internal sealed class RenderforgeLog
    {
        internal void LogInfo(string text) => TFTVLogger.Always("[Renderforge] " + text);
        internal void LogWarning(string text) => TFTVLogger.Always("[Renderforge] warning: " + text);
        internal void LogError(string text) => TFTVLogger.Always("[Renderforge] ERROR: " + text);
    }

    /// <summary>Renderforge's measuring hooks: off (a threshold of 0 means nothing is recorded).</summary>
    internal static class Diagnostics
    {
        internal const float SpikeThresholdMs = 0f;

        internal static void RecordMipSweep(float ms) { }

        internal static void RecordDecalReplace(float ms, bool wasWarmup, string camName = null) { }
    }

    /// <summary>There is no upscaler here, so there is never a camera of its own to skip.</summary>
    internal sealed class DlssDriver
    {
        internal static DlssDriver Instance => null;

        internal Camera PresentCamera => null;
    }
}
