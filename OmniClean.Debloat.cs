// OmniClean.Debloat.cs - Windows Debloater for the native (WPF) edition.
//
// The debloat catalogue lives in debloat.json at the repository root, the
// same file the web edition uses. The heavy lifting (registry imports and
// AppX removal) is done by debloat.ps1, which reports progress as
// newline-delimited JSON while it runs. This file drives that engine and
// renders the result as a live progress bar, so the user sees real progress
// instead of a log file that only exists after the run finished.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace OmniClean
{
    // ---- data model -------------------------------------------------------

    class DebloatFeature
    {
        public string Id;
        public string FeatureId;
        public string Label;
        public string Category;
        public string RegFile;
        public bool RequiresAdmin;
        public bool Selected;
        public CheckBox CheckBoxRef;
    }

    class DebloatApp
    {
        public string Id;
        public string Label;
        public string Tier;
        public bool Selected;
        public CheckBox CheckBoxRef;
    }

    class DebloatCategory
    {
        public string Id;
        public string Name;
    }

    // ---- native debloater -------------------------------------------------

    public partial class Program
    {
        // ---- UI handles ----------------------------------------------------
        static StackPanel pnlDebloat;
        static ScrollViewer debloatScrollViewer;
        static StackPanel pnlDebloatProgressItems;
        static Border debloatProgressPanel;
        static ProgressBar debloatProgressBar;
        static TextBlock txtDebloatProgressLabel;
        static TextBlock txtDebloatProgressCount;
        static TextBlock txtDebloatProgressDetail;
        static TextBlock txtDebloatProgressSummary;
        static TextBlock txtDebloatSelection;
        static TextBlock txtDebloatSummary;
        static Button btnDebloatRun;
        static Button btnDebloatSafe;
        static Button btnDebloatAll;
        static Button btnDebloatNone;
        static CheckBox chkDebloatDryRun;

        // ---- state ----------------------------------------------------------
        static List<DebloatCategory> debloatCategories = new List<DebloatCategory>();
        static List<DebloatFeature> debloatFeatures = new List<DebloatFeature>();
        static List<DebloatApp> debloatApps = new List<DebloatApp>();
        static bool isDebloating;
        static bool debloatCatalogueLoaded;

        // =================================================================
        // Catalogue loading
        // =================================================================

        // The catalogue is read next to the executable first (so a released
        // build picks up an updated debloat.json), then from the embedded
        // manifest resource. Both are the very same file.
        static string LoadDebloatJson() {
            string[] candidates = {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "debloat.json"),
                Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "debloat.json"))
            };

            foreach (string candidate in candidates) {
                try {
                    if (!File.Exists(candidate)) continue;
                    string json = File.ReadAllText(candidate, Encoding.UTF8);
                    if (json.IndexOf("\"Features\"", StringComparison.Ordinal) >= 0) return json;
                } catch { }
            }

            try {
                Assembly assembly = Assembly.GetExecutingAssembly();
                using (Stream stream = assembly.GetManifestResourceStream("OmniClean.debloat.json")) {
                    if (stream == null) return null;
                    using (var reader = new StreamReader(stream, Encoding.UTF8)) {
                        return reader.ReadToEnd();
                    }
                }
            } catch {
                return null;
            }
        }

        static void LoadDebloatCatalogueAsync() {
            if (debloatCatalogueLoaded) return;
            debloatCatalogueLoaded = true;

            Task.Run(new Action(() => {
                string json = LoadDebloatJson();
                List<DebloatCategory> cats = new List<DebloatCategory>();
                List<DebloatFeature> feats = new List<DebloatFeature>();
                List<DebloatApp> apps = new List<DebloatApp>();

                try {
                    if (!string.IsNullOrEmpty(json)) {
                        var root = ParseJsonObject(json);

                        object rawCats;
                        if (root.TryGetValue("Categories", out rawCats)) {
                            var arr = rawCats as List<object>;
                            if (arr != null) {
                                foreach (object entry in arr) {
                                    var obj = entry as Dictionary<string, object>;
                                    if (obj == null) continue;
                                    cats.Add(new DebloatCategory {
                                        Id = GetString(obj, "id"),
                                        Name = GetString(obj, "name")
                                    });
                                }
                            }
                        }

                        object rawFeatures;
                        if (root.TryGetValue("Features", out rawFeatures)) {
                            var arr = rawFeatures as List<object>;
                            if (arr != null) {
                                foreach (object entry in arr) {
                                    var obj = entry as Dictionary<string, object>;
                                    if (obj == null) continue;
                                    feats.Add(new DebloatFeature {
                                        Id = GetString(obj, "id"),
                                        FeatureId = GetString(obj, "featureId"),
                                        Label = GetString(obj, "label"),
                                        Category = GetString(obj, "category"),
                                        RegFile = GetString(obj, "regFile"),
                                        RequiresAdmin = GetBool(obj, "requiresAdmin")
                                    });
                                }
                            }
                        }

                        object rawApps;
                        if (root.TryGetValue("Apps", out rawApps)) {
                            var arr = rawApps as List<object>;
                            if (arr != null) {
                                foreach (object entry in arr) {
                                    var obj = entry as Dictionary<string, object>;
                                    if (obj == null) continue;
                                    apps.Add(new DebloatApp {
                                        Id = GetString(obj, "id"),
                                        Label = GetString(obj, "label"),
                                        Tier = GetString(obj, "tier")
                                    });
                                }
                            }
                        }
                    }
                } catch (Exception ex) {
                    mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                        txtDebloatSummary.Text = "Could not load the debloat catalogue: " + ex.Message;
                    }));
                    return;
                }

                mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                    debloatCategories = cats;
                    debloatFeatures = feats;
                    debloatApps = apps;
                    RenderDebloatCatalogue();
                }));
            }));
        }

        // =================================================================
        // Rendering
        // =================================================================

        static void RenderDebloatCatalogue() {
            if (pnlDebloat == null) return;
            pnlDebloat.Children.Clear();

            if (debloatFeatures.Count == 0 && debloatApps.Count == 0) {
                pnlDebloat.Children.Add(MakeDebloatNote("No debloat targets are available."));
                txtDebloatSummary.Text = "No debloat targets are available.";
                UpdateDebloatSelection();
                return;
            }

            int featureCount = debloatFeatures.Count;
            int appCount = debloatApps.Count;
            txtDebloatSummary.Text = string.Format(
                "{0} tweaks and {1} removable apps, grouped by category. Third-party apps are never selected automatically.",
                featureCount, appCount);

            // ---- feature groups --------------------------------------------
            foreach (DebloatCategory cat in debloatCategories) {
                var entries = new List<DebloatFeature>();
                foreach (DebloatFeature f in debloatFeatures) {
                    if (string.Equals(f.Category, cat.Id, StringComparison.OrdinalIgnoreCase)) entries.Add(f);
                }
                if (entries.Count == 0) continue;
                pnlDebloat.Children.Add(MakeDebloatGroupHeader(cat.Name, entries.Count));
                foreach (DebloatFeature f in entries) {
                    pnlDebloat.Children.Add(MakeDebloatFeatureRow(f));
                }
            }

            // ---- app groups, split by tier --------------------------------
            pnlDebloat.Children.Add(MakeDebloatGroupHeader("Safe to Remove Apps", 0));
            int safeCount = 0;
            foreach (DebloatApp a in debloatApps) {
                if (a.Tier != "safe") continue;
                safeCount++;
                pnlDebloat.Children.Add(MakeDebloatAppRow(a));
            }
            if (safeCount == 0) pnlDebloat.Children.RemoveAt(pnlDebloat.Children.Count - 1);

            pnlDebloat.Children.Add(MakeDebloatGroupHeader("Recommended Apps", 0));
            int recCount = 0;
            foreach (DebloatApp a in debloatApps) {
                if (a.Tier != "recommended") continue;
                recCount++;
                pnlDebloat.Children.Add(MakeDebloatAppRow(a));
            }
            if (recCount == 0) pnlDebloat.Children.RemoveAt(pnlDebloat.Children.Count - 1);

            pnlDebloat.Children.Add(MakeDebloatGroupHeader("Third-Party Apps (installed by you)", 0));
            int thirdCount = 0;
            foreach (DebloatApp a in debloatApps) {
                if (a.Tier != "thirdparty") continue;
                thirdCount++;
                pnlDebloat.Children.Add(MakeDebloatAppRow(a));
            }
            if (thirdCount == 0) pnlDebloat.Children.RemoveAt(pnlDebloat.Children.Count - 1);

            // Pre-select the safe preset so the panel is usable immediately.
            SelectDebloatSafePreset();

            // Scroll back to the top: selecting the preset toggles many
            // checkboxes, and the last one would otherwise pull the list to
            // the bottom before the user has seen anything.
            if (debloatScrollViewer != null) {
                debloatScrollViewer.ScrollToTop();
            }

            UpdateDebloatSelection();
        }

        static Border MakeDebloatGroupHeader(string title, int count) {
            var border = new Border {
                Background = ThemeBrush("BrushInnerPanel"),
                BorderBrush = ThemeBrush("BrushCardBorder"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(0, 12, 0, 6),
                Padding = new Thickness(10, 7, 10, 7)
            };
            var tb = new TextBlock {
                Text = title,
                FontSize = Tokens.FontBody,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushTitleText")
            };
            border.Child = tb;
            return border;
        }

        static TextBlock MakeDebloatNote(string text) {
            return new TextBlock {
                Text = text,
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextMuted"),
                Margin = new Thickness(0, 6, 0, 6),
                TextWrapping = TextWrapping.Wrap
            };
        }

        static Border MakeDebloatRow(CheckBox visibleCheck, string label, string meta) {
            var grid = new Grid { Margin = new Thickness(4, 2, 4, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            visibleCheck.Margin = new Thickness(2, 2, 8, 2);
            visibleCheck.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(visibleCheck, 0);

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock {
                Text = label,
                FontSize = Tokens.FontBody,
                Foreground = ThemeBrush("BrushTitleText"),
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(meta)) {
                stack.Children.Add(new TextBlock {
                    Text = meta,
                    FontSize = Tokens.FontCaption,
                    Foreground = ThemeBrush("BrushTextMuted")
                });
            }
            Grid.SetColumn(stack, 1);
            grid.Children.Add(visibleCheck);
            grid.Children.Add(stack);

            var border = new Border {
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 2),
                Child = grid
            };
            return border;
        }

        static Border MakeDebloatFeatureRow(DebloatFeature feature) {
            string meta = feature.FeatureId;
            if (feature.RequiresAdmin) meta += "  ·  needs Administrator";
            var check = new CheckBox { IsChecked = false };
            var row = MakeDebloatRow(check, feature.Label, meta);
            check.Checked += (s, e) => { feature.Selected = true; UpdateDebloatSelection(); };
            check.Unchecked += (s, e) => { feature.Selected = false; UpdateDebloatSelection(); };
            feature.CheckBoxRef = check;
            return row;
        }

        static Border MakeDebloatAppRow(DebloatApp app) {
            string tierLabel = app.Tier == "safe" ? "Safe"
                : app.Tier == "thirdparty" ? "Third-party"
                : app.Tier == "advanced" ? "Advanced"
                : "Recommended";
            string meta = app.Id + "  ·  " + tierLabel;

            var check = new CheckBox { IsChecked = false };
            var row = MakeDebloatRow(check, app.Label, meta);
            check.Checked += (s, e) => { app.Selected = true; UpdateDebloatSelection(); };
            check.Unchecked += (s, e) => { app.Selected = false; UpdateDebloatSelection(); };
            app.CheckBoxRef = check;
            return row;
        }

        // =================================================================
        // Selection
        // =================================================================

        static void SelectDebloatSafePreset() {
            foreach (DebloatApp a in debloatApps) {
                bool want = (a.Tier == "safe");
                a.Selected = want;
                if (a.CheckBoxRef != null) a.CheckBoxRef.IsChecked = want;
            }
            foreach (DebloatFeature f in debloatFeatures) {
                bool want = string.Equals(f.Category, "privacy", StringComparison.OrdinalIgnoreCase);
                f.Selected = want;
                if (f.CheckBoxRef != null) f.CheckBoxRef.IsChecked = want;
            }
        }

        static void SelectDebloatAll() {
            foreach (DebloatApp a in debloatApps) {
                a.Selected = true;
                if (a.CheckBoxRef != null) a.CheckBoxRef.IsChecked = true;
            }
            foreach (DebloatFeature f in debloatFeatures) {
                f.Selected = true;
                if (f.CheckBoxRef != null) f.CheckBoxRef.IsChecked = true;
            }
        }

        static void SelectDebloatNone() {
            foreach (DebloatApp a in debloatApps) {
                a.Selected = false;
                if (a.CheckBoxRef != null) a.CheckBoxRef.IsChecked = false;
            }
            foreach (DebloatFeature f in debloatFeatures) {
                f.Selected = false;
                if (f.CheckBoxRef != null) f.CheckBoxRef.IsChecked = false;
            }
        }

        static int DebloatSelectedCount() {
            int count = 0;
            foreach (DebloatApp a in debloatApps) if (a.Selected) count++;
            foreach (DebloatFeature f in debloatFeatures) if (f.Selected) count++;
            return count;
        }

        static void UpdateDebloatSelection() {
            int count = DebloatSelectedCount();
            if (txtDebloatSelection != null) {
                txtDebloatSelection.Text = count == 1 ? "1 selected" : count + " selected";
            }
            if (btnDebloatRun != null) {
                btnDebloatRun.IsEnabled = count > 0 && !isDebloating;
                bool dryRun = chkDebloatDryRun != null && chkDebloatDryRun.IsChecked == true;
                btnDebloatRun.Content = dryRun ? "Preview Debloat" : "Apply Debloat";
            }
        }

        // =================================================================
        // Running the debloat engine
        // =================================================================

        static string ResolveDebloatScriptPath() {
            string[] candidates = {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "debloat.ps1"),
                Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "debloat.ps1"))
            };
            foreach (string candidate in candidates) {
                try {
                    if (File.Exists(candidate)) return candidate;
                } catch { }
            }
            return null;
        }

        static void StartDebloatAsync() {
            if (isDebloating) return;

            var selectedFeatures = new List<string>();
            foreach (DebloatFeature f in debloatFeatures) if (f.Selected) selectedFeatures.Add(f.Id);
            var selectedApps = new List<string>();
            foreach (DebloatApp a in debloatApps) if (a.Selected) selectedApps.Add(a.Id);

            if (selectedFeatures.Count == 0 && selectedApps.Count == 0) {
                MessageBox.Show(mainWindow,
                    "No debloat targets are selected. Tick at least one target first.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            bool dryRun = chkDebloatDryRun != null && chkDebloatDryRun.IsChecked == true;
            string prompt = dryRun
                ? string.Format("Preview Mode is ON (Dry Run) - nothing will be changed.\r\n\r\nSimulate {0} tweak(s) and {1} app removal(s)?",
                    selectedFeatures.Count, selectedApps.Count)
                : string.Format("This will apply {0} registry tweak(s) and remove {1} app(s).\r\n\r\nA registry backup is taken before anything changes.\r\n\r\nContinue?",
                    selectedFeatures.Count, selectedApps.Count);

            if (MessageBox.Show(mainWindow, prompt,
                dryRun ? "Confirm Preview Run (No Changes)" : "Confirm Debloat",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) {
                return;
            }

            string script = ResolveDebloatScriptPath();
            if (script == null) {
                MessageBox.Show(mainWindow,
                    "debloat.ps1 was not found next to the executable. The native debloater needs the engine script.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // The hub owns the busy gate, so a debloat run can never overlap a
            // cleanup or a scan.
            if (!HubBegin(dryRun ? "Previewing debloat" : "Applying debloat",
                    selectedFeatures.Count + selectedApps.Count, false)) {
                MessageBox.Show(mainWindow, "Another operation is already running.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            isDebloating = true;
            UpdateDebloatSelection();
            ResetDebloatProgress();

            Task.Run(new Action(() => {
                try {
                    RunDebloatEngine(script, selectedFeatures, selectedApps, dryRun);
                } catch (Exception ex) {
                    mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                        DebloatFinish(false, "Debloat failed: " + ex.Message, 0, 0, 0, null);
                    }));
                }
            }));
        }

        // Runs debloat.ps1 and turns its newline-delimited JSON progress
        // events into progress-bar updates. The bar advances as each event
        // arrives, while the run is still in flight.
        static void RunDebloatEngine(string script, List<string> features, List<string> apps, bool dryRun) {
            var psi = new ProcessStartInfo {
                FileName = "powershell.exe",
                Arguments = string.Format(
                    "-NoProfile -ExecutionPolicy Bypass -File \"{0}\" -Features \"{1}\" -Apps \"{2}\"{3}",
                    script,
                    string.Join(",", features.ToArray()),
                    string.Join(",", apps.ToArray()),
                    dryRun ? " -DryRun" : ""),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
            };

            using (Process process = Process.Start(psi)) {
                if (process == null) throw new InvalidOperationException("Could not start the debloat engine.");

                bool sawDone = false;
                bool success = false;
                int applied = 0, failed = 0, skipped = 0;
                string backup = null;
                string error = null;

                // The engine writes newline-delimited JSON as it works. The
                // output has to be read line by line while the process is
                // still running - reading to the end first would buffer
                // every event until the run finished, and the progress bar
                // would only jump from empty to complete.
                string stderr = string.Empty;
                var stderrDone = new System.Threading.ManualResetEvent(false);
                var standardError = new System.Threading.Thread(delegate() {
                    try {
                        stderr = process.StandardError.ReadToEnd();
                    } catch { }
                    stderrDone.Set();
                });
                standardError.IsBackground = true;
                standardError.Start();

                string line;
                while ((line = process.StandardOutput.ReadLine()) != null) {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0) continue;

                    Dictionary<string, object> evt;
                    try {
                        evt = ParseJsonObject(trimmed);
                    } catch {
                        continue;
                    }
                    if (evt == null) continue;

                    string type = GetString(evt, "type");

                    if (type == "start") {
                        int total = GetInt(evt, "total");
                        mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                            txtDebloatProgressLabel.Text = dryRun ? "Preparing preview..." : "Preparing...";
                            txtDebloatProgressCount.Text = "0 / " + total;
                            debloatProgressBar.Value = 0;
                        }));
                    } else if (type == "progress") {
                        int step = GetInt(evt, "step");
                        int total = GetInt(evt, "total");
                        string label = GetString(evt, "label");
                        string detail = GetString(evt, "detail");
                        HubReport(step, total, label, detail);
                        mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                            txtDebloatProgressLabel.Text = label;
                            txtDebloatProgressCount.Text = step + " / " + total;
                            if (total > 0) {
                                debloatProgressBar.Value = Math.Max(0, Math.Min(100, (double)step / total * 100.0));
                            }
                            txtDebloatProgressDetail.Text = detail;
                        }));
                    } else if (type == "item") {
                        string label = GetString(evt, "label");
                        string status = GetString(evt, "status");
                        string message = GetString(evt, "message");
                        mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                            AddDebloatProgressItem(label, status, message);
                        }));
                    } else if (type == "done") {
                        sawDone = true;
                        success = GetBool(evt, "success");
                        applied = GetInt(evt, "applied");
                        failed = GetInt(evt, "failed");
                        skipped = GetInt(evt, "skipped");
                        backup = GetString(evt, "backup");
                        error = GetString(evt, "error");
                    }
                }

                process.WaitForExit();
                stderrDone.WaitOne(5000);

                if (!sawDone) {
                    string message = string.IsNullOrEmpty(stderr)
                        ? "The debloat engine ended without reporting a result."
                        : stderr.Trim();
                    if (message.Length > 300) message = message.Substring(0, 300);
                    mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                        DebloatFinish(false, message, 0, 0, 0, null);
                    }));
                    return;
                }

                mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                    DebloatFinish(success, error, applied, failed, skipped, backup);
                    if (success && !dryRun) {
                        // A live run feeds the Restore page so each applied
                        // tweak can be reverted individually.
                        RecordAppliedTweaks(features);
                    }
                }));
            }
        }

        // ---- progress UI helpers -------------------------------------------

        // The taxonomy JSON reader has no numeric accessor, so the debloat
        // engine's counters are read through this one.
        static int GetInt(Dictionary<string, object> obj, string key) {
            object raw;
            if (obj == null || !obj.TryGetValue(key, out raw) || raw == null) return 0;
            try {
                if (raw is double) return (int)(double)raw;
                if (raw is float) return (int)(float)raw;
                if (raw is long) return (int)(long)raw;
                return int.Parse(raw.ToString());
            } catch {
                return 0;
            }
        }

        static void ResetDebloatProgress() {
            if (debloatProgressPanel == null) return;
            debloatProgressPanel.Visibility = Visibility.Visible;
            if (pnlDebloatProgressItems != null) pnlDebloatProgressItems.Children.Clear();
            if (txtDebloatProgressLabel != null) txtDebloatProgressLabel.Text = "Preparing...";
            if (txtDebloatProgressCount != null) txtDebloatProgressCount.Text = "0 / 0";
            if (txtDebloatProgressDetail != null) txtDebloatProgressDetail.Text = "";
            if (txtDebloatProgressSummary != null) txtDebloatProgressSummary.Text = "";
            if (debloatProgressBar != null) debloatProgressBar.Value = 0;
        }

        static void AddDebloatProgressItem(string label, string status, string message) {
            if (pnlDebloatProgressItems == null) return;

            string iconName = "info";
            string brushKey = "BrushTextSecondary";
            if (status == "ok") { iconName = "check"; brushKey = "BrushSuccess"; }
            else if (status == "failed") { iconName = "close"; brushKey = "BrushDanger"; }
            else if (status == "skipped") { iconName = "minus"; brushKey = "BrushWarning"; }

            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = Icons.Create(iconName, ThemeBrush(brushKey));
            icon.Width = Tokens.IconSmall;
            icon.Height = Tokens.IconSmall;
            icon.Margin = new Thickness(0, 2, 8, 0);
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brushKey);
            Grid.SetColumn(icon, 0);

            var name = new TextBlock {
                Text = label,
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextSecondary"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(name, 1);

            var detail = new TextBlock {
                Text = message,
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextMuted"),
                Margin = new Thickness(10, 0, 0, 0),
                MaxWidth = 320,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(detail, 2);

            row.Children.Add(icon);
            row.Children.Add(name);
            row.Children.Add(detail);
            pnlDebloatProgressItems.Children.Add(row);
        }

        static void DebloatFinish(bool success, string error, int applied, int failed, int skipped, string backup) {
            isDebloating = false;

            if (debloatProgressBar != null) {
                debloatProgressBar.Value = success ? 100 : debloatProgressBar.Value;
                debloatProgressBar.Foreground = success
                    ? ThemeBrush("BrushSuccess")
                    : ThemeBrush("BrushDanger");
            }
            if (txtDebloatProgressLabel != null) {
                txtDebloatProgressLabel.Text = success ? "Debloat complete" : "Debloat finished with errors";
            }
            if (txtDebloatProgressSummary != null) {
                string summary = applied + " applied";
                if (skipped > 0) summary += "  ·  " + skipped + " skipped";
                if (failed > 0) summary += "  ·  " + failed + " failed";
                txtDebloatProgressSummary.Text = summary;
            }
            if (txtDebloatProgressDetail != null) {
                txtDebloatProgressDetail.Text = !string.IsNullOrEmpty(error)
                    ? error
                    : (!string.IsNullOrEmpty(backup) ? "Registry backup: " + backup : "");
            }

            UpdateDebloatSelection();

            bool dryRun = chkDebloatDryRun != null && chkDebloatDryRun.IsChecked == true;
            string runSummary = applied + " applied";
            if (skipped > 0) runSummary += ", " + skipped + " skipped";
            if (failed > 0) runSummary += ", " + failed + " failed";

            if (success) HubComplete(runSummary);
            else HubFail(string.IsNullOrEmpty(error) ? "Debloat finished with errors." : error);

            // A preview records what would have happened; a live run records
            // what did. Both belong in the audit trail.
            HistoryAdd("debloat", dryRun, dryRun ? 0 : applied, failed, 0, null,
                (dryRun ? "Preview: " : "") + runSummary);

            string message = success
                ? "Debloat finished successfully. " + applied + " target(s) applied."
                : "Debloat finished with " + failed + " failure(s). See the progress list for details.";
            MessageBox.Show(mainWindow, message, "OmniClean",
                MessageBoxButton.OK,
                success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
    }
}
