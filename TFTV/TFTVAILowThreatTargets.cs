using Base.AI;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using TFTV.TFTVUI.Tactical;
using UnityEngine;
using static TFTV.TFTVSuppression;

namespace TFTV
{
    /// <summary>
    /// Enemies who will barely act on their next turn are a lower priority for the AI.
    ///
    /// Vanilla scores an attack by expected damage, visible parts and a threat weight built from past fighting; no
    /// status counts. A soldier frozen by paralysis stands in the open with every part showing, so he was the best
    /// target on the board even for chip damage, and a stunned soldier (1 Action Point left next turn) scored like
    /// a healthy one. User decision 2026-12-05: stun, and paralysis at 50% or more, make a target less of a
    /// priority. Such a target's attack score is halved unless the attack is expected to kill: a sure kill is
    /// still worth taking. TFTV's squad planner has its own version of this (TFTVAISquadTasks).
    ///
    /// Suppression takes Action Points too and adds to the other two (user, 2026-12-24): what counts is all that the
    /// target will be missing. And on one that is heavily suppressed, or short of as much for any other reason, an attack
    /// that would hardly hurt is barely worth making: Orion fired three bursts, 5 HP in all, at a soldier already as
    /// suppressed as can be.
    ///
    /// An enemy whose fire, bleeding or poison will kill it before it acts isn't worth another round, not even to finish it:
    /// four Pure emptied their guns at a sniper burning to death with 59 HP left (playtest 2026-12-24).
    ///
    /// Fully paralysed enemies are left out of target lists altogether while there is anybody else to fight, and always
    /// for Phoenix, its friends, and Pandorans facing humans (TFTVArtOfCrab ParalysedCaptureTargets). The same goes for an
    /// enemy that a comrade is on its way to paralyse, and one short of three quarters of its Action Points is as little
    /// worth attacking as can be (user, 2026-12-24: nobody should have attacked Ruth once the ASPIDA was at them).
    /// </summary>
    internal static class TFTVAILowThreatTargets
    {
        internal const float ScoreFactor = 0.5f;

        /// <summary>From this share of its Action Points missing next turn there is little to fear from it.</summary>
        private const float LowThreatLoss = 0.5f;

        /// <summary>From here on it hardly matters any more, whatever the attack does.</summary>
        private const float HelplessLoss = 0.75f;

        /// <summary>What heavy suppression takes: from here on an attack has to do some real damage to be worth it.</summary>
        internal const float PinnedLoss = SuppressionSettings.HeavySuppressionPenalty;

        /// <summary>Little damage: less than this share of the target's health with every round landing.</summary>
        private const float LittleDamageShare = 0.15f;
        private const float LittleDamageFactor = 0.2f;

        /// <summary>Next to nothing: a shot weighs up to 100 times what an advance does.</summary>
        private const float DoomedFactor = 0.02f;

        private static readonly Dictionary<TacticalActorBase, bool> DoomedByFrame = new Dictionary<TacticalActorBase, bool>();
        private static readonly HashSet<TacticalActorBase> LoggedDoomed = new HashSet<TacticalActorBase>();
        private static readonly HashSet<TacticalActorBase> LoggedCrowded = new HashSet<TacticalActorBase>();
        private static int _doomedFrame;

        /// <summary>Its statuses will kill it before its next turn, and it isn't on Overwatch in the meantime.</summary>
        internal static bool WillDieAnyway(TacticalActorBase target)
        {
            if (!(target is TacticalActor actor) || !actor.IsAlive || actor.Status == null || actor.Status.HasStatus<OverwatchStatus>())
            {
                return false;
            }

            if (_doomedFrame != Time.frameCount)
            {
                _doomedFrame = Time.frameCount;
                DoomedByFrame.Clear();
            }

            if (!DoomedByFrame.TryGetValue(actor, out bool doomed))
            {
                DoomedByFrame[actor] = doomed = StatusForecast.ComingLosses(actor, beforeItActs: true).Sum(l => l.Value) >= (float)actor.CharacterStats.Health;
            }

            return doomed;
        }

        /// <summary>A grenade or launcher in place of the gun Quick Aim or Armour Break was cast for: only if the gun has no shot at all.</summary>
        private const float WrongWeaponFactor = 0.05f;

        private static readonly HashSet<TacticalActorBase> LoggedThisTurn = new HashSet<TacticalActorBase>();
        private static readonly HashSet<TacticalActorBase> LoggedParalysed = new HashSet<TacticalActorBase>();
        private static int _scaledThisTurn;

