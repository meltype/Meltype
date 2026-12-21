// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion.Engines;

namespace Meltype.Conversion;

/// <summary>Composition が変換エンジンに頼む用途。</summary>
internal enum ConversionUse
{
    /// <summary>本命の文 (区切りの 1 番目の案) と、文節の区切りを変えた読み。</summary>
    Sentence,

    /// <summary>英日の区切りの 2 番目以降の案。</summary>
    Alternative,

    /// <summary>その読みだけの変換 (前の文脈なし)。文節の候補に足す答えと、答えの一覧を持たない文節の候補の一覧に使う。</summary>
    Standalone,
}

/// <summary>
/// Composition と変換エンジンの間に置く変換サービス。変換エンジンは答えるまで待つので、ワーカーで頼み、答えを控える。
/// 本命の文は <see cref="IKanjiConverter.Convert"/>、ほかの用途は <see cref="IKanjiConverter.Lookup"/> に頼む。
/// どちらも最後に頼まれた 1 件だけを処理する (<see cref="LatestRequestWorker{TRequest}"/>)。
/// 控えは変換エンジンの <see cref="IKanjiConverter.Generation"/> が同じ間だけ使う。
/// </summary>
internal sealed class ConversionService : IDisposable
{
    private readonly IKanjiConverter _converter;
    private readonly Answers _sentences;
    private readonly Answers _lookups;

    /// <param name="inline">ワーカーを使わず、問い合わせたスレッドで変換エンジンに頼む (答えを同期で返す偽の変換エンジンのテスト用。待つ時刻は使わず、答えを知らせない)。</param>
    public ConversionService(IKanjiConverter converter, bool inline = false)
    {
        _converter = converter;
        _sentences = new Answers(this, converter.Convert, inline);
        _lookups = new Answers(this, converter.Lookup, inline);
        converter.Changed += Notify;
    }

    /// <summary>
    /// 待つ時刻 (Deadline) の後に答えを控えた (または変換エンジンの答えが変わりうるようになった)。ワーカーのスレッドで呼ぶ。
    /// 受け取った側は入力スレッドに移して RefreshConversion を呼ぶ。答えを渡さないので、古い読みの答えは表示に使われない。
    /// </summary>
    public event Action? ResultReady;

    /// <summary>読みを文節に区切って変換する (待つのは deadline まで)。変換できなければ (変換エンジンが使えない・deadline までに答えが無い) null。</summary>
    public IReadOnlyList<ConversionClause>? Convert(string kana, string? before, ConversionUse use, Deadline deadline) =>
        For(use).Get(Request(kana, before), deadline);

    /// <summary>
    /// 答えを後から受け取れるフロントで、打っている間に見せる答えの問い合わせ。待たない。
    /// cachedOnly なら変換エンジンには頼まず、控えにある答えだけを見る。reading の問い合わせに答えがあったかは <see cref="LiveQuery.Outcome"/>。
    /// </summary>
    public LiveQuery Live(string reading, bool cachedOnly) => new(this, reading, cachedOnly);

    public void Dispose()
    {
        _converter.Changed -= Notify;
        _sentences.Dispose();
        _lookups.Dispose();
    }

    private void Notify() => ResultReady?.Invoke();

    private Answers For(ConversionUse use) => use switch
    {
        ConversionUse.Sentence => _sentences,
        ConversionUse.Alternative or ConversionUse.Standalone => _lookups,
        var other => throw new InvalidOperationException($"不明な ConversionUse: {other}"),
    };

    private static Key Request(string kana, string? before) => new(kana, string.IsNullOrEmpty(before) ? null : before);

    private readonly record struct Key(string Reading, string? Before);

    /// <summary>1 つの変換 (文の変換か辞書を引く変換) の、ワーカーと控え。</summary>
    private sealed class Answers : IDisposable
    {
        // 1 回の表示で要る要求より少ないと、答えが届くたびに作り直しても控えが足りず、再描画が終わらない
        private const int MaxCache = 512;

