// OmniClean.Progress.cs - the single progress hub for the native edition.
//
// Every long-running operation (storage scan, cleanup, large-file walk,
// duplicate hashing, debloat, uninstall, restore) reports into this hub.
// The shell renders one global progress strip under the title bar, and the
// per-page detail views that already existed keep working because the hub
// only adds a shared gate, a shared token and a shared cancel button.
//
// UI mutation always goes through the window dispatcher: BeginInvoke for
// progress updates (fire and forget, order preserved) and Invoke for terminal
// states, matching the practice already used in OmniClean.Engine.cs.
using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OmniClean {
    partial class Program {
        // ---- strip controls (resolved once in Main) -------------------------
        static Border hubStrip;
        static TextBlock txtHubTitle;
        static TextBlock txtHubDetail;
        static TextBlock txtHubCount;
        static TextBlock txtHubElapsed;
        static ProgressBar barHub;
        static Button btnHubCancel;

        // ---- state ----------------------------------------------------------
        static CancellationTokenSource hubCts;
        static DispatcherTimer hubTimer;
        static DispatcherTimer hubHideTimer;
        static DateTime hubStartedAt;
        static bool hubBusy;
        static bool hubCancellable;

        public static CancellationToken HubToken {
            get {
                // A producer may still hold the source after the operation
                // finished, so reading the token must never throw.
                try { return hubCts == null ? CancellationToken.None : hubCts.Token; }
                catch (ObjectDisposedException) { return CancellationToken.None; }
            }
        }

        public static bool IsHubBusy { get { return hubBusy; } }

        static void InitProgressHub() {
            hubStrip = mainWindow.FindName("hubStrip") as Border;
            txtHubTitle = mainWindow.FindName("txtHubTitle") as TextBlock;
            txtHubDetail = mainWindow.FindName("txtHubDetail") as TextBlock;
            txtHubCount = mainWindow.FindName("txtHubCount") as TextBlock;
            txtHubElapsed = mainWindow.FindName("txtHubElapsed") as TextBlock;
            barHub = mainWindow.FindName("barHub") as ProgressBar;
            btnHubCancel = mainWindow.FindName("btnHubCancel") as Button;

            if (btnHubCancel != null) btnHubCancel.Click += delegate(object s, RoutedEventArgs e) { HubCancel(); };

            hubTimer = new DispatcherTimer();
            hubTimer.Interval = TimeSpan.FromSeconds(1);
            hubTimer.Tick += delegate(object s, EventArgs e) { UpdateHubElapsed(); };

            hubHideTimer = new DispatcherTimer();
            hubHideTimer.Interval = TimeSpan.FromMilliseconds(1200);
            hubHideTimer.Tick += delegate(object s, EventArgs e) {
                hubHideTimer.Stop();
                // Only fold the strip away if no new operation claimed it in
                // the meantime.
                if (!hubBusy && hubStrip != null) hubStrip.Visibility = Visibility.Collapsed;
            };

            if (hubStrip != null) hubStrip.Visibility = Visibility.Collapsed;
        }

        // Claims the hub for one operation. Returns false when another
        // operation already owns it, so a second click can never start a
        // parallel run.
        static bool HubBegin(string title, int total, bool cancellable) {
            if (hubBusy) return false;

            if (hubHideTimer != null) hubHideTimer.Stop();
            hubCts = new CancellationTokenSource();
            hubBusy = true;
            hubCancellable = cancellable;
            hubStartedAt = DateTime.Now;

            RunOnUi(delegate {
                if (hubStrip != null) hubStrip.Visibility = Visibility.Visible;
                if (txtHubTitle != null) txtHubTitle.Text = title;
                if (txtHubDetail != null) txtHubDetail.Text = "";
                if (txtHubCount != null) txtHubCount.Text = total > 0 ? "0 / " + total : "";
                if (barHub != null) {
                    barHub.IsIndeterminate = total <= 0;
                    barHub.Value = 0;
                }
                if (btnHubCancel != null) {
                    btnHubCancel.IsEnabled = cancellable;
                    btnHubCancel.Visibility = cancellable ? Visibility.Visible : Visibility.Collapsed;
                }
                UpdateHubElapsed();
            });

            ApplyReducedMotion();
            if (hubTimer != null) hubTimer.Start();
            return true;
        }

        static void HubReport(int step, int total, string label, string detail) {
            RunOnUiAsync(delegate {
                if (txtHubTitle != null && !string.IsNullOrEmpty(label)) txtHubTitle.Text = label;
                if (txtHubDetail != null) txtHubDetail.Text = detail ?? "";
                if (txtHubCount != null && total > 0) txtHubCount.Text = step + " / " + total;
                if (barHub != null) {
                    if (total > 0) {
                        barHub.IsIndeterminate = false;
                        double pct = (double)step / total * 100.0;
                        barHub.Value = pct < 0 ? 0 : (pct > 100 ? 100 : pct);
                    } else {
                        barHub.IsIndeterminate = true;
                    }
                }
            });
        }

        // For walks whose total is unknown (a whole-volume directory walk).
        static void HubReportIndeterminate(string label, string detail) {
            RunOnUiAsync(delegate {
                if (txtHubTitle != null && !string.IsNullOrEmpty(label)) txtHubTitle.Text = label;
                if (txtHubDetail != null) txtHubDetail.Text = detail ?? "";
                if (txtHubCount != null) txtHubCount.Text = "";
                if (barHub != null) barHub.IsIndeterminate = true;
            });
        }

        static void HubComplete(string summary) {
            HubFinish(summary, false);
        }

        static void HubFail(string message) {
            HubFinish(message, true);
        }

        static void HubFinish(string message, bool failed) {
            if (!hubBusy) return;
            hubBusy = false;
            if (hubTimer != null) hubTimer.Stop();

            RunOnUi(delegate {
                if (barHub != null) {
                    barHub.IsIndeterminate = false;
                    if (!failed) barHub.Value = 100;
                }
                if (txtHubTitle != null) txtHubTitle.Text = failed ? "Finished with errors" : "Completed";
                if (txtHubDetail != null) txtHubDetail.Text = message ?? "";
                if (btnHubCancel != null) {
                    btnHubCancel.IsEnabled = false;
                    btnHubCancel.Visibility = Visibility.Collapsed;
                }
                UpdateHubElapsed();
            });

            // Leave the terminal state on screen for a few seconds so the
            // summary is readable, then fold the strip away.
            if (hubHideTimer != null) hubHideTimer.Start();
        }

        static void HubCancel() {
            if (!hubBusy) return;
            if (btnHubCancel != null) btnHubCancel.IsEnabled = false;
            if (txtHubDetail != null) txtHubDetail.Text = "Cancelling...";
            if (hubCts != null) { try { hubCts.Cancel(); } catch { } }
        }

        static bool IsHubCancelled() {
            return hubCts != null && hubCts.IsCancellationRequested;
        }

        static void UpdateHubElapsed() {
            if (txtHubElapsed == null) return;
            TimeSpan elapsed = DateTime.Now - hubStartedAt;
            txtHubElapsed.Text = string.Format("{0:00}:{1:00}", (int)elapsed.TotalMinutes, elapsed.Seconds);
        }

        // ---- dispatcher helpers ---------------------------------------------

        static void RunOnUi(Action action) {
            if (mainWindow == null || action == null) return;
            if (mainWindow.Dispatcher.CheckAccess()) {
                action();
                return;
            }
            mainWindow.Dispatcher.Invoke(action);
        }

        static void RunOnUiAsync(Action action) {
            if (mainWindow == null || action == null) return;
            if (mainWindow.Dispatcher.CheckAccess()) {
                action();
                return;
            }
            mainWindow.Dispatcher.BeginInvoke(action);
        }
    }
}
