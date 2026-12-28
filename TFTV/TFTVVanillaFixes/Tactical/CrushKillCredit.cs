using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// A unit run over by a vehicle (or crushed by a Scylla) has its health set to zero with no damage source, and the
    /// death then names whoever damaged it last as the killer: a soldier who had wounded a Myrmidon the turn before got
    /// the kill, and their Kill'n'Run, when the Armadillo drove over it (playtest 2026-12-23). Somebody never damaged had
    /// no killer at all. The crusher is now recorded as the last damage source first, so the kill is its own.
    ///
    /// Units with their own explosion when run over (worms) take the other branch in vanilla and are left alone.
    /// </summary>
    internal static class CrushKillCredit
    {
        private static readonly MethodInfo SetLastDamageSource = AccessTools.PropertySetter(typeof(TacticalActorBase), nameof(TacticalActorBase.LastDamageSource));

        internal static void Credit(TacticalActorBase victim, CaterpillarMoveAbility crusher)
        {
            try
            {
                if (victim == null || !victim.IsAlive)
                {
                    return;
                }

                SetLastDamageSource.Invoke(victim, new object[] { crusher });
                TFTVLogger.Always($"[CrushKill] {victim.DisplayName} run over by {crusher.TacticalActorBase?.DisplayName}, who gets the kill");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        [HarmonyPatch(typeof(CaterpillarMoveAbility), "DamageableDemolition")]
        internal static class CaterpillarMoveAbility_DamageableDemolition_patch
        {
            private static readonly FieldInfo Health = AccessTools.Field(typeof(TacticalActorBase), nameof(TacticalActorBase.Health));
            private static readonly MethodInfo CreditMethod = AccessTools.Method(typeof(CrushKillCredit), nameof(Credit));

            /// <summary>victim.Health.SetToMin() becomes: Credit(victim, this); victim.Health.SetToMin().</summary>
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                List<CodeInstruction> codes = instructions.ToList();
                int found = 0;

                for (int i = 0; i < codes.Count; i++)
                {
                    // The victim is on the stack here; the only read of Health in the method is the one before SetToMin.
                    if (codes[i].opcode == OpCodes.Ldfld && Equals(codes[i].operand, Health))
                    {
                        codes.InsertRange(i, new[]
                        {
                            new CodeInstruction(OpCodes.Dup),
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Call, CreditMethod)
                        });
                        i += 3;
                        found++;
                    }
                }

                if (found != 1)
                {
                    TFTVLogger.Always($"[CrushKill] expected one crushed unit in CaterpillarMoveAbility.DamageableDemolition, found {found}");
                }

                return codes;
            }
        }
    }
}
