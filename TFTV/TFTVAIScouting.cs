using Base.Levels;
using Base.AI;
using Base.AI.Defs;
using Base.Core;
using Base.Entities.Abilities;
using Base.Utils.Maths;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.StructuralTargets;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TFTV.TFTVTacticalTempo;
using UnityEngine;

namespace TFTV
{
    internal static partial class TFTVAISquadPlanner
    {
        /// <summary>
        /// Looking for the enemy when the side sees none (user, 2026-12-26).
        ///
        /// Heals for the badly wounded, Frenzy and Electric Reinforcement come first. Then one scout after another goes, the
        /// best suited first: whoever can jump or fly to a roof, Chirons that can throw worms ahead, the fast and cheap, the
        /// stealthy and sharp-eyed. As soon as one of them sees somebody the side makes its battle plan with everybody who
        /// can still act; when the last enemy in sight is dead the search goes on. The attackers of a haven or a base send
        /// everybody until somebody is found. Everywhere else two go, and if they find nobody the others take a post behind
        /// cover with a firing lane, and watch it.
        ///
        /// A scout goes where it sees the most ground nobody of its side has seen this turn. The map is a grid of places
        /// to stand, 4 m apart; ground where the enemy started, where it was last seen, or that hasn't been looked at for
        /// longest counts for more. Where nothing new is in reach it goes nearer to such ground. The newest sighting counts
        /// most, and the ground around it counts in full even if the side looked at it then: that is how it saw them
        /// (tester's save, 2026-12-28: an Arthron walked away from the soldier its side had shot at the turn before).
        ///
        /// An attacker of a haven or a base with nowhere left to look goes for the structures: it attacks one it can reach, else
        /// it walks to the nearest (user, 2026-12-26).
        ///
        /// Spider drones, worms and unarmed people aren't who it is looking for. Whoever can attack them does, then the search
        /// goes on past them.
        ///
        /// Units lying in ambush, holding a sniper's nest, routed, rescued, or not alerted yet keep to their own rules, and
        /// so do the defenders of a haven: they have posts to hold.
        /// </summary>
        internal static class Scouting
        {
            private const int ScoutsElsewhere = 2;
            private const int MinUnitsElsewhere = 3;
            private const int MovesPerScout = 2;
            private const int UnitsForPairs = 5;
            private const int MinPosts = 2;
            private const float CellSize = 4f;
            private const float ChestHeight = 1.1f;
            private const int MaxSpots = 48;
            private const int MaxPosts = 40;
            private const double MsPerFrame = 12;
            private const float WormSight = 12f;
            private const float WormMinRange = 8f;
            private const float OutOfTheWay = 2.5f;
            private const int MaxRaidTargets = 3;
            private const float StructureReach = 3f;
            private const float MinApproach = 2f;
            /// <summary>What a sighting is worth to the ground right where it was, against 1 for any place nobody has seen: this, over 1 + its age in turns.</summary>
            private const float SightingWorth = 6f;
            /// <summary>For every turn a sighting is older than the newest one.</summary>
            private const float StaleSighting = 0.5f;

            /// <summary>Above any other move or attack; what else is allowed (reloads, heals) is picked by hand.</summary>
            private const float ScoutScore = 50f;

            private enum Role
            {
                Scout,
                Post,
                /// <summary>An attacker of a haven or a base that has done its looking: it goes for what stands there.</summary>
                Raid,
                Watch,
                Done,
            }

            internal enum Means
            {
                Walk,
                Jump,
                Launch,
                Watch,
            }

            /// <summary>A target of a move action that the scouting picked: nothing else second-guesses it.</summary>
            internal sealed class ScoutTarget : TacAITarget
            {
                internal Means Means;
                internal Vector3 Toward;
                internal Weapon Weapon;
                internal bool Raids;
            }

            private sealed class Cell
            {
                internal Vector3 Pos;
                internal float Likely;
                /// <summary>What the best sighting near here adds, and the turn of it.</summary>
                internal float Sighted;
                internal int SightedOn;
                internal int SeenOn;
            }

            private sealed class Search
            {
                internal readonly List<Cell> Cells = new List<Cell>();
                internal readonly Dictionary<TacticalActorBase, KeyValuePair<Vector3, int>> LastSeen = new Dictionary<TacticalActorBase, KeyValuePair<Vector3, int>>();
                internal readonly Dictionary<TacticalActor, Vector3> LookedFrom = new Dictionary<TacticalActor, Vector3>();
                internal int Turn = -1;
            }

            /// <summary>Drones, worms and unarmed people in sight that nobody has an attack on.</summary>
            private static readonly HashSet<TacticalActor> PassedBy = new HashSet<TacticalActor>();

            private static TacticalLevelController _level;
            private static readonly Dictionary<TacticalFaction, Search> Searches = new Dictionary<TacticalFaction, Search>();
            private static readonly Dictionary<TacticalActor, Role> Roles = new Dictionary<TacticalActor, Role>();
            private static readonly Dictionary<TacticalActor, int> Moves = new Dictionary<TacticalActor, int>();
            private static readonly HashSet<TacticalActor> Sent = new HashSet<TacticalActor>();
            private static readonly HashSet<TacticalActor> Approached = new HashSet<TacticalActor>();
            private static readonly List<StructuralTarget> Raided = new List<StructuralTarget>();
            private static TacticalActor _raider;
            private static int _raiderDecision;
            private static TacticalActor _again;
            private static int _rolesTurn = -1;
            private static TacticalFaction _rolesFaction;
            private static TacticalActor _askedFor;
            private static int _askedFrame;
            private static AbilityDefs _defs;

            private sealed class AbilityDefs
            {
                internal TacticalAbilityDef EnterStance;
            }

            #region who

            /// <summary>The side is looking for somebody to fight right now.</summary>
            internal static bool Active => _plan != null && _plan.Scouts.Count > 0;

            private static bool NobodyLeftToChase(TacticalFaction faction) =>
                TFTVAICombatAbilities.AlertState.IsHavenDefenders(faction) || TFTVAICombatAbilities.AlertState.IsAwaitingRescue(faction);

            private static bool SendsEverybody(TacticalFaction faction) => TFTVAICombatAbilities.NestAndAmbush.IsAttackingABase(faction);

            private static bool KeepsToItsOwn(TacticalActor unit) =>
                TFTVAICombatAbilities.NestAndAmbush.LiesInWait(unit) || TFTVAICombatAbilities.NestAndAmbush.IsNested(unit)
                || TFTVAICombatAbilities.BottleTest.Runs(unit) || TFTVAICombatAbilities.Stances.HoldsPosition(unit)
                || unit.Status != null && (unit.Status.HasStatus<PhoenixPoint.Tactical.Entities.Statuses.PanicStatus>()
                    || unit.Status.HasStatus<PhoenixPoint.Tactical.Entities.Statuses.MindControlStatus>());

