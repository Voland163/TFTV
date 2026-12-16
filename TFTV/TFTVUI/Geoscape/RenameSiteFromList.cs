using Base.Core;
using Base.UI;
using Base.UI.MessageBox;
using HarmonyLib;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.View.ViewModules;
using System;
using UnityEngine;

namespace TFTV.TFTVUI.Geoscape
{
    /// <summary>
    /// Double-click a base, outpost or site in the short bases list (the Bases icon on the geoscape) to rename it.
    ///
    /// Vanilla can only rename a base from its base layout screen (UIModuleBaseLayout.ShowRenameBasePopup). That opens
    /// the game's input prompt and then GeoPhoenixBase.RenameBase, which only sets GeoSite.SiteName to a literal,
    /// non-localised text; the game saves that field itself. The list opens the same prompt with the same text and sets
    /// the name the same way, so it works for every row (bases, outposts, ancient sites) and is kept in saves.
    ///
    /// A single click still does what it did (centres the globe on the site); a second click on the same row within
    /// <see cref="DoubleClickSeconds"/> opens the prompt.
    /// </summary>
    internal static class RenameSiteFromList
    {
        private const float DoubleClickSeconds = 0.4f;
        private const int MaxNameLength = 32;

        private static SiteManagementRow _lastRow;
        private static float _lastClick;

        [HarmonyPatch(typeof(UIModuleSiteManagement), "OnClickRow")]
        internal static class UIModuleSiteManagement_OnClickRow_Rename_Patch
        {
            private static void Postfix(SiteManagementRow row)
            {
                try
                {
                    float now = Time.unscaledTime;

                    if (row != null && row == _lastRow && now - _lastClick <= DoubleClickSeconds)
                    {
                        _lastRow = null;
                        ShowRenamePrompt(row);
                        return;
                    }

                    _lastRow = row;
                    _lastClick = now;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private static void ShowRenamePrompt(SiteManagementRow row)
        {
            GeoSite site = row.Site;
            MessageBox messageBox = GameUtl.GetMessageBox();

            if (site == null || messageBox == null)
            {
                return;
            }

            // The base layout screen's own "rename base" text, as vanilla shows it.
            GeoLevelController controller = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
            string prompt = controller?.View?.GeoscapeModules?.BaseLayoutModule?.RenameBaseMessage?.Localize(null) ?? string.Empty;

            messageBox.ShowInputPrompt(prompt, site.LocalizedSiteName,
                (text, charIndex, addedChar) => text != null && text.Length >= MaxNameLength ? '\0' : addedChar,
                MessageBoxIcon.Question, MessageBoxButtons.OKCancel,
                result => OnRenamed(result, row, site), null, MessageBox.DialogMode.InputDialogBox);
        }

        private static void OnRenamed(MessageBoxCallbackResult result, SiteManagementRow row, GeoSite site)
        {
            try
            {
                string name = result.InputTextResult?.Trim();

                if (result.DialogResult != MessageBoxResult.OK || string.IsNullOrEmpty(name) || site == null || name == site.LocalizedSiteName)
                {
                    return;
                }

                string old = site.LocalizedSiteName;

                // Exactly what GeoPhoenixBase.RenameBase does.
                site.SiteName = new LocalizedTextBind(name, true);

                if (row != null && row.Site == site && row.BaseName != null)
                {
                    row.BaseName.text = site.LocalizedSiteName;
                }

                TFTVLogger.Always($"[RenameSite] {old} renamed to {name} from the bases list");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
