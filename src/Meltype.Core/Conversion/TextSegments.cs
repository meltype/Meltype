// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Text;
using Meltype.Config;
using Meltype.Detection;
using Meltype.Dictionary;
using Meltype.Notation;

namespace Meltype.Conversion;

/// <summary>区間分けのキャッシュ。Reasons は区切りを選んだ理由 (確定のログ用)。</summary>
internal sealed record SegmentsReading(LanguageMemory? Memory, IReadOnlyList<CompositionSegment> Segments, List<Func<bool, string>> Reasons);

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

    private static SegmentsReading? CachedSegments(TypedText text, string key) =>
        text.SegmentsCache is { } cache && cache.TryGetValue(key, out var cached) && ReferenceEquals(cached.Memory, text.Env.LearnedLanguages) ? cached : null;

    private static SegmentsReading ComputeSegmentsKept(TypedText text, string key)
    {
        // 区切りを選んだ理由も、区切りと同じ計算から取る (確定のログが、実際に確定した区切りと食い違わないように。issue #1644)
        var reasons = new List<Func<bool, string>>();
        var reading = new SegmentsReading(text.Env.LearnedLanguages, Adjusted(text, ComputeSegments(text, reasons)[0], reasons), reasons);
        text.SegmentsCache?.Set(key, reading);
        return reading;
    }

    /// <summary>
    /// 区間分けに、設定「記号の形」の区間の直しをかける: 形を決めた対になる記号だけの英語の区間 (GitHub(ぎっと) の ( ) を日本語にし、英単語のすぐ後ろでもその形にする。
    /// 対にならない記号 (Hello! の !) は、英語の中の記号として打ったままにする。・ にした / だけは、語の区切りなので英語の中でも ・ にする (and/or → and・or)。直したら理由を reasons に足す。
    /// </summary>
    private static IReadOnlyList<CompositionSegment> Adjusted(TypedText text, IReadOnlyList<CompositionSegment> result, List<Func<bool, string>> reasons)
    {
        var angles = AnglesAroundEnglish(result, OpensAngle(text.Env.Context().PrecedingText));
        bool Fixes(CompositionSegment s, int i) => s.IsEnglish && s.Raw is [var c] && (NotationRules.IsPairedSymbol(c) || angles.Contains(i)) && text.Symbols.IsFixed(c);
        if (result.Where(Fixes).Any())
        {
            result = [.. result.Select((s, i) => Fixes(s, i) ? new CompositionSegment(false, s.Raw, s.Raw) : s)];
            reasons.Add(_ => "設定「記号の形」で形を決めた記号を日本語に");
        }
        if (LigatureSpans(text) is { Count: > 0 } ligatures)
        {
            result = WithSymbols(result, ligatures, typed => typed);
            reasons.Add(_ => "設定「記号の合成」で字が変わる記号を日本語に");
        }
        if (MiddleDotSpans(text) is { Count: > 0 } dots)
        {
            result = WithSymbols(result, dots, _ => "・");
            reasons.Add(_ => "設定「記号の形」で ・ にした / を日本語に");
        }
        return result;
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

    /// <summary>区間分けの結果を決めるもの (打った単位・入力途中の子音・前後・自動判定を使うか・学習した語とユーザー辞書の版) をつないだもの。</summary>
    private static string SegmentsKey(TypedText text)
    {
        var env = text.Env;
        var context = env.Context();
        var key = new StringBuilder();
        foreach (var unit in text.Units) key.Append(unit.Kana).Append('\u0001').Append(unit.Raw).Append('\u0002');
        key.Append('\u0003').Append(text.Pending).Append('\u0003').Append(context.PrecedingText).Append('\u0003')
            .Append(context.FollowingEnglish switch { true => 'E', false => 'J', null => '-' })
            .Append(context.EndsWithEnglishAndSpace ? 'P' : '-').Append(context.PrecedingEnglishName ? 'N' : '-').Append(text.Symbols.Key).Append(text.Ligatures).Append(text.StartingSlash)
            .Append(text.EffectiveManual ? 'M' : '-')
            .Append(env.LearnedLanguages?.Version ?? -1).Append(':').Append(env.Detector.Engine.UserWords.Version);
        return key.ToString();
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
            SlashAsDot = from == 0 && text.SlashIsNotCommand(),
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
        return context.PrecedingEnglishName && context.FollowingEnglish != false && !text.EffectiveManual &&
            text.Raw is { Length: > 0 } raw && raw.All(char.IsAsciiLetter) && text.Env.LearnedLanguages?.Get(raw.ToLowerInvariant()) != false;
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
        // 設定「記号の合成」の記号の途中から始まる保護区間 (P/\Q の \Q) は、守ると記号が分かれるので守らない
        var ligatures = LigatureSpans(text);
        var spans = text.ProtectedSpans().Where(span => !ligatures.Any(ligature => ligature.Start < span.Start && span.Start < ligature.End)).ToList();
        if (spans.Count == 0) return env.Detector.SegmentAlternatives(units, text.Pending, text.Conditions(), count, reasons);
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

    /// <summary>設定「記号の合成」で字が変わる記号の、打った英字の中の範囲。保護区間の中の記号 (URL の a--b) は除く。</summary>
    private static List<(int Start, int End)> LigatureSpans(TypedText text)
    {
        var spans = new List<(int Start, int End)>();
        foreach (var (unit, row) in LigatureUnits.Find(text.Units, text.Ligatures))
        {
            var start = text.Units.Take(unit).Sum(u => u.Raw.Length);
            if (!text.ProtectedSpans().Any(span => span.Start <= start && start < span.End)) spans.Add((start, start + row.Length));
        }
        return spans;
    }

    /// <summary>設定「記号の形」で ・ にした / の、打った英字の中の範囲。保護区間の中 (URL・パス) と、数字の間 (3/4) は除く。</summary>
    private static List<(int Start, int End)> MiddleDotSpans(TypedText text)
    {
        if (!text.Symbols.SlashIsMiddleDot) return [];
        var raw = text.Raw;
        // 入力欄の先頭のコマンド・パス (/help・/usr/bin) は、中黒から始まる読みでも打ったまま
        var spans = ProtectedSpans(raw, text.StartingSlash == StartingSlash.WordSeparator && raw is ['/', ..], text.EnglishMentions);
        return [.. Enumerable.Range(0, raw.Length)
            .Where(i => raw[i] == '/' && !(i > 0 && i + 1 < raw.Length && char.IsAsciiDigit(raw[i - 1]) && char.IsAsciiDigit(raw[i + 1])) && !spans.Any(span => span.Start <= i && i < span.End))
            .Select(i => (i, i + 1))];
    }

    /// <summary>
    /// 区間分け segments の、英語の区間に入っている記号 symbols (wow--great の --、a_|_b の _|_) を、変換を通す日本語の区間にする。reading は打った記号の読み。日本語の区間の中の記号は、変換するときに分ける (<see cref="RepeatedMarks"/>)。
    /// 先に記号で区切ると、記号の前後の英字がそれぞれを英語とみる手がかりにならない (one->two が おね→two になる) ので、区間分けの後で分ける。
    /// </summary>
    private static List<CompositionSegment> WithSymbols(IReadOnlyList<CompositionSegment> segments, List<(int Start, int End)> symbols, Func<string, string> reading)
    {
        var result = new List<CompositionSegment>();
        var start = 0;
        foreach (var segment in segments)
        {
            var end = start + segment.Raw.Length;
            var from = start;
            foreach (var symbol in symbols.Where(l => l.Start < end && l.End > start && (segment.IsEnglish || l.Start < start || l.End > end)))
            {
                Add(from, symbol.Start);
                if (symbol.Start >= start) result.Add(SymbolSegment(symbol));
                from = Math.Min(symbol.End, end);
            }
            Add(from, end);
            start = end;

            void Add(int left, int right)
            {
                if (left >= right) return;
                var (head, tail) = (left - (end - segment.Raw.Length), end - right);
                // 日本語の区間から除くのは端の記号だけで、記号の読みは打った文字と同じ長さ
                result.Add(segment with { Raw = segment.Raw[head..^tail], Kana = segment.IsEnglish ? segment.Kana : segment.Kana[head..^tail] });
            }
        }
        return result;

        CompositionSegment SymbolSegment((int Start, int End) span)
        {
            var typed = string.Concat(segments.Select(s => s.Raw))[span.Start..span.End];
            return new CompositionSegment(false, reading(typed), typed);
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
    private static HashSet<int> HalfWidthWordPrefixes(TypedText text, IReadOnlyList<CompositionSegment> segments)
    {
        var units = text.Units;
        if (!units.Any(IsSlashAsDot)) return [];
        // 打った英字の 1 文字ずつが英語の区間か
        var english = new List<bool>();
        foreach (var segment in segments) foreach (var _ in segment.Raw) english.Add(segment.IsEnglish);
        var offsets = new int[units.Count];
        for (int i = 0, offset = 0; i < units.Count; offset += units[i].Raw.Length, i++) offsets[i] = offset;
        bool IsWordPrefix(int i) => IsSlashAsDot(units[i]) && (i == 0 || units[i - 1].Raw == " ");
        // i 番目の単位 (最後の単位の後ろなら入力途中の子音) が英語の区間の英字で始まるか
        bool StartsEnglish(int i) => i < units.Count ? offsets[i] < english.Count && english[offsets[i]] && char.IsAsciiLetter(units[i].Raw[0])
            : text.Pending.Length > 0 && segments.Count > 0 && segments[^1].IsEnglish;

        var halfWidth = new HashSet<int>();
        for (var i = 0; i < units.Count; i++)
        {
            if (!IsWordPrefix(i)) continue;
            var next = i + 1;
            while (next < units.Count && units[next].Raw == units[i].Raw) next++;
            if (StartsEnglish(next)) halfWidth.UnionWith(Enumerable.Range(i, next - i));
            i = next - 1;
        }
        return halfWidth;
    }

    private static bool IsSlashAsDot(CompositionUnit unit) => unit is { Raw: "/", Kana: not "/" };

    /// <summary>先頭の / が中黒か語の区切り (<see cref="StartingSlash"/>) で、続く字と合わせてコマンド・パスにしないか。</summary>
    private static bool SlashIsNotCommand(this TypedText text) =>
        text.Units is [{ Kana: "・", Raw: "/" }, ..] || text.StartingSlash == StartingSlash.WordSeparator && text.Raw is ['/', ..];

    /// <summary>今の原文の保護区間 (原文が変わったら再計算する)。</summary>
    public static IReadOnlyList<ProtectedSpan> ProtectedSpans(this TypedText text) =>
        ProtectedSpans(text.Raw, text.SlashIsNotCommand(), text.EnglishMentions);

    /// <summary>打った文字 raw の保護区間。slashAtStart なら、先頭の / は中黒か語の区切り (StartingSlash)。</summary>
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
