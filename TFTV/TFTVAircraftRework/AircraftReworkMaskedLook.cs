using HarmonyLib;
using PhoenixPoint.Common.UI;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.View.DataObjects;
using PhoenixPoint.Geoscape.View.ViewControllers.VehicleRoster;
using PhoenixPoint.Geoscape.View.ViewModules;
using PhoenixPoint.Geoscape.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;
using static TFTV.TFTVAircraftReworkMain;

namespace TFTV
{
    /// <summary>
    /// Aircraft Rework: there is no Masked Manticore to build, so its art goes to a Manticore fitted with the Bioflux
    /// Assimilator. The screens that show an aircraft's picture read it from vehicle.VehicleDef.ViewElement; those reads
    /// are rewritten to ask ViewElementOf(vehicle), which hands such a Manticore a copy of its own view element with the
    /// Masked Manticore's pictures (name and description stay the Manticore's). Everything else about the aircraft,
    /// including its def, is untouched, so the look follows the module as it is fitted and removed.
    /// </summary>
    internal static class AircraftReworkMaskedLook
    {
        private static readonly MethodInfo GetVehicleDef = AccessTools.PropertyGetter(typeof(GeoVehicle), nameof(GeoVehicle.VehicleDef));
        private static readonly FieldInfo ViewElementField = AccessTools.Field(typeof(GeoVehicleDef), nameof(GeoVehicleDef.ViewElement));
        private static readonly MethodInfo ViewElementOfMethod = AccessTools.Method(typeof(AircraftReworkMaskedLook), nameof(ViewElementOf));

        private static ViewElementDef _maskedLook;

        private static bool IsPlainManticore(GeoVehicleDef def)
        {
            return def != null && !def.IsMasked && def.name != null && def.name.StartsWith("PP_Manticore_Def");
        }

        private static bool HasBiofluxAssimilator(GeoVehicle vehicle)
        {
            return _blimpSpeedModule != null && vehicle.Modules != null && vehicle.Modules.Any(m => m != null && m.ModuleDef == _blimpSpeedModule);
        }

        internal static ViewElementDef ViewElementOf(GeoVehicle vehicle)
        {
            GeoVehicleDef def = vehicle.VehicleDef;
            ViewElementDef own = def.ViewElement;

            try
            {
                if (!AircraftReworkOn || !IsPlainManticore(def) || !HasBiofluxAssimilator(vehicle))
                {
                    return own;
                }

                return MaskedLook(own) ?? own;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return own;
            }
        }

        /// <summary>The Manticore's view element with the Masked Manticore's pictures; made once.</summary>
        private static ViewElementDef MaskedLook(ViewElementDef manticoreView)
        {
            if (_maskedLook != null)
            {
                return _maskedLook;
            }

            ViewElementDef masked = maskedManticore?.ViewElement;

            if (masked == null || manticoreView == null)
            {
                return null;
            }

            ViewElementDef look = ScriptableObject.CreateInstance<ViewElementDef>();
            PRMBetterClasses.Helper.CopyFieldsByReflection(manticoreView, look);
            look.name = "TFTV_Manticore_BiofluxLook_ViewElementDef";
            look.hideFlags = HideFlags.DontUnloadUnusedAsset;

            look.SmallIcon = masked.SmallIcon ?? look.SmallIcon;
            look.LargeIcon = masked.LargeIcon ?? look.LargeIcon;
            look.DeselectIcon = masked.DeselectIcon ?? look.DeselectIcon;
            look.InventoryIcon = masked.InventoryIcon ?? look.InventoryIcon;
            look.RosterIcon = masked.RosterIcon ?? look.RosterIcon;

            TFTVLogger.Always($"[MaskedLook] Manticores with the Bioflux Assimilator use the pictures of {masked.name}");
            _maskedLook = look;
            return look;
        }

        /// <summary>The 3D model data: the Masked Manticore's for a Manticore with the Bioflux Assimilator.</summary>
        internal static GeoVehicleWorldVisualDef WorldVisualsOf(GeoVehicle vehicle)
        {
            GeoVehicleDef def = vehicle.VehicleDef;
            GeoVehicleWorldVisualDef own = def.WorldVisuals;

            try
            {
                if (!AircraftReworkOn || !IsPlainManticore(def) || !HasBiofluxAssimilator(vehicle))
                {
                    return own;
                }

                return maskedManticore?.WorldVisuals ?? own;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return own;
            }
        }

