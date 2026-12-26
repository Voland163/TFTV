using Base.Core;
using Base.Defs;
using Base.Entities.Statuses;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.UI;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View.ViewControllers;
using PhoenixPoint.Tactical.View.ViewModules;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static TFTV.TFTVUI.Tactical.Data;
using static UITooltip;

namespace TFTV.TFTVUI.Tactical
{

    internal class DeliriumWidget
    {


        private static readonly SharedData Shared = TFTVMain.Shared;
        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;
        private static readonly DefRepository Repo = TFTVMain.Repo;

        private static Sprite _tbtvGeneralSprite;
        private static Sprite _tbtvOnDeathSprite;
        private static Sprite _tbtvOnTurnEndSprite;
        private static Sprite _tbtvOnAttackSprite;
        private static Sprite _deliriumStatusSprite;
        private static Sprite _voidOmenSprite;



        public static void ManageTBTVIconToSpottedEnemies(SpottedTargetsElement __instance, GameObject obj, TacticalActorBase target)
        {
            try
            {
                // Look for an existing StatusIcon under the target object
                Transform existingIconTransform = obj.transform.Find("TBTVStatusIcon");
                Image statusIconImage = existingIconTransform ? existingIconTransform.GetComponent<Image>() : null;


                TacticalAbilityDef revenantAbility = TFTVRevenant.RevenantAbility;

                // Check if the target satisfies the condition to display the icon
                bool shouldDisplayIcon = //target.GetAbilityWithDef<PassiveModifierAbility>(revenantAbility)!=null || (
                    target.Status != null &&
                                         target.Status.Statuses.Any(s => TFTVTouchedByTheVoid.tbtvStatuses.Contains(s.Def));

                if (shouldDisplayIcon)
                {
                    // Get the appropriate sprite from the target's status
                    StatusDef statusDef = target.Status.Statuses
 .Where(s => TFTVTouchedByTheVoid.tbtvStatuses.Contains(s.Def) && s.Def != TFTVTouchedByTheVoid.hiddenTBTVAddAbilityStatus)
 .Select(s => s.Def)
 .FirstOrDefault() ?? (target.Status.Statuses
                            .FirstOrDefault(s => s.Def == TFTVTouchedByTheVoid.hiddenTBTVAddAbilityStatus)?.Def);


                    ViewElementDef viewElementDef = statusDef is AddAbilityStatusDef addAbilityStatusDef
                        ? addAbilityStatusDef.AbilityDef.ViewElementDef
                        : (statusDef is DamageMultiplierStatusDef damageMultiplierStatusDef ? damageMultiplierStatusDef.Visuals : null);

                    Sprite sprite = viewElementDef?.SmallIcon;

                    if (sprite != null)
                    {

                        // If the icon already exists, update the sprite and activate it
                        if (statusIconImage != null)
                        {
                            statusIconImage.sprite = sprite;
                            UITooltipText uITooltipText = obj.GetComponent<UITooltipText>();

                            uITooltipText.TipText = $"{viewElementDef.DisplayName1.Localize()}: {viewElementDef.Description.Localize()}";
                            uITooltipText.Enabled = true;
                            // Hiding the icon switches the component off, and a disabled one gets no hover.
                            uITooltipText.enabled = true;

                            statusIconImage.color = VoidColor;

                            // statusIconImage.gameObject.SetActive(false);
                            statusIconImage.enabled = true;

                            AddOutlineToIcon addOutlineToIcon = statusIconImage.GetComponent<AddOutlineToIcon>() ?? statusIconImage.gameObject.AddComponent<AddOutlineToIcon>();
                            addOutlineToIcon.icon = statusIconImage.gameObject;
                            addOutlineToIcon.InitOrUpdate();
                        }
                        else
                        {

                            //  TFTVLogger.Always($"should create icon for {viewElementDef.name}");
                            // Create a new icon if it doesn't exist
                            GameObject newIcon = GameObject.Instantiate(__instance.ReturnFire.gameObject, obj.transform);
                            newIcon.name = "TBTVStatusIcon";
                            newIcon.SetActive(true);

                            // Set the sprite and size
                            Image newIconImage = newIcon.GetComponent<Image>();
                            UITooltipText uITooltipText = obj.AddComponent<UITooltipText>();
                            uITooltipText.TipText = $"{viewElementDef.DisplayName1.Localize()}: {viewElementDef.Description.Localize()}";
                            uITooltipText.Position = Position.Top;
                            uITooltipText.enabled = true;
                            newIconImage.sprite = sprite;

                            newIconImage.color = VoidColor;

                            // Adjust the size and position of the icon
                            RectTransform rt = newIcon.GetComponent<RectTransform>();

                            rt.anchorMin = new Vector2(0, 0);  // Anchor to bottom-left
                            rt.anchorMax = new Vector2(0, 0);  // Anchor to bottom-left
                            rt.pivot = new Vector2(0, 0);      // Set pivot to bottom-left
                            rt.anchoredPosition = new Vector2(20, 55);  // Offset slightly from the corner if needed
                            rt.localScale = new Vector2(1.3f, 1.3f);


                            AddOutlineToIcon addOutlineToIcon = newIcon.GetComponent<AddOutlineToIcon>() ?? newIcon.AddComponent<AddOutlineToIcon>();
                            addOutlineToIcon.icon = newIcon;
                            addOutlineToIcon.InitOrUpdate();


                            // rt.sizeDelta = new Vector2(15, 15); // Set to (15, 15) for small size
                        }
                    }
                }
                else
                {
                    // If the condition is not met, deactivate the icon if it exists
                    if (statusIconImage != null)
                    {
                        statusIconImage.enabled = false;

                        UITooltipText uITooltipText = obj.GetComponent<UITooltipText>();

                        if (uITooltipText != null)
                        {
                            uITooltipText.enabled = false;
                        }
                        ;
                    }
                }

            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }

        //  private static Transform _voidOmens = null;
        private static GameObject _oDIWidget = null;
        private static Sprite _voidIcon = null;

        private static List<(Sprite icon, string text, ODIDetailType)> _ODISitrepList = new List<(Sprite icon, string text, ODIDetailType)>();
        public enum ODIDetailType
        {
            ODIDescription, VoidOmen, TBTVDescription, TBTVEffect, TBTVChance, TBTVModifier
        }

        public class ODIWidgetTooltip : MonoBehaviour
        {
            private GameObject _uIElement;
            private GameObject tooltipInstance;
            private Transform _parentTransform;
            private List<(Sprite icon, string text, ODIDetailType)> _details;
            private GameObject CreateTooltipPanel()
            {
                try
                {
                    GameObject tooltip = new GameObject("Tooltip", typeof(RectTransform), typeof(Image));
                    RectTransform tooltipRect = tooltip.GetComponent<RectTransform>();
                    tooltipRect.pivot = new Vector2(0.25f, 1f);
                    tooltipRect.SetParent(_parentTransform, false);

                    Image background = tooltip.GetComponent<Image>();
                    background.color = new Color(0, 0, 0, 0.95f);
                    tooltip.AddComponent<RectMask2D>();

                    // The panel must not take the pointer: over the widget it would send the widget a pointer exit
                    // (closing it) and then an enter again.
                    background.raycastTarget = false;
                    CanvasGroup group = tooltip.AddComponent<CanvasGroup>();
                    group.blocksRaycasts = false;
                    group.interactable = false;

                    VerticalLayoutGroup layout = tooltip.AddComponent<VerticalLayoutGroup>();
                    layout.padding = new RectOffset(80, 80, 80, 80);
                    layout.spacing = 80f;
                    layout.childAlignment = TextAnchor.UpperLeft;
                    layout.childControlWidth = true;
                    layout.childControlHeight = true;
                    layout.childForceExpandWidth = true;
                    layout.childForceExpandHeight = false;

                    ContentSizeFitter fitter = tooltip.AddComponent<ContentSizeFitter>();
                    fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                    fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

                    tooltipRect.sizeDelta = new Vector2(1500, 0);

                    tooltip.SetActive(false);
                    return tooltip;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }



            private GameObject CreateDetailItem(Sprite icon, string text, bool tab = false, bool separator = false)
            {
                try
                {
                    float tabOffset = tab ? 100f : 0f;

                    GameObject row = new GameObject("DetailRow", typeof(RectTransform));
                    HorizontalLayoutGroup hlg = row.AddComponent<HorizontalLayoutGroup>();
                    hlg.padding = new RectOffset((int)tabOffset, 0, 0, 0);
                    hlg.spacing = 10f;
                    hlg.childAlignment = TextAnchor.MiddleLeft;
                    hlg.childControlWidth = true;
                    hlg.childControlHeight = true;
                    hlg.childForceExpandWidth = false;
                    hlg.childForceExpandHeight = false;

                    if (icon != null)
                    {
                        GameObject iconObj = new GameObject("Icon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                        LayoutElement iconLayout = iconObj.GetComponent<LayoutElement>();
                        iconLayout.preferredWidth = 50f;
                        iconLayout.preferredHeight = 50f;
                        iconLayout.minWidth = 50f;
                        iconLayout.minHeight = 50f;
                        iconLayout.flexibleWidth = 0f;
                        iconLayout.flexibleHeight = 0f;
                        Image img = iconObj.GetComponent<Image>();
                        img.sprite = icon;
                        img.preserveAspect = true;
                        if (icon != _voidOmenSprite)
                        {
                            img.color = VoidColor;
                        }
                        AddOutlineToIcon outline = iconObj.AddComponent<AddOutlineToIcon>();
                        outline.icon = iconObj;
                        outline.InitOrUpdate();
                        iconObj.transform.SetParent(row.transform, false);
                    }
                    else
                    {
                        GameObject spacer = new GameObject("Spacer", typeof(RectTransform), typeof(LayoutElement));
                        LayoutElement spacerLayout = spacer.GetComponent<LayoutElement>();
                        spacerLayout.preferredWidth = 50f;
                        spacerLayout.minWidth = 50f;
                        spacerLayout.flexibleWidth = 0f;
                        spacerLayout.flexibleHeight = 0f;
                        spacer.transform.SetParent(row.transform, false);
                    }

                    GameObject textObj = new GameObject("Text", typeof(RectTransform), typeof(Text), typeof(LayoutElement));
                    Text textComponent = textObj.GetComponent<Text>();
                    textComponent.text = text;
                    textComponent.font = textComponent.font = Data.GetSourceHanSansMediumFont();// PuristaSemiboldFontCache ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
                    textComponent.fontSize = 40;
                    textComponent.color = WhiteColor;
                    textComponent.horizontalOverflow = HorizontalWrapMode.Wrap;
                    textComponent.verticalOverflow = VerticalWrapMode.Overflow;
                    textComponent.alignment = TextAnchor.MiddleLeft;

                    LayoutElement textLayout = textObj.GetComponent<LayoutElement>();
                    textLayout.flexibleWidth = 1f;
                    textLayout.flexibleHeight = 1f;

                    textObj.transform.SetParent(row.transform, false);

                    if (separator)
                    {
                        GameObject wrapper = new GameObject("DetailItem", typeof(RectTransform));
                        VerticalLayoutGroup wrapVlg = wrapper.AddComponent<VerticalLayoutGroup>();
                        wrapVlg.spacing = 32f;
                        wrapVlg.childControlWidth = true;
                        wrapVlg.childControlHeight = true;
                        wrapVlg.childForceExpandWidth = true;
                        wrapVlg.childForceExpandHeight = false;

                        row.transform.SetParent(wrapper.transform, false);

                        GameObject sep = new GameObject("Separator", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                        sep.GetComponent<LayoutElement>().preferredHeight = 2f;
                        Image sepImage = sep.GetComponent<Image>();
                        sepImage.sprite = Helper.GetCachedSpriteFromImageFile("pp_obj_update_line.png");
                        sepImage.preserveAspect = true;
                        sep.transform.SetParent(wrapper.transform, false);

                        return wrapper;
                    }

                    return row;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            public void CreateUIElement(Vector3 position, string mainText, Sprite mainIcon, List<(Sprite icon, string text, ODIDetailType)> details, Transform parentTransform)
            {
                try
                {

                    if (_uIElement == null)
                    {

                        // Create the main UI element
                        GameObject uiElement = new GameObject("UIElement", typeof(RectTransform), typeof(CanvasRenderer));
                        RectTransform rectTransform = uiElement.GetComponent<RectTransform>();
                        rectTransform.sizeDelta = new Vector2(800, 100); // Adjust size
                        rectTransform.SetParent(parentTransform, false);
                        rectTransform.position = position;

                        _parentTransform = parentTransform;

                        GameObject iconObj = new GameObject("MainIcon", typeof(RectTransform), typeof(Image));
                        RectTransform iconRect = iconObj.GetComponent<RectTransform>();
                        iconRect.sizeDelta = new Vector2(80, 80);
                        iconRect.anchoredPosition = new Vector2(-80, 0);
                        iconObj.GetComponent<Image>().sprite = mainIcon;
                        iconObj.transform.SetParent(uiElement.transform, false);

                        AddOutlineToIcon addOutlineToIcon = iconObj.GetComponent<AddOutlineToIcon>() ?? iconObj.AddComponent<AddOutlineToIcon>();
                        addOutlineToIcon.icon = iconObj;
                        addOutlineToIcon.InitOrUpdate();

                        // Add Text
                        GameObject textObj = new GameObject("MainText", typeof(RectTransform), typeof(Text));
                        RectTransform textRect = textObj.GetComponent<RectTransform>();
                        textRect.sizeDelta = new Vector2(1340, 160);
                        textRect.localScale = new Vector3(0.5f, 0.5f, 0.5f);
                        textRect.anchoredPosition = new Vector2(330, 0);
                        textRect.SetParent(uiElement.transform, false);

                        Text textComponent = textObj.GetComponent<Text>();
                        textComponent.text = mainText;
                        textComponent.horizontalOverflow = HorizontalWrapMode.Overflow;
                        textComponent.font = PuristaSemiboldFontCache ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
                        textComponent.fontSize = 100;
                        textComponent.alignment = TextAnchor.MiddleLeft;

                        // Add Event Triggers for hover behavior
                        uiElement.AddComponent<EventTrigger>();
                        _uIElement = uiElement;
                        _details = details;
                    }

                    UpdateDetails();

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }

            }

            public void UpdateDetails()
            {
                try
                {
                    EventTrigger trigger = _uIElement.GetComponent<EventTrigger>();

                    if (trigger.triggers.Count == 0)
                    {
                        // Show tooltip on hover; the numbers in it are worked out then
                        EventTrigger.Entry entryEnter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
                        entryEnter.callback.AddListener((_) => ShowTooltip(_uIElement.GetComponent<RectTransform>().position, GetAdjustedDetails()));
                        trigger.triggers.Add(entryEnter);

                        // Hide tooltip on exit
                        EventTrigger.Entry entryExit = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
                        entryExit.callback.AddListener((_) => HideTooltip());
                        trigger.triggers.Add(entryExit);
                    }

                    // Gamepads cannot hover the tactical HUD, so the cycler drives this same trigger.
                    TacticalTooltipCycler.Register("Delirium", () => _uIElement);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private List<(Sprite icon, string text, ODIDetailType)> GetAdjustedDetails()
            {
                List<(Sprite icon, string text, ODIDetailType)> adjustedDetails = new List<(Sprite icon, string text, ODIDetailType)>();

                foreach ((Sprite icon, string text, ODIDetailType) detail in _details)
                {
                    string description = AdjustODIElementText(detail.text);

                    if (description != null && !description.Contains("{0}"))
                    {
                        adjustedDetails.Add((detail.icon, description, detail.Item3));
                    }
                }

                return adjustedDetails;
            }

            /// <summary>
            /// Closes a tooltip that was left open. One the player is still reading stays: this runs whenever any unit
            /// ends an idle action.
            /// </summary>
            internal void HideTooltipIfAbandoned()
            {
                if (tooltipInstance != null && !IsPointedAt())
                {
                    HideTooltip();
                }
            }

            private bool IsPointedAt()
            {
                if (_uIElement == null || !_uIElement.activeInHierarchy)
                {
                    return false;
                }

                if (TacticalTooltipCycler.IsShowing(_uIElement))
                {
                    return true;
                }

                Canvas canvas = _uIElement.GetComponentInParent<Canvas>();
                Camera camera = canvas == null || canvas.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.rootCanvas.worldCamera;

                foreach (Graphic graphic in _uIElement.GetComponentsInChildren<Graphic>())
                {
                    if (graphic.raycastTarget && RectTransformUtility.RectangleContainsScreenPoint(graphic.rectTransform, Input.mousePosition, camera))
                    {
                        return true;
                    }
                }

                return false;
            }

            private void ShowTooltip(Vector3 position, List<(Sprite icon, string text, ODIDetailType)> details)
            {
                try
                {
                    // Two enters without an exit between them (the tooltip key and the mouse, playtest 2026-12-06)
                    // used to leave the first panel on screen with nothing left to close it.
                    HideTooltip();

                    tooltipInstance = CreateTooltipPanel();
                    RectTransform tooltipRect = tooltipInstance.GetComponent<RectTransform>();
                    tooltipRect.position = position;
                    // Shift the panel down so it doesn't overlap the header
                    tooltipRect.anchoredPosition += new Vector2(0, -40f);

                    for (int x = 0; x < details.Count; x++)
                    {
                        ODIDetailType type = details.ElementAt(x).Item3;

                        bool tab = type == ODIDetailType.TBTVEffect
                                || type == ODIDetailType.TBTVModifier;

                        bool separator = false;
                        if (type == ODIDetailType.ODIDescription
                            || (type == ODIDetailType.VoidOmen && details.Count >= x + 2 && details.ElementAt(x + 1).Item3 != ODIDetailType.VoidOmen)
                            || (type == ODIDetailType.TBTVEffect && (x + 1 >= details.Count || details.ElementAt(x + 1).Item3 != ODIDetailType.TBTVEffect)))
                        {
                            separator = true;
                        }

                        GameObject detailItem = CreateDetailItem(details.ElementAt(x).icon, details.ElementAt(x).text, tab, separator);
                        detailItem.transform.SetParent(tooltipInstance.transform, false);
                    }

                    // Force layout rebuild so ContentSizeFitter computes the correct height
                    tooltipInstance.SetActive(true);
                    LayoutRebuilder.ForceRebuildLayoutImmediate(tooltipRect);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            public void HideTooltip()
            {
                try
                {
                    if (tooltipInstance != null)
                    {
                        Destroy(tooltipInstance);
                    }

                    tooltipInstance = null;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        public static void ClearDataOnMissionRestart()
        {
            try
            {
                _voidIcon = null;
                _oDIWidget = null;

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }

        public static void ClearDataOnLoadAndStateChange()
        {
            try
            {
                _voidIcon = null;
                _oDIWidget = null;
                _ODISitrepList.Clear();
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }

        private static Sprite GetRightVoidIcon()
        {
            try
            {
                if (_voidIcon != null)
                {
                    return _voidIcon;
                }

                if (TFTVTouchedByTheVoid.TBTVVariable >= 4 || TFTVVoidOmens.VoidOmensCheck[10])
                {
                    _voidIcon = Helper.GetCachedSpriteFromImageFile("Void-04P.png");
                }
                else if (TFTVTouchedByTheVoid.TBTVVariable >= 2)
                {
                    _voidIcon = Helper.GetCachedSpriteFromImageFile("Void-04Phalf.png");
                }
                else
                {
                    _voidIcon = Helper.GetCachedSpriteFromImageFile("Void-04Pthird.png");
                }

                return _voidIcon;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }



        private static void GetVoidOmensTacticalText(bool tbtvRelevant = true)
        {
            try
            {
                TacticalLevelController controller = GameUtl.CurrentLevel().GetComponent<TacticalLevelController>();

                GameTagDef havenDefenseTag = DefCache.GetDef<GameTagDef>("MissionTypeHavenDefense_MissionTagDef");
                bool havenDefense = controller.TacMission.MissionData.MissionType.Tags.Contains(havenDefenseTag);
                bool pandoransPresent = controller.Factions.Any(f => f.Faction.FactionDef.MatchesShortName("aln"));
                List<int> voidOmens = TFTVVoidOmensExpansion.VoidOmenCatalog.GetForMission(pandoransPresent, havenDefense).ToList();

                //VO#1 is harder ambushes
                //VO#2 is All diplomatic penalties and rewards halved
                //VO#3 is WP cost +50%

                //VO#4 is limited deplyoment, extra XP

                //VO#5 is haven defenders hostile; this is needed for victory kludge

                //VO#7 is more mist in missions

                //VO#10 is no limit to Delirium

                //VO#12 is +50% strength of alien attacks on Havens

                //VO#15 is more Umbra

                //VO#16 is Umbras can appear anywhere and attack anyone

                //V0#18 is extra defense points, less rewards



                if (!tbtvRelevant)
                {
                    voidOmens.Remove(15);
                    voidOmens.Remove(16);
                    voidOmens.Remove(19);
                }

                // Add faction objectives for void omens that are in play
                foreach (int vo in voidOmens)
                {
                    // VO19 is only felt on missions where a Revenant could have appeared
                    if (TFTVVoidOmens.VoidOmensCheck[vo] && (vo != 19 || TFTVRevenant.Resistance.VO19ResistanceDeployed))
                    {
                        _ODISitrepList.Add((_voidOmenSprite, TFTVCommonMethods.ConvertKeyToString("VOID_OMEN_TITLE_" + vo), ODIDetailType.VoidOmen));
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }

        private static readonly string _deliriumMaxTipKey = "KEY_DELIRIUM_UI_MAX_TIP";
        private static readonly string _deliriumMedTipKey = "KEY_DELIRIUM_UI_MED_TIP";
        private static readonly string _deliriumMinTipKey = "KEY_DELIRIUM_UI_LOW_TIP";
        private static readonly string _justVoidOmens = "TFTV_ODI_WIDGET_VOID_OMENS";
        private static readonly string _umbraTBTV = "TFTV_TBTV_UMBRA_EFFECT_DESC";
        private static readonly string _evolvedUmbraTBTV = "TFTV_TBTV_UMBRA_EVOLVED_EFFECT_DESC";
        private static readonly string _tbtvGeneralDescription = "TFTV_TBTV_GENERAL_DESC";
        private static readonly string _tbtvMFDStatus = "TFTV_TBTV_MFD_EFFECT_DESC";
        private static readonly string _tbtvCallReinforcements = "TFTV_TBTV_CALLREINFORCEMENTS_EFFECT_DESC";
        private static readonly string _tbtvChances = "TFTV_TBTV_CHANCES_DESC";
        private static readonly string _tbtvChancesVOTBTVEverywhere = "TFTV_TBTV_CHANCES_VO_TBTV_EVERYWHERE";
        private static readonly string _tbtvChancesBase = "TFTV_TBTV_CHANCES_BASE";
        private static readonly string _tbtvChancesMoreTBTV = "TFTV_TBTV_CHANCES_VO_MORE_TBTV";
        private static readonly string _tbtvChancesAcheron = "TFTV_TBTV_CHANCES_ACHERONS";
        private static readonly string _tbtvOccultAffinityReduction = "TFTV_TBTV_OCCULT_AFFINITY_REDUCTION";


        private static void PopulateDictionary(bool TBTVRelevant)
        {
            try
            {
                _tbtvGeneralSprite = DefCache.GetDef<ViewElementDef>("E_ViewElement [TBTV_Hidden_AbilityDef]").SmallIcon;
                _tbtvOnAttackSprite = DefCache.GetDef<ViewElementDef>("E_Visuals [TBTV_OnAttack_StatusDef]").SmallIcon;
                _tbtvOnDeathSprite = DefCache.GetDef<ViewElementDef>("E_Visuals [OilCrabOnDeath]").SmallIcon;
                _tbtvOnTurnEndSprite = DefCache.GetDef<ViewElementDef>("E_Visuals [TBTV_OnTurnEnd_StatusDef]").SmallIcon;
                _voidOmenSprite = DefCache.GetDef<ViewElementDef>("E_ViewElement [Acheron_Harbinger_AbilityDef]").SmallIcon;
                _deliriumStatusSprite = DefCache.GetDef<ViewElementDef>("E_Visuals [Corruption_StatusDef]").SmallIcon;

                if (DeliriumWidget._ODISitrepList.Count > 0)
                {
                    return;
                }

                if (!TBTVRelevant)
                {

                    _ODISitrepList.Add((null, TFTVCommonMethods.ConvertKeyToString(_justVoidOmens), ODIDetailType.ODIDescription));
                    GetVoidOmensTacticalText(TBTVRelevant);
                    return;
                }

                if (TFTVTouchedByTheVoid.TBTVVariable >= 4)
                {
                    _ODISitrepList.Add((_deliriumStatusSprite, TFTVCommonMethods.ConvertKeyToString(_deliriumMaxTipKey).Replace("-", ""), ODIDetailType.ODIDescription));
                    GetVoidOmensTacticalText();
                    _ODISitrepList.Add((_tbtvGeneralSprite, TFTVCommonMethods.ConvertKeyToString(_tbtvGeneralDescription), ODIDetailType.TBTVDescription));
                    _ODISitrepList.Add((_tbtvOnDeathSprite, TFTVCommonMethods.ConvertKeyToString(_evolvedUmbraTBTV), ODIDetailType.TBTVEffect));
                    _ODISitrepList.Add((_tbtvOnAttackSprite, TFTVCommonMethods.ConvertKeyToString(_tbtvMFDStatus), ODIDetailType.TBTVEffect));
                    _ODISitrepList.Add((_tbtvOnTurnEndSprite, TFTVCommonMethods.ConvertKeyToString(_tbtvCallReinforcements), ODIDetailType.TBTVEffect));

                }
                else if (TFTVTouchedByTheVoid.TBTVVariable >= 2)
                {
                    if (TFTVVoidOmens.VoidOmensCheck[10])
                    {
                        _ODISitrepList.Add((_deliriumStatusSprite, TFTVCommonMethods.ConvertKeyToString(_justVoidOmens).Replace("-", ""), ODIDetailType.ODIDescription));
                    }
                    else
                    {
                        _ODISitrepList.Add((_deliriumStatusSprite, TFTVCommonMethods.ConvertKeyToString(_deliriumMedTipKey).Replace("-", ""), ODIDetailType.ODIDescription));
                    }
                    GetVoidOmensTacticalText();
                    _ODISitrepList.Add((_tbtvGeneralSprite, TFTVCommonMethods.ConvertKeyToString(_tbtvGeneralDescription), ODIDetailType.TBTVDescription));
                    if (TFTVTouchedByTheVoid.TBTVVariable == 3)
                    {

                        _ODISitrepList.Add((_tbtvOnDeathSprite, TFTVCommonMethods.ConvertKeyToString(_evolvedUmbraTBTV), ODIDetailType.TBTVEffect));
                    }
                    else
                    {
                        _ODISitrepList.Add((_tbtvOnDeathSprite, TFTVCommonMethods.ConvertKeyToString(_umbraTBTV), ODIDetailType.TBTVEffect));
                    }

                    _ODISitrepList.Add((_tbtvOnAttackSprite, TFTVCommonMethods.ConvertKeyToString(_tbtvMFDStatus), ODIDetailType.TBTVEffect));

                }
                else
                {
                    if (TFTVVoidOmens.VoidOmensCheck[10])
                    {
                        _ODISitrepList.Add((_deliriumStatusSprite, TFTVCommonMethods.ConvertKeyToString(_justVoidOmens).Replace("-", ""), ODIDetailType.ODIDescription));
                    }
                    else
                    {
                        _ODISitrepList.Add((_deliriumStatusSprite, TFTVCommonMethods.ConvertKeyToString(_deliriumMinTipKey).Replace("-", ""), ODIDetailType.ODIDescription));
                    }

                    GetVoidOmensTacticalText();
                    _ODISitrepList.Add((_tbtvGeneralSprite, TFTVCommonMethods.ConvertKeyToString(_tbtvGeneralDescription), ODIDetailType.TBTVDescription));
                    DeliriumWidget._ODISitrepList.Add((_tbtvOnDeathSprite, TFTVCommonMethods.ConvertKeyToString(_umbraTBTV), ODIDetailType.TBTVEffect));
                }

                DeliriumWidget._ODISitrepList.Add(((Sprite icon, string text, ODIDetailType))(null, _tbtvChances, ODIDetailType.TBTVChance));

                if (TFTVVoidOmens.VoidOmensCheck[16])
                {
                    DeliriumWidget._ODISitrepList.Add((_voidOmenSprite, TFTVCommonMethods.ConvertKeyToString(_tbtvChancesVOTBTVEverywhere), ODIDetailType.TBTVModifier));
                }
                else
                {
                    DeliriumWidget._ODISitrepList.Add((_voidOmenSprite, _tbtvChancesBase, ODIDetailType.TBTVModifier));
                }

                if (TFTVVoidOmens.VoidOmensCheck[15])
                {
                    DeliriumWidget._ODISitrepList.Add((_voidOmenSprite, TFTVCommonMethods.ConvertKeyToString(_tbtvChancesMoreTBTV), ODIDetailType.TBTVModifier));
                }

                _ODISitrepList.Add((_voidOmenSprite, _tbtvChancesAcheron, ODIDetailType.TBTVModifier));
                _ODISitrepList.Add((_tbtvGeneralSprite, _tbtvOccultAffinityReduction, ODIDetailType.TBTVModifier));
                //  _ODISitrepDictionary.Add("TFTV_TBTV_CHANCES_TOTAL", null);
            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }



        //   private static int _baseChanceTBTV = 0;
        //  private static int _acheronChanceTBTV = 0;


        public static int GetBaseTouchedByTheVoidChances(TacticalLevelController controller)
        {
            try
            {
                TacticalFaction phoenix = controller.GetFactionByCommandName("px");

                int totalDeliriumOnMission = 0;

                if (TFTVVoidOmens.VoidOmensCheck[16])
                {
                    totalDeliriumOnMission = 16;
                }
                else
                {
                    foreach (TacticalActor actor in phoenix.TacticalActors)
                    {
                        if (!actor.IsAlive || actor.IsEvacuated)
                        {
                            continue;
                        }

                        if (actor.CharacterStats.Corruption.Value > 0)
                        {
                            totalDeliriumOnMission += (int)actor.CharacterStats.Corruption.Value.BaseValue;
                        }
                    }

                    totalDeliriumOnMission /= 2;
                }

                return totalDeliriumOnMission;

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }


        private static bool CheckIfODIWidgetRelevant(TacticalLevelController controller)
        {
            try
            {

                bool pandoransPresent = controller.Factions.Any(f => f.Faction.FactionDef.MatchesShortName("aln"));
                bool canHaveTBTV = TFTVTouchedByTheVoid.UmbraResearched && pandoransPresent;

                GameTagDef havenDefenseTag = DefCache.GetDef<GameTagDef>("MissionTypeHavenDefense_MissionTagDef");
                bool havenDefense = controller.TacMission.MissionData.MissionType.Tags.Contains(havenDefenseTag);
                IEnumerable<int> voidOmens = TFTVVoidOmensExpansion.VoidOmenCatalog.GetForMission(pandoransPresent, havenDefense);

                bool relevantVoidOmens = false;
                // Add faction objectives for void omens that are in play
                foreach (int vo in voidOmens)
                {
                    if (TFTVVoidOmens.VoidOmensCheck[vo])
                    {
                        relevantVoidOmens = true;
                        break;
                    }
                }

                // TFTVLogger.Always($"canHaveTBTV: {canHaveTBTV}, relevantVoidOmens: {relevantVoidOmens}");

                if (relevantVoidOmens || canHaveTBTV)
                {
                    PopulateDictionary(canHaveTBTV);

                    return true;
                }
                return false;

            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }


        private static string AdjustODIElementText(string element)
        {

            try
            {
                TacticalLevelController controller = GameUtl.CurrentLevel().GetComponent<TacticalLevelController>();

                string adjustedText = null;

                float chances = GetBaseTouchedByTheVoidChances(controller);

                float totalChances = chances;

                if (TFTVVoidOmens.VoidOmensCheck[15])
                {
                    totalChances *= 2;
                }

                int harbingers = TFTVTouchedByTheVoid.Umbra.UmbraTactical.CheckForAcheronHarbingers(controller);

                totalChances += harbingers * 10;

                int adjustedTotalChances = TFTV.TFTVIncidents.AffinityTacticalEffects.OccultTacticalBenefits
                    .ApplyTBTVChanceReductionIfNeeded(controller, Mathf.RoundToInt(totalChances));

                if (element == _tbtvChancesBase || element == _tbtvChancesAcheron)
                {
                    if (element == _tbtvChancesBase)
                    {
                        adjustedText = TFTVCommonMethods.ConvertKeyToString(element).Replace("{0}", chances.ToString());
                    }
                    else if (element == _tbtvChancesAcheron)
                    {
                        if (harbingers == 0)
                        {
                            adjustedText = null;
                        }
                        else
                        {
                            adjustedText = TFTVCommonMethods.ConvertKeyToString(element).Replace("{0}", harbingers.ToString());
                        }
                    }

                }
                else if (element == _tbtvChances)
                {
                    adjustedText = TFTVCommonMethods.ConvertKeyToString(element).Replace("{0}", adjustedTotalChances.ToString());
                }
                else if (element == _tbtvOccultAffinityReduction)
                {
                    adjustedText = GetOccultTBTVReductionText(controller);
                }
                else
                {
                    adjustedText = element;
                }


                return adjustedText;

            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }

        public static void HideODITooltipFailSafe()
        {
            try
            {
                //  TFTVLogger.Always($"running hideODITooltipFailSafe");
                // Unity's own null check: ?. lets a destroyed widget through (left over from the last mission, it threw
                // at every idle end, 2026-12-20).
                if (_oDIWidget == null)
                {
                    return;
                }

                ODIWidgetTooltip tooltip = _oDIWidget.GetComponent<ODIWidgetTooltip>();

                if (tooltip != null)
                {
                    tooltip.HideTooltipIfAbandoned();
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }

        public static void CreateODITacticalWidget(UIModuleObjectives moduleObjectives)
        {
            try
            {
                TacticalLevelController controller = GameUtl.CurrentLevel().GetComponent<TacticalLevelController>();

                UIModuleObjectives uIModuleObjectives = controller.View.TacticalModules.ObjectivesModule;

                UIModuleNavigation uIModuleNavigation = controller.View.TacticalModules.NavigationModule;

                Resolution resolution = Data.GameResolution;
                float resolutionFactorWidth = (float)resolution.width / 1920f;
                float resolutionFactorHeight = (float)resolution.height / 1080f;

                if (_oDIWidget == null && CheckIfODIWidgetRelevant(controller))
                {
                    Vector3 position = new Vector3(resolution.width / 2 - 200, uIModuleObjectives.transform.Find("Objectives_Text").position.y, 0);

                    _oDIWidget = new GameObject("ODIWidgetObject", typeof(RectTransform));
                    _oDIWidget.GetComponent<RectTransform>().SetParent(uIModuleNavigation.transform, false);
                    ODIWidgetTooltip dynamicTooltipWithHover = _oDIWidget.AddComponent<ODIWidgetTooltip>();
                    dynamicTooltipWithHover.transform.SetParent(_oDIWidget.transform, false);
                    _oDIWidget.transform.position = position;

                    string mainText = TFTVCommonMethods.ConvertKeyToString("TFTV_ODI_WIDGET");
                    Sprite voidIcon = GetRightVoidIcon();

                    dynamicTooltipWithHover.CreateUIElement(position, mainText, voidIcon, _ODISitrepList, uIModuleNavigation.transform);
                }
                else if (_oDIWidget != null)
                {
                    ODIWidgetTooltip widget = _oDIWidget.GetComponent<ODIWidgetTooltip>();
                    widget.UpdateDetails();
                    widget.HideTooltipIfAbandoned();
                }
            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }

        private static string GetOccultTBTVReductionText(TacticalLevelController controller)
        {
            try
            {
                TacticalActor sourceActor;
                int reduction;

                if (!TFTV.TFTVIncidents.AffinityTacticalEffects.OccultTacticalBenefits
                    .TryGetTBTVChanceReductionInfo(controller, out sourceActor, out reduction))
                {
                    return null;
                }

                string actorName = !string.IsNullOrEmpty(sourceActor.DisplayName) ? sourceActor.DisplayName : sourceActor.name;
                string localized = TFTVCommonMethods.ConvertKeyToString(_tbtvOccultAffinityReduction);

                return string.Format(localized, actorName, reduction);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return null;
            }
        }
    }
}