            /// <summary>
            /// While a side is looking nobody new lies down to wait: the scouts are picked first, and those told to take a post may
            /// set up an ambush instead. Who already lies in wait stays there.
            /// </summary>
            internal static bool BeforeAmbush(TacticalActor unit) => _plan != null && _plan.Scouts.Count > 0 && _plan.Context?.Enemies.Count == 0
                && unit?.TacticalFaction == _plan.Faction && (!Roles.TryGetValue(unit, out Role role) || role != Role.Post);

            private static bool CanLook(TacticalActor unit) =>
                CanStillAct(unit) && unit.AIActor != null && unit.TacticalPerception != null && TFTVAICombatAbilities.AlertState.FightsCombatants(unit) && !KeepsToItsOwn(unit);

            private static bool Precious(TacticalActor unit) => LeaderRange(unit) > 0f || TFTVAICombatAbilities.NestAndAmbush.IsSniper(unit)
                || TFTVAICombatAbilities.ClassSkillsAI.UsableHeals(unit).Any();

            private static bool Cheap(TacticalActor unit) => (float)unit.CharacterStats.Health.Max <= 160f;

            private static List<JetJumpAbility> JumpsOf(TacticalActor unit) => unit.GetAbilities<JetJumpAbility>()
                .Where(j => j != null && j.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsFilter) && j.ActionPointCost <= unit.CharacterStats.ActionPoints).ToList();

            private static Weapon WormLauncher(TacticalActor unit) => unit.Equipments?.GetWeapons()
                .FirstOrDefault(w => w?.WeaponDef != null && w.WeaponDef.name.Contains("Worm_Launcher") && w.IsUsable && w.HasCharges);

            private static bool CanLaunch(TacticalActor unit)
            {
                Weapon launcher = WormLauncher(unit);
                return launcher != null && unit.CharacterStats.ActionPoints >= unit.Equipments.GetAPToUseEquipment(launcher) + (EnterStance(unit)?.ActionPointCost ?? 0f) - 0.01f;
            }

            private static float Suited(TacticalActor unit)
            {
                float suited = unit.MaxMoveRange + 0.5f * unit.GetAdjustedPerceptionValue() - 0.05f * (float)unit.CharacterStats.Health.Max
                    + 20f * unit.CharacterStats.Stealth.Value.EndValue;

                if (JumpsOf(unit).Any())
                {
                    suited += 10f;
                }

                // Worms look around for it, and it stays out of harm's way: its size and slowness don't matter.
                if (CanLaunch(unit))
                {
                    suited = Mathf.Max(suited, 0f) + 50f;
                }

                return Precious(unit) ? suited - 40f : suited;
            }

            private static void NewTurn(TacticalFaction faction)
            {
                if (_level != faction.TacticalLevel)
                {
                    _level = faction.TacticalLevel;
                    Searches.Clear();
                    _rolesTurn = -1;
                }

                if (_rolesTurn != faction.TurnNumber || _rolesFaction != faction)
                {
                    _rolesTurn = faction.TurnNumber;
                    _rolesFaction = faction;
                    Roles.Clear();
                    Moves.Clear();
                    Sent.Clear();
                    Approached.Clear();
                    PassedBy.Clear();
                    _again = null;
                }
            }

            /// <summary>Not who a side is looking for: drones, worms, and people with nothing to fight with, such as a haven's civilians.</summary>
            private static bool NotSought(TacticalActor enemy) => TFTVAIBlastDanger.Explodes(enemy)
                || IsHuman(enemy) && (enemy.Equipments == null || !enemy.Equipments.GetWeapons().Any(w => w != null && w.IsUsable));

            /// <summary>The enemies in sight without those the side looks past, unless there is somebody else to fight.</summary>
            internal static List<TacticalActor> LookPast(TacticalFaction faction, List<TacticalActor> enemies)
            {
                if (PassedBy.Count == 0 || _rolesFaction != faction || _rolesTurn != faction.TurnNumber || enemies.Any(e => !NotSought(e)))
                {
                    return enemies;
                }

                return enemies.Where(e => !PassedBy.Contains(e)).ToList();
            }

            /// <summary>
            /// Nobody in sight that the side is looking for, and nobody still to act has an attack on those who are. Asked once the
            /// tasks are up to date.
            /// </summary>
            internal static bool NobodySoughtInSight(List<TacticalActor> queue, int next)
            {
                try
                {
                    SquadPlan plan = _plan;

                    if (plan?.Context == null || plan.TasksPending || plan.Scouts.Count > 0 || !plan.CanDecideAgain || PlanningOff || next >= queue.Count
                        || plan.Context.Enemies.Count == 0 || NobodyLeftToChase(plan.Faction))
                    {
                        return false;
                    }

                    List<TacticalActor> others = KnownEnemies(plan.Faction);

                    if (others.Count == 0 || others.Any(e => !NotSought(e)))
                    {
                        return false;
                    }

                    NewTurn(plan.Faction);
                    List<TacticalActor> rest = queue.GetRange(next, queue.Count - next);
                    int able = rest.Count(CanLook);

                    return able > 0 && (Sent.Count > 0 || able >= (SendsEverybody(plan.Faction) ? 1 : MinUnitsElsewhere))
                        && !rest.Any(u => CanStillAct(u) && TaskOf(u) != null);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return false;
                }
            }

            /// <summary>The side goes on looking, with the units still to act.</summary>
            internal static void GoPast(List<TacticalActor> queue, int next)
            {
                List<TacticalActor> others = KnownEnemies(_plan.Faction);
                PassedBy.UnionWith(others);
                TFTVLogger.Always($"[AI scout] only {string.Join(", ", others.Select(e => e.DisplayName))} in sight, and nobody has an attack left on them: the side looks past them");
                Restart(queue.GetRange(next, queue.Count - next));
                ChooseNext(queue, next);
            }

            /// <summary>The plan found nobody to fight: the first scout, or none if this side doesn't go looking.</summary>
            internal static void Begin(SquadContext context, SquadPlan plan)
            {
                NewTurn(context.Faction);

                if (NobodyLeftToChase(context.Faction) || !LoopMakesPlan && !plan.CanDecideAgain && !_restarting)
                {
                    return;
                }

                List<TacticalActor> able = context.Actors.Where(CanLook).ToList();

                if (able.Count < (SendsEverybody(context.Faction) ? 1 : MinUnitsElsewhere) && Sent.Count == 0)
                {
                    return;
                }

                TacticalActor scout = NextScout(context.Faction, able);

                if (scout == null)
                {
                    Settle(plan, able);
                    return;
                }

                Send(plan, scout, able.Count - 1);
            }

