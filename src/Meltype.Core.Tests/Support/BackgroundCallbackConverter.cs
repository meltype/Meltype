// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion.Engines;

namespace Meltype.Tests;

/// <summary>
/// 背景の変換を確かめるための偽の変換エンジン (BackgroundConversionTests)。答えるまで待つのは clauses の中で決める
/// (変換サービスがワーカーから呼ぶので、待っても打鍵は止まらない)。
/// </summary>
/// <param name="clauses">(読み, 文脈) → 文節。変換できなければ null。</param>
/// <param name="lookup">辞書だけの変換 (<see cref="IKanjiConverter.Lookup"/>)。null なら clauses。</param>
internal sealed class BackgroundCallbackConverter(
    Func<string, string?, IReadOnlyList<ConversionClause>?> clauses, Func<string, string?, IReadOnlyList<ConversionClause>?>? lookup = null) : IKanjiConverter
{
    public IReadOnlyList<ConversionClause>? Convert(string hiragana, string? before) => clauses(hiragana, before);

    public IReadOnlyList<ConversionClause>? Lookup(string hiragana, string? before) => (lookup ?? clauses)(hiragana, before);
}