        internal static void ClearTurn()
        {
            if (_scaledThisTurn > 0)
            {
                TFTVLogger.Always($"[LowThreat] {_scaledThisTurn} attack scores at dying, stunned, paralysed or suppressed targets lowered last turn");
            }

            _scaledThisTurn = 0;
            LoggedThisTurn.Clear();
            LoggedDoomed.Clear();
            LoggedCrowded.Clear();
            LoggedShielded.Clear();
            LoggedBlasts.Clear();
            LoggedParalysed.Clear();
        }

        /// <summary>
        /// Share of its Action Points the target will be missing on its next turn. They add up: stun, paralysis and
        /// suppression each take their share of the maximum.
        /// </summary>
        internal static float ActionPointLoss(TacticalActorBase target)
        {
            return target is TacticalActor actor && actor.IsAlive && actor.Status != null
                ? Mathf.Clamp01(ParalysisLoss(actor) + StunLoss(actor) + SuppressionRuntime.GetNextTurnActionPointLossFraction(actor))
                : 0f;
        }

        /// <summary>
        /// How far an enemy can walk on its next turn. MaxMoveRange goes by the AP it has left: on the AI's turn, soldiers that
        /// had just spent theirs counted as unable to move, so nobody was "on the way" to a turret's line of fire and the
        /// technicians found no spot for it (playtest 2026-12-25).
        /// </summary>
        internal static float NextTurnReach(TacticalActorBase unit)
        {
            return unit is TacticalActor actor && actor.CharacterStats != null && actor.TacticalNav != null
                ? (float)actor.CharacterStats.ActionPoints.Max * actor.TacticalNav.DistanceToAPFactor * (1f - ActionPointLoss(actor))
                : 0f;
        }

        private static float ParalysisLoss(TacticalActor actor)
        {
            if (actor.Status.HasStatus<ParalysedStatus>())
            {
                return 1f;
            }

            ParalysisDamageOverTimeStatus paralysis = actor.Status.GetStatus<ParalysisDamageOverTimeStatus>();
            float threshold = paralysis != null ? StatusForecast.GetParalysisThreshold(paralysis) : 0f;

            // In quarter steps.
            return threshold > 0f ? Mathf.Floor(Mathf.Clamp01(paralysis.FullDamageValue / threshold) * 4f) / 4f : 0f;
        }

        private static float StunLoss(TacticalActor actor)
        {
            float loss = 0f;

            foreach (StunStatus stun in actor.Status.GetStatuses<StunStatus>())
            {
                if (stun?.StunStatusDef != null)
                {
                    loss = Mathf.Max(loss, stun.StunStatusDef.ActionPointsReduction);
                }
            }

            return loss;
        }

        /// <summary>Half its Action Points or more gone: little to fear next turn.</summary>
        internal static bool IsLowThreat(TacticalActorBase target)
        {
            return ActionPointLoss(target) >= LowThreatLoss;
        }

        private static readonly Dictionary<TacticalActor, bool> BarelyActsByFrame = new Dictionary<TacticalActor, bool>();
        private static readonly Dictionary<TacticalFaction, bool> KnowsAnotherByFrame = new Dictionary<TacticalFaction, bool>();
        private static int _barelyActsFrame;

        private static void NewFrame()
        {
            if (_barelyActsFrame != Time.frameCount)
            {
                _barelyActsFrame = Time.frameCount;
                BarelyActsByFrame.Clear();
                KnowsAnotherByFrame.Clear();
            }
        }

        /// <summary>Three quarters of its Action Points or more gone next turn, and not on Overwatch until then.</summary>
        internal static bool BarelyActs(TacticalActor actor)
        {
            NewFrame();

            if (!BarelyActsByFrame.TryGetValue(actor, out bool barely))
            {
                BarelyActsByFrame[actor] = barely = actor.IsAlive && actor.Status != null && !actor.Status.HasStatus<OverwatchStatus>()
                    && ActionPointLoss(actor) >= HelplessLoss - 0.001f;
            }

            return barely;
        }