            private static TacticalActor NextScout(TacticalFaction faction, List<TacticalActor> able)
            {
                bool all = SendsEverybody(faction);

                if (!all && Sent.Count >= ScoutsElsewhere)
                {
                    return null;
                }

                // Leaders, snipers and healers go last (see Suited), and only if that leaves somebody to take posts.
                bool precious = all || able.Count(u => !Roles.ContainsKey(u)) > MinPosts;

                return able.Where(u => !Roles.ContainsKey(u) && (u.MaxMoveRange > 3f || WormLauncher(u) != null) && (precious || !Precious(u))
                        && u.AIActor.TurnOrderPriority < LastOfAllPriority)
                    .OrderByDescending(Suited).FirstOrDefault();
            }

            private static void Send(SquadPlan plan, TacticalActor scout, int others)
            {
                Roles[scout] = Role.Scout;
                Sent.Add(scout);

                if (!plan.Scouts.Contains(scout))
                {
                    plan.Scouts.Add(scout);
                }

                plan.CanDecideAgain = true;
                TFTVLogger.Always($"[AI scout] nobody in sight: {scout.DisplayName} goes looking (scout {Sent.Count}, move {scout.MaxMoveRange:0}, perception {scout.GetAdjustedPerceptionValue():0}, " +
                    $"stealth {scout.CharacterStats.Stealth.Value.EndValue * 100f:0} %{(JumpsOf(scout).Any() ? ", can jump" : "")}{(WormLauncher(scout) != null ? ", has worms to launch" : "")}); {others} others wait");
            }

            /// <summary>No more scouts: the others find a post.</summary>
            private static void Settle(SquadPlan plan, List<TacticalActor> able)
            {
                List<TacticalActor> others = able.Where(u => !Roles.ContainsKey(u)).ToList();

                foreach (TacticalActor unit in others)
                {
                    Roles[unit] = Role.Post;

                    // Whoever has a part in the search keeps the side from waiting for a plan.
                    if (!plan.Scouts.Contains(unit))
                    {
                        plan.Scouts.Add(unit);
                    }
                }

                if (others.Count > 0)
                {
                    TFTVLogger.Always($"[AI scout] {Sent.Count} scouts have found nobody: {string.Join(", ", others.Select(o => o.DisplayName))} take a post and watch");
                }
            }

