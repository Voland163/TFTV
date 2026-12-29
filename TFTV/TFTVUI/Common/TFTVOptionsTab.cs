using Base.Core;
using Base.UI;
using Base.UI.MessageBox;
using HarmonyLib;
using PhoenixPoint.Common.View.ViewControllers;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Geoscape.View.ViewControllers;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TFTV.TFTVUI.Common
{
    /// <summary>
    /// Adds a TFTV tab to the game's options screen (title screen, geoscape and tactical pause menus all share
    /// UIModuleOptionsSubmenu), so TFTV's settings can be changed without going back to the title screen's mod
    /// settings.
    ///
    /// The tab button and the panel are copies of the vanilla Gameplay ones, so they look and navigate like the
    /// other tabs; the rows are copies of the Gameplay panel's toggle row and arrow picker row. The panel starts
    /// with a row of sub-tab buttons (one per page) and ends with a description line that shows what the hovered
    /// setting does. Every change is saved and applied at once.
    /// </summary>
    internal static class TFTVOptionsTab
    {
        internal static readonly MethodInfo SetActivePanelMethod = AccessTools.Method(typeof(UIModuleOptionsSubmenu), "SetActivaPanel");

        [HarmonyPatch(typeof(UIModuleOptionsSubmenu), nameof(UIModuleOptionsSubmenu.Init))]
        internal static class UIModuleOptionsSubmenu_Init_TFTVTab_Patch
        {
            private static void Postfix(UIModuleOptionsSubmenu __instance)
            {
                try
                {
                    TFTVOptionsPanel panel = TFTVOptionsPanel.EnsureBuilt(__instance);
                    panel?.RefreshAll();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }

    /// <summary>
    /// Keeps the TFTV tab in the options category list's controller navigation. The list belongs to a holder on
    /// OptionsCategories that may build or rebuild its element list after the tab was added, so this checks
    /// a few times a second while the tab is on screen and splices the tab in after the last vanilla tab.
    /// </summary>
    internal sealed class TFTVOptionsTabNavKeeper : MonoBehaviour
    {
        internal UINavigationalElementsHolder Holder;
        internal Selectable Tab;
        internal Selectable After;
        internal ButtonTabbingController Tabbing;
        private float _next;
        private bool _logged;

        private void OnEnable()
        {
            _logged = false;
            _next = 0f;
        }

        private void Update()
        {
            if (Time.unscaledTime < _next)
            {
                return;
            }

            _next = Time.unscaledTime + 0.25f;
            try
            {
                if (Holder == null || Tab == null || After == null)
                {
                    return;
                }

                // The category holder lists OptionsCategories' children itself (no containers, no fixed list), so
                // a refresh picks the tab up and relinks the column.
                if (!Holder.Contains(Tab))
                {
                    Holder.RefreshInteractableList();
                }

                // Up/down in the column follows the buttons' explicit links: hang the tab under the last vanilla tab.
                Navigation after = After.navigation;
                if (after.selectOnDown != Tab)
                {
                    Selectable below = after.selectOnDown;
                    after.mode = Navigation.Mode.Explicit;
                    after.selectOnDown = Tab;
                    After.navigation = after;

                    Navigation tab = Tab.navigation;
                    tab.mode = Navigation.Mode.Explicit;
                    tab.selectOnUp = After;
                    tab.selectOnDown = below != Tab ? below : null;
                    tab.selectOnLeft = after.selectOnLeft;
                    tab.selectOnRight = after.selectOnRight;
                    Tab.navigation = tab;

                    if (below != null && below != Tab)
                    {
                        Navigation b = below.navigation;
                        if (b.selectOnUp == After)
                        {
                            b.selectOnUp = Tab;
                            below.navigation = b;
                        }
                    }
                }

                if (!_logged)
                {
                    _logged = true;
                    List<string> names = new List<string>();
                    foreach (Selectable sel in Holder.InteractiveList ?? new List<Selectable>())
                    {
                        names.Add(sel != null ? sel.name : "null");
                    }

                    List<string> tabs = new List<string>();
                    foreach (PhoenixGeneralButton b in Tabbing != null && Tabbing.TabbingList != null ? Tabbing.TabbingList : new PhoenixGeneralButton[0])
                    {
                        tabs.Add(b != null ? b.name : "null");
                    }

                    TFTVLogger.Always($"[TFTV options tab] category nav: holder contains tab {Holder.Contains(Tab)}, root {Holder.IsRoot}, mode {Holder.NavigationMode}, layer {Holder.NavigationLayer}, nav controller {(Holder.GlobalNavigation != null ? "set" : "null")}, list [{string.Join(", ", names)}]; tabbing in global nav {Tabbing?.UseInGlobalNavigation}, input {Tabbing?.InputMode}, list [{string.Join(", ", tabs)}]");
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                enabled = false;
            }
        }
    }

    /// <summary>Shows the hovered row's description at the bottom of the TFTV panel.</summary>
    internal sealed class TFTVOptionsRowHover : MonoBehaviour, IPointerEnterHandler
    {
        internal TFTVOptionsPanel Panel;
        internal TFTVOption Option;

        public void OnPointerEnter(PointerEventData eventData)
        {
            Panel?.ShowDescription(Option);
        }
    }

    internal sealed class TFTVOptionsPanel : MonoBehaviour, ISubmenu
    {
        private const float DescriptionHeight = 150f;
        /// <summary>Space between the bottom of the list and the description.</summary>
        private const float DescriptionGap = 45f;
        /// <summary>_page value for the overview: restore defaults and the list of changed settings.</summary>
        private const int Overview = -1;
        private static readonly Color HeaderColor = new Color(1f, 0.62f, 0.18f);
        private const string PickerTitleName = "TFTVPickerTitle";

        private sealed class Row
        {
            internal TFTVOption Option;
            internal GameObject Go;
            internal Text Label;
            internal Toggle Toggle;
            internal ArrowPickerController Picker;
            internal float[] Values;
        }

        private UIModuleOptionsSubmenu _submenu;
        private PhoenixGeneralButton _tabButton;
        private ButtonTabbingController _tabbing;
        private bool _navLogged;
        private readonly List<GameObject> _pageMarkers = new List<GameObject>();
        private Transform _content;
        private GameObject _toggleTemplate;
        private GameObject _pickerTemplate;
        private GameObject _buttonTemplate;
        private Text _description;
        private Text _tabText;
        private readonly List<TFTVOptionsPage> _pages = new List<TFTVOptionsPage>();
        private readonly List<List<Row>> _pageRows = new List<List<Row>>();
        private readonly List<PhoenixGeneralButton> _pageButtons = new List<PhoenixGeneralButton>();
        private readonly List<Text> _pageButtonTexts = new List<Text>();
        private Color _pageTextColor = Color.white;
        private int _page = Overview;
        private readonly List<GameObject> _overviewRows = new List<GameObject>();
        private PhoenixGeneralButton _restoreButton;
        private Text _changedText;
        private LayoutElement _changedLayout;
        private bool _refreshing;

        // ------------------------------------------------------------------ ISubmenu

        public void Init()
        {
        }

        public void Deinit()
        {
        }

        public void Show()
        {
            gameObject.SetActive(true);
            SetTabSelected(true);
            RefreshAll();
            SelectPage(Overview);
        }

        public void Hide()
        {
            gameObject.SetActive(false);
            SetTabSelected(false);
        }

        /// <summary>The selected look of the category tabs comes from their tabbing controller (IsSelected).</summary>
        private void SetTabSelected(bool selected)
        {
            try
            {
                if (_tabButton == null)
                {
                    return;
                }

                if (selected && _tabbing != null && _tabbing.SelectedButton != _tabButton)
                {
                    // Refreshes every tab in the list: the one shown before loses its selected look.
                    _tabbing.SelectedButton = _tabButton;
                }

                _tabButton.IsSelected = selected;
                _tabButton.ResetButtonAnimations();
                _tabButton.UpdateColorElements();
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        // ------------------------------------------------------------------ building

        internal static TFTVOptionsPanel EnsureBuilt(UIModuleOptionsSubmenu submenu)
        {
            if (submenu == null)
            {
                return null;
            }

            TFTVOptionsPanel existing = submenu.GetComponentInChildren<TFTVOptionsPanel>(true);
            if (existing != null)
            {
                return existing;
            }

            UIModuleGameplayOptionsPanel gameplay = submenu.GameplayOptionsPanel;
            if (gameplay == null || submenu.PanelButtons == null || submenu.PanelButtons.Count < 4)
            {
                TFTVLogger.Always("[TFTV options tab] the options screen is not laid out as expected; no TFTV tab");
                return null;
            }

            GameObject source = gameplay.gameObject;
            bool sourceActive = source.activeSelf;
            source.SetActive(false);
            GameObject panelGo;
            try
            {
                panelGo = Instantiate(source, source.transform.parent);
            }
            finally
            {
                source.SetActive(sourceActive);
            }

            panelGo.name = "UIScrollView_TFTVOptions";
            DestroyImmediate(panelGo.GetComponent<UIModuleGameplayOptionsPanel>());
            TFTVOptionsPanel panel = panelGo.AddComponent<TFTVOptionsPanel>();
            if (!panel.Build(submenu, gameplay))
            {
                DestroyImmediate(panelGo);
                return null;
            }

            return panel;
        }

        private bool Build(UIModuleOptionsSubmenu submenu, UIModuleGameplayOptionsPanel gameplay)
        {
            _submenu = submenu;

            ScrollRect scroll = GetComponent<ScrollRect>();
            ScrollRect sourceScroll = gameplay.GetComponent<ScrollRect>();
            if (scroll == null || scroll.content == null || sourceScroll == null || sourceScroll.content == null)
            {
                TFTVLogger.Always("[TFTV options tab] the Gameplay panel has no scroll content; no TFTV tab");
                return false;
            }

            _content = scroll.content;

            // Templates come from the live Gameplay panel, kept under an inactive holder in the TFTV panel.
            GameObject templates = new GameObject("TFTVTemplates", typeof(RectTransform));
            templates.SetActive(false);
            templates.transform.SetParent(transform, false);

            Toggle sourceToggle = gameplay.EnableContextHelpHints ?? gameplay.ShowDetailedUIInfo ?? gameplay.FreeRotationCameraToggle;
            Transform toggleRow = RowOf(sourceToggle != null ? sourceToggle.transform : null, sourceScroll.content);
            Transform pickerRow = RowOf(gameplay.AnimationSpeedPicker != null ? gameplay.AnimationSpeedPicker.transform : null, sourceScroll.content);
            if (toggleRow == null)
            {
                TFTVLogger.Always("[TFTV options tab] no toggle row on the Gameplay panel to copy; no TFTV tab");
                return false;
            }

            _toggleTemplate = Instantiate(toggleRow.gameObject, templates.transform);
            _toggleTemplate.name = "TFTVToggleRow";
            _toggleTemplate.SetActive(true);
            StripLocalization(_toggleTemplate);

            if (pickerRow != null)
            {
                _pickerTemplate = Instantiate(pickerRow.gameObject, templates.transform);
                _pickerTemplate.name = "TFTVPickerRow";
                _pickerTemplate.SetActive(true);
                // Its title is found again by name: the Localize the picker points at is stripped below.
                ArrowPickerController templatePicker = _pickerTemplate.GetComponentInChildren<ArrowPickerController>(true);
                if (templatePicker != null && templatePicker.Title != null)
                {
                    templatePicker.Title.gameObject.name = PickerTitleName;
                }

                StripLocalization(_pickerTemplate);
            }
            else
            {
                TFTVLogger.Always("[TFTV options tab] no arrow picker row on the Gameplay panel; number settings shown as text only");
            }

            Transform textButton = FindDeep(_toggleTemplate.transform, "UIButton_Text");
            if (textButton != null && textButton.GetComponent<PhoenixGeneralButton>() != null)
            {
                _buttonTemplate = Instantiate(textButton.gameObject, templates.transform);
                _buttonTemplate.name = "TFTVPageButton";
            }

            // The copied Gameplay rows go: this panel is filled from scratch.
            List<Transform> oldRows = new List<Transform>();
            foreach (Transform child in _content)
            {
                oldRows.Add(child);
            }

            foreach (Transform child in oldRows)
            {
                child.SetParent(null, false);
                DestroyImmediate(child.gameObject);
            }

            BuildDescription(scroll);
            BuildTabButton();

            List<TFTVOptionsPage> pages = TFTVOptionsTabRows.BuildPages();
            _pages.Add(TFTVOptionsTabRows.BuildAllPage(pages));
            _pages.AddRange(pages);
            BuildPageButtons();
            BuildOverview();
            foreach (TFTVOptionsPage page in _pages)
            {
                List<Row> rows = new List<Row>();
                foreach (TFTVOption option in page.Options)
                {
                    Row row = BuildRow(option);
                    if (row != null)
                    {
                        rows.Add(row);
                    }
                }

                _pageRows.Add(rows);
            }

            gameObject.SetActive(false);
            SelectPage(Overview);
            TFTVLogger.Always($"[TFTV options tab] built: {_pages.Count} pages, picker row {(_pickerTemplate != null ? "found" : "missing")}, page buttons {(_buttonTemplate != null ? "found" : "missing")}, navigation holder {(GetComponentInChildren<UINavigationalElementsHolder>(true) != null ? "found" : "missing")}");
            return true;
        }

        private static Transform RowOf(Transform t, Transform content)
        {
            while (t != null && t.parent != content)
            {
                t = t.parent;
            }

            return t;
        }

        private static Transform FindDeep(Transform root, string name)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                {
                    return t;
                }
            }

            return null;
        }

        /// <summary>The copies keep their Localize components otherwise, which would put the vanilla text back.</summary>
        private static void StripLocalization(GameObject go)
        {
            foreach (I2.Loc.Localize localize in go.GetComponentsInChildren<I2.Loc.Localize>(true))
            {
                DestroyImmediate(localize);
            }
        }

        private void BuildTabButton()
        {
            PhoenixGeneralButton source = _submenu.PanelButtons[3];
            PhoenixGeneralButton last = _submenu.PanelButtons[_submenu.PanelButtons.Count - 1];
            GameObject tabGo = Instantiate(source.gameObject, source.transform.parent);
            tabGo.name = "UITab_TFTVOptionsButton";
            tabGo.transform.SetSiblingIndex(last.transform.GetSiblingIndex() + 1);
            StripLocalization(tabGo);
            tabGo.SetActive(true);

            _tabButton = tabGo.GetComponent<PhoenixGeneralButton>();
            _tabButton.IsSelected = false;
            _tabButton.PointerClicked = null;
            _tabButton.PointerClicked += OnTabClicked;

            foreach (Text text in tabGo.GetComponentsInChildren<Text>(true))
            {
                text.text = "TFTV";
                _tabText = _tabText ?? text;
            }

            // Bumpers cycle through the category tabs' ButtonTabbingController (on OptionsCategories).
            _tabbing = source.TabbingControl != null ? source.TabbingControl : source.transform.parent.GetComponent<ButtonTabbingController>();
            if (_tabbing != null)
            {
                _tabButton.TabbingControl = _tabbing;
                bool listed = false;
                foreach (PhoenixGeneralButton b in _tabbing.TabbingList ?? new PhoenixGeneralButton[0])
                {
                    listed |= b == _tabButton;
                }

                if (!listed)
                {
                    _tabbing.AddTabbingMember(_tabButton);
                }
            }

            // The stick / D-pad moves through the category list's holder.
            UINavigationalElementsHolder categories = source.transform.parent.GetComponent<UINavigationalElementsHolder>();
            if (categories != null && _tabButton.BaseButton != null && last.BaseButton != null)
            {
                TFTVOptionsTabNavKeeper keeper = tabGo.AddComponent<TFTVOptionsTabNavKeeper>();
                keeper.Holder = categories;
                keeper.Tab = _tabButton.BaseButton;
                keeper.After = last.BaseButton;
                keeper.Tabbing = _tabbing;
            }

            TFTVLogger.Always($"[TFTV options tab] category tabbing controller {(_tabbing != null ? "found" : "missing")} (vanilla tab linked: {source.TabbingControl != null}), category holder {(categories != null ? "found" : "missing")}");

            _submenu.PanelButtons.Add(_tabButton);
            _tabButton.ResetButtonAnimations();
            _tabButton.UpdateColorElements();
        }

        private void OnTabClicked()
        {
            try
            {
                TFTVOptionsTab.SetActivePanelMethod.Invoke(_submenu, new object[] { this });
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private void BuildDescription(ScrollRect scroll)
        {
            if (scroll.viewport != null)
            {
                scroll.viewport.offsetMin += new Vector2(0f, DescriptionHeight + DescriptionGap);
            }

            if (scroll.verticalScrollbar != null)
            {
                RectTransform bar = (RectTransform)scroll.verticalScrollbar.transform;
                bar.offsetMin += new Vector2(0f, DescriptionHeight + DescriptionGap);
            }

            Text labelSource = FindLabel(_toggleTemplate, null);
            if (labelSource == null)
            {
                return;
            }

            GameObject go = Instantiate(labelSource.gameObject, transform);
            go.name = "TFTVOptionDescription";
            go.SetActive(true);
            RectTransform rect = (RectTransform)go.transform;
            rect.anchorMin = new Vector2(0f, 0f);
            rect.anchorMax = new Vector2(1f, 0f);
            rect.pivot = new Vector2(0.5f, 0f);
            rect.anchoredPosition = new Vector2(0f, 10f);
            rect.sizeDelta = new Vector2(-80f, DescriptionHeight - 10f);

            _description = go.GetComponent<Text>();
            _description.alignment = TextAnchor.UpperLeft;
            _description.horizontalOverflow = HorizontalWrapMode.Wrap;
            _description.verticalOverflow = VerticalWrapMode.Truncate;
            _description.resizeTextForBestFit = true;
            _description.resizeTextMaxSize = _description.fontSize;
            _description.resizeTextMinSize = Math.Max(12, _description.fontSize / 2);
            _description.raycastTarget = false;
            _description.text = "";
        }

        /// <summary>The row's own label: an active text directly under the row, outside its toggle or picker.</summary>
        private static Text FindLabel(GameObject row, Component control)
        {
            foreach (Transform child in row.transform)
            {
                if (!child.gameObject.activeSelf || (control != null && control.transform.IsChildOf(child)))
                {
                    continue;
                }

                Text text = child.GetComponent<Text>();
                if (text != null)
                {
                    return text;
                }
            }

            return null;
        }

        private void BuildPageButtons()
        {
            GameObject bar = new GameObject("TFTVPageButtons", typeof(RectTransform));
            bar.transform.SetParent(_content, false);
            HorizontalLayoutGroup layout = bar.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 16f;
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = false;
            layout.childControlHeight = false;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
            LayoutElement element = bar.AddComponent<LayoutElement>();
            element.minHeight = 100f;
            element.preferredHeight = 100f;

            if (_buttonTemplate == null)
            {
                TFTVLogger.Always("[TFTV options tab] no text button to copy for the page buttons; only the first page is reachable");
                return;
            }

            // Widths follow the label lengths, so a long one (TACTICAL TEMPO) gets the room it needs.
            float[] weights = new float[_pages.Count];
            float total = 0f;
            for (int i = 0; i < _pages.Count; i++)
            {
                weights[i] = 4f + _pages[i].Title.Length;
                total += weights[i];
            }

            float available = 1600f - 16f * (_pages.Count - 1);
            for (int i = 0; i < _pages.Count; i++)
            {
                int index = i;
                float width = Math.Min(420f, available * weights[i] / total);
                GameObject go = Instantiate(_buttonTemplate, bar.transform);
                go.name = "TFTVPage_" + _pages[i].TitleFallback;
                go.SetActive(true);
                FixButtonRect(go, width);
                _pageMarkers.Add(AddMarker(go));

                PhoenixGeneralButton button = go.GetComponent<PhoenixGeneralButton>();
                button.PointerClicked = null;
                button.PointerClicked += () => SelectPage(index);
                _pageButtons.Add(button);

                Text text = go.GetComponentInChildren<Text>(true);
                if (text != null)
                {
                    // The vanilla button text sits at a fixed spot; centre it on the button instead.
                    CentreButtonText(text);
                    _pageTextColor = text.color;
                }

                _pageButtonTexts.Add(text);
            }
        }

        /// <summary>A plain text row in the list: the label of the toggle row copied, without the rest of the row.</summary>
        private Text BuildTextRow(string name, float height, out LayoutElement layout)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(_content, false);
            layout = go.AddComponent<LayoutElement>();
            layout.minHeight = height;
            layout.preferredHeight = height;

            Text source = FindLabel(_toggleTemplate, null);
            if (source == null)
            {
                return null;
            }

            GameObject textGo = Instantiate(source.gameObject, go.transform);
            textGo.SetActive(true);
            RectTransform rect = (RectTransform)textGo.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(40f, 0f);
            rect.offsetMax = new Vector2(-40f, 0f);
            Text text = textGo.GetComponent<Text>();
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.resizeTextForBestFit = false;
            text.raycastTarget = false;
            return text;
        }

        /// <summary>What the tab opens on: a restore defaults button and the settings that differ from their defaults.</summary>
        private void BuildOverview()
        {
            GameObject buttonRow = new GameObject("TFTVRestoreDefaults", typeof(RectTransform));
            buttonRow.transform.SetParent(_content, false);
            LayoutElement layout = buttonRow.AddComponent<LayoutElement>();
            layout.minHeight = 110f;
            layout.preferredHeight = 110f;
            HorizontalLayoutGroup group = buttonRow.AddComponent<HorizontalLayoutGroup>();
            group.childAlignment = TextAnchor.MiddleLeft;
            group.padding = new RectOffset(40, 0, 0, 0);
            group.childControlWidth = false;
            group.childControlHeight = false;
            group.childForceExpandWidth = false;
            group.childForceExpandHeight = false;
            _overviewRows.Add(buttonRow);

            if (_buttonTemplate != null)
            {
                GameObject go = Instantiate(_buttonTemplate, buttonRow.transform);
                go.name = "TFTVRestoreDefaultsButton";
                go.SetActive(true);
                FixButtonRect(go, 460f);
                _restoreButton = go.GetComponent<PhoenixGeneralButton>();
                _restoreButton.PointerClicked = null;
                _restoreButton.PointerClicked += OnRestoreDefaultsClicked;
                CentreButtonText(go.GetComponentInChildren<Text>(true));
            }

            _changedText = BuildTextRow("TFTVChangedSettings", 100f, out _changedLayout);
            if (_changedText != null)
            {
                _changedText.alignment = TextAnchor.UpperLeft;
            }

            _overviewRows.Add(_changedLayout.gameObject);
        }

        private List<TFTVOption> AllOptions()
        {
            List<TFTVOption> options = new List<TFTVOption>();
            if (_pages.Count > 0)
            {
                foreach (TFTVOption option in _pages[0].Options)
                {
                    if (!(option is TFTVHeaderOption))
                    {
                        options.Add(option);
                    }
                }
            }

            return options;
        }

        private void RefreshOverview()
        {
            List<TFTVOption> changed = AllOptions().FindAll(o => !o.IsDefault);

            if (_restoreButton != null)
            {
                Text text = _restoreButton.GetComponentInChildren<Text>(true);
                if (text != null)
                {
                    text.text = TFTVOptionsText.Get("TFTV_OPTIONS_RESTORE_DEFAULTS", "RESTORE DEFAULTS");
                }

                _restoreButton.SetEnabled(changed.Count > 0);
            }

            if (_changedText == null)
            {
                return;
            }

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            if (changed.Count == 0)
            {
                sb.Append(TFTVOptionsText.Get("TFTV_OPTIONS_NONE_CHANGED", "Every setting here is at its default."));
            }
            else
            {
                sb.Append(TFTVOptionsText.Get("TFTV_OPTIONS_CHANGED_TITLE", "Settings changed from their defaults:"));
                foreach (TFTVOption option in changed)
                {
                    sb.Append("\n    ").Append(option.Label).Append(":  ").Append(option.ChangeText());
                }
            }

            _changedText.text = sb.ToString();
            float lineHeight = _changedText.fontSize * _changedText.lineSpacing * 1.3f;
            _changedLayout.preferredHeight = _changedLayout.minHeight = Math.Max(100f, (changed.Count + 1) * lineHeight + 30f);
        }

        private void OnRestoreDefaultsClicked()
        {
            try
            {
                if (AllOptions().TrueForAll(o => o.IsDefault))
                {
                    return;
                }

                GameUtl.GetMessageBox().ShowSimplePrompt(
                    TFTVOptionsText.Get("TFTV_OPTIONS_RESTORE_PROMPT", "Restore every setting in this tab to its default?"),
                    MessageBoxIcon.Question, MessageBoxButtons.YesNo, res =>
                    {
                        try
                        {
                            if (res.DialogResult != MessageBoxResult.Yes)
                            {
                                return;
                            }

                            foreach (TFTVOption option in AllOptions())
                            {
                                option.ResetToDefault();
                            }

                            TFTVLogger.Always("[TFTV options tab] settings restored to defaults");
                            RefreshAll();
                            SelectPage(Overview);
                        }
                        catch (Exception e)
                        {
                            TFTVLogger.Error(e);
                        }
                    });
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>
        /// The copied text button sizes itself to its text and is pinned at its right edge; the controller cursor
        /// snaps to a button's pivot, so it is given a fixed size and a centred pivot.
        /// </summary>
        private static void FixButtonRect(GameObject go, float width)
        {
            foreach (ContentSizeFitter fitter in go.GetComponents<ContentSizeFitter>())
            {
                fitter.enabled = false;
            }

            foreach (LayoutGroup group in go.GetComponents<LayoutGroup>())
            {
                group.enabled = false;
            }

            RectTransform rect = (RectTransform)go.transform;
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(width, 80f);
            LayoutElement element = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            element.preferredWidth = width;
            element.preferredHeight = 80f;
        }

        /// <summary>An orange bar under the selected page button; the button's own colours are repainted every frame.</summary>
        private static GameObject AddMarker(GameObject button)
        {
            GameObject marker = new GameObject("TFTVSelectedMarker", typeof(RectTransform));
            marker.transform.SetParent(button.transform, false);
            LayoutElement ignore = marker.AddComponent<LayoutElement>();
            ignore.ignoreLayout = true;
            RectTransform rect = (RectTransform)marker.transform;
            rect.anchorMin = new Vector2(0f, 0f);
            rect.anchorMax = new Vector2(1f, 0f);
            rect.pivot = new Vector2(0.5f, 0f);
            rect.anchoredPosition = new Vector2(0f, -2f);
            rect.sizeDelta = new Vector2(-12f, 6f);
            Image image = marker.AddComponent<Image>();
            image.color = HeaderColor;
            image.raycastTarget = false;
            marker.SetActive(false);
            return marker;
        }

        private static void CentreButtonText(Text text)
        {
            if (text == null)
            {
                return;
            }

            RectTransform textRect = (RectTransform)text.transform;
            // One line tall: best fit then shrinks a long label instead of wrapping it out of the button.
            textRect.anchorMin = new Vector2(0f, 0.5f);
            textRect.anchorMax = new Vector2(1f, 0.5f);
            textRect.pivot = new Vector2(0.5f, 0.5f);
            textRect.anchoredPosition = Vector2.zero;
            textRect.sizeDelta = new Vector2(-16f, text.fontSize * 1.3f);
            text.alignment = TextAnchor.MiddleCenter;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.resizeTextForBestFit = true;
            text.resizeTextMaxSize = text.fontSize;
            text.resizeTextMinSize = Math.Max(12, text.fontSize / 2);
        }

        private Row BuildRow(TFTVOption option)
        {
            try
            {
                Row row = new Row { Option = option };
                if (option is TFTVHeaderOption)
                {
                    row.Label = BuildTextRow("TFTVHeader_" + option.LabelFallback, 80f, out LayoutElement headerLayout);
                    row.Go = headerLayout.gameObject;
                    if (row.Label != null)
                    {
                        row.Label.alignment = TextAnchor.LowerLeft;
                        row.Label.color = HeaderColor;
                    }

                    row.Go.SetActive(false);
                    return row;
                }

                if (option is TFTVBoolOption boolOption)
                {
                    row.Go = Instantiate(_toggleTemplate, _content);
                    row.Toggle = row.Go.GetComponentInChildren<Toggle>(true);
                    if (row.Toggle == null)
                    {
                        DestroyImmediate(row.Go);
                        return null;
                    }

                    row.Toggle.onValueChanged = new Toggle.ToggleEvent();
                    row.Toggle.onValueChanged.AddListener(value =>
                    {
                        if (_refreshing)
                        {
                            return;
                        }

                        try
                        {
                            boolOption.Set(value);
                            RefreshRowsOf(option, row);
                        }
                        catch (Exception e)
                        {
                            TFTVLogger.Error(e);
                        }

                        ShowDescription(option);
                    });
                    row.Label = FindLabel(row.Go, row.Toggle);
                    PlaceLabel(row.Label, 1f, -260f);
                }
                else if (option is TFTVChoiceOption choice && _pickerTemplate != null)
                {
                    row.Go = Instantiate(_pickerTemplate, _content);
                    row.Picker = row.Go.GetComponentInChildren<ArrowPickerController>(true);
                    if (row.Picker == null)
                    {
                        DestroyImmediate(row.Go);
                        return null;
                    }

                    Transform title = FindDeep(row.Go.transform, PickerTitleName);
                    row.Label = (title != null ? title.GetComponent<Text>() : null) ?? FindLabel(row.Go, row.Picker);
                    if (row.Label != null && row.Label.transform.parent == row.Go.transform)
                    {
                        PlaceLabel(row.Label, 0.5f, -60f);
                    }
                }
                else
                {
                    return null;
                }

                row.Go.name = "TFTVOption_" + option.LabelFallback;
                row.Go.SetActive(false);
                TFTVOptionsRowHover hover = row.Go.AddComponent<TFTVOptionsRowHover>();
                hover.Panel = this;
                hover.Option = option;
                return row;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return null;
            }
        }

        /// <summary>
        /// Vanilla labels are short and sit in a narrow box; TFTV's are longer, so the label takes the row's width up
        /// to its control and wraps.
        /// </summary>
        private static void PlaceLabel(Text label, float anchorRight, float rightOffset)
        {
            if (label == null)
            {
                return;
            }

            RectTransform rect = (RectTransform)label.transform;
            rect.anchorMin = new Vector2(0f, 0.5f);
            rect.anchorMax = new Vector2(anchorRight, 0.5f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchoredPosition = new Vector2(40f, 0f);
            rect.sizeDelta = new Vector2(rightOffset - 40f, 90f);
            label.alignment = TextAnchor.MiddleLeft;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            label.resizeTextForBestFit = true;
            label.resizeTextMaxSize = label.fontSize;
            label.resizeTextMinSize = Math.Max(12, label.fontSize * 2 / 3);
        }

        // ------------------------------------------------------------------ state

        private void SelectPage(int index)
        {
            if (index < Overview || index >= _pages.Count)
            {
                return;
            }

            _page = index;
            foreach (GameObject go in _overviewRows)
            {
                go.SetActive(index == Overview);
            }

            if (index == Overview)
            {
                RefreshOverview();
            }

            for (int p = 0; p < _pageRows.Count; p++)
            {
                foreach (Row row in _pageRows[p])
                {
                    row.Go.SetActive(p == index);
                }
            }

            for (int i = 0; i < _pageButtons.Count; i++)
            {
                bool selected = i == index;
                if (i < _pageMarkers.Count && _pageMarkers[i] != null)
                {
                    _pageMarkers[i].SetActive(selected);
                }

                if (i < _pageButtonTexts.Count && _pageButtonTexts[i] != null)
                {
                    _pageButtonTexts[i].color = selected ? HeaderColor : _pageTextColor;
                }

                PhoenixGeneralButton button = _pageButtons[i];
                if (button != null)
                {
                    button.IsSelected = selected;
                    button.ResetButtonAnimations();
                    button.UpdateColorElements();
                }
            }

            ShowDescription(null);
            ScrollRect scroll = GetComponent<ScrollRect>();
            if (scroll != null)
            {
                scroll.verticalNormalizedPosition = 1f;
            }

            if (gameObject.activeInHierarchy)
            {
                ApplyNavigation();
            }
        }

        internal void ShowDescription(TFTVOption option)
        {
            if (_description == null)
            {
                return;
            }

            _description.text = option != null
                ? option.Description
                : TFTVOptionsText.Get("TFTV_OPTIONS_HINT", "Changes take effect at once. Point at a setting to see what it does.");
        }

        internal void RefreshAll()
        {
            _refreshing = true;
            try
            {
                if (_tabText != null)
                {
                    foreach (Text text in _tabButton.GetComponentsInChildren<Text>(true))
                    {
                        text.text = TFTVOptionsText.Get("TFTV_OPTIONS_TAB", "TFTV");
                    }
                }

                for (int i = 0; i < _pageButtonTexts.Count && i < _pages.Count; i++)
                {
                    if (_pageButtonTexts[i] != null)
                    {
                        // No break at the space: best fit shrinks a long title instead of wrapping it out of the button.
                        _pageButtonTexts[i].text = _pages[i].Title.Replace(' ', '\u00A0');
                    }
                }

                foreach (List<Row> rows in _pageRows)
                {
                    foreach (Row row in rows)
                    {
                        RefreshRow(row);
                    }
                }

                ShowDescription(null);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
            finally
            {
                _refreshing = false;
            }
        }

        /// <summary>A setting shows on two pages (its own and ALL): keep the other copy in step.</summary>
        private void RefreshRowsOf(TFTVOption option, Row except)
        {
            bool wasRefreshing = _refreshing;
            _refreshing = true;
            try
            {
                foreach (List<Row> rows in _pageRows)
                {
                    foreach (Row other in rows)
                    {
                        if (other.Option == option && other != except)
                        {
                            RefreshRow(other);
                        }
                    }
                }
            }
            finally
            {
                _refreshing = wasRefreshing;
            }
        }

        private void RefreshRow(Row row)
        {
            if (row.Label != null)
            {
                row.Label.text = row.Option.Label;
            }

            if (row.Option is TFTVBoolOption boolOption && row.Toggle != null)
            {
                row.Toggle.SetIsOnWithoutNotify(boolOption.Get());
            }
            else if (row.Option is TFTVChoiceOption choice && row.Picker != null)
            {
                row.Values = choice.ValuesWithCurrent();
                float current = choice.Get();
                int index = 0;
                for (int i = 0; i < row.Values.Length; i++)
                {
                    if (Math.Abs(row.Values[i] - current) < 0.001f)
                    {
                        index = i;
                    }
                }

                Row captured = row;
                row.Picker.Init(row.Values.Length, index, i =>
                {
                    try
                    {
                        float value = captured.Values[i];
                        choice.Set(value);
                        captured.Picker.CurrentItemText.text = choice.Format(value);
                        RefreshRowsOf(choice, captured);
                        ShowDescription(choice);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                });

                if (row.Picker.CurrentItemText != null)
                {
                    row.Picker.CurrentItemText.text = choice.Format(row.Values[index]);
                }
            }
        }

        // ------------------------------------------------------------------ controller

        /// <summary>
        /// The panel keeps the Gameplay panel's navigation holder (copied with it); it is pointed at the page
        /// buttons and the visible rows.
        /// </summary>
        private void ApplyNavigation()
        {
            try
            {
                UINavigationalElementsHolder holder = (_content != null ? _content.GetComponent<UINavigationalElementsHolder>() : null)
                    ?? GetComponentInChildren<UINavigationalElementsHolder>(true);
                if (holder == null)
                {
                    return;
                }

                // Without a scroll controller the cursor walks off the bottom of the list: ForceCursorToPosition
                // only scrolls the selected row into view through it. The Gameplay panel never needed one.
                if (!_navLogged)
                {
                    _navLogged = true;
                    TFTVLogger.Always($"[TFTV options tab] list holder on {holder.name}: scroll controller {(holder.ScrollController != null ? "set" : "missing")}, containers {holder.InteractableContainers?.Count ?? 0}, root {holder.IsRoot}, mode {holder.NavigationMode}");
                }

                if (holder.ScrollController == null)
                {
                    VerticalScrollRectScroller scroller = GetComponent<VerticalScrollRectScroller>();
                    holder.ScrollController = scroller != null ? scroller : ControllerNav.EnsureVerticalScroller(GetComponent<ScrollRect>());
                }

                List<IList<Selectable>> rows = new List<IList<Selectable>>();
                List<int> heads = new List<int>();

                List<Selectable> pageRow = new List<Selectable>();
                foreach (PhoenixGeneralButton button in _pageButtons)
                {
                    if (button != null && button.BaseButton != null)
                    {
                        pageRow.Add(button.BaseButton);
                    }
                }

                if (pageRow.Count > 0)
                {
                    rows.Add(pageRow);
                    heads.Add(Math.Max(0, Math.Min(_page, pageRow.Count - 1)));
                }

                if (_page == Overview && _restoreButton != null && _restoreButton.BaseButton != null)
                {
                    rows.Add(new List<Selectable> { _restoreButton.BaseButton });
                    heads.Add(0);
                }

                if (_page >= 0 && _page < _pageRows.Count)
                {
                    foreach (Row row in _pageRows[_page])
                    {
                        if (row.Toggle != null)
                        {
                            rows.Add(new List<Selectable> { row.Toggle });
                            heads.Add(0);
                        }
                        else if (row.Picker != null)
                        {
                            List<Selectable> picker = new List<Selectable>();
                            foreach (PhoenixGeneralButton b in new[] { row.Picker.PreviousArrow, row.Picker.CentralButton, row.Picker.NextArrow })
                            {
                                if (b != null && b.BaseButton != null)
                                {
                                    picker.Add(b.BaseButton);
                                }
                            }

                            if (picker.Count > 0)
                            {
                                rows.Add(picker);
                                heads.Add(picker.Count / 2);
                            }
                        }
                    }
                }

                ControllerNav.ApplyRowsToExistingHolder(holder, rows, heads);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