        private readonly ConversionService _owner;
        private readonly Func<string, string?, IReadOnlyList<ConversionClause>?> _convert;
        private readonly object _gate = new();
        private readonly Dictionary<Key, (int Generation, IReadOnlyList<ConversionClause> Answer)> _answers = [];
        // null なら問い合わせたスレッドで頼む
        private readonly LatestRequestWorker<Key>? _worker;

        public Answers(ConversionService owner, Func<string, string?, IReadOnlyList<ConversionClause>?> convert, bool inline)
        {
            _owner = owner;
            _convert = convert;
            _worker = inline ? null : new LatestRequestWorker<Key>(request => Process(request, notify: true));
        }

        public IReadOnlyList<ConversionClause>? Get(Key request, Deadline deadline)
        {
            if (request.Reading.Length == 0) return null;
            while (true)
            {
                if (Cached(request) is { } cached) return cached.Answer;
                if (_worker is null) Process(request, notify: false);
                else if (!_worker.SubmitAndWait(request, deadline)) return null;
                // 答えが無い・処理する前に後の要求に上書きされた
                if (Cached(request, anyGeneration: true) is not { } answered) return null;
                if (answered.Generation == _owner._converter.Generation) return answered.Answer;
                // 答えている間に世代が変わった (Zenzai が起動した・ユーザー辞書を入れ替えた) ので、頼み直す
            }
        }

        public IReadOnlyList<ConversionClause>? Peek(Key request) => Cached(request)?.Answer;

        public void Dispose() => _worker?.Dispose();

        private (int Generation, IReadOnlyList<ConversionClause> Answer)? Cached(Key request, bool anyGeneration = false)
        {
            var generation = _owner._converter.Generation;
            lock (_gate)
                return _answers.TryGetValue(request, out var known) && (anyGeneration || known.Generation == generation) ? known : null;
        }

        private void Process(Key request, bool notify)
        {
            // 世代は頼む前に読む。答えている間に変わったら、その答えは控えから使わない
            var generation = _owner._converter.Generation;
            // 答えが無い (変換エンジンが使えない・起動し直している) ときは控えず、知らせない。知らせると、再描画が同じ要求を出して失敗のたびに繰り返す。
            // 控えると、起動し直した後もその読みはかなのまま
            if (_convert(request.Reading, request.Before) is not { } answer) return;
            lock (_gate)
            {
                if (_answers.Count >= MaxCache) _answers.Clear();
                _answers[request] = (generation, answer);
            }
            if (notify) _owner.Notify();
        }
    }

    /// <summary><see cref="Live"/> の問い合わせ。1 回の文節の組み立ての中だけで使う。</summary>
    internal sealed class LiveQuery(ConversionService service, string reading, bool cachedOnly)
    {
        /// <summary>読み全体 (reading) の問い合わせの結果。答えを直す処理がほかの読みを頼んでも、その結果では決めない。</summary>
        public LiveOutcome Outcome { get; private set; } = LiveOutcome.NotAsked;

        public IReadOnlyList<ConversionClause>? Convert(string kana, string? before, ConversionUse use)
        {
            var answers = service.For(use);
            var request = Request(kana, before);
            var answer = cachedOnly ? answers.Peek(request) : answers.Get(request, Deadline.Expired);
            if (kana == reading && Outcome != LiveOutcome.Answered) Outcome = answer is null ? LiveOutcome.Missed : LiveOutcome.Answered;
            return answer;
        }
    }
}

/// <summary><see cref="ConversionService.LiveQuery"/> の、読み全体の問い合わせの結果。</summary>
internal enum LiveOutcome
{
    /// <summary>読み全体を 1 つの問い合わせにしなかった (打った英字・記号で区切った読み)。</summary>
    NotAsked,
    Answered,
    Missed,
}
