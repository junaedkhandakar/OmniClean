// OmniClean.History.cs - the operation history index and the History page.
//
// Every destructive operation already writes a manifest into
// %APPDATA%\OmniClean\logs. That file stays the source of truth; this file
// only keeps a small index (history.json, same folder) so the History page can
// list runs, total the space reclaimed over time and open the manifest behind
// any row without re-parsing every log on startup.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OmniClean {
    class HistoryEntry {
        public DateTime Timestamp;
        public string Type;          // clean | debloat | uninstall | restore
        public bool DryRun;
        public long Items;
        public long Failures;
        public double FreedMB;
        public string ManifestPath;
        public string Summary;
    }

    partial class Program {
        static List<HistoryEntry> historyEntries = new List<HistoryEntry>();
        static HistoryEntry selectedHistoryEntry;

        static StackPanel pnlHistoryList;
        static StackPanel pnlHistoryDetail;
        static TextBlock txtHistoryTotals;
        static ComboBox cmbHistoryType;
        static ComboBox cmbHistoryRange;
        static Button btnHistoryRefresh;
        static Button btnHistoryExport;
        static Button btnHistoryOpenManifest;
        static Button btnHistoryClear;

        static readonly string[] HistoryTypes = { "All types", "Clean", "Debloat", "Uninstall", "Restore" };
        static readonly string[] HistoryRanges = { "All time", "Last 7 days", "Last 30 days", "Last 90 days" };

        static string LogDirectory() {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmniClean", "logs");
        }

        static string HistoryIndexPath() {
            return Path.Combine(LogDirectory(), "history.json");
        }

        // ---- index ----------------------------------------------------------

        static void LoadHistory() {
            historyEntries = new List<HistoryEntry>();
            try {
                string path = HistoryIndexPath();
                if (!File.Exists(path)) return;

                var root = ParseJsonObject(File.ReadAllText(path, Encoding.UTF8));
                object rawEntries;
                if (!root.TryGetValue("entries", out rawEntries)) return;
                var array = rawEntries as List<object>;
                if (array == null) return;

                foreach (object item in array) {
                    var obj = item as Dictionary<string, object>;
                    if (obj == null) continue;

                    DateTime stamp;
                    if (!DateTime.TryParse(GetString(obj, "timestamp"), CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out stamp)) {
                        continue;
                    }

                    historyEntries.Add(new HistoryEntry {
                        Timestamp = stamp,
                        Type = GetString(obj, "type"),
                        DryRun = GetBool(obj, "dryRun"),
                        Items = GetInt(obj, "items"),
                        Failures = GetInt(obj, "failures"),
                        FreedMB = GetDouble(obj, "freedMB"),
                        ManifestPath = GetString(obj, "manifest"),
                        Summary = GetString(obj, "summary")
                    });
                }

                historyEntries.Sort(delegate(HistoryEntry a, HistoryEntry b) {
                    return b.Timestamp.CompareTo(a.Timestamp);
                });
            } catch {
                // A damaged index must never break the app: fall back to an
                // empty list and rebuild it as new operations are recorded.
                historyEntries = new List<HistoryEntry>();
            }
        }

        static void SaveHistory() {
            try {
                Directory.CreateDirectory(LogDirectory());
                var sb = new StringBuilder();
                sb.Append("{\r\n  \"entries\": [\r\n");
                for (int i = 0; i < historyEntries.Count; i++) {
                    HistoryEntry entry = historyEntries[i];
                    sb.Append("    {");
                    sb.Append("\"timestamp\": ").Append(JsonString(entry.Timestamp.ToString("o", CultureInfo.InvariantCulture))).Append(", ");
                    sb.Append("\"type\": ").Append(JsonString(entry.Type)).Append(", ");
                    sb.Append("\"dryRun\": ").Append(entry.DryRun ? "true" : "false").Append(", ");
                    sb.Append("\"items\": ").Append(entry.Items).Append(", ");
                    sb.Append("\"failures\": ").Append(entry.Failures).Append(", ");
                    sb.Append("\"freedMB\": ").Append(entry.FreedMB.ToString("F2", CultureInfo.InvariantCulture)).Append(", ");
                    sb.Append("\"manifest\": ").Append(JsonString(entry.ManifestPath)).Append(", ");
                    sb.Append("\"summary\": ").Append(JsonString(entry.Summary));
                    sb.Append("}");
                    if (i < historyEntries.Count - 1) sb.Append(",");
                    sb.Append("\r\n");
                }
                sb.Append("  ]\r\n}\r\n");
                File.WriteAllText(HistoryIndexPath(), sb.ToString(), Encoding.UTF8);
            } catch { }
        }

        static double GetDouble(Dictionary<string, object> obj, string key) {
            object raw;
            if (obj == null || !obj.TryGetValue(key, out raw) || raw == null) return 0;
            if (raw is double) return (double)raw;
            double parsed;
            if (double.TryParse(raw.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) return parsed;
            return 0;
        }

        // Called by every operation type once its manifest is closed.
        static void HistoryAdd(string type, bool dryRun, long items, long failures, double freedMB, string manifestPath, string summary) {
            if (historyEntries.Count == 0) LoadHistory();

            historyEntries.Insert(0, new HistoryEntry {
                Timestamp = DateTime.Now,
                Type = type,
                DryRun = dryRun,
                Items = items,
                Failures = failures,
                FreedMB = freedMB,
                ManifestPath = manifestPath,
                Summary = summary
            });

            SaveHistory();
            UpdateFooter();
            if (pnlHistoryList != null) RefreshHistoryView();
        }

        // Drops index rows - and the manifests behind them - that are older
        // than the retention setting.
        static void PruneHistory() {
            try {
                if (historyEntries.Count == 0) LoadHistory();
                int days = appSettings.HistoryRetentionDays;
                if (days <= 0) return;

                DateTime cutoff = DateTime.Now.AddDays(-days);
                var kept = new List<HistoryEntry>();
                foreach (HistoryEntry entry in historyEntries) {
                    if (entry.Timestamp >= cutoff) {
                        kept.Add(entry);
                        continue;
                    }
                    try {
                        if (!string.IsNullOrEmpty(entry.ManifestPath) && File.Exists(entry.ManifestPath)) {
                            File.Delete(entry.ManifestPath);
                        }
                    } catch { }
                }

                if (kept.Count != historyEntries.Count) {
                    historyEntries = kept;
                    SaveHistory();
                }
            } catch { }
        }

        // ---- page -----------------------------------------------------------

        static void InitHistoryUi() {
            pnlHistoryList = mainWindow.FindName("pnlHistoryList") as StackPanel;
            pnlHistoryDetail = mainWindow.FindName("pnlHistoryDetail") as StackPanel;
            txtHistoryTotals = mainWindow.FindName("txtHistoryTotals") as TextBlock;
            cmbHistoryType = mainWindow.FindName("cmbHistoryType") as ComboBox;
            cmbHistoryRange = mainWindow.FindName("cmbHistoryRange") as ComboBox;
            btnHistoryRefresh = mainWindow.FindName("btnHistoryRefresh") as Button;
            btnHistoryExport = mainWindow.FindName("btnHistoryExport") as Button;
            btnHistoryOpenManifest = mainWindow.FindName("btnHistoryOpenManifest") as Button;
            btnHistoryClear = mainWindow.FindName("btnHistoryClear") as Button;

            if (cmbHistoryType != null) {
                cmbHistoryType.Items.Clear();
                foreach (string name in HistoryTypes) cmbHistoryType.Items.Add(name);
                cmbHistoryType.SelectedIndex = 0;
                cmbHistoryType.SelectionChanged += delegate(object s, SelectionChangedEventArgs e) { RefreshHistoryView(); };
            }

            if (cmbHistoryRange != null) {
                cmbHistoryRange.Items.Clear();
                foreach (string name in HistoryRanges) cmbHistoryRange.Items.Add(name);
                cmbHistoryRange.SelectedIndex = 0;
                cmbHistoryRange.SelectionChanged += delegate(object s, SelectionChangedEventArgs e) { RefreshHistoryView(); };
            }

            if (btnHistoryRefresh != null) btnHistoryRefresh.Click += delegate(object s, RoutedEventArgs e) {
                LoadHistory();
                RefreshHistoryView();
            };
            if (btnHistoryExport != null) btnHistoryExport.Click += delegate(object s, RoutedEventArgs e) { ExportHistoryCsv(); };
            if (btnHistoryOpenManifest != null) btnHistoryOpenManifest.Click += delegate(object s, RoutedEventArgs e) { OpenSelectedManifest(); };
            if (btnHistoryClear != null) btnHistoryClear.Click += delegate(object s, RoutedEventArgs e) { DeleteOldHistoryEntries(); };

            LoadHistory();
        }

        static List<HistoryEntry> FilteredHistory() {
            var result = new List<HistoryEntry>();

            string type = "all";
            if (cmbHistoryType != null && cmbHistoryType.SelectedIndex > 0 && cmbHistoryType.SelectedIndex < HistoryTypes.Length) {
                type = HistoryTypes[cmbHistoryType.SelectedIndex].ToLowerInvariant();
            }

            int rangeDays = 0;
            if (cmbHistoryRange != null) {
                switch (cmbHistoryRange.SelectedIndex) {
                    case 1: rangeDays = 7; break;
                    case 2: rangeDays = 30; break;
                    case 3: rangeDays = 90; break;
                }
            }
            DateTime cutoff = rangeDays > 0 ? DateTime.Now.AddDays(-rangeDays) : DateTime.MinValue;

            foreach (HistoryEntry entry in historyEntries) {
                if (type != "all" && !string.Equals(entry.Type, type, StringComparison.OrdinalIgnoreCase)) continue;
                if (rangeDays > 0 && entry.Timestamp < cutoff) continue;
                result.Add(entry);
            }
            return result;
        }

        static void RefreshHistoryView() {
            if (pnlHistoryList == null) return;
            pnlHistoryList.Children.Clear();

            List<HistoryEntry> entries = FilteredHistory();

            double totalFreed = 0;
            long totalItems = 0;
            foreach (HistoryEntry entry in entries) {
                if (entry.DryRun) continue;
                totalFreed += entry.FreedMB;
                totalItems += entry.Items;
            }

            if (txtHistoryTotals != null) {
                txtHistoryTotals.Text = entries.Count == 0
                    ? "No operations recorded yet. Every run writes an auditable manifest."
                    : string.Format("{0} run(s) shown  ·  {1} item(s) removed  ·  {2} reclaimed in total",
                        entries.Count, totalItems, FormatSize(totalFreed));
            }

            if (entries.Count == 0) {
                pnlHistoryList.Children.Add(MakeMutedNote("Nothing matches this filter."));
                RenderHistoryDetail(null);
                return;
            }

            foreach (HistoryEntry entry in entries) {
                pnlHistoryList.Children.Add(MakeHistoryRow(entry));
            }

            RenderHistoryDetail(entries[0]);
        }

        static Border MakeHistoryRow(HistoryEntry entry) {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock {
                Text = string.Format("{0}  ·  {1}{2}",
                    entry.Timestamp.ToString("yyyy-MM-dd HH:mm"),
                    entry.Type.ToUpperInvariant(),
                    entry.DryRun ? "  (preview)" : ""),
                FontSize = Tokens.FontCaption,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushTitleText")
            });
            stack.Children.Add(new TextBlock {
                Text = string.IsNullOrEmpty(entry.Summary)
                    ? string.Format("{0} item(s), {1} failure(s), {2} freed", entry.Items, entry.Failures, FormatSize(entry.FreedMB))
                    : entry.Summary,
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextSecondary"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(stack, 0);
            grid.Children.Add(stack);

            var size = new TextBlock {
                Text = entry.DryRun ? "preview" : FormatSize(entry.FreedMB),
                FontSize = Tokens.FontCaption,
                FontWeight = FontWeights.SemiBold,
                Foreground = entry.DryRun ? ThemeBrush("BrushTextMuted") : ThemeBrush("BrushAccent"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(size, 1);
            grid.Children.Add(size);

            var border = new Border {
                Background = ThemeBrush("BrushInnerPanel"),
                BorderBrush = ThemeBrush("BrushCardBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Cursor = Cursors.Hand,
                Child = grid
            };

            HistoryEntry captured = entry;
            border.MouseLeftButtonUp += delegate(object s, System.Windows.Input.MouseButtonEventArgs e) {
                RenderHistoryDetail(captured);
            };
            return border;
        }

        static void RenderHistoryDetail(HistoryEntry entry) {
            if (pnlHistoryDetail == null) return;
            pnlHistoryDetail.Children.Clear();
            selectedHistoryEntry = entry;

            if (entry == null) {
                pnlHistoryDetail.Children.Add(MakeMutedNote("Select a run to see what it did."));
                return;
            }

            pnlHistoryDetail.Children.Add(new TextBlock {
                Text = entry.Type.ToUpperInvariant() + (entry.DryRun ? " (preview)" : ""),
                FontSize = Tokens.FontBody,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushTitleText"),
                Margin = new Thickness(0, 0, 0, 6)
            });
            pnlHistoryDetail.Children.Add(new TextBlock {
                Text = entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"),
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextMuted"),
                Margin = new Thickness(0, 0, 0, 8)
            });
            pnlHistoryDetail.Children.Add(new TextBlock {
                Text = string.Format("Items removed: {0}\r\nFailures: {1}\r\nSpace freed: {2}",
                    entry.Items, entry.Failures, entry.DryRun ? "0 (preview)" : FormatSize(entry.FreedMB)),
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextSecondary"),
                Margin = new Thickness(0, 0, 0, 8)
            });

            // The manifest is the audit trail, so the detail pane shows the
            // real per-item lines rather than a summary invented here.
            string manifest = ReadManifestTail(entry.ManifestPath, 120);
            pnlHistoryDetail.Children.Add(new TextBlock {
                Text = string.IsNullOrEmpty(manifest) ? "No manifest file is available for this run." : manifest,
                FontSize = Tokens.FontCaption,
                FontFamily = new FontFamily("Consolas"),
                Foreground = ThemeBrush("BrushTextSecondary"),
                TextWrapping = TextWrapping.NoWrap
            });
        }

        static string ReadManifestTail(string path, int maxLines) {
            try {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                int start = Math.Max(0, lines.Length - maxLines);
                var sb = new StringBuilder();
                for (int i = start; i < lines.Length; i++) {
                    sb.AppendLine(lines[i]);
                }
                return sb.ToString().TrimEnd();
            } catch {
                return "";
            }
        }

        static void OpenSelectedManifest() {
            if (selectedHistoryEntry == null || string.IsNullOrEmpty(selectedHistoryEntry.ManifestPath)) {
                MessageBox.Show(mainWindow, "Select a run first.", "OmniClean",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!File.Exists(selectedHistoryEntry.ManifestPath)) {
                MessageBox.Show(mainWindow, "The manifest for this run is no longer on disk.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try {
                Process.Start(new ProcessStartInfo(selectedHistoryEntry.ManifestPath) { UseShellExecute = true });
            } catch (Exception ex) {
                MessageBox.Show(mainWindow, "Could not open the manifest: " + ex.Message,
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        static void ExportHistoryCsv() {
            List<HistoryEntry> entries = FilteredHistory();
            if (entries.Count == 0) {
                MessageBox.Show(mainWindow, "There is nothing to export for this filter.", "OmniClean",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try {
                var dialog = new Microsoft.Win32.SaveFileDialog();
                dialog.FileName = string.Format("OmniClean_History_{0:yyyyMMdd_HHmmss}.csv", DateTime.Now);
                dialog.Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*";
                if (dialog.ShowDialog() != true) return;

                var sb = new StringBuilder();
                sb.AppendLine("timestamp,type,dryRun,items,failures,freedMB,summary,manifest");
                foreach (HistoryEntry entry in entries) {
                    sb.AppendLine(string.Join(",", new string[] {
                        CsvField(entry.Timestamp.ToString("o", CultureInfo.InvariantCulture)),
                        CsvField(entry.Type),
                        entry.DryRun ? "true" : "false",
                        entry.Items.ToString(CultureInfo.InvariantCulture),
                        entry.Failures.ToString(CultureInfo.InvariantCulture),
                        entry.FreedMB.ToString("F2", CultureInfo.InvariantCulture),
                        CsvField(entry.Summary),
                        CsvField(entry.ManifestPath)
                    }));
                }
                File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8);
                Log("History exported to " + dialog.FileName);
            } catch (Exception ex) {
                MessageBox.Show(mainWindow, "Could not export the history: " + ex.Message,
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        static string CsvField(string value) {
            if (value == null) return "\"\"";
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        static void DeleteOldHistoryEntries() {
            int days = appSettings.HistoryRetentionDays;
            string prompt = string.Format(
                "Delete history entries and their manifests older than {0} day(s)?\r\n\r\nThis cannot be undone.",
                days);
            if (MessageBox.Show(mainWindow, prompt, "Delete Old History Entries",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) {
                return;
            }
            PruneHistory();
            RefreshHistoryView();
        }

        static TextBlock MakeMutedNote(string text) {
            return new TextBlock {
                Text = text,
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 4)
            };
        }

        static string FormatSize(double megabytes) {
            if (megabytes >= 1024.0) return string.Format("{0:F2} GB", megabytes / 1024.0);
            return string.Format("{0:F1} MB", megabytes);
        }

        // ---- shell footer ---------------------------------------------------

        static TextBlock txtFooterVersion;
        static TextBlock txtFooterTheme;
        static TextBlock txtFooterLastRun;

        static void UpdateFooter() {
            if (txtFooterVersion == null) {
                txtFooterVersion = mainWindow.FindName("txtFooterVersion") as TextBlock;
                txtFooterTheme = mainWindow.FindName("txtFooterTheme") as TextBlock;
                txtFooterLastRun = mainWindow.FindName("txtFooterLastRun") as TextBlock;
            }

            if (txtFooterVersion != null) txtFooterVersion.Text = "OmniClean " + CURRENT_VERSION;
            if (txtFooterTheme != null) {
                string theme = appSettings.Theme;
                if (string.IsNullOrEmpty(theme)) theme = "dark";
                txtFooterTheme.Text = "Theme: " + char.ToUpperInvariant(theme[0]) + theme.Substring(1)
                    + " / " + char.ToUpperInvariant(appSettings.Accent[0]) + appSettings.Accent.Substring(1);
            }
            if (txtFooterLastRun != null) {
                if (historyEntries.Count == 0) {
                    txtFooterLastRun.Text = "Last run: none yet";
                } else {
                    HistoryEntry last = historyEntries[0];
                    txtFooterLastRun.Text = string.Format("Last run: {0} ({1})",
                        last.Timestamp.ToString("MM-dd HH:mm"),
                        last.DryRun ? "preview" : FormatSize(last.FreedMB));
                }
            }
        }
    }
}
