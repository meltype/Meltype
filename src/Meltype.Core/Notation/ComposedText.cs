// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections;
using System.Collections.Immutable;
using System.Text;

namespace Meltype.Notation;

/// <summary>変換ボックスの表示と確定の文字の区間の種類。</summary>
internal enum SpanKind
{
    /// <summary>かな・変換した語・候補から選んだ文字 (語の中の 、。 も含む)。</summary>
    Japanese,

    /// <summary>英字・打ったままの文字。</summary>
    English,

    /// <summary>保護区間 (URL・メンション・メール・パス) の原文。</summary>
    Protected,

    /// <summary>かなと一緒に打った句読点 (読みの 、。)。</summary>
    Punctuation,

    /// <summary>日本語の区間に打った記号 (<see cref="SymbolForms.Is"/>)。文字は打った半角で、形は <see cref="NotationRules.Show"/> が決めると <see cref="Japanese"/> か <see cref="English"/> になる。</summary>
    Symbol,
}

internal readonly record struct TextSpan(SpanKind Kind, string Text);

/// <summary>
/// 変換ボックスの表示と確定の文字を、区間の種類の並びのまま持つ。文字列にするのは <see cref="NotationRules.Write"/> だけ (設定の句読点を当てる)。
/// <see cref="Text"/> は句読点を 、。 のままつないだ文字で、学習・文脈・ログに使う。
/// </summary>
internal sealed class ComposedText : IReadOnlyList<TextSpan>
{
    private static readonly ComposedText Nothing = new(ImmutableArray<TextSpan>.Empty);

    private readonly TextSpan _single;
    private readonly IReadOnlyList<TextSpan>? _many;

    // Text を作ったら覚える (Text を読まない区間だけの値では作らない)
    private string? _text;

    private ComposedText(TextSpan single) => _single = single;

    private ComposedText(IReadOnlyList<TextSpan> many) => _many = many;

    public static ComposedText Empty => Nothing;

    public IReadOnlyList<TextSpan> Spans => this;

    public int Count => _many?.Count ?? 1;

    public TextSpan this[int index] => _many is not null
        ? ((uint)index < (uint)_many.Count ? _many[index] : throw new ArgumentOutOfRangeException(nameof(index)))
        : index == 0 ? _single : throw new ArgumentOutOfRangeException(nameof(index));

