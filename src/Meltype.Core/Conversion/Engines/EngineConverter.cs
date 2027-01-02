// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using Meltype.Detection;
using MeltCore.Conversion;
using Meltype.Engines;
using Meltype.Libraries.Chars;

namespace Meltype.Conversion.Engines;

/// <summary>
/// 同梱の辞書 (<see cref="LanguageEngine"/>) で変換し、Zenzai が使えれば、読みに合う Zenzai の答えにする変換エンジン (ユーザー辞書と Meltype の辞書の語はそのまま)。
/// 辞書の変換はその場で終わる。Zenzai が使えるときは裏で推論し、上限 (<see cref="DefaultBudget"/>) を超えたら辞書の答えにする。
/// </summary>
internal sealed class EngineConverter(LanguageEngine engine, Func<ZenzaiConverter?>? zenzai = null, TimeProvider? time = null, TimeSpan? budget = null) : IConversionEngine
{
    /// <summary>1 つの文節に出す候補の数。</summary>
    private const int Candidates = 30;
    private const int CacheCapacity = 256;
    private const int PrefixCacheCapacity = 128;
    /// <summary>Zenzai に 1 回で渡す読みの上限 (MaxReading=80 に届く前に分割し、1〜72 文字のコールド変換は 1 回の推論で済ませる)。</summary>
    private const int ZenzaiChunkLimit = 72;
    /// <summary>句読点のない超長文を文節の境目で前後に分けるときの、前半の目安の長さ。</summary>
    private const int ZenzaiPrefixTarget = 56;
    internal static readonly TimeSpan DefaultBudget = TimeSpan.FromMilliseconds(400);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _budget = budget ?? DefaultBudget;
    private readonly record struct CacheKey(string Reading, string Before, string? Answer, int UserWordsVersion);
    private readonly record struct PrefixKey(string Reading, string Before, int UserWordsVersion);
    private readonly object _cacheGate = new();
    private readonly Dictionary<CacheKey, ConversionClause[]> _cache = [];
    private readonly Dictionary<PrefixKey, ConversionClause[]> _prefixCache = [];
    private ZenzaiConverter? _prefixCacheOwner;
    private readonly object _stateGate = new();
    private (int UserWords, ZenzaiConverter? Zenzai, bool CanAnswer) _state;
    private int _generation;
    private ZenzaiConverter? _subscribed;

    public event Action? Changed;

