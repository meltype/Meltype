// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using Meltype.Detection;
using Meltype.Dictionary;
using Meltype.Notation;

namespace Meltype.Conversion;

/// <summary>区間分けのキャッシュ。Reasons は区切りを選んだ理由 (確定のログ用)。</summary>
internal sealed record SegmentsReading(LanguageMemory? Memory, IReadOnlyList<CompositionSegment> Segments, List<Func<bool, string>> Reasons);

/// <summary>
/// 区間分けの結果を決めるもの: 打った単位・入力途中の子音・前後・自動判定を使うか・学習した語とユーザー辞書の版。
/// 1 キーで何度も引くので、つないだ文字列を作らずに値で比べる (比べる順は、安い真偽値から。単位の並びは最後に参照で比べる)。
/// </summary>
internal readonly struct SegmentsCacheKey : IEquatable<SegmentsCacheKey>
{
    private readonly IReadOnlyList<CompositionUnit> _units;
    private readonly string _pending;
    private readonly string _precedingText;
    private readonly bool? _followingEnglish;
    private readonly bool _endsWithEnglishAndSpace;
    private readonly bool _precedingEnglishName;
    private readonly string _symbolsKey;
    private readonly bool _effectiveManual;
    private readonly int _learnedVersion;
    private readonly int _userWordsVersion;

    public SegmentsCacheKey(IReadOnlyList<CompositionUnit> units, string pending, string precedingText, bool? followingEnglish,
        bool endsWithEnglishAndSpace, bool precedingEnglishName, string symbolsKey, bool effectiveManual, int learnedVersion, int userWordsVersion)
    {
        _units = units;
        _pending = pending;
        _precedingText = precedingText;
        _followingEnglish = followingEnglish;
        _endsWithEnglishAndSpace = endsWithEnglishAndSpace;
        _precedingEnglishName = precedingEnglishName;
        _symbolsKey = symbolsKey;
        _effectiveManual = effectiveManual;
        _learnedVersion = learnedVersion;
        _userWordsVersion = userWordsVersion;
    }

    public bool Equals(SegmentsCacheKey other) =>
        _effectiveManual == other._effectiveManual && _endsWithEnglishAndSpace == other._endsWithEnglishAndSpace &&
        _precedingEnglishName == other._precedingEnglishName && _followingEnglish == other._followingEnglish &&
        _learnedVersion == other._learnedVersion && _userWordsVersion == other._userWordsVersion &&
        string.Equals(_pending, other._pending, StringComparison.Ordinal) &&
        string.Equals(_precedingText, other._precedingText, StringComparison.Ordinal) &&
        string.Equals(_symbolsKey, other._symbolsKey, StringComparison.Ordinal) &&
        // 同じ入力の単位の並びなら、中身を見ない
        (ReferenceEquals(_units, other._units) || SameUnits(other));

    public override bool Equals(object? obj) => obj is SegmentsCacheKey other && Equals(other);

    // 単位の並びが別のインスタンスでも中身が同じなら同じ値なので、中身 (の数) だけで混ぜる
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(_units.Count);
        hash.Add(_pending, StringComparer.Ordinal);
        hash.Add(_precedingText, StringComparer.Ordinal);
        hash.Add(_symbolsKey, StringComparer.Ordinal);
        hash.Add(_followingEnglish);
        hash.Add(_endsWithEnglishAndSpace);
        hash.Add(_precedingEnglishName);
        hash.Add(_effectiveManual);
        hash.Add(_learnedVersion);
        hash.Add(_userWordsVersion);
        return hash.ToHashCode();
    }

    private bool SameUnits(SegmentsCacheKey other)
    {
        var units = _units;
        var theirs = other._units;
        if (units.Count != theirs.Count) return false;
        for (var i = 0; i < units.Count; i++)
        {
            if (!string.Equals(units[i].Kana, theirs[i].Kana, StringComparison.Ordinal) ||
                !string.Equals(units[i].Raw, theirs[i].Raw, StringComparison.Ordinal)) return false;
        }
        return true;
    }
}

