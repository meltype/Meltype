// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using Meltype.Engines;
using Meltype.Libraries.Chars;

namespace Meltype.Conversion;

/// <summary>
/// 変換エンジンの答えの直し。変換エンジンの文節の並びと文脈を受け取り、文節ごとの候補 (先頭が最初に見せる文字) を返す。
/// 辞書・学習・変換エンジンへの依頼は、<see cref="AnswerContext"/> の関数で受け取る。
/// </summary>
internal static class AnswerFixes
{
    /// <summary>
    /// 日本語のかな kana を変換エンジンが区切った文節 parts を直す。各文節の最初の候補は次の順で決める:
    ///   1. 文脈の手がかり辞書 (前後に 気温 があれば あつい → 暑い)
    ///   2. ユーザーが前に選び直した変換 (学習)
    ///   3. 変換エンジンの結果 (入力欄のキャレットの前の文字を文脈として渡している)
    /// </summary>
    public static IReadOnlyList<FixedAnswer> Fix(IReadOnlyList<ConversionClause> parts, string kana, AnswerContext context)
    {
        // 読み全体が補助辞書・絵文字の辞書の語 (かんがえるかお → 🤔) なら、文節に分けずに 1 つの文節にして候補を出す。
        if (parts.Count > 1 && context.IsListedReading(kana))
        {
            // 注記は候補全体の出典を示すので、すべての文節が Zenzai の答えのときに引き継ぐ。
            parts = [new ConversionClause(kana, string.Concat(parts.Select(p => p.Text)), Zenzai: parts.All(p => p.Zenzai))];
        }
        parts = FixSmallKana(parts);
        var (bounded, fromBoundary) = ApplyLearnedBoundaries(parts, context.BoundaryLearned);
        parts = bounded;
        var clauses = parts.Select(p =>
        {
            var text = TextChars.NormalizeHalfWidth(p.Text, p.Reading);
            return new FixedAnswer(p.Reading, text, [text], p.Zenzai ? text : null) { EngineCandidates = p.Candidates, UserWord = p.UserWord };
        }).ToList();
        for (var i = 0; i < clauses.Count; i++)
            clauses[i] = FixClause(clauses, i, context, fromBoundary is not null && fromBoundary[i]);
        return context.TypedLetterOrDigit ? KeepTypedSymbols(clauses, kana) : clauses;
    }

    private static FixedAnswer FixClause(List<FixedAnswer> clauses, int i, AnswerContext context, bool fromBoundary)
    {
        var clause = clauses[i];
        var beforeClauses = string.Concat(clauses.Take(i).Select(c => c.Text));
        var afterClauses = string.Concat(clauses.Skip(i + 1).Select(c => c.Text)) + context.Following;
        var others = string.Concat(clauses.Where((_, k) => k != i).Select(c => c.Text));
        var ranked = context.ContextualRanked?.Invoke(clause.Reading, beforeClauses, clause.Text, afterClauses) ?? [];
        var contextualTop = Learning.ContextualLearning.ShouldPromoteFirst(ranked) ? ranked[0].Text : null;
        var preferred = context.ContextRule(clause.Reading, context.Surrounding + others + context.Following, clause.Text)
            ?? contextualTop
            ?? context.ContextualLearned?.Invoke(clause.Reading, beforeClauses, clause.Text)
            ?? (fromBoundary ? null : context.Learned(clause.Reading));
        // 変換エンジンは、文節が「から」だけだと記号 (～) にしてしまう。記号だけの変換結果は、ひらがなの後ろに回す。
        // 変換エンジンがユーザー辞書の語にした記号 (なかてん → ・) はそのまま
        preferred ??= IsSymbolOnly(clause.Text) && clause.Reading.All(KanaChars.IsHiragana) && !clause.UserWord ? clause.Reading : null;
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
        return ranked.Count > 0 ? PromoteRunnerUps(clause, ranked) : clause;
    }

