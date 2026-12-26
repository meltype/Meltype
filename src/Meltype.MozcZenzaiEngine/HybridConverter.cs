// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Engines;
using Meltype.Libraries.Chars;

namespace Meltype.MozcZenzaiEngine;

/// <summary>
/// Mozc と Zenzai を組み合わせた、全 OS で使う変換エンジン (#1740)。
/// 文の変換は、Zenzai が使えればその答えを Mozc の文節ごとの候補で作って返し、使えない・作れなければ Mozc の答えを返す。Mozc が使えなければ変換しない (かなのまま)。
/// 組み立ては Meltype.Core の MeltypeRuntime.CreateConverter。
/// </summary>
/// <param name="isEnglishWord">Zenzai の答えの英字の並びが知っている英単語か (<see cref="ZenzaiConverter.IsPlausible"/>)。英単語の知識は Meltype.Core が持つ。</param>
/// <param name="budget">1 回の変換で Mozc・Zenzai の答えを待つ上限 (<see cref="DefaultBudget"/>)。</param>
public sealed class HybridConverter(MozcConverter mozc, Func<string, bool> isEnglishWord, Func<ZenzaiConverter?>? zenzai = null, TimeProvider? time = null, TimeSpan? budget = null) : IConversionEngine
{
    /// <summary>
    /// 1 回の変換で答えを待つ上限。Space はこの長さまで待つ。TSF の DLL の応答期限 (800ms) より短くする。
    /// 間に合わない Zenzai はあきらめて Mozc の答えにし、遅かったので Zenzai をしばらく休ませる (<see cref="ZenzaiConverter.Pause"/>)。
    /// 起動中で間に合わない Mozc は、その要求が答えるまで次の要求を待たない。1 回の Space で読みを何回か変換しても、待つのは上限 1 回分ほどになる。
    /// CPU だけで計算する遅い PC では長い文がいつも Mozc の答えになるが、Space で待たせない方を選んだ。
    /// </summary>
    internal static readonly TimeSpan DefaultBudget = TimeSpan.FromMilliseconds(400);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _budget = budget ?? DefaultBudget;
    private readonly object _gate = new();
    // 上限までに答えなかった Mozc の要求 (起動を待っている)。答えるまでは次の要求を待たない
    private Task? _mozcStarting;
    private ZenzaiConverter? _subscribedZenzai;
    private (int Mozc, bool MozcStarting, ZenzaiConverter? Zenzai, bool CanAnswer) _state;
    private int _generation;

    /// <summary>Mozc (mozc_server) があるか (起動できるかは使ってみるまで分からない)。</summary>
    public bool MozcInstalled => mozc.IsInstalled;

    public event Action? Changed;

    /// <summary>Mozc (mozc_server) を裏で起動しておく (最初の変換を待たせない)。</summary>
    public void WarmUp()
    {
        if (mozc.IsInstalled) mozc.WarmUp();
    }

    public int Generation
    {
        get
        {
            var z = Usable();
            // Mozc の起動を待っている間の答えは、Mozc で確かめていない Zenzai の答え。Mozc が答えたら変える (起動中も Mozc の IsAvailable は変わらない)
            var mozcStarting = Volatile.Read(ref _mozcStarting) is { IsCompleted: false };
            var state = (mozc.Generation, mozcStarting, z, z?.CanAnswer ?? false);
            lock (_gate)
            {
                if (state != _state)
                {
                    _state = state;
                    _generation++;
                }
                return _generation;
            }
        }
    }

