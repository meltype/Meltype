// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;
using Meltype.Conversion;
using Meltype.Engines;
using Meltype.Conversion.Engines;
using Meltype.Input;
using Meltype.Ime;
using Meltype.Learning;
using Meltype.Libraries.Chars;

namespace Meltype.Tests;

/// <summary>変換エンジンを入力スレッドで待たず、結果が届いたら表示を作り直す仕組みのテスト。</summary>
public static class BackgroundConversionTests
{
    /// <summary>thread pool のスレッドで答える変換エンジン。release を渡すと、それが Set されるまで答えない。</summary>
    private static BackgroundCallbackConverter Slow(ManualResetEventSlim? release = null) => new(
        (reading, _) =>
        {
            release?.Wait(10000);
            return [new ConversionClause(reading, reading == "にほんご" ? "日本語" : reading + "!")];
        });

    private static TestSession Session(IConversionEngine converter) =>
        new(() => new Settings { LiveConversion = true }, converter, lateResults: true);

    [Fact]
    public static void Signal_DoesNotLoseANotificationBeforeWaiting()
    {
        var signal = new ConversionSignal(new FakeTimeProvider());
        Assert.Equal(0L, signal.WaitAsync(-1, 5000, default).Result, "知らない世代なら、すぐ今の世代を返す");
        signal.Notify();
        var waiting = signal.WaitAsync(0, 5000, default);
        Assert.True(waiting.IsCompleted, "待つ前に進んでいたら、すぐ返す");
        Assert.Equal(1L, waiting.Result);
    }

    [Fact]
    public static void Signal_WakesAWaiter_AndTimesOut()
    {
        var time = new FakeTimeProvider();
        var signal = new ConversionSignal(time);
        var waiting = signal.WaitAsync(0, 5000, default);
        Assert.True(!waiting.IsCompleted, "進むまで待つ");
        signal.Notify();
        Assert.Equal(1L, waiting.Result, "進んだら返す");

        var timingOut = signal.WaitAsync(1, 50, default);
        Assert.True(!timingOut.IsCompleted, "時間切れまで待つ");
        time.Advance(TimeSpan.FromMilliseconds(50));
        Assert.Equal(1L, timingOut.Result, "時間切れでも今の世代を返す");
    }

    [Fact]
    public static void Live_DoesNotWait_AndRefreshShowsTheResult()
    {
        using var release = new ManualResetEventSlim();
        var converter = Slow(release: release);
        using var ready = new ManualResetEventSlim();
        var session = Session(converter);
        session.Conversion.ResultReady += ready.Set;

        // 経過時間で確かめると、プロセスで初めて打鍵を処理するときの JIT の時間も入る。変換エンジンは release まで答えないので、打鍵が答えを待てば ready が立つ
        var results = SessionFacadeTests.Type(session, "nihongo");
        Assert.True(!ready.IsSet, "打鍵は答えを待たない");
        Assert.Equal("にほんご", results[^1].View?.Text);

        release.Set();
        Assert.True(ready.Wait(5000), "結果が届いたら知らせる");
        // 打っている途中の読み (には・にほん) の結果も届くので、にほんご の結果が届くまで再描画する
        SessionResult? refreshed = null;
        Assert.True(SpinWait.SpinUntil(() => (refreshed = session.RefreshConversion())?.View?.Text == "日本語", 5000), $"再描画で結果を見せる ({refreshed?.View?.Text})");
        Assert.True(refreshed!.Consumed && refreshed.Commits.Count == 0, "再描画は確定しない");
    }

    [Fact]
    public static void Live_ShowsTheAnsweredHead_UntilTheWholeReadingIsAnswered()
    {
        // #2797: 1 文字打つと、読み全体 (きょうは) の答えが届くまで、前の打鍵で漢字にして見せた所 (きょう) までかなに戻っていた
        using var head = new ManualResetEventSlim();
        using var whole = new ManualResetEventSlim();
        var converter = new BackgroundCallbackConverter(
            (reading, _) =>
            {
                if (reading == "きょう") head.Wait(10000);
                if (reading == "きょうは") whole.Wait(10000);
                return [new ConversionClause(reading, reading switch { "きょう" => "強", "きょうは" => "今日は", _ => reading })];
            });
        var session = Session(converter);
        Assert.Equal("きょう", SessionFacadeTests.Type(session, "kyou")[^1].View?.Text);
        head.Set();
        Assert.Equal("強", RefreshUntil(session, v => v.Text == "強")?.Text);

        Assert.Equal("強は", SessionFacadeTests.Type(session, "ha")[^1].View?.Text);

        whole.Set();
        Assert.Equal("今日は", RefreshUntil(session, v => v.Text == "今日は")?.Text);
    }