        /// <summary>
        /// An enemy left with about 1 Action Point is no threat to anyone, so an AI side that sees somebody better leaves it
        /// be. At a fifth of the score Synedrion and the Pure still kept at Ruth, who had 1 of 4: two units were told to
        /// suppress them so that the ASPIDA could get close, turrets fired at them, and so did whoever had AP to spare (user,
        /// 2026-12-24).
        /// </summary>
        internal static bool LeftAlone(TacticalFaction faction, TacticalActorBase target)
        {
            if (faction == null || faction.IsControlledByPlayer || !(target is TacticalActor actor) || !BarelyActs(actor))
            {
                return false;
            }

            if (!KnowsAnotherByFrame.TryGetValue(faction, out bool knows))
            {
                KnowsAnotherByFrame[faction] = knows = faction.Vision.GetKnownActors(KnownState.Revealed, FactionRelation.Enemy, false)
                    .OfType<TacticalActor>().Any(a => a.IsAlive && a.Status != null && !BarelyActs(a) && !WillDieAnyway(a));
            }

            return knows;
        }

        /// <summary>
        /// Somebody to get closer to. Left at 1 Action Point by the ASPIDA, Ruth stood 5 to 9 m from the Pure and the rest of the
        /// player's squad 40 to 55 m away: every advance closed in on Ruth, whom nobody may shoot, and ten Pure milled around
        /// them for two turns once Synedrion was beaten (user, 2026-12-25). Nor is a spider drone or worm: it comes by itself.
        /// </summary>
        internal static bool WorthNearing(TacticalActor unit, TacticalActorBase target)
        {
            return unit?.TacticalFaction == null || !(target is TacticalActor enemy)
                || !(TFTVAIBlastDanger.Explodes(enemy) || LeftAlone(unit.TacticalFaction, enemy) || WillDieAnyway(enemy)
                    || TFTVArtOfCrab.TargetCulling.BadTargets.ParalysedCaptureTargets.IgnoresParalysed(unit.TacticalFaction, enemy)
                    || TFTVAISquadPlanner.LeaveToParalyser(unit, enemy));
        }

        /// <summary>
        /// Not worth blowing up on: paralysed, about to be, next to no Action Points left, or dying anyway. A drone's or worm's
        /// blast is scored apart from other attacks, so none of that counted: a drone went off on Ruth right before the ASPIDA
        /// took 3 of their 4 Action Points (user, 2026-12-25). <paramref name="log"/> says so once a turn.
        /// </summary>
        internal static bool NotWorthBlast(TacticalActor user, TacticalActorBase target, bool log = true)
        {
            if (user == null || user.IsControlledByPlayer || !(target is TacticalActor enemy))
            {
                return false;
            }

            string why = TFTVArtOfCrab.TargetCulling.BadTargets.ParalysedCaptureTargets.IgnoresParalysed(user.TacticalFaction, enemy) ? "is paralysed"
                : TFTVAISquadPlanner.LeaveToParalyser(user, enemy) ? "is about to be paralysed"
                : LeftAlone(user.TacticalFaction, enemy) ? "can hardly act"
                : WillDieAnyway(enemy) ? "will die before it acts" : null;

            if (why != null && log && LoggedBlasts.Add(enemy))
            {
                TFTVLogger.Always($"[LowThreat] {enemy.DisplayName} {why}: {user.DisplayName} doesn't count it for its blast");
            }

            return why != null;
        }

        private static readonly HashSet<TacticalActorBase> LoggedBlasts = new HashSet<TacticalActorBase>();

        private static string Why(TacticalActorBase target)
        {
            return target is TacticalActor actor
                ? $"next turn it loses {ParalysisLoss(actor):P0} AP to paralysis, {StunLoss(actor):P0} to stun, {SuppressionRuntime.GetNextTurnActionPointLossFraction(actor):P0} to suppression"
                : "";
        }

        private static readonly Dictionary<KeyValuePair<Weapon, TacticalActorBase>, bool> LittleDamageByFrame = new Dictionary<KeyValuePair<Weapon, TacticalActorBase>, bool>();
        private static int _littleDamageFrame;

        /// <summary>The attack would hardly hurt it and does nothing else to it either (paralysis, stun, fire, poison...).</summary>
        private static bool DoesLittle(Weapon weapon, TacticalActorBase target)
        {
            if (weapon?.WeaponDef == null || target == null)
            {
                return false;
            }

            if (_littleDamageFrame != Time.frameCount)
            {
                _littleDamageFrame = Time.frameCount;
                LittleDamageByFrame.Clear();
            }

            KeyValuePair<Weapon, TacticalActorBase> key = new KeyValuePair<Weapon, TacticalActorBase>(weapon, target);

            if (!LittleDamageByFrame.TryGetValue(key, out bool little))
            {
                float health = TFTVAIVehicleTargets.WorthItHealth(target);
                little = health > 0f && OnlyDamages(weapon) && TFTVAICombatAbilities.ClassSkillsAI.QuickAimShotDamage(weapon, target) < health * LittleDamageShare;
                LittleDamageByFrame[key] = little;
            }

            return little;
        }