            /// <summary>
            /// Called by the turn loop before it takes the next unit: whoever has support to give, then the next scout, is moved to
            /// the front of those still to act.
            /// </summary>
            internal static void ChooseNext(List<TacticalActor> queue, int next)
            {
                try
                {
                    if (!Active || next >= queue.Count || SeesEnemies(_plan.Faction))
                    {
                        return;
                    }

                    List<TacticalActor> rest = queue.GetRange(next, queue.Count - next);
                    TacticalActor first = rest.FirstOrDefault(u => SupportNow(u) != SupportKind.None)
                        ?? rest.FirstOrDefault(u => CanStillAct(u) && Roles.TryGetValue(u, out Role role) && role == Role.Scout);

                    if (first == null && Roles.Values.All(r => r != Role.Post))
                    {
                        List<TacticalActor> able = rest.Where(CanLook).ToList();
                        first = NextScout(_plan.Faction, able);

                        if (first != null)
                        {
                            Send(_plan, first, able.Count - 1);

                            // The first one found nobody: with plenty left the others go two at a time.
                            if (SendsEverybody(_plan.Faction) && able.Count >= UnitsForPairs && NextScout(_plan.Faction, able) is TacticalActor second)
                            {
                                Send(_plan, second, able.Count - 2);
                            }
                        }
                        else
                        {
                            Settle(_plan, able);
                        }
                    }

                    int at = first != null ? queue.IndexOf(first, next) : -1;

                    if (at > next)
                    {
                        queue.RemoveAt(at);
                        queue.Insert(next, first);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            /// <summary>A scout that hasn't left yet doesn't wait for the one on its way.</summary>
            internal static bool AnotherReady(List<TacticalActor> queue, int next)
            {
                for (int i = next; i < queue.Count; i++)
                {
                    if (Roles.TryGetValue(queue[i], out Role role) && role != Role.Done && CanStillAct(queue[i]))
                    {
                        return true;
                    }
                }

                return false;
            }

            /// <summary>Somebody badly hurt close enough to be treated before anybody goes looking.</summary>
            internal static bool HealFirst(TacticalActor healer)
            {
                if (!Active || !TFTVAICombatAbilities.ClassSkillsAI.UsableHeals(healer).Any())
                {
                    return false;
                }

                float reach = healer.MaxMoveRange * 0.7f + 1.5f;
                return _plan.Context.Actors.Any(p => p != null && p.IsAlive && (float)p.CharacterStats.Health < 0.6f * (float)p.CharacterStats.Health.Max
                    && (p.Pos - healer.Pos).sqrMagnitude <= reach * reach);
            }

            /// <summary>Everybody the side had in its sights is gone: the search goes on.</summary>
            internal static bool Lost(SquadPlan plan)
            {
                return !plan.TasksPending && plan.Scouts.Count == 0 && plan.Context != null && plan.Context.Enemies.Count > 0
                    && !NobodyLeftToChase(plan.Faction) && !plan.Context.Enemies.Any(e => e != null && e.IsAlive) && !SeesEnemies(plan.Faction);
            }

            private static bool HasRole(TacticalActor unit, out Role role)
            {
                role = Role.Done;
                return Active && unit != null && Roles.TryGetValue(unit, out role) && unit.TacticalFaction == _plan.Faction && !SeesEnemies(_plan.Faction);
            }

            #endregion

            #region ground

            /// <summary>Remembers where the enemies in sight are: the place to start looking once they are out of it.</summary>
            internal static void NoteEnemies(TacticalFaction faction, IEnumerable<TacticalActor> enemies)
            {
                NewTurn(faction);

                if (!Searches.TryGetValue(faction, out Search search))
                {
                    Searches[faction] = search = new Search();
                }

                foreach (TacticalActor enemy in enemies.Where(e => !NotSought(e)))
                {
                    search.LastSeen[enemy] = new KeyValuePair<Vector3, int>(enemy.Pos, faction.TurnNumber);
                }
            }

            private static Search SearchOf(TacticalActor unit)
            {
                TacticalFaction faction = unit.TacticalFaction;

                if (!Searches.TryGetValue(faction, out Search search))
                {
                    Searches[faction] = search = new Search();
                }

                if (search.Cells.Count == 0)
                {
                    FindGround(unit, search);
                }

                if (search.Turn != faction.TurnNumber)
                {
                    search.Turn = faction.TurnNumber;
                    search.LookedFrom.Clear();
                    Weigh(unit, search);
                }

                return search;
            }

            /// <summary>Places somebody could stand, a few floors of them, every <see cref="CellSize"/> metres.</summary>
            private static void FindGround(TacticalActor unit, Search search)
            {
                Stopwatch watch = Stopwatch.StartNew();
                Bounds bounds = unit.TacticalLevel.VoxelMatrix.Bounds;

                for (float x = bounds.min.x + CellSize / 2f; x < bounds.max.x; x += CellSize)
                {
                    for (float z = bounds.min.z + CellSize / 2f; z < bounds.max.z; z += CellSize)
                    {
                        Vector3 column = TacticalMap.SnapXZToGrid(new Vector3(x, bounds.max.y + 1f, z));
                        float last = float.MaxValue;

                        foreach (RaycastHit hit in Physics.RaycastAll(column, Vector3.down, bounds.size.y + 5f, UnityLayers.FloorAllMask, QueryTriggerInteraction.Ignore)
                            .Where(h => h.normal.y > 0.6f).OrderBy(h => h.point.y))
                        {
                            if (last < float.MaxValue && hit.point.y - last < 1.8f
                                || !unit.NavigationComponent.INavMesh.ValidPosition(hit.point, unit.NavigationComponent.NavAreas, 0.5f, ignoreObstacles: true))
                            {
                                continue;
                            }

                            last = hit.point.y;
                            search.Cells.Add(new Cell { Pos = hit.point, SeenOn = int.MinValue });
                        }
                    }
                }

                TFTVLogger.Always($"[AI scout] {unit.TacticalFaction.TacticalFactionDef.name}: {search.Cells.Count} places to look at, found in {watch.Elapsed.TotalMilliseconds:0} ms");
            }

            private static void Weigh(TacticalActor unit, Search search)
            {
                List<Vector3> zones = TFTVAICombatAbilities.Rescuees.ThreatZones(unit);
                int turn = unit.TacticalFaction.TurnNumber;
                List<KeyValuePair<Vector3, int>> last = search.LastSeen.Where(l => l.Key != null && l.Key.IsAlive).Select(l => l.Value).ToList();
                int newest = last.Count > 0 ? last.Max(l => l.Value) : 0;

                foreach (Cell cell in search.Cells)
                {
                    cell.Likely = 1f;
                    cell.Sighted = 0f;

                    // Where they came from says less every turn; where they were seen, too, but it says more.
                    if (zones.Any(z => Flat(z, cell.Pos) < 10f))
                    {
                        cell.Likely += 3f / Mathf.Max(1f, turn);
                    }

                    foreach (KeyValuePair<Vector3, int> seen in last)
                    {
                        int ago = Mathf.Max(0, turn - seen.Value);
                        float reach = 8f + 8f * ago, away = Flat(seen.Key, cell.Pos);

                        if (away >= reach)
                        {
                            continue;
                        }

                        // The best one only: several old ones together used to draw the scouts away from the newest.
                        float worth = SightingWorth / (1f + ago) * Mathf.Pow(StaleSighting, newest - seen.Value) * (1f - 0.5f * away / reach);

                        if (worth > cell.Sighted)
                        {
                            cell.Sighted = worth;
                            cell.SightedOn = seen.Value;
                        }
                    }
                }
            }

            private static float Flat(Vector3 a, Vector3 b) => TFTVAICombatAbilities.Stances.FlatDistance(a, b);

            /// <summary>
            /// What seeing this place is worth: nothing if somebody has looked this turn, less if it was looked at lately. A sighting
            /// counts for less only if the place was looked at after it.
            /// </summary>
            private static float Worth(Cell cell, int turn)
            {
                if (cell.SeenOn >= turn)
                {
                    return 0f;
                }

                float lately = cell.SeenOn < 0 ? 1f : Mathf.Clamp01(0.3f * (turn - cell.SeenOn));
                return cell.Likely * lately + cell.Sighted * (cell.SightedOn >= cell.SeenOn ? 1f : lately);
            }

            /// <summary>For the log: the newest sighting, and whether the walk goes toward it.</summary>
            private static string Newest(Vector3 from, Vector3 to, Search search, int turn)
            {
                KeyValuePair<TacticalActorBase, KeyValuePair<Vector3, int>> last = search.LastSeen.Where(l => l.Key != null && l.Key.IsAlive)
                    .OrderByDescending(l => l.Value.Value).ThenBy(l => Flat(l.Value.Key, from)).FirstOrDefault();

                return last.Key == null ? "nobody seen yet"
                    : $"newest sighting {last.Key.DisplayName} {turn - last.Value.Value} turns ago at {last.Value.Key}, {Flat(from, last.Value.Key):0} m from here, {Flat(to, last.Value.Key):0} m from there";
            }

            private static bool Sees(Vector3 eye, Cell cell) =>
                !Physics.Linecast(eye, cell.Pos + Vector3.up * ChestHeight, UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore);

            /// <summary>Ticks off what the side's units see from where they stand; each spot is looked from once.</summary>
            private static IEnumerator<NextUpdate> TickOff(TacticalActor unit, Search search, Stopwatch slice)
            {
                int turn = unit.TacticalFaction.TurnNumber;

                foreach (TacticalActor friend in unit.TacticalFaction.TacticalActors.Where(a => a != null && a.IsAlive && a.TacticalPerception != null).ToList())
                {
                    // One still on its way will have seen what there is to see from where it is going.
                    Vector3 place = AIMoves.DestinationOf(friend) ?? friend.Pos;

                    if (search.LookedFrom.TryGetValue(friend, out Vector3 from) && (from - place).sqrMagnitude < 0.25f)
                    {
                        continue;
                    }

                    search.LookedFrom[friend] = place;
                    Vector3 eye = friend.TacticalPerceptionBase.GetVisionPointAt(place);
                    float sight = friend.GetAdjustedPerceptionValue();

                    foreach (Cell cell in search.Cells)
                    {
                        if (cell.SeenOn < turn && (cell.Pos - eye).sqrMagnitude < sight * sight && Sees(eye, cell))
                        {
                            cell.SeenOn = turn;
                        }
                    }

                    if (slice.Elapsed.TotalMilliseconds > MsPerFrame)
                    {
                        yield return NextUpdate.NextFrame;
                        slice.Restart();
                    }
                }
            }

            /// <summary>The way the enemy is likeliest to come from, seen from here.</summary>
            private static Vector3 Threat(TacticalActor unit, Search search)
            {
                int turn = unit.TacticalFaction.TurnNumber;
                Cell likeliest = search.Cells.OrderByDescending(c => (Worth(c, turn) + 0.1f * (c.Likely + c.Sighted)) / (15f + Flat(c.Pos, unit.Pos))).FirstOrDefault();
                KeyValuePair<Vector3, int> seen = search.LastSeen.Where(l => l.Key != null && l.Key.IsAlive).Select(l => l.Value)
                    .OrderByDescending(l => l.Value).ThenBy(l => Flat(l.Key, unit.Pos)).FirstOrDefault();

                if (seen.Value > 0 && Flat(seen.Key, unit.Pos) > 3f)
                {
                    return seen.Key;
                }

                List<Vector3> zones = TFTVAICombatAbilities.Rescuees.ThreatZones(unit).Where(z => Flat(z, unit.Pos) > 6f).ToList();
                return zones.Count > 0 ? zones.OrderBy(z => Flat(z, unit.Pos)).First() : likeliest?.Pos ?? unit.Pos + Vector3.forward * 10f;
            }

            #endregion

            #region where to

            private struct Spot
            {
                internal Vector3 Pos;
                internal float Path;
                internal IMoveAbility By;
                internal float Rough;
            }

            private static List<Spot> InReach(TacticalActor unit, float range, bool jumps)
            {
                List<Spot> spots = new List<Spot>();
                MoveAbility walk = unit.GetAbility<MoveAbility>();

                if (walk != null && range > 1f && walk.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsFilter))
                {
                    TacticalPathRequest request = unit.TacticalLevel.GetAiPathRequest(unit, range);

                    foreach (MoveAbilityTargetData to in ((IMoveAbility)walk).GetTargetsData(request))
                    {
                        spots.Add(new Spot { Pos = to.Position, Path = to.PathLength, By = walk });
                    }
                }

                if (jumps)
                {
                    foreach (JetJumpAbility jump in JumpsOf(unit))
                    {
                        foreach (MoveAbilityTargetData to in jump.GetTargetsData(null))
                        {
                            spots.Add(new Spot { Pos = to.Position, Path = to.PathLength, By = jump });
                        }
                    }
                }

                List<Vector3> taken = unit.TacticalFaction.TacticalActors.Where(a => a != null && a != unit && a.IsAlive).Select(a => a.Pos).Concat(AIMoves.Destinations).ToList();
                return spots.Where(s => !taken.Any(t => (t - s.Pos).sqrMagnitude < OutOfTheWay * OutOfTheWay)
                    && TFTVFireRework.GetGroundFireDamageAt(unit, s.Pos) <= 0f).ToList();
            }

            /// <summary>The unit's decision while the side is looking: puts the one spot worth going to among the action's targets.</summary>
            private static IEnumerator<NextUpdate> Decide(AIAction action, TacticalActor unit, IList<AIScoredTarget> targets, Role role)
            {
                Stopwatch slice = Stopwatch.StartNew();
                Search search = null;

                try
                {
                    search = SearchOf(unit);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                if (search == null || search.Cells.Count == 0)
                {
                    Roles[unit] = Role.Done;
                    yield break;
                }

                IEnumerator<NextUpdate> ticking = TickOff(unit, search, slice);

                while (ticking.MoveNext())
                {
                    yield return ticking.Current;
                }

                ScoutTarget choice = null;

                if (role == Role.Scout)
                {
                    choice = Launch(unit, search);

                    if (choice == null)
                    {
                        List<Spot> spots = Prepare(unit, search);
                        Vector3 threat = Threat(unit, search);
                        int turn = unit.TacticalFaction.TurnNumber;
                        float sight = unit.GetAdjustedPerceptionValue();
                        float best = 0f, bestSeen = 0f, near = Nearness(unit.Pos, search, turn);
                        Spot to = default;

                        foreach (Spot spot in spots)
                        {
                            Vector3 eye = unit.TacticalPerceptionBase.GetVisionPointAt(spot.Pos);
                            float seen = 0f;

                            foreach (Cell cell in search.Cells)
                            {
                                float worth = Worth(cell, turn);

                                if (worth > 0f && (cell.Pos - eye).sqrMagnitude < sight * sight && Sees(eye, cell))
                                {
                                    seen += worth;
                                }
                            }

                            float score = seen + Mathf.Max(0f, Nearness(spot.Pos, search, turn) - near);

                            if (!Cheap(unit))
                            {
                                score *= 0.7f + 0.3f * TFTVAICombatAbilities.Stances.CoverToward(unit, spot.Pos, threat);
                            }

                            if (TFTVAICombatAbilities.Stances.CrossesOverwatch(unit, spot.Pos))
                            {
                                score *= 0.3f;
                            }

                            score *= TFTVAIBlastDanger.Factor(unit, spot.Pos);

                            if (score > best)
                            {
                                best = score;
                                bestSeen = seen;
                                to = spot;
                            }

                            if (slice.Elapsed.TotalMilliseconds > MsPerFrame)
                            {
                                yield return NextUpdate.NextFrame;
                                slice.Restart();
                            }
                        }

                        if (best >= 2f)
                        {
                            choice = new ScoutTarget { Means = to.By is MoveAbility ? Means.Walk : Means.Jump, Pos = to.Pos, PathLength = to.Path, MoveAbility = to.By, Toward = threat };
                            TFTVLogger.Always($"[AI scout] {unit.DisplayName} {(choice.Means == Means.Walk ? "walks" : "jumps")} {Flat(unit.Pos, to.Pos):0.0} m to {to.Pos} ({to.Pos.y - unit.Pos.y:+0.0;-0.0;0} m up): " +
                                $"new ground worth {bestSeen:0.0}, score {best:0.0}; {spots.Count} spots, {search.Cells.Count(c => c.SeenOn < turn)} of {search.Cells.Count} places not seen this turn; {Newest(unit.Pos, to.Pos, search, turn)}");
                        }
                        else
                        {
                            TFTVLogger.Always($"[AI scout] {unit.DisplayName} has nowhere better to look from ({best:0.0} of {spots.Count} spots)");
                        }
                    }

                    Moves.TryGetValue(unit, out int moves);
                    Moves[unit] = moves + 1;
                    bool raids = SendsEverybody(unit.TacticalFaction);
                    Roles[unit] = choice != null && moves + 1 < MovesPerScout ? Role.Scout : raids ? Role.Raid : Role.Watch;

                    if (choice == null && raids)
                    {
                        // The attacks this decision has been through were closed to it: it is asked again.
                        _again = unit;
                        yield break;
                    }
                }
                else if (role == Role.Raid)
                {
                    choice = Approached.Add(unit) ? Approach(unit) : null;

                    if (choice == null)
                    {
                        Roles[unit] = Role.Watch;
                    }
                }
                else if (role == Role.Post)
                {
                    choice = Post(unit, search);
                    Roles[unit] = Role.Watch;
                }

                if (choice == null && Roles[unit] == Role.Watch)
                {
                    choice = Watch(unit, search);
                    Roles[unit] = Role.Done;
                }

                if (choice != null)
                {
                    targets.Add(new AIScoredTarget { Actor = unit, Action = action, Target = choice, Score = ScoutScore });
                }
            }

            /// <summary>How near the ground still to be seen is.</summary>
            private static float Nearness(Vector3 pos, Search search, int turn)
            {
                float near = 0f;

                foreach (Cell cell in search.Cells)
                {
                    float worth = Worth(cell, turn);

                    if (worth > 0f)
                    {
                        near += worth / (10f + Flat(cell.Pos, pos));
                    }
                }

                return near * 1.5f;
            }

            /// <summary>One spot for every bit of the ground in reach, high ones and those near unseen ground first.</summary>
            private static List<Spot> Prepare(TacticalActor unit, Search search)
            {
                int turn = unit.TacticalFaction.TurnNumber;
                Dictionary<Vector3Int, Spot> best = new Dictionary<Vector3Int, Spot>();
                bool gunner = !Cheap(unit) && unit.Equipments != null && unit.Equipments.GetWeapons().Any(TFTVAICombatAbilities.SuppressAI.CanFire);
                float ap = unit.CharacterStats.ActionPoints;

                foreach (Spot spot in InReach(unit, unit.MaxMoveRange, true))
                {
                    Vector3Int patch = new Vector3Int(Mathf.FloorToInt(spot.Pos.x / 3f), Mathf.RoundToInt(spot.Pos.y / 2.5f), Mathf.FloorToInt(spot.Pos.z / 3f));
                    Spot with = spot;

                    // Whoever has a gun would rather have the AP left to use it on what it finds.
                    with.Rough = (gunner && ap - spot.Path < ap * 0.3f ? -0.5f : 0f) - 0.01f * spot.Path;

                    if (!best.TryGetValue(patch, out Spot known) || with.Rough > known.Rough)
                    {
                        best[patch] = with;
                    }
                }

                return best.Values.Select(s =>
                {
                    s.Rough += Nearness(s.Pos, search, turn) + 0.6f * Mathf.Clamp(s.Pos.y - unit.Pos.y, -4f, 8f);
                    return s;
                }).OrderByDescending(s => s.Rough).Take(MaxSpots).ToList();
            }

            /// <summary>Worms thrown at ground nobody has seen: they look around where they land, and go for whoever is there.</summary>
            private static ScoutTarget Launch(TacticalActor unit, Search search)
            {
                try
                {
                    Weapon launcher = WormLauncher(unit);

                    if (launcher == null || launcher.DefaultShootAbility == null)
                    {
                        return null;
                    }

                    float cost = unit.Equipments.GetAPToUseEquipment(launcher);
                    TacticalAbility stance = EnterStance(unit);

                    if (unit.CharacterStats.ActionPoints < cost + (stance != null ? stance.ActionPointCost : 0f) - 0.01f)
                    {
                        return null;
                    }

                    int turn = unit.TacticalFaction.TurnNumber;
                    float range = Mathf.Min(launcher.GetDamagePayload().Range, 45f);
                    List<Cell> unseen = search.Cells.Where(c => Worth(c, turn) > 0f).ToList();
                    float Around(Cell at) => unseen.Where(c => (c.Pos - at.Pos).sqrMagnitude < WormSight * WormSight).Sum(c => Worth(c, turn));

                    foreach (Cell at in unseen.Where(c => Flat(c.Pos, unit.Pos) >= WormMinRange && Flat(c.Pos, unit.Pos) <= range).OrderByDescending(Around).Take(10))
                    {
                        if (launcher.TryGetShootTarget(new TacticalAbilityTarget(at.Pos + 0.3f * Vector3.up), unit.Pos) == null)
                        {
                            continue;
                        }

                        TFTVLogger.Always($"[AI scout] {unit.DisplayName} launches {launcher.WeaponDef.name} at {at.Pos}, {Flat(at.Pos, unit.Pos):0} m away, to see what is there (unseen ground worth {Around(at):0.0})");
                        return new ScoutTarget { Means = Means.Launch, Pos = unit.Pos, PathLength = 0f, Toward = at.Pos, Weapon = launcher };
                    }

                    TFTVLogger.Always($"[AI scout] {unit.DisplayName} has no unseen ground its worms could be thrown to ({unseen.Count} places)");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                return null;
            }

            private static TacticalAbility EnterStance(TacticalActor unit)
            {
                if (_defs == null)
                {
                    _defs = new AbilityDefs { EnterStance = TFTVMain.Main.DefCache.GetDef<TacticalAbilityDef>("Chiron_EnterStabilityStance_AbilityDef") };
                }

                TacticalAbility stance = _defs.EnterStance != null ? unit.GetAbilityWithDef<TacticalAbility>(_defs.EnterStance) : null;
                return stance != null && stance.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsFilter) ? stance : null;
            }

            /// <summary>Behind cover with a lane toward where the enemy should come from, with the AP left to watch it.</summary>
            private static ScoutTarget Post(TacticalActor unit, Search search)
            {
                try
                {
                    Vector3 threat = Threat(unit, search);
                    Weapon gun = GunOf(unit);
                    float watch = gun != null ? unit.GetAbility<OverwatchAbility>(gun)?.ActionPointCost ?? 0f : 0f;
                    float range = Mathf.Min(unit.MaxMoveRange * 0.6f, (float)unit.CharacterStats.ActionPoints - watch);

                    float Score(Vector3 pos, float path)
                    {
                        float cover = TFTVAICombatAbilities.Stances.CoverToward(unit, pos, threat);
                        float lane = gun != null ? TFTVAICombatAbilities.Stances.FiringPost(unit, pos, threat, out _) : 1f;

                        // Safe behind a wall it can't see past is no post for somebody with a gun.
                        if (gun != null && lane <= 0f)
                        {
                            cover *= 0.4f;
                        }

                        return (0.5f * cover + 0.5f * lane + 0.05f * Mathf.Clamp(pos.y - unit.Pos.y, 0f, 4f)) * TFTVAIBlastDanger.Factor(unit, pos) - 0.01f * path;
                    }

                    float here = Score(unit.Pos, 0f) + 0.1f;
                    float best = here;
                    Spot to = default;

                    List<KeyValuePair<Spot, float>> covered = InReach(unit, range, false)
                        .Select(s => new KeyValuePair<Spot, float>(s, TFTVAICombatAbilities.Stances.CoverToward(unit, s.Pos, threat)))
                        .OrderByDescending(s => s.Value - 0.02f * s.Key.Path).ToList();

                    // Half of those looked at have low cover, which can be shot over.
                    foreach (Spot spot in covered.Where(s => s.Value > 0.7f).Take(MaxPosts / 2).Concat(covered.Where(s => s.Value <= 0.7f).Take(MaxPosts / 2)).Select(s => s.Key))
                    {
                        float score = Score(spot.Pos, spot.Path);

                        if (score > best)
                        {
                            best = score;
                            to = spot;
                        }
                    }

                    if (to.By == null)
                    {
                        return null;
                    }

                    TFTVLogger.Always($"[AI scout] {unit.DisplayName} takes a post {Flat(unit.Pos, to.Pos):0.0} m away at {to.Pos} ({best:0.00}, here {here:0.00}), facing {threat}");
                    return new ScoutTarget { Means = Means.Walk, Pos = to.Pos, PathLength = to.Path, MoveAbility = to.By, Toward = threat };
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return null;
                }
            }

            private static Weapon GunOf(TacticalActor unit) => unit.Equipments?.GetWeapons().Where(TFTVAICombatAbilities.SuppressAI.CanFire)
                .OrderByDescending(w => w.WeaponDef.EffectiveRange).FirstOrDefault();

            private static ScoutTarget Watch(TacticalActor unit, Search search)
            {
                try
                {
                    Weapon gun = GunOf(unit);
                    OverwatchAbility overwatch = gun != null ? unit.GetAbility<OverwatchAbility>(gun) : null;

                    if (overwatch == null || overwatch.ActionPointCost > unit.CharacterStats.ActionPoints
                        || !overwatch.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsEquipmentNotSelectedAndNotEnoughActionPoints))
                    {
                        return null;
                    }

                    Vector3 threat = Threat(unit, search);

                    if (TFTVAICombatAbilities.Stances.FiringPost(unit, unit.Pos, threat, out string kind) <= 0f)
                    {
                        TFTVLogger.Always($"[AI scout] {unit.DisplayName} has nothing to watch from {unit.Pos} toward {threat}: {kind}");
                        return null;
                    }

                    TFTVLogger.Always($"[AI scout] {unit.DisplayName} watches from {unit.Pos} toward {threat} ({kind})");
                    return new ScoutTarget { Means = Means.Watch, Pos = unit.Pos, PathLength = 0f, Toward = threat, Weapon = gun };
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return null;
                }
            }

            #endregion

            #region structures

            /// <summary>It found nowhere to look from and is asked once more, now with its attacks open to it.</summary>
            internal static bool AsksAgain(TacticalActor unit)
            {
                bool again = _again != null && _again == unit;
                _again = null;
                return again;
            }

            /// <summary>The structures an attacker that has done its looking goes for, the nearest first; none for anybody else.</summary>
            internal static List<StructuralTarget> RaidTargets(TacticalActor unit)
            {
                if (_raider == unit && _raiderDecision == _decision)
                {
                    return Raided;
                }

                _raider = unit;
                _raiderDecision = _decision;
                Raided.Clear();

                if (HasRole(unit, out Role role) && role != Role.Scout && role != Role.Post && SendsEverybody(unit.TacticalFaction) && unit.AIActor != null)
                {
                    Raided.AddRange(unit.TacticalFaction.AIBlackboard.GetEnemies(unit.AIActor.GetEnemyMask(ActorType.KeyStructure), true)
                        .OfType<StructuralTarget>().Where(s => s != null && s.IsAlive).OrderBy(s => (s.Pos - unit.Pos).sqrMagnitude).Take(MaxRaidTargets));
                }

                return Raided;
            }

            /// <summary>As near to a structure as it gets this turn, by the way there and not as the crow flies.</summary>
            private static ScoutTarget Approach(TacticalActor unit)
            {
                try
                {
                    // Nobody closes in after an attack.
                    if (TFTVAICombatAbilities.PeekAndFallBackAI.HasAttackedThisTurn(unit))
                    {
                        return null;
                    }

                    StructuralTarget goal = null;
                    List<KeyValuePair<Vector3, float>> way = null;
                    float length = float.PositiveInfinity;

                    foreach (StructuralTarget structure in RaidTargets(unit))
                    {
                        TacticalPathRequest request = unit.TacticalLevel.GetAiPathRequest(unit,
                            Mathf.Max(unit.AIActor.MaxPathLength, Vector3.Distance(unit.Pos, structure.Pos) * 1.5f + 2f));
                        request.Src = unit.Pos;
                        request.Dst = structure.Pos;
                        request.UseAStar = true;
                        request.DestinationRadius = StructureReach;
                        request.PositionsInRadiusFilter = null;
                        request.Calculate();

                        if (request.Status == PathStatus.Complete && request.Path != null && request.Path.Count > 0 && request.Length < length)
                        {
                            goal = structure;
                            length = request.Length;
                            way = Steps(unit.Pos, request.Path.Select(n => n.Position));
                        }
                    }

                    if (goal == null)
                    {
                        return null;
                    }

                    float best = length - MinApproach;
                    Spot to = default;

                    foreach (Spot spot in InReach(unit, unit.MaxMoveRange, true))
                    {
                        float left = way.Min(w => w.Value + 1.2f * Vector3.Distance(w.Key, spot.Pos) + 2f * Mathf.Abs(w.Key.y - spot.Pos.y))
                            - 1.5f * TFTVAICombatAbilities.Stances.CoverToward(unit, spot.Pos, goal.Pos);

                        if (left < best)
                        {
                            best = left;
                            to = spot;
                        }
                    }

                    if (to.By == null)
                    {
                        return null;
                    }

                    TFTVLogger.Always($"[AI scout] {unit.DisplayName} has nobody left to look for: it goes for {goal.DisplayName} at {goal.Pos}, {length:0.0} m away, " +
                        $"by {(to.By is MoveAbility ? "walking" : "jumping")} to {to.Pos}");
                    return new ScoutTarget { Means = to.By is MoveAbility ? Means.Walk : Means.Jump, Pos = to.Pos, PathLength = to.Path, MoveAbility = to.By, Toward = goal.Pos, Raids = true };
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return null;
                }
            }

            /// <summary>Points every two metres or so along the way, each with the length still to go from there.</summary>
            private static List<KeyValuePair<Vector3, float>> Steps(Vector3 from, IEnumerable<Vector3> corners)
            {
                List<Vector3> points = new List<Vector3> { from };

                foreach (Vector3 corner in corners)
                {
                    Vector3 last = points[points.Count - 1];
                    int parts = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(last, corner) / 2f));

                    for (int i = 1; i <= parts; i++)
                    {
                        points.Add(Vector3.Lerp(last, corner, (float)i / parts));
                    }
                }

                List<KeyValuePair<Vector3, float>> steps = new List<KeyValuePair<Vector3, float>>();
                float left = 0f;

                for (int i = points.Count - 1; i >= 0; i--)
                {
                    left += i < points.Count - 1 ? Vector3.Distance(points[i], points[i + 1]) : 0f;
                    steps.Add(new KeyValuePair<Vector3, float>(points[i], left));
                }

                return steps;
            }

