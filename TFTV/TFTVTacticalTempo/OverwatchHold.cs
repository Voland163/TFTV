using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// When simultaneous walkers have to hold still for overwatch.
    ///
    /// The game resolves overwatch against one unit at a time (TacticalLevelController.OverwatchTarget), but it clears
    /// that target as soon as each shot is queued, not when it has been fired: a queued shot first waits for the camera
    /// to blend. Walkers held only while the target was set were let go during that wait, a second walker stepped into
    /// another soldier's cone, and two overwatch shots played at once (playtest 2026-11-30: Soldier_4 queued at 391.7 s
    /// and fired at 393.2 s, Soldier_8 fired at 393.8 s while Soldier_4 was still aiming).
    ///
    /// Walkers now hold while overwatch is being resolved and until every overwatch shot it queued has been played.
    /// The unit last shot at moves as in vanilla.
    /// </summary>
    internal static class OverwatchHold
    {
        /// <summary>A queued shot that hasn't played by then is let go, so a stuck shot can't hold everyone forever.</summary>
        private const float MaxShotSeconds = 15f;

        private static readonly Dictionary<TacticalActor, float> Shooters = new Dictionary<TacticalActor, float>();
        private static TacticalActor _lastTarget;

        /// <summary>Called as an overwatch shot is queued (TFTV's ExecuteOverwatch).</summary>
        internal static void OnOverwatchShot(TacticalActor shooter, TacticalActor target)
        {
            if (shooter == null)
            {
                return;
            }

            Shooters[shooter] = Time.realtimeSinceStartup;
            _lastTarget = target;
        }

        /// <summary>Whether the shooter still has an overwatch shot queued or playing.</summary>
        internal static bool ShotInFlight(TacticalActor shooter)
        {
            return shooter != null && shooter.ExecutingAbilities != null && shooter.ExecutingAbilities.Any(a => a is ShootAbility);
        }

        /// <summary>
        /// True while walkers have to hold still; <paramref name="exempt"/> is the unit overwatch is shooting at, which
        /// keeps moving as in vanilla.
        /// </summary>
        internal static bool Holding(TacticalLevelController level, out TacticalActor exempt)
        {
            exempt = level?.OverwatchTarget;

            if (exempt != null)
            {
                _lastTarget = exempt;
                return true;
            }

            if (Shooters.Count > 0)
            {
                float now = Time.realtimeSinceStartup;

                foreach (TacticalActor shooter in Shooters.Keys.ToList())
                {
                    if (shooter == null || shooter.IsDead || !ShotInFlight(shooter) || now - Shooters[shooter] > MaxShotSeconds)
                    {
                        Shooters.Remove(shooter);
                    }
                }
            }

            if (Shooters.Count > 0)
            {
                exempt = _lastTarget;
                return true;
            }

            _lastTarget = null;
            return false;
        }
    }
}
