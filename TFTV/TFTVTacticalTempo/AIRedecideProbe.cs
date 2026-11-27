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
    /// Diagnostic for the AI loop's wait-and-decide-again (AIMoves.AIUpdate): a unit that wants anything but a plain
    /// move while teammates are still walking waits for them, then is decided again from scratch. In playtests the
    /// second decision usually picks the same thing, and the repeat cost 0.1 s to 8.7 s.
    ///
    /// For every repeat this logs `[AI redecide]`: both decisions, whether they match, what changed during the wait
    /// (enemies revealed or lost, the target dead or moved, a teammate now standing on the chosen spot) and how long the
    /// second decision took; the turn summary adds the totals. That shows whether the repeat can be skipped when
    /// nothing relevant changed.
    /// </summary>
    internal sealed class AIRedecideProbe
    {
        private static int _turnCount;
        private static int _turnSame;
        private static int _turnSameNothingChanged;
        private static float _turnSeconds;

        private TacticalActor _actor;
        private string _first;
        private string _firstKey;
        private TacticalActorBase _target;
        private Vector3 _targetPos;
        private Vector3 _destination;
        private HashSet<TacticalActorBase> _known;
        private int _walkers;
        private float _waitStart;

        internal static AIRedecideProbe Take(TacticalActor actor, AIScoredTarget first, int walkers)
        {
            try
            {
                AIRedecideProbe probe = new AIRedecideProbe
                {
                    _actor = actor,
                    _first = Describe(actor, first),
                    _firstKey = Key(first),
                    _known = Known(actor),
                    _walkers = walkers,
                    _waitStart = Time.realtimeSinceStartup
                };

                if (first?.Target is TacAITarget target)
                {
                    probe._target = target.Actor != actor ? target.Actor : null;
                    probe._targetPos = probe._target != null ? probe._target.Pos : Vector3.zero;
                    probe._destination = target.Pos;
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

        internal void Compare(AIScoredTarget second, float redecideStartedAt)
        {
            try
            {
                float waited = redecideStartedAt - _waitStart;
                float redecide = Time.realtimeSinceStartup - redecideStartedAt;
                bool same = second != null && Key(second) == _firstKey;

                List<string> changes = new List<string>();
                HashSet<TacticalActorBase> known = Known(_actor);
                List<string> revealed = known.Where(a => !_known.Contains(a)).Select(a => a.DisplayName).ToList();
                List<string> lost = _known.Where(a => a != null && !known.Contains(a)).Select(a => a.DisplayName).ToList();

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
                }

                TacticalActorBase onSpot = _actor.TacticalFaction?.TacticalActors?
                    .FirstOrDefault(a => a != null && a != _actor && a.IsAlive && (a.Pos - _destination).sqrMagnitude < 1f);
                if (onSpot != null)
                {
                    changes.Add(onSpot.DisplayName + " now stands on the chosen spot");
                }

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
                Log.Info("[AI redecide] turn " + faction + ": " + _turnCount + " decided again after waiting, " + _turnSame + " the same ("
                    + _turnSameNothingChanged + " with nothing changed), " + (_turnCount - _turnSame) + " different; "
                    + _turnSeconds.ToString("0.0") + " s spent deciding again");
            }

            Clear();
        }

        internal static void Clear()
        {
            _turnCount = 0;
            _turnSame = 0;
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
