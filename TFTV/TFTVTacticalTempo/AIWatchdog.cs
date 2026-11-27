using Base.Core;
using Base.Entities;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// Last resort against an AI turn that never ends.
    ///
    /// When an ability's own coroutine breaks (an exception inside it), the ability never reports that it finished: it
    /// stays in its actor's executing abilities, the AI action executing it waits for it forever, and so does the AI
    /// turn. Playtest 2026-11-28 (Bcr5): TFTV's AI pick-up ability threw while starting its animation and the game sat in
    /// the Anu turn until it was quit.
    ///
    /// The AI loop (AIMoves.AIUpdate) runs each action under watch. If nothing on the map changes for
    /// <see cref="StallSeconds"/> (no unit moves, spends AP, starts or ends an ability, or loses health), the action is
    /// stopped, every ability still marked as executing is ended the way the game ends it (TacticalAbility.
    /// ClearPlayingAction), the unit is left alone for the rest of the turn, and the turn goes on. `[AI watchdog]` in
    /// TFTV.log says what was stuck.
    /// </summary>
    internal static class AIWatchdog
    {
        internal const float StallSeconds = 45f;

        private static readonly MethodInfo ClearPlayingActionMethod =
            AccessTools.Method(typeof(TacticalAbility), "ClearPlayingAction");

        private static readonly AccessTools.FieldRef<TacticalAbility, PlayingAction> PlayingActionRef =
            AccessTools.FieldRefAccess<TacticalAbility, PlayingAction>("_playingAction");

        /// <summary>Tracks when the map last changed.</summary>
        internal sealed class Progress
        {
            private readonly TacticalLevelController _level;
            private int _fingerprint;
            private float _lastChange;

            internal Progress(TacticalLevelController level)
            {
                _level = level;
                _fingerprint = Fingerprint(level);
                _lastChange = Time.realtimeSinceStartup;
            }

            /// <summary>Seconds since anything changed; call once per frame.</summary>
            internal float Idle()
            {
                int now = Fingerprint(_level);
                if (now != _fingerprint)
                {
                    _fingerprint = now;
                    _lastChange = Time.realtimeSinceStartup;
                }

                return Time.realtimeSinceStartup - _lastChange;
            }

            internal bool Stalled()
            {
                return Idle() >= StallSeconds;
            }
        }

        /// <summary>Positions, AP, health and executing abilities of every unit, folded into one number.</summary>
        private static int Fingerprint(TacticalLevelController level)
        {
            unchecked
            {
                int hash = 17;
                try
                {
                    foreach (TacticalActorBase actor in level.Map.GetActors<TacticalActorBase>())
                    {
                        if (actor == null)
                        {
                            continue;
                        }

                        Vector3 pos = actor.Pos;
                        hash = hash * 31 + Mathf.RoundToInt(pos.x * 20f);
                        hash = hash * 31 + Mathf.RoundToInt(pos.y * 20f);
                        hash = hash * 31 + Mathf.RoundToInt(pos.z * 20f);
                        hash = hash * 31 + (actor.IsAlive ? 1 : 0);

                        if (actor is TacticalActor unit)
                        {
                            hash = hash * 31 + Mathf.RoundToInt((float)unit.CharacterStats.ActionPoints * 10f);
                            hash = hash * 31 + Mathf.RoundToInt((float)unit.CharacterStats.Health * 10f);
                            hash = hash * 31 + (unit.ExecutingAbilities?.Count ?? 0);
                        }
                    }
                }
                catch
                {
                    // a unit left the map mid-loop: count that as a change
                    hash = hash * 31 + Time.frameCount;
                }

                return hash;
            }
        }

        /// <summary>The action of <paramref name="actor"/> made no progress: stop it and end what it left executing.</summary>
        internal static void AbortAction(TacticalActor actor, IUpdateable execution, string action)
        {
            try
            {
                execution?.Stop(null);
            }
            catch (Exception e)
            {
                Log.Error("watchdog could not stop the action", e);
            }

            string ended = EndExecutingAbilities(new[] { actor });
            Log.Info("[AI watchdog] " + Name(actor) + "'s " + action + " made no progress for " + StallSeconds.ToString("0") + " s: stopped"
                + (ended.Length > 0 ? "; ended " + ended : "") + "; the unit sits out the rest of this turn");
        }

        /// <summary>Waiting for the map to settle made no progress: end every ability still marked as executing.</summary>
        internal static void AbortSettle(TacticalLevelController level, string after)
        {
            List<TacticalActor> actors = level.Map.GetActors<TacticalActor>()
                .Where(a => a != null && a.ExecutingAbilities != null && a.ExecutingAbilities.Count > 0)
                .ToList();
            string ended = EndExecutingAbilities(actors);
            Log.Info("[AI watchdog] the map didn't settle for " + StallSeconds.ToString("0") + " s after " + after
                + (ended.Length > 0 ? "; ended " + ended : "; nothing was executing") + "; the turn goes on");
        }

        private static string EndExecutingAbilities(IEnumerable<TacticalActor> actors)
        {
            List<string> ended = new List<string>();

            foreach (TacticalActor actor in actors)
            {
                if (actor?.ExecutingAbilities == null)
                {
                    continue;
                }

                foreach (TacticalAbility ability in actor.ExecutingAbilities.ToList())
                {
                    try
                    {
                        PlayingAction playing = ability != null ? PlayingActionRef(ability) : null;
                        if (playing != null && ClearPlayingActionMethod != null)
                        {
                            ClearPlayingActionMethod.Invoke(ability, new object[] { playing });
                            ended.Add(Name(actor) + " " + ability.TacticalAbilityDef?.name);
                        }
                    }
                    catch (Exception e)
                    {
                        Log.Error("watchdog could not end " + ability?.TacticalAbilityDef?.name, e);
                    }
                }
            }

            return string.Join(", ", ended);
        }

        private static string Name(TacticalActorBase actor)
        {
            return actor == null ? "?" : actor.DisplayName;
        }
    }
}