        /// <summary>No effect besides damage and what it does to armour.</summary>
        internal static bool OnlyDamages(Weapon weapon)
        {
            var keywords = TFTVMain.Shared.SharedDamageKeywords;

            return weapon.GetDamagePayload()?.DamageKeywords?.All(k => k == null || k.Value <= 0f || k.DamageKeywordDef == keywords.DamageKeyword
                || k.DamageKeywordDef == keywords.BlastKeyword || k.DamageKeywordDef == keywords.ShreddingKeyword || k.DamageKeywordDef == keywords.PiercingKeyword) ?? false;
        }

        private static readonly Dictionary<KeyValuePair<Weapon, TacticalActorBase>, bool> KillsByFrame = new Dictionary<KeyValuePair<Weapon, TacticalActorBase>, bool>();
        private static int _killsFrame;

        /// <summary>Whether <paramref name="weapon"/> is expected to kill <paramref name="target"/> outright.</summary>
        internal static bool ExpectsKill(Weapon weapon, TacticalActorBase target)
        {
            if (weapon == null || target == null)
            {
                return false;
            }

            float health = target.Health;
            if (health <= 0f)
            {
                return false;
            }

            if (_killsFrame != Time.frameCount)
            {
                _killsFrame = Time.frameCount;
                KillsByFrame.Clear();
            }

            KeyValuePair<Weapon, TacticalActorBase> key = new KeyValuePair<Weapon, TacticalActorBase>(weapon, target);

            if (!KillsByFrame.TryGetValue(key, out bool kills))
            {
                // Vanilla's own estimate: it returns the target's max health when the damage would kill.
                KillsByFrame[key] = kills = weapon.GetDamagePayload()?.GetPayloadAiDamageScore(target) >= health;
            }

            return kills;
        }

        /// <summary>
        /// A second attack that should finish it, with room for bad luck: vanilla's estimate takes every round as a hit, and
        /// Orion emptied two bursts at a wounded sniper 28 m away without touching it (playtest 2026-12-24).
        /// </summary>
        private static bool SurelyFinishes(Weapon weapon, TacAITarget target)
        {
            if (!ExpectsKill(weapon, target.Actor))
            {
                return false;
            }

            return !TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(weapon)
                || TFTVAICombatAbilities.ClassSkillsAI.QuickAimShotDamage(weapon, target.Actor)
                    * (TFTVAIHitChance.TryFrom(weapon, target.Actor, target.Pos, PhoenixPoint.Tactical.Entities.Abilities.AttackType.Regular, out TFTVAIHitChance.Estimate estimate) ? estimate.Chance : 0f)
                    >= target.Actor.Health * TFTVAISquadPlanner.SureKill;
        }

        private const float RightNextToDistance = 6f;
        private const float RightNextToFactor = 1.5f;
        private const float ShieldedFactor = 0.15f;

        /// <summary>With drones to launch, other shots from further than this wait: getting the drones in range comes first.</summary>
        private const float DroneCarrierShotDistance = 12f;
        private const float DroneCarrierFactor = 0.2f;

        /// <summary>
        /// An enemy this close is the unit's own business, however many others have fired at it: Cytherea shot at a soldier in
        /// heavy armour behind its shield 14 m away, with a flamethrower 3 m off that had had its two attacks (user, 2026-12-24).
        /// </summary>
        internal static bool RightNextTo(TacticalActor attacker, TacticalActorBase target)
        {
            return (attacker.Pos - target.Pos).sqrMagnitude <= RightNextToDistance * RightNextToDistance;
        }

