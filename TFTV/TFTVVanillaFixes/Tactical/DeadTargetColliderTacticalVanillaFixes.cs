using HarmonyLib;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Tactical.Entities;
using System;
using System.Collections.Generic;
using System.Linq;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// While shots are worked out (ShootAbility.GetTargets, for the player and the AI), every unit on the map is put in
    /// a MultiForceDummyTargetableLock: its target dummy, with the hit boxes (EXT_TargetCollider, Characters layer), is
    /// switched on, a dead unit's in its corpse pose, so corpses catch bullets like cover. Worms carry boxes enlarged to
    /// make the living worm easier to hit; dead, those boxes are an invisible wall larger than the corpse. Playtest
    /// 2026-11-29: a Fireworm launched onto the tile where another had died could not be targeted, the weapon's line of
    /// effect hitting the dead worm's box (TFTVTargetingDiagnostics). Dead worms are now left out of that lock. Other
    /// corpses (Chirons, Scyllas, soldiers) still catch shots as before.
    /// </summary>
    internal static class DeadTargetColliderTacticalVanillaFixes
    {
        private static List<GameTagDef> _wormTags;

        private static bool IsDeadWorm(TacticalActor actor)
        {
            if (actor == null || !actor.IsDead || actor.GameTags == null)
            {
                return false;
            }

            if (_wormTags == null)
            {
                _wormTags = new[] { "Worm_ClassTagDef", "Fireworm_ClassTagDef", "Acidworm_ClassTagDef", "Poisonworm_ClassTagDef" }
                    .Select(name => TFTVMain.Main.DefCache.GetDef<GameTagDef>(name))
                    .Where(tag => tag != null)
                    .ToList();
            }

            return _wormTags.Any(tag => actor.GameTags.Contains(tag));
        }

        [HarmonyPatch(typeof(MultiForceDummyTargetableLock), nameof(MultiForceDummyTargetableLock.Add), new[] { typeof(IEnumerable<TacticalActor>) })]
        internal static class MultiForceDummyTargetableLock_Add_NoDeadWorms_Patch
        {
            private static void Prefix(ref IEnumerable<TacticalActor> __0)
            {
                try
                {
                    if (__0 != null)
                    {
                        __0 = __0.Where(actor => !IsDeadWorm(actor)).ToList();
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
