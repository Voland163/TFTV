using Base.Levels.Nav;
using HarmonyLib;
using PhoenixPoint.Tactical.Levels.Destruction;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Base-game bug (StoryNJ0, tester save 2026-12-17): a ladder blown up in the mission can't be climbed any more, but
    /// after saving and loading, units climb the wall where it stood again.
    ///
    /// A ladder (GEN_Use_Ladder_240_A) carries its climb as a NavLinkComponent on its own object. Blown up in the mission,
    /// the ladder's object ends switched off, and the link goes with it (NavLinkComponent.OnDisable removes the link). On
    /// load, Breakable.InitializeToSerializedState puts the broken state back through DisableSelf: colliders and
    /// renderers off, but the object and its link stay on. Two seconds after each tactical start, the climb link of every
    /// breakable loaded broken is switched off. Log: [ClimbLink].
    /// </summary>
    internal static class BrokenClimbLinks
    {
        private static readonly FieldInfo BrokenField = AccessTools.Field(typeof(Breakable), "_broken");

        internal static void SwitchOffLater(MonoBehaviour host)
        {
            try
            {
                if (host != null && BrokenField != null)
                {
                    host.StartCoroutine(SwitchOff());
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static IEnumerator SwitchOff()
        {
            float until = Time.realtimeSinceStartup + 2f;

            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
            }

            try
            {
                List<string> names = new List<string>();

                foreach (Breakable breakable in UnityEngine.Object.FindObjectsOfType<Breakable>())
                {
                    if (breakable == null || !(BrokenField.GetValue(breakable) is bool broken) || !broken)
                    {
                        continue;
                    }

                    foreach (NavLinkComponent link in breakable.GetComponentsInChildren<NavLinkComponent>(false))
                    {
                        if (link != null && link.enabled)
                        {
                            link.enabled = false;
                            names.Add($"{breakable.name} ({link.AreaName})");
                        }
                    }
                }

                if (names.Count > 0)
                {
                    TFTVLogger.Always($"[ClimbLink] {names.Count} climb link(s) of props loaded broken switched off: {string.Join(", ", names)}");
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
