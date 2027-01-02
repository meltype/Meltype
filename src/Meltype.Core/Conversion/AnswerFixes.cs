// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Text;
using Meltype.Engines;
using Meltype.Libraries.Chars;

namespace Meltype.Conversion;

/// <summary>
/// 変換エンジンの答えの直し。変換エンジンの文節の並びと文脈を受け取り、文節ごとの候補 (先頭が最初に見せる文字) を返す。
/// 辞書・学習は <see cref="IAnswerContext"/> から読む。
/// </summary>
internal static class AnswerFixes
{
    /// <summary>
    /// 日本語のかな kana を変換エンジンが区切った文節 parts を直す。各文節の最初の候補は次の順で決める:
    ///   1. 文脈の手がかり辞書 (前後に 気温 があれば あつい → 暑い)
    ///   2. ユーザーが前に選び直した変換 (学習)
    ///   3. 変換エンジンの結果 (入力欄のキャレットの前の文字を文脈として渡している)
    /// </summary>
    public static IReadOnlyList<FixedAnswer> Fix<TContext>(IReadOnlyList<ConversionClause> parts, string kana, TContext context)
        where TContext : IAnswerContext
    {
        // 読み全体が補助辞書・絵文字の辞書の語 (かんがえるかお → 🤔) なら、文節に分けずに 1 つの文節にして候補を出す。
        if (parts.Count > 1 && context.HasListedReading(kana))
        {
            // 注記は候補全体の出典を示すので、すべての文節が Zenzai の答えのときに引き継ぐ。
            parts = [new ConversionClause(kana, JoinedTextOf(parts), Zenzai: AllZenzai(parts))];
        }
        parts = FixSmallKana(parts);
        var (bounded, fromBoundary) = ApplyLearnedBoundaries(parts, context);
        parts = bounded;
        var clauses = new List<FixedAnswer>(parts.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var text = TextChars.NormalizeHalfWidth(part.Text, part.Reading);
            clauses.Add(new FixedAnswer(part.Reading, text, [text], part.Zenzai ? text : null) { EngineCandidates = part.Candidates, UserWord = part.UserWord });
        }
        // 文脈ルールも文脈学習も該当しない文節では、連結文字列や周辺文脈を作らない
        var single = clauses.Count == 1;
        string? allText = null;
        int[]? offsets = null;
        string? surrounding = null;

        void EnsureJoined()
        {
            if (allText is not null) return;
            var joined = new StringBuilder();
            for (var k = 0; k < clauses.Count; k++) joined.Append(clauses[k].Text);
            allText = joined.ToString();
            offsets = new int[clauses.Count + 1];
            for (var k = 0; k < clauses.Count; k++) offsets[k + 1] = offsets[k] + clauses[k].Text.Length;
        }

        for (var i = 0; i < clauses.Count; i++)
        {
            var reading = clauses[i].Reading;
            var needsRule = context.HasContextRuleFor(reading);
            var needsContextual = context.HasContextualLearningOf(reading);
            var beforeClauses = "";
            var afterClauses = "";
            var others = "";
            if (needsRule || needsContextual)
            {
                if (!single) EnsureJoined();
                if (needsContextual)
                {
                    beforeClauses = single ? "" : allText![..offsets![i]];
                    afterClauses = single ? context.FollowingText : string.Concat(allText.AsSpan(offsets![i + 1]), context.FollowingText);
                }
                if (needsRule)
                {
                    others = single ? "" : string.Concat(allText.AsSpan(0, offsets![i]), allText.AsSpan(offsets[i + 1]));
                    surrounding ??= context.SurroundingText();
                }
            }
            clauses[i] = FixClause(clauses, i, beforeClauses, afterClauses, others, surrounding ?? "", needsRule, needsContextual, fromBoundary is not null && fromBoundary[i], context);
        }
        return context.TypedLetterOrDigit ? KeepTypedSymbols(clauses, kana) : clauses;
    }

