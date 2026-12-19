using Base.Core;
using Base.Defs;
using Base.UI;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.PhoenixBases.FacilityComponents;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using PhoenixPoint.Geoscape.View;
using PhoenixPoint.Geoscape.View.ViewModules;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using Image = UnityEngine.UI.Image;
using Text = UnityEngine.UI.Text;

namespace TFTV.TFTVUI.Geoscape
{

    internal class TopInfoBar
    {
        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;
        private static readonly GameTagDef mutationTag = GameUtl.GameComponent<SharedData>().SharedGameTags.AnuMutationTag;
        private static readonly DefRepository Repo = TFTVMain.Repo;
        private static readonly SharedData Shared = TFTVMain.Shared;


        internal static Color red = new Color32(192, 32, 32, 255);
        internal static Color purple = new Color32(149, 23, 151, 255);
        internal static Color blue = new Color32(62, 12, 224, 255);
        internal static Color green = new Color32(12, 224, 30, 255);
        internal static Color anu = new Color(0.9490196f, 0.0f, 1.0f, 1.0f);
        internal static Color nj = new Color(0.156862751f, 0.6156863f, 1.0f, 1.0f);
        internal static Color syn = new Color(0.160784319f, 0.8862745f, 0.145098045f, 1.0f);


        /// <summary>
        /// Keeps the three exotic material counters on screen once Exotic Materials is researched,
        /// even while the player holds none.
        ///
        /// Vanilla shows each of them only while the wallet holds some or something is producing it:
        ///
        ///   bool value2 = wallet[ResourceType.LivingCrystals].RoundedValue > 0 || totalOutput...Value > 0f;
        ///   SetActive(LivingCrystalsController.transform.parent.gameObject, value2);
        ///
        /// so a counter that has been earned appears and disappears as the balance passes zero,
        /// and a player who has just finished the research sees nothing at all. Once the research is
        /// done these are permanent parts of the economy and should read zero rather than vanish.
        ///
        /// Goes through the module's own SetActive rather than setting the GameObject directly,
        /// because that is what re-enables the layout group and lets the bar close the gap.
        /// </summary>
        [HarmonyPatch(typeof(UIModuleInfoBar), "UpdateResourceInfo")]
        public static class UIModuleInfoBar_UpdateResourceInfo_ExoticMaterials_Patch
        {
            private const string ExoticMaterialsResearchId = "ExoticMaterialsResearch";

            private static readonly System.Reflection.MethodInfo SetActiveMethod =
                AccessTools.Method(typeof(UIModuleInfoBar), "SetActive", new Type[] { typeof(GameObject), typeof(bool) });

