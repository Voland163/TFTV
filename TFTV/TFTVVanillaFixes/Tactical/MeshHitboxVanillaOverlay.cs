using PhoenixPoint.Tactical.Entities;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Ctrl+Shift+F4 (user, 2026-12-18): the units' vanilla hit colliders drawn in yellow, to set beside the magenta mesh
    /// hit boxes (Ctrl+Shift+F11). Every collider on the Characters layer under a unit, except TFTV's own boxes. The
    /// drawing follows each collider's current shape every frame, so a vanilla collider shrunk to nothing while a mesh hit
    /// box stands in for it disappears, and comes back with Ctrl+Shift+F6 (mesh hit boxes off). Units that enter play
    /// after the key was pressed are drawn at the next press.
    /// </summary>
    internal static partial class MeshHitboxesTacticalVanillaFixes
    {
        private enum OverlayMode { Off, Depth, OnTop }

        private const string VanillaOverlayName = "TFTV_VanillaHitOverlay";
        private static OverlayMode _vanillaMode;
        private static readonly List<KeyValuePair<Collider, MeshRenderer>> VanillaShown = new List<KeyValuePair<Collider, MeshRenderer>>();
        private static Material _vanillaDepth;
        private static Material _vanillaOnTop;

        internal static bool VanillaOverlayOn => _vanillaMode != OverlayMode.Off;

        private static void ToggleVanillaOverlay()
        {
            _vanillaMode = (OverlayMode)(((int)_vanillaMode + 1) % 3);

            if (_vanillaMode == OverlayMode.Off)
            {
                HideVanillaOverlay();
                TFTVLogger.Always("[MeshHitbox] yellow vanilla hit colliders hidden");
                return;
            }

            if (_vanillaDepth == null || _vanillaOnTop == null)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored");

                if (shader == null)
                {
                    TFTVLogger.Always("[MeshHitbox] can't draw the vanilla hit colliders: no Hidden/Internal-Colored shader");
                    _vanillaMode = OverlayMode.Off;
                    return;
                }

                _vanillaDepth = PropColliderOverlay.MakeMaterial(shader, new Color(1f, 0.9f, 0f, 0.35f), UnityEngine.Rendering.CompareFunction.LessEqual);
                _vanillaOnTop = PropColliderOverlay.MakeMaterial(shader, new Color(1f, 0.9f, 0f, 0.25f), UnityEngine.Rendering.CompareFunction.Always);
            }

            if (_vanillaMode == OverlayMode.Depth)
            {
                BuildVanillaOverlay();
            }
            else
            {
                foreach (KeyValuePair<Collider, MeshRenderer> entry in VanillaShown.Where(e => e.Value != null))
                {
                    entry.Value.sharedMaterial = _vanillaOnTop;
                }

                TFTVLogger.Always($"[MeshHitbox] {VanillaShown.Count} vanilla hit colliders drawn on top of everything (Ctrl+Shift+F4 again to hide)");
            }
        }

        private static void BuildVanillaOverlay()
        {
            HideVanillaOverlay();
            PropColliderOverlay.LoadMeshes();
            int units = 0, shrunk = 0, off = 0;

            foreach (TacticalActor actor in Object.FindObjectsOfType<TacticalActor>())
            {
                if (actor == null || !actor.IsAlive)
                {
                    continue;
                }

                units++;

                foreach (Collider collider in actor.GetComponentsInChildren<Collider>(true))
                {
                    if (collider == null || collider.isTrigger || ((1 << collider.gameObject.layer) & CharactersLayer) == 0
                        || collider.GetComponent<Marker>() != null)
                    {
                        continue;
                    }

                    GameObject overlay = new GameObject(VanillaOverlayName) { layer = 0 };
                    overlay.transform.SetParent(collider.transform, false);
                    overlay.AddComponent<MeshFilter>();
                    MeshRenderer renderer = overlay.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial = _vanillaDepth;
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                    VanillaShown.Add(new KeyValuePair<Collider, MeshRenderer>(collider, renderer));
                    shrunk += Shrunk.ContainsKey(collider) ? 1 : 0;
                    off += collider.enabled && collider.gameObject.activeInHierarchy ? 0 : 1;
                }
            }

            SyncVanillaOverlay();
            TFTVLogger.Always($"[MeshHitbox] {VanillaShown.Count} vanilla hit colliders of {units} units drawn in yellow, depth-tested; " +
                $"{shrunk} shrunk while a mesh hit box stands in (Ctrl+Shift+F6 brings them back), {off} switched off by the game. " +
                "Ctrl+Shift+F4 again: on top of everything");
        }

        /// <summary>Each drawing takes its collider's current shape, and shows only while the collider is on and not shrunk.</summary>
        private static void SyncVanillaOverlay()
        {
            foreach (KeyValuePair<Collider, MeshRenderer> entry in VanillaShown)
            {
                if (entry.Key == null || entry.Value == null)
                {
                    continue;
                }

                bool show = entry.Key.enabled && FitVanillaOverlay(entry.Key, entry.Value.transform, entry.Value.GetComponent<MeshFilter>());

                if (entry.Value.enabled != show)
                {
                    entry.Value.enabled = show;
                }
            }
        }

        private static bool FitVanillaOverlay(Collider collider, Transform t, MeshFilter filter)
        {
            if (filter == null)
            {
                return false;
            }

            switch (collider)
            {
                case BoxCollider box:
                    filter.sharedMesh = PropColliderOverlay.Cube;
                    t.localPosition = box.center;
                    t.localRotation = Quaternion.identity;
                    t.localScale = box.size;
                    return box.size.x > 0.01f;
                case SphereCollider sphere:
                    filter.sharedMesh = PropColliderOverlay.Sphere;
                    t.localPosition = sphere.center;
                    t.localRotation = Quaternion.identity;
                    t.localScale = Vector3.one * sphere.radius * 2f;
                    return sphere.radius > 0.01f;
                case CapsuleCollider capsule:
                    // Unity's capsule mesh is 2 m tall and 1 m wide along Y.
                    filter.sharedMesh = PropColliderOverlay.Capsule;
                    t.localPosition = capsule.center;
                    t.localRotation = capsule.direction == 0 ? Quaternion.Euler(0f, 0f, 90f) : capsule.direction == 2 ? Quaternion.Euler(90f, 0f, 0f) : Quaternion.identity;
                    float width = capsule.radius * 2f;
                    t.localScale = new Vector3(width, Mathf.Max(capsule.height, width) / 2f, width);
                    return capsule.radius > 0.01f;
                case MeshCollider mesh:
                    if (mesh.sharedMesh == null)
                    {
                        return false;
                    }

                    filter.sharedMesh = mesh.convex ? PropColliderOverlay.Hull(mesh.sharedMesh) : mesh.sharedMesh;
                    t.localPosition = Vector3.zero;
                    t.localRotation = Quaternion.identity;
                    t.localScale = Vector3.one;
                    return filter.sharedMesh != null;
                default:
                    return false;
            }
        }

        private static void HideVanillaOverlay()
        {
            foreach (KeyValuePair<Collider, MeshRenderer> entry in VanillaShown)
            {
                if (entry.Value != null)
                {
                    Object.Destroy(entry.Value.gameObject);
                }
            }

            VanillaShown.Clear();
        }
    }
}
