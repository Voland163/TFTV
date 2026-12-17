using Base.Core;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities.Characters;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.Abilities;
using PhoenixPoint.Geoscape.Events;
using PhoenixPoint.Geoscape.Events.Eventus;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using PhoenixPoint.Geoscape.Levels.Objectives;
using PhoenixPoint.Geoscape.View;
using PhoenixPoint.Geoscape.View.ViewModules;
using PhoenixPoint.Tactical.Entities.Abilities;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using TFTV.AgendaTracker;
using TFTV.TFTVBaseRework;
using UnityEngine;

namespace TFTV.TFTVIncidents
{
    internal class Resolution
    {


        /// <summary>
        /// Full Harmony-only implementation for delayed geoscape operations that:
        /// 1) start from specific encounter options,
        /// 2) lock aircraft movement while resolving,
        /// 3) show site timer + circular progress,
        /// 4) can be cancelled by issuing a move order,
        /// 5) survive save/load by encoding state in timer ids.
        /// </summary>

        internal sealed class IncidentInProgressDefinition
        {
            public string StartEventId;
            public int StartChoiceIndex;
            public string CompletionEventId;
            public string CancelEventId;

            public float BaseHours = 24f;
            public float MinHours = 4f;
            public float MaxHours = 72f;
            public float PerSoldierSpeedBonusHours = 2f;

            public bool Matches(string eventId, int choiceIndex)
            {
                return string.Equals(StartEventId, eventId, StringComparison.OrdinalIgnoreCase) && StartChoiceIndex == choiceIndex;
            }

            public float ComputeDurationHours(GeoVehicle vehicle)
            {
                // Only those who can work on an incident speed it up (no Mutoids, Mutogs, vehicles or grunts).
                int soldiers = vehicle?.GetAllCharacters()?.Count(TFTVBaseRework.PersonnelRestrictions.CanContributeToIncidents) ?? 0;

                float hours = BaseHours - soldiers * PerSoldierSpeedBonusHours;
                return Mathf.Clamp(hours, MinHours, MaxHours);
            }
        }

        internal sealed class ActiveTimedProblem
        {
            public string TimerId;
            public string CompletionEventId;
            public string CancelEventId;
            public int SiteId;
            public int VehicleId;
            public int LeaderId;
            public string ApproachTokens;
            public int MatchedNearbyHavenSiteId = -1;
            public TimeUnit StartAt;
            public TimeUnit EndAt;

            public bool IsExpired(Timing timing)
            {
                return timing.Now > EndAt;
            }

            public static string BuildTimerId(
                GeoSite site,
                GeoVehicle vehicle,
                string completionEventId,
                string cancelEventId,
                int leaderId,
                string approachTokens,
                int matchedNearbyHavenSiteId)
            {
                // Format: GTP|siteId|vehicleId|completion|cancel|leaderId|approachTokens|matchedNearbyHavenSiteId|ticksUtc
                return string.Join("|", new[]
                {
                    "GTP",
                    (site?.SiteId ?? -1).ToString(CultureInfo.InvariantCulture),
                    (vehicle?.VehicleID ?? -1).ToString(CultureInfo.InvariantCulture),
                    completionEventId ?? string.Empty,
                    cancelEventId ?? string.Empty,
                    leaderId.ToString(CultureInfo.InvariantCulture),
                    approachTokens ?? string.Empty,
                    matchedNearbyHavenSiteId.ToString(CultureInfo.InvariantCulture),
                    DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture)
                });
            }

            public static bool TryParseFromTimer(GeoEventTimer timer, out ActiveTimedProblem active)
            {
                active = null;
                if (timer == null || string.IsNullOrEmpty(timer.ID) || !timer.ID.StartsWith("GTP|", StringComparison.Ordinal))
                {
                    return false;
                }

                string[] parts = timer.ID.Split('|');
                if (parts.Length < 6)
                {
                    return false;
                }

                if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int siteId))
                {
                    return false;
                }

