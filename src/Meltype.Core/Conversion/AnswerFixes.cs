// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Engines;
using Meltype.Libraries.Chars;

namespace Meltype.Conversion;

/// <summary>
/// Meltype による変換エンジンの答えの直し (変換エンジンが直すもの (文脈の手がかり・変換エンジンの学習・誤変換) は直した後)。
/// 変換エンジンの文節の並びと文脈を受け取り、文節ごとの候補 (先頭が最初に見せる文字) を返す。辞書・学習は <see cref="AnswerContext"/> の関数で受け取る。
/// </summary>
internal static class AnswerFixes
{
    /// <summary>
    /// 日本語のかな kana を変換エンジンが区切った文節 parts を直す。各文節の最初の候補は、Meltype が足した候補を前に選び直した変換 (学習) があればそれ、無ければ変換エンジンの答え。
    /// 打ったものに英数字があれば、打った記号を戻す (<see cref="KeepTypedSymbols"/>)。
    /// </summary>
    public static IReadOnlyList<FixedAnswer> Fix(IReadOnlyList<ConversionClause> parts, string kana, AnswerContext context)
    {
        // 読み全体が補助辞書・絵文字の辞書の語 (かんがえるかお → 🤔) なら、文節に分けずに 1 つの文節にして候補を出す。
        var listed = parts.Count > 1 && context.IsListedReading(kana);
        if (listed)
        {
            // 注記は候補全体の出典を示すので、すべての文節が Zenzai の答えのときに引き継ぐ。
            parts = [new ConversionClause(kana, string.Concat(parts.Select(p => p.Text)), Zenzai: parts.All(p => p.Zenzai is not null) ? string.Concat(parts.Select(p => p.Zenzai)) : null)];
        }
        var clauses = parts.Select(p =>
        {
            var text = TextChars.NormalizeHalfWidth(p.Text, p.Reading);
            var answer = new FixedAnswer(p.Reading, text, [text], p.Zenzai is { } zenzai ? TextChars.NormalizeHalfWidth(zenzai, p.Reading) : null) { EngineCandidates = p.Candidates, UserWord = p.UserWord, EngineClause = !listed };
            return context.Learned(p.Reading) is { } learned ? Prefer(answer, learned) : answer;
        }).ToList();
        return context.TypedLetterOrDigit ? KeepTypedSymbols(clauses, kana) : clauses;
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

    /// <summary>
    /// かなと一緒に打った記号 (読みの 、。？ など。KeyReader と TypedMarks が決めた文字) は、最初の候補でも読みの文字のままにする。
    /// 対になる記号 ([ ] ( ) { } ' ") は変換エンジンに渡さない (Composition が打ったままの文節にする) ので、ここには来ない。
    /// 変換エンジンの答え・Mozc の学習・変換履歴は、記号を別の文字にすることがある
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
}

/// <summary>直した文節。Candidates の先頭が最初に見せる文字、Engine は変換エンジンの答え、Zenzai は Zenzai の答え (Zenzai の答えでなければ null)。</summary>
internal sealed record FixedAnswer(string Reading, string Engine, IReadOnlyList<string> Candidates, string? Zenzai)
{
    /// <summary>同じ読みのまま残った文節の、変換エンジンが返した候補。</summary>
    public IReadOnlyList<string>? EngineCandidates { get; init; }

    /// <summary>Mozc がユーザー辞書の語か変換エンジンの補正の語句を含む候補にした文節 (<see cref="ConversionClause.UserWord"/>)。</summary>
    public bool UserWord { get; init; }

    /// <summary>変換エンジンの文節と同じ読みの文節か (<see cref="Clause.Japanese.EngineClause"/>)。</summary>
    public bool EngineClause { get; init; }

    public string Text => Candidates[0];
}

/// <summary><see cref="AnswerFixes.Fix"/> が読む文脈。TypedLetterOrDigit は打ったものに英数字があるか。</summary>
/// <param name="Learned">Meltype が足した候補を前に選び直した変換 (読み → 文字)。</param>
/// <param name="IsListedReading">補助辞書・絵文字の辞書に読み全体がある語か。</param>
internal sealed record AnswerContext(bool TypedLetterOrDigit, Func<string, string?> Learned, Func<string, bool> IsListedReading);
