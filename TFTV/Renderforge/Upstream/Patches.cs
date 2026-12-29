// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace, two of the patches. Imported by script; don't edit here.
using System;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using UnityEngine;

namespace TFTV.Renderforge
{
    [HarmonyPatch(typeof(OptionsManager), "InitVideoOptions")]
    internal static class OptionsManager_InitVideoOptions_Patch
    {
        static void Postfix() => RenderforgeMod.ApplyFrameRate();
    }

    [HarmonyPatch(typeof(Sprite), nameof(Sprite.Create), typeof(Texture2D), typeof(Rect), typeof(Vector2), typeof(float), typeof(uint), typeof(SpriteMeshType), typeof(Vector4), typeof(bool))]
    internal static class Sprite_Create_Patch
    {
        static void Postfix(Texture2D __0)
        {
            try
            {
                if (MipBias.UiPin && __0 != null && __0.mipmapCount > 1)
                    MipBias.PinUi(__0);   // capture original bias before first write and pin as UI
            }
            catch (Exception) { }
        }
    }
}
