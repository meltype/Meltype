// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Notation;

namespace Meltype.Conversion;

/// <summary>
/// <see cref="TypedEnglish"/> に渡す文脈。Canonical は小文字の語を固有名詞の一覧の表記にする (一覧に無ければ null。ユーザーが小文字で確定した語も null)。
/// Continued は、語の前の文字と小文字の語を受け取り、空白で区切って書く名前の続きの語ならその表記 ("Google " の後ろの chrome → Chrome) にする。
/// Common は、小文字の綴りが普通の英単語 (固有名詞を足す前の英単語の辞書にある語: apple・zoom) か。
/// Quoted は、区間の並びの中で語より前に打った文字を受け取り、その後ろ (語の位置) が引用符・コードの中か。
/// Preceding・Following は、入力欄のキャレットの前・後ろの確定済みの文字。Quoted・Preceding・Following は確定済みの文字を読むので、使うときだけ呼ぶ。
/// ExpandAbbreviations は、設定「英語の短縮語を自動でひらく」。
/// </summary>
internal sealed record TypedEnglishContext(Func<string, string?> Canonical, Func<string, bool> Common, Func<string, bool>? Quoted = null,
    Func<string?>? Preceding = null, Func<string?>? Following = null, bool ExpandAbbreviations = false, Func<string, string, string?>? Continued = null);

/// <summary>
/// 打った英語の区間を、短縮語をひらいた形 (<see cref="EnglishAbbreviations"/>)・固有名詞の表記 (<see cref="ProperNounCase"/>) にする。
/// 変換しない入力 (打っている間・Enter) にも当てるので、変換する前の区間の打った文字を受け取る。変換エンジンには打った文字を渡す (<c>TextComposer.Clauses</c>・<c>EngineClauses.BuildClauses</c>)。
/// </summary>
internal static class TypedEnglish
{
    public static IReadOnlyList<TextSpan> Apply(IReadOnlyList<TextSpan> spans, TypedEnglishContext context) =>
        [.. spans.Select((span, i) => Shown(spans, i, context) is { } shown ? span with { Text = shown } : span)];

    /// <summary>
    /// 作ったばかりのスパンの配列を、そのまま英語の区間の表記を直して返す。見せる表記は隣の区間の打った文字で決まる
    /// (ASCII が続くか・引用符やコードの中か) ので、直す前の文字を全部読んでから書き換える。
    /// </summary>
    internal static TextSpan[] ApplyInPlace(TextSpan[] spans, TypedEnglishContext context)
    {
        var shown = new string?[spans.Length];
        for (var i = 0; i < spans.Length; i++) shown[i] = Shown(spans, i, context);
        for (var i = 0; i < spans.Length; i++) if (shown[i] is { } text) spans[i] = spans[i] with { Text = text };
        return spans;
    }

    /// <summary>ほかの区間とつながらない英語の 1 語 (予測の語・英語の文節の候補)。</summary>
    public static string Word(string word, TypedEnglishContext context) => Shown([new TextSpan(SpanKind.English, word)], 0, context) ?? word;

    private static string? Shown(IReadOnlyList<TextSpan> spans, int i, TypedEnglishContext context)
    {
        if (spans[i].Kind != SpanKind.English) return null;
        var expanded = context.ExpandAbbreviations ? EnglishAbbreviations.ExpandInSentence(spans, i, context) : null;
        if ((expanded ?? ContinuedName(spans, i, context) ?? ProperNounCase.Recase(spans[i].Text, context)) is not { } shown) return null;
        return StandsAlone(spans, i, context) ? shown : null;
    }

    /// <summary>空白で区切って書く名前の続きの語の表記。普通の英単語の綴り (drive) でも、前の語 (Google) で名前と分かる。</summary>
    private static string? ContinuedName(IReadOnlyList<TextSpan> spans, int i, TypedEnglishContext context) =>
        context.Continued is { } continued && Outward(spans, i, -1, context, 0, out var before) && before.Char == ' '
            ? continued(context.Preceding?.Invoke() + string.Concat(spans.Take(i).Select(s => s.Text)), spans[i].Text)
            : null;

    /// <summary>
    /// ASCII の英数字につながる語 (github.com・src/github・github-actions・googleIME) は、ドメイン・パス・識別子・英文の一部。
    /// 引用符・コードの中 (require('jquery')・image = "mysql"・`jquery`) は、パッケージ・イメージなどの名前を小文字で書く所で、表記を変えると動かなくなる。
    /// </summary>
    private static bool StandsAlone(IReadOnlyList<TextSpan> spans, int i, TypedEnglishContext context) =>
        Separated(spans, i, -1, context) && Separated(spans, i, 1, context) &&
        context.Quoted?.Invoke(string.Concat(spans.Take(i).Select(s => s.Text))) != true;

    /// <summary>語から step の向きに index 番目の文字。無ければ false。</summary>
    internal static bool Outward(IReadOnlyList<TextSpan> spans, int i, int step, TypedEnglishContext context, int index, out (char Char, bool Kana) found)
    {
        for (var j = i + step; j >= 0 && j < spans.Count; j += step)
        {
            var text = spans[j].Text;
            if (index < text.Length)
            {
                found = (step < 0 ? text[^(index + 1)] : text[index], spans[j].Kind == SpanKind.Japanese);
                return true;
            }
            index -= text.Length;
        }
        // 区間の先は、キャレットの前後の確定済みの文字 (前は近い順に末尾から)
        if ((step < 0 ? context.Preceding : context.Following)?.Invoke() is { } edge && index < edge.Length)
        {
            found = (step < 0 ? edge[^(index + 1)] : edge[index], false);
            return true;
        }
        found = default;
        return false;
    }

    /// <summary>
    /// 隣の記号の先の文字まで見るのは、文末の github.・(github)・#github と、github.com・src/github を分けるため。
    /// 日本語の区間の英字は、かなで見せるので ASCII 以外として扱う (githubno → GitHubの)。日本語の区間の数字は数字のまま見せるので ASCII (1stkara の 1)。
    /// </summary>
    private static bool Separated(IReadOnlyList<TextSpan> spans, int i, int step, TypedEnglishContext context)
    {
        var seen = 0;
        for (var j = i + step; j >= 0 && j < spans.Count; j += step)
        {
            var text = spans[j].Text;
            var kana = spans[j].Kind == SpanKind.Japanese;
            for (var k = 0; k < text.Length; k++)
            {
                var c = (step < 0 ? text[^(k + 1)] : text[k], kana);
                if (!IsAscii(c)) return true;
                if (char.IsAsciiLetterOrDigit(c.Item1)) return false;
                if (++seen == 2) return true;
            }
        }
        if ((step < 0 ? context.Preceding : context.Following)?.Invoke() is { } edge)
        {
            for (var k = 0; k < edge.Length; k++)
            {
                var c = (step < 0 ? edge[^(k + 1)] : edge[k], false);
                if (!IsAscii(c)) return true;
                if (char.IsAsciiLetterOrDigit(c.Item1)) return false;
                if (++seen == 2) return true;
            }
        }
        return true;
    }

    internal static bool IsAscii((char Char, bool Kana) c) => !(c.Kana && char.IsAsciiLetter(c.Char)) && char.IsAscii(c.Char) && !char.IsWhiteSpace(c.Char);
}