/// <summary>未確定の入力の英日の区切り (表示と確定・変換で同じ区切り) と、保護区間 (メンション・URL・パス)。</summary>
internal static class TextSegments
{
    /// <summary>自動判定の区間分け (Mode が Auto のときに使う)。入力中の表示と、Space・Enter で確定・変換するときで同じ区切りになる。</summary>
    public static IReadOnlyList<CompositionSegment> Segments(this TypedText text)
    {
        // 1 キーごとに、表示・Space の扱いなどで何度も呼ばれる。区間分けは重い (打った文字のあらゆる区間を調べる) ので、
        // 打った内容と判定の条件が同じなら前の結果を使い回す。
        var key = SegmentsKey(text);
        return CachedSegments(text, key) is { } cached ? cached.Segments : ComputeSegmentsKept(text, key).Segments;
    }

    private static SegmentsReading? CachedSegments(TypedText text, SegmentsCacheKey key) =>
        text.SegmentsCache is { } cache && cache.TryGetValue(key, out var cached) && ReferenceEquals(cached.Memory, text.Env.LearnedLanguages) ? cached : null;

    private static SegmentsReading ComputeSegmentsKept(TypedText text, SegmentsCacheKey key)
    {
        // 区切りを選んだ理由も、区切りと同じ計算から取る (確定のログが、実際に確定した区切りと食い違わないように。issue #1644)
        var reasons = new List<Func<bool, string>>();
        var reading = new SegmentsReading(text.Env.LearnedLanguages, Adjusted(text, ComputeSegments(text, reasons)[0], reasons), reasons);
        text.SegmentsCache?.Set(key, reading);
        return reading;
    }

    /// <summary>
    /// 区間分けに、設定「記号の形」の区間の直しをかける: 形を決めた対になる記号だけの英語の区間 (GitHub(ぎっと) の ( ) を日本語にし、英単語のすぐ後ろでもその形にする。
    /// 対にならない記号 (Hello! の !・and/or の /) は、英語の中の記号として打ったままにする。直したら理由を reasons に足す。
    /// </summary>
    private static IReadOnlyList<CompositionSegment> Adjusted(TypedText text, IReadOnlyList<CompositionSegment> result, List<Func<bool, string>> reasons)
    {
        // 直すのは、形を設定で決めた対になる記号 (と英語を囲む <>) の英語の区間だけ。無ければ区間を直さない
        // (AnglesAroundEnglish が HashSet と Stack を作るので、先に安く調べる)
        var fixes = false;
        for (var i = 0; i < result.Count; i++)
        {
            var s = result[i];
            if (s.IsEnglish && s.Raw is [var c] && (NotationRules.IsPairedSymbol(c) || c is '<' or '>') && text.Symbols.IsFixed(c))
            {
                fixes = true;
                break;
            }
        }
        if (!fixes) return result;
        var angles = AnglesAroundEnglish(result, OpensAngle(text.Env.Context().PrecedingText));
        bool Fixes(CompositionSegment s, int i) => s.IsEnglish && s.Raw is [var c] && (NotationRules.IsPairedSymbol(c) || angles.Contains(i)) && text.Symbols.IsFixed(c);
        var any = false;
        for (var i = 0; i < result.Count; i++)
        {
            if (Fixes(result[i], i))
            {
                any = true;
                break;
            }
        }
        if (!any) return result;
        var replaced = new CompositionSegment[result.Count];
        for (var i = 0; i < result.Count; i++)
        {
            var s = result[i];
            replaced[i] = Fixes(s, i) ? new CompositionSegment(false, s.Raw, s.Raw) : s;
        }
        reasons.Add(_ => "設定「記号の形」で形を決めた記号を日本語に");
        return replaced;
    }

    /// <summary>
    /// 日本語の区間で開いた &lt; が英語を囲むとき (&lt;PP&gt;)、それを閉じる &gt; と、閉じたすぐ後ろの &lt; (&lt;PP&gt;&lt;QQ&gt;) の区間の番号。
    /// 英語の中で開いた組 (List&lt;int&gt;) と、対の &lt; が無い &gt; は、英語の中の記号なので含めない。
    /// openedBefore は、入力の前で &lt; が開いたままか (&lt;Google Chrome&gt; は、空白で ＜Google を先に確定する)。
    /// </summary>
    private static HashSet<int> AnglesAroundEnglish(IReadOnlyList<CompositionSegment> segments, bool openedBefore)
    {
        var found = new HashSet<int>();
        var openers = new Stack<bool>();  // まだ閉じていない < が英語を囲む記号か
        if (openedBefore) openers.Push(true);
        var previous = '\0';
        for (var i = 0; i < segments.Count; i++)
        {
            foreach (var c in segments[i].Raw)
            {
                var arrow = c == '>' && previous is ('-' or '=');  // -> と => は閉じではない
                previous = c;
                if (arrow) continue;
                if (c == '<')
                {
                    if (segments[i] is { IsEnglish: true, Raw: "<" } && found.Contains(i - 1)) found.Add(i);
                    openers.Push(!segments[i].IsEnglish || found.Contains(i));
                }
                else if (c == '>' && openers.TryPop(out var around) && around && segments[i] is { IsEnglish: true, Raw: ">" }) found.Add(i);
            }
        }
        return found;
    }