            public static void Postfix(UIModuleInfoBar __instance, GeoFaction faction)
            {
                try
                {
                    if (__instance == null || SetActiveMethod == null) return;
                    if (!(faction is GeoPhoenixFaction phoenix)) return;
                    if (phoenix.Research == null || !phoenix.Research.HasCompleted(ExoticMaterialsResearchId)) return;

                    Show(__instance, __instance.LivingCrystalsController);
                    Show(__instance, __instance.OrichalcumController);
                    Show(__instance, __instance.ProteanMutaneController);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private static void Show(UIModuleInfoBar infoBar, UIAnimatedResourceController controller)
            {
                GameObject row = controller != null && controller.transform.parent != null
                    ? controller.transform.parent.gameObject
                    : null;

                if (row != null)
                {
                    SetActiveMethod.Invoke(infoBar, new object[] { row, true });
                }
            }
        }

        [HarmonyPatch(typeof(UIAnimatedResourceController), "DisplayValue")] //VERIFIED
        public static class UIAnimatedResourceController_DisplayValue_patch
        {
            public static bool Prefix(UIAnimatedResourceController __instance, ref Text ____text)
            {
                try
                {
                    //  TFTVLogger.Always($"Looking at {__instance.name}. Parent transform? {__instance.transform?.parent?.name}");

                    if (__instance.transform.parent.name.Equals("MutagenRes") || __instance.transform.parent.name.Equals("FoodRes"))
                    {
                        return true;
                    }


                    if (____text == null)
                    {
                        ____text = __instance.GetComponent<Text>();
                    }

                    char c = ((__instance.Income >= 0) ? '+' : '-');

                    if (__instance.Income == 0)
                    {
                        ____text.text = $"{__instance.DisplayedValue.ToString()}";
                    }
                    else
                    {
                        ____text.text = $"{__instance.DisplayedValue.ToString()} [{c}{Math.Abs(__instance.Income)}]";
                    }

                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }


        [HarmonyPatch(typeof(UIModuleInfoBar), "UpdateContainedAliensData")] //VERIFIED
        public static class UIModuleInfoBar_UpdateContainedAliensData_patch
        {
            public static void Postfix(UIModuleInfoBar __instance, GeoscapeViewContext ____context, LayoutGroup ____layoutGroup)
            {
                try
                {
                    if (____context.ViewerFaction is GeoPhoenixFaction geoPhoenixFaction)
                    {
                        if (!__instance.AliensContainedLabel.transform.parent.gameObject.activeSelf)
                        {
                            if (geoPhoenixFaction.Bases.Any(b => b.Layout.Facilities.Any(f => !f.IsUnderConstruction
                            && !f.IsPowered && f.GetComponent<PrisonFacilityComponent>() != null)))
                            {
                                __instance.AliensContainedLabel.transform.parent.gameObject.SetActive(true);
                                ____layoutGroup.enabled = true;

                            }
                        }
                    }

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }


        //Patch to ensure that patch above is only run once
        [HarmonyPatch(typeof(PhoenixGame), "RunGameLevel")] //VERIFIED
        public static class PhoenixGame_RunGameLevel_Patch
        {
            public static void Prefix()
            {
                moduleInfoBarAdjustmentsExecuted = false;
            }
        }

        //Second patch to update Geoscape UI
        [HarmonyPatch(typeof(UIModuleInfoBar), "UpdatePopulation")] //VERIFIED
        public static class TFTV_ODI_meter_patch
        {
            public static void Postfix(UIModuleInfoBar __instance, GeoscapeViewContext ____context, LayoutGroup ____layoutGroup)
            {

                try
                {
                    //  TFTVLogger.Always("Running UpdatePopulation");

                    GeoLevelController controller = ____context.Level;

                    List<GeoAlienBase> listOfAlienBases = controller.AlienFaction.Bases.ToList();

                    int nests = 0;
                    int lairs = 0;
                    int citadels = 0;


                    foreach (GeoAlienBase alienBase in listOfAlienBases)
                    {
                        if (alienBase.AlienBaseTypeDef.Equals(DefCache.GetDef<GeoAlienBaseTypeDef>("Nest_GeoAlienBaseTypeDef")))
                        {
                            nests++;
                        }
                        else if (alienBase.AlienBaseTypeDef.Equals(DefCache.GetDef<GeoAlienBaseTypeDef>("Lair_GeoAlienBaseTypeDef")))
                        {
                            lairs++;
                        }
                        else if (alienBase.AlienBaseTypeDef.Equals(DefCache.GetDef<GeoAlienBaseTypeDef>("Citadel_GeoAlienBaseTypeDef")))
                        {
                            citadels++;
                        }

                    }


                    int pEPerDay = nests + lairs * 2 + citadels * 3 + controller.EventSystem.GetVariable(TFTVInfestation.InfestedHavensVariable) * 2;
                    //max, not counting IH, is 3 + 6 + 9 = 18
                    //>=66%, evo high, so 12+
                    //<66% >33%, evo normal, 6+ 
                    //<33%, evo slow, else


                    Transform tInfoBar = __instance.PopulationBarRoot.transform.parent?.transform;
                    Transform populationBar = tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter");

                    //     TFTVLogger.Always("");


                    Transform anuInfo = populationBar.GetComponent<Transform>().Find("AnuPercentage");
                    anuInfo.gameObject.GetComponent<Text>().text = $"{____context.Level.AnuFaction.Diplomacy.GetDiplomacy(____context.Level.PhoenixFaction)}%";
                    //$"<color=#f200ff>{____context.Level.AnuFaction.Diplomacy.GetDiplomacy(____context.Level.PhoenixFaction)}%</color>";

                    Transform njInfo = populationBar.GetComponent<Transform>().Find("NjPercentage");
                    njInfo.gameObject.GetComponent<Text>().text = $"{____context.Level.NewJerichoFaction.Diplomacy.GetDiplomacy(____context.Level.PhoenixFaction)}%";//$"<color=#289eff>{____context.Level.NewJerichoFaction.Diplomacy.GetDiplomacy(____context.Level.PhoenixFaction)}%</color>";

                    Transform synInfo = populationBar.GetComponent<Transform>().Find("SynPercentage");
                    synInfo.gameObject.GetComponent<Text>().text = $"{____context.Level.SynedrionFaction.Diplomacy.GetDiplomacy(____context.Level.PhoenixFaction)}%";// $"<color=#28e225>{____context.Level.SynedrionFaction.Diplomacy.GetDiplomacy(____context.Level.PhoenixFaction)}%</color>";

                    Transform anuIcon = populationBar.GetComponent<Transform>().Find("AnuIcon");
                    Transform njIcon = populationBar.GetComponent<Transform>().Find("NJIcon");
                    Transform synIcon = populationBar.GetComponent<Transform>().Find("SynIcon");

                    //   TFTVLogger.Always(" 2");

                    Transform anuTooltip = populationBar.GetComponent<Transform>().Find("AnuIcon").GetComponent<Transform>().Find("AnuTooltip");
                    Transform njTooltip = populationBar.GetComponent<Transform>().Find("NJIcon").GetComponent<Transform>().Find("NJTooltip");
                    Transform synTooltip = populationBar.GetComponent<Transform>().Find("SynIcon").GetComponent<Transform>().Find("SynTooltip");


                    string anuToolTipText = $"<b>{TFTVCommonMethods.ConvertKeyToString("KEY_FACTION_NAME_ANU")}</b>";
                    string njToolTipText = $"<b>{TFTVCommonMethods.ConvertKeyToString("KEY_FACTION_NAME_NEW_JERICHO")}</b>";
                    string synToolTipText = $"<b>{TFTVCommonMethods.ConvertKeyToString("KEY_FACTION_NAME_SYNEDRION")}</b>";

                    if (controller.PhoenixFaction.GameTags.Contains(DefCache.GetDef<DiplomacyStateTagDef>("AN_Discovered_DiplomacyStateTagDef")))
                    {
                        anuInfo.gameObject.SetActive(true);
                        anuIcon.gameObject.SetActive(true);
                        anuTooltip.gameObject.SetActive(true);

                        anuTooltip.gameObject.GetComponent<UITooltipText>().TipText = anuToolTipText + "\n" + CreateTextForAnuTooltipText(controller);

                    }

                    if (controller.PhoenixFaction.GameTags.Contains(DefCache.GetDef<DiplomacyStateTagDef>("NJ_Discovered_DiplomacyStateTagDef")))
                    {
                        njInfo.gameObject.SetActive(true);
                        njIcon.gameObject.SetActive(true);
                        njTooltip.gameObject.SetActive(true);

                        njTooltip.gameObject.GetComponent<UITooltipText>().TipText = njToolTipText + "\n" + CreateTextForNJTooltipText(controller);
                    }
                    if (controller.PhoenixFaction.GameTags.Contains(DefCache.GetDef<DiplomacyStateTagDef>("SY_Discovered_DiplomacyStateTagDef")))
                    {
                        synInfo.gameObject.SetActive(true);
                        synIcon.gameObject.SetActive(true);
                        synTooltip.gameObject.SetActive(true);

                        synTooltip.gameObject.GetComponent<UITooltipText>().TipText = synToolTipText + "\n" + CreateTextForSynTooltipText(controller);
                    }

                    //   TFTVLogger.Always(" 3");
                    Transform deliriumIconHolder = populationBar.GetComponent<Transform>().Find("DeliriumIcon");
                    Image deliriumIcon = deliriumIconHolder.GetComponent<Image>();
                    Transform separator = populationBar.GetComponent<Transform>().Find("ODISeparator1");

                    Transform separator2 = populationBar.GetComponent<Transform>().Find("ODISeparator2");

                    //    TFTVLogger.Always(" 4");




                    string deliriumToolTipText = "";
                    if (TFTVVoidOmens.CheckFordVoidOmensInPlay(controller).Contains(10))
                    {
                        __instance.PopulationBarRoot.gameObject.SetActive(true);
                        populationBar.gameObject.SetActive(true);
                        deliriumIconHolder.gameObject.SetActive(true);
                        deliriumIcon.sprite = Helper.GetCachedSpriteFromImageFile("Void-04P.png");
                        deliriumToolTipText = $"<color=#ec9006><b>{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_VO_TIP")}</b></color>";
                        separator.gameObject.SetActive(true);
                        separator2.gameObject.SetActive(true);
                    }
                    else if (controller.EventSystem.GetEventRecord("SDI_10")?.SelectedChoice == 0)
                    {
                        __instance.PopulationBarRoot.gameObject.SetActive(true);
                        populationBar.gameObject.SetActive(true);
                        deliriumIconHolder.gameObject.SetActive(true);
                        deliriumIcon.sprite = Helper.GetCachedSpriteFromImageFile("Void-04P.png");
                        deliriumToolTipText = $"<color=#ec9006><b>{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_MAX_TIP")}</b></color>";
                        separator.gameObject.SetActive(true);
                        separator2.gameObject.SetActive(true);
                    }

                    else if (controller.EventSystem.GetEventRecord("SDI_06")?.SelectedChoice == 0)
                    {
                        populationBar.gameObject.SetActive(true);
                        __instance.PopulationBarRoot.gameObject.SetActive(true);
                        deliriumIconHolder.gameObject.SetActive(true);
                        deliriumIcon.sprite = Helper.GetCachedSpriteFromImageFile("Void-04Phalf.png");
                        deliriumToolTipText = $"<color=#ec9006><b>{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_MED_TIP")}</b></color>";
                        separator.gameObject.SetActive(true);
                        separator2.gameObject.SetActive(true);
                    }
                    else if (controller.EventSystem.GetEventRecord("SDI_01")?.SelectedChoice == 0)
                    {
                        deliriumIcon.sprite = Helper.GetCachedSpriteFromImageFile("Void-04Pthird.png");
                        populationBar.gameObject.SetActive(true);
                        __instance.PopulationBarRoot.gameObject.SetActive(true);
                        deliriumIconHolder.gameObject.SetActive(true);
                        deliriumToolTipText = $"<color=#ec9006><b>{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_LOW_TIP")}</b></color>";
                        separator.gameObject.SetActive(true);
                        separator2.gameObject.SetActive(true);
                    }