    /// <summary>
    /// 文節 clauses[i] の最初の候補を決める。beforeClauses・afterClauses はほかの文節とキャレットの後ろの文字、
    /// others は自分以外の文節の文字 (文脈の手がかりに渡す)。
    /// fromBoundary は学習した区切りで置き換えた文節か (表記も区切りと一緒に覚えているので、読みだけの学習は使わない)。
    /// </summary>
    private static FixedAnswer FixClause<TContext>(List<FixedAnswer> clauses, int i, string beforeClauses, string afterClauses, string others,
        string surrounding, bool needsRule, bool needsContextual, bool fromBoundary, TContext context)
        where TContext : IAnswerContext
    {
        var clause = clauses[i];
        var ranked = needsContextual ? context.ContextualRankedFor(clause.Reading, beforeClauses, clause.Text, afterClauses) ?? [] : [];
        var contextualTop = Learning.ContextualLearning.ShouldPromoteFirst(ranked) ? ranked[0].Text : null;
        var preferred = (needsRule ? context.RuleFor(clause.Reading, surrounding + others + context.FollowingText, clause.Text) : null)
            ?? contextualTop
            ?? (needsContextual ? context.ContextualLearnedFor(clause.Reading, beforeClauses, clause.Text) : null)
            ?? (fromBoundary ? null : context.LearnedFor(clause.Reading));
        // 変換エンジンは、文節が「から」だけだと記号 (～) にしてしまう。記号だけの変換結果は、ひらがなの後ろに回す。
        // 変換エンジンがユーザー辞書の語にした記号 (なかてん → ・) はそのまま
        preferred ??= IsSymbolOnly(clause.Text) && IsHiraganaOnly(clause.Reading) && !clause.UserWord ? clause.Reading : null;
        // カタカナの語の後ろの「っ」で始まる文節 (スパイダーマ + っ！) は、カタカナの「ッ」にする (スパイダーマッ！)。
        preferred ??= i > 0 && clause.Text.StartsWith('っ') && clauses[i - 1].Text is [.., var last] && last is >= 'ァ' and <= 'ヺ' or 'ー'
            ? "ッ" + clause.Text[1..] : null;
        // 文頭・記号の後ろの「え、」「え？」(聞き返し) を、変換エンジンは 得 にしてしまう (得、知らん)。かなのまま
        preferred ??= IsInterjection(context, clauses, i) ? clause.Reading : null;
        // がち (ガチで) を、変換エンジンは 勝ち にしてしまう (勝ちでやばい)。勝ち の読みは かち なので、がち は ガチ にする
        preferred ??= clause.Reading.StartsWith("がち", StringComparison.Ordinal) && clause.Text.StartsWith("勝ち", StringComparison.Ordinal)
            ? "ガチ" + clause.Text["勝ち".Length..] : null;
        if (preferred is not null) clause = Prefer(clause, preferred);
        // 1 位を奪わない文脈候補 (例: 一般名詞で 1 回だけ選ばれた表記や次点表記) を 2 位以降にスコア順で繰り上げる
        if (ranked.Count > 0) clause = PromoteRunnerUps(clause, ranked);
        return clause;
    }

    /// <summary>
    /// 打った記号を、文節ごとの最初の候補に戻す (<see cref="KeptSymbols"/>)。戻す前の最初の候補が Zenzai の答えなら、Zenzai の答えも戻した文字にする。
    /// 打ったものに英数字があるときだけ呼ぶ (<see cref="KeptSymbols"/> の説明)。
    /// </summary>
    public static IReadOnlyList<FixedAnswer> KeepTypedSymbols(IReadOnlyList<FixedAnswer> answers, string reading)
    {
        // 読みに記号が無ければ、打った記号も無い (戻す文字が無いので、答えも文字列も作らない)
        if (!HasSymbol(reading)) return answers;
        var texts = new string[answers.Count];
        for (var i = 0; i < texts.Length; i++) texts[i] = answers[i].Text;
        if (KeptSymbols(texts, reading) is not { } kept) return answers;
        var fixedAnswers = new FixedAnswer[answers.Count];
        for (var i = 0; i < fixedAnswers.Length; i++)
        {
            var answer = answers[i];
            fixedAnswers[i] = kept[i] == answer.Text ? answer : Prefer(answer, kept[i]) with { Zenzai = answer.Zenzai == answer.Text ? kept[i] : answer.Zenzai };
        }
        return fixedAnswers;
    }

