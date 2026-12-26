// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Learning;

namespace Meltype.Tests;

internal static class ConversionHistoryTestExtensions
{
    /// <summary>読み reading で覚えた語。選んだ所 (<see cref="ConversionPlace"/>) を問わないテストで使い、所ごとに違う語を覚えていたら例外にする。覚えていなければ null。</summary>
    public static string? Get(this ConversionHistory history, string reading) =>
        history.Entries().SingleOrDefault(e => e.Reading == reading).Text;
}
