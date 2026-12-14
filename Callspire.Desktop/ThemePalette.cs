using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Softphone
{
    internal sealed record ThemeColorPreset(string Key, string Name, Color Swatch)
    {
        public SolidColorBrush SwatchBrush { get; } = CreateBrush(Swatch);

        internal static SolidColorBrush CreateBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    internal static class ThemePalette
    {
        private static readonly (ThemeColorPreset Preset, Color Light, Color Dark)[] BasePalettes =
        {
            (Preset("default", "Default", 0x929EAF), Rgb(0xF6F7F9), Rgb(0x1E1E1E)),
            (Preset("zinc", "Zinc", 0x81818D), Rgb(0xF5F5F7), Rgb(0x202126)),
            (Preset("slate", "Slate", 0x6C819D), Rgb(0xEFF3F8), Rgb(0x1C242E)),
            (Preset("stone", "Stone", 0x92857B), Rgb(0xF6F2EE), Rgb(0x26221F)),
            (Preset("mauve", "Mauve", 0x9B84A3), Rgb(0xF7F1F7), Rgb(0x261F28)),
            (Preset("olive", "Olive", 0x83906E), Rgb(0xF1F4EB), Rgb(0x21251C)),
            (Preset("mist", "Mist", 0x789BA0), Rgb(0xEEF4F4), Rgb(0x1C2527))
        };

        public static IReadOnlyList<ThemeColorPreset> BaseColors { get; } =
            Array.AsReadOnly(BasePalettes.Select(palette => palette.Preset).ToArray());

        public static IReadOnlyList<ThemeColorPreset> AccentColors { get; } = Array.AsReadOnly(new[]
        {
            Preset("indigo", "Indigo", 0x5865F2),
            Preset("blue", "Blue", 0x2563C7),
            Preset("cyan", "Cyan", 0x08768B),
            Preset("teal", "Teal", 0x0F766E),
            Preset("green", "Green", 0x267740),
            Preset("amber", "Amber", 0x906008),
            Preset("orange", "Orange", 0xB64F16),
            Preset("red", "Red", 0xC13539),
            Preset("rose", "Rose", 0xBE355A),
            Preset("pink", "Pink", 0xAB3D83),
            Preset("violet", "Violet", 0x783AC4)
        });

        public static ThemeColorPreset Resolve(IReadOnlyList<ThemeColorPreset> presets, string? key) =>
            presets.FirstOrDefault(preset => preset.Key.Equals(key?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? presets[0];

        public static void ApplyBase(ResourceDictionary resources, ThemeMode mode, ThemeColorPreset preset)
        {
            if (preset == BaseColors[0]) return;

            var palette = BasePalettes.First(item => item.Preset == preset);
            var standard = BasePalettes[0];
            var reference = mode == ThemeMode.Light ? standard.Light : standard.Dark;
            var tint = mode == ThemeMode.Light ? palette.Light : palette.Dark;

            // Shift the neutral surfaces together while retaining the opacity of native Mica brushes.
            foreach (var key in new[]
            {
                "BackgroundDarkBrush", "BackgroundMediumBrush", "BackgroundLightBrush", "HoverBackgroundBrush",
                "BorderBrush", "DialogBackgroundBrush", "DialogChromeBrush", "PopupBackgroundBrush"
            })
            {
                if (resources[key] is SolidColorBrush brush)
                    resources[key] = ThemeColorPreset.CreateBrush(Tint(brush.Color, reference, tint));
            }

            foreach (var key in new[] { "BackgroundDark", "BackgroundMedium", "BackgroundLight", "HoverBackground", "BorderColor" })
            {
                if (resources[key] is Color color)
                    resources[key] = Tint(color, reference, tint);
            }
        }

        public static void ApplyAccent(ResourceDictionary resources, ThemeMode mode, ThemeColorPreset baseColor, ThemeColorPreset accent)
        {
            var color = accent.Swatch;
            var isDefaultAccent = accent == AccentColors[0];
            var isLight = mode == ThemeMode.Light;
            var foreground = isLight ? Blend(color, Colors.Black, 0.13) : Blend(color, Colors.White, 0.48);
            var surface = (Color)resources["BackgroundMedium"];

            // AccentBlue is the existing resource key for the primary accent.
            resources["AccentBlue"] = color;
            resources["AccentBlueBrush"] = accent.SwatchBrush;
            resources["AccentTextBrush"] = ThemeColorPreset.CreateBrush(foreground);
            resources["AccentHoverBrush"] = ThemeColorPreset.CreateBrush(isDefaultAccent ? Rgb(0x4752C4) : Blend(color, Colors.Black, 0.16));
            resources["AccentPressedBrush"] = ThemeColorPreset.CreateBrush(isDefaultAccent ? Rgb(0x3A45C1) : Blend(color, Colors.Black, 0.28));
            resources["AccentSubtleBrush"] = ThemeColorPreset.CreateBrush(Color.FromArgb(0x18, color.R, color.G, color.B));
            resources["CallStatusBlueBrush"] = resources["AccentTextBrush"];

            if (!isDefaultAccent || baseColor != BaseColors[0])
                resources["CallerIdSelectedBrush"] = ThemeColorPreset.CreateBrush(Blend(surface, color, isLight ? 0.12 : 0.30));
        }

        private static ThemeColorPreset Preset(string key, string name, int rgb) => new(key, name, Rgb(rgb));

        private static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        private static Color Tint(Color color, Color reference, Color tint) => Color.FromArgb(
            color.A,
            (byte)Math.Clamp(color.R + tint.R - reference.R, 0, 255),
            (byte)Math.Clamp(color.G + tint.G - reference.G, 0, 255),
            (byte)Math.Clamp(color.B + tint.B - reference.B, 0, 255));

        private static Color Blend(Color from, Color to, double amount) => Color.FromRgb(
            (byte)Math.Round(from.R + (to.R - from.R) * amount),
            (byte)Math.Round(from.G + (to.G - from.G) * amount),
            (byte)Math.Round(from.B + (to.B - from.B) * amount));
    }
}
