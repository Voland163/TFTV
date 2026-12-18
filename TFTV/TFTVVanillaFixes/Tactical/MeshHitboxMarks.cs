using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Developer keys for checking mesh hit boxes in play (user, 2026-12-16), in a tactical mission:
    ///   Ctrl+Shift+F10  mark what is under the reticle as a candidate for exclusion: saves a screenshot and logs the unit,
    ///                   the part the game picks, the colliders the ray meets (mesh hit box or vanilla) and the drawn
    ///                   meshes under the reticle. [HitboxMark] in TFTV.log, and the same line in TFTV_HitboxMarks.txt
    ///                   next to Player.log (a deploy wipes TFTV.log, not that file). Screenshots go to TFTV_HitboxMarks\.
    ///   Ctrl+Shift+F11  draw every mesh hit box in see-through magenta on top of everything, and again to stop.
    ///   Ctrl+Shift+F8   draw the scenery colliders in cyan (see PropColliderOverlay).
    ///   Ctrl+Shift+F7   switch the drawn-shape prop colliders off or on, live and for later missions this session (see
    ///                   PropDrawnColliders; [PhysicsCost] logs the game's physics cost per turn either way).
    ///   Ctrl+Shift+F4   draw the units' vanilla hit colliders in yellow: depth-tested, again on top of everything,
    ///                   again to hide (see MeshHitboxVanillaOverlay.cs). Those a mesh hit box stands in for are shrunk to
    ///                   nothing and drawn only while it is off (Ctrl+Shift+F6).
    ///   Ctrl+Shift+F6   switch the units' mesh hit boxes off (the game's own hit boxes back) or on, live for this mission.
    ///                   Each press first logs the costs since the last press or turn ([MeshHitbox cost], [AimCost],
    ///                   [PhysicsCost]), so aiming and shooting with and without them can be compared.
    /// Not F9: the game quick-loads on F9 whatever the modifiers.
    /// </summary>
    internal static partial class MeshHitboxesTacticalVanillaFixes
    {
        private static Ray _aimRay;
        private static IDamageReceiver _aimPicked;
        private static TacticalActor _aimShooter;
        private static float _aimTime = -10f;
        private static int _marks;

        private static string MarksFolder => System.IO.Path.Combine(Application.persistentDataPath, "TFTV_HitboxMarks");
        private static string MarksFile => System.IO.Path.Combine(Application.persistentDataPath, "TFTV_HitboxMarks.txt");

        [HarmonyPatch(typeof(TacticalView), "Update")]
        internal static class TacticalView_Update_MeshHitboxKeys_Patch
        {
            private static void Postfix(TacticalView __instance)
            {
                try
                {
                    PrebuildTick(__instance);

                    if (_showBoxes)
                    {
                        SyncShownBoxes();
                    }

                    if (PropColliderOverlay.On)
                    {
                        PropColliderOverlay.Sync();
                    }

                    if (VanillaOverlayOn)
                    {
                        SyncVanillaOverlay();
                    }

                    if (!(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
                        || !(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)))
                    {
                        return;
                    }

                    if (Input.GetKeyDown(KeyCode.F10))
                    {
                        Mark();
                    }
                    else if (Input.GetKeyDown(KeyCode.F11))
                    {
                        ToggleBoxes();
                    }
                    else if (Input.GetKeyDown(KeyCode.F7))
                    {
                        PropDrawnColliders.Toggle();
                    }
                    else if (Input.GetKeyDown(KeyCode.F8))
                    {
                        PropColliderOverlay.Toggle();
                    }
                    else if (Input.GetKeyDown(KeyCode.F4))
                    {
                        ToggleVanillaOverlay();
                    }
                    else if (Input.GetKeyDown(KeyCode.F6))
                    {
                        ToggleHitboxes();
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>The free-aim ray and what the game picked on it, kept for a mark.</summary>
        private static void RememberAim(Ray ray, IDamageReceiver picked, TacticalActor shooter)
        {
            _aimRay = ray;
            _aimPicked = picked;
            _aimShooter = shooter;
            _aimTime = Time.realtimeSinceStartup;
        }

        private static string DescribeCollider(Collider c)
        {
            string kind = c.GetComponent<Marker>() != null ? "mesh hit box" : Shrunk.ContainsKey(c) ? "game's, shrunk" : "game's";
            string mesh = c is MeshCollider m ? $" mesh {(m.sharedMesh != null ? m.sharedMesh.name : "none")}{(m.convex ? " convex" : "")}" : "";
            Vector3 size = c.bounds.size;
            return $"{(c.transform.parent != null ? c.transform.parent.name : "?")}/{c.name} {c.GetType().Name} [{kind}]{mesh} " +
                $"size {size.x:0.00}x{size.y:0.00}x{size.z:0.00}";
        }

        private static string DescribeReceiver(IDamageReceiver receiver)
        {
            if (receiver == null)
            {
                return "nothing";
            }

            string unit = receiver.GetActor() != null ? NameOf(receiver.GetActor()) : "no unit";
            return receiver is TacticalItem item ? $"{item.ItemDef?.name} of {unit}" : $"{receiver.GetType().Name} {unit}";
        }

        /// <summary>The body part def a drawn mesh belongs to, from the mesh hit boxes, else from the items' visual roots.</summary>
        private static string PartOf(TacticalActor actor, Renderer renderer)
        {
            if (Hitboxes.TryGetValue(actor, out Hitbox hitbox))
            {
                Piece piece = hitbox.Pieces.FirstOrDefault(p => p.Renderer == renderer);

                if (piece != null)
                {
                    return piece.Item?.ItemDef?.name;
                }
            }

            TacticalItem owner = actor.BodyState?.GetAllBodyparts()
                .Where(a => a?.OwnerItem?.VisualRoot != null)
                .Select(a => a.OwnerItem)
                .Concat(actor.Equipments?.Equipments?.Cast<TacticalItem>() ?? Enumerable.Empty<TacticalItem>())
                .FirstOrDefault(i => i?.VisualRoot != null && renderer.transform.IsChildOf(i.VisualRoot.transform));
            return owner?.ItemDef?.name ?? "no part";
        }

        private static void Mark()
        {
            Camera camera = Camera.main;
            bool aiming = Time.realtimeSinceStartup - _aimTime < 1f;

            if (!aiming && camera == null)
            {
                return;
            }

            Ray ray = aiming ? _aimRay : camera.ScreenPointToRay(Input.mousePosition);
            _marks++;
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string shot = $"mark_{stamp}_{_marks:00}.png";

            int mask = PhoenixPoint.Common.Utils.UnityLayers.Characters | PhoenixPoint.Common.Utils.UnityLayers.BlockingAll.value;
            IEnumerable<string> met = Physics.RaycastAll(ray, 120f, mask)
                .Where(h => h.collider != null && (aiming ? h.collider.GetComponentInParent<TacticalActor>() != _aimShooter : true))
                .OrderBy(h => h.distance)
                .Take(4)
                .Select(h =>
                {
                    TacticalActorBase owner = h.collider.GetComponentInParent<TacticalActorBase>();
                    return $"{h.distance:0.0} m {(owner != null ? NameOf(owner) : "scenery")} {DescribeCollider(h.collider)}" +
                        $" layer {LayerMask.LayerToName(h.collider.gameObject.layer)} ({h.collider.gameObject.layer}){(h.collider.isTrigger ? " trigger" : "")}" +
                        CutoutShots.Describe(h.collider, h) + PropColliderOverlay.WhyNotDrawn(h.collider);
                });

            List<string> drawn = new List<string>();
            TacticalLevelController level = Base.Core.GameUtl.CurrentLevel()?.GetComponent<TacticalLevelController>();

            if (level?.Map != null)
            {
                foreach (TacticalActor actor in level.Map.GetActors<TacticalActor>(null))
                {
                    if (actor == null || !actor.IsAlive || actor == _aimShooter && aiming || DistanceFromRay(ray, actor.Pos + Vector3.up) > 4f)
                    {
                        continue;
                    }

                    foreach (Renderer r in actor.GetComponentsInChildren<Renderer>(false))
                    {
                        if (r == null || !r.enabled || r.GetComponent<Marker>() != null || !(r is SkinnedMeshRenderer || r is MeshRenderer)
                            || !r.bounds.IntersectRay(ray, out float d))
                        {
                            continue;
                        }

                        drawn.Add($"{d:0.0} m {NameOf(actor)} {r.name} ({PartOf(actor, r)}{(IsCosmetic(r) ? ", cape or coat: no box" : "")})");
                    }
                }
            }

            string line = $"[HitboxMark] #{_marks} {DateTime.Now:yyyy-MM-dd HH:mm:ss} {shot}: " +
                $"{(aiming ? "free aim, the game picks " + DescribeReceiver(_aimPicked) : "not in free aim, mouse ray")}; " +
                $"mesh hit boxes {(_onThisMission ? "on" : "off (idle freeze off)")}; " +
                $"ray meets: {string.Join(" | ", met)}; " +
                $"drawn meshes whose bounds the ray crosses: {string.Join(" | ", drawn.OrderBy(x => x).Take(8))}";

            try
            {
                System.IO.Directory.CreateDirectory(MarksFolder);
                // ScreenCapture lives in UnityEngine.ScreenCaptureModule, which the mod doesn't reference; the game loads it.
                Type capture = Type.GetType("UnityEngine.ScreenCapture, UnityEngine.ScreenCaptureModule");
                System.Reflection.MethodInfo take = capture?.GetMethod("CaptureScreenshot", new[] { typeof(string) });

                if (take != null)
                {
                    take.Invoke(null, new object[] { System.IO.Path.Combine(MarksFolder, shot) });
                }
                else
                {
                    line += " (no screenshot: ScreenCapture not found)";
                }

                System.IO.File.AppendAllText(MarksFile, line + Environment.NewLine);
            }
            catch (Exception e)
            {
                line += $" (can't save the mark: {e.Message})";
            }

            TFTVLogger.Always(line);
        }

        private static bool _showBoxes;
        private static Material _boxMaterial;

        private static void ToggleBoxes()
        {
            _showBoxes = !_showBoxes;

            foreach (Hitbox hitbox in Hitboxes.Values)
            {
                if (_showBoxes)
                {
                    ShowBoxes(hitbox);
                }
                else
                {
                    HideBoxes(hitbox);
                }
            }

            TFTVLogger.Always($"[MeshHitbox] magenta boxes {(_showBoxes ? "shown" : "hidden")} ({Hitboxes.Count} units)");
        }

        private static void ShowBoxesIfOn(TacticalActor actor)
        {
            if (_showBoxes && Hitboxes.TryGetValue(actor, out Hitbox hitbox))
            {
                ShowBoxes(hitbox);
            }
        }

        private static void ShowBoxes(Hitbox hitbox)
        {
            if (_boxMaterial == null)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored");

                if (shader == null)
                {
                    TFTVLogger.Always("[MeshHitbox] can't draw the mesh hit boxes: no Hidden/Internal-Colored shader");
                    return;
                }

                _boxMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, color = new Color(1f, 0f, 1f, 0.35f) };
                _boxMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                _boxMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                _boxMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                _boxMaterial.SetInt("_ZWrite", 0);
                _boxMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
                _boxMaterial.renderQueue = 4000;
            }

            foreach (Piece piece in hitbox.Pieces.Where(p => p.Collider != null && p.Mesh != null))
            {
                GameObject go = piece.Collider.gameObject;
                MeshFilter filter = go.GetComponent<MeshFilter>() ?? go.AddComponent<MeshFilter>();
                filter.sharedMesh = piece.Mesh;
                MeshRenderer renderer = go.GetComponent<MeshRenderer>() ?? go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = _boxMaterial;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.enabled = piece.Collider.enabled;
            }
        }

        private static void HideBoxes(Hitbox hitbox)
        {
            foreach (Piece piece in hitbox.Pieces.Where(p => p.Collider != null))
            {
                MeshRenderer renderer = piece.Collider.GetComponent<MeshRenderer>();

                if (renderer != null)
                {
                    UnityEngine.Object.Destroy(renderer);
                }

                MeshFilter filter = piece.Collider.GetComponent<MeshFilter>();

                if (filter != null)
                {
                    UnityEngine.Object.Destroy(filter);
                }
            }
        }

        /// <summary>A drawn box shows only while its collider is on (a box switched off stays where it was).</summary>
        private static void SyncShownBoxes()
        {
            foreach (Hitbox hitbox in Hitboxes.Values)
            {
                foreach (Piece piece in hitbox.Pieces)
                {
                    if (piece.Collider == null)
                    {
                        continue;
                    }

                    MeshRenderer renderer = piece.Collider.GetComponent<MeshRenderer>();

                    if (renderer != null && renderer.enabled != piece.Collider.enabled)
                    {
                        renderer.enabled = piece.Collider.enabled;
                    }
                }
            }
        }
    }
}
