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
    private readonly PackedWordSet _words;
    private readonly SpacedNames _spaced;

    public ProperNouns() : this(new Dictionary<string, string>(StringComparer.Ordinal), [], SpacedNames.Empty)
    {
    }

    private ProperNouns(Dictionary<string, string> canonical, IEnumerable<string> rare, SpacedNames spaced)
    {
        _spaced = spaced;
        _canonical = canonical.ToFrozenDictionary(StringComparer.Ordinal);
        _rare = rare.ToFrozenSet(StringComparer.Ordinal);
        _words = PackedWordSet.FromWords(_canonical.Keys.Where(w => !_rare.Contains(w)));
    }

    private static ProperNouns LoadBuiltIn()
    {
        var canonical = new Dictionary<string, string>(StringComparer.Ordinal);
        var common = new HashSet<string>(StringComparer.Ordinal);
        var spaced = new List<string>();
        foreach (var word in WordDictionary.SpelledWords)
        {
            if (word.Class != WordClass.ProperNoun) continue;
            if (word.Surface.Contains(' ')) spaced.Add(word.Surface);
            // 空白を含む綴り (claude code) は、空白を打ったときだけ名前にする。続けて打った claudecode は打ったまま
            if (word.Spelling.Contains(' ')) continue;
            canonical[word.Spelling] = word.Surface;
            if (!word.Rare) common.Add(word.Spelling);
        }
        return new ProperNouns(canonical, canonical.Keys.Where(w => !common.Contains(w)), new SpacedNames(spaced));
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
        return new ProperNouns(canonical, rare, builtIn._spaced);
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
    public IEnumerable<string> LowercaseWords => _canonical.Keys.Where(w => !_rare.Contains(w));

    public bool Contains(ReadOnlySpan<char> lower) => _words.Contains(lower);

    /// <summary>綴りが RARE の固有名詞か (日英の判定で重い英語の語にする)。</summary>
    public bool IsRare(ReadOnlySpan<char> lower) => _rare.GetAlternateLookup<ReadOnlySpan<char>>().Contains(lower);

    public bool HasPrefix(ReadOnlySpan<char> lower) => _words.HasPrefix(lower);

    /// <summary>正しい大文字小文字の形。固有名詞でなければ null。</summary>
    public string? Canonical(ReadOnlySpan<char> lower) => _canonical.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(lower, out var word) ? word : null;

    /// <summary>空白で区切って書く名前を before まで打ったときの、続きの小文字の語 lower の表記 ("Google " の後ろの chrome → Chrome)。名前の続きでなければ null。</summary>
    public string? Continued(ReadOnlySpan<char> before, ReadOnlySpan<char> lower) => _spaced.Continued(before, lower);
}