    [Fact]
    public static void Live_TypingASentence_KeepsTheShownKanji()
    {
        // 文を 1 キーずつ打ち、打った直後 (読み全体の答えはまだ届いていない) と答えが届いた後の表示を並べる。
        // 前の表示で見せた漢字は、読みが伸びても同じ所に残る (#2797: 読み全体の答えが届くまで、かなに戻っていた)
        static string Answer(string reading) => reading.Replace("きょう", "今日").Replace("てんき", "天気").Replace("あめ", "雨");
        using var open = new ManualResetEventSlim();
        var converter = new BackgroundCallbackConverter((reading, _) =>
        {
            open.Wait(10000);
            return [new ConversionClause(reading, Answer(reading))];
        });
        var session = Session(converter);
        // 答えを待つフロントの表示 (答えが届いた後の正解)
        var waiting = new TestSession(() => new Settings { LiveConversion = true }, new Replacing(Answer));
        var shown = new List<string>();
        foreach (var key in "kyounotenkihaamedesu")
        {
            var expected = SessionFacadeTests.Type(waiting, key.ToString())[^1].View?.Text ?? "";
            var current = SessionFacadeTests.Type(session, key.ToString())[^1].View?.Text ?? "";
            shown.Add(current);
            open.Set();
            Assert.True(SpinWait.SpinUntil(() => (current = session.RefreshConversion()?.View?.Text ?? current) == expected, 5000),
                $"答えが届いたら、答えを待つフロントと同じ表示 ({expected}): " + string.Join(" → ", [.. shown, current]));
            open.Reset();
            shown.Add(current);
        }
        for (var i = 1; i < shown.Count; i++)
        {
            var (before, after) = (shown[i - 1], shown[i]);
            Assert.True(Enumerable.Range(0, before.Length).All(c => !KanaChars.IsKanji(before[c]) || c < after.Length && after[c] == before[c]),
                $"見せた漢字が消えない: {before} → {after} (" + string.Join(" → ", shown) + ")");
        }
        Assert.Equal("今日の天気は雨です", shown[^1]);
    }

    /// <summary>読み全体を answer で変換して、同期で答える変換エンジン。</summary>
    private sealed class Replacing(Func<string, string> answer) : TestConverter
    {
        public override IReadOnlyList<ConversionClause>? ConvertClauses(string hiragana, string? before) => [new ConversionClause(hiragana, answer(hiragana))];
    }

    [Fact]
    public static void Refresh_RebuildsPredictionsFromTheArrivedClauses()
    {
        // 最後の文節 (とる) の予測は、文節が届くまで出せない (Prediction_FromLastClause の非同期の経路)
        using var release = new ManualResetEventSlim();
        using var ready = new ManualResetEventSlim();
        var converter = new BackgroundCallbackConverter(
            (reading, _) =>
            {
                release.Wait(10000);
                return reading == "たんいをとる" ? [new ConversionClause("たんいを", "単位を"), new ConversionClause("とる", "取る")] : [new ConversionClause(reading, reading)];
            });
        var phrases = new PhraseHistory(null);
        phrases.Remember("とることができる", "取ることができる");
        var session = new TestSession(() => new Settings { LiveConversion = true, PredictiveCandidates = true }, converter,
            new CompositionServices { Predictor = new Predictor(phrases, null, null) }, lateResults: true);
        Assert.Equal(0, SessionFacadeTests.Type(session, "tanniwotoru")[^1].View?.Predictions?.Count ?? 0);

        release.Set();
        CompositionView? view = null;
        Assert.True(SpinWait.SpinUntil(() => (view = session.RefreshConversion()?.View)?.Predictions?.Count > 0, 5000), "文節が届いたら予測が出る");
        Assert.Equal("単位を取る", view?.Text);
        Assert.Equal("取ることができる", string.Join(",", view?.Predictions ?? []));

        // 予測を選んでいる間に結果が届いても、選んでいる候補はそのまま
        var tab = SessionFacadeTests.Type(session, "\t")[^1];
        Assert.Equal(0, tab.View?.SelectedPrediction);
        Assert.Equal(0, (session.RefreshConversion() ?? tab).View?.SelectedPrediction);
    }

