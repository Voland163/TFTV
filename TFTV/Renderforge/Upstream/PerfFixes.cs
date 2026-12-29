// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System.Text;

namespace TFTV.Renderforge
{
    internal static class PerfFixes
    {
        internal const int BitMapObstructions = 1 << 0;  // #1
        internal const int BitObstructFader = 1 << 1;  // #2
        internal const int BitUiTrackers = 1 << 2;  // #3
        internal const int BitColorGrading = 1 << 3;  // #4
        internal const int BitDynamicDecals = 1 << 4;  // #5
        internal const int BitTacticalCursor = 1 << 5;  // #6
        internal const int BitGeoSiteVisuals = 1 << 6;  // #7
        internal const int BitTooltipsInventory = 1 << 7;  // #8
        internal const int BitFracture = 1 << 8;  // #9
        internal const int BitI2Unload = 1 << 9;  // #10
        internal const int BitMistPaused = 1 << 10; // #11
        internal const int BitFreeAimFov = 1 << 11; // #12a
        internal const int BitGcEngine = 1 << 12;
        internal const int BitGcTactical = 1 << 13;
        internal const int BitGcGeoscape = 1 << 14;
        internal const int BitGpuBoost = 1 << 15;
        internal const int BitLoadBoost = 1 << 16;
        internal const int BitAiBoost = 1 << 17;
        internal const int BitAiTurbo = 1 << 18;
        internal const int BitLoadBoost2 = 1 << 19;
        internal const int BitSceneBoost = 1 << 20;
        internal const int BitFastBoot = 1 << 21;

        // #11 off by default until GPU mist convergence is verified (protects IsInMist, saves, MP2 MistSync).
        internal const int DefaultMask = ~BitMistPaused;

        internal static bool Enabled = true;
        internal static int Mask = DefaultMask;

        internal static bool IsOn(int bit) => Enabled && (Mask & bit) != 0;

        internal static void Reset()
        {
            ResetCore();
            PerfLoadBoost.Reset();
            PerfFastBoot.Reset();
        }

        internal static void OnSceneChange()
        {
            ResetCore();
            PerfLoadBoost.OnSceneChange();
        }

        private static void ResetCore()
        {
            PerfRender.Reset();
            PerfTactical.Reset();
            PerfUiGeo.Reset();
            PerfGcEngine.Reset();
            PerfGcTactical.Reset();
            PerfGcGeoscape.Reset();
            PerfGpuBoost.Reset();
            PerfAiBoost.Reset();
        }

        internal static string GetStats()
        {
            var sb = new StringBuilder(384);
            sb.Append("perf=").Append(Enabled ? "on" : "off")
              .Append(" mask=0x").Append(((uint)Mask).ToString("X"));
            PerfRender.AppendStats(sb);
            PerfTactical.AppendStats(sb);
            PerfUiGeo.AppendStats(sb);
            PerfGcEngine.AppendStats(sb);
            PerfGcTactical.AppendStats(sb);
            PerfGcGeoscape.AppendStats(sb);
            PerfGpuBoost.AppendStats(sb);
            PerfLoadBoost.AppendStats(sb);
            PerfAiBoost.AppendStats(sb);
            PerfFastBoot.AppendStats(sb);
            return sb.ToString();
        }
    }
}
