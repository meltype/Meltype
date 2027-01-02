// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Engines;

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
/// Composition と変換エンジンの間に置く変換サービス。Meltype.Core で変換エンジンを持つのはこれだけ。変換エンジンに頼んだ答え (Task) を読みごとに控える。
/// 本命の文は <see cref="IConversionEngine.ConvertAsync"/>、ほかの用途は <see cref="IConversionEngine.LookupAsync"/> に頼む。
/// 控えは変換エンジンの <see cref="IConversionEngine.Generation"/> が同じ間だけ使う。
/// </summary>
internal sealed class ConversionService : IDisposable
{
    private readonly IConversionEngine _converter;
    private readonly ChangeSubscription _subscription;
    private readonly Answers _sentences;
    private readonly Answers _lookups;

    public ConversionService(IConversionEngine converter)
    {
        _converter = converter;
        _sentences = new Answers(this, converter.ConvertAsync, cancelsStale: true);
        _lookups = new Answers(this, converter.LookupAsync, cancelsStale: false);
        _subscription = new ChangeSubscription(converter, this);
    }

    // 共有するエンジンから、閉じた入力欄の変換結果や通知先を引き留めない。
    private sealed class ChangeSubscription
    {
        private readonly WeakReference<ConversionService> _target;
        private IConversionEngine? _source;

        public ChangeSubscription(IConversionEngine source, ConversionService target)
        {
            _target = new(target);
            _source = source;
            source.Changed += OnChanged;
        }

        private void OnChanged()
        {
            if (_target.TryGetTarget(out var service)) service.Notify();
            else Detach();
        }

        public void Detach()
        {
            if (Interlocked.Exchange(ref _source, null) is { } source) source.Changed -= OnChanged;
        }
    }

    /// <summary>
    /// 待たなかった問い合わせの答えを控えた (または変換エンジンが答えられるようになった)。変換エンジンのスレッドで呼ぶ。
    /// 受け取った側は入力スレッドに移して RefreshConversion を呼ぶ。答えを渡さないので、古い読みの答えは表示に使われない。
    /// </summary>
    public event Action? ResultReady;

    /// <summary>
    /// 読みを文節に区切って変換する。wait なら答えるまで待つ (待つ上限は変換エンジンが決める)。待たないなら、控えに無ければ頼んで null。
    /// 変換できなければ (変換エンジンが使えない・答えない) null。
    /// </summary>
    public IReadOnlyList<ConversionClause>? Convert(string kana, string? before, ConversionUse use, bool wait) =>
        For(use).Get(Request(kana, before), wait);

    /// <summary>読み kana が今の世代の本命の変換の控えにすでに届いているか (ライブ変換の AnsweredHead で未到着の読みの組み立てを省く)。</summary>
    public bool HasCachedSentence(string kana, string? before) => _sentences.Peek(Request(kana, before)) is not null;

    /// <summary>
    /// 1 回の表示更新の区間を開く。複数の日本語区間 (英単語を挟む文) や予測・確定表示の参照を 1 つのラウンドにまとめ、
    /// 区間どうしが互いの進行中 Zenzai 推論を取り消し合うのを防ぐ。閉じるときに、このラウンドで頼まれなかった古い進行中要求だけを取り消す。
    /// </summary>
    public LivePassScope BeginLivePass() => _sentences.BeginPass();

    /// <summary>
    /// 答えを後から受け取れるフロントで、打っている間に見せる答えの問い合わせ。待たない。
    /// cachedOnly なら変換エンジンには頼まず、控えにある答えだけを見る。reading の問い合わせに答えがあったかは <see cref="LiveQuery.Outcome"/>。
    /// <see cref="BeginLivePass"/> の外で呼んだときは、この問い合わせだけでラウンドを進める。
    /// </summary>
    public LiveQuery Live(string reading, bool cachedOnly)
    {
        if (!cachedOnly) _sentences.NextRoundIfOutsidePass();
        return new(this, reading, cachedOnly);
    }