    /// <summary>キャレットの前の行で、全角の ＜ が閉じていないか。英語の中の &lt; (x &lt; y) は半角で確定しているので当たらない。</summary>
    private static bool OpensAngle(string? precedingText) =>
        precedingText is not null && precedingText.LastIndexOf('＜') > precedingText.LastIndexOfAny(['＞', '\r', '\n']);

    /// <summary>
    /// 区間分けと、その英日の区切りの別案 (count 案まで。先頭は <see cref="Segments"/> と同じ区切り)。
    /// 案は <see cref="Segments"/> と同じ順番で作る (<see cref="ComputeSegments"/> → <see cref="Adjusted"/>)。区切りの理由は捨てる。
    /// </summary>
    public static IEnumerable<IReadOnlyList<CompositionSegment>> SegmentAlternatives(this TypedText text, int count) =>
        ComputeSegments(text, [], count).Select(a => Adjusted(text, a, []));

    /// <summary>今の区切り (Segments) を選んだ理由。確定のログに書く (issue #1644)。</summary>
    public static string ExplainSegments(this TypedText text)
    {
        var key = SegmentsKey(text);
        var reasons = CachedSegments(text, key)?.Reasons ?? ComputeSegmentsKept(text, key).Reasons;
        return string.Join("; ", reasons.Select(r => r(text.Env.Settings.LogTypedText)));
    }

    /// <summary>区間分けの結果を決めるもの (打った単位・入力途中の子音・前後・自動判定を使うか・学習した語とユーザー辞書の版)。</summary>
    private static SegmentsCacheKey SegmentsKey(TypedText text)
    {
        var env = text.Env;
        var context = env.Context();
        return new(text.Units, text.Pending, context.PrecedingText ?? "", context.FollowingEnglish, context.EndsWithEnglishAndSpace,
            context.PrecedingEnglishName, text.Symbols.Key, text.EffectiveManual,
            env.LearnedLanguages?.Version ?? -1, env.Detector.Engine.UserWords.Version);
    }

    /// <summary>打った文字の from 番目から to 番目までを区切る条件。</summary>
    internal static SegmentConditions Conditions(this TypedText text, int from = 0, int? to = null)
    {
        var context = text.Env.Context();
        return new SegmentConditions
        {
            Before = context.PrecedingText + text.Raw[..from],
            BeforeEnglish = (to is null || to == text.Raw.Length) && context.FollowingEnglish == true,
            Manual = text.EffectiveManual,
            EnglishMentions = text.EnglishMentions,
            SlashAsDot = from == 0 && text.Units is [{ Kana: "・", Raw: "/" }, ..],
            ZSymbols = text.Env.Settings.ZSymbols,
            AfterEnglish = from == 0 && context.PrecedingEnglish == true,
            // キャレットの前が空白で終わる英語なら英文の続きなので、英単語のすぐ後ろの , . も半角のまま
            PunctuateAfterEnglish = !context.EndsWithEnglishAndSpace,
            Learned = text.Env.LearnedLanguages,
            KeepUnitReadings = text.Env.Settings.InputLayout == Input.InputLayout.Sky,
        };
    }

    /// <summary>
    /// 名前を紹介する英文の名前か。辞書にないローマ字の名前も英字で残す。
    /// 手動・明示的な日本語学習・後ろの日本語は優先する。
    /// </summary>
    private static bool IsNameInEnglishSentence(TypedText text)
    {
        var context = text.Env.Context();
        // 前が名前を言う英文でなければ、打った英字 (原文) を作らない
        if (!context.PrecedingEnglishName || context.FollowingEnglish == false || text.EffectiveManual) return false;
        if (text.Raw is not { Length: > 0 } raw) return false;
        for (var i = 0; i < raw.Length; i++) if (!char.IsAsciiLetter(raw[i])) return false;
        return text.Env.LearnedLanguages?.Get(raw.ToLowerInvariant()) != false;
    }

