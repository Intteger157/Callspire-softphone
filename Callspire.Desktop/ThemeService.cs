using System;
using Microsoft.Win32;
using System.Windows;
using Softphone.AppHost;

namespace Softphone
{
    public static class ThemeService
    {
        private static readonly object _lock = new object();
        private static bool _initialized;
        private static bool _systemEventHooked;

        private const string DarkThemeUri = "Themes/DarkTheme.xaml";
        private const string LightThemeUri = "Themes/LightTheme.xaml";

        public static void Initialize()
        {
            lock (_lock)
            {
                if (_initialized) return;
                _initialized = true;
            }

            try { ApplyFromSettings(); } catch { }

            ThemePreferences.ConfiguredModeChanged += mode => { try { ApplyTheme(mode, AppDataHelper.LoadSettingsOrNew()); } catch { } };

            try
            {
                if (!_systemEventHooked)
                {
                    SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
                    _systemEventHooked = true;
                }
            }
            catch { }
        }

        private static void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            try
            {
                var settings = AppDataHelper.LoadSettingsOrNew();
                if (ParseMode(settings.ThemeMode) == ThemeMode.System)
                    ApplyTheme(ThemeMode.System, settings);
            }
            catch { }
        }

        public static void ApplyFromSettings()
        {
            var settings = AppDataHelper.LoadSettingsOrNew();
            ApplyTheme(ParseMode(settings.ThemeMode), settings);
        }

        public static ThemeMode GetEffectiveModeFromSettings()
        {
            var configured = ThemePreferences.GetConfiguredMode();
            return configured == ThemeMode.System ? GetSystemEffectiveMode() : configured;
        }

        public static ThemeMode ParseMode(string? raw) => ThemePreferences.ParseMode(raw);

        private static void ApplyTheme(ThemeMode mode, AppSettings settings)
        {
            var effective = mode == ThemeMode.System ? GetSystemEffectiveMode() : mode;
            var baseColor = ThemePalette.Resolve(ThemePalette.BaseColors, settings.ThemeBaseColor);
            var accent = ThemePalette.Resolve(ThemePalette.AccentColors, settings.ThemeAccentColor);
            ApplyWpfTheme(effective, baseColor, accent);
        }

        private static void ApplyWpfTheme(ThemeMode effective, ThemeColorPreset baseColor, ThemeColorPreset accent)
        {
            if (Application.Current == null) return;

            if (!Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.BeginInvoke(new Action(() => ApplyWpfTheme(effective, baseColor, accent)));
                return;
            }

            var desiredUri = effective == ThemeMode.Light ? LightThemeUri : DarkThemeUri;

            try
            {
                var merged = Application.Current.Resources.MergedDictionaries;
                if (merged == null) return;

                int idx = -1;
                for (int i = 0; i < merged.Count; i++)
                {
                    var src = merged[i].Source?.ToString() ?? "";
                    if (src.EndsWith(DarkThemeUri, StringComparison.OrdinalIgnoreCase) ||
                        src.EndsWith(LightThemeUri, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }

                var rd = new ResourceDictionary { Source = new Uri("/Callspire;component/" + desiredUri, UriKind.Relative) };
                ThemePalette.ApplyBase(rd, effective, baseColor);
                ThemePalette.ApplyAccent(rd, effective, baseColor, accent);
                if (idx >= 0) merged[idx] = rd;
                else merged.Add(rd);
                NativeWindowAppearanceManager.ApplyWin11Overrides(effective, baseColor);

                foreach (Window window in Application.Current.Windows)
                {
                    try { window.InvalidateVisual(); window.UpdateLayout(); } catch { }
                }

                NativeWindowAppearanceManager.OnThemeApplied(effective);
            }
            catch { }
        }

        private static ThemeMode GetSystemEffectiveMode()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                object? v = key?.GetValue("AppsUseLightTheme");
                if (v is int i) return i == 1 ? ThemeMode.Light : ThemeMode.Dark;
                if (v is byte b) return b == 1 ? ThemeMode.Light : ThemeMode.Dark;
            }
            catch { }
            return ThemeMode.Dark;
        }
    }
}