            #endregion

            #region hooks

            private static IEnumerator<NextUpdate> Nothing()
            {
                yield break;
            }

            /// <summary>
            /// A unit with a part in the search doesn't look for shots or advances, only at its own part (instead of the first
            /// move it has); reloading, healing and the rest go on as always.
            /// </summary>
            internal static bool Replaces(AIAction action, TacticalActor unit, IList<AIScoredTarget> targets, ref IEnumerator<NextUpdate> result)
            {
                AIActionDef def = action?.ActionDef;

                if (def == null || targets == null || !HasRole(unit, out Role role)
                    || !(def is AIActionMoveToPositionDef || def is AIActionMoveAndAttackDef || def is AIActionOverwatchDef))
                {
                    return false;
                }

                if (role == Role.Post && TFTVAICombatAbilities.NestAndAmbush.IsAmbushing(unit))
                {
                    TFTVLogger.Always($"[AI scout] {unit.DisplayName} lies in wait rather than take a post");
                    Roles.Remove(unit);
                    return false;
                }

                // What a haven has standing about is fair game for an attacker that has done its looking.
                if ((role == Role.Raid || role == Role.Watch || role == Role.Done) && def is AIActionMoveAndAttackDef && SendsEverybody(unit.TacticalFaction))
                {
                    return false;
                }

                if (!(def is AIActionMoveToPositionDef) || action.GetType() != typeof(AIActionMoveToPosition) || role == Role.Done
                    || _askedFor == unit && _askedFrame == _decision)
                {
                    result = Nothing();
                    return true;
                }

                _askedFor = unit;
                _askedFrame = _decision;
                result = Decide(action, unit, targets, role);
                return true;
            }

