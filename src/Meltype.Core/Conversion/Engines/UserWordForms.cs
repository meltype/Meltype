// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;
using Meltype.Detection;
using Meltype.Dictionary;
using Meltype.Engine.Conversion;
using Meltype.Engine.Lexicon;

namespace Meltype.Conversion.Engines;

/// <summary>
/// ユーザー辞書の語を、変換エンジンの語 (品詞の番号とコスト。活用する語は活用した形ごと) にする。
/// 品詞の名前は <see cref="MozcPos"/>、品詞ごとの文法とコストは Mozc の user_pos.def、活用は cforms.def による (変換の辞書も同じ文法の表で作っている)。
/// </summary>
internal sealed class UserWordForms(PosTable pos)
{
    /// <summary>コストの単位: 起こりやすさが 1/e になるごとに 500 (変換の辞書と同じ)。</summary>
    private const int CostOfE = 500;

    /// <summary>ほかの語とつなげず、読み全体がその語のときだけ使う品詞 (よろ → よろしくお願いします。よろこぶ には当てはめない)。</summary>
    private const string WholeOnly = "短縮よみ";

    private readonly Conjugation _conjugation = Conjugation.Parse(MozcPos.Lines("cforms.def"));

    /// <summary>1 行に「品詞名 enum の名前 活用の型 文法 コスト」。活用しない品詞の活用の型は *、文法の <cform> には活用形の名前が入る。</summary>
    private readonly ILookup<string, (string Type, string Feature, int Cost)> _kinds = MozcPos.Lines("user_pos.def").Select(l => l.Split('\t'))
        .ToLookup(r => r[0], r => (r[2], SevenFields(r[3]), int.Parse(r[4], CultureInfo.InvariantCulture)));

    private readonly int _noun = pos.Find(SevenFields("名詞,一般"));

    /// <summary>登録した語のうち、変換に出さないもの。読みと表記が同じ、辞書の語を使わない。</summary>
    public static IEnumerable<(string Reading, string Surface)> UnwantedOf(IEnumerable<UserWord> words) =>
        words.Where(w => w.IsUnwanted).Select(w => (w.Reading, w.Word));

    /// <summary>登録した語の全部を、変換エンジンの語にする。語が多いほど、そのうちの 1 語が使われる見込みは小さい (コストは語の数の対数だけ上がる)。</summary>
    public IEnumerable<EngineUserWord> Of(IReadOnlyCollection<UserWord> words)
    {
        var share = (int)(CostOfE * Math.Log(Math.Max(1, words.Count)));
        return words.SelectMany(w => Of(w, share));
    }

    private IEnumerable<EngineUserWord> Of(UserWord word, int share)
    {
        // 予測にだけ出す語 (サジェストのみ) は、変換に使わない
        if (word.IsUnwanted || MozcPos.NameOf(word.Pos) is not { } name || name == "サジェストのみ") return [];
        return _kinds[name].SelectMany(kind => kind.Type == "*"
            ? [Form(word.Reading, word.Word, pos.Find(kind.Feature) is >= 0 and var id ? id : _noun, kind.Cost)]
            : _conjugation.Inflect(word.Word, word.Reading, kind.Type, kind.Feature, pos).Select(f => Form(f.Reading, f.Surface, f.PosId, kind.Cost)));

        EngineUserWord Form(string reading, string surface, int id, int cost) =>
            new(reading, new ExtraWord(surface, id, id, cost + share), name == WholeOnly);
    }

    /// <summary>変換の辞書の文法は、いつも 7 つの項目で書いてある。</summary>
    private static string SevenFields(string feature) => feature + string.Concat(Enumerable.Repeat(",*", 6 - feature.Count(c => c == ',')));
}