    private static FixedAnswer Prefer(FixedAnswer answer, string text)
    {
        var candidates = new List<string>(answer.Candidates);
        candidates.Remove(text);
        candidates.Insert(0, text);
        return answer with { Candidates = candidates };
    }

    private static FixedAnswer PromoteRunnerUps(FixedAnswer answer, IReadOnlyList<(string Text, double Score)> ranked)
    {
        var first = answer.Candidates[0];
        var boosted = new List<string>(ranked.Count);
        for (var i = 0; i < ranked.Count; i++)
        {
            if (ranked[i].Score >= 0.15 && ranked[i].Text != first) boosted.Add(ranked[i].Text);
        }
        if (boosted.Count == 0) return answer;
        var candidates = new List<string>(answer.Candidates.Count + boosted.Count) { first };
        candidates.AddRange(boosted);
        for (var i = 1; i < answer.Candidates.Count; i++)
        {
            var existing = answer.Candidates[i];
            if (!candidates.Contains(existing)) candidates.Add(existing);
        }
        return answer with { Candidates = candidates };
    }

    /// <summary>
    /// かなと一緒に打った記号 (読みの 、。？ など。KeyReader と TypedMarks が決めた文字) は、最初の候補でも読みの文字のままにする。
    /// 対になる記号 ([ ] ( ) { } ' ") は変換エンジンに渡さない (Composition が打ったままの文節にする) ので、ここには来ない。
    /// 変換エンジンの答え・変換履歴は、記号を別の文字にすることがある
    /// (ライブ変換で 例文？ が 例文? に: issue #519、「今日は が ［今日は に: issue #1669、わたしは、 が 私は・ に)。別の候補は一覧に残す。
    /// 語の辞書の ASCII とかなが混ざる読み (み=ご・c++にゅうもん) の中の記号は、語の表記 (ミ＝ゴ) の文字なので、答えのままにする。
    /// 記号だけを打って変換したとき (、 だけ・( だけ) は、選んで覚えた候補を使う (issue #672) ので、呼ぶ側が打ったものに英数字があるときだけ呼ぶ。
    /// 記号の数が読みと違う答え (から → ～、あんはさうぇい → アン・ハサウェイ) は、どの記号がどれに当たるか分からないので変えない (null)。
    /// 打った記号を文字の種類と数で見分けているのは、変換の結果が区間の種類を持たない文字列だから。区間の種類を持ち回すようになったら (#1735)、区間で決める。
    /// </summary>
    /// <returns>文節ごとの、打った記号に戻した文字。変えないなら null。</returns>
    public static IReadOnlyList<string>? KeptSymbols(IReadOnlyList<string> texts, string reading)
    {
        var words = Detection.CommonReadings.InAsciiKana(reading);
        var typed = new List<(char C, bool Word)>();
        for (var i = 0; i < reading.Length; i++)
        {
            if (IsSymbol(reading[i])) typed.Add((reading[i], words[i]));
        }
        var symbols = 0;
        for (var i = 0; i < texts.Count; i++)
        {
            var text = texts[i];
            for (var k = 0; k < text.Length; k++)
            {
                if (IsSymbol(text[k])) symbols++;
            }
        }
        if (symbols != typed.Count) return null;
        var kept = new string[texts.Count];
        var next = 0;
        for (var i = 0; i < kept.Length; i++)
        {
            var text = texts[i];
            // 記号の無い文節は、そのまま
            if (!HasSymbol(text))
            {
                kept[i] = text;
                continue;
            }
            var chars = text.ToCharArray();
            for (var k = 0; k < chars.Length; k++)
            {
                if (!IsSymbol(chars[k])) continue;
                var symbol = typed[next++];
                // 語の辞書の読みの記号 (み=ご の =) は、答えの文字のまま
                if (!symbol.Word) chars[k] = symbol.C;
            }
            kept[i] = new string(chars);
        }
        return kept;
    }