    public int Generation
    {
        get
        {
            var z = Usable();
            var state = (engine.UserWords.Version, z, z?.CanAnswer ?? false);
            lock (_stateGate)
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

    public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel)
    {
        var prev = before ?? "";
        var z = Usable();
        // Zenzai を使わない既定の経路は、その場で変換して完了した Task を返す (1 打鍵ごとに状態機械を作らない)
        if (z is null || !HasKana(hiragana))
            return Task.FromResult<IReadOnlyList<ConversionClause>?>(Convert(hiragana, prev, null));
        return ConvertAsyncWithZenzai(z, hiragana, prev, cancel);
    }

    private async Task<IReadOnlyList<ConversionClause>?> ConvertAsyncWithZenzai(ZenzaiConverter z, string hiragana, string prev, CancellationToken cancel)
    {
        Subscribe(z);
        // 1 回の変換全体の予算を共有する (複数チャンクに分割しても 400ms を超えて待たせない)
        using var late = new CancellationTokenSource(_budget, _time);
        return await ConvertWithZenzaiAsync(z, hiragana, prev, late.Token, cancel).ConfigureAwait(false);
    }

    /// <summary>読みにかながあるか。Zenzai に頼むかはこれで決める。</summary>
    private static bool HasKana(ReadOnlySpan<char> text)
    {
        for (var i = 0; i < text.Length; i++)
            if (KanaChars.IsKana(text[i])) return true;
        return false;
    }

    private async Task<ConversionClause[]> ConvertWithZenzaiAsync(ZenzaiConverter z, string hiragana, string prev, CancellationToken late, CancellationToken cancel)
    {
        // 1) 句読点までの前半がすでにキャッシュにあれば即座に使い回し、後半だけ Zenzai に渡す (インタラクティブ打鍵の高速化)。
        // 2) 長文 (> ZenzaiChunkLimit) は句読点または文節境界で区切って前半をキャッシュし、1 回の推論を 44 文字以内に収める。
        if (FindChunkSplit(z, hiragana, prev) is var split and > 0)
        {
            var prefix = hiragana[..split];
            var tail = hiragana[split..];
            var prefixClauses = await CachedPrefixAsync(z, prefix, prev, late, cancel).ConfigureAwait(false);
            if (cancel.IsCancellationRequested) return Convert(hiragana, prev, null);
            var prefixText = TextsOf(prefixClauses);
            var tailClauses = HasKana(tail)
                ? await ConvertWithZenzaiAsync(z, tail, prev + prefixText, late, cancel).ConfigureAwait(false)
                : Convert(tail, prev + prefixText, null);
            return [.. prefixClauses, .. tailClauses];
        }
        var (reading, context, head) = ZenzaiRequest(hiragana, prev);
        var answer = late.IsCancellationRequested
            ? null
            : await z.AnswerAsync(reading, engine.Converter.InJapanese(context), late, cancel).ConfigureAwait(false);
        if (answer is not null && head.Length > 0) answer = StripHead(answer, head, hiragana);
        var built = Convert(hiragana, prev, answer is null ? null : InWidthsOf(hiragana, answer));
        if (answer is not null && !cancel.IsCancellationRequested && HasZenzai(built))
            StorePrefix(z, hiragana, prev, built);
        return built;
    }

    private async Task<ConversionClause[]> CachedPrefixAsync(ZenzaiConverter z, string prefix, string prev, CancellationToken late, CancellationToken cancel)
    {
        if (TryGetPrefix(z, prefix, prev) is { } cached) return cached;
        var built = await ConvertWithZenzaiAsync(z, prefix, prev, late, cancel).ConfigureAwait(false);
        if (!cancel.IsCancellationRequested && HasZenzai(built))
            StorePrefix(z, prefix, prev, built);
        return built;
    }

    private static string TextsOf(ConversionClause[] clauses)
    {
        if (clauses.Length == 1) return clauses[0].Text;
        var text = new StringBuilder();
        for (var i = 0; i < clauses.Length; i++) text.Append(clauses[i].Text);
        return text.ToString();
    }

    /// <summary>文節のどれかが Zenzai の答えか。</summary>
    private static bool HasZenzai(ConversionClause[] clauses)
    {
        for (var i = 0; i < clauses.Length; i++)
            if (clauses[i].Zenzai) return true;
        return false;
    }

    private ConversionClause[]? TryGetPrefix(ZenzaiConverter z, string prefix, string prev)
    {
        var key = new PrefixKey(prefix, prev, engine.UserWords.Version);
        lock (_cacheGate)
            return ReferenceEquals(_prefixCacheOwner, z) && _prefixCache.TryGetValue(key, out var cached) ? cached : null;
    }

    private void StorePrefix(ZenzaiConverter z, string prefix, string prev, ConversionClause[] built)
    {
        var key = new PrefixKey(prefix, prev, engine.UserWords.Version);
        lock (_cacheGate)
        {
            if (!ReferenceEquals(_prefixCacheOwner, z) || _prefixCache.Count >= PrefixCacheCapacity)
            {
                _prefixCache.Clear();
                _prefixCacheOwner = z;
            }
            _prefixCache[key] = built;
        }
    }

    /// <summary>Zenzai に分割して渡す位置 (先頭からの文字数)、または分割不要なら 0。</summary>
    private int FindChunkSplit(ZenzaiConverter z, string hiragana, string prev)
    {
        // キャッシュ済みの句読点前半があれば、短くても分割して後半だけを推論する (2 回目以降の無駄な再推論を防ぐ)
        if (hiragana.Length > 2)
        {
            var mark = hiragana.AsSpan(0, hiragana.Length - 1).LastIndexOfAny('、', '。');
            if (mark >= 0 && HasKana(hiragana.AsSpan(mark + 1)) && TryGetPrefix(z, hiragana[..(mark + 1)], prev) is not null)
                return mark + 1;
        }
        if (hiragana.Length <= ZenzaiChunkLimit) return 0;
        // 長文は、前半が ZenzaiChunkLimit 以内に収まる最後の読点・句点で区切る (1 回の HTTP で収まる範囲で最小分割にする)
        var searchLimit = Math.Min(hiragana.Length - 1, ZenzaiChunkLimit);
        var punct = hiragana.AsSpan(0, searchLimit).LastIndexOfAny('、', '。');
        if (punct >= 12 && HasKana(hiragana.AsSpan(punct + 1))) return punct + 1;
        // 句読点がなければ、辞書の文節境界で ZenzaiPrefixTarget 付近の安定した位置に区切る
        var clauses = Convert(hiragana, prev, null);
        var pos = 0;
        var best = 0;
        foreach (var c in clauses)
        {
            pos += c.Reading.Length;
            if (pos >= hiragana.Length) break;
            if (pos <= ZenzaiPrefixTarget) best = pos;
            else
            {
                if (best == 0) best = pos;
                break;
            }
        }
        return best > 0 && best < hiragana.Length ? best : 0;
    }

    /// <summary>
    /// Zenzai に頼む読み・前の文脈・読みの頭に足した英数字の語。直前が英数字の語 (github + についてはなす) なら、
    /// 読みの頭に付けて頼み、前の文脈からは除く (日本語の区間だけを頼むと、Zenzai が「に」を語の頭と読む)。
    /// </summary>
    internal static (string Reading, string Context, string Head) ZenzaiRequest(string hiragana, string before)
    {
        var start = before.Length;
        while (start > 0 && char.IsAsciiLetterOrDigit(before[start - 1])) start--;
        var head = before[start..];
        return (head + hiragana, before[..start], head);
    }

    /// <summary>Zenzai の答えから、読みの頭に付けた英数字の語 <paramref name="head"/> を外す。一致しなければ null。</summary>
    internal static string? StripHead(string answer, string head, string hiragana)
    {
        if (answer.Length <= head.Length) return null;
        if (!TextChars.NormalizeHalfWidth(answer[..head.Length], head).Equals(head, StringComparison.OrdinalIgnoreCase))
            return null;
        var rest = answer[head.Length..];
        if (rest.StartsWith(' ') && !hiragana.StartsWith(' ')) rest = rest[1..];
        return rest.Length > 0 ? rest : null;
    }

    public Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, CancellationToken cancel) =>
        Task.FromResult<IReadOnlyList<ConversionClause>?>(Convert(hiragana, before ?? "", null));

