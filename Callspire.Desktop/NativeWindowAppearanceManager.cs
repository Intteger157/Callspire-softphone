#if WINDOWS
using System;
using System.Windows;
using System.Windows.Controls;

namespace Softphone
{
    internal static class NativeWindowAppearanceManager
    {
        private const string Win11DarkOverridesUri = "Themes/Windows11Dark.xaml";
        private const string Win11LightOverridesUri = "Themes/Windows11Light.xaml";
        private const string Win11ControlsUri = "Themes/Windows11Controls.xaml";

        // Attached flag so we don't double-subscribe handlers.
        private static readonly DependencyProperty IsAttachedProperty =
            DependencyProperty.RegisterAttached(
                "IsAttached",
                typeof(bool),
                typeof(NativeWindowAppearanceManager),
                new PropertyMetadata(false));

        public static bool IsWindows11OrGreater()
        {
            // Windows 11 is 10.0.22000+
            return OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        }

        /// <summary>
        /// Attach native appearance behavior to any window.
        /// Safe to call multiple times.
        /// </summary>
        public static void Attach(Window window)
        {
            if (window == null) return;
            if ((bool)window.GetValue(IsAttachedProperty)) return;
            window.SetValue(IsAttachedProperty, true);

            // Prepare window properties BEFORE HWND creation.
            // (The HWND is usually created on first Show, which happens after ctor.)
            PrepareWindowForPlatform(window);

            WindowWorkAreaHelper.Attach(window, blockMaximize: window is MainWindow);

            // Apply DWM attributes once HWND exists.
            window.SourceInitialized += (_, __) =>
            {
                ApplyDwmIfNeeded(window, ThemeService.GetEffectiveModeFromSettings());
            };
        }

        /// <summary>
        /// Called from ThemeService when theme changes to keep Win11 DWM (mica + dark titlebar) in sync.
        /// </summary>
        public static void OnThemeApplied(ThemeMode effectiveMode)
        {
            if (Application.Current == null) return;
            if (!Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.BeginInvoke(new Action(() => OnThemeApplied(effectiveMode)));
                return;
            }

            // Re-apply DWM attributes to all windows (best-effort).
            foreach (Window w in Application.Current.Windows)
            {
                try { ApplyDwmIfNeeded(w, effectiveMode); } catch { }
            }
        }

        public static void ApplyWin11Overrides(ThemeMode effectiveMode, ThemeColorPreset baseColor)
        {
            if (Application.Current == null) return;
            if (!Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.BeginInvoke(new Action(() => ApplyWin11Overrides(effectiveMode, baseColor)));
                return;
            }

            var merged = Application.Current.Resources.MergedDictionaries;
            if (merged == null) return;

            int idx = -1;
            for (int i = 0; i < merged.Count; i++)
            {
                var src = merged[i].Source?.ToString() ?? "";
                if (src.EndsWith(Win11DarkOverridesUri, StringComparison.OrdinalIgnoreCase) ||
                    src.EndsWith(Win11LightOverridesUri, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }

            int controlsIdx = -1;
            for (int i = 0; i < merged.Count; i++)
            {
                var src = merged[i].Source?.ToString() ?? "";
                if (src.EndsWith(Win11ControlsUri, StringComparison.OrdinalIgnoreCase))
                {
                    controlsIdx = i;
                    break;
                }
            }

            if (!IsWindows11OrGreater())
            {
                if (idx >= 0) merged.RemoveAt(idx);
                if (controlsIdx >= 0) merged.RemoveAt(idx >= 0 && idx < controlsIdx ? controlsIdx - 1 : controlsIdx);
                return;
            }

            var desired = effectiveMode == ThemeMode.Light ? Win11LightOverridesUri : Win11DarkOverridesUri;
            var rd = new ResourceDictionary { Source = new Uri("/Callspire;component/" + desired, UriKind.Relative) };
            ThemePalette.ApplyBase(rd, effectiveMode, baseColor);
            if (idx >= 0) merged[idx] = rd;
            else merged.Add(rd);

            // Win11 control sizing/visual tweaks (ComboBox etc.)
            var controlsRd = new ResourceDictionary { Source = new Uri("/Callspire;component/" + Win11ControlsUri, UriKind.Relative) };
            if (controlsIdx >= 0) merged[controlsIdx] = controlsRd;
            else merged.Add(controlsRd);
        }

        private static void PrepareWindowForPlatform(Window window)
        {
            try
            {
                TrySetWindowStrokeVisibility(window, visible: window.AllowsTransparency || !IsWindows11OrGreater());
                if (window.AllowsTransparency)
                    return;

                if (window is not CustomMessageBox)
                    window.SetResourceReference(Control.BackgroundProperty, "BackgroundDarkBrush");

                if (IsWindows11OrGreater())
                    TryDisableClientRounding(window);
            }
            catch
            {
                // best-effort
            }
        }

        private static void TrySetWindowStrokeVisibility(Window window, bool visible)
        {
            try
            {
                if (window.FindName("WindowStroke") is Border stroke)
                {
                    stroke.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch
            {
                // best-effort
            }
        }

        private static void ApplyDwmIfNeeded(Window window, ThemeMode effectiveMode)
        {
            if (!IsWindows11OrGreater()) return;
            if (window.AllowsTransparency) return;
            
            // Не применяем DWM эффекты к CustomMessageBox - оно использует WPF скругления и тени
            if (window is CustomMessageBox) return;

            WindowCornerService.TryApplyRoundedCorners(window);
            Windows11BackdropService.TryApply(window, isDark: effectiveMode != ThemeMode.Light);
        }

        private static void TryDisableClientRounding(Window window)
        {
            try
            {
                // Не применяем к CustomMessageBox - оно использует WPF скругления
                if (window is CustomMessageBox) return;
                
                // Теперь используем скругления, поэтому не отключаем их
                // Оставляем ClipToBounds для правильной отрисовки скруглений
                if (window.FindName("WindowSurface") is Border surface)
                {
                    surface.ClipToBounds = true;
                }
                if (window.FindName("WindowStroke") is Border stroke)
                {
                    // WindowStroke остается видимым для скругленных углов
                }
                if (window.FindName("TitleBarBorder") is Border titleBar)
                {
                    titleBar.ClipToBounds = true;
                }
                if (window.FindName("SidebarBorder") is Border sidebar)
                {
                    sidebar.ClipToBounds = true;
                }
            }
            catch { }
        }
    }
}



#endif // WINDOWS
