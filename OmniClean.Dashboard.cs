// OmniClean.Dashboard.cs - the v3 home page.
//
// The dashboard answers one question at a glance: is this machine healthy,
// and what is the single safest thing I can do about it. The health score is
// deliberately explainable - every point it removes is listed with the reason,
// so the number is never a black box.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OmniClean {
    class HealthFactor {
        public string Label;
        public int Impact;      // points removed from 100
        public string Detail;
    }

    partial class Program {
        static TextBlock txtHealthScore;
        static TextBlock txtHealthVerdict;
        static StackPanel pnlHealthFactors;
        static Path ringDrive;
        static TextBlock txtDashRing;
        static TextBlock txtDashDrive;
        static TextBlock txtDashReclaim;
        static TextBlock txtDashReclaimNote;
        static TextBlock txtDashLastClean;
        static TextBlock txtDashLastCleanNote;
        static TextBlock txtDashStartup;
        static TextBlock txtDashRam;
        static TextBlock txtDashUptime;
        static StackPanel pnlDashActivity;
        static Button btnQuickClean;
        static Button btnDashboardRefresh;

        const double RING_RADIUS = 26.0;

        static void InitDashboardUi() {
            txtHealthScore = mainWindow.FindName("txtHealthScore") as TextBlock;
            txtHealthVerdict = mainWindow.FindName("txtHealthVerdict") as TextBlock;
            pnlHealthFactors = mainWindow.FindName("pnlHealthFactors") as StackPanel;
            ringDrive = mainWindow.FindName("ringDrive") as Path;
            txtDashRing = mainWindow.FindName("txtDashRing") as TextBlock;
            txtDashDrive = mainWindow.FindName("txtDashDrive") as TextBlock;
            txtDashReclaim = mainWindow.FindName("txtDashReclaim") as TextBlock;
            txtDashReclaimNote = mainWindow.FindName("txtDashReclaimNote") as TextBlock;
            txtDashLastClean = mainWindow.FindName("txtDashLastClean") as TextBlock;
            txtDashLastCleanNote = mainWindow.FindName("txtDashLastCleanNote") as TextBlock;
            txtDashStartup = mainWindow.FindName("txtDashStartup") as TextBlock;
            txtDashRam = mainWindow.FindName("txtDashRam") as TextBlock;
            txtDashUptime = mainWindow.FindName("txtDashUptime") as TextBlock;
            pnlDashActivity = mainWindow.FindName("pnlDashActivity") as StackPanel;
            btnQuickClean = mainWindow.FindName("btnQuickClean") as Button;
            btnDashboardRefresh = mainWindow.FindName("btnDashboardRefresh") as Button;

            if (btnDashboardRefresh != null) {
                btnDashboardRefresh.Click += delegate(object s, RoutedEventArgs e) {
                    UpdateDiskMetrics();
                    RunScanAsync();
                    RefreshDashboard();
                };
            }

            if (btnQuickClean != null) {
                btnQuickClean.Click += delegate(object s, RoutedEventArgs e) { StartQuickCleanPreview(); };
            }

            RefreshDashboard();
        }

        // Selects the recommended preset and runs a preview. The preview never
        // deletes anything, and a live run still needs the usual confirmation,
        // so this button can never cause data loss on its own.
        static void StartQuickCleanPreview() {
            if (IsHubBusy || isScanning || isCleaning) {
                MessageBox.Show(mainWindow, "Another operation is already running.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (categories.Count == 0) {
                MessageBox.Show(mainWindow, "The cleanup catalogue is still loading. Try again in a moment.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SetSafeCheckboxes();
            if (chkDryRun != null) chkDryRun.IsChecked = true;
            SwitchTab(TAB_CLEANER);
            StartCleanAsync();
        }

        static void RefreshDashboard() {
            if (txtHealthScore == null) return;

            UpdateDashDrive();
            UpdateDashReclaim();
            UpdateDashLastRun();
            UpdateDashStartup();
            UpdateDashRam();
            UpdateDashActivity();
            UpdateHealthScore();
        }

        static void UpdateDashDrive() {
            try {
                var drive = new System.IO.DriveInfo(selectedDriveLetter);
                if (!drive.IsReady) return;
                double totalGB = drive.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double freeGB = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                if (totalGB <= 0) return;

                double usedPct = (totalGB - freeGB) / totalGB * 100.0;
                if (txtDashRing != null) txtDashRing.Text = string.Format("{0:F0}%", usedPct);
                if (txtDashDrive != null) txtDashDrive.Text = string.Format("{0:F1} GB free of {1:F0} GB", freeGB, totalGB);
                DrawDriveRing(usedPct);
            } catch { }
        }

        // Draws the used-space arc as an explicit arc geometry so the ring
        // stays crisp at any window size without a third-party chart control.
        static void DrawDriveRing(double usedPct) {
            if (ringDrive == null) return;
            if (usedPct < 0) usedPct = 0;
            if (usedPct > 100) usedPct = 100;

            double angle = usedPct / 100.0 * 360.0;
            if (angle < 0.5) angle = 0.5;
            if (angle > 359.5) angle = 359.5;

            double startAngle = -90.0;
            double endAngle = startAngle + angle;
            double startRad = startAngle * Math.PI / 180.0;
            double endRad = endAngle * Math.PI / 180.0;

            var start = new Point(32 + RING_RADIUS * Math.Cos(startRad), 32 + RING_RADIUS * Math.Sin(startRad));
            var end = new Point(32 + RING_RADIUS * Math.Cos(endRad), 32 + RING_RADIUS * Math.Sin(endRad));

            var figure = new PathFigure { StartPoint = start, IsClosed = false };
            figure.Segments.Add(new ArcSegment(end, new Size(RING_RADIUS, RING_RADIUS), 0,
                angle > 180.0, SweepDirection.Clockwise, true));

            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            ringDrive.Data = geometry;
        }

        static void UpdateDashReclaim() {
            double reclaimMB = 0;
            int detected = 0;
            foreach (CategoryItem cat in categories) {
                if (!cat.IsInstalled) continue;
                detected++;
                reclaimMB += cat.SizeMB;
            }

            if (txtDashReclaim != null) txtDashReclaim.Text = FormatSize(reclaimMB);
            if (txtDashReclaimNote != null) {
                txtDashReclaimNote.Text = detected == 0
                    ? "No targets detected yet"
                    : string.Format("Across {0} detected target(s)", detected);
            }
        }

        static void UpdateDashLastRun() {
            if (historyEntries.Count == 0) LoadHistory();

            if (historyEntries.Count == 0) {
                if (txtDashLastClean != null) txtDashLastClean.Text = "No runs yet";
                if (txtDashLastCleanNote != null) txtDashLastCleanNote.Text = "Run a preview to see what is reclaimable";
                return;
            }

            HistoryEntry last = historyEntries[0];
            if (txtDashLastClean != null) {
                txtDashLastClean.Text = last.DryRun ? "Preview only" : FormatSize(last.FreedMB) + " freed";
            }
            if (txtDashLastCleanNote != null) {
                txtDashLastCleanNote.Text = string.Format("{0} · {1}",
                    last.Type, last.Timestamp.ToString("MMM d, HH:mm"));
            }
        }

        static void UpdateDashStartup() {
            if (txtDashStartup == null) return;
            if (startupApps.Count == 0) {
                txtDashStartup.Text = "Not scanned yet";
                return;
            }
            int enabled = 0;
            foreach (StartupAppItem app in startupApps) if (app.IsEnabled) enabled++;
            txtDashStartup.Text = string.Format("{0} active / {1} total", enabled, startupApps.Count);
        }

        static void UpdateDashRam() {
            if (txtDashRam == null) return;
            try {
                MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(mem)) txtDashRam.Text = mem.dwMemoryLoad + "% used";
            } catch { }
        }

        static void UpdateDashActivity() {
            if (pnlDashActivity == null) return;
            pnlDashActivity.Children.Clear();

            if (historyEntries.Count == 0) LoadHistory();

            int shown = 0;
            foreach (HistoryEntry entry in historyEntries) {
                if (shown >= 6) break;
                pnlDashActivity.Children.Add(MakeDashActivityRow(entry));
                shown++;
            }

            if (shown == 0) {
                pnlDashActivity.Children.Add(MakeMutedNote(
                    "No activity yet. Every cleanup, debloat, uninstall and restore run is recorded here."));
            }
        }

        static Border MakeDashActivityRow(HistoryEntry entry) {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock {
                Text = string.Format("{0}  ·  {1}{2}",
                    entry.Timestamp.ToString("MM-dd HH:mm"),
                    entry.Type,
                    entry.DryRun ? " (preview)" : ""),
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextSecondary"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            var value = new TextBlock {
                Text = entry.DryRun ? "preview" : FormatSize(entry.FreedMB),
                FontSize = Tokens.FontCaption,
                FontWeight = FontWeights.SemiBold,
                Foreground = entry.DryRun ? ThemeBrush("BrushTextMuted") : ThemeBrush("BrushAccent")
            };
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);

            return new Border {
                Background = ThemeBrush("BrushInnerPanel"),
                BorderBrush = ThemeBrush("BrushCardBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 4),
                Child = grid
            };
        }

        // ---- health score ---------------------------------------------------

        // The score starts at 100 and loses points for each measurable problem.
        // The factors are returned so the UI can explain every deduction.
        static List<HealthFactor> ComputeHealthFactors() {
            var factors = new List<HealthFactor>();

            double freeRatio = 100.0;
            double reclaimMB = 0;
            try {
                var drive = new System.IO.DriveInfo(selectedDriveLetter);
                if (drive.IsReady && drive.TotalSize > 0) {
                    freeRatio = (double)drive.AvailableFreeSpace / drive.TotalSize * 100.0;
                }
            } catch { }

            foreach (CategoryItem cat in categories) {
                if (cat.IsInstalled) reclaimMB += cat.SizeMB;
            }

            int startupEnabled = 0;
            foreach (StartupAppItem app in startupApps) if (app.IsEnabled) startupEnabled++;

            uint ramLoad = 0;
            try {
                MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(mem)) ramLoad = mem.dwMemoryLoad;
            } catch { }

            // Free space: below 10% is urgent, below 20% is a warning.
            if (freeRatio < 10.0) {
                factors.Add(new HealthFactor {
                    Label = "Low free space",
                    Impact = 30,
                    Detail = string.Format("Only {0:F1}% of drive {1}: is free.", freeRatio, selectedDriveLetter)
                });
            } else if (freeRatio < 20.0) {
                factors.Add(new HealthFactor {
                    Label = "Free space is tightening",
                    Impact = 15,
                    Detail = string.Format("{0:F1}% of drive {1}: is free.", freeRatio, selectedDriveLetter)
                });
            }

            // Reclaimable caches scale with size, capped so one huge cache
            // cannot dominate the whole score.
            if (reclaimMB > 0) {
                int impact = (int)Math.Min(25.0, reclaimMB / 1024.0 * 5.0);
                if (impact > 0) {
                    factors.Add(new HealthFactor {
                        Label = "Reclaimable caches",
                        Impact = impact,
                        Detail = string.Format("{0} of temporary data can be reclaimed.", FormatSize(reclaimMB))
                    });
                }
            }

            if (startupEnabled > 12) {
                factors.Add(new HealthFactor {
                    Label = "Heavy startup load",
                    Impact = 15,
                    Detail = string.Format("{0} programs launch at sign-in.", startupEnabled)
                });
            } else if (startupEnabled > 7) {
                factors.Add(new HealthFactor {
                    Label = "Startup load",
                    Impact = 7,
                    Detail = string.Format("{0} programs launch at sign-in.", startupEnabled)
                });
            }

            if (ramLoad > 90) {
                factors.Add(new HealthFactor {
                    Label = "Memory pressure",
                    Impact = 15,
                    Detail = string.Format("RAM is {0}% used.", ramLoad)
                });
            } else if (ramLoad > 75) {
                factors.Add(new HealthFactor {
                    Label = "Memory load",
                    Impact = 7,
                    Detail = string.Format("RAM is {0}% used.", ramLoad)
                });
            }

            return factors;
        }

        static void UpdateHealthScore() {
            List<HealthFactor> factors = ComputeHealthFactors();

            int score = 100;
            foreach (HealthFactor factor in factors) score -= factor.Impact;
            if (score < 0) score = 0;

            if (txtHealthScore != null) {
                txtHealthScore.Text = score.ToString();
                txtHealthScore.Foreground = score >= 80
                    ? ThemeBrush("BrushSuccess")
                    : (score >= 55 ? ThemeBrush("BrushWarning") : ThemeBrush("BrushDanger"));
            }

            if (txtHealthVerdict != null) {
                txtHealthVerdict.Text = factors.Count == 0
                    ? "Everything measured looks healthy. Nothing needs attention right now."
                    : (score >= 80
                        ? "Mostly healthy - the items below are worth a look when convenient."
                        : "This machine would benefit from a cleanup. Review the items below.");
            }

            if (pnlHealthFactors == null) return;
            pnlHealthFactors.Children.Clear();

            if (factors.Count == 0) {
                pnlHealthFactors.Children.Add(MakeMutedNote("No deductions: free space, caches, startup and memory all look fine."));
                return;
            }

            foreach (HealthFactor factor in factors) {
                pnlHealthFactors.Children.Add(MakeHealthFactorRow(factor));
            }
        }

        static Border MakeHealthFactorRow(HealthFactor factor) {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock {
                Text = factor.Label,
                FontSize = Tokens.FontCaption,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushTitleText")
            });
            stack.Children.Add(new TextBlock {
                Text = factor.Detail,
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextMuted"),
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(stack, 0);
            grid.Children.Add(stack);

            var impact = new TextBlock {
                Text = "-" + factor.Impact,
                FontSize = Tokens.FontCaption,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushDanger"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(impact, 1);
            grid.Children.Add(impact);

            return new Border {
                BorderBrush = ThemeBrush("BrushDivider"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 0, 0, 4),
                Child = grid
            };
        }
    }
}
