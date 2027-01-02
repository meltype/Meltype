// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;

namespace Meltype.Libraries.CodeText;

/// <summary>本文に日本語を書くマークアップの種類 (編集中のファイルの拡張子から決める)。</summary>
internal enum Markup
{
    /// <summary>.html。</summary>
    Html,
    /// <summary>.jsx・.tsx。本文の { } の中は式。</summary>
    Jsx,
}

/// <summary>
/// HTML・JSX の、キャレットがタグの後ろの本文 (&lt;p&gt;ここ) にあるか。今の行だけで調べるので、前の行のタグの本文は分からない
/// (VS Code は、既定の設定ではキャレットのある行しか IME に渡さない)。
/// </summary>
internal static class MarkupText
{
    // 終了タグの無い HTML の要素。本文の中に書くものは、後ろも本文
    private static readonly ImmutableArray<string> InlineVoid = ["br", "img", "input", "wbr"];
    private static readonly ImmutableArray<string> OtherVoid = ["area", "base", "col", "embed", "hr", "link", "meta", "source", "track"];

    /// <summary>before (キャレットの前。前の行も含んでよい) の終わりが本文か。</summary>
    public static bool IsText(string before, Markup markup)
    {
        // 前の行も届いているときは、<script>・<style> の中を本文と取り違えない
        if (markup == Markup.Html && InRawElement(before)) return false;
        var line = before[(before.LastIndexOfAny(['\r', '\n']) + 1)..];
        var jsx = markup == Markup.Jsx;
        // JSX の式 { } の入れ子ごとの、この行で開いて閉じていない要素の数。0 なら本文の外 (コード)
        var depths = new Stack<int>([0]);
        var afterInline = false; // 本文の外の <br> などの直後
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            var text = depths.Peek() > 0 || afterInline;
            if (c == '<' && TagAt(line, i, jsx, text) is { } tag)
            {
                if (tag.End < 0) return false; // タグの途中 (属性)
                i = tag.End;
                afterInline = tag.Kind == TagKind.Single && InlineVoid.Contains(tag.Name);
                depths.Push(Math.Max(0, depths.Pop() + tag.Kind switch { TagKind.Open => 1, TagKind.Close => -1, _ => 0 }));
            }
            else if (text)
            {
                if (!jsx || c != '{') continue;
                depths.Push(0);
                afterInline = false;
            }
            else if (StartsString(line, i))
            {
                i = StringEnd(line, i);
                if (i < 0) return false;
            }
            else if (jsx && c == '{') depths.Push(0);
            else if (jsx && c == '}' && depths.Count > 1) depths.Pop();
            else if (jsx && StartsComment(line, i)) return false; // コメントは CodeText が調べる
        }
        return (depths.Peek() > 0 || afterInline) && !InCharacterReference(line);
    }

    // ' は英単語の中 (don't) なら文字列の始まりではない
    private static bool StartsString(string line, int index) =>
        line[index] is '"' or '`' || line[index] == '\'' && !(index > 0 && char.IsLetterOrDigit(line[index - 1]));

    private static bool StartsComment(string line, int index) => line[index] == '/' && index + 1 < line.Length && line[index + 1] is '/' or '*';

    private enum TagKind { Open, Close, Single }

    /// <summary>index の &lt; から始まるタグ。End は &gt; の位置で、閉じていなければ -1。タグでなければ null。</summary>
    private static (TagKind Kind, string Name, int End)? TagAt(string line, int index, bool jsx, bool text)
    {
        // 本文の外の、名前や ) に続く < は型引数・比較 (Array<string>・useState<number>(0)・a<b)
        if (jsx && !text && index > 0 && FollowsName(line[index - 1])) return null;
        var start = index + 1;
        if (start == line.Length) return (TagKind.Single, "", -1);
        if (line[start] == '!') return (TagKind.Single, "", line.AsSpan(start).StartsWith("!--") ? AfterComment(line, start) : line.IndexOf('>', start));
        var close = line[start] == '/';
        if (close) start++;
        var end = start;
        while (end < line.Length && IsNameChar(line[end])) end++;
        var name = line[start..end];
        if (name.Length > 0 && !char.IsAsciiLetter(name[0])) return null;
        if (end == line.Length) return (TagKind.Single, name, -1);
        if (!EndsName(name, line[end], jsx) || jsx && !text && line.AsSpan(end).TrimStart().StartsWith("extends ")) return null; // <T extends object>(x: T) =>
        end = TagEnd(line, end, jsx);
        if (end < 0) return (TagKind.Single, name, -1);
        var single = line[end - 1] == '/' && !close || !jsx && (InlineVoid.Contains(name) || OtherVoid.Contains(name));
        return (close ? TagKind.Close : single ? TagKind.Single : TagKind.Open, name, end);
    }

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or ':' or '.' or '_';

    private static bool FollowsName(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' or '.' or ')' or ']';

    // 名前の直後は空白・/・> だけ (<T,>(x: T) => は型引数)。<> </> は JSX のフラグメント
    private static bool EndsName(string name, char next, bool jsx) =>
        name.Length == 0 ? jsx && next == '>' : char.IsWhiteSpace(next) || next is '/' or '>';

    private static int AfterComment(string line, int start) =>
        line.IndexOf("-->", start, StringComparison.Ordinal) is var end and >= 0 ? end + 2 : -1;

    /// <summary>属性を飛ばして、タグを閉じる &gt; の位置 (無ければ -1)。JSX の属性の { } の中の &gt; (onClick={() =&gt; f()}) では閉じない。</summary>
    private static int TagEnd(string line, int index, bool jsx)
    {
        var braces = 0;
        for (var i = index; i < line.Length; i++)
        {
            var c = line[i];
            if (c is '"' or '\'' || c == '`' && braces > 0)
            {
                i = StringEnd(line, i);
                if (i < 0) return -1;
            }
            else if (jsx && c == '{') braces++;
            else if (jsx && c == '}') braces--;
            else if (c == '>' && braces <= 0) return i;
        }
        return -1;
    }

    /// <summary>index の引用符で始まる文字列の、閉じる引用符の位置 (無ければ -1)。</summary>
    private static int StringEnd(string line, int index)
    {
        for (var i = index + 1; i < line.Length; i++)
        {
            if (line[i] == '\\') i++;
            else if (line[i] == line[index]) return i;
        }
        return -1;
    }

    /// <summary>&amp;nbsp; などの文字参照の途中か。</summary>
    private static bool InCharacterReference(string line)
    {
        var start = line.Length;
        while (start > 0 && (char.IsAsciiLetterOrDigit(line[start - 1]) || line[start - 1] == '#')) start--;
        return start > 0 && line[start - 1] == '&';
    }

    private static bool InRawElement(string text) => InElement(text, "script") || InElement(text, "style");

    private static bool InElement(string text, string name) =>
        text.LastIndexOf("<" + name, StringComparison.OrdinalIgnoreCase) is var open and >= 0 &&
        open > text.LastIndexOf("</" + name, StringComparison.OrdinalIgnoreCase);
}
