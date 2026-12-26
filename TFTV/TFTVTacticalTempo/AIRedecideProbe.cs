using Base.AI;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// The AI loop's wait-and-decide-again (AIMoves.AIUpdate): a unit that wants anything but a plain move while
    /// teammates are still walking waits for them, then is decided again from scratch, at a cost of 0.1 s to 8.7 s. When
    /// nothing that matters changed during the wait it keeps its first decision instead (NothingChanged): the second one
    /// was then the same, or only another draw among the top scores (a Triton, playtest 2026-12-23).
    ///
    /// Changes: enemies revealed or lost, the target dead, hurt or moved, the unit itself hurt, moved or with other AP, a
    /// teammate hurt (somebody fired), or one now standing on the chosen spot, on the way to it or in the line of fire.
    /// Logs `[AI redecide]` for every wait, with the totals in the turn summary.
    /// </summary>
    internal sealed class AIRedecideProbe
    {
        private static int _turnCount;
        private static int _turnSame;
        private static int _turnSameNothingChanged;
        private static int _turnKept;
        private static float _turnSeconds;

        /// <summary>A teammate this close (m) to the way to the spot or to the line of fire counts as in the way.</summary>
        private const float InTheWay = 1.2f;

        private TacticalActor _actor;
        private string _first;
        private string _firstKey;
        private TacticalActorBase _target;
        private Vector3 _targetPos;
        private Vector3 _destination;
        private HashSet<TacticalActorBase> _known;
        private int _walkers;
        private float _waitStart;
        private Vector3 _pos;
        private float _ap;
        private float _health;
        private float _targetHealth;
        private bool _comparable;
        private Dictionary<TacticalActor, float> _teamHealth;
        private List<TacticalActor> _walking;

        internal static AIRedecideProbe Take(TacticalActor actor, AIScoredTarget first, List<TacticalActor> walking)
        {
            try
            {
                AIRedecideProbe probe = new AIRedecideProbe
                {
                    _actor = actor,
                    _first = Describe(actor, first),
                    _firstKey = Key(first),
                    _known = Known(actor),
                    _walkers = walking.Count,
                    _walking = walking,
                    _waitStart = Time.realtimeSinceStartup,
                    _pos = actor.Pos,
                    _ap = (float)actor.CharacterStats.ActionPoints,
                    _health = (float)actor.Health,
                    _teamHealth = Teammates(actor).ToDictionary(a => a, a => (float)a.Health)
                };

                if (first?.Target is TacAITarget target)
                {
                    probe._target = target.Actor != actor ? target.Actor : null;
                    probe._targetPos = probe._target != null ? probe._target.Pos : Vector3.zero;
                    probe._targetHealth = probe._target != null ? (float)probe._target.Health : 0f;
                    probe._destination = target.IsPosValid ? target.Pos : actor.Pos;
                    probe._comparable = true;
                }

                return probe;
            }
            catch (Exception e)
            {
                Log.Error("redecide probe failed", e);
                return null;
            }
        }

        /// <summary>The wait is over and the second decision is about to start.</summary>
        internal float WaitEnded()
        {
            return Time.realtimeSinceStartup;
        }

        /// <summary>
        /// After the wait: true when the first decision still stands, so there is no need to decide again. Any doubt,
        /// an error included, means deciding again.
        /// </summary>
        internal bool NothingChanged()
        {
            try
            {
                if (!_comparable || Changes().Count > 0)
                {
                    return false;
                }

                _turnCount++;
                _turnKept++;
                Log.Info("[AI redecide] " + _actor.DisplayName + ": waited " + (Time.realtimeSinceStartup - _waitStart).ToString("0.0") + " s for "
                    + _walkers + " walking; nothing changed, keeps " + _first);
                return true;
            }
            catch (Exception e)
            {
                Log.Error("redecide check failed", e);
                return false;
            }
        }

        private List<string> Changes()
        {
            List<string> changes = new List<string>();
            HashSet<TacticalActorBase> known = Known(_actor);
            List<string> revealed = known.Where(a => !_known.Contains(a)).Select(a => a.DisplayName).ToList();
            List<string> lost = _known.Where(a => a == null || !known.Contains(a)).Select(a => a == null ? "a removed unit" : a.DisplayName).ToList();

            if (revealed.Count > 0)
            {
                changes.Add("revealed " + string.Join(", ", revealed));
            }

            if (lost.Count > 0)
            {
                changes.Add("lost sight of " + string.Join(", ", lost));
            }

            if (_target != null)
            {
                if (!_target.IsAlive)
                {
                    changes.Add("target " + _target.DisplayName + " is dead");
                }
                else if ((_target.Pos - _targetPos).sqrMagnitude > 0.25f)
                {
                    changes.Add("target " + _target.DisplayName + " moved " + Vector3.Distance(_target.Pos, _targetPos).ToString("0.0") + "m");
                }
                else if (Differs((float)_target.Health, _targetHealth))
                {
                    changes.Add("target " + _target.DisplayName + "'s health changed");
                }
            }

            if ((_actor.Pos - _pos).sqrMagnitude > 0.25f)
            {
                changes.Add("it moved");
            }

            if (Differs((float)_actor.CharacterStats.ActionPoints, _ap))
            {
                changes.Add("its AP changed");
            }

            if (Differs((float)_actor.Health, _health))
            {
                changes.Add("its health changed");
            }

            TacticalActor hurt = _teamHealth.FirstOrDefault(p => p.Key == null || !p.Key.IsAlive || Differs((float)p.Key.Health, p.Value)).Key;
            if (_teamHealth.Any(p => p.Key == null || !p.Key.IsAlive || Differs((float)p.Key.Health, p.Value)))
            {
                changes.Add((hurt != null ? hurt.DisplayName : "a teammate") + " was hurt");
            }

            TacticalActor onSpot = Teammates(_actor).FirstOrDefault(a => (a.Pos - _destination).sqrMagnitude < 1f);
            if (onSpot != null)
            {
                changes.Add(onSpot.DisplayName + " now stands on the chosen spot");
            }

            // Only those that walked: the others stood where they stand when the first decision was made.
            foreach (TacticalActor walker in _walking.Where(a => a != null && a != _actor && a != onSpot && a.IsAlive))
            {
                if (Distance(walker.Pos, _pos, _destination) < InTheWay)
                {
                    changes.Add(walker.DisplayName + " now stands on the way to the spot");
                }
                else if (_target != null && Distance(walker.Pos, _destination, _targetPos) < InTheWay)
                {
                    changes.Add(walker.DisplayName + " now stands in the line of fire");
                }
            }

            return changes;
        }

        private static bool Differs(float a, float b)
        {
            return Mathf.Abs(a - b) > 0.01f;
        }

        /// <summary>Flat distance from a point to a stretch of ground.</summary>
        private static float Distance(Vector3 point, Vector3 from, Vector3 to)
        {
            Vector2 p = new Vector2(point.x, point.z);
            Vector2 a = new Vector2(from.x, from.z);
            Vector2 b = new Vector2(to.x, to.z);
            Vector2 way = b - a;
            float along = way.sqrMagnitude > 0.0001f ? Mathf.Clamp01(Vector2.Dot(p - a, way) / way.sqrMagnitude) : 0f;
            return Vector2.Distance(p, a + way * along);
        }

        private static IEnumerable<TacticalActor> Teammates(TacticalActor actor)
        {
            return actor.TacticalFaction?.TacticalActors?.Where(a => a != null && a != actor && a.IsAlive) ?? Enumerable.Empty<TacticalActor>();
        }

        internal void Compare(AIScoredTarget second, float redecideStartedAt)
        {
            try
            {
                float waited = redecideStartedAt - _waitStart;
                float redecide = Time.realtimeSinceStartup - redecideStartedAt;
                bool same = second != null && Key(second) == _firstKey;

                List<string> changes = Changes();

                _turnCount++;
                _turnSeconds += redecide;
                if (same)
                {
                    _turnSame++;
                    if (changes.Count == 0)
                    {
                        _turnSameNothingChanged++;
                    }
                }

                Log.Info("[AI redecide] " + _actor.DisplayName + ": waited " + waited.ToString("0.0") + " s for " + _walkers + " walking; first "
                    + _first + ", again " + Describe(_actor, second) + ": " + (same ? "SAME" : "DIFFERENT")
                    + "; changes: " + (changes.Count == 0 ? "none" : string.Join("; ", changes))
                    + "; deciding again took " + redecide.ToString("0.00") + " s");
            }
            catch (Exception e)
            {
                Log.Error("redecide probe compare failed", e);
            }
        }

        internal static void LogTurn(string faction)
        {
            if (_turnCount > 0)
            {
                Log.Info("[AI redecide] turn " + faction + ": " + _turnCount + " waited; " + _turnKept + " kept their first decision, " + (_turnCount - _turnKept) + " decided again: " + _turnSame + " the same ("
                    + _turnSameNothingChanged + " with nothing changed), " + (_turnCount - _turnKept - _turnSame) + " different; "
                    + _turnSeconds.ToString("0.0") + " s spent deciding again");
            }

            Clear();
        }

        internal static void Clear()
        {
            _turnCount = 0;
            _turnSame = 0;
            _turnKept = 0;
            _turnSameNothingChanged = 0;
            _turnSeconds = 0f;
        }

        private static HashSet<TacticalActorBase> Known(TacticalActor actor)
        {
            try
            {
                return new HashSet<TacticalActorBase>(actor.TacticalFaction.Vision
                    .GetKnownActors(KnownState.Revealed, FactionRelation.Enemy, false)
                    .Where(a => a != null && a.IsAlive));
            }
            catch
            {
                return new HashSet<TacticalActorBase>();
            }
        }

        private static string Key(AIScoredTarget scored)
        {
            if (scored == null)
            {
                return "nothing";
            }

            string key = scored.Action?.ActionDef?.name ?? "?";
            if (scored.Target is TacAITarget target)
            {
                key += "|" + (target.Actor != null ? target.Actor.GetInstanceID().ToString() : "-")
                    + "|" + Mathf.Round(target.Pos.x) + "," + Mathf.Round(target.Pos.y) + "," + Mathf.Round(target.Pos.z);
            }

            return key;
        }

        private static string Describe(TacticalActor actor, AIScoredTarget scored)
        {
            if (scored == null)
            {
                return "nothing";
            }

            string name = (scored.Action?.ActionDef?.name ?? "?").Replace("_AIActionDef", "").Replace("TFTV_", "");
            if (scored.Target is TacAITarget target)
            {
                string who = target.Actor != null && target.Actor != actor ? target.Actor.DisplayName + " " : "";
                return name + " (" + who + "to (" + target.Pos.x.ToString("0.#") + ", " + target.Pos.z.ToString("0.#") + "))";
            }

            return name;
        }
    }
}