    /// <summary>文の変換。Zenzai・Mozc のどちらが答えるかで、答えの作り方を変える (中の switch の腕ごとのコメント)。</summary>
    public async Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel)
    {
        // Zenzai と Mozc に同時に頼む。Mozc の答えを待ってから頼むと、起動中の Mozc が上限を使い切ったとき、Zenzai は締め切りを過ぎた要求を遅かったと数えて休む
        var z = Usable();
        if (z is not null) Subscribe(z);
        using var late = new CancellationTokenSource(_budget, _time);
        var zenzaiAnswer = z?.AnswerAsync(hiragana, before, late.Token, cancel) ?? Task.FromResult<string?>(null);
        var segments = await Mozc(() => mozc.Segments(hiragana), late.Token).ConfigureAwait(false);
        var answer = await zenzaiAnswer.ConfigureAwait(false);
        // 「答えた」で分ける。Zenzai・Mozc が使えても、上限までに答えなければ使えないのと同じ
        return (answer, segments) switch
        {
            // どちらも答えない (Mozc が起動中・落ちた・無い、Zenzai が OFF・起動中・休んでいる): かなのまま
            (null, null) => null,
            // Mozc だけ: Mozc の答え
            (null, { } mozcOnly) => MozcAnswer(mozcOnly),
            // Zenzai だけ (Mozc が起動中・落ちた): かなのままだと壊れて見えるので、Mozc の候補で確かめずに読み全体を 1 つの文節で出す。
            // 漢字は確かめられない (#3007 のハルシネーションも出る) ので、かなが読みと合う答え (IsPlausible) だけにする。
            // Mozc の起動を待っている間は Generation が違うので、Mozc が答えたら控えを捨てて、確かめた答えに作り直す
            ({ } unverified, null) => ZenzaiConverter.IsPlausible(hiragana, unverified, isEnglishWord) ? [new ConversionClause(hiragana, unverified, Zenzai: true)] : null,
            // 両方: Zenzai の答えを Mozc の候補で作れれば使う (VerifiedAnswer)。作れなければ Mozc の答え
            ({ } verified, { } both) => VerifiedAnswer(hiragana, verified, both) ?? MozcAnswer(both),
        };
    }

    private static List<ConversionClause> MozcAnswer(IReadOnlyList<(ConversionClause Clause, IReadOnlyList<string> Candidates)> segments) =>
        [.. segments.Select(s => s.Clause with { Candidates = s.Candidates })];

    /// <summary>
    /// Zenzai の答えは、Mozc の文節ごとの候補でつなげて作れるときだけ、その文節に分けて使う (<see cref="MozcConverter.BuildNow"/>)。
    /// 作れない答え (モデルが読みに無いものを続けた・読みを英字に書き換えた: はーどうぇ → ハードウェアウェア、ざい → Zei) は使わない。
    /// 読みのままの答え (python + なら、になってしまう、先生に質問を + した) も、Mozc の候補 (かなのまま) で作れれば使う (#1975)。
    /// Mozc がユーザー辞書の語を含む候補にした文節 (しのが → 紫乃が、とった → 撮った) は、Zenzai の答えで置き換えない (Mozc のコストで選んだ登録語を優先する)。
    /// その文節を Mozc の答えのままにして Zenzai の答えを作れなければ null。
    /// </summary>
    private List<ConversionClause>? VerifiedAnswer(string hiragana, string answer, IReadOnlyList<(ConversionClause Clause, IReadOnlyList<string> Candidates)> segments)
    {
        var built = Build(mozc, hiragana, answer, segments);
        if (built is null && DropUntypedReading(mozc, hiragana, answer, isEnglishWord) is { } dropped) built = Build(mozc, hiragana, dropped, segments);
        return built?.Select(c => DropUntypedSentenceEnd(c) with { Zenzai = true }).ToList();
    }

    /// <summary>Zenzai の答え answer を Mozc の文節ごとの候補で作った文節 (<see cref="ConvertAsync"/>)。作れなければ null。segments は読み全体を Mozc が変換した文節。</summary>
    internal static IReadOnlyList<ConversionClause>? Build(MozcConverter mozc, string hiragana, string answer, IReadOnlyList<(ConversionClause Clause, IReadOnlyList<string> Candidates)> segments)
    {
        if (!segments.Any(s => s.Clause.UserWord)) return mozc.BuildNow(hiragana, answer, segments);
        // 登録語の文節は登録語だけで作れるか試すが、文節の候補は Mozc の一覧のまま返す
        var kept = segments.Select(s => s.Clause.UserWord ? (s.Clause, (IReadOnlyList<string>)[s.Clause.Text]) : s).ToList();
        return MozcConverter.Align(kept, answer)?.Select((c, i) => c with { Candidates = segments[i].Candidates }).ToList();
    }

    /// <summary>
    /// Zenzai が選んだ候補の終わりに打っていない文末の記号があり、それを除いた候補もあれば、除いた候補にする (どうする → どうする？ は どうする に)。
    /// Mozc の辞書には、同じ読みで文末の記号の付いた語 (どうする？・東京!) もある。語の途中の記号と . - は、表記の一部 (ジョン・レノン、ワシントンD.C.、RPG-7) なので除かない。
    /// Mozc の 1 番目の候補は、辞書でいちばん使われる表記なのでそのまま。
    /// </summary>
    private static ConversionClause DropUntypedSentenceEnd(ConversionClause clause)
    {
        if (SentenceEnds.Contains(clause.Reading[^1])) return clause;
        var candidates = (clause.Candidates ?? []).Select(c => TextChars.NormalizeHalfWidth(c, clause.Reading)).ToList();
        var plain = clause.Text.AsSpan().TrimEnd(SentenceEnds).ToString();
        return candidates.FirstOrDefault() != clause.Text && candidates.Contains(plain) ? clause with { Text = plain } : clause;
    }

    private const string SentenceEnds = "？?！!。、…";

    public async Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, CancellationToken cancel)
    {
        using var late = new CancellationTokenSource(_budget, _time);
        return await Mozc(() => mozc.Convert(hiragana, before), late.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Mozc に頼んだ答え。起動している間 (数秒) は答えないので、late を過ぎたら待つのをやめて null にする (Mozc の要求は取り消せない)。
    /// 起動を待っていた要求が後から答えたら、Mozc が起動したので <see cref="Changed"/> で知らせる (かなのまま見せている変換を作り直させる)。
    /// </summary>
    private async Task<T?> Mozc<T>(Func<T?> request, CancellationToken late) where T : class
    {
        if (Volatile.Read(ref _mozcStarting) is { IsCompleted: false }) return null;
        var task = Task.Run(request, CancellationToken.None);
        try
        {
            return await task.WaitAsync(late).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (late.IsCancellationRequested)
        {
            // 起動中かは要求そのもので見る。知らせる継続を入れると、知らせを受けて頼み直した変換が、継続が終わる前なので起動中と見て null を返す
            Volatile.Write(ref _mozcStarting, task);
            _ = task.ContinueWith(answered => { if (answered.Result is not null) Changed?.Invoke(); },
                CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            return null;
        }
    }

    /// <summary>
    /// Mozc の候補で作れなかった Zenzai の答えが、まだ打っていない読みまで補っていれば (にゅうりょ → 入力、せっていをへんこ → 設定を変更)、最後の漢字の並びを打った読みのかなに戻した答え (issue #1511)。補っていなければ null。
    /// 漢字は読みの何文字にも当たるので、<see cref="ZenzaiConverter.IsPlausible"/> では分からない。
    /// Mozc の候補で作れる答えは、逆変換の読みが打った読みより長くても正しい (ぶんぴ → 分泌 の逆変換は ぶんぴつ) ので、作れなかった答えにだけ使う。
    /// </summary>
    internal static string? DropUntypedReading(MozcConverter mozc, string hiragana, string answer, Func<string, bool> isEnglishWord)
    {
        // かなが読みと合わない答えは、ここでは直さない (Mozc の候補で作れなければ使わない)
        if (!ZenzaiConverter.IsPlausible(hiragana, answer, isEnglishWord) || mozc.Reading(answer) is not { } reading
            || reading.Length <= hiragana.Length || !reading.StartsWith(hiragana, StringComparison.Ordinal)) return null;
        var head = answer[..(answer.AsSpan().LastIndexOfAnyInRange('ぁ', 'ヿ') + 1)];
        return mozc.Reading(head) is { } typed && hiragana.StartsWith(typed, StringComparison.Ordinal) ? head + hiragana[typed.Length..] : hiragana;
    }

    // ZenzaiHolder が Zenzai を作り直すので、今の Zenzai にだけつなぐ
    private void Subscribe(ZenzaiConverter z)
    {
        lock (_gate)
        {
            if (ReferenceEquals(z, _subscribedZenzai)) return;
            if (_subscribedZenzai is not null) _subscribedZenzai.Started -= OnZenzaiStarted;
            _subscribedZenzai = z;
            z.Started += OnZenzaiStarted;
        }
    }

    private void OnZenzaiStarted() => Changed?.Invoke();

    private ZenzaiConverter? Usable() => zenzai?.Invoke() is { IsAvailable: true } z ? z : null;

    public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => mozc.SetUserDictionary(words);

    /// <summary>文全体の候補は Mozc だけに頼む (Zenzai の答えは 1 つ)。</summary>
    public bool HasSentences => mozc.HasSentences;

    /// <summary>文全体の候補。<see cref="LookupAsync"/> と同じく、待つのは上限まで。</summary>
    public async Task<IReadOnlyList<IReadOnlyList<ConversionClause>>?> SentencesAsync(string hiragana, int max, CancellationToken cancel)
    {
        using var late = new CancellationTokenSource(_budget, _time);
        return await Mozc(() => mozc.Sentences(hiragana, max), late.Token).ConfigureAwait(false);
    }

    /// <summary>かなだけならそのまま (カタカナはひらがなに)。漢字を含めば Mozc の逆変換。</summary>
    public string? Reading(string text) => mozc.Reading(text);
}
