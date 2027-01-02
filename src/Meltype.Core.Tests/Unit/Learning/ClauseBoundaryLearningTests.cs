// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Conversion;
using Meltype.Engines;
using Meltype.Input;
using Meltype.Learning;
using Microsoft.Extensions.Time.Testing;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

public static class ClauseBoundaryLearningTests
{
    private sealed class FixedSplitConverter(Func<string, IReadOnlyList<ConversionClause>> convert) : TestConverter
    {
        public override IReadOnlyList<ConversionClause>? ConvertClauses(string hiragana, string? before) => convert(hiragana);
    }

    [Fact]
    public static void ShiftLeftResize_LearnsMinimalBoundarySpanAndAppliesInsideLongerSentences()
    {
        // 変換エンジンは常に「ここでは | 着物を | 脱ぐ / 履く」と誤区切りする
        var converter = new FixedSplitConverter(r => r switch
        {
            "ここではきものをぬぐ" => [new("ここでは", "ここでは"), new("きものを", "着物を"), new("ぬぐ", "脱ぐ")],
            "ここではきものをはく" => [new("ここでは", "ここでは"), new("きものを", "着物を"), new("はく", "履く")],
            "ここで" => [new("ここで", "ここで")],
            "はきものを" => [new("はきものを", "履物を")],
            _ => [new(r, r)],
        });
        var history = new ConversionHistory(null);
        var k = new Keyboard(live: true, history: history, converter: converter);

        // 1. 「ここではきものをぬぐ」を変換し、先頭文節「ここでは」を Shift+← で「ここで | 履物を」に直して確定
        k.Type("kokodehakimonowonugu ");
        Assert.Equal(["ここでは", "着物を", "脱ぐ"], k.Host.View?.Clauses);
        k.TypeKeys((VirtualKeys.Left, true));
        Assert.Equal(["ここで", "履物を", "脱ぐ"], k.Host.View?.Clauses);
        k.Press(VirtualKeys.Return);

        // 「ぬぐ」を含まない最小の変更区間「ここではきものを」だけが学習される
        Assert.NotNull(history.GetBoundary("ここではきものを"));
        Assert.Null(history.GetBoundary("ここではきものをぬぐ"));

        // 2. 次回、別の動詞「ここではきものをはく」を打つと、最初から「ここで | 履物を | 履く」になる
        k.Type("kokodehakimonowohaku");
        Assert.Equal("ここで履物を履く", k.Showing, "ライブ変換でも学習した文節区切りが効く");
        k.Type(" ");
        Assert.Equal(["ここで", "履物を", "履く"], k.Host.View?.Clauses);
    }

    [Fact]
    public static void ShiftRightMerge_LearnsMergedClauseAndRevertsWhenResizedBack()
    {
        var converter = new FixedSplitConverter(r => r switch
        {
            "きょうのちょうぶん" => [new("きょうの", "今日の"), new("ちょう", "超"), new("ぶん", "分")],
            "ちょうぶ" => [new("ちょうぶ", "長部")],
            "ちょうぶん" => [new("ちょうぶん", "長文")],
            "ちょう" => [new("ちょう", "超")],
            "ぶん" => [new("ぶん", "分")],
            _ => [new(r, r)],
        });
        var history = new ConversionHistory(null);
        var k = new Keyboard(live: false, history: history, converter: converter);

        // 2 番目の文節「ちょう」を Shift+→×2 で「ちょうぶん → 長文」に結合して確定
        k.Type("kyounotyoubunn ");
        Assert.Equal(["今日の", "超", "分"], k.Host.View?.Clauses);
        k.Press(VirtualKeys.Right);
        k.TypeKeys((VirtualKeys.Right, true), (VirtualKeys.Right, true));
        Assert.Equal(["今日の", "長文"], k.Host.View?.Clauses);
        k.Press(VirtualKeys.Return);

        // 次回は最初から「今日の | 長文」
        k.Type("kyounotyoubunn ");
        Assert.Equal(["今日の", "長文"], k.Host.View?.Clauses);

        // もう一度 Shift+←×2 で「超 | 分」へ戻して確定すると、最新の手動区切りで上書きされる
        k.Press(VirtualKeys.Right);
        k.TypeKeys((VirtualKeys.Left, true), (VirtualKeys.Left, true));
        Assert.Equal(["今日の", "超", "分"], k.Host.View?.Clauses);
        k.Press(VirtualKeys.Return);

        k.Type("kyounotyoubunn ");
        Assert.Equal(["今日の", "超", "分"], k.Host.View?.Clauses);
    }

    [Fact]
    public static void ResizeThenResizeBackToOriginal_DoesNotLearnNoOpBoundary()
    {
        var converter = new FixedSplitConverter(r => r switch
        {
            "ここではきものを" => [new("ここでは", "ここでは"), new("きものを", "着物を")],
            "ここで" => [new("ここで", "ここで")],
            "はきものを" => [new("はきものを", "履物を")],
            "ここでは" => [new("ここでは", "ここでは")],
            "きものを" => [new("きものを", "着物を")],
            _ => [new(r, r)],
        });
        var history = new ConversionHistory(null);
        var k = new Keyboard(live: false, history: history, converter: converter);

        k.Type("kokodehakimonowo ");
        k.TypeKeys((VirtualKeys.Left, true), (VirtualKeys.Right, true));
        k.Press(VirtualKeys.Return);

        Assert.Equal(0, history.Boundaries.Count);
    }

