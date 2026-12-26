using Base;
using Base.Core;
using Base.Defs;
using Base.UI;
using HarmonyLib;
using hoenixPoint.Tactical.View.ViewControllers;
using I2.Loc;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Common.Levels.Missions;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.FactionObjectives;
using PhoenixPoint.Tactical.View;
using PhoenixPoint.Tactical.View.ViewModules;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static TFTV.TFTVUI.Tactical.Data;
using static TFTV.TFTVCapturePandorans;

namespace TFTV.TFTVUI.Tactical
{
    internal class SecondaryObjectivesTactical
    {
        private static readonly SharedData Shared = TFTVMain.Shared;
        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;
        private static readonly DefRepository Repo = TFTVMain.Repo;

        private static Transform _secondaryObjectives = null;
        private static Transform _secondaryObjectivesTitle = null;

        private static ActorHasStatusFactionObjectiveDef _captureAnyRevenant;
        private static ActorHasStatusFactionObjectiveDef _captureScylla;
        private static ActorHasStatusFactionObjectiveDef _captureSiren;
        private static ActorHasStatusFactionObjectiveDef _captureGooAlien;
        private static ActorHasStatusFactionObjectiveDef _captureViralAlien;
        private static ActorHasStatusFactionObjectiveDef _captureMistAlien;
        private static ActorHasStatusFactionObjectiveDef _capturePsychicAlien;

        private static KillActorFactionObjectiveDef _killRevenantMimic;
        private static KillActorFactionObjectiveDef _killRevenantDybbuk;
        private static KillActorFactionObjectiveDef _killRevenantNemesis;
        private static KillActorFactionObjectiveDef _killScylla;

        public static List<string> AvailableSecondaryObjectivesTactical = new List<string>();
        private static List<FactionObjectiveDef> _secondaryObjectiveDefsInPlay = new List<FactionObjectiveDef>();
        private static List<FactionObjectiveDef> _secondaryObjectiveDefsALL = new List<FactionObjectiveDef>();

        /// <summary>The target the camera last went to for each objective, so the next click goes to the next one.</summary>
        private static readonly Dictionary<FactionObjective, TacticalActor> _lastChasedTargets = new Dictionary<FactionObjective, TacticalActor>();
        private static NewObjectiveUI _newObjectiveWidget = null;