    /// <summary>
    /// 学習した文節の区切り (<see cref="Learning.ClauseBoundaryLearning"/>) を当てる。続く文節をつないだ読みが、学習した読みと一致する所だけを置き換える (いちばん長く一致するもの)。
    /// FromBoundary は、置き換えた文節か (1 つも置き換えなければ null)。
    /// </summary>
    private static (IReadOnlyList<ConversionClause> Parts, bool[]? FromBoundary) ApplyLearnedBoundaries<TContext>(
        IReadOnlyList<ConversionClause> parts, TContext context)
        where TContext : IAnswerContext
    {
        if (!context.HasLearnedBoundaries || parts.Count == 0) return (parts, null);
        List<ConversionClause>? replaced = null;
        List<bool>? marks = null;
        for (var i = 0; i < parts.Count;)
        {
            IReadOnlyList<(string Reading, string Text)>? match = null;
            var matchEnd = i;
            var sb = new StringBuilder();
            for (var j = i; j < parts.Count && j - i < Learning.ClauseBoundaryLearning.MaxClausesPerEntry; j++)
            {
                if (parts[j].UserWord) break;
                sb.Append(parts[j].Reading);
                if (sb.Length > Learning.ClauseBoundaryLearning.MaxReadingLength) break;
                if (sb.Length >= Learning.ClauseBoundaryLearning.MinReadingLength && context.LearnedBoundariesFor(sb.ToString()) is { } found)
                {
                    match = found;
                    matchEnd = j + 1;
                }
            }
            if (match is not null)
            {
                if (replaced is null)
                {
                    replaced = [.. parts.Take(i)];
                    marks = [.. Enumerable.Repeat(false, i)];
                }
                foreach (var (reading, text) in match)
                {
                    replaced.Add(new ConversionClause(reading, text));
                    marks!.Add(true);
                }
                i = matchEnd;
            }
            else
            {
                replaced?.Add(parts[i]);
                marks?.Add(false);
                i++;
            }
        }
        return replaced is null ? (parts, null) : (replaced, marks!.ToArray());
    }

