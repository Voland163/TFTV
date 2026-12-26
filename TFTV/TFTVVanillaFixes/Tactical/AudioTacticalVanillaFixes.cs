using Base.Audio;
using Base.Core;
using Base.Levels;
using HarmonyLib;
using PhoenixPoint.Tactical.Levels;
using System;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// The Ancient tracks (Wwise switch MusicPlaylist = ProtocivPlaylist, picked by the game from the same
    /// MissionTypeAncientSite tags checked here) are too loud next to the rest of the tactical music.
    ///
    /// Only the value sent to Wwise is lowered. AudioManager's own music level stays exactly what the player chose,
    /// because that is what the options slider shows and what the game saves to the options every time the pause
    /// menu closes. Nothing has to be remembered or put back: the level sent is always worked out from the player's.
    /// </summary>
    internal static class AudioTacticalVanillaFixes
    {
        // The music volume curve in Wwise is a plain gain, so 0.25 is about 12 dB quieter.
        private const float AncientMapMusicFactor = 0.25f;

        // The Ancient level whose music is being held down, or null.
        private static Level _reducedForLevel = null;

        private static bool MusicReduced => !ReferenceEquals(_reducedForLevel, null);

        /// <summary>
        /// Called from TFTVMain for every state change of every level, before the game's own listeners.
        /// </summary>
        internal static void OnLevelStateChanged(Level level, Level.State state)
        {
            try
            {
                Level reduceFor;

                if (state == Level.State.Playing)
                {
                    // The mission is set while the level loads, and the music starts after it begins playing.
                    reduceFor = IsAncientMap(level) ? level : null;
                }
                else if ((state == Level.State.NotLoaded || state == Level.State.Uninitialized) && ReferenceEquals(level, _reducedForLevel))
                {
                    reduceFor = null;
                }
                else
                {
                    // A level that ends goes through Loaded and Unloading first. The music is only told to stop in
                    // Unloading, so lifting the reduction earlier would let its last seconds play at full volume.
                    return;
                }

                bool wasReduced = MusicReduced;
                _reducedForLevel = reduceFor;

                if (wasReduced == MusicReduced)
                {
                    return;
                }

                AudioManager audioManager = GameUtl.GameComponent<AudioManager>();

                if (audioManager == null)
                {
                    return;
                }

                SendMusicLevel(audioManager);

                float playerLevel = audioManager.GetAudioLevel(MixerKey.Music);

                TFTVLogger.Always(MusicReduced
                    ? $"[AncientMusic] reduced: player's level {playerLevel}, playing at {playerLevel * AncientMapMusicFactor}"
                    : $"[AncientMusic] reduction removed: playing at the player's level {playerLevel}");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static bool IsAncientMap(Level level)
        {
            TacticalLevelController controller = level != null ? level.GetComponent<TacticalLevelController>() : null;

            return controller != null && controller.TacMission != null && TFTVAncients.CheckIfAncientMap(controller);
        }

        private static void SendMusicLevel(AudioManager audioManager)
        {
            float playerLevel = audioManager.GetAudioLevel(MixerKey.Music);

            audioManager.MusicVolumeRTPC?.SetGlobalValue(MusicReduced ? playerLevel * AncientMapMusicFactor : playerLevel);
        }

        // SetAudioLevel and InitAudioLevels are the only places where the game sends the music level to Wwise.
        [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.SetAudioLevel), new Type[] { typeof(MixerKey), typeof(float) })]
        public static class AudioManager_SetAudioLevel_AncientMusic_patch
        {
            public static void Postfix(AudioManager __instance, MixerKey mixer)
            {
                try
                {
                    if (MusicReduced && mixer == MixerKey.Music)
                    {
                        SendMusicLevel(__instance);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.InitAudioLevels))]
        public static class AudioManager_InitAudioLevels_AncientMusic_patch
        {
            public static void Postfix(AudioManager __instance)
            {
                try
                {
                    if (MusicReduced)
                    {
                        SendMusicLevel(__instance);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
