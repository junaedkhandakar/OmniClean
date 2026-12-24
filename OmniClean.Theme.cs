// OmniClean.Theme.cs - design system, themeable brushes and persisted settings.
//
// The window markup references every colour through {DynamicResource}, so a
// theme switch is simply a matter of replacing the brush entries in
// Window.Resources at runtime. Nothing here needs a merged dictionary or a
// XAML file - the whole UI still parses from the single embedded string.
//
// Settings live in %APPDATA%\OmniClean\settings.json so the choice survives a
// restart without adding a dependency.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace OmniClean {
    class AppSettings {
        public string Theme = "dark";              // dark | light | system
        public string Accent = "sky";              // sky | mint | violet | amber | rose
        public bool DefaultDryRun = true;
        public int HistoryRetentionDays = 90;
        public bool RestorePointBeforeClean = false;
        public int StartupPage = 0;
    }

    partial class Program {
        static AppSettings appSettings = new AppSettings();

        // ---- palette --------------------------------------------------------
        // key -> dark hex, light hex
        static readonly string[][] PaletteKeys = new string[][] {
            new string[] { "BrushWindowBg",        "#202020", "#F3F3F3" },
            new string[] { "BrushTitleBar",        "#202020", "#F3F3F3" },
            new string[] { "BrushSidebar",         "#202020", "#F3F3F3" },
            new string[] { "BrushWorkspace",       "#272727", "#FAFAFA" },
            new string[] { "BrushCard",            "#2C2C2C", "#FFFFFF" },
            new string[] { "BrushInnerPanel",      "#1F1F1F", "#F0F0F0" },
            new string[] { "BrushHealthCard",      "#292929", "#FFFFFF" },
            new string[] { "BrushDock",            "#222222", "#F4F4F4" },
            new string[] { "BrushCardBorder",      "#3A3A3A", "#E0E0E0" },
            new string[] { "BrushDivider",         "#303030", "#E6E6E6" },
            new string[] { "BrushTitleText",       "#FFFFFF", "#1B1B1B" },
            new string[] { "BrushTextSecondary",   "#C5C5C5", "#4A4A4A" },
            new string[] { "BrushTextMuted",       "#8A8A8A", "#6B6B6B" },
            new string[] { "BrushProgressTrack",   "#1A1A1A", "#E4E4E4" },
            new string[] { "BrushBannerUpdate",    "#2C2C2C", "#FFFFFF" },
            new string[] { "BrushButtonBg",        "#323232", "#FFFFFF" },
            new string[] { "BrushButtonHover",     "#3B3B3B", "#F0F0F0" },
            new string[] { "BrushButtonPressed",   "#292929", "#E2E2E2" },
            new string[] { "BrushButtonBorder",    "#424242", "#D0D0D0" },
            new string[] { "BrushButtonBorderHover","#505050", "#B8B8B8" },
            new string[] { "BrushNavHover",        "#2D2D2D", "#E9E9E9" },
            new string[] { "BrushNavActive",       "#2D2D2D", "#E4E4E4" },
            new string[] { "BrushCheckboxBg",      "#1F1F1F", "#FFFFFF" },
            new string[] { "BrushCheckboxBorder",  "#8A8A8A", "#8A8A8A" },
            new string[] { "BrushCheckboxHover",   "#2B2B2B", "#EDEDED" },
            new string[] { "BrushComboBg",         "#323232", "#FFFFFF" },
            new string[] { "BrushComboBorder",     "#454545", "#D0D0D0" },
            new string[] { "BrushComboDrop",       "#2C2C2C", "#FFFFFF" },
            new string[] { "BrushComboItemHover",  "#383838", "#EDEDED" },
            new string[] { "BrushComboItemSelected","#404040", "#DEDEDE" },
            new string[] { "BrushScrollThumb",     "#5A5A5A", "#A0A0A0" },
            new string[] { "BrushCaptionHover",    "#2E2E2E", "#E4E4E4" },
            new string[] { "BrushCloseHover",      "#C42B1C", "#C42B1C" },
            new string[] { "BrushSuccess",         "#6CCB5F", "#1F8A3B" },
            new string[] { "BrushWarning",         "#FCE100", "#A67600" },
            new string[] { "BrushDanger",          "#FF99A4", "#C42B1C" },
            new string[] { "BrushDisabledFg",      "#777777", "#9A9A9A" }
        };

        // Accent name -> accent, hover, and the text that sits on top of it.
        static readonly string[][] Accents = new string[][] {
            new string[] { "sky",    "#60CDFF", "#4CC2FF", "#002030" },
            new string[] { "mint",   "#6CCB5F", "#5BB84F", "#04220A" },
            new string[] { "violet", "#C084FC", "#AE6EF8", "#1B0533" },
            new string[] { "amber",  "#FCE100", "#EBD200", "#2B2400" },
            new string[] { "rose",   "#FF99A4", "#FF8290", "#33060D" }
        };

        static string[] CurrentAccent() {
            foreach (string[] entry in Accents) {
                if (string.Equals(entry[0], appSettings.Accent, StringComparison.OrdinalIgnoreCase)) return entry;
            }
            return Accents[0];
        }

        static bool ResolveLightTheme() {
            if (string.Equals(appSettings.Theme, "light", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(appSettings.Theme, "dark", StringComparison.OrdinalIgnoreCase)) return false;

            // "system": follow the Windows personalization setting.
            try {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")) {
                    if (key != null) {
                        object raw = key.GetValue("AppsUseLightTheme");
                        if (raw != null) return Convert.ToInt32(raw, CultureInfo.InvariantCulture) == 1;
                    }
                }
            } catch { }
            return false;
        }

        static string PaletteHex(string key, bool light) {
            foreach (string[] row in PaletteKeys) {
                if (row[0] == key) return light ? row[2] : row[1];
            }
            return light ? "#FFFFFF" : "#202020";
        }

        // Rebuilds every themed brush in Window.Resources. Because the markup
        // resolves colours with DynamicResource, replacing the entry here is
        // enough to repaint the whole window.
        static void ApplyTheme() {
            if (mainWindow == null) return;

            bool light = ResolveLightTheme();
            string[] accent = CurrentAccent();

            var entries = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string[] row in PaletteKeys) entries[row[0]] = PaletteHex(row[0], light);

            entries["BrushAccent"] = accent[1];
            entries["BrushAccentHover"] = accent[2];
            entries["BrushAccentText"] = accent[3];
            // The progress brushes intentionally follow the accent so the bar
            // and the primary button never disagree.
            entries["BrushProgressMint"] = accent[1];
            entries["BrushProgressSky"] = accent[1];

            foreach (KeyValuePair<string, string> pair in entries) {
                mainWindow.Resources[pair.Key] = HexBrush(pair.Value);
            }

            ApplyWindowChrome(light);
            ApplySettingsToUi();
            UpdateFooter();
        }

        // The title bar is drawn by DWM, so the dark/light flag has to be set
        // on the window handle as well or the caption stays dark on a light
        // theme.
        static void ApplyWindowChrome(bool light) {
            try {
                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(mainWindow).EnsureHandle();
                int useDark = light ? 0 : 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
            } catch { }
        }

        static SolidColorBrush HexBrush(string hex) {
            try {
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            } catch {
                return new SolidColorBrush(Colors.Gray);
            }
        }

        // Looks a themed brush up so code-built cards follow the theme too.
        static Brush ThemeBrush(string key) {
            if (mainWindow != null) {
                object res = mainWindow.TryFindResource(key);
                var brush = res as Brush;
                if (brush != null) return brush;
            }
            return HexBrush(PaletteHex(key, ResolveLightTheme()));
        }

        static Brush CardBgBrush() { return ThemeBrush("BrushCard"); }
        static Brush CardHoverBrush() { return ThemeBrush("BrushButtonHover"); }
        static Brush CardBorderBrush() { return ThemeBrush("BrushCardBorder"); }
        static Brush CardHoverBorderBrush() { return ThemeBrush("BrushButtonBorderHover"); }

        // ---- settings store -------------------------------------------------

        static string SettingsDirectory() {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmniClean");
        }

        static string SettingsPath() {
            return Path.Combine(SettingsDirectory(), "settings.json");
        }

        static void LoadSettings() {
            try {
                string path = SettingsPath();
                if (!File.Exists(path)) return;
                var root = ParseJsonObject(File.ReadAllText(path, Encoding.UTF8));
                appSettings.Theme = GetStringOr(root, "theme", appSettings.Theme);
                appSettings.Accent = GetStringOr(root, "accent", appSettings.Accent);
                appSettings.DefaultDryRun = GetBoolOr(root, "defaultDryRun", appSettings.DefaultDryRun);
                appSettings.HistoryRetentionDays = GetIntOr(root, "historyRetentionDays", appSettings.HistoryRetentionDays);
                appSettings.RestorePointBeforeClean = GetBoolOr(root, "restorePointBeforeClean", appSettings.RestorePointBeforeClean);
                appSettings.StartupPage = GetIntOr(root, "startupPage", appSettings.StartupPage);
            } catch {
                // A corrupt settings file must never stop the app from
                // starting - fall back to the defaults.
                appSettings = new AppSettings();
            }
        }

        static void SaveSettings() {
            try {
                Directory.CreateDirectory(SettingsDirectory());
                var sb = new StringBuilder();
                sb.Append("{\r\n");
                sb.Append("  \"theme\": ").Append(JsonString(appSettings.Theme)).Append(",\r\n");
                sb.Append("  \"accent\": ").Append(JsonString(appSettings.Accent)).Append(",\r\n");
                sb.Append("  \"defaultDryRun\": ").Append(appSettings.DefaultDryRun ? "true" : "false").Append(",\r\n");
                sb.Append("  \"historyRetentionDays\": ").Append(appSettings.HistoryRetentionDays).Append(",\r\n");
                sb.Append("  \"restorePointBeforeClean\": ").Append(appSettings.RestorePointBeforeClean ? "true" : "false").Append(",\r\n");
                sb.Append("  \"startupPage\": ").Append(appSettings.StartupPage).Append("\r\n");
                sb.Append("}\r\n");
                File.WriteAllText(SettingsPath(), sb.ToString(), Encoding.UTF8);
            } catch { }
        }

        static string JsonString(string value) {
            if (value == null) return "\"\"";
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        static string GetStringOr(Dictionary<string, object> obj, string key, string fallback) {
            object raw;
            if (obj != null && obj.TryGetValue(key, out raw) && raw != null) {
                string text = raw.ToString();
                if (text.Length > 0) return text;
            }
            return fallback;
        }

        static bool GetBoolOr(Dictionary<string, object> obj, string key, bool fallback) {
            object raw;
            if (obj != null && obj.TryGetValue(key, out raw) && raw != null) {
                if (raw is bool) return (bool)raw;
                bool parsed;
                if (bool.TryParse(raw.ToString(), out parsed)) return parsed;
            }
            return fallback;
        }

        static int GetIntOr(Dictionary<string, object> obj, string key, int fallback) {
            object raw;
            if (obj != null && obj.TryGetValue(key, out raw) && raw != null) {
                if (raw is double) return (int)(double)raw;
                int parsed;
                if (int.TryParse(raw.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) return parsed;
            }
            return fallback;
        }

        // ---- settings UI ----------------------------------------------------

        static ComboBox cmbTheme;
        static ComboBox cmbAccent;
        static CheckBox chkDefaultDryRun;
        static CheckBox chkRestorePoint;
        static TextBox txtRetentionDays;
        static TextBlock txtSettingsStatus;

        static readonly string[] ThemeNames = { "Dark", "Light", "System" };
        static readonly string[] ThemeIds = { "dark", "light", "system" };
        static readonly string[] AccentNames = { "Sky", "Mint", "Violet", "Amber", "Rose" };

        static void InitSettingsUi() {
            cmbTheme = mainWindow.FindName("cmbTheme") as ComboBox;
            cmbAccent = mainWindow.FindName("cmbAccent") as ComboBox;
            chkDefaultDryRun = mainWindow.FindName("chkDefaultDryRun") as CheckBox;
            chkRestorePoint = mainWindow.FindName("chkRestorePoint") as CheckBox;
            txtRetentionDays = mainWindow.FindName("txtRetentionDays") as TextBox;
            txtSettingsStatus = mainWindow.FindName("txtSettingsStatus") as TextBlock;

            if (cmbTheme != null) {
                cmbTheme.Items.Clear();
                foreach (string name in ThemeNames) cmbTheme.Items.Add(name);
                cmbTheme.SelectionChanged += delegate(object s, SelectionChangedEventArgs e) {
                    int index = cmbTheme.SelectedIndex;
                    if (index < 0 || index >= ThemeIds.Length) return;
                    appSettings.Theme = ThemeIds[index];
                    ApplyTheme();
                    SaveSettings();
                };
            }

            if (cmbAccent != null) {
                cmbAccent.Items.Clear();
                foreach (string name in AccentNames) cmbAccent.Items.Add(name);
                cmbAccent.SelectionChanged += delegate(object s, SelectionChangedEventArgs e) {
                    int index = cmbAccent.SelectedIndex;
                    if (index < 0 || index >= Accents.Length) return;
                    appSettings.Accent = Accents[index][0];
                    ApplyTheme();
                    SaveSettings();
                };
            }

            if (chkDefaultDryRun != null) {
                chkDefaultDryRun.Checked += delegate(object s, RoutedEventArgs e) { appSettings.DefaultDryRun = true; SaveSettings(); };
                chkDefaultDryRun.Unchecked += delegate(object s, RoutedEventArgs e) { appSettings.DefaultDryRun = false; SaveSettings(); };
            }

            if (chkRestorePoint != null) {
                chkRestorePoint.Checked += delegate(object s, RoutedEventArgs e) { appSettings.RestorePointBeforeClean = true; SaveSettings(); };
                chkRestorePoint.Unchecked += delegate(object s, RoutedEventArgs e) { appSettings.RestorePointBeforeClean = false; SaveSettings(); };
            }

            if (txtRetentionDays != null) {
                txtRetentionDays.LostFocus += delegate(object s, RoutedEventArgs e) {
                    int days;
                    if (int.TryParse(txtRetentionDays.Text, out days) && days >= 1 && days <= 3650) {
                        appSettings.HistoryRetentionDays = days;
                        SaveSettings();
                        PruneHistory();
                    } else if (txtSettingsStatus != null) {
                        txtSettingsStatus.Text = "Retention must be between 1 and 3650 days.";
                    }
                };
            }

            ApplySettingsToUi();
        }

        static void ApplySettingsToUi() {
            if (cmbTheme != null) {
                int index = Array.IndexOf(ThemeIds, appSettings.Theme);
                cmbTheme.SelectedIndex = index < 0 ? 0 : index;
            }
            if (cmbAccent != null) {
                int index = 0;
                for (int i = 0; i < Accents.Length; i++) {
                    if (string.Equals(Accents[i][0], appSettings.Accent, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
                }
                cmbAccent.SelectedIndex = index;
            }
            if (chkDefaultDryRun != null) chkDefaultDryRun.IsChecked = appSettings.DefaultDryRun;
            if (chkRestorePoint != null) chkRestorePoint.IsChecked = appSettings.RestorePointBeforeClean;
            if (txtRetentionDays != null && !txtRetentionDays.IsKeyboardFocusWithin) {
                txtRetentionDays.Text = appSettings.HistoryRetentionDays.ToString(CultureInfo.InvariantCulture);
            }
            if (txtSettingsStatus != null && txtSettingsStatus.Text.Length == 0) {
                txtSettingsStatus.Text = "Settings are saved to " + SettingsPath();
            }
            if (chkDryRun != null && !isCleaning && !isScanning) chkDryRun.IsChecked = appSettings.DefaultDryRun;
        }
    }
}