    public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words)
    {
        var forms = new UserWordForms(engine.Converter.Dictionary.Pos);
        var registered = words.Select(w => new Meltype.Dictionary.UserWord(w.Reading, w.Word, w.Pos)).ToList();
        engine.UserWords.Replace(forms.Of(registered), UserWordForms.UnwantedOf(registered));
        return true;
    }

    /// <summary>漢字かな交じりの文の読み。再変換で使う。</summary>
    public string? Reading(string text) => string.IsNullOrWhiteSpace(text) ? null : engine.Converter.ReadingOf(text);

    /// <summary>答えの記号のうち、読みに全角だけであるもの (？ はあり ? は無い) を全角にする。Zenzai には半角で頼み、答えも半角で返る。</summary>
    internal static string InWidthsOf(string reading, string answer)
    {
        // 全角にする文字が無ければ、文字列を作らない
        var first = -1;
        for (var i = 0; i < answer.Length; i++)
        {
            if (answer[i] is >= '!' and <= '~' && !reading.Contains(answer[i]) && reading.Contains((char)(answer[i] + 0xFEE0))) { first = i; break; }
        }
        if (first < 0) return answer;
        var chars = answer.ToCharArray();
        for (var i = first; i < chars.Length; i++)
        {
            if (chars[i] is >= '!' and <= '~' && !reading.Contains(chars[i]) && (char)(chars[i] + 0xFEE0) is var wide && reading.Contains(wide)) chars[i] = wide;
        }
        return new string(chars);
    }

    private ConversionClause[] Convert(string reading, string before, string? answer)
    {
        var key = new CacheKey(reading, before, answer, engine.UserWords.Version);
        lock (_cacheGate)
            if (_cache.TryGetValue(key, out var cached)) return cached;

        var (converter, words) = (engine.Converter, engine.UserWords.For(reading));
        var written = answer is null ? null : converter.Read(answer, reading, before, words);
        var segments = converter.Convert(reading, words, Candidates, converter.After(before), written: written);
        var agrees = answer is not null && AgreesWith(segments, answer);
        var built = new ConversionClause[segments.Count];
        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            built[i] = new ConversionClause(s.Reading, s.Current.Surface, Zenzai: agrees || s.Current.Source == WordSource.Zenzai)
            {
                UserWord = s.Current.Source == WordSource.UserDictionary,
                // 入力中は 1 キーごとに変換し直すが、候補を見るのは変換したときだけ。作るのは変換より何倍も時間がかかる
                Candidates = new ListOnDemand<string>(() => SurfacesOf(s)),
            };
        }
        lock (_cacheGate)
        {
            if (_cache.Count >= CacheCapacity) _cache.Clear();
            _cache[key] = built;
        }
        return built;
    }

    /// <summary>文節の表記をつないだものが、Zenzai の答え answer と一致するか。</summary>
    private static bool AgreesWith(List<Segment> segments, string answer)
    {
        var at = 0;
        for (var i = 0; i < segments.Count; i++)
        {
            var surface = segments[i].Current.Surface;
            if (surface.Length > answer.Length - at || !answer.AsSpan(at).StartsWith(surface, StringComparison.Ordinal)) return false;
            at += surface.Length;
        }
        return at == answer.Length;
    }

    private static string[] SurfacesOf(Segment segment)
    {
        var candidates = segment.Candidates;
        var surfaces = new string[candidates.Count];
        for (var i = 0; i < surfaces.Length; i++) surfaces[i] = candidates[i].Surface;
        return surfaces;
    }

    private ZenzaiConverter? Usable() => zenzai?.Invoke() is { IsAvailable: true } z ? z : null;

    // 持ち主 (ZenzaiHolder) が Zenzai を作り直すので、今の Zenzai にだけつなぐ
    private void Subscribe(ZenzaiConverter z)
    {
        if (ReferenceEquals(z, _subscribed)) return;
        if (_subscribed is not null) _subscribed.Started -= OnZenzaiStarted;
        _subscribed = z;
        z.Started += OnZenzaiStarted;
    }

    private void OnZenzaiStarted() => Changed?.Invoke();

    /// <summary>初めて読むときに作る一覧。</summary>
    private sealed class ListOnDemand<T>(Func<IReadOnlyList<T>> make) : IReadOnlyList<T>
    {
        private readonly Lazy<IReadOnlyList<T>> _items = new(make);

        public int Count => _items.Value.Count;

        public T this[int index] => _items.Value[index];

        public IEnumerator<T> GetEnumerator() => _items.Value.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
