// OmniClean.Icons.cs - vector icon set for the native edition.
//
// Every icon is a geometry string drawn into a 16x16 box and stroked with a
// theme brush, so an icon recolours with the theme and stays sharp at any DPI.
// Glyph fonts (Segoe Fluent Icons, emoji) cannot do either: they render at a
// fixed colour and blur when the window scales.
//
// Usage:
//     Path icon = Icons.Create("dashboard", ThemeBrush("BrushTextSecondary"));
//     icon.SetResourceReference(Path.StrokeProperty, "BrushTextSecondary");
//
// Icons.Create returns a Path sized in device-independent units; Icons.Geometry
// returns the raw geometry for callers that need to place it themselves.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OmniClean {
    static class Icons {
        // 16x16 design box. Every geometry below is authored in this space so
        // the stroke weight is consistent across the set.
        public const double Box = 16.0;

        // name -> path markup in the 16x16 box.
        static readonly Dictionary<string, string> Shapes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            // Navigation
            { "dashboard",   "M 2 2 H 7 V 7 H 2 Z M 9 2 H 14 V 7 H 9 Z M 2 9 H 7 V 14 H 2 Z M 9 9 H 14 V 14 H 9 Z" },
            { "cleaner",     "M 11.5 1.5 L 14.5 4.5 L 12 7 L 9 4 Z M 8.3 5.2 L 10.8 7.7 L 4.5 14 H 2 V 11.5 Z M 2.5 12.5 H 4.2" },
            { "largefiles",  "M 2 4.5 L 8 1.5 L 14 4.5 V 11.5 L 8 14.5 L 2 11.5 Z M 2 4.5 L 8 7.5 L 14 4.5 M 8 7.5 V 14.5" },
            { "duplicates",  "M 5 2 H 13 V 10 H 5 Z M 3 6 V 14 H 11" },
            { "startup",     "M 8 1.5 C 11.6 1.5 14.5 4.4 14.5 8 C 14.5 11.6 11.6 14.5 8 14.5 C 4.4 14.5 1.5 11.6 1.5 8 C 1.5 6.6 1.9 5.3 2.7 4.3 M 8 4.5 V 8 L 10.6 9.6" },
            { "debloat",     "M 8 1.5 L 13.5 4.2 V 8.2 C 13.5 11.2 11.1 13.6 8 14.5 C 4.9 13.6 2.5 11.2 2.5 8.2 V 4.2 Z M 5.8 8 L 7.4 9.6 L 10.4 6.4" },
            { "settings",    "M 8 5.6 A 2.4 2.4 0 1 0 8 10.4 A 2.4 2.4 0 1 0 8 5.6 Z M 8 1.8 V 3.4 M 8 12.6 V 14.2 M 2.9 4.5 L 4.3 5.3 M 11.7 10.7 L 13.1 11.5 M 2.9 11.5 L 4.3 10.7 M 11.7 5.3 L 13.1 4.5" },
            { "uninstall",   "M 2.5 4 H 13.5 M 6 4 V 2.5 H 10 V 4 M 4 4 V 13.5 H 12 V 4 M 6.6 6.8 V 11.4 M 9.4 6.8 V 11.4" },
            { "history",     "M 2.5 8 A 5.5 5.5 0 1 0 4.1 4.1 M 2.2 2.6 V 5.2 H 4.8 M 8 5 V 8.2 L 10.4 9.6" },
            { "restore",     "M 3 8 A 5 5 0 1 0 4.5 4.4 M 2.6 2.8 V 5.4 H 5.2 M 8 5.2 V 8 L 10.3 9.4" },

            // Status and actions
            { "check",       "M 3 8.4 L 6.4 11.8 L 13 4.6" },
            { "close",       "M 3.6 3.6 L 12.4 12.4 M 12.4 3.6 L 3.6 12.4" },
            { "minus",       "M 3.5 8 H 12.5" },
            { "dot",         "M 8 5 A 3 3 0 1 0 8 11 A 3 3 0 1 0 8 5 Z" },
            { "ring",        "M 8 5 A 3 3 0 1 0 8 11 A 3 3 0 1 0 8 5 Z" },
            { "warning",     "M 8 2 L 14.5 13.5 H 1.5 Z M 8 6.4 V 9.6 M 8 11.4 V 11.6" },
            { "info",        "M 8 1.8 A 6.2 6.2 0 1 0 8 14.2 A 6.2 6.2 0 1 0 8 1.8 Z M 8 7.2 V 11.4 M 8 4.6 V 4.8" },
            { "search",      "M 7.2 2.2 A 5 5 0 1 0 7.2 12.2 A 5 5 0 1 0 7.2 2.2 Z M 10.9 10.9 L 14 14" },
            { "refresh",     "M 13.2 8 A 5.2 5.2 0 1 1 11.6 4.2 M 12.2 1.8 V 4.6 H 9.4" },
            { "download",    "M 8 2 V 10.4 M 4.6 7.4 L 8 10.8 L 11.4 7.4 M 2.5 13.5 H 13.5" },
            { "shield",      "M 8 1.8 L 13.4 4 V 8.2 C 13.4 11.1 11 13.5 8 14.2 C 5 13.5 2.6 11.1 2.6 8.2 V 4 Z" },
            { "folder",      "M 1.8 3.6 H 6.4 L 7.8 5.2 H 14.2 V 12.6 H 1.8 Z" },
            { "file",        "M 3.6 1.8 H 9.6 L 12.4 4.6 V 14.2 H 3.6 Z M 9.4 1.8 V 4.8 H 12.4" },
            { "drive",       "M 1.8 4.4 H 14.2 V 11.6 H 1.8 Z M 1.8 9.4 H 14.2 M 4.2 11.4 H 5.4 M 11 6.6 H 12.4" },
            { "chip",        "M 4.4 4.4 H 11.6 V 11.6 H 4.4 Z M 6.4 1.8 V 4.4 M 9.6 1.8 V 4.4 M 6.4 11.6 V 14.2 M 9.6 11.6 V 14.2 M 1.8 6.4 H 4.4 M 1.8 9.6 H 4.4 M 11.6 6.4 H 14.2 M 11.6 9.6 H 14.2" },
            { "globe",       "M 8 1.8 A 6.2 6.2 0 1 0 8 14.2 A 6.2 6.2 0 1 0 8 1.8 Z M 1.8 8 H 14.2 M 8 1.8 C 5.6 4 5.6 12 8 14.2 M 8 1.8 C 10.4 4 10.4 12 8 14.2" },
            { "media",       "M 2 3.6 H 14 V 12.4 H 2 Z M 6.6 5.8 L 10.6 8 L 6.6 10.2 Z" },
            { "apps",        "M 2 2 H 6.4 V 6.4 H 2 Z M 9.6 2 H 14 V 6.4 H 9.6 Z M 2 9.6 H 6.4 V 14 H 2 Z M 11.8 9.6 V 14 M 9.6 11.8 H 14" },

            // Window chrome
            { "minimize",    "M 3 8 H 13" },
            { "maximize",    "M 3 3 H 13 V 13 H 3 Z" },
            { "restorewin",  "M 5 5 H 13 V 13 H 5 Z M 3 11 V 3 H 11" },
            { "closewin",    "M 3.6 3.6 L 12.4 12.4 M 12.4 3.6 L 3.6 12.4" },
            { "broom",       "M 9.2 2.2 L 13.8 6.8 L 12 8.6 L 7.4 4 Z M 7.2 5.4 L 10.6 8.8 L 6.4 13 H 3 L 3 9.6 Z" },

            // Taxonomy groups
            { "system",      "M 2 3 H 14 V 10.4 H 2 Z M 5.6 13.6 H 10.4 M 8 10.4 V 13.6" },
            { "graphics",    "M 2 3.6 H 14 V 11.6 H 2 Z M 6 10.8 L 8 8.4 L 9.6 10 L 11.4 7.8 M 11.2 5.6 V 5.7" },
            { "browsers",    "M 8 1.8 A 6.2 6.2 0 1 0 8 14.2 A 6.2 6.2 0 1 0 8 1.8 Z M 1.8 8 H 14.2 M 8 1.8 C 5.6 4 5.6 12 8 14.2 M 8 1.8 C 10.4 4 10.4 12 8 14.2" },
            { "dev",         "M 5.6 4.6 L 2.2 8 L 5.6 11.4 M 10.4 4.6 L 13.8 8 L 10.4 11.4 M 9.2 3 L 6.8 13" }
        };

        public static bool Has(string name) {
            return !string.IsNullOrEmpty(name) && Shapes.ContainsKey(name);
        }

        public static IEnumerable<string> Names { get { return Shapes.Keys; } }

        // Raw geometry, for callers that place the shape themselves. Falls back
        // to the neutral "file" glyph so a missing name never blanks a row.
        public static string Geometry(string name) {
            string data;
            if (!string.IsNullOrEmpty(name) && Shapes.TryGetValue(name, out data)) return data;
            return Shapes["file"];
        }

        // A Path drawn in the 16x16 box and stroked with the given brush.
        public static Path Create(string name, Brush stroke) {
            var path = new Path();
            path.Data = ParseGeometry(Geometry(name));
            path.Stretch = Stretch.Uniform;
            path.Width = Box;
            path.Height = Box;
            path.StrokeThickness = 1.3;
            path.Stroke = stroke ?? Brushes.Gray;
            path.StrokeStartLineCap = PenLineCap.Round;
            path.StrokeEndLineCap = PenLineCap.Round;
            path.StrokeLineJoin = PenLineJoin.Round;
            path.Fill = null;
            path.SnapsToDevicePixels = true;
            path.VerticalAlignment = VerticalAlignment.Center;
            path.HorizontalAlignment = HorizontalAlignment.Center;
            return path;
        }

        // A Path that follows a theme brush, so it repaints on a theme switch
        // without any code subscribing to the change.
        public static Path CreateThemed(string name, Brush stroke, string brushKey) {
            Path path = Create(name, stroke);
            path.SetResourceReference(Shape.StrokeProperty, brushKey);
            return path;
        }

        // Icon plus label, the layout the navigation and card rows use.
        public static StackPanel CreateWithLabel(string name, string label, string brushKey, double iconSize) {
            var row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.VerticalAlignment = VerticalAlignment.Center;

            Path icon = CreateThemed(name, Brushes.Gray, brushKey);
            icon.Width = iconSize;
            icon.Height = iconSize;
            icon.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(icon);

            var text = new TextBlock();
            text.Text = label;
            text.VerticalAlignment = VerticalAlignment.Center;
            text.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            row.Children.Add(text);

            return row;
        }

        // Named ParseGeometry rather than Parse so it cannot collide with the
        // Geometry.Parse static method inside this class.
        static Geometry ParseGeometry(string data) {
            try {
                return System.Windows.Media.Geometry.Parse(data);
            } catch {
                // A malformed path must never take the window down; fall back
                // to a plain square so the row still occupies its slot.
                return System.Windows.Media.Geometry.Parse("M 3 3 H 13 V 13 H 3 Z");
            }
        }
    }
}