            private static int _decision;

            [HarmonyPatch(typeof(AIBlackboard), nameof(AIBlackboard.BeforeAIActorEvaluation))]
            private static class NewDecision
            {
                private static void Prefix() => _decision++;
            }

            /// <summary>At the final pick: reloads and treatment first, then the scout's own choice; nobody else has a say.</summary>
            internal static bool Picks(IList<AIScoredTarget> options, out AIScoredTarget pick)
            {
                pick = options.FirstOrDefault(o => o?.Target is ScoutTarget);

                if (pick == null)
                {
                    return false;
                }

                AIScoredTarget first = options.Where(o => o != null && o.Score > 0f && (o.Action?.ActionDef is AIActionReloadDef || o.Action?.ActionDef is AIActionMoveAndHealDef || IsSupport(o)))
                    .OrderByDescending(o => o.Score).FirstOrDefault();

                if (first != null)
                {
                    // It hasn't used its go at looking yet.
                    TacticalActor unit = pick.Actor as TacticalActor;

                    if (unit != null && Roles.TryGetValue(unit, out Role role))
                    {
                        ScoutTarget given = (ScoutTarget)pick.Target;
                        Approached.Remove(unit);
                        Roles[unit] = given.Raids ? Role.Raid : given.Means == Means.Watch ? Role.Watch : Sent.Contains(unit) ? Role.Scout : Role.Post;
                        Moves.TryGetValue(unit, out int moves);
                        Moves[unit] = Mathf.Max(0, moves - 1);
                    }

                    pick = first;
                    return true;
                }

                // Whatever it can attack now comes before walking on or watching.
                if (pick.Actor is TacticalActor raider && Roles.TryGetValue(raider, out Role now) && now != Role.Scout && now != Role.Post
                    && ((ScoutTarget)pick.Target).Means != Means.Launch && SendsEverybody(raider.TacticalFaction))
                {
                    AIScoredTarget attack = options.Where(o => o != null && o.Score > 0f && o.Action?.ActionDef is AIActionMoveAndAttackDef)
                        .OrderByDescending(o => o.Score).FirstOrDefault();

                    if (attack != null)
                    {
                        TFTVLogger.Always($"[AI scout] {raider.DisplayName} has nobody left to look for: it attacks {(attack.Target as TacAITarget)?.Actor?.DisplayName} " +
                            $"({attack.Action.ActionDef.name.Replace("_AIActionDef", "")} {attack.Score:0.##})");
                        Approached.Remove(raider);
                        Roles[raider] = Role.Raid;
                        pick = attack;
                    }
                }

                return true;
            }

