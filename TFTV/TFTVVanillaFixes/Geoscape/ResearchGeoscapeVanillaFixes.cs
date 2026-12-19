using HarmonyLib;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.Research;
using PhoenixPoint.Geoscape.Entities.Research.Requirement;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using PhoenixPoint.Geoscape.View;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Geoscape
{
    internal class ResearchGeoscapeVanillaFixes
    {
        /// <summary>
        /// Vanilla bug: research speed bonuses never did anything. Pandoran Physiology (NJ_AlienPhysiology_ResearchDef, "Pandoran
        /// related research speed increased by 25%") is the only research with one: a ResearchBonusResearchReward of +0.25 on
        /// Alien_ResearchTagDef. GiveReward records it in GeoFactionStatModifiers.ResearchModifiers, but nothing in the game
        /// reads it back (GetResearchModifier has no callers; checked in IL 2026-12-17).
        ///
        /// Now the faction's research points count GetResearchModifier(def) times on the research they go into, so 25% faster
        /// on Alien-tagged research. Vivisections (PX_Alien_Live*) get the Alien bonus too if they lack the tag (user report:
        /// Physiology is meant to speed up vivisections). Points left over after a research completes go back in plain points.
        /// The hourly estimate the research screen shows gets the same factor. Log: [ResearchBonus].
        /// </summary>
        internal static class ResearchSpeedBonus
        {
            private static Research _boosting;
            private static float _boostFactor = 1f;
            private static readonly HashSet<string> Logged = new HashSet<string>();
            private static ResearchTagDef _alienTag;

            internal static float Factor(GeoFaction faction, ResearchDef def)
            {
                if (faction?.FactionStatModifiers == null || def == null)
                {
                    return 1f;
                }

                float factor = faction.FactionStatModifiers.GetResearchModifier(def);

                if (_alienTag == null)
                {
                    _alienTag = TFTVMain.Main.DefCache.GetDef<ResearchTagDef>("Alien_ResearchTagDef");
                }

                if (_alienTag != null && def.Id != null && def.Id.StartsWith("PX_Alien_Live", StringComparison.Ordinal)
                    && (def.Tags == null || !def.Tags.Contains(_alienTag))
                    && faction.FactionStatModifiers.ResearchModifiers != null
                    && faction.FactionStatModifiers.ResearchModifiers.TryGetValue(_alienTag, out float alien))
                {
                    factor += alien;
                }

                return Mathf.Max(0f, factor);
            }

            private static void LogOnce(GeoFaction faction, ResearchDef def, float factor)
            {
                if (Logged.Count < 200 && Logged.Add($"{faction.Def?.name}/{def.Id}"))
                {
                    TFTVLogger.Always($"[ResearchBonus] {faction.Def?.name}: {def.Id} researched x{factor:0.##} " +
                        $"(tags {string.Join(", ", (def.Tags ?? new ResearchTagDef[0]).Where(t => t != null).Select(t => t.name))})");
                }
            }

            [HarmonyPatch(typeof(Research), "AddProgressToCurrentResearch")]
            internal static class Research_AddProgressToCurrentResearch_Patch
            {
                private static void Prefix(Research __instance, out Research __state)
                {
                    __state = _boosting;
                    _boosting = __instance;
                }

                private static void Finalizer(Research __state)
                {
                    _boosting = __state;
                }
            }

            [HarmonyPatch(typeof(Research), nameof(Research.AddResearchPoints))]
            internal static class Research_AddResearchPoints_Patch
            {
                private static void Prefix(Research __instance, out Research __state)
                {
                    __state = _boosting;
                    _boosting = __instance;
                }

                private static void Finalizer(Research __state)
                {
                    _boosting = __state;
                }
            }

            [HarmonyPatch(typeof(Research), nameof(Research.AddProgressToResearch))]
            internal static class Research_AddProgressToResearch_Patch
            {
                private static void Prefix(Research __instance, ResearchElement research, ref float progress, out float __state)
                {
                    __state = 1f;

                    try
                    {
                        if (_boosting == null || progress <= 0f || research?.ResearchDef == null)
                        {
                            return;
                        }

                        if (__instance != _boosting)
                        {
                            // An ally getting a share of the boosted points (ContributeResearchToAllies): the plain share.
                            if (_boostFactor > 0f && _boostFactor != 1f)
                            {
                                progress /= _boostFactor;
                            }

                            return;
                        }

                        float factor = Factor(__instance.Faction, research.ResearchDef);

                        if (factor == 1f || factor <= 0f)
                        {
                            _boostFactor = 1f;
                            return;
                        }

                        LogOnce(__instance.Faction, research.ResearchDef, factor);
                        progress *= factor;
                        _boostFactor = factor;
                        __state = factor;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }

                private static void Postfix(ref float __result, float __state)
                {
                    if (__state != 1f && __state > 0f)
                    {
                        // Leftover points (the research completed) go on to the next research as plain points.
                        __result /= __state;
                        _boostFactor = 1f;
                    }
                }
            }

            [HarmonyPatch(typeof(Research), "GetHourlyResearchProduction")]
            internal static class Research_GetHourlyResearchProduction_Patch
            {
                private static void Postfix(Research __instance, ResearchDef def, ref float __result)
                {
                    try
                    {
                        __result *= Factor(__instance?.Faction, def);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }
        }

        [HarmonyPatch(typeof(GeoAlienFaction), "OnResearchUpdated")]
        public static class AlienResearchQueueSeeder
        {
            private const int MaxSeedAttempts = 5;

            public static void Postfix(GeoAlienFaction __instance)
            {
                // TFTVLogger.Always("[AlienResearchCadence] OnResearchUpdated postfix called.");

                if (__instance == null || __instance.Research == null || __instance.Research.Paused)
                {
                    return;
                }

                //    TFTVLogger.Always("[AlienResearchCadence] Alien faction research is not paused.");

                Research research = __instance.Research;
                if (research.Count > 0)
                {
                    return;
                }

                TFTVLogger.Always("[AlienResearchCadence] Research queue is empty, attempting to seed.");

                int attempts = 0;
                while (attempts < MaxSeedAttempts)
                {
                    ResearchElement candidate = research.Researchable.FirstOrDefault();

                    TFTVLogger.Always(string.Format("[AlienResearchCadence] Seed attempt {0}, candidate: {1}", attempts + 1, candidate != null ? candidate.ResearchDef.name : "<null>"));

                    if (candidate == null)
                    {
                        break;
                    }

                    try
                    {
                        research.AddResearchToQueue(candidate);
                    }
                    catch (Exception ex)
                    {
                        TFTVLogger.Always(string.Format("[AlienResearchCadence] Failed to seed research {0}: {1}", candidate.ResearchDef.name, ex.Message));
                        break;
                    }

                    if (research.Current != null)
                    {
                        TFTVLogger.Always(string.Format("[AlienResearchCadence] Successfully seeded research queue with {0}", research.Current.ResearchDef.name));

                        return;
                    }

                    attempts++;
                }

                if (research.Current == null && research.Researchable.Any())
                {
                    TFTVLogger.Always(string.Format("[AlienResearchCadence] Research queue still empty after seeding attempts. Researchable={0}", research.Researchable.Count()));
                }
            }
        }



        //fixes requiring killing actor required for research even when it is already captured

        [HarmonyPatch(typeof(ActorResearchRequirement), "OnMissionEnd")] //VERIFIED
        public static class TFTV_ActorResearchRequirement_OnMissionEnd
        {
            public static bool Prefix(ActorResearchRequirement __instance, GeoFaction faction, GeoMission mission, GeoSite site, GeoFaction ____faction)
            {
                try
                {
                    _ = site.GeoLevel;
                    ActorResearchRequirementDef actorResearchRequirementDef = __instance.ActorResearchRequirementDef;

                    //TFTVLogger.Always($"actorResearchRequirementDef: {actorResearchRequirementDef.name}");

                    foreach (FactionResult factionResult in mission.Result.FactionResults)
                    {
                        if (factionResult.FactionDef == ____faction.Def.PPFactionDef || (__instance.ActorResearchRequirementDef.Faction != null && factionResult.FactionDef != actorResearchRequirementDef.Faction))
                        {
                            continue;
                        }

                        foreach (TacActorUnitResult item in from t in factionResult.UnitResults.Select((UnitResult s) => s.Data).OfType<TacActorUnitResult>()
                                                            where !t.IsAlive || t.Statuses.Any(s => s.Def.EffectName == "Paralysed")
                                                            select t)
                        {
                            // TFTVLogger.Always($"item: {item?.TacticalActorBaseDef?.name} is valid? {__instance.IsValidUnit(item)}");

                            if (__instance.IsValidUnit(item))
                            {
                                MethodInfo updateProgressMethod = typeof(ResearchRequirement).GetMethod("UpdateProgress", BindingFlags.Instance | BindingFlags.NonPublic);

                                updateProgressMethod.Invoke(__instance, new object[] { 1 });

                                if (__instance.IsCompleted)
                                {
                                    break;
                                }
                            }
                        }
                    }

                    return false;
                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        /// <summary>
        /// Fixes not recognizing required research tags
        /// </summary>
        [HarmonyPatch(typeof(ActorResearchRequirementDef), nameof(ActorResearchRequirementDef.IsValidActor))]
        public static class TFTV_ActorResearchRequirementDef_IsValidActor
        {
            public static bool Prefix(GeoUnitDescriptor unit, // IsValidActor is static: no __instance
                 TacticalActorDef actorRequirement, GameTagDef tagRequirement, ref bool __result)
            {
                try
                {

                    if (unit == null)
                    {
                        // TFTVLogger.Always("early exit 1");
                        __result = false;
                        return false;
                    }

                    TacticalActorBaseDef tacticalActorBaseDef = unit.UnitType.TemplateDef.TacticalActorBaseDef;
                    if (actorRequirement != null && actorRequirement != tacticalActorBaseDef)
                    {
                        //  TFTVLogger.Always("early exit 2");
                        __result = false;
                        return false;
                    }

                    if (tagRequirement != null)
                    {
                        // TFTVLogger.Always("got here");

                        bool flag = tacticalActorBaseDef.GameTags.Contains(tagRequirement);
                        if (!flag)
                        {
                            // never mutate unit.ArmorItems: it is the saved GeoUnitDescriptor list
                            IEnumerable<TacticalItemDef> enumerable = unit.ArmorItems ?? Enumerable.Empty<TacticalItemDef>();
                            enumerable = enumerable.Concat(unit.UnitType.TemplateDef.GetTemplateBodyparts());


                            flag = enumerable.Any(b => b.Tags.Contains(tagRequirement));

                        }

                        if (!flag)
                        {
                            __result = false;
                            return false;
                        }

                        __result = true;
                    }

                    __result = true;
                    return false;
                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }


        [HarmonyPatch(typeof(ResearchRequirement), nameof(ResearchRequirement.Initialize))]
        internal static class CaptureActorResearchRequirementInitializePatch
        {
            private static readonly MethodInfo UpdateProgressMethod = AccessTools.Method(typeof(ResearchRequirement), "UpdateProgress");

            [HarmonyPostfix]
            private static void ApplyExistingCapturedUnits(ResearchRequirement __instance, ResearchRequirementDef def, GeoFaction faction)
            {
                CaptureActorResearchRequirement captureRequirement = __instance as CaptureActorResearchRequirement;
                GeoPhoenixFaction phoenixFaction = faction as GeoPhoenixFaction;
                if (captureRequirement == null || phoenixFaction == null || def == null || !def.IsRetroactive || __instance.IsCompleted)
                {
                    return;
                }

                int matchingCapturedUnits = phoenixFaction.CapturedUnits.Count((unit) => captureRequirement.IsValidUnit(unit));
                int progressToApply = Math.Min(matchingCapturedUnits, __instance.Total) - __instance.Progress;
                if (progressToApply <= 0)
                {
                    return;
                }

                UpdateProgressMethod.Invoke(__instance, new object[]
                {
                progressToApply
                });
            }
        }

        /// <summary>
        /// Vanilla bug: at higher game speeds a finished research is announced, and the game paused, late - at 13:12 on
        /// speed 2 and 14:18 on speed 3 for a project that finished at 13:00 (Blathergut, 2026-12-05).
        ///
        /// Research only advances on the hourly update, and it does finish on time. GeoscapeView.OnFactionResearchCompleted
        /// then opens the "research complete" modal through the state-switch queue, and the game pauses only once that
        /// queue gets to it, while the clock keeps running at the chosen speed. If the next hour starts before then, its
        /// research points are lost: GeoFaction.UpdateResearch empties the research wallet every hour even when nothing
        /// is being researched.
        ///
        /// The game is now paused right when a Phoenix research completes, so the clock stops at the hour the project
        /// finished, at any speed. The modal still opens through the queue as before.
        /// </summary>
        [HarmonyPatch(typeof(GeoscapeView), "OnFactionResearchCompleted")]
        public static class GeoscapeView_OnFactionResearchCompleted_PauseNow_Patch
        {
            public static void Postfix(GeoscapeView __instance, GeoFaction faction, ResearchElement research)
            {
                try
                {
                    if (__instance == null || __instance.SuppressEvents || !(faction is GeoPhoenixFaction))
                    {
                        return;
                    }

                    Base.Core.Timing timing = faction.GeoLevel?.Timing;

                    if (timing == null || timing.Paused)
                    {
                        return;
                    }

                    __instance.SetGamePauseState(true);
                    __instance.GeoscapeModules?.TimeControlModule?.SetTimeState(timing.Paused);
                    TFTVLogger.Always($"[ResearchPause] {research?.ResearchDef?.name} completed, game paused at {timing.Now.DateTime:yyyy-MM-dd HH:mm}");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

    }

}
