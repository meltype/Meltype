// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Tests;

/// <summary>
/// Typing/ConversionCases/ の TSV (<see cref="CaseFiles"/>) の 1 行を、Mozc で変換して確かめる (<see cref="Checks.Verify"/>)。
/// Pull Request で直した挙動の例は、PR の本文ではなくここに置く (本文は PR がマージされると残らず、リグレッションを検出できないため)。
/// 今の実装で期待どおりにならない例は *.skip.tsv に置く (skip になる)。
/// mozc.data に辞書の語が入るので、この worktree の辞書で組み立てた Mozc (<see cref="EngineFiles"/>) で確かめる。
/// </summary>
public sealed class ConversionCaseTests(ConversionCaseTests.Mozc mozc) : IClassFixture<ConversionCaseTests.Mozc>
{
    /// <summary>すべての例で使い回す Mozc (例ごとに起動すると時間がかかる)。</summary>
    public sealed class Mozc : IDisposable
    {
        private readonly Henkan _henkan = new(judgeOnly: false);
        internal Henkan Henkan => _henkan;
        public void Dispose() => _henkan.Shutdown();
    }

    public static IEnumerable<TheoryDataRow<string, int, string, string>> Cases()
    {
        foreach (var row in CaseFiles.Read("ConversionCases"))
        {
            if (row.Data.Item1.EndsWith(".skip.tsv", StringComparison.Ordinal)) row.Skip = "今の実装では期待どおりにならない";
            else if (EngineFiles.Unsupported is { } reason) row.Skip = reason;
            yield return row;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Typed_ConvertsToTheExpectedText(string file, int line, string typed, string expected)
    {
        var result = Checks.Verify(mozc.Henkan, typed, expected);
        Assert.True(result.Ok, $"{file}:{line} {typed} → 期待: {expected} / 結果: {result.Actual} ({result.Kind})");
    }
}
