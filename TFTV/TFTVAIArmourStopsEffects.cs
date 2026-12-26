using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.DamageKeywords;
using PhoenixPoint.Tactical.Entities.Equipments;
using System;
using System.Collections.Generic;
using System.Linq;

namespace TFTV
{
    /// <summary>
    /// Poison, bleeding and the like only take hold where the attack also takes health (the keyword's own
    /// ApplyOnlyOnHealthDamage), but the AI's damage estimate credits them in full. A Venom grenade was a Synedrion's best
    /// option (3.44) against a soldier in 35-40 armour: its blast of 30 got through nowhere, so it did nothing at all
    /// (2026-12-24). For the estimate those keywords now count for the share of body parts the attack gets through.
    /// Only the AI's estimate changes, never the attack.
    /// </summary>
    internal static class TFTVAIArmourStopsEffects
    {
        private static readonly HashSet<string> Logged = new HashSet<string>();

        private static bool NeedsHealthDamage(DamageKeywordPair pair)
        {
            return pair?.DamageKeywordDef is AddStatusDamageKeywordDataDef status && status.ApplyOnlyOnHealthDamage;
        }

        /// <summary>The share of the target's working body parts on which the payload takes any health.</summary>
        private static float ShareGotThrough(DamagePayload payload, TacticalActor target)
        {
            int parts = 0;
            int through = 0;

            foreach (ItemSlot slot in target.BodyState.GetHealthSlots())
            {
                if (slot == null || !slot.Enabled || slot.GetHealth() <= 0f)
                {
                    continue;
                }

                parts++;
                DamageResult onPart = default(DamageResult);
                payload.CalculateDamageResultForAiTarget(target, slot, ref onPart);

                if (onPart.HealthDamage > 0f)
                {
                    through++;
                }
            }

            return parts == 0 ? 1f : (float)through / parts;
        }

        [HarmonyPatch(typeof(DamagePayload), nameof(DamagePayload.GetPayloadAiDamageScore))]
        internal static class DamagePayload_GetPayloadAiDamageScore_ArmourStopsEffects_Patch
        {
            [HarmonyPriority(Priority.First)]
            private static void Prefix(DamagePayload __instance, TacticalActorBase targetActorBase, out List<DamageKeywordPair> __state)
            {
                __state = null;

                try
                {
                    List<DamageKeywordPair> keywords = __instance.DamageKeywords;

                    if (keywords == null || !keywords.Any(NeedsHealthDamage) || !(targetActorBase is TacticalActor target) || target.BodyState == null)
                    {
                        return;
                    }

                    float share = ShareGotThrough(__instance, target);

                    if (share >= 0.99f)
                    {
                        return;
                    }

                    List<DamageKeywordPair> credited = new List<DamageKeywordPair>(keywords.Count);

                    foreach (DamageKeywordPair pair in keywords)
                    {
                        if (!NeedsHealthDamage(pair))
                        {
                            credited.Add(pair);
                        }
                        else if (share > 0f)
                        {
                            credited.Add(new DamageKeywordPair { DamageKeywordDef = pair.DamageKeywordDef, Value = pair.Value * share });
                        }
                    }

                    __state = keywords;
                    __instance.DamageKeywords = credited;

                    string effects = string.Join(", ", keywords.Where(NeedsHealthDamage).Select(k => $"{k.DamageKeywordDef.name} {k.Value:0}"));

                    if (share <= 0f && Logged.Count < 200 && Logged.Add($"{target.name}|{effects}"))
                    {
                        TFTVLogger.Always($"[AI armour] {target.DisplayName}'s armour stops the whole attack, so the AI gives nothing for its {effects}");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private static void Finalizer(DamagePayload __instance, List<DamageKeywordPair> __state)
            {
                if (__state != null)
                {
                    __instance.DamageKeywords = __state;
                }
            }
        }
    }
}
