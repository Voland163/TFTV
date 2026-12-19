using HarmonyLib;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.View.ViewModules;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.TFTVUI.Tactical
{
    /// <summary>
    /// Hoplites and Cyclopses run on their Will Points as energy (speed, Powered Up, repairs), and the status texts call it
    /// energy, so their info panels do too (user, 2026-12-19): the hover tooltip's row is named in
    /// UICharacterSelectedVanillaFixes.GenerateData, and the status screen's "WILL POINTS" label is renamed here.
    /// </summary>
    internal static class AutomataEnergyLabel
    {
        private static ClassTagDef _hopliteTag;
        private static ClassTagDef _cyclopsTag;

        internal static bool IsAutomaton(TacticalActorBase actor)
        {
            if (actor == null)
            {
                return false;
            }

            if (_hopliteTag == null)
            {
                _hopliteTag = TFTVMain.Main.DefCache.GetDef<ClassTagDef>("HumanoidGuardian_ClassTagDef");
                _cyclopsTag = TFTVMain.Main.DefCache.GetDef<ClassTagDef>("MediumGuardian_ClassTagDef");
            }

            return (_hopliteTag != null && actor.GameTags.Contains(_hopliteTag))
                || (_cyclopsTag != null && actor.GameTags.Contains(_cyclopsTag));
        }

        internal static string EnergyText => TFTVCommonMethods.ConvertKeyToString("KEY_TFTV_AUTOMATA_ENERGY");

        /// <summary>The label next to the Will Points bar, its own text, and its I2 Localize component if it has one.</summary>
        private class Label
        {
            public Text Text;
            public string Vanilla;
            public Behaviour Localizer;
        }

        private static readonly Dictionary<UIModuleCharacterStatus, Label> _labels = new Dictionary<UIModuleCharacterStatus, Label>();
        private static bool _loggedFind;

        private static Label FindLabel(UIModuleCharacterStatus module)
        {
            if (_labels.TryGetValue(module, out Label known) && known?.Text != null)
            {
                return known;
            }

            Text label = null;
            Transform bar = module.WillPointsBar != null ? module.WillPointsBar.transform : null;
            Transform hpBar = module.HitPointsBar != null ? module.HitPointsBar.transform : null;
            Transform level = bar != null ? bar.parent : null;

            // The label is the one text in the Will Points row that is neither the value nor part of the bar.
            for (int up = 0; up < 4 && level != null && label == null; up++, level = level.parent)
            {
                if (hpBar != null && hpBar.IsChildOf(level))
                {
                    break;
                }

                List<Text> candidates = new List<Text>();

                foreach (Text text in level.GetComponentsInChildren<Text>(true))
                {
                    if (text != module.WillPointsBarText && !text.transform.IsChildOf(bar))
                    {
                        candidates.Add(text);
                    }
                }

                if (candidates.Count == 1)
                {
                    label = candidates[0];
                }
                else if (candidates.Count > 1)
                {
                    break;
                }
            }

            // Shared container: the text left of the value on the same row.
            if (label == null && module.WillPointsBarText != null)
            {
                Vector3 value = module.WillPointsBarText.transform.position;
                float best = float.MaxValue;

                foreach (Text text in module.GetComponentsInChildren<Text>(true))
                {
                    if (text == module.WillPointsBarText || text == module.HitPointsBarText || (bar != null && text.transform.IsChildOf(bar)))
                    {
                        continue;
                    }

                    Vector3 position = text.transform.position;
                    float dy = Mathf.Abs(position.y - value.y);

                    if (position.x < value.x && dy < best)
                    {
                        best = dy;
                        label = text;
                    }
                }
            }

            if (!_loggedFind)
            {
                _loggedFind = true;
                TFTVLogger.Always($"[EnergyLabel] status screen Will Points label: {(label != null ? $"{label.name} \"{label.text}\"" : "not found")}");
            }

            if (label == null)
            {
                return null;
            }

            Label found = new Label
            {
                Text = label,
                Vanilla = label.text,
                Localizer = label.GetComponent("Localize") as Behaviour,
            };

            _labels[module] = found;
            return found;
        }

        [HarmonyPatch(typeof(UIModuleCharacterStatus), nameof(UIModuleCharacterStatus.SetData))]
        internal static class UIModuleCharacterStatus_SetData_EnergyLabel_Patch
        {
            [HarmonyPriority(Priority.Low)]
            private static void Postfix(UIModuleCharacterStatus __instance)
            {
                try
                {
                    TacticalActor actor = AcidReadout.UIStateCharacterStatus_SetData_TrackActor_Patch.Current;
                    bool automaton = IsAutomaton(actor);

                    if (!automaton && !_labels.ContainsKey(__instance))
                    {
                        return;
                    }

                    Label label = FindLabel(__instance);

                    if (label == null)
                    {
                        return;
                    }

                    if (automaton)
                    {
                        // The I2 component would put "Will Points" back when the panel is shown or the language changes.
                        if (label.Localizer != null)
                        {
                            label.Localizer.enabled = false;
                        }

                        string energy = EnergyText;
                        label.Text.text = label.Vanilla == label.Vanilla.ToUpper() ? energy.ToUpper() : energy;
                    }
                    else
                    {
                        if (label.Localizer != null)
                        {
                            label.Localizer.enabled = true;
                        }

                        label.Text.text = label.Vanilla;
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