    /// <summary>
    /// 打った記号を、文節ごとの最初の候補に戻す (<see cref="KeptSymbols"/>)。戻す前の最初の候補が Zenzai の答えなら、Zenzai の答えも戻した文字にする。
    /// 打ったものに英数字があるときだけ呼ぶ (<see cref="KeptSymbols"/> の説明)。
    /// </summary>
    public static IReadOnlyList<FixedAnswer> KeepTypedSymbols(IReadOnlyList<FixedAnswer> answers, string reading)
    {
        if (KeptSymbols([.. answers.Select(a => a.Text)], reading) is not { } kept) return answers;
        return [.. answers.Select((a, i) => kept[i] == a.Text ? a : Prefer(a, kept[i]) with { Zenzai = a.Zenzai == a.Text ? kept[i] : a.Zenzai })];
    }

    private static FixedAnswer Prefer(FixedAnswer answer, string text)
    {
        var candidates = answer.Candidates.ToList();
        candidates.Remove(text);
        candidates.Insert(0, text);
        return answer with { Candidates = candidates };
    }

    private static FixedAnswer PromoteRunnerUps(FixedAnswer answer, IReadOnlyList<(string Text, double Score)> ranked)
    {
        var first = answer.Candidates[0];
        var boosted = ranked.Where(r => r.Score >= 0.15 && r.Text != first).Select(r => r.Text).ToList();
        if (boosted.Count == 0) return answer;
        var candidates = new List<string>(answer.Candidates.Count + boosted.Count) { first };
        candidates.AddRange(boosted);
        foreach (var existing in answer.Candidates.Skip(1))
        {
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
        var typed = reading.Select((c, i) => (C: c, Word: words[i])).Where(t => IsSymbol(t.C)).ToList();
        if (texts.Sum(t => t.Count(IsSymbol)) != typed.Count) return null;
        var next = 0;
        return [.. texts.Select(text => string.Concat(text.Select(c => IsSymbol(c) ? Kept(c, typed[next++]) : c)))];

        static char Kept(char answer, (char C, bool Word) typed) => typed.Word ? answer : typed.C;

        // 絵文字 (サロゲートペア) は打った記号に当たらないので数えない (置き換えると壊れた文字になる)
        static bool IsSymbol(char c) => !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c) && !char.IsSurrogate(c);
    }

