using Base.Core;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace TFTV
{
    internal class TFTVTimeScaling
    {
        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;

        public static void EnsureStandardTimeScaleForIdleActor(IdleAbility ability)
        {
            try
            {

                TacticalActor tacticalActor = ability.TacticalActor;
                OptionsManager optionsManager = GameUtl.GameComponent<OptionsManager>();

               // TFTVLogger.Always($"optionsManager.CurrentGameplayOptions.AnimationSpeedLevel: {optionsManager.CurrentGameplayOptions.AnimationSpeedLevel}");

                if (tacticalActor != null && optionsManager.CurrentGameplayOptions.AnimationSpeedLevel != 0)
                {
                    //  TFTVLogger.Always($"ending IdleAbility for {tacticalActor.DisplayName}");
                    tacticalActor.TimingScale.Timing.Scale = optionsManager.CurrentGameplayOptions.AnimationSpeedLevel; //1.1f;
                    TacTimeScaleRegulator tacTimeScaleRegulator = tacticalActor.TacticalLevel.GetComponent<TacTimeScaleRegulator>();
                    MethodInfo methodInfoApplyScaleToActor = typeof(TacTimeScaleRegulator).GetMethod("ApplyScaleToActor", BindingFlags.NonPublic | BindingFlags.Instance);
                    MethodInfo methodInfoUpdateCurrentTimeScale = typeof(TacTimeScaleRegulator).GetMethod("UpdateCurrentTimeScale", BindingFlags.NonPublic | BindingFlags.Instance);
                    methodInfoUpdateCurrentTimeScale.Invoke(tacTimeScaleRegulator, new object[] { });
                    methodInfoApplyScaleToActor.Invoke(tacTimeScaleRegulator, new object[] { tacticalActor });
                }


            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }


        [HarmonyPatch(typeof(TacTimeScaleRegulator), "UpdateCurrentTimeScale")] //VERIFIED
        public static class TacTimeScaleRegulator_UpdateCurrentTimeScale_patch
        {
            public static void Postfix(TacTimeScaleRegulator __instance)
            {
                try
                {

                    OptionsManager optionsManager = GameUtl.GameComponent<OptionsManager>();
                    TacticalLevelController controller = GameUtl.CurrentLevel()?.GetComponent<TacticalLevelController>();
                    if (controller != null)
                    {

                        float speedMultiplier = optionsManager.CurrentGameplayOptions.AnimationSpeedLevel;
                        //  TFTVLogger.Always($"speedmultiplier: {speedMultiplier}, speedMultiplier+1/4: {(1+speedMultiplier) / 4}");
                        controller.OverwatchTimeScale = 0.1f * ((1 + speedMultiplier) / 4);
                        //  TFTVLogger.Always($"OverwatchTimeScale: {controller.OverwatchTimeScale}");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        [HarmonyPatch(typeof(TacTimeScaleRegulator), "ApplyScaleToActor")] //VERIFIED
        public static class TacTimeScaleRegulator_ApplyScaleToActor_patch
        {
            public static bool Prefix(TacTimeScaleRegulator __instance, TacticalActor tacActor)
            {
                try
                {
                    //this causes softlock if AnimationSpeedLevel==1 and actor dies from bleeding;
                    /* if (!tacActor.IsAlive)
                      {
                          return false;
                      }*/

                    OptionsManager optionsManager = GameUtl.GameComponent<OptionsManager>();

                    if (tacActor.IdleAbility.IsExecuting) //&& !tacActor.HasGameTag(DefCache.GetDef<ClassTagDef>("HumanoidGuardian_ClassTagDef")))//tacActor.TimingScale.Timing.Scale == 1f)
                    {
                        return false;
                    }

                    return true;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }


        [HarmonyPatch(typeof(IdleAbility), nameof(IdleAbility.Activate))]
        public static class IdleAbility_Activate_patch
        {
            public static void Prefix(IdleAbility __instance)
            {
                try
                {

                    TacticalActor tacticalActor = __instance.TacticalActor;

                    if (tacticalActor != null)
                    {
                        // TFTVLogger.Always($"activating IdleAbility for {tacticalActor.DisplayName}");
                        TacTimeScaleRegulator tacTimeScaleRegulator = tacticalActor.TacticalLevel.GetComponent<TacTimeScaleRegulator>();
                        tacticalActor.TimingScale.RemoveScale(tacTimeScaleRegulator);
                        float num = 1;
                        tacticalActor.TimingScale.AddScale(num, tacTimeScaleRegulator);
                        ShieldSpeed.Stop(tacticalActor, "(until idle)");
                    }

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        /// <summary>
        /// Enemy shield deploys and retrieves play faster: a Hoplite turning to face the threat and raising both shields
        /// took up to 3 s, every turn, for every shield unit (playtest 2026-12-18, Ancients; x2 at first, x3 after the
        /// user asked for more). Only AI units; the player's own riot shields keep the speed set in the options. Each one
        /// is timed: "[ShieldSpeed] ... took N s".
        /// </summary>
        internal static class ShieldSpeed
        {
            internal const float Scale = 3f;
            private static readonly object Source = new object();
            private static readonly Dictionary<TacticalActor, float> Sped = new Dictionary<TacticalActor, float>();
            private static int _logs;

            private static bool IsShieldAbility(TacticalAbility ability) => ability is DeployShieldAbility || ability is RetrieveShieldAbility;

            internal static bool IsSped(TacticalActor actor) => actor != null && Sped.ContainsKey(actor);

            internal static void Stop(TacticalActor actor, string what = null)
            {
                if (actor != null && Sped.TryGetValue(actor, out float startedAt))
                {
                    Sped.Remove(actor);
                    actor.TimingScale?.RemoveScale(Source);

                    if (what != null && _logs < 30)
                    {
                        _logs++;
                        TFTVLogger.Always($"[ShieldSpeed] {actor.DisplayName} {what} at x{Scale} took {UnityEngine.Time.realtimeSinceStartup - startedAt:0.00} s");
                    }
                }
            }

            [HarmonyPatch(typeof(TacticalAbility), "StartPlayingAction")]
            internal static class TacticalAbility_StartPlayingAction_ShieldSpeed_patch
            {
                private static void Postfix(TacticalAbility __instance)
                {
                    try
                    {
                        if (!IsShieldAbility(__instance))
                        {
                            return;
                        }

                        TacticalActor actor = __instance.TacticalActor;

                        if (actor?.TimingScale == null || actor.TacticalFaction == null || actor.TacticalFaction.IsControlledByPlayer)
                        {
                            return;
                        }

                        // Turning has its own speed-up (TurnSpeed); the two would multiply.
                        TurnSpeed.Stop(actor);
                        actor.TimingScale.RemoveScale(Source);
                        actor.TimingScale.AddScale(Scale, Source);
                        Sped[actor] = UnityEngine.Time.realtimeSinceStartup;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }

            [HarmonyPatch(typeof(TacticalAbility), "ClearPlayingAction")]
            internal static class TacticalAbility_ClearPlayingAction_ShieldSpeed_patch
            {
                private static void Postfix(TacticalAbility __instance)
                {
                    try
                    {
                        if (Sped.Count > 0 && IsShieldAbility(__instance))
                        {
                            Stop(__instance.TacticalActor, __instance.TacticalAbilityDef?.name);
                        }
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }
        }

        /// <summary>
        /// Enemy Hoplites turn on the spot without their turn animations (user, 2026-12-18: they "still rotate too long
        /// before moving and attacking, also when using the beam weapon"; facing turns took 2-3.6 s even at x3, the turn
        /// clips being chained 90-degree steps). The game turns a unit with no turn animations by a plain rotation, at 6
        /// a second (TacticalNavigationComponent.NoAnimsFace, about 0.2 s), the way it turns units that have none. Both
        /// places that ask whether to use them are changed: the facing turn before a shot, a shield or an overwatch
        /// (FaceIn3d) and the turn in place at the start of a walk (TacticalPathProcessor.TryTurnInPlace). Only AI-controlled
        /// Hoplites; PathProcessorUtils.UsesTurnAnimations itself is small enough to be inlined, so its callers are changed.
        /// </summary>
        internal static class HopliteQuickTurns
        {
            private static readonly MethodInfo UsesTurnAnimations =
                AccessTools.Method("PhoenixPoint.Tactical.Levels.PathProcessors.PathProcessorUtils:UsesTurnAnimations");

            private static readonly Func<TacticalActor, bool> Vanilla = UsesTurnAnimations != null
                ? (Func<TacticalActor, bool>)Delegate.CreateDelegate(typeof(Func<TacticalActor, bool>), UsesTurnAnimations)
                : null;

            private static int _logs;
            private static readonly HashSet<TacticalActor> Logged = new HashSet<TacticalActor>();

            private static readonly HashSet<string> QuickTurners = new HashSet<string> { "HumanoidGuardian_ActorDef" };

            public static bool UsesTurnAnimationsUnlessQuick(TacticalActor actor)
            {
                bool vanilla = Vanilla(actor);

                try
                {
                    if (vanilla && actor != null && actor.TacticalActorDef != null && QuickTurners.Contains(actor.TacticalActorDef.name)
                        && actor.TacticalFaction != null && !actor.TacticalFaction.IsControlledByPlayer)
                    {
                        if (_logs < 10 && Logged.Add(actor))
                        {
                            _logs++;
                            TFTVLogger.Always($"[QuickTurn] {actor.DisplayName} turns without turn animations");
                        }

                        return false;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                return vanilla;
            }

            private static IEnumerable<CodeInstruction> Swap(IEnumerable<CodeInstruction> instructions, string where)
            {
                int swapped = 0;
                MethodInfo replacement = AccessTools.Method(typeof(HopliteQuickTurns), nameof(UsesTurnAnimationsUnlessQuick));

                foreach (CodeInstruction instruction in instructions)
                {
                    if (UsesTurnAnimations != null && instruction.Calls(UsesTurnAnimations))
                    {
                        instruction.opcode = System.Reflection.Emit.OpCodes.Call;
                        instruction.operand = replacement;
                        swapped++;
                    }

                    yield return instruction;
                }

                if (swapped == 0)
                {
                    TFTVLogger.Always($"[QuickTurn] found no turn-animation check in {where}; Hoplites keep their turn animations there");
                }
            }

            [HarmonyPatch]
            internal static class FaceIn3d_QuickTurn_Patch
            {
                private static MethodBase TargetMethod()
                {
                    Type iterator = typeof(TacticalNavigationComponent).GetNestedTypes(BindingFlags.NonPublic)
                        .FirstOrDefault(t => t.Name.StartsWith("<FaceIn3d>", StringComparison.Ordinal));
                    return iterator != null ? AccessTools.Method(iterator, "MoveNext") : null;
                }

                private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
                {
                    return Swap(instructions, "FaceIn3d");
                }
            }

            [HarmonyPatch]
            internal static class TryTurnInPlace_QuickTurn_Patch
            {
                private static MethodBase TargetMethod()
                {
                    return AccessTools.Method("PhoenixPoint.Tactical.Levels.PathProcessors.TacticalPathProcessor:TryTurnInPlace");
                }

                private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
                {
                    return Swap(instructions, "TryTurnInPlace");
                }
            }
        }

        /// <summary>
        /// Enemy units turning on the spot play faster (user, 2026-12-18: Hoplites "whir and turn robot like", which
        /// takes a long time). A unit counts as turning while the game runs a facing turn for it (TacticalNav
        /// IsExecutingFacing: before a shot, a shield, an overwatch) or while it rotates without moving (the turn in place
        /// at the start of a walk), or while its animator plays a turn clip (a clip named "...Turn...": the Hoplite's shield
        /// strike plays HumanGuard_Turn90Left before the swing and Turn90Right after it, inside the ability, with no facing
        /// turn and its transform not rotating, playtest 2026-12-18). Only AI units, never while a shield speed-up already
        /// runs. Logged: "[TurnSpeed] ...".
        /// </summary>
        internal static class TurnSpeed
        {
            internal const float Scale = 3f;
            private const float TurnDegreesPerSecond = 25f;
            private const float StillMetresPerSecond = 0.3f;
            private const float CalmSeconds = 0.15f;
            private const float RescanSeconds = 0.5f;

            private sealed class Track
            {
                public Vector3 Pos;
                public Vector3 Forward;
                public bool Sped;
                public float SpedAt;
                public float LastTurning;
                public string Why;
            }

            /// <summary>The turn clip the unit's base layer plays, or null.</summary>
            /// <summary>A clip's name if it is a turn, else null. Kept: reading the name makes a new string, for every unit every frame.</summary>
            private static readonly Dictionary<AnimationClip, string> TurnClipNames = new Dictionary<AnimationClip, string>();

            private static string TurnName(AnimationClip clip)
            {
                if (!TurnClipNames.TryGetValue(clip, out string name))
                {
                    name = clip.name;
                    name = name != null && name.IndexOf("Turn", StringComparison.Ordinal) >= 0 ? name : null;
                    TurnClipNames[clip] = name;
                }

                return name;
            }

            private static string TurnClip(TacticalActor actor)
            {
                Animator animator = actor.Animator;

                if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null || animator.speed == 0f)
                {
                    return null;
                }

                Clips.Clear();
                animator.GetCurrentAnimatorClipInfo(0, Clips);

                foreach (AnimatorClipInfo clip in Clips)
                {
                    if (clip.weight <= 0.5f || clip.clip == null)
                    {
                        continue;
                    }

                    string name = TurnName(clip.clip);

                    if (name != null)
                    {
                        return name;
                    }
                }

                return null;
            }

            private static readonly object Source = new object();
            private static readonly Dictionary<TacticalActor, Track> Tracks = new Dictionary<TacticalActor, Track>();
            private static readonly List<TacticalActor> _actors = new List<TacticalActor>();
            private static readonly List<AnimatorClipInfo> Clips = new List<AnimatorClipInfo>();
            private static float _rescanAt;
            private static object _level;
            private static int _logs;
            private static int _turns;
            private static float _turnSeconds;

            internal static void Stop(TacticalActor actor)
            {
                if (actor != null && Tracks.TryGetValue(actor, out Track track) && track.Sped)
                {
                    track.Sped = false;
                    actor.TimingScale?.RemoveScale(Source);
                }
            }

            private static void Tick(TacticalView view)
            {
                TacticalLevelController level = view?.TacticalLevel;

                if (level == null)
                {
                    return;
                }

                float now = Time.realtimeSinceStartup;
                float dt = Time.unscaledDeltaTime;

                if (level != _level)
                {
                    _level = level;
                    Tracks.Clear();
                    TurnClipNames.Clear();
                    _actors.Clear();
                    _rescanAt = 0f;
                    _turns = 0;
                    _turnSeconds = 0f;
                    _logs = 0;
                }

                if (now >= _rescanAt)
                {
                    _rescanAt = now + RescanSeconds;
                    // The level's own unit list: a scene-wide FindObjectsOfType every 2 s was a suspect for the
                    // free-aim hitches on a map with over 10,000 colliders (2026-12-18).
                    _actors.Clear();
                    _actors.AddRange(level.Map.GetActors<TacticalActor>());
                }

                if (dt <= 0f)
                {
                    return;
                }

                foreach (TacticalActor actor in _actors)
                {
                    if (actor == null || actor.TimingScale == null)
                    {
                        continue;
                    }

                    if (!Tracks.TryGetValue(actor, out Track track))
                    {
                        track = new Track { Pos = actor.transform.position, Forward = actor.transform.forward };
                        Tracks[actor] = track;
                        continue;
                    }

                    Vector3 pos = actor.transform.position;
                    Vector3 forward = actor.transform.forward;
                    float degreesPerSecond = Vector3.Angle(track.Forward, forward) / dt;
                    float metresPerSecond = (pos - track.Pos).magnitude / dt;
                    track.Pos = pos;
                    track.Forward = forward;

                    bool eligible = actor.IsAlive && actor.TacticalFaction != null && !actor.TacticalFaction.IsControlledByPlayer
                        && !ShieldSpeed.IsSped(actor);
                    bool facing = actor.TacticalNav != null && actor.TacticalNav.IsExecutingFacing;
                    bool turningInPlace = degreesPerSecond > TurnDegreesPerSecond && metresPerSecond < StillMetresPerSecond;
                    string turnClip = eligible && !facing && !turningInPlace && metresPerSecond < StillMetresPerSecond ? TurnClip(actor) : null;

                    if (eligible && (facing || turningInPlace || turnClip != null))
                    {
                        track.LastTurning = now;

                        if (!track.Sped)
                        {
                            track.Sped = true;
                            track.SpedAt = now;
                            track.Why = facing ? "facing turn" : turningInPlace ? "turn in place" : "turn clip " + turnClip;
                            actor.TimingScale.RemoveScale(Source);
                            actor.TimingScale.AddScale(Scale, Source);
                        }
                    }
                    else if (track.Sped && (!eligible || now - track.LastTurning > CalmSeconds))
                    {
                        track.Sped = false;
                        actor.TimingScale.RemoveScale(Source);
                        float took = now - track.SpedAt;
                        _turns++;
                        _turnSeconds += took;

                        if (_logs < 40)
                        {
                            _logs++;
                            TFTVLogger.Always($"[TurnSpeed] {actor.DisplayName} turned at x{Scale} for {took:0.00} s ({track.Why}; {_turns} turns sped up this mission, {_turnSeconds:0.0} s in all)");
                        }
                    }
                }
            }

            [HarmonyPatch(typeof(TacticalView), "Update")]
            internal static class TacticalView_Update_TurnSpeed_patch
            {
                private static void Postfix(TacticalView __instance)
                {
                    try
                    {
                        Tick(__instance);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }
        }
    }
}
