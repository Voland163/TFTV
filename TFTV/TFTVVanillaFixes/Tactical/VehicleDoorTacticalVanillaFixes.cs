using HarmonyLib;
using PhoenixPoint.Tactical.Entities.Abilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    internal class VehicleDoorTacticalVanillaFixes
    {
        /// <summary>
        /// Boarding or leaving a vehicle could freeze the game for 10 s (playtest 2026-11-26: the first boarding of the
        /// Armadillo by each of three operatives; the user had seen it long before).
        ///
        /// EnterVehicleAbility.EnterVehicleCrt and ExitVehicleAbility.ExitVehicleCrt set the vehicle Animator's OpenDoor
        /// trigger and wait up to a hard-coded 10 s for its OpenedDoor event. The Armadillo had been aimed with and the
        /// aim cancelled without firing: its Animator stayed in Dilo_FireWait (aim parameters still set), where OpenDoor
        /// does nothing, so every boarding waited out the full 10 s ("Model WaitForEvent timeout expired for event
        /// OnAnimEvent(OpenedDoor), in current animation Dilo_FireWait"). It ended once the Armadillo really fired, as a
        /// finished shot puts it back in its idle.
        ///
        /// Before OpenDoor is set, leftover aim parameters (TravelType, ShootSegmentType, AimSegmentType) on the vehicle are
        /// cleared, and the wait is cut to <see cref="DoorWaitSeconds"/> (a normal door opens in about 0.9 s), so a door that
        /// still doesn't open costs 3 s instead of 10. Each door opening is logged with the vehicle's animation [VehicleDoor].
        /// </summary>
        internal const float DoorWaitSeconds = 3f;

        private static readonly string[] AimParameters = { "TravelType", "ShootSegmentType", "AimSegmentType" };

        [HarmonyPatch]
        internal static class VehicleDoor_OpenDoor_Patch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return MoveNextOf(typeof(EnterVehicleAbility), "EnterVehicleCrt");
                yield return MoveNextOf(typeof(ExitVehicleAbility), "ExitVehicleCrt");
            }

            /// <summary>The compiler-generated MoveNext of the coroutine taking a TacticalAbilityTarget.</summary>
            private static MethodBase MoveNextOf(Type owner, string name)
            {
                MethodInfo method = AccessTools.Method(owner, name, new[] { typeof(TacticalAbilityTarget) });
                System.Runtime.CompilerServices.IteratorStateMachineAttribute iterator =
                    method?.GetCustomAttribute<System.Runtime.CompilerServices.IteratorStateMachineAttribute>();
                return iterator == null ? null : AccessTools.Method(iterator.StateMachineType, "MoveNext");
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                List<CodeInstruction> codes = instructions.ToList();
                MethodInfo setTrigger = AccessTools.Method(typeof(Animator), nameof(Animator.SetTrigger), new[] { typeof(string) });
                MethodInfo openDoor = AccessTools.Method(typeof(VehicleDoorTacticalVanillaFixes), nameof(OpenDoor));
                int triggers = 0;
                int waits = 0;

                for (int i = 0; i < codes.Count - 1; i++)
                {
                    if (codes[i].opcode != OpCodes.Ldstr)
                    {
                        continue;
                    }

                    string text = codes[i].operand as string;

                    if (text == "OpenDoor" && (codes[i + 1].opcode == OpCodes.Callvirt || codes[i + 1].opcode == OpCodes.Call)
                        && Equals(codes[i + 1].operand, setTrigger))
                    {
                        codes[i + 1].opcode = OpCodes.Call;
                        codes[i + 1].operand = openDoor;
                        triggers++;
                    }
                    else if (text == "OpenedDoor" && codes[i + 1].opcode == OpCodes.Ldc_R4)
                    {
                        codes[i + 1].operand = DoorWaitSeconds;
                        waits++;
                    }
                }

                if (triggers != 1 || waits != 1)
                {
                    TFTVLogger.Always($"[VehicleDoor] {original?.DeclaringType?.FullName}: expected one OpenDoor and one OpenedDoor wait, found {triggers} and {waits}");
                }

                return codes;
            }
        }

        /// <summary>Replaces vehicleAnimator.SetTrigger("OpenDoor") in the enter/exit coroutines.</summary>
        internal static void OpenDoor(Animator animator, string trigger)
        {
            if (animator == null)
            {
                return;
            }

            try
            {
                string before = Describe(animator);
                List<string> cleared = new List<string>();

                foreach (AnimatorControllerParameter parameter in animator.parameters)
                {
                    if (parameter.type == AnimatorControllerParameterType.Int && AimParameters.Contains(parameter.name))
                    {
                        int value = animator.GetInteger(parameter.nameHash);

                        if (value != 0)
                        {
                            animator.SetInteger(parameter.nameHash, 0);
                            cleared.Add($"{parameter.name} {value}");
                        }
                    }
                }

                TFTVLogger.Always($"[VehicleDoor] {animator.name}: opening the door from {before}" +
                    (cleared.Count > 0 ? $"; cleared a leftover aim ({string.Join(", ", cleared)})" : ""));
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            animator.SetTrigger(trigger);
        }

        private static string Describe(Animator animator)
        {
            AnimatorClipInfo[] clips = animator.GetCurrentAnimatorClipInfo(0);
            string clip = clips != null && clips.Length > 0 && clips[0].clip != null ? clips[0].clip.name : "no clip";
            return animator.IsInTransition(0) ? clip + " (in transition)" : clip;
        }
    }
}
