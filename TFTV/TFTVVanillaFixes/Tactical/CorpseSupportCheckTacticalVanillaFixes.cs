using HarmonyLib;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using System;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Whenever anything on the map is destroyed, vanilla SupportStruct.UpdateDamagedList calls
    /// TacticalActor.OnSupportStructChanged on every actor. For a dead soldier-sized actor that is not ragdolling it
    /// puts a 1 m box around the centre of mass of its first rigid body (the hips) and, if that box touches no floor
    /// (FloorAllMask), moves the body to (-999, -199, -999) and hides it: "Teleporting dead body far far away".
    /// That is meant for corpses whose floor was blown away. But a soldier who has just died is still standing for a
    /// moment before the ragdoll starts, hips about 1 m up, so the box misses the floor. Playtest 2026-12-14: Nyssa bled
    /// out at turn start in the same frame as fire blew up a gas pump 37 m away, and her body vanished.
    /// Now a dead body whose centre of mass is still well above its feet (not fallen yet) and that has floor under its
    /// feet is left alone. Fallen corpses (centre of mass near the ground) go through the vanilla check unchanged, so a
    /// corpse whose floor is destroyed is still removed.
    /// </summary>
    internal static class CorpseSupportCheckTacticalVanillaFixes
    {
        private const float StandingComHeight = 0.6f;
        private static int _logs;

        [HarmonyPatch(typeof(TacticalActor), "OnSupportStructChanged")]
        internal static class TacticalActor_OnSupportStructChanged_StandingCorpse_Patch
        {
            private static bool Prefix(TacticalActor __instance)
            {
                try
                {
                    if (__instance == null || !__instance.IsDead)
                    {
                        return true;
                    }

                    RagdollDieAbility ragdoll = __instance.GetAbility<RagdollDieAbility>();

                    if (ragdoll == null || ragdoll.IsRagdolling() || !ragdoll.GetCenterOfMass(out Vector3 com))
                    {
                        return true;
                    }

                    Vector3 feet = __instance.Pos;

                    if (com.y - feet.y < StandingComHeight)
                    {
                        return true;
                    }

                    bool floorUnderFeet = Physics.CheckBox(feet + Vector3.up * 0.15f, new Vector3(0.3f, 0.35f, 0.3f),
                        Quaternion.identity, UnityLayers.FloorAllMask);

                    if (!floorUnderFeet)
                    {
                        return true;
                    }

                    if (_logs < 20)
                    {
                        _logs++;
                        TFTVLogger.Always($"[CorpseSupport] {__instance.DisplayName} died standing at {feet} (centre of mass " +
                            $"{com.y - feet.y:0.00} m up) when something was destroyed; body kept, floor under its feet");
                    }

                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return true;
                }
            }
        }
    }
}