    internal readonly struct LivePassScope(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    /// <summary>漢字かな交じりの文の読み (再変換)。控えない。変換エンジンの応答を待つ。</summary>
    public string? Reading(string text) => _converter.Reading(text);

    /// <summary>
    /// 変換エンジンのユーザー辞書を入れ替える。入れ替えると変換エンジンの <see cref="IConversionEngine.Generation"/> が変わり、前の答えの控えは使わない。
    /// 変換エンジンの応答を待つので、入力スレッドでは呼ばない。
    /// </summary>
    public void SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => _converter.SetUserDictionary(words);

    public void Dispose()
    {
        _subscription.Detach();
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

    /// <summary>1 つの変換 (文の変換か辞書を引く変換) の控え。</summary>
    /// <param name="cancelsStale">前の問い合わせ (<see cref="NextRound"/>) までに頼み、まだ答えていない要求を、頼み直されなければ取り消す。</param>
    private sealed class Answers(ConversionService owner, Func<string, string?, CancellationToken, Task<IReadOnlyList<ConversionClause>?>> convert, bool cancelsStale) : IDisposable
    {
        // 1 回の表示で要る要求より少ないと、答えが届くたびに作り直しても控えが足りず、再描画が終わらない
        private const int MaxCache = 512;

        private readonly object _gate = new();
        private readonly Dictionary<Key, Entry> _answers = [];
        // 答えていない要求。取り消す要求を、控え全体 (MaxCache まで) でなくここから探す (打鍵ごとに何十回も探す)
        private readonly HashSet<Entry> _pending = [];
        // 問い合わせ (Live) の回数。要求を最後に頼んだ回を Entry に覚え、前の回の要求を取り消す
        private long _round;
        private int _passDepth;

        // Round は _gate の中で書き換える
        private sealed class Entry(int generation, Task<IReadOnlyList<ConversionClause>?> answer, CancellationTokenSource? cancel, long round)
        {
            public int Generation { get; } = generation;
            public Task<IReadOnlyList<ConversionClause>?> Answer { get; } = answer;
            /// <summary>取り消す要求の <see cref="CancellationTokenSource"/>。取り消さない要求 (<see cref="cancelsStale"/> が false) と、答えがその場で揃った要求は null。</summary>
            public CancellationTokenSource? Cancel { get; } = cancel;
            public long Round { get; set; } = round;
        }

        public LivePassScope BeginPass()
        {
            lock (_gate)
            {
                if (_passDepth++ == 0) _round++;
            }
            return new LivePassScope(EndPass);
        }

        private void EndPass()
        {
            lock (_gate)
            {
                if (--_passDepth != 0) return;
                if (cancelsStale) CancelStaleLocked();
            }
        }

        public void NextRoundIfOutsidePass()
        {
            lock (_gate)
            {
                if (_passDepth == 0) _round++;
            }
        }

        private void CancelStaleLocked()
        {
            foreach (var stale in _pending)
                if (stale.Round < _round) stale.Cancel?.Cancel();
        }

        public IReadOnlyList<ConversionClause>? Get(Key request, bool wait)
        {
            if (request.Reading.Length == 0) return null;
            while (true)
            {
                var entry = Ask(request);
                if (!wait && !entry.Answer.IsCompleted) return null;
                if (Result(entry.Answer) is not { } answer) return null;
                if (entry.Generation == owner._converter.Generation) return answer;
                // 待たなければ、世代が変わった答えは使わない (Ask が頼み直したので、答えたら知らせる)
                if (!wait) return null;
                // 答えている間に世代が変わった (Zenzai が起動した・ユーザー辞書を入れ替えた) ので、頼み直す
            }
        }

        public IReadOnlyList<ConversionClause>? Peek(Key request)
        {
            var generation = owner._converter.Generation;
            lock (_gate)
                return _answers.TryGetValue(request, out var entry) && entry.Generation == generation && entry.Answer.IsCompletedSuccessfully ? entry.Answer.Result : null;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                foreach (var entry in _pending) entry.Cancel?.Cancel();
                _answers.Clear();
            }
        }

        // 今の世代の控え (答えていない要求を含む) か、無ければ頼んだ要求
        private Entry Ask(Key request)
        {
            // 世代は頼む前に読む。答えている間に変わったら、その答えは控えから使わない
            var generation = owner._converter.Generation;
            Entry entry;
            lock (_gate)
            {
                if (_answers.TryGetValue(request, out var known) && known.Generation == generation && known.Cancel?.IsCancellationRequested != true)
                {
                    known.Round = _round;
                    entry = known;
                }
                else
                {
                    if (_answers.Count >= MaxCache) _answers.Clear();
                    // 取り消さない要求 (辞書を引くだけの変換) には CancellationTokenSource を作らない
                    var cancel = cancelsStale ? new CancellationTokenSource() : null;
                    var answer = Start(request, cancel is null ? CancellationToken.None : cancel.Token);
                    if (!answer.IsCompleted)
                    {
                        entry = new Entry(generation, answer, cancel, _round);
                        _answers[request] = entry;
                        _pending.Add(entry);
                        _ = answer.ContinueWith(answered => Answered(request, entry, answered), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                    }
                    else
                    {
                        // 答えがその場で揃った (同期の変換エンジン)。取り消すものが無いので CTS を捨て、ThreadPool に知らせを回さない
                        cancel?.Dispose();
                        entry = new Entry(generation, answer, null, _round);
                        // 変換エンジンの失敗は中で null にするので、ここに来るのはコードの誤り。投げ直すと入力できなくなるので、中身 (場所) をログに書く
                        if (answer.IsFaulted) Diagnostics.Log.Error($"背景の変換に失敗しました: {answer.Exception}");
                        // 答えの無い要求は控えない (控えると、起動し直した後もその読みはかなのまま)。控えない答えは、Get がその場で null にする
                        if (answer.IsCompletedSuccessfully && answer.Result is not null) _answers[request] = entry;
                    }
                }
                if (cancelsStale && _passDepth == 0) CancelStaleLocked();
            }
            return entry;
        }

        // 偽の変換エンジンが同期で投げても、ほかの失敗と同じく答えなしにする
        private Task<IReadOnlyList<ConversionClause>?> Start(Key request, CancellationToken cancel)
        {
            try
            {
                return convert(request.Reading, request.Before, cancel);
            }
            catch (Exception ex)
            {
                return Task.FromException<IReadOnlyList<ConversionClause>?>(ex);
            }
        }

        private void Answered(Key request, Entry entry, Task<IReadOnlyList<ConversionClause>?> answered)
        {
            // 変換エンジンの失敗は中で null にするので、ここに来るのはコードの誤り。投げ直すと入力できなくなるので、中身 (場所) をログに書く
            if (answered.IsFaulted) Diagnostics.Log.Error($"背景の変換に失敗しました: {answered.Exception}");
            var answer = answered.IsCompletedSuccessfully ? answered.Result : null;
            lock (_gate)
            {
                _pending.Remove(entry);
                // 答えが無い (変換エンジンが使えない・起動し直している・取り消した) 要求は控えない。控えると、起動し直した後もその読みはかなのまま
                if (answer is null && _answers.TryGetValue(request, out var known) && ReferenceEquals(known, entry)) _answers.Remove(request);
            }
            // 答えが無ければ知らせない。知らせると、再描画が同じ要求を出して失敗のたびに繰り返す
            if (answer is not null) owner.Notify();
        }

        private static IReadOnlyList<ConversionClause>? Result(Task<IReadOnlyList<ConversionClause>?> answer)
        {
            try
            {
                return answer.GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                // 取り消した・失敗した (ログは Answered が書く)
                return null;
            }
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
            var answer = cachedOnly ? answers.Peek(request) : answers.Get(request, wait: false);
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
