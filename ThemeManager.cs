using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32; // Registry (AppsUseLightTheme) + SystemEvents (live OS theme follow)

namespace WinImageDriverIntegrator
{
    // Effective appearance that actually gets painted.
    public enum AppTheme { Light, Dark }

    // The user's *intent*, persisted across launches. "System" defers to Windows.
    public enum ThemeMode { Light, Dark, System }

    // Runtime light/dark theming without restarting or rebuilding the visual tree.
    //
    // The themeable palette brushes are referenced via {DynamicResource key} throughout the
    // app. Switching themes overrides each key in the top-level Application.Resources (which
    // shadows the default in the merged Theme.xaml); every DynamicResource consumer re-resolves
    // and re-renders at once. This avoids the frozen / shared-instance pitfalls of mutating
    // brushes in place.
    //
    // Only content-area brushes are themed. The navy title bar, the rail, the caption
    // buttons and the Log console are deliberate "chrome" and stay dark in both modes.
    //
    // v1.1 adds a third mode, System, which resolves the effective theme from the Windows
    // personalization setting (AppsUseLightTheme) and live-follows it: if the user flips
    // Windows light/dark while the app is open, SystemEvents.UserPreferenceChanged re-applies.
    public static class ThemeManager
    {
        // Effective appearance currently painted.
        public static AppTheme Current { get; private set; } = AppTheme.Light;

        // User intent (what the toggle cycles through and what we persist).
        public static ThemeMode Mode { get; private set; } = ThemeMode.Light;

