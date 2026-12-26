using Base.Entities;
using Base.UI;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.View;
using PhoenixPoint.Tactical.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla: in free aim, every time the reticle goes from one unit to another the game destroys the health bars of the
    /// old target's body parts and makes a new one from its prefab for each body part of the new target
    /// (UIStateFreeCam.DestroyAimPointHealthbars / CreateOrUpdateAimPointHealthbar). Those updates took about 37 ms, frames
    /// of about 70 ms, 22 of the 35 slow aiming frames of a playtest (audit 2026-12-23).
    ///
    /// So the bars are kept and used again, put back as a new one starts. The first few are made ahead, one at a time,
    /// while the shot is being aimed. The bars of this kind add no handlers to the unit's events (their InitHealthbar only
    /// stores the actor), so nothing of the old target stays behind.
    ///
    /// TFTV.log: "[AimBars] ..." with the bars made and reused and the time taken, for the first target changes.
    /// </summary>
    internal static partial class FreeAimHealthbarPool
    {
        /// <summary>Bars made ahead: a soldier's six body parts and what they carry.</summary>
        private const int MadeAhead = 8;
        private const int MaxKept = 40;
        private const float CalmFrameSeconds = 0.03f;
        private const int FramesBetweenMade = 3;
        private const int MaxLogs = 40;

        private static readonly List<GameObject> Kept = new List<GameObject>();
        private static GameObject _keptPrefab;
        private static bool _takes;
        private static int _made, _reused, _logs;
        private static int _lastMadeFrame;

        private static readonly AccessTools.FieldRef<UIObjectTrackersController, List<UIObjectTrackerHolder>> TrackerHolders =
            AccessTools.FieldRefAccess<UIObjectTrackersController, List<UIObjectTrackerHolder>>("_trackerHolders");
        private static readonly AccessTools.FieldRef<UIObjectTrackersController, List<UIObjectTracker>> Trackers =
            AccessTools.FieldRefAccess<UIObjectTrackersController, List<UIObjectTracker>>("_objectTrackers");
        private static readonly AccessTools.FieldRef<UIObjectTrackersController, List<UIObjectTracker>> TrackersOutside =
            AccessTools.FieldRefAccess<UIObjectTrackersController, List<UIObjectTracker>>("_objectTrackersOutsideTheRootModule");
        private static readonly AccessTools.FieldRef<UIObjectTrackersController, Transform> TrackersRoot =
            AccessTools.FieldRefAccess<UIObjectTrackersController, Transform>("_objectTrackersRoot");

        private static readonly AccessTools.FieldRef<UIActorElement, ActorComponent> ActorOf =
            AccessTools.FieldRefAccess<UIActorElement, ActorComponent>("<Actor>k__BackingField");
        private static readonly AccessTools.FieldRef<UIActorElement, bool> Visible = AccessTools.FieldRefAccess<UIActorElement, bool>("_visible");
        private static readonly AccessTools.FieldRef<UIActorElement, bool> Hidden = AccessTools.FieldRefAccess<UIActorElement, bool>("_hidden");
        private static readonly AccessTools.FieldRef<UIActorElement, bool> Selected = AccessTools.FieldRefAccess<UIActorElement, bool>("_selected");
        private static readonly AccessTools.FieldRef<UIActorElement, bool> Highlighted = AccessTools.FieldRefAccess<UIActorElement, bool>("_highlighted");
        private static readonly AccessTools.FieldRef<HealthbarUIActorElement, DamagePrediction> Prediction =
            AccessTools.FieldRefAccess<HealthbarUIActorElement, DamagePrediction>("_damagePrediction");
        private static readonly AccessTools.FieldRef<FreeAimTargetHealthbarUIActorElement, bool> LodHidden =
            AccessTools.FieldRefAccess<FreeAimTargetHealthbarUIActorElement, bool>("_lodHidden");
        private static readonly AccessTools.FieldRef<UIStateFreeCam, Dictionary<IDamageReceiver, GameObject>> BarsShown =
            AccessTools.FieldRefAccess<UIStateFreeCam, Dictionary<IDamageReceiver, GameObject>>("_aimPointHealthbars");

        /// <summary>Stands in for the game's Instantiate: a kept bar if there is one, else a new one.</summary>
        private static GameObject TakeBar(GameObject prefab, Vector3 position, Quaternion rotation)
        {
            try
            {
                DropGone(prefab);

                if (Kept.Count > 0)
                {
                    GameObject bar = Kept[Kept.Count - 1];
                    Kept.RemoveAt(Kept.Count - 1);

                    // A new bar is made there and then put under the bars' root with its local place unchanged.
                    bar.transform.localPosition = position;
                    bar.transform.localRotation = rotation;
                    bar.transform.localScale = prefab.transform.localScale;
                    bar.SetActive(true);
                    _reused++;
                    return bar;
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            _made++;
            return UnityEngine.Object.Instantiate(prefab, position, rotation);
        }

        /// <summary>Kept bars go with their mission.</summary>
        private static void DropGone(GameObject prefab)
        {
            Kept.RemoveAll(b => b == null);

            if (_keptPrefab != prefab)
            {
                foreach (GameObject bar in Kept)
                {
                    UnityEngine.Object.Destroy(bar);
                }

                Kept.Clear();
                _keptPrefab = prefab;
            }
        }

        /// <summary>Stands in for UIObjectTrackersController.DestroyTracker: off the lists the same way, but kept.</summary>
        private static void ReturnBar(UIObjectTrackersController controller, UIObjectTracker tracker)
        {
            FreeAimTargetHealthbarUIActorElement bar = tracker != null ? tracker.GetComponent<FreeAimTargetHealthbarUIActorElement>() : null;

            if (!_takes || bar == null || _keptPrefab == null || Kept.Count >= MaxKept)
            {
                controller.DestroyTracker(tracker);
                return;
            }

            try
            {
                List<UIObjectTrackerHolder> holders = TrackerHolders(controller);

                foreach (UIObjectTrackerHolder holder in tracker.GetComponentsInChildren<UIObjectTrackerHolder>(true))
                {
                    holders.Remove(holder);
                }

                Trackers(controller).Remove(tracker);
                TrackersOutside(controller).Remove(tracker);
                Keep(bar, tracker);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                Kept.Remove(tracker.gameObject);
                controller.DestroyTracker(tracker);
            }
        }

        /// <summary>Puts the bar back as a new one starts and switches it off.</summary>
        private static void Keep(FreeAimTargetHealthbarUIActorElement bar, UIObjectTracker tracker)
        {
            // With no actor the next Init counts as the first: it takes the new one and puts the tracker back on the lists.
            ActorOf(bar) = null;
            Visible(bar) = true;
            Hidden(bar) = false;
            Selected(bar) = false;
            Highlighted(bar) = false;
            LodHidden(bar) = false;
            Prediction(bar) = null;

            if (bar.HealthBar != null)
            {
                bar.HealthBar.PredictedValue = 0f;
                bar.HealthBar.PredictedPipsCount = 0;
                bar.HealthBar.PredictedChance = 0f;
            }

            FreeAimTargetHealthbarUIActorElement original = _keptPrefab.GetComponent<FreeAimTargetHealthbarUIActorElement>();

            if (bar.FlashingSkull != null && original != null && original.FlashingSkull != null)
            {
                bar.FlashingSkull.gameObject.SetActive(original.FlashingSkull.gameObject.activeSelf);
            }

            tracker.ObjectToTrack = null;
            tracker.LeashToTransform = null;
            tracker.SortPriority = 0;

            // Switched off in the middle of an animation, a bar would take the half-way look for its normal one.
            Animator animator = bar.GetComponent<Animator>();

            if (animator != null && animator.isInitialized)
            {
                animator.WriteDefaultValues();
            }

            bar.gameObject.SetActive(false);
            Kept.Add(bar.gameObject);
        }

        /// <summary>Makes the first bars ahead, one every few calm frames, so the first target doesn't make them all at once.</summary>
        private static void MakeAhead(TacticalView view)
        {
            if (!_takes || Time.frameCount - _lastMadeFrame < FramesBetweenMade || Time.unscaledDeltaTime > CalmFrameSeconds
                || MeshHitboxesTacticalVanillaFixes.StatesStackOf(view) == null || !(view.CurrentState is UIStateShoot shoot))
            {
                return;
            }

            GameObject prefab = view.UICommonDef != null ? view.UICommonDef.TargetBodypartHealthbarPrefab : null;

            if (prefab == null)
            {
                return;
            }

            DropGone(prefab);
            int shown = shoot is UIStateFreeCam freeAim ? BarsShown(freeAim)?.Count ?? 0 : 0;

            if (Kept.Count + shown >= MadeAhead)
            {
                return;
            }

            UIObjectTrackersController controller = view.TacticalLevel != null ? view.TacticalLevel.GetComponent<UIObjectTrackersController>() : null;
            Transform root = controller != null ? TrackersRoot(controller) : null;

            // Known once the game has put any bar up; not made under nothing.
            if (root == null)
            {
                return;
            }

            _lastMadeFrame = Time.frameCount;
            GameObject made = UnityEngine.Object.Instantiate(prefab, Vector3.one * -1000f, prefab.transform.rotation);
            FreeAimTargetHealthbarUIActorElement bar = made.GetComponent<FreeAimTargetHealthbarUIActorElement>();
            UIObjectTracker tracker = made.GetComponent<UIObjectTracker>();

            if (bar == null || tracker == null)
            {
                UnityEngine.Object.Destroy(made);
                _takes = false;
                TFTVLogger.Always("[AimBars] the health bar prefab isn't what was expected, bars are made anew as in vanilla");
                return;
            }

            if (tracker.MoveGOToTrackersModule)
            {
                made.transform.SetParent(root, false);
            }

            Keep(bar, tracker);
        }

        [HarmonyPatch(typeof(TacticalView), "Update")]
        internal static class TacticalView_Update_AimBars_Patch
        {
            private static void Postfix(TacticalView __instance)
            {
                try
                {
                    MakeAhead(__instance);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    _takes = false;
                }
            }
        }

        [HarmonyPatch(typeof(UIStateFreeCam), "CreateOrUpdateAimPointHealthbar")]
        internal static class UIStateFreeCam_CreateOrUpdateAimPointHealthbar_AimBars_Patch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                List<CodeInstruction> code = instructions.ToList();
                List<CodeInstruction> made = code.Where(i => i.opcode == OpCodes.Call && i.operand is MethodInfo m && m.Name == "Instantiate"
                    && m.ReturnType == typeof(GameObject) && m.GetParameters().Length == 3).ToList();

                if (made.Count == 1)
                {
                    made[0].operand = AccessTools.Method(typeof(FreeAimHealthbarPool), nameof(TakeBar));
                    _takes = true;
                }
                else
                {
                    TFTVLogger.Always($"[AimBars] {made.Count} places that make a health bar instead of 1; bars are made anew as in vanilla");
                }

                // Timed apart from the bars themselves.
                foreach (CodeInstruction line in code.Where(i => i.operand is MethodInfo m && m.DeclaringType == typeof(Weapon)
                    && m.Name == nameof(Weapon.TraceLineOfEffect) && m.GetParameters().Length == 3 && m.GetParameters()[1].ParameterType == typeof(Vector3)))
                {
                    line.opcode = OpCodes.Call;
                    line.operand = AccessTools.Method(typeof(FreeAimTargetChangeCost), nameof(FreeAimTargetChangeCost.BarLine));
                }

                return code;
            }
        }

        [HarmonyPatch(typeof(UIStateFreeCam), "DestroyAimPointHealthbars")]
        internal static class UIStateFreeCam_DestroyAimPointHealthbars_AimBars_Patch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                MethodInfo destroy = AccessTools.Method(typeof(UIObjectTrackersController), nameof(UIObjectTrackersController.DestroyTracker));

                foreach (CodeInstruction instruction in instructions)
                {
                    if (instruction.operand is MethodInfo method && method == destroy)
                    {
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = AccessTools.Method(typeof(FreeAimHealthbarPool), nameof(ReturnBar));
                    }

                    yield return instruction;
                }
            }
        }

        /// <summary>What a target change takes there and then, for the log; the bars left for later are in FreeAimHealthbarSpread.</summary>
        [HarmonyPatch(typeof(UIStateFreeCam), "CreateOrUpdateTargetActorHealthbars")]
        internal static class UIStateFreeCam_CreateOrUpdateTargetActorHealthbars_AimBars_Patch
        {
            private static void Prefix(out long __state)
            {
                _made = 0;
                _reused = 0;
                __state = Stopwatch.GetTimestamp();
            }

            private static void Postfix(TacticalActorBase __0, long __state)
            {
                if (_made + _reused == 0 || _logs >= MaxLogs)
                {
                    return;
                }

                _logs++;
                double ms = (Stopwatch.GetTimestamp() - __state) * 1000.0 / Stopwatch.Frequency;
                TFTVLogger.Always($"[AimBars] {(__0 != null ? __0.DisplayName : "?")}: {_made} bars made, {_reused} reused, {Waiting.Count} left for the next frames, {ms:0.0} ms");
            }
        }
    }
}
