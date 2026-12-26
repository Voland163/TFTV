using HarmonyLib;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// A unit with Demolition State (or an Aspida) walking through scenery ran at 18-20 frames a second, down to 252 ms a
    /// frame, with only 15 loose pieces about (playtest 2026-12-24). A physics step cost up to 14 ms and cost most once the
    /// pieces lay on the ground or against the next prop, and slow frames make the game catch up with up to 16 steps in the
    /// next one, which makes that slower still.
    ///
    /// What cost most were the units: a piece lying against an Aspida or a soldier is checked against thousands of
    /// triangles of their detailed hit boxes, up to 29 ms a step (playtest 2026-12-24, 22:48).
    ///
    /// The pieces are for show, so:
    ///  - they don't collide with those hit boxes;
    ///  - they don't collide with our drawn prop collision nearby (<see cref="PropDrawnColliders"/>: thousands of triangles
    ///    where the game had a few boxes);
    ///  - a piece that has come to rest, or has been loose for a while, is fixed where it is until the game clears it away;
    ///  - while pieces are loose a frame does at most four physics steps, so a slow frame can't snowball.
    /// </summary>
    internal sealed class DebrisRest : MonoBehaviour
    {
        private const float PropReach = 4f;
        private const float RestSpeed = 0.3f;
        private const float RestSpin = 1.5f;
        private const int RestSteps = 6;
        private const float SettleAfter = 1.2f;
        private const float SettleSpeed = 1f;
        private const float LongestLoose = 2.5f;
        private const float MostCatchUp = 0.08f;

        /// <summary>Units this close to a loose piece, looked for every so many physics steps.</summary>
        private const float UnitReach = 2.5f;
        private const int UnitSteps = 10;
        private static readonly Collider[] Units = new Collider[256];
        private static int _unitStep;

        private sealed class Piece
        {
            internal Rigidbody Body;
            internal Collider[] Boxes;
            internal float Loose;
            internal int Still;
        }

        private static readonly List<Piece> Pieces = new List<Piece>();
        private static DebrisRest _instance;
        private static float _savedMaximum = -1f;

        private static void Track(Rigidbody body)
        {
            // The game reuses its pieces.
            Forget(body);
            Pieces.Add(new Piece { Body = body, Boxes = body.GetComponentsInChildren<Collider>() });

            if (_instance == null)
            {
                _instance = new GameObject("TFTV_DebrisRest").AddComponent<DebrisRest>();
            }
        }

        private static void Forget(Rigidbody body)
        {
            Pieces.RemoveAll(p => p.Body == null || p.Body == body);
        }

        /// <summary>Loose pieces pass through the drawn hit boxes of the units near them.</summary>
        private static void KeepOffUnits()
        {
            Bounds around = default;
            bool any = false;

            foreach (Piece piece in Pieces)
            {
                if (piece.Body == null)
                {
                    continue;
                }

                if (!any)
                {
                    around = new Bounds(piece.Body.position, Vector3.zero);
                    any = true;
                }

                around.Encapsulate(piece.Body.position);
            }

            if (!any)
            {
                return;
            }

            around.Expand(2f * UnitReach);
            int count = Physics.OverlapBoxNonAlloc(around.center, around.extents, Units, Quaternion.identity,
                PhoenixPoint.Common.Utils.UnityLayers.Characters.Mask, QueryTriggerInteraction.Ignore);

            for (int i = 0; i < count; i++)
            {
                if (!(Units[i] is MeshCollider mesh) || mesh.convex)
                {
                    continue;
                }

                foreach (Piece piece in Pieces)
                {
                    foreach (Collider box in piece.Boxes)
                    {
                        if (box != null && box.enabled)
                        {
                            Physics.IgnoreCollision(box, mesh, true);
                        }
                    }
                }
            }
        }

        private void FixedUpdate()
        {
            if (Pieces.Count > 0 && ++_unitStep >= UnitSteps)
            {
                _unitStep = 0;
                KeepOffUnits();
            }

            for (int i = Pieces.Count - 1; i >= 0; i--)
            {
                Piece piece = Pieces[i];

                if (piece.Body == null)
                {
                    Pieces.RemoveAt(i);
                    continue;
                }

                if (piece.Body.isKinematic)
                {
                    // Not thrown yet, or put away.
                    if (piece.Loose > 0f)
                    {
                        Pieces.RemoveAt(i);
                    }

                    continue;
                }

                piece.Loose += Time.fixedDeltaTime;

                float speed = piece.Body.velocity.magnitude;
                piece.Still = speed < RestSpeed && piece.Body.angularVelocity.magnitude < RestSpin ? piece.Still + 1 : 0;

                if (piece.Still >= RestSteps || (piece.Loose > SettleAfter && speed < SettleSpeed) || piece.Loose > LongestLoose)
                {
                    piece.Body.isKinematic = true;
                    Pieces.RemoveAt(i);
                }
            }
        }

        private void Update()
        {
            if (Pieces.Count > 0)
            {
                if (_savedMaximum < 0f && Time.maximumDeltaTime > MostCatchUp)
                {
                    _savedMaximum = Time.maximumDeltaTime;
                    Time.maximumDeltaTime = MostCatchUp;
                }
            }
            else
            {
                Restore();
            }
        }

        private void OnDestroy()
        {
            Pieces.Clear();
            Restore();
        }

        private static void Restore()
        {
            if (_savedMaximum > 0f)
            {
                Time.maximumDeltaTime = _savedMaximum;
                _savedMaximum = -1f;
            }
        }

        /// <summary>After LighterShards has turned off the boxes that don't matter.</summary>
        [HarmonyPatch(typeof(DebrisChunks), "AddRigidBodyLifes")]
        internal static class DebrisChunks_AddRigidBodyLifes_DebrisRest_Patch
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(Transform[] __0)
            {
                try
                {
                    if (__0 == null)
                    {
                        return;
                    }

                    List<Collider> boxes = new List<Collider>();
                    Bounds around = default;

                    foreach (Transform chunk in __0)
                    {
                        Rigidbody body = chunk != null ? chunk.GetComponent<Rigidbody>() : null;

                        if (body == null)
                        {
                            continue;
                        }

                        Track(body);

                        foreach (Collider box in chunk.GetComponentsInChildren<Collider>())
                        {
                            if (!box.enabled)
                            {
                                continue;
                            }

                            if (boxes.Count == 0)
                            {
                                around = new Bounds(box.transform.position, Vector3.zero);
                            }

                            around.Encapsulate(box.transform.position);
                            boxes.Add(box);
                        }
                    }

                    if (boxes.Count == 0)
                    {
                        return;
                    }

                    KeepOffUnits();
                    around.Expand(2f * PropReach);

                    foreach (Collider prop in PropDrawnColliders.Drawn)
                    {
                        if (prop == null || !prop.enabled || !prop.gameObject.activeInHierarchy || !prop.bounds.Intersects(around))
                        {
                            continue;
                        }

                        foreach (Collider box in boxes)
                        {
                            Physics.IgnoreCollision(box, prop, true);
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(Fracture), "RecycleChunk")]
        internal static class Fracture_RecycleChunk_DebrisRest_Patch
        {
            private static void Prefix(Transform __0)
            {
                try
                {
                    Rigidbody body = Pieces.Count > 0 && __0 != null ? __0.GetComponent<Rigidbody>() : null;

                    if (body != null)
                    {
                        Forget(body);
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
