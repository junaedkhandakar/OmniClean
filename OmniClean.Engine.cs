// OmniClean.Engine.cs
// Cleanup engine: storage scanning, category size pipeline, and deletion routines.
// Partial class compiled together with OmniClean.cs and OmniClean.Analysis.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OmniClean {
    partial class Program {
        static bool IsAdministrator() {
            try {
                var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            } catch { return false; }
        }

        // A junction, symlink or other reparse point can point back up the
        // directory tree. Following one during a recursive walk makes the walk
        // loop forever and counts the same bytes many times, so every
        // recursive traversal in OmniClean skips these entries.
        static bool IsReparsePoint(FileSystemInfo info) {
            try {
                return (info.Attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint;
            } catch {
                return false;
            }
        }

        // Walks a directory tree and invokes onFile for every file found.
        // Unlike Directory.GetFiles(..., SearchOption.AllDirectories) this
        // never aborts the whole scan because one folder is unreadable, and
        // it re-checks the cancellation token between entries so a running
        // scan can actually be stopped.
        // Returns true when the walk was cancelled.
        static bool WalkFiles(string root, CancellationToken token, Action<string> onFile) {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return false;

            var stack = new Stack<string>();
            stack.Push(root);

            while (stack.Count > 0) {
                if (token.IsCancellationRequested) return true;
                string current = stack.Pop();

                string[] files = null;
                try { files = Directory.GetFiles(current); } catch { files = null; }
                if (files != null) {
                    for (int i = 0; i < files.Length; i++) {
                        if (token.IsCancellationRequested) return true;
                        try {
                            var fi = new FileInfo(files[i]);
                            if (IsReparsePoint(fi)) continue;
                            onFile(fi.FullName);
                        } catch { }
                    }
                }

                string[] dirs = null;
                try { dirs = Directory.GetDirectories(current); } catch { dirs = null; }
                if (dirs != null) {
                    for (int i = 0; i < dirs.Length; i++) {
                        try {
                            if (IsReparsePoint(new DirectoryInfo(dirs[i]))) continue;
                        } catch { continue; }
                        stack.Push(dirs[i]);
                    }
                }
            }
            return false;
        }

        static double GetDirectorySizeMB(string path) {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return 0;
            double bytes = 0;
            WalkFiles(path, CancellationToken.None, delegate(string filePath) {
                try { bytes += new FileInfo(filePath).Length; } catch { }
            });
            return bytes / (1024.0 * 1024.0);
        }

        // Size of a single file in MB. Used for the "icons_only" cleanup
        // mode, where only the thumbnail / icon cache database files inside a
        // folder are removed - the folder itself holds much more.
        static double GetFileSizeMB(string path) {
            if (string.IsNullOrEmpty(path)) return 0;
            try {
                var fi = new FileInfo(path);
                if (!fi.Exists) return 0;
                return fi.Length / (1024.0 * 1024.0);
            } catch {
                return 0;
            }
        }

        // CapCut installs each build in a version-named folder ("2.9.1").
        // A plain string sort is wrong here: "2.10.0" sorts BEFORE "2.9.1",
        // which would make the cleanup delete the newest build and keep an
        // old one. Compare the parsed numeric version instead.
        static Version ParseAppVersion(string folderName) {
            Match m = Regex.Match(folderName, @"^\d+(\.\d+){0,3}");
            if (!m.Success) return new Version(0, 0);
            try { return new Version(m.Value); } catch { return new Version(0, 0); }
        }

        // Returns the CapCut install folders that are older than the newest
        // one. The newest folder is always preserved.
        static List<string> GetCapCutOldVersionPaths(string localApp) {
            var outdated = new List<string>();
            string apps = Path.Combine(localApp, @"CapCut\Apps");
            if (!Directory.Exists(apps)) return outdated;

            var versioned = new List<KeyValuePair<string, Version>>();
            try {
                foreach (var dir in Directory.GetDirectories(apps)) {
                    string name = Path.GetFileName(dir);
                    if (!Regex.IsMatch(name, @"^\d+(\.\d+)+")) continue;
                    try {
                        if (IsReparsePoint(new DirectoryInfo(dir))) continue;
                    } catch { continue; }
                    versioned.Add(new KeyValuePair<string, Version>(dir, ParseAppVersion(name)));
                }
            } catch { return outdated; }

            if (versioned.Count <= 1) return outdated;

            // Highest version wins. Ties prefer the folder named exactly after
            // the version ("2.9.1" over "2.9.1-beta") so the release build is
            // the one that survives.
            versioned.Sort(delegate(KeyValuePair<string, Version> a, KeyValuePair<string, Version> b) {
                int cmp = a.Value.CompareTo(b.Value);
                if (cmp != 0) return cmp;
                bool aExact = string.Equals(a.Key, a.Value.ToString(), StringComparison.OrdinalIgnoreCase);
                bool bExact = string.Equals(b.Key, b.Value.ToString(), StringComparison.OrdinalIgnoreCase);
                if (aExact != bExact) return aExact ? 1 : -1;
                return string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
            });

            string latest = versioned[versioned.Count - 1].Key;
            foreach (var pair in versioned) {
                if (!string.Equals(pair.Key, latest, StringComparison.OrdinalIgnoreCase)) {
                    outdated.Add(pair.Key);
                }
            }
            return outdated;
        }

        // The browser and GPU cache resolvers now live in OmniClean.Resolvers.cs
        // so they can follow the shared taxonomy and cover every browser and
        // graphics vendor, not just a fixed list.


        static void RunScanAsync() {
            if (isScanning || isCleaning) return;
            // One operation at a time: the hub owns the gate, so a scan can
            // never start while a cleanup or a large-file walk is running.
            if (!HubBegin("Scanning drive " + selectedDriveLetter + ":", categories.Count, true)) return;
            isScanning = true;
            btnRescan.IsEnabled = false;
            btnClean.IsEnabled = false;
            bannerSuccess.Visibility = Visibility.Collapsed;

            foreach (var c in categories) {
                c.BadgeRef.Text = "...";
                c.BadgeRef.Foreground = ThemeBrush("BrushTextMuted");
            }

            Log(string.Format("Scanning storage volume {0}: for cleanable caches...", selectedDriveLetter));

            Task.Run(new Action(() => {
                try {
                    string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                    string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

                    double runningTotalMB = 0;
                    int step = 0;

                    foreach (var cat in categories) {
                        if (IsHubCancelled()) break;

                        double size = 0;
                        bool installed = true;

                        try {
                            CleanupTarget target = FindTaxonomyTarget(cat.Id);
                            if (target != null && target.Kind != "recycle" && target.Kind != "empty_dirs") {
                                if (ResolveTargetPaths(target).Count == 0) installed = false;
                            }
                            if (installed) size = MeasureTargetSizeMB(target);
                        } catch { }

                        cat.SizeMB = size;
                        cat.IsInstalled = installed;

                        step++;
                        runningTotalMB += installed ? size : 0;
                        HubReport(step, categories.Count, "Scanning " + cat.Name,
                            string.Format("{0} found so far", runningTotalMB > 1024
                                ? string.Format("{0:F2} GB", runningTotalMB / 1024.0)
                                : string.Format("{0:F1} MB", runningTotalMB)));

                        var capturedCat = cat;
                        double capturedSize = size;
                        bool capturedInstalled = installed;
                        mainWindow.Dispatcher.Invoke(new Action(() => {
                            if (!capturedInstalled) {
                                capturedCat.BadgeRef.Text = "Not Detected";
                                capturedCat.BadgeRef.Foreground = ThemeBrush("BrushDisabledFg");
                                capturedCat.CheckBoxRef.IsEnabled = false;
                                capturedCat.CheckBoxRef.IsChecked = false;
                            } else if (capturedSize > 1024) {
                                capturedCat.BadgeRef.Text = string.Format("{0:F2} GB", capturedSize / 1024.0);
                                capturedCat.BadgeRef.Foreground = ThemeBrush("BrushWarning");
                            } else if (capturedSize > 0.05) {
                                capturedCat.BadgeRef.Text = string.Format("{0:F1} MB", capturedSize);
                                capturedCat.BadgeRef.Foreground = ThemeBrush("BrushAccent");
                            } else {
                                capturedCat.BadgeRef.Text = "Clean";
                                capturedCat.BadgeRef.Foreground = ThemeBrush("BrushSuccess");
                            }
                        }));
                    }
                } finally {
                    bool cancelled = IsHubCancelled();
                    mainWindow.Dispatcher.Invoke(new Action(() => {
                        isScanning = false;
                        btnRescan.IsEnabled = true;
                        UpdateSelectedSize();
                        Log(cancelled ? "Scan cancelled." : "Scan completed.");
                        if (cancelled) HubFail("Scan cancelled - the sizes shown are partial.");
                        else HubComplete("Scan complete.");
                        RefreshDashboard();
                    }));
                }
            }));
        }

        static void StartCleanAsync() {
            if (isCleaning || isScanning) return;

            bool isDryRun = (chkDryRun.IsChecked == true);

            // Snapshot selected category IDs and sizes on the UI thread before starting the background task
            var selectedIds = new HashSet<string>();
            int selectedCount = 0;
            double selectedMB = 0;
            foreach (var c in categories) {
                if (c.CheckBoxRef.IsChecked == true && c.IsInstalled) {
                    selectedIds.Add(c.Id);
                    selectedCount++;
                    selectedMB += c.SizeMB;
                }
            }
            if (selectedCount == 0) {
                MessageBox.Show(mainWindow, "No cleanup categories are selected. Tick at least one target first.", "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string selectedStr = selectedMB > 1024 ? string.Format("{0:F2} GB", selectedMB / 1024.0) : string.Format("{0:F1} MB", selectedMB);
            string prompt = isDryRun
                ? string.Format("Preview Mode is ON (Dry Run) - nothing will be deleted.\r\n\r\nSimulate cleanup of {0} selected targets (~{1} estimated)?", selectedCount, selectedStr)
                : string.Format("This will PERMANENTLY delete temporary files from {0} selected targets (~{1} estimated).\r\n\r\nA deletion manifest will be saved so every removed item stays auditable.\r\n\r\nContinue?", selectedCount, selectedStr);
            if (MessageBox.Show(mainWindow, prompt, isDryRun ? "Confirm Preview Run (No Deletion)" : "Confirm Cleanup", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) {
                return;
            }

            // The hub is the single busy gate: a cleanup can only start when
            // nothing else owns it.
            if (!HubBegin(isDryRun ? "Previewing cleanup" : "Cleaning storage", selectedCount, true)) {
                MessageBox.Show(mainWindow, "Another operation is already running.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            isCleaning = true;
            btnClean.IsEnabled = false;
            btnClean.Content = "Cleaning in Progress...";
            bannerSuccess.Visibility = Visibility.Collapsed;

            BeginCleanManifest(isDryRun);
            ResetCleanProgress(selectedCount, isDryRun);

            // A restore point is taken before a live run when the user asked
            // for one. It never blocks the cleanup: a failure is reported.
            if (!isDryRun && appSettings.RestorePointBeforeClean) {
                string note;
                CreateRestorePoint("OmniClean cleanup", out note);
                Log(note);
            }

            Task.Run(new Action(() => {
                bool fatalError = false;
                try {
                    string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                    string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

                    int step = 0;
                    foreach (var cat in categories) {
                        // Check against the thread-safe set captured on UI thread; NEVER touch CheckBoxRef here!
                        if (!selectedIds.Contains(cat.Id)) continue;

                        // Cancellation stops between categories, so a stopped
                        // run always ends on a clean category boundary.
                        if (IsHubCancelled()) break;

                        step++;
                        HubReport(step, selectedCount,
                            (isDryRun ? "Previewing " : "Cleaning ") + cat.Name,
                            string.Format("~{0:F1} MB", cat.SizeMB));
                        int currentStep = step;
                        string catName = cat.Name;
                        double catSizeMB = cat.SizeMB;
                        double beforeFreedMB = cleanFreedMB;
                        long beforeFailed = cleanFailedCount;

                        mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                            if (txtCleanProgressLabel != null) {
                                txtCleanProgressLabel.Text = (isDryRun ? "Previewing " : "Cleaning ") + catName + "...";
                            }
                            if (txtCleanProgressCount != null) {
                                txtCleanProgressCount.Text = currentStep + " / " + selectedCount;
                            }
                            if (txtCleanProgressDetail != null) {
                                txtCleanProgressDetail.Text = isDryRun
                                    ? string.Format("Checking ~{0:F1} MB", catSizeMB)
                                    : string.Format("Removing ~{0:F1} MB of temporary files", catSizeMB);
                            }
                        }));

                        string itemStatus = "ok";
                        string itemMessage = "";

                        try {
                            CleanupTarget target = FindTaxonomyTarget(cat.Id);

                            if (target != null && target.Kind == "recycle") {
                                if (!isDryRun) {
                                    SHQUERYRBINFO rbInfo = new SHQUERYRBINFO();
                                    rbInfo.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
                                    string root = selectedDriveLetter + @":\";
                                    long preCount = 0;
                                    double preMB = 0;
                                    if (SHQueryRecycleBin(root, ref rbInfo) == 0) {
                                        preCount = rbInfo.i64NumItems;
                                        preMB = rbInfo.i64Size / (1024.0 * 1024.0);
                                    }
                                    uint rbResult = SHEmptyRecycleBin(IntPtr.Zero, root, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                                    if (rbResult == 0) {
                                        cleanDeletedCount += Math.Max(1, preCount);
                                        cleanFreedMB += preMB;
                                        Manifest(string.Format("[RECYCLE-BIN] Emptied {0} items, freed {1:F2} MB", preCount, preMB));
                                    } else {
                                        Manifest("[RECYCLE-BIN] SHEmptyRecycleBin returned 0x" + rbResult.ToString("X") + " (locked or partial)");
                                    }
                                } else {
                                    Manifest("[PREVIEW] Recycle Bin on drive " + selectedDriveLetter + ":");
                                }
                            } else if (target != null && target.Kind == "browser_cache") {
                                CleanBrowserCaches(isDryRun);
                            } else if (target != null && target.Kind == "empty_dirs") {
                                CleanEmptyDirectories(Path.GetTempPath(), isDryRun);
                            } else if (target != null && target.Kind == "capcut_old") {
                                foreach (var d in GetCapCutOldVersionPaths(localApp)) {
                                    try {
                                        if (!isDryRun) {
                                            CleanFolder(d, false);
                                            try { Directory.Delete(d, true); } catch { }
                                        } else {
                                            Manifest("[PREVIEW] " + d + " (recursive)");
                                        }
                                    } catch (Exception ex) {
                                        cleanFailedCount++;
                                        Manifest("[FAILED]  " + d + " -- " + ex.Message);
                                    }
                                }
                            } else {
                                bool stoppedWu = false;
                                if (!isDryRun && cat.Id == "win_update" && IsAdministrator()) {
                                    try {
                                        var pStop = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("net", "stop wuauserv") {
                                            UseShellExecute = false,
                                            CreateNoWindow = true,
                                            RedirectStandardOutput = true,
                                            RedirectStandardError = true
                                        });
                                        if (pStop != null) {
                                            pStop.WaitForExit(15000);
                                            stoppedWu = (pStop.ExitCode == 0);
                                        }
                                    } catch { }
                                }
                                try {
                                    foreach (string path in ResolveTargetPaths(target)) {
                                        CleanFolder(path, isDryRun);
                                        if (!isDryRun && target != null && target.Cleanup == "remove_dir" && Directory.Exists(path)) {
                                            try { Directory.Delete(path, true); } catch { }
                                        }
                                    }
                                } finally {
                                    if (stoppedWu) {
                                        try {
                                            var pStart = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("net", "start wuauserv") {
                                                UseShellExecute = false,
                                                CreateNoWindow = true,
                                                RedirectStandardOutput = true,
                                                RedirectStandardError = true
                                            });
                                            if (pStart != null) pStart.WaitForExit(15000);
                                        } catch { }
                                    }
                                }
                            }
                            double deltaMB = Math.Max(0, cleanFreedMB - beforeFreedMB);
                            long deltaFailed = Math.Max(0, cleanFailedCount - beforeFailed);
                            double remainingMB = isDryRun ? catSizeMB : MeasureTargetSizeMB(target);
                            if (isDryRun) {
                                itemStatus = catSizeMB > 0 ? "ok" : "skipped";
                                itemMessage = catSizeMB > 0 ? string.Format("Would free ~{0:F1} MB", catSizeMB) : "Already clean";
                            } else if (remainingMB > 0.05) {
                                itemStatus = deltaMB > 0 ? "ok" : "skipped";
                                itemMessage = string.Format("{0:F1} MB freed ({1:F1} MB remaining)", deltaMB, remainingMB);
                            } else if (deltaFailed > 0 && deltaMB <= 0) {
                                itemStatus = "skipped";
                                itemMessage = "In use by running apps";
                            } else if (deltaMB > 0) {
                                itemStatus = "ok";
                                itemMessage = string.Format("{0:F1} MB freed (0 MB remaining)", deltaMB);
                            } else {
                                itemStatus = "skipped";
                                itemMessage = "Already clean";
                            }
                        } catch (Exception ex) {
                            itemStatus = "failed";
                            itemMessage = ex.Message;
                        }

                        mainWindow.Dispatcher.BeginInvoke(new Action(() => {
                            if (cleanProgressBar != null && selectedCount > 0) {
                                cleanProgressBar.Value = Math.Max(0, Math.Min(100, (double)currentStep / selectedCount * 100.0));
                            }
                            AddCleanProgressItem(catName, itemStatus, itemMessage);
                        }));
                    }
                } catch (Exception ex) {
                    fatalError = true;
                    Manifest("[FATAL] " + ex.ToString());
                } finally {
                    bool wasCancelled = IsHubCancelled();
                    mainWindow.Dispatcher.Invoke(new Action(() => {
                        isCleaning = false;
                        btnClean.Content = "Clean Selected Storage";
                        btnClean.IsEnabled = true;
                        UpdateDiskMetrics();

                        string freedStr = cleanFreedMB > 1024 ? string.Format("{0:F2} GB", cleanFreedMB / 1024.0) : string.Format("{0:F1} MB", cleanFreedMB);
                        string summary = string.Format("{0} items removed, ~{1} freed, {2} failures", cleanDeletedCount, freedStr, cleanFailedCount);
                        EndCleanManifest(isDryRun ? "Preview finished - nothing was deleted." : "Summary: " + summary);

                        if (cleanProgressBar != null) {
                            cleanProgressBar.Value = fatalError ? cleanProgressBar.Value : 100;
                            cleanProgressBar.Foreground = fatalError
                                ? ThemeBrush("BrushDanger")
                                : ThemeBrush("BrushSuccess");
                        }
                        if (txtCleanProgressLabel != null) {
                            txtCleanProgressLabel.Text = fatalError
                                ? "Cleanup encountered an error"
                                : (isDryRun ? "Preview complete" : "Cleanup complete");
                        }
                        if (txtCleanProgressCount != null) {
                            txtCleanProgressCount.Text = selectedCount + " / " + selectedCount;
                        }
                        if (txtCleanProgressDetail != null) {
                            txtCleanProgressDetail.Text = isDryRun
                                ? "No files were deleted."
                                : (cleanFailedCount > 0
                                    ? "Some locked files were skipped because apps are using them."
                                    : string.Format("{0} items removed.", cleanDeletedCount));
                        }
                        if (txtCleanProgressSummary != null) {
                            txtCleanProgressSummary.Text = isDryRun ? "Preview only" : (freedStr + " freed");
                        }

                        bannerSuccess.Visibility = Visibility.Visible;
                        txtSuccessMsg.Text = isDryRun
                            ? "Simulation complete (Dry Run): 0 files deleted. Uncheck 'Dry Run' to delete files."
                            : string.Format("Cleanup complete - {0} removed, {1} freed.", cleanDeletedCount, freedStr);

                        // Every run is recorded, preview included, so the
                        // History page and the dashboard always agree with the
                        // manifests on disk.
                        HistoryAdd("clean", isDryRun, isDryRun ? 0 : cleanDeletedCount, cleanFailedCount,
                            isDryRun ? 0 : cleanFreedMB, lastCleanLogPath, summary);

                        if (fatalError) HubFail("Cleanup stopped with an error.");
                        else if (wasCancelled) HubFail("Cleanup cancelled.");
                        else HubComplete(isDryRun ? "Preview complete - nothing was deleted." : summary);

                        // A cancelled run stops here: re-scanning straight away
                        // would replace the cancellation notice the user just
                        // asked for.
                        if (!wasCancelled) RunScanAsync();
                    }));
                }
            }));
        }

        static void ResetCleanProgress(int total, bool isDryRun) {
            if (cleanProgressPanel == null) return;
            if (pnlCleanProgressItems != null) pnlCleanProgressItems.Children.Clear();
            if (txtCleanProgressLabel != null) txtCleanProgressLabel.Text = isDryRun ? "Preparing preview..." : "Preparing cleanup...";
            if (txtCleanProgressCount != null) txtCleanProgressCount.Text = "0 / " + total;
            if (txtCleanProgressDetail != null) txtCleanProgressDetail.Text = "";
            if (txtCleanProgressSummary != null) txtCleanProgressSummary.Text = "";
            if (cleanProgressBar != null) {
                cleanProgressBar.Value = 0;
                cleanProgressBar.Foreground = ThemeBrush("BrushSuccess");
            }
        }

        static void AddCleanProgressItem(string label, string status, string message) {
            if (pnlCleanProgressItems == null) return;

            string iconName = "info";
            string brushKey = "BrushTextSecondary";
            if (status == "ok") { iconName = "check"; brushKey = "BrushSuccess"; }
            else if (status == "failed") { iconName = "close"; brushKey = "BrushDanger"; }
            else if (status == "skipped") { iconName = "minus"; brushKey = "BrushWarning"; }

            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // A vector status glyph rather than a text character, so the mark
            // stays crisp at any DPI and follows the theme brush.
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
                MaxWidth = 140,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(detail, 2);

            row.Children.Add(icon);
            row.Children.Add(name);
            row.Children.Add(detail);
            pnlCleanProgressItems.Children.Add(row);
        }

        static double MeasureTargetSizeMB(CleanupTarget target) {
            if (target == null) return 0;
            if (target.Kind == "recycle") {
                try {
                    SHQUERYRBINFO rbInfo = new SHQUERYRBINFO();
                    rbInfo.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
                    string root = selectedDriveLetter + @":\";
                    if (SHQueryRecycleBin(root, ref rbInfo) == 0) {
                        return rbInfo.i64Size / (1024.0 * 1024.0);
                    }
                    return GetDirectorySizeMB(selectedDriveLetter + @":\$Recycle.Bin");
                } catch {
                    return 0;
                }
            }
            if (target.Kind == "empty_dirs") return 0.5;

            double size = 0;
            string mode = GetCleanupMode(target);
            foreach (var p in ResolveTargetPaths(target)) {
                if (mode == "icons_only") {
                    foreach (var f in GetIconCacheFiles(p)) {
                        size += GetFileSizeMB(f);
                    }
                } else {
                    size += GetDirectorySizeMB(p);
                }
            }
            return size;
        }

        static void CleanFolder(string path, bool isDryRun) {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            CleanFolderRecursive(path, isDryRun);
        }

        static void CleanFolderRecursive(string currentDir, bool isDryRun) {
            try {
                string[] files = null;
                try {
                    files = Directory.GetFiles(currentDir);
                } catch (Exception ex) {
                    cleanFailedCount++;
                    Manifest("[FAILED]  Cannot list files in " + currentDir + " -- " + ex.Message);
                }

                if (files != null) {
                    for (int i = 0; i < files.Length; i++) {
                        string f = files[i];
                        try {
                            if (isDryRun) {
                                Manifest("[PREVIEW] " + f);
                            } else {
                                FileInfo fi = new FileInfo(f);
                                double mb = fi.Length / (1024.0 * 1024.0);
                                if ((fi.Attributes & (FileAttributes.ReadOnly | FileAttributes.System)) != 0) {
                                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                                }
                                File.Delete(f);
                                cleanDeletedCount++;
                                cleanFreedMB += mb;
                                Manifest("[DELETED] " + f + string.Format(" ({0:F2} MB)", mb));
                            }
                        } catch (Exception ex) {
                            cleanFailedCount++;
                            Manifest("[FAILED]  " + f + " -- " + ex.Message);
                        }
                    }
                }

                string[] subDirs = null;
                try {
                    subDirs = Directory.GetDirectories(currentDir);
                } catch (Exception ex) {
                    cleanFailedCount++;
                    Manifest("[FAILED]  Cannot list directories in " + currentDir + " -- " + ex.Message);
                }

                if (subDirs != null) {
                    for (int i = 0; i < subDirs.Length; i++) {
                        string d = subDirs[i];
                        // Never descend into a junction/symlink: it can point
                        // back up the tree and the recursion would never end.
                        try {
                            if (IsReparsePoint(new DirectoryInfo(d))) continue;
                        } catch { continue; }
                        CleanFolderRecursive(d, isDryRun);
                        if (!isDryRun) {
                            try {
                                if (Directory.GetFileSystemEntries(d).Length == 0) {
                                    if ((File.GetAttributes(d) & (FileAttributes.ReadOnly | FileAttributes.System)) != 0) {
                                        try { File.SetAttributes(d, FileAttributes.Normal); } catch { }
                                    }
                                    Directory.Delete(d, false);
                                    cleanDeletedCount++;
                                    Manifest("[DELETED] " + d + " (empty directory)");
                                }
                            } catch { }
                        }
                    }
                }
            } catch (Exception ex) {
                Manifest("[ERROR]   Unexpected error in " + currentDir + " -- " + ex.Message);
            }
        }

        static void CleanBrowserCaches(bool isDryRun) {
            foreach (var bPath in GetBrowserCachePaths()) {
                CleanFolder(bPath, isDryRun);
            }
        }

        static void CleanEmptyDirectories(string startLocation, bool isDryRun) {
            if (string.IsNullOrEmpty(startLocation) || !Directory.Exists(startLocation)) return;
            try {
                foreach (var d in Directory.GetDirectories(startLocation)) {
                    try {
                        if (IsReparsePoint(new DirectoryInfo(d))) continue;
                    } catch { continue; }
                    CleanEmptyDirectories(d, isDryRun);
                    try {
                        if (Directory.GetFileSystemEntries(d).Length == 0) {
                            if (!isDryRun) {
                                if ((File.GetAttributes(d) & (FileAttributes.ReadOnly | FileAttributes.System)) != 0) {
                                    try { File.SetAttributes(d, FileAttributes.Normal); } catch { }
                                }
                                Directory.Delete(d, false);
                                cleanDeletedCount++;
                                Manifest("[DELETED] " + d + " (empty directory)");
                            } else {
                                Manifest("[PREVIEW] " + d + " (empty directory)");
                            }
                        }
                    } catch (Exception ex) {
                        cleanFailedCount++;
                        Manifest("[FAILED]  " + d + " -- " + ex.Message);
                    }
                }
            } catch { }
        }
    }
}
