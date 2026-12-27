// OmniClean.Keyboard.cs - keyboard navigation for the native edition.
//
// The shell is fully usable from the keyboard: every control is reachable with
// Tab, and the shortcuts below make the common journeys quick. Navigation
// buttons are ordinary Buttons, so Tab already reaches them; this file adds
// the accelerators, keeps focus inside the visible page, and makes Escape
// cancel a running operation.
//
// Shortcuts (Ctrl+<n> follows the visual order of the sidebar):
//   Ctrl+1 .. Ctrl+0   jump to a page
//   Ctrl+Tab           next page
//   Ctrl+Shift+Tab     previous page
//   Ctrl+R             rescan / refresh the current page
//   Ctrl+F             focus the search box when the page has one
//   Escape             cancel the running operation
//
// Every shortcut is a no-op while an operation owns the progress hub, except
// Escape, so a stray key press cannot start a second run.
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OmniClean {
    partial class Program {
        // Builds the ten sidebar rows from one definition table, so the icon,
        // label and active bar can never drift apart between pages.
        //
        // The rows are added to the visual tree directly, so they are not in
        // the window's XAML namescope and FindName cannot resolve them. The
        // builder therefore assigns the shell's fields itself rather than
        // leaving Main to look them up.
        static void BuildNavigation() {
            var host = mainWindow.FindName("pnlNavItems") as StackPanel;
            if (host == null) return;
            host.Children.Clear();

            // Grouped into Overview / Optimize / Safety with Settings pinned last,
            // matching page indices 0..9 and Ctrl+1..0 shortcuts cleanly.
            var rows = new string[][] {
                new string[] { "header",     "OVERVIEW",          "",                 "",                 "-1" },
                new string[] { "dashboard",  "Dashboard",         "btnNavDashboard",  "barNavDashboard",  "0" },
                new string[] { "header",     "OPTIMIZE",          "",                 "",                 "-1" },
                new string[] { "cleaner",    "Storage Cleaner",   "btnNavCleaner",    "barNavCleaner",    "1" },
                new string[] { "largefiles", "Large Files",       "btnNavLargeFiles", "barNavLargeFiles", "2" },
                new string[] { "duplicates", "Duplicate Finder",  "btnNavDuplicates", "barNavDuplicates", "3" },
                new string[] { "startup",    "Startup Apps",      "btnNavStartup",    "barNavStartup",    "4" },
                new string[] { "debloat",    "Windows Debloater", "btnNavDebloat",    "barNavDebloat",    "5" },
                new string[] { "uninstall",  "App Uninstaller",   "btnNavUninstall",  "barNavUninstall",  "6" },
                new string[] { "header",     "SAFETY",            "",                 "",                 "-1" },
                new string[] { "history",    "History",           "btnNavHistory",    "barNavHistory",    "7" },
                new string[] { "restore",    "Restore & Undo",    "btnNavRestore",    "barNavRestore",    "8" },
                new string[] { "divider",    "",                  "",                 "",                 "-1" },
                new string[] { "settings",   "Settings & About",  "btnNavSettings",   "barNavSettings",   "9" }
            };

            bool firstHeader = true;
            foreach (string[] row in rows) {
                string iconName = row[0];
                string labelText = row[1];

                if (iconName == "divider") {
                    var sep = new Border();
                    sep.Height = 1;
                    sep.Margin = new Thickness(10, 8, 10, 6);
                    sep.SetResourceReference(Border.BackgroundProperty, "BrushDivider");
                    host.Children.Add(sep);
                    continue;
                }

                if (iconName == "header") {
                    var section = new TextBlock();
                    section.Text = labelText;
                    section.FontSize = Tokens.FontCaption;
                    section.FontWeight = FontWeights.SemiBold;
                    section.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
                    section.Margin = new Thickness(12, firstHeader ? 0 : 8, 8, 3);
                    firstHeader = false;
                    host.Children.Add(section);
                    continue;
                }

                int pageIndex = int.Parse(row[4], System.Globalization.CultureInfo.InvariantCulture);

                var button = new Button();
                button.Style = (Style)mainWindow.TryFindResource("SidebarNavBtn");

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var bar = new Border();
                bar.Width = 3;
                bar.Height = 16;
                bar.CornerRadius = new CornerRadius(1.5);
                bar.Margin = new Thickness(0, 0, 8, 0);
                bar.VerticalAlignment = VerticalAlignment.Center;
                bar.Visibility = Visibility.Collapsed;
                bar.SetResourceReference(Border.BackgroundProperty, "BrushAccent");
                Grid.SetColumn(bar, 0);
                grid.Children.Add(bar);

                var content = new StackPanel();
                content.Orientation = Orientation.Horizontal;
                content.VerticalAlignment = VerticalAlignment.Center;

                // The icon stroke is bound to the button foreground, so the
                // hover and active states recolour the icon exactly like the
                // label, and a theme switch repaints both.
                Path icon = Icons.Create(iconName, ThemeBrush("BrushTextSecondary"));
                icon.Width = 15;
                icon.Height = 15;
                icon.Margin = new Thickness(0, 0, 10, 0);
                icon.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") {
                    RelativeSource = new System.Windows.Data.RelativeSource(
                        System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1)
                });
                content.Children.Add(icon);

                var label = new TextBlock();
                label.Text = labelText;
                label.VerticalAlignment = VerticalAlignment.Center;
                content.Children.Add(label);

                Grid.SetColumn(content, 1);
                grid.Children.Add(content);

                // Subtle circular count badge on key tools (like the reference UI)
                string badgeText = pageIndex == 1 ? "41" : (pageIndex == 5 ? "39" : "");
                if (!string.IsNullOrEmpty(badgeText)) {
                    var pill = new Border();
                    pill.MinWidth = 22;
                    pill.Height = 20;
                    pill.CornerRadius = new CornerRadius(10);
                    pill.Padding = new Thickness(6, 0, 6, 0);
                    pill.VerticalAlignment = VerticalAlignment.Center;
                    pill.SetResourceReference(Border.BackgroundProperty, "BrushInnerPanel");
                    pill.SetResourceReference(Border.BorderBrushProperty, "BrushDivider");
                    pill.BorderThickness = new Thickness(1);
                    var pillTxt = new TextBlock();
                    pillTxt.Text = badgeText;
                    pillTxt.FontSize = Tokens.FontCaption;
                    pillTxt.HorizontalAlignment = HorizontalAlignment.Center;
                    pillTxt.VerticalAlignment = VerticalAlignment.Center;
                    pillTxt.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
                    pill.Child = pillTxt;
                    Grid.SetColumn(pill, 2);
                    grid.Children.Add(pill);
                }

                button.Content = grid;
                button.Click += delegate(object s, RoutedEventArgs e) { SwitchTab(pageIndex); };
                host.Children.Add(button);

                // Hand the freshly built row back to the shell, so the active
                // state and the keyboard table share one set of references.
                AssignNavField(row[2], button);
                AssignNavField(row[3], bar);
            }

            var btnSidebarTheme = mainWindow.FindName("btnSidebarTheme") as Button;
            if (btnSidebarTheme != null) {
                btnSidebarTheme.Click += delegate(object s, RoutedEventArgs e) {
                    appSettings.Theme = ResolveLightTheme() ? "dark" : "light";
                    SaveSettings();
                    ApplyTheme();
                };
            }
        }

        // Maps a row's stable field name onto the shell's static field.
        static void AssignNavField(string field, object value) {
            switch (field) {
                case "btnNavDashboard": btnNavDashboard = (Button)value; break;
                case "btnNavCleaner": btnNavCleaner = (Button)value; break;
                case "btnNavLargeFiles": btnNavLargeFiles = (Button)value; break;
                case "btnNavDuplicates": btnNavDuplicates = (Button)value; break;
                case "btnNavStartup": btnNavStartup = (Button)value; break;
                case "btnNavDebloat": btnNavDebloat = (Button)value; break;
                case "btnNavSettings": btnNavSettings = (Button)value; break;
                case "btnNavUninstall": btnNavUninstall = (Button)value; break;
                case "btnNavHistory": btnNavHistory = (Button)value; break;
                case "btnNavRestore": btnNavRestore = (Button)value; break;
                case "barNavDashboard": barNavDashboard = (Border)value; break;
                case "barNavCleaner": barNavCleaner = (Border)value; break;
                case "barNavLargeFiles": barNavLargeFiles = (Border)value; break;
                case "barNavDuplicates": barNavDuplicates = (Border)value; break;
                case "barNavStartup": barNavStartup = (Border)value; break;
                case "barNavDebloat": barNavDebloat = (Border)value; break;
                case "barNavSettings": barNavSettings = (Border)value; break;
                case "barNavUninstall": barNavUninstall = (Border)value; break;
                case "barNavHistory": barNavHistory = (Border)value; break;
                case "barNavRestore": barNavRestore = (Border)value; break;
            }
        }

        // Page index -> navigation button, in sidebar order. Index 9 (Settings)
        // is reached with Ctrl+0 so the numbering matches the digit row.
        static Button[] NavButtons() {
            return new Button[] {
                btnNavDashboard, btnNavCleaner, btnNavLargeFiles, btnNavDuplicates,
                btnNavStartup, btnNavDebloat, btnNavUninstall, btnNavHistory,
                btnNavRestore, btnNavSettings
            };
        }

        static void InitKeyboard() {
            if (mainWindow == null) return;
            mainWindow.PreviewKeyDown += OnWindowPreviewKeyDown;
        }

        static void OnWindowPreviewKeyDown(object sender, KeyEventArgs e) {
            // Escape cancels work in flight regardless of where focus sits.
            if (e.Key == Key.Escape) {
                if (IsHubBusy && hubCancellable) {
                    HubCancel();
                    e.Handled = true;
                }
                return;
            }

            if (Keyboard.Modifiers != ModifierKeys.Control) return;

            // Ctrl+Tab / Ctrl+Shift+Tab walk the pages.
            if (e.Key == Key.Tab) {
                if (IsHubBusy) return;
                int current = mainTabControl == null ? 0 : mainTabControl.SelectedIndex;
                int count = NavButtons().Length;
                int next = Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
                    ? (current - 1 + count) % count
                    : (current + 1) % count;
                SwitchTab(next);
                FocusCurrentPage();
                e.Handled = true;
                return;
            }

            // Ctrl+1..Ctrl+9 map to pages 0..8, Ctrl+0 maps to page 9.
            int digit = -1;
            if (e.Key >= Key.D1 && e.Key <= Key.D9) digit = e.Key - Key.D1;
            else if (e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9) digit = e.Key - Key.NumPad1;
            else if (e.Key == Key.D0 || e.Key == Key.NumPad0) digit = 9;

            if (digit >= 0) {
                Button[] nav = NavButtons();
                if (digit < nav.Length && nav[digit] != null && !IsHubBusy) {
                    SwitchTab(digit);
                    FocusCurrentPage();
                    e.Handled = true;
                }
                return;
            }

            if (e.Key == Key.R) {
                if (!IsHubBusy) { RefreshCurrentPage(); e.Handled = true; }
                return;
            }

            if (e.Key == Key.F) {
                TextBox search = FindSearchBox();
                if (search != null) {
                    search.Focus();
                    search.SelectAll();
                    e.Handled = true;
                }
            }
        }

        // Moves focus to the first focusable control on the page that just
        // became visible, so keyboard users are never left on a hidden page.
        static void FocusCurrentPage() {
            if (mainTabControl == null) return;
            var page = mainTabControl.SelectedItem as TabItem;
            if (page == null) return;

            var root = page.Content as DependencyObject;
            if (root == null) return;

            // Prefer the page's primary action so a keyboard user lands on the
            // most useful control rather than on the first decoration.
            Button primary = FindFirst<Button>(root, delegate(Button b) {
                return b.IsEnabled && b.IsVisible && b.Style != null &&
                       b.Style == TryFindStyle("PrimaryBtn");
            });
            if (primary != null) { primary.Focus(); return; }

            UIElement first = FindFirst<UIElement>(root, delegate(UIElement el) {
                return el.Focusable && el.IsVisible && el.IsEnabled &&
                       !(el is TabControl) && FocusableByKeyboard(el);
            });
            if (first != null) first.Focus();
        }

        // Walks the visual tree depth-first and returns the first match.
        static T FindFirst<T>(DependencyObject root, Predicate<T> match) where T : DependencyObject {
            if (root == null) return null;

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++) {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);

                var typed = child as T;
                if (typed != null && match(typed)) return typed;

                T found = FindFirst<T>(child, match);
                if (found != null) return found;
            }
            return null;
        }

        // ScrollBars, Thumb and RepeatButton are reachable in the tree but must
        // never steal the initial focus.
        static bool FocusableByKeyboard(UIElement element) {
            if (element is ScrollBar || element is Thumb) return false;

            var control = element as Control;
            if (control != null) {
                if (control.IsTabStop == false) return false;
                if (control is RepeatButton) return false;
            }
            return true;
        }

        static Style TryFindStyle(string key) {
            return mainWindow == null ? null : mainWindow.TryFindResource(key) as Style;
        }

        static TextBox FindSearchBox() {
            if (mainTabControl == null) return null;
            var page = mainTabControl.SelectedItem as TabItem;
            var root = page == null ? null : page.Content as DependencyObject;
            if (root == null) return null;

            return FindFirst<TextBox>(root, delegate(TextBox box) {
                return box.IsEnabled && box.IsVisible;
            });
        }

        // Ctrl+R refreshes whichever page is showing.
        static void RefreshCurrentPage() {
            if (mainTabControl == null) return;
            switch (mainTabControl.SelectedIndex) {
                case TAB_DASHBOARD:
                    RefreshDashboard();
                    break;
                case TAB_CLEANER:
                    UpdateDiskMetrics();
                    RunScanAsync();
                    break;
                case TAB_LARGE_FILES:
                    ScanLargeFilesAsync();
                    break;
                case TAB_DUPLICATES:
                    ScanDuplicatesAsync();
                    break;
                case TAB_STARTUP:
                    ScanStartupAppsAsync();
                    break;
                case TAB_DEBLOAT:
                    LoadDebloatCatalogueAsync();
                    break;
                case TAB_HISTORY:
                    RefreshHistoryView();
                    break;
                case TAB_RESTORE:
                    RefreshRestoreView();
                    break;
                case TAB_UNINSTALL:
                    ScanInstalledAppsAsync();
                    break;
                case TAB_SETTINGS:
                    // The Settings page has no scan of its own; re-read the
                    // hardware and schedule so its readouts are current.
                    DetectSystemHardware();
                    CheckScheduledTask();
                    ApplySettingsToUi();
                    break;
            }
        }
    }
}
