using Base.AI;
using Base.AI.Defs;
using Base.Core;
using Base.Entities.Effects;
using Base.Entities.Statuses;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.AI.TargetGenerators;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.DamageKeywords;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.Mist;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TFTV.Tactical.Entities.Statuses;
using TFTV.TFTVUI.Tactical;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// The plan of the turn (user design, 2026-12-24): before anyone acts, the whole side is looked over and each unit
    /// is given a task, instead of every unit deciding alone.
    ///
    /// 1. Units: who can act and do something useful. Paralysed, panicked and fleeing units, snipers backing off and
    ///    ambushers get no task; a stunned unit only gets one if its last Action Point still pays for an attack.
    /// 2. Enemies: the revealed ones, less those that can't attack or won't live to their next turn. None revealed: one or
    ///    two scouts act first and the rest wait, then plan with what they found. An enemy's worth is the AI's own aggro
    ///    weight, times what the protect pass adds.
    /// 3. Options: every attack each unit can make this turn on each enemy (damage, armour taken off, paralysis, stun,
    ///    flames, who else a blast catches) and every heal that saves a life or restores something worth it.
    /// 4. Tasks: shared out for the largest total. A kill is worth most, then paralysis, then stun, then harm; more for an
    ///    enemy on Overwatch. Armour taken off by one unit counts for the damage of those after it. Units held for mind
    ///    control or suppression keep those jobs, and nobody is sent at a mind control target.
    /// 5. Order: mind control and suppression, then target by target: shredders, flames, paralysis and stun, the rest.
    ///
    /// A unit with a task only scores its attacks at that enemy (with that weapon, if the task is about the weapon), which
    /// also makes its decision cheaper. If it turns out it can't do it, the turn loop (AIMoves) asks it again without a
    /// task. With that loop off there is no second try, so the task only lowers the scores of the other targets.
    /// The plan is made again whenever something it rests on has changed: health, armour, statuses, positions, AP.
    /// </summary>
    internal static partial class TFTVAISquadPlanner
    {
        internal enum TaskKind
        {
            Shred,
            Flames,
            Paralyse,
            Stun,
            Attack,
            Heal,
        }

        internal sealed class UnitTask
        {
            internal TaskKind Kind;
            internal TacticalActor Unit;
            internal TacticalActor Enemy;

            /// <summary>Only for a task about the weapon; null leaves the choice to the unit.</summary>
            internal Weapon Weapon;
            internal TacticalActor Patient;
            internal HealAbility Heal;

            /// <summary>A stun that only works once the others have hurt the target.</summary>
            internal bool AfterTheOthers;

            /// <summary>It is to break the target's armour before the others fire, even if it would rather back off.</summary>
            internal bool Breaks;

            /// <summary>Armour Break is worth its cost here: for the others, or for what its own shot does.</summary>
            internal bool CastsBreak;

            /// <summary>Together with the others sent at it, it should kill: that comes before reinforcement.</summary>
            internal bool Finishes;

            /// <summary>With this the target will be all but out of action: nobody else needs to attack it.</summary>
            internal bool Paralyses;

            /// <summary>No shot from where it stood: the plan counts on one after a walk.</summary>
            internal bool Moves;

            /// <summary>Where the plan found it a shot, if it looked.</summary>
            internal Vector3? Spot;
        }

        private static TaskPass _taskPass;
        internal static string DescribeTask(UnitTask task) => TaskPass.Describe(task);
        private static TaskPass Tasks => _taskPass ?? (_taskPass = new TaskPass());

        #region queries

        /// <summary>Some unit is sent at this target this turn.</summary>
        internal static bool IsFocusTarget(TacticalActorBase target)
        {
            return target != null && Tasks.Assignment.Values.Any(t => t.Enemy == target);
        }

        internal static bool IsFocusAssignment(TacticalActor attacker, TacticalActorBase target)
        {
            return attacker != null && target != null && Tasks.Assignment.TryGetValue(attacker, out UnitTask task) && task.Enemy == target;
        }

        /// <summary>The unit's task, if it can still be carried out.</summary>
        internal static UnitTask TaskOf(TacticalActor actor)
        {
            if (_plan == null || actor == null || !Tasks.Assignment.TryGetValue(actor, out UnitTask task) || actor.TacticalFaction != _plan.Faction || !actor.IsAlive)
            {
                return null;
            }

            if (task.Kind == TaskKind.Heal)
            {
                return task.Patient != null && task.Patient.IsAlive ? task : null;
            }

            return task.Enemy != null && task.Enemy.IsAlive && CanStillAttack(actor, task.Weapon) && !IsOver(actor, task) ? task : null;
        }

        /// <summary>
        /// Its own first attack settled it: the AI fires no more at somebody bleeding to death, or left with next to no Action
        /// Points. The ASPIDA was still sent at Synexis, whom it had just paralysed (test battle, 2026-12-26).
        /// </summary>
        private static bool IsOver(TacticalActor actor, UnitTask task)
        {
            return task.Enemy.IsDeadNextTurn() || (!task.Finishes && TFTVAILowThreatTargets.LeftAlone(actor.TacticalFaction, task.Enemy))
                || (task.Spot.HasValue && task.Weapon != null && TFTVAITargetSelection.BlastRadius(task.Weapon.WeaponDef) > 0f
                    && TFTVAICombatAbilities.ClassSkillsAI.HasActedThisTurn(actor) && !CanWalkTo(actor, task.Spot.Value, task.Weapon));
        }

        /// <summary>A launcher that has fired from elsewhere, with too little left to go where the plan found its shot.</summary>
        private static bool CanWalkTo(TacticalActor actor, Vector3 spot, Weapon weapon)
        {
            float left = actor.CharacterStats.ActionPoints - TFTVAICombatAbilities.Stances.ShotCostNow(actor, weapon);
            return Vector3.Distance(actor.Pos, spot) <= left * actor.TacticalNav.DistanceToAPFactor + 0.5f;
        }

        private static bool CanStillAttack(TacticalActor actor, Weapon only)
        {
            float ap = actor.CharacterStats.ActionPoints;

            foreach (Weapon weapon in actor.Equipments.GetWeapons())
            {
                if (weapon != null && (only == null || weapon == only) && weapon.IsUsable && weapon.HasCharges
                    && ap >= TFTVAICombatAbilities.Stances.ShotCostNow(actor, weapon) - 0.01f)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The heal and patient a healer was given, null without such a task.</summary>
        internal static UnitTask HealTaskOf(TacticalActor healer)
        {
            UnitTask task = TaskOf(healer);
            return task != null && task.Kind == TaskKind.Heal ? task : null;
        }

        /// <summary>Its Armour Break is wanted by the others: it fires before it backs off.</summary>
        internal static bool BreaksArmourFirst(TacticalActor actor) => TaskOf(actor)?.Breaks == true;

        /// <summary>
        /// Whether casting Armour Break does any good, now that the shot itself is possible: the others sent at the target get
        /// more damage through, or its own shot hurts enough to be the start of something. A paralysing rifle's 10 HP is
        /// neither: Elros cast it twice with nobody to follow up, instead of backing off (playtest 2026-12-24).
        /// </summary>
        internal static bool BreakHelps(TacticalActor actor)
        {
            return _plan == null || actor?.TacticalFaction != _plan.Faction || Tasks.BreakHelps(actor);
        }

        /// <summary>The turn loop is about to carry this out.</summary>
        internal static void NoteAttack(TacticalActor actor, AIScoredTarget result)
        {
            NoteMove(actor, result);

            if (_plan != null)
            {
                Tasks.NoteAttack(actor, result);
                NoteStep(actor, result);
            }
        }

        internal static void TakeBackAttack(TacticalActor actor, AIScoredTarget result)
        {
            try
            {
                if (_plan != null)
                {
                    Tasks.TakeBackAttack(actor, result);
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>
        /// Somebody else is on its way to paralyse this enemy and there are others to attack. Cytherea fired at a soldier the
        /// ASPIDA was sent to paralyse, and two spider drones blew up on it (playtest 2026-12-24).
        /// </summary>
        internal static bool LeaveToParalyser(TacticalActor attacker, TacticalActorBase target)
        {
            return _plan != null && attacker != null && attacker.TacticalFaction == _plan.Faction && target is TacticalActor enemy
                && Tasks.WillBeParalysed(enemy, attacker) && !IsFocusAssignment(attacker, target)
                && _plan.Context.Enemies.Count(e => e != null && e.IsAlive) > 1;
        }

        /// <summary>What another attack in a turn on the same enemy counts for, unless it finishes it.</summary>
        internal const float SecondAttack = 0.35f;

        /// <summary>Expected damage, over the health left, from which a second attack is taken to finish somebody.</summary>
        internal const float SureKill = 1.5f;

        /// <summary>What another attack on the target counts for after those already made on it this turn.</summary>
        internal static float CrowdFactor(TacticalActor attacker, TacticalActorBase target)
        {
            if (_plan == null || attacker == null || attacker.TacticalFaction != _plan.Faction || !(target is TacticalActor enemy))
            {
                return 1f;
            }

            float crowd = CrowdFactor(Tasks.AttacksOn(enemy) + Tasks.StillToAttack(enemy, attacker), enemy);

            if (crowd <= 0f && enemy.CharacterStats.Health.Max >= BigHealth)
            {
                if (LooksAgain(attacker))
                {
                    return BigLastResort;
                }

                if (_refusedTo != attacker)
                {
                    _refusedTo = attacker;
                    Refused.Clear();
                }

                Refused.Add(enemy);
            }

            return crowd;
        }

        /// <summary>
        /// Something this big can take fire from everybody with nothing else to attack. The limit is there to spread the attacks
        /// over a side's soldiers; at the ASPIDA it had half the Pure walk past it, and a turret beside it end its turn, once three
        /// attacks had been made (user, 2026-12-25).
        /// </summary>
        private const float BigHealth = 400f;
        private const float BigLastResort = 0.2f;

        private static readonly HashSet<TacticalActorBase> Refused = new HashSet<TacticalActorBase>();
        private static TacticalActor _refusedTo;

        /// <summary>
        /// One attack is free on a soldier, one more for each 400 health of something bigger. After two (more when the side has
        /// more than two units for each enemy) that is it for the turn: 0. A smaller and smaller share didn't do, because a unit
        /// with nobody else to fire at still took it: four attacks by three units on one sniper, each planned as the one that
        /// would kill (user, 2026-12-24, for the third time).
        /// </summary>
        internal static float CrowdFactor(int attacks, TacticalActor enemy)
        {
            int enemies = Tasks.EnemiesInPlan();

            if (enemies <= 1)
            {
                return 1f;
            }

            // A flamethrower about to burn somebody is worth one more: after a single burst at one 5 to 11 m from three Synedrion,
            // one of them walked off elsewhere and another shot at somebody 31 m away (playtest 2026-12-25).
            // So is a turret once it has been hit: half destroyed is no use.
            int big = Mathf.FloorToInt(enemy.CharacterStats.Health.Max / BigHealth) + (FlamesReachUs(enemy) || StrikesUs(enemy) ? 1 : 0)
                + (TFTVAITurretSpots.IsTurret(enemy) && (float)enemy.CharacterStats.Health < enemy.CharacterStats.Health.Max * 0.75f ? 1 : 0);
            int units = _plan?.Context?.Actors.Count(a => a != null && a.IsAlive) ?? 0;
            int most = Mathf.Max(2, Mathf.CeilToInt((float)units / enemies)) + big;

            return attacks >= most ? 0f : attacks <= big ? 1f : SecondAttack;
        }

        private static readonly Dictionary<TacticalActor, bool> FlamesReachUsByFrame = new Dictionary<TacticalActor, bool>();
        private static int _flamesFrame;

        /// <summary>Its flamethrower could burn one of the side's units next turn.</summary>
        private static bool FlamesReachUs(TacticalActor enemy)
        {
            if (_flamesFrame != Time.frameCount)
            {
                _flamesFrame = Time.frameCount;
                FlamesReachUsByFrame.Clear();
            }

            if (!FlamesReachUsByFrame.TryGetValue(enemy, out bool reach))
            {
                FlamesReachUsByFrame[enemy] = reach = _plan?.Context?.Actors.Any(a => a != null && a.IsAlive && FlamesReach(enemy, a)) ?? false;
            }

            return reach;
        }

        private static readonly Dictionary<TacticalActor, bool> StrikesUsByFrame = new Dictionary<TacticalActor, bool>();
        private static int _strikesFrame;

        /// <summary>About the reach of the ASPIDA's arms, and the sizes of the two.</summary>
        private const float StrikeReach = 3f;

        /// <summary>A vehicle with a melee weapon that could strike one of the side's units next turn.</summary>
        internal static bool StrikesUs(TacticalActor vehicle)
        {
            if (vehicle == null || !vehicle.IsAlive || vehicle.Equipments == null || _plan?.Context == null || !TFTVAIVehicleTargets.IsVehicle(vehicle)
                || vehicle.TacticalFaction == null || _plan.Faction.GetRelationTo(vehicle.TacticalFaction) != FactionRelation.Enemy)
            {
                return false;
            }

            if (_strikesFrame != Time.frameCount)
            {
                _strikesFrame = Time.frameCount;
                StrikesUsByFrame.Clear();
            }

            if (!StrikesUsByFrame.TryGetValue(vehicle, out bool strikes))
            {
                float cost = vehicle.Equipments.GetWeapons().Where(w => w != null && w.IsUsable && TFTVAICombatAbilities.MeleeReach.IsMelee(w))
                    .Select(w => vehicle.Equipments.GetAPToUseEquipment(w)).DefaultIfEmpty(float.PositiveInfinity).Min();
                float reach = (float)vehicle.CharacterStats.ActionPoints.Max - cost + StrikeReach;

                StrikesUsByFrame[vehicle] = strikes = cost < 1000f && reach > 0f
                    && _plan.Context.Actors.Any(a => a != null && a.IsAlive && Vector3.Distance(a.Pos, vehicle.Pos) <= reach);
            }

            return strikes;
        }

        /// <summary>It has a loaded flamethrower, and half a turn's walk brings the unit within its range.</summary>
        internal static float FlameRangeOf(TacticalActor actor) => WeaponRoles.FlameRange(actor);

        internal static bool FlamesReach(TacticalActor enemy, TacticalActor unit)
        {
            float range = enemy != null && enemy.IsAlive && unit != null ? WeaponRoles.FlameRange(enemy) : 0f;
            return range > 0f && Vector3.Distance(enemy.Pos, unit.Pos) <= range + (float)enemy.CharacterStats.ActionPoints.Max * 0.5f;
        }

        /// <summary>Somebody was told to heal it: it counts as needing it even at full health (paralysis).</summary>
        internal static bool IsPatient(TacticalActorBase actor)
        {
            return _plan != null && actor != null && Tasks.Assignment.Values.Any(t => t.Patient == actor);
        }

        #endregion

        #region carrying a task out

        /// <summary>The unit whose target lists were cut down to its task in the evaluation now running or just over.</summary>
        private static TacticalActor _narrowed;

        /// <summary>
        /// Its own task at less than this share of the best thing it would do instead is left to the unit's own judgment. At
        /// 0.35 a crossbow was fired at somebody 35 m away rather than its owner moving up (playtest 2026-12-24).
        /// </summary>
        private const float TaskShare = 0.5f;

        private static bool Fulfils(UnitTask task, AIScoredTarget option)
        {
            if (!(option?.Target is TacAITarget target) || option.Action?.ActionDef == null)
            {
                return false;
            }

            AIActionDef def = option.Action.ActionDef;

            if (task.Kind == TaskKind.Heal)
            {
                return def is AIActionMoveAndHealDef && target.Actor == task.Patient;
            }

            return target.Actor == task.Enemy && !(def is AIActionOverwatchDef) && !(def is AIActionMoveToPositionDef)
                && (task.Weapon == null || !(target.Equipment is Weapon weapon) || weapon == task.Weapon);
        }

        /// <summary>What a unit does instead of its task: moving off, watching, ending its turn, attacking somebody else.</summary>
        private static bool IsInstead(UnitTask task, AIScoredTarget option)
        {
            AIActionDef def = option?.Action?.ActionDef;

            // It attacks after that: Tindra lost its task by vanishing first, and fired the same crossbow at somebody else (2026-12-26).
            if (def != null && def.name == "TFTV_Vanish_AIActionDef")
            {
                return false;
            }

            return def == null || def is AIActionOverwatchDef || def is AIActionMoveToPositionDef || def is AIActionEndCharacterTurnDef
                || (def is AIActionMoveAndAttackDef && !Fulfils(task, option));
        }

        /// <summary>
        /// Electric Reinforcement: worth casting, but not with the AP that finishes somebody off. Turrets don't wait: putting
        /// them up is a good move for a technician (user, 2026-12-24), so the plan only counts on the AP they leave.
        /// </summary>
        private static bool CanWait(AIScoredTarget option)
        {
            return option?.Action?.ActionDef?.name == "ElectricReinforcement_AIActionDef";
        }

        /// <summary>
        /// A technician that can put a turret up now does that before Electric Reinforcement: Pulse cast it with 6 AP left and
        /// had none for the turret (playtest 2026-12-24). It still casts it afterwards if the AP is there. Both come before
        /// moving up, Overwatch and any shot that doesn't kill: a technician is better at them (user, 2026-12-24).
        /// </summary>
        internal static void TurretsFirst(List<AIScoredTarget> options)
        {
            bool turret = options.Any(o => o.Action?.ActionDef?.name == "MoveAndDeployTurret_AIActionDef"
                || o.Action?.ActionDef?.name == "MoveAndThrowTurret_AIActionDef");

            if (turret && options.Any(o => o.Action?.ActionDef?.name == AdvanceName) && TFTVAITurretSpots.RatherWalks(options[0].Actor as TacticalActor))
            {
                turret = false;
                options.RemoveAll(o => o.Action?.ActionDef?.name == "MoveAndDeployTurret_AIActionDef"
                    || o.Action?.ActionDef?.name == "MoveAndThrowTurret_AIActionDef");
            }

            ThrowRatherThanPlace(options);

            if (turret)
            {
                // Demolition Man went first too, and the walk it was for never came (playtest 2026-12-24).
                options.RemoveAll(o => CanWait(o) || o.Action?.ActionDef?.name == "DemolitionMan_AIActionDef");
            }

            if (!turret && !options.Any(CanWait))
            {
                TacticalActor actor = options.Count > 0 ? options[0].Actor as TacticalActor : null;

                // No spot in reach this turn, but one it can walk to and use on the next: that comes before Overwatch and any
                // shot that doesn't kill (user, 2026-12-25).
                if (options.Any(o => o.Action?.ActionDef?.name == AdvanceName) && TFTVAITurretSpots.WalksToSpot(actor))
                {
                    options.RemoveAll(o => o.Action?.ActionDef is AIActionOverwatchDef
                        || (o.Action?.ActionDef?.name.StartsWith("Advance_") == true && o.Action.ActionDef.name != AdvanceName)
                        || IsPassingAttack(o));
                    TFTVAITurretSpots.LogWalk(actor);
                    return;
                }

                if (options.Any(o => o.Action?.ActionDef is AIActionMoveToPositionDef) && TFTVAITurretSpots.KeepsTurret(actor)
                    && options.RemoveAll(o => o.Action?.ActionDef is AIActionOverwatchDef) > 0)
                {
                    TFTVLogger.Always($"[AI turret] {actor.DisplayName} has no spot worth its turret yet: it moves up rather than watch");
                }

                return;
            }

            options.RemoveAll(o =>
            {
                AIActionDef def = o.Action?.ActionDef;

                return def is AIActionOverwatchDef || def is AIActionMoveToPositionDef || (turret && def != null && def.name.Contains("QuickAim"))
                    || IsPassingAttack(o);
            });
        }

        /// <summary>A throw at less than this share of the best spot to be reached on foot isn't worth making.</summary>
        private const float ThrowShare = 0.55f;

        /// <summary>
        /// Throwing the turret rather than walking to put it up: the action points matter more than the will points. Pulse
        /// walked 7 of its 12 AP to put one up that it could have thrown (user, 2026-12-26). By hand only if the spot is
        /// a lot better, or as good and right next to it.
        /// </summary>
        private static void ThrowRatherThanPlace(List<AIScoredTarget> options)
        {
            AIScoredTarget Best(string name) => options.Where(o => o.Action?.ActionDef?.name == name).OrderByDescending(o => o.Score).FirstOrDefault();

            AIScoredTarget thrown = Best("MoveAndThrowTurret_AIActionDef");
            AIScoredTarget placed = Best("MoveAndDeployTurret_AIActionDef");

            if (thrown == null || placed == null || thrown.Action.ActionDef.Weight <= 0f || placed.Action.ActionDef.Weight <= 0f)
            {
                return;
            }

            float throwWorth = thrown.Score / thrown.Action.ActionDef.Weight;
            float placeWorth = placed.Score / placed.Action.ActionDef.Weight;
            float walk = placed.Target is TacAITarget spot && spot.IsPathLengthValid ? spot.PathLength : 0f;
            bool throws = throwWorth >= placeWorth * ThrowShare && !(walk < 0.5f && placeWorth >= throwWorth);

            options.RemoveAll(o => o.Action?.ActionDef?.name == (throws ? "MoveAndDeployTurret_AIActionDef" : "MoveAndThrowTurret_AIActionDef"));
            TFTVLogger.Always($"[AI turret] {(thrown.Actor as TacticalActor)?.DisplayName} {(throws ? "throws its turret" : "puts its turret up by hand")}: " +
                $"spot to throw at {throwWorth:0.00}, to walk to {placeWorth:0.00} for {walk:0.#} AP");
        }

        private const string AdvanceName = "Advance_Normal_AIActionDef";

        /// <summary>An attack that isn't expected to finish anybody off.</summary>
        private static bool IsPassingAttack(AIScoredTarget option)
        {
            return option.Action?.ActionDef is AIActionMoveAndAttackDef && option.Target is TacAITarget target
                && !TFTVAILowThreatTargets.ExpectsKill(target.Equipment as Weapon, target.Actor);
        }

        #region support first

        private enum SupportKind
        {
            None,
            Frenzy,
            Reinforcement,
            Heal,
        }

        /// <summary>
        /// Frenzy, Electric Reinforcement and heals do the most before the others move, but a unit used to play its whole turn
        /// at once: the technicians were kept for last and covered nobody during the turn. Now whoever can support goes
        /// first, does only that, and goes back into the queue for the rest of its turn (user, 2026-12-24).
        /// </summary>
        private static TacticalActor _supporter;
        private static SupportKind _support;

        private static readonly HashSet<KeyValuePair<TacticalActor, SupportKind>> Supported = new HashSet<KeyValuePair<TacticalActor, SupportKind>>();
        private static readonly Dictionary<TacticalActor, SupportKind> SupportByFrame = new Dictionary<TacticalActor, SupportKind>();
        private static int _supportFrame;

        /// <summary>The turn loop is about to start on a side.</summary>
        internal static void TurnStarted()
        {
            _supporter = null;
            _support = SupportKind.None;
            Supported.Clear();
            SupportByFrame.Clear();
        }

        /// <summary>What the unit could do for the others right now, before any of them. Only in the turn loop that can send it back to the queue.</summary>
        private static SupportKind SupportNow(TacticalActor unit)
        {
            if (unit == null || _plan == null || !_plan.CanDecideAgain || unit.TacticalFaction != _plan.Faction || !CanStillAct(unit)
                || unit.Status == null || unit.Status.HasStatus<MindControlStatus>())
            {
                return SupportKind.None;
            }

            if (_supportFrame != UnityEngine.Time.frameCount)
            {
                _supportFrame = UnityEngine.Time.frameCount;
                SupportByFrame.Clear();
            }

            if (!SupportByFrame.TryGetValue(unit, out SupportKind kind))
            {
                bool Can(SupportKind asked) => !Supported.Contains(new KeyValuePair<TacticalActor, SupportKind>(unit, asked));

                UnitTask heal = HealTaskOf(unit);
                UnitTask task = TaskOf(unit);

                // Not with the AP for an attack the others are counting on.
                bool free = task == null || (task.Kind == TaskKind.Attack && !task.Finishes);

                kind = Can(SupportKind.Frenzy) && TFTVAICombatAbilities.ClassSkillsAI.FrenzyNow(unit) ? SupportKind.Frenzy
                    : Can(SupportKind.Heal) && (heal != null && heal.Patient != unit && CanStillAct(heal.Patient) || Scouting.HealFirst(unit)) ? SupportKind.Heal
                    : Can(SupportKind.Reinforcement) && free && TFTVAICombatAbilities.ClassSkillsAI.ReinforceNow(unit) ? SupportKind.Reinforcement
                    : SupportKind.None;
                SupportByFrame[unit] = kind;
            }

            return kind;
        }

        /// <summary>The turn loop has taken the unit from the queue.</summary>
        internal static void TakesItsTurn(TacticalActor unit)
        {
            try
            {
                _support = SupportNow(unit);
                _supporter = _support != SupportKind.None ? unit : null;
            }
            catch (Exception e)
            {
                _supporter = null;
                TFTVLogger.Error(e);
            }
        }

        /// <summary>This go is only for treating the patient it was given.</summary>
        internal static bool HealsForOthersNow(TacticalActor unit) => _supporter != null && _supporter == unit && _support == SupportKind.Heal;

        private static bool IsSupport(AIScoredTarget option) => IsSupport(option?.Action?.ActionDef);

        private static bool IsSupport(AIActionDef def)
        {
            switch (_support)
            {
                case SupportKind.Frenzy:
                    return def != null && def.name.Contains("InstilFrenzy");
                case SupportKind.Reinforcement:
                    return def?.name == "ElectricReinforcement_AIActionDef";
                case SupportKind.Heal:
                    return def is AIActionMoveAndHealDef;
                default:
                    return false;
            }
        }

        /// <summary>Test battles compare the AI with and without the planning phase; players always have it.</summary>
        private static bool PlanningOff
        {
            get
            {
#if AGENT_TEST
                return TFTVAgentTest.NoPlanning;
#else
                return false;
#endif
            }
        }

        private static bool LowersShield(AIScoredTarget option) => LowersShield(option?.Action?.ActionDef);
        private static bool LowersShield(AIActionDef def) => def?.name?.Contains("RetrieveShield") == true;

        /// <summary>A unit told to heal somebody that was only shown its heals, in the evaluation now running or just over.</summary>
        private static TacticalActor _healsOnly;

        /// <summary>
        /// What a unit with a heal to give needn't look at: if it can give it, KeepTask drops all of this anyway. Metron and Circuit
        /// took 13 and 8 seconds over every shot they had, then healed (playtest 2026-12-26).
        /// </summary>
        private static bool WaitsForHeal(TacticalActor actor, AIActionDef def)
        {
            return (def is AIActionMoveAndAttackDef || def is AIActionOverwatchDef || def.name.StartsWith("Advance_") || def.name.Contains("Silence"))
                && _plan != null && _plan.CanDecideAgain && HealTaskOf(actor) != null;
        }

        /// <summary>
        /// A unit up to support looks at nothing else. The game goes through the actions by weight and stops once something
        /// beats the weight of the next: with a turret worth 170 in hand Electric Reinforcement, at 150, was never looked at, and
        /// Pulse and Vortex both "couldn't use it after all" (playtest 2026-12-25).
        /// First, because the Renderforge mod puts its own faster version in place of the game's: run after it, this was never asked
        /// and the scouts went their usual way (2026-12-28).
        /// </summary>
        [HarmonyPatch(typeof(AIFaction), "EvaluateTargets")]
        internal static class AIFaction_EvaluateTargets_SupportOnly_patch
        {
            // On the method: the game's Harmony takes no notice of a priority on the class.
            [HarmonyPriority(Priority.First)]
            private static bool Prefix(AIAction __0, IAIActor __1, IList<AIScoredTarget> __3, ref IEnumerator<NextUpdate> __result)
            {
                AIActionDef def = __0?.ActionDef;

                if (_supporter == null && Scouting.Replaces(__0, __1 as TacticalActor, __3, ref __result))
                {
                    return false;
                }

                if (_supporter == null && def != null && __1 is TacticalActor healer && WaitsForHeal(healer, def))
                {
                    _healsOnly = healer;
                    __result = Nothing();
                    return false;
                }

                if (_supporter == null || def == null || !(__1 is TacticalActor actor) || actor != _supporter
                    || IsSupport(def) || LowersShield(def) || def is AIActionEndCharacterTurnDef)
                {
                    return true;
                }

                __result = Nothing();
                return false;
            }

            private static IEnumerator<NextUpdate> Nothing()
            {
                yield break;
            }
        }

        /// <summary>At the final pick: a unit whose go this is to support does that and nothing else.</summary>
        internal static void SupportOnly(List<AIScoredTarget> options)
        {
            if (_supporter != null && options.Count > 0 && options[0].Actor as TacticalActor == _supporter && options.Any(o => IsSupport(o) || LowersShield(o)))
            {
                options.RemoveAll(o => !IsSupport(o) && !LowersShield(o));
            }
        }

        /// <summary>
        /// Asked by the turn loop with the unit's decision, before it is carried out: true when the unit was up to support and
        /// found it can't. It decides again when its own turn comes.
        /// </summary>
        internal static bool CannotSupport(TacticalActor unit, AIScoredTarget result)
        {
            if (_supporter == null || _supporter != unit || IsSupport(result) || LowersShield(result))
            {
                return false;
            }

            TFTVLogger.Always($"[AI plan] {unit.DisplayName} can't use its {_support.ToString().ToLowerInvariant()} after all; it waits for its own turn");
            SupportDone();
            return true;
        }

        /// <summary>Asked after an action: true when the unit has done its bit for the others and the rest of its turn can wait.</summary>
        internal static bool HasSupported(TacticalActor unit, AIScoredTarget result)
        {
            if (_supporter == null || _supporter != unit || !IsSupport(result))
            {
                return false;
            }

            TFTVLogger.Always($"[AI plan] {unit.DisplayName} opens with its {_support.ToString().ToLowerInvariant()} and leaves the rest of its turn for later");
            SupportDone();
            return true;
        }

        private static void SupportDone()
        {
            Supported.Add(new KeyValuePair<TacticalActor, SupportKind>(_supporter, _support));
            SupportByFrame.Clear();
            _supporter = null;
            _support = SupportKind.None;
        }

        #endregion

        /// <summary>
        /// Demolition State is for a unit that can't get at anybody. Its weight puts it before everything, and Zyron and
        /// Voidwalker cast it only to take the shot they had anyway (playtest 2026-12-24).
        /// </summary>
        internal static void DemolitionLast(List<AIScoredTarget> options)
        {
            AIScoredTarget demolition = options.FirstOrDefault(o => o.Action?.ActionDef?.name == "DemolitionMan_AIActionDef");
            TacticalActor actor = demolition?.Actor as TacticalActor;

            if (actor == null)
            {
                return;
            }

            AIScoredTarget attack = options.FirstOrDefault(o => o != demolition && o.Target is TacAITarget target && target.Actor != null
                && target.Actor != actor && actor.RelationTo(target.Actor) == FactionRelation.Enemy);

            if (attack != null)
            {
                options.Remove(demolition);
                TFTVLogger.Always($"[AI plan] {actor.DisplayName} doesn't need Demolition State: it can go after {((TacAITarget)attack.Target).Actor.DisplayName} " +
                    $"({attack.Action?.ActionDef?.name?.Replace("_AIActionDef", "")})");
            }
        }

        /// <summary>
        /// The game makes a unit run once none of its weapons has a round left, magazines in its pack or not: Zyron, Orion and
        /// Pulse each emptied a gun and ran, with the AP to reload it (playtest 2026-12-26).
        /// </summary>
        internal static void ReloadRatherThanFlee(List<AIScoredTarget> options)
        {
            if (options.Any(o => o.Action?.ActionDef?.name == "Reload_AIActionDef") && options.RemoveAll(o => o.Action?.ActionDef?.name == "Flee_AIActionDef") > 0)
            {
                TFTVLogger.Always($"[AI plan] {(options[0].Actor as TacticalActor)?.DisplayName} reloads rather than run with an empty gun");
            }
        }

        private const float ShortLeap = 3f;

        /// <summary>
        /// A leap costs the same however short: Vortex spent the last of its action points on one of 1.4 m, back the way it came
        /// (playtest 2026-12-26). Not if there is anything else to do. Nor nearer to whom it has just fired at.
        /// </summary>
        internal static void NoShortLeaps(List<AIScoredTarget> options)
        {
            bool Pointless(AIScoredTarget o) => o.Action?.ActionDef?.name == "Advance_Leap_AIActionDef" && o.Actor is TacticalActor actor
                && o.Target is TacAITarget to && to.IsPosValid
                && (Vector3.Distance(to.Pos, actor.Pos) < ShortLeap || TFTVAICombatAbilities.PeekAndFallBackAI.AdvancesForNothing(actor, to.Pos));

            if (options.Any(Pointless) && !options.All(Pointless))
            {
                options.RemoveAll(Pointless);
            }
        }

        /// <summary>Firing from further than this many times the gun's effective range, with less than this chance to hit, is wasted.</summary>
        private const float FarShare = 1.1f;
        private const float FarChance = 0.25f;

        /// <summary>An advance that brings it at least this much nearer is a way out of it.</summary>
        private const float WorthAdvancing = 4f;

        /// <summary>
        /// With Synedrion gone the Pure stood 36 to 52 m from the player's squad for two turns and emptied their magazines at 3
        /// to 20 % a round, as any shot outscores a plain advance (playtest 2026-12-26). A unit yet to fire that is far out of
        /// its gun's range fires from a nearer spot if it has one, else moves up.
        /// </summary>
        internal static void NotFromTooFar(List<AIScoredTarget> options)
        {
            TacticalActor actor = options.Count > 0 ? options[0].Actor as TacticalActor : null;

            if (actor == null || actor.IsControlledByPlayer || !TFTVAICombatAbilities.PeekAndFallBackAI.IsRegularSoldier(actor)
                || TFTVAICombatAbilities.PeekAndFallBackAI.HasAttackedThisTurn(actor) || TFTVAICombatAbilities.Rescuees.IsDefending(actor)
                || options.Any(o => o.Action?.ActionDef?.name == "TFTV_MoveAndSuppress_AIActionDef"))
            {
                return;
            }

            bool FromTooFar(AIScoredTarget o)
            {
                return o.Target is TacAITarget t && t.Actor != null && t.Equipment is Weapon weapon && TFTVAIHitChance.Covers(weapon)
                    && Vector3.Distance(t.IsPosValid ? t.Pos : actor.Pos, t.Actor.Pos) > weapon.WeaponDef.EffectiveRange * FarShare
                    && (!TFTVAIHitChance.TryFrom(weapon, t.Actor, t.IsPosValid ? t.Pos : actor.Pos, AttackType.Regular, out TFTVAIHitChance.Estimate shot) || shot.Chance < FarChance);
            }

            List<AIScoredTarget> attacks = options.Where(o => o.Action?.ActionDef is AIActionMoveAndAttackDef).ToList();
            List<AIScoredTarget> far = attacks.Where(FromTooFar).ToList();

            if (far.Count == 0)
            {
                return;
            }

            AIScoredTarget from = far.OrderByDescending(o => o.Score).First();
            List<AIScoredTarget> near = attacks.Except(far).ToList();

            if (near.Count > 0)
            {
                if (near.Max(o => o.Score) < from.Score * 0.2f)
                {
                    return;
                }

                options.RemoveAll(far.Contains);
            }
            else
            {
                List<Vector3> enemies = TFTVAICombatAbilities.Stances.KnownEnemies(actor).Select(e => e.Pos).ToList();
                float Nearest(Vector3 pos) => enemies.Min(e => Vector3.Distance(e, pos));

                if (enemies.Count == 0 || !options.Any(o => o.Action?.ActionDef is AIActionMoveToPositionDef def && def.name.StartsWith("Advance_")
                    && o.Target is TacAITarget to && to.IsPosValid && Nearest(to.Pos) < Nearest(actor.Pos) - WorthAdvancing))
                {
                    return;
                }

                options.RemoveAll(o => far.Contains(o) || (o.Action?.ActionDef is AIActionOverwatchDef && FromTooFar(o))
                    || o.Action?.ActionDef?.name?.Contains("HunkerDown") == true);
            }

            TacAITarget dropped = (TacAITarget)from.Target;
            TFTVLogger.Always($"[AI plan] {actor.DisplayName} doesn't fire at {dropped.Actor.DisplayName} from {Vector3.Distance(dropped.IsPosValid ? dropped.Pos : actor.Pos, dropped.Actor.Pos):0} m " +
                $"with a gun good to {((Weapon)dropped.Equipment).WeaponDef.EffectiveRange:0} m: it {(near.Count > 0 ? "fires from nearer" : "moves up")}");
        }

        /// <summary>
        /// At the final pick: a unit that can do its task does it rather than move off, watch or shoot at someone else.
        /// Abilities (Quick Aim, Frenzy, Neural Disruption...) stay in the running.
        /// </summary>
        internal static bool KeepTask(List<AIScoredTarget> options)
        {
            TacticalActor actor = options.Count > 0 ? options[0].Actor as TacticalActor : null;
            UnitTask task = TaskOf(actor);

            if (task == null)
            {
                return false;
            }

            float own = options.Where(o => Fulfils(task, o)).Select(o => o.Score).DefaultIfEmpty(0f).Max();

            // A life saved has a low score of its own (the stock heal weighs 2 against a shot's 30-90).
            float instead = options.Where(o => IsInstead(task, o)).Select(o => o.Score).DefaultIfEmpty(0f).Max();

            if (own <= 0f || (task.Kind != TaskKind.Heal && own < instead * TaskShare))
            {
                return false;
            }

            return task.Kind == TaskKind.Heal
                ? options.RemoveAll(o => !Fulfils(task, o)) > 0
                : options.RemoveAll(o => IsInstead(task, o) || (task.Finishes && CanWait(o))) > 0;
        }

        /// <summary>
        /// Asked by the turn loop after each decision. True when the unit's target lists had been cut down to its task and
        /// it found no way to do it: the task is dropped and the unit decides again among everything.
        /// </summary>
        internal static bool ShouldDecideAgain(TacticalActor actor, AIScoredTarget result)
        {
            try
            {
                if (Scouting.AsksAgain(actor))
                {
                    return true;
                }

                bool narrowed = _narrowed != null && _narrowed == actor;
                _narrowed = null;
                bool healsOnly = _healsOnly != null && _healsOnly == actor;
                _healsOnly = null;

                // It only looked at how to support: that says nothing about its task.
                if (_supporter != null && _supporter == actor)
                {
                    _shortlisted = null;
                    _refusedTo = null;
                    Looked.Clear();
                    return false;
                }

                bool shortlisted = _shortlisted != null && _shortlisted == actor;
                bool refused = _refusedTo != null && _refusedTo == actor && Refused.Count > 0;
                bool looked = LooksAgain(actor);
                _shortlisted = null;
                _refusedTo = null;

                UnitTask task = TaskOf(actor);
#if AGENT_TEST
                TFTVAgentTest.ExplainTask(actor, task, result, task != null && (result == null || IsInstead(task, result)));
#endif

                bool toTurretSpot = result?.Action?.ActionDef?.name == AdvanceName && TFTVAITurretSpots.WalksToSpot(actor);

                if (task == null && !looked && !toTurretSpot && (shortlisted || refused) && FoundNoAttack(result))
                {
                    TFTVLogger.Always($"[AI plan] {actor.DisplayName} has nothing to do to {(shortlisted ? "the enemies on its shortlist" : "anybody who hasn't had their share")} " +
                        $"(it would {(result?.Action?.ActionDef?.name ?? "do nothing").Replace("_AIActionDef", "")}); it looks at " +
                        $"{(refused ? $"the others, {string.Join(", ", Refused.Select(e => e.DisplayName))} included" : "the others")}");
                    SawFirst.Clear();

                    // An Overwatch it found has to be weighed against the others'; anything else it found was worth less than this.
                    if (!(result?.Action?.ActionDef is AIActionOverwatchDef))
                    {
                        SawFirst.UnionWith(Looked);
                    }

                    if (refused)
                    {
                        SawFirst.ExceptWith(Refused);
                    }

                    Looked.Clear();
                    _sawAll = actor;
                    _sawAllAP = actor.CharacterStats.ActionPoints;
                    _sawAllPos = actor.Pos;
                    return true;
                }

                Looked.Clear();

                if (task == null || (result != null && !IsInstead(task, result)))
                {
                    return false;
                }

                if (task.Kind == TaskKind.Heal && !narrowed)
                {
                    if (healsOnly)
                    {
                        TFTVLogger.Always($"[AI plan] {actor.DisplayName} can't get to heal {task.Patient?.DisplayName}; it decides again freely");
                    }

                    Tasks.Drop(actor);
                    return healsOnly;
                }

                TFTVLogger.Always($"[AI plan] {actor.DisplayName} can't do its task ({TaskPass.Describe(task)}): " +
                    $"it would {(result?.Action?.ActionDef?.name ?? "do nothing").Replace("_AIActionDef", "")}{(narrowed ? "; it decides again freely" : "")}");
                Tasks.NoWayTo(task.Enemy);
                Tasks.Drop(actor);
                return narrowed;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }

        #region shortlist

        /// <summary>
        /// A unit with no task weighed every weapon against every enemy its side knows from every spot it could reach: 23000
        /// line-of-fire checks for one rifle and two kinds of grenade, 15.6 s, nine in ten of them for nothing (playtest
        /// 2026-12-25). It looks at the likeliest few, and at the others only when those give it nothing to attack.
        /// </summary>
        private const int ShortlistSize = 3;
        private const float ShortlistNear = 8f;
        private const float KnownShotFactor = 2f;

        private static TacticalActor _shortlisted;
        private static TacticalActor _sawAll;
        private static float _sawAllAP;
        private static Vector3 _sawAllPos;

        /// <summary>Enemies in the lists of the decision being made, and those of the first look when it is the second.</summary>
        private static readonly HashSet<TacticalActorBase> Looked = new HashSet<TacticalActorBase>();
        private static readonly HashSet<TacticalActorBase> SawFirst = new HashSet<TacticalActorBase>();

        /// <summary>The unit's first look found nothing to attack, and it hasn't moved or acted since.</summary>
        private static bool LooksAgain(TacticalActor actor)
        {
            return actor != null && _sawAll == actor && _sawAllAP == (float)actor.CharacterStats.ActionPoints && _sawAllPos == actor.Pos;
        }

        /// <summary>Overwatch, a plain advance or nothing. Falling back, nests and the like score far higher.</summary>
        private static bool FoundNoAttack(AIScoredTarget result)
        {
            AIActionDef def = result?.Action?.ActionDef;

            return def == null || def is AIActionEndCharacterTurnDef || def is AIActionOverwatchDef
                || (def is AIActionMoveToPositionDef && result.Score < 10f);
        }

        private static void Shortlist(TacticalActor actor, IList<AIScoredTarget> targets)
        {
            if (LooksAgain(actor))
            {
                // Those it has been through already gave it nothing.
                for (int i = targets.Count - 1; i >= 0; i--)
                {
                    if ((targets[i]?.Target as TacAITarget)?.Actor is TacticalActor seen && SawFirst.Contains(seen))
                    {
                        targets.RemoveAt(i);
                    }
                }

                return;
            }

            List<TacticalActor> enemies = targets.Select(t => (t?.Target as TacAITarget)?.Actor).OfType<TacticalActor>().Distinct().ToList();

            if (enemies.Count <= ShortlistSize + 1)
            {
                Looked.UnionWith(enemies);
                return;
            }

            Weapon gun = actor.Equipments?.GetWeapons().Where(TFTVAICombatAbilities.SuppressAI.CanFire)
                .OrderByDescending(w => w.WeaponDef.EffectiveRange).FirstOrDefault();

            if (gun == null)
            {
                return;
            }

            float walk = (float)actor.CharacterStats.ActionPoints * 0.5f;

            float Rate(TacticalActor enemy)
            {
                if (TFTVAILowThreatTargets.HadItsShare(actor, enemy) || LeaveToParalyser(actor, enemy))
                {
                    return 0f;
                }

                float distance = Vector3.Distance(actor.Pos, enemy.Pos);

                return TFTVAILowThreatTargets.SpreadFactor(actor, enemy) * TargetMultiplier(actor, enemy)
                    * AIUtil.GetEnemyWeight(actor.TacticalFaction.AIBlackboard, enemy)
                    * TFTVAIHitChance.Roughly(gun, enemy, Mathf.Max(1f, distance - walk)) * (Tasks.KnowsAShot(actor, enemy) ? KnownShotFactor : 1f)
                    * (TFTVAILowThreatTargets.LeftAlone(actor.TacticalFaction, enemy) ? 0.1f : 1f);
            }

            HashSet<TacticalActorBase> keep = new HashSet<TacticalActorBase>(enemies.OrderByDescending(Rate).Take(ShortlistSize));
            keep.UnionWith(enemies.Where(e => Vector3.Distance(actor.Pos, e.Pos) <= ShortlistNear));
            Looked.UnionWith(keep);

            if (_shortlisted != actor && keep.Count < enemies.Count)
            {
                TFTVLogger.Always($"[AI plan] {actor.DisplayName} has no task: it looks at {string.Join(", ", keep.Select(e => e.DisplayName))} " +
                    $"first, of {enemies.Count} enemies");
            }

            for (int i = targets.Count - 1; i >= 0; i--)
            {
                // Structures, turrets and the like stay.
                if ((targets[i]?.Target as TacAITarget)?.Actor is TacticalActor enemy && !keep.Contains(enemy))
                {
                    targets.RemoveAt(i);
                    _shortlisted = actor;
                }
            }
        }

        #endregion

        /// <summary>
        /// A sniper with a shot or an Overwatch for its rifle doesn't advance, and does it from where it stands unless the
        /// better spot is worth twice as much. Astoria had both at MechaPrime, 22 m away, and ran 6 m at the Pure instead
        /// because closing in scored higher (user, 2026-12-25). Falling back, standing off and nests are left as they are.
        /// </summary>
        internal static void SnipersHold(List<AIScoredTarget> options)
        {
            TacticalActor actor = options.Count > 0 ? options[0].Actor as TacticalActor : null;

            if (actor == null || !TFTVAICombatAbilities.NestAndAmbush.IsSniper(actor))
            {
                return;
            }

            bool Attacks(AIScoredTarget o) => o.Action?.ActionDef is AIActionMoveAndAttackDef || o.Action?.ActionDef is AIActionOverwatchDef;
            bool WithRifle(AIScoredTarget o) => Attacks(o) && (o.Target as TacAITarget)?.Equipment is Weapon weapon
                && TFTVAICombatAbilities.NestAndAmbush.IsSniperRifle(weapon);
            float Walk(AIScoredTarget o) => o.Target is TacAITarget t && t.IsPosValid ? Vector3.Distance(t.Pos, actor.Pos) : 0f;

            bool Advances(AIScoredTarget o) => o.Action?.ActionDef is AIActionMoveToPositionDef def && o.Score < 10f
                && (def.name.StartsWith("Advance") || def.name.StartsWith("Dash") || def.name.Contains("_Advance_"));

            // With enemies too close already it doesn't go up to them, shot or no shot: Elros, 11 m from two of them, made
            // four moves about in front of them and was burned (playtest 2026-12-25).
            List<TacticalActorBase> close = TFTVAICombatAbilities.NestAndAmbush.EnemiesTooClose(actor);
            int nearer = options.RemoveAll(o => Advances(o) && o.Target is TacAITarget to && to.IsPosValid
                && TFTVAICombatAbilities.NestAndAmbush.ComesNearer(actor, to.Pos, close));

            if (nearer > 0)
            {
                TFTVLogger.Always($"[AI sniper] {actor.DisplayName} has enemies too close: it won't go nearer to them ({nearer} spots)");
            }

            KeepWatchAP(actor, options);

            // Not up to somebody with a pistol for next to nothing: Faelira left the first floor and walked 9 of its 13 AP for
            // 10 HP in every battle (agent battles 2026-12-26).
            if (TaskOf(actor) == null)
            {
                options.RemoveAll(o => o.Action?.ActionDef is AIActionMoveAndAttackDef && !WithRifle(o) && Walk(o) > SniperStep && o.Score < WorthFiring);
            }

            if (!options.Any(WithRifle))
            {
                return;
            }

            // Only getting away, with nothing to watch from there: not instead of a shot worth firing.
            if (options.Any(o => WithRifle(o) && !(o.Action.ActionDef is AIActionOverwatchDef) && o.Score > WorthFiring))
            {
                options.RemoveAll(o => o.Action?.ActionDef == TFTVAICombatAbilities.NestAndAmbush.StandOffActionDef && o.Score < 10f);
            }

            AIScoredTarget advance = options.Where(Advances).OrderByDescending(o => o.Score).FirstOrDefault();

            if (advance != null)
            {
                bool wins = advance.Score >= options.Max(o => o.Score);
                options.RemoveAll(Advances);

                if (wins)
                {
                    TFTVLogger.Always($"[AI sniper] {actor.DisplayName} has a shot or a watch for its rifle: it stays rather than " +
                        $"{advance.Action.ActionDef.name.Replace("_AIActionDef", "")}");
                }
            }

            // The plan may need it to go somewhere for its own target.
            if (TaskOf(actor) != null)
            {
                return;
            }

            // Not up to somebody with a pistol either.
            options.RemoveAll(o => Attacks(o) && !WithRifle(o) && Walk(o) > SniperStep);

            float here = options.Where(o => WithRifle(o) && !(o.Action.ActionDef is AIActionOverwatchDef) && Walk(o) <= SniperStep)
                .Select(o => o.Score).DefaultIfEmpty(0f).Max();
            options.RemoveAll(o => WithRifle(o) && !(o.Action.ActionDef is AIActionOverwatchDef) && Walk(o) > SniperStep && o.Score < here * 2f);
        }

        private const float SniperStep = 2.5f;
        private const float WorthFiring = 0.3f;

        /// <summary>Drops from the filled list what isn't about the unit's task. The list is left alone if nothing in it is.</summary>
        private static IEnumerator<NextUpdate> OnlyTheTask(IEnumerator<NextUpdate> fill, TacticalActor actor, IList<AIScoredTarget> targets, bool weapons)
        {
            while (fill.MoveNext())
            {
                yield return fill.Current;
            }

            try
            {
                bool planned = _plan != null && _plan.CanDecideAgain && targets != null && targets.Count > 0;
                UnitTask task = planned ? TaskOf(actor) : null;

                if (planned && task == null && !weapons && actor.TacticalFaction == _plan.Faction)
                {
                    Shortlist(actor, targets);
                    yield break;
                }

                if (task == null || task.Enemy == null || (weapons && task.Weapon == null))
                {
                    yield break;
                }

                bool Keep(AIScoredTarget scored)
                {
                    TacAITarget target = scored?.Target as TacAITarget;
                    return weapons ? !(target?.Equipment is Weapon weapon) || weapon == task.Weapon : target?.Actor == task.Enemy;
                }

                if (!weapons && !targets.Any(Keep))
                {
                    yield break;
                }

                for (int i = targets.Count - 1; i >= 0; i--)
                {
                    if (!Keep(targets[i]))
                    {
                        targets.RemoveAt(i);
                        _narrowed = actor;
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>Where the plan found the unit the shot of its task, if it looked for one.</summary>
        internal static Vector3? TaskSpot(TacticalActor actor) =>
            _plan != null && _plan.CanDecideAgain && actor?.TacticalFaction == _plan.Faction ? TaskOf(actor)?.Spot : null;

        /// <summary>Whom the plan has the unit attack, if anybody.</summary>
        internal static TacticalActor TaskTarget(TacticalActor actor) =>
            _plan != null && _plan.CanDecideAgain && actor?.TacticalFaction == _plan.Faction ? TaskOf(actor)?.Enemy as TacticalActor : null;

        [HarmonyPatch(typeof(AIEnemyTargetGenerator), nameof(AIEnemyTargetGenerator.FillTargets))]
        internal static class TFTV_AIEnemyTargetGenerator_FillTargets_Task_patch
        {
            public static void Postfix(IAIActor actor, IList<AIScoredTarget> targets, ref IEnumerator<NextUpdate> __result)
            {
                if (_plan != null && _plan.CanDecideAgain && __result != null && actor is TacticalActor tacticalActor)
                {
                    __result = OnlyTheTask(__result, tacticalActor, targets, weapons: false);
                }
            }
        }

        [HarmonyPatch(typeof(AIActorEquipmentTargetGenerator), nameof(AIActorEquipmentTargetGenerator.FillTargets))]
        internal static class TFTV_AIActorEquipmentTargetGenerator_FillTargets_Task_patch
        {
            public static void Postfix(IAIActor actor, IList<AIScoredTarget> targets, ref IEnumerator<NextUpdate> __result)
            {
                if (_plan != null && _plan.CanDecideAgain && __result != null && actor is TacticalActor tacticalActor)
                {
                    __result = OnlyTheTask(__result, tacticalActor, targets, weapons: true);
                }
            }
        }

        #endregion

        #region the turn loop

        /// <summary>Set by the turn loop (AIMoves) while it asks for the turn order: it makes the plan itself, over several frames.</summary>
        internal static bool LoopMakesPlan;

        /// <summary>Planning time per frame before the rest waits for the next one.</summary>
        private const double PlanMsPerFrame = 12;

        private static bool SeesEnemies(TacticalFaction faction)
        {
            return KnownEnemies(faction).Count > 0;
        }

        /// <summary>The plan is still to be made, or the scouts have found somebody to plan against.</summary>
        internal static bool NeedsPlanning
        {
            get
            {
                try
                {
                    return _plan != null && (_plan.TasksPending || (_plan.Scouts.Count > 0 && SeesEnemies(_plan.Faction)) || Scouting.Lost(_plan));
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return false;
                }
            }
        }

        /// <summary>The next unit waits while a scout is still walking and nobody has been found.</summary>
        internal static bool WaitsForScouts(List<TacticalActor> queue, int next)
        {
            return _plan != null && _plan.Scouts.Count > 0 && next < queue.Count && !Scouting.AnotherReady(queue, next)
                && _plan.Scouts.Any(s => TFTVTacticalTempo.AIMoves.IsWalker(s));
        }

        /// <summary>Makes the plan a slice at a time, then puts the units still to act (from <paramref name="next"/>) in its order.</summary>
        internal static IEnumerator<NextUpdate> PlanOverFrames(List<TacticalActor> queue, int next)
        {
            Stopwatch total = Stopwatch.StartNew();
            double worked = 0;
            int frames = 1;

            if (_plan.Scouts.Count > 0 || Scouting.Lost(_plan))
            {
                Restart(queue);

                // Nobody left in sight: the search goes on, and there is nothing to plan yet.
                if (_plan == null || _plan.Context.Enemies.Count == 0)
                {
                    yield break;
                }

                worked = total.Elapsed.TotalMilliseconds;
                yield return NextUpdate.NextFrame;
                frames++;
            }

            SquadPlan plan = _plan;

            if (plan == null)
            {
                yield break;
            }

            plan.TasksPending = false;
            plan.CanDecideAgain = true;
            Tasks.ForgetShots(plan.Faction);

            Stopwatch slice = Stopwatch.StartNew();

            foreach (TacticalActor unit in plan.Context.Actors.ToList())
            {
                Tasks.Prepare(plan, unit);

                if (slice.Elapsed.TotalMilliseconds >= PlanMsPerFrame)
                {
                    worked += slice.Elapsed.TotalMilliseconds;
                    frames++;
                    yield return NextUpdate.NextFrame;
                    slice.Restart();

                    if (_plan != plan)
                    {
                        yield break;
                    }
                }
            }

            Tasks.StartInitial(plan);

            while (Tasks.Work(PlanMsPerFrame))
            {
                worked += slice.Elapsed.TotalMilliseconds;
                frames++;
                yield return NextUpdate.NextFrame;
                slice.Restart();

                if (_plan != plan)
                {
                    yield break;
                }
            }

            ReorderRemaining(queue, next);
            worked += slice.Elapsed.TotalMilliseconds;
            TFTVLogger.Always($"[AI plan] made in {worked:0} ms over {frames} frames ({total.Elapsed.TotalMilliseconds:0} ms in all); {Tasks.SpotsLookedAt()}");
        }

        /// <summary>The rest of <see cref="ReorderRemaining"/> when it had more to look at than one frame allows.</summary>
        internal static IEnumerator<NextUpdate> FinishReorder(List<TacticalActor> queue, int next)
        {
            SquadPlan plan = _plan;
            Stopwatch total = Stopwatch.StartNew();
            int frames = 1;

            do
            {
                frames++;
                yield return NextUpdate.NextFrame;

                if (_plan != plan)
                {
                    yield break;
                }
            }
            while (Tasks.Work(PlanMsPerFrame));

            try
            {
                OrderRemaining(queue, next);
                TFTVLogger.Always($"[AI plan] brought up to date over {frames} frames ({total.Elapsed.TotalMilliseconds:0} ms in all); {Tasks.SpotsLookedAt()}");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static bool _restarting;

        /// <summary>The scouts found somebody, or the last one in sight is gone: every pass runs again with the units that can still act.</summary>
        private static void Restart(List<TacticalActor> queue)
        {
            SquadPlan old = _plan;
            _restarting = true;

            try
            {
                TacticalFaction faction = old.Faction;
                TFTVLogger.Always(old.Scouts.Count > 0
                    ? $"[AI plan] the search has found {string.Join(", ", KnownEnemies(faction).Select(e => e.DisplayName))}; the side makes its plan"
                    : "[AI plan] nobody left to fight in sight; the side goes looking");
                BuildPlan(faction, queue.Where(CanStillAct).ToList(), spread: true);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
            finally
            {
                _restarting = false;
            }

            if (_plan == old)
            {
                old.Scouts.Clear();
                old.Context.Enemies.Clear();
            }
        }

        private static bool CanStillAct(TacticalActor actor)
        {
            EndTurnAbility endTurn = actor?.GetAbility<EndTurnAbility>();
            return actor != null && actor.IsAlive && actor.IsActive && !actor.IsDisabled && (endTurn == null || endTurn.UsesThisTurn == 0);
        }

        /// <summary>
        /// Called before each new unit takes its turn: brings the plan up to date and sorts the units still to come. True when
        /// there is more to look at: <see cref="FinishReorder"/> then does the rest over the next frames.
        /// </summary>
        internal static bool ReorderRemaining(List<TacticalActor> queue, int next)
        {
            try
            {
                if (_plan == null || _plan.Scouts.Count > 0 || _plan.TasksPending || next >= queue.Count)
                {
                    return false;
                }

                MindControlHoldPass.Refresh(_plan);
                Tasks.Refresh(_plan);

                if (Tasks.Work(PlanMsPerFrame))
                {
                    return true;
                }

                OrderRemaining(queue, next);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            return false;
        }

        private static string _lastOrder;

        /// <summary>Priorities Art of Crab gives units that must go first whatever the plan (Frenzy, worms, putting out fires).</summary>
        private const int FirstOfAllPriority = -950;
        private const int LastOfAllPriority = 1000;

        private static void OrderRemaining(List<TacticalActor> queue, int next)
        {
            if (_plan == null || next >= queue.Count)
            {
                return;
            }

            List<TacticalActor> rest = queue.GetRange(next, queue.Count - next);

            if (_plan.Scouts.Count > 0)
            {
                rest = rest.OrderBy(a => _plan.Scouts.Contains(a) ? 0 : 1).ToList();
            }
            else if (_plan.Context.Enemies.Count > 0)
            {
                HashSet<TacticalActor> controllers = new HashSet<TacticalActor>(TFTVAICombatAbilities.MindControlReservations.Pending().Select(r => r.Key));
                rest = PlanningOff ? rest : rest.OrderBy(a => Tasks.Place(a, controllers)).ToList();

                // Whoever clears the way goes before those it clears it for.
                foreach (SquadOrder order in _plan.Orders.Where(o => o.Kind == OrderKind.Suppress && IsLive(o)).ToList())
                {
                    int gunner = rest.IndexOf(order.Executor);
                    int first = order.Beneficiaries.Where(b => SupportNow(b) == SupportKind.None).Select(b => rest.IndexOf(b)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();

                    if (gunner >= 0 && first >= 0 && first < gunner)
                    {
                        rest.RemoveAt(gunner);
                        rest.Insert(first, order.Executor);
                    }
                }
            }

            for (int i = 0; i < rest.Count; i++)
            {
                queue[next + i] = rest[i];
            }

            string summary = string.Join(", ", rest.Where(a => a != null).Select(a => a.DisplayName));

            // Each unit that acts drops off the front; only a real change is worth a line.
            if (_lastOrder == null || !_lastOrder.EndsWith(summary))
            {
                TFTVLogger.Always($"[AI plan] order: {summary}");
            }

            _lastOrder = summary;
        }

        #endregion

        #region pass: tasks

        private sealed class TaskPass : ISquadPass
        {
            internal const string Source = "task";

            private const float OffPlanWeight = 0.5f;

            /// <summary>Expected damage has to beat the target's health by this much to count as a kill.</summary>
            private const float KillMargin = 1.15f;

            // What a target ends up as, in units of its worth. Harm adds up to 1 on top, less for one already out of action.
            private const float KillValue = 1.5f;
            private const float ParalysedValue = 1.5f;
            private const float PartlyParalysedValue = 0.9f;
            private const float StunnedValue = 1.1f;
            private const float StunLoss = 0.75f;

            /// <summary>Value of suppression, by the square root of the Action Points it takes: light 0.21, moderate 0.3, heavy 0.37.</summary>
            private const float SuppressedValue = 0.6f;

            /// <summary>On an enemy already heavily suppressed or worse, a unit that would take less than this share of its health does better elsewhere.</summary>
            private const float LittleHarm = 0.15f;
            private const float OutOfAction = 0.9f;

            /// <summary>
            /// The first wounds count most: attacks spread over several enemies feel better to play against than all of them on
            /// one, and leave more of them suppressed and with hurt limbs (user, 2026-12-24).
            /// </summary>
            private const float HarmCurve = 0.65f;
            private const float HarmWhenOut = 0.4f;

            /// <summary>
            /// A damaged turret fires as well as a whole one: only destroying it counts, so the first hits are worth little and
            /// the last ones a lot. Synedrion spread 14 bursts over the Pure's turrets and destroyed one (agent battles 2026-12-26).
            /// </summary>
            private const float TurretHarmCurve = 1.6f;

            /// <summary>Less than this share of the enemy's health, and this many suppression points, is not worth a task.</summary>
            private const float TooLittleHarm = 0.08f;
            private const float TooLittleTurretHarm = 0.2f;
            private const float TooLittleSuppression = 5f;
            private const float OverwatchBonus = 0.3f;
            private const float ReturnFireBonus = 0.15f;

            /// <summary>Volleys counted on from one unit: three were for Voidwalker, who walked first and fired one (playtest 2026-12-24).</summary>
            private const int MostVolleys = 2;

            private const float MeleeHitChance = 0.9f;
            private const float BlastHitChance = 0.7f;
            private const float FlameHitChance = 0.85f;
            private const float HolderMeleeReach = 2.5f;

            /// <summary>Shots land on different body parts, so not all the armour one takes off helps the next.</summary>
            private const float ShredShared = 0.5f;

            private const float FlameSpread = 4.5f;
            private const float SplashShare = 0.7f;
            private const float DotShare = 0.5f;
            private const float ArmourBreakShred = 15f;

            /// <summary>It all lands on one body part, and the AI aims at the part it can hurt most.</summary>
            private const float BreakShared = 0.8f;

            /// <summary>Share of the target's health the others must gain from a broken armour for a sniper to put off backing away.</summary>
            private const float MinBreakGain = 0.08f;
            private const float MinShredForTask = 10f;

            private const float MinGain = 0.03f;
            private const float KeepsTask = 1.1f;
            private const float MustMoveFactor = 0.95f;
            private const int ImprovementRounds = 4;

            // Heals, on the scale of a target's value times its worth (0.4-0.8).
            private const float SavesLife = 1.1f;
            private const float FreesParalysed = 0.5f;
            private const float RestoresHealth = 0.8f;
            private const float MinHealShare = 0.25f;
            private const float NearDeath = 0.75f;
            private const float TurretPatient = 0.4f;
            private const float HealReach = 1.8f;

            public string Name => Source;

            public bool IsEnabled => !PlanningOff;

            public bool NeedsSmartActors => false;

            internal readonly Dictionary<TacticalActor, UnitTask> Assignment = new Dictionary<TacticalActor, UnitTask>();

            /// <summary>Units that couldn't do their task: they decide for themselves for the rest of the turn.</summary>
            private readonly HashSet<TacticalActor> _dropped = new HashSet<TacticalActor>();

            /// <summary>
            /// How many units sent at this enemy found no way to attack it this turn. The plan only guesses at firing spots a unit
            /// has to walk to, and four Pure in a row were sent at a Synedrion on a roof none could hit (playtest 2026-12-24).
            /// </summary>
            private readonly Dictionary<TacticalActor, int> _noWay = new Dictionary<TacticalActor, int>();

            /// <summary>What each such failure leaves of the next unit's chances, if it has to walk too.</summary>
            private const float AfterNoWay = 0.25f;

            internal void NoWayTo(TacticalActor enemy)
            {
                if (enemy != null)
                {
                    _noWay[enemy] = (_noWay.TryGetValue(enemy, out int times) ? times : 0) + 1;
                }
            }

            /// <summary>Attacks made on each enemy this turn; five by three units went at one sniper (playtest 2026-12-24).</summary>
            private readonly Dictionary<TacticalActor, int> _attacks = new Dictionary<TacticalActor, int>();

            /// <summary>Who made them: one that has fired isn't still to come. Counting both filled the limit after one attack.</summary>
            private readonly HashSet<KeyValuePair<TacticalActor, TacticalActor>> _attackers = new HashSet<KeyValuePair<TacticalActor, TacticalActor>>();

            internal void NoteAttack(TacticalActor actor, AIScoredTarget result)
            {
                if (actor != null && result?.Action?.ActionDef != null && (result.Action.ActionDef.name.Contains("DeployTurret") || result.Action.ActionDef.name.Contains("ThrowTurret")))
                {
                    TFTVAITurretSpots.LogChoice(actor, result);
                }

                if (actor != null && result?.Action?.ActionDef is AIActionMoveAndAttackDef && (result.Target as TacAITarget)?.Actor is TacticalActor enemy)
                {
                    TFTVAIFlames.LogChoice(actor, result.Target as TacAITarget);
                    _noted = result.Target;
                    _notedShots = TFTVAICombatAbilities.PeekAndFallBackAI.ShotsFired;
                    _notedFirst = _attackers.Add(new KeyValuePair<TacticalActor, TacticalActor>(actor, enemy));
                    _notedCount = false;

                    // Breaking its armour is for the others' sake.
                    if (Assignment.TryGetValue(actor, out UnitTask task) && task.Breaks && task.Enemy == enemy)
                    {
                        return;
                    }

                    _attacks[enemy] = AttacksOn(enemy) + 1;
                    _notedCount = true;
                }
            }

            private IAITarget _noted;
            private int _notedShots;
            private bool _notedFirst;
            private bool _notedCount;

            /// <summary>
            /// A unit stopped on its way by an enemy coming into view hasn't attacked. It counted as if it had, so its second try
            /// was scored at a third, as one more attack on the same enemy: Sadvaqas, 7 m from a heavy, walked off instead
            /// (agent battles 2026-12-26, New Jericho against Anu).
            /// </summary>
            internal void TakeBackAttack(TacticalActor actor, AIScoredTarget result)
            {
                IAITarget noted = _noted;
                _noted = null;

                if (noted == null || actor == null || noted != result?.Target || !(noted is TacAITarget to) || !to.IsPosValid || !(to.Actor is TacticalActor enemy)
                    || TFTVAICombatAbilities.PeekAndFallBackAI.ShotsFired != _notedShots || !actor.IsAlive)
                {
                    return;
                }

                Vector3 off = actor.Pos - to.Pos;
                off.y = 0f;

                if (off.magnitude < 0.6f)
                {
                    return;
                }

                if (_notedFirst)
                {
                    _attackers.Remove(new KeyValuePair<TacticalActor, TacticalActor>(actor, enemy));
                }

                if (_notedCount)
                {
                    _attacks[enemy] = Mathf.Max(0, AttacksOn(enemy) - 1);
                }

                TFTVLogger.Always($"[AI plan] {actor.DisplayName} was stopped {off.magnitude:0} m short of where it was to attack {enemy.DisplayName} from: that attack isn't counted");
            }

            /// <summary>A unit other than this one is sent to paralyse it and still can.</summary>
            internal bool WillBeParalysed(TacticalActor enemy, TacticalActor asking)
            {
                foreach (UnitTask task in Assignment.Values)
                {
                    if (task.Paralyses && task.Enemy == enemy && task.Unit != asking && CanStillAct(task.Unit))
                    {
                        return true;
                    }
                }

                return false;
            }

            /// <summary>Others sent at it that haven't acted yet: their attacks are as good as made.</summary>
            internal int StillToAttack(TacticalActor enemy, TacticalActor asking)
            {
                int count = 0;

                foreach (UnitTask task in Assignment.Values)
                {
                    if (task.Enemy == enemy && task.Unit != asking && !task.Breaks && CanStillAct(task.Unit)
                        && !_attackers.Contains(new KeyValuePair<TacticalActor, TacticalActor>(task.Unit, enemy)))
                    {
                        count++;
                    }
                }

                return count;
            }

            /// <summary>Drones and worms don't count: three of them beside a lone sniper would leave the sniper two attacks at most.</summary>
            internal int EnemiesInPlan() => _enemies.Values.Count(r => r.LeftOut == null && !r.BlowsUp && r.Actor != null && r.Actor.IsAlive);

            internal int AttacksOn(TacticalActor enemy) => _attacks.TryGetValue(enemy, out int attacks) ? attacks : 0;

            /// <summary>Units that would cast Armour Break from where they stand; worked out once per state of the field.</summary>
            private readonly Dictionary<TacticalActor, bool> _breakers = new Dictionary<TacticalActor, bool>();

            private bool WouldBreakArmour(TacticalActor unit)
            {
                if (!_breakers.TryGetValue(unit, out bool breaks))
                {
                    _breakers[unit] = breaks = TFTVAICombatAbilities.ClassSkillsAI.WouldBreakArmour(unit);
                }

                return breaks;
            }

            /// <summary>What its own shot has to take, of the target's health, for Armour Break with nobody following up.</summary>
            private const float MinBreakerDamage = 0.15f;

            private static bool HurtsByItself(Option option, EnemyReport report)
            {
                return option.Break > 0f && option.ThroughPerRound * option.Rounds >= report.Health * MinBreakerDamage;
            }

            internal bool BreakHelps(TacticalActor unit)
            {
                if (TFTVAICombatAbilities.ClassSkillsAI.HasArmourBreakOn(unit))
                {
                    return true;
                }

                if (TaskOf(unit) is UnitTask task)
                {
                    return task.CastsBreak;
                }

                // Nobody gains by it, or the plan would have sent it.
                return !TFTVAICombatAbilities.NestAndAmbush.BacksOff(unit) && _rows.TryGetValue(unit, out UnitRow row)
                    && row.Options.Any(o => o.Enemy != null && o.Enemy.IsAlive && _enemies.TryGetValue(o.Enemy, out EnemyReport report) && HurtsByItself(o, report));
            }

            private readonly Dictionary<TacticalActor, UnitRow> _rows = new Dictionary<TacticalActor, UnitRow>();
            private readonly Dictionary<TacticalActor, EnemyReport> _enemies = new Dictionary<TacticalActor, EnemyReport>();
            private readonly Dictionary<TacticalActor, int> _groupRank = new Dictionary<TacticalActor, int>();
            private static readonly Dictionary<AIActionsTemplateDef, List<GameTagDef[]>> AttackTags = new Dictionary<AIActionsTemplateDef, List<GameTagDef[]>>();

            private int _stamp;
            private string _lastSummary;
            private string _whyNobody;
            private GameTagDef _meleeTag;

            private sealed class EnemyReport
            {
                internal TacticalActor Actor;
                internal float Health, MaxHealth, Armour, Worth;
                internal float Paralysis, ParalysisLimit;
                internal bool Stunned, Overwatch, ReturnFire, Turret;

                /// <summary>A spider drone or worm that can get to one of ours next turn.</summary>
                internal bool BlowsUp;

                /// <summary>A damaged one does as much as a whole one: only destroying it counts.</summary>
                internal bool AllOrNothing => Turret || BlowsUp;

                /// <summary>Suppression points since its last turn; below 0 when it can't be suppressed.</summary>
                internal float Suppression;

                /// <summary>Share of its next turn's Action Points gone after the attacks last given to <see cref="ValueOf"/>.</summary>
                internal float Loss;

                /// <summary>Why it is left out of the plan, null when it isn't.</summary>
                internal string LeftOut;
                internal int Stamp;

                /// <summary>Damage expected from the attacks last given to <see cref="ValueOf"/>.</summary>
                internal float Expected;
                internal readonly List<Option> Chosen = new List<Option>();
            }

            /// <summary>One thing a unit could do this turn.</summary>
            private sealed class Option
            {
                internal TacticalActor Unit;

                // An attack.
                internal TacticalActor Enemy;
                internal Weapon Weapon;

                /// <summary>Rounds fired this turn, and the share of them expected to hit.</summary>
                internal float Rounds, Hit;
                internal bool Flames, Moves;

                // A gun: the parts in view from here (null for the whole body), how far off, and what cover and shield leave of the hits.
                internal bool Gun;
                internal List<TacticalItem> Seen;
                internal float Distance, HitFactor;

                /// <summary>No shot known yet: a spot to attack from has to be found before anybody counts on it.</summary>
                internal bool NeedsSpot;
                internal Vector3? Spot;

                /// <summary>Metres it can walk and still attack once, and the Action Points the weapon has to work with.</summary>
                internal float Walk, AP;
                internal float RoundsPerAttack;

                /// <summary>Blows with what it holds; no weapon of its own.</summary>
                internal bool Bash;

                /// <summary>Suppression points it is expected to add.</summary>
                internal float Suppression;
                internal List<Option> Splash;

                // Its effects, worked out again when the enemy's state changes.
                internal int EffectStamp = -1;
                internal float RawPerRound, ThroughPerRound, Blocked, Paralysis, Shred, Burn, Dot;

                /// <summary>Armour its Armour Break is expected to take off.</summary>
                internal float Break;
                internal StunDamageKeywordDataDef StunDef;
                internal float StunValue;

                // A heal.
                internal HealAbility Heal;
                internal TacticalActor Patient;
                internal float HealWorth;
                internal string HealWhy;
            }

            private sealed class UnitRow
            {
                internal Vector3 Pos;
                internal float AP;

                /// <summary>What its next shots cost: free shots and Quick Aim change it without its AP changing.</summary>
                internal float ShotCosts;
                internal readonly HashSet<TacticalActor> Checked = new HashSet<TacticalActor>();
                internal readonly List<Option> Options = new List<Option>();

                /// <summary>Everywhere it can walk to and still attack, with the length of the way. Null until somebody asks.</summary>
                internal List<KeyValuePair<Vector3, float>> Reach;
            }

            internal void Clear()
            {
                _settling = null;
                Assignment.Clear();
                _dropped.Clear();
                _noWay.Clear();
                _attacks.Clear();
                _attackers.Clear();
                _breakers.Clear();
                _rows.Clear();
                _enemies.Clear();
                _groupRank.Clear();
                _stamp = 0;
                _lastSummary = null;
                _lastOrder = null;
                _narrowed = null;
                _shortlisted = null;
                _sawAll = null;
                _refusedTo = null;
                Refused.Clear();
                Looked.Clear();
                SawFirst.Clear();
            }

            /// <summary>The plan has found the unit a way to attack this enemy this turn.</summary>
            internal bool KnowsAShot(TacticalActor unit, TacticalActor enemy)
            {
                return _rows.TryGetValue(unit, out UnitRow row) && row.Options.Any(o => o.Enemy == enemy);
            }

            internal void Drop(TacticalActor actor)
            {
                Assignment.Remove(actor);
                _dropped.Add(actor);
            }

            public void Plan(SquadContext context, SquadPlan plan)
            {
                Assignment.Clear();
                _rows.Clear();
                _enemies.Clear();

                if (context.Enemies.Count == 0)
                {
                    Scouting.Begin(context, plan);
                    return;
                }

                if (plan.TasksPending)
                {
                    return;
                }

                foreach (TacticalActor unit in context.Actors)
                {
                    Prepare(plan, unit);
                }

                MakeInitial(plan);
            }

            #region units and enemies

            /// <summary>Why the unit gets no task, null when it can have one.</summary>
            private string OutOfPlan(TacticalActor unit)
            {
                if (!CanStillAct(unit) || unit.Equipments == null || unit.Status == null)
                {
                    return unit != null && unit.Status != null && unit.Status.HasStatus<ParalysedStatus>() ? "paralysed" : "can't act";
                }

                if (unit.Status.HasStatus<PanicStatus>())
                {
                    return "panicked";
                }

                if ((float)unit.CharacterStats.ActionPoints < 0.5f)
                {
                    return "no AP left";
                }

                if (_dropped.Contains(unit))
                {
                    return "decides for itself";
                }

                if (TFTVAICombatAbilities.BottleTest.Runs(unit))
                {
                    return "leaving the field";
                }

                if (!TFTVAICombatAbilities.AlertState.FightsCombatants(unit))
                {
                    return "has noticed nobody";
                }

                if (TFTVAICombatAbilities.NestAndAmbush.IsAmbushing(unit))
                {
                    return "lies in ambush";
                }

                // The plan doesn't know about drones. Given a crossbow task on somebody 29 m away, Zemira weighed the launcher
                // against that one enemy only (playtest 2026-12-24).
                if (TFTVAICombatAbilities.SpiderDroneLauncherAI.DronesReady(unit))
                {
                    return "has drones to launch";
                }

                // Unless its Armour Break may help the others: ShareOut decides which it is.
                if (TFTVAICombatAbilities.NestAndAmbush.BacksOff(unit) && !WouldBreakArmour(unit))
                {
                    return "backs off to watch";
                }

                if (GetSuppressOrder(unit) != null)
                {
                    return "suppresses";
                }

                return TFTVAICombatAbilities.MindControlReservations.Pending().Any(r => r.Key == unit) ? "takes control" : null;
            }

            private static bool IsStunned(TacticalActor actor)
            {
                return actor.Status.GetStatuses<StunStatus>().Any(s => s?.StunStatusDef != null && s.StunStatusDef.ActionPointsReduction >= 0.5f);
            }

            /// <summary>Hit Points its statuses (and the fire it stands in) will take; for an enemy, only those that hit before it acts.</summary>
            private static float ComingLoss(TacticalActor actor, bool beforeItActs)
            {
                return StatusForecast.ComingLosses(actor, beforeItActs).Sum(l => l.Value);
            }

            /// <summary>A vehicle about to paralyse somebody: the ASPIDA took three quarters of a soldier's turn every turn it lived.</summary>
            private const float StrikerWorth = 1.8f;

            /// <summary>
            /// One spider drone or worm against one soldier: it is spent in one blast, but that blast takes 48 HP and armour off
            /// everybody near it. They used to be left out for having no weapon: a Madman kept to a 15 % shot at a sniper with a
            /// drone 5 m away to bash, and the drones left alive hit three of its side (Blathergut's battle, 2026-12-26).
            /// </summary>
            private const float BlowsUpWorth = 0.4f;

            /// <summary>About the reach of the blast, as the turn order has it.</summary>
            private const float BlastReach = 2.5f;

            /// <summary>It runs up to somebody and blows up, and one of ours is within its next turn's reach.</summary>
            private static bool BlowsUpOnUs(SquadPlan plan, TacticalActor enemy)
            {
                if (!TFTVArtOfCrab.TurnOrder.Explodes(enemy))
                {
                    return false;
                }

                float reach = TFTVAILowThreatTargets.NextTurnReach(enemy) + BlastReach;
                return plan.Context.Actors.Any(a => a != null && a.IsAlive && !TFTVArtOfCrab.TurnOrder.Explodes(a) && Vector3.Distance(a.Pos, enemy.Pos) <= reach);
            }

            private EnemyReport Report(SquadPlan plan, TacticalActor enemy)
            {
                if (!_enemies.TryGetValue(enemy, out EnemyReport report))
                {
                    _enemies[enemy] = report = new EnemyReport { Actor = enemy, Turret = TFTVAITurretSpots.IsTurret(enemy) };
                }

                float health = Mathf.Max(1f, enemy.CharacterStats.Health);
                float armour = Mathf.Max(0f, enemy.GetAverageArmor());
                ParalysisDamageOverTimeStatus paralysis = enemy.Status.GetStatus<ParalysisDamageOverTimeStatus>();
                float paralysed = paralysis?.FullDamageValue ?? 0f;
                bool stunned = IsStunned(enemy);
                bool overwatch = enemy.Status.HasStatus<OverwatchStatus>();
                float suppression = TFTVSuppression.SuppressionRuntime.PendingPoints(enemy);
                bool blowsUp = BlowsUpOnUs(plan, enemy);

                if (report.Stamp == 0 || report.BlowsUp != blowsUp || Mathf.Abs(report.Health - health) > 0.4f || Mathf.Abs(report.Armour - armour) > 0.4f
                    || Mathf.Abs(report.Paralysis - paralysed) > 0.4f || report.Stunned != stunned || report.Overwatch != overwatch
                    || Mathf.Abs(report.Suppression - suppression) > 0.4f)
                {
                    report.Stamp++;
                    report.BlowsUp = blowsUp;
                    report.Suppression = suppression;
                    report.Health = health;
                    report.MaxHealth = Mathf.Max(health, enemy.CharacterStats.Health.Max);
                    report.Armour = armour;
                    report.Paralysis = paralysed;
                    report.Stunned = stunned;
                    report.Overwatch = overwatch;
                    float limit = paralysis != null ? StatusForecast.GetParalysisThreshold(paralysis) : float.NaN;
                    report.ParalysisLimit = limit > 0f ? limit : Mathf.Max(1f, enemy.CharacterStats.Endurance);
                    report.ReturnFire = enemy.GetAbility<ReturnFireAbility>() != null && !TFTVSuppression.SuppressionRuntime.BlocksReactionFire(enemy);
                    report.LeftOut = null;

                    if (enemy.Status.HasStatus<ParalysedStatus>() || paralysed >= report.ParalysisLimit)
                    {
                        report.LeftOut = "paralysed";
                    }
                    else if (!blowsUp && (enemy.Equipments == null || !enemy.Equipments.GetWeapons().Any(w => w != null && w.IsUsable)))
                    {
                        report.LeftOut = "has no weapon it can use";
                    }
                    else if (ComingLoss(enemy, beforeItActs: true) >= health)
                    {
                        report.LeftOut = "will die before it acts";
                    }
                }

                // By its square root, or the one worth most would draw everybody.
                report.Worth = Mathf.Sqrt(Mathf.Max(0.1f, AIUtil.GetEnemyWeight(plan.Faction.AIBlackboard, enemy)) * (StrikesUs(enemy) ? StrikerWorth : report.BlowsUp ? BlowsUpWorth : 1f)
                    * (plan.TargetWorth.TryGetValue(enemy, out float extra) ? extra : 1f));

                return report;
            }

            /// <summary>A target the whole side holds fire on (mind control).</summary>
            private static bool IsHeld(SquadPlan plan, TacticalActor target)
            {
                return plan.Weights.Any(w => w.Executor == null && w.Target == target && w.Multiplier <= 0f && (w.StillApplies == null || w.StillApplies()));
            }

            #endregion

            #region options

            /// <summary>Works out what the unit could do from where it stands; kept until it moves or spends AP.</summary>
            internal void Prepare(SquadPlan plan, TacticalActor unit)
            {
                try
                {
                    if (OutOfPlan(unit) != null)
                    {
                        _rows.Remove(unit);
                        return;
                    }

                    float ap = unit.CharacterStats.ActionPoints;
                    float costs = ShotCosts(unit);
                    bool walking = TFTVTacticalTempo.AIMoves.IsWalker(unit);

                    if (!_rows.TryGetValue(unit, out UnitRow row)
                        || (!walking && ((row.Pos - unit.Pos).sqrMagnitude > 0.1f || Mathf.Abs(row.AP - ap) > 0.1f || Mathf.Abs(row.ShotCosts - costs) > 0.1f)))
                    {
                        _rows[unit] = row = new UnitRow { Pos = unit.Pos, AP = ap, ShotCosts = costs };
                    }

                    // The others mustn't rely on shots a technician won't have the AP for once its turrets are up.
                    float attackAP = Mathf.Max(0f, ap - TurretAP(plan, unit, ap));

                    // With a turret still in hand it puts that up or walks to where it can (TurretsFirst), and fires only to finish
                    // somebody: Pulse and Vortex had attacks to their names all turn that they never made, and each took up one of
                    // the two an enemy gets (playtest 2026-12-25).
                    bool turretFirst = DeploysTurrets(unit) && TFTVAITurretSpots.KeepsTurret(unit);

                    foreach (TacticalActor enemy in plan.Context.Enemies)
                    {
                        // Not ticked off while it can't go for it: it may be able to later in the turn.
                        if (enemy.IsAlive && TFTVAICombatAbilities.AlertState.CanTarget(unit, enemy) && row.Checked.Add(enemy))
                        {
                            int had = row.Options.Count;
                            AddAttacks(plan, unit, enemy, row.Options, attackAP);

                            if (turretFirst)
                            {
                                row.Options.RemoveAll(o => o.Enemy == enemy && (o.Moves || o.Bash || !TFTVAILowThreatTargets.ExpectsKill(o.Weapon, enemy)));
                            }

                            if (row.Options.Count > had && !_enemies.ContainsKey(enemy))
                            {
                                Report(plan, enemy);
                            }

                            for (int i = had; i < row.Options.Count; i++)
                            {
                                WorkOut(row.Options[i], _enemies[enemy]);
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            /// <summary>About how far from the technician an enemy can be for a turret put up this turn to cover it.</summary>
            private const float TurretReach = 25f;

            private static bool DeploysTurrets(TacticalActor unit)
            {
                AIActionsTemplateDef template = ((IAIActor)unit).ActionsTemplateDef;
                return template != null && template.ActionDefs.Any(d => d != null && d.name == "MoveAndDeployTurret_AIActionDef");
            }

            /// <summary>AP that will go into the turrets the unit carries: it puts them up before anything else it does.</summary>
            private static float TurretAP(SquadPlan plan, TacticalActor unit, float ap)
            {
                if (!DeploysTurrets(unit))
                {
                    return 0f;
                }

                float total = 0f;

                foreach (Equipment equipment in unit.Equipments.Equipments)
                {
                    DeployTurretAbilityDef deploy = equipment?.EquipmentDef?.Abilities?.OfType<DeployTurretAbilityDef>().FirstOrDefault();

                    if (deploy == null || !equipment.IsUsable)
                    {
                        continue;
                    }

                    float cost = deploy.ActionPointCost * unit.CharacterStats.ActionPoints.Max;

                    if (total + cost <= ap + 0.01f)
                    {
                        total += cost;
                    }
                }

                return total > 0f && plan.Context.Enemies.Any(e => e.IsAlive && (e.Pos - unit.Pos).sqrMagnitude <= TurretReach * TurretReach) ? total : 0f;
            }

            private static float ShotCosts(TacticalActor unit)
            {
                return unit.Equipments.GetWeapons().Where(w => w?.WeaponDef != null && w.IsUsable).Sum(w => TFTVAICombatAbilities.Stances.ShotCostNow(unit, w));
            }

            /// <summary>
            /// Attacks its AP pays for, the first at what it costs now. By the weapon's own cost a flamethrower whose shot
            /// Starting Volley had made free was out of the plan (2026-12-24).
            /// </summary>
            private static int AffordableAttacks(TacticalActor unit, Weapon weapon, float ap, out float first)
            {
                first = TFTVAICombatAbilities.Stances.ShotCostNow(unit, weapon);

                if (ap < first - 0.01f)
                {
                    return 0;
                }

                return first < unit.Equipments.GetAPToUseEquipment(weapon) - 0.01f
                    ? 1 + TFTVAICombatAbilities.SuppressAI.AffordableBursts(unit, weapon, ap - first)
                    : TFTVAICombatAbilities.SuppressAI.AffordableBursts(unit, weapon, ap);
            }

            /// <summary>Whether the AI has an attack action that takes this weapon: without one a task with it could never be done.</summary>
            private static bool HasAttackActionFor(TacticalActor unit, Weapon weapon)
            {
                AIActionsTemplateDef template = ((IAIActor)unit).ActionsTemplateDef;

                if (template == null)
                {
                    return false;
                }

                if (!AttackTags.TryGetValue(template, out List<GameTagDef[]> tags))
                {
                    AttackTags[template] = tags = template.ActionDefs
                        .Where(d => d is AIActionMoveAndAttackDef && d.Evaluations != null)
                        .SelectMany(d => d.Evaluations)
                        .Select(e => e.TargetGeneratorDef)
                        .OfType<AIActorEquipmentTargetGeneratorDef>()
                        .Select(g => g.EquipmentTags)
                        .ToList();
                }

                return tags.Any(t => t == null || t.Length == 0 || t.Any(tag => weapon.GameTags.Contains(tag)));
            }

            private void AddAttacks(SquadPlan plan, TacticalActor unit, TacticalActor enemy, List<Option> options, float ap)
            {
                if (_meleeTag == null)
                {
                    _meleeTag = TFTVMain.Main.DefCache.GetDef<GameTagDef>("MeleeWeapon_TagDef");
                }

                float distance = Vector3.Distance(unit.Pos, enemy.Pos);

                // Stance holders and nested snipers don't walk out to attack: only shots from here, strikes next to them.
                bool holding = TFTVAICombatAbilities.Stances.HoldsPosition(unit) || TFTVAICombatAbilities.NestAndAmbush.IsNested(unit);

                if (distance <= (holding ? HolderMeleeReach : BashReach)
                    && TFTVAICombatAbilities.BashAI.TryExpect(unit, enemy, ap, out float blow, out int blows, out float path))
                {
                    options.Add(new Option
                    {
                        Unit = unit,
                        Enemy = enemy,
                        Bash = true,
                        Rounds = Mathf.Min(blows, MostBlows),
                        Hit = MeleeHitChance,
                        RawPerRound = blow,
                        ThroughPerRound = blow,
                        Moves = path > 0.5f
                    });
                }

                bool oddTarget = TFTVAITurretSpots.IsTurret(enemy) || TFTVArtOfCrab.TurnOrder.Explodes(enemy);

                foreach (Weapon weapon in unit.Equipments.GetWeapons())
                {
                    // Some weapons are kept from turrets, drones and worms: paralysis does nothing to a machine.
                    if (weapon?.WeaponDef == null || !weapon.IsUsable || !HasAttackActionFor(unit, weapon)
                        || (oddTarget && !TFTVArtOfCrab.TargetCulling.BadTargets.IsValidTarget(unit, new TacticalAbilityTarget(enemy), weapon)))
                    {
                        continue;
                    }

                    int attacks = AffordableAttacks(unit, weapon, ap, out float cost);

                    if (attacks <= 0)
                    {
                        continue;
                    }

                    float walk = holding ? 0f : Mathf.Min(Mathf.Max(0f, ap - cost) * unit.TacticalNav.DistanceToAPFactor, unit.MaxMoveRange);
                    bool needsSpot = false;
                    float blast = TFTVAITargetSelection.BlastRadius(weapon.WeaponDef);
                    bool flames = WeaponRoles.IsFlamethrower(weapon);
                    bool moves = false;
                    float hit;
                    bool gun = false;
                    TFTVAIHitChance.Estimate? view = null;
                    float gunDistance = Mathf.Max(1f, distance);
                    float seenShare = UnknownSeenShare;

                    if (flames || blast > 0f)
                    {
                        float range = WeaponRoles.RangeOf(weapon);

                        // Straight lines: a cone has to get round corners, so not all of the walk counts.
                        if (!weapon.HasCharges || distance > range + walk * 0.7f || (blast > 0f && distance < blast + 1f)
                            || CatchesFriends(plan, unit, enemy, flames ? 2f : blast + 0.5f))
                        {
                            continue;
                        }

                        moves = distance > range;
                        needsSpot = !flames;
                        hit = flames ? FlameHitChance : BlastHitChance;
                        attacks = 1;
                    }
                    else if (TFTVAICombatAbilities.SuppressAI.CanFire(weapon))
                    {
                        bool here = TFTVAICombatAbilities.SuppressAI.HasShot(unit, weapon, enemy, unit.Pos);

                        // It wouldn't take that one: at its turn it moves up instead (NotFromTooFar).
                        if (here && !holding && TooFar(weapon, enemy, unit.Pos) && ap * unit.TacticalNav.DistanceToAPFactor > WorthAdvancing
                            && !TFTVAICombatAbilities.PeekAndFallBackAI.HasAttackedThisTurn(unit) && !TFTVAICombatAbilities.Rescuees.IsDefending(unit))
                        {
                            here = false;
                        }

                        if (here)
                        {
                            if (TFTVAIHitChance.TryFrom(weapon, enemy, unit.Pos, AttackType.Regular, out TFTVAIHitChance.Estimate estimate))
                            {
                                hit = estimate.Chance;
                                view = estimate;
                                seenShare = (float)estimate.PartsSeen / Mathf.Max(1, estimate.PartsInAll);
                            }
                            else
                            {
                                hit = TFTVAIHitChance.Roughly(weapon, enemy, distance);
                            }

                            gun = TFTVAIHitChance.Covers(weapon);
                            attacks = Mathf.Min(attacks, MostVolleys);
                        }
                        else if (walk > 1f && distance <= weapon.WeaponDef.EffectiveRange + walk * 0.5f)
                        {
                            // It may not find a shot there either (four times in one battle, playtest 2026-12-24).
                            gunDistance = Mathf.Max(1f, distance - walk * 0.5f);
                            hit = TFTVAIHitChance.AfterWalk(weapon, enemy, gunDistance);
                            gun = TFTVAIHitChance.Covers(weapon);
                            attacks = Mathf.Clamp(attacks - 1, 1, MostVolleys);
                            moves = needsSpot = true;
                        }
                        else
                        {
                            continue;
                        }
                    }
                    else if (_meleeTag != null && weapon.WeaponDef.Tags.Contains(_meleeTag))
                    {
                        if (holding)
                        {
                            if (distance > HolderMeleeReach)
                            {
                                continue;
                            }
                        }
                        else
                        {
                            // By the real path and the AP left after it, not a straight line.
                            attacks = TFTVAICombatAbilities.MeleeReach.StrikesThisTurn(unit, weapon, enemy, ap);
                            moves = distance > HolderMeleeReach;
                        }

                        if (attacks <= 0)
                        {
                            continue;
                        }

                        hit = MeleeHitChance;
                    }
                    else
                    {
                        continue;
                    }

                    DamagePayload payload = weapon.WeaponDef.DamagePayload;

                    float pastShield = TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(weapon)
                        && TFTVVanillaFixes.Tactical.ShieldDeployedTacticalVanillaFixes.ShieldFaces(enemy, unit.Pos) ? (moves ? HitsRoundShield : HitsPastShield) : 1f;
                    hit *= pastShield;

                    Option option = new Option
                    {
                        Unit = unit,
                        Enemy = enemy,
                        Weapon = weapon,
                        Rounds = Mathf.Max(1, payload.AutoFireShotCount) * Mathf.Max(1, payload.ProjectilesPerShot) * attacks,
                        Hit = hit,
                        Flames = flames,
                        Moves = moves,
                        Gun = gun,
                        NeedsSpot = needsSpot,
                        Walk = walk,
                        AP = ap,
                        RoundsPerAttack = Mathf.Max(1, payload.AutoFireShotCount) * Mathf.Max(1, payload.ProjectilesPerShot),
                        Seen = view?.Seen,
                        Distance = gunDistance,
                        HitFactor = TFTVAIHitChance.CoverFactor(view, moves) * pastShield,
                        Suppression = TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(weapon)
                            ? TFTVAICombatAbilities.SuppressAI.ExpectedPointsPerBurst(weapon, seenShare) * attacks * pastShield / TFTVSuppression.SuppressionSettings.GetThresholdMultiplierFor(enemy) : 0f
                    };

                    float spread = flames ? FlameSpread : blast;

                    if (spread > 0f)
                    {
                        option.Splash = plan.Context.Enemies
                            .Where(e => e != enemy && e.IsAlive && Vector3.Distance(e.Pos, enemy.Pos) <= spread)
                            .Select(e => new Option { Unit = unit, Enemy = e, Weapon = weapon, Rounds = option.Rounds, Hit = hit * SplashShare, Flames = flames })
                            .ToList();
                    }

                    options.Add(option);
                }
            }

            /// <summary>For the log: why a unit with a melee weapon has no attack on the enemy nearest to it.</summary>
            private static string Nearest(SquadPlan plan, TacticalActor unit)
            {
                TacticalActor near = plan.Context.Enemies.Where(e => e != null && e.IsAlive).OrderBy(e => (e.Pos - unit.Pos).sqrMagnitude).FirstOrDefault();
                Weapon weapon = unit.Equipments?.GetWeapons().FirstOrDefault(TFTVAICombatAbilities.MeleeReach.IsMelee);

                if (near == null || weapon == null)
                {
                    return "";
                }

                float ap = unit.CharacterStats.ActionPoints;
                return $" [{near.DisplayName} {Vector3.Distance(near.Pos, unit.Pos):0.0} m, way {TFTVAICombatAbilities.MeleeReach.PathCost(unit, near):0.0}, AP {ap:0.0}, strike costs {unit.Equipments.GetAPToUseEquipment(weapon):0.0}" +
                    $"{(HasAttackActionFor(unit, weapon) ? "" : ", no action takes the weapon")}{(TFTVAICombatAbilities.Stances.HoldsPosition(unit) ? ", holds its position" : "")}" +
                    $"{(TFTVAICombatAbilities.NestAndAmbush.IsNested(unit) ? ", nested" : "")}, affords {AffordableAttacks(unit, weapon, ap, out _)}]";
            }

            /// <summary>Further off than this a unit has to go out of its way to bash somebody.</summary>
            private const float BashReach = 8f;
            private const int MostBlows = 4;

            /// <summary>How much of somebody is taken to be in view before the unit knows.</summary>
            private const float UnknownSeenShare = 0.6f;

            /// <summary>Share of the rounds that still get somewhere when the target's raised shield faces the gun.</summary>
            private const float HitsPastShield = 0.2f;

            /// <summary>
            /// The same for a unit that walks first and may get round it. It counted as no shield at all: Cytherea was sent at one
            /// 25 m off, wouldn't take the shot when its turn came and walked out into the open (playtest 2026-12-25).
            /// </summary>
            private const float HitsRoundShield = 0.4f;

            /// <summary>Of two targets equally good, the one right next to the unit.</summary>
            private const float RightNextToGain = 1.5f;

            private static bool CatchesFriends(SquadPlan plan, TacticalActor unit, TacticalActor enemy, float radius)
            {
                return plan.Faction.TacticalActors.Any(a => a != null && a != unit && a.IsAlive && (a.Pos - enemy.Pos).sqrMagnitude <= radius * radius);
            }

            #region firing spots

            // The plan used to compare straight distances only: 16 of 24 attacks planned after a walk couldn't be made when their
            // turn came, most of them because no spot in reach had a line of fire (two test battles, 2026-12-26). Now a spot is
            // found first, out of those the unit can walk to and still attack, by the same checks the AI scores spots with. Only
            // the attacks that would be picked are looked into; those with no spot go and the tasks are shared out again.

            /// <summary>Spots looked at for one attack, and good ones after which it stops.</summary>
            private const int MostSpots = 150;
            private const int EnoughSpots = 6;

            /// <summary>Times the tasks are shared out again because an attack turned out to have no spot.</summary>
            private const int SpotRounds = 10;

            /// <summary>Spots between two looks at the clock.</summary>
            private const int SpotsAtATime = 4;

            private readonly List<Option> _toCheck = new List<Option>();
            private IEnumerator<bool> _settling;
            private int _spots, _attacksChecked, _attacksDropped;
            private double _spotsMs;

            /// <summary>Where the time went: movement areas, lines of fire, hit chances, friends in the way.</summary>
            private static readonly Stopwatch AreaTime = new Stopwatch(), LineTime = new Stopwatch(), ChanceTime = new Stopwatch(), FriendTime = new Stopwatch();

            internal string SpotsLookedAt()
            {
                return $"{_spots} firing spots for {_attacksChecked} attacks in {_spotsMs:0} ms (areas {AreaTime.Elapsed.TotalMilliseconds:0}, lines {LineTime.Elapsed.TotalMilliseconds:0}, " +
                    $"chances {ChanceTime.Elapsed.TotalMilliseconds:0}, friends {FriendTime.Elapsed.TotalMilliseconds:0}), {_attacksDropped} without a shot" +
                    (TestQuickLook ? $"; quick look right {QuickRight} times, wrong {QuickWrong} times" : "");
            }

            private static readonly AccessTools.FieldRef<AIBlackboard, Dictionary<AIBlackboardShootTargetData, List<KeyValuePair<TacticalAbilityTarget, float>>>> ShotsKept =
                AccessTools.FieldRefAccess<AIBlackboard, Dictionary<AIBlackboardShootTargetData, List<KeyValuePair<TacticalAbilityTarget, float>>>>("_targetables");

            /// <summary>The AI keeps lines of fire by spot and target until its next decision, however far the target has gone since.</summary>
            internal void ForgetShots(TacticalFaction faction)
            {
                try
                {
                    if (faction?.AIBlackboard != null)
                    {
                        ShotsKept(faction.AIBlackboard).Clear();
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            /// <summary>Goes on sharing out the tasks for about this long. True when it isn't done yet.</summary>
            internal bool Work(double milliseconds)
            {
                if (_settling == null)
                {
                    return false;
                }

                try
                {
                    Stopwatch stopwatch = Stopwatch.StartNew();

                    while (_settling.MoveNext())
                    {
                        if (stopwatch.Elapsed.TotalMilliseconds >= milliseconds)
                        {
                            return true;
                        }
                    }
                }
                catch (Exception e)
                {
                    Assignment.Clear();
                    TFTVLogger.Error(e);
                }

                _settling = null;
                return false;
            }

            private void StartSettling(SquadPlan plan, bool initial)
            {
                _spots = _attacksChecked = _attacksDropped = 0;
                _spotsMs = 0;
                AreaTime.Reset();
                LineTime.Reset();
                ChanceTime.Reset();
                FriendTime.Reset();

                if (initial)
                {
                    NoLine.Clear();
                }

                _settling = Settle(plan, initial).GetEnumerator();
            }

            private IEnumerable<bool> Settle(SquadPlan plan, bool initial)
            {
                for (int round = 0; round < SpotRounds; round++)
                {
                    if (ShareOut(plan, initial, final: false))
                    {
                        yield break;
                    }

                    yield return true;

                    foreach (Option option in _toCheck.ToList())
                    {
                        foreach (bool more in LookForSpot(option))
                        {
                            yield return more;
                        }
                    }
                }

                ShareOut(plan, initial, final: true);
            }

            private IEnumerable<bool> LookForSpot(Option option)
            {
                TacticalActor unit = option.Unit, enemy = option.Enemy;
                Weapon weapon = option.Weapon;
                float blast = TFTVAITargetSelection.BlastRadius(weapon.WeaponDef);
                Stopwatch stopwatch = Stopwatch.StartNew();
                Vector3? best = null;
                TFTVAIHitChance.Estimate? view = null;
                float bestWorth = 0f, bestWay = 0f;
                int looked = 0, good = 0;
                _attacksChecked++;

                foreach (KeyValuePair<Vector3, float> place in Places(option, blast))
                {
                    if (++looked % SpotsAtATime == 0)
                    {
                        _spotsMs += stopwatch.Elapsed.TotalMilliseconds;
                        yield return true;
                        stopwatch.Restart();
                    }

                    // Of two alike the nearer one: that leaves more for a second volley.
                    float nearness = 1f - 0.3f * place.Value / Mathf.Max(1f, option.Walk);

                    if (!CanAttackFrom(option, place.Key, blast, nearness, bestWorth, out float worth, out TFTVAIHitChance.Estimate? seen))
                    {
                        continue;
                    }

                    good++;

                    if (worth > bestWorth)
                    {
                        bestWorth = worth;
                        bestWay = place.Value;
                        best = place.Key;
                        view = seen;
                    }

                    if (blast > 0f || good >= EnoughSpots)
                    {
                        break;
                    }
                }

                _spots += looked;
                option.NeedsSpot = false;

                if (best == null)
                {
                    _attacksDropped++;

                    if (_rows.TryGetValue(unit, out UnitRow row))
                    {
                        row.Options.Remove(option);
                    }

                    TFTVLogger.Always($"[AI plan] {unit.DisplayName} can't attack {enemy.DisplayName} with {weapon.WeaponDef.name.Replace("_WeaponDef", "")} this turn: " +
                        $"no shot from the {looked} spots looked at within {option.Walk:0.#} m");
                }
                else
                {
                    option.Spot = best;
                    option.Moves = bestWay > 0.1f;

                    if (blast <= 0f)
                    {
                        TakeSpot(option, best.Value, bestWay, view);
                    }
                }

                _spotsMs += stopwatch.Elapsed.TotalMilliseconds;
            }

            /// <summary>What the attack does from there, in place of the guess it was picked by.</summary>
            private void TakeSpot(Option option, Vector3 spot, float way, TFTVAIHitChance.Estimate? view)
            {
                TacticalActor unit = option.Unit, enemy = option.Enemy;
                float ap = option.AP - way / Mathf.Max(0.01f, unit.TacticalNav.DistanceToAPFactor);
                int attacks = Mathf.Clamp(AffordableAttacks(unit, option.Weapon, ap, out _), 1, MostVolleys);
                bool gun = TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(option.Weapon);
                float pastShield = gun && TFTVVanillaFixes.Tactical.ShieldDeployedTacticalVanillaFixes.ShieldFaces(enemy, spot) ? HitsPastShield : 1f;
                float seenShare = view.HasValue ? (float)view.Value.PartsSeen / Mathf.Max(1, view.Value.PartsInAll) : UnknownSeenShare;

                option.Distance = Mathf.Max(1f, Vector3.Distance(spot, enemy.Pos));
                option.Hit = (view?.Chance ?? TFTVAIHitChance.Roughly(option.Weapon, enemy, option.Distance)) * pastShield;
                option.Rounds = option.RoundsPerAttack * attacks;
                option.Seen = view?.Seen;
                option.HitFactor = TFTVAIHitChance.CoverFactor(view, false) * pastShield;
                option.Suppression = gun ? TFTVAICombatAbilities.SuppressAI.ExpectedPointsPerBurst(option.Weapon, seenShare) * attacks * pastShield
                    / TFTVSuppression.SuppressionSettings.GetThresholdMultiplierFor(enemy) : 0f;
                option.EffectStamp = -1;
                WorkOut(option, _enemies[enemy]);
            }

            /// <summary>
            /// The same as the AI asks of a spot: a line of fire, nobody of ours in the way or in the blast, near enough. Friends are
            /// only looked for when the spot beats the best one so far.
            /// </summary>
            private static bool CanAttackFrom(Option option, Vector3 from, float blast, float nearness, float best, out float worth, out TFTVAIHitChance.Estimate? seen)
            {
                worth = 0f;
                seen = null;
                TacticalActor unit = option.Unit, enemy = option.Enemy;
                Weapon weapon = option.Weapon;

                LineTime.Start();
                TacticalAbilityTarget aim = LineFrom(unit, weapon, enemy, from);
                LineTime.Stop();

                if (aim == null)
                {
                    return false;
                }

                worth = nearness;

                if (blast <= 0f)
                {
                    ChanceTime.Start();
                    bool near = WorthFrom(option, from, out float shot, out seen);
                    ChanceTime.Stop();

                    if (!near)
                    {
                        return false;
                    }

                    worth *= shot;

                    if (worth <= best)
                    {
                        return true;
                    }
                }

                FriendTime.Start();
                bool clear = HitsEnemiesOnly(unit, weapon, aim);
                FriendTime.Stop();
                return clear;
            }

            /// <summary>
            /// Spots from which the game found no line of fire at the enemy, who stood there. The tasks are shared out again after
            /// every unit's turn, and the same attack was looked into anew each time.
            /// </summary>
            private readonly struct Blocked : IEquatable<Blocked>
            {
                private readonly TacticalActor _enemy;
                private readonly Vector3 _at, _from;

                internal Blocked(TacticalActor enemy, Vector3 from)
                {
                    _enemy = enemy;
                    _at = enemy.Pos;
                    _from = from;
                }

                public bool Equals(Blocked other) => ReferenceEquals(_enemy, other._enemy) && _at.Equals(other._at) && _from.Equals(other._from);
                public override bool Equals(object other) => other is Blocked blocked && Equals(blocked);
                public override int GetHashCode() => _at.GetHashCode() * 31 + _from.GetHashCode();
            }

            private static readonly HashSet<Blocked> NoLine = new HashSet<Blocked>();

            /// <summary>For tests: asks the game about the spots the quick look rules out as well, and counts where it was wrong.</summary>
            internal static bool TestQuickLook;
            internal static int QuickRight, QuickWrong;

            /// <summary>The shot the AI would take at the enemy from there, null without a line of fire.</summary>
            private static TacticalAbilityTarget LineFrom(TacticalActor unit, Weapon weapon, TacticalActor enemy, Vector3 from)
            {
                bool direct = weapon.GetDamagePayload().DamageDeliveryType != DamageDeliveryType.Parabola;
                Blocked spot = new Blocked(enemy, from);

                if (direct && NoLine.Contains(spot))
                {
                    return null;
                }

                bool hopeless = direct && !MightSee(from, enemy);
                TacticalAbilityTarget aim = null;

                if (!hopeless || TestQuickLook)
                {
                    List<KeyValuePair<TacticalAbilityTarget, float>> shots = unit.TacticalFaction.AIBlackboard.GetShootTargetsWithScores(weapon,
                        new TacticalAbilityTarget { Actor = enemy, ActorGridPosition = enemy.Pos }, from);
                    aim = shots != null && shots.Count > 0 ? shots[0].Key : null;
                }

                if (hopeless && TestQuickLook)
                {
                    if (aim == null)
                    {
                        QuickRight++;
                    }
                    else
                    {
                        QuickWrong++;
                        TFTVLogger.Always($"[AI plan] quick look wrong: {unit.DisplayName} at {from} has a line at {enemy.DisplayName} at {enemy.Pos}, firing from {aim.ShootFromPos}");
                    }
                }

                if (direct && aim == null)
                {
                    NoLine.Add(spot);
                }

                return aim;
            }

            private const float GunHeight = 1.5f;
            private const float StepOut = 1f;

            /// <summary>Launchers on the back and the guns of vehicles look over what stops a rifle.</summary>
            private const float HighGun = 1f;

            private static readonly Vector3[] FiresFrom =
            {
                Vector3.zero, new Vector3(StepOut, 0f, 0f), new Vector3(-StepOut, 0f, 0f), new Vector3(0f, 0f, StepOut), new Vector3(0f, 0f, -StepOut),
                new Vector3(0f, HighGun, 0f)
            };

            /// <summary>
            /// A few plain lines from there, or a step to any side, to the enemy's head, middle and feet. The game's own check costs
            /// 2.2 ms a spot, most of all where there is nothing to hit: it tries every part of the body (test battles, 2026-12-26).
            /// </summary>
            private static bool MightSee(Vector3 from, TacticalActor enemy)
            {
                float top = 0f, bottom = float.MaxValue;
                Vector3 head = enemy.Pos + Vector3.up * GunHeight, feet = enemy.Pos;

                foreach (Transform point in enemy.GetAimPoints())
                {
                    if (point == null)
                    {
                        continue;
                    }

                    float height = point.position.y - enemy.Pos.y;

                    if (height > top)
                    {
                        top = height;
                        head = point.position;
                    }

                    if (height < bottom)
                    {
                        bottom = height;
                        feet = point.position;
                    }
                }

                foreach (Vector3 side in FiresFrom)
                {
                    Vector3 gun = from + side + Vector3.up * GunHeight;

                    if (Sees(gun, head) || Sees(gun, (head + feet) / 2f) || Sees(gun, feet))
                    {
                        return true;
                    }
                }

                return false;
            }

            private static bool Sees(Vector3 gun, Vector3 point)
            {
                return !Physics.Linecast(gun, point, UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore);
            }

            private static bool HitsEnemiesOnly(TacticalActor unit, Weapon weapon, TacticalAbilityTarget aim)
            {
                bool any = false;

                foreach (TacticalActorBase hit in AIUtil.GetAffectedTargetsByShooting(aim.ShootFromPos, unit, weapon, aim, null))
                {
                    FactionRelation relation = unit.RelationTo(hit);

                    if (relation == FactionRelation.Friend)
                    {
                        return false;
                    }

                    any |= relation == FactionRelation.Enemy;
                }

                return any;
            }

            /// <summary>What a gun is good for from there. False when that is too far.</summary>
            private static bool WorthFrom(Option option, Vector3 from, out float worth, out TFTVAIHitChance.Estimate? seen)
            {
                worth = 0f;
                seen = null;
                TacticalActor unit = option.Unit, enemy = option.Enemy;
                Weapon weapon = option.Weapon;

                if (TooFar(weapon, enemy, from))
                {
                    return false;
                }

                float chance;

                if (TFTVAIHitChance.TryFrom(weapon, enemy, from, AttackType.Regular, out TFTVAIHitChance.Estimate estimate))
                {
                    seen = estimate;
                    chance = estimate.Chance;
                }
                else
                {
                    chance = TFTVAIHitChance.Roughly(weapon, enemy, Vector3.Distance(from, enemy.Pos));
                }

                worth = Mathf.Max(0.001f, chance) * TFTVAICrowdedSpots.Factor(unit, enemy, from);
                return true;
            }

            /// <summary>Where it is for something thrown, then spots all over what it can walk to, some near and some far at any time.</summary>
            private IEnumerable<KeyValuePair<Vector3, float>> Places(Option option, float blast)
            {
                TacticalActor unit = option.Unit;
                Vector3 enemy = option.Enemy.Pos;
                float least = blast > 0f ? blast + TFTVAITargetSelection.OwnBlastMargin : 0f;
                float most = blast > 0f ? WeaponRoles.RangeOf(option.Weapon) : option.Weapon.WeaponDef.EffectiveRange * 1.5f;

                bool InRange(Vector3 pos)
                {
                    float distance = Vector3.Distance(pos, enemy);
                    return distance >= least && distance <= most;
                }

                if (blast > 0f && InRange(unit.Pos))
                {
                    yield return new KeyValuePair<Vector3, float>(unit.Pos, 0f);
                }

                if (option.Walk <= 0.5f)
                {
                    yield break;
                }

                List<KeyValuePair<Vector3, float>> places = ReachOf(unit).Where(p => p.Value <= option.Walk && InRange(p.Key)).ToList();
                int step = Mathf.Max(4, Mathf.CeilToInt((float)places.Count / MostSpots) * 4), given = 0;

                foreach (int start in new[] { 0, step / 2, step / 4, step * 3 / 4 })
                {
                    for (int i = start; i < places.Count && given < MostSpots; i += step)
                    {
                        given++;
                        yield return places[i];
                    }
                }
            }

            /// <summary>
            /// The movement area as the AI's own spots come from it, worked out aside: the game keeps the last one for each unit
            /// and all of them share one path request.
            /// </summary>
            private List<KeyValuePair<Vector3, float>> ReachOf(TacticalActor unit)
            {
                if (!_rows.TryGetValue(unit, out UnitRow row))
                {
                    return new List<KeyValuePair<Vector3, float>>();
                }

                if (row.Reach == null)
                {
                    row.Reach = new List<KeyValuePair<Vector3, float>>();
                    float range = row.Options.Where(o => o.NeedsSpot).Select(o => o.Walk).DefaultIfEmpty(0f).Max();
                    AreaTime.Start();

                    if (range > 0.5f && !unit.HasImmobilizingStatus)
                    {
                        TacticalPathRequest request = (TacticalPathRequest)unit.TacticalNav.CreatePathRequest();
                        request.NavAreas = unit.TacticalNav.NavAreas;
                        request.NavigationSettings.NavMeshPostProcess = false;
                        request.NavigationSettings.PathRequestPostProcess = false;
                        request.MaxPathLength = range;
                        request.Src = unit.Pos;
                        request.Dst = Base.Utils.Maths.Utl.Vector3NaN;
                        request.FloodedPoints.Clear();
                        request.Calculate();
                        row.Reach.AddRange(request.FloodedPoints.Where(p => p.DistanceToStart >= 0.5f && p.DistanceToStart <= range)
                            .OrderBy(p => p.DistanceToStart).Select(p => new KeyValuePair<Vector3, float>(p.Point, p.DistanceToStart)));
                    }

                    AreaTime.Stop();
                }

                return row.Reach;
            }

            /// <summary>A shot the unit wouldn't take if it could move up instead (NotFromTooFar).</summary>
            private static bool TooFar(Weapon weapon, TacticalActor enemy, Vector3 from)
            {
                return TFTVAIHitChance.Covers(weapon) && Vector3.Distance(from, enemy.Pos) > weapon.WeaponDef.EffectiveRange * FarShare
                    && (!TFTVAIHitChance.TryFrom(weapon, enemy, from, AttackType.Regular, out TFTVAIHitChance.Estimate shot) || shot.Chance < FarChance);
            }

            #endregion

            /// <summary>What the attack does to the enemy as it is now.</summary>
            private void WorkOut(Option option, EnemyReport report)
            {
                // Blows are worked out when the option is made, armour included.
                if (option.Bash || option.EffectStamp == report.Stamp)
                {
                    return;
                }

                option.EffectStamp = report.Stamp;
                option.RawPerRound = option.Paralysis = option.Shred = option.Break = option.Burn = option.Dot = option.StunValue = 0f;
                option.StunDef = null;

                TacticalActor enemy = option.Enemy;
                DamagePayload payload = option.Weapon.GetDamagePayload();
                ItemSlot torso = TorsoOf(enemy);

                if (torso != null)
                {
                    DamageResult perRound = default(DamageResult);
                    payload.CalculateDamageResultForAiTarget(enemy, torso, ref perRound);
                    option.ThroughPerRound = Mathf.Max(0f, perRound.HealthDamage);
                }
                else
                {
                    // A vehicle: the game would take its thickest plate for the whole of it.
                    option.ThroughPerRound = TFTVAIVehicleTargets.AveragePartDamagePerRound(payload, enemy);
                }

                // Where it would aim and what else its rounds land on, not the torso alone.
                if (option.Gun && TFTVAIHitChance.TryHarm(option.Weapon, enemy, option.Seen, option.Distance, out float chance, out float perHit))
                {
                    // About where it will fire from, for an infiltrator's Jamming Field.
                    Vector3 from = Vector3.MoveTowards(enemy.Pos, option.Unit.Pos, option.Distance);
                    option.Hit = chance * option.HitFactor * TFTVAIJammingField.GoesOff(option.Unit, option.Weapon, from);
                    option.ThroughPerRound = perHit;
                }

                if (payload.DamageKeywords == null)
                {
                    option.RawPerRound = option.ThroughPerRound;
                    return;
                }

                var keywords = TFTVMain.Shared.SharedDamageKeywords;
                float hits = option.Rounds * option.Hit;

                foreach (DamageKeywordPair pair in payload.DamageKeywords)
                {
                    DamageKeywordDef keyword = pair?.DamageKeywordDef;

                    if (keyword == null || pair.Value <= 0f || enemy.IsImmuneTo(keyword.DamageTypeDef, null))
                    {
                        continue;
                    }

                    if (keyword == keywords.DamageKeyword || keyword == keywords.BlastKeyword)
                    {
                        option.RawPerRound += pair.Value;
                    }
                    else if (keyword == keywords.ShreddingKeyword)
                    {
                        option.Shred += pair.Value * hits;
                    }
                    else if (keyword == keywords.BurningKeyword)
                    {
                        option.Burn = Mathf.Max(0f, pair.Value - report.Armour) * TFTVAIFlames.BurnTimes(enemy) * option.Hit;
                    }
                    else if (keyword is StunDamageKeywordDataDef stun)
                    {
                        // From behind only: where the unit will strike from isn't known yet.
                        if (!stun.BackstabRequired)
                        {
                            option.StunDef = stun;
                            option.StunValue = pair.Value * (stun.ValueMultiplier > 0f ? stun.ValueMultiplier : 1f) - (stun.LoweredByArmour ? report.Armour : 0f);
                        }
                    }
                    else if (option.ThroughPerRound > 0f)
                    {
                        // These only take hold through a wound.
                        if (keyword == keywords.ParalysingKeyword)
                        {
                            option.Paralysis += pair.Value * hits;
                        }
                        else if (keyword == keywords.BleedingKeyword || keyword == keywords.PoisonousKeyword)
                        {
                            option.Dot += pair.Value * hits * DotShare;
                        }
                    }
                }

                option.RawPerRound = Mathf.Max(option.RawPerRound, option.ThroughPerRound);

                // Armour that has to come off before anything gets through at all, on the torso, where most shots land and
                // Armour Break too: lasers that couldn't scratch a soldier in heavy armour were sent at them all the same (2026-12-24).
                option.Blocked = option.ThroughPerRound > 0f ? 0f
                    : Mathf.Max(0f, (torso != null ? (float)torso.GetArmor() : ThickestArmour(enemy)) - payload.GenerateArmourPiercingAmount() - option.RawPerRound);

                if (TFTVAICombatAbilities.ClassSkillsAI.CanUseArmourBreak(option.Unit) && TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(option.Weapon)
                    && TFTVAICombatAbilities.ClassSkillsAI.WorthBreakingArmour(enemy))
                {
                    option.Break = ArmourBreakShred * option.Hit;
                }
            }

            private static ItemSlot TorsoOf(TacticalActor actor)
            {
                return actor.BodyState?.GetHealthSlots().FirstOrDefault(s => s != null && s.ItemSlotDef?.SlotName == "Torso");
            }

            private static float ThickestArmour(TacticalActor actor)
            {
                return actor.BodyState?.GetHealthSlots().Select(s => (float)s.GetArmor()).DefaultIfEmpty(0f).Max() ?? 0f;
            }

            private static bool Stuns(Option option, EnemyReport report, float damageBefore)
            {
                if (option.StunDef == null || option.StunValue <= 0f)
                {
                    return false;
                }

                BaseStat stat = report.Actor.Status.GetStat(option.StunDef.TargetStat.ToString(), null);

                if (stat == null)
                {
                    return false;
                }

                float value = option.StunDef.CheckAgainstMaxBound && stat is StatusStat status ? (float)status.Max : (float)stat;

                if (!option.StunDef.CheckAgainstMaxBound && option.StunDef.TargetStat == PhoenixPoint.Common.Entities.StatModificationTarget.Health)
                {
                    value -= damageBefore;
                }

                return option.StunValue >= value * option.StunDef.StatValueThreshold;
            }

            /// <summary>
            /// Little damage to an enemy that will be heavily suppressed (or worse off) without it, with nothing else to it: no
            /// kill, no stun or paralysis, nobody else caught in it (user, 2026-12-24).
            /// </summary>
            private bool IsWasted(EnemyReport report, Option option)
            {
                // Those who paralyse it need no help.
                if (option.Paralysis <= 0f && !(option.Splash?.Count > 0) && _enemies.Values.Count(r => r.LeftOut == null && r.Actor.IsAlive) > 1
                    && report.Chosen.Any(o => o.Paralysis > 0f && o.Unit != option.Unit) && ParalysedEnough(report))
                {
                    return true;
                }

                if (option.Paralysis > 0f || option.StunDef != null || option.Splash?.Count > 0)
                {
                    return false;
                }

                ValueOf(report, report.Chosen, out bool killed);
                float before = report.Expected;

                if (killed || report.Loss < TFTVAILowThreatTargets.PinnedLoss)
                {
                    return false;
                }

                Insert(report.Chosen, option);
                ValueOf(report, report.Chosen, out bool kills);
                report.Chosen.Remove(option);

                return !kills && report.Expected - before < report.Health * LittleHarm;
            }

            /// <summary>
            /// A few HP and nothing else: no kill, stun, paralysis, suppression or armour broken for the others. The unit is better
            /// off choosing for itself, Overwatch or a better spot included.
            /// </summary>
            private bool IsTooLittle(EnemyReport report, Option option)
            {
                if (option.Heal != null || option.Paralysis > 0f || option.StunDef != null || option.Splash?.Count > 0 || option.Break > 0f
                    || (report.Suppression >= 0f && option.Suppression >= TooLittleSuppression))
                {
                    return false;
                }

                ValueOf(report, report.Chosen, out _);
                float before = report.Expected;

                Insert(report.Chosen, option);
                ValueOf(report, report.Chosen, out bool kills);
                report.Chosen.Remove(option);

                return !kills && report.Expected - before < report.MaxHealth * (report.AllOrNothing ? TooLittleTurretHarm : TooLittleHarm);
            }

            /// <summary>From this share of its Action Points lost to paralysis nothing else needs doing about it.</summary>
            private const float AllButParalysed = 0.75f;

            /// <summary>Share of its Action Points paralysis will take, with what is planned for it.</summary>
            private static float ParalysisShare(EnemyReport report)
            {
                return Mathf.Floor(Mathf.Clamp01((report.Paralysis + report.Chosen.Sum(o => o.Paralysis)) / report.ParalysisLimit) * 4f) / 4f;
            }

            /// <summary>More than this gone leaves it less than 2 of its 4 Action Points.</summary>
            private const float UnderTwoLeft = 0.5f;

            /// <summary>
            /// With those paralysing it done, it will have less than 2 Action Points: nobody else needs to attack it (user,
            /// 2026-12-25). Suppression it already has counts too. Changes the report's Loss and Expected.
            /// </summary>
            private bool ParalysedEnough(EnemyReport report)
            {
                float share = ParalysisShare(report);

                if (share <= 0f || share >= AllButParalysed)
                {
                    return share > 0f;
                }

                ValueOf(report, report.Chosen.Where(o => o.Paralysis > 0f).ToList(), out _);
                return report.Loss > UnderTwoLeft + 0.01f;
            }

            /// <summary>It takes the others' damage for this stun to work, and all of it together doesn't kill.</summary>
            private bool StunnedByAll(Option option, EnemyReport report)
            {
                ValueOf(report, report.Chosen, out bool kills);
                return !kills && Stuns(option, report, report.Expected);
            }

            /// <summary>What the enemy's state after these attacks is worth to us; <paramref name="kills"/> when they should finish it.</summary>
            private float ValueOf(EnemyReport report, List<Option> attacks, out bool kills)
            {
                float damage = 0f, shred = 0f, burn = 0f, paralysis = report.Paralysis, stun = report.Stunned ? 1f : 0f, suppression = report.Suppression;

                foreach (Option option in attacks)
                {
                    float through = Mathf.Min(option.RawPerRound, option.ThroughPerRound + Mathf.Max(0f, Mathf.Min(report.Armour, shred) - option.Blocked));
                    damage += through * option.Rounds * option.Hit + option.Dot;
                    burn = Mathf.Max(burn, option.Burn);
                    shred += option.Shred * ShredShared + option.Break * BreakShared;
                    paralysis += option.Paralysis;
                    suppression += report.Suppression >= 0f ? option.Suppression : 0f;
                }

                damage += burn;
                report.Expected = damage;

                foreach (Option option in attacks)
                {
                    if (stun < option.Hit && Stuns(option, report, damage))
                    {
                        stun = option.Hit;
                    }
                }

                // Paralysis takes Action Points a quarter at a time; stun and suppression come on top.
                float share = Mathf.Floor(Mathf.Clamp01(paralysis / report.ParalysisLimit) * 4f) / 4f;
                float suppressed = suppression > 0f ? TFTVSuppression.SuppressionSettings.GetPenaltyFor(suppression).PenaltyFraction : 0f;
                report.Loss = Mathf.Clamp01(share + stun * StunLoss + suppressed);

                float bonus = report.Overwatch ? OverwatchBonus : report.ReturnFire ? ReturnFireBonus : 0f;
                kills = damage >= report.Health * KillMargin;

                if (kills)
                {
                    return report.Worth * (KillValue + bonus);
                }

                float neutral = Mathf.Max(share >= 1f ? ParalysedValue : share * PartlyParalysedValue, stun * StunnedValue);
                bool isOut = neutral >= OutOfAction || stun > 0f;
                neutral = Mathf.Min(Mathf.Max(neutral, ParalysedValue), neutral + Mathf.Sqrt(suppressed) * SuppressedValue);

                // Moderate suppression ends Overwatch and return fire by itself.
                bool pinned = suppressed >= TFTVSuppression.SuppressionSettings.ModerateSuppressionPenalty;

                float lost = 1f - report.Health / report.MaxHealth;
                float curve = report.AllOrNothing ? TurretHarmCurve : HarmCurve;
                float harm = Mathf.Pow(Mathf.Min(1f, lost + damage / report.MaxHealth), curve) - Mathf.Pow(lost, curve);

                // The less it will be able to do, the less its health matters.
                float harmWeight = isOut ? HarmWhenOut : Mathf.Lerp(1f, HarmWhenOut, report.Loss / StunLoss);

                return report.Worth * (neutral + harm * harmWeight + (pinned ? bonus : isOut ? bonus * Mathf.Min(1f, neutral) : 0f));
            }

            #endregion

            #region heals

            private static bool Cures(HealAbility heal, TacticalActor patient, Status status)
            {
                foreach (HealAbilityDef.ConditionalHealEffect effect in heal.HealAbilityDef.HealEffects ?? new List<HealAbilityDef.ConditionalHealEffect>())
                {
                    if (Removes(effect?.AdditionalEffectDef, patient, status))
                    {
                        return true;
                    }
                }

                return status is BurningStatus && TFTVFireRework.IsHealingItem(heal);
            }

            private static bool Removes(EffectDef effect, TacticalActor patient, Status status)
            {
                if (effect is MultiEffectDef multi)
                {
                    return multi.EffectDefs != null && multi.EffectDefs.Any(e => Removes(e, patient, status));
                }

                return effect is StatusRemoverEffectDef remover && !string.IsNullOrEmpty(remover.StatusToRemove)
                    && patient.Status.GetStatusesByName(remover.StatusToRemove).Contains(status);
            }

            /// <summary>Heals worth a turn: a life saved, a paralysed unit freed, or a good part of its health. Never scratches.</summary>
            private static List<Option> Heals(SquadPlan plan, TacticalActor healer)
            {
                List<Option> options = new List<Option>();

                if (healer.Status.HasStatus<MindControlStatus>())
                {
                    return options;
                }

                float ap = healer.CharacterStats.ActionPoints;

                foreach (HealAbility heal in TFTVAICombatAbilities.ClassSkillsAI.UsableHeals(healer).ToList())
                {
                    float walk = Mathf.Min(ap - heal.ActionPointCost, healer.MaxMoveRange);

                    if (walk < -0.01f)
                    {
                        continue;
                    }

                    foreach (TacticalActor patient in plan.Faction.TacticalActors)
                    {
                        // Out of the fire first, unless it can treat itself; units we only control for now are not worth the medkit.
                        if (patient == null || !patient.IsAlive || patient.Status == null || patient.Status.HasStatus<MindControlStatus>()
                            || !TFTVAICombatAbilities.ClassSkillsAI.CanTreat(heal, patient)
                            || (patient != healer && ((patient.Pos - healer.Pos).magnitude > HealReach + Mathf.Max(0f, walk)
                                || patient.TacticalPerception.IsTouchingVoxel(TacticalVoxelType.Fire))))
                        {
                            continue;
                        }

                        float health = patient.CharacterStats.Health;
                        float max = Mathf.Max(1f, patient.CharacterStats.Health.Max);
                        float importance = TFTVAITurretSpots.IsTurret(patient) ? TurretPatient : LeaderRange(patient) > 0f ? 1.5f : 1f;
                        List<KeyValuePair<TacStatus, float>> losses = StatusForecast.ComingLosses(patient, beforeItActs: false);
                        float worth = 0f;
                        string why = null;

                        if (losses.Sum(l => l.Value) >= health)
                        {
                            float left = losses.Where(l => l.Key == null || !Cures(heal, patient, l.Key)).Sum(l => l.Value);

                            if (health + Mathf.Min(heal.GeneralHealAmount, max - health) > left + 0.5f)
                            {
                                worth = SavesLife * importance;
                                why = "saves its life";
                            }
                        }

                        if (worth <= 0f)
                        {
                            ParalysisDamageOverTimeStatus paralysis = patient.Status.GetStatus<ParalysisDamageOverTimeStatus>();
                            Status paralysed = (Status)patient.Status.GetStatus<ParalysedStatus>() ?? (paralysis != null
                                && paralysis.FullDamageValue >= StatusForecast.GetParalysisThreshold(paralysis) ? paralysis : null);

                            if (paralysed != null && paralysis != null && Cures(heal, patient, paralysis))
                            {
                                worth = FreesParalysed * importance;
                                why = "frees it from paralysis";
                            }
                        }

                        float share = Mathf.Min(1f, TFTVAICombatAbilities.ClassSkillsAI.HealValue(heal, patient) / max);

                        // The nearer it is to death, the more it matters.
                        float restored = share * RestoresHealth * importance * (1f + NearDeath * (1f - health / max));

                        if (share >= MinHealShare && restored > worth)
                        {
                            worth = restored;
                            why = $"restores {share:P0}";
                        }

                        if (worth > 0f)
                        {
                            options.Add(new Option { Unit = healer, Heal = heal, Patient = patient, HealWorth = worth, HealWhy = why, Moves = patient != healer });
                        }
                    }
                }

                return options;
            }

            #endregion

            #region sharing out

            /// <summary>All of it at once, for a side whose turn isn't run by the turn loop.</summary>
            internal void MakeInitial(SquadPlan plan)
            {
                ForgetShots(plan.Faction);
                StartInitial(plan);

                if (Work(MostMsAtOnce))
                {
                    _settling = null;
                    ShareOut(plan, initial: true, final: true);
                }
            }

            private const double MostMsAtOnce = 150;

            /// <summary><see cref="Work"/> does it.</summary>
            internal void StartInitial(SquadPlan plan)
            {
                try
                {
                    LogSitrep(plan);
                    _stamp = Stamp(plan);
                    StartSettling(plan, initial: true);
                }
                catch (Exception e)
                {
                    Assignment.Clear();
                    TFTVLogger.Error(e);
                }
            }

            /// <summary>Makes the tasks again if anything they rest on has changed since.</summary>
            internal void Refresh(SquadPlan plan)
            {
                if (plan?.Context == null || plan.TasksPending || plan.Scouts.Count > 0 || PlanningOff)
                {
                    return;
                }

                try
                {
                    int stamp = Stamp(plan);

                    if (stamp == _stamp)
                    {
                        return;
                    }

                    _stamp = stamp;
                    Stopwatch stopwatch = Stopwatch.StartNew();
                    RefreshBlackboard(plan.Faction);
                    _breakers.Clear();
                    ForgetShots(plan.Faction);
                    plan.Context.Enemies = KnownEnemies(plan.Faction);

                    foreach (TacticalActor unit in plan.Context.Actors)
                    {
                        Prepare(plan, unit);
                    }

                    StartSettling(plan, initial: false);

                    if (stopwatch.Elapsed.TotalMilliseconds >= 20)
                    {
                        TFTVLogger.Always($"[AI plan] brought up to date in {stopwatch.Elapsed.TotalMilliseconds:0} ms, in one frame");
                    }
                }
                catch (Exception e)
                {
                    Assignment.Clear();
                    TFTVLogger.Error(e);
                }
            }

            private int Stamp(SquadPlan plan)
            {
                unchecked
                {
                    int stamp = 17;

                    foreach (TacticalActorBase enemy in plan.Faction.Vision.GetKnownActors(KnownState.Revealed, FactionRelation.Enemy, false))
                    {
                        if (enemy is TacticalActor actor && actor.IsAlive)
                        {
                            stamp = stamp * 31 + actor.GetHashCode();
                            stamp = stamp * 31 + Mathf.RoundToInt(actor.CharacterStats.Health);
                            stamp = stamp * 31 + Mathf.RoundToInt(actor.GetAverageArmor());
                            stamp = stamp * 31 + (actor.Status.HasStatus<OverwatchStatus>() ? 1 : 0) + (IsStunned(actor) ? 2 : 0);
                            stamp = stamp * 31 + Mathf.RoundToInt(actor.Status.GetStatus<ParalysisDamageOverTimeStatus>()?.FullDamageValue ?? 0f);
                            stamp = stamp * 31 + Mathf.RoundToInt(TFTVSuppression.SuppressionRuntime.PendingPoints(actor));
                        }
                    }

                    foreach (TacticalActor unit in plan.Context.Actors)
                    {
                        if (CanStillAct(unit) && !TFTVTacticalTempo.AIMoves.IsWalker(unit))
                        {
                            stamp = stamp * 31 + unit.GetHashCode();
                            stamp = stamp * 31 + Mathf.RoundToInt((float)unit.CharacterStats.ActionPoints * 4f);
                            stamp = stamp * 31 + (unit.Equipments != null ? Mathf.RoundToInt(ShotCosts(unit) * 4f) : 0);
                            stamp = stamp * 31 + Mathf.RoundToInt(unit.Pos.x * 2f) * 7 + Mathf.RoundToInt(unit.Pos.z * 2f) * 13 + Mathf.RoundToInt(unit.Pos.y * 2f);
                            stamp = stamp * 31 + (_dropped.Contains(unit) ? 1 : 0) + (GetSuppressOrder(unit) != null ? 2 : 0);
                        }
                    }

                    foreach (KeyValuePair<TacticalActor, TacticalActorBase> reservation in TFTVAICombatAbilities.MindControlReservations.Pending())
                    {
                        stamp = stamp * 31 + reservation.Key.GetHashCode() * 3 + reservation.Value.GetHashCode();
                    }

                    return stamp;
                }
            }

            /// <summary>
            /// False, with everything left as it was, when some of the attacks it would pick still need a spot
            /// (<see cref="_toCheck"/>); with <paramref name="final"/> it settles for them as they are.
            /// </summary>
            private bool ShareOut(SquadPlan plan, bool initial, bool final)
            {
                Dictionary<TacticalActor, UnitTask> before = new Dictionary<TacticalActor, UnitTask>(Assignment);
                Assignment.Clear();
                _groupRank.Clear();
                plan.RemoveWeights(Source);

                List<EnemyReport> reports = plan.Context.Enemies.Where(e => e != null && e.IsAlive && !IsHeld(plan, e)).Select(e => Report(plan, e)).ToList();

                if (reports.Any(r => r.LeftOut == null))
                {
                    reports.RemoveAll(r => r.LeftOut != null);
                }

                HashSet<TacticalActor> targets = new HashSet<TacticalActor>(reports.Select(r => r.Actor));
                reports.ForEach(r => r.Chosen.Clear());

                Dictionary<TacticalActor, List<Option>> options = new Dictionary<TacticalActor, List<Option>>();
                HashSet<TacticalActor> backingOff = new HashSet<TacticalActor>();

                foreach (TacticalActor unit in plan.Context.Actors)
                {
                    if (unit == null || !_rows.TryGetValue(unit, out UnitRow row) || OutOfPlan(unit) != null)
                    {
                        continue;
                    }

                    List<Option> list = row.Options.Where(o => targets.Contains(o.Enemy)).ToList();

                    foreach (Option option in list)
                    {
                        WorkOut(option, _enemies[option.Enemy]);
                        option.Splash?.ForEach(s => { if (targets.Contains(s.Enemy)) { WorkOut(s, _enemies[s.Enemy]); } });
                    }

                    if (TFTVAICombatAbilities.NestAndAmbush.BacksOff(unit))
                    {
                        list.RemoveAll(o => o.Break <= 0f || o.Moves);
                        backingOff.Add(unit);
                    }
                    else
                    {
                        list.AddRange(Heals(plan, unit));
                    }

                    if (list.Count > 0)
                    {
                        options[unit] = list;
                    }
                }

                Dictionary<TacticalActor, Option> chosen = new Dictionary<TacticalActor, Option>();

                float Change(TacticalActor enemy, Option option, bool add)
                {
                    if (!targets.Contains(enemy))
                    {
                        return 0f;
                    }

                    EnemyReport report = _enemies[enemy];
                    float was = ValueOf(report, report.Chosen, out _);

                    if (add)
                    {
                        Insert(report.Chosen, option);
                    }
                    else
                    {
                        report.Chosen.Remove(option);
                    }

                    return ValueOf(report, report.Chosen, out _) - was;
                }

                float Apply(Option option, bool add)
                {
                    if (option.Heal != null)
                    {
                        bool taken = chosen.Values.Any(c => c != option && c.Patient == option.Patient);
                        return taken ? 0f : add ? option.HealWorth : -option.HealWorth;
                    }

                    float change = Change(option.Enemy, option, add);
                    option.Splash?.ForEach(s => change += Change(s.Enemy, s, add));
                    return change;
                }

                // What the option adds to the plan as it stands; the plan is left as it was.
                float Gain(Option option)
                {
                    if (option.Enemy != null && (IsWasted(_enemies[option.Enemy], option) || IsTooLittle(_enemies[option.Enemy], option)))
                    {
                        return 0f;
                    }

                    float gain = Apply(option, true);
                    Apply(option, false);

                    if (option.Moves)
                    {
                        gain *= MustMoveFactor;

                        if (option.Enemy != null && !option.Spot.HasValue && _noWay.TryGetValue(option.Enemy, out int times))
                        {
                            gain *= Mathf.Pow(AfterNoWay, times);
                        }
                    }

                    if (option.Enemy != null && option.Break <= 0f && targets.Count > 1)
                    {
                        EnemyReport report = _enemies[option.Enemy];

                        // Flames have the pick of the targets: a flamethrower reaches few of them, and what it burns the rifles
                        // needn't shoot at (user, 2026-12-24).
                        float crowd = CrowdFactor(AttacksOn(option.Enemy)
                            + report.Chosen.Count(o => o.Unit != option.Unit && o.Break <= 0f && (o.Flames || !option.Flames)), option.Enemy);

                        // A kill is worth a second attack, not a third.
                        if (crowd > 0f && crowd < 1f)
                        {
                            _alone.Clear();
                            _alone.Add(option);
                            ValueOf(report, _alone, out _);
                            crowd = report.Expected >= report.Health * SureKill ? 1f : crowd;
                        }

                        gain *= TFTVAILowThreatTargets.RightNextTo(option.Unit, option.Enemy) ? 1f : crowd;
                    }

                    if (option.Enemy != null && TFTVAILowThreatTargets.RightNextTo(option.Unit, option.Enemy))
                    {
                        gain *= RightNextToGain;
                    }

                    return before.TryGetValue(option.Unit, out UnitTask was) && (option.Heal != null ? was.Patient == option.Patient : was.Enemy == option.Enemy)
                        ? gain * KeepsTask : gain;
                }

                Option Best(TacticalActor unit)
                {
                    Option best = null;
                    float bestGain = MinGain;

                    foreach (Option option in options[unit])
                    {
                        float gain = Gain(option);

                        if (gain > bestGain)
                        {
                            bestGain = gain;
                            best = option;
                        }
                    }

                    return best;
                }

                // Fewest choices first, then each unit in turn picks again with the others' choices known.
                List<TacticalActor> units = options.Keys.OrderBy(u => options[u].Select(o => (object)o.Enemy ?? o.Patient).Distinct().Count()).ToList();

                for (int round = 0; round <= ImprovementRounds; round++)
                {
                    bool changed = false;

                    foreach (TacticalActor unit in units)
                    {
                        if (chosen.TryGetValue(unit, out Option current))
                        {
                            chosen.Remove(unit);
                            Apply(current, false);
                        }

                        Option best = Best(unit);

                        // Only a real improvement moves a unit, or two equals would swap for ever.
                        if (current != null && best != null && best != current && Gain(best) <= Gain(current) + 0.001f)
                        {
                            best = current;
                        }

                        if (best != null)
                        {
                            Apply(best, true);
                            chosen[unit] = best;
                        }

                        changed |= best != current;
                    }

                    if (!changed)
                    {
                        break;
                    }
                }

                // A sniper with somebody too close only stays to break armour if the others get something out of it.
                foreach (TacticalActor unit in backingOff.Where(u => chosen.ContainsKey(u)).ToList())
                {
                    Option option = chosen[unit];

                    if (!TFTVAICombatAbilities.ClassSkillsAI.HasArmourBreakOn(unit) && GainForOthers(_enemies[option.Enemy], option) < _enemies[option.Enemy].Health * MinBreakGain)
                    {
                        chosen.Remove(unit);
                        Apply(option, false);
                    }
                }

                _toCheck.Clear();

                if (!final)
                {
                    _toCheck.AddRange(chosen.Values.Where(o => o.NeedsSpot));

                    if (_toCheck.Count > 0)
                    {
                        foreach (KeyValuePair<TacticalActor, UnitTask> entry in before)
                        {
                            Assignment[entry.Key] = entry.Value;
                        }

                        return false;
                    }
                }

                _whyNobody = chosen.Count > 0 ? null : string.Join("; ", plan.Context.Actors.Where(u => u != null && u.IsAlive && OutOfPlan(u) == null).Select(u =>
                    $"{u.DisplayName} {(options.TryGetValue(u, out List<Option> own) ? $"{own.Count} attacks, the best worth {own.Max(o => Gain(o)):0.###}" : _rows.TryGetValue(u, out UnitRow row) ? $"no attack on {row.Checked.Count} looked at, {row.Options.Count} on others" : "not looked at")}" +
                    $"{(TFTVAICombatAbilities.AlertState.FightsCombatants(u) ? "" : ", not alerted")}{Nearest(plan, u)}"));

                WriteTasks(plan, chosen, options, reports, initial);
                return true;
            }

            /// <summary>Share of the target's health one attack has to be down for to be held to its weapon.</summary>
            private const float RestsOnWeapon = 0.5f;
            private const float WorthHoldingTo = 25f;

            private readonly List<Option> _alone = new List<Option>();

            /// <summary>Damage the others at this enemy do on top of what they would do without this attack.</summary>
            private float GainForOthers(EnemyReport report, Option option)
            {
                ValueOf(report, report.Chosen, out _);
                float all = report.Expected;
                ValueOf(report, report.Chosen.Where(o => o != option).ToList(), out _);

                return all - report.Expected - option.ThroughPerRound * option.Rounds * option.Hit;
            }

            /// <summary>Armour Break and shredders first, then flames, then the rest: the order they will act in.</summary>
            private static void Insert(List<Option> list, Option option)
            {
                int at = 0;
                float shred = option.Shred + option.Break;

                while (at < list.Count && (list[at].Shred + list[at].Break > shred || (Mathf.Approximately(list[at].Shred + list[at].Break, shred) && list[at].Flames)))
                {
                    at++;
                }

                list.Insert(at, option);
            }

            private void WriteTasks(SquadPlan plan, Dictionary<TacticalActor, Option> chosen, Dictionary<TacticalActor, List<Option>> options, List<EnemyReport> reports, bool initial)
            {
                foreach (KeyValuePair<TacticalActor, Option> entry in chosen)
                {
                    Option option = entry.Value;
                    UnitTask task = new UnitTask { Unit = entry.Key, Enemy = option.Enemy, Patient = option.Patient, Heal = option.Heal, Kind = TaskKind.Attack, Moves = option.Moves, Spot = option.Spot };

                    if (option.Heal != null)
                    {
                        task.Kind = TaskKind.Heal;
                    }
                    else
                    {
                        EnemyReport report = _enemies[option.Enemy];
                        float ownDamage = option.ThroughPerRound * option.Rounds * option.Hit;

                        task.Breaks = option.Break > 0f && report.Armour >= 5f && report.Chosen.Count > 1
                            && GainForOthers(report, option) >= report.Health * MinBreakGain;
                        task.CastsBreak = task.Breaks || HurtsByItself(option, report);

                        if (option.Flames)
                        {
                            task.Kind = TaskKind.Flames;
                        }
                        else if (!report.Stunned && ownDamage < report.Health && Stuns(option, report, ownDamage))
                        {
                            task.Kind = TaskKind.Stun;
                        }
                        else if (!report.Stunned && StunnedByAll(option, report))
                        {
                            task.Kind = TaskKind.Stun;
                            task.AfterTheOthers = true;
                        }
                        else if (option.Paralysis >= report.ParalysisLimit * 0.25f)
                        {
                            task.Kind = TaskKind.Paralyse;
                        }
                        else if (task.Breaks || (option.Shred >= MinShredForTask && report.Armour >= 5f && report.Chosen.Count > 1))
                        {
                            task.Kind = TaskKind.Shred;
                        }

                        if (task.Kind != TaskKind.Attack)
                        {
                            task.Weapon = option.Weapon;
                        }

                        task.Paralyses = option.Paralysis > 0f && ParalysedEnough(report);
                        ValueOf(report, report.Chosen, out task.Finishes);

                        // The kill rests on this weapon: Voidwalker, down for 241 HP with its rifle, threw a grenade for 36
                        // (playtest 2026-12-25).
                        // And the same for damage worth having: with 139 HP planned for its rifle on the ASPIDA, it threw a
                        // grenade for 8.
                        if (task.Kind == TaskKind.Attack && (ownDamage >= WorthHoldingTo || (task.Finishes && ownDamage >= report.Health * RestsOnWeapon)))
                        {
                            task.Weapon = option.Weapon;
                        }
                    }

                    Assignment[entry.Key] = task;

                    if (!plan.CanDecideAgain && option.Enemy != null)
                    {
                        foreach (TacticalActor other in options[entry.Key].Select(o => o.Enemy).Where(e => e != null && e != option.Enemy).Distinct())
                        {
                            plan.AddWeight(entry.Key, other, OffPlanWeight, $"sent at {option.Enemy.DisplayName}", Source, log: false);
                        }
                    }
                }

                // Targets in order: soldiers on Overwatch we should stop, then the best returns.
                int rank = 0;

                foreach (EnemyReport report in reports
                    .Where(r => r.Chosen.Count > 0)
                    .OrderByDescending(r => r.Overwatch ? 1 : 0)
                    .ThenByDescending(r => ValueOf(r, r.Chosen, out _)))
                {
                    _groupRank[report.Actor] = rank++;
                }

                Log(chosen, reports);

                if (initial)
                {
                    AddAnnouncements(plan, chosen, reports);
                }
            }

            /// <summary>
            /// Everybody a drone or worm can reach is to be left alone: it waits for the others, or it would walk up to them
            /// all the same and stand in the way.
            /// </summary>
            private static bool NothingToBlowUp(TacticalActor unit)
            {
                float reach = unit.MaxMoveRange + 2.5f;
                return !_plan.Context.Enemies.Any(e => e != null && e.IsAlive && (e.Pos - unit.Pos).sqrMagnitude <= reach * reach
                    && !TFTVAILowThreatTargets.NotWorthBlast(unit, e, false));
            }

            /// <summary>Where the unit comes in the order: lower acts sooner, equals keep Art of Crab's order.</summary>
            internal int Place(TacticalActor unit, HashSet<TacticalActor> controllers)
            {
                int priority = unit?.AIActor != null ? unit.AIActor.TurnOrderPriority : 0;

                switch (SupportNow(unit))
                {
                    case SupportKind.Frenzy:
                        return -3;
                    case SupportKind.Reinforcement:
                        return -2;
                    case SupportKind.Heal:
                        return -1;
                }

                // Art of Crab sends a Frenzy caster first; once it has cast it, its turn comes with the others.
                if (priority <= FirstOfAllPriority && !Supported.Contains(new KeyValuePair<TacticalActor, SupportKind>(unit, SupportKind.Frenzy))
                    && !(TFTVArtOfCrab.TurnOrder.Explodes(unit) && NothingToBlowUp(unit)))
                {
                    return 0;
                }

                if (priority >= LastOfAllPriority)
                {
                    return 1000000;
                }

                if (controllers.Contains(unit))
                {
                    return 1;
                }

                if (GetSuppressOrder(unit) != null)
                {
                    return 2;
                }

                bool opener = false;
                int place = 500000;

                if (!Assignment.TryGetValue(unit, out UnitTask task))
                {
                    // Nobody counts on it, but if it does break somebody's armour the others should know before they fire: three
                    // Synedrion emptied laser rifles at a heavy for nothing, then the sniper cast it (playtest 2026-12-24).
                    if (CanStillAct(unit) && !_dropped.Contains(unit) && WouldBreakArmour(unit) && BreakHelps(unit))
                    {
                        return 3;
                    }

                    // Where a sniper can back off to and still watch depends on whom the others have stunned: Tyrelia found such a
                    // spot in the two battles in which it went last, none in the three others (agent battles 2026-12-26).
                    if (CanStillAct(unit) && TFTVAICombatAbilities.NestAndAmbush.BacksOff(unit))
                    {
                        place = 700000;
                    }
                }
                else
                {
                    if (task.Kind == TaskKind.Heal)
                    {
                        place = 400000;
                    }
                    else
                    {
                        opener = task.Kind != TaskKind.Attack || task.Finishes;
                        int stage = task.AfterTheOthers ? 5 : task.Breaks ? (int)TaskKind.Shred : (int)task.Kind;

                        // Armour Break before anybody else at the same target: a tie put Cytherea's six laser rounds first, for 0 HP
                        // (playtest 2026-12-25).
                        place = 100 + (_groupRank.TryGetValue(task.Enemy, out int rank) ? rank : 99) * 20 + stage * 2 + (task.Breaks ? 0 : 1);
                    }
                }

                // With too few in reach now, it is cast when the others are where they will stay (otherwise see SupportNow).
                return !opener && TFTVAICombatAbilities.ClassSkillsAI.WillReinforce(unit) ? 600000 : place;
            }

            #endregion

            #region log and calls

            internal static string Describe(UnitTask task)
            {
                return task.Kind == TaskKind.Heal
                    ? $"heal {task.Patient?.DisplayName}"
                    : $"{task.Kind.ToString().ToLowerInvariant()} {task.Enemy?.DisplayName}{(task.Weapon != null ? " with " + task.Weapon.WeaponDef.name.Replace("_WeaponDef", "") : "")}";
            }

            private void LogSitrep(SquadPlan plan)
            {
                List<string> units = new List<string>();

                foreach (TacticalActor unit in plan.Context.Actors.Where(a => a != null))
                {
                    List<string> notes = new List<string>();
                    string outOfPlan = OutOfPlan(unit);

                    if (outOfPlan != null)
                    {
                        notes.Add(outOfPlan);
                    }

                    if (unit.Status != null && unit.IsAlive)
                    {
                        if (IsStunned(unit))
                        {
                            notes.Add(_rows.TryGetValue(unit, out UnitRow row) && row.Options.Count > 0 ? "stunned, can still attack" : "stunned, no attack left");
                        }

                        if (unit.Status.HasStatus<MindControlStatus>())
                        {
                            notes.Add("under our control");
                        }

                        if (ComingLoss(unit, beforeItActs: false) >= (float)unit.CharacterStats.Health)
                        {
                            notes.Add("will die without help");
                        }
                    }

                    if (outOfPlan == null && unit.IsAlive && TFTVAICombatAbilities.ClassSkillsAI.UsableHeals(unit).Any(h => h.GeneralHealAmount > 1f))
                    {
                        notes.Add("can heal");
                    }

                    if (unit.Equipments != null && outOfPlan == null && !unit.Equipments.GetWeapons().Any(w => w != null && w.IsUsable && w.HasCharges))
                    {
                        notes.Add("nothing to fire");
                    }

                    if (notes.Count > 0)
                    {
                        units.Add($"{unit.DisplayName}: {string.Join(", ", notes)}");
                    }
                }

                TFTVLogger.Always($"[AI plan] {plan.Faction.Faction?.FactionDef?.name}: {plan.Context.Actors.Count} units{(units.Count > 0 ? " (" + string.Join("; ", units) + ")" : ", all fit")}");

                TFTVLogger.Always("[AI plan] enemies: " + string.Join("; ", plan.Context.Enemies.Where(e => e.IsAlive).Select(e =>
                {
                    EnemyReport report = Report(plan, e);
                    return $"{e.DisplayName} worth {report.Worth:0.##}, hp {report.Health:0}, armour {report.Armour:0}{(report.Overwatch ? ", on Overwatch" : "")}" +
                        $"{(report.Stunned ? ", stunned" : "")}{(report.Suppression >= 1f ? $", suppression {report.Suppression:0}" : "")}{(report.BlowsUp ? ", may blow up on us" : "")}{(IsHeld(plan, e) ? ", kept for mind control" : "")}{(report.LeftOut != null ? ", left out: " + report.LeftOut : "")}";
                })));
            }

            private void Log(Dictionary<TacticalActor, Option> chosen, List<EnemyReport> reports)
            {
                List<string> parts = new List<string>();

                foreach (EnemyReport report in reports.Where(r => r.Chosen.Count > 0).OrderBy(r => _groupRank.TryGetValue(r.Actor, out int rank) ? rank : 99))
                {
                    ValueOf(report, report.Chosen, out bool kills);
                    parts.Add($"{report.Actor.DisplayName} <- " + string.Join(", ", report.Chosen
                        .Where(o => Assignment.TryGetValue(o.Unit, out UnitTask task) && task.Enemy == report.Actor)
                        .Select(o => $"{o.Unit.DisplayName} ({Assignment[o.Unit].Kind.ToString().ToLowerInvariant()}, {o.ThroughPerRound * o.Rounds * o.Hit + o.Dot + o.Burn:0} hp" +
                            $"{(o.Paralysis > 0f ? $", paralysis {o.Paralysis:0}" : "")}{(o.Shred >= 1f ? $", shred {o.Shred:0}" : "")}{(o.Break > 0f ? ", breaks armour" : "")}{(o.Suppression >= 1f && report.Suppression >= 0f ? $", suppression {o.Suppression:0}" : "")})")
                        .DefaultIfEmpty("caught by a blast")) + (kills ? ": expected kill" : report.Loss > 0f ? $": {report.Loss:P0} of its AP gone" : ""));
                }

                parts.AddRange(chosen.Values.Where(o => o.Heal != null).Select(o => $"{o.Unit.DisplayName} heals {o.Patient.DisplayName} ({o.HealWhy})"));
                string summary = parts.Count > 0 ? string.Join("; ", parts) : "nobody has a task" + (string.IsNullOrEmpty(_whyNobody) ? "" : $" ({_whyNobody})");

                if (summary != _lastSummary)
                {
                    _lastSummary = summary;
                    TFTVLogger.Always($"[AI plan] tasks: {summary}");
                }
            }

            /// <summary>
            /// A called target: two or more units on one enemy they should kill. Called out when one of them attacks it
            /// (OnAttack), and only by units under a leader or smart by themselves.
            /// </summary>
            private void AddAnnouncements(SquadPlan plan, Dictionary<TacticalActor, Option> chosen, List<EnemyReport> reports)
            {
                foreach (EnemyReport report in reports)
                {
                    List<TacticalActor> group = chosen.Where(c => c.Value.Enemy == report.Actor && plan.Context.Commander.ContainsKey(c.Key)).Select(c => c.Key).ToList();
                    ValueOf(report, report.Chosen, out bool kills);

                    if (group.Count < 2 || !kills)
                    {
                        continue;
                    }

                    TacticalActor first = group[0];
                    plan.Context.Commander.TryGetValue(first, out TacticalActor leader);

                    SquadOrder order = new SquadOrder
                    {
                        Kind = OrderKind.FocusFire,
                        Executor = first,
                        Issuer = leader,
                        Target = report.Actor,
                        Reason = $"focus fire on {report.Actor.DisplayName} with {string.Join(", ", group.Select(a => a.DisplayName))}"
                    };

                    order.Beneficiaries.AddRange(group.Where(a => a != first));
                    plan.Orders.Add(order);
                }
            }

            #endregion
        }

        #endregion
    }
}
