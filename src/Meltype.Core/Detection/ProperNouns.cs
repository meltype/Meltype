// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using Meltype.Libraries.Lexicon;

namespace Meltype.Detection;

/// <summary>
/// 英語の固有名詞 (語の辞書の CLASS PROPER_NOUN で SPELLING のある語と、ユーザーの propernouns.txt)。小文字で引き、正しい大文字小文字の形 (GitHub, iPhone) を返す。
/// ローマ字としても読めてしまう固有名詞 (amazon, adobe) を英語として扱うのに使う。
/// 綴りが RARE の語 (<see cref="SpelledWord.Rare"/>) は正しい形 (<see cref="Canonical"/>) だけを持ち、語の判定 (<see cref="Contains"/>) には入れない。
/// </summary>
internal sealed class ProperNouns
{
    private static readonly Lazy<ProperNouns> SharedBuiltIn = new(LoadBuiltIn);

    private readonly FrozenDictionary<string, string> _canonical;
    private readonly FrozenSet<string> _rare;
    private readonly FrozenSet<string> _common;
    private readonly PackedWordSet _words;

    public ProperNouns() : this(new Dictionary<string, string>(StringComparer.Ordinal), [])
    {
    }

    private ProperNouns(Dictionary<string, string> canonical, IEnumerable<string> rare)
    {
        _canonical = canonical.ToFrozenDictionary(StringComparer.Ordinal);
        _rare = rare.ToFrozenSet(StringComparer.Ordinal);
        _common = canonical.Keys.Where(w => !_rare.Contains(w)).ToFrozenSet(StringComparer.Ordinal);
        _words = PackedWordSet.FromWords(_common);
    }

    private static ProperNouns LoadBuiltIn()
    {
        var canonical = new Dictionary<string, string>(StringComparer.Ordinal);
        var common = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in WordDictionary.SpelledWords)
        {
            // 空白を含む綴り (louis vuitton) は、判定で 1 つの語として区切らないので入れない
            if (word.Class != WordClass.ProperNoun || word.Spelling.Contains(' ')) continue;
            canonical[word.Spelling] = word.Surface;
            if (!word.Rare) common.Add(word.Spelling);
        }
        return new ProperNouns(canonical, canonical.Keys.Where(w => !common.Contains(w)));
    }

    public static ProperNouns Load(string? userDirectory)
    {
        var builtIn = SharedBuiltIn.Value;
        string? userText = null;
        Config.DataFile.LoadUserText(userDirectory, "propernouns.txt", "ユーザーの固有名詞辞書", text => userText = text);
        if (userText is null) return builtIn;
        var canonical = new Dictionary<string, string>(builtIn._canonical, StringComparer.Ordinal);
        var rare = new HashSet<string>(builtIn._rare, StringComparer.Ordinal);
        AddText(canonical, rare, userText);
        return new ProperNouns(canonical, rare);
    }

    /// <summary>ユーザーの固有名詞辞書の語を足す。組み込みで綴りが RARE の語も、ユーザーが書いたら普通の固有名詞にする。</summary>
    private static void AddText(Dictionary<string, string> canonical, HashSet<string> rare, string text)
    {
        foreach (var line in DictionarySource.LinesWithoutComments(text))
        {
            foreach (var word in line.Split([' ', '\t', '\r', ','], StringSplitOptions.RemoveEmptyEntries))
            {
                // 記号を含む名前 (.NET・Node.js・C++) も入れる。英字のほかに数字・記号を含む語は、ReadingLattice が前後の日本語と区切って英字にする
                if (!word.All(c => c is > ' ' and < '\x7f')) continue;
                var lower = word.ToLowerInvariant();
                canonical[lower] = word;
                rare.Remove(lower);
            }
        }
    }

    /// <summary>小文字の綴り (英語辞書に足す用)。綴りが RARE の語は入れない。</summary>
    public IEnumerable<string> LowercaseWords => _common;

    public bool Contains(ReadOnlySpan<char> lower) => _common.GetAlternateLookup<ReadOnlySpan<char>>().Contains(lower);

    /// <summary>綴りが RARE の固有名詞か (日英の判定で重い英語の語にする)。</summary>
    public bool IsRare(ReadOnlySpan<char> lower) => _rare.GetAlternateLookup<ReadOnlySpan<char>>().Contains(lower);

    public bool HasPrefix(ReadOnlySpan<char> lower) => _words.HasPrefix(lower);

    /// <summary>正しい大文字小文字の形。固有名詞でなければ null。</summary>
    public string? Canonical(ReadOnlySpan<char> lower) => _canonical.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(lower, out var word) ? word : null;

    /// <summary>
    /// すべて小文字で打った語を自動で正しい大文字小文字に直す形 (iphone → iPhone、iphone's → iPhone's)。直さないなら null。
    /// 直すのは、語の途中で Shift を押し直す手間がかかり、文章では小文字で書くことのない語 (iPhone・GitHub・macOS):
    /// 大文字・小文字が混在し、2 文字目以降に大文字を含む固有名詞。
    /// 先頭だけ大文字 (Google) や全大文字 (LINE) の語は、小文字で書く人もいるので直さない。
    /// 自分で大文字を混ぜて打った語 (IPHONE) は、打ったままにする。
    /// </summary>
    public string? AutoCanonical(string raw)
    {
        if (raw.EndsWith("'s", StringComparison.Ordinal))
            return AutoCanonical(raw[..^2]) is { } stem ? stem + "'s" : null;
        return _canonical.TryGetValue(raw, out var word) && IsMixedInternalUpper(word) ? word : null;
    }

    private static bool IsMixedInternalUpper(string word)
    {
        var hasLower = false;
        var hasInternalUpper = false;
        for (var i = 0; i < word.Length; i++)
        {
            if (char.IsAsciiLetterLower(word[i])) hasLower = true;
            else if (i > 0 && char.IsAsciiLetterUpper(word[i])) hasInternalUpper = true;
        }
        return hasLower && hasInternalUpper;
    }
}
