using PhoenixPoint.Common.UI;
using HarmonyLib;
using PhoenixPoint.Common.View.ViewControllers;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.View.ViewModules;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// The ability bar draws each button from the ability's ViewElementDef.SmallIcon. A playtest (2026-11-29) showed the
    /// Recover button blank while its tooltip still worked, and no TFTV code writes that icon. This records every
    /// ability icon once all def edits are done; when the bar is about to draw a button whose icon is missing, it logs
    /// how it went missing (field emptied or swapped, sprite destroyed, texture destroyed) and puts back the recorded one.
    /// </summary>
    internal static class AbilityIconGuard
    {
        private static readonly Dictionary<ViewElementDef, Sprite> Recorded = new Dictionary<ViewElementDef, Sprite>();
        private static readonly HashSet<ViewElementDef> Reported = new HashSet<ViewElementDef>();

        internal static void Record()
        {
            try
            {
                Recorded.Clear();
                foreach (TacticalAbilityDef def in TFTVMain.Repo.GetAllDefs<TacticalAbilityDef>())
                {
                    ViewElementDef view = def?.ViewElementDef;
                    if (view != null && view.SmallIcon != null && !Recorded.ContainsKey(view))
                    {
                        Recorded[view] = view.SmallIcon;
                    }
                }

                TFTVLogger.Always($"[IconGuard] recorded {Recorded.Count} ability icons");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static bool Usable(Sprite sprite)
        {
            return sprite != null && sprite.texture != null;
        }

        private static string Describe(Sprite sprite)
        {
            if (ReferenceEquals(sprite, null))
            {
                return "null";
            }

            if (sprite == null)
            {
                return "a destroyed sprite";
            }

            return sprite.texture == null ? $"sprite '{sprite.name}' with a destroyed texture" : $"sprite '{sprite.name}'";
        }

        private static void Check(TacticalAbility ability)
        {
            ViewElementDef view = ability?.TacticalAbilityDef?.ViewElementDef;
            if (view == null || Usable(view.SmallIcon))
            {
                return;
            }

            Recorded.TryGetValue(view, out Sprite recorded);
            Sprite replacement = Usable(recorded) ? recorded : Usable(view.LargeIcon) ? view.LargeIcon : null;

            if (Reported.Add(view))
            {
                TFTVLogger.Always($"[IconGuard] {ability.TacticalAbilityDef.name} ({view.name}) on {ability.TacticalActor?.DisplayName}: " +
                    $"small icon is {Describe(view.SmallIcon)}; at load it was {Describe(recorded)}" +
                    $"{(ReferenceEquals(recorded, view.SmallIcon) ? " (same object)" : " (field was changed)")}; " +
                    $"large icon is {Describe(view.LargeIcon)}; " +
                    (replacement != null ? $"restored with {Describe(replacement)}" : "nothing usable to restore it with"));
            }

            if (replacement != null)
            {
                view.SmallIcon = replacement;
            }
        }

        [HarmonyPatch(typeof(UIModuleAbilities), "UpdateButton")]
        internal static class UIModuleAbilities_UpdateButton_Patch
        {
            private static void Prefix(AbilityButtonController __0)
            {
                try
                {
                    Check(__0?.Ability as TacticalAbility);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
