using HarmonyLib;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Broken scenery falls in a few chunks, and the game gives each chunk one box collider per 20 cm of it: a 4 x 4 m
    /// glass wall is 6 chunks with 844 boxes. With a unit walking through it the physics took 1.8 of the 2.1 s that
    /// followed, up to 486 ms a frame (playtest 2026-12-24).
    ///
    /// A chunk only needs its corners to fall and land the same way, so of a chunk with more than <see cref="EnoughBoxes"/>
    /// boxes only the outermost one in each of <see cref="Directions"/> stays on. The chunks are for show: nothing aims at
    /// them, and they are gone after a few seconds. The game reuses the boxes of old chunks without turning them on
    /// again, so they are turned back on when a chunk is put away.
    /// </summary>
    internal static class LighterShards
    {
        private const int EnoughBoxes = 8;

        private static readonly Vector3[] Directions = MakeDirections();
        private static readonly HashSet<BoxCollider> Keep = new HashSet<BoxCollider>();

        private static Vector3[] MakeDirections()
        {
            List<Vector3> directions = new List<Vector3>();

            for (int x = -1; x <= 1; x += 2)
            {
                for (int y = -1; y <= 1; y += 2)
                {
                    for (int z = -1; z <= 1; z += 2)
                    {
                        directions.Add(new Vector3(x, y, z));
                    }
                }
            }

            return directions.ToArray();
        }

        private static int Thin(BoxCollider[] boxes)
        {
            Vector3[] positions = new Vector3[boxes.Length];

            for (int i = 0; i < boxes.Length; i++)
            {
                positions[i] = boxes[i].transform.position;
            }

            Keep.Clear();

            foreach (Vector3 direction in Directions)
            {
                int outermost = 0;
                float furthest = float.NegativeInfinity;

                for (int i = 0; i < boxes.Length; i++)
                {
                    float along = Vector3.Dot(positions[i], direction);

                    if (along > furthest)
                    {
                        furthest = along;
                        outermost = i;
                    }
                }

                Keep.Add(boxes[outermost]);
            }

            foreach (BoxCollider box in boxes)
            {
                if (!Keep.Contains(box))
                {
                    box.enabled = false;
                }
            }

            return Keep.Count;
        }

        [HarmonyPatch(typeof(DebrisChunks), "AddRigidBodyLifes")]
        internal static class DebrisChunks_AddRigidBodyLifes_LighterShards_Patch
        {
            private static void Postfix(Transform[] __0)
            {
                try
                {
                    if (__0 == null)
                    {
                        return;
                    }

                    int all = 0;
                    int kept = 0;

                    foreach (Transform chunk in __0)
                    {
                        if (chunk == null)
                        {
                            continue;
                        }

                        BoxCollider[] boxes = chunk.GetComponentsInChildren<BoxCollider>();
                        all += boxes.Length;
                        kept += boxes.Length > EnoughBoxes ? Thin(boxes) : boxes.Length;
                    }

                    if (kept < all)
                    {
                        TFTVLogger.Always($"[LighterShards] {__0.Length} pieces fall with {kept} boxes instead of {all}");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
                finally
                {
                    Keep.Clear();
                }
            }
        }

        [HarmonyPatch(typeof(Fracture), "RecycleChunk")]
        internal static class Fracture_RecycleChunk_LighterShards_Patch
        {
            private static void Prefix(Transform __0)
            {
                try
                {
                    if (__0 == null)
                    {
                        return;
                    }

                    foreach (BoxCollider box in __0.GetComponentsInChildren<BoxCollider>())
                    {
                        if (!box.enabled)
                        {
                            box.enabled = true;
                        }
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
