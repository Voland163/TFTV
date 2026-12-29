using Base.Core;
using Base.Platforms;
using Newtonsoft.Json;
using System;
using System.IO;

namespace TFTV.Renderforge
{
    /// <summary>
    /// Settings of the Renderforge parts TFTV carries. The field names used by Upstream code are Renderforge's own. Kept in their own file for
    /// the same reason as Tactical Tempo's: a new TFTVConfig field makes the game ignore every player's saved TFTV settings once.
    /// </summary>
    public class RenderforgeSettings
    {
        private const string FileName = "TFTV_Renderforge.json";

        public bool PerformanceFixes = true;

        /// <summary>Groups of fixes to leave out, as the sum of PerfFixes' bits. Only for finding out which one causes a problem.</summary>
        public int PerformanceFixesLeftOut = 0;

        public bool PixelPerfectUi = true;

        /// <summary>Frames per second; 60 is the game's own value, 0 = no limit.</summary>
        public int FrameRateLimit = GameFrameRate;

        public VignetteMode Vignette = VignetteMode.Vanilla;
        public ShadowResolutionMode ShadowResolution = ShadowResolutionMode.Vanilla;
        public AnisotropicMode Anisotropic = AnisotropicMode.Vanilla;
        public float LodBias = 0f;
        public ShadowCascadesMode ShadowCascades = ShadowCascadesMode.Vanilla;
        public bool BloomFastMode = false;
        public bool ShowFrameRate = false;

        internal const int GameFrameRate = 60;

        /// <summary>TFTV's own SkipMovies option is in charge of the movies.</summary>
        [JsonIgnore]
        internal bool SkipIntroMovies => false;

        private static RenderforgeSettings _current;

        internal static RenderforgeSettings Current => _current ?? (_current = Load());

        private static string FilePath()
        {
            string root = GameUtl.GameComponent<PlatformComponent>().Platform.GetPlatformData().GetFilePathRoot();
            return Path.Combine(root, FileName);
        }

        private static RenderforgeSettings Load()
        {
            try
            {
                string path = FilePath();
                if (File.Exists(path))
                {
                    RenderforgeSettings loaded = JsonConvert.DeserializeObject<RenderforgeSettings>(File.ReadAllText(path));
                    if (loaded != null)
                    {
                        loaded.Normalize();
                        return loaded;
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Always("[Renderforge] could not read the settings file; using defaults");
                TFTVLogger.Error(e);
            }

            return new RenderforgeSettings();
        }

        /// <summary>A file edited by hand can hold anything.</summary>
        private void Normalize()
        {
            if (FrameRateLimit != 0)
            {
                FrameRateLimit = Math.Max(30, Math.Min(500, FrameRateLimit));
            }

            LodBias = LodBias > 0f ? Math.Max(1f, Math.Min(4f, LodBias)) : 0f;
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
