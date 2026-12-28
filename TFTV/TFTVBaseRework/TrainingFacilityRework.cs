using Base.Serialization.General;
using HarmonyLib;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.Characters;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.PhoenixBases;
using PhoenixPoint.Geoscape.Entities.PhoenixBases.FacilityComponents;
using PhoenixPoint.Geoscape.Entities.Sites;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using PhoenixPoint.Tactical.Entities;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TFTV.AgendaTracker;

namespace TFTV.TFTVBaseRework
{

    public static class TrainingFacilityRework
    {
        #region Config
        private const int BaseDurationDays = 2;

        private const int SlotsPerFacility = 2;
        private const int BaseMaxTargetLevel = 4;
        private const int MinTargetLevel = 2;

        private const int SpCostPerLevel = 10;

        private const int EndurancePerLevel = 2;
        private const int WillpowerPerLevel = 1;
        private const int SpeedPerLevel = 1;

        // Extra days added per target level above MinTargetLevel.
        // Set to 0 for flat duration; increase to make higher levels take longer.
        private const float DurationPerAdditionalLevel = 2f;

        private static readonly Dictionary<string, float> DurationReductionResearch = new Dictionary<string, float>
        {
            { "NJ_Training_ResearchDef", 0.25f },
            { "PX_ProtoCivilisation1_ResearchDef", 0.25f },
        };

        private const int ComputeOccultMaxTargetLevel = 5;
        private const int ExplorationMaxTargetLevel = 6;
        #endregion

        #region Data Model (Recruit descriptor training ONLY)
        public sealed class RecruitTrainingSession
        {
            public int PersonnelId;
            public GeoCharacter Character;
            public int GeoUnitId;
            public SpecializationDef TargetSpecialization;
            public double StartHour;
            public double DurationHours;
            public int TargetLevel;
            public bool Completed;
            public int StartLevel; // fixed original level captured at queue time; never mutated afterwards.
            public int VirtualLevelAchieved; // starts at StartLevel
            public int SpPaid;
            public bool WasDismissed;

            // The research duration reduction this session's DurationHours reflects (1 = none).
            // 0 means not recorded (older saves); it is then inferred from DurationHours.
            public float DurationFactor;

            public double ProgressFraction(double currentHour)
            {
                if (Completed) return 1d;
                double elapsed = currentHour - StartHour;
                return Math.Max(0d, Math.Min(1d, elapsed / DurationHours));
            }
        }
        

        private static readonly List<RecruitTrainingSession> RecruitSessions = new List<RecruitTrainingSession>();

        // Tracks recruits whose stat gains must be applied AFTER AddRecruit (UI path).
        private static readonly Dictionary<int, int> _pendingPostRecruitStatApply = new Dictionary<int, int>();

        // Tracks cumulative level-based gains already applied.
        private static readonly Dictionary<int, int> _appliedStatLevels = new Dictionary<int, int>();
        #endregion

        #region Public API (Recruit descriptor training)

        /// <summary>
        /// Returns the SP cost for training to the given target level: 10 × (targetLevel − 1).
        /// </summary>
        public static int GetTrainingSpCost(int targetLevel)
        {
            return SpCostPerLevel * Math.Max(0, targetLevel - 1);
        }

        /// <summary>
        /// Returns the maximum target level the player may choose. Nothing raises it: the affinity
        /// exceptions in the overload below are the only way past it.
        /// </summary>
        public static int GetMaxTargetLevel(GeoPhoenixFaction faction)
        {
            return BaseMaxTargetLevel;
        }

        /// <summary>
        /// Character-aware max target level: Compute/Occult personnel can always train to 5,
        /// Exploration personnel to 6.
        /// </summary>
        public static int GetMaxTargetLevel(GeoPhoenixFaction faction, GeoCharacter character)
        {
            int baseMax = GetMaxTargetLevel(faction);

            if (character == null
                || !TFTVIncidents.LeaderSelection.TryGetCurrentAffinity(character, out TFTVIncidents.LeaderSelection.AffinityApproach approach, out _))
            {
                return baseMax;
            }

            switch (approach)
            {
                case TFTVIncidents.LeaderSelection.AffinityApproach.Compute:
                case TFTVIncidents.LeaderSelection.AffinityApproach.Occult:
                    return Math.Max(baseMax, ComputeOccultMaxTargetLevel);
                case TFTVIncidents.LeaderSelection.AffinityApproach.Exploration:
                    return Math.Max(baseMax, ExplorationMaxTargetLevel);
                default:
                    return baseMax;
            }
        }

        /// <summary>
        /// Returns the stat gains description string for a given level count (for UI display).
        /// </summary>
        /// <summary>
        /// The stat gains a given number of levels buys, for screens that show what training would
        /// leave a character with rather than describing the gain in words.
        /// </summary>
        public static void GetStatGains(int levelsGained, out int strength, out int willpower, out int speed)
        {
            int levels = Math.Max(0, levelsGained);
            strength = levels * EndurancePerLevel;
            willpower = levels * WillpowerPerLevel;
            speed = levels * SpeedPerLevel;
        }

        /// <summary>
        /// The stat gains training would actually give this character: the per-level figures, cut
        /// down so no attribute ends above the ceiling the character screen shows it against.
        /// Vanilla's stat purchase holds the same displayed value (base plus bonus) to that ceiling;
        /// training adds to the bonus, so without this it could carry an attribute past it.
        /// </summary>
        public static void GetStatGains(GeoCharacter character, int levelsGained, out int strength, out int willpower, out int speed)
        {
            GetStatGains(levelsGained, out strength, out willpower, out speed);

            CharacterProgression progression = character?.Progression;
            if (progression == null)
            {
                return;
            }

            BaseCharacterStats baseStats = character.GetProgressionBaseStats();
            strength = CapGain(strength, baseStats.Endurance + character.BonusStrength, progression.GetMaxBaseStat(CharacterBaseAttribute.Strength));
            willpower = CapGain(willpower, baseStats.Willpower + character.BonusWillpower, progression.GetMaxBaseStat(CharacterBaseAttribute.Will));
            speed = CapGain(speed, baseStats.Speed + character.BonusSpeed, progression.GetMaxBaseStat(CharacterBaseAttribute.Speed));
        }

        private static int CapGain(int gain, float current, int max)
        {
            return Math.Max(0, Math.Min(gain, max - (int)current));
        }

