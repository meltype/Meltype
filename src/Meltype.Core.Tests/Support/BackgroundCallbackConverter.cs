// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Engines;

namespace Meltype.Tests;

/// <summary>
/// 背景の変換を確かめるための偽の変換エンジン (BackgroundConversionTests)。答えるまで待つのは clauses の中で決める
/// (thread pool のスレッドで呼ぶので、待っても打鍵は止まらない。Space は答えるまで待つ)。
/// </summary>
/// <param name="clauses">(読み, 文脈) → 文節。変換できなければ null。</param>
/// <param name="lookup">辞書だけの変換 (<see cref="IConversionEngine.LookupAsync"/>)。null なら clauses。</param>
internal sealed class BackgroundCallbackConverter(
    Func<string, string?, IReadOnlyList<ConversionClause>?> clauses, Func<string, string?, IReadOnlyList<ConversionClause>?>? lookup = null) : IConversionEngine
{
    public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, string? after, CancellationToken cancel) => Task.Run(() => clauses(hiragana, before), CancellationToken.None);

    public Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, string? after, CancellationToken cancel) =>
        Task.Run(() => (lookup ?? clauses)(hiragana, before), CancellationToken.None);

    public string? Reading(string text) => null;

    public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => false;
}