        /// <summary>What a gun's shot from there is worth given the shield in its way, how near the target is, and drones still to launch.</summary>
        private static float Situation(TacticalActor shooter, Weapon weapon, TacAITarget target)
        {
            if (weapon == null || !TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(weapon) || TFTVAICombatAbilities.SpiderDroneLauncherAI.IsLauncher(weapon))
            {
                return 1f;
            }

            float factor = 1f;

            if (TFTVVanillaFixes.Tactical.ShieldDeployedTacticalVanillaFixes.ShieldFaces(target.Actor, target.Pos))
            {
                factor *= ShieldedFactor;

                if (LoggedShielded.Add(target.Actor))
                {
                    TFTVLogger.Always($"[LowThreat] {target.Actor.DisplayName}'s shield faces {shooter.DisplayName}: shots into it score x{ShieldedFactor}");
                }
            }
            else if (RightNextTo(shooter, target.Actor))
            {
                factor *= RightNextToFactor;
            }

            if ((target.Pos - target.Actor.Pos).sqrMagnitude > DroneCarrierShotDistance * DroneCarrierShotDistance
                && CarriesDrones(shooter))
            {
                factor *= DroneCarrierFactor;
            }

            return factor;
        }

        private static readonly HashSet<TacticalActorBase> LoggedShielded = new HashSet<TacticalActorBase>();
        private static TacticalActor _carrier;
        private static bool _carries;
        private static int _carrierFrame;

        private static bool CarriesDrones(TacticalActor actor)
        {
            if (_carrier != actor || _carrierFrame != Time.frameCount)
            {
                _carrier = actor;
                _carrierFrame = Time.frameCount;
                _carries = TFTVAICombatAbilities.SpiderDroneLauncherAI.DronesReady(actor);
            }

            return _carries;
        }

        /// <summary>
        /// Each attack already made on it this turn makes it less of a target for a unit choosing for itself, so more of the
        /// other side get hurt and suppressed rather than one of them shot to pieces (user, 2026-12-24).
        /// </summary>
        private static float Crowd(IAIActor actor, TacticalActorBase target)
        {
            if (!(actor is TacticalActor attacker))
            {
                return 1f;
            }

            // Asked for every spot the unit could attack from.
            if (_crowdFrame != Time.frameCount)
            {
                _crowdFrame = Time.frameCount;
                CrowdByFrame.Clear();
            }

            KeyValuePair<TacticalActor, TacticalActorBase> key = new KeyValuePair<TacticalActor, TacticalActorBase>(attacker, target);

            if (!CrowdByFrame.TryGetValue(key, out float crowd))
            {
                CrowdByFrame[key] = crowd = TFTVAISquadPlanner.IsFocusAssignment(attacker, target) || RightNextTo(attacker, target) ? 1f
                    : TFTVAISquadPlanner.IsClearingOverwatch(attacker, target) ? 1f : TFTVAISquadPlanner.CrowdFactor(attacker, target);
            }

            return crowd;
        }

        /// <summary>It has been attacked as often as it may be this turn: this unit won't get a shot at it.</summary>
        internal static bool HadItsShare(TacticalActor attacker, TacticalActorBase target) => Crowd(attacker, target) <= 0f;

        internal static float SpreadFactor(TacticalActor attacker, TacticalActorBase target) => Crowd(attacker, target);

        private static readonly Dictionary<KeyValuePair<TacticalActor, TacticalActorBase>, float> CrowdByFrame = new Dictionary<KeyValuePair<TacticalActor, TacticalActorBase>, float>();
        private static int _crowdFrame;

        [HarmonyPatch(typeof(AIAttackPositionConsideration), nameof(AIAttackPositionConsideration.Evaluate))]
        internal static class AIAttackPositionConsideration_Evaluate_LowThreat_patch
        {
            /// <summary>It would come to nothing below: no need to look for a line of fire first, which is what takes the time.</summary>
            [HarmonyPriority(Priority.VeryHigh)]
            public static bool Prefix(IAIActor actor, IAITarget target, ref float __result)
            {
                if (!(actor is TacticalActor attacker) || !(target is TacAITarget aiTarget) || !(aiTarget.Actor is TacticalActor enemy)
                    || !(aiTarget.Equipment is Weapon weapon) || !TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(weapon))
                {
                    return true;
                }

                if (HadItsShare(attacker, enemy))
                {
                    __result = 0f;
                    LogShare(attacker, enemy);
                    return false;
                }

                if (LeftAlone(attacker.TacticalFaction, enemy) && !TFTVAITurretSpots.IsTurret(attacker) && !ExpectsKill(weapon, enemy))
                {
                    __result = 0f;
                    _scaledThisTurn++;
                    LogLeftAlone(attacker, enemy);
                    return false;
                }

                return true;
            }

            private static void LogLeftAlone(TacticalActor unit, TacticalActorBase target)
            {
                if (LoggedParalysed.Add(target))
                {
                    TFTVLogger.Always($"[LowThreat] {target.DisplayName} can hardly act ({Why(target)}): " +
                        $"{unit.DisplayName} and the others leave it alone unless they can finish it");
                }
            }