        public static void AddAdditionalSecondaryObjective(FactionObjectiveDef objectiveDef)
        {
            try
            {
                _secondaryObjectiveDefsInPlay.Add(objectiveDef);
            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }


        public class NewObjectiveUI : MonoBehaviour
        {
            public Sprite IconSprite;

            public GameObject uiObject;
            private float fadeDuration = 1f; // Duration for fade in/out
            private float displayDuration = 6f; // Duration to display at full opacity
            public CanvasGroup CanvasGroup;
            private List<string> descriptions;

            private float timer = 0f;
            private enum FadeState { None, FadingIn, Displaying, FadingOut, FadingInText }
            private FadeState fadeState = FadeState.None;
            private Text _description;
            Color greenColor = new Color(0.4f, 0.729f, 0.416f);

            public void ShowNewObjective(string title, List<string> descriptions, Sprite icon, bool isRevenant = false, bool victoryObjective = false, float displayDuration = 3f)
            {
                try
                {
                    this.descriptions = descriptions;
                    this.displayDuration = displayDuration;
                    currentDescriptionIndex = 0; // Reset index for each new objective
                    descriptionDisplayTime = displayDuration / descriptions.Count; // Time per description

                    CreateUIElement(title, descriptions[currentDescriptionIndex], icon, victoryObjective, isRevenant);
                    StartFadeIn();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private int currentDescriptionIndex = 0;
            private float descriptionDisplayTime;


            private void CreateUIElement(string title, string initialDescription, Sprite classIcon, bool victoryObjective = false, bool isRevenant = false)
            {
                try
                {
                    UIModuleNavigation uIModuleNavigation = GameUtl.CurrentLevel().GetComponent<TacticalLevelController>().View.TacticalModules.NavigationModule;

                    uiObject = new GameObject("NewObjectiveUI", typeof(RectTransform));
                    RectTransform rectTransform = uiObject.GetComponent<RectTransform>();
                    rectTransform.SetParent(uIModuleNavigation.transform, false);
                    rectTransform.sizeDelta = new Vector2(900, 140);
                    rectTransform.anchorMin = new Vector2(0.5f, 0.8f);
                    rectTransform.anchorMax = new Vector2(0.5f, 0.8f);
                    rectTransform.pivot = new Vector2(0.5f, 0.5f);
                    rectTransform.position = new Vector3(Screen.width / 2, Screen.height * 4 / 5, 0);

                    CanvasGroup = uiObject.AddComponent<CanvasGroup>();
                    CanvasGroup.alpha = 0;
                    // The rest of the interface is faded out through the group above this one.
                    CanvasGroup.ignoreParentGroups = true;
                    CanvasGroup.blocksRaycasts = false;
                    CanvasGroup.interactable = false;

                    // _newObjectiveWidget = uiObject;

                    GameObject background = new GameObject("Background", typeof(RectTransform));
                    background.transform.SetParent(uiObject.transform);
                    Image bgImage = background.AddComponent<Image>();
                    background.GetComponent<RectTransform>().sizeDelta = new Vector2(rectTransform.sizeDelta.x, rectTransform.sizeDelta.y - 40);
                    bgImage.sprite = Helper.GetCachedSpriteFromImageFile("pp_obj_update_background.png");
                    bgImage.color = new Color(0, 0, 0, 0.75f); // Adjusted alpha for background only
                    RectTransform bgRect = background.GetComponent<RectTransform>();
                    bgRect.anchorMin = new Vector2(0, 0);
                    bgRect.anchorMax = new Vector2(1, 1);
                    bgRect.offsetMin = Vector2.zero;
                    bgRect.offsetMax = Vector2.zero;


                    // Top Border Line with Icon in the Middle
                    GameObject topLine = new GameObject("TopLine");
                    topLine.transform.SetParent(uiObject.transform);
                    RectTransform lineRect = topLine.AddComponent<RectTransform>();
                    lineRect.sizeDelta = new Vector2(500, 1);
                    lineRect.anchorMin = new Vector2(0.5f, 1);
                    lineRect.anchorMax = new Vector2(0.5f, 1);
                    lineRect.pivot = new Vector2(0.5f, 1);
                    lineRect.anchoredPosition = new Vector2(0, 65);

                    Image lineImage = topLine.AddComponent<Image>();
                    lineImage.sprite = Helper.GetCachedSpriteFromImageFile("pp_obj_update_line.png");

                    if (victoryObjective)
                    {
                        lineImage.color = greenColor;
                    }


                    // Icon on the Top Border
                    GameObject icon = new GameObject("Icon");
                    icon.transform.SetParent(uiObject.transform);
                    Image iconImage = icon.AddComponent<Image>();
                    iconImage.sprite = IconSprite;
                    RectTransform iconRect = icon.GetComponent<RectTransform>();
                    iconRect.sizeDelta = new Vector2(60, 60);
                    iconRect.anchorMin = new Vector2(0.5f, 1);
                    iconRect.anchorMax = new Vector2(0.5f, 1);
                    iconRect.pivot = new Vector2(0.5f, 1);
                    iconRect.anchoredPosition = new Vector2(0, 130); // Moved higher

                    AddOutlineToIcon addOutlineToObjectiveIcon = icon.GetComponent<AddOutlineToIcon>() ?? icon.AddComponent<AddOutlineToIcon>();
                    addOutlineToObjectiveIcon.icon = icon;
                    addOutlineToObjectiveIcon.InitOrUpdate();

                    // Title Text
                    GameObject titleTextObj = new GameObject("TitleText");
                    titleTextObj.transform.SetParent(uiObject.transform);
                    Text titleText = titleTextObj.AddComponent<Text>();
                    titleText.text = title;
                    titleText.font = PuristaSemiboldFontCache ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
                    titleText.fontSize = 80; // Doubled font size
                    titleText.color = Color.gray;
                    titleText.alignment = TextAnchor.MiddleCenter;
                    RectTransform titleRect = titleTextObj.GetComponent<RectTransform>();
                    titleRect.sizeDelta = new Vector2(1500, 160);
                    titleRect.anchorMin = new Vector2(0.5f, 0.8f);
                    titleRect.anchorMax = new Vector2(0.5f, 0.8f);
                    titleRect.pivot = new Vector2(0.5f, 1);
                    titleRect.localScale = new Vector3(0.5f, 0.5f, 0.5f); // Scaling down to improve text clarity
                    titleRect.anchoredPosition = new Vector2(0, 60);


                    // Description Text
                    GameObject descriptionTextObj = new GameObject("DescriptionText");
                    descriptionTextObj.transform.SetParent(uiObject.transform);
                    Text descriptionText = descriptionTextObj.AddComponent<Text>();
                    descriptionText.text = initialDescription;
                    descriptionText.horizontalOverflow = HorizontalWrapMode.Overflow;
                    descriptionText.verticalOverflow = VerticalWrapMode.Overflow;
                    descriptionText.font = PuristaSemiboldFontCache ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
                    descriptionText.fontSize = 120; // Doubled font size
                    descriptionText.color = WhiteColor;
                    descriptionText.alignment = TextAnchor.MiddleCenter;
                    RectTransform descRect = descriptionTextObj.GetComponent<RectTransform>();
                    descRect.sizeDelta = new Vector2(3000, 240);
                    descRect.anchorMin = new Vector2(0.5f, 0.6f);
                    descRect.anchorMax = new Vector2(0.5f, 0.6f);
                    descRect.pivot = new Vector2(0.5f, 1);
                    descRect.localScale = new Vector3(0.5f, 0.5f, 0.5f); // Scaling down to improve text clarity
                    descRect.anchoredPosition = new Vector2(0, 40);


                    // Class Icon below
                    GameObject targetIcon = new GameObject("TargetIcon");
                    targetIcon.transform.SetParent(uiObject.transform);
                    Image targetIconImage = targetIcon.AddComponent<Image>();
                    targetIconImage.sprite = classIcon;
                    targetIconImage.color = NegativeColor;

                    if (isRevenant)
                    {
                        targetIconImage.color = LeaderColor;
                    }

                    RectTransform targetIconRect = targetIcon.GetComponent<RectTransform>();
                    targetIconRect.sizeDelta = new Vector2(120, 120);
                    targetIconRect.anchorMin = new Vector2(0.5f, 1);
                    targetIconRect.anchorMax = new Vector2(0.5f, 1);
                    targetIconRect.pivot = new Vector2(0.5f, 1);
                    targetIconRect.anchoredPosition = new Vector2(0, -500); // Moved higher

                    AddOutlineToIcon addOutlineToIcon = targetIcon.GetComponent<AddOutlineToIcon>() ?? targetIcon.AddComponent<AddOutlineToIcon>();
                    addOutlineToIcon.icon = targetIcon;
                    addOutlineToIcon.InitOrUpdate();

                    if (victoryObjective)
                    {
                        descriptionText.color = greenColor;
                    }

                    // Set display time for each description segment
                    //  descriptionDisplayTime = displayDuration / descriptions.Length;


                    _description = descriptionText;


                    AdjustAlphaElements(0);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private void Update()
            {
                try
                {
                    if (fadeState == FadeState.FadingIn)
                    {
                        timer += Time.deltaTime;
                        AdjustAlphaElements(Mathf.Lerp(0, 1, timer / fadeDuration));

                        if (timer >= fadeDuration)
                        {
                            timer = 0f;
                            fadeState = FadeState.Displaying;
                        }
                    }
                    else if (fadeState == FadeState.Displaying)
                    {
                        timer += Time.deltaTime;

                        if (timer >= descriptionDisplayTime)
                        {
                            timer = 0f;
                            fadeState = FadeState.FadingOut;
                        }
                    }
                    else if (fadeState == FadeState.FadingOut)
                    {
                        timer += Time.deltaTime;
                        AdjustAlphaElements(Mathf.Lerp(1, 0, timer / fadeDuration));

                        if (timer >= fadeDuration)
                        {
                            currentDescriptionIndex++;
                            if (currentDescriptionIndex >= descriptions.Count)
                            {
                                fadeState = FadeState.None;
                                AdjustAlphaElements(0); // Ensure alpha is fully 0 before destroying
                                DestroyUIObject();
                            }
                            else
                            {
                                _description.text = descriptions[currentDescriptionIndex];
                                StartFadeIn(); // Restart fade-in for the next description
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


            private void AdjustAlphaElements(float alpha)
            {
                try
                {
                    if (CanvasGroup != null)
                    {
                        CanvasGroup.alpha = alpha;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            internal void DestroyUIObject()
            {
                if (uiObject != null)
                {
                    Destroy(uiObject);
                    uiObject = null;
                }

                Destroy(gameObject);
            }

            private void StartFadeIn()
            {
                try
                {
                    timer = 0.0f;
                    fadeState = FadeState.FadingIn;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        private static List<TacticalActor> GetTargetsForObjective(FactionObjective objective, bool onlyAlive = true, bool onlyRevealed = true)
        {
            try
            {
                GameTagDef relevantTag = null;

                TacticalLevelController controller = objective.Level;

                /*  if (!controller.Factions.Any(f => f.Faction.FactionDef.MatchesShortName("aln")))
                  {
                      return null;
                  }*/

                if (objective is KillActorFactionObjective killObjective)
                {
                    FieldInfo fieldInfo = typeof(KillActorFactionObjective).GetField("_killTargetsGameTag", BindingFlags.Instance | BindingFlags.NonPublic);

                    relevantTag = (GameTagDef)fieldInfo.GetValue(killObjective);
                }
                else if (objective is ActorHasStatusFactionObjective captureObjective)
                {
                    FieldInfo fieldInfo = typeof(ActorHasStatusFactionObjective).GetField("_targetsGameTag", BindingFlags.Instance | BindingFlags.NonPublic);
                    relevantTag = (GameTagDef)fieldInfo.GetValue(captureObjective);
                }

                //   TacticalFaction aliens = controller.GetFactionByCommandName("aln");
                TacticalFaction phoenix = controller.GetFactionByCommandName("px");

                List<TacticalActor> enemyActors = controller.Factions
                                     .Where(f => f.GetRelationTo(phoenix) == FactionRelation.Enemy)
                                     .SelectMany(f => f.TacticalActors)
                                     .ToList();




                List<TacticalActor> relevantActors = enemyActors.
                    Where(ta =>
                    (ta.HasGameTag(relevantTag) || ta.BodyState.GetAllBodyparts().Any(b => b.OwnerItem.TacticalItemDef.Tags.Contains(relevantTag)) || ta.Equipments.GetWeapons().Any(w => w.GameTags.Contains(relevantTag)))).ToList().
                    Concat(phoenix.TacticalActors.Where(ta =>
                    (ta.HasGameTag(relevantTag) || ta.Equipments.GetWeapons().Any(w => w.GameTags.Contains(relevantTag))) && ta.Status != null && ta.Status.HasStatus<MindControlStatus>())).ToList();

                if (onlyAlive)
                {
                    relevantActors = relevantActors.Where(ta => ta.IsAlive).ToList();
                }

                if (onlyRevealed)
                {
                    relevantActors = relevantActors.Where(ta => phoenix.Vision.IsRevealed(ta)).ToList();
                }

                //  TFTVLogger.Always($"objective {objective.Description.Localize()} relevantActors count: {relevantActors.Count}");

                return relevantActors;

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }

        /// <summary>
        /// Moves the camera to an objective's target when its row is clicked. The rows are reused for other objectives,
        /// so this is switched on and off with each one, and the targets are looked up at the click: a list kept from
        /// earlier missed new targets and led to dead ones.
        /// </summary>
        public class ObjectiveChaseOnClick : MonoBehaviour, IPointerClickHandler
        {
            internal FactionObjective Objective;

            public void OnPointerClick(PointerEventData eventData)
            {
                try
                {
                    if (Objective == null)
                    {
                        return;
                    }

                    List<TacticalActor> targets = GetTargetsForObjective(Objective);

                    if (targets.Count == 0)
                    {
                        return;
                    }

                    _lastChasedTargets.TryGetValue(Objective, out TacticalActor last);
                    TacticalActor target = targets[(targets.IndexOf(last) + 1) % targets.Count];
                    _lastChasedTargets[Objective] = target;
                    target.TacticalActorView?.DoCameraChase();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private static void SetChaseTargetOnClick(GameObject row, FactionObjective objective)
        {
            ObjectiveChaseOnClick chase = row.GetComponent<ObjectiveChaseOnClick>();

            if (chase == null)
            {
                if (objective == null)
                {
                    return;
                }

                chase = row.AddComponent<ObjectiveChaseOnClick>();
            }

            chase.Objective = objective;
            chase.enabled = objective != null;
        }

        private const float UIHiddenSeconds = 2f;

        private static UIHider _uIHider = null;
        private static bool _objectiveVictoryAnnouncementRunning = false;

        public static void CreateSecondaryObjectiveAnnouncement(List<string> descriptions, Sprite icon, bool isRevenant = false, bool victoryObjective = false)
        {
            try
            {
                //  if (_newObjectiveWidget == null)
                //   {
                TFTVLogger.Always($"Running objective announcement: {descriptions.First()}, _objectiveVictoryAnnouncementRunning? {_objectiveVictoryAnnouncementRunning}");

                string title = TFTVCommonMethods.ConvertKeyToString("TFTV_KEY_NEW_SECONDARY_OBJECTIVE");

                if (victoryObjective)
                {
                    title = TFTVCommonMethods.ConvertKeyToString("TFTV_KEY_OBJECTIVE_ACCOMPLISHED");
                }

                if (!_objectiveVictoryAnnouncementRunning)
                {
                    // Two at once would be drawn on top of each other.
                    if (_newObjectiveWidget != null)
                    {
                        _newObjectiveWidget.DestroyUIObject();
                    }

                    GameObject gameObject = new GameObject("NewObjectiveAnnouncement");
                    NewObjectiveUI newObjectiveUI = gameObject.AddComponent<NewObjectiveUI>();
                    newObjectiveUI.IconSprite = Helper.GetCachedSpriteFromImageFile("objective.png");
                    newObjectiveUI.ShowNewObjective(title, descriptions, icon, isRevenant, victoryObjective);
                    _newObjectiveWidget = newObjectiveUI;
                    //  TacticalUIOverlayController.ToggleUI();

                    if (_uIHider == null)
                    {
                        _uIHider = new GameObject("UIHider").AddComponent<UIHider>();
                    }

                    _uIHider.HideUI(UIHiddenSeconds);
                    ExecuteAfterDelay(UIHiddenSeconds, RestoreUI);
                }
                if (victoryObjective)
                {
                    _objectiveVictoryAnnouncementRunning = true;
                }

                //ExecuteAfterDelay(10f, );
                //  }
                /* else
                 {
                     _objectiveDescription = description.ToUpper();
                     ExecuteAfterDelay(2f, ChangeDescription);
                 }*/
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }


        public static void AdjustSecondaryObjective(FactionObjective objective, ObjectiveElement objectiveElement)
        {
            try
            {

                // The row may have shown another objective before.
                SetChaseTargetOnClick(objectiveElement.Description.gameObject, null);

                if (!IsSecondaryObjective(objective))
                {
                    return;
                }

                if (GetTargetsForObjective(objective).Count == 0)
                {
                    return;
                }

                AdjustSecondaryObjectiveTextRevenant(objective, objectiveElement);
                SetChaseTargetOnClick(objectiveElement.Description.gameObject, objective);

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }


        private static string GetTextForRevenantObjective(FactionObjective objective)
        {
            try
            {

                string input = objective.GetDescription();
                string result = "";
                if (TFTVRevenant.TFTVRevenantResearch.ProjectOsiris)
                {
                    if (input.Contains("."))
                    {
                        result = input.Split('.')[0];

                    }
                }
                else
                {
                    int revenantPoints = TFTVRevenant.TFTVRevenantResearch.PreviousRevenantPoints + TFTVRevenant.TFTVRevenantResearch.RevenantPoints;
                    result = input + $" {revenantPoints}/{TFTVRevenant.TFTVRevenantResearch.RequieredRevenantPoints}";
                }

                return result;

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }


        }


        public static void AdjustSecondaryObjectiveTextRevenant(FactionObjective objective, ObjectiveElement objectiveElement)
        {
            try
            {

                if (IsKillOrCaptureRevenantObjective(objective))
                {
                    objectiveElement.Description.text = GetTextForRevenantObjective(objective);
                }

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }



        /// <summary>
        /// Hides the interface behind an objective announcement and fades it back in, through the canvas group the game
        /// itself hides the interface with. It used to recolour every image and text one by one and fade each back with
        /// its own coroutine: a 73-230 ms frame at the start, slow ones at the end, and the willpower bar and the squad
        /// panel's colours were switched off for the rest of the mission.
        /// </summary>
        public class UIHider : MonoBehaviour
        {
            private const float FadeSeconds = 0.5f;

            private CanvasGroup _group;
            private float _gameAlpha = 1f;    // what the game had the group at
            private float _hiddenLeft;
            private float _faded;

            public void HideUI(float seconds)
            {
                try
                {
                    if (_group == null)
                    {
                        _group = _secondaryObjectives != null ? _secondaryObjectives.GetComponentInParent<CanvasGroup>() : null;

                        if (_group == null)
                        {
                            TFTVLogger.Always("Cannot hide UI. Main CanvasGroup is missing.");
                            Destroy(gameObject);
                            return;
                        }

                        _gameAlpha = _group.alpha;
                    }

                    // Another announcement while one is up only makes it last longer.
                    _hiddenLeft = Mathf.Max(_hiddenLeft, seconds);
                    _faded = 0f;
                    _group.alpha = 0f;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            /// <summary>Ends it at once, with the interface as the game had it.</summary>
            internal void Finish()
            {
                if (_group != null)
                {
                    _group.alpha = _gameAlpha;
                    _group = null;
                }

                Destroy(gameObject);
            }

            private void LateUpdate()
            {
                if (_group == null)
                {
                    Destroy(gameObject);
                    return;
                }

                // Real time: opening the pause menu meanwhile must not leave it invisible.
                float step = Mathf.Min(Time.unscaledDeltaTime, 0.1f);

                if (_hiddenLeft > 0f)
                {
                    _hiddenLeft -= step;
                    return;
                }

                _faded += step;

                if (_faded >= FadeSeconds)
                {
                    Finish();
                    return;
                }

                _group.alpha = _gameAlpha * (_faded / FadeSeconds);
            }

            private void OnDestroy()
            {
                // Whatever ends this early must not leave the interface invisible.
                if (_group != null)
                {
                    _group.alpha = _gameAlpha;
                }
            }
        }

        /// <summary>
        /// The game's hide-interface key and its cutscenes flip the same value between 0 and 1, so one that comes during
        /// an announcement must find the interface shown, or it would be left hidden afterwards.
        /// </summary>
        [HarmonyPatch(typeof(PhoenixPoint.Tactical.UI.TacticalUIOverlayController), "ToggleUI")]
        public static class TacticalUIOverlayController_ToggleUI_Announcement_Patch
        {
            public static void Prefix()
            {
                try
                {
                    if (_uIHider != null)
                    {
                        _uIHider.Finish();
                        _uIHider = null;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        public class CoroutineHelper : MonoBehaviour { }

        public static void ExecuteAfterDelay(float delay, Action callback)
        {
            var helper = new GameObject("CoroutineHelper").AddComponent<CoroutineHelper>();
            helper.StartCoroutine(ExecuteAfterDelayCoroutine(delay, callback, helper));
        }

        private static IEnumerator ExecuteAfterDelayCoroutine(float delay, Action callback, CoroutineHelper helper)
        {
            yield return new WaitForSeconds(delay);
            callback?.Invoke();
            GameObject.Destroy(helper.gameObject); // Clean up helper
        }



        /// <summary>After an announcement: camera back to the selected soldier and the objectives listed again. The interface comes back by itself.</summary>
        public static void RestoreUI()
        {
            try
            {
                _objectiveVictoryAnnouncementRunning = false;

                TacticalLevelController tacticalLevelController = GameUtl.CurrentLevel()?.GetComponent<TacticalLevelController>();

                if (tacticalLevelController == null || tacticalLevelController.View == null)
                {
                    return;
                }

                tacticalLevelController.View.SelectedActor?.TacticalActorView?.DoCameraChase();

                // The list shows the objectives of the side whose turn it is.
                if (tacticalLevelController.CurrentFaction != null && tacticalLevelController.CurrentFaction.IsControlledByPlayer)
                {
                    InitObjectivesTFTV(tacticalLevelController.View.TacticalModules.ObjectivesModule);
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }

        private static bool CheckCapacityForCaptureObjective(GeoPhoenixFaction phoenixFaction, int spaceRequired)
        {
            try
            {
                int captureCapacity = AircraftCaptureCapacity;
                int availableContainmentSpace = phoenixFaction.ContaimentCapacity - phoenixFaction.ContaimentUsage;
                bool limitedCaptureSetting = TFTVNewGameOptions.LimitedCaptureSetting;

                // Inclusive, like every other capacity test for capture. A base defense with working containment sets
                // the aircraft capacity to -1 ("not limited"), so only containment space counts there.
                int limit = limitedCaptureSetting && !TFTVCapturePandorans.ContainmentFacilityPresent
                    ? Mathf.Min(captureCapacity, availableContainmentSpace)
                    : availableContainmentSpace;

                if (limit >= spaceRequired)
                {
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

        public static void PopulateAvailableObjectives(GeoLevelController controller)
        {
            try
            {
                GeoPhoenixFaction phoenixFaction = controller.PhoenixFaction;

                if (AvailableSecondaryObjectivesTactical == null)
                {
                    AvailableSecondaryObjectivesTactical = new List<string>();
                }
                else
                {
                    AvailableSecondaryObjectivesTactical.Clear();
                }

                if (TFTVRevenant.DeadSoldiersDelirium.Count > 0 && controller.EventSystem.GetVariable(TFTVRevenant.TFTVRevenantResearch.RevenantCapturedVariable) == 0
                    && CheckCapacityForCaptureObjective(phoenixFaction, 2))
                {
                    if (!AvailableSecondaryObjectivesTactical.Contains(_captureAnyRevenant.Guid))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_captureAnyRevenant.Guid);
                        //  TFTVLogger.Always($"_captureAnyRevenant available");
                    }
                }

                if (phoenixFaction.Research.HasCompleted("PX_Aircraft_EscapePods_ResearchDef") && phoenixFaction.Research.GetResearchById("PX_Alien_LiveQueen_ResearchDef").IsRevealed
                    && CheckCapacityForCaptureObjective(phoenixFaction, 8))
                {
                    if (!AvailableSecondaryObjectivesTactical.Contains(_captureScylla.Guid))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_captureScylla.Guid);
                        //  TFTVLogger.Always($"_captureScylla available");
                    }
                }

                if (phoenixFaction.Research.GetResearchById("PX_Alien_LiveSiren_ResearchDef").IsRevealed)
                {
                    if (!AvailableSecondaryObjectivesTactical.Contains(_captureSiren.Guid) && CheckCapacityForCaptureObjective(phoenixFaction, 3))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_captureSiren.Guid);
                        //  TFTVLogger.Always($"_captureSiren available");
                    }
                }

                if (phoenixFaction.Research.GetResearchById("PX_GooRepeller_ResearchDef").IsRevealed)
                {
                    if (!AvailableSecondaryObjectivesTactical.Contains(_captureGooAlien.Guid) && CheckCapacityForCaptureObjective(phoenixFaction, 4))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_captureGooAlien.Guid);
                        // TFTVLogger.Always($"_captureGooAlien available");
                    }
                }

                if (phoenixFaction.Research.GetResearchById("PX_AlienVirusInfection_ResearchDef").IsRevealed)
                {
                    if (!AvailableSecondaryObjectivesTactical.Contains(_captureViralAlien.Guid) && CheckCapacityForCaptureObjective(phoenixFaction, 2))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_captureViralAlien.Guid);
                        TFTVLogger.Always($"_captureViralAlien available, Aircraft capture capacity is {AircraftCaptureCapacity}");
                    }
                }

                if (phoenixFaction.Research.GetResearchById(TFTVChangesToDLC4Events.MistResearch.Id).IsRevealed)
                {
                    if (!AvailableSecondaryObjectivesTactical.Contains(_captureMistAlien.Guid) && CheckCapacityForCaptureObjective(phoenixFaction, 2))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_captureMistAlien.Guid);
                        TFTVLogger.Always($"_captureMistAlien available, Aircraft capture capacity is {AircraftCaptureCapacity}");
                    }
                }


                if (phoenixFaction.Research.GetResearchById("PX_PyschicAttack_ResearchDef").IsRevealed && CheckCapacityForCaptureObjective(phoenixFaction, 3))
                {
                    if (!AvailableSecondaryObjectivesTactical.Contains(_capturePsychicAlien.Guid))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_capturePsychicAlien.Guid);
                        // TFTVLogger.Always($"_captureViralAlien available");
                    }
                }


                if (phoenixFaction.Research.GetResearchById("PX_Alien_Queen_ResearchDef").IsHidden)
                {
                    if (!AvailableSecondaryObjectivesTactical.Contains(_killScylla.Guid))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_killScylla.Guid);
                        // TFTVLogger.Always($"_killScylla available");
                    }
                }

                if (controller.EventSystem.GetVariable(TFTVRevenant.TFTVRevenantResearch.RevenantCapturedVariable) > 0)
                {
                    if (!AvailableSecondaryObjectivesTactical.Contains(_killRevenantMimic.Guid))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_killRevenantMimic.Guid);
                        //TFTVLogger.Always($"_killMimic available");
                    }

                    if (!AvailableSecondaryObjectivesTactical.Contains(_killRevenantDybbuk.Guid))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_killRevenantDybbuk.Guid);
                        // TFTVLogger.Always($"_killDybbuk available");
                    }

                    if (!AvailableSecondaryObjectivesTactical.Contains(_killRevenantNemesis.Guid))
                    {
                        AvailableSecondaryObjectivesTactical.Add(_killRevenantNemesis.Guid);
                        //TFTVLogger.Always($"_killNemesis available");
                    }
                }

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }

        public static void AddAllAvailableSecondaryObjectivesToMission(TacMissionTypeDef missionType)
        {
            try
            {
                // Mission type defs are shared, so secondary objectives added for an earlier mission are still on
                // them. Strip them every time, not only when new ones are available: a leftover nobody tracks in
                // _secondaryObjectiveDefsInPlay skips TFTV's own completion checks, and (being hidden from the
                // summary) paid its XP without showing it - a Haven defense gave 680 XP for a 425 XP summary.
                List<FactionObjectiveDef> withoutSecondaries = missionType.CustomObjectives.ToList();

                if (withoutSecondaries.RemoveAll(obj => _secondaryObjectiveDefsALL.Contains(obj)) > 0)
                {
                    missionType.CustomObjectives = withoutSecondaries.ToArray();
                }

                if (!missionType.FinalMission && !missionType.name.Contains("Tutorial") && missionType.ParticipantsData.Any(pd => pd.FactionDef == DefCache.GetDef<PPFactionDef>("Alien_FactionDef")
                    && AvailableSecondaryObjectivesTactical != null && AvailableSecondaryObjectivesTactical.Count > 0))
                {
                    //  TFTVLogger.Always($"Add {AvailableSecondaryObjectivesTactical.Count} SecondaryObjectives");

                    List<FactionObjectiveDef> listOfFactionObjectives = missionType.CustomObjectives.ToList();

                    listOfFactionObjectives.RemoveAll(obj => _secondaryObjectiveDefsALL.Contains(obj));

                    missionType.CustomObjectives = listOfFactionObjectives.ToArray();

                    foreach (string factionObjectiveDefGUID in AvailableSecondaryObjectivesTactical)
                    {
                        FactionObjectiveDef factionObjectiveDef = (FactionObjectiveDef)Repo.GetDef(factionObjectiveDefGUID);
                        //     TFTVLogger.Always($"Considering Adding Secondary Objective {factionObjectiveDef.name}");

                        if (!missionType.CustomObjectives.Contains(factionObjectiveDef))
                        {
                            TFTVLogger.Always($"Adding Secondary Objective {factionObjectiveDef.name}");
                            listOfFactionObjectives.Add(factionObjectiveDef);
                            if (!_secondaryObjectiveDefsInPlay.Contains(factionObjectiveDef))
                            {
                                _secondaryObjectiveDefsInPlay.Add(factionObjectiveDef);
                            }
                        }
                    }



                    missionType.CustomObjectives = listOfFactionObjectives.ToArray();
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        internal class Defs
        {

            public static void CreateDefs()
            {
                try
                {
                    CreateCaptureRevenantObjective();
                    CreateCaptureGooAlienObjective();
                    CreateCaptureScyllaObjective();
                    CreateCaptureSirenObjective();
                    CreateCapturePsychicAlienObjective();
                    CreateCaptureViralAlienObjective();
                    CreateCaptureMistPandoranObjective();

                    CreateKillScyllaObjective();
                    CreateKillOrCaptureMimic();
                    CreateKillOrCaptureDybbuk();
                    CreateKillOrCaptureNemesis();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static void CreateCaptureMistPandoranObjective()
            {
                try
                {
                    string name = "CaptureMistAlien";
                    string guid = "{E90CF725-1C02-4D48-B2A0-766266FDC132}";
                    GameTagDef tag = TFTVChangesToDLC4Events.MistTag;
                    string descLocKey = "TFTV_KEY_CAPTURE_MIST_OBJECTIVE";
                    int expReward = 300;

                    _captureMistAlien = CreateSecondaryObjectiveCapture(name, guid, tag, descLocKey, expReward);


                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }

            }

            private static void CreateKillScyllaObjective()
            {
                try
                {

                    string name = "KilLScylla";
                    string guid = "{CB92D1A0-0D3F-49D1-BA26-BE1AE7EA1F03}";
                    GameTagDef tag = DefCache.GetDef<GameTagDef>("Queen_ClassTagDef");
                    string descLocKey = "TFTV_KEY_KILL_SCYLLA_OBJECTIVE";
                    int expReward = 500;

                    _killScylla = CreateSecondaryObjectiveKill(name, guid, tag, descLocKey, expReward, false);

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static void CreateKillOrCaptureMimic()
            {
                try
                {
                    string name = "KillMimic";
                    string guid = "{32568945-79C5-41A4-8168-90D1C238BAFE}";

                    GameTagDef tag = TFTVRevenant.RevenantTier1GameTag;
                    string descLocKey = "TFTV_KEY_KILL_REVENANT_OBJECTIVE";
                    string sumLocKey = "TFTV_KEY_KILL_REVENANT_OBJECTIVE_SUMMARY";
                    int expReward = 200;

                    _killRevenantMimic = CreateSecondaryObjectiveKill(name, guid, tag, descLocKey, expReward, false, sumLocKey);

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static void CreateKillOrCaptureDybbuk()
            {
                try
                {
                    string name = "KillDybbuk";
                    string guid = "{F2D70D32-D15C-422E-A1EA-E8ED9A8B5334}";

                    GameTagDef tag = TFTVRevenant.RevenantTier2GameTag;
                    string descLocKey = "TFTV_KEY_KILL_REVENANT_OBJECTIVE";
                    string sumLocKey = "TFTV_KEY_KILL_REVENANT_OBJECTIVE_SUMMARY";
                    int expReward = 400;

                    _killRevenantDybbuk = CreateSecondaryObjectiveKill(name, guid, tag, descLocKey, expReward, false, sumLocKey);

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static void CreateKillOrCaptureNemesis()
            {
                try
                {
                    string name = "KillNemesis";
                    string guid = "{EF91C6AB-82F1-48E0-868C-421E036A376A}";

                    GameTagDef tag = TFTVRevenant.RevenantTier3GameTag;
                    string descLocKey = "TFTV_KEY_KILL_REVENANT_OBJECTIVE";
                    string sumLocKey = "TFTV_KEY_KILL_REVENANT_OBJECTIVE_SUMMARY";
                    int expReward = 600;

                    _killRevenantNemesis = CreateSecondaryObjectiveKill(name, guid, tag, descLocKey, expReward, false, sumLocKey);

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static void CreateCaptureRevenantObjective()
            {
                try
                {
                    string name = "CaptureRevenant";
                    string guid = "{1C220EB6-F02C-467F-8565-B85130B2A641}";

                    GameTagDef tag = TFTVRevenant.AnyRevenantGameTag;
                    string descLocKey = "TFTV_KEY_CAPTURE_REVENANT_OBJECTIVE";
                    int expReward = 300;

                    _captureAnyRevenant = CreateSecondaryObjectiveCapture(name, guid, tag, descLocKey, expReward);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static void CreateCaptureScyllaObjective()
            {
                try
                {
                    string name = "CaptureScylla";
                    string guid = "{85DF80E8-DEB0-4719-86CA-86B1BD5B215A}";
                    GameTagDef tag = DefCache.GetDef<GameTagDef>("Queen_ClassTagDef");
                    string descLocKey = "TFTV_KEY_CAPTURE_SCYLLA_OBJECTIVE";
                    int expReward = 300;

                    _captureScylla = CreateSecondaryObjectiveCapture(name, guid, tag, descLocKey, expReward);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static void CreateCaptureSirenObjective()
            {
                try
                {
                    string name = "CaptureSiren";
                    string guid = "{7FA442A3-EC6E-4272-A4A3-F12457176028}";
                    GameTagDef tag = DefCache.GetDef<GameTagDef>("Siren_ClassTagDef");
                    string descLocKey = "TFTV_KEY_CAPTURE_SIREN_OBJECTIVE";
                    int expReward = 300;

                    _captureSiren = CreateSecondaryObjectiveCapture(name, guid, tag, descLocKey, expReward);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static void CreateCapturePsychicAlienObjective()
            {
                try
                {
                    string name = "CapturePsychicAlien";
                    string guid = "{88732F4A-D028-4A79-B5BF-DB414368DB26}";
                    GameTagDef tag = DefCache.GetDef<GameTagDef>("PsychicBodypart_TagDef");
                    string descLocKey = "TFTV_KEY_CAPTURE_PSYCHIC_OBJECTIVE";
                    int expReward = 300;

                    _capturePsychicAlien = CreateSecondaryObjectiveCapture(name, guid, tag, descLocKey, expReward);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static void CreateCaptureGooAlienObjective()
            {
                try
                {
                    string name = "CaptureGooAlien";
                    string guid = "{E1B7F1FE-F431-469B-B164-414872758FDA}";
                    GameTagDef tag = DefCache.GetDef<GameTagDef>("GooBodypart_TagDef");
                    string descLocKey = "TFTV_KEY_CAPTURE_GOO_OBJECTIVE";
                    int expReward = 300;

                    _captureGooAlien = CreateSecondaryObjectiveCapture(name, guid, tag, descLocKey, expReward);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static void CreateCaptureViralAlienObjective()
            {
                try
                {
                    string name = "CaptureViralAlien";
                    string guid = "{780CF0CB-6C7F-43DE-BF54-B421EC039243}";
                    GameTagDef tag = DefCache.GetDef<GameTagDef>("ViralBodypart_TagDef");
                    string descLocKey = "TFTV_KEY_CAPTURE_VIRUS_OBJECTIVE";
                    int expReward = 300;

                    _captureViralAlien = CreateSecondaryObjectiveCapture(name, guid, tag, descLocKey, expReward);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static ActorHasStatusFactionObjectiveDef CreateSecondaryObjectiveCapture(string name, string guid, GameTagDef targetTag, string descLocKey, int expReward)
            {
                try
                {
                    ActorHasStatusFactionObjectiveDef source =
                        (ActorHasStatusFactionObjectiveDef)Repo.GetDef("2f3ea3b1-49b1-7cbe-ef82-07a75d820259"); //E_CaptureAcheron [StoryCH1_CustomMissionTypeDef]
                    ActorHasStatusFactionObjectiveDef newObjective = Helper.CreateDefFromClone(source, guid, name);
                    newObjective.TargetGameTag = targetTag;
                    newObjective.IsVictoryObjective = false;
                    newObjective.CanRegress = true;
                    newObjective.IsDefeatObjective = false;
                    newObjective.IsUiHidden = true;
                    newObjective.IsUiSummaryHidden = true;
                    newObjective.MissionObjectiveData.Description.LocalizationKey = descLocKey;
                    newObjective.MissionObjectiveData.Summary.LocalizationKey = descLocKey;
                    newObjective.MissionObjectiveData.ExperienceReward = expReward;

                    _secondaryObjectiveDefsALL.Add(newObjective);

                    return newObjective;

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            public static KillActorFactionObjectiveDef CreateSecondaryObjectiveKill(string name, string guid, GameTagDef targetTag, string descLocKey, int expReward, bool paralyzedCounts, string summaryKey = null)
            {
                try
                {
                    KillActorFactionObjectiveDef source =
                        (KillActorFactionObjectiveDef)Repo.GetDef("bd7a9d69-fbdf-3424-db3e-6566c3595d47"); //KillChiron_CustomMissionObjective]
                    KillActorFactionObjectiveDef newObjective = Helper.CreateDefFromClone(source, guid, name);
                    newObjective.KillTargetGameTag = targetTag;
                    newObjective.IsVictoryObjective = false;
                    newObjective.IsDefeatObjective = false;
                    newObjective.IsUiHidden = false;
                    newObjective.IsUiSummaryHidden = true;
                    newObjective.MissionObjectiveData.Description.LocalizationKey = descLocKey;
                    newObjective.MissionObjectiveData.Summary.LocalizationKey = summaryKey ?? descLocKey;
                    newObjective.MissionObjectiveData.ExperienceReward = expReward;
                    newObjective.ParalysedCounts = paralyzedCounts;

                    _secondaryObjectiveDefsALL.Add(newObjective);

                    return newObjective;

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }


        }


        public static bool IsKillOrCaptureRevenantObjective(FactionObjective objective)
        {
            try
            {
                if (objective.Description.LocalizationKey == _killRevenantMimic.MissionObjectiveData.Description.LocalizationKey)
                {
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

        public static void ClearDataOnGameLoadAndStateChange()
        {
            try
            {
                _secondaryObjectivesTitle = null;
                _secondaryObjectives = null;
                AvailableSecondaryObjectivesTactical?.Clear();
                _secondaryObjectiveDefsInPlay?.Clear();
                _lastChasedTargets.Clear();
                _objectiveVictoryAnnouncementRunning = false;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }


        public static bool IsSecondaryObjective(FactionObjective objective)
        {
            try
            {
                if (_secondaryObjectiveDefsInPlay.Any(o => o.MissionObjectiveData.Description.LocalizationKey == objective.Description.LocalizationKey))
                {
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

        private static bool IsNeverRelevantObjective(FactionObjective objective)
        {
            try
            {
                GameTagDef relevantTag = null;

                if (objective == null || objective.Faction == null)
                {
                    return false;
                }

                TacticalLevelController controller = objective.Level;

                if (objective is KillActorFactionObjective killObjective)
                {
                    TacticalFaction pxFaction = controller.GetFactionByCommandName("px");

                    FieldInfo fieldInfo = typeof(KillActorFactionObjective).GetField("_killTargetsGameTag", BindingFlags.Instance | BindingFlags.NonPublic);

                    if (fieldInfo != null)
                    {
                        relevantTag = (GameTagDef)fieldInfo.GetValue(killObjective);
                    }

                    //    if (relevantTag != null && !controller.GetFactionByCommandName("aln").TacticalActors.Any(ta => ta.HasGameTag(relevantTag))
                    //        && !controller.GetFactionByCommandName("px").TacticalActors.Any(ta => ta.HasGameTag(relevantTag) && ta.Status != null && ta.Status.HasStatus<MindControlStatus>()))

                    if (relevantTag != null && !controller.Factions.Any(f => f.GetRelationTo(pxFaction) == FactionRelation.Enemy && f.TacticalActors.Any(ta => ta.HasGameTag(relevantTag))
                       && !pxFaction.TacticalActors.Any(ta => ta.HasGameTag(relevantTag) && ta.Status != null && ta.Status.HasStatus<MindControlStatus>())))
                    {
                        TFTVLogger.Always($"Not adding {objective.Description.Localize()} because it's never relevant");
                        objective.IsUiSummaryHidden = true;

                        PropertyInfo propertyInfo = typeof(FactionObjective).GetProperty("State", BindingFlags.Instance | BindingFlags.Public);
                        propertyInfo.SetValue(objective, FactionObjectiveState.InProgress);

                        return true;
                    }
                }

                return false;

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }

        private static Dictionary<TacticalActor, List<FactionObjective>> _pendingObjectivesTargets = new Dictionary<TacticalActor, List<FactionObjective>>();

        /// <summary>The mission whose first Revenant has had its camera chase and announcement.</summary>
        private static TacticalLevelController _revenantAnnouncedOn;

        private static void RunPendingObjectives()
        {
            try
            {
                if (_pendingObjectivesTargets.Count > 0)
                {
                    _pendingObjectivesTargets.Keys.First().StartCoroutine(RunPendingObjectivesCoroutine());
                }


            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }

        // private static UIActorElement _targetUIActorElement = null;

        private static IEnumerator RunPendingObjectivesCoroutine()
        {
            // Snapshot and clear up front: clearing inside the loop ended it after the first target, and a second
            // RunPendingObjectives call would otherwise re-announce the same targets.
            List<KeyValuePair<TacticalActor, List<FactionObjective>>> pending = _pendingObjectivesTargets.ToList();
            _pendingObjectivesTargets.Clear();

            for (int x = 0; x < pending.Count; x++)
            {
                TacticalActor target = pending[x].Key;
                if (target == null || target.TacticalActorView == null)
                {
                    continue;
                }

                List<FactionObjective> factionObjectives = pending[x].Value;

                // Only the first Revenant of a mission gets the camera chase and the announcement: with VO30 there are
                // up to three, and chasing each one was too much (user, 2026-12-21). Their objectives still show.
                bool revenantTarget = factionObjectives.Any(o => o != null && (IsKillOrCaptureRevenantObjective(o)
                    || o.Description.LocalizationKey == _captureAnyRevenant.MissionObjectiveData.Description.LocalizationKey));

                if (revenantTarget)
                {
                    if (_revenantAnnouncedOn != null && _revenantAnnouncedOn == target.TacticalLevel)
                    {
                        TFTVLogger.Always($"[Objectives] {target.DisplayName}: no camera chase, a Revenant was already announced this mission");
                        continue;
                    }

                    _revenantAnnouncedOn = target.TacticalLevel;
                }

                // One announcement at a time, whoever started the one that is up.
                while (_newObjectiveWidget != null)
                {
                    yield return null;
                }

                if (target == null || target.TacticalActorView == null)
                {
                    continue;
                }

                target.TacticalActorView.DoCameraChase(true);

                /*  _targetUIActorElement = target.TacticalActorViewBase.UIActorElement;

                  //  _targetUIActorElement.SetVisible(true);
                  _targetUIActorElement.GetComponent<HealthbarUIActorElement>().HealthBar.gameObject.SetActive(false);
                  _targetUIActorElement.GetComponent<HealthbarUIActorElement>().ArmorBar.gameObject.SetActive(false);
                  _targetUIActorElement.SetHighlighted(true);*/


                List<string> description = new List<string>();

                bool isRevenant = false;

                foreach (FactionObjective factionObjective in factionObjectives)
                {
                    string descriptionToAdd = "";

                    if (factionObjective.Description.LocalizationKey == _captureAnyRevenant.MissionObjectiveData.Description.LocalizationKey)
                    {
                        isRevenant = true;
                    }

                    if (IsKillOrCaptureRevenantObjective(factionObjective))
                    {
                        descriptionToAdd = GetTextForRevenantObjective(factionObjective);
                        isRevenant = true;
                    }
                    else
                    {
                        descriptionToAdd = factionObjective.GetDescription();
                    }

                    description.Add(descriptionToAdd);

                    // TFTVLogger.Always($"RunPendingObjectivesCoroutine: {factionObjective.GetDescription()}, {description.Count()}");
                }

                Sprite icon = target.TacticalActorViewBase.UIActorElement.GetComponent<HealthbarUIActorElement>().ActorClassIconElement.MainClassIcon.sprite;



                //  TFTVLogger.Always($"target.ViewElementDef.name: {target.ViewElementDef.name}", false);
                //target.ViewElementDef.SmallIcon
                CreateSecondaryObjectiveAnnouncement(description, icon, isRevenant);
            }
        }

        private static bool CheckTargetIsNotToCaptureUncapturableScylla(TacticalActor tacticalActor, FactionObjective objective)
        {
            try
            {
                ClassTagDef scyllaTag = DefCache.GetDef<ClassTagDef>("Queen_ClassTagDef");

                return !TFTVNewGameOptions.LimitedCaptureSetting
                    || !tacticalActor.HasGameTag(scyllaTag)
                    || !_secondaryObjectiveDefsInPlay.Contains(_killScylla)
                    || objective.Description.LocalizationKey == _killScylla.MissionObjectiveData.Description.LocalizationKey;



            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }

        private static bool IsRelevantObjective(FactionObjective objective)
        {
            try
            {
                GameTagDef relevantTag = null;

                TacticalLevelController controller = objective.Level;

                if (objective is KillActorFactionObjective killObjective)
                {
                    FieldInfo fieldInfo = typeof(KillActorFactionObjective).GetField("_killTargetsGameTag", BindingFlags.Instance | BindingFlags.NonPublic);

                    relevantTag = (GameTagDef)fieldInfo.GetValue(killObjective);
                }
                else if (objective is ActorHasStatusFactionObjective captureObjective)
                {
                    FieldInfo fieldInfo = typeof(ActorHasStatusFactionObjective).GetField("_targetsGameTag", BindingFlags.Instance | BindingFlags.NonPublic);
                    relevantTag = (GameTagDef)fieldInfo.GetValue(captureObjective);
                }

                //  TacticalFaction aliens = controller.GetFactionByCommandName("aln");
                TacticalFaction phoenix = controller.GetFactionByCommandName("px");

                /* if (relevantTag != null)
                 {
                     TFTVLogger.Always($"relevantTag: {relevantTag.name}");

                     foreach (TacticalActor actor in controller.GetFactionByCommandName("aln").TacticalActors)
                     {
                         TFTVLogger.Always($"Alien: {actor.name}");

                         foreach (BodyPartAspect bpa in actor.BodyState.GetAllBodyparts())
                         {
                             TFTVLogger.Always($"bpa: {bpa?.OwnerItem?.TacticalItemDef?.name}");

                             foreach (GameTagDef gameTagDef in bpa.OwnerItem.TacticalItemDef.Tags)
                             {
                                 TFTVLogger.Always($"Tag: {gameTagDef.name}");
                             }
                         }
                     }
                 }*/
                List<TacticalActor> enemyActors = controller.Factions
                                    .Where(f => f.GetRelationTo(phoenix) == FactionRelation.Enemy)
                                    .SelectMany(f => f.TacticalActors)
                                    .ToList();


                List<TacticalActor> relevantActors = enemyActors.
                    Where(ta =>
                    ta.IsAlive && phoenix.Vision.IsRevealed(ta)
                    && TacticalActorHasTagAnywhere(ta, relevantTag)
                    && CheckTargetIsNotToCaptureUncapturableScylla(ta, objective)
                    ).ToList().
                    Concat(phoenix.TacticalActors.Where(ta =>
                    ta.IsAlive
                    && TacticalActorHasTagAnywhere(ta, relevantTag)
                    && CheckTargetIsNotToCaptureUncapturableScylla(ta, objective)
                    && ta.Status != null && ta.Status.HasStatus<MindControlStatus>())).ToList();


                List<TacticalActor> notCapturableActors = new List<TacticalActor>();

                if (objective is ActorHasStatusFactionObjective && TFTVNewGameOptions.LimitedCaptureSetting)
                {

                    //   TFTVLogger.Always($"AircraftCaptureCapacity, ContainmentSpaceAvailable {AircraftCaptureCapacity} {ContainmentSpaceAvailable}");

                    // With what is already marked for capture counted back in: marking a target used to hide its own
                    // objective. In a base with working containment only containment counts (the aircraft's is -1 there,
                    // which hid every capture objective).
                    int availableSpace = TFTVCapturePandorans.GetTotalCaptureCapacity(controller);

                    foreach (TacticalActor tacticalActor in relevantActors)
                    {
                        int requiredSlots = CalculateCaptureSlotCost(tacticalActor.GameTags.ToList());
                        //     TFTVLogger.Always($"required slots is {requiredSlots} for {tacticalActor.name}");
                        if (requiredSlots > availableSpace)
                        {
                            notCapturableActors.Add(tacticalActor);
                        }
                    }
                }

                relevantActors.RemoveRange(notCapturableActors);

                if (relevantTag != null && relevantActors.Count > 0)
                {
                    if (objective.IsUiSummaryHidden)
                    {
                        TFTVLogger.Always($"considering summary hidden objective {objective.GetDescription()}", false);

                        TacticalActor tacticalActor = relevantActors.FirstOrDefault();

                        if (_pendingObjectivesTargets.ContainsKey(tacticalActor))
                        {
                            _pendingObjectivesTargets[tacticalActor].Add(objective);
                        }
                        else
                        {
                            _pendingObjectivesTargets.Add(tacticalActor, new List<FactionObjective>() { objective });
                        }

                        objective.IsUiHidden = false;
                        objective.IsUiSummaryHidden = false;
                        return false;
                    }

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


        [HarmonyPatch(typeof(ActorHasStatusFactionObjective), "GetTargets")] //VERIFIED
        public static class ActorHasStatusFactionObjective_GetTargets_Patch
        {
            public static bool Prefix(ActorHasStatusFactionObjective __instance, GameTagDef ____targetsGameTag, ref IEnumerable<TacticalActorBase> __result)
            {
                try
                {
                    if (__instance.Faction == null || !__instance.Level.Factions.Any(f => f.Faction.FactionDef.MatchesShortName("aln")))
                    {
                        return true;
                    }


                    if (_secondaryObjectiveDefsInPlay.Any(o => o.MissionObjectiveData.Description.LocalizationKey == __instance.Description.LocalizationKey)
                        && ____targetsGameTag is ItemTypeTagDef)
                    {
                        List<TacticalActorBase> allValidTargets = new List<TacticalActorBase>();

                        foreach (TacticalActor tacticalActor in __instance.Level.GetFactionByCommandName("aln").TacticalActors.Where(ta => ta.IsAlive && ta.Status != null).Concat
                            (__instance.Level.GetFactionByCommandName("px").TacticalActors.Where(ta => ta.IsAlive && ta.Status != null && ta.Status.HasStatus<MindControlStatus>())))
                        {
                            if (TacticalActorHasTagAnywhere(tacticalActor, ____targetsGameTag))
                            {
                                allValidTargets.Add(tacticalActor);
                            }
                        }

                        __result = allValidTargets;

                        return false;
                    }

                    return true;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        private static FactionObjectiveState CaptureObjectiveWinEvaluate(ActorHasStatusFactionObjective objective)
        {
            try
            {

                if (!objective.Faction.HasTacActorsThatCanWin() && !objective.Faction.HasUndeployedTacActors())
                {
                    return FactionObjectiveState.Failed;
                }

                List<TacticalActor> targets = new List<TacticalActor>();

                FieldInfo fieldInfo = typeof(ActorHasStatusFactionObjective).GetField("_targetsGameTag", BindingFlags.Instance | BindingFlags.NonPublic);

                GameTagDef targetTag = fieldInfo.GetValue(objective) as GameTagDef;


                foreach (TacticalActor tacticalActor in objective.Level.GetFactionByCommandName("aln").TacticalActors.Where(ta => ta.IsAlive && ta.Status != null).
                    Concat(objective.Level.GetFactionByCommandName("px").TacticalActors.Where(ta => ta.IsAlive && ta.Status != null && ta.Status.HasStatus<MindControlStatus>())))
                {
                    if (TacticalActorHasTagAnywhere(tacticalActor, targetTag))
                    {
                        targets.Add(tacticalActor);
                    }
                }

                if (!targets.Any())
                {
                    TFTVLogger.Always($"returning fail state for {objective.Description.Localize()}");
                    return FactionObjectiveState.Failed;
                }

                if (targets.Any((TacticalActorBase x) => x.Status.HasStatus<ParalysedStatus>() && (CaptureTacticalWidget.CaptureUI == null || CaptureTacticalWidget.CaptureUI.capturedAliens.Contains(x))))
                {
                    TFTVLogger.Always($"returning achieved state for {objective.Description.Localize()}");
                    return FactionObjectiveState.Achieved;
                }

                TFTVLogger.Always($"returning inprogress state for {objective.Description.Localize()}");
                return FactionObjectiveState.InProgress;
            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }

        private static void ShowObjectiveCompletePanel(FactionObjective objective)
        {
            try
            {
                //  TFTVLogger.Always($"ShowObjectiveCompletePanel Running");

                if ((objective is KillActorFactionObjective || objective is KillActorAlienBaseFactionObjective) && objective.State == FactionObjectiveState.Achieved)
                {
                    // TFTVLogger.Always($"{objective.GetDescription()} {objective.State}");

                    var targets = GetTargetsForObjective(objective, false, false);

                    if (targets == null)
                    {
                        return;
                    }

                    TacticalActor target = targets.FirstOrDefault();

                    if (target == null)
                    {
                        return;
                    }

                    ClassTagDef scyllaTag = DefCache.GetDef<ClassTagDef>("Queen_ClassTagDef");

                    if (_secondaryObjectiveDefsInPlay.Any(def => def.MissionObjectiveData.Description.LocalizationKey == _killScylla.MissionObjectiveData.Description.LocalizationKey)
                        && target.HasGameTag(scyllaTag) && objective.Description.LocalizationKey != _killScylla.MissionObjectiveData.Description.LocalizationKey)
                    {
                        TFTVLogger.Always($"not announcing {objective.Description.Localize()}");
                        return;

                    }

                    target.TacticalActorView.DoCameraChase(true);

                    string descriptionToAdd = objective.GetDescription().ToUpper();
                    bool isRevenant = false;

                    if (IsKillOrCaptureRevenantObjective(objective))
                    {
                        descriptionToAdd = GetTextForRevenantObjective(objective);
                    }

                    List<string> description = new List<string>() { descriptionToAdd };

                    CreateSecondaryObjectiveAnnouncement(description, target.ViewElementDef.SmallIcon, isRevenant, true);

                }
            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }

        private static bool TacticalActorHasTagAnywhere(TacticalActor ta, GameTagDef relevantTag)
        {
            try
            {
                List<GameTagDef> excludTags = new List<GameTagDef>() { DefCache.GetDef<GameTagDef>("SentinelTerror_ClassTagDef"), DefCache.GetDef<GameTagDef>("SentinelMist_ClassTagDef") };


                if (!ta.GameTags.Any(t => excludTags.Contains(t)) && (ta.HasGameTag(relevantTag)
                        || ta.Equipments.GetWeapons().Any(w => w.WeaponDef.Tags.Contains(relevantTag))
                        || ta.BodyState.GetAllBodyparts().Any(b => b.OwnerItem.TacticalItemDef.Tags.Contains(relevantTag))))
                {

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


        private static bool CheckCaptureObjectiveCompleted(ActorHasStatusFactionObjective captureObjective)
        {
            try
            {
                TacticalFaction alienFaction = captureObjective.Faction.TacticalLevel.GetFactionByCommandName("aln");

                var captureTargetsGameTagField = AccessTools.Field(typeof(ActorHasStatusFactionObjective), "_targetsGameTag");

                GameTagDef captureTag = (GameTagDef)captureTargetsGameTagField.GetValue(captureObjective);




                if (!alienFaction.TacticalActors.Any(ta => TacticalActorHasTagAnywhere(ta, captureTag)
                && !ta.IsEvacuated && ta.Status != null
                && ta.Status.HasStatus<ParalysedStatus>()))
                {
                    return false;
                }

                List<TacticalActor> eligibleAliens = alienFaction.TacticalActors.Where(ta => TacticalActorHasTagAnywhere(ta, captureTag)
                && !ta.IsEvacuated && ta.Status != null
                && ta.Status.HasStatus<ParalysedStatus>()).ToList();

                if (CaptureTacticalWidget.CaptureUI == null)
                {
                    return true;
                }
                else if (eligibleAliens.Any(ta => CaptureTacticalWidget.CaptureUI.capturedAliens.Contains(ta)))
                {
                    return true;
                }
                else
                {
                    return false;
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }


        [HarmonyPatch(typeof(ActorHasStatusFactionObjective), "EvaluateObjective")] //VERIFIED
        public static class ActorHasStatusFactionObjective_EvaluateObjective_Patch
        {
            public static void Postfix(ActorHasStatusFactionObjective __instance, ref FactionObjectiveState __result)
            {
                try
                {
                    if (_secondaryObjectiveDefsInPlay.Any(o =>
                    o.MissionObjectiveData.Description.LocalizationKey == __instance.Description.LocalizationKey) && __result == FactionObjectiveState.Failed)
                    {
                        // TFTVLogger.Always($"{__instance.GetDescription()} {__result}");

                        if (CheckCaptureObjectiveCompleted(__instance))
                        {
                            __result = FactionObjectiveState.Achieved;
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


        /// <summary>
        /// The battle summary lists only objectives that are not IsUiSummaryHidden, and its TOTAL adds up only the
        /// listed ones, but every achieved objective pays out. TFTV's secondary objectives are summary-hidden (so a
        /// failed one does not clutter it), so one that was achieved gave XP the summary never showed. List the
        /// achieved ones that reward something.
        /// </summary>
        [HarmonyPatch(typeof(UIModuleBattleSummary), "GetShowFactionObjectives")]
        public static class UIModuleBattleSummary_GetShowFactionObjectives_RewardedHidden_Patch
        {
            public static void Postfix(TacticalFaction faction, ref IList<FactionObjective> __result)
            {
                try
                {
                    if (faction?.Objectives == null || __result == null)
                    {
                        return;
                    }

                    IList<FactionObjective> listed = __result;
                    List<FactionObjective> rewardedHidden = faction.Objectives
                        .Where(objective => objective.IsUiSummaryHidden
                            && objective.State == FactionObjectiveState.Achieved
                            && (objective.GetActualExperienceReward() > 0 || objective.GetActualSkillPointsReward() > 0)
                            && !listed.Contains(objective))
                        .ToList();

                    if (rewardedHidden.Count == 0)
                    {
                        return;
                    }

                    List<FactionObjective> shown = __result.ToList();
                    shown.AddRange(rewardedHidden);
                    __result = shown;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(FactionObjective), nameof(FactionObjective.Evaluate))]
        public static class FactionObjective_Evaluate_Patch
        {
            public static bool Prefix(FactionObjective __instance, out FactionObjectiveState __state)
            {
                try
                {
                    // Capture the initial state before Evaluate runs
                    __state = __instance.State;

                    // TFTVLogger.Always($"Objective {__instance.Description.Localize()} state {__instance.State}");

                    if (__instance.Faction != null && __instance.Faction.State == TacFactionState.Won)
                    {
                        TFTVLogger.Always($"Objective {__instance.Description.Localize()} state {__instance.State}");

                        if (__instance is ActorHasStatusFactionObjective captureObjective &&
                                _secondaryObjectiveDefsInPlay.Any(o => o.MissionObjectiveData.Description.LocalizationKey == __instance.Description.LocalizationKey))
                        {
                            TFTVLogger.Always($"Got here and examining {__instance.Description.Localize()}");

                            if (!CheckCaptureObjectiveCompleted(captureObjective))
                            {
                                TFTVLogger.Always($"Objective {__instance.Description.Localize()} should fail!");
                                return false;
                            }
                        }
                        else if (__instance is KillActorFactionObjective killObjective &&
                               _secondaryObjectiveDefsInPlay.Any(o => o.MissionObjectiveData.Description.LocalizationKey == __instance.Description.LocalizationKey))
                        {
                            // TFTVLogger.Always($"Not going to evaluate {__instance.Description.Localize()}");
                            TFTVLogger.Always($"Got here and examining {__instance.Description.Localize()}");
                            var killTargetsGameTagField = AccessTools.Field(typeof(KillActorFactionObjective), "_killTargetsGameTag");

                            GameTagDef killTag = (GameTagDef)killTargetsGameTagField.GetValue(killObjective);

                            if (!CheckIfActorDeadNotEvaced(__instance.Faction.TacticalLevel, killTag))
                            {
                                TFTVLogger.Always($"Objective {__instance.Description.Localize()} should fail!");
                                return false;
                            }
                        }


                    }

                    return true;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }

            }

            public static void Postfix(FactionObjective __instance, ref FactionObjectiveState __result, FactionObjectiveState __state)
            {
                try
                {
                    if (__instance is EvacuateFactionObjective && __instance.State == FactionObjectiveState.Achieved)
                    {
                        TFTVLogger.Always($"EvacuateFactionObjective: Objective {__instance.Description.Localize()} state {__instance.State}");

                        foreach (FactionObjective factionObjective in __instance.Faction.Objectives)
                        {
                            //  TFTVLogger.Always($"examining in Postfix  {factionObjective?.Description?.Localize()}");

                            if (factionObjective is KillActorFactionObjective killObjective2 &&
                                _secondaryObjectiveDefsInPlay.Any(o => o.MissionObjectiveData.Description.LocalizationKey == killObjective2.Description.LocalizationKey))
                            {
                                // TFTVLogger.Always($"Evac! Got here and examining {factionObjective.Description.Localize()}");

                                var killTargetsGameTagField = AccessTools.Field(typeof(KillActorFactionObjective), "_killTargetsGameTag");

                                GameTagDef killTag = (GameTagDef)killTargetsGameTagField.GetValue(killObjective2);

                                if (CheckIfActorDeadNotEvaced(__instance.Faction.TacticalLevel, killTag))
                                {
                                    var property = typeof(FactionObjective).GetProperty("State", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                                    property.SetValue(killObjective2, FactionObjectiveState.Achieved);

                                    TFTVLogger.Always($"Objective {killObjective2.Description.Localize()} should succeed, state is {killObjective2.State}");

                                }
                            }
                        }
                    }


                    ModifySecondaryObjectivesEvaluateBehavior(__instance, ref __result, __state);
                    // TFTVVanillaFixes.ModifyVehicleRescueEvaluateBehavior(__instance, ref __result);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }
        }

        public static void ModifySecondaryObjectivesEvaluateBehavior(FactionObjective __instance, ref FactionObjectiveState __result, FactionObjectiveState __state)
        {
            try
            {


                if (__instance.Faction != null &&
                    __instance.Level.Factions.Any(f => f.Faction.FactionDef.MatchesShortName("aln")))
                {


                    if (__state != FactionObjectiveState.Achieved)
                    {
                        ShowObjectiveCompletePanel(__instance);
                    }

                    if (__instance.Faction != null && __instance.Faction.State == TacFactionState.Won)

                    {
                        if (__instance is ActorHasStatusFactionObjective captureObjective &&
                            _secondaryObjectiveDefsInPlay.Any(o => o.MissionObjectiveData.Description.LocalizationKey == __instance.Description.LocalizationKey))
                        {
                            TFTVLogger.Always($"{__instance.Description.Localize()} Initial State: {__state}, faction state: {__instance.Faction.State}");

                            if (__instance.Faction.State == TacFactionState.Won)
                            {
                                // Check if this specific objective should be marked as Achieved
                                __result = CaptureObjectiveWinEvaluate(captureObjective);
                            }

                            if (__result == FactionObjectiveState.Failed)
                            {
                                __result = FactionObjectiveState.InProgress;
                            }
                        }
                        else if (__instance is KillActorFactionObjective killObjective &&
                            _secondaryObjectiveDefsInPlay.Any(o => o.MissionObjectiveData.Description.LocalizationKey == __instance.Description.LocalizationKey))
                        {

                            if (__instance.Faction.State == TacFactionState.Won)
                            {
                                TFTVLogger.Always($"Got here and examining {__instance.Description.Localize()}");
                                var killTargetsGameTagField = AccessTools.Field(typeof(KillActorFactionObjective), "_killTargetsGameTag");

                                GameTagDef killTag = (GameTagDef)killTargetsGameTagField.GetValue(killObjective);

                                if (CheckIfActorDeadNotEvaced(__instance.Faction.TacticalLevel, killTag))
                                {
                                    TFTVLogger.Always($"Objective {__instance.Description.Localize()} achieved!");
                                    __result = FactionObjectiveState.Achieved;
                                }
                                else
                                {
                                    TFTVLogger.Always($"Objective {__instance.Description.Localize()} should fail!");
                                    __result = FactionObjectiveState.Failed;
                                }

                            }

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

        private static bool CheckIfActorDeadNotEvaced(TacticalLevelController controller, GameTagDef killTag)
        {
            try
            {
                //TacticalFaction alienFaction = controller.GetFactionByCommandName("aln");

                List<TacticalActor> enemyActors = controller.Factions
                                    .Where(f => f.GetRelationTo(controller.GetFactionByCommandName("px")) == FactionRelation.Enemy)
                                    .SelectMany(f => f.TacticalActors)
                                    .ToList();

                TFTVLogger.Always($"paralyzed enemy actor with killTag? " +
                    $"{enemyActors.Any(ta => ta.HasGameTag(killTag) && !ta.IsEvacuated && (ta.IsDead || ta.Status != null && ta.Status.HasStatus<ParalysedStatus>()))}");

                return enemyActors.Any(ta => ta.HasGameTag(killTag) && !ta.IsEvacuated && (ta.IsDead || ta.Status != null && ta.Status.HasStatus<ParalysedStatus>()));

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }

        public static void InitObjectivesTFTV(UIModuleObjectives __instance)
        {
            try
            {
                // "Kill the Scylla" or, for an unidentified Scylla (Harsh Attrition), "Kill the Pandoran monstrosity".
                TFTVHarshAttrition.PandoranVariance.RefreshKillScyllaObjectiveText();

                if (_secondaryObjectives == null)
                {
                    CreateSecondaryObjectivesWidget(__instance);
                }

                TacticalLevelController tacticalLevelController = GameUtl.CurrentLevel().GetComponent<TacticalLevelController>();
                // Get the objectives from the context
                ObjectivesManager objectives = tacticalLevelController.CurrentFaction.Objectives;

                objectives.Evaluate();

                // Separate primary and secondary objectives
                List<FactionObjective> primaryObjectives = objectives.Where(p => !p.IsUiHidden && !IsSecondaryObjective(p)).ToList();
                List<FactionObjective> secondaryObjectives = objectives.Where(p => IsSecondaryObjective(p) && IsRelevantObjective(p)).ToList();

                RunPendingObjectives();

                if (secondaryObjectives.Count == 0)
                {
                    _secondaryObjectivesTitle.gameObject.SetActive(false);
                }
                else
                {
                    _secondaryObjectivesTitle.gameObject.SetActive(true);
                }

                // Update primary objectives
                UIUtil.EnsureActiveComponentsInContainer(__instance.ObjectivesContainer, __instance.ObjectivePrefab, primaryObjectives, (element, objective) =>
                {
                    element.SetObjective(objective);
                });

                // Update secondary objectives
                UIUtil.EnsureActiveComponentsInContainer(_secondaryObjectives, __instance.ObjectivePrefab, secondaryObjectives, (element, objective) =>
                {
                    element.SetObjective(objective);
                });



                // FailsafeRestoreUI();
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }



        }

        private static void CreateSecondaryObjectivesWidget(UIModuleObjectives moduleObjectives)
        {
            try
            {
                TacticalLevelController controller = GameUtl.CurrentLevel().GetComponent<TacticalLevelController>();
                UIModuleNavigation uIModuleNavigation = controller.View.TacticalModules.NavigationModule;

                Resolution resolution = Data.GameResolution;
                float resolutionFactorWidth = (float)resolution.width / 1920f;
                float resolutionFactorHeight = (float)resolution.height / 1080f;

                Transform primaryObjectivesContainer = moduleObjectives.ObjectivesContainer;
                Vector3 primaryPosition = primaryObjectivesContainer.position;

                //   TFTVLogger.Always($"primaryPosition: {primaryPosition}");

                _secondaryObjectivesTitle = UnityEngine.Object.Instantiate(moduleObjectives.transform.Find("Objectives_Text"), uIModuleNavigation.transform);
                _secondaryObjectivesTitle.position = new Vector3(144 * resolutionFactorWidth, 900 * resolutionFactorHeight, 0.0f);

                _secondaryObjectives = UnityEngine.Object.Instantiate(moduleObjectives.ObjectivesContainer, _secondaryObjectivesTitle);

                //  TFTVLogger.Always($"_secondaryObjectives.GetComponent<RectTransform>().position: {_secondaryObjectives.GetComponent<RectTransform>().position}" +
                //      $"_secondaryObjectives.GetComponent<RectTransform>().anchoredPosition: {_secondaryObjectives.GetComponent<RectTransform>().anchoredPosition}");



                _secondaryObjectives.GetComponent<RectTransform>().position = new Vector3(primaryPosition.x, _secondaryObjectivesTitle.position.y + 35 * resolutionFactorHeight, 0);

                // _secondaryObjectives.transform.position = new Vector3(primaryPosition.x, primaryPosition.y - 50 * resolutionFactorHeight, primaryPosition.z);

                foreach (Component component in _secondaryObjectives.GetComponentsInChildren<Component>())
                {
                    if (component is Image image && image.name.Equals("Image"))
                    {
                        image.color = new Color(0, 0, 0, 0);
                    }

                    //  TFTVLogger.Always($"{component.name} {component.GetType()}");
                }


                foreach (Component component in _secondaryObjectivesTitle.GetComponents<Component>())
                {
                    if (component is Localize localize)
                    {
                        localize.enabled = false;
                    }
                    if (component is Text text)
                    {
                        /*   GlowEffect glowEffect = component.gameObject.AddComponent<GlowEffect>();
                           //  TFTVLogger.Always($"glowEffect==null? {glowEffect == null}");
                           glowEffect.Start();*/

                        text.font = moduleObjectives.ObjectivePrefab.GetComponentInChildren<Text>().font;
                        text.text = TFTVCommonMethods.ConvertKeyToString("TFTV_KEY_SECONDARY_OBJECTIVES");
                    }
                    if (component is UIColorController colorController)
                    {
                        colorController.Enabled = false;
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }


        public static void VerifyObjectiveListUIPrefix(UIModuleObjectives uIModulesObjectives, TacticalViewContext Context)
        {
            try
            {
                // While the deployment phase holds the other sides back, no enemy is on the map yet, and the
                // Revenant is only made at turn 0, after DEPLOY. Removing "never relevant" kill objectives now
                // would drop every one of them (kill the Revenant, kill the Scylla) for the whole mission.
                // The release resets the view, which runs this again with everyone on the map.
                if (TFTVPlayerDeploymentPhase.IsPending(Context.LevelController))
                {
                    return;
                }

                ObjectivesManager objectives = Context.LevelController.CurrentFaction.Objectives;

                List<FactionObjective> objectivesToRemove = new List<FactionObjective>();

                foreach (FactionObjective factionObjective in objectives)
                {
                    if (IsSecondaryObjective(factionObjective) && IsNeverRelevantObjective(factionObjective))
                    {
                        objectivesToRemove.Add(factionObjective);
                    }
                }

                foreach (FactionObjective factionObjective1 in objectivesToRemove)
                {
                    objectives.Remove(factionObjective1);

                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }

    }

}