    /// <summary>
    /// 小書きのかな (ぃ ぇ ゃ …) で始まる文節を前の文節につなぎ、かなでない文字の後ろに小書きのかなが残る文節は、読みをカタカナにする
    /// (こうぃ → 光|ぃ → コウィ。wi で打っていれば こゐ も候補に出る)。
    /// 小書きのかなから始まる語も、漢字・英字の後ろに小書きのかなが付く語も無いので、どちらも変換エンジンが知らない語を変換し損ねたもの。
    /// 文節をつないだものだけでなく文節の並び全体を見るのは、変換エンジンが こう|ぃ に区切ることも、光ぃ と 1 文節にすることもあるため。
    /// 変換エンジンには頼み直さない (同じ読みを同じ辞書で変換するので、区切りは変わらない)。
    /// </summary>
    private static IReadOnlyList<ConversionClause> FixSmallKana(IReadOnlyList<ConversionClause> parts)
    {
        // つなぐ文節も、カタカナにする文節も無ければ、並びを作り直さない
        var needsFix = false;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if ((i > 0 && part.Reading.Length > 0 && KanaChars.IsSmallKana(part.Reading[0])) || NeedsKatakana(part))
            {
                needsFix = true;
                break;
            }
        }
        if (!needsFix) return parts;
        var joined = new List<(ConversionClause Clause, bool Joined)>(parts.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (joined.Count > 0 && part.Reading.Length > 0 && KanaChars.IsSmallKana(part.Reading[0]))
                joined[^1] = (new ConversionClause(joined[^1].Clause.Reading + part.Reading, joined[^1].Clause.Text + part.Text), true);
            else joined.Add((part, false));
        }
        // カタカナにした文節は変換エンジンの答えを捨てるので、候補も Zenzai の注記も引き継がない。
        var fixedClauses = new ConversionClause[joined.Count];
        for (var i = 0; i < fixedClauses.Length; i++)
        {
            var clause = joined[i].Clause;
            fixedClauses[i] = NeedsKatakana(clause) ? new ConversionClause(clause.Reading, KanaChars.ToKatakana(clause.Reading)) : clause;
        }
        return fixedClauses;
    }

    /// <summary>
    /// 外来音の組 (うぃ・くぉ・てぃ など) を含む未変換のひらがな (こうぃ → コウィ) は、辞書に無い外来語なのでカタカナにする。
    /// かなでない文字の後ろに小書きのかなが残る文節 (光ぃ) も、変換し損ねた語なのでカタカナにする。
    /// </summary>
    private static bool NeedsKatakana(ConversionClause clause) =>
        HasStrandedSmallKana(clause.Text) || clause.Text == clause.Reading && HasForeignSmallVowel(clause.Text);

    private static bool HasForeignSmallVowel(string text)
    {
        for (int i = 1; i < text.Length; i++)
        {
            if (text[i] is 'ぁ' or 'ぃ' or 'ぅ' or 'ぇ' or 'ぉ' && text[i - 1] is 'う' or 'く' or 'ぐ' or 'す' or 'ず' or 'つ' or 'て' or 'で' or 'と' or 'ど' or 'ふ' or 'ゔ')
                return true;
        }
        return false;
    }

    /// <summary>文字の 2 文字目以降に、かなでない文字 (漢字・英字) の後ろの小書きのかな (光ぃ の ぃ) があるか。</summary>
    private static bool HasStrandedSmallKana(string text)
    {
        for (var i = 1; i < text.Length; i++)
        {
            if (KanaChars.IsSmallKana(text[i]) && !KanaChars.IsKana(text[i - 1])) return true;
        }
        return false;
    }

    private static readonly FrozenSet<char> SentencePunctuation = ['、', '。', '，', '．', ',', '.', '！', '？', '!', '?', '…', '‥', '「', '」', '(', ')', '（', '）', ' ', '　'];

    /// <summary>
    /// 文節が「え」だけ (後ろに記号が付いていてもよい) で、文の頭か記号の後ろにあり、後ろが記号か文の終わりか。
    /// こういう「え」は聞き返し・驚き (え、しらん) で、絵 や 得 ではない。
    /// </summary>
    private static bool IsInterjection<TContext>(TContext context, List<FixedAnswer> clauses, int i)
        where TContext : IAnswerContext
    {
        var reading = clauses[i].Reading;
        if (reading.Length == 0 || reading[0] != 'え' || !AllPunctuation(reading) || clauses[i].Text == reading) return false;
        var before = i > 0 ? clauses[i - 1].Text : context.PrecedingText;
        if (before.Length > 0 && !SentencePunctuation.Contains(before[^1])) return false;
        if (reading.Length > 1) return true;
        return i + 1 == clauses.Count || clauses[i + 1].Text is [var next, ..] && SentencePunctuation.Contains(next);
    }

    /// <summary>読みが「え」と記号だけか。</summary>
    private static bool AllPunctuation(string reading)
    {
        for (var i = 1; i < reading.Length; i++)
        {
            if (!SentencePunctuation.Contains(reading[i])) return false;
        }
        return true;
    }

    private static bool IsSymbolOnly(string text)
    {
        if (text.Length == 0) return false;
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsLetterOrDigit(text[i])) return false;
        }
        return true;
    }

    /// <summary>読みがひらがなだけか (外字・記号・英数字を含まない)。</summary>
    private static bool IsHiraganaOnly(string reading)
    {
        for (var i = 0; i < reading.Length; i++)
        {
            if (!KanaChars.IsHiragana(reading[i])) return false;
        }
        return true;
    }

    /// <summary>文節の文字をつないだもの。</summary>
    private static string JoinedTextOf(IReadOnlyList<ConversionClause> parts)
    {
        if (parts.Count == 1) return parts[0].Text;
        var text = new StringBuilder();
        for (var i = 0; i < parts.Count; i++) text.Append(parts[i].Text);
        return text.ToString();
    }

    /// <summary>文節すべてが Zenzai の答えか。</summary>
    private static bool AllZenzai(IReadOnlyList<ConversionClause> parts)
    {
        for (var i = 0; i < parts.Count; i++)
        {
            if (!parts[i].Zenzai) return false;
        }
        return true;
    }

    // 絵文字 (サロゲートペア) は打った記号に当たらないので数えない (置き換えると壊れた文字になる)
    private static bool IsSymbol(char c) => !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c) && !char.IsSurrogate(c);

    /// <summary>text に <see cref="IsSymbol"/> の文字があるか。</summary>
    private static bool HasSymbol(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (IsSymbol(text[i])) return true;
        }
        return false;
    }
}

