// OmniClean.Dashboard.cs - flagship System Health & Hardware Command Center.
//
// Features:
//  - Explainable 0-100 health score with circular gauge & live status pills
//  - All local fixed drives with interactive hover action & rounded capacity bars
//  - Physical NVMe / SSD / HDD health telemetry (Get-PhysicalDisk + SMART)
//  - Live CPU % (Win32 GetSystemTimes) + live RAM sparkline graph
//  - Live battery / AC power telemetry (Win32 GetSystemPowerStatus)
//  - Fluent Quick Tools & Recent Activity feed
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace OmniClean {
    class HealthFactor {
        public string Label;
        public int Impact;      // points removed from 100
        public string Detail;
    }

    class PhysicalDiskHealth {
        public string Model;
        public string MediaType;
        public string BusType;
        public string HealthStatus;
        public string SizeGB;
        public string TempC;
        public string WearPct;
        public string PowerOnHours;
    }

    partial class Program {
        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_POWER_STATUS {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

        [DllImport("kernel32.dll")]
        static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

        static TextBlock txtHealthScore;
        static TextBlock txtHealthHeadline;
        static TextBlock txtHealthVerdict;
        static System.Windows.Shapes.Path ringHealth;
        static Border bdrHealthBadge;
        static TextBlock txtHealthBadge;
        static StackPanel pnlHealthFactors;

        static TextBlock txtDashReclaim;
        static TextBlock txtDashReclaimNote;
        static TextBlock txtDashLastClean;
        static TextBlock txtDashLastCleanNote;
        static TextBlock txtDashStartup;
        static TextBlock txtDashRam;
        static TextBlock txtDashRamDetail;
        static ProgressBar barDashRam;
        static ProgressBar barDashStorage;
        static TextBlock txtDashStoragePct;
        static Polyline polyRamSpark;
        static Polygon areaRamSpark;
        static TextBlock txtDashCpuLoad;
        static TextBlock txtDashCpuName;
        static TextBlock txtDashCpuCores;
        static TextBlock txtDashPower;
        static TextBlock txtDashPowerSub;
        static TextBlock txtDashUptime;
        static TextBlock txtDashOs;

        static ScrollViewer dashScrollViewer;
        static StackPanel pnlDashAllDrives;
        static TextBlock txtDashDriveCount;
        static StackPanel pnlDashSsdHealth;
        static TextBlock txtDashSsdStatus;
        static TextBlock txtDashSsdPool;
        static StackPanel pnlDashActivity;
        static Button btnQuickClean;
        static Button btnDashboardRefresh;
        static Button btnRefreshSsdHealth;

        static bool ssdScanInFlight = false;
        static List<PhysicalDiskHealth> cachedDisks = new List<PhysicalDiskHealth>();

        static long prevCpuIdle = 0;
        static long prevCpuKernel = 0;
        static long prevCpuUser = 0;
        static bool hasCpuBaseline = false;
        static int latestCpuPct = 0;
        static int latestRamPct = 0;
        static List<double> ramHistory = new List<double>();
        static DispatcherTimer liveVitalsTimer;

        const double HEALTH_RING_RADIUS = 28.0;

        static void InitDashboardUi() {
            txtHealthScore = mainWindow.FindName("txtHealthScore") as TextBlock;
            txtHealthHeadline = mainWindow.FindName("txtHealthHeadline") as TextBlock;
            txtHealthVerdict = mainWindow.FindName("txtHealthVerdict") as TextBlock;
            ringHealth = mainWindow.FindName("ringHealth") as System.Windows.Shapes.Path;
            bdrHealthBadge = mainWindow.FindName("bdrHealthBadge") as Border;
            txtHealthBadge = mainWindow.FindName("txtHealthBadge") as TextBlock;
            pnlHealthFactors = mainWindow.FindName("pnlHealthFactors") as StackPanel;

            txtDashReclaim = mainWindow.FindName("txtDashReclaim") as TextBlock;
            txtDashReclaimNote = mainWindow.FindName("txtDashReclaimNote") as TextBlock;
            txtDashStartup = mainWindow.FindName("txtDashStartup") as TextBlock;
            txtDashRam = mainWindow.FindName("txtDashRam") as TextBlock;
            txtDashRamDetail = mainWindow.FindName("txtDashRamDetail") as TextBlock;
            barDashRam = mainWindow.FindName("barDashRam") as ProgressBar;
            barDashStorage = mainWindow.FindName("barDashStorage") as ProgressBar;
            txtDashStoragePct = mainWindow.FindName("txtDashStoragePct") as TextBlock;
            polyRamSpark = mainWindow.FindName("polyRamSpark") as Polyline;
            areaRamSpark = mainWindow.FindName("areaRamSpark") as Polygon;
            txtDashCpuLoad = mainWindow.FindName("txtDashCpuLoad") as TextBlock;
            txtDashCpuName = mainWindow.FindName("txtDashCpuName") as TextBlock;
            txtDashCpuCores = mainWindow.FindName("txtDashCpuCores") as TextBlock;
            txtDashPower = mainWindow.FindName("txtDashPower") as TextBlock;
            txtDashPowerSub = mainWindow.FindName("txtDashPowerSub") as TextBlock;
            txtDashUptime = mainWindow.FindName("txtDashUptime") as TextBlock;
            txtDashOs = mainWindow.FindName("txtDashOs") as TextBlock;

            dashScrollViewer = mainWindow.FindName("dashScrollViewer") as ScrollViewer;
            pnlDashAllDrives = mainWindow.FindName("pnlDashAllDrives") as StackPanel;
            txtDashDriveCount = mainWindow.FindName("txtDashDriveCount") as TextBlock;
            pnlDashSsdHealth = mainWindow.FindName("pnlDashSsdHealth") as StackPanel;
            txtDashSsdStatus = mainWindow.FindName("txtDashSsdStatus") as TextBlock;
            txtDashSsdPool = mainWindow.FindName("txtDashSsdPool") as TextBlock;
            btnQuickClean = mainWindow.FindName("btnQuickClean") as Button;
            btnDashboardRefresh = mainWindow.FindName("btnDashboardRefresh") as Button;
            btnRefreshSsdHealth = mainWindow.FindName("btnRefreshSsdHealth") as Button;

            if (btnDashboardRefresh != null) {
                btnDashboardRefresh.Click += delegate(object s, RoutedEventArgs e) {
                    UpdateDiskMetrics();
                    RunScanAsync();
                    RefreshSsdHealthAsync(true);
                    RefreshDashboard();
                };
            }

            if (btnRefreshSsdHealth != null) {
                btnRefreshSsdHealth.Click += delegate(object s, RoutedEventArgs e) {
                    RefreshSsdHealthAsync(true);
                };
            }

            if (btnQuickClean != null) {
                btnQuickClean.Click += delegate(object s, RoutedEventArgs e) { StartQuickCleanPreview(); };
            }

            WireDashQuickAction("btnQaCleaner", delegate { SwitchTab(TAB_CLEANER); });
            WireDashQuickAction("btnQaLarge", delegate { SwitchTab(TAB_LARGE_FILES); });
            WireDashQuickAction("btnQaDupes", delegate { SwitchTab(TAB_DUPLICATES); });
            WireDashQuickAction("btnQaStartup", delegate { SwitchTab(TAB_STARTUP); });
            WireDashQuickAction("btnQaDebloat", delegate { SwitchTab(TAB_DEBLOAT); });
            WireDashQuickAction("btnQaFlushRam", delegate { OptimizeRam(); });

            SampleCpuPercent();
            StartLiveVitalsTimer();
            RefreshDashboard();
            RefreshSsdHealthAsync(false);
        }

        static void WireDashQuickAction(string name, Action action) {
            var btn = mainWindow.FindName(name) as Button;
            if (btn != null) {
                btn.Click += delegate(object s, RoutedEventArgs e) { action(); };
            }
        }

        static void StartLiveVitalsTimer() {
            if (liveVitalsTimer != null) return;
            liveVitalsTimer = new DispatcherTimer();
            liveVitalsTimer.Interval = TimeSpan.FromSeconds(2);
            liveVitalsTimer.Tick += delegate(object s, EventArgs e) {
                SampleCpuPercent();
                UpdateDashVitals();
            };
            liveVitalsTimer.Start();
        }

        static void SampleCpuPercent() {
            try {
                long idle, kernel, user;
                if (!GetSystemTimes(out idle, out kernel, out user)) return;
                if (hasCpuBaseline) {
                    long dIdle = idle - prevCpuIdle;
                    long dKernel = kernel - prevCpuKernel;
                    long dUser = user - prevCpuUser;
                    long total = dKernel + dUser;
                    if (total > 0) {
                        double busy = (double)(total - dIdle) / (double)total * 100.0;
                        if (busy < 0) busy = 0;
                        if (busy > 100) busy = 100;
                        latestCpuPct = (int)Math.Round(busy);
                    }
                }
                prevCpuIdle = idle;
                prevCpuKernel = kernel;
                prevCpuUser = user;
                hasCpuBaseline = true;
            } catch { }
        }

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

            UpdateDashAllDrives();
            UpdateDashReclaim();
            UpdateDashLastRun();
            UpdateDashStartup();
            UpdateDashVitals();
            UpdateDashActivity();
            UpdateHealthScore();
            if (cachedDisks.Count > 0) RenderSsdHealthCards(cachedDisks);
            if (dashScrollViewer != null) dashScrollViewer.ScrollToTop();
        }

        // ---- All local drives -----------------------------------------------

        static void UpdateDashAllDrives() {
            if (pnlDashAllDrives == null) return;
            pnlDashAllDrives.Children.Clear();

            var fixedDrives = new List<DriveInfo>();
            long aggTotal = 0;
            long aggFree = 0;
            try {
                foreach (DriveInfo drive in DriveInfo.GetDrives()) {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                    if (drive.TotalSize <= 0) continue;
                    fixedDrives.Add(drive);
                    aggTotal += drive.TotalSize;
                    aggFree += drive.AvailableFreeSpace;
                }
            } catch { }

            if (aggTotal > 0) {
                double aggUsedPct = (double)(aggTotal - aggFree) / (double)aggTotal * 100.0;
                if (barDashStorage != null) barDashStorage.Value = Math.Max(0, Math.Min(100, aggUsedPct));
                if (txtDashStoragePct != null) txtDashStoragePct.Text = string.Format("{0:F0}%", aggUsedPct);
            }

            int count = fixedDrives.Count;
            if (txtDashDriveCount != null) {
                txtDashDriveCount.Text = count == 1 ? "1 volume" : string.Format("{0} volumes", count);
            }

            if (count == 0) {
                pnlDashAllDrives.Children.Add(MakeMutedNote("No local fixed drives detected."));
                return;
            }

            // Side-by-side 2-column warm recessed volume tiles (OmniPC style).
            for (int i = 0; i < count; i += 2) {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (i + 2 < count) row.Margin = new Thickness(0, 0, 0, 8);

                Border leftCard = MakeDriveCard(fixedDrives[i]);
                leftCard.Margin = new Thickness(0, 0, 5, 0);
                Grid.SetColumn(leftCard, 0);
                row.Children.Add(leftCard);

                if (i + 1 < count) {
                    Border rightCard = MakeDriveCard(fixedDrives[i + 1]);
                    rightCard.Margin = new Thickness(5, 0, 0, 0);
                    Grid.SetColumn(rightCard, 1);
                    row.Children.Add(rightCard);
                }
                pnlDashAllDrives.Children.Add(row);
            }
        }

        static Border MakeDriveCard(DriveInfo drive) {
            double totalGB = drive.TotalSize / (1024.0 * 1024.0 * 1024.0);
            double freeGB = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
            double usedGB = Math.Max(0, totalGB - freeGB);
            double usedPct = totalGB > 0 ? (usedGB / totalGB) * 100.0 : 0;

            string letter = drive.Name.TrimEnd('\\');
            string label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                ? (letter.StartsWith("C", StringComparison.OrdinalIgnoreCase) ? "Local Disk" : "Volume")
                : drive.VolumeLabel;
            string fs = string.IsNullOrWhiteSpace(drive.DriveFormat) ? "NTFS" : drive.DriveFormat;

            string barBrushKey = usedPct >= 90.0 ? "BrushDanger" : (usedPct >= 82.0 ? "BrushWarning" : "BrushAccent");

            var stack = new StackPanel();

            var topRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameTxt = new TextBlock {
                Text = letter + "\\ " + label,
                FontSize = Tokens.FontCaption,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushTitleText"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(nameTxt, 0);
            topRow.Children.Add(nameTxt);

            var fsTxt = new TextBlock {
                Text = fs,
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextMuted"),
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid.SetColumn(fsTxt, 1);
            topRow.Children.Add(fsTxt);
            stack.Children.Add(topRow);

            var bar = new ProgressBar {
                Height = 5,
                Minimum = 0,
                Maximum = 100,
                Value = Math.Max(1.0, Math.Min(100.0, usedPct)),
                Foreground = ThemeBrush(barBrushKey),
                Background = ThemeBrush("BrushProgressTrack"),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 0, 0, 7)
            };
            stack.Children.Add(bar);

            var metaRow = new Grid();
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var usedTxt = new TextBlock {
                Text = string.Format("{0:F1} GB used", usedGB),
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextMuted")
            };
            Grid.SetColumn(usedTxt, 0);
            metaRow.Children.Add(usedTxt);

            var freeTxt = new TextBlock {
                Text = string.Format("{0:F1} GB free", freeGB),
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextSecondary")
            };
            Grid.SetColumn(freeTxt, 1);
            metaRow.Children.Add(freeTxt);
            stack.Children.Add(metaRow);

            var card = new Border {
                Background = ThemeBrush("BrushInnerPanel"),
                BorderBrush = ThemeBrush("BrushCardBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Cursor = Cursors.Hand,
                ToolTip = string.Format("Click to inspect drive {0} in Storage Cleaner", letter),
                Child = stack
            };

            string driveRoot = drive.Name;
            string defaultFree = string.Format("{0:F1} GB free", freeGB);
            card.MouseEnter += delegate(object s, MouseEventArgs e) {
                card.BorderBrush = ThemeBrush("BrushAccent");
                card.Background = ThemeBrush("BrushButtonHover");
                freeTxt.Text = "Clean drive";
                freeTxt.Foreground = ThemeBrush("BrushTitleText");
            };
            card.MouseLeave += delegate(object s, MouseEventArgs e) {
                card.BorderBrush = ThemeBrush("BrushCardBorder");
                card.Background = ThemeBrush("BrushInnerPanel");
                freeTxt.Text = defaultFree;
                freeTxt.Foreground = ThemeBrush("BrushTextSecondary");
            };
            card.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) {
                selectedDriveLetter = driveRoot.Substring(0, 1);
                UpdateDiskMetrics();
                SwitchTab(TAB_CLEANER);
            };

            return card;
        }

        // ---- Physical Disk & SSD Health -------------------------------------

        static void RefreshSsdHealthAsync(bool force) {
            if (ssdScanInFlight) return;
            if (!force && cachedDisks.Count > 0) {
                RenderSsdHealthCards(cachedDisks);
                return;
            }

            ssdScanInFlight = true;
            if (txtDashSsdStatus != null) txtDashSsdStatus.Text = "Checking...";

            Task.Factory.StartNew(() => {
                var results = QueryPhysicalDisks();
                if (mainWindow != null) {
                    mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                        ssdScanInFlight = false;
                        cachedDisks = results;
                        RenderSsdHealthCards(results);
                        UpdateHealthScore();
                    }));
                } else {
                    ssdScanInFlight = false;
                }
            });
        }

        static List<PhysicalDiskHealth> QueryPhysicalDisks() {
            var list = new List<PhysicalDiskHealth>();
            try {
                string psScript =
                    "Get-PhysicalDisk | ForEach-Object { " +
                    "$r = $_ | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue; " +
                    "Write-Output (\"$($_.FriendlyName)|$($_.MediaType)|$($_.BusType)|$($_.HealthStatus)|$([math]::Round($_.Size/1GB,0))|$($r.Temperature)|$($r.Wear)|$($r.PowerOnHours)\") }";

                var psi = new ProcessStartInfo {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + psScript.Replace("\"", "\\\"") + "\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using (var proc = Process.Start(psi)) {
                    if (proc == null) return list;
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(8000);

                    string[] lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (string raw in lines) {
                        string[] parts = raw.Split('|');
                        if (parts.Length < 5) continue;
                        list.Add(new PhysicalDiskHealth {
                            Model = parts[0].Trim(),
                            MediaType = parts[1].Trim(),
                            BusType = parts[2].Trim(),
                            HealthStatus = parts[3].Trim(),
                            SizeGB = parts[4].Trim(),
                            TempC = parts.Length > 5 ? parts[5].Trim() : "",
                            WearPct = parts.Length > 6 ? parts[6].Trim() : "",
                            PowerOnHours = parts.Length > 7 ? parts[7].Trim() : ""
                        });
                    }
                }
            } catch { }
            return list;
        }

        static void RenderSsdHealthCards(List<PhysicalDiskHealth> disks) {
            if (pnlDashSsdHealth == null) return;
            pnlDashSsdHealth.Children.Clear();

            int healthyCount = 0;
            double totalPoolGB = 0;
            foreach (PhysicalDiskHealth d in disks) {
                if (string.Equals(d.HealthStatus, "Healthy", StringComparison.OrdinalIgnoreCase)) healthyCount++;
                double gb;
                if (double.TryParse(d.SizeGB, out gb)) totalPoolGB += gb;
                pnlDashSsdHealth.Children.Add(MakeSsdCard(d));
            }

            if (txtDashSsdStatus != null) {
                if (disks.Count == 0) {
                    txtDashSsdStatus.Text = "Unavailable";
                } else if (healthyCount == disks.Count) {
                    txtDashSsdStatus.Text = string.Format("All {0} Healthy", disks.Count);
                    txtDashSsdStatus.Foreground = ThemeBrush("BrushSuccess");
                } else {
                    txtDashSsdStatus.Text = string.Format("{0}/{1} Healthy", healthyCount, disks.Count);
                    txtDashSsdStatus.Foreground = ThemeBrush("BrushWarning");
                }
            }

            if (txtDashSsdPool != null) {
                if (totalPoolGB >= 1000) {
                    txtDashSsdPool.Text = string.Format("{0:F2} TB total physical storage across {1} disk(s)", totalPoolGB / 1000.0, disks.Count);
                } else if (totalPoolGB > 0) {
                    txtDashSsdPool.Text = string.Format("{0:F0} GB total physical storage across {1} disk(s)", totalPoolGB, disks.Count);
                } else {
                    txtDashSsdPool.Text = "Physical storage telemetry ready";
                }
            }

            if (disks.Count == 0) {
                pnlDashSsdHealth.Children.Add(MakeMutedNote("Physical disk health could not be queried on this system."));
            }
        }

        static Border MakeSsdCard(PhysicalDiskHealth disk) {
            bool isHealthy = string.Equals(disk.HealthStatus, "Healthy", StringComparison.OrdinalIgnoreCase);
            bool isWarning = string.Equals(disk.HealthStatus, "Warning", StringComparison.OrdinalIgnoreCase);
            string statusFg = isHealthy ? "BrushSuccess" : (isWarning ? "BrushWarning" : "BrushDanger");
            string statusBg = isHealthy ? "BrushSuccessBg" : (isWarning ? "BrushWarningBg" : "BrushInnerPanel");

            bool isSsd = string.Equals(disk.MediaType, "SSD", StringComparison.OrdinalIgnoreCase);
            string mediaBadge = !string.IsNullOrEmpty(disk.BusType) && !string.IsNullOrEmpty(disk.MediaType)
                ? (disk.BusType + " " + disk.MediaType)
                : (string.IsNullOrEmpty(disk.MediaType) ? "DISK" : disk.MediaType);

            var outer = new Grid();
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var iconChip = new Border {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(9),
                Background = ThemeBrush(isSsd ? "BrushAccentBg" : "BrushCard"),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock {
                    Text = isSsd ? "SSD" : "HDD",
                    FontSize = Tokens.FontCaption,
                    FontWeight = FontWeights.Bold,
                    Foreground = ThemeBrush(isSsd ? "BrushAccent" : "BrushTextSecondary"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(iconChip, 0);
            outer.Children.Add(iconChip);

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

            var top = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var modelTxt = new TextBlock {
                Text = string.IsNullOrEmpty(disk.Model) ? "Physical Disk" : disk.Model,
                FontSize = Tokens.FontBody,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushTitleText"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = disk.Model
            };
            Grid.SetColumn(modelTxt, 0);
            top.Children.Add(modelTxt);

            var healthPill = new Border {
                Background = ThemeBrush(statusBg),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock {
                    Text = string.IsNullOrEmpty(disk.HealthStatus) ? "Unknown" : disk.HealthStatus,
                    FontSize = Tokens.FontCaption,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeBrush(statusFg)
                }
            };
            Grid.SetColumn(healthPill, 1);
            top.Children.Add(healthPill);
            stack.Children.Add(top);

            var chips = new WrapPanel();
            chips.Children.Add(MakeSpecChip(mediaBadge, isSsd ? "BrushAccentBg" : "BrushCard", isSsd ? "BrushAccent" : "BrushTextSecondary"));
            if (!string.IsNullOrEmpty(disk.SizeGB) && disk.SizeGB != "0") {
                chips.Children.Add(MakeSpecChip(disk.SizeGB + " GB", "BrushCard", "BrushTextSecondary"));
            }
            if (!string.IsNullOrEmpty(disk.TempC) && disk.TempC != "0") {
                chips.Children.Add(MakeSpecChip(disk.TempC + " °C", "BrushCard", "BrushTextSecondary"));
            }
            if (!string.IsNullOrEmpty(disk.WearPct)) {
                chips.Children.Add(MakeSpecChip("Wear " + disk.WearPct + "%", "BrushCard", "BrushTextSecondary"));
            }
            if (!string.IsNullOrEmpty(disk.PowerOnHours) && disk.PowerOnHours != "0") {
                chips.Children.Add(MakeSpecChip(disk.PowerOnHours + "h on", "BrushCard", "BrushTextMuted"));
            }
            if (string.IsNullOrEmpty(disk.TempC) && string.IsNullOrEmpty(disk.WearPct)) {
                chips.Children.Add(MakeSpecChip("SMART OK", "BrushSuccessBg", "BrushSuccess"));
            }
            stack.Children.Add(chips);

            Grid.SetColumn(stack, 1);
            outer.Children.Add(stack);

            return new Border {
                Background = ThemeBrush("BrushInnerPanel"),
                BorderBrush = ThemeBrush("BrushDivider"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8),
                Child = outer
            };
        }

        static Border MakeSpecChip(string text, string bgKey, string fgKey) {
            return new Border {
                Background = ThemeBrush(bgKey),
                BorderBrush = ThemeBrush("BrushDivider"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 6, 3),
                Child = new TextBlock {
                    Text = text,
                    FontSize = Tokens.FontCaption,
                    FontWeight = FontWeights.Medium,
                    Foreground = ThemeBrush(fgKey)
                }
            };
        }

        // ---- KPIs, Live Sparkline & Hardware Vitals -------------------------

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
                    ? "Scanning targets..."
                    : string.Format("{0} targets scanned", detected);
            }
        }

        static void UpdateDashLastRun() {
            if (historyEntries.Count == 0) LoadHistory();

            if (historyEntries.Count == 0) {
                if (txtDashLastClean != null) txtDashLastClean.Text = "No runs yet";
                if (txtDashLastCleanNote != null) txtDashLastCleanNote.Text = "Run a preview anytime";
                return;
            }

            HistoryEntry last = historyEntries[0];
            if (txtDashLastClean != null) {
                txtDashLastClean.Text = last.DryRun ? "Preview run" : FormatSize(last.FreedMB) + " freed";
            }
            if (txtDashLastCleanNote != null) {
                txtDashLastCleanNote.Text = string.Format("{0} · {1}",
                    last.Type, last.Timestamp.ToString("MMM d, HH:mm"));
            }
        }

        static void UpdateDashStartup() {
            if (txtDashStartup == null) return;
            if (startupApps.Count == 0) {
                txtDashStartup.Text = "Ready";
                return;
            }
            int enabled = 0;
            foreach (StartupAppItem app in startupApps) if (app.IsEnabled) enabled++;
            txtDashStartup.Text = string.Format("{0} startup", enabled);
        }

        static void UpdateDashVitals() {
            // RAM + Live Sparkline
            try {
                MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(mem)) {
                    double totalGB = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                    double freeGB = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
                    double usedGB = Math.Max(0, totalGB - freeGB);
                    latestRamPct = (int)mem.dwMemoryLoad;

                    if (txtDashRam != null) txtDashRam.Text = mem.dwMemoryLoad + "%";
                    if (txtDashRamDetail != null) txtDashRamDetail.Text = string.Format("{0:F1} / {1:F1} GB", usedGB, totalGB);
                    if (barDashRam != null) barDashRam.Value = mem.dwMemoryLoad;

                    PushRamSample(mem.dwMemoryLoad);
                    RenderRamSparkline();
                }
            } catch { }

            // CPU Load + Name
            try {
                if (txtDashCpuLoad != null) {
                    txtDashCpuLoad.Text = latestCpuPct + "%";
                }
                if (txtDashCpuName != null && (string.IsNullOrEmpty(txtDashCpuName.Text) || txtDashCpuName.Text.StartsWith("Detecting", StringComparison.OrdinalIgnoreCase))) {
                    string cpu = null;
                    using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")) {
                        if (key != null) cpu = key.GetValue("ProcessorNameString") as string;
                    }
                    if (!string.IsNullOrWhiteSpace(cpu)) {
                        cpu = cpu.Replace("(R)", "").Replace("(TM)", "").Trim();
                        while (cpu.Contains("  ")) cpu = cpu.Replace("  ", " ");
                        txtDashCpuName.Text = cpu;
                        txtDashCpuName.ToolTip = cpu;
                    }
                }
                if (txtDashCpuCores != null) {
                    txtDashCpuCores.Text = string.Format("{0} Threads", Environment.ProcessorCount);
                }
            } catch { }

            // Power / Battery
            try {
                SYSTEM_POWER_STATUS pwr;
                if (GetSystemPowerStatus(out pwr)) {
                    bool noBattery = (pwr.BatteryFlag & 128) != 0 || pwr.BatteryLifePercent > 100;
                    bool pluggedIn = pwr.ACLineStatus == 1;
                    if (noBattery) {
                        if (txtDashPower != null) txtDashPower.Text = "AC Power";
                        if (txtDashPowerSub != null) txtDashPowerSub.Text = "Desktop · Direct AC";
                    } else {
                        if (txtDashPower != null) txtDashPower.Text = pwr.BatteryLifePercent + "%";
                        if (txtDashPowerSub != null) {
                            txtDashPowerSub.Text = pluggedIn ? "Plugged in · AC Power" : "On battery power";
                        }
                    }
                }
            } catch { }

            // Uptime + Live Header Telemetry Pill
            try {
                TimeSpan up = TimeSpan.FromMilliseconds(Environment.TickCount);
                string upShort = string.Format("{0}d {1}h {2}m", up.Days, up.Hours, up.Minutes);
                if (txtDashUptime != null) txtDashUptime.Text = upShort;
                if (txtHeaderUptimePill != null) {
                    txtHeaderUptimePill.Text = string.Format("CPU {0}%  ·  RAM {1}%  ·  Up {2}",
                        latestCpuPct, latestRamPct, upShort);
                }
                if (txtDashOs != null) {
                    int build = Environment.OSVersion.Version.Build;
                    string winName = build >= 22000 ? "Windows 11" : "Windows 10";
                    txtDashOs.Text = string.Format("{0} ({1})", winName, build);
                }
            } catch { }
        }

        static void PushRamSample(double pct) {
            if (ramHistory.Count == 0) {
                for (int i = 0; i < 16; i++) ramHistory.Add(pct);
            } else {
                ramHistory.Add(pct);
                if (ramHistory.Count > 24) ramHistory.RemoveAt(0);
            }
        }

        static void RenderRamSparkline() {
            if (polyRamSpark == null || areaRamSpark == null || ramHistory.Count < 2) return;
            double w = 225.0;
            double h = 36.0;
            var linePts = new PointCollection();
            var areaPts = new PointCollection();
            areaPts.Add(new Point(0, h));

            int n = ramHistory.Count;
            for (int i = 0; i < n; i++) {
                double x = (double)i / (double)(n - 1) * w;
                double v = Math.Max(0, Math.Min(100, ramHistory[i]));
                double y = h - (v / 100.0) * (h - 4.0) - 2.0;
                var pt = new Point(x, y);
                linePts.Add(pt);
                areaPts.Add(pt);
            }
            areaPts.Add(new Point(w, h));
            polyRamSpark.Points = linePts;
            areaRamSpark.Points = areaPts;
        }

        static void UpdateDashActivity() {
            if (pnlDashActivity == null) return;
            pnlDashActivity.Children.Clear();

            if (historyEntries.Count == 0) LoadHistory();

            int shown = 0;
            foreach (HistoryEntry entry in historyEntries) {
                if (shown >= 5) break;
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
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string typeTag = (entry.Type ?? "run").ToUpperInvariant();
            var chip = new Border {
                Background = ThemeBrush(entry.DryRun ? "BrushAccentBg" : "BrushSuccessBg"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock {
                    Text = typeTag,
                    FontSize = Tokens.FontCaption,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeBrush(entry.DryRun ? "BrushAccent" : "BrushSuccess")
                }
            };
            Grid.SetColumn(chip, 0);
            grid.Children.Add(chip);

            var label = new TextBlock {
                Text = string.Format("{0}{1}",
                    entry.Timestamp.ToString("MMM dd, HH:mm"),
                    entry.DryRun ? " · Preview" : ""),
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextSecondary"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(label, 1);
            grid.Children.Add(label);

            var value = new TextBlock {
                Text = entry.DryRun ? "Preview" : FormatSize(entry.FreedMB),
                FontSize = Tokens.FontCaption,
                FontWeight = FontWeights.SemiBold,
                Foreground = entry.DryRun ? ThemeBrush("BrushTextMuted") : ThemeBrush("BrushAccent"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(value, 2);
            grid.Children.Add(value);

            return new Border {
                Background = ThemeBrush("BrushInnerPanel"),
                BorderBrush = ThemeBrush("BrushDivider"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Child = grid
            };
        }

        // ---- health score ---------------------------------------------------

        static List<HealthFactor> ComputeHealthFactors() {
            var factors = new List<HealthFactor>();

            double freeRatio = 100.0;
            double reclaimMB = 0;
            try {
                var drive = new DriveInfo(selectedDriveLetter);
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

            foreach (PhysicalDiskHealth disk in cachedDisks) {
                if (!string.IsNullOrEmpty(disk.HealthStatus) &&
                    !string.Equals(disk.HealthStatus, "Healthy", StringComparison.OrdinalIgnoreCase)) {
                    factors.Add(new HealthFactor {
                        Label = "Disk health warning",
                        Impact = 25,
                        Detail = string.Format("{0} reports status: {1}.", disk.Model, disk.HealthStatus)
                    });
                }
            }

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

            Brush scoreBrush = score >= 80
                ? ThemeBrush("BrushSuccess")
                : (score >= 55 ? ThemeBrush("BrushWarning") : ThemeBrush("BrushDanger"));

            if (txtHealthScore != null) {
                txtHealthScore.Text = score.ToString();
                txtHealthScore.Foreground = ThemeBrush("BrushTitleText");
            }

            DrawHealthRing(score, scoreBrush);

            if (bdrHealthBadge != null && txtHealthBadge != null) {
                bdrHealthBadge.Background = ThemeBrush(score >= 80 ? "BrushSuccessBg" : (score >= 55 ? "BrushWarningBg" : "BrushInnerPanel"));
                txtHealthBadge.Foreground = scoreBrush;
                txtHealthBadge.Text = score >= 80 ? "Healthy" : (score >= 55 ? "Fair" : "Action Needed");
            }

            if (txtHealthHeadline != null) {
                txtHealthHeadline.Text = "Dashboard";
            }

            if (txtHealthVerdict != null) {
                txtHealthVerdict.Text = factors.Count == 0
                    ? "All drives, SSD health, memory load, and caches look clean."
                    : string.Format("{0} item(s) affecting your score. Review below or run a safe preview.", factors.Count);
            }

            if (pnlHealthFactors == null) return;
            pnlHealthFactors.Children.Clear();

            if (factors.Count == 0) {
                return;
            }

            foreach (HealthFactor factor in factors) {
                pnlHealthFactors.Children.Add(MakeHealthFactorRow(factor));
            }
        }

        static void DrawHealthRing(int score, Brush strokeBrush) {
            if (ringHealth == null) return;
            double pct = Math.Max(0.5, Math.Min(99.8, (double)score));
            double angle = pct / 100.0 * 360.0;
            double startRad = -90.0 * Math.PI / 180.0;
            double endRad = (-90.0 + angle) * Math.PI / 180.0;
            double cx = 34.0;
            double cy = 34.0;

            var start = new Point(cx + HEALTH_RING_RADIUS * Math.Cos(startRad), cy + HEALTH_RING_RADIUS * Math.Sin(startRad));
            var end = new Point(cx + HEALTH_RING_RADIUS * Math.Cos(endRad), cy + HEALTH_RING_RADIUS * Math.Sin(endRad));

            var figure = new PathFigure { StartPoint = start, IsClosed = false };
            figure.Segments.Add(new ArcSegment(end, new Size(HEALTH_RING_RADIUS, HEALTH_RING_RADIUS), 0,
                angle > 180.0, SweepDirection.Clockwise, true));

            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            ringHealth.Data = geometry;
            ringHealth.Stroke = strokeBrush;
        }

        static Border MakeHealthFactorRow(HealthFactor factor) {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock {
                Text = factor.Label + "  ·  " + factor.Detail,
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextSecondary"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(stack, 0);
            grid.Children.Add(stack);

            var impact = new TextBlock {
                Text = "-" + factor.Impact + " pts",
                FontSize = Tokens.FontCaption,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushDanger"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(impact, 1);
            grid.Children.Add(impact);

            return new Border {
                Background = ThemeBrush("BrushInnerPanel"),
                BorderBrush = ThemeBrush("BrushDivider"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 0, 4),
                Child = grid
            };
        }
    }
}