                    if (controller.EventSystem.GetEventRecord("SDI_09")?.SelectedChoice == 0)
                    {
                        deliriumToolTipText += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_EVOLVED_UMBRA_TIP")}";
                    }
                    else if (controller.EventSystem.GetVariable("UmbraResearched") == 1)
                    {
                        deliriumToolTipText += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_UMBRA_TIP")}";
                    }
                    if (controller.EventSystem.GetEventRecord("SDI_07")?.SelectedChoice == 0)
                    {
                        deliriumToolTipText += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_MIST_INFESTATION_TIP")}";
                    }


                    Transform deliriumTooltip = populationBar.GetComponent<Transform>().Find("DeliriumIcon").GetComponent<Transform>().Find("DeliriumTooltip");
                    deliriumTooltip.gameObject.GetComponent<UITooltipText>().TipText = deliriumToolTipText;
                    deliriumTooltip.gameObject.SetActive(true);
                    //TFTVLogger.Always("");




                    /* if (controller.EventSystem.GetEventRecord("SDI_01")?.SelectedChoice == 0 && controller.EventSystem.GetEventRecord("PROG_FS2_WIN")?.SelectedChoice == 0)
                     {
                         deliriumIconHolder.gameObject.SetActive(false);
                     }*/

                    Transform evolutionIconHolder = populationBar.GetComponent<Transform>().Find("PandoranEvolutionIcon");
                    Image evolutionIcon = evolutionIconHolder.GetComponent<Image>();