        // Light = the exact values authored in Theme.xaml, so applying Light is a no-op.
        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            ["ContentBgBrush"]   = "#F7F9FD",
            ["CardBrush"]        = "#FFFFFF",
            ["InkBrush"]         = "#1B2430",
            ["MutedBrush"]       = "#6A7686",
            ["LineBrush"]        = "#E6EBF3",
            ["PanelSoftBrush"]   = "#F1F5FB",
            ["PanelBorderBrush"] = "#E0E7F3",
            ["GhostBgBrush"]     = "#EEF3FC",
            ["GhostBorderBrush"] = "#D8E4FB",
            ["GhostHoverBrush"]  = "#E2ECFC",
            ["InputBgBrush"]     = "#FFFFFF",
            ["InputBorderBrush"] = "#D4DCEA",
            ["SegSelBrush"]      = "#FFFFFF",
            ["GreenSoftBrush"]   = "#E7F6EC",
            ["GreenBrush"]       = "#16A34A",
            ["ScrollThumbBrush"] = "#C2CBDA",
        };

        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            ["ContentBgBrush"]   = "#0F1829", // deep slate, distinct from the navy rail
            ["CardBrush"]        = "#18233A", // card surface, raised above the background
            ["InkBrush"]         = "#E7EEF8", // primary text (near-white)
            ["MutedBrush"]       = "#93A1B5", // secondary text
            ["LineBrush"]        = "#28344C", // card / divider borders
            ["PanelSoftBrush"]   = "#141E30", // recessed info panels inside cards
            ["PanelBorderBrush"] = "#2A3650",
            ["GhostBgBrush"]     = "#1B2942", // secondary buttons
            ["GhostBorderBrush"] = "#2C3E5E",
            ["GhostHoverBrush"]  = "#22324F",
            ["InputBgBrush"]     = "#0F1A2E", // text fields (recessed)
            ["InputBorderBrush"] = "#303E58",
            ["SegSelBrush"]      = "#24314C", // selected segment pill
            ["GreenSoftBrush"]   = "#12301F", // success badge background
            ["GreenBrush"]       = "#34D17A", // success text (brighter for dark legibility)
            ["ScrollThumbBrush"] = "#3A4763", // scrollbar thumb
        };

        // ---- low-level: paint an effective appearance (unchanged from v1.0) ----
        public static void Apply(AppTheme theme)
        {
            Current = theme;
            var map = theme == AppTheme.Dark ? Dark : Light;
            var res = Application.Current != null ? Application.Current.Resources : null;
            if (res == null) return;

            // Override the entry at the top-level Application.Resources, which shadows the
            // default defined in the merged Theme.xaml. Every {DynamicResource key} consumer
            // re-resolves and re-renders immediately - no frozen/shared-instance pitfalls.
            foreach (var kv in map)
            {
                try
                {
                    var color = (Color)ColorConverter.ConvertFromString(kv.Value);
                    res[kv.Key] = new SolidColorBrush(color);
                }
                catch { /* bad hex - skip, never crash the UI */ }
            }
        }

        // ---- mode: set intent, resolve effective appearance, manage the OS-follow hook ----
        public static void ApplyMode(ThemeMode mode)
        {
            Mode = mode;
            AppTheme effective =
                mode == ThemeMode.System ? ResolveSystem()
              : mode == ThemeMode.Dark   ? AppTheme.Dark
                                         : AppTheme.Light;
            Apply(effective);
            EnsureSystemHook(mode == ThemeMode.System);
        }

        // Cycle order on the title-bar button: Light -> Dark -> System -> Light ...
        public static ThemeMode Cycle()
        {
            ThemeMode next =
                Mode == ThemeMode.Light ? ThemeMode.Dark
              : Mode == ThemeMode.Dark  ? ThemeMode.System
                                        : ThemeMode.Light;
            ApplyMode(next);
            SavePref(next);
            return next;
        }

        // ---- read the Windows app theme: AppsUseLightTheme (0 = dark, 1/absent = light) ----
        private static AppTheme ResolveSystem()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AppsUseLightTheme");
                        if (v is int i) return i == 0 ? AppTheme.Dark : AppTheme.Light;
                    }
                }
            }
            catch { /* registry unreadable - fall back to Light */ }
            return AppTheme.Light;
        }

        // ---- live follow: re-apply when Windows flips, but only while Mode == System ----
        private static bool _hooked;

        private static void EnsureSystemHook(bool on)
        {
            if (on && !_hooked)
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                _hooked = true;
            }
            else if (!on && _hooked)
            {
                SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
                _hooked = false;
            }
        }

        private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (Mode != ThemeMode.System) return;
            // The light/dark flip surfaces under General (and sometimes Color/Window).
            if (e.Category != UserPreferenceCategory.General &&
                e.Category != UserPreferenceCategory.Color &&
                e.Category != UserPreferenceCategory.Window) return;

            var app = Application.Current;
            if (app == null) return;
            // SystemEvents fires off the UI thread; touch resources on the dispatcher.
            app.Dispatcher.BeginInvoke(new Action(() => Apply(ResolveSystem())));
        }

        // ---- preference persistence (%LocalAppData%\WinImageBuilder\theme.txt) ----
        private static string PrefPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WinImageBuilder", "theme.txt");
            }
        }

        // Backward compatible: a v1.0 file holding "Dark"/"Light" still loads correctly.
        public static ThemeMode LoadPref()
        {
            try
            {
                if (File.Exists(PrefPath))
                {
                    string s = File.ReadAllText(PrefPath).Trim();
                    if (s.Equals("System", StringComparison.OrdinalIgnoreCase)) return ThemeMode.System;
                    if (s.Equals("Dark", StringComparison.OrdinalIgnoreCase))   return ThemeMode.Dark;
                    if (s.Equals("Light", StringComparison.OrdinalIgnoreCase))  return ThemeMode.Light;
                }
            }
            catch { /* ignore - default Light */ }
            return ThemeMode.Light;
        }

        public static void SavePref(ThemeMode m)
        {
            try
            {
                string dir = Path.GetDirectoryName(PrefPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(PrefPath,
                    m == ThemeMode.System ? "System" : m == ThemeMode.Dark ? "Dark" : "Light");
            }
            catch { /* non-fatal */ }
        }

        public static void LoadAndApply() { ApplyMode(LoadPref()); }
    }
}