        private static readonly MethodInfo GetWorldVisuals = AccessTools.PropertyGetter(typeof(GeoVehicle), nameof(GeoVehicle.WorldVisuals));
        private static readonly MethodInfo WorldVisualsOfMethod = AccessTools.Method(typeof(AircraftReworkMaskedLook), nameof(WorldVisualsOf));

        /// <summary>
        /// GeoVehicle.WorldVisuals is a one-line getter the runtime inlines, so its readers are rewritten instead: the
        /// air force tab's display data (the 3D model there) and the aircraft equipment view.
        /// </summary>
        [HarmonyPatch]
        internal static class AircraftModel_Patch
        {
            private static bool Prepare() => AircraftReworkOn;

            private static IEnumerable<MethodBase> TargetMethods()
            {
                ConstructorInfo displayData = AccessTools.Constructor(AccessTools.TypeByName("PhoenixPoint.Geoscape.View.DataObjects.VehicleDisplayData"), new[] { typeof(GeoVehicle) });

                if (displayData != null)
                {
                    yield return displayData;
                }

                Type equipmentVisual = AccessTools.TypeByName("PhoenixPoint.Geoscape.View.ViewControllers.AircraftEquipment.AircraftEquipmentViewController+AircraftCommonEquipmentVisualData");

                if (equipmentVisual != null)
                {
                    foreach (ConstructorInfo constructor in AccessTools.GetDeclaredConstructors(equipmentVisual).Where(c => !c.IsStatic))
                    {
                        yield return constructor;
                    }
                }
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                foreach (CodeInstruction code in instructions)
                {
                    if ((code.opcode == OpCodes.Callvirt || code.opcode == OpCodes.Call) && code.operand as MethodInfo == GetWorldVisuals)
                    {
                        code.opcode = OpCodes.Call;
                        code.operand = WorldVisualsOfMethod;
                    }

                    yield return code;
                }
            }
        }

        /// <summary>
        /// The air force tab builds each aircraft's display data when it opens. After an equipment change there, the
        /// selected aircraft's data, roster picture, header icon and 3D model are brought up to date, so the look
        /// changes as soon as the Bioflux Assimilator goes in or comes out.
        /// </summary>
        [HarmonyPatch(typeof(UIStateVehicleRoster), "UpdateVehicleEquipments")]
        internal static class UIStateVehicleRoster_UpdateVehicleEquipments_Patch
        {
            private static bool Prepare() => AircraftReworkOn;

            private static readonly MethodInfo CycleModuleGetter = AccessTools.PropertyGetter(typeof(UIStateVehicleRoster), "_vehicleCycleModule");
            private static readonly MethodInfo RosterModuleGetter = AccessTools.PropertyGetter(typeof(UIStateVehicleRoster), "_geoVehicleRoster");
            private static readonly MethodInfo SetViewElement = AccessTools.PropertySetter(typeof(VehicleDisplayData), nameof(VehicleDisplayData.ViewElementDef));
            private static readonly MethodInfo SetWorldVisuals = AccessTools.PropertySetter(typeof(VehicleDisplayData), nameof(VehicleDisplayData.WorldVisualDef));
            private static readonly MethodInfo SetSmallImage = AccessTools.PropertySetter(typeof(VehicleDisplayData), nameof(VehicleDisplayData.SmallImage));
            private static readonly MethodInfo DisplayVehicle = AccessTools.Method(typeof(UIModuleVehicleCycle), "DisplayVehicle");
            private static readonly MethodInfo RefreshVehicleInfo = AccessTools.Method(typeof(UIModuleVehicleCycle), "RefreshVehicleInfo");

