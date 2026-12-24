// OmniClean.Accessibility.cs - screen-reader semantics, live regions and
// reduced-motion support for the native edition.
//
// The window uses custom templates throughout, so assistive technology sees
// the visual tree rather than the stock control behaviour. This file closes
// that gap:
//
//   1. Live regions. The global progress strip and the per-page result
//      summaries are announced as they change, so a screen-reader user hears
//      "Scanning storage, 40 percent" without hunting for the visual bar.
//   2. Page announcements. Switching pages updates the window title and
//      announces the page name, so the navigation is not silent.
//   3. Named landmarks. Each page gets an AutomationProperties.Name and
//      HelpText derived from the navigation table.
//   4. Reduced motion. Windows "Animation effects" off means the progress
//      strip's indeterminate animation, the dropdown slide and any
//      transitions are suppressed.
//
// Nothing here changes layout or colour; it only adds metadata and gates
// animation on the user's own accessibility setting.
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OmniClean {
    partial class Program {
        static bool reducedMotion;

        // Reads the Windows "Animation effects" setting. A failure to read it
        // must not stop the app, so the default is "motion allowed".
        static void InitAccessibility() {
            reducedMotion = ReadAnimationEffectsSetting();

            if (mainWindow != null) {
                AutomationProperties.SetName(mainWindow, "OmniClean");
                AutomationProperties.SetHelpText(mainWindow,
                    "Windows storage and performance suite. Use the sidebar to move between pages.");
            }

            ApplyLiveRegions();
            ApplyPageSemantics();
            ApplyReducedMotion();
        }

        static bool ReadAnimationEffectsSetting() {
            try {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Control Panel\Desktop\WindowMetrics")) {
                    if (key == null) return false;
                    object raw = key.GetValue("MinAnimate");
                    if (raw == null) return false;
                    // "0" means animations are switched off.
                    return string.Equals(raw.ToString().Trim(), "0", StringComparison.Ordinal);
                }
            } catch {
                return false;
            }
        }

        public static bool ReducedMotion { get { return reducedMotion; } }

        // ---- live regions ----------------------------------------------------

        static void ApplyLiveRegions() {
            SetLiveRegion("hubStrip", "Operation progress");
            SetLiveRegion("txtHubTitle", "Operation status");
            SetLiveRegion("txtHubDetail", "Operation detail");
            SetLiveRegion("txtCleanProgressLabel", "Cleanup status");
            SetLiveRegion("txtCleanProgressSummary", "Cleanup result");
            SetLiveRegion("txtDebloatProgressLabel", "Debloat status");
            SetLiveRegion("txtDebloatProgressSummary", "Debloat result");
            SetLiveRegion("txtSettingsStatus", "Settings status");
            SetLiveRegion("txtScheduleStatus", "Schedule status");
            SetLiveRegion("txtUninstallSummary", "Uninstaller status");
        }

        static void SetLiveRegion(string name, string automationName) {
            var element = mainWindow.FindName(name) as DependencyObject;
            if (element == null) return;

            AutomationProperties.SetName(element, automationName);
            // Assertive for progress: the user asked for the operation, so its
            // state changes are worth interrupting for.
            AutomationProperties.SetLiveSetting(element, AutomationLiveSetting.Assertive);
        }

        // ---- page landmarks -------------------------------------------------

        static readonly string[] PageNames = {
            "Dashboard", "Storage Cleaner", "Large Files", "Duplicate Finder",
            "Startup Apps", "Windows Debloater", "Settings and About",
            "App Uninstaller", "Cleanup History", "Restore and Undo"
        };

        static readonly string[] PageHelp = {
            "Health score, reclaimable space and recent activity, with a safe quick clean preview.",
            "Preview and clean temporary files and caches on a chosen drive.",
            "Find the largest files on a drive, then open or delete them.",
            "Find byte-identical duplicates by SHA-256 hash and delete the copies.",
            "Review and disable programs that start with Windows.",
            "Remove bundled Windows apps and apply privacy tweaks, with undo.",
            "Theme, accent colour, preview defaults and history retention.",
            "Uninstall installed programs and optionally remove their leftovers.",
            "Every cleanup and uninstall run, with filters, CSV export and retention.",
            "Create restore points and undo previous debloat and startup changes."
        };

        static void ApplyPageSemantics() {
            if (mainTabControl == null) return;

            for (int i = 0; i < mainTabControl.Items.Count; i++) {
                var item = mainTabControl.Items[i] as TabItem;
                if (item == null) continue;

                string name = i < PageNames.Length ? PageNames[i] : "Page " + (i + 1);
                string help = i < PageHelp.Length ? PageHelp[i] : null;

                AutomationProperties.SetName(item, name);
                if (help != null) AutomationProperties.SetHelpText(item, help);
            }
        }

        // Called by SwitchTab so a screen reader hears the destination, and the
        // window title reflects the current page for sighted users too.
        static void AnnouncePage(int index) {
            if (index < 0 || index >= PageNames.Length) return;
            string pageName = PageNames[index];

            if (mainWindow != null) {
                mainWindow.Title = "OmniClean - " + pageName;
            }

            if (reducedMotion) return;

            var element = mainTabControl == null ? null : mainTabControl.Items[index] as TabItem;
            if (element == null) return;

            try {
                var peer = UIElementAutomationPeer.CreatePeerForElement(element);
                if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            } catch {
                // Announcing is best effort; a failure must never break
                // navigation.
            }
        }

        // ---- reduced motion -------------------------------------------------

        // Only two things in this window actually animate: the indeterminate
        // progress bar and the dropdown popup slide. Both are switched off
        // here when the user has turned animations off, and the information
        // they carried is preserved - the bar still shows a determinate value
        // and the live region still announces progress.
        static void ApplyReducedMotion() {
            if (!reducedMotion || mainWindow == null) return;

            // An indeterminate bar is a repeating animation. Replace it with a
            // determinate one so the control is still meaningful but still.
            ProgressBar[] bars = { barHub, cleanProgressBar, debloatProgressBar, barSidebarRam, diskProgress };
            foreach (ProgressBar bar in bars) {
                if (bar == null) continue;
                if (bar.IsIndeterminate) {
                    bar.IsIndeterminate = false;
                    bar.Value = 0;
                }
            }

            // The dropdown slide lives in the ComboBox template, which is only
            // built on first use, so the popup is neutralised from the
            // DropDownOpened event instead of at load time.
            foreach (ComboBox combo in FindAll<ComboBox>(mainWindow)) {
                combo.DropDownOpened -= OnComboDropDownOpened;
                combo.DropDownOpened += OnComboDropDownOpened;
            }
        }

        static void OnComboDropDownOpened(object sender, EventArgs e) {
            if (!reducedMotion) return;
            var combo = sender as ComboBox;
            if (combo == null) return;
            foreach (System.Windows.Controls.Primitives.Popup popup in FindAll<System.Windows.Controls.Primitives.Popup>(combo)) {
                popup.PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.None;
            }
        }

        // Walks the visual tree and yields every descendant of the given type.
        static System.Collections.Generic.List<T> FindAll<T>(DependencyObject root) where T : DependencyObject {
            var found = new System.Collections.Generic.List<T>();
            if (root == null) return found;

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++) {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                var typed = child as T;
                if (typed != null) found.Add(typed);
                found.AddRange(FindAll<T>(child));
            }
            return found;
        }
    }
}