            /// <summary>Launching and watching: done in place of the move.</summary>
            [HarmonyPatch(typeof(AIActionMoveToPosition), nameof(AIActionMoveToPosition.Execute))]
            private static class AIActionMoveToPosition_Execute_Scouting_patch
            {
                private static bool Prefix(AIScoredTarget aiTarget, ref IEnumerator<NextUpdate> __result)
                {
                    if (!(aiTarget?.Target is ScoutTarget target) || !(aiTarget.Actor is TacticalActor unit) || target.Means == Means.Walk || target.Means == Means.Jump)
                    {
                        return true;
                    }

                    __result = target.Means == Means.Launch ? LaunchNow(unit, target) : WatchNow(unit, target);
                    return false;
                }
            }

            private static IEnumerator<NextUpdate> WatchNow(TacticalActor unit, ScoutTarget target)
            {
                if (unit.Equipments.SelectedEquipment != target.Weapon)
                {
                    unit.Equipments.SetSelectedEquipment(target.Weapon);
                }

                OverwatchAbility overwatch = unit.GetAbility<OverwatchAbility>(target.Weapon);
                Vector3 toward = target.Toward - unit.Pos;
                toward.y = 0f;
                Vector3 end = unit.Pos + toward.normalized * target.Weapon.WeaponDef.EffectiveRange;

                if (overwatch != null && overwatch.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsFilter))
                {
                    yield return overwatch.ExecuteAndWait(new TacticalAbilityTarget { Cone = overwatch.GetAbilityTargetCone(end, Mathf.PI / 6f, null) });
                }
                else
                {
                    TFTVLogger.Always($"[AI scout] {unit.DisplayName} can't watch after all: {overwatch?.GetDisabledState()}");
                }
            }

            private static IEnumerator<NextUpdate> LaunchNow(TacticalActor unit, ScoutTarget target)
            {
                TacticalAbility stance = EnterStance(unit);

                if (stance != null)
                {
                    yield return stance.ExecuteAndWait(null);
                }

                if (unit.Equipments.SelectedEquipment != target.Weapon)
                {
                    unit.Equipments.SetSelectedEquipment(target.Weapon);
                }

                ShootAbility launch = target.Weapon.DefaultShootAbility;
                TacticalAbilityTarget at = target.Weapon.TryGetShootTarget(new TacticalAbilityTarget(target.Toward + 0.3f * Vector3.up), unit.Pos);

                if (at == null || launch == null || !launch.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsFilter))
                {
                    TFTVLogger.Always($"[AI scout] {unit.DisplayName} can't launch after all: {(at == null ? "no line to the spot" : launch?.GetDisabledState().ToString())}");
                    Roles[unit] = Role.Scout;
                    yield break;
                }

                yield return launch.ExecuteAndWait(at);
            }

            #endregion
        }
    }
}