    public IEnumerator<TextSpan> GetEnumerator()
    {
        if (_many is not null) return _many.GetEnumerator();
        return SingleEnumerator(_single);

        static IEnumerator<TextSpan> SingleEnumerator(TextSpan single)
        {
            yield return single;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// 区間をつないだ文字。表示の区間だけを組み立てる途中の値は読まれないので、読んだときに作る
    /// (1 キーごとに何度も作るので、読まない値の文字列は作らない)。
    /// </summary>
    public string Text => _text ??= BuildText();

    public int Length => Text.Length;

    private string BuildText()
    {
        if (_many is null) return _single.Text;
        if (_many.Count == 0) return "";
        if (_many.Count == 1) return _many[0].Text;
        var text = new StringBuilder();
        // 区間の数は 1 桁なので、列挙子を箱に入れずに番号で回す
        for (var i = 0; i < _many.Count; i++) text.Append(_many[i].Text);
        return text.ToString();
    }

    public static ComposedText Of(SpanKind kind, string text) => text.Length == 0 ? Nothing : new(new TextSpan(kind, text));

    /// <summary>区間の並びのまま作る。隣り合う同じ種類の区間は、作る側でまとめておく (<see cref="TypedSymbols"/>)。</summary>
    public static ComposedText OfSpans(List<TextSpan> spans) => spans.Count == 0 ? Nothing : spans.Count == 1 ? new(spans[0]) : new(spans);

    public static ComposedText English(string text) => Of(SpanKind.English, text);

    /// <summary>読みのまま見せるかな。読みの 、。 は句読点の区間にする。</summary>
    public static ComposedText Kana(string kana)
    {
        // 句読点の無い読み (入力中のほとんど) は区間を 1 つだけ作る
        if (kana.IndexOfAny('、', '。') < 0) return Of(SpanKind.Japanese, kana);
        var spans = new List<TextSpan>(kana.Length);
        AppendKana(spans, kana);
        return OfSpans(spans);
    }

    /// <summary>打っている間の読み。<see cref="Kana"/> と同じく 、。 を句読点の区間にし、打った記号を <see cref="SpanKind.Symbol"/> の区間にする。</summary>
    public static ComposedText Reading(string kana)
    {
        if (!HasSymbol(kana)) return Kana(kana);
        var spans = new List<TextSpan>(kana.Length);
        var start = 0;
        for (var i = 0; i <= kana.Length; i++)
        {
            if (i < kana.Length && !SymbolForms.Is(kana[i])) continue;
            AppendKana(spans, kana[start..i]);
            if (i < kana.Length) spans.Add(new TextSpan(SpanKind.Symbol, kana[i].ToString()));
            start = i + 1;
        }
        return OfSpans(spans);
    }

    /// <summary>かなを、読みの 、。 を句読点の区間にした区間として spans に足す。</summary>
    private static void AppendKana(List<TextSpan> spans, string kana)
    {
        var start = 0;
        for (var i = 0; i <= kana.Length; i++)
        {
            if (i < kana.Length && !IsMark(kana[i])) continue;
            if (i > start) spans.Add(new TextSpan(SpanKind.Japanese, kana[start..i]));
            if (i < kana.Length) spans.Add(new TextSpan(SpanKind.Punctuation, kana[i].ToString()));
            start = i + 1;
        }
    }

    /// <summary>打った記号 (<see cref="SymbolForms.Is"/>) の文字があるか。</summary>
    private static bool HasSymbol(string kana)
    {
        for (var i = 0; i < kana.Length; i++)
        {
            if (SymbolForms.Is(kana[i])) return true;
        }
        return false;
    }

    /// <summary>
    /// 読み reading の文節の文字 text。打った句読点は読みが句読点だけの文節になる (Composition の SplitAtMarks) ので、
    /// 読みのままの文字なら読みの 、。 を句読点の区間にし、変換した文字の 、。 (モーニング娘。・顔文字) は語の文字のままにする。
    /// </summary>
    public static ComposedText Converted(string reading, string text) => text == reading ? Kana(text) : Of(SpanKind.Japanese, text);

    /// <summary>読みの句読点か (読みでは設定によらず 、。)。</summary>
    public static bool IsMark(char c) => c is '、' or '。';

    public static ComposedText operator +(ComposedText left, ComposedText right)
    {
        if (left.Count == 0) return right;
        if (right.Count == 0) return left;
        var merged = new List<TextSpan>(left.Count + right.Count);
        for (var i = 0; i < left.Count; i++) merged.Add(left[i]);
        for (var i = 0; i < right.Count; i++) merged.Add(right[i]);
        return new(merged);
    }

    public static ComposedText Concat(IEnumerable<ComposedText> texts)
    {
        if (texts is IReadOnlyList<ComposedText> list)
        {
            var total = 0;
            for (var i = 0; i < list.Count; i++) total += list[i].Count;
            if (total == 0) return Nothing;
            if (total == 1)
            {
                for (var i = 0; i < list.Count; i++)
                    if (list[i].Count == 1) return new(list[i][0]);
            }
            var spans = new List<TextSpan>(total);
            for (var i = 0; i < list.Count; i++)
            {
                var item = list[i];
                for (var j = 0; j < item.Count; j++) spans.Add(item[j]);
            }
            return new(spans);
        }
        TextSpan? first = null;
        List<TextSpan>? many = null;
        foreach (var text in texts)
        {
            for (var i = 0; i < text.Count; i++)
            {
                var span = text[i];
                if (many is not null) many.Add(span);
                else if (first is { } prev) many = [prev, span];
                else first = span;
            }
        }
        return many is not null ? new(many) : first is { } one ? new(one) : Nothing;
    }

    /// <summary>区間ごとに、長さを変えずに文字を置き換える (＊ → *)。</summary>
    public ComposedText MapChars(Func<string, string> map)
    {
        if (_many is null)
        {
            var mapped = map(_single.Text);
            return ReferenceEquals(mapped, _single.Text) ? this : new(_single with { Text = mapped });
        }
        if (_many.Count == 0) return this;
        TextSpan[]? array = null;
        for (var i = 0; i < _many.Count; i++)
        {
            var span = _many[i];
            var mapped = map(span.Text);
            if (array is null)
            {
                if (ReferenceEquals(mapped, span.Text)) continue;
                array = new TextSpan[_many.Count];
                for (var j = 0; j < i; j++) array[j] = _many[j];
            }
            array[i] = span with { Text = mapped };
        }
        return array is null ? this : new(array);
    }

    public override string ToString() => Text;
}