                    Transform evolutionTooltip = populationBar.GetComponent<Transform>().Find("PandoranEvolutionIcon").GetComponent<Transform>().Find("PandoranEvolutionTooltip");
                    string evolutionToolTipText = $"{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_PANDORAN_EVO_TIP0")} ";
                    if (controller.PhoenixFaction.Research.HasCompleted("PX_Alien_EvolvedAliens_ResearchDef"))
                    {
                        // TFTVLogger.Always(" 5");
                        evolutionIconHolder.gameObject.SetActive(true);
                        populationBar.gameObject.SetActive(true);
                        __instance.PopulationBarRoot.gameObject.SetActive(true);
                        evolutionTooltip.gameObject.SetActive(true);

                        if (pEPerDay >= 12)
                        {
                            evolutionIcon.sprite = Helper.GetCachedSpriteFromImageFile("FactionIcons_Aliens_Evo_fast.png");
                            evolutionToolTipText += $"{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_PANDORAN_EVO_TIP1")}";
                        }
                        else if (pEPerDay >= 6)
                        {
                            evolutionIcon.sprite = Helper.GetCachedSpriteFromImageFile("FactionIcons_Aliens_Evo_medium.png");
                            evolutionToolTipText += $"{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_PANDORAN_EVO_TIP2")}";
                        }
                        else
                        {
                            evolutionIcon.sprite = Helper.GetCachedSpriteFromImageFile("FactionIcons_Aliens_Evo_slow.png");
                            evolutionToolTipText += $"{TFTVCommonMethods.ConvertKeyToString("KEY_DELIRIUM_UI_PANDORAN_EVO_TIP3")}";
                        }
                    }

                    evolutionTooltip.gameObject.GetComponent<UITooltipText>().TipText = evolutionToolTipText;


                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }




        //Adapted from Mad´s Assorted Adjustments; this patch changes Geoescape UI
        internal static bool moduleInfoBarAdjustmentsExecuted = false;
        public static void AdjustInfoBarGeoscape(UIModuleInfoBar uIModuleInfoBar)
        {
            try
            {
                if (moduleInfoBarAdjustmentsExecuted)
                {
                    return;
                }

                Resolution resolution = Screen.currentResolution;

                // TFTVLogger.Always("Resolution is " + Screen.currentResolution.width);
                float resolutionFactorWidth = (float)resolution.width / 1920f;
                //   TFTVLogger.Always("ResolutionFactorWidth is " + resolutionFactorWidth);
                float resolutionFactorHeight = (float)resolution.height / 1080f;
                //   TFTVLogger.Always("ResolutionFactorHeight is " + resolutionFactorHeight);

                // Declutter
                Transform tInfoBar = uIModuleInfoBar.PopulationBarRoot.transform.parent?.transform;

                //Use this to catch the ToolTip
                Transform[] thingsToUse = new Transform[2];

                uIModuleInfoBar.PopulationTooltip.enabled = false;

                foreach (Transform t in tInfoBar.GetComponentsInChildren<Transform>())
                {
                    if (t.GetComponent<Text>() != null)
                    {
                        t.GetComponent<Text>().color = Color.white;
                    }


                    if (t.name == "TooltipCatcher")
                    {
                        if (t.GetComponent<UITooltipText>().TipKey.LocalizeEnglish() == "Stores - used space / capacity of all stores facilities")
                        {
                            thingsToUse[0] = t;
                        }
                    }

                    // Hide useless icons at production and research
                    if (t.name == "UI_Clock")
                    {
                        t.gameObject.SetActive(false);
                    }
                    //Add Delirium and Pandoran evolution icons, as well as factions icons.
                    if (t.name == "Requirement_Icon")
                    {
                        Image icon = t.gameObject.GetComponent<Image>();
                        if (icon.sprite.name == "Geoscape_UICanvasIcons_Actions_EditSquad")
                        {
                            icon.sprite = Helper.CreateSpriteFromImageFile("Void-04P.png");
                            t.gameObject.name = "DeliriumIcon";
                            t.parent = tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter");
                            t.Translate(new Vector3(30f * resolutionFactorWidth, 0f, 0f));
                            t.localScale = new Vector3(1.3f, 1.3f, 1f);
                            t.gameObject.SetActive(false);
                            //  icon.color = purple;

                            //   TFTVLogger.Always($"[UIModuleInfoBar_Init_PREFIX] Transform.name: {t.name}");

                            Transform pandoranEvolution = UnityEngine.Object.Instantiate(t, tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                            pandoranEvolution.gameObject.GetComponent<Image>().sprite = Helper.CreateSpriteFromImageFile("FactionIcons_Aliens_Evo_slow.png");
                            pandoranEvolution.gameObject.GetComponent<Image>().color = red;
                            pandoranEvolution.gameObject.name = "PandoranEvolutionIcon";
                            // pandoranEvolution.localScale = new Vector3(0.9f, 0.9f, 1);
                            pandoranEvolution.Translate(new Vector3(110f * resolutionFactorWidth, 0f, 0f));
                            // pandoranEvolution.Translate(80f*resolutionFactor, 0f, 0f, t);
                            pandoranEvolution.gameObject.SetActive(false);


                            Transform anuDiploInfoIcon = UnityEngine.Object.Instantiate(t, tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                            anuDiploInfoIcon.localScale = new Vector3(1f, 1f, 1f);
                            anuDiploInfoIcon.Translate(new Vector3(210f * resolutionFactorWidth, 0f, 0f));
                            anuDiploInfoIcon.gameObject.GetComponent<Image>().color = anu;
                            anuDiploInfoIcon.gameObject.GetComponent<Image>().sprite = Helper.CreateSpriteFromImageFile("FactionIcons_Anu.png");
                            anuDiploInfoIcon.gameObject.name = "AnuIcon";
                            anuDiploInfoIcon.gameObject.SetActive(false);

                            Transform njDiploInfoIcon = UnityEngine.Object.Instantiate(t, tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                            njDiploInfoIcon.localScale = new Vector3(1f, 1f, 1f);
                            njDiploInfoIcon.Translate(new Vector3(320f * resolutionFactorWidth, 0f, 0f));
                            njDiploInfoIcon.gameObject.GetComponent<Image>().color = nj;
                            njDiploInfoIcon.gameObject.GetComponent<Image>().sprite = Helper.CreateSpriteFromImageFile("FactionIcons_NewJericho.png");
                            njDiploInfoIcon.gameObject.name = "NJIcon";
                            njDiploInfoIcon.gameObject.SetActive(false);

                            Transform synDiploInfoIcon = UnityEngine.Object.Instantiate(t, tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                            synDiploInfoIcon.localScale = new Vector3(1f, 1f, 1f);
                            synDiploInfoIcon.Translate(new Vector3(430f * resolutionFactorWidth, 0f, 0f));
                            synDiploInfoIcon.gameObject.GetComponent<Image>().color = syn;
                            synDiploInfoIcon.gameObject.GetComponent<Image>().sprite = Helper.CreateSpriteFromImageFile("FactionIcons_Synedrion.png");
                            synDiploInfoIcon.gameObject.name = "SynIcon";
                            synDiploInfoIcon.gameObject.SetActive(false);
                            //  anuDiploInfo.gameObject.GetComponent<Image>().color = red;

                        }

                        // t.name = "ODI_icon";
                        // TFTVLogger.Always("Req_Icon name is " + icon.sprite.name);
                    }

                    if (t.name == "UI_underlight")
                    {
                        if (t.parent.name == "StoresRes")
                        {
                            thingsToUse[1] = t;
                        }


                        // TFTVLogger.Always("Parent of UI_underlight " + t.parent.name);


                        // separator.position = anuDiploInfoIcon.position - new Vector3(-100, 0, 0);
                    }

                    //Create separators to hold Delirium and Pandoran Evolution icons
                    if (t.name == "Separator")
                    {
                        Transform separator = UnityEngine.Object.Instantiate(t, tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                        separator.Translate(new Vector3(0f, 12f * resolutionFactorHeight, 0f));
                        separator.gameObject.name = "ODISeparator1";
                        separator.gameObject.SetActive(false);
                        // separator.SetParent(tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));

                        Transform separator2 = UnityEngine.Object.Instantiate(t, tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                        separator2.Translate(new Vector3(180f * resolutionFactorWidth, 12f * resolutionFactorHeight, 0f));
                        separator2.gameObject.name = "ODISeparator2";
                        separator2.gameObject.SetActive(false);
                        //  separator2.SetParent(tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                    }
                    // Remove skull icon
                    if (t.name == "skull")
                    {
                        t.gameObject.SetActive(false);
                    }

                    // Removed tiled gameover bar
                    if (t.name == "tiled_gameover")
                    {

                        t.gameObject.SetActive(false);
                    }

                    //Remove other bits and pieces of doomsday clock
                    if (t.name == "alive_mask" || t.name == "alive_animation" ||
                        t.name.Contains("alive_animated") || t.name == "dead" || t.name.Contains("death"))
                    {

                        t.gameObject.SetActive(false);
                    }

                    //    TFTVLogger.Always($"[UIModuleInfoBar_Init_PREFIX] Transform.name: {t.name}" + " root position " + "x: " + t.root.position.x);
                    //   TFTVLogger.Always($"[UIModuleInfoBar_Init_PREFIX] Transform.name: {t.name}" + " right " + "x: " + t.right.x);

                }



                Transform deliriumTooltip = UnityEngine.Object.Instantiate(thingsToUse[0], tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter").GetComponent<Transform>().Find("DeliriumIcon"));
                deliriumTooltip.gameObject.GetComponent<UITooltipText>().TipText = "Delirium tooltip";
                deliriumTooltip.gameObject.GetComponent<UITooltipText>().TipKey.LocalizationKey = "";
                deliriumTooltip.gameObject.name = "DeliriumTooltip";
                deliriumTooltip.gameObject.SetActive(false);
                //TFTVLogger.Always("");

                Transform evolutionTooltip = UnityEngine.Object.Instantiate(thingsToUse[0], tInfoBar.GetComponent<Transform>().
                 Find("PopulationDoom_Meter").GetComponent<Transform>().Find("PandoranEvolutionIcon"));
                evolutionTooltip.gameObject.GetComponent<UITooltipText>().TipText = "Pandoran Evolution tooltip";
                evolutionTooltip.gameObject.GetComponent<UITooltipText>().TipKey.LocalizationKey = "";
                evolutionTooltip.gameObject.name = "PandoranEvolutionTooltip";
                evolutionTooltip.gameObject.SetActive(false);

                Transform anuTooltip = UnityEngine.Object.Instantiate(thingsToUse[0], tInfoBar.GetComponent<Transform>().
                 Find("PopulationDoom_Meter").GetComponent<Transform>().Find("AnuIcon"));
                anuTooltip.gameObject.GetComponent<UITooltipText>().TipText = "Anu tooltip";
                anuTooltip.gameObject.GetComponent<UITooltipText>().TipKey.LocalizationKey = "";
                anuTooltip.gameObject.name = "AnuTooltip";
                anuTooltip.gameObject.SetActive(false);

                Transform njTooltip = UnityEngine.Object.Instantiate(thingsToUse[0], tInfoBar.GetComponent<Transform>().
                Find("PopulationDoom_Meter").GetComponent<Transform>().Find("NJIcon"));
                njTooltip.gameObject.GetComponent<UITooltipText>().TipText = "nj tooltip";
                njTooltip.gameObject.GetComponent<UITooltipText>().TipKey.LocalizationKey = "";
                njTooltip.gameObject.name = "NJTooltip";
                njTooltip.gameObject.SetActive(false);

                Transform synTooltip = UnityEngine.Object.Instantiate(thingsToUse[0], tInfoBar.GetComponent<Transform>().
                Find("PopulationDoom_Meter").GetComponent<Transform>().Find("SynIcon"));
                synTooltip.gameObject.GetComponent<UITooltipText>().TipText = "syn tooltip";
                synTooltip.gameObject.GetComponent<UITooltipText>().TipKey.LocalizationKey = "";
                synTooltip.gameObject.name = "SynTooltip";
                synTooltip.gameObject.SetActive(false);


                //Create percentages next to each faction icon

                Transform anuDiploInfo = UnityEngine.Object.Instantiate(uIModuleInfoBar.PopulationPercentageText.transform, tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                anuDiploInfo.Translate(new Vector3(210f * resolutionFactorWidth, 0f, 0f));
                anuDiploInfo.gameObject.name = "AnuPercentage";
                anuDiploInfo.gameObject.SetActive(false);
                // anuDiploInfo.SetParent(tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                // anuDiploInfo.gameObject.SetActive(false);

                Transform njDiploInfo = UnityEngine.Object.Instantiate(uIModuleInfoBar.PopulationPercentageText.transform, tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                njDiploInfo.Translate(new Vector3(320f * resolutionFactorWidth, 0f, 0f));
                njDiploInfo.gameObject.name = "NjPercentage";
                njDiploInfo.gameObject.SetActive(false);
                njDiploInfo.SetParent(tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));

                Transform synDiploInfo = UnityEngine.Object.Instantiate(uIModuleInfoBar.PopulationPercentageText.transform, tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                synDiploInfo.Translate(new Vector3(430f * resolutionFactorWidth, 0f, 0f));
                synDiploInfo.gameObject.name = "SynPercentage";
                synDiploInfo.gameObject.SetActive(false);
                //   synDiploInfo.SetParent(tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));
                //Create highlights for new elements

                Transform deliriumIconHL = UnityEngine.Object.Instantiate(thingsToUse[1], tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter").GetComponent<Transform>().Find("DeliriumIcon"));
                deliriumIconHL.localScale = new Vector3(0.6f, 0.6f, 0f);
                deliriumIconHL.Translate(new Vector3(0f, -20f * resolutionFactorHeight, 1));


                Transform PandoranEvolutionIconHL = UnityEngine.Object.Instantiate(thingsToUse[1], tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter").GetComponent<Transform>().Find("PandoranEvolutionIcon"));
                PandoranEvolutionIconHL.localScale = new Vector3(0.6f, 0.6f, 0f);
                PandoranEvolutionIconHL.Translate(new Vector3(0f, -20f * resolutionFactorHeight, 1));


                Transform anuDiploHL = UnityEngine.Object.Instantiate(thingsToUse[1], tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter").GetComponent<Transform>().Find("AnuPercentage"));
                anuDiploHL.Translate(new Vector3(-10 * resolutionFactorWidth, -15 * resolutionFactorHeight, 1));


                Transform njDiploHL = UnityEngine.Object.Instantiate(thingsToUse[1], tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter").GetComponent<Transform>().Find("NjPercentage"));
                njDiploHL.Translate(new Vector3(-10 * resolutionFactorWidth, -15 * resolutionFactorHeight, 1));
                // njDiploHL.SetParent(tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));

                Transform synDiploHL = UnityEngine.Object.Instantiate(thingsToUse[1], tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter").GetComponent<Transform>().Find("SynPercentage"));
                synDiploHL.Translate(new Vector3(-10 * resolutionFactorWidth, -15 * resolutionFactorHeight, 1));
                // synDiploHL.SetParent(tInfoBar.GetComponent<Transform>().Find("PopulationDoom_Meter"));

                uIModuleInfoBar.PopulationPercentageText.gameObject.SetActive(false);

                // Set a flag so that this whole stuff is only done ONCE
                // Otherwise the visual transformations are repeated everytime leading to weird results
                // This is reset on every level change (see below)
                moduleInfoBarAdjustmentsExecuted = true;







            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        public static string CreateTextForAnuTooltipText(GeoLevelController controller)
        {
            try
            {
                string text = "";
                GeoFaction phoenix = controller.PhoenixFaction;
                PartyDiplomacyStateEntry relation = controller.AnuFaction.Diplomacy.GetDiplomacyStateEntry(phoenix);
                text = relation.StateText.Localize();


                if (controller.EventSystem.GetEventRecord("PROG_AN6")?.SelectedChoice == 2 || controller.EventSystem.GetEventRecord("PROG_AN6_2")?.SelectedChoice == 1)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALLY_ALMOST")}";
                }
                else if (controller.EventSystem.GetEventRecord("PROG_AN4")?.SelectedChoice == 1)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALIGNED_ALMOST")}";
                }
                else if (controller.EventSystem.GetEventRecord("PROG_AN2")?.SelectedChoice == 0)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_SUPPORTIVE_ALMOST")}";
                }

                if (controller.EventSystem.GetEventRecord("PROG_AN6_WIN1")?.SelectedChoice == 0 || controller.EventSystem.GetEventRecord("PROG_AN6_WIN2")?.SelectedChoice == 0)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALLY")}";
                }
                else if (controller.EventSystem.GetEventRecord("PROG_AN4_WIN")?.SelectedChoice == 0)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALIGNED")}";
                }
                else if (controller.EventSystem.GetEventRecord("PROG_AN2_WIN")?.SelectedChoice == 0)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_SUPPORTIVE")}";
                }


                return text;

            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }


        }

        public static string CreateTextForNJTooltipText(GeoLevelController controller)
        {
            try
            {
                // TFTVLogger.Always($"Checking NJ Diplo status {controller.EventSystem.GetEventRecord("PROG_NJ2__WIN")?.SelectedChoice}");

                string text = "";
                GeoFaction phoenix = controller.PhoenixFaction;
                PartyDiplomacyStateEntry relation = controller.NewJerichoFaction.Diplomacy.GetDiplomacyStateEntry(phoenix);
                text = relation.StateText.Localize();


                if (controller.EventSystem.GetEventRecord("PROG_NJ3")?.SelectedChoice == 1)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALLY_ALMOST")}";
                }
                else if (controller.EventSystem.GetEventRecord("PROG_NJ2")?.SelectedChoice == 1)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALIGNED_ALMOST")}";
                }
                else if (controller.EventSystem.GetEventRecord("PROG_NJ1")?.SelectedChoice == 1)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_SUPPORTIVE_ALMOST")}";
                }

                if (controller.EventSystem.GetEventRecord("PROG_NJ3_WIN")?.SelectedChoice == 0)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALLY")}";
                }
                else if (controller.EventSystem.GetEventRecord("PROG_NJ2__WIN")?.SelectedChoice == 0 || controller.EventSystem.GetEventRecord("PROG_NJ2__WIN")?.SelectedChoice == 1)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALIGNED")}";
                }
                else if (controller.EventSystem.GetEventRecord("PROG_NJ1_WIN")?.SelectedChoice == 0)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_SUPPORTIVE")}";
                }


                return text;

            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }


        }

        public static string CreateTextForSynTooltipText(GeoLevelController controller)
        {
            try
            {
                string text = "";
                GeoFaction phoenix = controller.PhoenixFaction;
                PartyDiplomacyStateEntry relation = controller.SynedrionFaction.Diplomacy.GetDiplomacyStateEntry(phoenix);
                text = relation.StateText.Localize();
                int polyCounter = controller.EventSystem.GetVariable("Polyphonic");
                int terraCounter = controller.EventSystem.GetVariable("Terraformers");

                if (controller.EventSystem.GetEventRecord("PROG_SY4_T")?.SelectedChoice == 1 || controller.EventSystem.GetEventRecord("PROG_SY4_P")?.SelectedChoice == 1)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALLY_ALMOST")}";
                }

                else if (controller.EventSystem.GetEventRecord("PROG_SY1")?.SelectedChoice == 2)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_SUPPORTIVE_ALMOST")}";
                }

                if (controller.EventSystem.GetEventRecord("PROG_SY4_WIN1")?.SelectedChoice == 0 || controller.EventSystem.GetEventRecord("PROG_SY4_WIN2")?.SelectedChoice == 0)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALLY")}";
                }
                else if (controller.EventSystem.GetEventRecord("PROG_SY3_WIN")?.SelectedChoice != null)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_ALIGNED")}";
                }
                else if (controller.EventSystem.GetEventRecord("PROG_SY1_WIN1")?.SelectedChoice != null || controller.EventSystem.GetEventRecord("PROG_SY1_WIN2")?.SelectedChoice != null)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_SUPPORTIVE")}";
                }

                if (polyCounter > terraCounter)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_POLY")}";

                }
                else if (polyCounter < terraCounter)
                {
                    text += $"\n{TFTVCommonMethods.ConvertKeyToString("KEY_UI_DIPLOMACY_TIP_TERRA")}";
                }



                return text;

            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }


        }

        /// <summary>
        /// Extra lines on the two info bar tooltips that the mod changes the meaning of: the daily food
        /// balance behind the Food counter, and - with the base rework on - the fact that idle personnel
        /// are free to keep.
        ///
        /// UITooltipText builds its widget on the first hover and reuses it afterwards, so the text has to
        /// be refreshed on every hover (TipText for the first one, UpdateText for the rest) or the numbers
        /// freeze at whatever they were the first time the player looked.
        ///
        /// The hook sits on every tooltip in the game, so the two info bar tooltips are located once per
        /// info bar and then recognised by reference; every other tooltip in every other screen costs two
        /// reference comparisons and nothing else.
        /// </summary>
        internal static class ResourceTooltips
        {
            private static UIModuleInfoBar _resolvedAgainst;

            private static UITooltipText _foodTooltip;
            private static string _foodBaseText;

            private static UITooltipText _personnelTooltip;
            private static string _personnelBaseText;

            [HarmonyPatch(typeof(UITooltipText), nameof(UITooltipText.OnMouseEnter))]
            public static class UITooltipText_OnMouseEnter_patch
            {
                public static void Prefix(UITooltipText __instance)
                {
                    try
                    {
                        if (__instance == null)
                        {
                            return;
                        }

                        bool isFood = __instance == _foodTooltip;
                        bool isPersonnel = !isFood && __instance == _personnelTooltip;

                        if (!isFood && !isPersonnel)
                        {
                            // Unknown tooltip. Unless the info bar we last resolved against is gone (new
                            // geoscape), there is nothing to look for, and this is where every other
                            // tooltip in the game stops.
                            if (_resolvedAgainst != null || !TryResolveTooltips())
                            {
                                return;
                            }

                            isFood = __instance == _foodTooltip;
                            isPersonnel = __instance == _personnelTooltip;

                            if (!isFood && !isPersonnel)
                            {
                                return;
                            }
                        }

                        if (isPersonnel && !TFTVBaseRework.BaseReworkCheck.BaseReworkEnabled)
                        {
                            return;
                        }

                        GeoPhoenixFaction faction = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>()?.PhoenixFaction;

                        if (faction == null)
                        {
                            return;
                        }

                        if (isFood)
                        {
                            Apply(__instance, _foodBaseText, CreateFoodBalanceText(faction));
                            return;
                        }

                        Apply(__instance, _personnelBaseText, TFTVCommonMethods.ConvertKeyToString("KEY_TFTV_PERSONNEL_TOOLTIP_UNASSIGNED_NO_FOOD"));
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }

            /// <summary>
            /// Finds both info bar tooltips in one sweep and remembers the info bar they came from. Returns
            /// false while there is no geoscape info bar to search, so a later hover tries again.
            /// </summary>
            private static bool TryResolveTooltips()
            {
                UIModuleInfoBar infoBar = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>()?.View?.GeoscapeModules?.ResourcesModule;

                if (infoBar == null)
                {
                    return false;
                }

                _foodTooltip = FindTooltipUnder(infoBar.FoodController?.transform?.parent);
                _personnelTooltip = FindTooltipUnder(infoBar.SoldiersLabel?.transform?.parent);

                _foodBaseText = _foodTooltip != null ? CaptureBaseText(_foodTooltip) : null;
                _personnelBaseText = _personnelTooltip != null ? CaptureBaseText(_personnelTooltip) : null;

                _resolvedAgainst = infoBar;

                TFTVLogger.Always("[TopInfoBar] Resource tooltips resolved: food "
                    + (_foodTooltip != null ? "found" : "MISSING")
                    + ", personnel "
                    + (_personnelTooltip != null ? "found" : "MISSING")
                    + ".");

                return true;
            }

            private static UITooltipText FindTooltipUnder(Transform root)
            {
                return root != null ? root.GetComponentInChildren<UITooltipText>(true) : null;
            }

            /// <summary>
            /// The vanilla text, before we start appending to it. Taken from the localization key when the
            /// tooltip has one, because that is what the widget would have shown.
            /// </summary>
            private static string CaptureBaseText(UITooltipText tooltip)
            {
                if (tooltip.TipKey != null && !string.IsNullOrEmpty(tooltip.TipKey.LocalizationKey))
                {
                    return tooltip.TipKey.Localize();
                }

                return tooltip.TipText ?? string.Empty;
            }

            private static void Apply(UITooltipText tooltip, string baseText, string extraText)
            {
                if (string.IsNullOrEmpty(extraText))
                {
                    return;
                }

                string fullText = string.IsNullOrEmpty(baseText) ? extraText : $"{baseText}\n\n{extraText}";

                // The key wins over TipText when the widget is first built, so it has to go.
                tooltip.TipKey = null;
                tooltip.TipText = fullText;
                tooltip.UpdateText(fullText);
            }

            /// <summary>
            /// Food is booked as income entries on the faction: production from havens and facilities is
            /// positive, everything that eats (maintenance) is negative. Both are per hour.
            /// </summary>
            private static string CreateFoodBalanceText(GeoPhoenixFaction faction)
            {
                float producedPerHour = 0f;
                float consumedPerHour = 0f;

                if (faction.ResourceIncome != null)
                {
                    foreach (FactionResourceOutput.ResourceOutputEntry entry in faction.ResourceIncome.GetEntriesForResource(ResourceType.Supplies))
                    {
                        float value = entry.Resources.ByResourceType(ResourceType.Supplies).Value;

                        if (value > 0f)
                        {
                            producedPerHour += value;
                        }
                        else
                        {
                            consumedPerHour -= value;
                        }
                    }
                }

                int producedPerDay = Mathf.RoundToInt(producedPerHour * 24f);
                int consumedPerDay = Mathf.RoundToInt(consumedPerHour * 24f);

                string produced = TFTVCommonMethods.FormatKey("KEY_TFTV_FOOD_TOOLTIP_PRODUCED", producedPerDay);
                string consumed = TFTVCommonMethods.FormatKey("KEY_TFTV_FOOD_TOOLTIP_CONSUMED", consumedPerDay);

                // Pandoran meat waiting to be processed, from TFTVCapturePandoransGeoscape (empty when there is none).
                string meat = TFTVCapturePandoransGeoscape.FoodProcessingTooltipText(faction);

                return string.IsNullOrEmpty(meat) ? $"{produced}\n{consumed}" : $"{produced}\n{consumed}\n\n{meat}";
            }
        }
    }
}