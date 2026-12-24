// OmniClean.Uninstall.cs - installed-program list, uninstaller and leftovers.
//
// The list is read from the Windows uninstall registry (HKLM, HKLM\WOW6432Node
// and HKCU). Uninstalling runs the registered command through
// ProcessStartInfo - never through a shell string - so a registry value can
// never become an arbitrary command line.
//
// Leftovers are always a separate step: the candidate folders and Run values
// are listed first, guarded by the existing protected-path checks, and only
// removed after an explicit confirmation. Everything is recorded in a manifest
// and appended to the shared history index.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace OmniClean {
    class InstalledApp {
        public string Name;
        public string Publisher;
        public string Version;
        public double SizeMB;
        public DateTime? InstallDate;
        public string UninstallString;
        public string QuietUninstallString;
        public bool IsMachine;
        public bool Selected;
        public CheckBox CheckBoxRef;
    }

    class LeftoverItem {
        public string Path;
        public bool IsDirectory;
        public bool IsRegistryValue;
        public string RegistryValueName;
        public bool Selected;
        public CheckBox CheckBoxRef;
    }

    partial class Program {
        static List<InstalledApp> installedApps = new List<InstalledApp>();
        static List<LeftoverItem> leftoverItems = new List<LeftoverItem>();

        static StackPanel pnlUninstallList;
        static StackPanel pnlLeftovers;
        static Border leftoverPanel;
        static TextBlock txtUninstallSummary;
        static TextBlock txtUninstallSelection;
        static TextBlock txtLeftoverSummary;
        static TextBox txtUninstallSearch;
        static ComboBox cmbUninstallSort;
        static Button btnUninstallRefresh;
        static Button btnUninstallRun;
        static Button btnScanLeftovers;
        static Button btnRemoveLeftovers;

        static readonly string[] UninstallSorts = { "Name (A-Z)", "Name (Z-A)", "Size (largest)", "Publisher", "Newest install" };

        static void InitUninstallUi() {
            pnlUninstallList = mainWindow.FindName("pnlUninstallList") as StackPanel;
            pnlLeftovers = mainWindow.FindName("pnlLeftovers") as StackPanel;
            leftoverPanel = mainWindow.FindName("leftoverPanel") as Border;
            txtUninstallSummary = mainWindow.FindName("txtUninstallSummary") as TextBlock;
            txtUninstallSelection = mainWindow.FindName("txtUninstallSelection") as TextBlock;
            txtLeftoverSummary = mainWindow.FindName("txtLeftoverSummary") as TextBlock;
            txtUninstallSearch = mainWindow.FindName("txtUninstallSearch") as TextBox;
            cmbUninstallSort = mainWindow.FindName("cmbUninstallSort") as ComboBox;
            btnUninstallRefresh = mainWindow.FindName("btnUninstallRefresh") as Button;
            btnUninstallRun = mainWindow.FindName("btnUninstallRun") as Button;
            btnScanLeftovers = mainWindow.FindName("btnScanLeftovers") as Button;
            btnRemoveLeftovers = mainWindow.FindName("btnRemoveLeftovers") as Button;

            if (cmbUninstallSort != null) {
                cmbUninstallSort.Items.Clear();
                foreach (string name in UninstallSorts) cmbUninstallSort.Items.Add(name);
                cmbUninstallSort.SelectedIndex = 0;
                cmbUninstallSort.SelectionChanged += delegate(object s, SelectionChangedEventArgs e) { RenderInstalledApps(); };
            }

            if (txtUninstallSearch != null) {
                txtUninstallSearch.TextChanged += delegate(object s, TextChangedEventArgs e) { RenderInstalledApps(); };
            }

            if (btnUninstallRefresh != null) {
                btnUninstallRefresh.Click += delegate(object s, RoutedEventArgs e) { ScanInstalledAppsAsync(); };
            }

            if (btnUninstallRun != null) {
                btnUninstallRun.Click += delegate(object s, RoutedEventArgs e) { StartUninstallAsync(); };
            }

            if (btnScanLeftovers != null) {
                btnScanLeftovers.Click += delegate(object s, RoutedEventArgs e) { ScanLeftovers(); };
            }

            if (btnRemoveLeftovers != null) {
                btnRemoveLeftovers.Click += delegate(object s, RoutedEventArgs e) { RemoveSelectedLeftovers(); };
            }
        }

        // ---- enumeration ----------------------------------------------------

        static void ScanInstalledAppsAsync() {
            if (IsHubBusy) {
                MessageBox.Show(mainWindow, "Another operation is already running.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!HubBegin("Reading installed programs", 0, false)) return;

            Task.Run(new Action(() => {
                var found = new List<InstalledApp>();

                ReadUninstallKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", true, found);
                ReadUninstallKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", true, found);
                ReadUninstallKey(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", false, found);

                // Deduplicate by name+version: a program can register itself
                // in both the 64-bit and the WOW6432Node key.
                var unique = new List<InstalledApp>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (InstalledApp app in found) {
                    string key = app.Name + "|" + app.Version;
                    if (seen.Add(key)) unique.Add(app);
                }

                RunOnUi(delegate {
                    installedApps = unique;
                    HubComplete(unique.Count + " program(s) found.");
                    RenderInstalledApps();
                });
            }));
        }

        static void ReadUninstallKey(RegistryKey root, string path, bool isMachine, List<InstalledApp> list) {
            try {
                using (var key = root.OpenSubKey(path)) {
                    if (key == null) return;
                    foreach (string subName in key.GetSubKeyNames()) {
                        try {
                            using (var sub = key.OpenSubKey(subName)) {
                                if (sub == null) continue;

                                object rawName = sub.GetValue("DisplayName");
                                if (rawName == null) continue;
                                string name = rawName.ToString().Trim();
                                if (name.Length == 0) continue;

                                object systemComponent = sub.GetValue("SystemComponent");
                                if (systemComponent != null && Convert.ToInt32(systemComponent) == 1) continue;

                                object rawUninstall = sub.GetValue("UninstallString");
                                object rawQuiet = sub.GetValue("QuietUninstallString");
                                string uninstall = rawUninstall != null ? rawUninstall.ToString() : "";
                                string quiet = rawQuiet != null ? rawQuiet.ToString() : "";
                                if (uninstall.Length == 0 && quiet.Length == 0) continue;

                                object rawSize = sub.GetValue("EstimatedSize");
                                double sizeMB = 0;
                                if (rawSize != null) {
                                    long kb;
                                    if (long.TryParse(rawSize.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out kb)) {
                                        sizeMB = kb / 1024.0;
                                    }
                                }

                                list.Add(new InstalledApp {
                                    Name = name,
                                    Publisher = ReadStringValue(sub, "Publisher"),
                                    Version = ReadStringValue(sub, "DisplayVersion"),
                                    SizeMB = sizeMB,
                                    InstallDate = ParseInstallDate(ReadStringValue(sub, "InstallDate")),
                                    UninstallString = uninstall,
                                    QuietUninstallString = quiet,
                                    IsMachine = isMachine
                                });
                            }
                        } catch { }
                    }
                }
            } catch { }
        }

        static string ReadStringValue(RegistryKey key, string name) {
            try {
                object raw = key.GetValue(name);
                return raw == null ? "" : raw.ToString().Trim();
            } catch { return ""; }
        }

        static DateTime? ParseInstallDate(string raw) {
            if (string.IsNullOrEmpty(raw) || raw.Length != 8) return null;
            DateTime parsed;
            if (DateTime.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out parsed)) {
                return parsed;
            }
            return null;
        }

        // ---- list -----------------------------------------------------------

        static void RenderInstalledApps() {
            if (pnlUninstallList == null) return;
            pnlUninstallList.Children.Clear();

            string filter = txtUninstallSearch != null ? txtUninstallSearch.Text.Trim() : "";
            var rows = new List<InstalledApp>();
            foreach (InstalledApp app in installedApps) {
                if (filter.Length > 0
                    && app.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                    && app.Publisher.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) {
                    continue;
                }
                rows.Add(app);
            }

            int sortIndex = cmbUninstallSort != null ? cmbUninstallSort.SelectedIndex : 0;
            rows.Sort(delegate(InstalledApp a, InstalledApp b) {
                switch (sortIndex) {
                    case 1: return string.Compare(b.Name, a.Name, StringComparison.OrdinalIgnoreCase);
                    case 2: return b.SizeMB.CompareTo(a.SizeMB);
                    case 3: return string.Compare(a.Publisher, b.Publisher, StringComparison.OrdinalIgnoreCase);
                    case 4:
                        DateTime da = a.InstallDate ?? DateTime.MinValue;
                        DateTime db = b.InstallDate ?? DateTime.MinValue;
                        return db.CompareTo(da);
                    default: return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                }
            });

            if (txtUninstallSummary != null) {
                txtUninstallSummary.Text = string.Format("{0} program(s) installed  ·  {1} shown",
                    installedApps.Count, rows.Count);
            }

            if (rows.Count == 0) {
                pnlUninstallList.Children.Add(MakeMutedNote(
                    installedApps.Count == 0
                        ? "Click 'Refresh List' to read the installed programs."
                        : "No program matches this search."));
                UpdateUninstallSelection();
                return;
            }

            foreach (InstalledApp app in rows) {
                pnlUninstallList.Children.Add(MakeInstalledAppRow(app));
            }
            UpdateUninstallSelection();
        }

        static Border MakeInstalledAppRow(InstalledApp app) {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var check = new CheckBox { IsChecked = app.Selected, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            check.Checked += delegate(object s, RoutedEventArgs e) { app.Selected = true; UpdateUninstallSelection(); };
            check.Unchecked += delegate(object s, RoutedEventArgs e) { app.Selected = false; UpdateUninstallSelection(); };
            app.CheckBoxRef = check;
            Grid.SetColumn(check, 0);
            grid.Children.Add(check);

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock {
                Text = app.Name,
                FontSize = Tokens.FontBody,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushTitleText"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var meta = new List<string>();
            if (!string.IsNullOrEmpty(app.Publisher)) meta.Add(app.Publisher);
            if (!string.IsNullOrEmpty(app.Version)) meta.Add("v" + app.Version);
            if (app.InstallDate.HasValue) meta.Add("installed " + app.InstallDate.Value.ToString("yyyy-MM-dd"));
            if (app.IsMachine) meta.Add("machine-wide");

            stack.Children.Add(new TextBlock {
                Text = string.Join("  ·  ", meta.ToArray()),
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextMuted"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(stack, 1);
            grid.Children.Add(stack);

            var size = new TextBlock {
                Text = app.SizeMB > 0 ? FormatSize(app.SizeMB) : "--",
                FontSize = Tokens.FontCaption,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushAccent"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(size, 2);
            grid.Children.Add(size);

            return new Border {
                Background = ThemeBrush("BrushInnerPanel"),
                BorderBrush = ThemeBrush("BrushCardBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 4),
                Child = grid
            };
        }

        static int SelectedUninstallCount() {
            int count = 0;
            foreach (InstalledApp app in installedApps) if (app.Selected) count++;
            return count;
        }

        static void UpdateUninstallSelection() {
            int count = SelectedUninstallCount();
            if (txtUninstallSelection != null) {
                txtUninstallSelection.Text = count == 1 ? "1 selected" : count + " selected";
            }
            if (btnUninstallRun != null) btnUninstallRun.IsEnabled = count > 0 && !IsHubBusy;
            if (btnScanLeftovers != null) btnScanLeftovers.IsEnabled = count > 0 && !IsHubBusy;
        }

        // ---- uninstall ------------------------------------------------------

        static void StartUninstallAsync() {
            var selected = new List<InstalledApp>();
            foreach (InstalledApp app in installedApps) if (app.Selected) selected.Add(app);

            if (selected.Count == 0) {
                MessageBox.Show(mainWindow, "Tick at least one program first.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            bool anyMachine = false;
            foreach (InstalledApp app in selected) if (app.IsMachine) anyMachine = true;

            var sb = new StringBuilder();
            sb.AppendLine(string.Format("Uninstall {0} program(s)?", selected.Count));
            sb.AppendLine();
            for (int i = 0; i < selected.Count && i < 12; i++) sb.AppendLine("  • " + selected[i].Name);
            if (selected.Count > 12) sb.AppendLine(string.Format("  … and {0} more", selected.Count - 12));
            sb.AppendLine();
            sb.AppendLine("Each program's own uninstaller runs. Its dialogs may still ask for confirmation.");
            if (anyMachine) sb.AppendLine("Machine-wide programs need Administrator rights.");

            if (MessageBox.Show(mainWindow, sb.ToString(), "Confirm Uninstall",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) {
                return;
            }

            if (!HubBegin("Uninstalling programs", selected.Count, true)) return;

            var manifest = new StreamWriter(
                Path.Combine(LogDirectory(), "uninstall-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log"),
                false, Encoding.UTF8);
            manifest.WriteLine("# OmniClean " + CURRENT_VERSION + " uninstall manifest");
            manifest.WriteLine("# Started: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

            Task.Run(new Action(() => {
                int succeeded = 0;
                int failed = 0;
                CancellationToken token = HubToken;

                try {
                    for (int i = 0; i < selected.Count; i++) {
                        if (token.IsCancellationRequested) break;

                        InstalledApp app = selected[i];
                        int step = i + 1;
                        HubReport(step, selected.Count, "Uninstalling " + app.Name, app.Publisher);

                        string command = !string.IsNullOrEmpty(app.QuietUninstallString)
                            ? app.QuietUninstallString
                            : app.UninstallString;

                        string error;
                        bool ok = RunUninstallCommand(command, out error);

                        if (ok) succeeded++; else failed++;

                        string line = string.Format("[{0}] {1} -- {2}",
                            ok ? "OK" : "FAILED", app.Name, ok ? "uninstaller completed" : error);
                        RunOnUiAsync(delegate {
                            try { manifest.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + line); manifest.Flush(); } catch { }
                        });
                    }
                } finally {
                    bool cancelled = token.IsCancellationRequested;
                    RunOnUi(delegate {
                        try {
                            manifest.WriteLine(string.Format("# Finished: {0} succeeded, {1} failed{2}",
                                succeeded, failed, cancelled ? " (cancelled)" : ""));
                            manifest.Dispose();
                        } catch { }

                        foreach (InstalledApp app in selected) {
                            app.Selected = false;
                            if (app.CheckBoxRef != null) app.CheckBoxRef.IsChecked = false;
                        }

                        if (cancelled) HubFail("Uninstall cancelled.");
                        else HubComplete(string.Format("{0} uninstalled, {1} failed.", succeeded, failed));

                        HistoryAdd("uninstall", false, succeeded, failed, 0, null,
                            string.Format("Uninstalled {0} program(s)", succeeded));

                        // The list is stale after an uninstall.
                        installedApps.RemoveAll(delegate(InstalledApp a) { return a.Selected == false && selected.Contains(a); });
                        RenderInstalledApps();
                    });
                }
            }));
        }

        // Splits a registered uninstall command into an executable and its
        // arguments and runs it directly. The command is never handed to a
        // shell, so a hostile registry value cannot become an arbitrary
        // command line.
        static bool RunUninstallCommand(string command, out string error) {
            error = "";
            if (string.IsNullOrEmpty(command)) {
                error = "no uninstall command registered";
                return false;
            }

            string fileName;
            string arguments;
            if (!SplitCommand(command, out fileName, out arguments)) {
                error = "uninstall command could not be parsed";
                return false;
            }

            try {
                var psi = new ProcessStartInfo {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using (Process process = Process.Start(psi)) {
                    if (process == null) {
                        error = "uninstaller could not be started";
                        return false;
                    }
                    // Some uninstallers fork and exit immediately, so a
                    // timeout keeps one stuck program from blocking the batch.
                    if (!process.WaitForExit(15 * 60 * 1000)) {
                        try { process.Kill(); } catch { }
                        error = "uninstaller timed out";
                        return false;
                    }
                    if (process.ExitCode != 0) {
                        error = "uninstaller exited with code " + process.ExitCode;
                        return false;
                    }
                }
                return true;
            } catch (Exception ex) {
                error = ex.Message;
                return false;
            }
        }

        static bool SplitCommand(string command, out string fileName, out string arguments) {
            fileName = "";
            arguments = "";
            string trimmed = command.Trim();
            if (trimmed.Length == 0) return false;

            if (trimmed.StartsWith("\"")) {
                int closing = trimmed.IndexOf('"', 1);
                if (closing < 0) return false;
                fileName = trimmed.Substring(1, closing - 1);
                arguments = trimmed.Substring(closing + 1).Trim();
                return fileName.Length > 0;
            }

            int exeEnd = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeEnd > 0) {
                fileName = trimmed.Substring(0, exeEnd + 4);
                arguments = trimmed.Substring(exeEnd + 4).Trim();
                return true;
            }

            int space = trimmed.IndexOf(' ');
            if (space < 0) {
                fileName = trimmed;
                return true;
            }
            fileName = trimmed.Substring(0, space);
            arguments = trimmed.Substring(space + 1).Trim();
            return true;
        }

        // ---- leftovers ------------------------------------------------------

        static void ScanLeftovers() {
            var selected = new List<InstalledApp>();
            foreach (InstalledApp app in installedApps) if (app.Selected) selected.Add(app);

            if (selected.Count == 0) {
                MessageBox.Show(mainWindow,
                    "Tick the program(s) you want to check for leftovers first.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var found = new List<LeftoverItem>();
            foreach (InstalledApp app in selected) {
                foreach (string token in LeftoverTokens(app)) {
                    CollectLeftoverCandidates(token, found);
                }
                CollectRunKeyLeftovers(app.Name, found);
            }

            // Protected paths are filtered here as well as at deletion time:
            // a candidate the guard rejects must never even be listed.
            var safe = new List<LeftoverItem>();
            foreach (LeftoverItem item in found) {
                if (item.IsRegistryValue || !IsProtectedPath(item.Path)) safe.Add(item);
            }

            leftoverItems = safe;
            RenderLeftovers();
        }

        static List<string> LeftoverTokens(InstalledApp app) {
            var tokens = new List<string>();
            if (!string.IsNullOrEmpty(app.Publisher)) tokens.Add(app.Publisher);
            tokens.Add(app.Name);

            // Many publishers nest their data under a short brand folder
            // ("Adobe\Adobe Acrobat"), so the first word of the display name
            // is a useful extra candidate.
            int space = app.Name.IndexOf(' ');
            if (space > 2) tokens.Add(app.Name.Substring(0, space));

            return tokens;
        }

        static void CollectLeftoverCandidates(string token, List<LeftoverItem> found) {
            if (string.IsNullOrEmpty(token) || token.Length < 3) return;

            string[] roots = {
                SafeEnv("APPDATA"),
                SafeEnv("LOCALAPPDATA"),
                SafeEnv("PROGRAMDATA")
            };

            foreach (string root in roots) {
                if (string.IsNullOrEmpty(root)) continue;
                string candidate = Path.Combine(root, token);
                if (!PathExistsSafe(candidate)) continue;
                if (AlreadyListed(found, candidate)) continue;

                found.Add(new LeftoverItem {
                    Path = candidate,
                    IsDirectory = Directory.Exists(candidate),
                    Selected = true
                });
            }
        }

        static void CollectRunKeyLeftovers(string appName, List<LeftoverItem> found) {
            try {
                using (var key = Registry.CurrentUser.OpenSubKey(HKCU_RUN_KEY)) {
                    if (key == null) return;
                    foreach (string valueName in key.GetValueNames()) {
                        if (valueName.IndexOf(appName, StringComparison.OrdinalIgnoreCase) < 0
                            && appName.IndexOf(valueName, StringComparison.OrdinalIgnoreCase) < 0) {
                            continue;
                        }
                        string path = "HKCU\\" + HKCU_RUN_KEY + "\\" + valueName;
                        if (AlreadyListed(found, path)) continue;

                        found.Add(new LeftoverItem {
                            Path = path,
                            IsRegistryValue = true,
                            RegistryValueName = valueName,
                            Selected = true
                        });
                    }
                }
            } catch { }
        }

        static bool AlreadyListed(List<LeftoverItem> found, string path) {
            foreach (LeftoverItem item in found) {
                if (string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        static void RenderLeftovers() {
            if (pnlLeftovers == null || leftoverPanel == null) return;
            pnlLeftovers.Children.Clear();

            if (leftoverItems.Count == 0) {
                leftoverPanel.Visibility = Visibility.Collapsed;
                if (btnRemoveLeftovers != null) btnRemoveLeftovers.IsEnabled = false;
                MessageBox.Show(mainWindow,
                    "No leftover folders or startup values were found for the selected program(s).",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            leftoverPanel.Visibility = Visibility.Visible;
            if (txtLeftoverSummary != null) {
                txtLeftoverSummary.Text = string.Format("{0} leftover candidate(s) - review the list, then confirm removal",
                    leftoverItems.Count);
            }

            foreach (LeftoverItem item in leftoverItems) {
                var check = new CheckBox { IsChecked = item.Selected, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                item.CheckBoxRef = check;
                check.Checked += delegate(object s, RoutedEventArgs e) { item.Selected = true; UpdateLeftoverSelection(); };
                check.Unchecked += delegate(object s, RoutedEventArgs e) { item.Selected = false; UpdateLeftoverSelection(); };

                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(check);
                row.Children.Add(new TextBlock {
                    Text = (item.IsRegistryValue ? "[startup value] " : "[folder] ") + item.Path,
                    FontSize = Tokens.FontCaption,
                    Foreground = ThemeBrush("BrushTextSecondary"),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 620
                });

                pnlLeftovers.Children.Add(new Border {
                    Padding = new Thickness(0, 2, 0, 2),
                    Child = row
                });
            }

            UpdateLeftoverSelection();
        }

        static void UpdateLeftoverSelection() {
            int count = 0;
            foreach (LeftoverItem item in leftoverItems) if (item.Selected) count++;
            if (btnRemoveLeftovers != null) btnRemoveLeftovers.IsEnabled = count > 0;
        }

        // Removal is a separate, explicitly confirmed step: the candidate list
        // is shown above the button, and the protected-path guard is applied
        // again at the moment of deletion.
        static void RemoveSelectedLeftovers() {
            var targets = new List<LeftoverItem>();
            foreach (LeftoverItem item in leftoverItems) if (item.Selected) targets.Add(item);

            if (targets.Count == 0) return;

            var sb = new StringBuilder();
            sb.AppendLine(string.Format("Permanently delete {0} leftover item(s)?", targets.Count));
            sb.AppendLine();
            for (int i = 0; i < targets.Count && i < 15; i++) sb.AppendLine("  • " + targets[i].Path);
            if (targets.Count > 15) sb.AppendLine(string.Format("  … and {0} more", targets.Count - 15));
            sb.AppendLine();
            sb.AppendLine("This cannot be undone.");

            if (MessageBox.Show(mainWindow, sb.ToString(), "Confirm Leftover Removal",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) {
                return;
            }

            if (!HubBegin("Removing leftovers", targets.Count, true)) return;

            string manifestPath = Path.Combine(LogDirectory(),
                "leftovers-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            var manifest = new StreamWriter(manifestPath, false, Encoding.UTF8);
            manifest.WriteLine("# OmniClean " + CURRENT_VERSION + " leftover removal manifest");

            Task.Run(new Action(() => {
                int removed = 0;
                int failed = 0;
                CancellationToken token = HubToken;

                for (int i = 0; i < targets.Count; i++) {
                    if (token.IsCancellationRequested) break;
                    LeftoverItem item = targets[i];
                    HubReport(i + 1, targets.Count, "Removing leftover", item.Path);

                    bool ok = false;
                    string error = "";
                    try {
                        if (item.IsRegistryValue) {
                            using (var key = Registry.CurrentUser.OpenSubKey(HKCU_RUN_KEY, true)) {
                                if (key != null) {
                                    key.DeleteValue(item.RegistryValueName, false);
                                    ok = true;
                                } else {
                                    error = "run key not found";
                                }
                            }
                        } else if (IsProtectedPath(item.Path)) {
                            error = "blocked by the protected-path guard";
                        } else if (item.IsDirectory) {
                            Directory.Delete(item.Path, true);
                            ok = true;
                        } else {
                            File.Delete(item.Path);
                            ok = true;
                        }
                    } catch (Exception ex) {
                        error = ex.Message;
                    }

                    if (ok) removed++; else failed++;
                    string line = string.Format("[{0}] {1}{2}", ok ? "REMOVED" : "FAILED", item.Path,
                        ok ? "" : " -- " + error);
                    RunOnUiAsync(delegate {
                        try { manifest.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + line); manifest.Flush(); } catch { }
                    });
                }

                bool cancelled = token.IsCancellationRequested;
                RunOnUi(delegate {
                    try {
                        manifest.WriteLine(string.Format("# Finished: {0} removed, {1} failed", removed, failed));
                        manifest.Dispose();
                    } catch { }

                    if (cancelled) HubFail("Leftover removal cancelled.");
                    else HubComplete(string.Format("{0} leftover(s) removed, {1} failed.", removed, failed));

                    HistoryAdd("uninstall", false, removed, failed, 0, manifestPath,
                        string.Format("Removed {0} leftover item(s)", removed));

                    leftoverItems.Clear();
                    RenderLeftovers();
                });
            }));
        }
    }
}