    /// <summary>
    /// 区間分けと、その英日の区切りの別案 (count 案まで。先頭が表示・確定に使う区切り)。reasons には先頭の区切りの理由を足す。
    /// 別案は <see cref="CompositionDetector.SegmentAlternatives"/> の案。
    /// 英文の中の名前・保護区間・半角の開き括弧・手動のように、決まりで区切ったときは別案を出さない
    /// (決まりで決めた区切りを、語の重みの案で崩さない)。
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<CompositionSegment>> ComputeSegments(TypedText text, List<Func<bool, string>> reasons, int count = 1)
    {
        if (IsNameInEnglishSentence(text))
        {
            reasons.Add(_ => "名前を紹介する英文の続きなので英字のまま");
            return [[new CompositionSegment(true, "", text.Raw)]];
        }
        var alternatives = SegmentWithProtection(text, TypedMarks.Read(text), reasons, text.EffectiveManual ? 1 : count);
        if (HalfWidthWordPrefixes(text, alternatives[0]) is { Count: > 0 } halfWidth)
        {
            // 区切り直した結果だけが確定するので、最初の区切りの理由は捨てる
            reasons.Clear();
            reasons.Add(_ => "後ろが英語なので語の頭の記号を半角にして区切り直した");
            return SegmentWithProtection(text, TypedMarks.Read(text, halfWidth), reasons, 1);
        }
        return alternatives;
    }

    /// <summary>保護区間を英字のまま区切る。保護区間があれば別案は出さない (1 案だけ)。</summary>
    private static IReadOnlyList<IReadOnlyList<CompositionSegment>> SegmentWithProtection(TypedText text, IReadOnlyList<CompositionUnit> units, List<Func<bool, string>> reasons, int count)
    {
        var env = text.Env;
        var spans = text.ProtectedSpans();
        if (spans.Count == 0) return env.Detector.SegmentAlternatives(text.PreparedOf(units), text.Pending, text.Conditions(), count, reasons);
        var raw = text.Raw;
        var result = new List<CompositionSegment>();
        var start = 0;
        foreach (var span in spans)
        {
            AddGap(start, span.Start);
            result.Add(new CompositionSegment(true, "", raw.Substring(span.Start, span.Length)) { IsProtected = true });
            var length = span.Length;
            reasons.Add(_ => $"保護区間 ({length} 文字。メンション・URL・メール・パス) は英字のまま");
            start = span.End;
        }
        AddGap(start, raw.Length);
        return [result];

        void AddGap(int from, int to)
        {
            if (from == to) return;
            var gapUnits = text.UnitsInRawRange(units, from, to, out var pending);
            var segments = env.Detector.Segment(gapUnits, pending, text.Conditions(from, to), reasons);
            // 内部の区切りの子音は後の保護文字列とは結合しない。末尾の Pending は表示側が扱う。
            if (to < raw.Length && pending.Length > 0 && !segments[^1].IsEnglish)
                segments = [.. segments.Take(segments.Count - 1), segments[^1] with
                    { Kana = segments[^1].Kana + env.Detector.Romaji.ConvertLenient(pending.ToLowerInvariant(), final: true) }];
            result.AddRange(segments);
        }
    }

    /// <summary>
    /// 単位 units のうち、打った英字の [from, to) に入るもの。pending は、その範囲の最後の単位の後ろに入る入力途中の子音。
    /// 範囲の境が単位の途中に入ったら、範囲の打った英字を断片として読み直す。
    /// </summary>
    public static List<CompositionUnit> UnitsInRawRange(this TypedText text, IReadOnlyList<CompositionUnit> units, int from, int to, out string pending)
    {
        var selected = new List<CompositionUnit>();
        var offset = 0;
        var partial = false;
        foreach (var unit in units)
        {
            var end = offset + unit.Raw.Length;
            if (offset < to && end > from)
            {
                partial |= offset < from || end > to;
                selected.Add(unit);
            }
            offset = end;
        }
        if (partial)
        {
            // 構造の境界がローマ字単位の途中に入った場合だけ、その区間の原文を読み直す。
            var fragment = TypedText.Fragment(text.Raw[from..to], text.Env);
            pending = fragment.Pending;
            return [.. TypedMarks.Read(fragment)];
        }
        pending = to > offset ? text.Raw[Math.Max(from, offset)..to] : "";
        return selected;
    }

