// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;

namespace Meltype.DevTools;

internal static class TestSupport
{
    /// <summary>入力中の文字列の処理 (<see cref="Conversion.TypedText"/>) に渡すもの。判定器 detector と、偽の変換エンジン・設定 (無ければ既定)。</summary>
    public static Composition.CompositionEnv Env(Detection.CompositionDetector detector, Settings? settings = null) =>
        new(detector, new Conversion.ConversionService(new TypingHarness.FakeConverter()), new Composition.CompositionServices(), settings ?? new Settings()) { Context = () => Conversion.TextContext.None };
}
