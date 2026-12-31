// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using Meltype.Conversion.Utility;
using Meltype.Detection;
using Meltype.Libraries.Chars;

namespace Meltype.Conversion;

/// <summary>変換を始めたときの文節 (<see cref="Sentences.Start"/>)。種類ごとに、前に選んだ候補の当て方が違う。</summary>
internal abstract record StartedSentence
{
    private StartedSentence() { }

    /// <summary>入力の全体に一致したユーティリティ変換の Replace の文節。前に選んだ候補は、候補の順 (注記と同じ順) を変えずに選択だけ戻す。</summary>
    public sealed record Fixed(Clause.Fixed Utility) : StartedSentence;

    /// <summary>区切りを変換した文節の並び (英日の区切りの別案があれば文全体の文節 1 つ)。</summary>
    public sealed record Built(List<Clause> Clauses) : StartedSentence;
}

/// <summary>変換を始める: 打ったものから文の案 (文節の並び) を組み立てる。英日の区切りの別案・ユーティリティ変換・ローマ字の文の変換。</summary>
internal static class Sentences
{
    /// <summary>ローマ字のまま入った文か (英字を含み、半角の英数字・記号・空白だけ)。</summary>
    internal static bool IsRomajiText(string text) =>
        text.Any(char.IsAsciiLetter) && text.All(c => c is >= ' ' and <= '~') && text.Trim().Length > 0;