    /// <summary>
    /// 打ち始めに打った / (/repro のコマンド) は、打った時点ではまだ後ろが分からないので中黒になる。続けて打った / ごと、
    /// すぐ後ろが英語なら半角にする (・repro: issue #1736)。半角にする単位の番号を返す。
    /// ほかの記号 (*excel の *) の形は、表示・確定するときに決める (<see cref="NotationRules.Show"/>)。
    /// </summary>
    private static HashSet<int>? HalfWidthWordPrefixes(TypedText text, IReadOnlyList<CompositionSegment> segments)
    {
        var units = text.Units;
        var slashAsDot = false;
        for (var i = 0; i < units.Count; i++) if (IsSlashAsDot(units[i])) { slashAsDot = true; break; }
        if (!slashAsDot) return null;

        HashSet<int>? halfWidth = null;
        var offset = 0;
        for (var i = 0; i < units.Count; i++)
        {
            offset += units[i].Raw.Length;
            if (!IsSlashAsDot(units[i]) || (i > 0 && units[i - 1].Raw != " ")) continue;
            var next = i + 1;
            var nextOffset = offset;
            while (next < units.Count && units[next].Raw == units[i].Raw)
            {
                nextOffset += units[next].Raw.Length;
                next++;
            }
            var startsEnglish = next < units.Count
                ? IsEnglishAt(segments, nextOffset) && char.IsAsciiLetter(units[next].Raw[0])
                : text.Pending.Length > 0 && segments.Count > 0 && segments[^1].IsEnglish;
            if (startsEnglish)
            {
                halfWidth ??= [];
                for (var k = i; k < next; k++) halfWidth.Add(k);
            }
            i = next - 1;
            offset = nextOffset;
        }
        return halfWidth;
    }

    private static bool IsEnglishAt(IReadOnlyList<CompositionSegment> segments, int offset)
    {
        var pos = 0;
        for (var s = 0; s < segments.Count; s++)
        {
            var end = pos + segments[s].Raw.Length;
            if (offset < end) return segments[s].IsEnglish;
            pos = end;
        }
        return false;
    }

    private static bool IsSlashAsDot(CompositionUnit unit) => unit is { Raw: "/", Kana: not "/" };

    /// <summary>今の原文の保護区間 (原文が変わったら再計算する)。</summary>
    public static IReadOnlyList<ProtectedSpan> ProtectedSpans(this TypedText text) =>
        ProtectedSpans(text.Raw, text.Units is [{ Kana: "・", Raw: "/" }, ..], text.EnglishMentions);

    /// <summary>打った文字 raw の保護区間。slashAtStart なら、先頭の / は打ち始めの / を ・ にしたもの。</summary>
    public static IReadOnlyList<ProtectedSpan> ProtectedSpans(string raw, bool slashAtStart, bool englishMentions)
    {
        // 打ち始めの / を ・ にしたときは、続けて打った文字と合わせて / から始まるパス (/kyou) にしない。
        var spans = slashAtStart ? ProtectedSpanScanner.Scan(raw[1..]).Select(s => s with { Start = s.Start + 1 }).ToList() : ProtectedSpanScanner.Scan(raw);
        return englishMentions ? spans : spans.Where(s => s.Kind != ProtectedKind.Mention).ToList();
    }

    /// <summary>原文全体が 1 つの保護区間か (自動変換・幅変換・誤字補正の対象外)。</summary>
    public static bool IsProtectedRaw(this TypedText text)
    {
        var spans = text.ProtectedSpans();
        return !text.IsEmpty && spans.Count == 1 && spans[0].Start == 0 && spans[0].End == text.Raw.Length;
    }

    /// <summary>原文の末尾が保護区間で終わっているか (Space/Enter/Tab/確定で原文のまま確定する)。</summary>
    public static bool HasProtectedTail(this TypedText text) => text.ProtectedSpans() is [.., var last] && last.End == text.Raw.Length;
}
