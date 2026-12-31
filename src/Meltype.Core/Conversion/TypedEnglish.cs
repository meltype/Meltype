// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Notation;

namespace Meltype.Conversion;

/// <summary>
/// <see cref="TypedEnglish"/> に渡す文脈。Canonical は小文字の語を固有名詞の一覧の表記にする (一覧に無ければ null。ユーザーが小文字で確定した語も null)。
/// Common は、小文字の綴りが普通の英単語 (固有名詞を足す前の英単語の辞書にある語: apple・zoom) か。
/// Quoted は、区間の並びの中で語より前に打った文字を受け取り、その後ろ (語の位置) が引用符・コードの中か。
/// Preceding・Following は、入力欄のキャレットの前・後ろの確定済みの文字。Quoted・Preceding・Following は確定済みの文字を読むので、使うときだけ呼ぶ。
/// ExpandAbbreviations は、設定「英語の短縮語を自動でひらく」。
/// </summary>
internal sealed record TypedEnglishContext(Func<string, string?> Canonical, Func<string, bool> Common, Func<string, bool>? Quoted = null,
    Func<string?>? Preceding = null, Func<string?>? Following = null, bool ExpandAbbreviations = false);

/// <summary>
/// 打った英語の区間を、短縮語をひらいた形 (<see cref="EnglishAbbreviations"/>)・固有名詞の表記 (<see cref="ProperNounCase"/>) にする。
/// 変換しない入力 (打っている間・Enter) にも当てるので、変換する前の区間の打った文字を受け取る。変換エンジンには打った文字を渡す (<c>TextComposer.SegmentClauses</c>・<c>EngineClauses.BuildClauses</c>)。
/// </summary>
internal static class TypedEnglish
{
    public static IReadOnlyList<TextSpan> Apply(IReadOnlyList<TextSpan> spans, TypedEnglishContext context) =>
        [.. spans.Select((span, i) => Shown(spans, i, context) is { } shown ? span with { Text = shown } : span)];

    /// <summary>ほかの区間とつながらない英語の 1 語 (予測の語・英語の文節の候補)。</summary>
    public static string Word(string word, TypedEnglishContext context) => Shown([new TextSpan(SpanKind.English, word)], 0, context) ?? word;

    private static string? Shown(IReadOnlyList<TextSpan> spans, int i, TypedEnglishContext context)
    {
        if (spans[i].Kind != SpanKind.English) return null;
        var expanded = context.ExpandAbbreviations ? EnglishAbbreviations.ExpandInSentence(spans, i, context) : null;
        if ((expanded ?? ProperNounCase.Recase(spans[i].Text, context)) is not { } shown) return null;
        return StandsAlone(spans, i, context) ? shown : null;
    }

    /// <summary>
    /// ASCII の英数字につながる語 (github.com・src/github・github-actions・googleIME) は、ドメイン・パス・識別子・英文の一部。
    /// 引用符・コードの中 (require('jquery')・image = "mysql"・`jquery`) は、パッケージ・イメージなどの名前を小文字で書く所で、表記を変えると動かなくなる。
    /// </summary>
    private static bool StandsAlone(IReadOnlyList<TextSpan> spans, int i, TypedEnglishContext context) =>
        Separated(Outward(spans, i, -1, context)) && Separated(Outward(spans, i, 1, context)) &&
        context.Quoted?.Invoke(string.Concat(spans.Take(i).Select(s => s.Text))) != true;

    /// <summary>語に近い順。Kana は日本語の区間の文字か (英字をかなで見せる)。</summary>
    internal static IEnumerable<(char Char, bool Kana)> Outward(IReadOnlyList<TextSpan> spans, int i, int step, TypedEnglishContext context)
    {
        for (var j = i + step; j >= 0 && j < spans.Count; j += step)
        {
            foreach (var c in step < 0 ? spans[j].Text.Reverse() : spans[j].Text) yield return (c, spans[j].Kind == SpanKind.Japanese);
        }
        var edge = (step < 0 ? context.Preceding : context.Following)?.Invoke() ?? "";
        foreach (var c in step < 0 ? edge.Reverse() : edge) yield return (c, false);
    }

    /// <summary>
    /// 隣の記号の先の文字まで見るのは、文末の github.・(github)・#github と、github.com・src/github を分けるため。
    /// 日本語の区間の英字は、かなで見せるので ASCII 以外として扱う (githubno → GitHubの)。日本語の区間の数字は数字のまま見せるので ASCII (1stkara の 1)。
    /// </summary>
    private static bool Separated(IEnumerable<(char Char, bool Kana)> outward)
    {
        using var chars = outward.GetEnumerator();
        if (!chars.MoveNext() || !IsAscii(chars.Current)) return true;
        if (char.IsAsciiLetterOrDigit(chars.Current.Char)) return false;
        return !chars.MoveNext() || !IsAscii(chars.Current) || !char.IsAsciiLetterOrDigit(chars.Current.Char);
    }

    internal static bool IsAscii((char Char, bool Kana) c) => !(c.Kana && char.IsAsciiLetter(c.Char)) && char.IsAscii(c.Char) && !char.IsWhiteSpace(c.Char);
}
