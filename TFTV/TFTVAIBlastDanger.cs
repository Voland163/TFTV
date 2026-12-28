using PhoenixPoint.Tactical.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// Enemy spider drones and worms: spent in one blast, and more of them follow. A side that could see nothing but drones took
    /// them for the enemy it was after. It stopped looking for the squad and walked up to them without an attack to make, and
    /// five drones took 518 HP off seven bandits (Blathergut's battle, 2026-12-27). They are still attacked by whoever can;
    /// nobody goes nearer to one for any other reason.
    /// </summary>
    internal static class TFTVAIBlastDanger
    {
        /// <summary>What is left of a move's score right next to one; at the edge of what it can reach next turn, all of it.</summary>
        private const float NextToIt = 0.3f;

        /// <summary>Its blast, on top of the way it can run.</summary>
        private const float BlastReach = 3.5f;

        /// <summary>A step this short brings nobody nearer.</summary>
        private const float Nearer = 0.5f;

        private struct Danger
        {
            internal Vector3 Pos;
            internal float Reach;
        }

        private static int _frame = -1;
        private static readonly Dictionary<TacticalActor, List<Danger>> Around = new Dictionary<TacticalActor, List<Danger>>();

        internal static bool Explodes(TacticalActorBase actor) => TFTVArtOfCrab.TurnOrder.Explodes(actor as TacticalActor);

        private static List<Danger> DangersTo(TacticalActor unit)
        {
            if (_frame != Time.frameCount)
            {
                _frame = Time.frameCount;
                Around.Clear();
            }

            if (!Around.TryGetValue(unit, out List<Danger> dangers))
            {
                Around[unit] = dangers = unit.IsControlledByPlayer || unit.AIActor == null || unit.TacticalFaction?.AIBlackboard == null
                    || Explodes(unit) || TFTVAIVehicleTargets.IsVehicle(unit)
                    ? new List<Danger>()
                    : TFTVAICombatAbilities.Stances.KnownEnemies(unit).Where(Explodes)
                        .Select(e => new Danger { Pos = e.Pos, Reach = TFTVAILowThreatTargets.NextTurnReach(e) + BlastReach }).ToList();
            }

            return dangers;
        }

        /// <summary>What is left of the score of a spot the unit would only walk to: less the nearer it brings it to a drone or worm.</summary>
        internal static float Factor(TacticalActor unit, Vector3 pos)
        {
            float factor = 1f;

            if (unit == null)
            {
                return factor;
            }

            foreach (Danger danger in DangersTo(unit))
            {
                float distance = Vector3.Distance(pos, danger.Pos);

                if (distance < danger.Reach && distance < Vector3.Distance(unit.Pos, danger.Pos) - Nearer)
                {
                    factor = Mathf.Min(factor, Mathf.Lerp(NextToIt, 1f, distance / danger.Reach));
                }
            }

            return factor;
        }
    }
}
