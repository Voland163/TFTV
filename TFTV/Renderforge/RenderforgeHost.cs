using HarmonyLib;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Modding;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection.Emit;
using TFTV.Renderforge;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TFTV
{
    /// <summary>
    /// Switches on the parts of Morgott's Renderforge that TFTV carries (TFTV/Renderforge/Upstream): the performance fixes, the picture
    /// quality settings, pixel-perfect UI and the frame rate limit. They have a Harmony instance of their own, and are patched after TFTV's
    /// patches: where both replace the same method, TFTV's version answers first.
    ///
    /// When the Renderforge mod itself is enabled all of this stays off. Mods come up one after another, so it can be switched on after TFTV:
    /// then what was patched here is taken out again.
    /// </summary>
    internal static class RenderforgeHost
    {
        private const string ModId = "com.morgott.Renderforge";
        private const string HarmonyId = "TFTV.Renderforge";
        private const string PatchNamespace = "TFTV.Renderforge";

        private static readonly Harmony Patcher = new Harmony(HarmonyId);

        internal static bool Running { get; private set; }

        /// <summary>Patch classes that belong to Renderforge's code: TFTV's own patching leaves them alone.</summary>
        internal static bool Owns(Type type) => type.Namespace == PatchNamespace;

        internal static bool ModEnabled()
        {
            try
            {
                return ModManager.GetInstance()?.Mods?.Any(m => m != null && m.ID == ModId && m.Enabled) ?? false;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }

        internal static void Start()
        {
            try
            {
                if (Running)
                {
                    return;
                }

                if (ModEnabled())
                {
                    TFTVLogger.Always("[Renderforge] the Renderforge mod is enabled: TFTV's copy stays off");
                    return;
                }

                RenderforgeMod.Instance = new RenderforgeMod { HarmonyInstance = Patcher };
                PerfFixes.Enabled = false;
                PerfFixes.Mask = PerfFixes.DefaultMask & ~RenderforgeSettings.Current.PerformanceFixesLeftOut;
                Patch();
                Running = true;
                PerfFixes.Enabled = RenderforgeSettings.Current.PerformanceFixes;
                PerfFixes.Reset();
                SceneManager.sceneUnloaded -= OnSceneUnloaded;
                SceneManager.sceneUnloaded += OnSceneUnloaded;
                ApplyPicture();
            }
            catch (Exception e)
            {
                TFTVLogger.Always("[Renderforge] could not start; switched off");
                TFTVLogger.Error(e);
                Stop();
            }
        }

        /// <summary>Everything back as the game has it.</summary>
        internal static void Stop()
        {
            try
            {
                PerfFixes.Enabled = false;
                PerfFixes.Reset();
                SceneManager.sceneUnloaded -= OnSceneUnloaded;
                QualityKnobs.Disable();
                PixelPerfectUi.Apply(false);
                FrameRateDisplay.Show(false);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            Patcher.UnpatchAll(HarmonyId);
            if (Running)
            {
                Application.targetFrameRate = RenderforgeSettings.GameFrameRate;
            }

            RenderforgeMod.Instance = null;
            Running = false;
        }

        /// <summary>TFTV takes its patches out and puts them back when the title screen closes; these go back in after them, to stay behind.</summary>
        internal static void PatchAgain()
        {
            if (!Running)
            {
                return;
            }

            Patcher.UnpatchAll(HarmonyId);
            Patch();
        }

        private static void Patch()
        {
            Stopwatch watch = Stopwatch.StartNew();
            int patched = 0;
            int failed = 0;
            foreach (Type type in AccessTools.GetTypesFromAssembly(typeof(RenderforgeHost).Assembly))
            {
                if (!Owns(type))
                {
                    continue;
                }

                try
                {
                    patched += Patcher.CreateClassProcessor(type).Patch()?.Count ?? 0;
                }
                catch (Exception e)
                {
                    failed++;
                    TFTVLogger.Always($"[Renderforge] patch class {type.Name} failed and was skipped");
                    TFTVLogger.Error(e);
                }
            }

            TFTVLogger.Always($"[Renderforge] {patched} methods patched, {failed} classes failed, {watch.ElapsedMilliseconds} ms");
        }

        internal static void OnLevelStart()
        {
            if (!Running)
            {
                return;
            }

            try
            {
                PerfFixes.OnSceneChange();
                MipBias.Reapply();
                QualityKnobs.ApplyAll();
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        internal static void OnLevelEnd()
        {
            if (Running)
            {
                PerfFixes.OnSceneChange();
            }
        }

        private static void OnSceneUnloaded(Scene scene) => PerfFixes.OnSceneChange();

        /// <summary>After a setting changed.</summary>
        internal static void SettingsChanged()
        {
            RenderforgeSettings.Save();
            if (!Running)
            {
                return;
            }

            bool fixes = RenderforgeSettings.Current.PerformanceFixes;
            if (PerfFixes.Enabled != fixes)
            {
                PerfFixes.Enabled = fixes;
                PerfFixes.Reset();
            }

            ApplyPicture();
        }

        private static void ApplyPicture()
        {
            PixelPerfectUi.Apply(RenderforgeSettings.Current.PixelPerfectUi);
            RenderforgeMod.ApplyFrameRate();
            QualityKnobs.ApplyAll();
            FrameRateDisplay.Show(RenderforgeSettings.Current.ShowFrameRate);
        }

        /// <summary>What the fixes did so far, for the log and test scripts.</summary>
        public static string Status() => Running ? PerfFixes.GetStats() + " | " + QualityKnobs.Status() : "off";
    }

    /// <summary>The Renderforge mod switched on or off while TFTV runs.</summary>
    [HarmonyPatch]
    internal static class RenderforgeModSwitchPatches
    {
        [HarmonyPatch(typeof(ModManager), nameof(ModManager.TryEnableMod))]
        [HarmonyPostfix]
        private static void Enabled()
        {
            if (RenderforgeHost.Running && RenderforgeHost.ModEnabled())
            {
                TFTVLogger.Always("[Renderforge] the Renderforge mod came on: TFTV's copy goes off");
                RenderforgeHost.Stop();
            }
        }

        [HarmonyPatch(typeof(ModManager), nameof(ModManager.TryDisableMod))]
        [HarmonyPostfix]
        private static void Disabled()
        {
            if (!RenderforgeHost.Running && TFTVMain.Main != null && TFTVMain.injectionComplete && !RenderforgeHost.ModEnabled())
            {
                TFTVLogger.Always("[Renderforge] the Renderforge mod is off: TFTV's copy comes on");
                RenderforgeHost.Start();
            }
        }
    }

    /// <summary>
    /// One entry per width and height in the resolution list. The game lists every refresh rate as an entry of its own, all looking the same, and
    /// never applies the rate. From Renderforge's VideoPanel.cs.
    /// </summary>
    [HarmonyPatch(typeof(UIModuleVideoOptionsPanel), "InitResolutionPicker")]
    internal static class ResolutionListPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            System.Reflection.MethodInfo all = AccessTools.PropertyGetter(typeof(Screen), nameof(Screen.resolutions));
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(all))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(ResolutionListPatch), nameof(UniqueResolutions));
                }

                yield return instruction;
            }
        }

        private static Resolution[] UniqueResolutions()
        {
            // The mod does the same; whichever comes first, the list ends up the same.
            return Screen.resolutions.GroupBy(r => new Vector2Int(r.width, r.height))
                .Select(g => g.OrderByDescending(r => r.refreshRate).First())
                .OrderBy(r => r.width).ThenBy(r => r.height).ToArray();
        }
    }
}
