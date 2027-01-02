// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Conversion;
using Meltype.Conversion.Engines;
using Meltype.Input;
using Meltype.Learning;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

public static class ContextualLearningTests
{
    [Fact]
    public static void ExtractCues_SeparatesParticlesAndAssignsRarity()
    {
        var cues = ContextualLearning.ExtractCues("VRCに友人を");
        Assert.Equal(2, cues.Count);
        Assert.Equal("VRCに", cues[0].Key);
        Assert.Equal(1.0, cues[0].Weight);
        Assert.Equal("友人を", cues[1].Key);
        Assert.True(cues[1].Weight < 0.85, "一般名詞は 1 回で発火しない重み");

        var forFriend = ContextualLearning.ExtractCues("友人のために");
        Assert.Equal("友人のために", Assert.Single(forFriend).Key);
    }

    [Fact]
    public static void ReviewItem1_DoesNotSynthesizeNonExistentWordsFromOtherReadings()
    {
        var history = new ConversionHistory(null);
        var converter = new EngineConverter(Meltype.Detection.CompositionDetector.CreateDefault().Engine);

        // 「東京は」の後ろで「あつい → 暑い」を 1 回選び直す
        history.Remember("あつい", "暑い", preceding: "東京は", changed: true);

        // 同じ文脈の別動詞「あつめる」が「暑める」にならない
        Assert.Null(history.GetContextual("あつめる", preceding: "東京は", engineText: "集める"));
        var k = new Keyboard(history: history, converter: converter);
        k.Type("toukyouhaatumeru ");
        Assert.Contains("集める", k.Showing);
        Assert.DoesNotContain("暑める", k.Showing);
    }

    [Fact]
    public static void ReviewItem2_PreservesGlobalLearningAndStillSeparatesLearnedContexts()
    {
        var history = new ConversionHistory(null);

        // 「昼食に」の後ろで「はし → 箸」を選び直すと、従来の学習にも記録され、文脈なしでも「夕食に」でも「箸」が優先される
        history.Remember("はし", "箸", preceding: "昼食に", changed: true);
        Assert.Equal("箸", history.Get("はし"));
        Assert.Equal("箸", history.Get("はし", preceding: "夕食に", engineText: "橋"));

        // 一方、別文脈で別表記を選び直すと、文脈ごとに使い分けられる
        history.Remember("おとす", "墜とす", preceding: "VRCに友人を", changed: true);
        history.Remember("おとす", "落とす", preceding: "VRCを", changed: true);
        Assert.Equal("墜とす", history.Get("おとす", preceding: "VRCに彼女を", engineText: "落とす"));
        Assert.Equal("落とす", history.Get("おとす", preceding: "VRCを", engineText: "墜とす"));
    }

    [Fact]
    public static void ReviewItem3_FirstCandidateSurvivesPastSevenDays()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var history = new ConversionHistory(null, time: time);

        history.Remember("はし", "箸", preceding: "昼食に", changed: true);
        history.Remember("おとす", "墜とす", preceding: "VRCに", changed: true);
        history.Remember("おとす", "落とす", preceding: "VRCを", changed: true);

        // 8 日後・60 日後でも第 1 候補のまま維持される
        time.Advance(TimeSpan.FromDays(8));
        Assert.Equal("箸", history.GetContextual("はし", preceding: "昼食に", engineText: "橋"));
        Assert.Equal("墜とす", history.GetContextual("おとす", preceding: "VRCに", engineText: "落とす"));
        Assert.Equal("落とす", history.GetContextual("おとす", preceding: "VRCを", engineText: "墜とす"));