    [Fact]
    public static void DoesNotCutInsideUnrelatedWordWhenOuterBoundariesDoNotMatch()
    {
        var history = new ConversionHistory(null);
        history.RememberBoundary([("ここで", "ここで"), ("はきものを", "履物を")]);

        // 「ここではきもの」の後ろが「をぬぐ」など外側境界が一致しない区切りなら途中で切らない
        var parts = new List<ConversionClause> { new("ここでは", "ここでは"), new("きもの", "着物"), new("をぬぐ", "を脱ぐ") };
        var ctx = new AnswerContext("", "", "", false, (_, _, _) => null, _ => null, _ => false, BoundaryLearned: history.GetBoundary);
        var fixedClauses = AnswerFixes.Fix(parts, "ここではきものをぬぐ", ctx);
        Assert.Equal(["ここでは", "着物", "を脱ぐ"], fixedClauses.Select(c => c.Text).ToArray());
    }

    [Fact]
    public static void HistoryIntegration_EntriesCountForgetForgetSinceAndPersistence()
    {
        using var dir = new TempDirectory();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var saves = new LearningSaves(TimeSpan.FromSeconds(2), time);
        var path = dir.File("conversions.json");

        var history = new ConversionHistory(path, saves, time);
        history.RememberBoundary([("ここで", "ここで"), ("はきものを", "履物を")]);
        time.Advance(TimeSpan.FromDays(5));
        history.RememberBoundary([("ちょうぶん", "長文")]);
        saves.FlushAll();

        Assert.Equal(2, history.Count);
        Assert.Equal(2, history.Entries().Count);
        Assert.Contains(history.Entries(), e => e.Reading == "ここではきものを" && e.Text == "ここで | 履物を");
        Assert.Contains(history.Entries(), e => e.Reading == "ちょうぶん" && e.Text == "長文 (区切り)");

        // 再起動 (ファイルから読み込み直し) でも保持される
        var reloaded = new ConversionHistory(path, time: time);
        Assert.Equal(2, reloaded.Count);
        Assert.Equal([("ここで", "ここで"), ("はきものを", "履物を")], reloaded.GetBoundary("ここではきものを"));

        // CountSince / ForgetSince で直近分だけ消せる
        var cutoff = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(1, reloaded.CountSince(cutoff));
        Assert.Equal(1, reloaded.ForgetSince(cutoff));
        Assert.Equal(1, reloaded.Count);
        Assert.Null(reloaded.GetBoundary("ちょうぶん"));
        Assert.NotNull(reloaded.GetBoundary("ここではきものを"));

        // 設定画面と同じ 1 行削除 (Forget(reading, displayText)) が効く
        reloaded.Forget("ここではきものを", "ここで | 履物を");
        Assert.Equal(0, reloaded.Count);
        Assert.Empty(reloaded.Entries());
    }

    [Fact]
    public static void ChoosingAnotherCandidateInLearnedBoundary_IsUsedNextTime()
    {
        var converter = new FixedSplitConverter(r => r switch
        {
            "ここではきものを" => [new("ここでは", "ここでは"), new("きものを", "着物を")],
            "はきものを" => [new("はきものを", "履物を") { Candidates = ["履物を", "履き物を"] }],
            _ => [new(r, r)],
        });
        var history = new ConversionHistory(null);
        history.RememberBoundary([("ここで", "ここで"), ("はきものを", "履物を")]);
        var k = new Keyboard(live: false, history: history, converter: converter);

        k.Type("kokodehakimonowo ");
        Assert.Equal(["ここで", "履物を"], k.Host.View?.Clauses);
        k.Press(VirtualKeys.Right);
        for (var i = 0; i < 20 && k.Host.View?.Clauses is not [_, "履き物を"]; i++) k.Press(VirtualKeys.Down);
        Assert.Equal(["ここで", "履き物を"], k.Host.View?.Clauses);
        k.Press(VirtualKeys.Return);

        k.Type("kokodehakimonowo ");
        Assert.Equal(["ここで", "履き物を"], k.Host.View?.Clauses);
    }

    [Fact]
    public static void LearningDisabled_DoesNotLearnBoundaries()
    {
        var converter = new FixedSplitConverter(r => r switch
        {
            "ここではきものを" => [new("ここでは", "ここでは"), new("きものを", "着物を")],
            "ここで" => [new("ここで", "ここで")],
            "はきものを" => [new("はきものを", "履物を")],
            _ => [new(r, r)],
        });
        var history = new ConversionHistory(null);
        var k = new Keyboard(live: false, history: history, converter: converter);
        k.Settings.LearningEnabled = false;

        k.Type("kokodehakimonowo ");
        k.TypeKeys((VirtualKeys.Left, true));
        k.Press(VirtualKeys.Return);

        Assert.Equal(0, history.Boundaries.Count);
    }
}