                if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int vehicleId))
                {
                    return false;
                }

                int leaderId = -1;
                string approachTokens = string.Empty;
                int matchedNearbyHavenSiteId = -1;

                if (parts.Length >= 7)
                {
                    int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out leaderId);
                }

                if (parts.Length >= 8)
                {
                    approachTokens = parts[6];
                }

                if (parts.Length >= 9)
                {
                    int.TryParse(parts[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out matchedNearbyHavenSiteId);
                }

                active = new ActiveTimedProblem
                {
                    TimerId = timer.ID,
                    SiteId = siteId,
                    VehicleId = vehicleId,
                    LeaderId = leaderId,
                    ApproachTokens = approachTokens,
                    MatchedNearbyHavenSiteId = matchedNearbyHavenSiteId,
                    CompletionEventId = parts[3],
                    CancelEventId = parts[4],
                    StartAt = timer.StartAt,
                    EndAt = timer.EndAt
                };
                return true;
            }
        }

        internal static class IncidentController
        {
            private const float DefaultBaseHours = 24f;
            private const float DefaultMinHours = 4f;
            private const float DefaultMaxHours = 72f;
            private const float DefaultPerSoldierSpeedBonusHours = 2f;

            private static readonly List<IncidentInProgressDefinition> Definitions = new List<IncidentInProgressDefinition>();
            private static readonly Dictionary<string, ActiveTimedProblem> ActiveByTimerId = new Dictionary<string, ActiveTimedProblem>(StringComparer.Ordinal);
            private static readonly Dictionary<int, GeoActorProgressionVisualController> SiteProgressVisuals = new Dictionary<int, GeoActorProgressionVisualController>();

            private static readonly AccessTools.FieldRef<UIModuleSiteEncounters, GeoscapeEvent> CurrentEventRef =
                AccessTools.FieldRefAccess<UIModuleSiteEncounters, GeoscapeEvent>("_geoEvent");

            private static readonly AccessTools.FieldRef<GeoscapeEventSystem, Dictionary<string, GeoEventTimer>> TimersRef =
                AccessTools.FieldRefAccess<GeoscapeEventSystem, Dictionary<string, GeoEventTimer>>("_timers");

            private static readonly Dictionary<string, int> MatchedNearbyHavenByExactKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            private static readonly Dictionary<string, int> MatchedNearbyHavenBySiteKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            // Add with the other static fields in IncidentController.
            private static readonly HashSet<string> CompletedTimerIds = new HashSet<string>(StringComparer.Ordinal);

            internal static bool IsIncidentIntroEventId(string eventId)
            {
                InitializeDefaults();
                return IsIncidentIntroEvent(eventId);
            }

            internal static bool IsIncidentSuccessOutcomeEventId(string eventId)
            {
                InitializeDefaults();

                return !string.IsNullOrEmpty(eventId)
                    && IsSuccessOutcome(eventId)
                    && Definitions.Any(d => string.Equals(d.CompletionEventId, eventId, StringComparison.OrdinalIgnoreCase));
            }

            /// <summary>
            /// Leader of the incident still running at this site/vehicle, used by [OperativeName]
            /// while the incident is in progress (before the outcome record exists).
            /// </summary>
            internal static bool TryGetActiveIncidentLeaderId(int siteId, int vehicleId, out int leaderId)
            {
                leaderId = -1;
                if (siteId <= 0)
                {
                    return false;
                }

                foreach (ActiveTimedProblem active in ActiveByTimerId.Values)
                {
                    if (active == null || active.SiteId != siteId || active.LeaderId <= 0)
                    {
                        continue;
                    }

                    if (vehicleId > 0 && active.VehicleId > 0 && active.VehicleId != vehicleId)
                    {
                        continue;
                    }

                    leaderId = active.LeaderId;
                    return true;
                }

                return false;
            }

            internal static bool TryGetStoredMatchedNearbyHavenSiteId(string eventId, int siteId, int vehicleId, out int matchedNearbyHavenSiteId)
            {
                matchedNearbyHavenSiteId = -1;
                if (string.IsNullOrEmpty(eventId) || siteId <= 0)
                {
                    return false;
                }

                if (vehicleId > 0
                    && MatchedNearbyHavenByExactKey.TryGetValue(
                        BuildMatchedNearbyHavenExactKey(eventId, siteId, vehicleId),
                        out matchedNearbyHavenSiteId))
                {
                    return matchedNearbyHavenSiteId > 0;
                }

                if (MatchedNearbyHavenBySiteKey.TryGetValue(
                    BuildMatchedNearbyHavenSiteKey(eventId, siteId),
                    out matchedNearbyHavenSiteId))
                {
                    return matchedNearbyHavenSiteId > 0;
                }

                matchedNearbyHavenSiteId = -1;
                return false;
            }

            private static void RememberMatchedNearbyHaven(string eventId, int siteId, int vehicleId, int matchedNearbyHavenSiteId)
            {
                if (string.IsNullOrEmpty(eventId) || siteId <= 0 || matchedNearbyHavenSiteId <= 0)
                {
                    return;
                }

                if (vehicleId > 0)
                {
                    MatchedNearbyHavenByExactKey[BuildMatchedNearbyHavenExactKey(eventId, siteId, vehicleId)] = matchedNearbyHavenSiteId;
                }

                MatchedNearbyHavenBySiteKey[BuildMatchedNearbyHavenSiteKey(eventId, siteId)] = matchedNearbyHavenSiteId;
            }

            private static string BuildMatchedNearbyHavenExactKey(string eventId, int siteId, int vehicleId)
            {
                return string.Join("|", new[]
                {
                    eventId ?? string.Empty,
                    siteId.ToString(CultureInfo.InvariantCulture),
                    vehicleId.ToString(CultureInfo.InvariantCulture)
                });
            }

            private static string BuildMatchedNearbyHavenSiteKey(string eventId, int siteId)
            {
                return string.Join("|", new[]
                {
                    eventId ?? string.Empty,
                    siteId.ToString(CultureInfo.InvariantCulture)
                });
            }

            private static int ResolveMatchedNearbyHavenSiteId(GeoscapeEvent geoscapeEvent, GeoSite site)
            {
                if (geoscapeEvent == null || site == null)
                {
                    return -1;
                }

                GeoHaven originHaven = site.GetComponent<GeoHaven>();
                if (originHaven == null || GeoscapeEvents.IncidentDefinitions == null)
                {
                    return -1;
                }

                Objects.GeoIncidentDefinition incident = GeoscapeEvents.IncidentDefinitions.FirstOrDefault(i =>
                    string.Equals(i?.IntroEvent?.EventID, geoscapeEvent.EventID, StringComparison.OrdinalIgnoreCase));

                if (incident?.EligibilityConditions == null)
                {
                    return -1;
                }

                Objects.GeoIncidentEligibilityCondition nearbyCondition = incident.EligibilityConditions
                    .FirstOrDefault(c => c != null && c.NearbyHavenRange > EarthUnits.Zero);

                if (nearbyCondition == null)
                {
                    return -1;
                }

                GeoFaction visitingFaction = site.GeoLevel?.PhoenixFaction;
                GeoHaven matchedNearbyHaven = GeoscapeEvents.GetFirstNearbyEligibleHaven(originHaven, visitingFaction, nearbyCondition);
                return matchedNearbyHaven?.Site?.SiteId ?? -1;
            }

            /// <summary>
            /// The incident being resolved at this site, if any. The Agenda Tracker asks this of every
            /// site it knows about once a second, so it is kept free of LINQ and its per-call closure.
            /// </summary>
            internal static ActiveTimedProblem GetActiveTimedProblem(GeoSite site)
            {
                if (site == null || ActiveByTimerId.Count == 0)
                {
                    return null;
                }

                foreach (ActiveTimedProblem active in ActiveByTimerId.Values)
                {
                    if (active != null && active.SiteId == site.SiteId)
                    {
                        return active;
                    }
                }

                return null;
            }


            public static void InitializeDefaults()
            {
               

                if (Definitions.Count > 0)
                {
                    return;
                }

                InitializeFromIncidents();
            }

            public static void InitializeFromIncidents()
            {
                if (GeoscapeEvents.IncidentDefinitions == null || GeoscapeEvents.IncidentDefinitions.Count == 0)
                {
                    TFTVLogger.Always("[Incidents] No incident definitions available for Resolution.");
                    return;
                }

                foreach (Objects.GeoIncidentDefinition incident in GeoscapeEvents.IncidentDefinitions)
                {
                    string introEventId = incident?.IntroEvent?.EventID;
                    if (string.IsNullOrEmpty(introEventId))
                    {
                        continue;
                    }

                    float baseHours = GetIncidentBaseHours(incident);

                    AddIncidentDefinition(introEventId, 0, incident.ChoiceAResolutionSuccess, incident.ChoiceAResolutionFailure, baseHours);
                    AddIncidentDefinition(introEventId, 1, incident.ChoiceBResolutionSuccess, incident.ChoiceBResolutionFailure, baseHours);
                }
            }

            private static float GetIncidentBaseHours(Objects.GeoIncidentDefinition incident)
            {
                if (incident?.ResolutionTime == null)
                {
                    return DefaultBaseHours;
                }

                double hours = incident.ResolutionTime.TimeSpan.TotalHours;
                if (hours <= 0)
                {
                    return DefaultBaseHours;
                }

                return (float)hours;
            }

            private static void AddIncidentDefinition(
                string introEventId,
                int choiceIndex,
                GeoscapeEventDef successEvent,
                GeoscapeEventDef failureEvent,
                float baseHours)
            {
                string completionEventId = successEvent?.EventID;
                string cancelEventId = failureEvent?.EventID;

                if (string.IsNullOrEmpty(completionEventId) && string.IsNullOrEmpty(cancelEventId))
                {
                    return;
                }

                Definitions.Add(new IncidentInProgressDefinition
                {
                    StartEventId = introEventId,
                    StartChoiceIndex = choiceIndex,
                    CompletionEventId = completionEventId,
                    CancelEventId = cancelEventId,
                    BaseHours = baseHours,
                    MinHours = DefaultMinHours,
                    MaxHours = DefaultMaxHours,
                    PerSoldierSpeedBonusHours = DefaultPerSoldierSpeedBonusHours
                });
            }

            public static void OnGeoscapeLevelStart(GeoscapeEventSystem eventSystem)
            {
                if (!BaseReworkCheck.BaseReworkEnabled) return;

                RehydrateFromTimers(eventSystem);
                RefreshAllVisuals(eventSystem?.gameObject?.GetComponent<GeoLevelController>());
            }

            public static void OnChoiceResolved(UIModuleSiteEncounters module, GeoEventChoice selectedChoice)
            {
                try
                {
                    if (!BaseReworkCheck.BaseReworkEnabled) return;

                    GeoscapeEvent geoscapeEvent = CurrentEventRef(module);
                    if (geoscapeEvent?.Context?.Level == null || geoscapeEvent.Context.Site == null)
                    {
                        return;
                    }

                    if (!IsIncidentIntroEvent(geoscapeEvent.EventID))
                    {
                        return;
                    }

                    if (IsCancelChoice(selectedChoice))
                    {
                        RestoreIntroEventOnCancel(geoscapeEvent);
                        return;
                    }

                    GeoVehicle vehicle = geoscapeEvent.Context.Vehicle ?? ResolveVehicleForSite(geoscapeEvent.Context.Site);
                    if (vehicle == null)
                    {
                        return;
                    }

                    int choiceIndex = geoscapeEvent.EventData?.Choices?.IndexOf(selectedChoice) ?? -1;
                    if (choiceIndex < 0)
                    {
                        return;
                    }

                    IncidentInProgressDefinition definition = Definitions.FirstOrDefault(d => d.Matches(geoscapeEvent.EventID, choiceIndex));
                    if (definition == null)
                    {
                        return;
                    }

                    if (SiteHasActiveTimedProblem(geoscapeEvent.Context.Site))
                    {
                        TFTVLogger.Always($"[Incidents] Duplicate timed incident blocked at {geoscapeEvent.Context.Site.LocalizedSiteName}.");
                        return;
                    }

                    ClearIntroEventState(geoscapeEvent);
                    StartTimedProblem(geoscapeEvent, geoscapeEvent.Context.Level, geoscapeEvent.Context.Site, vehicle, definition, selectedChoice, choiceIndex);
                }
                catch (Exception ex)
                {
                    TFTVLogger.Error(ex);
                    throw;
                }

            }

            internal static bool SiteHasActiveIncident(GeoSite site)
            {
                if (site == null)
                {
                    return false;
                }

                return SiteHasActiveTimedProblem(site) || SiteHasActiveIncidentIntroEvent(site);
            }

            private static bool SiteHasActiveTimedProblem(GeoSite site)
            {
                if (site == null)
                {
                    return false;
                }

                return ActiveByTimerId.Values.Any(v => v.SiteId == site.SiteId);
            }

            private static bool SiteHasActiveIncidentIntroEvent(GeoSite site)
            {
                if (site?.GeoLevel?.EventSystem == null || string.IsNullOrEmpty(site.EncounterID))
                {
                    return false;
                }

                GeoscapeEventDef encounterEvent = site.GeoLevel.EventSystem.GetEventByID(site.EncounterID, true);
                return IsIncidentIntroEvent(encounterEvent?.EventID);
            }

            private static bool IsIncidentIntroEvent(string eventId)
            {
                return !string.IsNullOrEmpty(eventId)
                    && Definitions.Any(d => string.Equals(d.StartEventId, eventId, StringComparison.OrdinalIgnoreCase));
            }

            internal static bool TryComputeIncidentHours(
                GeoscapeEvent geoscapeEvent,
                GeoVehicle vehicle,
                int choiceIndex,
                GeoCharacter leader,
                out float hours)
            {
                hours = 0f;

                if (geoscapeEvent == null || vehicle == null)
                {
                    return false;
                }

                InitializeDefaults();

                IncidentInProgressDefinition definition = Definitions.FirstOrDefault(d => d.Matches(geoscapeEvent.EventID, choiceIndex));
                if (definition == null)
                {
                    return false;
                }

                List<GeoEventChoice> choices = geoscapeEvent.EventData?.Choices;
                if (choices == null || choiceIndex < 0 || choiceIndex >= choices.Count)
                {
                    return false;
                }

                hours = definition.ComputeDurationHours(vehicle);

                GeoEventChoice choice = choices[choiceIndex];
                string approachTokens = LeaderSelection.ExtractApproachTokens(choice?.Text?.LocalizationKey, choiceIndex);
                float bonusHours = LeaderSelection.GetLeaderBonusHours(leader, approachTokens);

                if (bonusHours > 0f)
                {
                    hours = Mathf.Clamp(hours - bonusHours, definition.MinHours, definition.MaxHours);
                }

                return true;
            }

            private static void StartTimedProblem(
     GeoscapeEvent geoscapeEvent,
     GeoLevelController level,
     GeoSite site,
     GeoVehicle vehicle,
     IncidentInProgressDefinition definition,
     GeoEventChoice choice,
     int choiceIndex)
            {
                string approachTokens = LeaderSelection.ExtractApproachTokens(choice?.Text?.LocalizationKey, choiceIndex);
                float durationHours = definition.ComputeDurationHours(vehicle);
                int leaderId = -1;

                if (IncidentResolutionUI.GeoscapeEventCrewListPatch.TryGetSelectedLeader(geoscapeEvent, vehicle, out GeoCharacter selectedLeader))
                {
                    float bonusHours = LeaderSelection.GetLeaderBonusHours(selectedLeader, approachTokens);
                    durationHours = Mathf.Clamp(durationHours - bonusHours, definition.MinHours, definition.MaxHours);
                    leaderId = selectedLeader.Id;

                    if (bonusHours > 0f)
                    {
                        TFTVLogger.Always($"[Incidents] Selected leader {selectedLeader.DisplayName} reduced time by {bonusHours:0.#}h.");
                    }
                }
                else if (LeaderSelection.TrySelectLeader(vehicle, choice, choiceIndex, out LeaderSelection.LeaderSelectionResult leader))
                {
                    float bonusHours = leader.BonusHours;
                    durationHours = Mathf.Clamp(durationHours - bonusHours, definition.MinHours, definition.MaxHours);
                    leaderId = leader.LeaderId;
                    TFTVLogger.Always($"[Incidents] Leader {leader.Character.DisplayName} ({leader.Approach}) rank {leader.Rank} reduced time by {bonusHours:0.#}h.");
                }
                else
                {
                    GeoCharacter fallback = LeaderSelection.SelectFallbackLeader(vehicle);
                    leaderId = fallback?.Id ?? -1;
                }

                if (IncidentResolutionUI.GeoscapeEventCrewListPatch.TryGetSelectedApproachToken(choiceIndex, out string selectedApproachToken))
                {
                    approachTokens = selectedApproachToken;
                }

                int matchedNearbyHavenSiteId = ResolveMatchedNearbyHavenSiteId(geoscapeEvent, site);

                TimeUnit duration = TimeUnit.FromHours(durationHours);
                string timerId = ActiveTimedProblem.BuildTimerId(
                    site,
                    vehicle,
                    definition.CompletionEventId,
                    definition.CancelEventId,
                    leaderId,
                    approachTokens,
                    matchedNearbyHavenSiteId);

                GeoEventTimer timer = level.EventSystem.StartTimer(timerId, duration);
                site.ExpiringTimerAt = timer.EndAt;

                vehicle.CanRedirect = false;
                if (vehicle.Navigation != null)
                {
                    vehicle.Navigation.CancelNavigation();
                }

                ActiveByTimerId[timerId] = new ActiveTimedProblem
                {
                    TimerId = timerId,
                    CompletionEventId = definition.CompletionEventId,
                    CancelEventId = definition.CancelEventId,
                    SiteId = site.SiteId,
                    VehicleId = vehicle.VehicleID,
                    LeaderId = leaderId,
                    ApproachTokens = approachTokens,
                    MatchedNearbyHavenSiteId = matchedNearbyHavenSiteId,
                    StartAt = timer.StartAt,
                    EndAt = timer.EndAt
                };

                RefreshSiteVisual(level, site.SiteId);
                AgendaRefresh.RefreshCustomSiteTracker(site);
            }

            private static void RestoreIntroEventOnCancel(GeoscapeEvent geoscapeEvent)
            {
                GeoLevelController level = geoscapeEvent?.Context?.Level;
                GeoSite site = geoscapeEvent?.Context?.Site;
                GeoscapeEventSystem eventSystem = level?.EventSystem;

                if (eventSystem == null || site == null || string.IsNullOrEmpty(geoscapeEvent.EventID))
                {
                    return;
                }

                eventSystem.SetEventForSite(site, geoscapeEvent.EventID);
            }

            private static GeoVehicle ResolveVehicleForSite(GeoSite site)
            {
                if (site == null)
                {
                    return null;
                }

                IEnumerable<GeoVehicle> vehicles = site.GetPlayerVehiclesOnSite();
                if (vehicles == null)
                {
                    return null;
                }

                return vehicles
                    .Where(v => v != null)
                    .OrderByDescending(v => v.MaxCharacterSpace)
                    .FirstOrDefault();
            }

            private static bool IsCancelChoice(GeoEventChoice choice)
            {
                string key = choice?.Text?.LocalizationKey;
                return !string.IsNullOrEmpty(key)
                    && key.IndexOf("_CHOICE_2", StringComparison.OrdinalIgnoreCase) >= 0;
            }

            private static void ClearIntroEventState(GeoscapeEvent geoscapeEvent)
            {
                GeoLevelController level = geoscapeEvent?.Context?.Level;
                GeoSite site = geoscapeEvent?.Context?.Site;
                GeoscapeEventSystem eventSystem = level?.EventSystem;
                if (level == null || site == null || eventSystem == null)
                {
                    return;
                }

                string timerId = geoscapeEvent.EventData?.TimerID;
                if (string.IsNullOrEmpty(timerId))
                {
                    timerId = geoscapeEvent.EventID + "_TIMER";
                }

                if (eventSystem.GetTimerById(timerId) != null)
                {
                    eventSystem.RemoveTimer(timerId);
                }

                RemoveIntroObjective(level.PhoenixFaction, geoscapeEvent.EventID);
                ClearEventForSite(site, geoscapeEvent.EventID);
            }

            private static void RemoveIntroObjective(GeoPhoenixFaction phoenixFaction, string eventId)
            {
                if (phoenixFaction == null || string.IsNullOrEmpty(eventId))
                {
                    return;
                }

                EventGeoFactionObjective objective = phoenixFaction.Objectives
                    .OfType<EventGeoFactionObjective>()
                    .FirstOrDefault(o => o.EventID == eventId);

                if (objective != null)
                {
                    phoenixFaction.RemoveObjective(objective);
                }
            }

            /// <summary>
            /// Takes the intro event off the site once the incident starts, the reverse of SetEventForSite (which the cancel
            /// path uses to put it back). This used to look up GeoscapeEventSystem.RemoveEventForSite / ClearEventForSite by
            /// name; neither exists in the game (checked in 1.30 and 1.35), so the site kept the intro event.
            /// </summary>
            private static void ClearEventForSite(GeoSite site, string eventId)
            {
                if (site == null || string.IsNullOrEmpty(site.EncounterID))
                {
                    return;
                }

                // Only this incident's own intro event: anything else set on the site in the meantime is left alone.
                if (!string.IsNullOrEmpty(eventId) && site.EncounterID != eventId)
                {
                    TFTVLogger.Always($"[Incidents] {site.LocalizedSiteName} now has event {site.EncounterID}, not the intro {eventId}; left as it is");
                    return;
                }

                TFTVLogger.Always($"[Incidents] intro event {site.EncounterID} taken off {site.LocalizedSiteName}");
                site.EncounterID = null;
            }

            private static void RehydrateFromTimers(GeoscapeEventSystem eventSystem)
            {
                if (eventSystem == null)
                {
                    return;
                }

                Dictionary<string, GeoEventTimer> timers = TimersRef(eventSystem);
                if (timers == null || timers.Count == 0)
                {
                    return;
                }

                List<string> staleCompletedTimerIds = _staleCompletedBuffer;
                staleCompletedTimerIds.Clear();

                foreach (GeoEventTimer timer in timers.Values)
                {
                    if (timer == null)
                    {
                        continue;
                    }

                    if (CompletedTimerIds.Contains(timer.ID))
                    {
                        staleCompletedTimerIds.Add(timer.ID);
                        continue;
                    }

                    if (!ActiveByTimerId.ContainsKey(timer.ID)
                        && ActiveTimedProblem.TryParseFromTimer(timer, out ActiveTimedProblem active))
                    {
                        ActiveByTimerId[active.TimerId] = active;
                    }
                }

                foreach (string staleTimerId in staleCompletedTimerIds)
                {
                    RemoveTimerIfPresent(eventSystem, staleTimerId);
                }
            }

            // Tick runs from GeoscapeEventSystem.Update, i.e. every geoscape frame, so its working
            // collections are reused rather than allocated per frame.
            private static readonly List<string> _staleCompletedBuffer = new List<string>();
            private static readonly List<string> _toCompleteBuffer = new List<string>();
            private static readonly HashSet<int> _activeSiteIdsBuffer = new HashSet<int>();
            private static readonly List<int> _obsoleteVisualsBuffer = new List<int>();

            /// <summary>
            /// The controller and range last pushed into each site's visual. SetProgression writes to
            /// renderer materials and the controller animates itself from its own Update, so the range
            /// is only pushed when the controller is new (e.g. rebuilt after a tactical mission) or the
            /// range has changed - not every frame.
            /// </summary>
            private sealed class AppliedProgression
            {
                public GeoActorProgressionVisualController Controller;
                public TimeUnit Start;
                public TimeUnit End;
            }

            private static readonly Dictionary<int, AppliedProgression> AppliedProgressionBySite = new Dictionary<int, AppliedProgression>();

            // GeoscapeEventSystem and GeoLevelController share a GameObject; resolve it once per event system.
            private static GeoscapeEventSystem _cachedLevelOwner;
            private static GeoLevelController _cachedLevel;

            private static GeoLevelController ResolveLevel(GeoscapeEventSystem eventSystem)
            {
                if (eventSystem == null)
                {
                    return null;
                }

                if (!ReferenceEquals(_cachedLevelOwner, eventSystem) || _cachedLevel == null)
                {
                    _cachedLevelOwner = eventSystem;
                    _cachedLevel = eventSystem.gameObject != null ? eventSystem.gameObject.GetComponent<GeoLevelController>() : null;
                }

                return _cachedLevel;
            }

            private static void RefreshAllVisuals(GeoLevelController level)
            {
                if (level == null || (ActiveByTimerId.Count == 0 && SiteProgressVisuals.Count == 0))
                {
                    return;
                }

                HashSet<int> activeSiteIds = _activeSiteIdsBuffer;
                activeSiteIds.Clear();
                foreach (ActiveTimedProblem active in ActiveByTimerId.Values)
                {
                    activeSiteIds.Add(active.SiteId);
                }

                foreach (int siteId in activeSiteIds)
                {
                    RefreshSiteVisual(level, siteId);
                }

                List<int> obsoleteVisuals = _obsoleteVisualsBuffer;
                obsoleteVisuals.Clear();
                foreach (int siteId in SiteProgressVisuals.Keys)
                {
                    if (!activeSiteIds.Contains(siteId))
                    {
                        obsoleteVisuals.Add(siteId);
                    }
                }

                foreach (int siteId in obsoleteVisuals)
                {
                    DestroySiteVisual(siteId);
                }
            }

            private static void RefreshSiteVisual(GeoLevelController level, int siteId)
            {
                ActiveTimedProblem active = ActiveByTimerId.Values.FirstOrDefault(v => v.SiteId == siteId);
                if (active == null)
                {
                    DestroySiteVisual(siteId);
                    return;
                }

                // Fast path, taken every frame once the visual exists: nothing to do unless the range moved.
                if (SiteProgressVisuals.TryGetValue(siteId, out GeoActorProgressionVisualController existing) && existing != null
                    && AppliedProgressionBySite.TryGetValue(siteId, out AppliedProgression applied)
                    && ReferenceEquals(applied.Controller, existing) && applied.Start == active.StartAt && applied.End == active.EndAt)
                {
                    return;
                }

                GeoSite site = level.Map.AllSites.FirstOrDefault(s => s.SiteId == siteId);
                if (site == null)
                {
                    DestroySiteVisual(siteId);
                    return;
                }

                if (!SiteProgressVisuals.TryGetValue(siteId, out GeoActorProgressionVisualController controller) || controller == null)
                {
                    GeoVehicle vehicle = level.Factions.SelectMany(f => f.Vehicles).FirstOrDefault(v => v.VehicleID == active.VehicleId);
                    GeoActorProgressionVisualController prefab = vehicle?.VehicleDef?.ExplorationVisualsPrefab;
                    if (prefab == null || site.Surface == null)
                    {
                        return;
                    }

                    controller = UnityEngine.Object.Instantiate(prefab, site.Surface);
                    if (controller == null)
                    {
                        return;
                    }

                    SiteProgressVisuals[siteId] = controller;
                }

                controller.SetProgression(active.StartAt, active.EndAt, level.Timing);
                controller.gameObject.SetActive(true);
                AppliedProgressionBySite[siteId] = new AppliedProgression { Controller = controller, Start = active.StartAt, End = active.EndAt };
            }

            private static void DestroySiteVisual(int siteId)
            {
                AppliedProgressionBySite.Remove(siteId);

                if (!SiteProgressVisuals.TryGetValue(siteId, out GeoActorProgressionVisualController controller))
                {
                    return;
                }

                SiteProgressVisuals.Remove(siteId);
                if (controller != null)
                {
                    UnityEngine.Object.Destroy(controller.gameObject);
                }
            }

            public static void Tick(GeoscapeEventSystem eventSystem)
            {
                if (!BaseReworkCheck.BaseReworkEnabled)
                {
                    return;
                }

                RehydrateFromTimers(eventSystem);

                GeoLevelController level = ResolveLevel(eventSystem);

                if(level == null) 
                {
                    return;
                }

                List<string> toComplete = _toCompleteBuffer;
                toComplete.Clear();
                foreach (KeyValuePair<string, ActiveTimedProblem> kv in ActiveByTimerId)
                {
                    GeoEventTimer timer = eventSystem.GetTimerById(kv.Key);
                    if (timer == null || kv.Value.IsExpired(level.Timing))
                    {
                        toComplete.Add(kv.Key);
                    }
                }

                foreach (string timerId in toComplete)
                {
                    CompleteTimedProblem(level, timerId);
                }

                RefreshAllVisuals(level);
            }

            public static bool TryCancelForVehicle(GeoVehicle vehicle)
            {
                if (vehicle?.GeoLevel?.EventSystem == null)
                {
                    return false;
                }

                ActiveTimedProblem active = ActiveByTimerId.Values.FirstOrDefault(v => v.VehicleId == vehicle.VehicleID);
                if (active == null)
                {
                    return false;
                }

                GeoLevelController level = vehicle.GeoLevel;
                GeoSite site = level.Map.AllSites.FirstOrDefault(s => s.SiteId == active.SiteId);

                vehicle.CanRedirect = true;
                if (site != null)
                {
                    site.ExpiringTimerAt = TimeUnit.Zero;
                }

                if (vehicle.Navigation != null)
                {
                    vehicle.Navigation.CancelNavigation();
                }

                if (level.EventSystem.GetTimerById(active.TimerId) != null)
                {
                    level.EventSystem.RemoveTimer(active.TimerId);
                }

                if (!string.IsNullOrEmpty(active.CancelEventId) && site != null)
                {
                    RememberMatchedNearbyHaven(active.CancelEventId, active.SiteId, active.VehicleId, active.MatchedNearbyHavenSiteId);

                    GeoscapeEventContext ctx = new GeoscapeEventContext(site, level.ViewerFaction, vehicle);
                    level.EventSystem.TriggerGeoscapeEvent(active.CancelEventId, ctx);
                }

                ActiveByTimerId.Remove(active.TimerId);
                DestroySiteVisual(active.SiteId);

                if (site != null)
                {
                    AgendaRefresh.RefreshCustomSiteTracker(site);
                }

                return true;
            }

            public static bool HasActiveTimedProblem(GeoVehicle vehicle)
            {
                if (vehicle == null)
                {
                    return false;
                }

                return ActiveByTimerId.Values.Any(v => v.VehicleId == vehicle.VehicleID);
            }

            internal static bool IsVehicleResolvingIncident(int vehicleId, int excludedVehicleId = -1)
            {
                if (vehicleId <= 0 || vehicleId == excludedVehicleId)
                {
                    return false;
                }

                return ActiveByTimerId.Values.Any(v => v.VehicleId == vehicleId && v.VehicleId != excludedVehicleId);
            }

            private static void CompleteTimedProblem(GeoLevelController level, string timerId)
            {
                if (level == null || string.IsNullOrEmpty(timerId))
                {
                    return;
                }

                if (CompletedTimerIds.Contains(timerId))
                {
                    TFTVLogger.Always($"[Incidents][OutcomeRecapDiag] SKIP duplicate complete timer={timerId}");
                    RemoveTimerIfPresent(level.EventSystem, timerId);
                    ActiveByTimerId.Remove(timerId);
                    return;
                }

                if (!ActiveByTimerId.TryGetValue(timerId, out ActiveTimedProblem active) || active == null)
                {
                    return;
                }

                CompletedTimerIds.Add(timerId);
                ActiveByTimerId.Remove(timerId);
                RemoveTimerIfPresent(level.EventSystem, timerId);

                GeoSite site = level.Map?.AllSites?.FirstOrDefault(s => s != null && s.SiteId == active.SiteId);

                GeoVehicle vehicle =
                    (level.PhoenixFaction?.Vehicles ?? Enumerable.Empty<GeoVehicle>())
                        .FirstOrDefault(v => v != null && v.VehicleID == active.VehicleId)
                    ?? (level.Factions ?? Enumerable.Empty<GeoFaction>())
                        .Where(f => f != null)
                        .SelectMany(f => f.Vehicles ?? Enumerable.Empty<GeoVehicle>())
                        .FirstOrDefault(v => v != null && v.VehicleID == active.VehicleId);

                if (vehicle != null)
                {
                    vehicle.CanRedirect = true;
                }

                if (site != null)
                {
                    site.ExpiringTimerAt = TimeUnit.Zero;
                }

                DestroySiteVisual(active.SiteId);

                TFTVLogger.Always($"[Incidents][OutcomeRecapDiag] COMPLETE timer={timerId} event={active.CompletionEventId} site={active.SiteId} vehicle={active.VehicleId} leaderId={active.LeaderId} tokens={active.ApproachTokens}");

                string affinityResultText = "No change";
                if (IsSuccessOutcome(active.CompletionEventId))
                {
                    affinityResultText = ApplyIncidentAffinity(level, vehicle, active);
                    TFTVLogger.Always($"[Incidents][OutcomeRecapDiag] AFFINITY result={affinityResultText}");

                    if (vehicle != null)
                    {
                        IncidentOutcomeSummaryUI.RecordIncidentSuccess(level, vehicle, active, affinityResultText);
                    }
                }

                if (!string.IsNullOrEmpty(active.CompletionEventId) && site != null && vehicle != null && level.EventSystem != null)
                {
                    RememberMatchedNearbyHaven(active.CompletionEventId, active.SiteId, active.VehicleId, active.MatchedNearbyHavenSiteId);

                    TFTVLogger.Always($"[Incidents][OutcomeRecapDiag] TRIGGER event={active.CompletionEventId}");
                    GeoscapeEventContext ctx = new GeoscapeEventContext(site, level.ViewerFaction, vehicle);

                    // Personnel rewarded by the outcome event inherit the resolving leader's
                    // affinity when the leader is rank 2+ (see PersonnelData.AddIncidentPersonnelReward).
                    GeoCharacter incidentLeader = LeaderSelection.ResolveLeader(level, vehicle, active.LeaderId);
                    PersonnelData.SetPendingIncidentRecruitAffinity(incidentLeader);

                    // Remember who resolved this incident so the outcome screen can show their portrait.
                    IncidentOutcomeSummaryUI.RecordIncidentLeader(active.CompletionEventId, active.SiteId, active.VehicleId, active.LeaderId);

                    try
                    {
                        level.EventSystem.TriggerGeoscapeEvent(active.CompletionEventId, ctx);
                    }
                    finally
                    {
                        PersonnelData.ClearPendingIncidentRecruitAffinity();
                    }
                }

                if (site != null)
                {
                    AgendaRefresh.RefreshCustomSiteTracker(site);
                }
            }

            private static bool IsSuccessOutcome(string eventId)
            {
                return !string.IsNullOrEmpty(eventId)
                    && eventId.EndsWith("_SUCCESS", StringComparison.OrdinalIgnoreCase);
            }

            private static string ApplyIncidentAffinity(GeoLevelController level, GeoVehicle vehicle, ActiveTimedProblem active)
            {
                try
                {
                    if (level == null || vehicle == null || active == null || string.IsNullOrEmpty(active.ApproachTokens))
                    {
                        return "No change";
                    }

                    GeoCharacter leader = LeaderSelection.ResolveLeader(level, vehicle, active.LeaderId);
                    if (leader?.Progression == null)
                    {
                        return "No change";
                    }

                    if (!PersonnelRestrictions.CanGainAffinities(leader))
                    {
                        TFTVLogger.Always($"[Incidents][Affinity] {leader.DisplayName} cannot gain affinities because of Just a grunt.");
                        return "No change";
                    }

                    List<LeaderSelection.AffinityApproach> approaches = LeaderSelection.ParseApproachTokens(active.ApproachTokens);
                    if (approaches.Count == 0)
                    {
                        return "No change";
                    }

                    LeaderSelection.AffinityApproach chosenApproach;
                    int targetRank;

                    if (LeaderSelection.TryGetCurrentAffinity(leader, out LeaderSelection.AffinityApproach currentApproach, out int currentRank))
                    {
                        if (!approaches.Contains(currentApproach) || currentRank >= 3)
                        {
                            return "No change";
                        }

                        chosenApproach = currentApproach;
                        targetRank = currentRank + 1;
                    }
                    else
                    {
                        // deterministic first gain from token order (M_P => Machinery)
                        chosenApproach = approaches[0];
                        targetRank = 1;
                        TFTVLogger.Always($"[Incidents][Affinity] Leader had no affinity. Deterministic pick={chosenApproach} from tokens={active.ApproachTokens}");
                    }

                    if (!LeaderSelection.TrySetAffinityRank(leader, chosenApproach, targetRank))
                    {
                        return "No change";
                    }

                    AffinityInheritance.RecordOrUpdateOperativeAffinity(leader.Id, chosenApproach, targetRank);

                    AffinityBenefitChoiceUI.RecordAffinityAward(
                        active.CompletionEventId,
                        active.SiteId,
                        active.VehicleId,
                        chosenApproach,
                        targetRank);

                    TFTVLogger.Always($"[Incidents] {leader.DisplayName} gained {chosenApproach} rank {targetRank}.");
                    return $"{chosenApproach} rank {targetRank}";
                }
                catch (Exception ex)
                {
                    TFTVLogger.Error(ex);
                    throw;
                }
            }

            

            [HarmonyPatch(typeof(GeoscapeEventSystem), "OnLevelStart")]
            internal static class GeoscapeEventSystem_OnLevelStart_Patch
            {
                static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
                private static void Postfix(GeoscapeEventSystem __instance)
                {
                    IncidentController.OnGeoscapeLevelStart(__instance);
                }
            }

            [HarmonyPatch(typeof(UIModuleSiteEncounters), "SelectChoice")]
            internal static class UIModuleSiteEncounters_SelectChoice_Patch
            {
                static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
                private static void Postfix(UIModuleSiteEncounters __instance, GeoEventChoice choice)
                {
                    IncidentController.OnChoiceResolved(__instance, choice);
                }
            }

            [HarmonyPatch(typeof(GeoscapeEventSystem), "Update")]
            internal static class GeoscapeEventSystem_Update_Patch
            {
                static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
                private static void Postfix(GeoscapeEventSystem __instance)
                {
                    IncidentController.Tick(__instance);
                }
            }

            [HarmonyPatch(typeof(MoveVehicleAbility), "GetDisabledStateInternal")]
            internal static class MoveVehicleAbility_GetDisabledStateInternal_Patch
            {
                static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
                private static void Postfix(MoveVehicleAbility __instance, ref GeoAbilityDisabledState __result)
                {
                    if (!BaseReworkCheck.BaseReworkEnabled) return;

                    GeoVehicle vehicle = __instance.Actor as GeoVehicle;
                    if (vehicle == null)
                    {
                        return;
                    }

                    if (IncidentController.HasActiveTimedProblem(vehicle))
                    {
                        // Allow selecting move: the actual activation patch performs cancellation first.
                        __result = GeoAbilityDisabledState.NotDisabled;
                    }
                }
            }

            [HarmonyPatch(typeof(MoveVehicleAbility), "ActivateInternal")]
            internal static class MoveVehicleAbility_ActivateInternal_Patch
            {
                static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
                private static void Prefix(MoveVehicleAbility __instance)
                {
                    if (!BaseReworkCheck.BaseReworkEnabled) return;

                    GeoVehicle vehicle = __instance.Actor as GeoVehicle;
                    if (vehicle == null)
                    {
                        return;
                    }

                    // Player-issued movement while operation is active is treated as explicit cancellation.
                    IncidentController.TryCancelForVehicle(vehicle);
                }
            }

            [HarmonyPatch(typeof(GeoVehicle), nameof(GeoVehicle.CanTransferBetweenContainer))]
            internal static class GeoVehicle_CanTransferBetweenContainer_BlockIncidentTransfer_Patch
            {
                static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
                private static void Postfix(GeoVehicle __instance, IGeoCharacterContainer container, ref bool __result)
                {
                    if (!__result) return;
                    if (!BaseReworkCheck.BaseReworkEnabled) return;

                    // Block transfers FROM an aircraft that is resolving an incident.
                    if (IncidentController.HasActiveTimedProblem(__instance))
                    {
                       TFTVLogger.Always($"[Incidents] Block transfer from vehicle {__instance.Name} that is resolving an incident.");
                        __result = false;
                        return;
                    }

                    // Block transfers TO an aircraft that is resolving an incident.
                    if (container is GeoVehicle targetVehicle && IncidentController.HasActiveTimedProblem(targetVehicle))
                    {
                       TFTVLogger.Always($"[Incidents] Block transfer to vehicle {__instance.Name} that is resolving an incident.");
                        __result = false;
                    }
                }
            }

            [HarmonyPatch(typeof(GeoscapeEventSystem), nameof(GeoscapeEventSystem.TriggerGeoscapeEvent))]
            internal static class GeoscapeEventSystem_TriggerGeoscapeEvent_IncidentPersonnelReward_Patch
            {
                static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
                private sealed class SameHavenTagInfo
                {
                    public int IncidentId;
                    public string FactionSuffix;

                    public SameHavenTagInfo(int incidentId, string factionSuffix)
                    {
                        IncidentId = incidentId;
                        FactionSuffix = factionSuffix;
                    }
                }

                private static readonly Dictionary<string, SameHavenTagInfo> SameHavenTagEvents =
                    new Dictionary<string, SameHavenTagInfo>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "TFTV_INCIDENT_5_AN_OUTCOME_0_SUCCESS", new SameHavenTagInfo(5, "AN") },
                        { "TFTV_INCIDENT_5_AN_OUTCOME_1_SUCCESS", new SameHavenTagInfo(5, "AN") },
                        { "TFTV_INCIDENT_19_NJ_OUTCOME_0_SUCCESS", new SameHavenTagInfo(19, "NJ") },
                        { "TFTV_INCIDENT_19_NJ_OUTCOME_1_SUCCESS", new SameHavenTagInfo(19, "NJ") }
                    };

                private static readonly HashSet<string> DoublePersonnelRewardEvents = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "TFTV_INCIDENT_5_AN_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_5_AN_OUTCOME_1_SUCCESS",
                "TFTV_INCIDENT_9_AN_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_9_AN_OUTCOME_1_SUCCESS",

                "TFTV_INCIDENT_17_NJ_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_19_NJ_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_19_NJ_OUTCOME_1_SUCCESS",
                "TFTV_INCIDENT_23_NJ_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_29_NJ_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_29_NJ_OUTCOME_1_SUCCESS",

                "TFTV_INCIDENT_32_SY_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_32_SY_OUTCOME_1_SUCCESS",
                "TFTV_INCIDENT_36_SY_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_36_SY_OUTCOME_1_SUCCESS",
                "TFTV_INCIDENT_37_SY_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_37_SY_OUTCOME_1_SUCCESS",
                "TFTV_INCIDENT_42_SY_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_42_SY_OUTCOME_1_SUCCESS",
                "TFTV_INCIDENT_43_SY_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_43_SY_OUTCOME_1_SUCCESS",
                "TFTV_INCIDENT_45_ANY_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_45_ANY_OUTCOME_1_SUCCESS",
                "TFTV_INCIDENT_46_ANY_OUTCOME_0_SUCCESS",
                "TFTV_INCIDENT_46_ANY_OUTCOME_1_SUCCESS"
            };

                private static void Postfix(string eventId, GeoscapeEventSystem __instance, GeoscapeEventContext context)
                {
                    try
                    {
                        if (!BaseReworkCheck.BaseReworkEnabled) return;

                        if (SameHavenTagEvents.TryGetValue(eventId, out SameHavenTagInfo tagInfo))
                        {
                            GeoscapeEvents.AddSameHavenSiteTag(context?.Site, tagInfo.IncidentId, tagInfo.FactionSuffix);
                        }

                        if (!TryGetIncidentRewardCount(eventId, out int count))
                        {
                            return;
                        }

                        GeoPhoenixFaction phoenixFaction = context?.Level?.PhoenixFaction
                            ?? __instance?.gameObject?.GetComponent<GeoLevelController>()?.PhoenixFaction;

                        if (phoenixFaction == null)
                        {
                            return;
                        }

                        PersonnelData.AddIncidentPersonnelReward(phoenixFaction, count);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }

                private static bool TryGetIncidentRewardCount(string eventId, out int count)
                {
                    count = 0;
                    if (string.IsNullOrEmpty(eventId))
                    {
                        return false;
                    }

                    if (!eventId.StartsWith("TFTV_INCIDENT_", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    if (eventId.IndexOf("_OUTCOME_", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        return false;
                    }

                    if (eventId.EndsWith("_SUCCESS", StringComparison.OrdinalIgnoreCase))
                    {
                        count = 2;
                        return ApplyDoublePersonnelRewardIfNeeded(eventId, ref count);
                    }

                    if (eventId.EndsWith("_FAIL", StringComparison.OrdinalIgnoreCase))
                    {
                        count = 1;
                        return ApplyDoublePersonnelRewardIfNeeded(eventId, ref count);
                    }

                    return false;
                }

                private static bool ApplyDoublePersonnelRewardIfNeeded(string eventId, ref int count)
                {
                    if (count > 0 && DoublePersonnelRewardEvents.Contains(eventId))
                    {
                        count *= 2;
                    }

                    if (TFTVVoidOmens.VoidOmensCheck[34])
                    {
                        count = Mathf.Max(1, count / 2);
                    }

                    return true;
                }
            }


            internal static void ClearStateOnStateChangeAndLoad()
            {
                if(!BaseReworkCheck.BaseReworkEnabled)
                {
                    return;      
                }

                TFTVLogger.Always("[Incidents] Clearing incident controller state on load/state change.");

                PortraitGenerator.ClearCache();
                IncidentOutcomeSummaryUI.ClearLeaderPortraitRecords();
                CompletedTimerIds.Clear();
                ActiveByTimerId.Clear();
                MatchedNearbyHavenByExactKey.Clear();
                MatchedNearbyHavenBySiteKey.Clear();

                foreach (int siteId in SiteProgressVisuals.Keys.ToList())
                {
                    DestroySiteVisual(siteId);
                }

                TFTVLogger.Always("[Incidents] Cleared incident controller state on load/state change.");
            }

            internal static List<string> CreateCompletedTimerSnapshot()
            {
                return CompletedTimerIds.ToList();
            }

            internal static void LoadCompletedTimerSnapshot(IEnumerable<string> timerIds)
            {
                CompletedTimerIds.Clear();

                if (timerIds == null)
                {
                    TFTVLogger.Always("[Incidents] Loaded completed incident timers: 0");
                    return;
                }

                foreach (string timerId in timerIds)
                {
                    if (!string.IsNullOrEmpty(timerId))
                    {
                        CompletedTimerIds.Add(timerId);
                    }
                }

                TFTVLogger.Always($"[Incidents] Loaded completed incident timers: {CompletedTimerIds.Count}");
            }

            private static void RemoveTimerIfPresent(GeoscapeEventSystem eventSystem, string timerId)
            {
                if (eventSystem == null || string.IsNullOrEmpty(timerId))
                {
                    return;
                }

                if (eventSystem.GetTimerById(timerId) != null)
                {
                    eventSystem.RemoveTimer(timerId);
                }
            }
        }
    }
}
