// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Learning;

namespace Meltype.Tests;

internal static class ConversionHistoryTestExtensions
{
    /// <summary>読み reading で覚えた語。選んだ所 (<see cref="ConversionPlace"/>) を問わないテストで使い、所ごとに違う語を覚えていたら例外にする。覚えていなければ null。</summary>
    public static string? Get(this ConversionHistory history, string reading) =>
        new[] { ConversionPlace.Alone, ConversionPlace.InSentence }.Select(place => history.Get(reading, place)).OfType<string>().Distinct().SingleOrDefault();

    /// <summary>文脈の学習を優先し、無ければ選んだ所を問わずに覚えた語。</summary>
    public static string? Get(this ConversionHistory history, string reading, string preceding, string engineText) =>
        history.GetContextual(reading, preceding, engineText) ?? history.Get(reading);

    /// <summary>文脈の手がかりのある所で選んだ変換を、文の中で選んだものとして覚える。</summary>
    public static void Remember(this ConversionHistory history, string reading, string text, string preceding, bool changed = true, string following = "", Func<string, int?>? surfaceCost = null) =>
        history.Remember(reading, text, ConversionPlace.InSentence, preceding, changed, following, surfaceCost);
}
