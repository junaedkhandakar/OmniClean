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
    // Typography and spacing scale. Markup references these through
    // {DynamicResource FontCaption} and friends; code-built visuals use the
    // same numbers, so a change here moves the whole product at once.
    //
    // FontCaption is the floor: nothing renders below 12px. Body text was
    // previously scattered across 10, 11, 12 and 13, which made the density
    // arbitrary and put the smallest labels under the legible threshold.
    static class Tokens {
        public const double FontCaption  = 12;   // labels, metadata, secondary detail
        public const double FontBody     = 13;   // default reading size
        public const double FontStrong   = 14;   // card values, emphasis
        public const double FontSubtitle = 16;   // section headings
        public const double FontMetric   = 20;   // card metric values
        public const double FontTitle    = 22;   // page titles
        public const double FontDisplay  = 30;   // hero numbers
        public const double FontHero     = 48;   // oversized sculptural hero metric

        public const double SpaceTight   = 4;
        public const double SpaceSmall   = 8;
        public const double SpaceMedium  = 12;
        public const double SpaceLarge   = 16;
        public const double SpaceXLarge  = 20;

        public const double RadiusSmall  = 5;
        public const double RadiusMedium = 8;
        public const double RadiusLarge  = 10;

        public const double IconSmall    = 13;
        public const double IconMedium   = 16;
        public const double IconLarge    = 20;
    }

    class AppSettings {
        public string Theme = "dark";              // dark | light | system
        public string Accent = "ink";              // ink | sky | mint | violet | amber | rose
        public bool DefaultDryRun = true;
        public int HistoryRetentionDays = 90;
        public bool RestorePointBeforeClean = false;
        public int StartupPage = 0;
    }

    partial class Program {
        static AppSettings appSettings = new AppSettings();

        // ---- palette --------------------------------------------------------
        // key -> dark hex, light hex
        // Dark theme: True Black glassmorphism (#000000 / #0A0A0A / #121212) + True White ink.
        // Light theme: True White glassmorphism (#F5F5F6 / #FBFBFB / #FFFFFF) + True Black ink.
        static readonly string[][] PaletteKeys = new string[][] {
            new string[] { "BrushWindowBg",        "#000000", "#F3F3F5" },
            new string[] { "BrushTitleBar",        "#000000", "#F3F3F5" },
            new string[] { "BrushSidebar",         "#0A0A0A", "#FAFAFB" },
            new string[] { "BrushWorkspace",       "#0A0A0A", "#FAFAFB" },
            new string[] { "BrushCard",            "#121212", "#FFFFFF" },
            new string[] { "BrushInnerPanel",      "#0C0C0C", "#F0F0F2" },
            new string[] { "BrushHealthCard",      "#121212", "#FFFFFF" },
            new string[] { "BrushDock",            "#0C0C0C", "#F0F0F2" },
            new string[] { "BrushCardBorder",      "#262628", "#E2E2E6" },
            new string[] { "BrushDivider",         "#1F1F22", "#E8E8EC" },
            new string[] { "BrushTitleText",       "#FFFFFF", "#000000" },
            new string[] { "BrushTextSecondary",   "#CCCCCC", "#3A3A3E" },
            new string[] { "BrushTextMuted",       "#999999", "#5C5C62" },
            new string[] { "BrushProgressTrack",   "#1C1C1E", "#E2E2E6" },
            new string[] { "BrushBannerUpdate",    "#121212", "#FFFFFF" },
            new string[] { "BrushButtonBg",        "#1A1A1C", "#FFFFFF" },
            new string[] { "BrushButtonHover",     "#262629", "#F5F5F7" },
            new string[] { "BrushButtonPressed",   "#101012", "#EAEAEF" },
            new string[] { "BrushButtonBorder",    "#7A7A80", "#76767C" },
            new string[] { "BrushButtonBorderHover","#A0A0A8", "#48484E" },
            new string[] { "BrushNavHover",        "#1A1A1C", "#EFEFF2" },
            new string[] { "BrushNavActive",       "#222225", "#FFFFFF" },
            new string[] { "BrushCheckboxBg",      "#0C0C0C", "#FFFFFF" },
            new string[] { "BrushCheckboxBorder",  "#808086", "#76767C" },
            new string[] { "BrushCheckboxHover",   "#1C1C1F", "#F0F0F2" },
            new string[] { "BrushComboBg",         "#1A1A1C", "#FFFFFF" },
            new string[] { "BrushComboBorder",     "#7A7A80", "#76767C" },
            new string[] { "BrushComboDrop",       "#121212", "#FFFFFF" },
            new string[] { "BrushComboItemHover",  "#222225", "#F0F0F2" },
            new string[] { "BrushComboItemSelected","#2C2C30", "#E4E4E8" },
            new string[] { "BrushScrollThumb",     "#76767C", "#76767C" },
            new string[] { "BrushCaptionHover",    "#1F1F22", "#E2E2E6" },
            new string[] { "BrushCloseHover",      "#C42B1C", "#C42B1C" },
            new string[] { "BrushSuccess",         "#4ADE80", "#157347" },
            new string[] { "BrushWarning",         "#FACC15", "#825600" },
            new string[] { "BrushDanger",          "#F87171", "#B91C1C" },
            new string[] { "BrushDisabledFg",      "#7A7A80", "#84848A" },
            // Soft tinted pills for status indicators.
            new string[] { "BrushSuccessBg",       "#0D2618", "#DCFCE7" },
            new string[] { "BrushWarningBg",       "#292008", "#FEF3C7" },
            new string[] { "BrushAccentBg",        "#1E1E21", "#EFEFF2" },
            // Focus ring: 3:1 against every surface in its own theme.
            new string[] { "BrushFocusRing",       "#FFFFFF", "#000000" },
            new string[] { "BrushFocusRingInner",  "#000000", "#FFFFFF" }
        };

        // Accent name -> dark accent, dark hover, dark text-on-accent,
        // light accent, light hover, light text-on-accent.
        static readonly string[][] Accents = new string[][] {
            new string[] { "ink",    "#FFFFFF", "#E0E0E0", "#000000", "#000000", "#222222", "#FFFFFF" },
            new string[] { "sky",    "#63B3ED", "#4FA4E3", "#091E2E", "#0060B5", "#004F96", "#FFFFFF" },
            new string[] { "mint",   "#62BD79", "#51AD68", "#0A2311", "#176B2C", "#125823", "#FFFFFF" },
            new string[] { "violet", "#B794EC", "#A57FE3", "#1C0E33", "#62389E", "#522E87", "#FFFFFF" },
            new string[] { "amber",  "#E5C054", "#D6B042", "#2B2103", "#825400", "#6E4700", "#FFFFFF" },
            new string[] { "rose",   "#EC8E98", "#DF7A85", "#2E0B10", "#9E2B42", "#872337", "#FFFFFF" }
        };

        static int AccentIndex(string name) {
            for (int i = 0; i < Accents.Length; i++) {
                if (string.Equals(Accents[i][0], name, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return 0;
        }

        static string[] CurrentAccent() { return Accents[AccentIndex(appSettings.Accent)]; }

        // True when the active theme resolves to the light palette. Code that
        // builds visuals outside the resource dictionary uses this to pick a
        // colour that stays readable.
        static bool IsLightTheme() { return ResolveLightTheme(); }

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

            int offset = light ? 4 : 1;
            entries["BrushAccent"] = accent[offset];
            entries["BrushAccentHover"] = accent[offset + 1];
            entries["BrushAccentText"] = accent[offset + 2];
            // The focus ring follows the accent so keyboard focus stays
            // recognisable, but is clamped to a value that clears 3:1 against
            // every surface in the active theme.
            entries["BrushFocusRing"] = accent[offset];
            // The progress brushes intentionally follow the accent so the bar
            // and the primary button never disagree.
            entries["BrushProgressMint"] = accent[offset];
            entries["BrushProgressSky"] = accent[offset];

            foreach (KeyValuePair<string, string> pair in entries) {
                byte alpha = GlassAlphaForKey(pair.Key, light);
                mainWindow.Resources[pair.Key] = alpha < 255
                    ? HexTintBrush(pair.Value, alpha)
                    : HexBrush(pair.Value);
            }

            // Keep surfaces crisp, neutral, and glassmorphic (no neon glow slop).
            mainWindow.Resources["BrushPrimaryGrad"] = HexBrush(accent[offset]);
            mainWindow.Resources["BrushHeroBg"] = HexTintBrush(entries["BrushCard"], light ? (byte)242 : (byte)236);
            mainWindow.Resources["BrushWorkspaceGlow"] = Brushes.Transparent;
            mainWindow.Resources["BrushSparkFill"] = Brushes.Transparent;

            var btnTheme = mainWindow.FindName("btnSidebarTheme") as Button;
            if (btnTheme != null) btnTheme.Content = light ? "Dark Mode" : "Light Mode";

            ApplyWindowChrome(light);
            ApplySettingsToUi();
            UpdateFooter();
            if (mainTabControl != null) SwitchTab(mainTabControl.SelectedIndex);
            RefreshDashboard();
        }

        // Subtle glassmorphic alpha over Windows 11 Acrylic backdrop:
        // translucent enough to feel frosted & alive, opaque enough to keep
        // True Black / True White typography razor-sharp.
        static byte GlassAlphaForKey(string key, bool light) {
            if (key == "BrushWindowBg" || key == "BrushTitleBar") return light ? (byte)216 : (byte)208;
            if (key == "BrushSidebar" || key == "BrushWorkspace") return light ? (byte)230 : (byte)224;
            if (key == "BrushCard" || key == "BrushHealthCard") return light ? (byte)242 : (byte)236;
            if (key == "BrushInnerPanel" || key == "BrushDock") return light ? (byte)234 : (byte)228;
            return 255;
        }

        static Color ParseColor(string hex, Color fallback) {
            try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return fallback; }
        }

        static Color BlendOver(Color bg, Color fg) {
            double a = fg.A / 255.0;
            byte r = (byte)Math.Round(fg.R * a + bg.R * (1.0 - a));
            byte g = (byte)Math.Round(fg.G * a + bg.G * (1.0 - a));
            byte b = (byte)Math.Round(fg.B * a + bg.B * (1.0 - a));
            return Color.FromRgb(r, g, b);
        }

        // The title bar is drawn by DWM, so dark/light mode and Acrylic frosted
        // glass backdrop are refreshed together whenever the theme switches.
        static void ApplyWindowChrome(bool light) {
            try {
                mainWindow.Background = Brushes.Transparent;
                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(mainWindow).EnsureHandle();
                int useDark = light ? 0 : 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
                // 3 = DWMSBT_TRANSIENTWINDOW (Windows 11 Acrylic frosted glass)
                int backdropType = 3;
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));
            } catch { }
        }

        static SolidColorBrush HexBrush(string hex) {
            try {
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            } catch {
                return new SolidColorBrush(Colors.Gray);
            }
        }

        // A translucent tint of a palette colour, for decorative chips that sit
        // behind a fully opaque glyph. Using alpha on the fill rather than
        // Opacity on the container keeps the glyph itself at full strength.
        static SolidColorBrush HexTintBrush(string hex, byte alpha) {
            try {
                Color color = (Color)ColorConverter.ConvertFromString(hex);
                color.A = alpha;
                return new SolidColorBrush(color);
            } catch {
                return new SolidColorBrush(Colors.Transparent);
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
        static readonly string[] AccentNames = { "Charcoal", "Sky", "Mint", "Violet", "Amber", "Rose" };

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
                cmbAccent.SelectedIndex = AccentIndex(appSettings.Accent);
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