        time.Advance(TimeSpan.FromDays(52));
        Assert.Equal("墜とす", history.GetContextual("おとす", preceding: "VRCに", engineText: "落とす"));
    }

    [Fact]
    public static void ReviewItem4_EntriesCountAndForgetCoverContextualLearning()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var history = new ConversionHistory(null, time: time);

        var before = time.GetUtcNow().UtcDateTime;
        history.Remember("おとす", "墜とす", preceding: "VRCに", changed: true);

        // Entries / Count / CountSince に文脈学習が含まれる
        Assert.True(history.Count >= 2);
        Assert.True(history.CountSince(before) >= 2);
        Assert.Contains(history.Entries(), e => e.Reading == "おとす" && e.Text == "墜とす (VRCに)");

        // Forget("おとす") でグローバル学習も文脈学習も完全に消える
        history.Forget("おとす");
        Assert.Null(history.Get("おとす"));
        Assert.Null(history.GetContextual("おとす", preceding: "VRCに", engineText: "落とす"));
        Assert.Equal(0, history.Count);

        // 文脈学習だけを追加した状態でも ForgetSince が 0 ではなく消した件数を返す
        var t2 = time.GetUtcNow().UtcDateTime;
        history.Contextual.Remember("VRCに", "おとす", "墜とす", changed: true);
        Assert.Equal(1, history.CountSince(t2));
        Assert.Equal(1, history.ForgetSince(t2));
        Assert.Null(history.GetContextual("おとす", preceding: "VRCに", engineText: "落とす"));
    }

    [Fact]
    public static void CommonNounCue_RequiresMultipleOccurrencesToFire()
    {
        var history = new ConversionHistory(null);

        history.Remember("おとす", "墜とす", preceding: "友人を", changed: true);
        Assert.Null(history.GetContextual("おとす", preceding: "友人を", engineText: "落とす"));

        history.Remember("おとす", "墜とす", preceding: "友人を", changed: true);
        Assert.Null(history.GetContextual("おとす", preceding: "友人を", engineText: "落とす"));

        history.Remember("おとす", "墜とす", preceding: "友人を", changed: true);
        Assert.Equal("墜とす", history.GetContextual("おとす", preceding: "友人を", engineText: "落とす"));
    }

    [Fact]
    public static void RechoosingCandidate_OverridesContextualPreference()
    {
        var history = new ConversionHistory(null);

        history.Remember("おとす", "墜とす", preceding: "VRCに", changed: true);
        Assert.Equal("墜とす", history.Get("おとす", preceding: "VRCに", engineText: "落とす"));

        history.Remember("おとす", "堕とす", preceding: "VRCに", changed: true);
        Assert.Equal("堕とす", history.Get("おとす", preceding: "VRCに", engineText: "落とす"));
    }

    [Fact]
    public static void RealV2Engine_ContextualDistinctionAndRightContextWorkWithoutZenzai()
    {
        var history = new ConversionHistory(null);
        var engine = Meltype.Detection.CompositionDetector.CreateDefault().Engine;
        var converter = new EngineConverter(engine);
        var dict = engine.Converter.Dictionary;

        Assert.Null(dict.MinSurfaceCost("ZzzUnknownWord"));
        Assert.NotNull(dict.MinSurfaceCost("時間"));
        Assert.Equal(1.0, ContextualLearning.RarityWeight("VRC", dict.MinSurfaceCost));

        // 左文脈の使い分け (VRCに→墜とす, VRCを→落とす)
        history.Remember("おとす", "墜とす", preceding: "VRCに友人を", changed: true, surfaceCost: dict.MinSurfaceCost);
        history.Remember("おとす", "落とす", preceding: "VRCを", changed: true, surfaceCost: dict.MinSurfaceCost);

        var k1 = new Keyboard(history: history, converter: converter);
        k1.Type("VRCnikanojowootosu ");
        Assert.Equal("VRCに彼女を墜とす", k1.Showing);

        var k2 = new Keyboard(history: history, converter: converter);
        k2.Type("VRCwootosu ");
        Assert.Equal("VRCを落とす", k2.Showing);

        // 右文脈の使い分け (厚い本 / 熱いお茶 / カーソル後ろ FollowingText)
        history.Remember("あつい", "厚い", preceding: "", changed: true, following: "本", surfaceCost: dict.MinSurfaceCost);
        history.Remember("あつい", "熱い", preceding: "", changed: true, following: "お茶", surfaceCost: dict.MinSurfaceCost);

        var kBook = new Keyboard(history: history, converter: converter);
        kBook.Type("atuihonn ");
        Assert.Equal("厚い本", kBook.Showing);

        var kTea = new Keyboard(history: history, converter: converter);
        kTea.Type("atuiocha ");
        Assert.Equal("熱いお茶", kTea.Showing);

        var kFollowing = new Keyboard(history: history, converter: converter);
        kFollowing.Host.FollowingText = "本を読む";
        kFollowing.Type("atui ");
        Assert.Equal("厚い", kFollowing.Showing);
    }

    [Fact]
    public static void RunnerUpReranking_PromotesLowScoreAndSecondaryCandidatesToSecondPlace()
    {
        var history = new ConversionHistory(null);
        var converter = new EngineConverter(Meltype.Detection.CompositionDetector.CreateDefault().Engine);

        // 一般名詞「友人を」で 1 回だけ「墜とす」を選んだあと、別文脈でグローバルは「落とす」に戻っている場合:
        // 「落とし穴に友人を」の後ろでは 1 位「落とす」、2 位「墜とす」になる (Space 1 回で届く)
        history.Remember("おとす", "墜とす", preceding: "VRCに友人を", changed: true);
        history.Remember("おとす", "落とす", preceding: "VRCを", changed: true);
        var kCommon = new Keyboard(history: history, converter: converter);
        kCommon.Host.PrecedingText = "落とし穴に友人を";
        kCommon.Type("otosu ");
        Assert.Equal("落とす", kCommon.Showing);
        kCommon.Press(VirtualKeys.Space);
        Assert.Equal("墜とす", kCommon.Showing);

        // 同じレア文脈で 2 つの表記を学んだ場合: 1 位に最有力、2 位に次点、3 位に元の候補が並ぶ
        history.Remember("おとす", "堕とす", preceding: "VRCに", changed: true);
        history.Remember("おとす", "墜とす", preceding: "VRCに", changed: true);
        history.Remember("おとす", "墜とす", preceding: "VRCに", changed: true);
        var kMulti = new Keyboard(history: history, converter: converter);
        kMulti.Host.PrecedingText = "VRCに彼女を";
        kMulti.Type("otosu ");
        Assert.Equal("墜とす", kMulti.Showing);
        kMulti.Press(VirtualKeys.Space);
        Assert.Equal("堕とす", kMulti.Showing);
        kMulti.Press(VirtualKeys.Space);
        Assert.Equal("落とす", kMulti.Showing);
    }

    [Fact]
    public static void JsonPersistence_SavesReloadsClearsAndSurvivesCorruptInput()
    {
        using var directory = new TempDirectory();
        var time = new FakeTimeProvider();
        var saves = new LearningSaves(TimeSpan.FromSeconds(2), time);
        var path = directory.File("conversions.json");
        var contextualPath = directory.File("contextual-conversions.json");

        var history = new ConversionHistory(path, saves, time);
        history.Remember("おとす", "墜とす", preceding: "VRCに友人を", changed: true);
        Assert.False(File.Exists(contextualPath), "確定した直後は遅延保存なのでまだ書かない");

        saves.FlushAll();
        Assert.True(File.Exists(contextualPath), "FlushAll で contextual-conversions.json に保存する");
        Assert.True(File.Exists(path), "従来の conversions.json にも保存する");

        var reloaded = new ConversionHistory(path, time: time);
        Assert.Equal("墜とす", reloaded.Get("おとす", preceding: "VRCに彼女を", engineText: "落とす"));
        Assert.Equal("墜とす", reloaded.Get("おとす"));

        reloaded.Clear();
        var afterClear = new ConversionHistory(path, time: time);
        Assert.Null(afterClear.Get("おとす", preceding: "VRCに彼女を", engineText: "落とす"));
        Assert.Null(afterClear.Get("おとす"));

        File.WriteAllText(contextualPath, """{"Exact":{"VRCに\tおとす":{"墜とす":{"Score":-1},"":null},"invalid":{}}}""");
        var safe = new ConversionHistory(path, time: time);
        Assert.Null(safe.Get("おとす", preceding: "VRCに彼女を", engineText: "落とす"));
    }

    [Fact]
    public static void ForgettingOneContextualRow_KeepsOtherRowsForSameReading()
    {
        using var directory = new TempDirectory();
        var data = new Meltype.Ime.LearningData(directory.Path);
        data.History.Remember("はし", "箸", preceding: "昼食に");
        data.History.Remember("はし", "橋", preceding: "公園に");

        var target = data.Conversions().Single(e => e.Text == "箸 (昼食に)");
        data.ForgetConversion(target.Reading, target.Text);

        Assert.Equal(["橋", "橋 (公園に)"], data.Conversions().Select(e => e.Text).Order().ToArray());

        // グローバル行だけ消しても文脈学習の行は残る
        data.ForgetConversion("はし", "橋");
        Assert.Equal(["橋 (公園に)"], data.Conversions().Select(e => e.Text).ToArray());
    }

    [Fact]
    public static void CompositionLearning_PassesDictionarySurfaceCostToContextualLearning()
    {
        var detector = Meltype.Detection.CompositionDetector.CreateDefault();
        var dict = detector.Engine.Converter.Dictionary;
        var converter = new EngineConverter(detector.Engine);
        var history = new ConversionHistory(null);

        // 一般名詞「台所に」は辞書コストが低いため 1 回の選び直しでは文脈単体で 1 位に発火しない (0.35 < 0.85)
        // (「料理に」は contexts.txt の手がかりで最初から「箸」が 1 位になり選び直しが起きないため、手がかりに無い一般名詞を使う)
        var kCommon = new Keyboard(history: history, converter: converter);
        kCommon.Host.PrecedingText = "台所に";
        kCommon.Type("hasi ");
        for (var i = 0; i < 20 && kCommon.Showing != "箸"; i++) kCommon.Press(VirtualKeys.Space);
        Assert.Equal("箸", kCommon.Showing);
        kCommon.Press(VirtualKeys.Return);

        Assert.Null(history.GetContextual("はし", "台所に", surfaceCost: dict.MinSurfaceCost));
        var ranked = history.RankContextual("はし", "台所に", surfaceCost: dict.MinSurfaceCost);
        Assert.Single(ranked);
        Assert.Equal("箸", ranked[0].Text);
        Assert.True(ranked[0].Score < 0.85);

        // 希少語「VRCに」は 1 回で発火する (1.0 >= 0.85)
        var kRare = new Keyboard(history: history, converter: converter);
        kRare.Host.PrecedingText = "VRCに";
        kRare.Type("otosu ");
        for (var i = 0; i < 20 && kRare.Showing != "墜とす"; i++) kRare.Press(VirtualKeys.Space);
        Assert.Equal("墜とす", kRare.Showing);
        kRare.Press(VirtualKeys.Return);

        Assert.Equal("墜とす", history.GetContextual("おとす", "VRCに", surfaceCost: dict.MinSurfaceCost));
    }

    [Fact]
    public static void DeleteAndForget_PersistEvenAfterExternalFileUpdate()
    {
        using var directory = new TempDirectory();
        var path = directory.File("conversions.json");

        // 設定アプリと IME の 2 インスタンスが同じファイルを読む
        var ime = new ConversionHistory(path);
        ime.Remember("おとす", "墜とす", preceding: "VRCに", changed: true);
        var settings = new ConversionHistory(path);

        // 設定アプリが読んだ後、IME 側が別エントリを書き足してファイルを更新する
        ime.Remember("はし", "箸", preceding: "昼食に", changed: true);

        // 設定アプリ側で Forget しても、Reload で消えずに永続化され、IME 側の別エントリも保持される
        settings.Forget("おとす");
        var afterForget = new ConversionHistory(path);
        Assert.Null(afterForget.GetContextual("おとす", "VRCに"));
        Assert.Equal("箸", afterForget.GetContextual("はし", "昼食に"));

        // Clear も別インスタンス更新後に永続化される
        ime.Remember("おとす", "墜とす", preceding: "VRCに", changed: true);
        settings.Clear();
        var afterClear = new ConversionHistory(path);
        Assert.Equal(0, afterClear.Count);
        Assert.Null(afterClear.GetContextual("おとす", "VRCに"));
    }

    [Fact]
    public static void Count_AlwaysMatchesEntriesCount_AfterRepeatedRechoices()
    {
        // 同じ文脈で 3 つの表記を順に選び直しても、一覧の行数と Count / CountSince が一致する
        var history = new ConversionHistory(null);
        history.Remember("あつい", "熱い", preceding: "今日は", changed: true);
        history.Remember("あつい", "厚い", preceding: "今日は", changed: true);
        history.Remember("あつい", "暑い", preceding: "今日は", changed: true);

        Assert.Equal(history.Entries().Count, history.Count);
        Assert.Equal(history.Entries().Count, history.CountSince(DateTime.UtcNow.AddHours(-1)));
    }

    [Fact]
    public static void HasReading_TracksEntriesAcrossMutationsAndSkipsSurfaceCostWhenAbsent()
    {
        using var directory = new TempDirectory();
        var path = directory.File("conversions.json");
        var saves = new LearningSaves(TimeSpan.FromSeconds(2), new FakeTimeProvider());
        var history = new ConversionHistory(path, saves);
        var surfaceCalls = 0;
        int? CountingSurfaceCost(string word)
        {
            surfaceCalls++;
            return 8000;
        }

        Assert.False(history.HasContextualReading("おとす"));
        Assert.Empty(history.RankContextual("おとす", "VRCに", surfaceCost: CountingSurfaceCost));
        Assert.Equal(0, surfaceCalls);

        history.Remember("おとす", "墜とす", preceding: "東京に", changed: true);
        history.Remember("おとす", "落とす", preceding: "東京を", changed: true);
        Assert.True(history.HasContextualReading("おとす"));
        Assert.False(history.HasContextualReading("あつい"));

        Assert.Empty(history.RankContextual("あつい", "東京に", surfaceCost: CountingSurfaceCost));
        Assert.Equal(0, surfaceCalls);

        var ranked = history.RankContextual("おとす", "東京に", surfaceCost: CountingSurfaceCost);
        Assert.Single(ranked);
        Assert.True(surfaceCalls > 0);

        // 1 件だけ消しても別文脈のエントリが残れば HasContextualReading は true のまま
        history.Forget("おとす", "墜とす (東京に)");
        Assert.True(history.HasContextualReading("おとす"));
        history.Forget("おとす", "落とす (東京を)");
        Assert.False(history.HasContextualReading("おとす"));

        // Forget / ForgetSince / Clear / Reload でも整合性を保つ
        history.Remember("おとす", "墜とす", preceding: "VRCに", changed: true);
        Assert.True(history.HasContextualReading("おとす"));
        history.Forget("おとす");
        Assert.False(history.HasContextualReading("おとす"));

        history.Remember("おとす", "墜とす", preceding: "VRCに", changed: true);
        saves.FlushAll();
        var reloaded = new ConversionHistory(path);
        Assert.True(reloaded.HasContextualReading("おとす"));
        Assert.Equal(1, reloaded.Contextual.ForgetSince(DateTime.MinValue));
        Assert.False(reloaded.HasContextualReading("おとす"));

        reloaded.Remember("はし", "箸", preceding: "昼食に", changed: true);
        Assert.True(reloaded.HasContextualReading("はし"));
        reloaded.Clear();
        Assert.False(reloaded.HasContextualReading("はし"));
    }
}
