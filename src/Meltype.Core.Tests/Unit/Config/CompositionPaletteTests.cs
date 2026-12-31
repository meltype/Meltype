// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;

namespace Meltype.Tests;

public static class CompositionPaletteTests
{
    [Fact]
    public static void Presets_AreReadableOnEveryRow()
    {
        var presets = Enum.GetValues<CompositionTheme>().Except([CompositionTheme.Dark, CompositionTheme.Light, CompositionTheme.System]);
        foreach (var theme in presets)
        {
            var palette = CompositionPalette.Of(theme);
            Assert.True(palette is not null, $"{theme} の色が無い");
            var (background, text, secondary, accent) = (Rgb(palette!.Background), Rgb(palette.Text), Rgb(palette.Secondary), Rgb(palette.Accent));
            // 重ねる濃さは描画の側と同じ: CompositionWindow の選んでいる文節 90/255・候補 60/255、Meltype IME の選んでいる行 0.16
            Readable("文節の文字", text, Blend(background, accent, 90 / 255.0));
            Readable("選んでいる候補の注記", accent, Blend(background, accent, 60 / 255.0));
            Readable("選んでいる行の番号", secondary, Blend(background, accent, 0.16));

            void Readable(string what, double[] fore, double[] back)
            {
                var (a, b) = (Luminance(fore), Luminance(back));
                var contrast = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
                Assert.True(contrast >= 4.5, $"{theme} の{what}: {contrast:0.00}:1");
            }
        }
    }

    [Fact]
    public static void DarkLightAndSystem_KeepTheirOwnColors()
    {
        foreach (var theme in new[] { CompositionTheme.Dark, CompositionTheme.Light, CompositionTheme.System })
            Assert.True(CompositionPalette.Of(theme) is null, $"{theme}");
    }

    private static double[] Rgb(string hex) => [.. Convert.FromHexString(hex.AsSpan(1)).Select(b => (double)b)];

    private static double[] Blend(double[] back, double[] over, double alpha) => [.. back.Zip(over, (b, o) => b + (o - b) * alpha)];

    private static double Luminance(double[] rgb)
    {
        var linear = rgb.Select(v => v / 255 <= 0.04045 ? v / 255 / 12.92 : Math.Pow((v / 255 + 0.055) / 1.055, 2.4)).ToArray();
        return 0.2126 * linear[0] + 0.7152 * linear[1] + 0.0722 * linear[2];
    }
}
