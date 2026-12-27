using Base.AI;
using Base.AI.Defs;
using HarmonyLib;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Weapons;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV
{
    internal static partial class TFTVAISquadPlanner
    {
        /// <summary>The plain advances a gunner has finished this turn, and where the last one was to end.</summary>
        private sealed class Steps
        {
            internal int Done;
            internal Vector3 To;

            /// <summary>Where the last advance or dash set off from.</summary>
            internal Vector3 From;
        }

        private static readonly Dictionary<TacticalActor, Steps> StepsTaken = new Dictionary<TacticalActor, Steps>();

        /// <summary>
        /// With nothing to attack, Tyrelia took nine small steps in one turn, each looking a little better than the last from
        /// where it then stood (agent battles 2026-12-26). One advance, and one more if it goes somewhere.
        /// </summary>
        private const int MostSteps = 2;
        private const float ShortStep = 3f;

        /// <summary>Ended this far from where it was going: it was cut short, by somebody coming into view.</summary>
        private const float CutShort = 1f;

        private static bool IsPlainAdvance(AIScoredTarget o)
        {
            return o?.Action?.ActionDef is AIActionMoveToPositionDef def && IsAdvance(def) && o.Score < 10f;
        }

        /// <summary>Arthrons have advances of their own: one took three steps of 1 to 3 m after its strikes (agent battles 2026-12-26).</summary>
        private static bool IsAdvance(AIActionDef def) => def.name.StartsWith("Advance") || def.name.StartsWith("Crabman_Advance");

        private static bool IsDash(AIScoredTarget o) => o?.Action?.ActionDef?.name == "Dash_AIActionDef";

        private static void NoteStep(TacticalActor actor, AIScoredTarget result)
        {
            if (actor == null || !(IsPlainAdvance(result) || IsDash(result)) || !(result.Target is TacAITarget to) || !to.IsPosValid)
            {
                return;
            }

            if (!StepsTaken.TryGetValue(actor, out Steps steps))
            {
                StepsTaken[actor] = steps = new Steps();
            }

            // Two dashes cost no more than one walk, so they aren't counted.
            steps.Done = StepsDone(actor) + (IsDash(result) ? 0 : 1);
            steps.To = to.Pos;
            steps.From = actor.Pos;
        }

        /// <summary>
        /// Back towards where the last one began. Doomveil dashed 8 m, walked 5 m and then 4 m back again (agent battles
        /// 2026-12-26, New Jericho against the Forsaken).
        /// </summary>
        private static bool GoesBack(TacticalActor actor, AIScoredTarget option)
        {
            return StepsTaken.TryGetValue(actor, out Steps steps) && (IsPlainAdvance(option) || IsDash(option))
                && option.Target is TacAITarget to && to.IsPosValid
                && Vector3.Distance(to.Pos, steps.From) < Vector3.Distance(actor.Pos, steps.From) - 1f;
        }

        private static readonly Dictionary<TacticalActor, TacticalActorBase> Struck = new Dictionary<TacticalActor, TacticalActorBase>();
        private const float PreyCoverGain = 0.2f;

        /// <summary>
        /// Next to somebody it has struck, who is still alive, and going elsewhere with the AP left: an Arthron stepped away from
        /// Jacob into the middle of four others, a Scylla took 3 to 5 m off from whom it had just hit (playtest 2026-12-26). It
        /// stays to strike again next turn, unless clearly better cover is in reach.
        /// </summary>
        private static bool LeavesItsPrey(TacticalActor actor, AIScoredTarget option)
        {
            return Struck.TryGetValue(actor, out TacticalActorBase prey) && prey != null && prey.IsAlive
                && option.Action?.ActionDef is AIActionMoveToPositionDef def && def.name.Contains("Advance") && option.Score < 10f
                && option.Target is TacAITarget to && to.IsPosValid && (to.Pos - actor.Pos).sqrMagnitude > 0.25f
                && TFTVAICombatAbilities.MeleeReach.NextTo(actor, prey)
                && TFTVAICombatAbilities.Stances.CoverAt(actor, to.Pos) < TFTVAICombatAbilities.Stances.CoverHere(actor) + PreyCoverGain;
        }

        [HarmonyPatch(typeof(BashAbility), nameof(BashAbility.Activate))]
        private static class NoteStrike
        {
            private static void Prefix(BashAbility __instance, object parameter)
            {
                TacticalActor actor = __instance.TacticalActor;

                if (actor?.TacticalFaction != null && !actor.IsControlledByPlayer && actor.TacticalFaction.IsPlayingTurn
                    && (parameter as TacticalAbilityTarget)?.GetTargetActor() is TacticalActor target)
                {
                    Struck[actor] = target;
                }
            }
        }

        private static int StepsDone(TacticalActor actor)
        {
            return !StepsTaken.TryGetValue(actor, out Steps steps) ? 0
                : (steps.To - actor.Pos).sqrMagnitude > CutShort * CutShort ? Mathf.Max(0, steps.Done - 1) : steps.Done;
        }

        /// <summary>
        /// Drops the advances that would come to nothing: the small steps, and those Art of Crab calls off for want of cover
        /// when the unit has no more AP than a shot costs. mad2342 chose such a leap after its rocket in every battle and
        /// stayed where it was. May leave nothing: the unit is done.
        /// </summary>
        internal static void NoIdleSteps(List<AIScoredTarget> options)
        {
            TacticalActor actor = options.Count > 0 ? options[0].Actor as TacticalActor : null;

            if (actor == null || actor.IsControlledByPlayer || TFTVFireRework.GetGroundFireDamageAt(actor, actor.Pos) > 0f)
            {
                return;
            }

            int held = options.RemoveAll(o => (IsPlainAdvance(o) || o.Action?.ActionDef?.name == "MoveToRandomWaypoint_AIActionDef")
                && o.Target is TacAITarget to && to.IsPosValid && TFTVArtOfCrab.StepOutOfCoverFix.WouldHoldInPlace(actor, to));

            int done = StepsDone(actor);
            int small = options.RemoveAll(o => GoesBack(actor, o)) + options.RemoveAll(o => LeavesItsPrey(actor, o));

            if (done > 0 && !TFTVAITurretSpots.WalksToSpot(actor)
                && actor.Equipments?.GetWeapons().Any(TFTVAICombatAbilities.SuppressAI.CanFire) == true)
            {
                small += options.RemoveAll(o => IsPlainAdvance(o) && o.Target is TacAITarget to && to.IsPosValid
                    && (done >= MostSteps || Vector3.Distance(to.Pos, actor.Pos) < ShortStep));
            }

            small += NotInsteadOfShot(actor, options);
            int bashes = TFTVAICombatAbilities.BashAI.NotInsteadOfShooting(actor, options);

            if (bashes > 0)
            {
                TFTVLogger.Always($"[AI bash] {actor.DisplayName}: {bashes} bashes dropped, shooting should do more; {options.Count} options left");
            }

            if (held + small > 0)
            {
                TFTVLogger.Always($"[AI step] {actor.DisplayName} has made {done} advances this turn: {small} more dropped, {held} that would end where it stands; " +
                    $"{options.Count} options left");
            }
        }

        /// <summary>
        /// Myrmidons fly most of their AP away to get nearer the enemy, but every hidden spot at a distance scores about the same:
        /// one flew 1 m for 9.8 of its 13 AP (agent battles 2026-12-26, Anu against Pandorans). Flights that gain next to
        /// nothing go, before the best few are kept, if any that gains is there.
        /// </summary>
        internal static void NoPointlessHops(IList<AIScoredTarget> targets)
        {
            if (targets == null || targets.Count < 2 || targets[0]?.Action?.ActionDef?.name != "Swarmer_Advance_AIActionDef"
                || !(targets[0].Actor is TacticalActor actor) || actor.IsControlledByPlayer)
            {
                return;
            }

            List<Vector3> enemies = TFTVAICombatAbilities.Stances.KnownEnemies(actor).Select(e => e.Pos).ToList();

            if (enemies.Count == 0)
            {
                return;
            }

            float now = enemies.Min(e => TFTVAICombatAbilities.Stances.FlatDistance(e, actor.Pos));
            bool Gains(AIScoredTarget o) => o?.Target is TacAITarget to && to.IsPosValid && enemies.Min(e => TFTVAICombatAbilities.Stances.FlatDistance(e, to.Pos)) <= now - WorthFlying;

            // Already near: where it flies to then is about the attack, not the ground gained.
            if (now < 2f * WorthFlying || !targets.Any(o => o != null && o.Score > 0f && Gains(o)))
            {
                return;
            }

            int dropped = 0;

            for (int i = targets.Count - 1; i >= 0; i--)
            {
                if (!Gains(targets[i]))
                {
                    targets.RemoveAt(i);
                    dropped++;
                }
            }

            if (dropped > 0)
            {
                TFTVLogger.Always($"[AI step] {actor.DisplayName} is {now:0} m from the nearest enemy: {dropped} flights that gain less than {WorthFlying:0} m dropped, {targets.Count} left");
            }
        }

        private const float WorthFlying = 5f;

        #region the mark on a move just made

        /// <summary>A move carried out this turn that the game may have barred for the next decision.</summary>
        private sealed class MadeMove
        {
            internal AIActionDef Def;
            internal Vector3 From;
            internal Vector3 To;
        }

        private static readonly Dictionary<TacticalActor, MadeMove> MadeMoves = new Dictionary<TacticalActor, MadeMove>();
        private static readonly Dictionary<TacticalActor, HashSet<AIActionDef>> Barred = new Dictionary<TacticalActor, HashSet<AIActionDef>>();
        private static readonly AccessTools.FieldRef<AIBlackboard, HashSet<AIActionDef>> NextInvalidActions =
            AccessTools.FieldRefAccess<AIBlackboard, HashSet<AIActionDef>>("_nextInvalidActions");

        private static void NoteMove(TacticalActor actor, AIScoredTarget result)
        {
            if (actor != null && result?.Action?.ActionDef is AIActionMoveToPositionDef def && result.Target is TacAITarget to)
            {
                MadeMoves[actor] = new MadeMove { Def = def, From = actor.Pos, To = to.IsPosValid ? to.Pos : actor.Pos };
            }
        }

        /// <summary>
        /// A unit that has made a move is not to choose the same one at its next decision, so the game bars the move for the
        /// next decision on its side: in the stock turn that is the same unit's. With units moving side by side it was
        /// somebody else's: Dreadweaver couldn't move up because Nyxaris just had, and fired a hand cannon at 37 m instead
        /// (agent battles 2026-12-26). Each unit keeps its own mark. An advance that got somewhere needs none, as
        /// NoIdleSteps sees to those.
        /// </summary>
        private static void SortMarks(TacticalActor next)
        {
            AIBlackboard board = next?.TacticalFaction?.AIBlackboard;

            if (board == null || next.IsControlledByPlayer)
            {
                return;
            }

            HashSet<AIActionDef> marks = NextInvalidActions(board);

            foreach (AIActionDef def in marks.ToList())
            {
                List<TacticalActor> movers = MadeMoves.Where(m => m.Key != null && m.Value.Def == def && m.Key.TacticalFaction == next.TacticalFaction
                    && ((m.Key.Pos - m.Value.To).sqrMagnitude < 0.25f || (m.Key.Pos - m.Value.From).sqrMagnitude < 0.01f)).Select(m => m.Key).ToList();

                if (movers.Count == 0)
                {
                    continue;
                }

                marks.Remove(def);

                foreach (TacticalActor mover in movers)
                {
                    bool gotSomewhere = (mover.Pos - MadeMoves[mover].From).sqrMagnitude > 1f;
                    MadeMoves.Remove(mover);

                    if (gotSomewhere && IsAdvance(def) && mover.Equipments?.GetWeapons().Any(TFTVAICombatAbilities.SuppressAI.CanFire) == true)
                    {
                        continue;
                    }

                    if (!Barred.TryGetValue(mover, out HashSet<AIActionDef> own))
                    {
                        Barred[mover] = own = new HashSet<AIActionDef>();
                    }

                    own.Add(def);
                }
            }

            if (Barred.TryGetValue(next, out HashSet<AIActionDef> barred))
            {
                marks.UnionWith(barred);
                Barred.Remove(next);
            }
        }

        #endregion

        /// <summary>
        /// For a haven's defender a post to walk to outranks any shot (weight 18 against 1 to 6). Assaults on a roof with a
        /// Forsaken in their sights gave up the shot and their task to walk 7 m to the next post (agent battles 2026-12-26).
        /// The shots offered to a defender are from covered spots already, so a good one comes first.
        /// </summary>
        internal static void ShotBeforePost(List<AIScoredTarget> options)
        {
            TacticalActor actor = options.Count > 0 ? options[0].Actor as TacticalActor : null;
            bool Post(AIScoredTarget o) => o.Action?.ActionDef?.name == "TFTV_RescueeTakePosition_AIActionDef";

            if (actor == null || !options.Any(Post))
            {
                return;
            }

            // "Taking" the post it stands on, with ground to make up and a step that makes it.
            if (options.Any(o => IsPlainAdvance(o) && o.Score > 0f))
            {
                options.RemoveAll(o => Post(o) && o.Target is TacAITarget spot && TFTVAICombatAbilities.Rescuees.StaysInsteadOfClosingIn(actor, spot.Pos));
            }

            UnitTask task = TaskOf(actor);
            AIScoredTarget shot = options.Where(o => o.Action?.ActionDef is AIActionMoveAndAttackDef && (o.Target as TacAITarget)?.Actor is TacticalActor
                && o.Score >= (task != null && Fulfils(task, o) ? WorthFiring : GoodShot)).OrderByDescending(o => o.Score).FirstOrDefault();

            if (shot != null)
            {
                options.RemoveAll(Post);
                TFTVLogger.Always($"[AI plan] {actor.DisplayName} has a shot at {((TacAITarget)shot.Target).Actor.DisplayName} ({shot.Score:0.##}): it takes that rather than walk to a post");
            }
        }

        private const float GoodShot = 1f;

        /// <summary>
        /// An advance that leaves too little AP for the shot it could take now isn't made instead of it. An advance scores up to
        /// 0.95 whatever there is to fire at, so a berserker 7 m from a heavy walked 3 m and ended its turn (agent battles
        /// 2026-12-26). Shots from hopelessly far are gone from the options by now (NotFromTooFar).
        /// </summary>
        private static int NotInsteadOfShot(TacticalActor actor, List<AIScoredTarget> options)
        {
            AIScoredTarget shot = options.Where(o => o.Action?.ActionDef is AIActionMoveAndAttackDef && o.Target is TacAITarget t && t.Actor is TacticalActor
                && t.Equipment is Weapon weapon && TFTVAICombatAbilities.SuppressAI.CanFire(weapon)).OrderByDescending(o => o.Score).FirstOrDefault();

            if (shot == null || shot.Score < WorthFiring)
            {
                return 0;
            }

            float left = (float)actor.CharacterStats.ActionPoints - TFTVAICombatAbilities.Stances.ShotCostNow(actor, (Weapon)((TacAITarget)shot.Target).Equipment);
            return options.RemoveAll(o => IsPlainAdvance(o) && o.Target is TacAITarget to && to.PathLength > left && shot.Score >= o.Score * ShotOverStep);
        }

        /// <summary>The shot has to be worth this much of the advance, or it moves up first and fires next turn.</summary>
        private const float ShotOverStep = 0.4f;

        /// <summary>
        /// A sniper keeps the AP for Overwatch when it moves up, if it can: Faelira walked 11.5 of 13 AP and had none for it.
        /// </summary>
        private static void KeepWatchAP(TacticalActor actor, List<AIScoredTarget> options)
        {
            float cost = TFTVAICombatAbilities.NestAndAmbush.WatchCost(actor);

            if (float.IsNaN(cost))
            {
                return;
            }

            float ap = actor.CharacterStats.ActionPoints;
            bool TooFarToWatch(AIScoredTarget o) => IsPlainAdvance(o) && o.Target is TacAITarget to && ap - to.PathLength < cost;

            float best = options.Where(IsPlainAdvance).Select(o => o.Score).DefaultIfEmpty(0f).Max();

            if (options.Any(o => IsPlainAdvance(o) && !TooFarToWatch(o) && o.Score >= best * WatchAPWorth))
            {
                int dropped = options.RemoveAll(TooFarToWatch);

                if (dropped > 0)
                {
                    TFTVLogger.Always($"[AI sniper] {actor.DisplayName} keeps {cost:0.#} of {ap:0.#} AP for Overwatch when it moves up ({dropped} spots dropped)");
                }
            }
        }

        /// <summary>Share of the best advance's score a nearer one must have to be taken for the Overwatch it leaves AP for.</summary>
        private const float WatchAPWorth = 0.4f;
    }
}