    /// <summary>
    /// ローマ字の文を、打ったときと同じ判定で日本語にする。空白で区切った語ごとに英語 / 日本語を判定し (前の語が英語かも手がかりにする)、
    /// 続く日本語の語はつなげて 1 つの文として変換する (asita no → 明日の)。英語の語は前後に空白を残す
    /// (asita no meeting de review shimasu → 明日の meeting で review します)。
    /// </summary>
    internal static string ConvertRomajiText(ConversionEnv env, string text)
    {
        var output = new StringBuilder();
        var kana = new StringBuilder();
        var englishWords = 0;
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            // 前の語が日本語でも「日本語の続き」とはしない (空白で区切って打った語なので、語の途中ではない)。
            // 英語の語が 2 語以上続いた後は、打つときと同じく英文の続き (this is + a)
            var context = TextContext.None with { PrecedingText = output.ToString() + kana, PrecedingEnglish = englishWords > 0 ? true : null, PrecedingEnglishSentence = englishWords >= 2 };
            var typedEnv = env.ForFragment() with { Context = () => context };
            var segments = TypedText.TypedOf(TextEdits.OfLetters(word), typedEnv).Segments();
            var shown = TextComposer.TypedSpans(segments, env);
            for (var i = 0; i < segments.Count; i++)
            {
                var segment = segments[i];
                if (!segment.IsEnglish)
                {
                    kana.Append(segment.Kana);
                    continue;
                }
                // 英語の語: 前の日本語をまとめて変換してから、空白で区切って足す
                if (kana.Length > 0) output.Append(EngineClauses.Convert(env, kana.ToString(), EngineClauses.SegmentBefore(env, output.ToString()), ConversionUse.Sentence));
                kana.Clear();
                if (output.Length > 0 && output[^1] != ' ') output.Append(' ');
                output.Append(shown[i].Text).Append(' ');
            }
            englishWords = segments.Count > 0 && segments[^1].IsEnglish ? (segments.Count == 1 ? englishWords + 1 : 1) : 0;
        }
        if (kana.Length > 0) output.Append(EngineClauses.Convert(env, kana.ToString(), EngineClauses.SegmentBefore(env, output.ToString()), ConversionUse.Sentence));
        return output.ToString().TrimEnd();
    }

    /// <summary>
    /// 区切りを文節にして変換する (<see cref="EngineClauses.BuildClauses"/>)。英日の区切りの別案があるか、変換エンジンが文全体の候補を返せて文節が 2 つ以上あれば、
    /// 文全体を 1 つの文節にして、文の候補 (<see cref="SentenceCandidates"/>) を候補にする。
    /// F6〜F8 でかなにして見せているときは、打った英字をすべてローマ字として読んで変換する。文節が無ければ null。direct は英数 (Composition の CompositionState.Direct) か。
    /// </summary>
    internal static StartedSentence? Start(CompositionTextState text, ConversionEnv env, bool preferJapanese, bool direct, string? selectionAtStart = null)
    {
        var asKana = text.Mode.IsKana();
        var typed = TypedText.Of(text, env);
        var segments = asKana ? typed.AllJapaneseSegments() : typed.ConversionSegments();
        // 入力の全体が日本語の区間 1 つのときの読み
        var reading = segments is [{ IsEnglish: false, Kana.Length: > 0 } only] ? only.Kana : null;
        var utility = UtilityConversions.Convert(UtilityInputOf(text, env, reading, direct, selectionAtStart));
        if (utility is { Placement: UtilityPlacement.Replace })
        {
            return new StartedSentence.Fixed(new Clause.Fixed(utility.Reading ?? typed.Raw, utility.Reading is null, [.. utility.Candidates])
            {
                Raw = typed.Raw,
                FixedColors = utility.Colors,
                NotLearned = [.. utility.NotLearned],
            });
        }
        if (utility is not null)
        {
            var converted = EngineClauses.BuildClauses(text, env, segments, preferJapanese, ConversionUse.Sentence).Clauses;
            return converted.Count == 0 ? null : new StartedSentence.Built([WithUtility(text, env, converted, utility, reading, preferJapanese)]);
        }
        // 区切りの別案があれば、別案ごとに変換した文を 1 つの文節の候補にする (issue #1737)
        var alternatives = asKana ? [segments] : typed.ConversionSegmentAlternatives(MaxSegmentationAlternatives);
        var first = EngineClauses.BuildClauses(text, env, alternatives[0], preferJapanese, ConversionUse.Sentence);
        if (first.Clauses.Count == 0) return null;
        // 文全体の候補を返せる変換エンジンでは、文節が 2 つ以上あれば、候補が 1 つでも文全体の文節にする。
        // 文全体の候補が後から届いたときに、文節ごとの選択から文全体の文節に替わって、選んでいる範囲が動かないようにする
        var sentences = env.LiveQuery is null && env.Conversion.HasSentences;
        var always = sentences && first.Clauses.Count > 1;
        if (alternatives.Count == 1 && !always) return new StartedSentence.Built(first.Clauses);
        List<BuiltClauses> built = [first, .. OtherAlternatives(text, env, alternatives, preferJapanese)];
        return new StartedSentence.Built(WholeSentenceClause(text, env, built, sentences, always) is { } whole ? [whole] : first.Clauses);
    }

    /// <summary>
    /// 変換を始めたときに選ぶ文節。打った記号だけの文節 ("kyou" の "・kyou! の !) と保護区間 ("@user" の @user。打ったままの 1 つしか候補が無い) は飛ばす
    /// (選び直したいのはたいてい中の語)。
    /// </summary>
    internal static int InitialClause(IReadOnlyList<Clause> clauses) =>
        Enumerable.Range(0, clauses.Count).FirstOrDefault(i => !EngineClauses.IsSymbols(clauses[i]) && clauses[i] is not Clause.English { Built: [_] });

    // 変換の候補に出す英日の区切りの案の数 (いちばん良い案を含む)
    private const int MaxSegmentationAlternatives = 4;

    // 文全体の文節の候補に並べる文の数の上限 (文節が 1 つの案の、その文節の候補は数えない)。変換エンジンにも、読みの区間ごとにこの数を頼む
    internal const int MaxSentences = 30;

    /// <summary>英日の区切りの案のうち 2 番目以降の文節。空になった案は除く。</summary>
    private static List<BuiltClauses> OtherAlternatives(CompositionTextState text, ConversionEnv env, IReadOnlyList<IReadOnlyList<CompositionSegment>> alternatives, bool preferJapanese) =>
        [.. alternatives.Skip(1).Select(a => EngineClauses.BuildClauses(text, env, a, preferJapanese, ConversionUse.Alternative)).Where(c => c.Clauses.Count > 0)];

    /// <summary>
    /// 区切りの案ごとの文節 (先頭がいちばん良い案) を、文全体の 1 つの文節にする。候補は文の候補 (<see cref="SentenceCandidates"/>。sentences なら
    /// 変換エンジンの文全体の候補も組み合わせる) の後ろに、文節が 1 つの案のその文節の候補 (sushi → 寿司 の 鮨・すし)。
    /// 文の候補が 1 つだけなら、always のときだけ文全体の文節にする (それ以外は null)。
    /// </summary>
    private static Clause? WholeSentenceClause(CompositionTextState text, ConversionEnv env, List<BuiltClauses> alternatives, bool sentences, bool always)
    {
        var texts = new Dictionary<string, IReadOnlyList<Clause>>(StringComparer.Ordinal);
        foreach (var clauses in SentenceCandidates(text, env, alternatives, sentences))
        {
            texts.TryAdd(string.Concat(clauses.Select(c => c.First)), clauses);
            if (texts.Count == MaxSentences) break;
        }
        if (texts.Count < 2 && !always) return null;
        // どちらも日本語 1 文節の読み分け (tanni の 単に/単位 など) で、別案の読みが学習済みなら先頭にする
        var keys = texts.Keys.ToList();
        if (alternatives[0].Clauses is [var first] && !first.IsEnglish && env.LearnedConversion(first.Reading, text) != first.First)
        {
            var learned = keys.FindIndex(1, k => texts[k] is [var alt] && !alt.IsEnglish && env.LearnedConversion(alt.Reading, text) == alt.First);
            if (learned > 0)
            {
                var chosen = keys[learned];
                keys.RemoveAt(learned);
                keys.Insert(0, chosen);
            }
        }
        var typed = TypedText.Of(text, env);
        var whole = new Clause.Whole(typed.AllKana(final: true), keys, texts) { Raw = typed.Raw };
        return whole with { Built = WithSingleClauseCandidates(whole, whole.Built, c => c.Built) };
    }

    /// <summary>
    /// 文全体の文節の候補の文 (同じ文字の列の文を含む)。1 番目は今の変換の結果 (いちばん良い案。Zenzai・文脈の規則・学習で直したもの)。
    /// 2 番目以降は、案ごとに、変換エンジンが答えた読みの区間 (<see cref="EngineSpan"/>) の文節を、その区間の文全体の候補で置き換えた文。
    /// 区間ごとの選び方は、案の文節のまま (順位 0) と、文全体の候補の n 番目 (順位 n + 1)。案の順位と区間ごとの順位の和の小さい順に並べ、
    /// 和が同じなら案の順位の小さい順にする。英日の区切りの判定と変換エンジンのコストは比べられる値でないので、順位で組み合わせる。
    /// sentences でなければ、文全体の候補は頼まず、案ごとの文だけ。
    /// </summary>
    private static IEnumerable<IReadOnlyList<Clause>> SentenceCandidates(CompositionTextState text, ConversionEnv env, List<BuiltClauses> alternatives, bool sentences)
    {
        // 案ごと・区間ごとの選び方 (0 番目は案の文節のまま: null)
        var choices = alternatives.Select(a => a.Spans.Select(span => (IReadOnlyList<List<Clause>?>)[null, .. sentences ? DistinctSentences(EngineClauses.SentenceClauses(text, env, span) ?? [], a.Clauses.Skip(span.Start).Take(span.Count)) : []]).ToList()).ToList();
        var maxSum = alternatives.Count - 1 + choices.Max(spans => spans.Sum(s => s.Count - 1));
        for (var sum = 0; sum <= maxSum; sum++)
        {
            for (var rank = 0; rank < alternatives.Count && rank <= sum; rank++)
            {
                foreach (var picks in Picks(choices[rank].Select(s => s.Count).ToList(), sum - rank))
                    yield return Replaced(alternatives[rank], choices[rank], picks);
            }
        }
    }

    /// <summary>
    /// 区間の文全体の候補 sentences のうち、文字の列が案の文節 answer とも、前の候補とも違うもの。区間ごとに重複を除くと、組み合わせた文はどれも違う文になり、
    /// <see cref="WholeSentenceClause"/> は <see cref="MaxSentences"/> 文を作れば止まる (重複が残ると、答えの直しや敬語の書き換えで同じ文になる候補が多いとき、組み合わせをすべて作る)。
    /// </summary>
    private static IEnumerable<List<Clause>> DistinctSentences(IEnumerable<List<Clause>> sentences, IEnumerable<Clause> answer)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { string.Concat(answer.Select(c => c.First)) };
        return sentences.Where(s => seen.Add(string.Concat(s.Select(c => c.First))));
    }

    /// <summary>区間ごとに 0 以上 counts[i] 未満の番号を選ぶ選び方のうち、番号の和が total のもの (先の区間の番号が小さい順)。</summary>
    private static IEnumerable<int[]> Picks(List<int> counts, int total)
    {
        var picks = new int[counts.Count];
        return Fill(0, total);

        IEnumerable<int[]> Fill(int index, int rest)
        {
            if (index == counts.Count)
            {
                if (rest == 0) yield return [.. picks];
                yield break;
            }
            for (var pick = 0; pick < counts[index] && pick <= rest; pick++)
            {
                picks[index] = pick;
                foreach (var found in Fill(index + 1, rest - pick)) yield return found;
            }
        }
    }

    /// <summary>案 alternative の文節のうち、区間ごとに選んだ文全体の候補 (choices の picks 番目) の区間を置き換えた文節。</summary>
    private static List<Clause> Replaced(BuiltClauses alternative, List<IReadOnlyList<List<Clause>?>> choices, int[] picks)
    {
        var clauses = alternative.Clauses.ToList();
        // 後ろの区間から置き換えて、前の区間の位置をずらさない
        for (var i = alternative.Spans.Count - 1; i >= 0; i--)
        {
            if (choices[i][picks[i]] is not { } replacement) continue;
            var span = alternative.Spans[i];
            clauses.RemoveRange(span.Start, span.Count);
            clauses.InsertRange(span.Start, replacement);
        }
        return clauses;
    }

    /// <summary>
    /// 文全体の文節の候補 candidates の後ろに、文節が 1 つの案のその文節の候補を足した並び。listed は文節の候補の一覧
    /// (Composition が変換エンジンの一覧を開いていれば、その一覧の候補)。
    /// </summary>
    internal static List<string> WithSingleClauseCandidates(Clause.Whole whole, IReadOnlyList<string> candidates, Func<Clause, IReadOnlyList<string>> listed) =>
        ClauseCandidates.Distinct([.. candidates, .. whole.Alternatives.Values.Where(c => c is [_]).SelectMany(c => listed(c[0]))]);

    /// <summary>
    /// ユーティリティ変換に渡す入力。reading は入力の全体が日本語の区間 1 つのときの読み (それ以外は null)。
    /// direct は英数 (Composition の <c>CompositionState.Direct</c>) か。
    /// </summary>
    internal static UtilityInput UtilityInputOf(CompositionTextState text, ConversionEnv env, string? reading, bool direct, string? selectionAtStart = null)
    {
        var context = new UtilityContext(env.Settings, env.Sources.Now(), env.Clipboard, env.NowPlaying, env.Sources.GitHubTitles(), env.OtherTipVersion, env.Context().PrecedingText, env.Sources.UserDictionary, selectionAtStart);
        return new UtilityInput(TypedText.Of(text, env), reading, direct, context);
    }

    /// <summary>
    /// 読み全体を 1 つの文節にして、普通の変換の候補のかなの後ろ (絵文字・打ったままの英字より前) に、ユーティリティ変換の候補を足す
    /// (Prepend なら普通の変換の候補の前に足して、最初の候補にする。AfterFirst なら最初の候補と辞書の語の後ろ、かなの前に足す)。
    /// Prepend・AfterFirst は、後で足す変換エンジンの候補 (<see cref="ClauseCandidates.WithEngineCandidates"/>) を Leading で前に割り込ませない。
    /// 変換エンジンが文節を分けたら (じこうの|あいさつ)、読み全体をその文節だけで変換し直す。
    /// reading が null (入力が日本語の区間 1 つでない: ;ty・pr-template) なら、打った半角全体を英語の文節 1 つにする。
    /// </summary>
    private static Clause WithUtility(CompositionTextState text, ConversionEnv env, List<Clause> clauses, UtilityCandidates utility, string? reading, bool preferJapanese)
    {
        var clause = clauses is [var only] && (reading is null || only.Reading == reading) ? only
            : reading is null ? TypedClause(text, env, preferJapanese) : WholeClause(text, env, clauses, reading);
        var built = clause.Built.ToList();
        var rankingKeys = clause.UtilityRankingKeys;
        var leading = clause.Leading;
        string[] kana = reading is null ? [] : [reading, KanaChars.ToKatakana(reading), KanaChars.ToHalfWidthKatakana(KanaChars.ToKatakana(reading))];
        var at = utility.Placement switch
        {
            UtilityPlacement.Prepend => 0,
            UtilityPlacement.AfterFirst when reading is null => Math.Min(1, built.Count),
            // 最初の候補がかな (いう) でも、その後ろに足す
            UtilityPlacement.AfterFirst => kana.Select(c => built.Count > 1 ? built.IndexOf(c, 1) : -1).Where(i => i >= 0).DefaultIfEmpty(built.Count).Min(),
            _ => kana.Select(c => built.IndexOf(c)).DefaultIfEmpty(-1).Max() + 1 is var after && after > 0 ? after : built.Count,
        };
        foreach (var candidate in utility.Candidates)
        {
            // 普通の変換の候補にもある語 (読み全体の変換が引いたユーザー辞書の語) は、Prepend・AfterFirst なら足す位置まで上げる
            var existing = built.IndexOf(candidate);
            if (existing >= 0)
            {
                if (existing < at || utility.Placement is not (UtilityPlacement.Prepend or UtilityPlacement.AfterFirst)) continue;
                built.RemoveAt(existing);
            }
            built.Insert(at++, candidate);
            if (utility.RankingKeys.TryGetValue(candidate, out var key)) rankingKeys = rankingKeys.Add((candidate, key));
        }
        // 2 回以上選んだ書式のうち、いちばん多く選んだ書式の候補を 2 番目に上げる
        if (env.Sources.UtilityFormats is { } formats && rankingKeys
                .SelectMany(pair => pair.Formats.Select(format => (pair.Text, Count: formats.Get(format.Id).FirstOrDefault(c => c.Word == format.Format).Count)))
                .DefaultIfEmpty().MaxBy(c => c.Count) is { Count: >= 2, Text: var ranked })
        {
            built.Remove(ranked);
            built.Insert(1, ranked);
            leading = 2;
        }
        if (utility.Placement is UtilityPlacement.Prepend or UtilityPlacement.AfterFirst) leading = Math.Max(leading, at);
        return clause with { Built = built, UtilityRankingKeys = rankingKeys, Leading = leading, NotLearned = clause.NotLearned.Union(utility.NotLearned) };
    }

    /// <summary>打った半角全体の英語の文節。ローマ字として読めれば、その読みの漢字も出す (go → 後・語・碁)。</summary>
    private static Clause.English TypedClause(CompositionTextState text, ConversionEnv env, bool preferJapanese)
    {
        var raw = TypedText.Of(text, env).Raw;
        var reading = ClauseCandidates.RomajiReading(env, raw);
        List<string> romaji = reading is null ? [] : ClauseCandidates.JapaneseCandidates(env, reading, null, EngineClauses.SegmentBefore(env, ""), ConversionUse.Sentence);
        var english = ClauseCandidates.EnglishCandidates(env, raw, TypedEnglish.Word(raw, env.TypedEnglish));
        return new Clause.English(raw, preferJapanese ? ClauseCandidates.Distinct([.. romaji, .. english]) : ClauseCandidates.Distinct([.. english, .. romaji]))
        {
            Raw = raw,
            RomajiKana = reading,
        };
    }

    private static Clause WholeClause(CompositionTextState text, ConversionEnv env, List<Clause> clauses, string reading)
    {
        Clause clause = new Clause.Japanese(reading, ClauseCandidates.JapaneseCandidates(env, reading, string.Concat(clauses.Select(c => c.First)), null, ConversionUse.Sentence)) { Raw = TypedText.Of(text, env).Raw };
        // 文の中の文節と同じく、文脈の手がかりか、前に選び直した語を最初の候補にする (ConvertWithEngine)
        var before = EngineClauses.CueBefore(env) + EngineClauses.EnglishInComposition(text, env);
        var following = env.Context().FollowingText ?? "";
        var surrounding = before + following;
        if ((env.Sources.ContextRules?.Choose(reading, surrounding, clause.First)
            ?? env.ContextualLearnedConversion(reading, before, clause.First, following)
            ?? env.LearnedConversion(reading, text)) is { } preferred)
            clause = ClauseCandidates.Prefer(clause, preferred);
        return ClauseCandidates.WithTypedCandidates(text, env, EngineClauses.KeepTypedSymbols(text, clause, reading));
    }
}