        public static string GetStatGainDescription(GeoCharacter character, int levelsGained)
        {
            GetStatGains(character, levelsGained, out int strength, out int willpower, out int speed);
            if (strength + willpower + speed <= 0) return BaseReworkText.Get(BaseReworkText.TrainingNoStatGains);
            return BaseReworkText.Format(BaseReworkText.TrainingStatGains, strength, willpower, speed);
        }

        public static bool QueueCharacterTraining(GeoLevelController level, GeoCharacter character, SpecializationDef spec, int chosenTargetLevel)
        {
            try
            {
                if (level == null || character == null || spec == null) return false;

                GeoPhoenixFaction faction = level.PhoenixFaction;
                if (faction == null) return false;

                int maxLevel = GetMaxTargetLevel(faction, character);
                if (chosenTargetLevel < MinTargetLevel || chosenTargetLevel > maxLevel)
                {
                    TFTVLogger.Always($"[Training] Invalid target level {chosenTargetLevel} (allowed {MinTargetLevel}-{maxLevel}).");
                    return false;
                }

                if (RecruitSessions.Any(s => s.GeoUnitId == character.Id)) return false;

                int providedSlots = CalculateProvidedTrainingSlots(faction);
                int usedSlots = RecruitSessions.Count(s => !s.Completed);
                if (usedSlots >= providedSlots) return false;

                int spCost = GetTrainingSpCost(chosenTargetLevel);
                if (faction.Skillpoints < spCost)
                {
                    TFTVLogger.Always($"[Training] Not enough SP to train {character.DisplayName}. Required={spCost}, Available={faction.Skillpoints}");
                    return false;
                }

                bool wasDismissed = PersonnelRestrictions.IsDismissedOperative(character);

                // For dismissed operatives, duration is based on levels to gain from their current level.
                // For civilians, start level is always 1.
                int startLevel = wasDismissed ? (character.LevelProgression?.Level ?? 1) : 1;

                TFTVLogger.Always($"[Training] QueueCharacterTraining: {character.DisplayName} wasDismissed={wasDismissed} currentLevel={startLevel} targetLevel={chosenTargetLevel}");

                faction.Skillpoints -= spCost;

                double currentHour = level.Timing.Now.TimeSpan.TotalHours;
                float effectiveDuration = CalculateEffectiveDurationHours(faction, chosenTargetLevel, startLevel);

                RecruitTrainingSession recruitSession = new RecruitTrainingSession
                {
                    PersonnelId = PersonnelData.GetOrCreatePersonnelId(character),
                    Character = character,
                    GeoUnitId = character.Id,
                    TargetSpecialization = spec,
                    StartHour = currentHour,
                    DurationHours = effectiveDuration,
                    TargetLevel = chosenTargetLevel,
                    Completed = false,
                    StartLevel = startLevel,
                    VirtualLevelAchieved = startLevel,
                    SpPaid = spCost,
                    WasDismissed = wasDismissed,
                    DurationFactor = GetDurationReductionFactor(faction)
                };

                RecruitSessions.Add(recruitSession);
                AgendaRefresh.RefreshRecruitTrainingTracker(character);

                TFTVLogger.Always($"[Training] Queued recruit training: {character.DisplayName} Spec={spec.name} StartLevel={startLevel} TargetLevel={chosenTargetLevel} SpPaid={spCost} WasDismissed={wasDismissed} StartHour={currentHour:0.0} DurationHours={effectiveDuration:0.0} Used/Provided={usedSlots + 1}/{providedSlots}");
                return true;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }

     

        public static List<RecruitTrainingSession> GetActiveRecruitSessions()
        {
            return RecruitSessions
                .Where(s => s != null && !s.Completed && s.Character != null)
                .ToList();
        }

        /// <summary>
        /// Trainees whose time is up and who still wait to be deployed. Same test as <see cref="IsRecruitTrainingComplete"/>,
        /// without its log line, as it is asked every frame.
        /// </summary>
        internal static IEnumerable<RecruitTrainingSession> GetEndedRecruitSessions(GeoLevelController level)
        {
            if (!BaseReworkCheck.BaseReworkEnabled || RecruitSessions.Count == 0 || level?.Timing == null)
            {
                yield break;
            }

            double currentHour = level.Timing.Now.TimeSpan.TotalHours;

            foreach (RecruitTrainingSession session in RecruitSessions)
            {
                if (session?.Character != null && (session.Completed || currentHour - session.StartHour >= session.DurationHours))
                {
                    yield return session;
                }
            }
        }

        private static void RemoveRecruitSession(RecruitTrainingSession session)
        {
            if (session == null)
            {
                return;
            }

            RecruitSessions.Remove(session);
            AgendaRefresh.RefreshRecruitTrainingTracker(session.Character);
        }

        public static RecruitTrainingSession GetRecruitSession(GeoCharacter character)
        {
            if (!BaseReworkCheck.BaseReworkEnabled)
            {
                return null;
            }

            if (character == null) return null;
            // PersonnelId 0 means "not set" - sessions restored from older code had it unset, and a
            // character with no pool record (any field operative) resolves to 0 too, so matching on it
            // handed a field operative somebody else's training session.
            int id = PersonnelData.GetPersonnelByUnitId(character.Id)?.Id ?? 0;
            return RecruitSessions.FirstOrDefault(s => s.GeoUnitId == character.Id || (id > 0 && s.PersonnelId == id));
        }

        public static double GetRecruitRemainingHours(GeoCharacter character, GeoLevelController level)
        {
            if (!BaseReworkCheck.BaseReworkEnabled) return 0d;
            var s = GetRecruitSession(character);
            if (s == null || level == null) return 0d;
            double currentHour = level.Timing.Now.TimeSpan.TotalHours;
            double remaining = (s.StartHour + s.DurationHours) - currentHour;
           // TFTVLogger.Always($"[Training] GetRecruitRemainingHours: {character.DisplayName} Remaining={remaining:0.0} CurrentHour={currentHour:0.0} StartHour={s.StartHour:0.0} DurationHours={s.DurationHours:0.0}");
            return Math.Max(0d, remaining);
        }



        public static bool IsRecruitTrainingComplete(GeoCharacter character, GeoLevelController level)
        {
            if (!BaseReworkCheck.BaseReworkEnabled)
            {
                return false;
            }

            var s = GetRecruitSession(character);
            if (character == null)
            {
                TFTVLogger.Always("[Training] IsRecruitTrainingComplete called with null descriptor.");
                return false;
            }
            if (s == null)
            {
                TFTVLogger.Always($"[Training] IsRecruitTrainingComplete: No session found for {character.DisplayName}");
                return false;
            }
            if (level == null)
            {
                TFTVLogger.Always($"[Training] IsRecruitTrainingComplete: level null for {character.DisplayName}");
                return false;
            }

            double currentHour = level.Timing.Now.TimeSpan.TotalHours;
            ForceRecruitProgressUpdate(s, currentHour);

            // Completion is purely time-based (matches GetRecruitTrainingRemainingTime/TimeUnit
            // math used by the Agenda Tracker). VirtualLevelAchieved is a derived/display value
            // only and must never gate real completion, since it can be recomputed more or less
            // frequently than the time-based check depending on caller cadence.
            bool complete = s.Completed || (currentHour - s.StartHour) >= s.DurationHours;

            TFTVLogger.Always($"[Training] Completion check for {character.DisplayName}: Completed={s.Completed} AutoComplete={complete} Hour={currentHour:0.0} StartHour={s.StartHour:0.0} DurationHours={s.DurationHours:0.0} VirtualLevel={s.VirtualLevelAchieved}/{s.TargetLevel}");
            return complete;
        }

        private static void ForceRecruitProgressUpdate(RecruitTrainingSession session, double currentHour)
        {
            try
            {
                if (session == null || session.Completed) return;

                int beforeLevel = session.VirtualLevelAchieved;
                bool beforeCompleted = session.Completed;
                ProcessRecruitSessionProgress(session, currentHour);
                if (session.VirtualLevelAchieved != beforeLevel || session.Completed != beforeCompleted)
                {
                    TFTVLogger.Always($"[Training] Progress tick (inline) Session={session.Character?.DisplayName ?? "Unknown"} Level {beforeLevel}->{session.VirtualLevelAchieved} Completed={session.Completed}");
                }
            }
            catch (Exception e) { TFTVLogger.Error(e); }
        }
        #endregion

        #region Progression
        private static void AdvanceAllTraining(GeoLevelController geoLevel, int deltaDays)
        {
            if (!BaseReworkCheck.BaseReworkEnabled)
            {
                return;
            }

            if (geoLevel?.PhoenixFaction == null || deltaDays <= 0) return;
            double currentHour = geoLevel.Timing.Now.TimeSpan.TotalHours;
            TFTVLogger.Always($"[Training] AdvanceAllTraining hour={currentHour:0.0} deltaDays={deltaDays}");

            foreach (var session in RecruitSessions.ToList())
            {
                if (session.Completed) continue;
                ProcessRecruitSessionProgress(session, currentHour);
            }

            RecruitSessions.RemoveAll(s => s.Character == null);
        }

        private static void ProcessRecruitSessionProgress(RecruitTrainingSession session, double currentHour)
        {
            try
            {
                double progress = session.ProgressFraction(currentHour);
                // Use the fixed original StartLevel captured at queue time (never re-derived from
                // the mutating VirtualLevelAchieved) so totalLevelsToGain stays constant for the
                // life of the session, regardless of how often this runs.
                int totalLevelsToGain = session.TargetLevel - session.StartLevel;
                int projectedLevel = session.StartLevel + (int)Math.Floor(progress * totalLevelsToGain);
                projectedLevel = Math.Min(session.TargetLevel, projectedLevel);

                int prevLevel = session.VirtualLevelAchieved;
                bool prevCompleted = session.Completed;

                if (projectedLevel > session.VirtualLevelAchieved)
                {
                    session.VirtualLevelAchieved = projectedLevel;
                }

                // Completion is purely time-based; VirtualLevelAchieved is a derived display value
                // and must never gate real completion (see IsRecruitTrainingComplete for rationale).
                if (progress >= 1d)
                {
                    session.Completed = true;
                    session.VirtualLevelAchieved = session.TargetLevel;
                }

                if (prevLevel != session.VirtualLevelAchieved || prevCompleted != session.Completed)
                {
                    TFTVLogger.Always($"[Training] Recruit progress: {session.Character?.DisplayName ?? "Unknown"} Level {prevLevel}->{session.VirtualLevelAchieved} Completed={session.Completed} Progress={progress:0.00} StartLevel={session.StartLevel} Target={session.TargetLevel}");
                }
            }
            catch (Exception e) { TFTVLogger.Error(e); }
        }
        #endregion

            #region Finalization

            /// <summary>
            /// Calculates the SP refund for an early finalization (levels not yet achieved).
            /// </summary>
        private static int CalculatePartialRefund(RecruitTrainingSession session, int finalLevel)
        {
            int levelsAchieved = Math.Max(0, finalLevel - 1);
            int spForAchieved = SpCostPerLevel * levelsAchieved;
            return Math.Max(0, session.SpPaid - spForAchieved);
        }

        public static GeoCharacter FinalizeRecruitTraining(GeoLevelController level, GeoCharacter character, GeoPhoenixBase targetBase, bool early = false)
        {
            try
            {
                RecruitTrainingSession session = GetRecruitSession(character);
                if (level == null || character == null || targetBase == null || session == null)
                {
                    return null;
                }

                GeoPhoenixFaction faction = level.PhoenixFaction;
                int finalLevel = early ? session.VirtualLevelAchieved : session.TargetLevel;

                // Partial refund on early finalization.
                int refund = 0;
                if (early)
                {
                    refund = CalculatePartialRefund(session, finalLevel);
                    if (refund > 0 && faction != null)
                    {
                        faction.Skillpoints += refund;
                    }
                }

                GeoCharacter operative;

                if (session.WasDismissed)
                {
                    // Dismissed operatives: reuse the existing character, apply level/stat gains,
                    // charge redeploy cost, clear marker, and relocate to targetBase.
                    operative = FinalizeDismissedOperativeTraining(level, character, targetBase, session, finalLevel, early);
                }
                else
                {
                    // Civilians: create a new operative from the civilian placeholder.
                    operative = CreateOperativeFromCivilian(level, character, targetBase, session.TargetSpecialization, finalLevel);
                }

                if (operative == null)
                {
                    // Reverse refund on failure.
                    if (refund > 0 && faction != null)
                    {
                        faction.Skillpoints -= refund;
                    }
                    return null;
                }

                session.Completed = true;
                RemoveRecruitSession(session);

                TFTVLogger.Always($"[Training] Finalized recruit training: {operative.DisplayName} Level={finalLevel} Early={early} Refund={refund} WasDismissed={session.WasDismissed}");
                return operative;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return null;
            }
        }

        /// <summary>
        /// Finalizes training for a dismissed operative by applying level/stat gains
        /// to the existing character rather than generating a new one.
        /// Charges redeploy SP cost, clears dismissed marker, and relocates to targetBase.
        /// </summary>
        private static GeoCharacter FinalizeDismissedOperativeTraining(
      GeoLevelController level,
      GeoCharacter character,
      GeoPhoenixBase targetBase,
      RecruitTrainingSession session,
      int finalLevel,
      bool early)
        {
            try
            {
                GeoPhoenixFaction phoenix = level?.PhoenixFaction;
                if (phoenix == null || character == null || targetBase == null)
                {
                    return null;
                }

                // Charge redeploy SP cost (10 * (level - 1)).
                int redeployCost = PersonnelRestrictions.GetRedeployCost(character);
                if (phoenix.Skillpoints < redeployCost)
                {
                    TFTVLogger.Always($"[Training] Not enough SP to redeploy dismissed operative {character.DisplayName}. Required={redeployCost}, Available={phoenix.Skillpoints}");
                    return null;
                }
                if (redeployCost > 0)
                {
                    phoenix.Skillpoints -= redeployCost;
                }

                int originalLevel = character.LevelProgression?.Level ?? 1;
                TFTVLogger.Always($"[Training] FinalizeDismissed: {character.DisplayName} originalLevel={originalLevel} finalLevel={finalLevel} early={early}");
                TFTVLogger.Always($"[Training] FinalizeDismissed: _appliedStatLevels has entry={_appliedStatLevels.ContainsKey(character.Id)} value={(_appliedStatLevels.TryGetValue(character.Id, out var dbg) ? dbg : -1)}");

                // Only apply gains for levels above the operative's original level.
                if (finalLevel > originalLevel)
                {
                    character.LevelProgression?.SetLevel(finalLevel);

                    // Seed _appliedStatLevels so ApplyCumulativeLevelGains only applies the delta
                    // (levels gained during training, not all levels since level 1).
                    int currentApplied = _appliedStatLevels.TryGetValue(character.Id, out var existing) ? existing : 0;
                    int seedValue = Math.Max(currentApplied, originalLevel - 1);
                    TFTVLogger.Always($"[Training] FinalizeDismissed: seeding _appliedStatLevels[{character.Id}] = {seedValue} (was {currentApplied}, originalLevel-1={originalLevel - 1})");
                    _appliedStatLevels[character.Id] = seedValue;

                    ApplyCumulativeLevelGains(character, finalLevel);
                }
                else
                {
                    TFTVLogger.Always($"[Training] FinalizeDismissed: no level/stat gains needed (finalLevel={finalLevel} <= originalLevel={originalLevel})");
                }

                // Clear dismissed marker (both early and full completion deploy the operative).
                PersonnelRestrictions.ClearDismissedOperative(character);
                GeoCharacterFilter.HiddenOperativeMarkerFilter.RemoveHiddenMarker(character);
                PersonnelDismissal.ResetPreferredLoadout(phoenix, character);

                // Relocate to the player-chosen base.
                GeoPhoenixBase currentBase = phoenix.Bases.FirstOrDefault(b => b.Site.GetAllCharacters().Any(c => c == character));
                if (currentBase != null && currentBase != targetBase)
                {
                    currentBase.Site.RemoveCharacter(character);
                    targetBase.Site.AddCharacter(character);
                    TFTVLogger.Always($"[Training] Relocated {character.DisplayName} from {currentBase.Site?.LocalizedSiteName} to {targetBase.Site?.LocalizedSiteName}");
                }
                else if (currentBase == null)
                {
                    targetBase.Site.AddCharacter(character);
                    TFTVLogger.Always($"[Training] Placed {character.DisplayName} at {targetBase.Site?.LocalizedSiteName}");
                }

                TFTVLogger.Always($"[Training] Dismissed operative finalized: {character.DisplayName} OriginalLevel={originalLevel} FinalLevel={finalLevel} Early={early} RedeployCost={redeployCost}");
                return character;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return null;
            }
        }
        public static GeoCharacter FinalizeRecruitTrainingForUI(GeoLevelController level, GeoCharacter character, bool early)
        {
            try
            {
                if (level == null || character == null)
                {
                    return null;
                }

                RecruitTrainingSession session = GetRecruitSession(character);
                if (session == null)
                {
                    TFTVLogger.Always($"[Training] FinalizeForUI: no session found for {character.DisplayName}");
                    return null;
                }

                GeoPhoenixBase targetBase = level.PhoenixFaction?.Bases?.FirstOrDefault();
                if (targetBase == null)
                {
                    return null;
                }

                GeoPhoenixFaction faction = level.PhoenixFaction;
                int finalLevel = early ? session.VirtualLevelAchieved : session.TargetLevel;

                // Partial refund on early finalization.
                int refund = 0;
                if (early)
                {
                    refund = CalculatePartialRefund(session, finalLevel);
                    if (refund > 0 && faction != null)
                    {
                        faction.Skillpoints += refund;
                    }
                }

                GeoCharacter operative;

                if (session.WasDismissed)
                {
                    operative = FinalizeDismissedOperativeTraining(level, character, targetBase, session, finalLevel, early);
                }
                else
                {
                    operative = CreateOperativeFromCivilian(level, character, targetBase, session.TargetSpecialization, finalLevel);
                }

                if (operative == null)
                {
                    if (refund > 0 && faction != null)
                    {
                        faction.Skillpoints -= refund;
                    }
                    return null;
                }

                session.Completed = true;
                RemoveRecruitSession(session);

                TFTVLogger.Always($"[Training] FinalizeForUI prepared operative: {operative.DisplayName} Level={finalLevel} Early={early} Refund={refund} WasDismissed={session.WasDismissed}");
                return operative;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return null;
            }
        }
        #endregion

        #region Helpers / Internal
        private static float CalculateEffectiveDurationHours(GeoPhoenixFaction faction, int targetLevel, int startLevel = 1)
        {
            float durationHours = GetBaseDurationHours(targetLevel, startLevel) * GetDurationReductionFactor(faction);
            TFTVLogger.Always($"[Training] CalculateEffectiveDurationHours: targetLevel={targetLevel} startLevel={startLevel} durationHours={durationHours:0.0}");
            return durationHours;
        }

        private static float GetBaseDurationHours(int targetLevel, int startLevel)
        {
            int levelsToGain = Math.Max(1, targetLevel - startLevel);
            return DurationPerAdditionalLevel * 24f * levelsToGain;
        }

        /// <summary>The product of the duration reductions from the researches completed so far.</summary>
        private static float GetDurationReductionFactor(GeoPhoenixFaction faction)
        {
            float factor = 1f;
            if (faction?.Research != null)
            {
                foreach (var kv in DurationReductionResearch)
                {
                    if (faction.Research.HasCompleted(kv.Key)) factor *= (1f - kv.Value);
                }
            }
            return factor;
        }

        /// <summary>
        /// Gives training already under way the benefit of a duration-reducing research completed since
        /// it started (New Jericho Combat Training, Proto-Civilisation). Only the time still to go is
        /// shortened - by the same proportion a new session would get - and the time already trained
        /// stands.
        ///
        /// Sessions from saves made before the factor was recorded have it inferred from their stored
        /// duration against the base for their levels, which is exactly what it was computed from.
        /// </summary>
        internal static void ApplyResearchSpeedupToActiveTraining(GeoLevelController level)
        {
            try
            {
                GeoPhoenixFaction faction = level?.PhoenixFaction;
                if (!BaseReworkCheck.BaseReworkEnabled || faction == null || RecruitSessions.Count == 0)
                {
                    return;
                }

                float current = GetDurationReductionFactor(faction);
                double currentHour = level.Timing.Now.TimeSpan.TotalHours;

                foreach (RecruitTrainingSession session in RecruitSessions)
                {
                    if (session == null || session.Completed || session.DurationHours <= 0d)
                    {
                        continue;
                    }

                    float applied = session.DurationFactor;
                    if (applied <= 0f)
                    {
                        float baseHours = GetBaseDurationHours(session.TargetLevel, session.StartLevel);
                        applied = baseHours > 0f ? Math.Max(0.01f, Math.Min(1f, (float)(session.DurationHours / baseHours))) : 1f;
                    }

                    if (current >= applied - 0.0001f)
                    {
                        session.DurationFactor = applied;
                        continue;
                    }

                    double remaining = session.StartHour + session.DurationHours - currentHour;
                    if (remaining > 0d)
                    {
                        double shortened = remaining * (current / applied);
                        session.DurationHours = (currentHour - session.StartHour) + shortened;

                        TFTVLogger.Always($"[Training] Research speedup for {session.Character?.DisplayName}: " +
                            $"{remaining:0.0}h left -> {shortened:0.0}h (factor {applied:0.###} -> {current:0.###}).");
                    }

                    session.DurationFactor = current;
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        internal static bool IsValidFacility(GeoPhoenixFacility facility)
        {
            if (facility?.Def == null) return false;
            return facility.GetComponent<ExperienceFacilityComponent>() != null &&
                   facility.State == GeoPhoenixFacility.FacilityState.Functioning &&
                   facility.IsPowered;
        }

        private static int CalculateProvidedTrainingSlots(GeoPhoenixFaction faction)
        {
            if (faction?.Bases == null) return 0;

            int facilityCount = faction.Bases
                .Where(b => b?.Layout != null)
                .SelectMany(b => b.Layout.Facilities)
                .Count(IsValidFacility);

            return facilityCount * SlotsPerFacility;
        }

        private static int CalculateUsedTrainingSlots() => RecruitSessions.Count(s => !s.Completed);

        private static TacCharacterDef ResolveTemplateForSpecialization(GeoPhoenixFaction faction, SpecializationDef specialization)
        {
            try
            {
                if (faction?.UnlockedUnitTemplates == null || specialization?.ClassTag == null)
                {
                    return null;
                }

                return faction.UnlockedUnitTemplates
                    .Where(t => t != null && !t.IsVehicle && !t.IsMutog)
                    .FirstOrDefault(t => t.Data != null
                        && t.Data.GameTags != null
                        && t.Data.GameTags.Contains(specialization.ClassTag));
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return null;
            }
        }

        private static void ApplyRecruitDifficultyParametersToDescriptor(
            GeoLevelController level,
            GeoUnitDescriptor descriptor)
        {
            try
            {
                if (level?.CharacterGenerator == null || descriptor == null)
                {
                    return;
                }

                level.CharacterGenerator.ApplyRecruitDifficultyParameters(descriptor);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static GeoUnitDescriptor GenerateOperativeDescriptor(
            GeoLevelController level,
            GeoPhoenixFaction faction,
            SpecializationDef specialization)
        {
            try
            {
                TacCharacterDef template = ResolveTemplateForSpecialization(faction, specialization);
                if (level?.CharacterGenerator == null || faction == null || template == null)
                {
                    return null;
                }

                MethodInfo generateUnit = AccessTools.Method(
                    level.CharacterGenerator.GetType(),
                    "GenerateUnit",
                    new[] { typeof(GeoFaction), typeof(TacCharacterDef) });

                if (generateUnit == null)
                {
                    return null;
                }

                GeoUnitDescriptor descriptor = generateUnit.Invoke(
                    level.CharacterGenerator,
                    new object[] { faction, template }) as GeoUnitDescriptor;

                if (descriptor == null)
                {
                    return null;
                }

                ApplyRecruitDifficultyParametersToDescriptor(level, descriptor);
                return descriptor;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return null;
            }
        }

        private static void RemoveCivilianPlaceholder(GeoPhoenixFaction faction, GeoCharacter civilian)
        {
            try
            {
                if (faction == null || civilian == null)
                {
                    return;
                }

                faction.RemoveCharacter(civilian);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static GeoCharacter CreateOperativeFromCivilian(
            GeoLevelController level,
            GeoCharacter civilian,
            GeoPhoenixBase targetBase,
            SpecializationDef specialization,
            int finalLevel)
        {
            try
            {
                GeoPhoenixFaction phoenix = level?.PhoenixFaction;
                if (level == null || phoenix == null || civilian == null || targetBase == null || specialization == null)
                {
                    return null;
                }

                GeoUnitDescriptor descriptor = GenerateOperativeDescriptor(level, phoenix, specialization);
                if (descriptor == null)
                {
                    TFTVLogger.Always($"[Training] Failed to generate operative descriptor for {specialization?.name ?? "UnknownSpec"}.");
                    return null;
                }

                GeoCharacter operative = level.CreateCharacterFromDescriptor(descriptor);
                if (operative == null)
                {
                    return null;
                }

                if (civilian.Identity != null && operative.Identity != null)
                {
                    operative.Identity.CopyFrom(civilian.Identity, CharacterIdentity.EmptyReplaceOperation.Default);
                }

                if (finalLevel > 1)
                {
                    operative.LevelProgression?.SetLevel(finalLevel);
                }

                phoenix.AddRecruit(operative, targetBase.Site);
                ApplyCumulativeLevelGains(operative, finalLevel);
                GeoCharacterFilter.HiddenOperativeMarkerFilter.RemoveHiddenMarker(operative);

                // Carry the civilian's affinity over to the newly created operative
                // (only Identity is copied above; abilities are not).
                if (TFTVIncidents.LeaderSelection.TryGetCurrentAffinity(civilian, out TFTVIncidents.LeaderSelection.AffinityApproach affinityApproach, out int affinityRank)
                    && TFTVIncidents.LeaderSelection.TrySetAffinityRank(operative, affinityApproach, affinityRank))
                {
                    TFTVIncidents.AffinityInheritance.RecordOrUpdateOperativeAffinity(operative.Id, affinityApproach, affinityRank);
                    TFTVIncidents.AffinityInheritance.RemoveOperativeAffinity(civilian.Id);
                    TFTVLogger.Always($"[Training] Transferred {affinityApproach} rank {affinityRank} from civilian to operative {operative.DisplayName}.");
                }

                RemoveCivilianPlaceholder(phoenix, civilian);

                return operative;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return null;
            }
        }
        #endregion

        #region Public Helper API
        public static float GetEffectiveDurationHours(GeoPhoenixFaction faction, int targetLevel, int startLevel = 1)
    => CalculateEffectiveDurationHours(faction, targetLevel, startLevel);

        public static int GetProvidedTrainingSlots(GeoPhoenixFaction faction) => CalculateProvidedTrainingSlots(faction);
        public static int GetUsedTrainingSlots() => CalculateUsedTrainingSlots();

        #endregion

        #region Cumulative Stat Gains
        private static void ApplyCumulativeLevelGains(GeoCharacter character, int finalLevel)
        {
            try
            {
                if (character?.CharacterStats == null) return;

                int targetAppliedLevels = Math.Max(0, finalLevel - 1);
                int alreadyApplied = _appliedStatLevels.TryGetValue(character.Id, out var a) ? a : 0;
                int remainingLevels = targetAppliedLevels - alreadyApplied;
                if (remainingLevels <= 0)
                {
                    TFTVLogger.Always($"[Training] Stat gains skipped for {character.DisplayName}: alreadyApplied={alreadyApplied}, target={targetAppliedLevels}");
                    return;
                }

                GetStatGains(character, remainingLevels, out int bonusEndurance, out int bonusWill, out int bonusSpeed);

                character.BonusStrength += bonusEndurance;
                character.BonusWillpower += bonusWill;
                character.BonusSpeed += bonusSpeed;

                _appliedStatLevels[character.Id] = targetAppliedLevels;

                RefreshCharacterStats(character);

                TFTVLogger.Always($"[Training] Applied training bonuses to {character.DisplayName}: +" +
                                  $"{bonusEndurance} END +" +
                                  $"{bonusWill} WILL +" +
                                  $"{bonusSpeed} SPD (final level {finalLevel}, cumulative levels {targetAppliedLevels})");
            }
            catch (Exception e) { TFTVLogger.Error(e); }
        }

        private static void RefreshCharacterStats(GeoCharacter character)
        {
            try
            {
                if (character == null) return;
                var m = typeof(GeoCharacter).GetMethod("UpdateStats", BindingFlags.Instance | BindingFlags.NonPublic);
                if (m != null)
                {
                    m.Invoke(character, new object[] { false });
                }
            }
            catch (Exception e) { TFTVLogger.Error(e); }
        }
        #endregion

        #region Clear
        public static void ClearAllSessions()
        {
            try
            {
                RecruitSessions.Clear();
                // Keyed by GeoCharacter.Id, which a loaded save restores and a new game restarts at 1:
                // stale entries would make later trainees skip their stat gains.
                _appliedStatLevels.Clear();
                _pendingPostRecruitStatApply.Clear();
            }
            catch (Exception e) { TFTVLogger.Error(e); }
        }
        #endregion

        #region Personnel Management (Immediate hires)
        public static GeoCharacter PromoteCivilianToOperative(
            GeoLevelController level,
            GeoCharacter character,
            GeoPhoenixBase targetBase,
            SpecializationDef mainClass)
        {
            try
            {
                if (PersonnelRestrictions.IsDismissedOperative(character))
                {
                    return null;
                }

                return CreateOperativeFromCivilian(level, character, targetBase, mainClass, 1);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return null;
            }
        }

        public static GeoCharacter RedeployDismissedOperative(
            GeoLevelController level,
            GeoCharacter character,
            GeoPhoenixBase targetBase)
        {
            try
            {
                if (level == null || character == null || targetBase == null)
                {
                    return null;
                }

                GeoPhoenixFaction phoenix = level.PhoenixFaction;
                if (phoenix == null || !PersonnelRestrictions.IsDismissedOperative(character))
                {
                    return null;
                }

                int cost = PersonnelRestrictions.GetRedeployCost(character);
                if (phoenix.Skillpoints < cost)
                {
                    TFTVLogger.Always($"[Training] Not enough shared skill points to redeploy {character.DisplayName}. Required={cost}, Available={phoenix.Skillpoints}");
                    return null;
                }

                if (cost > 0)
                {
                    phoenix.Skillpoints -= cost;
                }

                GeoCharacterFilter.HiddenOperativeMarkerFilter.RemoveHiddenMarker(character);
                PersonnelRestrictions.ClearDismissedOperative(character);
                PersonnelDismissal.ResetPreferredLoadout(phoenix, character);

                if (!targetBase.Site.GetAllCharacters().Any(c => c == character))
                {
                    GeoPhoenixBase currentBase = phoenix.Bases.FirstOrDefault(b => b.Site.GetAllCharacters().Any(c => c == character));
                    // Remove first: every add or remove also creates or drops the replenish loadout,
                    // so the other order leaves the operative with none.
                    currentBase?.Site.RemoveCharacter(character);
                    targetBase.Site.AddCharacter(character);
                    TFTVLogger.Always($"[Training] Redeployed {character?.DisplayName} from {currentBase?.Site?.LocalizedSiteName} to {targetBase?.Site?.LocalizedSiteName} at a cost of {cost} skill points.");
                }
                else
                {
                    TFTVLogger.Always($"[Training] {character?.DisplayName} redeployed at {targetBase?.Site?.LocalizedSiteName} at a cost of {cost} skill points.");
                }

                return character;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return null;
            }
        }
        #endregion

        #region Harmony Patches

        internal static void DailyUpdateTraining(GeoLevelController level)
        {
            if (!BaseReworkCheck.BaseReworkEnabled)
            {
                return;
            }

            ApplyResearchSpeedupToActiveTraining(level);

            try { AdvanceAllTraining(level, 1); }
            catch (Exception e) { TFTVLogger.Error(e); }
        }

        [HarmonyPatch(typeof(GeoPhoenixFaction), "AddRecruit")]
        internal static class GeoPhoenixFaction_AddRecruit_TrainingStats_Postfix
        {
            static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
            private static void Postfix(GeoPhoenixFaction __instance, GeoCharacter recruit, IGeoCharacterContainer toContainer)
            {
                if (!BaseReworkCheck.BaseReworkEnabled)
                {
                    return;
                }

                try { TryApplyDeferredTrainingStats(recruit); }
                catch (Exception e) { TFTVLogger.Error(e); }
            }
        }

        public static void TryApplyDeferredTrainingStats(GeoCharacter recruit)
        {
            try
            {
                if (!BaseReworkCheck.BaseReworkEnabled)
                {
                    return;
                }

                if (recruit == null) return;
                if (_pendingPostRecruitStatApply.TryGetValue(recruit.Id, out int finalLevel))
                {
                    ApplyCumulativeLevelGains(recruit, finalLevel);
                    _pendingPostRecruitStatApply.Remove(recruit.Id);
                    TFTVLogger.Always($"[Training] Deferred stat gains applied to {recruit.DisplayName} (Level {finalLevel}) via {nameof(TryApplyDeferredTrainingStats)}.");
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        internal static void DailyUpdateTrainingDeferredFallback(GeoLevelController level)
        {
            try
            {
                if (!BaseReworkCheck.BaseReworkEnabled)
                {
                    return;
                }

                if (_pendingPostRecruitStatApply.Count == 0) return;
                foreach (var soldier in level?.PhoenixFaction?.Characters ?? Enumerable.Empty<GeoCharacter>())
                {
                    if (_pendingPostRecruitStatApply.ContainsKey(soldier.Id))
                    {
                        TFTVLogger.Always($"[Training] Fallback daily scan applying deferred stats to {soldier.DisplayName}.");
                        TryApplyDeferredTrainingStats(soldier);
                    }
                }
            }
            catch (Exception e) { TFTVLogger.Error(e); }
        }

        #endregion

        [HarmonyPatch(typeof(PostmissionReplenishManager), "AddPreferredLoadout")]
        internal static class TFTV_PostmissionReplenishManager_AddPreferredLoadout_Patch
        {
            static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
            private static readonly FieldInfo PreferredLoadoutsField = AccessTools.Field(typeof(PostmissionReplenishManager), "_preferredLoadouts");
            private static readonly MethodInfo UpdatePreferredLoadoutMethod = AccessTools.Method(typeof(PostmissionReplenishManager), "UpdatePreferredLoadout");

            public static bool Prefix(PostmissionReplenishManager __instance, GeoCharacter character)
            {
                try
                {
                    if (!BaseReworkCheck.BaseReworkEnabled)
                    {
                        return true;
                    }

                    if (PreferredLoadoutsField?.GetValue(__instance) is IDictionary preferredLoadouts && character != null)
                    {
                        bool alreadyRegistered = preferredLoadouts.Keys.Cast<object>().Any(key =>
                        {
                            if (key == null)
                            {
                                return false;
                            }

                            if (ReferenceEquals(key, character))
                            {
                                return true;
                            }

                            if (key is GeoCharacter geoCharacter)
                            {
                                return ReferenceEquals(geoCharacter, character);
                            }

                            if (key is string stringKey)
                            {
                                return stringKey.Equals(character.Id.ToString(), StringComparison.OrdinalIgnoreCase);
                            }

                            return false;
                        });

                        if (alreadyRegistered)
                        {
                            if (UpdatePreferredLoadoutMethod != null && UpdatePreferredLoadoutMethod.GetParameters().Length == 1)
                            {
                                UpdatePreferredLoadoutMethod.Invoke(__instance, new object[] { character });
                            }

                            return false;
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                return true;
            }
        }

        #region Recruit Training Sessions - Save/Load
        [SerializeType(SerializeMembersByDefault = SerializeMembersType.SerializeAll)]
        public sealed class RecruitTrainingSessionSave
        {
            public int GeoUnitId;
            public string CharacterName;
            public string MainSpecName;
            public double StartHour;
            public double DurationHours;
            public int TargetLevel;
            public bool Completed;
            public int VirtualLevelAchieved; // starts at 1
            public int SpPaid;
            public bool WasDismissed;
            public int StartLevel; // added later: 0 in older saves, reconstructed on load
            public float DurationFactor; // added later: 0 in older saves, inferred when next needed
        }

        public static List<RecruitTrainingSessionSave> CreateRecruitSessionsSnapshot()
        {
            var list = new List<RecruitTrainingSessionSave>();
            foreach (var s in RecruitSessions)
            {
                list.Add(new RecruitTrainingSessionSave
                {
                    GeoUnitId = s.GeoUnitId,
                    MainSpecName = s.TargetSpecialization?.name,
                    StartHour = s.StartHour,
                    DurationHours = s.DurationHours,
                    TargetLevel = s.TargetLevel,
                    VirtualLevelAchieved = s.VirtualLevelAchieved,
                    Completed = s.Completed,
                    SpPaid = s.SpPaid,
                    WasDismissed = s.WasDismissed,
                    StartLevel = s.StartLevel,
                    DurationFactor = s.DurationFactor
                });
            }
            return list;
        }

        public static void LoadRecruitSessionsSnapshot(GeoLevelController level, IEnumerable<RecruitTrainingSessionSave> snapshot)
        {
            if (level?.PhoenixFaction == null || snapshot == null) return;

            TFTVLogger.Always($"[Training] Loading {snapshot.Count()} recruit sessions.");

            foreach (var save in snapshot)
            {
                try
                {
                    GeoCharacter character = level.PhoenixFaction?.Characters?.FirstOrDefault(s => s.Id == save.GeoUnitId);

                    if (character == null)
                    {
                        // The trainee no longer exists, so there is nothing to finish training. Dropping
                        // the session is the only sensible outcome; it used to throw here instead.
                        TFTVLogger.Always($"[Training] Skipping saved training session for unit {save.GeoUnitId}: " +
                            $"no such character in the Phoenix faction (Completed={save.Completed}, Target={save.MainSpecName} {save.TargetLevel}).");
                        continue;
                    }

                    SpecializationDef spec = null;
                    if (!string.IsNullOrEmpty(save.MainSpecName))
                    {
                        try { spec = TFTVMain.Main.DefCache.GetDef<SpecializationDef>(save.MainSpecName); } catch { }
                    }

                    RecruitSessions.Add(new RecruitTrainingSession
                    {
                        PersonnelId = character.Id,
                        Character = character,
                        GeoUnitId = character.Id,
                        TargetSpecialization = spec,
                        StartHour = save.StartHour,
                        DurationHours = save.DurationHours,
                        TargetLevel = save.TargetLevel,
                        VirtualLevelAchieved = save.VirtualLevelAchieved,
                        Completed = save.Completed,
                        SpPaid = save.SpPaid,
                        WasDismissed = save.WasDismissed,
                        // Older saves lack StartLevel. It is reconstructable: civilians start at 1, and a dismissed
                        // operative keeps its original level until the training is finalized.
                        StartLevel = save.StartLevel > 0
                            ? save.StartLevel
                            : (save.WasDismissed ? (character.LevelProgression?.Level ?? 1) : 1),
                        DurationFactor = save.DurationFactor
                    });

                    TFTVLogger.Always($"[Training] Session restored: PersonnelId={character.Id} {character.DisplayName} TargetLevel={save.TargetLevel} SpPaid={save.SpPaid} WasDismissed={save.WasDismissed} Completed={save.Completed}");
                }
                catch (Exception e) { TFTVLogger.Error(e); }
            }

            // Research completed while these were running, before this was applied live.
            ApplyResearchSpeedupToActiveTraining(level);
        }
        #endregion

        #region Class Availability (Research-Gated)

        private const string AssaultSpecDefId = "AssaultSpecializationDef";
        private const string HeavySpecDefId = "HeavySpecializationDef";
        private const string SniperSpecDefId = "SniperSpecializationDef";
        private const string InfiltratorSpecDefId = "InfiltratorSpecializationDef";
        private const string PriestSpecDefId = "PriestSpecializationDef";
        private const string BerserkerSpecDefId = "BerserkerSpecializationDef";
        private const string TechnicianSpecDefId = "TechnicianSpecializationDef";

        private const string InfiltratorResearchId = "SYN_InfiltratorTech_ResearchDef";
        private const string PriestResearchId = "ANU_AnuPriest_ResearchDef";
        private const string BerserkerResearchId = "ANU_Berserker_ResearchDef";
        private const string TechnicianResearchId = "NJ_Technician_ResearchDef";

        /// <summary>
        /// Returns the set of SpecializationDefs the player can train right now based on completed research.
        /// Always includes Assault, Heavy, Sniper; adds others if their research is completed.
        /// </summary>
        public static IReadOnlyList<SpecializationDef> GetAvailableTrainingSpecializations(GeoPhoenixFaction faction)
        {
            var list = new List<SpecializationDef>();
            if (faction?.GeoLevel == null) return list;

            var defCache = TFTVMain.Main.DefCache;

            void TryAdd(string defId)
            {
                try
                {
                    var def = defCache.GetDef<SpecializationDef>(defId);
                    if (def != null && !list.Contains(def))
                    {
                        list.Add(def);
                    }
                }
                catch { /* ignore missing defs */ }
            }

            TryAdd(AssaultSpecDefId);
            TryAdd(HeavySpecDefId);
            TryAdd(SniperSpecDefId);

            var research = faction.Research;
            if (research != null)
            {
                if (research.HasCompleted(InfiltratorResearchId)) TryAdd(InfiltratorSpecDefId);
                if (research.HasCompleted(PriestResearchId)) TryAdd(PriestSpecDefId);
                if (research.HasCompleted(BerserkerResearchId)) TryAdd(BerserkerSpecDefId);
                if (research.HasCompleted(TechnicianResearchId)) TryAdd(TechnicianSpecDefId);
            }

            return list;
        }

        /// <summary>
        /// Queues training automatically picking a valid facility with a free slot; player supplies class and target level.
        /// Returns true on success.
        /// </summary>
        public static bool QueueCharacterTrainingAutoFacility(GeoLevelController level, GeoCharacter character, SpecializationDef spec, int chosenTargetLevel)
        {
            try
            {
                if (level == null || character == null || spec == null) return false;

                // Validate specialization is currently allowed.
                var allowed = GetAvailableTrainingSpecializations(level.PhoenixFaction);
                if (!allowed.Contains(spec))
                {
                    TFTVLogger.Always($"[Training] Spec {spec.name} not available via research gating.");
                    return false;
                }

                int providedSlots = CalculateProvidedTrainingSlots(level.PhoenixFaction);
                int usedSlots = CalculateUsedTrainingSlots();
                if (usedSlots >= providedSlots)
                {
                    TFTVLogger.Always("[Training] No available training facility slot found.");
                    return false;
                }

                return QueueCharacterTraining(level, character, spec, chosenTargetLevel);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }
        #endregion
    }
}