    /// <summary>
    /// 学習した文節の区切り (<see cref="Learning.ClauseBoundaryLearning"/>) を当てる。続く文節をつないだ読みが、学習した読みと一致する所だけを置き換える (いちばん長く一致するもの)。
    /// FromBoundary は、置き換えた文節か (1 つも置き換えなければ null)。
    /// </summary>
    private static (IReadOnlyList<ConversionClause> Parts, bool[]? FromBoundary) ApplyLearnedBoundaries(
        IReadOnlyList<ConversionClause> parts,
        Func<string, IReadOnlyList<(string Reading, string Text)>?>? lookup)
    {
        if (lookup is null || parts.Count == 0) return (parts, null);
        List<ConversionClause>? replaced = null;
        List<bool>? marks = null;
        for (var i = 0; i < parts.Count;)
        {
            IReadOnlyList<(string Reading, string Text)>? match = null;
            var matchEnd = i;
            var sb = new System.Text.StringBuilder();
            for (var j = i; j < parts.Count && j - i < Learning.ClauseBoundaryLearning.MaxClausesPerEntry; j++)
            {
                if (parts[j].UserWord) break;
                sb.Append(parts[j].Reading);
                if (sb.Length > Learning.ClauseBoundaryLearning.MaxReadingLength) break;
                if (sb.Length >= Learning.ClauseBoundaryLearning.MinReadingLength && lookup(sb.ToString()) is { } found)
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
        var joined = new List<(ConversionClause Clause, bool Joined)>();
        foreach (var part in parts)
        {
            if (joined.Count > 0 && part.Reading.Length > 0 && KanaChars.IsSmallKana(part.Reading[0]))
                joined[^1] = (new ConversionClause(joined[^1].Clause.Reading + part.Reading, joined[^1].Clause.Text + part.Text), true);
            else joined.Add((part, false));
        }
        // カタカナにした文節は変換エンジンの答えを捨てるので、候補も Zenzai の注記も引き継がない。
        // 外来音の組 (うぃ・くぉ・てぃ など) を含む未変換のひらがな (こうぃ → コウィ) は、辞書に無い外来語なのでカタカナにする
        return [.. joined.Select(x => HasStrandedSmallKana(x.Clause.Text) || x.Clause.Text == x.Clause.Reading && HasForeignSmallVowel(x.Clause.Text)
            ? new ConversionClause(x.Clause.Reading, KanaChars.ToKatakana(x.Clause.Reading)) : x.Clause)];
    }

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
    private static bool HasStrandedSmallKana(string text) =>
        Enumerable.Range(1, Math.Max(0, text.Length - 1)).Any(i => KanaChars.IsSmallKana(text[i]) && !KanaChars.IsKana(text[i - 1]));

    private static readonly FrozenSet<char> SentencePunctuation = ['、', '。', '，', '．', ',', '.', '！', '？', '!', '?', '…', '‥', '「', '」', '(', ')', '（', '）', ' ', '　'];

    /// <summary>
    /// 文節が「え」だけ (後ろに記号が付いていてもよい) で、文の頭か記号の後ろにあり、後ろが記号か文の終わりか。
    /// こういう「え」は聞き返し・驚き (え、しらん) で、絵 や 得 ではない。
    /// </summary>
    private static bool IsInterjection(AnswerContext context, List<FixedAnswer> clauses, int i)
    {
        var reading = clauses[i].Reading;
        if (reading.Length == 0 || reading[0] != 'え' || !reading.Skip(1).All(SentencePunctuation.Contains) || clauses[i].Text == reading) return false;
        var before = i > 0 ? clauses[i - 1].Text : context.PrecedingText;
        if (before.Length > 0 && !SentencePunctuation.Contains(before[^1])) return false;
        if (reading.Length > 1) return true;
        return i + 1 == clauses.Count || clauses[i + 1].Text is [var next, ..] && SentencePunctuation.Contains(next);
    }

    private static bool IsSymbolOnly(string text) => text.Length > 0 && !text.Any(char.IsLetterOrDigit);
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
/// <see cref="AnswerFixes.Fix"/> が読む文脈。Surrounding は文脈の手がかりに渡す前の文字 (キャレットの前と変換ボックスの英語)、Following はキャレットの後ろ、
/// PrecedingText はキャレットの前の文字、TypedLetterOrDigit は打ったものに英数字があるか。
/// 変換エンジンに頼む関数は渡さない。答えの直しが読み全体でない読みを Zenzai に頼むと、1 打鍵に 1 件しか処理されない Zenzai の依頼
/// (<see cref="Engines.LatestRequestWorker{TRequest}"/>) を、読み全体の依頼から奪う。
/// </summary>
/// <param name="ContextRule">文脈の手がかり辞書 (読み, 前後の文字, 今の文字) → 選ぶ文字。無ければ null。</param>
/// <param name="Learned">前に選び直した変換 (読み → 文字)。</param>
/// <param name="IsListedReading">補助辞書・絵文字の辞書に読み全体がある語か。</param>
internal sealed record AnswerContext(
    string Surrounding, string Following, string PrecedingText, bool TypedLetterOrDigit,
    Func<string, string, string, string?> ContextRule, Func<string, string?> Learned,
    Func<string, bool> IsListedReading, Func<string, string, string?, string?>? ContextualLearned = null,
    Func<string, string, string?, string?, IReadOnlyList<(string Text, double Score)>>? ContextualRanked = null,
    Func<string, IReadOnlyList<(string Reading, string Text)>?>? BoundaryLearned = null);
