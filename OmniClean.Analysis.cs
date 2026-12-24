// OmniClean.Analysis.cs
// Large-file profiler, SHA-256 duplicate finder, and startup optimizer.
// Partial class compiled together with OmniClean.cs and OmniClean.Engine.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace OmniClean {
    partial class Program {
        // ================= TAB 1: LARGE FILES FINDER =================
        static bool IsCoreSystemDir(string path) {
            if (string.IsNullOrEmpty(path) || path.Length < 4) return false;
            string[] coreSuffixes = new[] {
                @":\Windows\WinSxS",
                @":\Windows\System32",
                @":\Windows\SysWOW64",
                @":\Windows\servicing",
                @":\Windows\assembly",
                @":\Windows\Microsoft.NET",
                @":\Windows\Installer",
                @":\System Volume Information",
                @":\$Recycle.Bin"
            };
            for (int i = 0; i < coreSuffixes.Length; i++) {
                if (path.IndexOf(coreSuffixes[i], StringComparison.OrdinalIgnoreCase) == 1) {
                    return true;
                }
            }
            return false;
        }

        static void ScanLargeFilesAsync() {
            // The hub is the single gate and owns cancellation, so this walk
            // can never run alongside a cleanup or a duplicate scan.
            if (!HubBegin("Scanning drive " + selectedDriveLetter + ": for large files", 0, true)) return;

            if (largeFilesCts != null) { try { largeFilesCts.Dispose(); } catch { } }
            largeFilesCts = new CancellationTokenSource();
            CancellationToken token = largeFilesCts.Token;

            // The hub token is authoritative: it is what the global Cancel
            // button trips, so the walk must observe it rather than only the
            // page-local Stop button.
            token = HubToken;

            btnScanLargeFiles.IsEnabled = false;
            btnScanLargeFiles.Content = "Scanning Drive...";
            btnStopLargeFiles.Visibility = Visibility.Visible;
            btnStopLargeFiles.IsEnabled = true;
            pnlLargeFiles.Children.Clear();
            txtLargeFilesSummary.Text = "Deep-scanning " + selectedDriveLetter + ":\\ for large files. This walks the whole volume and can take a few minutes...";

            Task.Run(new Action(() => {
                var found = new List<LargeFileInfo>();
                bool cancelled = false;
                long scannedFiles = 0;
                long scannedDirs = 0;

                // The whole volume is walked, not just the user profile:
                // large media and archives often live outside it.
                string root = selectedDriveLetter + ":\\";
                long minBytes = currentMinLargeFileBytes;

                var stack = new Stack<string>();
                stack.Push(root);

                try {
                    while (stack.Count > 0) {
                        if (token.IsCancellationRequested) { cancelled = true; break; }
                        string current = stack.Pop();
                        scannedDirs++;

                        string[] files = null;
                        string[] dirs = null;
                        try { files = Directory.GetFiles(current); } catch { files = null; }
                        try { dirs = Directory.GetDirectories(current); } catch { dirs = null; }

                        if (files != null) {
                            for (int i = 0; i < files.Length; i++) {
                                if (token.IsCancellationRequested) { cancelled = true; break; }
                                scannedFiles++;
                                try {
                                    var fi = new FileInfo(files[i]);
                                    if (fi.Length < minBytes) continue;
                                    found.Add(new LargeFileInfo {
                                        FilePath = fi.FullName,
                                        FileName = fi.Name,
                                        Extension = fi.Extension.ToUpper().Replace(".", ""),
                                        Bytes = fi.Length,
                                        SizeMB = fi.Length / (1024.0 * 1024.0)
                                    });
                                } catch { }
                            }
                        }

                        // A whole-volume walk has no known total, so the strip
                        // stays indeterminate and shows live counters instead.
                        if (scannedDirs % 25 == 0) {
                            HubReportIndeterminate("Scanning drive " + selectedDriveLetter + ":",
                                string.Format("{0:N0} folders, {1:N0} files, {2} found - {3}",
                                    scannedDirs, scannedFiles, found.Count, TrimPathForDisplay(current)));
                        }

                        if (dirs != null) {
                            for (int i = 0; i < dirs.Length; i++) {
                                string dirPath = dirs[i];
                                if (IsCoreSystemDir(dirPath)) continue;
                                // A junction or symlink can point back up the
                                // tree; following it would loop forever.
                                try {
                                    if (IsReparsePoint(new DirectoryInfo(dirPath))) continue;
                                } catch { continue; }
                                stack.Push(dirPath);
                            }
                        }

                        if (cancelled) break;
                    }
                } catch { }

                if (!cancelled) {
                    found.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
                    allLargeFiles = found;
                }

                mainWindow.Dispatcher.Invoke(new Action(() => {
                    btnScanLargeFiles.IsEnabled = true;
                    btnScanLargeFiles.Content = "Scan for Large Files";
                    btnStopLargeFiles.Visibility = Visibility.Collapsed;
                    if (cancelled) {
                        txtLargeFilesSummary.Text = "Scan cancelled by user. Results discarded - run the scan again when ready.";
                        HubFail("Large-file scan cancelled - results discarded.");
                    } else {
                        ApplyLargeFileFilter(currentMinLargeFileBytes, scannedDirs, scannedFiles);
                        HubComplete(string.Format("{0} large file(s) found in {1:N0} folders.", allLargeFiles.Count, scannedDirs));
                    }
                }));
            }));
        }

        // Long paths are trimmed from the left so the interesting tail - the
        // folder being walked - stays readable in the progress strip.
        static string TrimPathForDisplay(string path) {
            if (string.IsNullOrEmpty(path)) return "";
            const int maxLength = 60;
            if (path.Length <= maxLength) return path;
            return "..." + path.Substring(path.Length - maxLength);
        }

        static void ApplyLargeFileFilter(long minBytes) {
            ApplyLargeFileFilter(minBytes, 0, 0);
        }

        static void ApplyLargeFileFilter(long minBytes, long scannedDirs, long scannedFiles) {
            currentMinLargeFileBytes = minBytes;
            pnlLargeFiles.Children.Clear();

            var filtered = allLargeFiles.FindAll(x => x.Bytes >= minBytes);
            if (scannedDirs > 0) {
                txtLargeFilesSummary.Text = string.Format("Found {0} large files in {1} folders ({2:N0} files scanned).", filtered.Count, scannedDirs, scannedFiles);
            } else {
                txtLargeFilesSummary.Text = string.Format("Found {0} files matching size filter.", filtered.Count);
            }


            if (filtered.Count == 0) {
                TextBlock empty = new TextBlock();
                empty.Text = "No large files matching this filter were found in scanned folders.";
                empty.Foreground = ThemeBrush("BrushTextMuted");
                empty.Margin = new Thickness(0, 20, 0, 0);
                pnlLargeFiles.Children.Add(empty);
                return;
            }

            foreach (var item in filtered) {
                Border card = new Border();
                card.Background = CardBgBrush();
                card.BorderBrush = CardBorderBrush();
                card.BorderThickness = new Thickness(1);
                card.Padding = new Thickness(14, 10, 14, 10);
                card.Margin = new Thickness(0, 0, 0, 7);
                card.CornerRadius = new CornerRadius(10);

                card.MouseEnter += (s, e) => {
                    card.Background = CardHoverBrush();
                    card.BorderBrush = CardHoverBorderBrush();
                };
                card.MouseLeave += (s, e) => {
                    card.Background = CardBgBrush();
                    card.BorderBrush = CardBorderBrush();
                };

                Grid grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

                // Extension Badge
                Border extBadge = new Border();
                extBadge.Background = ThemeBrush("BrushInnerPanel");
                extBadge.BorderBrush = ThemeBrush("BrushAccent");
                extBadge.BorderThickness = new Thickness(1);
                extBadge.CornerRadius = new CornerRadius(6);
                extBadge.Padding = new Thickness(6, 4, 6, 4);
                extBadge.Margin = new Thickness(0, 0, 12, 0);
                extBadge.VerticalAlignment = VerticalAlignment.Center;

                TextBlock txtExt = new TextBlock();
                txtExt.Text = string.IsNullOrEmpty(item.Extension) ? "FILE" : item.Extension;
                txtExt.FontSize = Tokens.FontCaption;
                txtExt.FontWeight = FontWeights.Bold;
                txtExt.Foreground = ThemeBrush("BrushAccent");
                extBadge.Child = txtExt;

                Grid.SetColumn(extBadge, 0);
                grid.Children.Add(extBadge);

                StackPanel sp = new StackPanel();
                TextBlock name = new TextBlock();
                name.Text = item.FileName;
                name.FontWeight = FontWeights.Bold;
                name.Foreground = ThemeBrush("BrushTitleText");
                name.FontSize = Tokens.FontBody;

                TextBlock path = new TextBlock();
                path.Text = item.FilePath;
                path.FontSize = Tokens.FontCaption;
                path.Foreground = ThemeBrush("BrushTextMuted");
                path.TextTrimming = TextTrimming.CharacterEllipsis;
                path.MaxWidth = 550;

                sp.Children.Add(name);
                sp.Children.Add(path);
                Grid.SetColumn(sp, 1);
                grid.Children.Add(sp);

                StackPanel rightSp = new StackPanel();
                rightSp.Orientation = Orientation.Horizontal;
                rightSp.VerticalAlignment = VerticalAlignment.Center;

                Border sizeBadge = new Border();
                sizeBadge.Background = ThemeBrush("BrushInnerPanel");
                sizeBadge.BorderBrush = ThemeBrush("BrushCardBorder");
                sizeBadge.BorderThickness = new Thickness(1);
                sizeBadge.Padding = new Thickness(10, 4, 10, 4);
                sizeBadge.CornerRadius = new CornerRadius(11);
                sizeBadge.Margin = new Thickness(0, 0, 8, 0);

                TextBlock txtSize = new TextBlock();
                txtSize.Text = item.SizeMB > 1024 ? string.Format("{0:F2} GB", item.SizeMB / 1024.0) : string.Format("{0:F0} MB", item.SizeMB);
                txtSize.Foreground = ThemeBrush("BrushAccent");
                txtSize.FontWeight = FontWeights.Bold;
                txtSize.FontSize = Tokens.FontCaption;
                sizeBadge.Child = txtSize;

                Button btnShow = new Button();
                btnShow.Style = (Style)mainWindow.TryFindResource("SecondaryBtn");
                btnShow.Content = "Open Folder";
                btnShow.Background = ThemeBrush("BrushButtonBg");
                btnShow.Foreground = ThemeBrush("BrushTitleText");
                btnShow.BorderThickness = new Thickness(1);
                btnShow.BorderBrush = ThemeBrush("BrushButtonBorder");
                btnShow.Padding = new Thickness(10, 4, 10, 4);
                btnShow.FontSize = Tokens.FontCaption;
                btnShow.Cursor = Cursors.Hand;
                btnShow.Margin = new Thickness(0, 0, 6, 0);
                btnShow.Click += (s, e) => {
                    try { Process.Start("explorer.exe", string.Format("/select,\"{0}\"", item.FilePath)); } catch { }
                };

                Button btnDeleteFile = new Button();
                btnDeleteFile.Style = (Style)mainWindow.TryFindResource("SecondaryBtn");
                btnDeleteFile.Content = "Delete";
                btnDeleteFile.Background = ThemeBrush("BrushButtonBg");
                btnDeleteFile.Foreground = ThemeBrush("BrushDanger");
                btnDeleteFile.BorderThickness = new Thickness(0);
                btnDeleteFile.Padding = new Thickness(10, 4, 10, 4);
                btnDeleteFile.FontSize = Tokens.FontCaption;
                btnDeleteFile.Cursor = Cursors.Hand;
                btnDeleteFile.Click += (s, e) => {
                    if (MessageBox.Show(mainWindow, "Are you sure you want to permanently delete this file?\r\n" + item.FilePath, "Confirm Delete", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) {
                        try {
                            File.Delete(item.FilePath);
                            card.Visibility = Visibility.Collapsed;
                            allLargeFiles.Remove(item);
                            Log("Deleted large file: " + item.FilePath);
                        } catch (Exception ex) {
                            Log("Delete error: " + ex.Message);
                        }
                    }
                };

                rightSp.Children.Add(sizeBadge);
                rightSp.Children.Add(btnShow);
                rightSp.Children.Add(btnDeleteFile);
                Grid.SetColumn(rightSp, 2);
                grid.Children.Add(rightSp);

                card.Child = grid;
                pnlLargeFiles.Children.Add(card);
            }
        }

        // ================= TAB 2: DUPLICATE FINDER =================
        // Full-file SHA-256: the UI and README promise "100% byte-level
        // certainty", so the whole stream must be hashed - not just a prefix.
        static string GetFileHash(string path) {
            try {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sha = SHA256.Create()) {
                    return BitConverter.ToString(sha.ComputeHash(fs));
                }
            } catch { return Guid.NewGuid().ToString(); }
        }

        static void ScanDuplicatesAsync() {
            if (!HubBegin("Scanning for duplicates", 0, true)) return;

            if (duplicatesCts != null) { try { duplicatesCts.Dispose(); } catch { } }
            duplicatesCts = new CancellationTokenSource();
            CancellationToken token = duplicatesCts.Token;

            token = HubToken;

            btnScanDuplicates.IsEnabled = false;
            btnScanDuplicates.Content = "Scanning Duplicates...";
            btnStopDuplicates.Visibility = Visibility.Visible;
            btnStopDuplicates.IsEnabled = true;
            pnlDuplicates.Children.Clear();
            txtDuplicatesSummary.Text = "Scanning Downloads, Documents, and Pictures for duplicate matches...";

            Task.Run(new Action(() => {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string[] searchDirs = new string[] {
                    Path.Combine(userProfile, "Downloads"),
                    Path.Combine(userProfile, "Documents"),
                    Path.Combine(userProfile, "Pictures")
                };

                var sizeMap = new Dictionary<long, List<FileInfo>>();
                bool cancelled = false;
                foreach (var dirPath in searchDirs) {
                    if (token.IsCancellationRequested) { cancelled = true; break; }
                    if (Directory.Exists(dirPath)) {
                        try {
                            foreach (var f in Directory.GetFiles(dirPath, "*.*", SearchOption.AllDirectories)) {
                                if (token.IsCancellationRequested) { cancelled = true; break; }
                                try {
                                    var fi = new FileInfo(f);
                                    if (fi.Length > 512 * 1024) { // > 512 KB
                                        if (!sizeMap.ContainsKey(fi.Length)) sizeMap[fi.Length] = new List<FileInfo>();
                                        sizeMap[fi.Length].Add(fi);
                                        HubReportIndeterminate("Grouping candidates by size",
                                            string.Format("{0} file(s) in {1}", sizeMap[fi.Length].Count, fi.DirectoryName));
                                    }
                                } catch { }
                            }
                        } catch { }
                    }
                }

                var matchedGroups = new List<DuplicateFileGroup>();
                long hashedFiles = 0;
                foreach (var pair in sizeMap) {
                    if (token.IsCancellationRequested) { cancelled = true; break; }
                    if (pair.Value.Count > 1) {
                        var hashMap = new Dictionary<string, List<string>>();
                        foreach (var fi in pair.Value) {
                            if (token.IsCancellationRequested) { cancelled = true; break; }
                            HubReportIndeterminate("Hashing candidates (SHA-256)",
                                string.Format("{0:N0} file(s) hashed - {1}", ++hashedFiles, fi.Name));
                            string h = GetFileHash(fi.FullName);
                            if (!hashMap.ContainsKey(h)) hashMap[h] = new List<string>();
                            hashMap[h].Add(fi.FullName);
                        }

                        foreach (var hPair in hashMap) {
                            if (hPair.Value.Count > 1) {
                                matchedGroups.Add(new DuplicateFileGroup {
                                    Hash = hPair.Key,
                                    Bytes = pair.Key,
                                    SizeMB = pair.Key / (1024.0 * 1024.0),
                                    FilePaths = hPair.Value
                                });
                            }
                        }
                    }
                }

                if (!cancelled) duplicateGroups = matchedGroups;

                mainWindow.Dispatcher.Invoke(new Action(() => {
                    btnScanDuplicates.IsEnabled = true;
                    btnScanDuplicates.Content = "Find Duplicates";
                    btnStopDuplicates.Visibility = Visibility.Collapsed;

                    if (cancelled) {
                        txtDuplicatesSummary.Text = "Scan cancelled by user. Results discarded - run the scan again when ready.";
                        HubFail("Duplicate scan cancelled - results discarded.");
                        return;
                    }

                    long totalWastedBytes = 0;
                    foreach (var g in matchedGroups) {
                        totalWastedBytes += g.Bytes * (g.FilePaths.Count - 1);
                    }
                    double wastedMB = totalWastedBytes / (1024.0 * 1024.0);
                    string wastedStr = wastedMB > 1024 ? string.Format("{0:F2} GB", wastedMB / 1024.0) : string.Format("{0:F1} MB", wastedMB);

                    txtDuplicatesSummary.Text = string.Format("Found {0} duplicate groups ({1} redundant storage can be recovered).", matchedGroups.Count, wastedStr);
                    HubComplete(string.Format("{0} duplicate group(s), {1} recoverable.", matchedGroups.Count, wastedStr));

                    if (matchedGroups.Count == 0) {
                        TextBlock empty = new TextBlock();
                        empty.Text = "Zero duplicate files found. Scanned directories are clean.";
                        empty.Foreground = ThemeBrush("BrushTextMuted");
                        empty.Margin = new Thickness(0, 20, 0, 0);
                        pnlDuplicates.Children.Add(empty);
                        return;
                    }

                    foreach (var group in matchedGroups) {
                        Border groupBorder = new Border();
                        groupBorder.Background = CardBgBrush();
                        groupBorder.BorderBrush = CardBorderBrush();
                        groupBorder.BorderThickness = new Thickness(1);
                        groupBorder.Padding = new Thickness(14);
                        groupBorder.Margin = new Thickness(0, 0, 0, 10);
                        groupBorder.CornerRadius = new CornerRadius(10);

                        StackPanel groupSp = new StackPanel();

                        Grid headerGrid = new Grid();
                        headerGrid.Margin = new Thickness(0, 0, 0, 8);
                        TextBlock grpTitle = new TextBlock();
                        grpTitle.Text = string.Format("Matched Size: {0:F1} MB • Hash: {1}...", group.SizeMB, group.Hash.Substring(0, Math.Min(12, group.Hash.Length)));
                        grpTitle.FontWeight = FontWeights.Bold;
                        grpTitle.FontSize = Tokens.FontCaption;
                        grpTitle.Foreground = ThemeBrush("BrushTextSecondary");
                        headerGrid.Children.Add(grpTitle);
                        groupSp.Children.Add(headerGrid);

                        for (int i = 0; i < group.FilePaths.Count; i++) {
                            string p = group.FilePaths[i];
                            Border itemCard = new Border();
                            itemCard.Background = ThemeBrush("BrushInnerPanel");
                            itemCard.Padding = new Thickness(10, 6, 10, 6);
                            itemCard.Margin = new Thickness(0, 0, 0, 4);
                            itemCard.CornerRadius = new CornerRadius(6);

                            Grid itemGrid = new Grid();
                            itemGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
                            itemGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

                            // A vector role badge plus the path, so the marker
                            // follows the theme instead of an emoji font.
                            StackPanel itemRow = new StackPanel();
                            itemRow.Orientation = Orientation.Horizontal;
                            itemRow.VerticalAlignment = VerticalAlignment.Center;

                            string roleBrush = i == 0 ? "BrushSuccess" : "BrushTextSecondary";
                            System.Windows.Shapes.Path roleIcon = Icons.Create(
                                i == 0 ? "shield" : "file", ThemeBrush(roleBrush));
                            roleIcon.Width = Tokens.IconSmall;
                            roleIcon.Height = Tokens.IconSmall;
                            roleIcon.Margin = new Thickness(0, 0, 6, 0);
                            roleIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, roleBrush);
                            itemRow.Children.Add(roleIcon);

                            TextBlock itemRole = new TextBlock();
                            itemRole.Text = i == 0 ? "ORIGINAL" : "COPY";
                            itemRole.FontSize = Tokens.FontCaption;
                            itemRole.FontWeight = FontWeights.SemiBold;
                            itemRole.Margin = new Thickness(0, 0, 8, 0);
                            itemRole.VerticalAlignment = VerticalAlignment.Center;
                            itemRole.SetResourceReference(TextBlock.ForegroundProperty, roleBrush);
                            itemRow.Children.Add(itemRole);

                            TextBlock itemPath = new TextBlock();
                            itemPath.Text = p;
                            itemPath.FontSize = Tokens.FontCaption;
                            itemPath.Foreground = ThemeBrush("BrushTextSecondary");
                            itemPath.TextTrimming = TextTrimming.CharacterEllipsis;
                            itemPath.VerticalAlignment = VerticalAlignment.Center;
                            itemRow.Children.Add(itemPath);

                            Grid.SetColumn(itemRow, 0);
                            itemGrid.Children.Add(itemRow);

                            Button btnDel = new Button();
                            btnDel.Style = (Style)mainWindow.TryFindResource("SecondaryBtn");
                            btnDel.Content = (i == 0 ? "Reveal" : "Delete");
                            btnDel.Background = ThemeBrush("BrushButtonBg");
                            btnDel.Foreground = (i == 0) ? ThemeBrush("BrushTitleText") : ThemeBrush("BrushDanger");
                            btnDel.BorderThickness = new Thickness(0);
                            btnDel.Padding = new Thickness(10, 2, 10, 2);
                            btnDel.FontSize = Tokens.FontCaption;
                            btnDel.Cursor = Cursors.Hand;

                            string capturedPath = p;
                            bool isOriginal = (i == 0);
                            btnDel.Click += (s, e) => {
                                if (isOriginal) {
                                    try { Process.Start("explorer.exe", string.Format("/select,\"{0}\"", capturedPath)); } catch { }
                                } else {
                                    if (MessageBox.Show(mainWindow, "Are you sure you want to delete this duplicate copy?\r\n" + capturedPath, "Confirm Delete", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) {
                                        try {
                                            File.Delete(capturedPath);
                                            itemCard.Visibility = Visibility.Collapsed;
                                            Log("Deleted duplicate file: " + capturedPath);
                                        } catch (Exception ex) {
                                            Log("Delete error: " + ex.Message);
                                        }
                                    }
                                }
                            };

                            Grid.SetColumn(btnDel, 1);
                            itemGrid.Children.Add(btnDel);

                            itemCard.Child = itemGrid;
                            groupSp.Children.Add(itemCard);
                        }

                        groupBorder.Child = groupSp;
                        pnlDuplicates.Children.Add(groupBorder);
                    }
                }));
            }));
        }

        static void CleanAllDuplicatesAsync() {
            if (duplicateGroups.Count == 0) {
                MessageBox.Show(mainWindow, "No duplicates have been discovered yet. Run 'Find Duplicates' first.", "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            int count = 0;
            long bytes = 0;
            foreach (var g in duplicateGroups) {
                if (g.FilePaths.Count > 1) {
                    count += (g.FilePaths.Count - 1);
                    bytes += g.Bytes * (g.FilePaths.Count - 1);
                }
            }

            if (count == 0) {
                MessageBox.Show(mainWindow, "Zero duplicate copies available to remove.", "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            double mb = bytes / (1024.0 * 1024.0);
            string sizeStr = mb > 1024 ? string.Format("{0:F2} GB", mb / 1024.0) : string.Format("{0:F1} MB", mb);

            if (MessageBox.Show(mainWindow, string.Format("Safely purge {0} duplicate copies to reclaim {1}?\r\n\r\nOriginal files will be 100% preserved.", count, sizeStr), "Confirm Safe Duplicate Cleanup", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) {
                int deleted = 0;
                foreach (var g in duplicateGroups) {
                    for (int i = 1; i < g.FilePaths.Count; i++) {
                        try {
                            File.Delete(g.FilePaths[i]);
                            deleted++;
                        } catch { }
                    }
                }
                Log(string.Format("Safe Duplicate Cleanup: Removed {0} duplicate copies, reclaiming {1}.", deleted, sizeStr));
                ScanDuplicatesAsync();
            }
        }

        // ================= TAB 3: STARTUP APPS OPTIMIZER =================
        const string HKCU_RUN_KEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string HKLM_RUN_KEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
        // Disabled entries are parked here instead of being deleted, so
        // toggling a program off never destroys its launch command.
        const string DISABLED_KEY = @"Software\OmniClean\DisabledStartup";

        // Reads the startup entries of one registry hive.
        // IsMachine marks entries that need Administrator rights to change.
        static void ReadStartupKey(RegistryKey root, bool isMachine, List<StartupAppItem> list) {
            try {
                using (var key = root.OpenSubKey(HKCU_RUN_KEY)) {
                    if (key == null) return;
                    foreach (var valName in key.GetValueNames()) {
                        object raw = key.GetValue(valName);
                        if (raw == null) continue;
                        list.Add(new StartupAppItem {
                            Name = valName,
                            Command = raw.ToString(),
                            IsEnabled = true,
                            IsMachine = isMachine
                        });
                    }
                }
            } catch { }
        }

        // Parks a startup entry under OmniClean's own key so it can be
        // restored later. Deleting the original value is what made the old
        // toggle lose the command line forever.
        static void ParkDisabledEntry(string name, string command, bool isMachine) {
            try {
                using (var key = Registry.CurrentUser.CreateSubKey(DISABLED_KEY)) {
                    if (key == null) return;
                    key.SetValue(name, command + "|||MACHINE");
                }
            } catch { }
        }

        static string[] TakeParkedEntry(string name) {
            try {
                using (var key = Registry.CurrentUser.OpenSubKey(DISABLED_KEY, true)) {
                    if (key == null) return null;
                    object raw = key.GetValue(name);
                    if (raw == null) return null;
                    key.DeleteValue(name, false);
                    return raw.ToString().Split(new string[] { "|||MACHINE" }, StringSplitOptions.None);
                }
            } catch { return null; }
        }

        // Writes a startup value into the requested hive.
        static void WriteStartupValue(string name, string command, bool isMachine) {
            using (var key = (isMachine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(
                isMachine ? HKLM_RUN_KEY : HKCU_RUN_KEY, true)) {
                if (key == null) throw new InvalidOperationException(
                    (isMachine ? "HKLM" : "HKCU") + " Run key is not writable.");
                key.SetValue(name, command);
            }
        }

        // Removes a startup value from the requested hive.
        static void DeleteStartupValue(string name, bool isMachine) {
            using (var key = (isMachine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(
                isMachine ? HKLM_RUN_KEY : HKCU_RUN_KEY, true)) {
                if (key == null) throw new InvalidOperationException(
                    (isMachine ? "HKLM" : "HKCU") + " Run key is not writable.");
                key.DeleteValue(name, false);
            }
        }

        static void ScanStartupAppsAsync() {

            btnScanStartup.IsEnabled = false;
            pnlStartupApps.Children.Clear();
            txtStartupSummary.Text = "Scanning Windows Registry startup entries...";

            Task.Run(new Action(() => {
                var list = new List<StartupAppItem>();

                // HKCU first, then HKLM (machine-wide entries need admin to
                // toggle, which is surfaced in the UI instead of failing
                // silently).
                ReadStartupKey(Registry.CurrentUser, false, list);
                ReadStartupKey(Registry.LocalMachine, true, list);

                mainWindow.Dispatcher.Invoke(new Action(() => {
                    startupApps = list;
                    btnScanStartup.IsEnabled = true;
                    txtStartupSummary.Text = string.Format("Found {0} startup programs configured in the Windows Registry.", list.Count);

                    if (list.Count == 0) {
                        TextBlock empty = new TextBlock();
                        empty.Text = "No startup applications found in the registry.";
                        empty.Foreground = ThemeBrush("BrushTextMuted");
                        empty.Margin = new Thickness(0, 20, 0, 0);
                        pnlStartupApps.Children.Add(empty);
                        return;
                    }

                    foreach (var app in list) {
                        Border card = new Border();
                        card.Background = CardBgBrush();
                        card.BorderBrush = CardBorderBrush();
                        card.BorderThickness = new Thickness(1);
                        card.Padding = new Thickness(14, 10, 14, 10);
                        card.Margin = new Thickness(0, 0, 0, 8);
                        card.CornerRadius = new CornerRadius(10);

                        card.MouseEnter += (s, e) => {
                            card.Background = CardHoverBrush();
                            card.BorderBrush = CardHoverBorderBrush();
                        };
                        card.MouseLeave += (s, e) => {
                            card.Background = CardBgBrush();
                            card.BorderBrush = CardBorderBrush();
                        };

                        Grid grid = new Grid();
                        grid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
                        grid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

                        StackPanel sp = new StackPanel();
                        TextBlock name = new TextBlock();
                        name.Text = app.Name;
                        name.FontWeight = FontWeights.Bold;
                        name.Foreground = ThemeBrush("BrushTitleText");
                        name.FontSize = Tokens.FontBody;

                        TextBlock cmd = new TextBlock();
                        cmd.Text = app.Command;
                        cmd.FontSize = Tokens.FontCaption;
                        cmd.Foreground = ThemeBrush("BrushTextMuted");
                        cmd.TextTrimming = TextTrimming.CharacterEllipsis;
                        cmd.MaxWidth = 550;

                        sp.Children.Add(name);
                        sp.Children.Add(cmd);
                        Grid.SetColumn(sp, 0);
                        grid.Children.Add(sp);

                        Button btnToggle = new Button();
                        btnToggle.Style = (Style)mainWindow.TryFindResource("SecondaryBtn");
                        btnToggle.Padding = new Thickness(12, 5, 12, 5);

                        // The state mark is a vector dot so it stays sharp and
                        // takes the status brush, with the word carrying the
                        // meaning for anyone who cannot see the dot.
                        var toggleRow = new StackPanel { Orientation = Orientation.Horizontal };
                        toggleRow.VerticalAlignment = VerticalAlignment.Center;

                        System.Windows.Shapes.Path stateDot = Icons.Create("dot", ThemeBrush("BrushSuccess"));
                        stateDot.Width = 10;
                        stateDot.Height = 10;
                        stateDot.Margin = new Thickness(0, 0, 7, 0);
                        toggleRow.Children.Add(stateDot);

                        var stateLabel = new TextBlock { Text = "ACTIVE", FontSize = Tokens.FontCaption, FontWeight = FontWeights.SemiBold };
                        stateLabel.VerticalAlignment = VerticalAlignment.Center;
                        toggleRow.Children.Add(stateLabel);

                        btnToggle.Content = toggleRow;

                        // One helper keeps the two toggle states visually
                        // consistent instead of duplicating colour logic.
                        Action<bool> applyToggleState = delegate(bool enabled) {
                            string brushKey = enabled ? "BrushSuccess" : "BrushTextMuted";
                            stateDot.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brushKey);
                            stateDot.Fill = enabled ? ThemeBrush(brushKey) : null;
                            stateLabel.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
                            btnToggle.SetResourceReference(Button.BorderBrushProperty, brushKey);
                            stateLabel.Text = enabled ? "ACTIVE" : "DISABLED";
                        };
                        applyToggleState(true);

                        StartupAppItem capturedApp = app;
                        btnToggle.Click += (s, e) => {
                            if (capturedApp.IsEnabled) {
                                // Disable: park the entry under OmniClean's own
                                // key so the launch command survives the toggle
                                // and can be restored later.
                                try {
                                    DeleteStartupValue(capturedApp.Name, capturedApp.IsMachine);
                                    ParkDisabledEntry(capturedApp.Name, capturedApp.Command, capturedApp.IsMachine);
                                    capturedApp.IsEnabled = false;
                                    applyToggleState(false);
                                    Log("Disabled startup app: " + capturedApp.Name);
                                } catch (Exception ex) {
                                    Log("Toggle error: " + ex.Message +
                                        (capturedApp.IsMachine ? " (machine-wide entries require Administrator privileges)." : ""));
                                    MessageBox.Show(mainWindow,
                                        "Could not disable \"" + capturedApp.Name + "\".\n\n" + ex.Message +
                                        (capturedApp.IsMachine ? "\n\nMachine-wide startup entries require Administrator privileges." : ""),
                                        "OmniClean", MessageBoxButton.OK, MessageBoxImage.Warning);
                                }
                            } else {
                                // Enable: restore the parked command.
                                try {
                                    string[] parked = TakeParkedEntry(capturedApp.Name);
                                    string command = parked != null && parked.Length > 0 ? parked[0] : capturedApp.Command;
                                    bool machine = parked != null && parked.Length > 1
                                        ? parked[1].Equals("MACHINE", StringComparison.OrdinalIgnoreCase)
                                        : capturedApp.IsMachine;

                                    WriteStartupValue(capturedApp.Name, command, machine);
                                    capturedApp.Command = command;
                                    capturedApp.IsMachine = machine;
                                    capturedApp.IsEnabled = true;
                                    applyToggleState(true);
                                    Log("Enabled startup app: " + capturedApp.Name);
                                } catch (Exception ex) {
                                    Log("Toggle error: " + ex.Message +
                                        (capturedApp.IsMachine ? " (machine-wide entries require Administrator privileges)." : ""));
                                    MessageBox.Show(mainWindow,
                                        "Could not enable \"" + capturedApp.Name + "\".\n\n" + ex.Message +
                                        (capturedApp.IsMachine ? "\n\nMachine-wide startup entries require Administrator privileges." : ""),
                                        "OmniClean", MessageBoxButton.OK, MessageBoxImage.Warning);
                                }
                            }
                        };

                        Grid.SetColumn(btnToggle, 1);
                        grid.Children.Add(btnToggle);

                        card.Child = grid;
                        pnlStartupApps.Children.Add(card);
                    }
                }));
            }));
        }


    }
}