            private static void LogShare(TacticalActorBase attacker, TacticalActorBase target)
            {
                if (LoggedCrowded.Add(target))
                {
                    TFTVLogger.Always($"[LowThreat] {target.DisplayName} has had its share of attacks this turn: " +
                        $"{attacker?.DisplayName} and the others go for somebody else");
                }
            }

            public static void Postfix(IAIActor actor, IAITarget target, ref float __result)
            {
                try
                {
                    if (__result <= 0f || !(target is TacAITarget tacAITarget) || tacAITarget.Actor == null)
                    {
                        return;
                    }

                    if (actor is TacticalActor attacking && tacAITarget.Actor is TacticalActor helpless)
                    {
                        bool paralysed = TFTVArtOfCrab.TargetCulling.BadTargets.ParalysedCaptureTargets.IgnoresParalysed(attacking.TacticalFaction, helpless);

                        if (paralysed || TFTVAISquadPlanner.LeaveToParalyser(attacking, helpless))
                        {
                            __result = 0f;

                            if (LoggedParalysed.Add(helpless))
                            {
                                TFTVLogger.Always($"[LowThreat] {helpless.DisplayName} {(paralysed ? "is paralysed" : "is about to be paralysed")}: " +
                                    $"{attacking.DisplayName} and the others leave it alone");
                            }

                            return;
                        }
                    }

                    if (actor is TacticalActor unit && LeftAlone(unit.TacticalFaction, tacAITarget.Actor))
                    {
                        // Unless this finishes it. A turret can't go anywhere else.
                        __result *= SurelyFinishes(tacAITarget.Equipment as Weapon, tacAITarget) ? ScoreFactor
                            : TFTVAITurretSpots.IsTurret(unit) ? DoomedFactor : 0f;
                        _scaledThisTurn++;

                        LogLeftAlone(unit, tacAITarget.Actor);
                        return;
                    }

                    if (WillDieAnyway(tacAITarget.Actor))
                    {
                        __result *= DoomedFactor;
                        _scaledThisTurn++;

                        if (LoggedDoomed.Add(tacAITarget.Actor))
                        {
                            TFTVLogger.Always($"[LowThreat] {tacAITarget.Actor.DisplayName} will die before it acts ({(float)tacAITarget.Actor.Health:0} HP left): attacks score x{DoomedFactor}");
                        }

                        return;
                    }

                    float loss = ActionPointLoss(tacAITarget.Actor);
                    float crowd = Crowd(actor, tacAITarget.Actor);
                    Weapon weapon = tacAITarget.Equipment as Weapon;

                    if (weapon != null && actor is TacticalActor shooter && !TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(weapon)
                        && TFTVAICombatAbilities.ClassSkillsAI.HasGunSkillOn(shooter))
                    {
                        __result *= WrongWeaponFactor;
                    }

                    if (actor is TacticalActor from)
                    {
                        __result *= Situation(from, weapon, tacAITarget);
                    }

                    // A kill is worth a second attack, not a third.
                    if (crowd < 1f && (crowd <= 0f || !SurelyFinishes(weapon, tacAITarget)))
                    {
                        __result *= crowd;

                        if (crowd <= 0f)
                        {
                            LogShare(actor as TacticalActorBase, tacAITarget.Actor);
                            return;
                        }
                    }

                    if (loss < PinnedLoss)
                    {
                        return;
                    }

                    float factor = loss >= HelplessLoss || DoesLittle(weapon, tacAITarget.Actor) ? LittleDamageFactor : loss >= LowThreatLoss ? ScoreFactor : 1f;

                    if (factor >= 1f || ExpectsKill(weapon, tacAITarget.Actor))
                    {
                        return;
                    }

                    __result *= factor;
                    _scaledThisTurn++;

                    if (LoggedThisTurn.Add(tacAITarget.Actor))
                    {
                        string attacker = actor is TacticalActor tacActor ? tacActor.DisplayName : "?";
                        TFTVLogger.Always($"[LowThreat] {tacAITarget.Actor.DisplayName}: {Why(tacAITarget.Actor)}; attacks that don't kill score " +
                            $"{(loss >= LowThreatLoss ? $"x{ScoreFactor}, " : "")}x{LittleDamageFactor} when they do little or from {HelplessLoss:P0} on (first: {attacker} with {weapon?.DisplayName ?? "no weapon"}, x{factor})");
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