            private static void Postfix(UIStateVehicleRoster __instance)
            {
                try
                {
                    UIModuleVehicleCycle cycle = CycleModuleGetter?.Invoke(__instance, null) as UIModuleVehicleCycle;
                    VehicleDisplayData data = cycle?.CurrentVehicle;
                    GeoVehicle vehicle = data?.GetBaseObject<GeoVehicle>();

                    if (vehicle == null)
                    {
                        return;
                    }

                    ViewElementDef view = ViewElementOf(vehicle);
                    GeoVehicleWorldVisualDef world = WorldVisualsOf(vehicle);

                    if (view == data.ViewElementDef && world == data.WorldVisualDef)
                    {
                        return;
                    }

                    SetViewElement?.Invoke(data, new object[] { view });
                    SetWorldVisuals?.Invoke(data, new object[] { world });
                    SetSmallImage?.Invoke(data, new object[] { vehicle.SmallImage });

                    if (RosterModuleGetter?.Invoke(__instance, null) is UIModuleVehicleRoster roster && roster.Slots != null)
                    {
                        foreach (GeoVehicleRosterSlot slot in roster.Slots.Where(s => s != null && s.Vehicle == data && s.VehicleImage != null))
                        {
                            slot.VehicleImage.overrideSprite = view.RosterIcon;
                        }
                    }

                    DisplayVehicle?.Invoke(cycle, null);
                    RefreshVehicleInfo?.Invoke(cycle, null);

                    TFTVLogger.Always($"[MaskedLook] {vehicle.Name}: look updated after an equipment change ({(view == vehicle.VehicleDef.ViewElement ? "Manticore" : "Masked Manticore")})");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>vehicle.VehicleDef.ViewElement becomes ViewElementOf(vehicle) in the screens that show aircraft.</summary>
        [HarmonyPatch]
        internal static class AircraftPictures_Patch
        {
            private static bool Prepare() => AircraftReworkOn;

            private static IEnumerable<MethodBase> TargetMethods()
            {
                string[][] targets =
                {
                    new[] { "PhoenixPoint.Geoscape.Entities.GeoVehicle", "get_Image" },
                    new[] { "PhoenixPoint.Geoscape.Entities.GeoVehicle", "get_SmallImage" },
                    new[] { "PhoenixPoint.Geoscape.Entities.GeoVehicle", "GetAircraftInfo" },
                    new[] { "PhoenixPoint.Geoscape.View.ViewModules.UIModuleFactionAgendaTracker", "OnVehicleAction" },
                    new[] { "PhoenixPoint.Geoscape.View.ViewModules.UIModuleVehicleSelection", "SetVehicleInfo" },
                    new[] { "PhoenixPoint.Geoscape.View.ViewControllers.VehicleSelectionAircraftElementController", "SetItem" },
                    new[] { "PhoenixPoint.Geoscape.View.ViewControllers.Roster.GeoRosterItem", "UpdateLocations" },
                    new[] { "PhoenixPoint.Geoscape.View.ViewControllers.PhoenixBase.FacilityRosterSlot", "UpdateLocation" },
                    new[] { "PhoenixPoint.Common.View.ViewModules.UIModuleActorCycle", "UpdateLocations" },
                };

                foreach (string[] target in targets)
                {
                    MethodBase method = AccessTools.Method(AccessTools.TypeByName(target[0]), target[1]);

                    if (method != null)
                    {
                        yield return method;
                    }
                    else
                    {
                        TFTVLogger.Always($"[MaskedLook] {target[0]}.{target[1]} not found");
                    }
                }

                ConstructorInfo displayData = AccessTools.Constructor(AccessTools.TypeByName("PhoenixPoint.Geoscape.View.DataObjects.VehicleDisplayData"), new[] { typeof(GeoVehicle) });

                if (displayData != null)
                {
                    yield return displayData;
                }
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                List<CodeInstruction> codes = instructions.ToList();
                int replaced = 0;

                for (int i = 0; i < codes.Count - 1; i++)
                {
                    if ((codes[i].opcode == OpCodes.Callvirt || codes[i].opcode == OpCodes.Call) && codes[i].operand as MethodInfo == GetVehicleDef
                        && codes[i + 1].opcode == OpCodes.Ldfld && codes[i + 1].operand as FieldInfo == ViewElementField)
                    {
                        codes[i].opcode = OpCodes.Call;
                        codes[i].operand = ViewElementOfMethod;
                        codes[i + 1].opcode = OpCodes.Nop;
                        codes[i + 1].operand = null;
                        replaced++;
                    }
                }

                if (replaced == 0)
                {
                    TFTVLogger.Always($"[MaskedLook] no aircraft picture read found in {original.DeclaringType?.Name}.{original.Name}");
                }

                return codes;
            }
        }
    }
}