/// <summary>直した文節。Candidates の先頭が最初に見せる文字、Engine は変換エンジンの答え、Zenzai は Zenzai の答え (Zenzai の答えでなければ null)。</summary>
internal sealed record FixedAnswer(string Reading, string Engine, IReadOnlyList<string> Candidates, string? Zenzai)
{
    /// <summary>同じ読みのまま残った文節の、変換エンジンが返した候補。</summary>
    public IReadOnlyList<string>? EngineCandidates { get; init; }

    /// <summary>変換エンジンがユーザー辞書の語を含む候補にした文節 (<see cref="ConversionClause.UserWord"/>)。</summary>
    public bool UserWord { get; init; }

    public string Text => Candidates[0];
}

/// <summary>
/// <see cref="AnswerFixes.Fix{TContext}"/> が読む文脈。変換エンジンに頼む関数は渡さない。答えの直しが読み全体でない読みを Zenzai に頼むと、
/// 1 打鍵に 1 件しか処理されない Zenzai の依頼 (<see cref="Engines.LatestRequestWorker{TRequest}"/>) を、読み全体の依頼から奪う。
/// 変換のたびに作るので、実装は構造体にして、関数 (デリゲート) を持たせない。
/// </summary>
internal interface IAnswerContext
{
    /// <summary>キャレットの前の文字。</summary>
    string PrecedingText { get; }

    /// <summary>キャレットの後ろの文字。</summary>
    string FollowingText { get; }

    /// <summary>打ったものに英数字があるか。</summary>
    bool TypedLetterOrDigit { get; }

    /// <summary>文脈の手がかりに渡す前の文字 (キャレットの前と変換ボックスの英語)。</summary>
    string SurroundingText();

    /// <summary>補助辞書・絵文字の辞書に読み全体がある語か。</summary>
    bool HasListedReading(string reading);

    /// <summary>読み reading に当たる文脈の手がかりの規則があるか。</summary>
    bool HasContextRuleFor(string reading);

    /// <summary>読み reading に当たる文脈学習があるか。</summary>
    bool HasContextualLearningOf(string reading);

    /// <summary>文脈の手がかり辞書 (読み, 前後の文字, 今の文字) → 選ぶ文字。無ければ null。</summary>
    string? RuleFor(string reading, string surrounding, string candidate);

    /// <summary>前に選び直した変換 (読み → 文字)。</summary>
    string? LearnedFor(string reading);

    /// <summary>直前の文脈に合う文脈学習の変換。無ければ null。</summary>
    string? ContextualLearnedFor(string reading, string beforeClauses, string? engineText);

    /// <summary>直前と直後の文脈に合う文脈学習の候補とスコア (スコア降順)。</summary>
    IReadOnlyList<(string Text, double Score)>? ContextualRankedFor(string reading, string beforeClauses, string? engineText, string? afterClauses);

    /// <summary>学習した文節の区切りが 1 件以上あるか。</summary>
    bool HasLearnedBoundaries { get; }

    /// <summary>読み reading に当たる学習した文節の区切り。無ければ null。</summary>
    IReadOnlyList<(string Reading, string Text)>? LearnedBoundariesFor(string reading);
}