    [Fact]
    public static void Refresh_DoesNothingWithoutComposition()
    {
        var converter = Slow();
        Assert.True(Session(converter).RefreshConversion() is null, "入力していなければ null");
    }

    /// <summary>
    /// 起動中の Mozc のように、<see cref="Start"/> まで答えず (null を返す)、起動したら <see cref="Changed"/> で知らせる変換エンジン。
    /// 答えないまま Space で候補を開くのは、変換エンジンが null を返したときだけ (答えを待つ時間は変換エンジンが決める)。
    /// </summary>
    private sealed class Starting : IConversionEngine
    {
        private volatile bool _started;

        public int Generation => _started ? 1 : 0;

        public event Action? Changed;

        public void Start()
        {
            _started = true;
            Changed?.Invoke();
        }

        public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel) =>
            Task.FromResult(_started ? Answer(hiragana) : null);

        public Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, CancellationToken cancel) =>
            Task.FromResult<IReadOnlyList<ConversionClause>?>(null);

        public string? Reading(string text) => null;

        public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => false;

        private static IReadOnlyList<ConversionClause> Answer(string reading) => reading switch
        {
            "たんいをとる" => [new ConversionClause("たんいを", "単位を"), new ConversionClause("とる", "取る")],
            "にほんごをかく" => [new ConversionClause("にほんごを", "日本語を"), new ConversionClause("かく", "書く")],
            _ => [new ConversionClause(reading, reading == "にほんご" ? "日本語" : reading + "!")],
        };
    }

    /// <summary>変換エンジンが答えないまま Space で候補を開く。</summary>
    private static (TestSession Session, Starting Engine) OpenWithoutAnswer(string typed)
    {
        var engine = new Starting();
        var session = Session(engine);
        SessionFacadeTests.Type(session, typed + " ");
        return (session, engine);
    }

    private static CompositionView? RefreshUntil(TestSession session, Func<CompositionView, bool> done)
    {
        CompositionView? view = null;
        SpinWait.SpinUntil(() => session.RefreshConversion()?.View is { } v && done(view = v), 5000);
        return view;
    }

    [Fact]
    public static void Refresh_ReplacesAnUntouchedOpenConversion()
    {
        // 3 文字以内の読みも同じ
        var (session, engine) = OpenWithoutAnswer("kyou");
        engine.Start();
        var view = RefreshUntil(session, v => v.Text == "きょう!");
        Assert.Equal("きょう!", view?.Text);
        Assert.True(view?.Converting == true, "候補を開いたまま");
    }

    [Fact]
    public static void Refresh_SplitsAnUntouchedConversionIntoTheArrivedClauses()
    {
        var (session, engine) = OpenWithoutAnswer("nihongowokaku");
        engine.Start();
        var view = RefreshUntil(session, v => v.Clauses is { Count: 2 });
        Assert.Equal("日本語を,書く", string.Join(",", view?.Clauses ?? []));
        Assert.Equal(0, view?.SelectedClause, "文節が増えても先頭を選ぶ");
    }

    [Fact]
    public static void Refresh_KeepsTheChosenCandidate_AndInsertsNewOnesAbove()
    {
        var (session, engine) = OpenWithoutAnswer("nihongo");
        // 候補を選び直す (↓)。ひらがな → カタカナ
        var moved = session.HandleKey(VirtualKeys.Down, null, false, false, false, false).View;
        var chosen = moved?.Text;
        Assert.True(chosen != "にほんご", $"選び直した: {chosen}");
        engine.Start();
        var view = RefreshUntil(session, v => v.Candidates is ["日本語", ..]);
        Assert.Equal(chosen, view?.Text, "選んでいる候補は変えない");
        Assert.Equal("日本語", view?.Candidates[0], "新しい候補は上に入る");
        Assert.Equal(view!.Candidates.ToList().IndexOf(chosen!), view.SelectedIndex);
    }

    /// <summary>変換エンジンの候補の一覧 (辞書だけの変換) に 候補1・候補2 が入る入力欄。</summary>
    private static TestSession SessionWithEngineList(IConversionEngine converter) =>
        new(() => new Settings { LiveConversion = true }, new MoreCandidatesConverter(converter, _ => ["候補1", "候補2"]), lateResults: true);

    [Fact]
    public static void Refresh_KeepsACandidateChosenFromTheEngineList()
    {
        // 文節を選んだときに取った変換エンジンの一覧の候補を選んでから答えが届いても、選んだ候補のまま (新しい候補が上に入って位置は変わる)
        var engine = new Starting();
        var session = SessionWithEngineList(engine);
        SessionFacadeTests.Type(session, "nihongo ");
        CompositionView? moved = null;
        for (var i = 0; i < 8 && moved?.Text != "候補2"; i++) moved = session.HandleKey(VirtualKeys.Down, null, false, false, false, false).View;
        Assert.Equal("候補2", moved?.Text, "変換エンジンの一覧の候補を選んだ: " + string.Join(",", moved?.Candidates ?? []));
        engine.Start();
        var view = RefreshUntil(session, v => v.Candidates is ["日本語", ..]);
        Assert.Equal("候補2", view?.Text, "選んでいる候補は変えない");
        Assert.Equal(view!.Candidates.ToList().IndexOf("候補2"), view.SelectedIndex);
    }

    [Fact]
    public static void Refresh_KeepsTheChosenCandidateOfAFixedClause()
    {
        // 変換エンジンが起動すると、開いている変換を作り直す。固定の文節 (uuid() の Replace) で選んだ候補も、一覧に残って選んだままになる
        var engine = new Starting();
        var session = SessionWithEngineList(engine);
        SessionFacadeTests.Type(session, "nihongo");
        session.HandleKey(VirtualKeys.Escape, null, false, false, false, false);
        session.HandleKey(VirtualKeys.Escape, null, false, false, false, false);
        SessionFacadeTests.Type(session, "uuid() ");
        var chosen = session.HandleKey(VirtualKeys.Down, null, false, false, false, false).View;
        Assert.True(chosen is { Converting: true, SelectedIndex: > 0 }, $"uuid() の候補を選んだ: {chosen?.Text} {chosen?.SelectedIndex}");
        engine.Start();
        var view = RefreshUntil(session, _ => true);
        Assert.True(view is not null, "変換エンジンが起動したら、開いている変換を作り直す");
        Assert.Equal(chosen!.Text, view?.Text, "選んだ候補のまま");
        Assert.Equal(view!.Candidates.ToList().IndexOf(chosen.Text), view.SelectedIndex, "選んだ候補が一覧にある");
        Assert.True(view.SelectedIndex >= 0, "選んだ候補が一覧から消えない");
    }

    [Fact]
    public static void ChosenCandidate_IsKept_WhenTheListIsOpenedAndTheClauseIsLeft()
    {
        // 文節の一覧を開いて (変換エンジンの一覧が入り、候補の位置が変わる) 候補を選び、別の文節に移って戻っても、選んだ候補のまま
        var converter = new ChangingAnswer { Clauses = [new("にほんごを", "日本語を"), new("かく", "書く")] };
        var session = SessionWithEngineList(converter);
        SessionFacadeTests.Type(session, "nihongowokaku ");
        CompositionView? moved = null;
        for (var i = 0; i < 8 && moved?.Clauses?[0] != "候補1"; i++) moved = session.HandleKey(VirtualKeys.Down, null, false, false, false, false).View;
        Assert.Equal("候補1", moved?.Clauses?[0], "最初の文節で変換エンジンの一覧の候補を選んだ: " + string.Join(",", moved?.Candidates ?? []));
        session.HandleKey(VirtualKeys.Right, null, false, false, false, false);
        session.HandleKey(VirtualKeys.Down, null, false, false, false, false);
        var back = session.HandleKey(VirtualKeys.Left, null, false, false, false, false).View;
        Assert.Equal("候補1", back?.Clauses?[0], "戻った文節は選んだ候補のまま");
        Assert.Equal(back!.Candidates.ToList().IndexOf("候補1"), back.SelectedIndex);
    }

    [Fact]
    public static void Refresh_DoesNotUndoAResizedClause()
    {
        var (session, engine) = OpenWithoutAnswer("tanniwotoru");
        var resized = session.HandleKey(VirtualKeys.Left, null, true, false, false, false).View;
        engine.Start();
        Assert.True(session.Conversion.Convert("たんいをとる", null, ConversionUse.Sentence, wait: true) is [_, _], "読み全体の結果が届く");
        Assert.True(session.RefreshConversion() is null, $"区切りを動かしたあとは置き換えない: {resized?.Text}");
    }

    private sealed class ChangingAnswer : TestConverter
    {
        private int _generation;

        public override int Generation => _generation;

        public IReadOnlyList<ConversionClause> Clauses
        {
            get;
            set
            {
                field = value;
                _generation++;
            }
        } = [];

        public override string? Convert(string hiragana, string? before) => string.Concat(Clauses.Select(c => c.Text));

        public override IReadOnlyList<ConversionClause>? ConvertClauses(string hiragana, string? before) => Clauses;
    }

    [Fact]
    public static void Refresh_AfterEnterOrFocusCommitDoesNotReviveTheFinishedInput()
    {
        foreach (var focusCommit in new[] { false, true })
        {
            var converter = new ChangingAnswer { Clauses = [new("にほんご", "日本語")] };
            var session = Session(converter);
            SessionFacadeTests.Type(session, "nihongo ");
            var committed = focusCommit ? session.CommitPending() : session.HandleKey(VirtualKeys.Return, null, false, false, false, false);
            Assert.Equal("日本語", string.Concat(committed.Commits.Select(c => c.Text)), $"確定: {focusCommit}");

            converter.Clauses = [new("にほんご", "二本語")];
            var arrived = session.Send(new ImeEvent.ConversionFinished());
            Assert.True(arrived.View is null && arrived.Commits.Count == 0, "確定後の答えで未確定入力を復活させず、二重に確定しない");

            converter.Clauses = [new("きょう", "今日")];
            var next = SessionFacadeTests.Type(session, "kyou ")[^1].View;
            Assert.Equal("今日", next?.Text, "次の入力は、新しい読みの変換になる");
            Assert.True(next?.Candidates.Contains("二本語") == false, "前の読みの候補を持ち越さない");
        }
    }

    [Fact]
    public static void Refresh_AfterEscapeOrDeletingAllTextDoesNotReviveCancelledInput()
    {
        foreach (var deleteAll in new[] { false, true })
        {
            var converter = new ChangingAnswer { Clauses = [new("にほんご", "日本語")] };
            var session = Session(converter);
            SessionFacadeTests.Type(session, "nihongo");
            if (deleteAll)
            {
                for (var i = 0; i < "nihongo".Length; i++) session.HandleKey(VirtualKeys.Back, null, false, false, false, false);
            }
            else session.HandleKey(VirtualKeys.Escape, null, false, false, false, false);

            converter.Clauses = [new("にほんご", "二本語")];
            var arrived = session.Send(new ImeEvent.ConversionFinished());
            Assert.True(arrived.View is null && arrived.Commits.Count == 0, $"取り消した入力を後から表示・確定しない: {deleteAll}");
            Assert.True(!session.IsComposing, "入力は終わっている");
        }
    }

    [Fact]
    public static void Refresh_DoesNotReplaceTheClausesAfterMovingToAnotherClause()
    {
        foreach (var startWithRight in new[] { false, true })
        {
            var converter = new ChangingAnswer { Clauses = [new("さめを", "サメを"), new("とる", "取る")] };
            var session = Session(converter);
            SessionFacadeTests.Type(session, "samewotoru");
            if (!startWithRight) session.HandleKey(VirtualKeys.Space, null, false, false, false, false);
            var view = session.HandleKey(startWithRight ? VirtualKeys.Right : VirtualKeys.Left, null, false, false, false, false).View;
            Assert.Equal(0, view?.SelectedClause, "先頭の文節を選ぶ");
            converter.Clauses = [new("さ", "差"), new("めを", "目を"), new("とる", "取る")];
            Assert.True(session.RefreshConversion() is null, "選んでいる文節がずれるので置き換えない");
        }
    }

    [Fact]
    public static void Refresh_DoesNotUndoSplittingTheWholeSentence()
    {
        // 英日の区切りの案を候補にした文全体の文節を ← で分けたら、届いた答えで文全体の文節に戻さない (issue #1737)
        var converter = new ChangingAnswer { Clauses = [new("と", "と")] };
        var session = Session(converter);
        SessionFacadeTests.Type(session, "botto ");
        var split = session.HandleKey(VirtualKeys.Left, null, false, false, false, false).View;
        Assert.Equal("bot,と", string.Join(",", split?.Clauses ?? []));
        converter.Clauses = [new("と", "戸")];
        Assert.True(session.RefreshConversion() is null, "分けた文節を置き換えない");
    }

    [Fact]
    public static void Refresh_DoesNotReplaceTheWholeSentenceAfterChoosingAnAlternative()
    {
        // 文全体の文節で案を選び直したあとに届いた答えで作り直すと、選んだ文が新しい案に無くなり、その案の文節に分けられなくなる (issue #1737)
        var converter = new ChangingAnswer { Clauses = [new("と", "と")] };
        var session = Session(converter);
        SessionFacadeTests.Type(session, "botto ");
        var chosen = SessionFacadeTests.Type(session, " ")[^1].View;
        Assert.True(chosen?.Clauses is [var text] && text != "botと", string.Join(",", chosen?.Clauses ?? []));
        converter.Clauses = [new("と", "戸")];
        Assert.True(session.RefreshConversion() is null, "選び直した文全体の文節を置き換えない");
    }

    [Fact]
    public static void Refresh_ReturningToTheFirstClauseAllowsNewSegmentation()
    {
        foreach (var key in new[] { VirtualKeys.Space, VirtualKeys.Convert, VirtualKeys.Right, VirtualKeys.Down })
        {
            var converter = new ChangingAnswer { Clauses = [new("にほんごを", "日本語を"), new("かく", "書く")] };
            var session = Session(converter);
            SessionFacadeTests.Type(session, "nihongowokaku");
            var opened = session.HandleKey(key, null, false, false, false, false).View;
            Assert.Equal("日本語を,書く", string.Join(",", opened?.Clauses ?? []), $"変換開始: {key}");
            Assert.Equal(0, opened?.SelectedClause, $"先頭の文節を選ぶ: {key}");
            if (key == VirtualKeys.Space)
            {
                session.HandleKey(VirtualKeys.Right, null, false, false, false, false);
                session.HandleKey(VirtualKeys.Left, null, false, false, false, false);
            }
            converter.Clauses = [new("にほん", "日本"), new("ごを", "語を"), new("かく", "書く")];
            var view = session.RefreshConversion()?.View;
            Assert.Equal("日本,語を,書く", string.Join(",", view?.Clauses ?? []), $"新しい区切り: {key}");
            Assert.Equal(0, view?.SelectedClause, $"新しい先頭の文節: {key}");
        }
    }

    [Fact]
    public static void Refresh_SelectsTheLastClauseWhenTheSettingIsOn()
    {
        var converter = new ChangingAnswer { Clauses = [new("にほんごを", "日本語を"), new("かく", "書く")] };
        var session = new TestSession(() => new Settings { LiveConversion = true, ConversionStartsAtLastClause = true }, converter);
        SessionFacadeTests.Type(session, "nihongowokaku");
        var opened = session.HandleKey(VirtualKeys.Space, null, false, false, false, false).View;
        Assert.Equal(1, opened?.SelectedClause, "最後の文節を選ぶ");
        converter.Clauses = [new("にほん", "日本"), new("ごを", "語を"), new("かく", "書く")];
        var view = session.RefreshConversion()?.View;
        Assert.Equal("日本,語を,書く", string.Join(",", view?.Clauses ?? []), "最後の文節を選んだままなら区切りを置き換える");
        Assert.Equal(2, view?.SelectedClause, "新しい最後の文節");
    }

    [Fact]
    public static void Refresh_DoesNotReplaceTheClausesAfterChoosingACandidate()
    {
        foreach (var key in new[] { VirtualKeys.Space, VirtualKeys.Up })
        {
            var converter = new ChangingAnswer { Clauses = [new("にほんごを", "日本語を"), new("かく", "書く")] };
            var session = Session(converter);
            SessionFacadeTests.Type(session, "nihongowokaku");
            var view = session.HandleKey(key, null, false, false, false, false).View;
            if (key == VirtualKeys.Space) view = session.HandleKey(VirtualKeys.Down, null, false, false, false, false).View;
            Assert.Equal(0, view?.SelectedClause, "先頭の文節を選ぶ");
            Assert.True(view?.Clauses is [var first, "書く"] && first != "日本語を", "先頭の文節の候補を選び直す");
            converter.Clauses = [new("にほん", "日本"), new("ごを", "語を"), new("かく", "書く")];
            Assert.True(session.RefreshConversion() is null, "選び直した候補を残す");
        }
    }

    [Fact]
    public static void Space_WaitsForTheAnswer()
    {
        // 待つ時間は変換エンジンが決める (HybridConverter の予算)。入力欄は答えるまで待つ
        var session = Session(Slow());
        SessionFacadeTests.Type(session, "nihongo");
        Assert.Equal("日本語", SessionFacadeTests.Type(session, " ")[^1].View?.Text);
    }

    [Fact]
    public static void Live_CancelsTheRequestsOfEarlierKeys()
    {
        // 打鍵ごとの読みの依頼は、次の打鍵で要らなくなる。答えていない依頼を取り消して、変換エンジン (Zenzai の生成) を空ける
        var cancelled = new System.Collections.Concurrent.ConcurrentBag<string>();
        var session = Session(new Unanswering(cancelled));
        SessionFacadeTests.Type(session, "nihongo");
        Assert.True(cancelled.Any(r => r != "にほんご"), "前の打鍵の読みを取り消す: " + string.Join(",", cancelled));
        Assert.DoesNotContain("にほんご", cancelled);
    }

    [Fact]
    public static void Live_MultiSegmentEnglishMiddle_DoesNotCancelOtherSegmentsInSamePass()
    {
        // 英単語を挟んで日本語区間が複数ある文 (例: まあ、BingよりGoogleなのは…) でも、1 回の表示更新の中で区間どうしが互いの進行中推論を取り消さない
        var cancelled = new System.Collections.Concurrent.ConcurrentBag<string>();
        var session = Session(new Unanswering(cancelled));
        SessionFacadeTests.Type(session, "maa,bingyorigoogle");
        cancelled.Clear();
        SessionFacadeTests.Type(session, "nanoha");
        Assert.DoesNotContain("まあ、", cancelled);
        Assert.DoesNotContain("より", cancelled);
        Assert.DoesNotContain("なのは", cancelled);
    }

    /// <summary>取り消されるまで答えず、取り消された読みを cancelled に入れる変換エンジン。</summary>
    private sealed class Unanswering(System.Collections.Concurrent.ConcurrentBag<string> cancelled) : IConversionEngine
    {
        // 取り消しの時点で、取り消す側のスレッドで記録する。async メソッドで Task.Delay を取り消して待つと、続きがその場で走って
        // 記録する登録を先に破棄し、記録しないことがある
        public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel)
        {
            var answer = new TaskCompletionSource<IReadOnlyList<ConversionClause>?>();
            cancel.Register(() =>
            {
                cancelled.Add(hiragana);
                answer.TrySetCanceled(cancel);
            });
            return answer.Task;
        }

        public Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, CancellationToken cancel) =>
            Task.FromResult<IReadOnlyList<ConversionClause>?>(null);

        public string? Reading(string text) => null;

        public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => false;
    }

    [Fact]
    public static void WithoutEnable_WaitsForTheAnswer()
    {
        // --repro・--self-test: 結果を受け取る経路が無いので、打鍵ごとに答えを待つ
        var converter = Slow();
        var session = new TestSession(() => new Settings { LiveConversion = true }, converter);
        Assert.Equal("日本語", SessionFacadeTests.Type(session, "nihongo")[^1].View?.Text);
    }

    private sealed class HoldingConverter(string held, ManualResetEventSlim hold) : IConversionEngine
    {
        public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel) =>
            Task.Run<IReadOnlyList<ConversionClause>?>(() =>
            {
                if (hiragana == held) hold.Wait(cancel);
                return hiragana switch
                {
                    "おちる" => null,
                    "おそくきた" => [new("おそくきた", "遅く来た") { Candidates = ["遅く来た"] }],
                    _ => [new(hiragana, hiragana) { Candidates = [hiragana] }],
                };
            }, cancel);

        public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => true;

        public string? Reading(string text) => null;
    }

    [Fact]
    public static void AsyncEngine_ShowsKanaUntilTheAnswer()
    {
        using var hold = new ManualResetEventSlim();
        var engine = new HoldingConverter("おそくきた", hold);
        var session = Session(engine);
        Assert.Equal("おそくきた", SessionFacadeTests.Type(session, "osokukita")[^1].View?.Text);
        hold.Set();
        Assert.True(SpinWait.SpinUntil(() => session.RefreshConversion()?.View?.Text == "遅く来た", 5000), "届いたら表示が更新される");
    }

    [Fact]
    public static void Service_AnswersFromTheCacheWhileTheEngineIsBusy()
    {
        // 変換エンジンの応答を待っている間に再描画しても、届いている答えが読めないとかなに戻って、表示が 漢字 → かな と揺れる
        using var hold = new ManualResetEventSlim();
        var engine = new HoldingConverter("おそい", hold);
        using var service = new ConversionService(engine);
        Assert.Equal("あ", Ask(service, "あ", true)?[0].Text, "起動して答える");

        Assert.True(Ask(service, "おそい", false) is null, "遅い読みは待たない");
        var answer = Ask(service, "あ", false);
        Assert.Equal("あ", answer?[0].Text, "変換エンジンの応答を待っている間も、届いている答えを読める");
        Assert.True(answer?[0].Candidates?.Count > 0, "候補も読める");
        hold.Set();
    }

    [Fact]
    public static void Service_ReportsAnswers_ButNotFailures()
    {
        using var hold = new ManualResetEventSlim();
        var engine = new HoldingConverter("あ", hold);
        using var service = new ConversionService(engine);
        var notified = 0;
        service.ResultReady += () => Interlocked.Increment(ref notified);

        Assert.True(Ask(service, "あ", false) is null, "控えが無ければ待たない (変換エンジンは答えずに止まっている)");
        hold.Set();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref notified) >= 1, 5000), "答えが届いたら知らせる");
        Assert.Equal("あ", Ask(service, "あ", false)?[0].Text);

        // 失敗は知らせない (再描画が同じ要求を繰り返さない)。答えが出るまで待ってから数える
        var before = Volatile.Read(ref notified);
        Assert.True(Ask(service, "おちる", true) is null, "落ちる読み");
        Assert.Equal(before, Volatile.Read(ref notified));
    }

    [Fact]
    public static void Service_GenerationChangingWhileAnswering_ConvertsAgain()
    {
        // 答えている間に変換エンジンの世代が変わる (ユーザー辞書が届く) と、答えを待つ変換が null を返していた
        // (RuntimeTests.MissingZenzai_ConvertsWithInProcessMozc が負荷の高いときに落ちた)
        var converter = new ChangingWhileAnswering();
        using var service = new ConversionService(converter);
        Assert.Equal("今日", Ask(service, "きょう", true)?[0].Text);
        Assert.Equal(2, converter.Calls);
    }

    /// <summary>最初の答えを返すときに世代が変わる変換エンジン。</summary>
    private sealed class ChangingWhileAnswering : SyncConverter
    {
        private int _generation;

        public int Calls { get; private set; }

        public override int Generation => _generation;

        public override IReadOnlyList<ConversionClause>? Convert(string hiragana, string? before)
        {
            if (Calls++ == 0) _generation++;
            return [new ConversionClause(hiragana, "今日")];
        }
    }

    private static IReadOnlyList<ConversionClause>? Ask(ConversionService service, string reading, bool wait) =>
        service.Convert(reading, null, ConversionUse.Standalone, wait);
}
