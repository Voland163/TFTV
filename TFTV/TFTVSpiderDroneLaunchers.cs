using HarmonyLib;
using PhoenixPoint.Common.Entities.Items;
using PhoenixPoint.Common.Levels.ActorDeployment;
using PhoenixPoint.Common.Levels.Missions;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.ActorsInstance;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels.Missions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace TFTV
{
    /// <summary>
    /// No more than two units that aren't the player's bring a spider drone launcher to a mission, reinforcements included:
    /// every Synedrion infiltrator has one, and five of them put eight drones on the map in a turn (user, 2026-12-26). The
    /// others come without the launcher and its magazines; those of level 6 and 7, who have it from TFTV, with the pistol or
    /// the grenade it took the place of.
    /// </summary>
    internal static class TFTVSpiderDroneLaunchers
    {
        private const int MostPerMission = 2;

        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;

        /// <summary>Launchers handed out this mission. Kept in the save.</summary>
        internal static int HandedOut;

        /// <summary>What the launcher took the place of, by template.</summary>
        private static readonly Dictionary<string, ItemDef> Replaced = new Dictionary<string, ItemDef>();

        private static readonly MethodInfo FromItemDefs = AccessTools.Method(typeof(TacCharacterData), "FromItemDefs");

        internal static void TookThePlaceOf(string template, ItemDef item) => Replaced[template] = item;

        [HarmonyPatch(typeof(TacParticipantSpawn), "DoSpawnActor")]
        internal static class TacParticipantSpawn_DoSpawnActor_DroneLaunchers_Patch
        {
            public static void Prefix(TacParticipantSpawn __instance, ActorDeployData deploymentData)
            {
                try
                {
                    if (__instance.ParticipantKind != TacMissionParticipant.Player)
                    {
                        Limit(__instance, deploymentData);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private static void Limit(TacParticipantSpawn spawn, ActorDeployData deploymentData)
        {
            WeaponDef launcher = DefCache.GetDef<WeaponDef>("SY_SpiderDroneLauncher_WeaponDef");

            if (!(deploymentData?.InstanceData is TacActorInstanceData data) || data.EquipmentItems == null
                || !data.EquipmentItems.Any(i => i?.ItemDef == launcher))
            {
                return;
            }

            string template = deploymentData.InstanceDef?.name ?? "?";

            // A save from before they were counted.
            int carried = spawn.TacMission.TacticalLevel.Map.GetActors<TacticalActor>()
                .Count(a => a.IsAlive && a.TacticalFaction != null && !a.IsControlledByPlayer && a.Equipments?.GetWeapons().Any(w => w?.WeaponDef == launcher) == true);
            HandedOut = Math.Max(HandedOut, carried);

            if (HandedOut < MostPerMission)
            {
                HandedOut++;
                TFTVLogger.Always($"[DroneLaunchers] {template} brings spider drone launcher {HandedOut} of {MostPerMission}");
                return;
            }

            bool Drones(ItemData item) => item?.ItemDef != null
                && (item.ItemDef == launcher || (launcher.CompatibleAmmunition?.Any(a => a == item.ItemDef) ?? false));

            // New lists: the old ones may be shared with whatever else is made from this data.
            data.EquipmentItems = data.EquipmentItems.Where(i => !Drones(i)).ToList();
            data.InventoryItems = data.InventoryItems?.Where(i => !Drones(i)).ToList();

            if (Replaced.TryGetValue(template, out ItemDef back) && back != null
                && FromItemDefs.Invoke(FromItemDefs.IsStatic ? null : new TacCharacterData(), new object[] { new[] { back } }) is List<ItemData> given)
            {
                data.EquipmentItems.AddRange(given);
            }

            TFTVLogger.Always($"[DroneLaunchers] {template} comes without one, {MostPerMission} are out already; it has " +
                string.Join(", ", data.EquipmentItems.Where(i => i?.ItemDef != null).Select(i => i.ItemDef.name)));
        }
    }
}
