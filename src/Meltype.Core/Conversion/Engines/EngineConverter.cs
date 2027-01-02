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
    private const int PrefixCacheCapacity = 256;
    private const int ClauseCacheCapacity = 256;
    /// <summary>Zenzai に 1 回で渡す読みの上限 (MaxReading=80 に届く前に分割し、1〜72 文字のコールド変換は 1 回の推論で済ませる)。</summary>
    private const int ZenzaiChunkLimit = 72;
    /// <summary>句読点のない超長文を文節の境目で前後に分けるときの、前半の目安の長さ。</summary>
    private const int ZenzaiPrefixTarget = 56;
    internal static readonly TimeSpan DefaultBudget = TimeSpan.FromMilliseconds(400);

    /// <summary>V2 信頼度ゲート＋分岐点 Zenzai 採点＋未知語 Zenzai 生成の 3 層ハイブリッドを有効にする。</summary>
    internal bool HybridScoring { get; set; } = true;
    /// <summary>V2 の 1 位とこのコスト差以内の競合候補があるときだけ Zenzai に分岐点採点を依頼する (500 = e 倍)。</summary>
    internal int AmbiguityMargin { get; set; } = 1500;
    /// <summary>Zenzai の対数確率 1 nat あたりを辞書コスト単位に換算する重み。</summary>
    internal double ZenzaiLogProbScale { get; set; } = 450.0;
    /// <summary>直近のハイブリッド変換で選ばれた層 (計測・診断用)。</summary>
    internal string LastTier { get; private set; } = "none";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _budget = budget ?? DefaultBudget;
    private readonly record struct CacheKey(string Reading, string Before, string? Answer, int UserWordsVersion);
    private readonly record struct PrefixKey(string Reading, string Before, int UserWordsVersion, bool Hybrid);
    private readonly record struct ClauseCacheKey(string Context, string Prefix, string Reading, string NextReading, string Choices, int UserWordsVersion);
    private readonly object _cacheGate = new();
    private readonly Dictionary<CacheKey, ConversionClause[]> _cache = [];
    private readonly Dictionary<PrefixKey, ConversionClause[]> _prefixCache = [];
    private readonly Dictionary<ClauseCacheKey, string> _clauseCache = [];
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
        // 完全一致の変換結果キャッシュ: 確定前の変換押下・Backspace・同じ文の再入力で Zenzai を呼ばずに 0ms で返す
        if (TryGetPrefix(z, hiragana, prev) is { } exact)
        {
            LastTier = "cache";
            return exact;
        }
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
        if (HybridScoring)
            return await ConvertHybridAsync(z, hiragana, prev, reading, context, head, late, cancel).ConfigureAwait(false);
        return await ConvertGenerateAsync(z, hiragana, prev, reading, context, head, late, cancel).ConfigureAwait(false);
    }

    private async Task<ConversionClause[]> ConvertGenerateAsync(ZenzaiConverter z, string hiragana, string prev, string reading, string context, string head, CancellationToken late, CancellationToken cancel)
    {
        LastTier = "generate";
        var answer = late.IsCancellationRequested
            ? null
            : await z.AnswerAsync(reading, engine.Converter.InJapanese(context), late, cancel).ConfigureAwait(false);
        if (answer is not null && head.Length > 0) answer = StripHead(answer, head, hiragana);
        var built = Convert(hiragana, prev, answer is null ? null : InWidthsOf(hiragana, answer));
        if (answer is not null && !cancel.IsCancellationRequested && HasZenzai(built))
            StorePrefix(z, hiragana, prev, built);
        return built;
    }

    private async Task<ConversionClause[]> ConvertHybridAsync(ZenzaiConverter z, string hiragana, string prev, string reading, string context, string head, CancellationToken late, CancellationToken cancel)
    {
        var converter = engine.Converter;
        var words = engine.UserWords.For(hiragana);
        var follows = converter.After(prev);
        var plan = converter.Plan(hiragana, words, follows, AmbiguityMargin, maxChoices: 4);
        // Tier 3: 未知語・細切れ分割を含むときは従来どおり Zenzai 生成に委ねる
        if (plan.HasUnknown || plan.Clauses.Count == 0)
            return await ConvertGenerateAsync(z, hiragana, prev, reading, context, head, late, cancel).ConfigureAwait(false);

        var zenzaiContext = converter.InJapanese(context);
        var chosenPath = new List<KanaKanjiConverter.Node>(plan.BestPath.Count);
        var prefix = new System.Text.StringBuilder(hiragana.Length);
        int probesUsed = 0;
        const int MaxProbes = 4;
        bool anyProbed = false;
        bool anyReranked = false;
        bool anyClauseCached = false;

        for (int ci = 0; ci < plan.Clauses.Count; ci++)
        {
            var clause = plan.Clauses[ci];
            var bestChoice = clause.Choices[0];
            // Tier 1: この文節は V2 の 1 位が圧勝 (またはユーザー辞書・Meltype 辞書保護語) → 0ms スキップ
            if (clause.Protected || clause.Choices.Count < 2 || probesUsed >= MaxProbes || late.IsCancellationRequested)
            {
                AppendChoice(chosenPath, prefix, bestChoice, bestChoice, ref anyReranked);
                continue;
            }

            var prefixSoFar = head + prefix;
            var nextReading = NextHeadReading(hiragana, plan.Clauses, ci);
            var choicesKey = nextReading.Length > 0 ? string.Join('\0', clause.Choices.Select(c => c.Surface)) : "";
            if (TryPickCachedClause(z, zenzaiContext, prefixSoFar, clause, nextReading, choicesKey) is { } cachedChoice)
            {
                anyClauseCached = true;
                AppendChoice(chosenPath, prefix, cachedChoice, bestChoice, ref anyReranked);
                continue;
            }

            // Tier 2: この文節の競合候補だけ分岐点で Zenzai 採点 (~8ms)
            anyProbed = true;
            var (winner, fallback, used) = await SelectClauseChoiceAsync(
                z, reading, zenzaiContext, prefixSoFar, clause, MaxProbes - probesUsed, late, cancel).ConfigureAwait(false);
            probesUsed += used;
            if (fallback || winner is null)
                return await ConvertGenerateAsync(z, hiragana, prev, reading, context, head, late, cancel).ConfigureAwait(false);

            if (nextReading.Length > 0 && !late.IsCancellationRequested && !cancel.IsCancellationRequested)
                StoreClauseChoice(z, zenzaiContext, prefixSoFar, clause.Reading, nextReading, choicesKey, winner.Value.Surface);
            AppendChoice(chosenPath, prefix, winner.Value, bestChoice, ref anyReranked);
        }

        LastTier = anyProbed ? (anyReranked ? "hybrid-rerank" : "hybrid-keep")
            : anyClauseCached ? "clause-cache"
            : "v2-confident";
        var built = BuildClauses(converter.BuildSegments(hiragana, words, Candidates, follows, plan.Lattice, chosenPath), answer: null);
        // 時間切れのときは、残りの文節を採点せずに V2 の 1 位にしている。覚えると、同じ読みでは二度と採点しなくなる
        if (!late.IsCancellationRequested && !cancel.IsCancellationRequested) StorePrefix(z, hiragana, prev, built);
        return built;
    }

    private static void AppendChoice(
        List<KanaKanjiConverter.Node> chosenPath, System.Text.StringBuilder prefix,
        KanaKanjiConverter.ClauseChoice picked, KanaKanjiConverter.ClauseChoice bestChoice, ref bool anyReranked)
    {
        if (picked.Surface != bestChoice.Surface)
        {
            anyReranked = true;
            chosenPath.AddRange(picked.Words.ConvertAll(w => w.From(WordSource.Zenzai)));
        }
        else
        {
            chosenPath.AddRange(bestChoice.Words);
        }
        prefix.Append(picked.Surface);
    }

    private KanaKanjiConverter.ClauseChoice? TryPickCachedClause(
        ZenzaiConverter z, string context, string prefixSoFar, KanaKanjiConverter.ClauseSlot clause, string nextReading, string choicesKey)
    {
        if (nextReading.Length == 0) return null;
        var surface = TryGetClauseChoice(z, context, prefixSoFar, clause.Reading, nextReading, choicesKey);
        if (surface is null) return null;
        int idx = clause.Choices.FindIndex(c => c.Surface == surface);
        return idx >= 0 ? clause.Choices[idx] : null;
    }

    private static string NextHeadReading(string hiragana, List<KanaKanjiConverter.ClauseSlot> clauses, int ci)
    {
        if (ci + 1 >= clauses.Count) return "";
        var next = clauses[ci + 1];
        if (next.Choices.Count > 0 && next.Choices[0].Words.Count > 0)
        {
            var head = next.Choices[0].Words[0];
            if (head.Begin >= 0 && head.End <= hiragana.Length && head.End > head.Begin)
                return hiragana[head.Begin..head.End];
        }
        return next.Reading;
    }

    private readonly record struct ScoredChoice(KanaKanjiConverter.ClauseChoice Choice, string Tok1, double Lp, int Score);

    private async Task<(KanaKanjiConverter.ClauseChoice? Winner, bool Fallback, int ProbesUsed)> SelectClauseChoiceAsync(
        ZenzaiConverter z, string reading, string zenzaiContext, string prefixSoFar,
        KanaKanjiConverter.ClauseSlot clause, int probeBudget, CancellationToken late, CancellationToken cancel)
    {
        int div = CommonPrefixLength(clause.Choices);
        var probePrefix = prefixSoFar + clause.Choices[0].Surface[..div];
        var probs = await z.ProbeNextAsync(reading, zenzaiContext, probePrefix, 32, late, cancel).ConfigureAwait(false);
        if (probs is null) return (null, true, 1);

        // Zenzai が極めて高い確信 (>80%) で推す非ひらがなトークンが V2 候補のどれにも無ければ Tier 3 生成へ
        if (NeedsGenerationFallback(probs[0], -0.22, clause.Choices, div))
            return (null, true, 1);

        double floor = probs[^1].LogProb - 1.5;
        var scored = new ScoredChoice[clause.Choices.Count];
        for (int i = 0; i < clause.Choices.Count; i++)
        {
            var c = clause.Choices[i];
            var (tok1, lp1) = MatchToken(probs, c.Surface.AsSpan(div), floor);
            scored[i] = new ScoredChoice(c, tok1, lp1, c.Cost - (int)Math.Round(ZenzaiLogProbScale * lp1));
        }
        Array.Sort(scored, (a, b) => a.Score.CompareTo(b.Score));

        // 2 トークン検証: 上位 2 候補が接戦かつ 1 トークン目の後ろに続きがあるとき、先頭トークンの誤流用 (ご飯→ご判定 等) を防ぐ
        int used = 1;
        if (scored.Length >= 2 && scored[1].Score - scored[0].Score <= 1200 && probeBudget >= 3 && !late.IsCancellationRequested)
        {
            var (fallback2, extra) = await VerifySecondTokenAsync(z, reading, zenzaiContext, probePrefix, clause.Choices, div, scored, late, cancel).ConfigureAwait(false);
            used += extra;
            if (fallback2) return (null, true, used);
            Array.Sort(scored, (a, b) => a.Score.CompareTo(b.Score));
        }
        return (scored[0].Choice, false, used);
    }

    private async Task<(bool Fallback, int ProbesUsed)> VerifySecondTokenAsync(
        ZenzaiConverter z, string reading, string zenzaiContext, string probePrefix,
        List<KanaKanjiConverter.ClauseChoice> choices, int div, ScoredChoice[] scored, CancellationToken late, CancellationToken cancel)
    {
        bool anyContinuation = scored[0].Tok1.Length > 0 && div + scored[0].Tok1.Length < scored[0].Choice.Surface.Length
            || scored[1].Tok1.Length > 0 && div + scored[1].Tok1.Length < scored[1].Choice.Surface.Length;
        if (!anyContinuation) return (false, 0);

        int used = 0;
        for (int k = 0; k < 2; k++)
        {
            var item = scored[k];
            if (item.Tok1.Length == 0 || div + item.Tok1.Length >= item.Choice.Surface.Length) continue;
            used++;
            var probs2 = await z.ProbeNextAsync(reading, zenzaiContext, probePrefix + item.Tok1, 16, late, cancel).ConfigureAwait(false);
            if (probs2 is null) break;
            var rest = item.Choice.Surface.AsSpan(div + item.Tok1.Length);
            if (NeedsSecondTokenFallback(probs2[0], rest, choices, div, item.Tok1))
                return (true, used);
            double floor2 = probs2[^1].LogProb - 1.5;
            var (_, lp2) = MatchToken(probs2, rest, floor2);
            double totalLp = item.Lp + lp2;
            scored[k] = item with { Lp = totalLp, Score = item.Choice.Cost - (int)Math.Round(ZenzaiLogProbScale * totalLp) };
        }
        return (false, used);
    }

    private static bool NeedsGenerationFallback(ZenzaiConverter.TokenProb top, double threshold, List<KanaKanjiConverter.ClauseChoice> choices, int div) =>
        top.LogProb > threshold && top.Token.Length > 0 && !KanaChars.IsHiragana(top.Token[0])
        && !choices.Any(c => c.Surface.AsSpan(div).StartsWith(top.Token, StringComparison.Ordinal));

    private static bool NeedsSecondTokenFallback(ZenzaiConverter.TokenProb top2, ReadOnlySpan<char> rest, List<KanaKanjiConverter.ClauseChoice> choices, int div, string tok1) =>
        top2.LogProb > -0.15 && top2.Token.Length > 0 && !KanaChars.IsHiragana(top2.Token[0])
        && !rest.StartsWith(top2.Token, StringComparison.Ordinal)
        && !choices.Any(x => x.Surface.Length > div + tok1.Length
            && x.Surface.AsSpan(div, tok1.Length).SequenceEqual(tok1)
            && x.Surface.AsSpan(div + tok1.Length).StartsWith(top2.Token, StringComparison.Ordinal));

    private static int CommonPrefixLength(List<KanaKanjiConverter.ClauseChoice> choices)
    {
        var first = choices[0].Surface.AsSpan();
        int len = first.Length;
        for (int k = 1; k < choices.Count; k++)
            len = Math.Min(len, first[..len].CommonPrefixLength(choices[k].Surface));
        return len;
    }

    private static (string Token, double LogProb) MatchToken(IReadOnlyList<ZenzaiConverter.TokenProb> probs, ReadOnlySpan<char> suffix, double floor)
    {
        if (suffix.IsEmpty) return ("", floor);
        string bestTok = "";
        double bestLp = floor;
        for (int i = 0; i < probs.Count; i++)
        {
            var tok = probs[i].Token;
            if (tok.Length == 0 || !suffix.StartsWith(tok, StringComparison.Ordinal)) continue;
            if (tok.Length > bestTok.Length || (tok.Length == bestTok.Length && probs[i].LogProb > bestLp))
            {
                bestTok = tok;
                bestLp = probs[i].LogProb;
            }
        }
        return (bestTok, bestLp);
    }

    private static ConversionClause[] BuildClauses(List<Segment> segments, string? answer)
    {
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
        var key = new PrefixKey(prefix, prev, engine.UserWords.Version, HybridScoring);
        lock (_cacheGate)
            return ReferenceEquals(_prefixCacheOwner, z) && _prefixCache.TryGetValue(key, out var cached) ? cached : null;
    }

    private void StorePrefix(ZenzaiConverter z, string prefix, string prev, ConversionClause[] built)
    {
        var key = new PrefixKey(prefix, prev, engine.UserWords.Version, HybridScoring);
        lock (_cacheGate)
        {
            if (!ReferenceEquals(_prefixCacheOwner, z))
            {
                _prefixCache.Clear();
                _clauseCache.Clear();
                _prefixCacheOwner = z;
            }
            else if (_prefixCache.Count >= PrefixCacheCapacity)
            {
                _prefixCache.Clear();
            }
            _prefixCache[key] = built;
        }
    }

    private string? TryGetClauseChoice(ZenzaiConverter z, string context, string prefix, string reading, string nextReading, string choices)
    {
        var key = new ClauseCacheKey(context, prefix, reading, nextReading, choices, engine.UserWords.Version);
        lock (_cacheGate)
            return ReferenceEquals(_prefixCacheOwner, z) && _clauseCache.TryGetValue(key, out var cached) ? cached : null;
    }

    private void StoreClauseChoice(ZenzaiConverter z, string context, string prefix, string reading, string nextReading, string choices, string surface)
    {
        var key = new ClauseCacheKey(context, prefix, reading, nextReading, choices, engine.UserWords.Version);
        lock (_cacheGate)
        {
            if (!ReferenceEquals(_prefixCacheOwner, z))
            {
                _prefixCache.Clear();
                _clauseCache.Clear();
                _prefixCacheOwner = z;
            }
            else if (_clauseCache.Count >= ClauseCacheCapacity)
            {
                _clauseCache.Clear();
            }
            _clauseCache[key] = surface;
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
        var built = BuildClauses(segments, answer);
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
