using HarmonyLib;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// The black mark of an explosion hung in the air when the blast went off above the ground: against a wall, on a body,
    /// or on a floor it blew away itself (user, 2026-12-26).
    ///
    /// Grenades, missiles and gas launchers have a flat picture of burnt ground among the particles of their explosion. It is
    /// always turned level and drawn at the height of the blast, whatever is or isn't there. Now it is only drawn while there
    /// is a floor right under it. The marks laid on the ground by projection are another thing and stay.
    /// </summary>
    internal sealed class HangingBlastMarks : MonoBehaviour
    {
        internal const string MarkMaterial = "DecalMobileExplosion_eepp";

        /// <summary>How far under the picture the floor may be, and from how far above it is looked for.</summary>
        private const float Below = 0.45f;
        private const float Above = 0.25f;

        /// <summary>The floor must be there in the middle and on most sides at this distance.</summary>
        private const float Side = 0.7f;
        private const int MinSides = 3;
        private const float LookEvery = 0.1f;

        internal static bool Off;
        private static readonly Vector3[] Sides = { Vector3.forward, Vector3.back, Vector3.left, Vector3.right };

        private ParticleSystemRenderer _mark;
        private float _next;

        private void OnEnable()
        {
            _mark = GetComponent<ParticleSystemRenderer>();
            _next = 0f;

            if (_mark != null)
            {
                _mark.enabled = true;
            }
        }

        private void LateUpdate()
        {
            if (_mark == null || !_mark.enabled || Off || Time.unscaledTime < _next)
            {
                return;
            }

            _next = Time.unscaledTime + LookEvery;

            // Once its floor is gone it doesn't come back.
            if (!LiesOnFloor(transform.position))
            {
                _mark.enabled = false;
            }
        }

        private static bool LiesOnFloor(Vector3 at) => Floor(at) && Sides.Count(s => Floor(at + s * Side)) >= MinSides;

        private static bool Floor(Vector3 at) =>
            Physics.Raycast(at + Vector3.up * Above, Vector3.down, Above + Below, UnityLayers.FloorAllMask, QueryTriggerInteraction.Ignore);

        /// <summary>The explosions' own objects get the check, so every copy made of them has it.</summary>
        [HarmonyPatch(typeof(TacticalLevelController), "OnLevelStart")]
        private static class AtMissionStart
        {
            private static void Postfix()
            {
                try
                {
                    List<string> marked = new List<string>();

                    foreach (ParticleSystemRenderer mark in Resources.FindObjectsOfTypeAll<ParticleSystemRenderer>())
                    {
                        if (mark.sharedMaterial != null && mark.sharedMaterial.name.StartsWith(MarkMaterial) && mark.GetComponent<HangingBlastMarks>() == null)
                        {
                            mark.gameObject.AddComponent<HangingBlastMarks>();
                            marked.Add(mark.transform.root.name);
                        }
                    }

                    if (marked.Count > 0)
                    {
                        TFTVLogger.Always($"[BlastMarks] {marked.Count} explosions draw their burnt ground only where there is a floor: {string.Join(", ", marked)}");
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
