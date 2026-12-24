// OmniClean.Restore.cs - restore points, debloat undo and startup restore.
//
// Three different undo paths, one page:
//   1. Windows System Restore points (SRSetRestorePoint) taken before a
//      destructive run when the user asks for one.
//   2. Debloat undo, which re-runs debloat.ps1 with -Undo for the tweaks the
//      user selects (the paired undo .reg files already ship in regfiles\).
//   3. Startup entries parked under HKCU\Software\OmniClean\DisabledStartup
//      by the startup optimizer, restored in one click.
//
// Every action here is preview-first: the page explains what will change and
// the destructive ones require an explicit confirmation.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace OmniClean {
    class RestorePointEntry {
        public DateTime Timestamp;
        public string Reason;
        public string Operation;
        public bool Succeeded;
        public string Note;
    }

    partial class Program {
        // ---- System Restore (advapi32) --------------------------------------

        const int BEGIN_SYSTEM_CHANGE = 100;
        const int END_SYSTEM_CHANGE = 101;
        const int APPLICATION_INSTALL = 0;
        const int RESTORE_POINT_TYPE_MODIFY_SETTINGS = 12;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RESTOREPTINFO {
            public int dwEventType;
            public int dwRestorePtType;
            public long llSequenceNumber;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szDescription;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STATEMGRSTATUS {
            public int nStatus;
            public long llSequenceNumber;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SRSetRestorePoint(ref RESTOREPTINFO pRestorePtSpec, out STATEMGRSTATUS pSMgrStatus);

        static List<RestorePointEntry> restorePoints = new List<RestorePointEntry>();
        static List<DebloatFeature> appliedTweaks = new List<DebloatFeature>();

        static StackPanel pnlRestorePoints;
        static StackPanel pnlAppliedTweaks;
        static TextBlock txtRestoreStatus;
        static Button btnCreateRestorePoint;
        static Button btnRevertDebloatRun;
        static Button btnRestoreStartupAll;

        static string RestoreIndexPath() {
            return Path.Combine(LogDirectory(), "restore-points.json");
        }

        static void InitRestoreUi() {
            pnlRestorePoints = mainWindow.FindName("pnlRestorePoints") as StackPanel;
            pnlAppliedTweaks = mainWindow.FindName("pnlAppliedTweaks") as StackPanel;
            txtRestoreStatus = mainWindow.FindName("txtRestoreStatus") as TextBlock;
            btnCreateRestorePoint = mainWindow.FindName("btnCreateRestorePoint") as Button;
            btnRevertDebloatRun = mainWindow.FindName("btnRevertDebloatRun") as Button;
            btnRestoreStartupAll = mainWindow.FindName("btnRestoreStartupAll") as Button;

            if (btnCreateRestorePoint != null) {
                btnCreateRestorePoint.Click += delegate(object s, RoutedEventArgs e) {
                    string reason = "OmniClean manual restore point";
                    if (!HubBegin("Creating restore point", 0, false)) {
                        MessageBox.Show(mainWindow, "Another operation is already running.",
                            "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }
                    CreateRestorePointAsync(reason, "manual");
                };
            }

            if (btnRevertDebloatRun != null) {
                btnRevertDebloatRun.Click += delegate(object s, RoutedEventArgs e) { RevertDebloatRun(); };
            }

            if (btnRestoreStartupAll != null) {
                btnRestoreStartupAll.Click += delegate(object s, RoutedEventArgs e) { RestoreAllDisabledStartup(); };
            }

            LoadRestorePoints();
            RefreshRestoreView();
        }

        // ---- restore points -------------------------------------------------

        static void LoadRestorePoints() {
            restorePoints = new List<RestorePointEntry>();
            try {
                string path = RestoreIndexPath();
                if (!File.Exists(path)) return;
                var root = ParseJsonObject(File.ReadAllText(path, Encoding.UTF8));
                object raw;
                if (!root.TryGetValue("points", out raw)) return;
                var array = raw as List<object>;
                if (array == null) return;

                foreach (object item in array) {
                    var obj = item as Dictionary<string, object>;
                    if (obj == null) continue;
                    DateTime stamp;
                    if (!DateTime.TryParse(GetString(obj, "timestamp"),
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind, out stamp)) {
                        continue;
                    }
                    restorePoints.Add(new RestorePointEntry {
                        Timestamp = stamp,
                        Reason = GetString(obj, "reason"),
                        Operation = GetString(obj, "operation"),
                        Succeeded = GetBool(obj, "succeeded"),
                        Note = GetString(obj, "note")
                    });
                }

                restorePoints.Sort(delegate(RestorePointEntry a, RestorePointEntry b) {
                    return b.Timestamp.CompareTo(a.Timestamp);
                });
            } catch {
                restorePoints = new List<RestorePointEntry>();
            }
        }

        static void SaveRestorePoints() {
            try {
                Directory.CreateDirectory(LogDirectory());
                var sb = new StringBuilder();
                sb.Append("{\r\n  \"points\": [\r\n");
                for (int i = 0; i < restorePoints.Count; i++) {
                    RestorePointEntry point = restorePoints[i];
                    sb.Append("    {");
                    sb.Append("\"timestamp\": ").Append(JsonString(point.Timestamp.ToString("o", System.Globalization.CultureInfo.InvariantCulture))).Append(", ");
                    sb.Append("\"reason\": ").Append(JsonString(point.Reason)).Append(", ");
                    sb.Append("\"operation\": ").Append(JsonString(point.Operation)).Append(", ");
                    sb.Append("\"succeeded\": ").Append(point.Succeeded ? "true" : "false").Append(", ");
                    sb.Append("\"note\": ").Append(JsonString(point.Note));
                    sb.Append("}");
                    if (i < restorePoints.Count - 1) sb.Append(",");
                    sb.Append("\r\n");
                }
                sb.Append("  ]\r\n}\r\n");
                File.WriteAllText(RestoreIndexPath(), sb.ToString(), Encoding.UTF8);
            } catch { }
        }

        static void CreateRestorePointAsync(string reason, string operation) {
            Task.Run(new Action(() => {
                string note;
                bool ok = CreateRestorePoint(reason, out note);

                RunOnUi(delegate {
                    restorePoints.Insert(0, new RestorePointEntry {
                        Timestamp = DateTime.Now,
                        Reason = reason,
                        Operation = operation,
                        Succeeded = ok,
                        Note = note
                    });
                    SaveRestorePoints();
                    HubComplete(ok ? "Restore point created." : "Restore point could not be created.");

                    if (txtRestoreStatus != null) txtRestoreStatus.Text = note;

                    HistoryAdd("restore", false, ok ? 1 : 0, ok ? 0 : 1, 0, null, reason);
                    RefreshRestoreView();
                    UpdateFooter();
                });
            }));
        }

        // SRSetRestorePoint needs Administrator rights and System Protection
        // enabled for the system drive. When either is missing the caller is
        // told exactly why - a destructive run is never blocked silently.
        static bool CreateRestorePoint(string reason, out string note) {
            if (!IsAdministrator()) {
                note = "A restore point was not created: Administrator rights are required. "
                     + "Start OmniClean as Administrator to enable this, or turn on System Protection manually.";
                return false;
            }

            try {
                var info = new RESTOREPTINFO();
                info.dwEventType = BEGIN_SYSTEM_CHANGE;
                info.dwRestorePtType = RESTORE_POINT_TYPE_MODIFY_SETTINGS;
                info.llSequenceNumber = 0;
                info.szDescription = reason.Length > 200 ? reason.Substring(0, 200) : reason;

                STATEMGRSTATUS status;
                bool ok = SRSetRestorePoint(ref info, out status);

                if (ok) {
                    var end = new RESTOREPTINFO();
                    end.dwEventType = END_SYSTEM_CHANGE;
                    end.dwRestorePtType = RESTORE_POINT_TYPE_MODIFY_SETTINGS;
                    end.llSequenceNumber = status.llSequenceNumber;
                    end.szDescription = reason;

                    STATEMGRSTATUS endStatus;
                    SRSetRestorePoint(ref end, out endStatus);
                    note = "Restore point created (" + reason + ").";
                    return true;
                }

                int code = status.nStatus;
                if (code == 0) {
                    note = "Windows did not accept the restore point request. "
                         + "System Protection may be switched off for this drive.";
                } else {
                    note = "Windows refused the restore point (status " + code + "). "
                         + "System Protection may be switched off for this drive.";
                }
                return false;
            } catch (Exception ex) {
                note = "A restore point could not be created: " + ex.Message;
                return false;
            }
        }

        // ---- page -----------------------------------------------------------

        static void RefreshRestoreView() {
            if (pnlRestorePoints == null) return;
            pnlRestorePoints.Children.Clear();

            if (restorePoints.Count == 0) {
                pnlRestorePoints.Children.Add(MakeMutedNote(
                    "No restore points have been requested from OmniClean yet."));
            } else {
                foreach (RestorePointEntry point in restorePoints) {
                    pnlRestorePoints.Children.Add(MakeRestorePointRow(point));
                }
            }

            RenderAppliedTweaks();
        }

        static Border MakeRestorePointRow(RestorePointEntry point) {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock {
                Text = point.Reason,
                FontSize = Tokens.FontCaption,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("BrushTitleText"),
                TextWrapping = TextWrapping.Wrap
            });
            stack.Children.Add(new TextBlock {
                Text = string.Format("{0}  ·  {1}", point.Timestamp.ToString("yyyy-MM-dd HH:mm"), point.Operation),
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextMuted")
            });
            stack.Children.Add(new TextBlock {
                Text = point.Note,
                FontSize = Tokens.FontCaption,
                Foreground = point.Succeeded ? ThemeBrush("BrushSuccess") : ThemeBrush("BrushDanger"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });

            return new Border {
                Background = ThemeBrush("BrushCard"),
                BorderBrush = ThemeBrush("BrushCardBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Child = stack
            };
        }

        // The applied-tweak list comes from the debloat run history: a feature
        // counts as applied when a live (non-preview) debloat run reported it.
        static void RenderAppliedTweaks() {
            if (pnlAppliedTweaks == null) return;
            pnlAppliedTweaks.Children.Clear();

            if (appliedTweaks.Count == 0) {
                pnlAppliedTweaks.Children.Add(MakeMutedNote(
                    "No debloat tweak has been applied by this machine's OmniClean yet."));
                return;
            }

            foreach (DebloatFeature feature in appliedTweaks) {
                pnlAppliedTweaks.Children.Add(MakeAppliedTweakRow(feature));
            }
        }

        static Border MakeAppliedTweakRow(DebloatFeature feature) {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock {
                Text = feature.Label,
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTitleText"),
                TextWrapping = TextWrapping.Wrap
            });
            stack.Children.Add(new TextBlock {
                Text = feature.RequiresAdmin ? feature.FeatureId + "  ·  needs Administrator" : feature.FeatureId,
                FontSize = Tokens.FontCaption,
                Foreground = ThemeBrush("BrushTextMuted")
            });
            Grid.SetColumn(stack, 0);
            grid.Children.Add(stack);

            var revert = new Button {
                Content = "Revert",
                Style = (Style)mainWindow.TryFindResource("SecondaryBtn"),
                Padding = new Thickness(12, 4, 12, 4),
                FontSize = Tokens.FontCaption,
                VerticalAlignment = VerticalAlignment.Center
            };
            DebloatFeature captured = feature;
            revert.Click += delegate(object s, RoutedEventArgs e) { RevertTweaks(new List<string> { captured.Id }); };
            Grid.SetColumn(revert, 1);
            grid.Children.Add(revert);

            return new Border {
                Background = ThemeBrush("BrushCard"),
                BorderBrush = ThemeBrush("BrushCardBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 6),
                Child = grid
            };
        }

        static void RevertDebloatRun() {
            if (appliedTweaks.Count == 0) {
                MessageBox.Show(mainWindow,
                    "There is no recorded debloat run to revert.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var ids = new List<string>();
            foreach (DebloatFeature feature in appliedTweaks) ids.Add(feature.Id);
            RevertTweaks(ids);
        }

        // Undo runs the same engine with -Undo, which imports the paired undo
        // .reg files instead of the apply ones. Dry run is offered first.
        static void RevertTweaks(List<string> featureIds) {
            if (isDebloating) {
                MessageBox.Show(mainWindow, "A debloat run is already in progress.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string script = ResolveDebloatScriptPath();
            if (script == null) {
                MessageBox.Show(mainWindow,
                    "debloat.ps1 was not found next to the executable, so tweaks cannot be reverted.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string prompt = string.Format(
                "Revert {0} debloat tweak(s)?\r\n\r\nThe paired undo registry files are imported instead of the apply files. "
                + "Administrator rights are required for machine-wide tweaks.",
                featureIds.Count);
            if (MessageBox.Show(mainWindow, prompt, "Revert Debloat Tweaks",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) {
                return;
            }

            isDebloating = true;
            if (!HubBegin("Reverting debloat tweaks", featureIds.Count, true)) {
                isDebloating = false;
                MessageBox.Show(mainWindow, "Another operation is already running.",
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            Task.Run(new Action(() => {
                bool success = false;
                string error = null;
                int applied = 0, failed = 0, skipped = 0;
                string backup = null;

                try {
                    RunDebloatEngineForUndo(script, featureIds, out success, out applied, out failed, out skipped, out backup, out error);
                } catch (Exception ex) {
                    error = ex.Message;
                }

                RunOnUi(delegate {
                    isDebloating = false;
                    if (success) {
                        foreach (string id in featureIds) {
                            appliedTweaks.RemoveAll(delegate(DebloatFeature f) { return f.Id == id; });
                        }
                        HubComplete(applied + " tweak(s) reverted.");
                    } else {
                        HubFail(string.IsNullOrEmpty(error) ? "Revert finished with errors." : error);
                    }

                    HistoryAdd("restore", false, applied, failed, 0, null,
                        "Reverted " + featureIds.Count + " debloat tweak(s)");
                    RefreshRestoreView();
                });
            }));
        }

        // Same event stream as RunDebloatEngine, but with -Undo and reporting
        // into the global hub instead of the debloat page's own bar.
        static void RunDebloatEngineForUndo(string script, List<string> features,
                out bool success, out int applied, out int failed, out int skipped, out string backup, out string error) {
            success = false;
            applied = 0; failed = 0; skipped = 0;
            backup = null;
            error = null;

            var psi = new ProcessStartInfo {
                FileName = "powershell.exe",
                Arguments = string.Format(
                    "-NoProfile -ExecutionPolicy Bypass -File \"{0}\" -Features \"{1}\" -Undo",
                    script, string.Join(",", features.ToArray())),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
            };

            using (Process process = Process.Start(psi)) {
                if (process == null) throw new InvalidOperationException("Could not start the debloat engine.");

                bool sawDone = false;
                string stderr = string.Empty;
                var stderrDone = new System.Threading.ManualResetEvent(false);
                var reader = new System.Threading.Thread(delegate() {
                    try { stderr = process.StandardError.ReadToEnd(); } catch { }
                    stderrDone.Set();
                });
                reader.IsBackground = true;
                reader.Start();

                string line;
                while ((line = process.StandardOutput.ReadLine()) != null) {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0) continue;

                    Dictionary<string, object> evt;
                    try { evt = ParseJsonObject(trimmed); } catch { continue; }
                    if (evt == null) continue;

                    string type = GetString(evt, "type");
                    if (type == "progress") {
                        int step = GetInt(evt, "step");
                        int total = GetInt(evt, "total");
                        HubReport(step, total, "Reverting: " + GetString(evt, "label"), GetString(evt, "detail"));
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
                    error = string.IsNullOrEmpty(stderr)
                        ? "The debloat engine ended without reporting a result."
                        : stderr.Trim();
                    if (error.Length > 300) error = error.Substring(0, 300);
                }
            }
        }

        // Called by the debloater after a live run so the Restore page can
        // offer a per-tweak revert.
        static void RecordAppliedTweaks(List<string> featureIds) {
            foreach (DebloatFeature feature in debloatFeatures) {
                if (!featureIds.Contains(feature.Id)) continue;
                if (appliedTweaks.Exists(delegate(DebloatFeature f) { return f.Id == feature.Id; })) continue;
                appliedTweaks.Add(feature);
            }
        }

        // ---- startup restore ------------------------------------------------

        static void RestoreAllDisabledStartup() {
            int restored = 0;
            int failed = 0;
            try {
                using (var key = Registry.CurrentUser.OpenSubKey(DISABLED_KEY, true)) {
                    if (key == null) {
                        MessageBox.Show(mainWindow, "No startup entries have been disabled by OmniClean.",
                            "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }

                    foreach (string name in key.GetValueNames()) {
                        object raw = key.GetValue(name);
                        if (raw == null) continue;
                        string[] parts = raw.ToString().Split(new string[] { "|||MACHINE" }, StringSplitOptions.None);
                        string command = parts.Length > 0 ? parts[0] : "";
                        bool machine = parts.Length > 1 && parts[1].Equals("MACHINE", StringComparison.OrdinalIgnoreCase);

                        try {
                            WriteStartupValue(name, command, machine);
                            key.DeleteValue(name, false);
                            restored++;
                        } catch {
                            failed++;
                        }
                    }
                }
            } catch (Exception ex) {
                MessageBox.Show(mainWindow, "Could not restore startup entries: " + ex.Message,
                    "OmniClean", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string message = restored + " startup entry/entries restored"
                + (failed > 0 ? ", " + failed + " could not be restored (Administrator rights are needed for machine-wide entries)." : ".");
            MessageBox.Show(mainWindow, message, "OmniClean",
                MessageBoxButton.OK, MessageBoxImage.Information);

            if (restored > 0) {
                HistoryAdd("restore", false, restored, failed, 0, null, "Restored disabled startup entries");
            }
            ScanStartupAppsAsync();
        }
    }
}
